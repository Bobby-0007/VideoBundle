using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoBundle;

public sealed class DouyinCandidate
{
    public string Url { get; set; } = "";
    public string Quality { get; set; } = "";
    public string Source { get; set; } = "";
    public int Height { get; set; }
}

public sealed class DouyinMedia
{
    public string Id { get; set; } = "";
    public string ShareUrl { get; set; } = "";
    public string Author { get; set; } = "";
    public string Title { get; set; } = "";
    public string Desc { get; set; } = "";
    public string Cover { get; set; } = "";
    public string VideoUri { get; set; } = "";
    public double Duration { get; set; }
    public long CreateTime { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool IsImagePost { get; set; }
    public int ImageCount { get; set; }
    public List<DouyinCandidate> Candidates { get; set; } = new();
}

public static class Douyin
{
    public const string UaMobile =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1";

    private const string UaDesktop =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
            UseProxy = true
        };
        var h = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
        return h;
    }

    private static string OneLine(string? s) =>
        Regex.Replace(s ?? "", @"[\r\n\t]+", " ").Trim();

    public static bool IsDouyinInput(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return false;
        if (input.Contains("douyin.com", StringComparison.OrdinalIgnoreCase) ||
            input.Contains("iesdouyin.com", StringComparison.OrdinalIgnoreCase)) return true;
        return Regex.IsMatch(input, @"(?<!\d)7\d{18}(?!\d)");
    }

    public static string? ExtractUrlOrId(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var patterns = new[]
        {
            @"https?://v\.douyin\.com/[0-9A-Za-z_\-]+/?",
            @"https?://(?:www\.)?douyin\.com/(?:video|note)/\d+",
            @"https?://(?:www\.)?iesdouyin\.com/share/(?:video|note)/\d+",
            @"https?://(?:www\.)?iesdouyin\.com/video/\d+"
        };
        foreach (var p in patterns)
        {
            var m = Regex.Match(input, p, RegexOptions.IgnoreCase);
            if (m.Success) return m.Value;
        }
        var idm = Regex.Match(input, @"(?<!\d)(7\d{18})(?!\d)");
        if (idm.Success) return "https://www.douyin.com/video/" + idm.Groups[1].Value;
        return null;
    }

    public static async Task<string> ResolveIdAsync(string input, string cookie, CancellationToken ct = default)
    {
        string? target = ExtractUrlOrId(input);
        if (target == null) throw new InvalidOperationException("没有识别到抖音链接或作品 ID");

        var direct = Regex.Match(target, @"/(?:video|note)/(\d+)");
        if (direct.Success) return direct.Groups[1].Value;

        Exception? last = null;
        string cur = target;
        for (int i = 0; i < 4; i++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, cur);
                req.Headers.TryAddWithoutValidation("User-Agent", i == 0 ? UaMobile : UaDesktop);
                if (!string.IsNullOrWhiteSpace(cookie))
                    req.Headers.TryAddWithoutValidation("Cookie", OneLine(cookie));
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                string finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? cur;
                var m = Regex.Match(finalUrl, @"/(?:video|note)/(\d+)");
                if (m.Success) return m.Groups[1].Value;

                string html = await resp.Content.ReadAsStringAsync(ct);
                m = Regex.Match(html, @"/(?:video|note)/(\d{10,})|""aweme_id""\s*:\s*""?(\d{10,})");
                if (m.Success)
                    return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;

                var loc = resp.Headers.Location?.ToString();
                if (!string.IsNullOrWhiteSpace(loc))
                {
                    cur = new Uri(resp.RequestMessage?.RequestUri ?? new Uri(target), loc).ToString();
                    continue;
                }
                throw new InvalidOperationException("短链接跳转后没有找到抖音作品 ID");
            }
            catch (Exception ex)
            {
                last = ex;
                break;
            }
        }
        throw new InvalidOperationException("解析抖音链接失败：" + (last?.Message ?? "没有找到作品 ID"));
    }

    public static async Task<DouyinMedia> FetchAsync(string input, string cookie, Action<string>? log = null, CancellationToken ct = default)
    {
        string id = await ResolveIdAsync(input, cookie, ct);
        log?.Invoke($"[抖音] 作品 ID: {id}");

        Exception? last = null;
        foreach (var kind in new[] { "video", "note" })
        {
            string shareUrl = $"https://www.iesdouyin.com/share/{kind}/{id}/";
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, shareUrl);
                req.Headers.TryAddWithoutValidation("User-Agent", UaMobile);
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
                if (!string.IsNullOrWhiteSpace(cookie))
                    req.Headers.TryAddWithoutValidation("Cookie", OneLine(cookie));
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                string html = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException($"分享页返回 HTTP {(int)resp.StatusCode}");
                if (!html.Contains("_ROUTER_DATA", StringComparison.Ordinal))
                    throw new InvalidOperationException("分享页里没有视频数据");
                var media = ParseShareHtml(html, id, kind == "note");
                media.ShareUrl = $"https://www.douyin.com/{(kind == "note" ? "note" : "video")}/{id}";
                log?.Invoke($"[抖音] 读取成功: {media.Title}（{media.Author}，时长 {media.Duration:0.0}s）");
                return media;
            }
            catch (Exception ex)
            {
                last = ex;
                log?.Invoke($"[抖音] 分享页 {kind} 读取失败: {ex.Message}");
            }
        }
        throw new InvalidOperationException("抖音作品解析失败：" + (last?.Message ?? "没有可用数据"));
    }

    private static DouyinMedia ParseShareHtml(string html, string fallbackId, bool isNote)
    {
        int marker = html.IndexOf("_ROUTER_DATA", StringComparison.Ordinal);
        int eq = marker >= 0 ? html.IndexOf('=', marker) : -1;
        int start = eq >= 0 ? html.IndexOf('{', eq) : -1;
        if (start < 0) throw new InvalidOperationException("分享页里没有 _ROUTER_DATA");
        int end = html.IndexOf("</script>", start, StringComparison.OrdinalIgnoreCase);
        if (end <= start) throw new InvalidOperationException("分享页数据不完整");
        string json = html.Substring(start, end - start).Trim().TrimEnd(';').Trim();

        using var doc = JsonDocument.Parse(json);
        var item = FindItem(doc.RootElement);
        if (item == null) throw new InvalidOperationException("分享页里没有作品信息");

        var it = item.Value;
        var media = new DouyinMedia();
        media.Id = GetStr(it, "aweme_id");
        if (media.Id.Length == 0) media.Id = fallbackId;
        media.Desc = GetStr(it, "desc");
        media.Title = media.Desc.Length > 0 ? media.Desc : "抖音视频";
        media.Author = GetStr(it, "author", "nickname");
        if (media.Author.Length == 0) media.Author = GetStr(it, "author", "unique_id");
        media.CreateTime = GetLong(it, "create_time");

        var video = Get(it, "video");
        if (video.HasValue)
        {
            media.Duration = GetDouble(video.Value, "duration");
            if (media.Duration > 1000) media.Duration /= 1000.0;
            media.Width = (int)GetLong(video.Value, "width");
            media.Height = (int)GetLong(video.Value, "height");
            media.VideoUri = GetStr(video.Value, "play_addr", "uri");
            if (media.VideoUri.Length == 0) media.VideoUri = GetStr(video.Value, "playAddr", "uri");
            if (media.VideoUri.Length == 0) media.VideoUri = GetStr(video.Value, "download_addr", "uri");
            media.Cover = GetStr(video.Value, "cover", "url_list", "0");
            if (media.Cover.Length == 0) media.Cover = GetStr(video.Value, "origin_cover", "url_list", "0");
            if (media.Cover.Length == 0) media.Cover = GetStr(video.Value, "dynamic_cover", "url_list", "0");
        }
        if (media.Duration <= 0) media.Duration = GetDouble(it, "duration") / 1000.0;
        if (media.Duration < 0) media.Duration = 0;

        if (it.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Array)
        {
            media.ImageCount = images.GetArrayLength();
            if (media.ImageCount > 0 && media.VideoUri.Length == 0) media.IsImagePost = true;
        }
        if (isNote && media.VideoUri.Length == 0 && media.ImageCount > 0) media.IsImagePost = true;
        if (media.Cover.Length == 0 && it.TryGetProperty("images", out var im2) && im2.ValueKind == JsonValueKind.Array && im2.GetArrayLength() > 0)
        {
            foreach (var img in im2.EnumerateArray())
            {
                string u = GetStr(img, "url_list", "0");
                if (u.Length > 0) { media.Cover = u; break; }
            }
        }

        if (media.VideoUri.Length > 0)
        {
            int srcH = media.Height > 0 ? media.Height : 1080;
            int[] caps = { 1080, 720, 540 };
            int primary = caps.Where(c => c >= srcH).DefaultIfEmpty(caps.Max()).Min();
            var order = new List<int> { primary };
            order.AddRange(caps.Where(c => c > primary));
            order.AddRange(caps.Where(c => c < primary));
            foreach (int cap in order)
            {
                string ratio = cap + "p";
                media.Candidates.Add(new DouyinCandidate
                {
                    Url = $"https://aweme.snssdk.com/aweme/v1/play/?video_id={Uri.EscapeDataString(media.VideoUri)}&ratio={ratio}&line=0",
                    Quality = ratio,
                    Height = Math.Min(cap, srcH),
                    Source = "share:" + ratio
                });
            }
        }
        return media;
    }

    private static JsonElement? FindItem(JsonElement root)
    {
        if (!root.TryGetProperty("loaderData", out var loader) || loader.ValueKind != JsonValueKind.Object) return null;
        foreach (var prop in loader.EnumerateObject())
        {
            var v = prop.Value;
            if (v.ValueKind != JsonValueKind.Object) continue;
            if (!v.TryGetProperty("videoInfoRes", out var vir) || vir.ValueKind != JsonValueKind.Object) continue;
            if (!vir.TryGetProperty("item_list", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0) continue;
            return list[0];
        }
        return null;
    }

    private static JsonElement? Get(JsonElement e, params string[] path)
    {
        JsonElement cur = e;
        foreach (var key in path)
        {
            if (cur.ValueKind == JsonValueKind.Array && int.TryParse(key, out int idx))
            {
                if (idx < 0 || idx >= cur.GetArrayLength()) return null;
                cur = cur[idx];
                continue;
            }
            if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(key, out var next)) return null;
            cur = next;
        }
        return cur;
    }

    private static string GetStr(JsonElement e, params string[] path)
    {
        var v = Get(e, path);
        if (!v.HasValue) return "";
        return v.Value.ValueKind switch
        {
            JsonValueKind.String => v.Value.GetString() ?? "",
            JsonValueKind.Number => v.Value.GetRawText(),
            _ => ""
        };
    }

    private static long GetLong(JsonElement e, params string[] path)
    {
        var v = Get(e, path);
        if (!v.HasValue) return 0;
        if (v.Value.ValueKind == JsonValueKind.Number && v.Value.TryGetInt64(out long n)) return n;
        if (v.Value.ValueKind == JsonValueKind.String && long.TryParse(v.Value.GetString(), out long s)) return s;
        return 0;
    }

    private static double GetDouble(JsonElement e, params string[] path)
    {
        var v = Get(e, path);
        if (!v.HasValue) return 0;
        if (v.Value.ValueKind == JsonValueKind.Number && v.Value.TryGetDouble(out double n)) return n;
        if (v.Value.ValueKind == JsonValueKind.String &&
            double.TryParse(v.Value.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double s)) return s;
        return 0;
    }

    public static async Task<string> DownloadAsync(
        DouyinMedia media, string destFile, string cookie, Action<string>? log = null,
        Action<double>? progress = null, int maxHeight = 0, CancellationToken ct = default)
    {
        if (media.IsImagePost)
            throw new InvalidOperationException("这是抖音图文作品，目前只支持视频作品");
        var candidates = media.Candidates.ToList();
        if (maxHeight > 0)
        {
            var within = candidates.Where(c => c.Height <= maxHeight || maxHeight >= 1000).ToList();
            candidates = within.Count > 0
                ? within.OrderByDescending(c => c.Height).ToList()
                : candidates.OrderBy(c => c.Height).ToList();
        }
        if (candidates.Count == 0) throw new InvalidOperationException("没有可用的抖音视频下载地址");

        Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
        Exception? last = null;
        foreach (var cand in candidates)
        {
            string part = destFile + ".part";
            try
            {
                if (File.Exists(part)) File.Delete(part);
                log?.Invoke($"[抖音] 开始下载 {cand.Quality} …");
                using var req = new HttpRequestMessage(HttpMethod.Get, cand.Url);
                req.Headers.TryAddWithoutValidation("User-Agent", UaMobile);
                if (!string.IsNullOrWhiteSpace(cookie))
                    req.Headers.TryAddWithoutValidation("Cookie", OneLine(cookie));
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!resp.IsSuccessStatusCode)
                    throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
                long? total = resp.Content.Headers.ContentLength;
                await using (var fs = File.Create(part))
                await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                {
                    byte[] buf = new byte[131072];
                    long done = 0;
                    bool first = true;
                    while (true)
                    {
                        int n = await src.ReadAsync(buf.AsMemory(0, buf.Length), ct);
                        if (n <= 0) break;
                        if (first)
                        {
                            first = false;
                            if (buf[0] == (byte)'<') throw new InvalidOperationException("下载接口返回了网页而不是视频");
                        }
                        await fs.WriteAsync(buf.AsMemory(0, n), ct);
                        done += n;
                        if (total.HasValue && total.Value > 0) progress?.Invoke(done * 100.0 / total.Value);
                    }
                    if (done < 100 * 1024) throw new InvalidOperationException($"下载的文件过小（{done} 字节）");
                }
                File.Move(part, destFile, true);
                progress?.Invoke(100);
                log?.Invoke($"[抖音] 下载完成: {new FileInfo(destFile).Length / 1048576.90:F1} MB");
                return destFile;
            }
            catch (OperationCanceledException) { try { File.Delete(part); } catch { } throw; }
            catch (Exception ex)
            {
                last = ex;
                log?.Invoke($"[抖音] {cand.Quality} 下载失败: {ex.Message}");
                try { if (File.Exists(part)) File.Delete(part); } catch { }
            }
        }
        throw new InvalidOperationException("抖音视频下载失败：" + (last?.Message ?? "所有清晰度都不可用"));
    }
}
