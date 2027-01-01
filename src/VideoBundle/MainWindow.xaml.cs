using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using QRCoder;

namespace VideoBundle;

public partial class MainWindow : Window
{
    private AppSettings _settings = new();
    private readonly List<string> _logLines = new();
    private readonly ObservableCollection<LogEntry> _logView = new();
    private List<string> _lastLines = new();
    private Process? _proc;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _qrCts;
    private CancellationTokenSource? _douyinLoginCts;
    private bool _douyinLogging;
    private DouyinMedia? _douyinMedia;
    private bool _busy;
    private bool _settingsOpen;
    private List<PageRow> _pages = new();
    private readonly HashSet<int> _selectedPages = new();
    private bool _multiPage;
    private string _parsedUrl = "";
    private bool _canceled;
    private double _opBase, _opSpan = 100, _stageBase, _stageNext = 100;

    public MainWindow()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        InitializeComponent();
        LogList.ItemsSource = _logView;
        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.Text) || e.Data.GetDataPresent(DataFormats.UnicodeText)
                ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            string? txt = (e.Data.GetData(DataFormats.UnicodeText) as string) ?? (e.Data.GetData(DataFormats.Text) as string);
            if (string.IsNullOrWhiteSpace(txt)) return;
            UrlBox.Text = txt.Trim();
            StatusText.Text = "链接已拖入 · 点「读取」先识别视频信息";
            e.Handled = true;
        };
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(MinWidth, wa.Width - 32));
        Height = Math.Min(Height, Math.Max(MinHeight, wa.Height - 32));
        _settings = SettingsStore.Load();
        LoadSettingsToUi();
        UpdateOutModeUi();
        Loaded += async (_, _) =>
        {
            if (_settings.Cookie.Contains("SESSDATA=", StringComparison.Ordinal) && _settings.UserName.Length == 0)
                await RefreshLoginAsync();
        };
        StateChanged += (_, _) =>
        {
            MaxBtn.Content = WindowState == System.Windows.WindowState.Maximized ? "\uE924" : "\uE922";
        };
    }

    // ============================== Settings I/O ==============================

    private void LoadSettingsToUi()
    {
        DownloaderPathBox.Text = _settings.DownloaderPath;
        FfmpegBox.Text = _settings.FfmpegPath;
        Mp4BoxPathBox.Text = _settings.Mp4BoxPath;
        Aria2cBox.Text = _settings.Aria2cPath;
        WorkDirBox.Text = _settings.WorkDir;
        ConfigFileBox.Text = _settings.ConfigFile;
        CookieBox.Text = _settings.Cookie;
        TokenBox.Text = _settings.Token;
        UaBox.Text = _settings.UserAgent;
        LangBox.Text = _settings.Language;
        FilePatternBox.Text = _settings.FilePattern;
        MultiPatternBox.Text = _settings.MultiFilePattern;
        UposHostBox.Text = _settings.UposHost;
        HostBox.Text = _settings.Host;
        EpHostBox.Text = _settings.EpHost;
        AreaBox.Text = _settings.Area;
        DelayBox.Text = _settings.DelayPerPage;
        Aria2cArgsBox.Text = _settings.Aria2cArgs;

        SwUseAria2.IsChecked = _settings.UseAria2;
        SwUseMp4Box.IsChecked = _settings.UseMp4Box;
        SwSkipMux.IsChecked = _settings.SkipMux;
        SwSkipSubtitle.IsChecked = _settings.SkipSubtitle;
        SwSkipCover.IsChecked = _settings.SkipCover;
        SwDownloadDanmaku.IsChecked = _settings.DownloadDanmaku;
        SwVideoAsc.IsChecked = _settings.VideoAscending;
        SwAudioAsc.IsChecked = _settings.AudioAscending;
        SwAllowPcdn.IsChecked = _settings.AllowPcdn;
        SwShowAll.IsChecked = _settings.ShowAll;
        SwHideStreams.IsChecked = _settings.HideStreams;
        SwDebug.IsChecked = _settings.Debug;
        SwInteractive.IsChecked = _settings.Interactive;
        SwSaveArchives.IsChecked = _settings.SaveArchives;

        SelectComboByTag(QualityBox, _settings.QualityTag);
        SelectComboByTag(EncodingBox, _settings.EncodingTag);
        OutDirBox.Text = _settings.OutDir;
        UserBox.Text = _settings.UserName;
        DouyinCookieBox.Text = _settings.DouyinCookie;
        UpdateLoginStatus();
        UpdateDouyinLoginStatus();
    }

    private static void SelectComboByTag(ComboBox box, string tag)
    {
        for (int i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is ComboBoxItem it && (it.Tag as string ?? "") == (tag ?? ""))
            {
                box.SelectedIndex = i;
                return;
            }
        }
        box.SelectedIndex = 0;
    }

    private static string SelectedTag(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void SyncSettingsFromUi()
    {
        _settings.DownloaderPath = DownloaderPathBox.Text.Trim();
        _settings.FfmpegPath = FfmpegBox.Text.Trim();
        _settings.Mp4BoxPath = Mp4BoxPathBox.Text.Trim();
        _settings.Aria2cPath = Aria2cBox.Text.Trim();
        _settings.WorkDir = WorkDirBox.Text.Trim();
        _settings.ConfigFile = ConfigFileBox.Text.Trim();
        _settings.Cookie = CookieBox.Text;
        _settings.Token = TokenBox.Text.Trim();
        _settings.UserAgent = UaBox.Text.Trim();
        _settings.Language = LangBox.Text.Trim();
        _settings.FilePattern = FilePatternBox.Text.Trim();
        _settings.MultiFilePattern = MultiPatternBox.Text.Trim();
        _settings.UposHost = UposHostBox.Text.Trim();
        _settings.Host = HostBox.Text.Trim();
        _settings.EpHost = EpHostBox.Text.Trim();
        _settings.Area = AreaBox.Text.Trim();
        _settings.DelayPerPage = DelayBox.Text.Trim();
        _settings.Aria2cArgs = Aria2cArgsBox.Text.Trim();
        _settings.OutDir = OutDirBox.Text.Trim();
        _settings.UserName = UserBox.Text.Trim();
        _settings.DouyinCookie = DouyinCookieBox.Text.Trim();
        _settings.QualityTag = SelectedTag(QualityBox);
        _settings.EncodingTag = SelectedTag(EncodingBox);

        _settings.UseAria2 = SwUseAria2.IsChecked == true;
        _settings.UseMp4Box = SwUseMp4Box.IsChecked == true;
        _settings.SkipMux = SwSkipMux.IsChecked == true;
        _settings.SkipSubtitle = SwSkipSubtitle.IsChecked == true;
        _settings.SkipCover = SwSkipCover.IsChecked == true;
        _settings.DownloadDanmaku = SwDownloadDanmaku.IsChecked == true;
        _settings.VideoAscending = SwVideoAsc.IsChecked == true;
        _settings.AudioAscending = SwAudioAsc.IsChecked == true;
        _settings.AllowPcdn = SwAllowPcdn.IsChecked == true;
        _settings.ShowAll = SwShowAll.IsChecked == true;
        _settings.HideStreams = SwHideStreams.IsChecked == true;
        _settings.Debug = SwDebug.IsChecked == true;
        _settings.Interactive = SwInteractive.IsChecked == true;
        _settings.SaveArchives = SwSaveArchives.IsChecked == true;
    }

    // ============================== Command line ==============================

    private static string OneLine(string? s) =>
        Regex.Replace(s ?? "", @"[\r\n\t]+", " ").Trim();

    private List<string> BuildArgs(string url, bool infoOnly, string? pageOverride = null)
    {
        var a = new List<string> { url };
        if (ModeTv.IsChecked == true) a.Add("-tv");
        else if (ModeApp.IsChecked == true) a.Add("-app");
        else if (ModeIntl.IsChecked == true) a.Add("-intl");

        if (infoOnly)
        {
            a.Add("--only-show-info");
            a.Add("--show-all");
        }
        else
        {
            string q = SelectedTag(QualityBox);
            if (q.Length > 0) { a.Add("-q"); a.Add(q); }
            string e = SelectedTag(EncodingBox);
            if (e.Length > 0) { a.Add("-e"); a.Add(e); }
        }

        string page = infoOnly ? "ALL" : (pageOverride ?? CurrentPageArg());
        if (page.Length > 0) { a.Add("-p"); a.Add(page); }

        string cookie = OneLine(_settings.Cookie);
        if (cookie.Length > 0) { a.Add("-c"); a.Add(cookie); }
        if (_settings.Token.Length > 0) { a.Add("--token"); a.Add(_settings.Token); }
        if (_settings.UserAgent.Length > 0) { a.Add("-ua"); a.Add(_settings.UserAgent); }
        if (_settings.FfmpegPath.Length > 0) { a.Add("--ffmpeg-path"); a.Add(_settings.FfmpegPath); }
        if (_settings.Mp4BoxPath.Length > 0) { a.Add("--mp4box-path"); a.Add(_settings.Mp4BoxPath); }
        if (_settings.Aria2cPath.Length > 0) { a.Add("--aria2c-path"); a.Add(_settings.Aria2cPath); }
        if (_settings.ConfigFile.Length > 0) { a.Add("--config-file"); a.Add(_settings.ConfigFile); }
        if (_settings.FilePattern.Length > 0) { a.Add("-F"); a.Add(_settings.FilePattern); }
        if (_settings.MultiFilePattern.Length > 0) { a.Add("-M"); a.Add(_settings.MultiFilePattern); }
        if (_settings.Language.Length > 0) { a.Add("--language"); a.Add(_settings.Language); }
        if (_settings.Aria2cArgs.Length > 0) { a.Add("--aria2c-args"); a.Add(_settings.Aria2cArgs); }
        if (_settings.UposHost.Length > 0) { a.Add("--upos-host"); a.Add(_settings.UposHost); }
        else
        {
            // Bilibili 的签名直链绑定下发 host；换到 upos 镜像会 403，必须保留原始 PCDN 地址。
            a.Add("--allow-pcdn");
            a.Add("--force-replace-host");
            a.Add("false");
        }
        if (_settings.Host.Length > 0) { a.Add("--host"); a.Add(_settings.Host); }
        if (_settings.EpHost.Length > 0) { a.Add("--ep-host"); a.Add(_settings.EpHost); }
        if (_settings.Area.Length > 0) { a.Add("--area"); a.Add(_settings.Area); }
        if (_settings.DelayPerPage.Length > 0) { a.Add("--delay-per-page"); a.Add(_settings.DelayPerPage); }

        if (_settings.UseMp4Box) a.Add("--use-mp4box");
        if (_settings.UseAria2) a.Add("-aria2");
        if (!infoOnly && _settings.HideStreams) a.Add("-hs");
        if (_settings.SkipMux) a.Add("--skip-mux");
        if (_settings.SkipSubtitle) a.Add("--skip-subtitle");
        if (_settings.SkipCover) a.Add("--skip-cover");
        if (_settings.DownloadDanmaku) a.Add("-dd");
        if (_settings.VideoAscending) a.Add("--video-ascending");
        if (_settings.AudioAscending) a.Add("--audio-ascending");
        if (_settings.ShowAll && !infoOnly) a.Add("--show-all");
        if (_settings.Debug) a.Add("--debug");
        if (_settings.Interactive) a.Add("-ia");
        if (_settings.SaveArchives) a.Add("--save-archives-to-file");

        return a;
    }

    private static string QuoteArg(string s) =>
        s.Length == 0 || s.Contains(' ') || s.Contains('"') ? "\"" + s.Replace("\"", "\\\"") + "\"" : s;

    // ============================== Process runner ==============================

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ParseBtn.IsEnabled = !busy;
        DownloadBtn.IsEnabled = !busy;
        StopBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task<int> RunProcessAsync(List<string> args, string workDir, string exe)
    {
        _cts = new CancellationTokenSource();
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.GetEncoding(936),
            StandardErrorEncoding = Encoding.GetEncoding(936),
        };
        foreach (var s in args) psi.ArgumentList.Add(s);
        // 下载组件需要能在 %TEMP% 下建自己的目录；把临时目录指到输出目录下的 .tmp，避免系统 Temp 权限问题
        try
        {
            string tmp = Path.Combine(workDir, ".tmp");
            Directory.CreateDirectory(tmp);
            psi.Environment["TEMP"] = tmp;
            psi.Environment["TMP"] = tmp;
        }
        catch { }

        var proc = new Process { StartInfo = psi };
        _proc = proc;
        proc.Start();

        var lines = new List<string>();
        var gate = new object();

        async Task Pump(StreamReader reader)
        {
            var buf = new char[2048];
            var sb = new StringBuilder();
            while (true)
            {
                int n;
                try { n = await reader.ReadAsync(buf.AsMemory(0, buf.Length), _cts.Token); }
                catch { break; }
                if (n <= 0) break;
                for (int i = 0; i < n; i++)
                {
                    char c = buf[i];
                    if (c == '\r' || c == '\n')
                    {
                        if (sb.Length > 0)
                        {
                            string line = sb.ToString();
                            sb.Clear();
                            lock (gate) lines.Add(line);
                            AppendLog(line);
                        }
                    }
                    else sb.Append(c);
                }
            }
            if (sb.Length > 0)
            {
                string line = sb.ToString();
                lock (gate) lines.Add(line);
                AppendLog(line);
            }
        }

        var t1 = Pump(proc.StandardOutput);
        var t2 = Pump(proc.StandardError);
        await Task.WhenAll(t1, t2);
        try { await proc.WaitForExitAsync(); } catch { }
        _lastLines = lines;
        _proc = null;
        _cts?.Dispose();
        _cts = null;
        return proc.HasExited ? proc.ExitCode : -1;
    }

    // ============================== Log & Progress ==============================

    private static readonly Regex PercentRx = new(@"(\d{1,3}(?:\.\d+)?)\s*%", RegexOptions.Compiled);

    private static bool IsProgressLine(string s) => s.Contains('%') && s.Length < 200;

    private void SetStageProgress(double p)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(() => SetStageProgress(p)); return; }
        p = Math.Clamp(p, 0, 100);
        double overall = Math.Clamp(_opBase + _opSpan * p / 100.0, 0, 100);
        ProgressBarCtl.Value = overall;
        ProgressText.Text = $"{Math.Round(overall):0}%";
    }

    private void SetStageRange(double from, double to, double value)
    {
        _stageBase = from;
        _stageNext = to;
        SetStageProgress(value);
    }

    private void BeginProgress(double opBase = 0, double opSpan = 100)
    {
        _opBase = opBase;
        _opSpan = opSpan;
        _stageBase = 0;
        _stageNext = 100;
        SetStageProgress(0);
    }

    private void AppendLog(string line)
    {
        line = line.TrimEnd();
        if (line.Length == 0) return;
        if (line.Contains("BBDown version", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("nilaoda/BBDown", StringComparison.OrdinalIgnoreCase)) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => AppendLog(line));
            return;
        }
        _logLines.Add(line);
        if (_logLines.Count > 1500)
            _logLines.RemoveRange(0, _logLines.Count - 1500);
        StatusText.Text = line;
        var pctMatch = PercentRx.Match(line);
        if (pctMatch.Success && double.TryParse(pctMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pct))
            SetStageProgress(_stageBase + (_stageNext - _stageBase) * Math.Clamp(pct, 0, 100) / 100.0);
        AppendLogView(line, pctMatch);
    }

    /// <summary>
    /// Shows every log line in the panel under the progress bar. Lines that contain a
    /// percentage get their own small progress bar; consecutive updates of the same
    /// step (e.g. "模型 下载中 12%" -> "... 13%") reuse one row instead of flooding it.
    /// </summary>
    private void AppendLogView(string line, Match pctMatch)
    {
        if (LogList == null) return;
        double? pct = null;
        string key = "";
        if (pctMatch.Success)
        {
            key = Regex.Replace(line.Substring(0, pctMatch.Index), @"[\d.,]+", "#").Trim();
            if (double.TryParse(pctMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double p))
                pct = Math.Clamp(p, 0, 100);
        }

        LogEntry? entry = null;
        if (pct.HasValue && key.Length > 0 && _logView.Count > 0 && _logView[^1].HasBar && _logView[^1].ProgressKey == key)
            entry = _logView[^1];

        if (entry != null)
        {
            entry.Text = line;
            entry.Progress = pct!.Value;
        }
        else
        {
            entry = new LogEntry { Text = line, ProgressKey = key, HasBar = pct.HasValue, Progress = pct ?? 0 };
            _logView.Add(entry);
            while (_logView.Count > 200) _logView.RemoveAt(0);
        }

        LogPanel.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { LogScroll.ScrollToEnd(); } catch { }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void UpdateBundleProgress(string s, int? pageArg)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(() => UpdateBundleProgress(s, pageArg)); return; }
        StatusText.Text = pageArg.HasValue ? $"P{pageArg} {s}" : s;
        var m = Regex.Match(s, @"^(\d+)/5");
        if (!m.Success) return;
        int n = int.Parse(m.Groups[1].Value);
        switch (n)
        {
            case 1:
                if (s.Contains("下载")) SetStageRange(0, 18, 0);
                else SetStageRange(18, 24, 18);
                break;
            case 2: SetStageRange(24, 32, 24); break;
            case 3: SetStageRange(32, 58, 32); break;
            case 4: SetStageRange(58, 78, 58); break;
            case 5: SetStageRange(78, 100, 78); break;
        }
    }

    private void ClearLog()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(ClearLog); return; }
        _logLines.Clear();
        _logView.Clear();
        if (LogPanel != null) LogPanel.Visibility = Visibility.Collapsed;
        _opBase = 0;
        _opSpan = 100;
        _stageBase = 0;
        _stageNext = 100;
        ProgressBarCtl.Value = 0;
        ProgressText.Text = "0%";
        StatusText.Text = "";
    }

    private string LastLogTail()
    {
        var tail = _logLines.Where(l => l.Trim().Length > 0).TakeLast(3);
        return string.Join("\n", tail);
    }

    // ============================== Dialogs ==============================

    private int ShowActionDialog(string title, string message, string[] buttons, int primaryIndex = -1)
    {
        int choice = -1;
        var win = new Window
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            Width = 520,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF3)),
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
            ShowInTaskbar = false,
            Title = title
        };

        var root = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x11)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x30)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(24, 22, 24, 20)
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF6)),
            Margin = new Thickness(0, 0, 0, 12)
        });
        sp.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13.5,
            LineHeight = 22,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(0xD8, 0xD8, 0xDD))
        });
        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 22, 0, 0)
        };
        for (int i = 0; i < buttons.Length; i++)
        {
            var style = Application.Current.TryFindResource(i == primaryIndex ? "PrimaryButton" : "GhostButton") as Style;
            var b = new Button
            {
                Content = buttons[i],
                Style = style,
                Height = 38,
                MinWidth = 84,
                Padding = new Thickness(14, 0, 14, 0),
                Margin = new Thickness(8, 0, 0, 0)
            };
            int idx = i;
            b.Click += (_, _) => { choice = idx; win.Close(); };
            btnPanel.Children.Add(b);
        }
        sp.Children.Add(btnPanel);
        root.Child = sp;
        win.Content = root;
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { choice = -1; win.Close(); }
        };
        win.ShowDialog();
        return choice;
    }

    private void ShowErrorDialog(string title, string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(() => ShowErrorDialog(title, message)); return; }
        ShowActionDialog(title, message, new[] { "关闭" }, 0);
    }

    private void ShowDoneDialog(string outputDir, string? guidePath, string title = "解析完成")
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(() => ShowDoneDialog(outputDir, guidePath, title)); return; }
        bool hasGuide = !string.IsNullOrEmpty(guidePath) && File.Exists(guidePath);
        string msg = "已保存到：\n" + outputDir + (hasGuide ? "\n\n已生成复刻任务书，可以复制文件发给 AI。" : "");
        if (hasGuide)
        {
            int c = ShowActionDialog(title, msg, new[] { "关闭", "复制任务书文件", "打开文件所在位置" }, 1);
            if (c == 1) CopyGuideFile(guidePath!);
            else if (c == 2) OpenFolderSafe(outputDir);
        }
        else
        {
            int c = ShowActionDialog(title, msg, new[] { "关闭", "打开文件所在位置" }, 1);
            if (c == 1) OpenFolderSafe(outputDir);
        }
    }

    private bool CopyGuideFile(string path)
    {
        if (!File.Exists(path))
        {
            ShowErrorDialog("复制失败", "找不到复刻任务书文件：" + path);
            return false;
        }
        bool ok = false;
        for (int i = 0; i < 6 && !ok; i++)
        {
            try
            {
                var files = new System.Collections.Specialized.StringCollection { path };
                Clipboard.SetFileDropList(files);
                ok = true;
            }
            catch { System.Threading.Thread.Sleep(120); }
        }
        if (!ok)
        {
            ShowErrorDialog("复制失败", "剪贴板被占用，请重试。");
            return false;
        }
        StatusText.Text = "已复制任务书文件，直接粘贴发给 AI 就行";
        return true;
    }

    private void OpenFolderSafe(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowErrorDialog("打开文件夹失败", ex.Message);
        }
    }

    // ============================== Parse result ==============================

    private void FillInfo(List<string> lines)
    {
        string all = string.Join("\n", lines);

        string title = MatchFirst(all, @"视频标题:\s*(.+)");
        if (string.IsNullOrWhiteSpace(title))
        {
            InfoCard.Visibility = Visibility.Collapsed;
            return;
        }
        _parsedUrl = UrlBox.Text.Trim();

        string date = MatchFirst(all, @"发布时间:\s*(.+)");
        string upRaw = MatchFirst(all, @"UP主页:\s*(\S+)");
        string up = upRaw;
        var upm = Regex.Match(upRaw, @"space\.bilibili\.com/(\d+)");
        if (upm.Success) up = "UP UID " + upm.Groups[1].Value;

        var pages = new List<PageRow>();
        foreach (var raw in lines)
        {
            var pm = Regex.Match(raw.TrimEnd(), @"\sP(\d+):\s*\[([^\]]+)\]\s*\[([^\]]*)\]\s*\[([^\]]*)\]\s*$");
            if (pm.Success)
            {
                pages.Add(new PageRow
                {
                    Index = int.Parse(pm.Groups[1].Value),
                    Aid = pm.Groups[2].Value,
                    Title = pm.Groups[3].Value,
                    Duration = pm.Groups[4].Value
                });
            }
        }

        var videos = new List<VideoRow>();
        var audios = new List<AudioRow>();
        bool inVideo = false, inAudio = false;
        int? firstPage = null;
        int curPage = 0;

        foreach (var raw in lines)
        {
            string line = raw.TrimEnd();
            var pm = Regex.Match(line, @"开始解析\s*P(\d+)");
            if (pm.Success)
            {
                curPage = int.Parse(pm.Groups[1].Value);
                firstPage ??= curPage;
                inVideo = inAudio = false;
                continue;
            }
            if (firstPage.HasValue && curPage != firstPage.Value) continue;

            if (line.Contains("条视频流")) { inVideo = true; inAudio = false; continue; }
            if (line.Contains("条音频流")) { inAudio = true; inVideo = false; continue; }
            if (!inVideo && !inAudio) continue;

            var em = Regex.Match(line, @"^\s*(\d+)\.\s*(.+)$");
            if (!em.Success) continue;

            string idx = em.Groups[1].Value;
            var groups = Regex.Matches(em.Groups[2].Value, @"\[([^\]]+)\]")
                .Select(m => m.Groups[1].Value.Trim()).ToList();
            if (groups.Count == 0) continue;

            if (inVideo)
            {
                var row = new VideoRow { Index = idx, Dfn = groups[0] };
                foreach (var g in groups.Skip(1))
                {
                    if (Regex.IsMatch(g, @"^\d+\s*[xX×]\s*\d+$")) row.Resolution = g;
                    else if (Regex.IsMatch(g, @"^\d+(\.\d+)?$")) row.Fps = g;
                    else if (Regex.IsMatch(g, @"\d+\s*(kbps|mbps|bps)", RegexOptions.IgnoreCase)) row.Bandwidth = g;
                    else if (g.StartsWith("~") || Regex.IsMatch(g, @"(MB|GB|KB)$", RegexOptions.IgnoreCase)) row.Size = g;
                    else if (row.Codec.Length == 0) row.Codec = g;
                }
                videos.Add(row);
            }
            else if (inAudio)
            {
                var row = new AudioRow { Index = idx, Codec = groups[0] };
                foreach (var g in groups.Skip(1))
                {
                    if (Regex.IsMatch(g, @"\d+\s*(kbps|mbps|bps)", RegexOptions.IgnoreCase) && row.Bandwidth.Length == 0) row.Bandwidth = g;
                    else if (g.StartsWith("~") || Regex.IsMatch(g, @"(MB|GB|KB)$", RegexOptions.IgnoreCase)) row.Size = g;
                }
                audios.Add(row);
            }
        }

        TitleText.Text = title.Trim();
        MetaUp.Text = up.Length > 0 ? up : "UP 未知";
        MetaDate.Text = date.Trim();
        MetaPages.Text = pages.Count > 0 ? $"{pages.Count} 个分P" : "1 个分P";

        // pages chips：只有合集（多个分P）才显示
        PagesWrap.Children.Clear();
        _pages = pages;
        _multiPage = pages.Count > 1;
        _selectedPages.Clear();
        if (_multiPage)
        {
            PagesSection.Visibility = Visibility.Visible;
            foreach (var p in pages)
                PagesWrap.Children.Add(MakePageChip(p));
            AllPagesRadio.IsChecked = true;
            UpdatePagesMode();
        }
        else
        {
            PagesSection.Visibility = Visibility.Collapsed;
            PagesWrap.Visibility = Visibility.Collapsed;
            PageSelHint.Visibility = Visibility.Collapsed;
        }

        VideoList.ItemsSource = videos;
        AudioList.ItemsSource = audios;
        VideoStreamsLabel.Text = $"可用视频流 · {videos.Count} 条";
        AudioStreamsLabel.Text = $"可用音频流 · {audios.Count} 条";
        InfoCard.Visibility = Visibility.Visible;
    }

    private ToggleButton MakePageChip(PageRow p)
    {
        var tb = new ToggleButton
        {
            Style = (Style)Application.Current.FindResource("ToggleChip"),
            Content = $"P{p.Index} · {p.Title}",
            ToolTip = $"{p.Title}  [{p.Duration}]",
            Tag = p.Index,
            Margin = new Thickness(0, 0, 8, 8),
            MaxWidth = 360
        };
        tb.Checked += (_, _) =>
        {
            _selectedPages.Add(p.Index);
            UpdatePageSelHint();
        };
        tb.Unchecked += (_, _) =>
        {
            _selectedPages.Remove(p.Index);
            UpdatePageSelHint();
        };
        return tb;
    }

    private void PageMode_Changed(object sender, RoutedEventArgs e)
    {
        if (PagesWrap == null) return;
        UpdatePagesMode();
    }

    private void UpdatePagesMode()
    {
        bool manual = ManualPagesRadio.IsChecked == true;
        PagesWrap.Visibility = _multiPage && manual ? Visibility.Visible : Visibility.Collapsed;
        PageSelHint.Visibility = _multiPage && manual ? Visibility.Visible : Visibility.Collapsed;
        if (manual) UpdatePageSelHint();
    }

    private void UpdatePageSelHint()
    {
        if (PageSelHint == null) return;
        int n = _selectedPages.Count;
        PageSelHint.Text = n > 0
            ? $"已选 {n} 集：P{string.Join("、P", _selectedPages.OrderBy(x => x))}"
            : "还没有选：点上面的分集勾选，可以多选";
    }

    /// <summary>返回传给下载组件 -p 的参数：全量=ALL，手动=逗号分隔的分P序号（未选=空）。</summary>
    private string CurrentPageArg()
    {
        if (!_multiPage) return "ALL";
        if (AllPagesRadio.IsChecked == true) return "ALL";
        if (_selectedPages.Count == 0) return "";
        return string.Join(",", _selectedPages.OrderBy(x => x));
    }

    private bool ValidatePageSelection()
    {
        if (_multiPage && ManualPagesRadio.IsChecked == true && _selectedPages.Count == 0)
        {
            StatusText.Text = "请先在合集分集里勾选要解析的集数（可多选）";
            return false;
        }
        return true;
    }

    private static string MatchFirst(string text, string pattern)
    {
        var m = Regex.Match(text, pattern);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    // ============================== Actions ==============================

    private string ResolveOutputDir()
    {
        string dir = _settings.OutDir.Trim();
        if (dir.Length == 0) dir = SettingsStore.DefaultOutDir();
        try { Directory.CreateDirectory(dir); } catch { }
        return dir;
    }

    private string ResolveWorkDir()
    {
        string dir = _settings.WorkDir.Trim();
        if (dir.Length == 0) dir = ResolveOutputDir();
        try { Directory.CreateDirectory(dir); } catch { }
        return dir;
    }

    private bool ValidateSetup()
    {
        if (!File.Exists(_settings.DownloaderPath))
        {
            const string msg = "找不到下载组件，请在设置里填写正确路径";
            StatusText.Text = msg;
            ShowErrorDialog("找不到下载组件", msg);
            return false;
        }
        if (!File.Exists(_settings.FfmpegPath))
        {
            const string msg = @"找不到 FFmpeg。请完整解压发布包，确认 tools\ffmpeg\bin\ffmpeg.exe 存在，或在设置中选择 ffmpeg.exe。源码构建请先运行 tools/fetch-ffmpeg.ps1。";
            StatusText.Text = msg;
            ShowErrorDialog("缺少 FFmpeg 组件", msg);
            return false;
        }
        return true;
    }

    private int SelectedQualityMaxHeight()
    {
        string tag = SelectedTag(QualityBox);
        if (tag.Length == 0) return 0;
        if (tag.Contains("4K", StringComparison.Ordinal)) return 2160;
        if (tag.Contains("1080P", StringComparison.OrdinalIgnoreCase)) return 1080;
        if (tag.Contains("720P", StringComparison.OrdinalIgnoreCase)) return 720;
        if (tag.Contains("480P", StringComparison.OrdinalIgnoreCase)) return 480;
        if (tag.Contains("360P", StringComparison.OrdinalIgnoreCase)) return 360;
        return 0;
    }

    private void FillDouyinInfo(DouyinMedia d)
    {
        _parsedUrl = UrlBox.Text.Trim();
        TitleText.Text = d.Title.Length > 0 ? d.Title : "抖音视频";
        MetaUp.Text = "抖音 · " + (d.Author.Length > 0 ? d.Author : "未知作者");
        MetaDate.Text = d.CreateTime > 0
            ? DateTimeOffset.FromUnixTimeSeconds(d.CreateTime).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : "";
        MetaPages.Text = d.Duration > 0
            ? $"时长 {d.Duration:0.0}s"
            : (d.Width > 0 ? $"{d.Width}x{d.Height}" : "抖音视频");
        PagesSection.Visibility = Visibility.Collapsed;
        PagesWrap.Children.Clear();
        PageSelHint.Visibility = Visibility.Collapsed;
        _pages = new();
        _multiPage = false;
        _selectedPages.Clear();

        var vids = new List<VideoRow>();
        for (int i = 0; i < d.Candidates.Count; i++)
        {
            var c = d.Candidates[i];
            vids.Add(new VideoRow
            {
                Index = i.ToString(),
                Dfn = c.Quality,
                Resolution = c.Height > 0 ? $"{c.Height}p" : "",
                Codec = "MP4",
                Size = "—"
            });
        }
        if (vids.Count == 0) vids.Add(new VideoRow { Index = "0", Dfn = "默认", Codec = "MP4" });
        VideoList.ItemsSource = vids;
        AudioList.ItemsSource = new List<AudioRow>();
        VideoStreamsLabel.Text = $"可用视频清晰度 · {vids.Count} 条";
        AudioStreamsLabel.Text = "抖音视频原声";
        InfoCard.Visibility = Visibility.Visible;
    }

    private async Task DoDouyinParseAsync(string url)
    {
        _canceled = false;
        _douyinMedia = null;
        _parsedUrl = "";
        ClearLog();
        InfoCard.Visibility = Visibility.Collapsed;
        PostParsePanel.Visibility = Visibility.Collapsed;
        BeginProgress(0, 100);
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        ParseBtn.Content = "读取中…";
        SetBusy(true);
        StatusText.Text = "读取中…";
        AppendLog("[抖音] 开始读取: " + url);
        try
        {
            string cookie = OneLine(_settings.DouyinCookie);
            var media = await Douyin.FetchAsync(url, cookie, AppendLog, ct);
            if (_canceled || ct.IsCancellationRequested) { StatusText.Text = "已停止"; return; }
            if (media.IsImagePost) throw new InvalidOperationException("这是抖音图文作品，目前只支持视频作品");

            _douyinMedia = media;
            FillDouyinInfo(media);
            PostParsePanel.Visibility = Visibility.Visible;
            SetStageProgress(100);
            StatusText.Text = $"读取成功 · 时长 {media.Duration:0.0}s · 选择参数后开始解析";
        }
        catch (OperationCanceledException)
        {
            if (!_canceled) StatusText.Text = "已停止";
        }
        catch (Exception ex)
        {
            if (!_canceled)
            {
                AppendLog("错误: " + ex.Message);
                StatusText.Text = "读取失败：" + ex.Message;
                ShowErrorDialog("读取失败", ex.Message);
            }
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            ParseBtn.Content = "读取";
            SetBusy(false);
        }
    }

    private async Task DoParseAsync()
    {
        if (_busy) return;
        string url = UrlBox.Text.Trim();
        if (url.Length == 0)
        {
            StatusText.Text = "请先粘贴视频链接";
            UrlBox.Focus();
            return;
        }
        SyncSettingsFromUi();
        SettingsStore.Save(_settings);
        if (Douyin.IsDouyinInput(url))
        {
            await DoDouyinParseAsync(url);
            return;
        }
        if (!ValidateSetup()) return;

        _canceled = false;
        _douyinMedia = null;
        _parsedUrl = "";
        ClearLog();
        InfoCard.Visibility = Visibility.Collapsed;
        PostParsePanel.Visibility = Visibility.Collapsed;
        PagesSection.Visibility = Visibility.Collapsed;
        _pages = new();
        _multiPage = false;
        _selectedPages.Clear();
        string rawUrl = url;
        url = await BilibiliUrl.ResolveAsync(url, AppendLog);
        if (!string.Equals(url, rawUrl, StringComparison.Ordinal)) UrlBox.Text = url;
        var args = BuildArgs(url, true);
        BeginProgress(0, 100);
        AppendLog("$ " + Path.GetFileName(_settings.DownloaderPath) + " " + string.Join(" ", args.Select(QuoteArg)));
        ParseBtn.Content = "读取中…";
        SetBusy(true);
        StatusText.Text = "读取中…";
        try
        {
            int code = await RunProcessAsync(args, ResolveWorkDir(), _settings.DownloaderPath);
            if (_canceled) { StatusText.Text = "已停止"; return; }
            FillInfo(_lastLines);
            if (InfoCard.Visibility == Visibility.Visible)
            {
                PostParsePanel.Visibility = Visibility.Visible;
                SetStageProgress(100);
                StatusText.Text = _multiPage ? $"读取成功 · 这是合集，共 {_pages.Count} 集，请选择解析方式" : "读取成功 · 选择参数后开始解析";
            }
            else if (code == 0)
            {
                SetStageProgress(100);
                StatusText.Text = "读取完成，但未识别到视频信息";
            }
            else
            {
                string tail = LastLogTail();
                string detail = $"读取失败（退出码 {code}）。\n" + tail;
                if (tail.Contains("412"))
                    detail += "\n提示：B 站返回 412（请求被风控拦截）。请在设置里重新登录或更新 B 站 Cookie 后重试。";
                AppendLog($"读取失败（退出码 {code}）");
                StatusText.Text = $"读取失败（退出码 {code}）";
                ShowErrorDialog("读取失败", detail);
            }
        }
        catch (Exception ex)
        {
            if (!_canceled)
            {
                AppendLog("错误: " + ex.Message);
                StatusText.Text = "读取失败：" + ex.Message;
                ShowErrorDialog("读取失败", ex.Message);
            }
        }
        finally
        {
            ParseBtn.Content = "读取";
            SetBusy(false);
        }
    }

    private async Task DoDownloadAsync()
    {
        if (_busy) return;
        string url = UrlBox.Text.Trim();
        if (url.Length == 0)
        {
            StatusText.Text = "请先粘贴视频链接";
            UrlBox.Focus();
            return;
        }
        SyncSettingsFromUi();
        SettingsStore.Save(_settings);
        if (Douyin.IsDouyinInput(url))
        {
            if (_douyinMedia == null || !string.Equals(_parsedUrl, url, StringComparison.Ordinal))
            {
                await DoDouyinParseAsync(url);
                if (_douyinMedia == null || !string.Equals(_parsedUrl, url, StringComparison.Ordinal)) return;
            }
            string dyOutDir = ResolveOutputDir();
            if (OutVideoOnlyRadio.IsChecked == true)
            {
                await DoVideoDownloadAsync(url, dyOutDir, _douyinMedia);
                return;
            }
            bool dyKeepVideo = OutBundleVideoRadio.IsChecked == true;
            bool dyReplica = dyKeepVideo && ReplicaGuideCheck.IsChecked == true;
            await DoBundleAsync(url, dyOutDir, dyKeepVideo, dyReplica, _douyinMedia);
            return;
        }
        string rawUrl = url;
        url = await BilibiliUrl.ResolveAsync(url, AppendLog);
        if (!string.Equals(url, rawUrl, StringComparison.Ordinal)) UrlBox.Text = url;
        if (!ValidateSetup()) return;
        if (!ValidatePageSelection()) return;

        // 合集但还没点过「解析」、或换了链接时，先自动识别一次，再按识别的结果解析
        if (_pages.Count == 0 || !string.Equals(_parsedUrl, url, StringComparison.Ordinal))
        {
            await DoParseAsync();
            if (_pages.Count == 0 || !string.Equals(_parsedUrl, url, StringComparison.Ordinal)) return;
        }

        string outDir = ResolveOutputDir();
        if (OutVideoOnlyRadio.IsChecked == true) { await DoVideoDownloadAsync(url, outDir); return; }
        bool keepVideo = OutBundleVideoRadio.IsChecked == true;
        bool replicaGuide = keepVideo && ReplicaGuideCheck.IsChecked == true;
        await DoBundleAsync(url, outDir, keepVideo, replicaGuide);
    }

    private async Task DoVideoDownloadAsync(string url, string outDir, DouyinMedia? douyin = null)
    {
        _canceled = false;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        ClearLog();
        BeginProgress(0, 100);
        AppendLog("——— 下载视频 ———");
        SetBusy(true);
        try
        {
            if (douyin != null)
            {
                StatusText.Text = "正在下载抖音视频…";
                string baseName = string.IsNullOrWhiteSpace(douyin.Title) ? "抖音_" + douyin.Id : douyin.Title;
                string dest = Path.Combine(outDir, SafeFileName(baseName) + ".mp4");
                await Douyin.DownloadAsync(
                    douyin, dest, OneLine(_settings.DouyinCookie), AppendLog,
                    p => Dispatcher.Invoke(() =>
                    {
                        if (_canceled) return;
                        SetStageProgress(p);
                        StatusText.Text = $"正在下载抖音视频… {p:0}%";
                    }),
                    SelectedQualityMaxHeight(), ct);
                if (_canceled) { StatusText.Text = "已停止"; return; }
                SetStageProgress(100);
                AppendLog("下载完成: " + dest);
                StatusText.Text = $"下载完成 · 已保存到 {dest}";
                ShowDoneDialog(outDir, null, "下载完成");
                return;
            }

            StatusText.Text = "正在下载视频…";
            var args = BuildArgs(url, false);
            int code = await RunProcessAsync(args, outDir, _settings.DownloaderPath);
            if (_canceled) { StatusText.Text = "已停止"; return; }
            if (code == 0)
            {
                SetStageProgress(100);
                AppendLog("下载完成");
                StatusText.Text = $"下载完成 · 已保存到 {outDir}";
                ShowDoneDialog(outDir, null, "下载完成");
            }
            else
            {
                AppendLog($"下载失败（退出码 {code}）");
                StatusText.Text = $"下载失败（退出码 {code}）";
                ShowErrorDialog("下载失败", $"下载失败（退出码 {code}）。\n" + LastLogTail());
            }
        }
        catch (OperationCanceledException)
        {
            if (!_canceled) StatusText.Text = "已停止";
        }
        catch (Exception ex)
        {
            if (!_canceled)
            {
                AppendLog("错误: " + ex.Message);
                StatusText.Text = "下载失败：" + ex.Message;
                ShowErrorDialog("下载失败", ex.Message);
            }
        }
        finally
        {
            _cts = null;
            SetBusy(false);
        }
    }

    private void OutMode_Changed(object sender, RoutedEventArgs e) => UpdateOutModeUi();

    private void UpdateOutModeUi()
    {
        if (DownloadBtn != null)
            DownloadBtn.Content = OutVideoOnlyRadio.IsChecked == true ? "开始下载" : "开始解析";
        if (ReplicaGuidePanel == null) return;
        bool canGuide = OutBundleVideoRadio.IsChecked == true;
        ReplicaGuidePanel.Visibility = Visibility.Visible;
        ReplicaGuideCheck.IsEnabled = canGuide;
        ReplicaGuideLock.Visibility = canGuide ? Visibility.Collapsed : Visibility.Visible;
        if (!canGuide) ReplicaGuideCheck.IsChecked = false;
        ReplicaGuideHint.Text = canGuide
            ? "勾选后额外生成一份给 AI 的复刻任务书，按原视频一步步复刻并对比画面。"
            : "为什么不能选：复刻任务书需要保留原视频来逐帧对比画面，只有「解析文件 + 视频」模式可用。点这里可切换到该模式。";
    }

    private void ReplicaGuideLock_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        int c = ShowActionDialog(
            "需要切换输出模式",
            "「一键生成复刻向导」需要保留原视频来逐帧对比画面，只有「解析文件 + 视频」模式可用。\n\n是否切换到「解析文件 + 视频」模式？",
            new[] { "暂不切换", "切换到「解析文件 + 视频」" }, 1);
        if (c == 1)
        {
            OutBundleVideoRadio.IsChecked = true;
            ReplicaGuideCheck.IsChecked = true;
            UpdateOutModeUi();
        }
    }

    private async Task DoBundleAsync(string url, string outDir, bool keepVideo = false, bool replicaGuide = false, DouyinMedia? douyin = null)
    {
        var m = Regex.Match(url, @"BV[0-9A-Za-z]{10}");
        string bvid = douyin != null
            ? "DY" + douyin.Id
            : (m.Success ? m.Value : ("v" + DateTime.Now.ToString("yyyyMMdd_HHmmss")));
        string rootDir = Path.Combine(outDir, "AI套件_" + bvid);

        // 决定要解析哪几集：非合集 / 单P → 整条链接；合集 → 全量或勾选的多集
        var targets = new List<(int idx, string title)>();
        if (_multiPage && ManualPagesRadio.IsChecked == true)
        {
            foreach (var p in _pages.Where(p => _selectedPages.Contains(p.Index)).OrderBy(p => p.Index))
                targets.Add((p.Index, p.Title));
        }
        else if (_multiPage && AllPagesRadio.IsChecked == true)
        {
            foreach (var p in _pages.OrderBy(p => p.Index)) targets.Add((p.Index, p.Title));
        }

        _canceled = false;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        ClearLog();
        BeginProgress(0, 100);
        AppendLog("——— 解析生成 AI 图文套件 ———");
        SetBusy(true);
        bool anySuccess = false;
        string? lastGuidePath = null;
        try
        {
            int total = Math.Max(1, targets.Count);
            for (int i = 0; i < total; i++)
            {
                if (ct.IsCancellationRequested || _canceled) break;
                bool multi = targets.Count > 0;
                int pageIdx = multi ? targets[i].idx : 0;
                string pageTitle = multi ? targets[i].title : "";
                string bundleDir = multi
                    ? Path.Combine(rootDir, $"P{pageIdx}_{SafeFileName(pageTitle)}")
                    : rootDir;
                string? overridePage = multi ? pageIdx.ToString() : null;
                int pageArg = pageIdx;
                string label = multi ? $"第 {i + 1}/{total} 集 P{pageIdx}「{pageTitle}」" : "视频";

                _opBase = 100.0 * i / total;
                _opSpan = 100.0 / total;
                _stageBase = 0;
                _stageNext = 100;
                SetStageProgress(0);

                AppendLog($"——— {label} ———");
                Func<Action<string>, Task<(string? Error, string? VideoPath)>>? downloadOverride = null;
                BundleBuilder.VideoInfo? presetInfo = null;
                string? sourceUrl = null;
                if (douyin != null)
                {
                    string pub = douyin.CreateTime > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(douyin.CreateTime).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
                        : "";
                    presetInfo = new BundleBuilder.VideoInfo
                    {
                        bvid = bvid,
                        title = douyin.Title,
                        desc = douyin.Desc,
                        owner = douyin.Author,
                        pubdate = pub,
                        tname = "抖音",
                        duration = douyin.Duration,
                        url = douyin.ShareUrl
                    };
                    sourceUrl = douyin.ShareUrl;
                    var dyMedia = douyin;
                    int maxHeight = SelectedQualityMaxHeight();
                    string dyCookie = OneLine(_settings.DouyinCookie);
                    downloadOverride = async lg =>
                    {
                        try
                        {
                            string dest = Path.Combine(bundleDir, "video.mp4");
                            await Douyin.DownloadAsync(
                                dyMedia, dest, dyCookie, lg,
                                p => Dispatcher.Invoke(() =>
                                {
                                    if (_canceled) return;
                                    SetStageProgress(18.0 * p / 100.0);
                                    StatusText.Text = $"{label} 正在下载抖音视频… {p:0}%";
                                }),
                                maxHeight, ct);
                            return (null, dest);
                        }
                        catch (OperationCanceledException) { return ("已停止", null); }
                        catch (Exception ex) { return (ex.Message, null); }
                    };
                }

                string? err = await BundleBuilder.RunAsync(
                    _settings, bvid, bundleDir, () => BuildArgs(url, false, overridePage),
                    AppendLog,
                    s => Dispatcher.Invoke(() => UpdateBundleProgress(s, multi ? pageArg : (int?)null)),
                    keepVideo, replicaGuide, downloadOverride, presetInfo, sourceUrl);

                if (_canceled || ct.IsCancellationRequested) break;

                if (err != null)
                {
                    AppendLog($"[失败] {label}: {err}");
                    if (!multi)
                    {
                        StatusText.Text = "解析生成失败：" + err;
                        ShowErrorDialog("解析生成失败", err);
                        return;
                    }
                    ShowErrorDialog("解析生成失败", $"{label}\n{err}");
                    continue;
                }

                anySuccess = true;
                SetStageProgress(100);
                AppendLog($"[完成] {label} → {bundleDir}");
                StatusText.Text = $"解析完成 · 已保存到 {bundleDir}";
                string guidePath = Path.Combine(bundleDir, "复刻任务向导.md");
                if (File.Exists(guidePath)) lastGuidePath = guidePath;
            }

            if (_canceled || ct.IsCancellationRequested)
            {
                StatusText.Text = $"已停止 · 已完成部分保存在 {rootDir}";
                return;
            }

            if (anySuccess)
            {
                SetStageProgress(100);
                if (targets.Count > 0)
                    StatusText.Text = $"解析完成 · 共 {targets.Count} 集，已保存到 {rootDir}";
                ShowDoneDialog(rootDir, replicaGuide ? lastGuidePath : null);
            }
        }
        catch (Exception ex)
        {
            if (!_canceled)
            {
                AppendLog("错误: " + ex.Message);
                StatusText.Text = "解析生成失败：" + ex.Message;
                ShowErrorDialog("解析生成失败", ex.Message);
            }
        }
        finally
        {
            _cts = null;
            SetBusy(false);
        }
    }

    private static string SafeFileName(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        s = s.Trim();
        if (s.Length > 50) s = s.Substring(0, 50).Trim();
        return s.Length > 0 ? s : "未命名";
    }

    // ============================== Event handlers ==============================

    private void Settings_Click(object sender, RoutedEventArgs e) => ShowSettings(!_settingsOpen);

    private void Back_Click(object sender, RoutedEventArgs e) => ShowSettings(false);

    private void DrawerDimmer_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => ShowSettings(false);

    private System.Windows.Threading.DispatcherTimer? _settingsScrollTimer;
    private double _scrollFrom, _scrollTo;
    private System.Diagnostics.Stopwatch? _scrollWatch;
    private const double SettingsScrollMs = 240;

    private void ShowSettings(bool open)
    {
        _settingsOpen = open;
        GearBtn.Background = open
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1E, 0x1E, 0x23))
            : System.Windows.Media.Brushes.Transparent;

        bool animate = SystemParameters.ClientAreaAnimation;
        if (open)
        {
            StopSettingsScrollAnimation();
            SettingsLayer.Visibility = Visibility.Visible;
            SettingsScroll.ScrollToTop();
            NavAccount.IsChecked = true;
            if (animate)
            {
                var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
                SettingsDimmer.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = easeOut });
                SettingsDrawer.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = easeOut });
                SettingsDrawerOffset.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(48, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = easeOut });
            }
            else
            {
                ResetSettingsVisuals();
            }
        }
        else
        {
            StopQr();
            QrPanel.Visibility = Visibility.Collapsed;
            SyncSettingsFromUi();
            SettingsStore.Save(_settings);
            UpdateDouyinLoginStatus();

            if (animate)
            {
                var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = easeIn };
                fade.Completed += (_, _) =>
                {
                    if (!_settingsOpen)
                    {
                        SettingsLayer.Visibility = Visibility.Collapsed;
                        ResetSettingsVisuals();
                    }
                };
                SettingsDimmer.BeginAnimation(UIElement.OpacityProperty, fade);
                SettingsDrawer.BeginAnimation(UIElement.OpacityProperty, fade);
                SettingsDrawerOffset.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(0, 32, TimeSpan.FromMilliseconds(150)) { EasingFunction = easeIn });
            }
            else
            {
                SettingsLayer.Visibility = Visibility.Collapsed;
                ResetSettingsVisuals();
            }
        }
    }

    private void ResetSettingsVisuals()
    {
        SettingsDimmer.BeginAnimation(UIElement.OpacityProperty, null);
        SettingsDrawer.BeginAnimation(UIElement.OpacityProperty, null);
        SettingsDrawerOffset.BeginAnimation(TranslateTransform.XProperty, null);
        SettingsDimmer.Opacity = 1;
        SettingsDrawer.Opacity = 1;
        SettingsDrawerOffset.X = 0;
    }

    private void SettingsNav_Checked(object sender, RoutedEventArgs e)
    {
        if (SettingsScroll == null || SettingsLayer == null || !_settingsOpen) return;
        if (sender is not FrameworkElement fe || fe.Tag is not string tag) return;
        if (FindName(tag) is not FrameworkElement target) return;
        var pos = target.TransformToAncestor(SettingsScroll).Transform(new Point(0, 0));
        double to = Math.Max(0, SettingsScroll.VerticalOffset + pos.Y - 18);
        to = Math.Min(to, SettingsScroll.ScrollableHeight);
        if (Math.Abs(to - SettingsScroll.VerticalOffset) < 1) return;

        if (!SystemParameters.ClientAreaAnimation)
        {
            SettingsScroll.ScrollToVerticalOffset(to);
            return;
        }
        StopSettingsScrollAnimation();
        _scrollFrom = SettingsScroll.VerticalOffset;
        _scrollTo = to;
        _scrollWatch = System.Diagnostics.Stopwatch.StartNew();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) =>
        {
            double p = Math.Min(1, _scrollWatch.Elapsed.TotalMilliseconds / SettingsScrollMs);
            double eased = 1 - Math.Pow(1 - p, 3);
            SettingsScroll.ScrollToVerticalOffset(_scrollFrom + (_scrollTo - _scrollFrom) * eased);
            if (p >= 1) StopSettingsScrollAnimation();
        };
        _settingsScrollTimer = timer;
        timer.Start();
    }

    private void StopSettingsScrollAnimation()
    {
        if (_settingsScrollTimer != null)
        {
            _settingsScrollTimer.Stop();
            _settingsScrollTimer = null;
        }
        _scrollWatch = null;
    }

    private void AdvToggle_Click(object sender, RoutedEventArgs e)
    {
        bool show = AdvPanel.Visibility != Visibility.Visible;
        AdvPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AdvToggle.Content = show ? "收起高级登录方式" : "高级登录方式（Cookie / 访问令牌）";
    }

    // ============================== Login ==============================

    private void UpdateLoginStatus()
    {
        bool loggedIn = BiliLogin.IsLoginCookie(_settings.Cookie);
        LogoutBtn.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        LoginDot.Background = loggedIn
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3D, 0xD5, 0x8C))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4E, 0x4E, 0x58));
        LoginStatus.Text = loggedIn
            ? "已登录" + (_settings.UserName.Length > 0 ? "：" + _settings.UserName : "")
            : "未登录";
        LoginHintBanner.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateDouyinLoginStatus()
    {
        if (DouyinLoginDot == null) return;
        bool loggedIn = DouyinLogin.IsLoginCookie(_settings.DouyinCookie);
        DouyinLogoutBtn.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        DouyinLoginDot.Background = loggedIn
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3D, 0xD5, 0x8C))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4E, 0x4E, 0x58));
        if (!_douyinLogging)
            DouyinLoginStatus.Text = loggedIn ? "已登录抖音" : "未登录抖音";
    }

    private async void DouyinLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_douyinLogging) return;
        _douyinLogging = true;
        _douyinLoginCts?.Cancel();
        var cts = new CancellationTokenSource();
        _douyinLoginCts = cts;
        DouyinLoginBtn.IsEnabled = false;
        DouyinLoginStatus.Text = "正在打开抖音登录窗口…";
        AppendLog("[抖音] 正在打开抖音登录窗口");
        try
        {
            string? cookie = await DouyinLogin.EdgeLoginAsync(msg =>
            {
                Dispatcher.Invoke(() =>
                {
                    DouyinLoginStatus.Text = msg;
                    AppendLog("[抖音登录] " + msg);
                });
            }, cts.Token);
            if (cookie != null && !cts.IsCancellationRequested)
            {
                _settings.DouyinCookie = cookie;
                DouyinCookieBox.Text = cookie;
                SettingsStore.Save(_settings);
                _douyinLogging = false;
                DouyinLoginStatus.Text = "已登录抖音";
                UpdateDouyinLoginStatus();
                AppendLog("[抖音] 登录成功，已保存登录信息");
            }
            else if (!cts.IsCancellationRequested && DouyinLoginStatus.Text.Length == 0)
            {
                DouyinLoginStatus.Text = "抖音登录未完成";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            DouyinLoginStatus.Text = "抖音登录失败：" + ex.Message;
            AppendLog("[抖音] 登录失败: " + ex.Message);
            ShowErrorDialog("抖音登录失败", ex.Message);
        }
        finally
        {
            _douyinLogging = false;
            DouyinLoginBtn.IsEnabled = true;
            if (ReferenceEquals(_douyinLoginCts, cts)) _douyinLoginCts = null;
            cts.Dispose();
        }
    }

    private void DouyinLogout_Click(object sender, RoutedEventArgs e)
    {
        try { _douyinLoginCts?.Cancel(); } catch { }
        _douyinLogging = false;
        DouyinLoginBtn.IsEnabled = true;
        _settings.DouyinCookie = "";
        DouyinCookieBox.Text = "";
        SettingsStore.Save(_settings);
        DouyinLoginStatus.Text = "未登录抖音";
        UpdateDouyinLoginStatus();
        AppendLog("[抖音] 已退出登录");
    }

    // ============================== 扫码登录 ==============================

    private async void BannerQrLogin_Click(object sender, RoutedEventArgs e)
    {
        ShowSettings(true);
        await StartQrLoginAsync();
    }

    private async void QrLogin_Click(object sender, RoutedEventArgs e) => await StartQrLoginAsync();

    private async void QrRefresh_Click(object sender, RoutedEventArgs e) => await StartQrLoginAsync();

    private void QrClose_Click(object sender, RoutedEventArgs e)
    {
        StopQr();
        QrPanel.Visibility = Visibility.Collapsed;
    }

    private void StopQr()
    {
        try { _qrCts?.Cancel(); _qrCts?.Dispose(); } catch { }
        _qrCts = null;
    }

    private async Task StartQrLoginAsync()
    {
        StopQr();
        var cts = new CancellationTokenSource();
        _qrCts = cts;
        QrPanel.Visibility = Visibility.Visible;
        QrImage.Source = null;
        QrStatus.Text = "正在获取二维码…";

        QrCodeInfo qr;
        try { qr = await BiliLogin.GenerateQrCodeAsync(); }
        catch (Exception ex) { QrStatus.Text = "获取二维码失败：" + ex.Message; return; }
        if (cts.IsCancellationRequested) return;

        try
        {
            using var gen = new QRCodeGenerator();
            using var data = gen.CreateQrCode(qr.Url, QRCodeGenerator.ECCLevel.M);
            byte[] png = new PngByteQRCode(data).GetGraphic(10);
            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(png))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
            }
            bmp.Freeze();
            QrImage.Source = bmp;
        }
        catch (Exception ex) { QrStatus.Text = "生成二维码失败：" + ex.Message; return; }

        QrStatus.Text = "请用 B 站手机客户端扫描二维码";
        var deadline = DateTime.UtcNow.AddMinutes(3);
        try
        {
            while (!cts.IsCancellationRequested && DateTime.UtcNow < deadline)
            {
                await Task.Delay(1500, cts.Token);
                QrPollResult r = await BiliLogin.PollQrAsync(qr.Key);
                if (cts.IsCancellationRequested) return;

                if (r.State == 0)
                {
                    string uname = await BiliLogin.GetUserNameAsync(r.Cookie);
                    _settings.Cookie = r.Cookie;
                    _settings.UserName = uname;
                    CookieBox.Text = r.Cookie;
                    if (uname.Length > 0) UserBox.Text = uname;
                    SettingsStore.Save(_settings);
                    UpdateLoginStatus();
                    LoginStatus.Text = "登录成功" + (uname.Length > 0 ? "：" + uname : "");
                    QrPanel.Visibility = Visibility.Collapsed;
                    AppendLog("[登录] 扫码登录成功" + (uname.Length > 0 ? "：" + uname : ""));
                    return;
                }
                if (r.State == 86101) QrStatus.Text = "等待扫码…";
                else if (r.State == 86090)
                {
                    if (QrStatus.Text != "已扫码，请在手机上点「确认登录」")
                        AppendLog("[登录] 已扫码，等待手机确认");
                    QrStatus.Text = "已扫码，请在手机上点「确认登录」";
                }
                else if (r.State == 86038)
                {
                    AppendLog("[登录] 二维码已过期");
                    QrStatus.Text = "二维码已过期，请点「刷新二维码」";
                    return;
                }
                else
                {
                    AppendLog("[登录] 异常：" + (r.Message.Length > 0 ? r.Message : r.State.ToString()));
                    QrStatus.Text = "登录状态异常：" + (r.Message.Length > 0 ? r.Message : r.State.ToString());
                }
            }
            if (!cts.IsCancellationRequested) QrStatus.Text = "二维码已过期，请点「刷新二维码」";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppendLog("[登录] 查询扫码状态失败：" + ex.Message);
            QrStatus.Text = "查询扫码状态失败：" + ex.Message;
        }
    }

    private async Task RefreshLoginAsync()
    {
        if (!BiliLogin.IsLoginCookie(_settings.Cookie)) return;
        string name = await BiliLogin.GetUserNameAsync(_settings.Cookie);
        if (name.Length > 0)
        {
            _settings.UserName = name;
            if (UserBox.Text.Trim().Length == 0) UserBox.Text = name;
            SettingsStore.Save(_settings);
            UpdateLoginStatus();
        }
    }

    private async void Login_Click(object sender, RoutedEventArgs e) => await DoLoginAsync();

    private async void PwdBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await DoLoginAsync();
        }
    }

    private async Task DoLoginAsync()
    {
        string user = UserBox.Text.Trim();
        if (user.Length == 0) { LoginStatus.Text = "请先填账号（手机号或邮箱）"; UserBox.Focus(); return; }
        if (PwdBox.Password.Length == 0) { LoginStatus.Text = "请填密码"; PwdBox.Focus(); return; }

        LoginBtn.IsEnabled = false;
        LoginStatus.Text = "正在登录…";
        try
        {
            LoginResult res;
            try
            {
                res = await BiliLogin.LoginWithPasswordAsync(user, PwdBox.Password);
            }
            catch (LoginException lex) when (lex.NeedsCaptcha)
            {
                LoginStatus.Text = "B 站要求安全验证，正在打开验证窗口，请在里面用同一账号密码登录…";
                string? cookie = await BiliLogin.EdgeLoginAsync(msg => Dispatcher.Invoke(() => LoginStatus.Text = msg));
                if (cookie == null)
                {
                    LoginStatus.Text = "登录未完成（验证窗口已关闭或超时）";
                    return;
                }
                string uname = await BiliLogin.GetUserNameAsync(cookie);
                res = new LoginResult(cookie, uname);
            }

            _settings.Cookie = res.Cookie;
            if (res.UserName.Length > 0)
            {
                _settings.UserName = res.UserName;
                UserBox.Text = res.UserName;
            }
            CookieBox.Text = res.Cookie;
            SettingsStore.Save(_settings);
            PwdBox.Clear();
            UpdateLoginStatus();
            LoginStatus.Text = "登录成功" + (res.UserName.Length > 0 ? "：" + res.UserName : "");
        }
        catch (LoginException lex)
        {
            LoginStatus.Text = "登录失败：" + lex.Message;
        }
        catch (Exception ex)
        {
            LoginStatus.Text = "登录失败：" + ex.Message;
        }
        finally
        {
            LoginBtn.IsEnabled = true;
        }
    }

    private void Logout_Click(object sender, RoutedEventArgs e)
    {
        _settings.Cookie = "";
        _settings.UserName = "";
        CookieBox.Text = "";
        UserBox.Text = "";
        SettingsStore.Save(_settings);
        UpdateLoginStatus();
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Max_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == System.Windows.WindowState.Maximized ? System.Windows.WindowState.Normal : System.Windows.WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UrlPlaceholder.Visibility = string.IsNullOrEmpty(UrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        // 换了链接：上一次解析的分集列表作废，避免把旧分集套到新视频上；下部参数/进度重新隐藏
        bool changed = !string.Equals(UrlBox.Text.Trim(), _parsedUrl, StringComparison.Ordinal);
        if (changed)
        {
            PostParsePanel.Visibility = Visibility.Collapsed;
        }
        if (changed && (_parsedUrl.Length > 0 || _douyinMedia != null))
        {
            _parsedUrl = "";
            _douyinMedia = null;
            _pages = new();
            _multiPage = false;
            _selectedPages.Clear();
            PagesSection.Visibility = Visibility.Collapsed;
            PagesWrap.Children.Clear();
            PageSelHint.Visibility = Visibility.Collapsed;
            InfoCard.Visibility = Visibility.Collapsed;
        }
    }

    private async void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await DoParseAsync();
        }
    }

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                UrlBox.Text = Clipboard.GetText().Trim();
                UrlBox.CaretIndex = UrlBox.Text.Length;
            }
        }
        catch { }
    }

    private async void Parse_Click(object sender, RoutedEventArgs e) => await DoParseAsync();

    private async void Download_Click(object sender, RoutedEventArgs e) => await DoDownloadAsync();

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _canceled = true;
        try { _cts?.Cancel(); } catch { }
        try { if (_proc is { HasExited: false }) _proc.Kill(true); } catch { }
        StatusText.Text = "已停止";
    }

    private void BrowseOut_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择保存目录",
            InitialDirectory = Directory.Exists(OutDirBox.Text) ? OutDirBox.Text : ""
        };
        if (dlg.ShowDialog() == true)
        {
            OutDirBox.Text = dlg.FolderName;
            SyncSettingsFromUi();
            SettingsStore.Save(_settings);
        }
    }

    private void OpenOut_Click(object sender, RoutedEventArgs e)
    {
        string dir = ResolveOutputDir();
        try
        {
            if (Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            else
                StatusText.Text = "目录不存在：" + dir;
        }
        catch (Exception ex)
        {
            StatusText.Text = "打开目录失败：" + ex.Message;
        }
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e) => ClearLog();

    private void QualityBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settings == null) return;
        _settings.QualityTag = SelectedTag(QualityBox);
    }

    private void EncodingBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settings == null) return;
        _settings.EncodingTag = SelectedTag(EncodingBox);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SyncSettingsFromUi();
        SettingsStore.Save(_settings);
        UpdateDouyinLoginStatus();
        SavedText.Text = "已保存 ✓";
        _ = ResetSavedTextAsync();
    }

    private async Task ResetSavedTextAsync()
    {
        await Task.Delay(2000);
        SavedText.Text = "设置自动保存";
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _settings = SettingsStore.CreateDefault();
        LoadSettingsToUi();
        SettingsStore.Save(_settings);
        SavedText.Text = "已恢复默认 ✓";
        _ = ResetSavedTextAsync();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        try
        {
            try { _douyinLoginCts?.Cancel(); } catch { }
            SyncSettingsFromUi();
            SettingsStore.Save(_settings);
            if (_proc is { HasExited: false }) _proc.Kill(true);
        }
        catch { }
        base.OnClosing(e);
    }
}
