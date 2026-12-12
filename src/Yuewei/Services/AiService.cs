using System.Net.Http;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Yuewei.Models;

namespace Yuewei.Services;

public sealed class AnalysisResult
{
    public int Relevance { get; set; }
    public string Summary { get; set; } = "";
    public List<string> KeyPoints { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public string Category { get; set; } = "";
    public string Raw { get; set; } = "";
    public string Model { get; set; } = "";
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
}

public sealed class AiException : Exception
{
    public AiException(string message) : base(message) { }
}

/// <summary>OpenAI-compatible chat client. Deliberately one wire shape so any
/// provider the user owns (or a local Ollama) works with just BaseUrl + Key + Model.</summary>
public sealed class AiService
{
    private readonly AppSettings _settings;
    private HttpClient? _client;
    private string _clientKey = "";

    public AiService(AppSettings settings) => _settings = settings;

    /// <summary>True only when a request could plausibly succeed: absolute URL, model, and —
    /// for remote endpoints — an API key. The UI uses this to *prompt* instead of firing a
    /// doomed call the moment the user clicks 分析 on a fresh install.</summary>
    public bool IsConfigured => ConfigurationProblem == null;

    /// <summary>Human-readable reason the AI endpoint is not usable yet, or null when it is.</summary>
    public string? ConfigurationProblem
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_settings.BaseUrl))
                return "还没有填写接口地址（BaseUrl）";
            if (!Uri.TryCreate(_settings.BaseUrl.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return "接口地址不是有效的 http(s) 地址：" + _settings.BaseUrl;
            if (string.IsNullOrWhiteSpace(_settings.Model))
                return "还没有填写模型名称（Model）";
            // Localhost, LAN addresses and .local names are allowed to run keyless (Ollama / LM Studio / 内网网关)
            if (!IsLocalEndpoint(uri) && string.IsNullOrWhiteSpace(_settings.ApiKey))
                return "还没有填写 API Key（本地或内网接口可以留空）";
            return null;
        }
    }

    /// <summary>loopback + RFC1918 + CGNAT/Tailscale + .local are treated as local.</summary>
    private static bool IsLocalEndpoint(Uri uri)
    {
        if (uri.IsLoopback) return true;
        var host = uri.Host;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)) return true;
        if (!System.Net.IPAddress.TryParse(host, out var ip)) return false;
        if (System.Net.IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return b[0] == 10
                   || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                   || (b[0] == 192 && b[1] == 168)
                   || (b[0] == 100 && b[1] >= 64 && b[1] <= 127); // CGNAT / Tailscale
        }
        return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal;
    }

    /// <summary>Last request outcome for the settings diagnostics ("200 OK · 1.2s").</summary>
    public string LastStatus { get; private set; } = "";

    public event Action<string>? OnDebug;

    private HttpClient Client
    {
        get
        {
            var sig = $"{_settings.BaseUrl}|{_settings.CrawlTimeoutSeconds}";
            if (_client != null && _clientKey == sig) return _client;
            _client?.Dispose();
            var handler = new HttpClientHandler();
            if (_settings.IgnoreCertificateErrors)
                handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
            _client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(150) };
            _clientKey = sig;
            return _client;
        }
    }

    private string Endpoint
    {
        get
        {
            var b = _settings.BaseUrl.Trim().TrimEnd('/');
            if (b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return b;
            return b + "/chat/completions";
        }
    }

    /// <summary>Per-depth behaviour. Light = one short pass; Deep = structured brief + more room.</summary>
    public static (int maxTokens, double temperature, string guide) DepthProfile(ThinkingDepth d) => d switch
    {
        ThinkingDepth.Light => (700, 0.25, "只用一两句话说明它是什么、与关注点的关系。不要展开背景。"),
        ThinkingDepth.Deep => (2600, 0.15, "逐层拆解：先一句话定性，再列3-6条要点（政策口径、数字、时间节点、影响对象、后续动作），最后给出对关注者的实务提示。要点必须来自原文，不确定就写“原文未明确”。"),
        _ => (1400, 0.2, "一句话定性 + 3-5条要点。要点包含具体数字、时间或责任主体时保留这些细节。")
    };

    public async Task<AnalysisResult> AnalyzeArticleAsync(Article article, CancellationToken ct = default)
    {
        var depth = _settings.Depth;
        var (maxTokens, temperature, guide) = DepthProfile(depth);
        var max = Math.Clamp(_settings.MaxTokens > 0 ? _settings.MaxTokens : maxTokens, 300, 8000);

        var content = BuildExcerpt(article.Content);
        var kw = article.KeywordsHit.Count > 0 ? string.Join("、", article.KeywordsHit) : "（未命中关键词，标题相关）";

        var system = """
            你是"阅微"的信息分析助手，服务对象是需要跟踪政策与产业动态的中文用户。
            你的工作是把一篇可能冗长的公文/新闻压缩成可快速判断价值的信息卡。
            严格输出一个 JSON 对象，不要 Markdown 代码块，不要任何解释文字。字段：
            relevance: 1-5 的整数（对关注点的价值，5最高）
            summary: 60-160字的中文概括，说明"是什么、涉及谁、意味着什么"
            key_points: 3-6 条中文要点字符串数组，尽量保留原文数字/时限/主体
            tags: 2-5 个标签字符串数组（政策领域、地区、部门类型等）
            category: 一个中文分类，如 产业政策/财政金融/能源双碳/科技创新/民生保障/地方动态/其他
            """;

        var user = new StringBuilder();
        user.AppendLine("【标题】" + article.Title);
        user.AppendLine("【来源】" + article.SiteName + " · " + article.SourceCategory);
        if (article.PublishedAt is { } p) user.AppendLine("【发布日期】" + p.ToString("yyyy-MM-dd"));
        user.AppendLine("【本地命中关键词】" + kw);
        user.AppendLine("【正文摘录】");
        user.AppendLine(content);
        user.AppendLine();
        user.AppendLine("【输出要求】" + guide);
        if (!string.IsNullOrWhiteSpace(_settings.CustomInstruction))
            user.AppendLine("【用户补充偏好】" + _settings.CustomInstruction.Trim());

        var raw = await ChatAsync(system, user.ToString(), max, temperature, ct).ConfigureAwait(false);
        var parsed = ParseAnalysis(raw);
        parsed.Model = _settings.Model;
        return parsed;
    }

    /// <summary>Cheap gate: ask only "is this worth deep analysis?" with a tiny budget.</summary>
    public async Task<(bool worth, int score, string reason)> PrescreenAsync(Article article, CancellationToken ct = default)
    {
        var system = "你是信息筛选器。判断给定条目对用户关注的关键词主题是否有实质价值。只输出JSON：{\"worth\":true/false,\"score\":1-5,\"reason\":\"不超过20字\"}";
        var user = $"关键词：{string.Join("、", article.KeywordsHit)}\n标题：{article.Title}\n摘要来源：{article.SiteName}\n正文前600字：\n{BuildExcerpt(article.Content, 600)}";
        var raw = await ChatAsync(system, user, 120, 0.0, ct).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(ExtractJson(raw));
            var root = doc.RootElement;
            var worth = root.TryGetProperty("worth", out var w) && w.ValueKind == JsonValueKind.True ||
                        (w.ValueKind == JsonValueKind.String && w.GetString()!.Equals("true", StringComparison.OrdinalIgnoreCase));
            var score = root.TryGetProperty("score", out var s) && s.TryGetInt32(out var si) ? si : (worth ? 3 : 1);
            var reason = root.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";
            return (worth, score, reason);
        }
        catch
        {
            // unparseable screen = don't block the item
            return (true, 3, "");
        }
    }

    public async Task<string> DigestAsync(string dateLabel, List<Article> articles, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"你是「阅微」的每日摘要编辑。以下是 {dateLabel} 当天发布的条目（已做过 AI 分析），请生成一份中文每日简报。");
        sb.AppendLine("要求：只汇总这些「当天发布」的信息，不要补充其它日期内容；按来源分类组织；");
        sb.AppendLine("先给3-5条「今日要点」；每条按「【分类】标题 — 一句话价值」呈现；");
        sb.AppendLine("最后给一段「趋势观察」（2-3句，只基于材料推断，不编造）；整体控制在 900 字内；使用 Markdown。");
        sb.AppendLine();
        foreach (var a in articles)
        {
            sb.AppendLine($"- [{a.SourceCategory}] {a.Title}");
            if (!string.IsNullOrWhiteSpace(a.Summary)) sb.AppendLine($"  摘要：{a.Summary}");
            if (a.KeyPoints.Count > 0) sb.AppendLine("  要点：" + string.Join("；", a.KeyPoints.Take(4)));
        }
        var raw = await ChatAsync("你是严谨的中文政策简报编辑，只依据给定材料写作，不臆造事实。",
            sb.ToString(), 2400, 0.3, ct).ConfigureAwait(false);
        return raw.Trim();
    }

    public async Task<string> ChatAsync(string system, string user, int maxTokens, double temperature,
        CancellationToken ct = default)
    {
        var extraSystem = "";
        var tokens = maxTokens;
        for (var attempt = 0; ; attempt++)
        {
            var (text, hasReasoning, finish) =
                await SendChatOnceAsync(system + extraSystem, user, tokens, temperature, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(text)) return text;

            if (attempt == 0 && hasReasoning)
            {
                // Reasoning-style providers (deepseek-reasoner / some gateways) sometimes spend the
                // whole max_tokens budget on reasoning_content and return content="". Showing the
                // thinking trace as the answer produced nonsense digests, so retry once with more
                // room and an explicit "answer only" instruction.
                tokens = Math.Clamp(maxTokens * 2 + 600, maxTokens + 400, 8000);
                extraSystem = "\n\n请在最终回答中直接给出结果，不要复述推理或思考过程。";
                AiDiagnostics.Write($"reasoning-only response → retry  model={_settings.Model}  max_tokens={tokens}");
                continue;
            }

            throw new AiException(finish == "length"
                ? "模型输出被截断（finish_reason=length）：请调大「单次输出上限」或降低推理深度后重试"
                : hasReasoning
                    ? "模型只返回了推理过程，没有输出正文：当前模型可能把输出额度用在了推理上，建议改用 deepseek-chat 等非推理模型，或调大「单次输出上限」后重试"
                    : "模型返回为空，请换一个模型或稍后重试");
        }
    }

    private async Task<(string Text, bool HasReasoning, string? Finish)> SendChatOnceAsync(
        string system, string user, int maxTokens, double temperature, CancellationToken ct)
    {
        var problem = ConfigurationProblem;
        if (problem != null) throw new AiException(problem);
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var endpointUri))
            throw new AiException("接口地址无效：" + _settings.BaseUrl);

        var payload = new Dictionary<string, object?>
        {
            ["model"] = _settings.Model,
            ["temperature"] = temperature,
            ["max_tokens"] = maxTokens,
            ["stream"] = false,
            ["messages"] = new object[]
            {
                new { role = "system", content = system },
                new { role = "user", content = user }
            }
        };
        // DeepSeek reasoner style providers accept nothing extra; keep payload minimal.
        var json = JsonSerializer.Serialize(payload);

        HttpRequestMessage req;
        try
        {
            req = new HttpRequestMessage(HttpMethod.Post, endpointUri);
        }
        catch (Exception ex)
        {
            throw new AiException("无法构造请求：" + ex.Message);
        }

        using (req)
        {
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            if (!string.IsNullOrWhiteSpace(_settings.ApiKey))
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _settings.ApiKey.Trim());

            var sw = Stopwatch.StartNew();
            HttpResponseMessage resp;
            try
            {
                resp = await Client.SendAsync(req, ct).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                LastStatus = "超时 (150s)";
                AiDiagnostics.Write($"timeout  {Endpoint}");
                throw new AiException("请求超时（150 秒）。接口可能不可达，或模型响应过慢；可尝试减小输出上限/换模型。");
            }
            catch (Exception ex)
            {
                LastStatus = "网络失败";
                AiDiagnostics.Write($"network  {Endpoint}  {DescribeNetworkError(ex)}");
                throw new AiException("网络错误：" + DescribeNetworkError(ex));
            }

            using (resp)
            {
                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                sw.Stop();
                var status = (int)resp.StatusCode;
                LastStatus = resp.IsSuccessStatusCode
                    ? $"{(int)resp.StatusCode} OK · {sw.ElapsedMilliseconds} ms"
                    : $"{status} {resp.ReasonPhrase} · {sw.ElapsedMilliseconds} ms";
                OnDebug?.Invoke($"POST {Endpoint} → {status} {body.Length}B {sw.ElapsedMilliseconds}ms");
                AiDiagnostics.Write($"POST {Endpoint}  model={_settings.Model}  key={AiDiagnostics.MaskKey(_settings.ApiKey)}  → {status} {sw.ElapsedMilliseconds}ms  {Brief(body)}");

                if (!resp.IsSuccessStatusCode)
                    throw new AiException(ExplainHttpError(status, body));

                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var choices = doc.RootElement.GetProperty("choices");
                    if (choices.GetArrayLength() == 0) throw new AiException("接口未返回内容（choices 为空）");
                    var choice = choices[0];
                    var msg = choice.GetProperty("message");
                    var text = ExtractMessageText(msg);
                    var hasReasoning = msg.TryGetProperty("reasoning_content", out var rc)
                                       && rc.ValueKind == JsonValueKind.String
                                       && !string.IsNullOrWhiteSpace(rc.GetString());
                    var finish = choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String
                        ? fr.GetString()
                        : null;
                    return (text, hasReasoning, finish);
                }
                catch (JsonException)
                {
                    throw new AiException("无法解析接口响应（HTTP 成功但内容不是 JSON）：" + Brief(body)
                        + "\n请确认 BaseUrl 指向 OpenAI 兼容的 /chat/completions 接口");
                }
                catch (KeyNotFoundException)
                {
                    throw new AiException("响应缺少 choices/message 字段：" + Brief(body)
                        + "\n请确认 BaseUrl 指向 OpenAI 兼容接口");
                }
            }
        }
    }

    /// <summary>content may be a plain string or an array of {type:"text",text:"…"} parts.</summary>
    public static string ExtractMessageText(JsonElement msg)
    {
        if (!msg.TryGetProperty("content", out var c)) return "";
        if (c.ValueKind == JsonValueKind.String) return c.GetString() ?? "";
        if (c.ValueKind != JsonValueKind.Array) return "";
        var sb = new StringBuilder();
        foreach (var part in c.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.String) sb.Append(part.GetString());
            else if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var t)
                                                               && t.ValueKind == JsonValueKind.String)
                sb.Append(t.GetString());
        }
        return sb.ToString();
    }

    private static string Brief(string body)
    {
        var b = (body ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return b.Length <= 300 ? b : b[..300] + "…";
    }

    /// <summary>Turn provider failure responses into something a user can act on.</summary>
    public static string ExplainHttpError(int status, string body)
    {
        var provider = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                provider = err.ValueKind == JsonValueKind.String
                    ? err.GetString() ?? ""
                    : err.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            }
            else if (doc.RootElement.TryGetProperty("message", out var m2) && m2.ValueKind == JsonValueKind.String)
            {
                provider = m2.GetString() ?? "";
            }
        }
        catch { }
        provider = provider.Trim();
        var hint = status switch
        {
            400 => "请求参数不被接受：常见原因是模型名称写错，或该模型不支持当前参数。",
            401 => "API Key 无效或未携带。请检查 Key 是否复制完整、是否属于该服务商。",
            403 => "Key 没有访问权限：可能未开通该模型，或被服务商风控拦截。",
            404 => "接口地址不存在：BaseUrl 通常需要以 /v1 结尾（例如 https://api.deepseek.com/v1），而不是只填域名。",
            408 => "请求超时，稍后重试。",
            413 => "请求体过大：可把「摘要字数上限」调小。",
            422 => "参数校验失败：检查模型名称与接口地址是否匹配。",
            429 => "触发限流或额度不足：降低「并发分析数」、稍后再试，或检查账户余额。",
            500 or 502 or 503 or 504 => "服务商暂时不可用（网关/服务端错误），稍后重试即可。",
            _ => "接口返回错误。"
        };
        var detail = provider.Length > 0 ? "服务商说明：" + provider : "响应片段：" + Brief(body);
        return $"接口返回 {status}。{hint}\n{detail}";
    }

    public static string DescribeNetworkError(Exception ex)
    {
        var e = ex;
        while (e.InnerException != null) e = e.InnerException;
        var m = e.Message;
        bool Has(params string[] parts) => parts.Any(p => m.Contains(p, StringComparison.OrdinalIgnoreCase));

        if (Has("Name or service not known", "No such host", "无法解析", "名称解析"))
            return "域名解析失败（" + m + "）。检查接口地址拼写，或网络/DNS 是否正常。";
        if (Has("forcibly closed", "refused", "积极拒绝", "拒绝了一个连接"))
            return "连接被拒绝（" + m + "）。接口地址或端口不对，或者本地推理服务（Ollama 等）没有启动。";
        if (Has("SSL", "TLS", "证书", "certificate", "安全包中没有可用的凭证", "Schannel"))
            return "TLS/证书握手失败（" + m + "）。如果是公司网络，可在「抓取高级选项」启用代理，或临时勾选忽略证书错误；也可能是系统 TLS 组件异常。";
        if (Has("timed out", "超时", "timeout"))
            return "连接超时（" + m + "）。接口不可达或响应太慢，可稍后重试或换网络。";
        return ex.Message;
    }

    public static string ExtractJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "{}";
        var t = text.Trim();
        // strip markdown fences
        if (t.StartsWith("```"))
        {
            var nl = t.IndexOf('\n');
            if (nl > 0) t = t[(nl + 1)..];
            var fence = t.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) t = t[..fence];
        }
        var start = t.IndexOf('{');
        var end = t.LastIndexOf('}');
        if (start >= 0 && end > start) return t.Substring(start, end - start + 1);
        return t;
    }

    public static AnalysisResult ParseAnalysis(string raw)
    {
        var res = new AnalysisResult { Raw = raw };
        try
        {
            using var doc = JsonDocument.Parse(ExtractJson(raw));
            var root = doc.RootElement;
            if (root.TryGetProperty("relevance", out var rel))
            {
                if (rel.TryGetInt32(out var r)) res.Relevance = Math.Clamp(r, 1, 5);
                else if (rel.ValueKind == JsonValueKind.String && int.TryParse(rel.GetString(), out var rs))
                    res.Relevance = Math.Clamp(rs, 1, 5);
            }
            if (root.TryGetProperty("summary", out var su)) res.Summary = Clean(su.GetString() ?? "");
            res.KeyPoints = ReadStringArray(root, "key_points");
            res.Tags = ReadStringArray(root, "tags");
            if (root.TryGetProperty("category", out var cat)) res.Category = Clean(cat.GetString() ?? "");
        }
        catch
        {
            // Provider returned prose instead of JSON: keep it as the summary.
            var prose = raw.Trim();
            res.Summary = prose.Length > 400 ? prose[..400] : prose;
            res.Relevance = 3;
        }
        if (res.Summary.Length == 0 && res.KeyPoints.Count == 0) res.Summary = "（模型未返回可解析内容）";
        return res;

        static List<string> ReadStringArray(JsonElement root, string name)
        {
            var list = new List<string>();
            if (!root.TryGetProperty(name, out var arr)) return list;
            if (arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in arr.EnumerateArray())
                {
                    var s = e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString();
                    s = Clean(s ?? "");
                    if (s.Length > 0) list.Add(s);
                }
            }
            else if (arr.ValueKind == JsonValueKind.String)
            {
                var s = Clean(arr.GetString() ?? "");
                if (s.Length > 0) list.Add(s);
            }
            return list;
        }

        static string Clean(string s)
        {
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length > 600 ? s[..600] : s;
        }
    }

    private string BuildExcerpt(string content, int? hardLimit = null)
    {
        var limit = hardLimit ?? Math.Clamp(_settings.ContentMaxChars, 600, 12000);
        if (string.IsNullOrWhiteSpace(content)) return "（原文正文抓取失败，仅有标题）";
        // compress whitespace to save tokens
        var c = System.Text.RegularExpressions.Regex.Replace(content, @"[ \t\u00A0]+", " ");
        c = System.Text.RegularExpressions.Regex.Replace(c, @"\n{2,}", "\n");
        if (c.Length <= limit) return c;
        // keep the head and tail: leads carry the thesis, tails carry dates/contacts
        var head = (int)(limit * 0.75);
        var tail = limit - head;
        return c[..head] + "\n…（中间省略）…\n" + c[^tail..];
    }

    public void Reset() { _client?.Dispose(); _client = null; _clientKey = ""; }
}
