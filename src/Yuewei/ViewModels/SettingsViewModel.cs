using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Yuewei.Models;
using Yuewei.Services;

namespace Yuewei.ViewModels;

/// <summary>设置: AI 接口、信息源、关键词、抓取策略、外观与数据迁移。</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _root;
    public AppState State => _root.State;
    public AppSettings S => State.Settings;

    public ObservableCollection<AiProvider> Providers { get; } = new(Seed.Providers());
    public ObservableCollection<SourceSite> Sources => State.Sources;
    public ObservableCollection<Keyword> Keywords => State.Keywords;

    private string _connStatus = "";
    private bool _connOk;
    private bool _testing;
    private string _exportStatus = "";
    private string _dataStatus = "";
    private SourceSite? _selectedSource;

    public SettingsViewModel(MainViewModel root)
    {
        _root = root;
        _connStatus = root.Ai.IsConfigured ? "已配置，可测试连接" : "尚未配置";
    }

    public AppState App => State;

    /// <summary>Shown in the settings footer; taken from the assembly so it never goes stale.</summary>
    public string AppVersion =>
        "v" + (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0");

    public string ConnStatus
    {
        get => _connStatus;
        private set => Set(ref _connStatus, value);
    }

    public bool ConnOk
    {
        get => _connOk;
        private set { if (Set(ref _connOk, value)) OnPropertyChanged(nameof(ConnOkColor)); }
    }

    public string ConnOkColor => _connOk ? "#12A150" : "#8B96A8";

    public bool Testing
    {
        get => _testing;
        private set => Set(ref _testing, value);
    }

    public string ExportStatus
    {
        get => _exportStatus;
        private set => Set(ref _exportStatus, value);
    }

    public string DataStatus
    {
        get => _dataStatus;
        private set => Set(ref _dataStatus, value);
    }

    // ---------------- AI ----------------

    public AiProvider? SelectedProvider
    {
        get => Providers.FirstOrDefault(p => p.Id == S.ProviderId) ?? Providers[0];
        set
        {
            if (value == null) return;
            S.ProviderId = value.Id;
            if (!string.IsNullOrWhiteSpace(value.BaseUrl)) S.BaseUrl = value.BaseUrl;
            if (!string.IsNullOrWhiteSpace(value.DefaultModel)) S.Model = value.DefaultModel;
            _root.Ai.Reset();
            OnPropertyChanged();
            OnPropertyChanged(nameof(BaseUrl));
            OnPropertyChanged(nameof(Model));
        }
    }

    public string BaseUrl
    {
        get => S.BaseUrl;
        set { S.BaseUrl = value.Trim(); _root.Ai.Reset(); OnPropertyChanged(); }
    }

    public string ApiKey
    {
        get => S.ApiKey;
        set { S.ApiKey = value.Trim(); _root.Ai.Reset(); OnPropertyChanged(); }
    }

    public string Model
    {
        get => S.Model;
        set { S.Model = value.Trim(); _root.Ai.Reset(); OnPropertyChanged(); }
    }

    public int DepthIndex
    {
        get => (int)S.Depth;
        set
        {
            if (value is < 0 or > 2) return;
            S.Depth = (ThinkingDepth)value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DepthHint));
            OnPropertyChanged(nameof(MaxTokens));
        }
    }

    public string DepthHint => S.Depth switch
    {
        ThinkingDepth.Light => "轻量 700 token：只给结论，适合高频低价值信息",
        ThinkingDepth.Deep => "深度 2600 token：结构化拆解，适合政策原文",
        _ => "标准 1400 token：概括 + 3-5 条要点，日常首选"
    };

    public int MaxTokens
    {
        get => S.MaxTokens;
        set { S.MaxTokens = Math.Clamp(value, 300, 8000); OnPropertyChanged(); }
    }

    public double Temperature
    {
        get => S.Temperature;
        set { S.Temperature = Math.Clamp(Math.Round(value, 2), 0, 1.5); OnPropertyChanged(); }
    }

    public string CustomInstruction
    {
        get => S.CustomInstruction;
        set { S.CustomInstruction = value; OnPropertyChanged(); }
    }

    public async void TestConnection()
    {
        if (Testing) return;
        Testing = true;
        ConnStatus = "正在测试…";
        try
        {
            var (ok, msg) = await _root.Queue.TestConnectionAsync();
            ConnOk = ok;
            ConnStatus = ok ? msg : msg;
            AiDiagnostics.Write($"test-connection ok={ok}  {msg.Replace("\n", " ")}");
        }
        catch (Exception ex)
        {
            ConnOk = false;
            ConnStatus = ex.Message;
            AiDiagnostics.Write("test-connection exception  " + ex.Message.Replace("\n", " "));
        }
        finally
        {
            Testing = false;
            OnPropertyChanged(nameof(LastAiStatus));
        }
    }

    /// <summary>Last request outcome shown under the interface fields ("200 OK · 812 ms").</summary>
    public string LastAiStatus =>
        string.IsNullOrWhiteSpace(_root.Ai.LastStatus) ? "尚无请求记录" : _root.Ai.LastStatus;

    public string AiLogPath => Path.Combine(State.Store.Root, "ai.log");

    /// <summary>Called when the settings page becomes visible, so status reflects recent runs.</summary>
    public void RefreshDiagnostics()
    {
        OnPropertyChanged(nameof(LastAiStatus));
        OnPropertyChanged(nameof(AiLogHint));
        OnPropertyChanged(nameof(AiLogPath));
    }

    public string AiLogHint => File.Exists(AiLogPath)
        ? "接口日志：data\\ai.log（含每次请求的状态码与耗时，不含 Key 明文）"
        : "接口日志会在第一次请求后写入 data\\ai.log";

    public void OpenAiLog()
    {
        try
        {
            if (!File.Exists(AiLogPath))
            {
                AiDiagnostics.Write("ui  open-log (empty)");
            }
            Process.Start(new ProcessStartInfo(File.Exists(AiLogPath)
                ? AiLogPath
                : State.Store.Root) { UseShellExecute = true });
        }
        catch (Exception ex) { _root.ShowToast("无法打开日志：" + ex.Message, ToastKind.Error); }
    }

    // ---------------- filters / cost ----------------

    public bool FilterEnabled
    {
        get => S.FilterEnabled;
        set { S.FilterEnabled = value; OnPropertyChanged(); }
    }

    public bool PreScreen
    {
        get => S.FilterPreScreenWithAI;
        set { S.FilterPreScreenWithAI = value; OnPropertyChanged(); }
    }

    public bool RequireKeyword
    {
        get => S.FilterRequireKeyword;
        set { S.FilterRequireKeyword = value; OnPropertyChanged(); }
    }

    public bool Dedup
    {
        get => S.FilterDedup;
        set { S.FilterDedup = value; OnPropertyChanged(); }
    }

    public int Threshold
    {
        get => S.FilterAIThreshold;
        set { S.FilterAIThreshold = Math.Clamp(value, 1, 5); OnPropertyChanged(); OnPropertyChanged(nameof(ThresholdHint)); }
    }

    public string ThresholdHint => S.FilterAIThreshold switch
    {
        1 => "1/5：几乎不过滤，token 消耗最大",
        2 => "2/5：宽松，保留一切可能相关",
        3 => "3/5：均衡（推荐）",
        4 => "4/5：严格，只要明确命中",
        _ => "5/5：极严格，只留标题强相关"
    };

    public int DailyBudget
    {
        get => S.DailyAiBudget;
        set { S.DailyAiBudget = Math.Clamp(value, 0, 2000); OnPropertyChanged(); }
    }

    public int Concurrency
    {
        get => S.AnalysisConcurrency;
        set { S.AnalysisConcurrency = Math.Clamp(value, 1, 4); OnPropertyChanged(); }
    }

    public bool AutoAnalyze
    {
        get => S.AutoAnalyzeNew;
        set
        {
            if (S.AutoAnalyzeNew == value) return;
            S.AutoAnalyzeNew = value;
            _root.State.MarkDirty("settings");
            OnPropertyChanged();
            _root.ShowToast(value ? "已开启自动分析新条目" : "已关闭自动分析：新条目只入库，等你手动分析", ToastKind.Info);
        }
    }

    public int ContentMaxChars
    {
        get => S.ContentMaxChars;
        set { S.ContentMaxChars = Math.Clamp(value, 600, 12000); OnPropertyChanged(); }
    }

    // ---------------- crawl ----------------

    public bool UseProxy
    {
        get => S.CrawlUseProxy;
        set { S.CrawlUseProxy = value; OnPropertyChanged(); }
    }

    public string ProxyUrl
    {
        get => S.ProxyUrl;
        set { S.ProxyUrl = value; OnPropertyChanged(); }
    }

    public bool IgnoreCert
    {
        get => S.IgnoreCertificateErrors;
        set { S.IgnoreCertificateErrors = value; OnPropertyChanged(); }
    }

    public int TimeoutSeconds
    {
        get => S.CrawlTimeoutSeconds;
        set { S.CrawlTimeoutSeconds = Math.Clamp(value, 5, 120); OnPropertyChanged(); }
    }

    public SourceSite? SelectedSource
    {
        get => _selectedSource;
        set => Set(ref _selectedSource, value);
    }

    public void AddSource()
    {
        var s = new SourceSite
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..6],
            Name = "新信息源",
            Category = "自定义",
            HomeUrl = "https://",
            ListUrls = new List<string> { "https://" },
            Accent = "#0E9384",
            MaxItemsPerRun = 8
        };
        State.Sources.Add(s);
        State.MarkDirty("sources");
        SelectedSource = s;
        _root.ShowToast("已新增信息源，请在右侧填写地址", ToastKind.Info);
    }

    public void RemoveSource(SourceSite s)
    {
        if (s.Builtin)
        {
            _root.ShowToast("内置信息源建议停用而非删除", ToastKind.Info);
            return;
        }
        if (MessageBox.Show($"删除信息源「{s.Name}」？已抓取的信息会保留。", "删除信息源",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        State.Sources.Remove(s);
        State.MarkDirty("sources");
    }

    public void ToggleSource(SourceSite s)
    {
        s.Enabled = !s.Enabled;
        State.MarkDirty("sources");
        OnPropertyChanged(nameof(Sources));
    }

    public async void TestSource(SourceSite s)
    {
        if (s == null) return;
        var url = !string.IsNullOrWhiteSpace(s.HomeUrl) ? s.HomeUrl : s.ListUrls.FirstOrDefault() ?? "";
        if (string.IsNullOrWhiteSpace(url)) { _root.ShowToast("请先填写地址", ToastKind.Error); return; }
        DataStatus = $"正在测试「{s.Name}」…";
        try
        {
            using var web = new WebClientService(S);
            var scoring = new ScoringService(State.Keywords);
            var crawler = new CrawlService(web, S, scoring);
            var result = await crawler.CrawlSiteAsync(s, State.Articles.ToList());
            DataStatus = result.Ok
                ? $"「{s.Name}」连通正常，解析到 {result.Items.Count} 条新条目"
                : $"「{s.Name}」抓取失败：{result.Status}";
            _root.ShowToast(DataStatus, result.Ok ? ToastKind.Success : ToastKind.Error);
        }
        catch (Exception ex)
        {
            DataStatus = "测试失败：" + ex.Message;
            _root.ShowToast(DataStatus, ToastKind.Error);
        }
    }

    // ---------------- schedule / behaviour ----------------

    public bool DailyEnabled
    {
        get => S.DailyEnabled;
        set { S.DailyEnabled = value; OnPropertyChanged(); OnPropertyChanged(nameof(ScheduleHint)); }
    }

    public string DailyTime
    {
        get => S.DailyTime;
        set { S.DailyTime = value; OnPropertyChanged(); OnPropertyChanged(nameof(ScheduleHint)); }
    }

    public string ScheduleHint
    {
        get
        {
            var parts = new System.Collections.Generic.List<string>();
            if (S.DailyEnabled) parts.Add($"每天 {S.DailyTime} 自动抓取");
            if (S.DigestAutoEnabled) parts.Add($"每天 {S.DigestTime} 自动生成「当天发布」简报");
            if (parts.Count == 0) return "定时抓取与简报自动生成都已关闭；仍可用「立即抓取」和「生成今日简报」。";
            var text = string.Join("；", parts) + "。";
            text += S.RunOnStartup ? "错过（关机/休眠）会在下次启动后补跑。" : "应用需保持运行或开机自启才能按时执行。";
            return text;
        }
    }

    public bool RunOnStartup
    {
        get => S.RunOnStartup;
        set
        {
            S.RunOnStartup = value;
            if (value) StartupService.Enable();
            else StartupService.Disable();
            S.LaunchMinimized = value && S.LaunchMinimized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ScheduleHint));
            _root.ShowToast(value ? "已设置开机自启" : "已取消开机自启", ToastKind.Info);
        }
    }

    public bool LaunchMinimized
    {
        get => S.LaunchMinimized;
        set { S.LaunchMinimized = value; OnPropertyChanged(); }
    }

    public bool ToastOnNew
    {
        get => S.ToastOnNew;
        set { S.ToastOnNew = value; OnPropertyChanged(); }
    }

    public bool CloseToTray
    {
        get => S.CloseToTray;
        set
        {
            if (S.CloseToTray == value) return;
            S.CloseToTray = value;
            _root.State.MarkDirty("settings");
            OnPropertyChanged();
        }
    }

    public int RetentionDays
    {
        get => S.RetentionDays;
        set { S.RetentionDays = Math.Clamp(value, 0, 3650); OnPropertyChanged(); }
    }

    // ---------------- daily digest schedule (v1.2.0) ----------------

    public bool DigestAutoEnabled
    {
        get => S.DigestAutoEnabled;
        set
        {
            if (S.DigestAutoEnabled == value) return;
            S.DigestAutoEnabled = value;
            State.MarkDirty("settings");
            OnPropertyChanged();
            OnPropertyChanged(nameof(DigestHint));
            _root.ShowToast(value ? "已开启每日简报自动生成" : "已关闭每日简报自动生成", ToastKind.Info);
        }
    }

    public string DigestTime
    {
        get => S.DigestTime;
        set { S.DigestTime = value; OnPropertyChanged(); OnPropertyChanged(nameof(DigestHint)); }
    }

    public string DigestHint => S.DigestAutoEnabled
        ? $"每天 {S.DigestTime} 自动汇总「当天发布」的信息；错过（关机/休眠）会在下次启动后补生成。"
        : "已关闭自动生成；仍可在「每日简报」页手动生成。";

    // ---------------- crawl publish-date window (v1.2.0) ----------------

    public int CrawlDateModeIndex
    {
        get
        {
            var index = Array.IndexOf(CrawlWindow.Modes, (S.CrawlDateMode ?? "all").Trim().ToLowerInvariant());
            return index < 0 ? 0 : index;
        }
        set
        {
            if (value is < 0 or > 5) return;
            S.CrawlDateMode = CrawlWindow.Modes[value];
            State.MarkDirty("settings");
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustomCrawlDate));
            OnPropertyChanged(nameof(CrawlWindowHint));
        }
    }

    public bool IsCustomCrawlDate => CrawlDateModeIndex == 5;

    public string CrawlDateFrom
    {
        get => S.CrawlDateFrom;
        set
        {
            S.CrawlDateFrom = value;
            State.MarkDirty("settings");
            OnPropertyChanged();
            OnPropertyChanged(nameof(CrawlWindowHint));
        }
    }

    public string CrawlDateTo
    {
        get => S.CrawlDateTo;
        set
        {
            S.CrawlDateTo = value;
            State.MarkDirty("settings");
            OnPropertyChanged();
            OnPropertyChanged(nameof(CrawlWindowHint));
        }
    }

    public void NotifyCrawlDateChanged()
    {
        OnPropertyChanged(nameof(CrawlDateModeIndex));
        OnPropertyChanged(nameof(IsCustomCrawlDate));
        OnPropertyChanged(nameof(CrawlDateFrom));
        OnPropertyChanged(nameof(CrawlDateTo));
        OnPropertyChanged(nameof(CrawlWindowHint));
    }

    public string CrawlWindowHint
    {
        get
        {
            var window = CrawlWindow.FromSettings(S);
            if (!window.IsBounded)
                return "当前：全部日期（列表页上的旧文章也会抓取）。";
            return $"当前：{window.Describe()}；只抓该时间段内发布的文章。";
        }
    }

    // ---------------- appearance ----------------

    public int ThemeIndex
    {
        get => S.Theme switch { "dark" => 1, "auto" => 2, _ => 0 };
        set
        {
            S.Theme = value switch { 1 => "dark", 2 => "auto", _ => "light" };
            ThemeService.Apply(S.Theme);
            OnPropertyChanged();
            _root.ShowToast("主题已切换", ToastKind.Info);
        }
    }

    public bool IsDarkTheme => ThemeService.IsDark;

    // ---------------- data ----------------

    public string DataDir => State.Store.Root;

    public void OpenDataFolder()
    {
        try { Process.Start(new ProcessStartInfo(State.Store.Root) { UseShellExecute = true }); }
        catch (Exception ex) { _root.ShowToast(ex.Message, ToastKind.Error); }
    }

    public void ExportData(bool includeKeys)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "阅微数据包|*.yuewei|JSON|*.json",
            FileName = $"阅微备份-{DateTime.Now:yyyyMMdd-HHmm}.yuewei"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            ExportStatus = State.ExportBundle(dlg.FileName, includeKeys);
            ExportStatus += " · 可用于迁移或恢复";
            _root.ShowToast(ExportStatus, ToastKind.Success);
        }
        catch (Exception ex) { ExportStatus = "导出失败：" + ex.Message; }
    }

    public void ImportData()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "阅微数据包|*.yuewei;*.json|所有文件|*.*" };
        if (dlg.ShowDialog() != true) return;
        var mode = MessageBox.Show(
            "导入方式：\n\n「是」= 合并（同链接自动去重，保留现有数据）\n「否」= 替换（清空现有信息后导入）\n\n建议先导出当前数据做备份。",
            "导入数据", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (mode == MessageBoxResult.Cancel) return;
        try
        {
            ExportStatus = State.ImportBundle(dlg.FileName, merge: mode == MessageBoxResult.Yes);
            _root.ShowToast(ExportStatus, ToastKind.Success);
            _root.Dashboard.Refresh();
            _root.Inbox.BuildFilters();
            _root.Inbox.Refresh();
        }
        catch (Exception ex) { ExportStatus = "导入失败：" + ex.Message; _root.ShowToast(ExportStatus, ToastKind.Error); }
    }

    public void ChangeDataFolder()
    {
        var folder = PickFolder();
        if (folder == null) return;
        try
        {
            var target = new DataStore(folder);
            State.ExportBundle(System.IO.Path.Combine(target.Root, "migrated.yuewei"), includeKeys: true);
            DataStatus = $"数据包已写入 {target.Root}。迁移到另一台电脑：安装后首次启动前，把数据包放到程序的 data 文件夹，或用「导入数据」恢复。";
            _root.ShowToast("数据已导出到目标文件夹", ToastKind.Success);
        }
        catch (Exception ex) { DataStatus = "迁移失败：" + ex.Message; }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHBrowseForFolder(ref BrowseInfo lpbi);

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool SHGetPathFromIDList(IntPtr pidl, [Out] char[] pszPath);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct BrowseInfo
    {
        public IntPtr hwndOwner;
        public IntPtr pidlRoot;
        public string pszDisplayName;
        public string lpszTitle;
        public uint ulFlags;
        public IntPtr lpfn;
        public IntPtr lParam;
        public int iImage;
    }

    private const uint BifReturnOnlyFsDirs = 0x0001;
    private const uint BifNewDialogStyle = 0x0040;

    private static string? PickFolder()
    {
        var bi = new BrowseInfo
        {
            lpszTitle = "选择数据文件夹",
            ulFlags = BifReturnOnlyFsDirs | BifNewDialogStyle
        };
        var pidl = SHBrowseForFolder(ref bi);
        if (pidl == IntPtr.Zero) return null;
        var buf = new char[260];
        try
        {
            return SHGetPathFromIDList(pidl, buf) ? new string(buf).TrimEnd('\0') : null;
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeCoTaskMem(pidl);
        }
    }

    public void SaveNow()
    {
        State.SaveAllNow();
        DataStatus = "已保存 " + DateTime.Now.ToString("HH:mm:ss");
        _root.ShowToast("设置已保存", ToastKind.Success);
    }

    public void ResetKeywords()
    {
        if (MessageBox.Show("恢复默认关键词？自定义关键词会保留，仅在缺失时补默认项。", "恢复默认关键词",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        foreach (var k in Seed.DefaultKeywords())
            if (State.Keywords.All(x => x.Text != k.Text)) State.Keywords.Add(k);
        State.MarkDirty("keywords");
    }

    public void AddKeyword(string text, string group)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (State.Keywords.Any(k => k.Text == text.Trim()))
        {
            _root.ShowToast("关键词已存在", ToastKind.Info);
            return;
        }
        State.Keywords.Add(new Keyword { Text = text.Trim(), Group = string.IsNullOrWhiteSpace(group) ? "通用" : group.Trim() });
        State.MarkDirty("keywords");
        _root.Inbox.BuildFilters();
        _root.ShowToast("已添加关键词", ToastKind.Success);
    }

    public void RemoveKeyword(Keyword k)
    {
        State.Keywords.Remove(k);
        State.MarkDirty("keywords");
        _root.Inbox.BuildFilters();
    }
}

/// <summary>Registers the app in HKCU Run for auto-start; no admin rights required.</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Yuewei";

    public static void Enable()
    {
        try
        {
            var exe = Environment.ProcessPath ?? "";
            if (string.IsNullOrWhiteSpace(exe)) return;
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            key?.SetValue(ValueName, $"\"{exe}\" --minimized");
        }
        catch (Exception ex) { Log.Warn("设置开机自启失败：" + ex.Message); }
    }

    public static void Disable()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true);
            key?.DeleteValue(ValueName, false);
        }
        catch (Exception ex) { Log.Warn("取消开机自启失败：" + ex.Message); }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) != null;
        }
        catch { return false; }
    }
}
