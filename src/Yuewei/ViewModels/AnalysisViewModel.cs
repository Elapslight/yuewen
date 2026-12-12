using Yuewei.Models;
using Yuewei.Services;

namespace Yuewei.ViewModels;

/// <summary>AI 分析：the queue, the results, and the two cost switches in one place.</summary>
public sealed class AnalysisViewModel : ObservableObject
{
    private readonly MainViewModel _root;
    public AppState State => _root.State;

    public FastObservableCollection<ArticleView> Items { get; } = new();
    private bool _refreshing;

    private string _tab = "待分析";
    private string _statusLine = "";
    private string _search = "";

    public AnalysisViewModel(MainViewModel root)
    {
        _root = root;
        foreach (var t in new[] { "待分析", "已分析", "已跳过", "失败" })
            Tabs.Add(new TabOption { Label = t, Selected = t == _tab });
        Refresh();
    }

    public AppState App => State;
    public MainViewModel Root => _root;

    public FastObservableCollection<TabOption> Tabs { get; } = new();

    public void SelectTab(TabOption option)
    {
        if (option == null) return;
        foreach (var t in Tabs) t.Selected = ReferenceEquals(t, option);
        Tab = option.Label;
    }

    public string Tab
    {
        get => _tab;
        set { if (Set(ref _tab, value)) Refresh(); }
    }

    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value)) Refresh(); }
    }

    public string StatusLine
    {
        get => _statusLine;
        private set => Set(ref _statusLine, value);
    }

    // ---- switches bound directly to settings ----
    public bool FilterEnabled
    {
        get => State.Settings.FilterEnabled;
        set { State.Settings.FilterEnabled = value; OnPropertyChanged(); }
    }

    public bool AutoAnalyze
    {
        get => State.Settings.AutoAnalyzeNew;
        set
        {
            if (State.Settings.AutoAnalyzeNew == value) return;
            State.Settings.AutoAnalyzeNew = value;
            State.MarkDirty("settings");
            OnPropertyChanged();
            _root.ShowToast(value ? "已开启自动分析新条目" : "已关闭自动分析：新条目只入库，等你手动分析", ToastKind.Info);
        }
    }

    public int DepthIndex
    {
        get => (int)State.Settings.Depth;
        set
        {
            if (value is < 0 or > 2) return;
            State.Settings.Depth = (ThinkingDepth)value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DepthLabel));
        }
    }

    public string DepthLabel => State.Settings.Depth switch
    {
        ThinkingDepth.Light => "轻量 · 一句话定性，最省 token",
        ThinkingDepth.Deep => "深度 · 结构化拆解，细节最全",
        _ => "标准 · 概括 + 要点，日常推荐"
    };

    public string BudgetText => State.Settings.DailyAiBudget <= 0
        ? "不限"
        : $"今日 {_root.Queue.TodayAnalyzed}/{State.Settings.DailyAiBudget}";

    public string PendingCountText => $"待分析 {State.CountPendingAnalysis} 条";
    public string DoneCountText => $"已分析 {State.Articles.Count(a => a.AnalysisState == AnalysisState.Done)} 条";
    public string CostHint => State.Settings.FilterPreScreenWithAI
        ? "过滤已开启：先用本地关键词打分，再用一次极短的 AI 预筛，只有值得的条目才做深度分析。"
        : "过滤已关闭：所有命中条目都会直接进行深度分析，消耗最高。";

    public void Refresh()
    {
        var q = State.Articles.AsEnumerable();
        q = _tab switch
        {
            "已分析" => q.Where(a => a.AnalysisState == AnalysisState.Done),
            "已跳过" => q.Where(a => a.AnalysisState == AnalysisState.Skipped),
            "失败" => q.Where(a => a.AnalysisState == AnalysisState.Failed),
            _ => q.Where(a => a.AnalysisState is AnalysisState.Pending or AnalysisState.None or AnalysisState.Failed or AnalysisState.Running)
        };
        if (!string.IsNullOrWhiteSpace(_search))
        {
            var s = _search.Trim();
            q = q.Where(a => a.Title.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                             a.Summary.Contains(s, StringComparison.OrdinalIgnoreCase));
        }
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var list = q.OrderByDescending(a => a.Relevance).ThenByDescending(a => a.EffectiveTime)
                .Take(120).Select(a => new ArticleView(a)).ToList();
            Items.ReplaceAll(list);
            StatusLine = _root.Runner.Progress.Running
                ? _root.Runner.Progress.Message
                : $"{PendingCountText} · {DoneCountText}";
        }
        finally
        {
            _refreshing = false;
        }
        OnPropertyChanged(nameof(PendingCountText));
        OnPropertyChanged(nameof(DoneCountText));
        OnPropertyChanged(nameof(BudgetText));
        OnPropertyChanged(nameof(CostHint));
        OnPropertyChanged(nameof(DepthLabel));
    }

    public void AnalyzeOne(ArticleView v)
    {
        if (!_root.EnsureAiConfigured("分析这条信息")) return;
        v.Model.AnalysisState = AnalysisState.Pending;
        _root.Queue.Enqueue(new[] { v.Model });
        _root.ShowToast("已加入分析队列", ToastKind.Info);
        Refresh();
    }

    public void AnalyzeAll()
    {
        if (!_root.EnsureAiConfigured("分析待处理条目")) return;
        var targets = State.Articles
            .Where(a => a.AnalysisState is AnalysisState.None or AnalysisState.Pending or AnalysisState.Failed)
            .Where(a => !State.Settings.FilterEnabled || a.Relevance >= State.Settings.FilterAIThreshold)
            .ToList();
        if (targets.Count == 0) { _root.ShowToast("没有待分析条目", ToastKind.Info); return; }
        _root.Queue.Enqueue(targets);
        _root.ShowToast($"已加入 {targets.Count} 条", ToastKind.Success);
        Refresh();
    }

    public void ResetSkipped()
    {
        var skipped = State.Articles.Where(a => a.AnalysisState == AnalysisState.Skipped).ToList();
        foreach (var a in skipped) { a.AnalysisState = AnalysisState.Pending; a.AnalysisError = ""; }
        State.MarkDirty("articles");
        _root.Queue.Enqueue(skipped);
        _root.ShowToast($"已重新排队 {skipped.Count} 条", ToastKind.Success);
        Refresh();
    }

    public void OpenUrl(ArticleView v)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(v.Url) { UseShellExecute = true });
        }
        catch (Exception ex) { _root.ShowToast("无法打开链接：" + ex.Message, ToastKind.Error); }
    }
}

/// <summary>One segmented tab in the analysis header.</summary>
public sealed class TabOption : ObservableObject
{
    private bool _selected;
    public string Label { get; set; } = "";
    public bool Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }
}
