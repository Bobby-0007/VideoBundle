using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoBundle;

public sealed record LoginResult(string Cookie, string UserName);

public sealed record QrCodeInfo(string Url, string Key);

// State: 0 成功；86101 未扫码；86090 已扫码待确认；86038 二维码已过期；-1 其它错误
public sealed record QrPollResult(int State, string Cookie, string Message);

public sealed class LoginException : Exception
{
    public int Code { get; }
    public bool NeedsCaptcha { get; }
    public LoginException(int code, string message, bool needsCaptcha) : base(message)
    {
        Code = code;
        NeedsCaptcha = needsCaptcha;
    }
}

public static class BiliLogin
{
    private const string Ua =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36";

    private static readonly HttpClient Http = CreateClient();
    private static readonly HttpClient LocalHttp = CreateLocalClient();

    private static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd(Ua);
        h.DefaultRequestHeaders.Referrer = new Uri("https://www.bilibili.com/");
        return h;
    }

    private static HttpClient CreateLocalClient()
    {
        var handler = new HttpClientHandler { UseProxy = false };
        var h = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        return h;
    }

    public static bool IsLoginCookie(string cookie) =>
        !string.IsNullOrEmpty(cookie) && cookie.Contains("SESSDATA=", StringComparison.Ordinal);

    // 账号密码登录：RSA 加密密码 → passport 登录接口。需要极验验证码时抛 NeedsCaptcha。
    public static async Task<LoginResult> LoginWithPasswordAsync(string user, string pass)
    {
        string keyJson = await Http.GetStringAsync("https://passport.bilibili.com/x/passport-login/web/key");
        using var kd = JsonDocument.Parse(keyJson);
        string pem = kd.RootElement.GetProperty("data").GetProperty("key").GetString() ?? "";
        string b64 = Regex.Replace(pem, "-----[A-Z ]+-----", "").Replace("\n", "").Replace("\r", "").Trim();
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(b64), out _);
        string enc = Convert.ToBase64String(rsa.Encrypt(Encoding.UTF8.GetBytes(pass), RSAEncryptionPadding.Pkcs1));

        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["source"] = "main_web",
            ["username"] = user,
            ["password"] = enc,
            ["go_url"] = "https://www.bilibili.com",
            ["parse"] = "0"
        });
        using var resp = await Http.PostAsync("https://passport.bilibili.com/x/passport-login/web/login", form);
        string body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        int code = doc.RootElement.GetProperty("code").GetInt32();
        string msg = doc.RootElement.TryGetProperty("message", out var me) ? me.GetString() ?? "" : "";
        if (code != 0)
            throw new LoginException(code, msg.Length > 0 ? msg : "接口返回错误", code == -105 || msg.Contains("验证码"));

        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            int status = data.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Number ? st.GetInt32() : 0;
            if (status == 2)
                throw new LoginException(-2, "账号需要先完成短信/安全验证，请用高级登录方式里的验证窗口", true);
        }

        var parts = new List<string>();
        if (doc.RootElement.TryGetProperty("data", out var d2) && d2.ValueKind == JsonValueKind.Object
            && d2.TryGetProperty("cookie_info", out var ci) && ci.ValueKind == JsonValueKind.Object
            && ci.TryGetProperty("cookies", out var ck) && ck.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in ck.EnumerateArray())
            {
                string n = c.TryGetProperty("name", out var ne) ? ne.GetString() ?? "" : "";
                string v = c.TryGetProperty("value", out var ve) ? ve.GetString() ?? "" : "";
                if (n.Length > 0) parts.Add($"{n}={v}");
            }
        }
        string cookie = string.Join("; ", parts);
        if (!IsLoginCookie(cookie))
            throw new LoginException(-1, "登录响应里没有拿到登录信息（可能被风控）", false);
        string uname = await GetUserNameAsync(cookie);
        return new LoginResult(cookie, uname);
    }

    // 扫码登录：申请二维码 → 轮询扫码状态 → 成功后从返回 url 的查询参数里取出 SESSDATA 等 Cookie。
    public static async Task<QrCodeInfo> GenerateQrCodeAsync()
    {
        string json = await Http.GetStringAsync("https://passport.bilibili.com/x/passport-login/web/qrcode/generate");
        using var doc = JsonDocument.Parse(json);
        int code = doc.RootElement.GetProperty("code").GetInt32();
        if (code != 0) throw new Exception("接口返回 code=" + code);
        var data = doc.RootElement.GetProperty("data");
        string url = data.GetProperty("url").GetString() ?? "";
        string key = data.GetProperty("qrcode_key").GetString() ?? "";
        if (key.Length == 0) throw new Exception("没有拿到二维码 key");
        return new QrCodeInfo(url, key);
    }

    public static async Task<QrPollResult> PollQrAsync(string key)
    {
        using var resp = await Http.GetAsync(
            "https://passport.bilibili.com/x/passport-login/web/qrcode/poll?qrcode_key=" + Uri.EscapeDataString(key));
        string json = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        int code = doc.RootElement.GetProperty("code").GetInt32();
        if (code != 0) return new QrPollResult(-1, "", "接口返回 code=" + code);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return new QrPollResult(-1, "", "接口没有返回 data");
        int state = data.TryGetProperty("code", out var cs) && cs.ValueKind == JsonValueKind.Number ? cs.GetInt32() : -1;
        string msg = data.TryGetProperty("message", out var me) ? me.GetString() ?? "" : "";
        if (state != 0) return new QrPollResult(state, "", msg);
        string url = data.TryGetProperty("url", out var ue) ? ue.GetString() ?? "" : "";
        string cookie = MergeQrCookie(url, resp);
        if (!IsLoginCookie(cookie)) return new QrPollResult(-1, "", "登录成功但未拿到登录凭据");
        return new QrPollResult(0, cookie, msg);
    }

    // 新版扫码流程成功后，凭据通常在响应的 Set-Cookie 头里，老的 crossDomain url 参数里也有一份，两边都收。
    private static string MergeQrCookie(string url, HttpResponseMessage resp)
    {
        var parts = new List<string>();
        var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string val)
        {
            if (name.Length == 0 || val.Length == 0 || !have.Add(name)) return;
            parts.Add(name + "=" + val);
        }

        int q = url.IndexOf('?');
        if (q >= 0)
        {
            foreach (var kv in url.Substring(q + 1).Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = kv.IndexOf('=');
                if (eq <= 0) continue;
                string name = kv.Substring(0, eq);
                string val = kv.Substring(eq + 1);
                if (name is "SESSDATA" or "bili_jct" or "DedeUserID" or "DedeUserID__ckMd5" or "sid" or "buvid3" or "buvid4")
                    Add(name, val);
            }
        }

        if (resp.Headers.TryGetValues("Set-Cookie", out var vals))
        {
            foreach (var v in vals)
            {
                var m = Regex.Match(v,
                    @"(?:^|,\s*)(SESSDATA|bili_jct|DedeUserID__ckMd5|DedeUserID|sid|buvid3|buvid4)=([^;,\s]+)");
                if (m.Success) Add(m.Groups[1].Value, m.Groups[2].Value);
            }
        }
        return string.Join("; ", parts);
    }

    public static async Task<string> GetUserNameAsync(string cookie)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.bilibili.com/x/web-interface/nav");
            req.Headers.TryAddWithoutValidation("Cookie", cookie);
            string s = await (await Http.SendAsync(req)).Content.ReadAsStringAsync();
            using var d = JsonDocument.Parse(s);
            if (d.RootElement.GetProperty("code").GetInt32() == 0
                && d.RootElement.TryGetProperty("data", out var dd)
                && dd.TryGetProperty("isLogin", out var il) && il.GetBoolean()
                && dd.TryGetProperty("uname", out var un))
                return un.GetString() ?? "";
        }
        catch { }
        return "";
    }

    // 极验验证码兜底：开一个 Edge 小窗口到 B 站登录页，通过 CDP 轮询 Cookie，拿到 SESSDATA 即完成。
    public static async Task<string?> EdgeLoginAsync(Action<string> onStatus, CancellationToken ct = default)
    {
        string? edge = FindEdge();
        if (edge == null) { onStatus("找不到 Microsoft Edge，无法打开验证窗口"); return null; }

        string profile = Path.Combine(Path.GetTempPath(), "VideoBundle-edge-login");
        int port = 9333;
        var psi = new ProcessStartInfo { FileName = edge, UseShellExecute = false };
        foreach (var arg in new[]
                 {
                     $"--user-data-dir={profile}",
                     $"--remote-debugging-port={port}",
                     "--remote-allow-origins=*",
                     "--no-first-run",
                     "--no-default-browser-check",
                     "--window-size=500,760",
                     "--app=https://passport.bilibili.com/login"
                 })
            psi.ArgumentList.Add(arg);

        Process? proc;
        try { proc = Process.Start(psi); }
        catch (Exception ex) { onStatus("启动 Edge 失败：" + ex.Message); return null; }
        if (proc == null) { onStatus("无法启动 Edge"); return null; }

        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(180);
            string? wsUrl = null;
            for (int i = 0; i < 80 && DateTime.UtcNow < deadline; i++)
            {
                if (proc.HasExited) { onStatus("验证窗口已关闭，登录未完成"); return null; }
                try
                {
                    string json = await LocalHttp.GetStringAsync($"http://127.0.0.1:{port}/json");
                    using var doc = JsonDocument.Parse(json);
                    foreach (var t in doc.RootElement.EnumerateArray())
                    {
                        if (t.TryGetProperty("type", out var ty) && ty.GetString() == "page"
                            && t.TryGetProperty("webSocketDebuggerUrl", out var wu))
                        {
                            wsUrl = wu.GetString();
                            break;
                        }
                    }
                }
                catch { }
                if (!string.IsNullOrEmpty(wsUrl)) break;
                await Task.Delay(500, ct);
            }
            if (string.IsNullOrEmpty(wsUrl)) { onStatus("验证窗口没有就绪"); return null; }

            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri(wsUrl), ct);

            int id = 0;
            var buf = new byte[1024 * 1024];
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                if (proc.HasExited) { onStatus("验证窗口已关闭，登录未完成"); return null; }

                id++;
                string payload = $"{{\"id\":{id},\"method\":\"Network.getAllCookies\"}}";
                await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(payload)), WebSocketMessageType.Text, true, ct);

                var sb = new StringBuilder();
                string? msg = null;
                for (int guard = 0; guard < 8; guard++)
                {
                    var res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                    sb.Append(Encoding.UTF8.GetString(buf, 0, res.Count));
                    if (res.EndOfMessage) { msg = sb.ToString(); break; }
                }
                if (msg != null)
                {
                    string cookie = ExtractCookie(msg);
                    if (IsLoginCookie(cookie)) return cookie;
                }
                await Task.Delay(1200, ct);
            }
            onStatus("等待登录超时，请重试");
            return null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) { onStatus("验证窗口异常：" + ex.Message); return null; }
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

            var preferred = new List<string>();
            var others = new List<string>();
            var seen = new HashSet<string>();
            foreach (var c in cks.EnumerateArray())
            {
                string dom = c.TryGetProperty("domain", out var de) ? de.GetString() ?? "" : "";
                if (!dom.Contains("bilibili.com")) continue;
                string n = c.TryGetProperty("name", out var ne) ? ne.GetString() ?? "" : "";
                string v = c.TryGetProperty("value", out var ve) ? ve.GetString() ?? "" : "";
                if (n.Length == 0 || v.Length == 0) continue;
                string pair = $"{n}={v}";
                if (!seen.Add(n)) continue;
                if (n is "SESSDATA" or "bili_jct" or "DedeUserID" or "DedeUserID__ckMd5" or "sid" or "buvid3" or "buvid4")
                    preferred.Add(pair);
                else
                    others.Add(pair);
            }
            if (!preferred.Any(p => p.StartsWith("SESSDATA=", StringComparison.Ordinal))) return "";
            preferred.AddRange(others);
            return string.Join("; ", preferred);
        }
        catch
        {
            return "";
        }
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
