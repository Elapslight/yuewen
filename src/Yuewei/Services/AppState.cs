using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Yuewei.Models;

namespace Yuewei.Services;

/// <summary>Application state: the single source of truth shared by all views.
/// Persistence is debounced and always off the UI thread's critical path.</summary>
public sealed class AppState : ObservableObject
{
    public static AppState Instance { get; } = new();

    public DataStore Store { get; private set; } = null!;

    /// <summary>True after Load() succeeded — crash logging uses it to decide where to write.</summary>
    public static bool HasLoaded { get; private set; }
    public ObservableCollection<Article> Articles { get; } = new();
    public ObservableCollection<SourceSite> Sources { get; } = new();
    public ObservableCollection<Keyword> Keywords { get; } = new();
    public ObservableCollection<DigestRecord> Digests { get; } = new();
    public ObservableCollection<LogEntry> Logs { get; } = new();

    public AppSettings Settings { get; private set; } = new();

    private readonly DispatcherTimer _saveTimer;
    private readonly HashSet<string> _dirty = new();
    private readonly object _gate = new();

    private AppState()
    {
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _saveTimer.Tick += (_, _) => Flush();
        _saveTimer.Start();
    }

    // ---------------- UI-thread marshalling ----------------

    /// <summary>
    /// ObservableCollection is not thread-safe: the crawl / analyse / digest services run on the
    /// thread pool, and a worker inserting an article while the UI enumerates the same collection
    /// throws "Collection was modified; enumeration operation may not execute". Every mutation and
    /// every off-thread snapshot therefore funnels through the dispatcher. Without a WPF
    /// Application (self-test / headless modes) the action simply runs on the calling thread.
    /// </summary>
    public static T OnUi<T>(Func<T> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess() || dispatcher.HasShutdownStarted) return action();
        try
        {
            return dispatcher.Invoke(action);
        }
        catch (InvalidOperationException)
        {
            // dispatcher is shutting down — last write wins, the process is exiting anyway
            return action();
        }
        catch (TaskCanceledException)
        {
            return action();
        }
    }

    public static void OnUi(Action action) => OnUi(() => { action(); return true; });

    /// <summary>Thread-safe copy for background workers (crawl, analyse, digest, save).</summary>
    public List<Article> SnapshotArticles() => OnUi(() => Articles.ToList());

    public List<DigestRecord> SnapshotDigests() => OnUi(() => Digests.ToList());

    // ---------------- startup ----------------

    public void Load()
    {
        Store = DataStore.OpenDefault();
        Settings = Store.Load(Store.SettingsFile, Seed.DefaultSettings);
        var sources = Store.Load(Store.SourcesFile, Seed.DefaultSources);
        var keywords = Store.Load(Store.KeywordsFile, Seed.DefaultKeywords);
        var articles = Store.Load(Store.ArticlesFile, () => new List<Article>());
        Digests.Clear();
        foreach (var d in Store.Load(Store.DigestsFile, () => new List<DigestRecord>()))
            Digests.Add(d);

        Sources.Clear();
        if (sources.Count == 0) sources = Seed.DefaultSources();
        foreach (var s in sources) Sources.Add(s);

        Keywords.Clear();
        if (keywords.Count == 0) keywords = Seed.DefaultKeywords();
        foreach (var k in keywords) Keywords.Add(k);

        Articles.Clear();
        // sort by the same key the UI uses (publish time, else fetch time)
        foreach (var a in articles.OrderByDescending(a => a.EffectiveTime)) Articles.Add(a);

        foreach (var e in Log.Entries) Logs.Add(e);
        Log.Appended += e => OnUi(() => { if (!Logs.Contains(e)) Logs.Add(e); });

        // migrate: make sure every built-in source exists after upgrades
        foreach (var def in Seed.DefaultSources())
        {
            if (Sources.All(s => s.Id != def.Id))
            {
                Sources.Add(def);
                Log.Info($"已补充默认信息源「{def.Name}」");
            }
        }

        Log.Info($"数据目录：{Store.Root}");
        Log.Info($"载入 {Articles.Count} 条信息 · {Sources.Count} 个信息源 · {Keywords.Count} 个关键词");
        if (Settings.RetentionDays > 0) ApplyRetention();
        HasLoaded = true;
    }

    // ---------------- persistence ----------------

    public void MarkDirty(string what)
    {
        lock (_gate) _dirty.Add(what);
    }

    private void Flush()
    {
        string[] todo;
        lock (_gate)
        {
            todo = _dirty.ToArray();
            _dirty.Clear();
        }
        if (todo.Length == 0) return;
        try
        {
            foreach (var what in todo)
            {
                switch (what)
                {
                    case "articles": Store.Save(Store.ArticlesFile, OnUi(() => Articles.ToList())); break;
                    case "settings": Store.Save(Store.SettingsFile, Settings); break;
                    case "sources": Store.Save(Store.SourcesFile, OnUi(() => Sources.ToList())); break;
                    case "keywords": Store.Save(Store.KeywordsFile, OnUi(() => Keywords.ToList())); break;
                    case "digests": Store.Save(Store.DigestsFile, OnUi(() => Digests.ToList())); break;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("保存失败：" + ex.Message);
        }
    }

    public void SaveAllNow()
    {
        MarkDirty("articles"); MarkDirty("settings"); MarkDirty("sources");
        MarkDirty("keywords"); MarkDirty("digests");
        Flush();
    }

    // ---------------- queries ----------------

    public IEnumerable<Article> BySource(string? category) =>
        OnUi(() => category is null or "全部"
            ? Articles.ToList()
            : Articles.Where(a => a.SourceCategory == category).ToList());

    public List<string> SourceCategories =>
        Sources.Select(s => s.Category).Distinct().OrderBy(c => c).ToList();

    public int CountTodayUnread()
    {
        var today = DateTime.Today;
        return OnUi(() => Articles.Count(a => a.FetchedAt >= today && !a.IsRead));
    }

    public int CountPendingAnalysis => OnUi(() => Articles.Count(a => a.AnalysisState == AnalysisState.Pending));

    public List<Article> ArticlesFetchedOn(DateTime day) =>
        OnUi(() => Articles.Where(a => a.FetchedAt.Date == day).OrderByDescending(a => a.FetchedAt).ToList());

    /// <summary>Articles *published* on <paramref name="day"/> (fetch day when the page had no
    /// date). This is what 每日简报 summarises since v1.2.0 — not everything fetched today.</summary>
    public List<Article> ArticlesPublishedOn(DateTime day) =>
        OnUi(() => Articles.Where(a => (a.PublishedAt ?? a.FetchedAt).Date == day)
            .OrderByDescending(a => a.PublishedAt ?? a.FetchedAt).ToList());

    // ---------------- mutations ----------------

    public bool AddArticle(Article a, out string reason)
    {
        string why = "";
        var added = OnUi(() => AddArticleCore(a, out why));
        reason = why;
        return added;
    }

    private bool AddArticleCore(Article a, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(a.Title) || string.IsNullOrWhiteSpace(a.Url))
        {
            reason = "缺少标题或链接";
            return false;
        }
        var key = Html.CanonicalKey(a.Url);
        var titleKey = CrawlService.NormalizeTitle(a.Title);
        if (Articles.Any(x => Html.CanonicalKey(x.Url) == key))
        {
            reason = "链接重复";
            return false;
        }
        if (a.Manual == false && Articles.Any(x => x.SiteId == a.SiteId && CrawlService.NormalizeTitle(x.Title) == titleKey))
        {
            reason = "标题重复";
            return false;
        }
        Articles.Insert(0, a);
        MarkDirty("articles");
        return true;
    }

    public void RemoveArticle(Article a) => OnUi(() =>
    {
        Articles.Remove(a);
        MarkDirty("articles");
    });

    public void MarkAllRead() => OnUi(() =>
    {
        foreach (var a in Articles) a.IsRead = true;
        MarkDirty("articles");
    });

    public void ApplyRetention() => OnUi(() =>
    {
        if (Settings.RetentionDays <= 0) return;
        var cutoff = DateTime.Now.AddDays(-Settings.RetentionDays);
        var victims = Articles.Where(a => a.FetchedAt < cutoff && !a.IsStarred).ToList();
        foreach (var a in victims) Articles.Remove(a);
        if (victims.Count > 0)
        {
            MarkDirty("articles");
            Log.Info($"按保留策略清理 {victims.Count} 条旧信息（仅删除未收藏）");
        }
    });

    /// <summary>Insert or replace a daily digest (called from the background digest phase).</summary>
    public void UpsertDigest(DigestRecord rec) => OnUi(() =>
    {
        var old = Digests.FirstOrDefault(d => d.Date == rec.Date);
        if (old != null) Digests.Remove(old);
        Digests.Insert(0, rec);
        MarkDirty("digests");
    });

    public void RemoveDigest(DigestRecord rec) => OnUi(() =>
    {
        Digests.Remove(rec);
        MarkDirty("digests");
    });

    // ---------------- backup / migrate ----------------

    public sealed class PortableBundle
    {
        public int Version { get; set; } = 1;
        public string App { get; set; } = "Yuewei";
        public string Author { get; set; } = "Elapslight";
        public DateTime ExportedAt { get; set; } = DateTime.Now;
        public AppSettings? Settings { get; set; }
        public List<Article>? Articles { get; set; }
        public List<SourceSite>? Sources { get; set; }
        public List<Keyword>? Keywords { get; set; }
        public List<DigestRecord>? Digests { get; set; }
    }

    public string ExportBundle(string path, bool includeKeys)
    {
        var (bundle, count) = OnUi(() =>
        {
            var b = new PortableBundle
            {
                Settings = CloneSettings(includeKeys),
                Articles = Articles.ToList(),
                Sources = Sources.ToList(),
                Keywords = Keywords.ToList(),
                Digests = Digests.ToList()
            };
            return (b, Articles.Count);
        });
        var opts = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        System.IO.File.WriteAllText(path, JsonSerializer.Serialize(bundle, opts));
        return $"已导出 {count} 条信息";
    }

    private AppSettings CloneSettings(bool includeKeys) => new()
    {
        Theme = Settings.Theme,
        Accent = Settings.Accent,
        ProviderId = Settings.ProviderId,
        BaseUrl = Settings.BaseUrl,
        ApiKey = includeKeys ? Settings.ApiKey : "",
        Model = Settings.Model,
        Temperature = Settings.Temperature,
        MaxTokens = Settings.MaxTokens,
        Depth = Settings.Depth,
        StreamResponse = Settings.StreamResponse,
        CustomInstruction = Settings.CustomInstruction,
        FilterEnabled = Settings.FilterEnabled,
        FilterRequireKeyword = Settings.FilterRequireKeyword,
        FilterDedup = Settings.FilterDedup,
        FilterAIThreshold = Settings.FilterAIThreshold,
        FilterPreScreenWithAI = Settings.FilterPreScreenWithAI,
        DailyAiBudget = Settings.DailyAiBudget,
        AutoAnalyzeNew = Settings.AutoAnalyzeNew,
        AnalysisConcurrency = Settings.AnalysisConcurrency,
        CrawlUseProxy = Settings.CrawlUseProxy,
        ProxyUrl = Settings.ProxyUrl,
        IgnoreCertificateErrors = Settings.IgnoreCertificateErrors,
        CrawlTimeoutSeconds = Settings.CrawlTimeoutSeconds,
        ContentMaxChars = Settings.ContentMaxChars,
        PreviewOnly = Settings.PreviewOnly,
        DailyEnabled = Settings.DailyEnabled,
        DailyTime = Settings.DailyTime,
        RunOnStartup = Settings.RunOnStartup,
        LaunchMinimized = Settings.LaunchMinimized,
        RetentionDays = Settings.RetentionDays,
        ToastOnNew = Settings.ToastOnNew,
        CloseToTray = Settings.CloseToTray
    };

    /// <summary>Import merges by URL so re-importing a backup never duplicates data.</summary>
    public string ImportBundle(string path, bool merge)
    {
        var json = System.IO.File.ReadAllText(path);
        var bundle = JsonSerializer.Deserialize<PortableBundle>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidDataException("文件格式不正确");

        var added = OnUi(() =>
        {
            if (!merge)
            {
                Articles.Clear();
                Sources.Clear();
                Keywords.Clear();
                Digests.Clear();
            }

            var count = 0;
            foreach (var a in bundle.Articles ?? new List<Article>())
            {
                if (AddArticle(a, out _)) count++;
            }
            foreach (var s in bundle.Sources ?? new List<SourceSite>())
            {
                if (Sources.All(x => x.Id != s.Id)) { Sources.Add(s); }
            }
            foreach (var k in bundle.Keywords ?? new List<Keyword>())
            {
                if (Keywords.All(x => x.Text != k.Text)) { Keywords.Add(k); }
            }
            foreach (var d in bundle.Digests ?? new List<DigestRecord>())
            {
                if (Digests.All(x => x.Id != d.Id)) Digests.Add(d);
            }
            if (bundle.Settings != null && (string.IsNullOrWhiteSpace(Settings.ApiKey) || !merge))
            {
                // keep imported keys only when merging into an unconfigured install
                if (!string.IsNullOrWhiteSpace(bundle.Settings.ApiKey) || !merge)
                    Settings.ApiKey = bundle.Settings.ApiKey;
            }
            return count;
        });
        SaveAllNow();
        return $"已导入 {added} 条信息";
    }
}
