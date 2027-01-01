using System.IO;
using System.Text;
using System.Windows;

namespace VideoBundle;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        // 命令行模式：VideoBundle.exe bundle <视频链接> [输出目录]
        // 不弹窗，直接生成 AI 图文套件，完成后退出；退出码 0 成功 / 1 失败。
        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "bundle", StringComparison.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = 1;
            string url = e.Args[1];
            var cfg = SettingsStore.Load();
            string outDir = e.Args.Length >= 3 && e.Args[2].Trim().Length > 0 ? e.Args[2] : SettingsStore.DefaultOutDir();
            DouyinMedia? dy = null;
            if (Douyin.IsDouyinInput(url))
            {
                try
                {
                    dy = await Douyin.FetchAsync(url, cfg.DouyinCookie, null, CancellationToken.None);
                    if (dy.IsImagePost) throw new InvalidOperationException("这是抖音图文作品，目前只支持视频作品");
                }
                catch (Exception ex)
                {
                    try
                    {
                        Directory.CreateDirectory(outDir);
                        File.AppendAllText(Path.Combine(outDir, "douyin_cli_error.log"),
                            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {url}\n{ex}\n", new UTF8Encoding(false));
                    }
                    catch { }
                    Shutdown(1);
                    return;
                }
            }
            if (dy == null) url = await BilibiliUrl.ResolveAsync(url);
            var m = System.Text.RegularExpressions.Regex.Match(url, @"BV[0-9A-Za-z]{10}");
            string bvid = dy != null ? "DY" + dy.Id : (m.Success ? m.Value : ("v" + DateTime.Now.ToString("yyyyMMdd_HHmmss")));
            string bundleDir = Path.Combine(outDir, "AI套件_" + bvid);
            try
            {
                Directory.CreateDirectory(bundleDir);
                var logSb = new StringBuilder();
                var logPath = Path.Combine(bundleDir, "build.log");
                Action<string> log = line => { lock (logSb) { logSb.AppendLine(line); try { File.WriteAllText(logPath, logSb.ToString(), new UTF8Encoding(false)); } catch { } } };
                List<string> BuildArgs()
                {
                    var a = new List<string> { url };
                    if (!string.IsNullOrWhiteSpace(cfg.FfmpegPath)) { a.Add("--ffmpeg-path"); a.Add(cfg.FfmpegPath); }
                    if (!string.IsNullOrWhiteSpace(cfg.Cookie)) { a.Add("-c"); a.Add(cfg.Cookie.Replace("\r", "").Replace("\n", "")); }
                    if (!string.IsNullOrWhiteSpace(cfg.Token)) { a.Add("--token"); a.Add(cfg.Token); }
                    if (!string.IsNullOrWhiteSpace(cfg.UserAgent)) { a.Add("-ua"); a.Add(cfg.UserAgent); }
                    if (!string.IsNullOrWhiteSpace(cfg.FilePattern)) { a.Add("-F"); a.Add(cfg.FilePattern); }
                    if (!string.IsNullOrWhiteSpace(cfg.UposHost)) { a.Add("--upos-host"); a.Add(cfg.UposHost); }
                    else { a.Add("--allow-pcdn"); a.Add("--force-replace-host"); a.Add("false"); }
                    return a;
                }
                Func<Action<string>, Task<(string? Error, string? VideoPath)>>? dlOverride = null;
                BundleBuilder.VideoInfo? presetInfo = null;
                string? sourceUrl = null;
                if (dy != null)
                {
                    sourceUrl = dy.ShareUrl;
                    presetInfo = new BundleBuilder.VideoInfo
                    {
                        bvid = bvid,
                        title = dy.Title,
                        desc = dy.Desc,
                        owner = dy.Author,
                        pubdate = "",
                        tname = "抖音",
                        duration = dy.Duration,
                        url = dy.ShareUrl
                    };
                    dlOverride = async lg =>
                    {
                        try
                        {
                            string dest = Path.Combine(bundleDir, "video.mp4");
                            await Douyin.DownloadAsync(dy, dest, cfg.DouyinCookie, lg, null, 0, CancellationToken.None);
                            return (null, dest);
                        }
                        catch (Exception ex) { return (ex.Message, null); }
                    };
                }
                bool guide = e.Args.Any(a => string.Equals(a, "--guide", StringComparison.OrdinalIgnoreCase));
                string? err = await BundleBuilder.RunAsync(cfg, bvid, bundleDir, BuildArgs,
                    log, _ => { }, guide, guide, dlOverride, presetInfo, sourceUrl);
                File.AppendAllText(logPath, err == null ? "\nBUNDLE_OK\n" : $"\nBUNDLE_FAIL: {err}\n", new UTF8Encoding(false));
                code = err == null ? 0 : 1;
            }
            catch (Exception ex)
            {
                try { File.AppendAllText(Path.Combine(bundleDir, "build.log"), "\nEX: " + ex + "\n", new UTF8Encoding(false)); } catch { }
                code = 1;
            }
            Shutdown(code);
            return;
        }
        base.OnStartup(e);
    }
}
