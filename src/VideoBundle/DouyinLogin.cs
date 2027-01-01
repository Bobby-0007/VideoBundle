using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace VideoBundle;
public static class DouyinLogin
{
    public static bool IsLoginCookie(string cookie) => !string.IsNullOrEmpty(cookie) && Regex.IsMatch(cookie, @"(?:^|;\s*)(?:sessionid|sessionid_ss)=[^;]{6,}", RegexOptions.IgnoreCase);
    public static Task<string?> EdgeLoginAsync(Action<string> onStatus, CancellationToken ct = default)
    {
        var edge = FindEdge(); if (edge == null) { onStatus("找不到 Microsoft Edge，无法打开抖音登录窗口"); return Task.FromResult<string?>(null); }
        return EdgeCdp.LoginAsync(edge, "https://www.douyin.com/", ExtractCookie, onStatus, ct);
    }
    private static string ExtractCookie(string json)
    {
        try { using var doc = JsonDocument.Parse(json); if (!doc.RootElement.TryGetProperty("result", out var rr) || !rr.TryGetProperty("cookies", out var cks)) return ""; var all = new List<(string n,string v)>(); foreach (var c in cks.EnumerateArray()) { var d=c.TryGetProperty("domain",out var de)?de.GetString()??"":""; if (!d.Contains("douyin.com",StringComparison.OrdinalIgnoreCase)) continue; var n=c.TryGetProperty("name",out var ne)?ne.GetString()??"":""; var v=c.TryGetProperty("value",out var ve)?ve.GetString()??"":""; if(n.Length>0&&v.Length>0) all.Add((n,v)); } if(!all.Any(x=>x.n.Equals("sessionid",StringComparison.OrdinalIgnoreCase)||x.n.Equals("sessionid_ss",StringComparison.OrdinalIgnoreCase))) return ""; return string.Join("; ", all.Select(x=>$"{x.n}={x.v}")); } catch { return ""; }
    }
    private static string? FindEdge() { foreach (var p in new[] {@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"}) if(File.Exists(p)) return p; return null; }
}
