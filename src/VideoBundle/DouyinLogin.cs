using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoBundle;

public static class DouyinLogin
{
    private static readonly HttpClient LocalHttp = CreateLocalClient();

    private static HttpClient CreateLocalClient()
    {
        var handler = new HttpClientHandler { UseProxy = false };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
    }

    public static bool IsLoginCookie(string cookie) =>
        !string.IsNullOrEmpty(cookie) &&
        Regex.IsMatch(cookie, @"(?:^|;\s*)(?:sessionid|sessionid_ss)=[^;]{6,}", RegexOptions.IgnoreCase);

    // 打开一个小 Edge 窗口，用户用抖音 App 扫码。CDP 轮询 Cookie，拿到 sessionid 即保存。
    public static async Task<string?> EdgeLoginAsync(Action<string> onStatus, CancellationToken ct = default)
    {
        string? edge = FindEdge();
        if (edge == null) { onStatus("找不到 Microsoft Edge，无法打开抖音登录窗口"); return null; }

        string profile = Path.Combine(Path.GetTempPath(), "VideoBundle-edge-douyin-login");
        int port = 9334;
        var psi = new ProcessStartInfo { FileName = edge, UseShellExecute = false };
        foreach (var arg in new[]
                 {
                     $"--user-data-dir={profile}",
                     $"--remote-debugging-port={port}",
                     "--remote-allow-origins=*",
                     "--no-first-run",
                     "--no-default-browser-check",
                     "--window-size=540,860",
                     "--app=https://www.douyin.com/"
                 })
            psi.ArgumentList.Add(arg);

        Process? proc;
        try { proc = Process.Start(psi); }
        catch (Exception ex) { onStatus("启动抖音登录窗口失败：" + ex.Message); return null; }
        if (proc == null) { onStatus("无法启动抖音登录窗口"); return null; }

        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(180);
            string? wsUrl = null;
            for (int i = 0; i < 80 && DateTime.UtcNow < deadline; i++)
            {
                if (proc.HasExited) { onStatus("抖音登录窗口已关闭，登录未完成"); return null; }
                try
                {
                    string json = await LocalHttp.GetStringAsync($"http://127.0.0.1:{port}/json", ct);
                    using var doc = JsonDocument.Parse(json);
                    foreach (var t in doc.RootElement.EnumerateArray())
                    {
                        if (!t.TryGetProperty("webSocketDebuggerUrl", out var wu)) continue;
                        string? url = t.TryGetProperty("url", out var ue) ? ue.GetString() : "";
                        if (!string.IsNullOrEmpty(url) && url!.Contains("douyin.com", StringComparison.OrdinalIgnoreCase))
                        {
                            wsUrl = wu.GetString();
                            break;
                        }
                        if (string.IsNullOrEmpty(wsUrl)) wsUrl = wu.GetString();
                    }
                }
                catch { }
                if (!string.IsNullOrEmpty(wsUrl)) break;
                await Task.Delay(500, ct);
            }
            if (string.IsNullOrEmpty(wsUrl)) { onStatus("抖音登录窗口没有就绪"); return null; }

            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri(wsUrl), ct);
            onStatus("请在打开的抖音窗口里点右上角「登录」，用抖音 App 扫码并确认");

            int id = 0;
            var buf = new byte[1024 * 1024];
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                if (proc.HasExited) { onStatus("抖音登录窗口已关闭，登录未完成"); return null; }

                id++;
                string payload = $"{{\"id\":{id},\"method\":\"Network.getAllCookies\"}}";
                await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(payload)), WebSocketMessageType.Text, true, ct);

                string? msg = null;
                for (int guard = 0; guard < 30; guard++)
                {
                    using var ms = new MemoryStream();
                    while (true)
                    {
                        var res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                        if (res.MessageType == WebSocketMessageType.Close)
                        {
                            onStatus("抖音登录窗口已关闭，登录未完成");
                            return null;
                        }
                        ms.Write(buf, 0, res.Count);
                        if (res.EndOfMessage) break;
                    }
                    string text = Encoding.UTF8.GetString(ms.ToArray());
                    if (text.Contains($"\"id\":{id}", StringComparison.Ordinal))
                    {
                        msg = text;
                        break;
                    }
                }
                if (msg != null)
                {
                    string cookie = ExtractCookie(msg);
                    if (IsLoginCookie(cookie)) return cookie;
                }
                await Task.Delay(1200, ct);
            }
            onStatus("抖音登录等待超时，请重试");
            return null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) { onStatus("抖音登录异常：" + ex.Message); return null; }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
        }
    }

    private static string ExtractCookie(string cdpJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(cdpJson);
            if (!doc.RootElement.TryGetProperty("result", out var rr)
                || !rr.TryGetProperty("cookies", out var cks)
                || cks.ValueKind != JsonValueKind.Array)
                return "";

            var all = new List<(string Name, string Value)>();
            foreach (var c in cks.EnumerateArray())
            {
                string dom = c.TryGetProperty("domain", out var de) ? de.GetString() ?? "" : "";
                if (!dom.Contains("douyin.com", StringComparison.OrdinalIgnoreCase)) continue;
                string n = c.TryGetProperty("name", out var ne) ? ne.GetString() ?? "" : "";
                string v = c.TryGetProperty("value", out var ve) ? ve.GetString() ?? "" : "";
                if (n.Length == 0 || v.Length == 0) continue;
                all.Add((n, v));
            }
            if (!all.Any(x => x.Name.Equals("sessionid", StringComparison.OrdinalIgnoreCase) ||
                              x.Name.Equals("sessionid_ss", StringComparison.OrdinalIgnoreCase)))
                return "";

            var preferred = new[]
            {
                "sessionid", "sessionid_ss", "sid_guard", "uid_tt", "uid_tt_ss",
                "passport_auth_status", "passport_csrf_token", "passport_csrf_token_default",
                "ttwid", "odin_tt", "s_v_web_id", "__ac_nonce", "__ac_signature", "msToken"
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parts = new List<string>();
            foreach (var name in preferred)
                foreach (var x in all)
                    if (x.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && seen.Add(x.Name))
                        parts.Add($"{x.Name}={x.Value}");
            foreach (var x in all)
                if (seen.Add(x.Name))
                    parts.Add($"{x.Name}={x.Value}");
            return string.Join("; ", parts);
        }
        catch { return ""; }
    }

    private static string? FindEdge()
    {
        foreach (var p in new[]
                 {
                     @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                     @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
                 })
            if (File.Exists(p)) return p;
        return null;
    }
}
