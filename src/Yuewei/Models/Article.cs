namespace Yuewei.Models;

/// <summary>A crawlable information source. Adding a site = adding one of these,
/// either in the UI or by editing sources.json.</summary>
public sealed class SourceSite : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Display grouping: 国家政策 / 地方政务 / 部委发布 / 自定义 …</summary>
    public string Category { get; set; } = "国家政策";
    public string HomeUrl { get; set; } = "";
    /// <summary>List pages to crawl. The homepage is always tolerated.</summary>
    public List<string> ListUrls { get; set; } = new();
    /// <summary>Optional regex filtering candidate article URLs (empty = heuristics).</summary>
    public string LinkPattern { get; set; } = "";
    /// <summary>Optional regex for the article body container (empty = auto heuristic).</summary>
    public string ContentSelector { get; set; } = "";
    public string Charset { get; set; } = "auto";
    public bool Enabled { get; set; } = true;
    public int MaxItemsPerRun { get; set; } = 12;
    /// <summary>Health telemetry, displayed in settings.</summary>
    public string LastRunAt { get; set; } = "";
    public string LastStatus { get; set; } = "";
    public int LastCount { get; set; }
    public string Accent { get; set; } = "#2F6FEB";
    public bool Builtin { get; set; }

    /// <summary>Editor helper: the list URLs as newline-separated text.</summary>
    public string ListUrlsText
    {
        get => string.Join(Environment.NewLine, ListUrls ?? new List<string>());
        set => ListUrls = (value ?? "")
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    public bool HasNameText => !string.IsNullOrWhiteSpace(Name);
}

public enum AnalysisState
{
    None = 0,
    Pending = 1,
    Running = 2,
    Done = 3,
    Failed = 4,
    Skipped = 5
}

/// <summary>One fetched piece of content.</summary>
public sealed class Article : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string SiteId { get; set; } = "";
    public string SiteName { get; set; } = "";
    /// <summary>Source grouping, e.g. 国家政策.</summary>
    public string SourceCategory { get; set; } = "";
    /// <summary>Content category chosen by the user or the analyser.</summary>
    public string Category { get; set; } = "";
    public DateTime? PublishedAt { get; set; }
    public DateTime FetchedAt { get; set; } = DateTime.Now;
    public string Content { get; set; } = "";
    public string Author { get; set; } = "";

    /// <summary>Rich-text overlay for the body (highlight / colour / bold), stored as
    /// FlowDocument XAML. Empty means "show the plain Content"; the original crawl text
    /// in Content is never overwritten, so AI analysis and re-rendering stay reproducible.</summary>
    public string AnnotationXaml { get; set; } = "";

    /// <summary>User-chosen base font size for the annotation layer (0 = default 13.5).
    /// Per-selection sizes are stored inline in <see cref="AnnotationXaml"/>.</summary>
    public double AnnotationFontSize { get; set; }

    /// <summary>Annotations (highlight / colour / bold / size) on the AI result block
    /// (摘要 + 关键要点), stored as FlowDocument XAML. Reset when the article is re-analysed.
    /// The AI fields themselves are never modified.</summary>
    public string AnalysisXaml { get; set; } = "";

    /// <summary>User-chosen base font size for the AI result block (0 = default 13.5).</summary>
    public double AnalysisFontSize { get; set; }

    public AnalysisState AnalysisState { get; set; }
    public string Summary { get; set; } = "";
    public List<string> KeyPoints { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public List<string> KeywordsHit { get; set; } = new();
    public int Relevance { get; set; }
    public string AnalysisModel { get; set; } = "";
    public DateTime? AnalyzedAt { get; set; }
    public string AnalysisError { get; set; } = "";
    /// <summary>True when the item came from manual paste rather than crawl.</summary>
    public bool Manual { get; set; }

    public bool IsStarred { get; set; }
    public bool IsRead { get; set; }
    public string Note { get; set; } = "";

    /// <summary>Ordering key used everywhere: publish time when known, else the time we fetched it.
    /// Without this, "newest" mixed publish-time text with fetch-time ordering and looked wrong.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime EffectiveTime => PublishedAt ?? FetchedAt;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasPublishTime => PublishedAt.HasValue;
}
