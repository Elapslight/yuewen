using System.Collections.ObjectModel;
using Yuewei.Models;
using Yuewei.Services;

namespace Yuewei.ViewModels;

/// <summary>Presentation wrapper for an article: everything a card needs, precomputed.</summary>
public sealed class ArticleView : ObservableObject
{
    public Article Model { get; }

    public ArticleView(Article model) => Model = model;

    public string Title => Model.Title;
    public string Url => Model.Url;
    public string SiteName => Model.SiteName;
    public string SourceCategory => Model.SourceCategory;
    public string Category => string.IsNullOrWhiteSpace(Model.Category) ? Model.SourceCategory : Model.Category;
    public string Summary => Model.Summary;
    public bool HasSummary => !string.IsNullOrWhiteSpace(Model.Summary);

    /// <summary>Two-line card excerpt (falls back to the raw body while unanalysed).</summary>
    public string SummaryText
    {
        get
        {
            var s = Model.Summary ?? "";
            if (s.Length <= 150) return s;
            var cut = s.LastIndexOfAny(new[] { '。', '；', '，', ' ' }, Math.Min(148, s.Length - 1));
            if (cut < 60) cut = 148;
            return s[..(cut + 1)] + "…";
        }
    }

    public bool HasPreview => HasSummary || (Model.Content?.Length ?? 0) > 30;

    public string PreviewText
    {
        get
        {
            if (HasSummary) return SummaryText;
            var c = (Model.Content ?? "").Replace('\n', ' ').Trim();
            if (c.Length <= 130) return c;
            return c[..130] + "…";
        }
    }

    public List<string> TopPoints => Model.KeyPoints.Take(3).ToList();
    public List<string> KeyPoints => Model.KeyPoints;
    public bool HasKeyPoints => Model.KeyPoints.Count > 0;
    /// <summary>True when there is an AI result block to annotate (summary and/or key points).</summary>
    public bool HasAnalysis => HasSummary || HasKeyPoints;
    public string TagsText => string.Join(" · ", Model.Tags.Take(4));
    public bool HasTags => Model.Tags.Count > 0;
    public string KeywordsText => string.Join(" · ", Model.KeywordsHit.Take(5));
    public bool HasKeywords => Model.KeywordsHit.Count > 0;
    public int Relevance => Model.Relevance;
    public bool IsStarred => Model.IsStarred;
    public bool IsRead => Model.IsRead;
    public bool IsManual => Model.Manual;
    public string Note => Model.Note;
    public bool HasNote => !string.IsNullOrWhiteSpace(Model.Note);

    public string DateText => Model.PublishedAt is { } p
        ? p.ToString("MM-dd")
        : Model.FetchedAt.ToString("MM-dd");

    public string DateFull => Model.PublishedAt?.ToString("yyyy-MM-dd") ?? "未标注日期";

    public string FetchedText => "抓取 " + Model.FetchedAt.ToString("MM-dd HH:mm");

    public string TimeText
    {
        get
        {
            var t = Model.EffectiveTime;
            var span = DateTime.Now - t;
            var rel = span.TotalMinutes < 60 ? $"{(int)Math.Max(1, span.TotalMinutes)} 分钟前"
                : span.TotalHours < 24 ? $"{(int)span.TotalHours} 小时前"
                : span.TotalDays < 7 ? $"{(int)span.TotalDays} 天前"
                : t.ToString("yyyy-MM-dd");
            // be explicit when the portal didn't expose a publish date
            return Model.PublishedAt.HasValue ? rel : "抓取于 " + rel;
        }
    }

    public string TimeTooltip => Model.PublishedAt is { } p
        ? $"发布：{p:yyyy-MM-dd}\n抓取：{Model.FetchedAt:yyyy-MM-dd HH:mm}"
        : $"抓取：{Model.FetchedAt:yyyy-MM-dd HH:mm}\n（原文未给出发布日期）";

    public string StateText => Model.AnalysisState switch
    {
        AnalysisState.Done => "已分析",
        AnalysisState.Running => "分析中",
        AnalysisState.Pending => "待分析",
        AnalysisState.Skipped => "已跳过",
        AnalysisState.Failed => "分析失败",
        _ => "未分析"
    };

    public string StateIcon => Model.AnalysisState switch
    {
        AnalysisState.Done => "\uE73E",
        AnalysisState.Running => "\uE895",
        AnalysisState.Pending => "\uE823",
        AnalysisState.Skipped => "\uE738",
        AnalysisState.Failed => "\uEA39",
        _ => "\uE946"
    };

    public bool IsDone => Model.AnalysisState == AnalysisState.Done;
    public bool IsPending => Model.AnalysisState is AnalysisState.Pending or AnalysisState.None or AnalysisState.Failed;
    public string ErrorText => Model.AnalysisError;

    public string RelevanceLabel => Relevance switch
    {
        >= 5 => "关键",
        4 => "重要",
        3 => "关注",
        2 => "一般",
        _ => "低"
    };

    /// <summary>Colour for the relevance dot (hex, bound to a brush via converter-free string).</summary>
    public string RelevanceColor => Relevance switch
    {
        >= 5 => "#D93A3A",
        4 => "#E08A00",
        3 => "#2F6FEB",
        2 => "#12A150",
        _ => "#8B96A8"
    };

    public string SourceColor
    {
        get
        {
            try
            {
                var s = AppState.Instance.Sources.FirstOrDefault(x => x.Id == Model.SiteId);
                return s?.Accent ?? "#2F6FEB";
            }
            catch { return "#2F6FEB"; }
        }
    }

    public void RefreshAll() => OnPropertyChanged(string.Empty);
}

public sealed class SourceStatusView
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Color { get; set; } = "#2F6FEB";
    public string Status { get; set; } = "未运行";
    public bool Ok => Status.StartsWith("新增") || Status.StartsWith("无新") || Status.StartsWith("无可");
    public string LastRunAt { get; set; } = "—";
}

/// <summary>Landing page: today at a glance.</summary>
public sealed class DashboardViewModel : ObservableObject
{
    private readonly MainViewModel _root;
    private bool _refreshing;
    public AppState State => _root.State;
    public MainViewModel Root => _root;

    public FastObservableCollection<ArticleView> TopPicks { get; } = new();
    public FastObservableCollection<ArticleView> Recent { get; } = new();
    public FastObservableCollection<SourceStatusView> Sources { get; } = new();

    public DashboardViewModel(MainViewModel root)
    {
        _root = root;
        Refresh();
    }

    public string Greeting
    {
        get
        {
            var h = DateTime.Now.Hour;
            return h switch
            {
                < 6 => "夜深了",
                < 11 => "早上好",
                < 14 => "中午好",
                < 18 => "下午好",
                _ => "晚上好"
            };
        }
    }

    public string TodayText => DateTime.Now.ToString("yyyy年M月d日 dddd", new System.Globalization.CultureInfo("zh-CN"));

    public int TodayNew => State.Articles.Count(a => a.FetchedAt.Date == DateTime.Today);
    public int PendingAnalysis => State.CountPendingAnalysis;
    public int HighValue => State.Articles.Count(a => a.Relevance >= 4);
    public int TotalCount => State.Articles.Count;
    public int StarredCount => State.Articles.Count(a => a.IsStarred);
    public int DoneCount => State.Articles.Count(a => a.AnalysisState == AnalysisState.Done);

    public string LastRunText
    {
        get
        {
            var p = _root.Runner.Progress;
            if (p.Running) return "正在运行";
            if (DateTime.TryParse(State.Settings.LastRunAt, out var at)) return at.ToString("MM-dd HH:mm");
            var log = ReadLastRun();
            return log?.ToString("MM-dd HH:mm") ?? "从未";
        }
    }

    public string DailySlotText => State.Settings.DailyEnabled
        ? $"每日 {State.Settings.DailyTime} 自动抓取"
        : "定时抓取已关闭";

    public bool AiConfigured => _root.Ai.IsConfigured;
    public string AiStatusText => _root.Ai.IsConfigured
        ? $"{State.Settings.Model}"
        : "未配置接口";

    public string DataDir => State.Store.Root;

    private DateTime? ReadLastRun()
    {
        try
        {
            if (!System.IO.File.Exists(State.Store.RunLogFile)) return null;
            var lines = System.IO.File.ReadAllLines(State.Store.RunLogFile);
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var head = lines[i].Split('\t')[0];
                if (DateTime.TryParse(head, out var dt)) return dt;
            }
        }
        catch { }
        return null;
    }

    public void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            TopPicks.ReplaceAll(State.Articles
                .Where(a => a.AnalysisState is AnalysisState.Done or AnalysisState.Pending or AnalysisState.None)
                .Where(a => a.EffectiveTime >= DateTime.Today.AddDays(-7))
                .OrderByDescending(a => a.Relevance)
                .ThenByDescending(a => a.EffectiveTime)
                .Take(4)
                .Select(a => new ArticleView(a)));

            Recent.ReplaceAll(State.Articles
                .OrderByDescending(a => a.EffectiveTime)
                .Take(6)
                .Select(a => new ArticleView(a)));

            Sources.ReplaceAll(State.Sources.Select(s => new SourceStatusView
            {
                Name = s.Name,
                Category = s.Category,
                Color = s.Accent,
                Status = string.IsNullOrWhiteSpace(s.LastStatus) ? "未运行" : s.LastStatus,
                LastRunAt = string.IsNullOrWhiteSpace(s.LastRunAt) ? "—" : s.LastRunAt
            }));

            OnPropertyChanged(nameof(TodayNew));
            OnPropertyChanged(nameof(PendingAnalysis));
            OnPropertyChanged(nameof(HighValue));
            OnPropertyChanged(nameof(TotalCount));
            OnPropertyChanged(nameof(StarredCount));
            OnPropertyChanged(nameof(DoneCount));
            OnPropertyChanged(nameof(LastRunText));
            OnPropertyChanged(nameof(DailySlotText));
            OnPropertyChanged(nameof(AiStatusText));
            OnPropertyChanged(nameof(AiConfigured));
        }
        finally
        {
            _refreshing = false;
        }
    }

    public void ShowInInbox(Article article) => _root.NavigateToArticle(article);

    public void NavigateToInbox() => _root.Navigate("inbox");

    public void NavigateToSettings() => _root.Navigate("settings");
}
