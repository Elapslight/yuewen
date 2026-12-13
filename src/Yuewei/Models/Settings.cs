namespace Yuewei.Models;

/// <summary>A user keyword. Hits drive local pre-filtering and AI prioritisation.</summary>
public sealed class Keyword : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    /// <summary>Grouping shown as a filter chip: 产业 / 财政 / 能源 …</summary>
    public string Group { get; set; } = "通用";
    public bool Enabled { get; set; } = true;
    /// <summary>Higher weight wins when ranking what to analyse first.</summary>
    public int Weight { get; set; } = 1;
    /// <summary>Optional synonyms separated by | , ；</summary>
    public string Aliases { get; set; } = "";
}

public enum ThinkingDepth
{
    Light = 0,
    Standard = 1,
    Deep = 2
}

/// <summary>LLM provider preset.</summary>
public sealed class AiProvider
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string DefaultModel { get; set; } = "";
    public string Hint { get; set; } = "";
}

public sealed class AppSettings : ObservableObject
{
    // ---- Appearance ----
    public string Theme { get; set; } = "light"; // light | dark | auto
    public string Accent { get; set; } = "#2F6FEB";

    // ---- AI ----
    public string ProviderId { get; set; } = "deepseek";
    public string BaseUrl { get; set; } = "https://api.deepseek.com/v1";
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "deepseek-chat";
    public double Temperature { get; set; } = 0.2;
    public int MaxTokens { get; set; } = 1400;
    public ThinkingDepth Depth { get; set; } = ThinkingDepth.Standard;
    /// <summary>Optional: an OpenAI-compatible endpoint that emits reasoning, kept for providers that need it.</summary>
    public bool StreamResponse { get; set; } = false;
    public string CustomInstruction { get; set; } = "";

    // ---- Filtering (cost control) ----
    public bool FilterEnabled { get; set; } = true;
    public bool FilterRequireKeyword { get; set; } = true;
    public bool FilterDedup { get; set; } = true;
    public int FilterAIThreshold { get; set; } = 2;          // local relevance 1..5
    public bool FilterPreScreenWithAI { get; set; } = true;   // cheap relevance call before deep analysis
    public int DailyAiBudget { get; set; } = 60;              // analyses per day, 0 = unlimited
    public bool AutoAnalyzeNew { get; set; } = true;
    public int AnalysisConcurrency { get; set; } = 2;

    // ---- Crawling ----
    public bool CrawlUseProxy { get; set; } = false;
    public string ProxyUrl { get; set; } = "";
    public bool IgnoreCertificateErrors { get; set; } = false;
    public int CrawlTimeoutSeconds { get; set; } = 15;
    public int ContentMaxChars { get; set; } = 4000;
    public bool PreviewOnly { get; set; } = false; // analyse excerpt only → fewer tokens

    // ---- Crawl date window (publish date) ----
    /// <summary>all | today | last3 | last7 | last30 | custom</summary>
    public string CrawlDateMode { get; set; } = "all";
    /// <summary>yyyy-MM-dd; only used when CrawlDateMode == custom.</summary>
    public string CrawlDateFrom { get; set; } = "";
    public string CrawlDateTo { get; set; } = "";

    // ---- Schedule ----
    public bool DailyEnabled { get; set; } = true;
    public string DailyTime { get; set; } = "08:00";
    public bool RunOnStartup { get; set; } = false;
    public bool LaunchMinimized { get; set; } = false;
    /// <summary>yyyy-MM-dd of the last started/completed run — prevents the same-day
    /// catch-up from firing again after a restart, even if the run was interrupted.</summary>
    public string LastRunDate { get; set; } = "";
    /// <summary>yyyy-MM-dd HH:mm of the last started run, shown on the dashboard.</summary>
    public string LastRunAt { get; set; } = "";

    // ---- Daily digest schedule ----
    /// <summary>Generate the daily digest automatically at <see cref="DigestTime"/>.</summary>
    public bool DigestAutoEnabled { get; set; } = true;
    /// <summary>HH:mm; the digest summarises articles *published* that day.</summary>
    public string DigestTime { get; set; } = "20:00";
    /// <summary>yyyy-MM-dd of the last auto-generated digest (manual generation does not set it,
    /// so the 20:00 job still refreshes an earlier manual preview).</summary>
    public string LastDigestDate { get; set; } = "";

    // ---- Behaviour ----
    public string DataFolder { get; set; } = "data";
    public int RetentionDays { get; set; } = 0; // 0 = keep everything
    public bool ToastOnNew { get; set; } = true;
    /// <summary>Closing the main window hides it to the system tray instead of quitting;
    /// the tray menu has an explicit 退出 item.</summary>
    public bool CloseToTray { get; set; } = true;

    // ---- Layout (modular shell) ----
    // These use Set(...) so a TwoWay split binding notifies the shell, which marks
    // settings dirty and persists the layout immediately.
    private double _inboxSplit = 0.58;
    private double _reportsSplit = 0.28;
    private double _studioSplit = 0.50;
    private double _detailSplit = 0.32;
    private bool _detailSideBySide;
    private string _lastModule = "dashboard";
    private bool _focusMode;

    /// <summary>Left pane share of the 信息流 master-detail split (0.2 - 0.8).</summary>
    public double InboxSplit { get => _inboxSplit; set => Set(ref _inboxSplit, Math.Clamp(value, 0.2, 0.8)); }

    /// <summary>Left pane share of the 每日简报 history/preview split.</summary>
    public double ReportsSplit { get => _reportsSplit; set => Set(ref _reportsSplit, Math.Clamp(value, 0.18, 0.7)); }

    /// <summary>Left pane share of the 工作台 input/result split.</summary>
    public double StudioSplit { get => _studioSplit; set => Set(ref _studioSplit, Math.Clamp(value, 0.25, 0.75)); }

    /// <summary>Share of the AI 分析结果 pane vs. the 正文 pane inside 信息详情 (0.15 - 0.85).
    /// In the side-by-side layout it is the width share; in the stacked layout the height share.</summary>
    public double DetailSplit { get => _detailSplit; set => Set(ref _detailSplit, Math.Clamp(value, 0.15, 0.85)); }

    /// <summary>信息详情: AI 结果与正文并排左右显示（true）还是上下显示（false，默认）。</summary>
    public bool DetailSideBySide { get => _detailSideBySide; set => Set(ref _detailSideBySide, value); }

    /// <summary>Last visited module key — the app reopens where the user left off.</summary>
    public string LastModule { get => _lastModule; set => Set(ref _lastModule, value ?? "dashboard"); }

    /// <summary>Focus mode: sidebar hidden, the current module fills the window.</summary>
    public bool FocusMode { get => _focusMode; set => Set(ref _focusMode, value); }
}

/// <summary>A generated daily digest.</summary>
public sealed class DigestRecord : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Date { get; set; } = "";           // yyyy-MM-dd
    public string Markdown { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int ArticleCount { get; set; }
    public string Model { get; set; } = "";

    /// <summary>User annotations (highlight / colour / bold / size) on the rendered digest,
    /// stored as FlowDocument XAML. The generated <see cref="Markdown"/> is never overwritten,
    /// so「还原原文」and re-generation keep working.</summary>
    public string AnnotationXaml { get; set; } = "";

    /// <summary>User-chosen base font size for the digest preview (0 = default).</summary>
    public double AnnotationFontSize { get; set; }

    private bool _isStarred;
    /// <summary>Favourited digests are kept and can be filtered in the history list (v1.4.0).</summary>
    public bool IsStarred
    {
        get => _isStarred;
        set
        {
            if (Set(ref _isStarred, value)) OnPropertyChanged(nameof(StarGlyph));
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string StarGlyph => IsStarred ? "\uE735" : "\uE734";
}

/// <summary>Append-only operation log shown on the dashboard.</summary>
public sealed class LogEntry
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string Level { get; set; } = "info";
    public string Message { get; set; } = "";
}
