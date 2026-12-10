using Yuewei.Models;
using Yuewei.Services;

namespace Yuewei.ViewModels;

/// <summary>工作台: paste any text, get a structured brief. Also files it into the inbox.</summary>
public sealed class StudioViewModel : ObservableObject
{
    private readonly MainViewModel _root;
    public AppState State => _root.State;

    private string _title = "";
    private string _text = "";
    private string _status = "粘贴一段文本，选择深度，然后开始提炼。";
    private int _depthIndex = 1;
    private bool _saveToInbox = true;
    private bool _busy;
    private Article? _result;

    public StudioViewModel(MainViewModel root)
    {
        _root = root;
        _depthIndex = (int)root.State.Settings.Depth;
    }

    public AppState App => State;

    public string TitleHint
    {
        get => _title;
        set => Set(ref _title, value);
    }

    public string Text
    {
        get => _text;
        set
        {
            if (!Set(ref _text, value)) return;
            OnPropertyChanged(nameof(CharCount));
            OnPropertyChanged(nameof(CanAnalyze));
            OnPropertyChanged(nameof(WordHint));
        }
    }

    public int CharCount => _text.Length;

    public string WordHint
    {
        get
        {
            if (_text.Length == 0) return "支持任意长度；建议 300 字以上提炼效果更好";
            var est = Math.Max(1, _text.Length / 2);
            return $"约 {est} 字 · 预计消耗 {Estimate() } tokens（含输出）";
        }
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public int DepthIndex
    {
        get => _depthIndex;
        set
        {
            if (!Set(ref _depthIndex, value) || value is < 0 or > 2) return;
            State.Settings.Depth = (ThinkingDepth)value;
            OnPropertyChanged(nameof(DepthHint));
            OnPropertyChanged(nameof(WordHint));
        }
    }

    public string DepthHint => (ThinkingDepth)Math.Clamp(_depthIndex, 0, 2) switch
    {
        ThinkingDepth.Light => "轻量：约 700 token 输出，只给结论",
        ThinkingDepth.Deep => "深度：约 2600 token 输出，结构化拆解",
        _ => "标准：约 1400 token 输出，概括 + 要点"
    };

    public bool SaveToInbox
    {
        get => _saveToInbox;
        set => Set(ref _saveToInbox, value);
    }

    public bool Busy
    {
        get => _busy;
        private set { if (Set(ref _busy, value)) OnPropertyChanged(nameof(CanAnalyze)); }
    }

    public bool CanAnalyze => !_busy && _text.Trim().Length >= 20;

    public bool HasResult => _result != null;

    /// <summary>Reader mode for the result pane: input folds away and the brief fills the module.
    /// Only meaningful once there is a result.</summary>
    private bool _resultOnly;
    public bool IsResultOnly
    {
        get => _resultOnly;
        set
        {
            if (!Set(ref _resultOnly, value && HasResult)) return;
            OnPropertyChanged(nameof(ResultOnlyHint));
        }
    }

    public string ResultOnlyHint => IsResultOnly ? "还原左右分栏" : "结果占满内容区";

    public string ResultTitle => _result?.Title ?? "";
    public string ResultSummary => _result?.Summary ?? "";
    public List<string> ResultPoints => _result?.KeyPoints ?? new();
    public bool HasPoints => ResultPoints.Count > 0;
    public string ResultTags => string.Join("  ·  ", _result?.Tags ?? new List<string>());
    public bool HasTags => (_result?.Tags.Count ?? 0) > 0;
    public int ResultRelevance => _result?.Relevance ?? 0;
    public string ResultCategory => _result?.Category ?? "";
    public string ResultModel => _result?.AnalysisModel ?? "";
    public DateTime? ResultTime => _result?.AnalyzedAt;

    private int Estimate()
    {
        var input = _text.Length / 1.6;
        var depth = (ThinkingDepth)Math.Clamp(_depthIndex, 0, 2) switch
        {
            ThinkingDepth.Light => 700,
            ThinkingDepth.Deep => 2600,
            _ => 1400
        };
        return (int)(input + depth);
    }

    public void Clear()
    {
        _title = "";
        _text = "";
        _result = null;
        IsResultOnly = false;
        OnPropertyChanged(string.Empty);
        Status = "已清空，可以粘贴新的文本。";
    }

    public async void Analyze()
    {
        if (!CanAnalyze) return;
        if (!_root.EnsureAiConfigured("提炼文本"))
        {
            Status = "尚未配置 AI 接口：" + (_root.Ai.ConfigurationProblem ?? "请在设置中填写");
            return;
        }

        Busy = true;
        Status = "正在提炼关键信息…";
        try
        {
            var article = new Article
            {
                Title = string.IsNullOrWhiteSpace(_title) ? AutoTitle(_text) : _title.Trim(),
                Url = "manual://" + Guid.NewGuid().ToString("N"),
                SiteId = "manual",
                SiteName = "手动录入",
                SourceCategory = "手动文本",
                Content = _text.Trim(),
                FetchedAt = DateTime.Now,
                Manual = true,
                AnalysisState = AnalysisState.None
            };
            var scoring = new ScoringService(State.Keywords);
            var (score, matches) = scoring.Score(article.Title, article.Content);
            article.Relevance = score;
            article.KeywordsHit = matches.Select(m => m.Keyword).Distinct().ToList();

            var result = await _root.Ai.AnalyzeArticleAsync(article);
            article.Summary = result.Summary;
            article.KeyPoints = result.KeyPoints;
            article.Tags = result.Tags.Count > 0 ? result.Tags : article.KeywordsHit.Take(3).ToList();
            article.Category = result.Category;
            article.Relevance = Math.Clamp(result.Relevance, 1, 5);
            article.AnalysisModel = result.Model;
            article.AnalyzedAt = DateTime.Now;
            article.AnalysisState = AnalysisState.Done;
            article.IsRead = true;

            if (_saveToInbox) State.AddArticle(article, out _);
            State.MarkDirty("articles");
            State.SaveAllNow();

            _result = article;
            Status = $"完成 · 相关度 {article.Relevance}/5 · {article.KeyPoints.Count} 条要点";
            OnPropertyChanged(nameof(HasResult));
            OnPropertyChanged(nameof(ResultTitle));
            OnPropertyChanged(nameof(ResultSummary));
            OnPropertyChanged(nameof(ResultPoints));
            OnPropertyChanged(nameof(HasPoints));
            OnPropertyChanged(nameof(ResultTags));
            OnPropertyChanged(nameof(HasTags));
            OnPropertyChanged(nameof(ResultRelevance));
            OnPropertyChanged(nameof(ResultCategory));
            OnPropertyChanged(nameof(ResultModel));
            OnPropertyChanged(nameof(ResultTime));
            _root.ShowToast("提炼完成", ToastKind.Success);
        }
        catch (Exception ex)
        {
            Status = "失败：" + ex.Message;
            _root.ShowToast("提炼失败：" + ex.Message, ToastKind.Error);
        }
        finally
        {
            Busy = false;
        }
    }

    public void CopyResult()
    {
        if (_result == null) return;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("【标题】" + _result.Title);
        sb.AppendLine("【概括】" + _result.Summary);
        if (_result.KeyPoints.Count > 0)
        {
            sb.AppendLine("【要点】");
            for (var i = 0; i < _result.KeyPoints.Count; i++)
                sb.AppendLine($"{i + 1}. {_result.KeyPoints[i]}");
        }
        if (_result.Tags.Count > 0) sb.AppendLine("【标签】" + string.Join("、", _result.Tags));
        try
        {
            System.Windows.Clipboard.SetText(sb.ToString());
            _root.ShowToast("已复制结果", ToastKind.Success);
        }
        catch (Exception ex) { _root.ShowToast("复制失败：" + ex.Message, ToastKind.Error); }
    }

    public void ViewInInbox()
    {
        if (_result != null) _root.NavigateToArticle(_result);
    }

    private static string AutoTitle(string text)
    {
        var firstLine = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length >= 6) ?? "手动录入文本";
        if (firstLine.Length > 40) firstLine = firstLine[..40];
        return firstLine;
    }
}
