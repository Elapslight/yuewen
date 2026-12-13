using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using Yuewei.Models;
using Yuewei.Services;

namespace Yuewei.ViewModels;

/// <summary>信息流: browse everything by source, keyword, relevance and state.</summary>
public sealed class InboxViewModel : ObservableObject
{
    private readonly MainViewModel _root;
    public AppState State => _root.State;

    public FastObservableCollection<ArticleView> Items { get; } = new();
    public FastObservableCollection<FilterChip> SourceFilters { get; } = new();
    public FastObservableCollection<FilterChip> KeywordFilters { get; } = new();
    private bool _refreshing;

    private string _search = "";
    private string _sourceFilter = "全部";
    private string _keywordFilter = "全部";
    private bool _onlyImportant;
    private bool _onlyUnread;
    private bool _onlyStarred;
    private bool _onlyDone;
    private ArticleView? _selected;
    private string _sortMode = "最新发布";
    private string _countText = "";
    private bool _detailOnly;

    public InboxViewModel(MainViewModel root)
    {
        _root = root;
        BuildFilters();
        Refresh();
        State.Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.DetailSideBySide)) NotifyDetailLayout();
        };
    }

    public AppState App => State;
    public MainViewModel Root => _root;

    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value)) Refresh(); }
    }

    public string SortMode
    {
        get => _sortMode;
        set { if (Set(ref _sortMode, value)) Refresh(); }
    }

    public List<string> SortModes { get; } = new() { "最新发布", "最新抓取", "最相关", "最早发布" };

    public bool OnlyImportant
    {
        get => _onlyImportant;
        set { if (Set(ref _onlyImportant, value)) Refresh(); }
    }

    public bool OnlyUnread
    {
        get => _onlyUnread;
        set { if (Set(ref _onlyUnread, value)) Refresh(); }
    }

    public bool OnlyStarred
    {
        get => _onlyStarred;
        set { if (Set(ref _onlyStarred, value)) Refresh(); }
    }

    public bool OnlyDone
    {
        get => _onlyDone;
        set { if (Set(ref _onlyDone, value)) Refresh(); }
    }

    public ArticleView? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            if (value != null && !value.IsRead)
            {
                value.Model.IsRead = true;
                value.RefreshAll();
                State.MarkDirty("articles");
            }
            if (value == null) SetDetailOnly(false);
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectedModel));
            DetailRefresh?.Invoke();
        }
    }

    public bool HasSelection => Selected != null;
    public Article? SelectedModel => Selected?.Model;

    /// <summary>Reader mode: the detail pane takes the whole 信息流 module (and the whole
    /// window in focus mode). Only meaningful while an article is selected.</summary>
    public bool IsDetailOnly
    {
        get => _detailOnly;
        set
        {
            if (!Set(ref _detailOnly, value && Selected != null)) return;
            OnPropertyChanged(nameof(DetailOnlyHint));
        }
    }

    public string DetailOnlyHint => IsDetailOnly ? "还原左右分栏" : "详情占满内容区";

    private void SetDetailOnly(bool value) => IsDetailOnly = value;

    // ---------------- AI 结果 / 正文 的排列方式 ----------------

    /// <summary>Switch the 信息详情 layout between stacked（上下）and side-by-side（左右）。
    /// The ratio itself is dragged on the splitter and stored in DetailSplit.</summary>
    public void ToggleDetailLayout()
    {
        State.Settings.DetailSideBySide = !State.Settings.DetailSideBySide;
        State.MarkDirty("settings");
        NotifyDetailLayout();
    }

    public void NotifyDetailLayout()
    {
        OnPropertyChanged(nameof(DetailLayoutLabel));
        OnPropertyChanged(nameof(DetailLayoutTip));
    }

    /// <summary>Header toggle label: the arrangement currently in use (clicking switches it).</summary>
    public string DetailLayoutLabel => State.Settings.DetailSideBySide ? "排版：左右" : "排版：上下";

    public string DetailLayoutTip
    {
        get
        {
            var current = State.Settings.DetailSideBySide ? "左右并排" : "上下排列";
            var next = State.Settings.DetailSideBySide ? "上下" : "左右";
            return $"AI 分析结果与正文当前{current}，点击切换为{next}（拖动中间的分隔条可调占比，双击还原）";
        }
    }

    /// <summary>Raised (UI thread) when the AI result of the selected article changed,
    /// so the detail page reloads the AI block without the user reselecting the row.</summary>
    public event Action? AnalysisRefresh;

    public void OnArticleUpdated(Article article)
    {
        if (Selected == null || Selected.Model.Id != article.Id) return;
        Selected.RefreshAll();
        AnalysisRefresh?.Invoke();
        OnPropertyChanged(nameof(SelectedModel));
    }

    public string CountText
    {
        get => _countText;
        private set => Set(ref _countText, value);
    }

    public event Action? DetailRefresh;

    public void BuildFilters()
    {
        var sources = new List<FilterChip>
        {
            new() { Value = "全部", Label = "全部来源", Selected = _sourceFilter == "全部" }
        };
        sources.AddRange(State.SourceCategories.Select(c =>
            new FilterChip { Value = c, Label = c, Selected = _sourceFilter == c }));
        sources.AddRange(State.Sources.Where(s => s.Enabled).Select(s =>
            new FilterChip { Value = "site:" + s.Id, Label = s.Name, Selected = _sourceFilter == "site:" + s.Id }));
        SourceFilters.ReplaceAll(sources);

        var keywordGroups = new List<FilterChip>
        {
            new() { Value = "全部", Label = "全部关键词", Selected = _keywordFilter == "全部" }
        };
        keywordGroups.AddRange(State.Keywords.Where(k => k.Enabled).Select(k => k.Group).Distinct().Select(g =>
            new FilterChip { Value = g, Label = "#" + g, Selected = _keywordFilter == g }));
        KeywordFilters.ReplaceAll(keywordGroups);
    }

    public void SetSourceFilter(FilterChip chip)
    {
        _sourceFilter = chip.Value;
        foreach (var c in SourceFilters) c.Selected = c.Value == chip.Value;
        Refresh();
    }

    public void SetKeywordFilter(FilterChip chip)
    {
        _keywordFilter = chip.Value;
        foreach (var c in KeywordFilters) c.Selected = c.Value == chip.Value;
        Refresh();
    }

    public void Refresh()
    {
        var q = State.Articles.AsEnumerable();

        if (_sourceFilter.StartsWith("site:"))
        {
            var id = _sourceFilter[5..];
            q = q.Where(a => a.SiteId == id);
        }
        else if (_sourceFilter != "全部")
        {
            q = q.Where(a => a.SourceCategory == _sourceFilter);
        }

        if (_keywordFilter != "全部")
        {
            var groups = State.Keywords.Where(k => k.Group == _keywordFilter).Select(k => k.Text).ToHashSet();
            q = q.Where(a => a.KeywordsHit.Any(k => groups.Contains(k)));
        }

        if (!string.IsNullOrWhiteSpace(_search))
        {
            var s = _search.Trim();
            q = q.Where(a =>
                a.Title.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                a.Summary.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                a.Content.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                a.Tags.Any(t => t.Contains(s, StringComparison.OrdinalIgnoreCase)) ||
                a.SiteName.Contains(s, StringComparison.OrdinalIgnoreCase));
        }

        if (_onlyImportant) q = q.Where(a => a.Relevance >= 4);
        if (_onlyUnread) q = q.Where(a => !a.IsRead);
        if (_onlyStarred) q = q.Where(a => a.IsStarred);
        if (_onlyDone) q = q.Where(a => a.AnalysisState == AnalysisState.Done);

        // Always sort on the *displayed* time (publish date, falling back to fetch time),
        // otherwise a stale article fetched today jumps above a fresh one and looks wrong.
        q = _sortMode switch
        {
            "最相关" => q.OrderByDescending(a => a.Relevance).ThenByDescending(a => a.EffectiveTime),
            "最新抓取" => q.OrderByDescending(a => a.FetchedAt).ThenByDescending(a => a.PublishedAt),
            "最早发布" => q.OrderBy(a => a.EffectiveTime),
            _ => q.OrderByDescending(a => a.EffectiveTime).ThenByDescending(a => a.FetchedAt)
        };

        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var list = q.Select(a => new ArticleView(a)).ToList();
            Items.ReplaceAll(list);
            CountText = $"共 {list.Count} 条";
        }
        finally
        {
            _refreshing = false;
        }
    }

    public void FocusArticle(Article article)
    {
        var match = Items.FirstOrDefault(i => i.Model.Id == article.Id);
        if (match == null)
        {
            _search = "";
            _sourceFilter = "全部";
            _onlyImportant = _onlyUnread = _onlyStarred = _onlyDone = false;
            OnPropertyChanged(nameof(Search));
            OnPropertyChanged(nameof(OnlyImportant));
            OnPropertyChanged(nameof(OnlyUnread));
            OnPropertyChanged(nameof(OnlyStarred));
            OnPropertyChanged(nameof(OnlyDone));
            Refresh();
            match = Items.FirstOrDefault(i => i.Model.Id == article.Id);
        }
        Selected = match;
    }

    public void Select(ArticleView v) => Selected = v;

    public void ToggleStar(ArticleView v)
    {
        v.Model.IsStarred = !v.Model.IsStarred;
        v.RefreshAll();
        State.MarkDirty("articles");
        if (_onlyStarred) Refresh();
    }

    public void ToggleRead(ArticleView v)
    {
        v.Model.IsRead = !v.Model.IsRead;
        v.RefreshAll();
        State.MarkDirty("articles");
        if (_onlyUnread) Refresh();
    }

    public void Delete(ArticleView v)
    {
        if (MessageBox.Show($"删除《{v.Title}》？此操作不可撤销。", "删除信息",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        State.RemoveArticle(v.Model);
        if (ReferenceEquals(Selected, v)) Selected = null;
        Refresh();
    }

    public void OpenUrl(ArticleView v)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(v.Url)) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(v.Url) { UseShellExecute = true });
        }
        catch (Exception ex) { _root.ShowToast("无法打开链接：" + ex.Message, ToastKind.Error); }
    }

    public void AnalyzeOne(ArticleView v)
    {
        if (!_root.EnsureAiConfigured("分析这条信息")) return;
        v.Model.AnalysisState = AnalysisState.Pending;
        _root.Queue.Enqueue(new[] { v.Model });
        _root.ShowToast("已加入分析队列", ToastKind.Info);
        v.RefreshAll();
        OnPropertyChanged(nameof(SelectedModel));
    }

    public void AnalyzeVisible()
    {
        if (!_root.EnsureAiConfigured("分析当前列表")) return;
        var targets = Items.Where(i => i.IsPending).Select(i => i.Model).ToList();
        if (targets.Count == 0) { _root.ShowToast("没有待分析的条目", ToastKind.Info); return; }
        _root.Queue.Enqueue(targets);
        _root.ShowToast($"已加入 {targets.Count} 条到分析队列", ToastKind.Success);
        Refresh();
    }

    public void MarkAllRead()
    {
        foreach (var a in State.Articles) a.IsRead = true;
        State.MarkDirty("articles");
        Refresh();
    }

    public void SaveNote(Article article, string note)
    {
        article.Note = note;
        State.MarkDirty("articles");
    }
}

public sealed class FilterChip : ObservableObject
{
    private bool _selected;
    public string Value { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }
}
