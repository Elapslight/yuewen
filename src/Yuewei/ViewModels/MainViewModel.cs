using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using Yuewei.Models;
using Yuewei.Services;

namespace Yuewei.ViewModels;

/// <summary>Shell view-model: owns services, navigation, and cross-page actions.</summary>
public sealed class MainViewModel : ObservableObject
{
    public AppState State { get; } = AppState.Instance;
    public AiService Ai { get; }
    public AnalysisQueue Queue { get; }
    public RunCoordinator Runner { get; }
    public SchedulerService Scheduler { get; }

    public DashboardViewModel Dashboard { get; }
    public InboxViewModel Inbox { get; }
    public AnalysisViewModel Analysis { get; }
    public ReportsViewModel Reports { get; }
    public StudioViewModel Studio { get; }
    public SettingsViewModel Settings { get; }
    public AboutViewModel About { get; }

    public ObservableCollection<NavItem> NavItems { get; } = new();
    /// <summary>Settings + About, rendered in the sidebar footer and in the focus-mode switcher.</summary>
    public ObservableCollection<NavItem> UtilityNavItems { get; } = new();
    /// <summary>Every module in one list: the focus-mode header switcher binds to this.</summary>
    public ObservableCollection<NavItem> AllNavItems { get; } = new();
    public FastObservableCollection<ToastMessage> Toasts { get; } = new();

    private object _current;
    private NavItem? _selectedNav;
    private string _headerTitle = "概览";
    private string _headerSubtitle = "";
    private string _statusText = "就绪";
    private bool _isBusy;
    private bool _isFocusMode;

    public MainViewModel()
    {
        Ai = new AiService(State.Settings);
        Queue = new AnalysisQueue(State, Ai);
        Runner = new RunCoordinator(State, Queue, Ai);
        Scheduler = new SchedulerService(State, Runner);

        Dashboard = new DashboardViewModel(this);
        Inbox = new InboxViewModel(this);
        Analysis = new AnalysisViewModel(this);
        Reports = new ReportsViewModel(this);
        Studio = new StudioViewModel(this);
        Settings = new SettingsViewModel(this);
        About = new AboutViewModel(this);

        _current = Dashboard;
        BuildNav();

        // Progress arrives from background threads every ~700ms: marshal at Background
        // priority so collection rebuilds never run during a layout/container-generation pass.
        Runner.ProgressChanged += p => Post(() =>
        {
            StatusText = p.Message;
            IsBusy = p.Running;
            if (ReferenceEquals(Current, Dashboard)) Dashboard.Refresh();
        });
        Runner.Toast += m => ShowToast(m, ToastKind.Success);
        Queue.StatusChanged += s => Post(() => StatusText = s);
        // Wake the UI for every article change; the inbox detail uses this to show a fresh
        // AI block immediately (otherwise it only appears after reselecting the row).
        Queue.ArticleUpdated += a => Post(() => Inbox.OnArticleUpdated(a));
        Scheduler.OnNote += m => Application.Current?.Dispatcher.Invoke(() => ShowToast(m, ToastKind.Info));

        State.Settings.PropertyChanged += (_, _) => State.MarkDirty("settings");
    }

    /// <summary>Label of the header "抓取日期" dropdown (v1.3.0): the publish-date window
    /// applied to the next crawl. Kept short so it fits in the title bar.</summary>
    public string CrawlDateShortLabel
    {
        get
        {
            var window = CrawlWindow.FromSettings(State.Settings);
            if (!window.IsBounded) return "全部日期";
            return (State.Settings.CrawlDateMode ?? "all").Trim().ToLowerInvariant() switch
            {
                "today" => "今天发布",
                "last3" => "最近3天",
                "last7" => "最近7天",
                "last30" => "最近30天",
                _ => window.From is { } f && window.To is { } t
                    ? (f == t ? f.ToString("MM-dd") : $"{f:MM-dd}~{t:MM-dd}")
                    : (window.From is { } only ? $"{only:MM-dd} 起" : $"{window.To:MM-dd} 前")
            };
        }
    }

    public string CrawlDateTip
    {
        get
        {
            var window = CrawlWindow.FromSettings(State.Settings);
            return window.IsBounded
                ? $"本次抓取只保留 {window.Describe()} 发布的文章（点击可改）"
                : "本次抓取不限发布日期（点击选择今天 / 最近 N 天 / 自定义时间段）";
        }
    }

    /// <summary>Set the publish-date mode from the header dropdown and refresh its label.</summary>
    public void SetCrawlDateMode(string mode)
    {
        State.Settings.CrawlDateMode = (mode ?? "all").Trim().ToLowerInvariant();
        if (State.Settings.CrawlDateMode == "custom")
        {
            // keep whatever custom range is already stored; the dialog fills it in
        }
        State.MarkDirty("settings");
        OnPropertyChanged(nameof(CrawlDateShortLabel));
        OnPropertyChanged(nameof(CrawlDateTip));
        Settings.NotifyCrawlDateChanged();
    }

    /// <summary>Set a custom publish-date range (yyyy-MM-dd strings, either side may be empty).</summary>
    public void SetCrawlDateRange(string from, string to)
    {
        State.Settings.CrawlDateMode = "custom";
        State.Settings.CrawlDateFrom = from ?? "";
        State.Settings.CrawlDateTo = to ?? "";
        State.MarkDirty("settings");
        OnPropertyChanged(nameof(CrawlDateShortLabel));
        OnPropertyChanged(nameof(CrawlDateTip));
        Settings.NotifyCrawlDateChanged();
    }

    public object Current
    {
        get => _current;
        private set => Set(ref _current, value);
    }

    public NavItem? SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (!Set(ref _selectedNav, value) || value == null) return;
            Navigate(value.Key);
        }
    }

    public string HeaderTitle
    {
        get => _headerTitle;
        private set => Set(ref _headerTitle, value);
    }

    public string HeaderSubtitle
    {
        get => _headerSubtitle;
        private set => Set(ref _headerSubtitle, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set => Set(ref _isBusy, value);
    }

    /// <summary>Focus mode: the sidebar folds away and the active module owns the window.
    /// F11 toggles it, Esc leaves it. The choice is persisted with the rest of the layout.</summary>
    public bool IsFocusMode
    {
        get => _isFocusMode;
        private set => Set(ref _isFocusMode, value);
    }

    public string BrandAuthor => "Elapslight";

    private void BuildNav()
    {
        void Add(ObservableCollection<NavItem> target, string key, string label, string icon, string desc) =>
            target.Add(new NavItem { Key = key, Label = label, Icon = icon, Description = desc });

        Add(NavItems, "dashboard", "概览", "\uE80F", "今天的整体情况");
        Add(NavItems, "inbox", "信息流", "\uE8FD", "按来源与分类浏览");
        Add(NavItems, "analysis", "AI 分析", "\uE9D9", "摘要与要点队列");
        Add(NavItems, "reports", "每日简报", "\uE9F9", "自动汇成的日报");
        Add(NavItems, "studio", "工作台", "\uE70F", "粘贴文本，提炼要点");

        Add(UtilityNavItems, "settings", "设置", "\uE713", "接口、信息源与数据");
        Add(UtilityNavItems, "about", "关于", "\uE946", "版本与作者");

        foreach (var n in NavItems) AllNavItems.Add(n);
        foreach (var n in UtilityNavItems) AllNavItems.Add(n);
    }

    public void Navigate(string key)
    {
        object vm;
        string title, sub;
        switch (key)
        {
            case "inbox": vm = Inbox; title = "信息流"; sub = "所有抓取与手动录入的信息，按来源分类"; break;
            case "analysis": vm = Analysis; title = "AI 分析"; sub = "把长文压缩成可判断的信息卡"; break;
            case "reports": vm = Reports; title = "每日简报"; sub = "一天的信息，浓缩成一页"; break;
            case "studio": vm = Studio; title = "工作台"; sub = "粘贴任意文本，即时提炼关键信息"; break;
            case "about": vm = About; title = "关于"; sub = "阅微 · 由 Elapslight 构建"; break;
            case "settings": vm = Settings; title = "设置"; sub = "接口、信息源、关键词与数据迁移"; break;
            default: vm = Dashboard; title = "概览"; sub = "今天的整体情况"; break;
        }
        if (!ReferenceEquals(Current, vm))
        {
            Current = vm;
            if (vm is DashboardViewModel d) d.Refresh();
            if (vm is InboxViewModel i) i.Refresh();
            if (vm is AnalysisViewModel a) a.Refresh();
            if (vm is ReportsViewModel r) r.Refresh();
            if (vm is SettingsViewModel st) st.RefreshDiagnostics();
        }
        HeaderTitle = title;
        HeaderSubtitle = sub;
        foreach (var n in AllNavItems) n.IsCurrent = n.Key == key;
        var nav = NavItems.FirstOrDefault(n => n.Key == key) ?? UtilityNavItems.FirstOrDefault(n => n.Key == key);
        if (nav != null && !ReferenceEquals(_selectedNav, nav))
        {
            _selectedNav = nav;
            OnPropertyChanged(nameof(SelectedNav));
        }
        if (State.Settings.LastModule != key)
        {
            State.Settings.LastModule = key;
            State.MarkDirty("settings");
        }
    }

    // ---------------- modular shell: focus mode & layout ----------------

    /// <summary>Toggle focus mode (sidebar folds away, module fills the window).</summary>
    public void ToggleFocusMode() => SetFocusMode(!IsFocusMode);

    public void ExitFocusMode() => SetFocusMode(false);

    /// <summary>Set focus mode, persist the choice, and (optionally) explain how to leave it.</summary>
    public void SetFocusMode(bool on, bool persist = true, bool silent = false)
    {
        if (IsFocusMode == on) return;
        IsFocusMode = on;
        if (persist)
        {
            State.Settings.FocusMode = on;
            State.MarkDirty("settings");
        }
        if (silent) return;
        ShowToast(on ? "专注模式：当前模块占满窗口，按 F11 或 Esc 退出" : "已退出专注模式",
            ToastKind.Info, on ? 3.6 : 2.2);
    }

    /// <summary>Restore the persisted layout (last module + focus mode) once the window exists.</summary>
    public void RestoreLayout()
    {
        var key = string.IsNullOrWhiteSpace(State.Settings.LastModule) ? "dashboard" : State.Settings.LastModule;
        NavItem? match = AllNavItems.FirstOrDefault(n => n.Key == key);
        Navigate(match?.Key ?? "dashboard");
        SetFocusMode(State.Settings.FocusMode, persist: false, silent: true);
    }

    /// <summary>Clear the layout to a known state (used by the capture / smoke dev modes).</summary>
    public void ResetLayout()
    {
        State.Settings.InboxSplit = 0.58;
        State.Settings.ReportsSplit = 0.28;
        State.Settings.StudioSplit = 0.50;
        State.Settings.DetailSplit = 0.32;
        State.Settings.DetailSideBySide = false;
        Inbox.IsDetailOnly = false;
        Studio.IsResultOnly = false;
        SetFocusMode(false, persist: false, silent: true);
        Navigate("dashboard");
    }

    // ---------------- shared actions ----------------

    /// <summary>True when the AI endpoint is usable. Otherwise shows a small self-dismissing
    /// toast (no blocking dialog) — every "分析" entry point funnels through here so a fresh
    /// install can never crash, and never gets a modal box for a missing key.</summary>
    public bool EnsureAiConfigured(string action = "分析")
    {
        var problem = Ai.ConfigurationProblem;
        if (problem == null) return true;
        ShowToast($"暂时无法{action}：{problem}。请到「设置 › AI 分析接口」配置", ToastKind.Warning, 6);
        return false;
    }

    /// <summary>MessageBox that always belongs to the main window, so it can never open
    /// behind the borderless shell where the user cannot see it. Reserved for destructive
    /// confirmations (e.g. delete); routine feedback uses toasts.</summary>
    public static MessageBoxResult Ask(string text, string title,
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.Information)
    {
        var owner = Application.Current?.MainWindow;
        return owner != null && owner.IsVisible
            ? MessageBox.Show(owner, text, title, buttons, icon)
            : MessageBox.Show(text, title, buttons, icon);
    }

    public AsyncCommand RunAllCommand => _runAll ??= new AsyncCommand(async () =>
    {
        // Never block the run with a dialog: if AI is missing, crawl now and tell the user
        // via a toast that analysis can be补做 later.
        var aiReady = Ai.ConfigurationProblem == null;
        var autoAnalyze = aiReady && State.Settings.AutoAnalyzeNew;
        var dateWindow = CrawlWindow.FromSettings(State.Settings);
        if (!aiReady)
            ShowToast("未配置 AI 接口：本轮只抓取，配置好可在「AI 分析」页补做", ToastKind.Warning, 5);
        else if (!State.Settings.AutoAnalyzeNew)
            ShowToast("已关闭自动分析：本轮只抓取，可在「AI 分析」页手动分析", ToastKind.Info, 4.5);
        else
            ShowToast("开始抓取并分析…", ToastKind.Info);

        await Runner.RunAsync(crawl: true, analyze: autoAnalyze, digest: false);

        // one line, success or failure, disappears by itself
        if (Runner.Progress.Phase == RunPhase.Failed)
        {
            ShowToast("抓取失败：" + Runner.Progress.Message, ToastKind.Error, 7);
        }
        else
        {
            var msg = $"抓取完成：新增 {Runner.Progress.NewItems} 条";
            if (dateWindow.IsBounded) msg += $"（只要 {dateWindow.Describe()} 发布的内容）";
            if (autoAnalyze) msg += $"，分析 {Runner.Progress.Analyzed} 条";
            else if (Runner.Progress.NewItems > 0 && !aiReady) msg += "（未分析，待配置 AI）";
            else if (Runner.Progress.NewItems > 0) msg += "（自动分析已关闭，待手动分析）";
            ShowToast(msg, ToastKind.Success);
        }

        Dashboard.Refresh();
        Inbox.Refresh();
        Analysis.Refresh();
    });
    private AsyncCommand? _runAll;

    public AsyncCommand CrawlOnlyCommand => _crawlOnly ??= new AsyncCommand(async () =>
    {
        ShowToast("开始抓取…", ToastKind.Info);
        await Runner.RunAsync(crawl: true, analyze: false, digest: false);
        ReportRunResult(analyzeRequested: false);
        Dashboard.Refresh();
        Inbox.Refresh();
    });
    private AsyncCommand? _crawlOnly;

    public AsyncCommand AnalyzePendingCommand => _analyzePending ??= new AsyncCommand(async () =>
    {
        if (!EnsureAiConfigured("分析待处理条目")) return;
        ShowToast("开始分析待处理条目…", ToastKind.Info);
        await Runner.RunAsync(crawl: false, analyze: true, digest: false);
        ReportRunResult(analyzeRequested: true, crawl: false);
        Dashboard.Refresh();
        Analysis.Refresh();
    });
    private AsyncCommand? _analyzePending;

    public AsyncCommand GenerateDigestCommand => _digest ??= new AsyncCommand(async () =>
    {
        // No hard AI gate any more: without an AI answer the runner falls back to a local
        // digest, so「生成今日简报」always produces something usable.
        try
        {
            var rec = await Runner.GenerateDigestAsync(DateTime.Today);
            if (rec != null)
            {
                ShowToast(rec.Model.Contains("本地汇总") ? "今日简报已生成（本地汇总，未用 AI）" : "今日简报已生成",
                    ToastKind.Success);
                Reports.Refresh();
                Navigate("reports");
            }
            else
            {
                ShowToast("无法生成简报：" + (string.IsNullOrWhiteSpace(Runner.Progress.Message)
                    ? "今天还没有抓取到信息" : Runner.Progress.Message), ToastKind.Warning, 7);
            }
        }
        catch (Exception ex)
        {
            ShowToast("生成简报失败：" + ex.Message, ToastKind.Error, 7);
        }
    });
    private AsyncCommand? _digest;

    /// <summary>One short toast summarising a finished run — success or failure, nothing else.</summary>
    private void ReportRunResult(bool analyzeRequested, bool crawl = true)
    {
        var p = Runner.Progress;
        if (p.Phase == RunPhase.Failed)
        {
            ShowToast((crawl ? "抓取失败：" : "分析失败：") + p.Message, ToastKind.Error, 7);
            return;
        }
        if (crawl)
        {
            var msg = $"抓取完成：新增 {p.NewItems} 条";
            if (analyzeRequested) msg += $"，分析 {p.Analyzed} 条";
            else if (p.NewItems > 0 && Ai.ConfigurationProblem != null) msg += "（未分析，待配置 AI）";
            ShowToast(msg, ToastKind.Success);
        }
        else
        {
            ShowToast($"分析完成：{p.Analyzed} 条", ToastKind.Success);
        }
    }

    // ---------------- toast ----------------

    /// <summary>Queue a UI update at Background priority (never inside layout).</summary>
    public static void Post(Action action)
    {
        var app = Application.Current;
        if (app == null) { action(); return; }
        if (app.Dispatcher.CheckAccess())
            app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, action);
        else
            app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, action);
    }

    public void ShowToast(string message, ToastKind kind = ToastKind.Info, double seconds = 0)
    {
        // Toast can be raised from a background thread (e.g. "抓到 N 条新信息" after a crawl).
        // ObservableCollection may only be touched on the UI thread — otherwise the ItemsControl
        // that renders the banner sees an inconsistent change sequence and throws.
        var app = Application.Current;
        if (app != null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => ShowToast(message, kind, seconds)));
            return;
        }

        // only keep a short stack; older toasts are noise
        while (Toasts.Count >= 3) Toasts.RemoveAt(0);
        var toast = new ToastMessage { Message = message, Kind = kind };
        Toasts.Add(toast);
        var life = seconds > 0 ? seconds : kind == ToastKind.Error ? 6 : kind == ToastKind.Warning ? 5 : 3.5;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(life) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Toasts.Remove(toast);
        };
        timer.Start();
    }

    public void NavigateToArticle(Article article)
    {
        Navigate("inbox");
        Inbox.FocusArticle(article);
    }
}

public sealed class NavItem : ObservableObject
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Description { get; set; } = "";

    private bool _isCurrent;
    /// <summary>Drives the selected state of both the sidebar button and the focus-mode
    /// header switcher, so the two navigations can never disagree.</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set => Set(ref _isCurrent, value);
    }
}

public enum ToastKind { Info, Success, Warning, Error }

public sealed class ToastMessage
{
    public string Message { get; set; } = "";
    public ToastKind Kind { get; set; }

    public string Icon => Kind switch
    {
        ToastKind.Success => "\uE73E",
        ToastKind.Warning => "\uE7BA",
        ToastKind.Error => "\uEA39",
        _ => "\uE946"
    };

    public string IconColor => Kind switch
    {
        ToastKind.Success => "#5BE49B",
        ToastKind.Warning => "#FFC94D",
        ToastKind.Error => "#FF8A8A",
        _ => "#7FA9FF"
    };
}
