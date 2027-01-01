using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoBundle;

/// <summary>
/// 「AI 图文套件」生成器：内置下载引擎下载视频 → ffmpeg 抽出音频 → 内置 CrispASR 句级文字 →
/// 纯规则（无 AI）按"指示代词 / 看这里 / 场景切换 / 画面去重"抓帧 → 输出 bundle.md + frames/ + audio.m4a。
/// 抓帧使用本程序内置的启发式规则，不调用外部模型。
/// </summary>
public static class BundleBuilder
{
    // ---------------- 抓帧算法 v3 ----------------
    public const double Ratio = 0.75;          // 帧在句子内的位置比例
    public const double Threshold = 4.0;       // 句级触发分数
    public const double MinGap = 1.5;          // 两张候选帧最小时间间隔(秒)
    public const int DhashThresh = 5;          // 汉明距离 <= 此值视为画面未变
    public const double DedupWindow = 25;      // 只与多少秒内的已保留帧去重
    public const double SceneThresh = 0.32;    // ffmpeg scene 阈值
    public const double SceneMinGap = 6.0;     // 场景切换补帧最小间隔
    // v4：帧预算按视频时长自动（时长/8 秒，下限 40、上限 200）；超出预算时按时间分槽，
    // 每槽保留分数最高的候选，保证长视频抓帧覆盖整段而不是只取开头。
    // 实测：时长/12 时 10 分钟手搓工作流漏掉 06:20 双击改名“变可编辑状态”那一帧，/8 后补回。
    public const double AutoSecPerFrame = 8.0;
    public const int MinAutoFrames = 40;
    public const int MaxAutoFrames = 200;
    public const double SceneBudgetRatio = 0.25;

    public static int AutoBudget(double durationSec)
    {
        if (durationSec <= 0) return MinAutoFrames;
        int b = (int)Math.Round(durationSec / AutoSecPerFrame);
        return Math.Max(MinAutoFrames, Math.Min(MaxAutoFrames, b));
    }

    /// <summary>时间分层预算：候选数超过预算时把时间轴切成 budget 个等宽槽，每槽保留分高者；空槽用剩余候选按分数补满。</summary>
    public static List<Scored> Stratify(IReadOnlyList<Scored> cands, int budget, double durationSec, string reason = "over-budget")
    {
        if (budget <= 0 || cands.Count == 0) return new List<Scored>();
        if (cands.Count <= budget) return cands.OrderBy(x => x.t).ToList();
        double dur = Math.Max(durationSec, 1.0);
        var slots = new Dictionary<int, Scored>();
        foreach (var c in cands.OrderBy(x => x.t).ThenByDescending(x => x.score))
        {
            int si = Math.Min(budget - 1, (int)(c.t / dur * budget));
            if (!slots.TryGetValue(si, out var cur) || c.score > cur.score) slots[si] = c;
        }
        var picked = slots.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
        var chosen = new HashSet<Scored>(picked);
        if (picked.Count < budget)
        {
            var rest = cands.Where(c => !chosen.Contains(c)).OrderByDescending(c => c.score).ThenBy(c => c.t);
            picked.AddRange(rest.Take(budget - picked.Count));
        }
        return picked.OrderBy(x => x.t).ToList();
    }

    private static readonly (Regex rx, double w, string tag)[] Lexicon =
    {
        (new Regex(@"看这里|看这边|你看|大家看|来看|看一下|看一眼|看一看|看图|如图|图中|图示|画面|屏幕上|屏幕|演示|展示", RegexOptions.IgnoreCase), 5, "see"),
        (new Regex(@"这边|这里|这儿|这个位置|这块|这个按钮|这个图标|这个格子|单元格|单语格|这一行|这一列|这一格|这一个", RegexOptions.IgnoreCase), 5, "deixis"),
        (new Regex(@"箭头|红框|高亮|标记|圈出来|放大|选中|框选|点击|点这个|点一下|点开|双击|拖到|拖动|拖拽", RegexOptions.IgnoreCase), 5, "action"),
        (new Regex(@"输入|填入|填上|按一下|按下|打开|回车|引用|插入|选择这个|切换到|提取出来|撞击", RegexOptions.IgnoreCase), 4, "action"),
        (new Regex(@"选择|拖出|脱出|连接|创建|新建|改名|重命名|框选|右键|连线|调用|配置|安装|加载|运行|生成|下载|导入|导出", RegexOptions.IgnoreCase), 4, "action2"),
        (new Regex(@"可以看到|能够看到|能看到|发现了|显示出来|出现了|弹出|跳出来|请注意|注意看", RegexOptions.IgnoreCase), 4, "see"),
        (new Regex(@"这个|那个|这些|那些|这种|这样|这样子|这一步|那一步|这回|那次", RegexOptions.IgnoreCase), 3, "pron"),
        (new Regex(@"上面|下面|左边|右边|中间|旁边|顶部|底部|前面|后面|那边|这边", RegexOptions.IgnoreCase), 3, "spatial"),
        (new Regex(@"等号|加号|减号|乘号|除号|大于号|小于号|大于等于|小于等于|不等于|脱字符|托字符|逗号|斜杠|星号|单引号|和号|连接符号", RegexOptions.IgnoreCase), 4, "symbol"),
        (new Regex(@"菜单|窗口|选项|选项栏|按钮|图标|表格|符号|函数|公式|参数|单行|列号|行号|名称框|编辑栏", RegexOptions.IgnoreCase), 2, "ui"),
        (new Regex(@"工作流|节点|模型|采样器|提示词|插件|模板|分辨率|尺寸|参数|接口|流程", RegexOptions.IgnoreCase), 2, "ui2"),
        (new Regex(@"显示|出现|打开|关掉|关闭|保存|复制|粘贴|删掉|删除|返回|退出", RegexOptions.IgnoreCase), 2, "ui-verb"),
        (new Regex(@"这|那|它|现在|当前|此时|刚才|刚才说|前面说|后面说", RegexOptions.IgnoreCase), 1, "weak"),
        (new Regex(@"\blook (at|here)\b|\bwatch\b|\bsee (this|here|the)\b|\bhere\b|\bthis\b|\bthat\b|\bthese\b|\bthose\b|\bshown\b|\bfigure\b|\bdiagram\b|\bclick\b|\bselect\b|\btype\b|\bdrag\b", RegexOptions.IgnoreCase), 4, "en"),
    };

    private static readonly Regex[] Fillers =
    {
        new(@"(就是说|对吧|是不是|那么|然后呢|比如说|这样的话|怎么说呢)")
    };

    public sealed class Sentence
    {
        public int idx { get; set; }
        public double start { get; set; }
        public double end { get; set; }
        public string text { get; set; } = "";
    }

    public sealed class Scored
    {
        public Sentence s = new();
        public double score;
        public List<string> hits = new();
        public double t;
        public bool isCue;
        public bool isScene;
        public string file = "";
        public ulong dhash;
        public bool hasHash;
    }

    public static (double score, List<string> hits) ScoreText(string text)
    {
        double score = 0;
        var hits = new List<string>();
        foreach (var (rx, w, tag) in Lexicon)
        {
            int n = rx.Matches(text).Count;
            if (n > 0)
            {
                double gain = w * (1 + 0.35 * Math.Min(n - 1, 3));
                score += gain;
                hits.Add($"{tag}×{n}(+{gain:0.0})");
            }
        }
        foreach (var fx in Fillers)
            if (fx.IsMatch(text)) score -= 0.5;
        return (Math.Max(score, 0), hits);
    }

    // ---------------- 进程执行 ----------------

    public sealed class ProcResult
    {
        public int ExitCode;
        public List<string> Lines = new();
        public string StdErr = "";
    }

    static BundleBuilder()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static bool IsEngineBanner(string line) =>
        line.Contains("BBDown version", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("nilaoda/BBDown", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("repack:", StringComparison.OrdinalIgnoreCase);

    public static async Task<ProcResult> RunAsync(string exe, IEnumerable<string> args, string workDir, Action<string>? onLine = null, CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        string exeName = Path.GetFileName(exe);
        Encoding enc = exeName.StartsWith("python", StringComparison.OrdinalIgnoreCase) ||
                      exeName.StartsWith("crispasr", StringComparison.OrdinalIgnoreCase)
            ? Encoding.UTF8
            : Encoding.GetEncoding(936);
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = enc,
            StandardErrorEncoding = enc,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // 下载引擎/转写进程会在 %TEMP% 下建临时目录，默认 Temp 目录无权访问会直接退出；
        // 统一把 TEMP/TMP 指到工作目录下的 .tmp，避免系统 Temp 权限问题。
        try
        {
            string tmp = Path.Combine(workDir, ".tmp");
            Directory.CreateDirectory(tmp);
            psi.Environment["TEMP"] = tmp;
            psi.Environment["TMP"] = tmp;
        }
        catch { }
        var res = new ProcResult();
        var errSb = new StringBuilder();
        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var t1 = Task.Run(async () =>
        {
            string? line;
            while ((line = await proc.StandardOutput.ReadLineAsync()) != null)
            {
                lock (res.Lines) res.Lines.Add(line);
                if (!IsEngineBanner(line))
                {
                    string shown = line.Length > 300 ? line.Substring(0, 300) + "…" : line;
                    onLine?.Invoke(shown);
                }
            }
        });
        var t2 = Task.Run(async () =>
        {
            string? line;
            while ((line = await proc.StandardError.ReadLineAsync()) != null)
            {
                lock (errSb) errSb.AppendLine(line);
                if (!IsEngineBanner(line))
                {
                    string shown = line.Length > 300 ? line.Substring(0, 300) + "…" : line;
                    onLine?.Invoke(shown);
                }
            }
        });
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout ?? TimeSpan.FromMinutes(30));
        try { await Task.WhenAll(t1, t2, proc.WaitForExitAsync(timeoutCts.Token)); }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
            try { await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            res.ExitCode = -1; res.StdErr = errSb.ToString() + "进程超时或已取消";
            return res;
        }
        res.ExitCode = proc.ExitCode;
        res.StdErr = errSb.ToString();
        return res;
    }

    public static async Task<byte[]> RunBytesAsync(string exe, IEnumerable<string> args, string workDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe, WorkingDirectory = workDir, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = new Process { StartInfo = psi };
        proc.Start();
        using var ms = new MemoryStream();
        var copy = proc.StandardOutput.BaseStream.CopyToAsync(ms);
        var err = proc.StandardError.ReadToEndAsync();
        await Task.WhenAll(copy, err);
        await proc.WaitForExitAsync();
        return ms.ToArray();
    }

    // ---------------- 抓帧工具 ----------------

    public static async Task<ulong> DhashAsync(string ffmpeg, string img)
    {
        var raw = await RunBytesAsync(ffmpeg, new[]
        {
            "-v", "error", "-i", img, "-vf", "scale=9:8:flags=area,format=gray", "-f", "rawvideo", "-"
        }, Path.GetDirectoryName(img)!);
        if (raw.Length < 72) return 0;
        ulong bits = 0; int k = 0;
        for (int r = 0; r < 8; r++)
            for (int c = 0; c < 8; c++, k++)
                if (raw[r * 9 + c] < raw[r * 9 + c + 1]) bits |= 1UL << k;
        return bits;
    }

    public static async Task<bool> ExtractFrameAsync(string ffmpeg, string video, double at, string outPath, int width = 1280)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        var r = await RunAsync(ffmpeg, new[]
        {
            "-y", "-v", "error", "-ss", at.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            "-i", video, "-frames:v", "1", "-vf", $"scale={width}:-2", "-q:v", "2", outPath
        }, Path.GetDirectoryName(outPath)!);
        return File.Exists(outPath) && new FileInfo(outPath).Length > 0;
    }

    public static async Task<List<double>> DetectScenesAsync(string ffmpeg, string video, double thresh)
    {
        var r = await RunAsync(ffmpeg, new[]
        {
            "-hide_banner", "-i", video, "-vf", $"fps=2,scale=320:-2,select='gt(scene,{thresh.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)})',showinfo",
            "-an", "-f", "null", "-"
        }, Path.GetDirectoryName(video)!);
        var list = new List<double>();
        foreach (Match m in Regex.Matches(r.StdErr, @"pts_time:([0-9.]+)"))
            if (double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t))
                list.Add(t);
        return list;
    }

    private static string TsShort(double sec)
    {
        sec = Math.Max(0, sec);
        return $"{(int)(sec / 60):00}:{(int)(sec % 60):00}";
    }

    private static string TsSrt(double sec)
    {
        sec = Math.Max(0, sec);
        int h = (int)(sec / 3600), m = (int)(sec % 3600 / 60), s = (int)(sec % 60);
        int ms = (int)Math.Round((sec - Math.Floor(sec)) * 1000);
        if (ms >= 1000) { ms = 0; s++; }
        return $"{h:00}:{m:00}:{s:00},{ms:000}";
    }

    // ---------------- 视频简介（B 站网页 API） ----------------
    // 简介/标题/UP主/发布时间/分区是很多教程放资料链接、时间轴、参数表的地方。
    // 注意：api.bilibili.com 对裸请求返回 412，必须带 buvid3 等 cookie 才会给 200（已实测）。

    public sealed class VideoInfo
    {
        public string bvid = "", title = "", desc = "", owner = "", pubdate = "", tname = "";
        public double duration;
        public string url = "";
    }

    private static readonly HttpClient InfoHttp = CreateInfoHttp();

    private static HttpClient CreateInfoHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        h.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        h.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
        return h;
    }

    private static string Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    public static async Task<VideoInfo?> FetchVideoInfoAsync(string bvid, Action<string> log)
    {
        string url = $"https://api.bilibili.com/x/web-interface/view?bvid={Uri.EscapeDataString(bvid)}";
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Version = HttpVersion.Version20;
                req.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                req.Headers.Referrer = new Uri($"https://www.bilibili.com/video/{bvid}/");
                string uuid = Guid.NewGuid().ToString("D").ToUpper();
                string fp = Guid.NewGuid().ToString("N");
                req.Headers.TryAddWithoutValidation("Cookie",
                    $"buvid3={uuid}infoc; b_nut={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}; buvid_fp={fp}");
                using var resp = await InfoHttp.SendAsync(req);
                string body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    log($"[info] 第{attempt}次获取简介失败: HTTP {(int)resp.StatusCode}");
                    await Task.Delay(1500 * attempt);
                    continue;
                }
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (!root.TryGetProperty("code", out var codeEl) || codeEl.GetInt32() != 0)
                {
                    log($"[info] 简介接口返回异常: {body.Substring(0, Math.Min(120, body.Length))}");
                    await Task.Delay(1500 * attempt);
                    continue;
                }
                var d = root.GetProperty("data");
                string desc = Str(d, "desc");
                if (string.IsNullOrWhiteSpace(desc) && d.TryGetProperty("desc_v2", out var dv) && dv.ValueKind == JsonValueKind.Array)
                {
                    var parts = new List<string>();
                    foreach (var x in dv.EnumerateArray())
                    {
                        var t = Str(x, "raw_text");
                        if (!string.IsNullOrWhiteSpace(t)) parts.Add(t);
                    }
                    desc = string.Join("\n", parts);
                }
                long pub = d.TryGetProperty("pubdate", out var p) && p.TryGetInt64(out var pv) ? pv : 0;
                string tname = Str(d, "tname_v2");
                if (tname.Length == 0) tname = Str(d, "tname");
                var info = new VideoInfo
                {
                    bvid = bvid,
                    title = Str(d, "title"),
                    desc = desc,
                    owner = d.TryGetProperty("owner", out var o) ? Str(o, "name") : "",
                    pubdate = pub > 0 ? DateTimeOffset.FromUnixTimeSeconds(pub).ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "",
                    tname = tname,
                    duration = d.TryGetProperty("duration", out var du) && du.TryGetDouble(out var dd) ? dd : 0,
                    url = $"https://www.bilibili.com/video/{bvid}/",
                };
                log($"[info] 简介已获取: {info.title}（简介 {info.desc.Length} 字）");
                return info;
            }
            catch (Exception ex)
            {
                log($"[info] 第{attempt}次获取简介失败: {ex.Message}");
                await Task.Delay(1000 * attempt);
            }
        }
        return null;
    }

    // ---------------- 主流程 ----------------

    private static readonly char[] SentenceTerminators = { '。', '！', '？', '!', '?', '；', ';', '…' };

    private static int JsonInt(JsonElement parent, string objName, string prop, int fallback)
    {
        if (parent.TryGetProperty(objName, out var obj) && obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(prop, out var value))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n)) return n;
            if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out int s)) return s;
        }
        return fallback;
    }

    private static void AddCrispSentence(List<Sentence> list, StringBuilder sb, int startMs, int endMs)
    {
        string text = sb.ToString().Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length == 0) return;
        double start = Math.Max(0, startMs / 1000.0);
        double end = Math.Max(start + 0.2, endMs / 1000.0);
        list.Add(new Sentence
        {
            idx = list.Count,
            start = Math.Round(start, 3),
            end = Math.Round(end, 3),
            text = text,
        });
    }

    /// <summary>把 CrispASR `-ojf` 输出的词级时间戳整理为旧的 sentences.json 结构。</summary>
    private static List<Sentence> ParseCrispSentences(string asrJsonPath)
    {
        var result = new List<Sentence>();
        using var doc = JsonDocument.Parse(File.ReadAllText(asrJsonPath, Encoding.UTF8));
        var root = doc.RootElement;
        if (!root.TryGetProperty("transcription", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var tr in arr.EnumerateArray())
        {
            int trFrom = JsonInt(tr, "offsets", "from", 0);
            int trTo = JsonInt(tr, "offsets", "to", trFrom + 1);
            string trText = tr.TryGetProperty("text", out var te) ? (te.GetString() ?? "") : "";
            if (tr.TryGetProperty("words", out var words) && words.ValueKind == JsonValueKind.Array && words.GetArrayLength() > 0)
            {
                var sb = new StringBuilder();
                int segStart = -1;
                int segEnd = -1;
                foreach (var w in words.EnumerateArray())
                {
                    string wt = w.TryGetProperty("text", out var wte) ? (wte.GetString() ?? "") : "";
                    int wf = JsonInt(w, "offsets", "from", segEnd < 0 ? trFrom : segEnd);
                    int wt2 = JsonInt(w, "offsets", "to", wf);
                    if (segStart < 0) segStart = wf;
                    if (sb.Length == 0) wt = wt.TrimStart();
                    sb.Append(wt);
                    segEnd = Math.Max(wt2, segStart);
                    bool boundary = wt.IndexOfAny(SentenceTerminators) >= 0 ||
                                    (segEnd - segStart) >= 18000 ||
                                    sb.Length >= 100;
                    if (boundary)
                    {
                        AddCrispSentence(result, sb, segStart, segEnd);
                        sb.Clear();
                        segStart = -1;
                        segEnd = -1;
                    }
                }
                if (sb.Length > 0 && segStart >= 0)
                    AddCrispSentence(result, sb, segStart, segEnd);
            }
            else if (!string.IsNullOrWhiteSpace(trText))
            {
                var pieces = Regex.Split(trText, @"(?<=[。！？!?；;…])")
                    .Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
                int totalChars = Math.Max(1, pieces.Sum(p => p.Length));
                double span = Math.Max(1, trTo - trFrom);
                int cursor = trFrom;
                foreach (var piece in pieces)
                {
                    int pieceTo = cursor + (int)Math.Round(span * piece.Length / totalChars);
                    if (pieceTo <= cursor) pieceTo = cursor + 1;
                    AddCrispSentence(result, new StringBuilder(piece.Trim()), cursor, Math.Min(trTo, pieceTo));
                    cursor = pieceTo;
                }
            }
        }

        // 与旧 worker 一致：极短语气词并入下一句，避免出现只有一两个字的时间段。
        var merged = new List<Sentence>();
        for (int i = 0; i < result.Count; i++)
        {
            var s = result[i];
            if (s.text.Length < 5 && i + 1 < result.Count)
            {
                var next = result[i + 1];
                next.start = Math.Min(s.start, next.start);
                next.text = s.text + next.text;
                continue;
            }
            merged.Add(s);
        }
        for (int i = 0; i < merged.Count; i++) merged[i].idx = i;
        return merged;
    }

    /// <summary>返回 null 表示成功，否则返回失败原因。</summary>
    public static async Task<string?> RunAsync(
        AppSettings cfg, string bvid, string bundleDir, Func<List<string>> buildDownloadArgs,
        Action<string> log, Action<string> progress, bool keepVideo = false, bool replicaGuide = false,
        Func<Action<string>, Task<(string? Error, string? VideoPath)>>? downloadOverride = null,
        VideoInfo? presetInfo = null, string? sourceUrl = null)
    {
        Directory.CreateDirectory(bundleDir);
        string ffmpeg = cfg.FfmpegPath;
        if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
            return "找不到 FFmpeg。请完整解压发布包，确认 tools\\ffmpeg\\bin\\ffmpeg.exe 存在。";
        string asrExe = Path.Combine(AppContext.BaseDirectory, "asr", "crispasr.exe");
        string asrModel = Path.Combine(AppContext.BaseDirectory, "asr", "cohere-transcribe-2-nano-q4_k.gguf");
        if (!File.Exists(asrExe) || !File.Exists(asrModel))
            return "发布包不完整：缺少内置语音识别组件（asr\\crispasr.exe 或 asr\\cohere-transcribe-2-nano-q4_k.gguf）。请重新完整解压 VideoBundle-win-x64.zip，不要只复制 VideoBundle.exe。";

        // 1) 下载视频（默认用内置下载引擎；抖音等站点由调用方提供 downloadOverride）
        string video = Path.Combine(bundleDir, "video.mp4");
        if (downloadOverride != null)
        {
            progress("1/5 正在下载视频…");
            var dl = await downloadOverride(log);
            if (!string.IsNullOrWhiteSpace(dl.Error)) return dl.Error;
            if (!string.IsNullOrWhiteSpace(dl.VideoPath)) video = dl.VideoPath!;
            if (!File.Exists(video)) return "下载完成但没找到视频文件";
            log($"视频已就绪: {video} ({new FileInfo(video).Length / 1048576.90:F1} MB)");
        }
        else
        {
            progress("1/5 正在下载视频…");
            var dlArgs = buildDownloadArgs();
            log("$ " + Path.GetFileName(cfg.DownloaderPath) + " " + string.Join(" ", dlArgs));
            var r1 = await RunAsync(cfg.DownloaderPath, dlArgs, bundleDir, log);
            if (r1.ExitCode != 0) return $"下载失败（退出码 {r1.ExitCode}）";

            var mp4s = Directory.GetFiles(bundleDir, "*.mp4", SearchOption.AllDirectories)
                .OrderByDescending(f => new FileInfo(f).Length).ToList();
            if (mp4s.Count == 0) return "下载完成但没找到 mp4 文件";
            if (!string.Equals(mp4s[0], video, StringComparison.OrdinalIgnoreCase))
            {
                try { if (File.Exists(video)) File.Delete(video); File.Move(mp4s[0], video); } catch { video = mp4s[0]; }
            }
            log($"视频已就绪: {video} ({new FileInfo(video).Length / 1048576.90:F1} MB)");
        }

        // 1.5) 视频简介：标题 / UP主 / 发布时间 / 分区 / 简介原文（很多学习资料写在简介里）
        progress("1/5 正在获取视频简介…");
        VideoInfo? info = presetInfo ?? await FetchVideoInfoAsync(bvid, log);
        if (info != null && string.IsNullOrWhiteSpace(info.url) && !string.IsNullOrWhiteSpace(sourceUrl))
            info.url = sourceUrl!;
        string descText = (info?.desc ?? "").Trim();
        bool isDouyin = info?.url.Contains("douyin.com", StringComparison.OrdinalIgnoreCase) == true
                        || (sourceUrl ?? "").Contains("douyin.com", StringComparison.OrdinalIgnoreCase);
        var infoSb = new StringBuilder();
        infoSb.AppendLine("标题：" + (info?.title ?? ""));
        infoSb.AppendLine((isDouyin ? "作者：" : "UP主：") + (info?.owner ?? ""));
        infoSb.AppendLine("发布时间：" + (info?.pubdate ?? ""));
        infoSb.AppendLine((isDouyin ? "来源：" : "分区：") + (info?.tname ?? ""));
        infoSb.AppendLine("视频链接：" + (info?.url ?? sourceUrl ?? $"https://www.bilibili.com/video/{bvid}/"));
        infoSb.AppendLine("简介：");
        infoSb.AppendLine(descText.Length > 0 ? descText : "（无简介）");

        // 2) 抽音频
        progress("2/5 正在分离音频…");
        string audio = Path.Combine(bundleDir, "audio.m4a");
        var ra = await RunAsync(ffmpeg, new[] { "-y", "-v", "error", "-i", video, "-vn", "-acodec", "copy", audio }, bundleDir);
        if (ra.ExitCode != 0 || !File.Exists(audio))
        {
            ra = await RunAsync(ffmpeg, new[] { "-y", "-v", "error", "-i", video, "-vn", "-acodec", "aac", "-b:a", "128k", audio }, bundleDir);
            if (ra.ExitCode != 0 || !File.Exists(audio)) return "ffmpeg 分离音频失败: " + ra.StdErr;
        }

        // 3) 句级文字（内置 CrispASR + Cohere Transcribe 2 Nano）
        progress("3/5 正在识别旁白文字（Cohere Transcribe 2 Nano）…");
        string sentencesPath = Path.Combine(bundleDir, "sentences.json");
        if (!File.Exists(sentencesPath))
        {
            string asrPrefix = Path.Combine(bundleDir, "asr");
            string asrJson = asrPrefix + ".json";
            try { if (File.Exists(asrJson)) File.Delete(asrJson); } catch { }
            log("$ asr\\crispasr.exe --backend cohere_v2 -m asr\\cohere-transcribe-2-nano-q4_k.gguf -f audio.m4a -l zh --transcript-mode clean -ojf -of asr");
            var r3 = await RunAsync(asrExe, new[]
            {
                "--backend", "cohere_v2", "-m", asrModel, "-f", audio,
                "-l", "zh", "--transcript-mode", "clean", "-ojf", "-of", asrPrefix,
            }, bundleDir, log);
            if (r3.ExitCode != 0 || !File.Exists(asrJson))
            {
                string detail = "";
                if (!string.IsNullOrWhiteSpace(r3.StdErr))
                {
                    var lines = r3.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    detail = "\n" + string.Join("\n", lines.TakeLast(8));
                }
                return $"语音识别失败（退出码 {r3.ExitCode}）。请确认发布包中的 asr 文件夹完整，或查看日志排查。{detail}";
            }
            var crispSentences = ParseCrispSentences(asrJson);
            if (crispSentences.Count == 0) return "语音识别没有返回有效文字。";
            var jsonOpts = new JsonSerializerOptions { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            File.WriteAllText(sentencesPath, JsonSerializer.Serialize(new { sentences = crispSentences }, jsonOpts), new UTF8Encoding(false));
            log($"语音识别完成：{crispSentences.Count} 句。");
            try { File.Delete(asrJson); } catch { }
        }

        // 4) 解析句子 + 规则打分 + 抓帧
        progress("4/5 正在按规则选帧（指示代词 / 看图 / 场景切换 / 去重）…");
        List<Sentence> sentences;
        using (var doc = JsonDocument.Parse(File.ReadAllText(sentencesPath, Encoding.UTF8)))
        {
            var root = doc.RootElement;
            var arr = root.ValueKind == JsonValueKind.Array ? root : root.GetProperty("sentences");
            sentences = arr.Deserialize<List<Sentence>>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        }

        var scored = new List<Scored>();
        foreach (var s in sentences)
        {
            var (sc, hits) = ScoreText(s.text);
            scored.Add(new Scored { s = s, score = sc, hits = hits });
        }
        var cands = scored.Where(x => x.score >= Threshold).ToList();
        foreach (var c in cands)
        {
            double span = Math.Max(c.s.end - c.s.start, 0.001);
            c.t = Math.Round(c.s.start + span * Ratio, 3);
            c.isCue = true;
        }
        cands.Sort((a, b) => a.t.CompareTo(b.t));
        var cooled = new List<Scored>();
        foreach (var c in cands)
        {
            if (cooled.Count > 0 && c.t - cooled[^1].t < MinGap)
            {
                if (c.score > cooled[^1].score) cooled[^1] = c;
            }
            else cooled.Add(c);
        }

        // 先检测全部场景切换点，用「句子最晚结束 / 场景最晚时间」估算视频时长
        var scenes = new List<Scored>();
        foreach (var t in await DetectScenesAsync(ffmpeg, video, SceneThresh))
        {
            if (scenes.Count > 0 && t - scenes[^1].t < SceneMinGap) continue;
            scenes.Add(new Scored { s = new Sentence { idx = 0, start = t, end = t, text = "" }, t = Math.Round(t, 3), isScene = true });
        }
        double duration = Math.Max(
            sentences.Count > 0 ? sentences.Max(x => x.end) : 0,
            Math.Max(scenes.Count > 0 ? scenes[^1].t : 0, cooled.Count > 0 ? cooled[^1].t : 0));
        int budget = AutoBudget(duration);

        // v4 时间分层：先给 cue 候选分槽 → 场景点只填补距已选 cue 2.5s 以外的空洞（最多占预算 1/4）
        var cueKeep = Stratify(cooled, budget, duration);
        var sceneKeep = Stratify(scenes.Where(t => !cueKeep.Any(c => Math.Abs(t.t - c.t) < 2.5)).ToList(),
                                 Math.Max(1, (int)(budget * SceneBudgetRatio)), duration);
        if (sceneKeep.Count > 0)
            cueKeep = Stratify(cooled, Math.Max(1, budget - sceneKeep.Count), duration);
        var plan = cueKeep.Concat(sceneKeep).OrderBy(x => x.t).ToList();
        var chosenSet = new HashSet<Scored>(plan);
        // 在 cue/scene 分层之后补齐均匀采样点；只有预算仍有余量时才用它们覆盖空白区间。
        var uniform = new List<Scored>();
        int remaining = budget - plan.Count;
        if (duration > 0 && remaining > 0)
        {
            double step = duration / budget;
            for (int i = 0; i < budget; i++)
            {
                double t = Math.Min(duration, (i + 0.5) * step);
                if (!plan.Any(x => Math.Abs(x.t - t) < step * 0.35))
                    uniform.Add(new Scored { s = new Sentence { idx = 0, start = t, end = t, text = "" }, t = Math.Round(t, 3), score = 0 });
            }
            if (uniform.Count > remaining)
                uniform = Stratify(uniform.OrderBy(x => x.t).ToList(), remaining, duration);
        }
        // 优先保留已分层的 plan 和均匀补帧，再由未入槽的 cue 候选按分数递补；
        // kept 可能不按时间递增，因此去重时必须检查所有窗口内已保留帧，不能提前 break。
        var queue = plan.OrderBy(c => c.t)
            .Concat(uniform.OrderBy(c => c.t))
            .Concat(cooled.Where(c => !chosenSet.Contains(c)).OrderByDescending(c => c.score).ThenBy(c => c.t))
            .ToList();

        string framesDir = Path.Combine(bundleDir, "frames");
        Directory.CreateDirectory(framesDir);
        var kept = new List<Scored>();
        int skippedDup = 0;
        int frameConcurrency = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
        int frameBatch = Math.Max(8, frameConcurrency * 2);
        using (var frameGate = new SemaphoreSlim(frameConcurrency))
        {
            for (int start = 0; start < queue.Count && kept.Count < budget; start += frameBatch)
            {
                var batch = queue.Skip(start).Take(frameBatch).ToList();
                var prepared = batch.Select(async (c, n) =>
                {
                    await frameGate.WaitAsync();
                    try
                    {
                        string fn = $"f{c.s.idx:000}_{(long)Math.Round(c.t * 1000):0000000}ms.jpg";
                        string fp = Path.Combine(framesDir, fn);
                        if (!await ExtractFrameAsync(ffmpeg, video, c.t, fp)) return (c, fn, fp, ok: false, hash: 0UL);
                        return (c, fn, fp, ok: true, hash: await DhashAsync(ffmpeg, fp));
                    }
                    finally { frameGate.Release(); }
                }).ToArray();
                var preparedResults = await Task.WhenAll(prepared);
                foreach (var item in preparedResults)
                {
                    if (kept.Count >= budget || !item.ok) { try { if (File.Exists(item.fp)) File.Delete(item.fp); } catch { } continue; }
                    var c = item.c; ulong h = item.hash;
                    bool dup = false;
                    foreach (var k in kept)
                    {
                        if (Math.Abs(c.t - k.t) > DedupWindow) continue;
                        if (k.isScene) continue;
                        if (BitOperations.PopCount(h ^ k.dhash) <= DhashThresh) { dup = true; break; }
                    }
                    if (dup) { skippedDup++; try { File.Delete(item.fp); } catch { } continue; }
                    c.file = "frames/" + item.fn; c.dhash = h; c.hasHash = true;
                    kept.Add(c);
                }
            }
        }
        kept = kept.OrderBy(x => x.t).ToList();
        log($"预算={budget}（时长 {duration:0}s / 每 {AutoSecPerFrame:0}s 一帧，{MinAutoFrames}~{MaxAutoFrames}），cue候选={cooled.Count}，场景点={scenes.Count}");

        // 5) 写 bundle.md / transcript.* / manifest.json
        progress("5/5 正在切分每段音频并整理套件文件…");
        // 5.0) 每句旁白切成一段带时间码的音频：audio/seg_句号_起ms-止ms.m4a
        string clipDir = Path.Combine(bundleDir, "audio");
        Directory.CreateDirectory(clipDir);
        var clipBySent = new Dictionary<int, string>();
        var clipSpecs = sentences.Select(s =>
        {
            double st = Math.Max(0, s.start), en = Math.Max(st + 0.2, s.end);
            string fn = $"seg_{s.idx:000}_{(long)Math.Round(st * 1000):000000}-{(long)Math.Round(en * 1000):000000}ms.m4a";
            return (s.idx, st, en, fn, fp: Path.Combine(clipDir, fn));
        }).ToList();
        foreach (var c in clipSpecs.Where(x => File.Exists(x.fp))) clipBySent[c.idx] = "audio/" + c.fn;
        var missing = clipSpecs.Where(x => !File.Exists(x.fp)).ToList();
        if (missing.Count > 0)
        {
            // 每批 40 句交给一个 ffmpeg 进程：每批只解码一次 audio.m4a，同时避免句数多时命令行超长。
            const int audioBatchSize = 40;
            for (int offset = 0; offset < missing.Count; offset += audioBatchSize)
            {
                var batch = missing.Skip(offset).Take(audioBatchSize).ToList();
                var filter = new StringBuilder($"[0:a]asplit={batch.Count}");
                for (int i = 0; i < batch.Count; i++) filter.Append($"[s{i}]");
                filter.Append(';');
                for (int i = 0; i < batch.Count; i++)
                {
                    var c = batch[i];
                    filter.Append($"[s{i}]atrim=start={c.st.ToString("0.###", CultureInfo.InvariantCulture)}:end={c.en.ToString("0.###", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS[a{i}];");
                }
                var ffArgs = new List<string> { "-y", "-v", "error", "-i", audio, "-filter_complex", filter.ToString() };
                foreach (var c in batch.Select((x, i) => (x, i)))
                {
                    ffArgs.AddRange(new[] { "-map", $"[a{c.i}]", "-vn", "-c:a", "aac", "-b:a", "96k", c.x.fp });
                }
                var clipResult = await RunAsync(ffmpeg, ffArgs, bundleDir);
                if (clipResult.ExitCode != 0) log($"逐句音频切分失败（第 {offset / audioBatchSize + 1} 批）：{clipResult.StdErr.Trim()}");
                foreach (var c in batch) if (File.Exists(c.fp)) clipBySent[c.idx] = "audio/" + c.fn;
            }
        }

        // 画面归属：句子触发的帧归该句；场景切换帧归时间上最近的句子
        var framesBySent = new Dictionary<int, List<Scored>>();
        int orphan = 0;
        foreach (var k in kept)
        {
            int sid = k.isScene ? -1 : k.s.idx;
            if (sid < 0)
            {
                Sentence? best = null; double bestD = double.MaxValue;
                foreach (var s in sentences)
                {
                    double d = k.t < s.start ? s.start - k.t : (k.t > s.end ? k.t - s.end : 0);
                    if (d < bestD) { bestD = d; best = s; }
                }
                if (best != null) sid = best.idx;
            }
            if (sid < 0) { orphan++; continue; }
            if (!framesBySent.TryGetValue(sid, out var fl)) framesBySent[sid] = fl = new List<Scored>();
            fl.Add(k);
        }
        log($"每段音频 {clipBySent.Count} 段（audio/），画面归属 {kept.Count - orphan} 帧");

        var sb = new StringBuilder();
        sb.AppendLine($"# 视频解析：{bvid}{(info != null && info.title.Length > 0 ? "「" + info.title + "」" : "")}");
        sb.AppendLine();
        if (info != null)
        {
            sb.AppendLine("## 视频简介");
            sb.AppendLine();
            sb.AppendLine(infoSb.ToString().TrimEnd());
            sb.AppendLine();
        }
        sb.AppendLine($"共 {sentences.Count} 句、{kept.Count} 帧。逐句音频 audio/seg_<句号3位>_<起ms>-<止ms>ms.m4a（精确映射见 manifest.json）。");
        sb.AppendLine();
        sb.AppendLine("## 时间线（每行一句：句号 [起–止] 文字；该句要看画面时行尾附一个 `![mm:ss](frames/xxx.jpg)` 图片引用）");
        sb.AppendLine();
        foreach (var s in sentences)
        {
            var line = new StringBuilder();
            line.Append($"{s.idx:000} [{TsShort(s.start)}–{TsShort(s.end)}] {s.text}");
            if (framesBySent.TryGetValue(s.idx, out var fl))
                foreach (var k in fl.OrderBy(x => x.t))
                    line.Append($" ![{TsShort(k.t)}]({k.file})");
            sb.AppendLine(line.ToString());
        }
        File.WriteAllText(Path.Combine(bundleDir, "bundle.md"), sb.ToString(), new UTF8Encoding(false));
        var manifest = new
        {
            bvid,
            videoInfo = info == null ? null : new { info.title, info.owner, info.pubdate, info.tname, info.duration, info.url, descLength = info.desc.Length },
            framesCount = kept.Count,
            frames = kept.Select(k => new { idx = k.s.idx, time = k.t, scene = k.isScene, file = k.file }),
            sentences = sentences.Select(s => new { s.idx, audio = clipBySent.TryGetValue(s.idx, out var c) ? c : null }),
            segmentsAudioCount = clipBySent.Count,
            videoKept = keepVideo,
            algo = new { Ratio, Threshold, MinGap, DhashThresh, SceneThresh, SceneMinGap, AutoSecPerFrame, MinAutoFrames, MaxAutoFrames, budget, duration },
        };
        File.WriteAllText(Path.Combine(bundleDir, "manifest.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
            new UTF8Encoding(false));
        if (replicaGuide)
        {
            File.WriteAllText(Path.Combine(bundleDir, "复刻任务书.md"),
                BuildReplicaGuide(bvid, bundleDir, info, sentences.Count, kept.Count, clipBySent.Count),
                new UTF8Encoding(false));
            log("已生成复刻任务书（供外部 AI 使用）: 复刻任务书.md");
        }

        if (!keepVideo)
        {
            try { if (File.Exists(video)) File.Delete(video); } catch { }
        }
        try { if (File.Exists(audio)) File.Delete(audio); } catch { }
        // 清掉下载引擎和转写留下的 .tmp / 工作目录空壳，只留 audio / frames / 解析文件
        foreach (var d in Directory.GetDirectories(bundleDir))
        {
            string name = Path.GetFileName(d);
            if (name == "audio" || name == "frames") continue;
            try { Directory.Delete(d, true); } catch { }
        }
        log($"解析完成: {bundleDir}  抓帧 {kept.Count} 张（去重跳过 {skippedDup}），分段音频 {clipBySent.Count} 段，视频{(keepVideo ? "保留" : "已移除")}");
        return null;
    }

    private static string BuildReplicaGuide(string bvid, string bundleDir, VideoInfo? info, int sentenceCount, int frameCount, int clipCount)
    {
        string framesDir = Path.Combine(bundleDir, "frames");
        string audioDir = Path.Combine(bundleDir, "audio");
        string title = info != null && info.title.Length > 0 ? info.title : bvid;
        string owner = info != null && info.owner.Length > 0 ? info.owner : "（未知）";
        string srcUrl = info != null && info.url.Length > 0 ? info.url : $"https://www.bilibili.com/video/{bvid}/";
        bool isDouyinGuide = srcUrl.Contains("douyin.com", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.AppendLine("# 复刻任务书（供外部 AI 使用）");
        sb.AppendLine();
        sb.AppendLine("> 本程序不调用模型、不自动执行任务、不验证复刻结果；请将本任务书交给外部 AI 或人工执行并自行核对。");
        sb.AppendLine();
        sb.AppendLine("## 一、你的任务");
        sb.AppendLine();
        sb.AppendLine("你是一名在用户工作区里独立干活的 AI 智能体。根据这个资料文件夹里的视频解析资料，**完整复刻视频里演示的整套流程和最终产出**。作者的资料（整合包、模型、素材等）由用户另行准备，**你不要自己去下载**；如果评估后缺少对复刻很有用的资料，先请用户下载并把资料路径给你，再继续复刻。");
        sb.AppendLine();
        sb.AppendLine($"- 视频：{bvid}「{title}」");
        sb.AppendLine($"- {(isDouyinGuide ? "作者" : "UP主")}：{owner}");
        sb.AppendLine($"- 原始链接：{srcUrl}");
        sb.AppendLine($"- 源文件夹（本资料所在目录，绝对路径）：`{bundleDir}`");
        sb.AppendLine("- 工作区：你启动时的当前工作目录。**不要修改或删除源文件夹里的原始资料**，你的复刻产物放在工作区里（建议 `replica/`）；用户准备好的资料一般在 `downloads/`（若没有，先找用户要路径，不要自己下载）。");
        sb.AppendLine();
        sb.AppendLine("## 二、资料位置和用法");
        sb.AppendLine();
        sb.AppendLine($"1. **`{Path.Combine(bundleDir, "bundle.md")}`** — 主文件，先读它。顶部「## 视频简介」是作者写的简介（资料链接、网盘、提取码、模型名、参数说明通常在这里）；下面是逐句时间线：每行 `句号 [起–止] 文字`，这句话需要看的画面会以 `![mm:ss](frames/xxx.jpg)` 附在行尾。");
        sb.AppendLine($"2. **截图文件夹 `{framesDir}`** — 共 {frameCount} 张 jpg，文件名 `f<句号>_<毫秒>ms.jpg`（`f000` 表示场景帧，归属最近的一句）。**看到某行行尾带图片引用，必须立刻用看图工具打开这张图**，确认界面、软件版本、节点/菜单、参数数值、鼠标点击位置；文字只是旁白转写，参数和界面一律以截图为准。`manifest.json` 的 `frames` 数组列出每帧属于哪句、时间、文件。");
        sb.AppendLine($"3. **逐句音频 `{audioDir}`** — 共 {clipCount} 段 m4a，文件名 `seg_<句号3位>_<起ms>-<止ms>ms.m4a`，与句子一一对应。用于核对听不清或转写可疑的原话（可播放、也可用 ffmpeg 或内置语音识别重新转写）。ASR 常把专业词识别错，例如 ComfyUI→ConfUI/Configure I、Checkpoint→chip-in/CheckPond、Latent→lantern、文生图→纹身图，遇到奇怪词先看截图或听对应 seg 音频。");
        sb.AppendLine($"4. **`{Path.Combine(bundleDir, "sentences.json")}`** — 每句的 `idx / start / end / text` 原始时间轴；**`{Path.Combine(bundleDir, "manifest.json")}`** — 帧与句子的映射、每句对应的音频文件。本套件已在源文件夹保留原视频 `video.mp4`（用于按时间抽作者画面、做产物对比），可直接拿来用；若被移走，按步骤 6 重新下载。需要整段原声可按句拼接 `audio/` 分段。");
        sb.AppendLine("5. **每个节点/步骤的验证产物与作者参考：资料里不预抓** — 不只是最终产出，视频过程中每个关键节点也有产出（运行后的画面、中间图、中间文件、参数页、预览等）；需要时按步骤 6 自己从视频里按时间表定位并抽帧作为作者参考。");
        sb.AppendLine();
        sb.AppendLine("## 三、执行步骤（按顺序做）");
        sb.AppendLine();
        sb.AppendLine("1. **读简介，评估资料重要性**：列出简介里提到的资料（整合包、模型、素材、网盘链接等），逐项判断：① 复刻必需（缺了做不出来或结果对不上，如专用 Checkpoint/LoRA/模型/整合包/输入素材）；② 有用但不必需（对复刻结果影响小）；③ 无关。和 `downloads/`（或用户说明的资料目录）里已有的文件对照，标出已拿到/缺失。**如果确实很有用（①或②）的资料缺失，先停下联系用户**：说明缺什么、为什么需要、下载地址/提取码，请用户先下载；用户提供资料路径后继续复刻。只缺无关资料就记录在报告里继续。");
        sb.AppendLine("2. **通读时间线，整理流程**：从头到尾读 `bundle.md` 的时间线，遇到行尾图片就打开看。整理出：软件名称和版本、需要安装的整合包/插件/模型/素材、每一步操作顺序（打开什么、点哪里、加什么节点/选项、改什么参数、运行什么、产出什么）。把清单写进 `replica/plan.md`。");
        sb.AppendLine("3. **搭建环境**：按简介和画面里的版本使用已准备好的软件、整合包、插件、模型、输入素材；能直接用的直接用，从资料目录提取/安装。启动软件并确认界面与截图一致；**版本不同导致菜单不一致或条件缺失时，不要自己找替代操作**，按硬规则停下向用户说明。");
        sb.AppendLine("4. **按步骤复刻，逐节点验证**：从视频开头一步步做。**每完成一个关键节点/步骤，就产出该节点的验证产物**（界面截图、中间图/中间文件、运行结果、参数页、日志等）存到 `replica/交付/验证产物/步骤NN_<名称>/`，并与视频中该句的对应画面/作者参考拼成对比图，确认差异足够小（关键界面、节点连接、参数数值、产出内容一致）**才能进入下一步**；差异明显就修正并重做，直到差异足够小；如果原方案条件不允许做到，按硬规则停下向用户说明。不能确定参数时回到该句的截图和 `audio/` 音频核对，不要凭记忆猜。");
        sb.AppendLine("5. **跑出最终产出**：完成视频末尾演示的运行/生成/导出，把最终产出文件保存到工作区（建议 `replica/输出/`）。");
        string reDownload = isDouyinGuide
            ? $"用本软件重新读取并下载同一抖音链接 `{srcUrl}`（输出内容选「解析文件 + 视频」；读取失败时先在设置里登录抖音）"
            : $"用软件自带的下载组件重新下载同一视频到工作区，例如先设 `TEMP=TMP=<工作区>\\.tmp`，再运行 `<软件安装目录>\\engine\\VideoBundle.Downloader.exe https://www.bilibili.com/video/{bvid}/ -p ALL --ffmpeg-path <ffmpeg路径> --work-dir <工作区>\\download`（需要时加 `-tv` 或用户 cookie），或直接用本软件重新解析一次（输出内容选「解析文件 + 视频」）";
        sb.AppendLine($"6. **自己从视频抓作者参考（每步的中间产出 + 最终产出）**：根据 `bundle.md` 时间线，为每个关键节点/步骤和最终产出找到作者展示对应结果的时间点（以画面为准，不要只看关键词）。视频来源优先级：① 源文件夹里保留的 `video.mp4` 直接用（生成复刻任务书时默认保留视频）；② 若被移走/没有，就{reDownload}拿到 `video.mp4`；③ 简介给的成品链接且视频看不清时，按步骤 1 请用户提供成品样本。然后用 ffmpeg 按时间抽帧：`ffmpeg -y -ss <秒> -i video.mp4 -frames:v 1 -q:v 2 replica/作者产出/步骤01_<mm:ss>_<句号>.jpg`（最终产出命名 `产出_<mm:ss>_<句号>.jpg`），把每步中间产出和最终产出的作者参考都抽到 `replica/作者产出/`，记下每张对应的时间、句号、步骤号。");
        sb.AppendLine("7. **每个节点和最终产出都做产物对比图 + 对比说明**：对每个关键节点的作者参考画面与你的验证产物、以及最终产出与作者最终成品，逐项对比：文件类型与格式、数量、尺寸/分辨率、时长（视频/音频）、画面布局与文字内容、关键参数（模型/采样器/步数/CFG/seed/分辨率/帧数等）、文件大小量级。把作者画面与你的产出画面拼成左右/上下对比图（如 ffmpeg `hstack` 或 Pillow），每张标注“作者 / 我的复刻 / 步骤号 / 时间 / 句号”，节点对比存到 `replica/交付/对比图/步骤NN_对比_<mm:ss>_<句号>.jpg`，最终产出对比存 `最终产出_对比_<mm:ss>_<句号>.jpg`；并写 `replica/交付/产物对比.md` 逐项写明“一致 / 不一致 + 差异 + 原因 + 证据路径”。**每个节点的差异都必须足够小才能进入下一步**；不一致就回到对应句号/帧修正并重做，直到差异足够小，或按硬规则停下说明无法一致的客观原因。**拿不准时直接问用户**：如果自己判断不了是否合格（比如生成出来的图片风格像不像、产物里有看不清的内容、某个细节无法确认），就把对比图（或对比内容）发给用户，问用户“这样算合格吗 / 哪里不一样”；提问必须用最直白的日常说法，不要带专业词汇，默认用户是小白、什么都不懂。");
        sb.AppendLine("8. **逐项核对任务书**：写 `replica/交付/任务书核对.md`，把本任务书和视频简介里的所有要求、流程步骤、参数、关键画面逐条列出成清单，每条标注 ✅完成 / ❌未完成 / ⚠️有差异，写明每个节点对比是否通过（差异是否足够小），并附证据路径（命令/截图/文件/日志）。不许漏项、不许笼统写“已完成”。");
        sb.AppendLine("9. **内容总结**：写 `replica/交付/内容总结.md`：视频内容概括、复刻做了什么、用到的资料与路径、最终产出位置、与作者的差异及原因、未成功/受阻的点（写明具体错误）。");
        sb.AppendLine("10. **交付项目的用法**：如果本次复刻部署出了可运行的项目/软件/工作流，写 `replica/交付/使用说明.md`：怎么启动、前置条件/依赖、输入输出目录、关键参数、操作步骤、已知问题；**没有部署好的项目就省略这个文件**。");
        sb.AppendLine();
        sb.AppendLine("## 四、硬规则");
        sb.AppendLine();
        sb.AppendLine("- **不擅自省略**：视频里演示的每一步流程、操作、参数、素材都要完整执行，不能跳过、删减或简化。");
        sb.AppendLine("- **不添加视频中没有的流程**：不要自行增加步骤、工具、插件、参数或产出。");
        sb.AppendLine("- **不擅自找替代方案**：当原方案的条件或内容缺失（软件/插件/模型/素材/功能/界面/链接/账号等）时，不要自己用别的办法替换或绕过。如果确实必须替代才能继续，**停下来向用户说明：当前情况、原因（缺什么/为什么原方案走不通）、可选解决方案**，等用户确认后再继续；未得到确认不要执行替代方案。");
        sb.AppendLine("- 不许跳过任何带图片引用的句子；每张引用图都要打开看过。");
        sb.AppendLine("- 画面与转写文字冲突时，以画面（截图）为准，用 `audio/` 对应段核对原话。");
        sb.AppendLine("- 资料（整合包、模型、素材等）由用户准备，**智能体不要自行下载**；评估后认为对复刻很有用但缺失的资料，必须请用户先下载并把资料路径提供给你，拿到路径后再继续复刻；不要编造已拿到。");
        sb.AppendLine("- **拿不准就问用户，用小白听得懂的话**：自己捏不准是否合格时（例如图像风格、产物有看不清的内容、细节无法确认），必须把对比图或对比内容发给用户确认是否合格；问题里不要带专业词汇，默认用户什么都不懂，用最直白的日常话说明哪里不一样、请用户判断。");
        sb.AppendLine("- **中间产出也要交付和对照**：每个关键节点的验证产物必须保留在 `replica/交付/验证产物/`，并与作者对应画面拼对比图；差异足够小才能进入下一步，不达标就重做。不能只对比最终产出。");
        sb.AppendLine("- 最终交付物放在 `replica/交付/`：① `任务书核对.md`（逐项核对，不漏项，含每个节点的验证结论）；② `验证产物/`（每个关键节点的中间产物）+ `对比图/`（每步中间产出和最终产出的对比图）+ `产物对比.md`；③ `内容总结.md`；④ `使用说明.md`（仅当部署了可运行项目时，没有可不要）。必须自己从视频按时间线抓 `replica/作者产出/`（每步中间产出 + 最终产出）做对比，不能只写“已复刻成功”；视频里看不清或只有成品链接时，向用户要成品样本。");
        sb.AppendLine("- 原始资料目录只读；不要改动 `bundle.md`、`frames/`、`audio/`、`manifest.json`、`sentences.json`。");
        sb.AppendLine("- 所有关键操作都要留下可验证的痕迹（命令/截图/日志/输出文件），最终报告里的路径必须真实存在。");
        return sb.ToString();
    }
}
