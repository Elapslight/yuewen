using System.Text.RegularExpressions;
using Yuewei.Models;

namespace Yuewei.Services;

/// <summary>
/// Crawl pipeline: list pages → candidate links → article pages → main text.
/// Every stage degrades gracefully: a portal redesign costs recall, never a crash.
/// Link patterns are matched against the *absolute* URL, after resolution.
/// </summary>
public sealed class CrawlService
{
    private readonly WebClientService _web;
    private readonly AppSettings _settings;
    private readonly ScoringService _scoring;
    private readonly CrawlWindow _window;
    private int _filteredByDate;

    public CrawlService(WebClientService web, AppSettings settings, ScoringService scoring)
    {
        _web = web;
        _settings = settings;
        _scoring = scoring;
        _window = CrawlWindow.FromSettings(settings);
    }

    /// <summary>The publish-date window this crawl is restricted to (全部日期 when unbounded).</summary>
    public CrawlWindow Window => _window;

    public event Action<LogEntry>? OnLog;
    public event Action<string>? OnProgress;

    private void Emit(string level, string message) =>
        OnLog?.Invoke(new LogEntry { Level = level, Message = message });

    public sealed class SiteCrawlResult
    {
        public List<Article> Items { get; } = new();
        public string Status { get; set; } = "";
        public bool Ok { get; set; }
        public int PagesFetched { get; set; }
        public int Candidates { get; set; }
        /// <summary>Items skipped because their publish date is outside the requested window.</summary>
        public int FilteredByDate { get; set; }
    }

    public async Task<SiteCrawlResult> CrawlSiteAsync(SourceSite site, IReadOnlyList<Article> existing,
        CancellationToken ct = default)
    {
        var result = new SiteCrawlResult();
        _filteredByDate = 0;
        Emit("info", $"开始抓取「{site.Name}」" +
                     (_window.IsBounded ? $"（只要 {_window.Describe()} 发布的内容）" : ""));
        var seen = new HashSet<string>(
            existing.Where(a => a.SiteId == site.Id).Select(a => Html.CanonicalKey(a.Url)),
            StringComparer.OrdinalIgnoreCase);
        var seenTitles = new HashSet<string>(
            existing.Where(a => a.SiteId == site.Id).Select(a => NormalizeTitle(a.Title)),
            StringComparer.OrdinalIgnoreCase);

        var listUrls = new List<string>();
        if (!string.IsNullOrWhiteSpace(site.HomeUrl)) listUrls.Add(site.HomeUrl);
        listUrls.AddRange(site.ListUrls.Where(u => !string.IsNullOrWhiteSpace(u)));
        listUrls = listUrls.Where(u => !u.Contains("example.gov.cn", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (listUrls.Count == 0)
        {
            result.Status = "未配置列表页";
            return result;
        }

        // ---- 1) gather candidates ----
        var candidates = new List<(string url, string title, string context, int score)>();
        var pattern = CompileLinkPattern(site.LinkPattern);
        var consecutiveFailures = 0;
        foreach (var listUrl in listUrls.Take(8))
        {
            ct.ThrowIfCancellationRequested();
            var page = await FetchAsync(listUrl, ct).ConfigureAwait(false);
            if (!page.Ok)
            {
                Emit("warn", $"「{site.Name}」列表页失败：{listUrl} → {page.Error}");
                consecutiveFailures++;
                // a site that refuses three list pages in a row is down or blocking us:
                // stop burning timeouts and move on to the next source
                if (consecutiveFailures >= 3)
                {
                    Emit("warn", $"「{site.Name}」连续 {consecutiveFailures} 个列表页失败，跳过剩余地址");
                    break;
                }
                continue;
            }
            consecutiveFailures = 0;
            result.PagesFetched++;
            var links = Html.ExtractLinks(page.Html);
            var baseUri = new Uri(page.Url);
            var found = new List<(string, string, string, int)>();
            foreach (var link in links)
            {
                var abs = Html.NormalizeUrl(link.Href, baseUri);
                if (string.IsNullOrWhiteSpace(abs)) continue;
                if (!IsSameDomain(abs, baseUri)) continue;
                if (IsLikelyAsset(abs)) continue;
                if (pattern != null && !pattern.IsMatch(abs)) continue;
                var key = Html.CanonicalKey(abs);
                if (seen.Contains(key)) continue;
                if (IsLikelyListPage(abs, link.Text)) continue;
                // Date window pre-filter: list pages usually show the publish date next to the
                // link, so obviously old articles are skipped before we pay for a detail fetch.
                if (_window.IsBounded)
                {
                    var listDate = Html.ParseDate(link.Context) ?? Html.ParseDate(link.Text) ?? Html.ParseDate(abs);
                    if (listDate is { } ld && !_window.Contains(ld)) { _filteredByDate++; continue; }
                }
                var score = CandidateScore(link.Text, link.Context);
                found.Add((abs, link.Text, link.Context, score));
            }
            candidates.AddRange(found);
            OnProgress?.Invoke($"{site.Name}：{found.Count} 条候选");
        }
        result.Candidates = candidates.Count;

        // ---- 2) rank + dedupe ----
        var ranked = candidates
            .GroupBy(c => Html.CanonicalKey(c.url), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.score).First())
            .Where(c => !seenTitles.Contains(NormalizeTitle(c.title)))
            .OrderByDescending(c => c.score)
            .Take(Math.Clamp(site.MaxItemsPerRun, 1, 60))
            .ToList();

        if (ranked.Count == 0)
        {
            result.Ok = result.PagesFetched > 0;
            result.Status = result.PagesFetched > 0 ? "无新条目" : "列表页全部失败";
            Emit(result.Ok ? "info" : "warn", $"「{site.Name}」{result.Status}");
            return result;
        }

        // ---- 3) fetch article pages ----
        var gate = new SemaphoreSlim(3);
        var bag = new System.Collections.Concurrent.ConcurrentBag<Article>();
        var tasks = ranked.Select(async cand =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                var page = await FetchAsync(cand.url, ct).ConfigureAwait(false);
                if (!page.Ok) return;
                var article = BuildArticle(site, page.Html, page.Url.Length > 0 ? page.Url : cand.url,
                    cand.title, cand.context);
                if (article == null) return;
                bag.Add(article);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Emit("warn", $"「{site.Name}」条目解析失败 {cand.url}：{ex.Message}");
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);

        result.Items.AddRange(bag.OrderByDescending(a => a.PublishedAt ?? a.FetchedAt));
        result.FilteredByDate = _filteredByDate;
        result.Ok = result.Items.Count > 0 || result.PagesFetched > 0;
        result.Status = result.Items.Count > 0 ? $"新增 {result.Items.Count} 条" : "无可入库条目";
        if (result.FilteredByDate > 0)
        {
            result.Status += $"（发布日期过滤 {result.FilteredByDate} 条）";
            Emit("info", $"「{site.Name}」按发布日期（{_window.Describe()}）跳过 {result.FilteredByDate} 条");
        }
        Emit(result.Items.Count > 0 ? "ok" : "info", $"「{site.Name}」{result.Status}");
        return result;
    }

    /// <summary>Some hosts still answer on plain HTTP when their TLS handshake is broken
    /// through a corporate proxy; retry once rather than dropping the source.</summary>
    private async Task<WebClientService.FetchResult> FetchAsync(string url, CancellationToken ct)
    {
        var r = await _web.GetHtmlAsync(url, ct).ConfigureAwait(false);
        if (r.Ok) return r;
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var alt = "http://" + url[8..];
            var r2 = await _web.GetHtmlAsync(alt, ct).ConfigureAwait(false);
            if (r2.Ok) return r2;
        }
        return r;
    }

    private Article? BuildArticle(SourceSite site, string html, string url, string listTitle, string context)
    {
        if (string.IsNullOrWhiteSpace(html) || html.Length < 400) return null;

        var meta = Html.ExtractMetadata(html);
        var title = !string.IsNullOrWhiteSpace(meta.Title) ? meta.Title : Html.DetectTitle(html);
        if (title.Length < 6) title = listTitle;
        title = Regex.Replace(title, @"^\s*[\[\(【][^\]\)】]{2,12}[\]\)】]\s*", "");
        title = Html.Clean(title);
        if (title.Length < 6) return null;
        if (_settings.FilterDedup && Regex.IsMatch(title, @"^(404|页面不存在|网站地图|首页)", RegexOptions.IgnoreCase))
            return null;

        var body = Html.ExtractMainText(html, site.ContentSelector);
        if (body.Length < 80) return null;
        body = Html.CleanArticleBody(body, title);
        if (body.Length < 60) return null;

        // date: meta > page scan > list context > body head > URL
        var published = meta.PubDate
                        ?? Html.ParseDateFromPage(html)
                        ?? Html.ParseDate(context)
                        ?? Html.ParseDate(body.Length > 400 ? body[..400] : body)
                        ?? Html.ParseDate(url);
        if (published is { } pd && pd > DateTime.Now.AddDays(2)) published = null;
        // Date window (second gate): the detail page's own publish date wins over the list text.
        if (_window.IsBounded && published is { } windowed && !_window.Contains(windowed))
        {
            System.Threading.Interlocked.Increment(ref _filteredByDate);
            return null;
        }

        var hits = _scoring.Score(title, body);
        return new Article
        {
            Title = title,
            Url = url,
            SiteId = site.Id,
            SiteName = site.Name,
            SourceCategory = site.Category,
            PublishedAt = published,
            FetchedAt = DateTime.Now,
            Content = body.Length > 20000 ? body[..20000] : body,
            Author = meta.Source,
            KeywordsHit = hits.matches.Select(m => m.Keyword).Distinct().ToList(),
            Relevance = hits.score,
            AnalysisState = AnalysisState.None
        };
    }

    private static Regex? CompileLinkPattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return null;
        try { return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled); }
        catch { return null; }
    }

    private static bool IsSameDomain(string url, Uri baseUri)
    {
        try
        {
            var u = new Uri(url);
            var b = baseUri.Host;
            var h = u.Host;
            return h.Equals(b, StringComparison.OrdinalIgnoreCase)
                   || h.EndsWith("." + b, StringComparison.OrdinalIgnoreCase)
                   || b.EndsWith("." + h, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static bool IsLikelyAsset(string url)
    {
        var u = url.ToLowerInvariant();
        return u.EndsWith(".jpg") || u.EndsWith(".jpeg") || u.EndsWith(".png") || u.EndsWith(".gif")
               || u.EndsWith(".pdf") || u.EndsWith(".doc") || u.EndsWith(".docx") || u.EndsWith(".xls")
               || u.EndsWith(".xlsx") || u.EndsWith(".zip") || u.EndsWith(".rar") || u.EndsWith(".mp4")
               || u.EndsWith(".css") || u.EndsWith(".js") || u.EndsWith(".ico") || u.EndsWith(".wav")
               || u.EndsWith(".ofd");
    }

    private static bool IsLikelyListPage(string url, string text)
    {
        var u = url.ToLowerInvariant();
        if (u.EndsWith("/") || u.EndsWith("index.html") || u.EndsWith("index.htm") || u.EndsWith("index.shtml"))
            return true;
        if (Regex.IsMatch(text, @"^(更多|更多>>|下一页|首页|尾页|上一页|返回|English|登录|注册)$")) return true;
        if (Regex.IsMatch(u, @"/(column|col|node|channel)/")) return true;
        return false;
    }

    private static int CandidateScore(string text, string context)
    {
        var score = 0;
        var len = text.Length;
        if (len is >= 10 and <= 80) score += 3;
        else if (len is >= 6 and <= 120) score += 1;
        else score -= 3;
        if (Html.CountCjk(text) >= 8) score += 2;
        if (Html.ParseDate(context) != null) score += 3;
        if (Regex.IsMatch(text, @"(通知|意见|方案|规划|办法|决定|公告|发布|批复|政策|措施|条例|细则|解读|意见稿|指引|公示)"))
            score += 3;
        if (Regex.IsMatch(text, @"(招聘|中标|采购|报名|图片|视频|专题|图集|访谈|直播|招标|废标)")) score -= 2;
        if (len < 8) score -= 4;
        return score;
    }

    public static string NormalizeTitle(string title)
    {
        var t = Regex.Replace(title ?? "",
            @"[\s\u00A0\u3000·:：;；,，.。!！?？、\-—–_（）()【】《》〈〉「」『』\[\]""'“”‘’<>]", "");
        return t.ToLowerInvariant();
    }
}
