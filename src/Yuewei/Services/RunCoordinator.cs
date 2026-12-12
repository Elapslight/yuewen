using System.Diagnostics;
using System.Text;
using Yuewei.Models;

namespace Yuewei.Services;

public enum RunPhase { Idle, Crawling, Filtering, Analyzing, Digest, Done, Failed }

public sealed class RunProgress
{
    public RunPhase Phase { get; set; } = RunPhase.Idle;
    public string Message { get; set; } = "";
    public int SitesDone { get; set; }
    public int SitesTotal { get; set; }
    public int NewItems { get; set; }
    public int Analyzed { get; set; }
    public bool Running { get; set; }
    public DateTime? LastRunAt { get; set; }
}

/// <summary>
/// Owns one complete "collect → filter → analyse → digest" pass, whether it was
/// triggered by the scheduler, the button, or startup catch-up. Only one pass can
/// run at a time; a second request is queued behind the first.
/// </summary>
public sealed class RunCoordinator
{
    private readonly AppState _state;
    private readonly AnalysisQueue _queue;
    private readonly AiService _ai;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public RunCoordinator(AppState state, AnalysisQueue queue, AiService ai)
    {
        _state = state;
        _queue = queue;
        _ai = ai;
    }

    public RunProgress Progress { get; } = new();
    public event Action<RunProgress>? ProgressChanged;
    public event Action<string>? Toast;

    private void Report(string message, RunPhase phase = RunPhase.Idle)
    {
        Progress.Message = message;
        if (phase != RunPhase.Idle) Progress.Phase = phase;
        ProgressChanged?.Invoke(Progress);
    }

    public async Task RunAsync(bool crawl = true, bool analyze = true, bool digest = false,
        CancellationToken ct = default)
    {
        if (!await _oneAtATime.WaitAsync(0, ct).ConfigureAwait(false))
        {
            Report("已有一轮任务正在运行");
            return;
        }
        var sw = Stopwatch.StartNew();
        var status = "FAIL";
        // Record the attempt before any network work: if the app is closed mid-run, the
        // scheduler must still know today's slot was already handled (no re-crawl loops).
        try
        {
            _state.Settings.LastRunDate = DateTime.Today.ToString("yyyy-MM-dd");
            _state.Settings.LastRunAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            _state.MarkDirty("settings");
            _state.SaveAllNow();
            _state.Store.AppendRunLog($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\tSTART\tcrawl={crawl}\tanalyze={analyze}");
        }
        catch { }

        try
        {
            Progress.Running = true;
            Progress.SitesDone = 0;
            Progress.NewItems = 0;
            Progress.Analyzed = 0;
            if (crawl) await CrawlPhaseAsync(ct).ConfigureAwait(false);
            if (analyze) await AnalyzePhaseAsync(ct).ConfigureAwait(false);
            if (digest) await GenerateDigestAsync(DateTime.Today, ct).ConfigureAwait(false);

            Progress.Phase = RunPhase.Done;
            Progress.LastRunAt = DateTime.Now;
            status = "OK";
            Report($"本轮完成：新增 {Progress.NewItems} 条，分析 {Progress.Analyzed} 条，用时 {sw.Elapsed.TotalSeconds:F0}s");
            Log.Ok($"本轮完成：新增 {Progress.NewItems} 条，分析 {Progress.Analyzed} 条");
            _state.SaveAllNow();
        }
        catch (OperationCanceledException)
        {
            status = "CANCELLED";
            Report("任务已取消");
            Log.Warn("任务已取消");
        }
        catch (Exception ex)
        {
            Progress.Phase = RunPhase.Failed;
            Report("任务失败：" + ex.Message);
            Log.Error("任务失败：" + ex.Message);
        }
        finally
        {
            try
            {
                _state.Store.AppendRunLog(
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{status}\tnew={Progress.NewItems}\tanalyzed={Progress.Analyzed}\telapsed={sw.Elapsed.TotalSeconds:F1}s");
            }
            catch { }
            Progress.Running = false;
            ProgressChanged?.Invoke(Progress);
            _oneAtATime.Release();
        }
    }

    private async Task CrawlPhaseAsync(CancellationToken ct)
    {
        Progress.Phase = RunPhase.Crawling;
        var sites = _state.Sources.Where(s => s.Enabled).ToList();
        Progress.SitesTotal = sites.Count;
        var window = CrawlWindow.FromSettings(_state.Settings);
        Report($"开始抓取 {sites.Count} 个信息源（发布日期：{window.Describe()}）");
        if (sites.Count == 0)
        {
            Report("没有启用中的信息源");
            return;
        }

        using var web = new WebClientService(_state.Settings);
        var scoring = new ScoringService(_state.Keywords);
        var crawler = new CrawlService(web, _state.Settings, scoring);
        crawler.OnLog += e => Report(e.Message, RunPhase.Crawling);

        var existing = _state.SnapshotArticles();
        var fresh = new List<Article>();
        var filteredByDate = 0;
        foreach (var site in sites)
        {
            ct.ThrowIfCancellationRequested();
            // per-site budget: one unreachable host must not stall the other three
            using var siteCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            siteCts.CancelAfter(TimeSpan.FromMinutes(3));
            try
            {
                var r = await crawler.CrawlSiteAsync(site, existing, siteCts.Token).ConfigureAwait(false);
                site.LastRunAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                site.LastStatus = r.Status;
                site.LastCount = r.Items.Count;
                filteredByDate += r.FilteredByDate;
                foreach (var a in r.Items)
                {
                    if (_state.AddArticle(a, out _))
                    {
                        fresh.Add(a);
                        existing.Add(a);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException)
            {
                site.LastStatus = "超时跳过";
                Log.Warn($"「{site.Name}」超过 3 分钟未完成，已跳过");
            }
            catch (Exception ex)
            {
                site.LastStatus = "失败：" + ex.Message;
                Log.Warn($"「{site.Name}」抓取异常：{ex.Message}");
            }
            Progress.SitesDone++;
            Progress.NewItems = fresh.Count;
            Report($"抓取进度 {Progress.SitesDone}/{sites.Count} · 新增 {Progress.NewItems} 条", RunPhase.Crawling);
            await Task.Delay(400, ct).ConfigureAwait(false); // politeness between hosts
        }

        _state.MarkDirty("sources");
        _state.MarkDirty("articles");
        Log.Ok($"抓取结束：新增 {fresh.Count} 条" +
               (filteredByDate > 0 ? $"，按发布日期（{window.Describe()}）过滤 {filteredByDate} 条" : ""));
        if (fresh.Count > 0 && _state.Settings.ToastOnNew)
            Toast?.Invoke($"抓到 {fresh.Count} 条新信息");

        // filtering is applied when enqueueing; scoring already happened during parse
        if (fresh.Count > 0 && _state.Settings.FilterEnabled)
        {
            Progress.Phase = RunPhase.Filtering;
            var keep = fresh.Where(a => a.Relevance >= _state.Settings.FilterAIThreshold).ToList();
            var dropped = fresh.Count - keep.Count;
            if (dropped > 0)
            {
                foreach (var d in fresh.Except(keep))
                {
                    if (_state.Settings.FilterRequireKeyword && d.KeywordsHit.Count == 0)
                        d.AnalysisState = AnalysisState.Skipped;
                }
                Log.Info($"过滤：{keep.Count} 条进入分析，{dropped} 条低相关已跳过");
                Report($"过滤完成：{keep.Count} 条进入分析队列");
            }
        }

        // leave the rest for the analyse phase
        Progress.Phase = RunPhase.Done;
        Report($"抓取完成：新增 {Progress.NewItems} 条" +
               (filteredByDate > 0 ? $"，发布日期过滤 {filteredByDate} 条" : ""));
    }

    private async Task AnalyzePhaseAsync(CancellationToken ct)
    {
        Progress.Phase = RunPhase.Analyzing;
        var candidates = _state.SnapshotArticles()
            .Where(a => a.AnalysisState is AnalysisState.None or AnalysisState.Pending or AnalysisState.Failed)
            .Where(a => !_state.Settings.FilterEnabled || !_state.Settings.FilterRequireKeyword || a.KeywordsHit.Count > 0)
            .Where(a => !_state.Settings.FilterEnabled || a.Relevance >= _state.Settings.FilterAIThreshold)
            .OrderByDescending(a => a.Relevance)
            .ThenByDescending(a => a.FetchedAt)
            .ToList();

        if (candidates.Count == 0)
        {
            Report("没有待分析的条目");
            return;
        }
        if (!_ai.IsConfigured)
        {
            var why = _ai.ConfigurationProblem ?? "AI 接口不可用";
            Report($"有 {candidates.Count} 条待分析，但{why}；已保存，配置后可补做");
            Log.Warn($"待分析条目已保存（{why}），配置 AI 接口后可补做");
            return;
        }

        Report($"开始分析 {candidates.Count} 条（并发 {Math.Clamp(_state.Settings.AnalysisConcurrency, 1, 4)}）");
        _queue.Enqueue(candidates);

        var deadline = DateTime.Now.AddMinutes(20);
        while ((_queue.IsRunning || _queue.QueueDepth > 0) && DateTime.Now < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(700, ct).ConfigureAwait(false);
            Progress.Analyzed = candidates.Count(a => a.AnalysisState == AnalysisState.Done);
            Report($"分析中 {Progress.Analyzed}/{candidates.Count}", RunPhase.Analyzing);
        }
        Progress.Analyzed = candidates.Count(a => a.AnalysisState == AnalysisState.Done);
        Report($"分析完成 {Progress.Analyzed}/{candidates.Count}", RunPhase.Analyzing);
    }

    /// <summary>Publish day of an article; falls back to the fetch day when the page had no
    /// date (manual paste / failed date parsing), so "当天发布的消息" still covers those.</summary>
    public static DateTime PublishDay(Article a) => (a.PublishedAt ?? a.FetchedAt).Date;

    /// <summary>Articles summarised in the digest for <paramref name="day"/>: only the ones
    /// *published* that day — not everything fetched today. Analysed items win; if none are
    /// analysed yet the still-pending ones are summarised locally instead of returning nothing.</summary>
    public static List<Article> DigestCandidates(IEnumerable<Article> articles, DateTime day)
    {
        var published = articles.Where(a => PublishDay(a) == day.Date).ToList();
        var analyzed = published.Where(a => a.AnalysisState == AnalysisState.Done).ToList();
        return analyzed.Count > 0 ? analyzed : published;
    }

    public async Task<DigestRecord?> GenerateDigestAsync(DateTime day, CancellationToken ct = default)
    {
        var label = day.ToString("yyyy-MM-dd");
        var items = DigestCandidates(_state.SnapshotArticles(), day);
        if (items.Count == 0)
        {
            Report($"{label} 当天没有发布的信息，无法生成简报", RunPhase.Digest);
            return null;
        }

        Progress.Phase = RunPhase.Digest;
        var model = _state.Settings.Model;
        var md = "";
        if (_ai.IsConfigured)
        {
            Report($"正在生成 {label} 简报（当天发布 {items.Count} 条）", RunPhase.Digest);
            try
            {
                md = (await _ai.DigestAsync(label, items, ct).ConfigureAwait(false)).Trim();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Log.Warn("AI 简报生成失败，改用本地汇总：" + ex.Message);
                md = "";
            }
        }
        if (string.IsNullOrWhiteSpace(md))
        {
            // Never leave the user with "无法生成": build the digest locally from the analysed
            // summaries so 每日简报 always has something usable, even without an AI answer.
            md = BuildLocalDigest(label, items, _ai.IsConfigured);
            model = _state.Settings.Model + " · 本地汇总";
            Report($"AI 未返回可用正文，已用本地汇总生成 {label} 简报（{items.Count} 条）", RunPhase.Digest);
            Log.Warn("已用本地汇总生成每日简报（AI 未返回可用正文）");
        }

        var rec = new DigestRecord
        {
            Date = label,
            Markdown = md,
            ArticleCount = items.Count,
            Model = model
        };
        _state.UpsertDigest(rec);
        Log.Ok($"已生成 {label} 每日简报");
        return rec;
    }

    /// <summary>Offline fallback digest: no AI involved, only facts already stored in the articles.</summary>
    public static string BuildLocalDigest(string label, IReadOnlyList<Article> items, bool aiAttempted)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {label} 每日简报");
        sb.AppendLine();
        sb.AppendLine($"> 共 {items.Count} 条 · 当天发布 · 本地汇总" +
                      (aiAttempted ? "（AI 未返回可用正文，已自动回退）" : "（未配置 AI 接口）"));
        sb.AppendLine();

        var top = items.OrderByDescending(a => a.Relevance).ThenByDescending(a => a.EffectiveTime).Take(5).ToList();
        sb.AppendLine("## 今日要点");
        for (var i = 0; i < top.Count; i++)
            sb.AppendLine($"{i + 1}. 【{GroupOf(top[i])}】{TitleOf(top[i])} — {BlurbOf(top[i])}");
        sb.AppendLine();

        sb.AppendLine("## 按来源分类");
        foreach (var group in items
                     .GroupBy(GroupOf)
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            sb.AppendLine();
            sb.AppendLine($"### {group.Key}");
            sb.AppendLine();
            foreach (var a in group.OrderByDescending(x => x.Relevance).ThenByDescending(x => x.EffectiveTime))
                sb.AppendLine($"- **{TitleOf(a)}** — {BlurbOf(a)}");
        }

        sb.AppendLine();
        sb.AppendLine("## 说明");
        sb.AppendLine("本简报只汇总当天发布的信息（发布日期缺失时按抓取日期），由本地汇总生成，仅依据标题与摘要，未做推断。");
        return sb.ToString();

        static string GroupOf(Article a) =>
            string.IsNullOrWhiteSpace(a.SourceCategory) ? "其他" : a.SourceCategory;

        static string TitleOf(Article a) => a.Title.Trim();

        static string BlurbOf(Article a)
        {
            var text = a.Summary?.Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                var content = (a.Content ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                text = content.Length > 80 ? content[..80] + "…" : content;
            }
            if (string.IsNullOrWhiteSpace(text)) text = "（暂无摘要）";
            return text.Length > 90 ? text[..90] + "…" : text;
        }
    }
}
