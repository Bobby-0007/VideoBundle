using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VideoBundle;

public sealed class AppSettings
{
    public string DownloaderPath { get; set; } = ""; public string FfmpegPath { get; set; } = ""; public string Mp4BoxPath { get; set; } = ""; public string Aria2cPath { get; set; } = ""; public string OutDir { get; set; } = ""; public string WorkDir { get; set; } = ""; public string ConfigFile { get; set; } = "";
    public string UserName { get; set; } = ""; public string Cookie { get; set; } = ""; public string Token { get; set; } = ""; public string UserAgent { get; set; } = ""; public string Language { get; set; } = "";
    public string DouyinCookie { get; set; } = "";
    public string FilePattern { get; set; } = ""; public string MultiFilePattern { get; set; } = "";
    public string UposHost { get; set; } = ""; public string Host { get; set; } = ""; public string EpHost { get; set; } = ""; public string Area { get; set; } = ""; public string DelayPerPage { get; set; } = ""; public string Aria2cArgs { get; set; } = "";
    public bool UseAria2 { get; set; } public bool UseMp4Box { get; set; } public bool SkipMux { get; set; } public bool SkipSubtitle { get; set; } public bool SkipCover { get; set; } public bool DownloadDanmaku { get; set; } public bool VideoAscending { get; set; } public bool AudioAscending { get; set; } public bool AllowPcdn { get; set; } public bool ShowAll { get; set; } public bool HideStreams { get; set; } public bool Debug { get; set; } public bool Interactive { get; set; } public bool SaveArchives { get; set; }
    public string QualityTag { get; set; } = ""; public string EncodingTag { get; set; } = "";
}

public static class SettingsStore
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VideoBundle");
    public static readonly string FilePath = Path.Combine(Dir, "settings.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static string LastError { get; private set; } = "";
    public static AppSettings CreateDefault() { var s = new AppSettings { DownloaderPath = ProbeDownloader(), FfmpegPath = FindBesideApp("ffmpeg.exe") ?? FindOnPath("ffmpeg.exe") ?? "", OutDir = DefaultOutDir() }; return s; }
    public static AppSettings Load() => Load(FilePath);
    public static AppSettings Load(string path)
    {
        LastError = "";
        AppSettings s;
        try { s = File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOpts) ?? CreateDefault() : CreateDefault(); }
        catch (Exception ex) { LastError = $"读取设置失败，已使用默认值：{ex.Message}"; s = CreateDefault(); }
        s.Cookie = Decrypt(s.Cookie, "Cookie"); s.DouyinCookie = Decrypt(s.DouyinCookie, "DouyinCookie"); s.Token = Decrypt(s.Token, "Token");
        if (string.IsNullOrWhiteSpace(s.DownloaderPath) || !File.Exists(s.DownloaderPath)) s.DownloaderPath = ProbeDownloader();
        if (string.IsNullOrWhiteSpace(s.FfmpegPath) || !File.Exists(s.FfmpegPath)) s.FfmpegPath = FindBesideApp("ffmpeg.exe") ?? FindOnPath("ffmpeg.exe") ?? "";
        if (string.IsNullOrWhiteSpace(s.OutDir)) s.OutDir = DefaultOutDir(); return s;
    }
    public static void Save(AppSettings s) => Save(s, FilePath);
    public static void Save(AppSettings s, string path)
    {
        try { var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s, JsonOpts), JsonOpts) ?? new AppSettings(); copy.Cookie = Encrypt(s.Cookie); copy.DouyinCookie = Encrypt(s.DouyinCookie); copy.Token = Encrypt(s.Token); var dir = Path.GetDirectoryName(path); if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir); File.WriteAllText(path, JsonSerializer.Serialize(copy, JsonOpts)); LastError = ""; }
        catch (Exception ex) { LastError = ex.Message; }
    }
    private static string Encrypt(string value) { if (string.IsNullOrEmpty(value) || value.StartsWith("dpapi:", StringComparison.Ordinal)) return value; return "dpapi:" + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser)); }
    private static string Decrypt(string value, string name) { if (string.IsNullOrEmpty(value) || !value.StartsWith("dpapi:", StringComparison.Ordinal)) return value; try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value[6..]), null, DataProtectionScope.CurrentUser)); } catch { LastError = $"无法解密{name}，已清空该字段"; return ""; } }
    public static string DefaultOutDir() { var v = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos); if (string.IsNullOrWhiteSpace(v)) v = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); return Path.Combine(v, "VideoBundle"); }
    private static string? FindOnPath(string f) { foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) { try { var c = Path.Combine(d.Trim().Trim('"'), f); if (File.Exists(c)) return c; } catch { } } return null; }
    private static string? FindBesideApp(string f) { var b = AppContext.BaseDirectory; foreach (var c in new[] { Path.Combine(b, f), Path.Combine(b, "tools", "ffmpeg", "bin", f), Path.Combine(b, "tools", f) }) if (File.Exists(c)) return c; return null; }
    private static string ProbeDownloader() { var b = AppContext.BaseDirectory; foreach (var c in new[] { Path.Combine(b, "engine", "VideoBundle.Downloader.exe"), Path.Combine(b, "VideoBundle.Downloader.exe") }) if (File.Exists(c)) return c; return ""; }
}
