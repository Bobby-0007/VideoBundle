using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace VideoBundle;

internal static class EdgeCdp
{
    public static async Task<string?> LoginAsync(string edge, string url, Func<string, string> extractCookie, Action<string> status, CancellationToken ct)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        string profile = Path.Combine(Path.GetTempPath(), "VideoBundle-edge-" + Guid.NewGuid().ToString("N"));
        var psi = new ProcessStartInfo { FileName = edge, UseShellExecute = false };
        foreach (var arg in new[] { $"--user-data-dir={profile}", $"--remote-debugging-port={port}", $"--remote-allow-origins=http://127.0.0.1:{port}", "--no-first-run", "--no-default-browser-check", "--window-size=540,860", $"--app={url}" }) psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi);
        if (proc == null) { status("无法启动 Edge"); return null; }
        try
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
            string targetHost = Uri.TryCreate(url, UriKind.Absolute, out var targetUri) ? targetUri.Host : "";
            string? wsUrl = null, wsAny = null; DateTime? wsAnySince = null; var deadline = DateTime.UtcNow.AddSeconds(180);
            while (DateTime.UtcNow < deadline && !proc.HasExited)
            {
                wsAny = null;
                try
                {
                    using var doc = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{port}/json", ct));
                    foreach (var t in doc.RootElement.EnumerateArray())
                    {
                        if (!t.TryGetProperty("type", out var type) || type.GetString() != "page") continue;
                        if (!t.TryGetProperty("webSocketDebuggerUrl", out var w)) continue;
                        var candidate = w.GetString();
                        if (string.IsNullOrEmpty(candidate) || !candidate.StartsWith($"ws://127.0.0.1:{port}/", StringComparison.Ordinal)) continue;
                        wsAny ??= candidate;
                        string pageUrl = t.TryGetProperty("url", out var u) ? (u.GetString() ?? "") : "";
                        bool hostMatches = string.IsNullOrEmpty(targetHost) || (Uri.TryCreate(pageUrl, UriKind.Absolute, out var pageUri) && string.Equals(pageUri.Host, targetHost, StringComparison.OrdinalIgnoreCase));
                        if (hostMatches) { wsUrl = candidate; break; }
                    }
                }
                catch { }
                if (!string.IsNullOrEmpty(wsUrl)) break;
                if (wsAny != null)
                {
                    wsAnySince ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - wsAnySince > TimeSpan.FromSeconds(10)) { wsUrl = wsAny; break; }
                }
                await Task.Delay(300, ct);
            }
            if (string.IsNullOrEmpty(wsUrl)) wsUrl = wsAny;
            if (string.IsNullOrEmpty(wsUrl)) { status("Edge CDP 没有就绪"); return null; }
            using var ws = new ClientWebSocket(); ws.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{port}"); await ws.ConnectAsync(new Uri(wsUrl), ct);
            int id = 0; var buf = new byte[1024 * 1024]; status("请在打开的窗口完成登录");
            while (DateTime.UtcNow < deadline && !proc.HasExited && !ct.IsCancellationRequested)
            {
                string payload = $"{{\"id\":{++id},\"method\":\"Network.getAllCookies\"}}"; await ws.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, true, ct);
                using var ms = new MemoryStream(); WebSocketReceiveResult r; do { r = await ws.ReceiveAsync(buf, ct); ms.Write(buf, 0, r.Count); } while (!r.EndOfMessage);
                var cookie = extractCookie(Encoding.UTF8.GetString(ms.ToArray())); if (!string.IsNullOrEmpty(cookie)) return cookie; await Task.Delay(1000, ct);
            }
            status("等待登录超时，请重试"); return null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) { status("Edge 登录异常：" + ex.Message); return null; }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
            try { proc.WaitForExit(5000); } catch { }
            for (int i = 0; i < 15; i++)
            {
                try { if (Directory.Exists(profile)) Directory.Delete(profile, true); if (!Directory.Exists(profile)) break; } catch { }
                Thread.Sleep(200);
            }
        }
    }
}
