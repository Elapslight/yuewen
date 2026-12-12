using System.Threading.Channels;
using Yuewei.Models;

namespace Yuewei.Services;

/// <summary>
/// Background analysis queue. Resumable: pending items survive restarts and are
/// picked up on next launch. Respects the daily budget and the filter switch.
/// </summary>
public sealed class AnalysisQueue : IDisposable
{
    private readonly AppState _state;
    private readonly AiService _ai;
    private readonly Channel<Article> _channel;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _workers = new();
    private int _active;
    private int _todayDone;
    private DateTime _budgetDate = DateTime.Today;

    public event Action<Article>? ArticleUpdated;
    public event Action<string>? StatusChanged;

    public bool IsRunning => Volatile.Read(ref _active) > 0;
    private int _queueDepth;

    /// <summary>Atomic: two workers decrementing a plain property would lose updates and the
    /// queue would look busy forever (the UI then waits on it).</summary>
    public int QueueDepth => Volatile.Read(ref _queueDepth);

    public AnalysisQueue(AppState state, AiService ai)
    {
        _state = state;
        _ai = ai;
        _channel = Channel.CreateUnbounded<Article>(new UnboundedChannelOptions { SingleReader = false });
        var n = Math.Clamp(state.Settings.AnalysisConcurrency, 1, 4);
        for (var i = 0; i < n; i++) _workers.Add(Task.Run(WorkerLoopAsync));
    }

    public void Enqueue(IEnumerable<Article> items)
    {
        foreach (var a in items)
        {
            if (a.AnalysisState is AnalysisState.Done or AnalysisState.Running) continue;
            a.AnalysisState = AnalysisState.Pending;
            if (_channel.Writer.TryWrite(a))
            {
                Interlocked.Increment(ref _queueDepth);
                StatusChanged?.Invoke($"已入队 {QueueDepth} 条待分析");
            }
        }
    }

    public void EnqueueAllPending()
    {
        var pending = _state.SnapshotArticles().Where(a => a.AnalysisState == AnalysisState.Pending).ToList();
        if (pending.Count > 0) Enqueue(pending);
    }

    private async Task WorkerLoopAsync()
    {
        try
        {
            await foreach (var article in _channel.Reader.ReadAllAsync(_cts.Token))
            {
                if (Interlocked.Decrement(ref _queueDepth) < 0) Interlocked.Exchange(ref _queueDepth, 0);
                Interlocked.Increment(ref _active);
                try
                {
                    await ProcessAsync(article);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    article.AnalysisState = AnalysisState.Failed;
                    article.AnalysisError = ex.Message;
                    Log.Warn($"分析失败「{article.Title}」：{ex.Message}");
                    ArticleUpdated?.Invoke(article);
                }
                finally
                {
                    Interlocked.Decrement(ref _active);
                    _state.MarkDirty("articles");
                    StatusChanged?.Invoke(IsRunning || QueueDepth > 0
                        ? $"分析中… 队列 {QueueDepth}"
                        : "分析空闲");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task ProcessAsync(Article article)
    {
        // ---- gate 1: budget (calendar-day based) ----
        if (_budgetDate != DateTime.Today)
        {
            _budgetDate = DateTime.Today;
            _todayDone = 0;
        }
        var budget = _state.Settings.DailyAiBudget;
        if (budget > 0 && _todayDone >= budget)
        {
            article.AnalysisState = AnalysisState.Skipped;
            article.AnalysisError = $"已达今日分析上限 {budget} 条";
            ArticleUpdated?.Invoke(article);
            return;
        }

        // ---- gate 2: local relevance filter ----
        if (_state.Settings.FilterEnabled && article.Relevance < _state.Settings.FilterAIThreshold)
        {
            article.AnalysisState = AnalysisState.Skipped;
            article.AnalysisError = $"本地相关度 {article.Relevance} 低于阈值 {_state.Settings.FilterAIThreshold}";
            ArticleUpdated?.Invoke(article);
            return;
        }

        if (!_ai.IsConfigured)
        {
            article.AnalysisState = AnalysisState.Pending;
            article.AnalysisError = "AI 未配置";
            ArticleUpdated?.Invoke(article);
            return;
        }

        article.AnalysisState = AnalysisState.Running;
        article.AnalysisError = "";
        ArticleUpdated?.Invoke(article);

        try
        {
            // ---- gate 3: cheap AI pre-screen (optional, saves the expensive call) ----
            if (_state.Settings.FilterEnabled && _state.Settings.FilterPreScreenWithAI)
            {
                var (worth, score, reason) = await _ai.PrescreenAsync(article, _cts.Token);
                if (!worth && score < _state.Settings.FilterAIThreshold)
                {
                    article.AnalysisState = AnalysisState.Skipped;
                    article.AnalysisError = "AI 预筛不相关" + (string.IsNullOrWhiteSpace(reason) ? "" : "：" + reason);
                    ArticleUpdated?.Invoke(article);
                    return;
                }
            }

            var result = await _ai.AnalyzeArticleAsync(article, _cts.Token);
            article.Summary = result.Summary;
            article.KeyPoints = result.KeyPoints;
            // new AI result: the old annotation overlay no longer matches the text
            article.AnalysisXaml = "";
            article.AnalysisFontSize = 0;
            article.Tags = result.Tags.Count > 0 ? result.Tags : article.KeywordsHit.Take(3).ToList();
            if (!string.IsNullOrWhiteSpace(result.Category)) article.Category = result.Category;
            article.Relevance = Math.Clamp(result.Relevance > 0 ? result.Relevance : article.Relevance, 1, 5);
            article.AnalysisModel = result.Model;
            article.AnalyzedAt = DateTime.Now;
            article.AnalysisState = AnalysisState.Done;
            _todayDone++;
            Log.Ok($"已分析「{article.Title}」");
        }
        catch (AiException ex)
        {
            article.AnalysisState = AnalysisState.Failed;
            article.AnalysisError = ex.Message;
            Log.Warn($"分析失败「{article.Title}」：{ex.Message}");
        }
        ArticleUpdated?.Invoke(article);
    }

    public async Task<(bool ok, string message)> TestConnectionAsync(CancellationToken ct = default)
    {
        try
        {
            var text = await _ai.ChatAsync("你是连通性测试助手。", "只回复两个字：可用", 16, 0, ct);
            return (true, "接口可用 · " + text.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public void ResetTodayCounter() => _todayDone = 0;
    public int TodayAnalyzed => _todayDone;

    public void Dispose()
    {
        _cts.Cancel();
        _channel.Writer.TryComplete();
    }
}
