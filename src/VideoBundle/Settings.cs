using System.IO;
using System.Text.Json;

namespace VideoBundle;

public sealed class AppSettings
{
    // Paths
    public string DownloaderPath { get; set; } = "";
    public string FfmpegPath { get; set; } = "";
    public string Mp4BoxPath { get; set; } = "";
    public string Aria2cPath { get; set; } = "";
    public string OutDir { get; set; } = "";
    public string WorkDir { get; set; } = "";
    public string ConfigFile { get; set; } = "";

    // Identity
    public string UserName { get; set; } = "";
    public string Cookie { get; set; } = "";
    public string Token { get; set; } = "";
    public string UserAgent { get; set; } = "";
    public string Language { get; set; } = "";

    // 抖音登录信息（Edge 扫码后保存的 Cookie）
    public string DouyinCookie { get; set; } = "";

    // Naming
    public string FilePattern { get; set; } = "";
    public string MultiFilePattern { get; set; } = "";

    // Network
    public string UposHost { get; set; } = "";
    public string Host { get; set; } = "";
    public string EpHost { get; set; } = "";
    public string Area { get; set; } = "";
    public string DelayPerPage { get; set; } = "";
    public string Aria2cArgs { get; set; } = "";

    // Flags
    public bool UseAria2 { get; set; }
    public bool UseMp4Box { get; set; }
    public bool SkipMux { get; set; }
    public bool SkipSubtitle { get; set; }
    public bool SkipCover { get; set; }
    public bool DownloadDanmaku { get; set; }
    public bool VideoAscending { get; set; }
    public bool AudioAscending { get; set; }
    public bool AllowPcdn { get; set; }
    public bool ShowAll { get; set; }
    public bool HideStreams { get; set; }
    public bool Debug { get; set; }
    public bool Interactive { get; set; }
    public bool SaveArchives { get; set; }

    // Remembered UI state
    public string QualityTag { get; set; } = "";
    public string EncodingTag { get; set; } = "";
}

public static class SettingsStore
{
    public static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VideoBundle");
    public static readonly string FilePath = Path.Combine(Dir, "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static AppSettings CreateDefault()
    {
        var s = new AppSettings();
        s.DownloaderPath = ProbeDownloader();
        s.FfmpegPath = FindBesideApp("ffmpeg.exe") ?? FindOnPath("ffmpeg.exe") ?? "";
        s.OutDir = DefaultOutDir();
        return s;
    }

    public static AppSettings Load()
    {
        AppSettings s;
        try
        {
            if (File.Exists(FilePath))
                s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOpts) ?? CreateDefault();
            else
                s = CreateDefault();
        }
        catch
        {
            s = CreateDefault();
        }

        if (string.IsNullOrWhiteSpace(s.DownloaderPath) || !File.Exists(s.DownloaderPath))
            s.DownloaderPath = ProbeDownloader();
        // Prefer the release-bundled executable before falling back to PATH.
        if (string.IsNullOrWhiteSpace(s.FfmpegPath) || !File.Exists(s.FfmpegPath))
            s.FfmpegPath = FindBesideApp("ffmpeg.exe") ?? FindOnPath("ffmpeg.exe") ?? "";
        if (string.IsNullOrWhiteSpace(s.OutDir))
            s.OutDir = DefaultOutDir();
        return s;
    }

    public static string LastError { get; private set; } = "";

    public static void Save(AppSettings s)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s, JsonOpts));
            LastError = "";
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    public static string DefaultOutDir()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrWhiteSpace(videos)) videos = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(videos, "VideoBundle");
    }

    private static string? FindOnPath(string fileName)
    {
        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim().Trim('"'), fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    private static string? FindBesideApp(string fileName)
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, fileName),
            Path.Combine(baseDir, "tools", "ffmpeg", "bin", fileName),
            Path.Combine(baseDir, "tools", fileName)
        };
        foreach (string candidate in candidates)
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    private static string ProbeDownloader()
    {
        var cands = new List<string>();
        string baseDir = AppContext.BaseDirectory;
        cands.Add(Path.Combine(baseDir, "engine", "VideoBundle.Downloader.exe"));
        cands.Add(Path.Combine(baseDir, "VideoBundle.Downloader.exe"));
        var d = new DirectoryInfo(baseDir);
        for (int i = 0; i < 8 && d != null; i++, d = d.Parent)
            cands.Add(Path.Combine(d.FullName, "engine", "VideoBundle.Downloader.exe"));
        foreach (var c in cands)
            if (File.Exists(c)) return c;
        return "";
    }
}
