using System.Net.Http;
using System.Text.RegularExpressions;

namespace VideoBundle;

/// <summary>
/// B 站短链（b23.tv 等）还原。
/// BBDown 1.6.3 自己跟随短链时用 HEAD 访问 www.bilibili.com 且不带 Cookie，
/// 在 B 站风控下会直接返回 412（在「获取aid」阶段失败）。
/// 这里只请求短链本身的 302，从 Location 取出完整视频地址，再交给下载器。
/// </summary>
public static class BilibiliUrl
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly string[] ShortHosts =
    {
        "b23.tv", "www.b23.tv",
        "bili2233.cn", "www.bili2233.cn",
        "bili22.cn", "www.bili22.cn",
    };

    private static readonly Regex BvRegex = new(@"BV[0-9A-Za-z]{10}", RegexOptions.Compiled);
    private static readonly Regex EpRegex = new(@"/bangumi/play/ep\d+", RegexOptions.Compiled);
    private static readonly Regex SsRegex = new(@"/bangumi/play/ss\d+", RegexOptions.Compiled);

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        var h = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
        h.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        h.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
        return h;
    }

    public static bool IsShortLink(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)) return false;
        return (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
               && ShortHosts.Contains(u.Host, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>把 b23.tv 等短链还原为完整地址；不是短链或还原失败时返回原链接，不抛异常。</summary>
    public static async Task<string> ResolveAsync(string url, Action<string>? log = null)
    {
        string original = (url ?? "").Trim();
        if (!IsShortLink(original)) return original;
        string current = original;
        for (int hop = 0; hop < 4; hop++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                Uri? loc = resp.Headers.Location;
                if (loc == null)
                {
                    log?.Invoke($"[短链] 没有返回跳转地址（HTTP {(int)resp.StatusCode}），按原链接处理");
                    break;
                }
                current = loc.IsAbsoluteUri ? loc.AbsoluteUri : new Uri(new Uri(current), loc).AbsoluteUri;
                if (!IsShortLink(current)) break;
            }
            catch (Exception ex)
            {
                log?.Invoke("[短链] 还原失败，按原链接交给下载器: " + ex.Message);
                return original;
            }
        }
        if (string.Equals(current, original, StringComparison.Ordinal)) return original;

        var bv = BvRegex.Match(current);
        if (bv.Success)
        {
            string resolved = $"https://www.bilibili.com/video/{bv.Value}/";
            log?.Invoke("[短链] 已还原: " + resolved);
            return resolved;
        }
        var ep = EpRegex.Match(current);
        if (ep.Success)
        {
            string resolved = "https://www.bilibili.com" + ep.Value;
            log?.Invoke("[短链] 已还原: " + resolved);
            return resolved;
        }
        var ss = SsRegex.Match(current);
        if (ss.Success)
        {
            string resolved = "https://www.bilibili.com" + ss.Value;
            log?.Invoke("[短链] 已还原: " + resolved);
            return resolved;
        }
        log?.Invoke("[短链] 已还原: " + current);
        return current;
    }
}
