using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Yuewei.Models;

namespace Yuewei.Services;

/// <summary>Thin HTTP layer with proxy / TLS / redirect handling tuned for Chinese
/// government portals (which still serve a fair share of GBK pages and slow hosts).</summary>
public sealed class WebClientService : IDisposable
{
    private readonly HttpClient _http;
    private readonly AppSettings _settings;
    private static readonly string[] UserAgents =
    {
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36",
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Safari/605.1.15"
    };

    public event Action<string>? OnDebug;

    public WebClientService(AppSettings settings)
    {
        _settings = settings;
        _http = Build();
    }

    private HttpClient Build()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            UseProxy = _settings.CrawlUseProxy
        };

        if (_settings.CrawlUseProxy && !string.IsNullOrWhiteSpace(_settings.ProxyUrl))
        {
            handler.Proxy = new WebProxy(_settings.ProxyUrl.Trim());
            handler.UseProxy = true;
        }

        if (_settings.IgnoreCertificateErrors)
        {
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        }

        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls13 | SecurityProtocolType.Tls11;
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(8, _settings.CrawlTimeoutSeconds))
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgents[0]);
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9,en;q=0.8");
        client.DefaultRequestHeaders.ConnectionClose = false;
        return client;
    }

    public sealed class FetchResult
    {
        public bool Ok { get; set; }
        public string Html { get; set; } = "";
        public string Url { get; set; } = "";
        public int Status { get; set; }
        public string Error { get; set; } = "";
        public long ElapsedMs { get; set; }
    }

    public async Task<FetchResult> GetHtmlAsync(string url, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new FetchResult { Url = url };
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Referrer = SafeReferrer(url);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            result.Status = (int)resp.StatusCode;
            if (!resp.IsSuccessStatusCode)
            {
                result.Error = $"HTTP {(int)resp.StatusCode}";
                // some portals 403 on first hit but allow retries with a new UA
                if ((int)resp.StatusCode is 403 or 429 or 503)
                {
                    await Task.Delay(600, ct);
                    return await GetHtmlOnceAsync(url, ct, sw);
                }
                return result;
            }

            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var contentType = resp.Content.Headers.ContentType?.ToString() ?? "";
            result.Html = Html.Decode(bytes, contentType);
            result.Url = resp.RequestMessage?.RequestUri?.ToString() ?? url;
            result.Ok = result.Html.Length > 0;
            if (!result.Ok) result.Error = "空响应";
        }
        catch (TaskCanceledException)
        {
            result.Error = "请求超时";
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
        }
        finally
        {
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            OnDebug?.Invoke($"GET {url} → {(result.Ok ? $"{result.Status} {result.Html.Length}B {result.ElapsedMs}ms" : result.Error)}");
        }
        return result;
    }

    private async Task<FetchResult> GetHtmlOnceAsync(string url, CancellationToken ct,
        System.Diagnostics.Stopwatch sw)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgents[Random.Shared.Next(UserAgents.Length)]);
            req.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var html = Html.Decode(bytes, resp.Content.Headers.ContentType?.ToString() ?? "");
            return new FetchResult
            {
                Ok = resp.IsSuccessStatusCode && html.Length > 0,
                Html = html,
                Url = resp.RequestMessage?.RequestUri?.ToString() ?? url,
                Status = (int)resp.StatusCode,
                Error = resp.IsSuccessStatusCode ? "" : $"HTTP {(int)resp.StatusCode}",
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            return new FetchResult { Url = url, Error = ex.Message, ElapsedMs = sw.ElapsedMilliseconds };
        }
    }

    private static Uri? SafeReferrer(string url)
    {
        try
        {
            var u = new Uri(url);
            return new Uri(u.Scheme + "://" + u.Host + "/");
        }
        catch { return null; }
    }

    /// <summary>Probes connectivity for the settings screen.</summary>
    public async Task<(bool ok, string message)> PingAsync(string url, CancellationToken ct = default)
    {
        var r = await GetHtmlAsync(url, ct).ConfigureAwait(false);
        return r.Ok
            ? (true, $"连接正常 · {r.ElapsedMs}ms · {r.Html.Length / 1024}KB")
            : (false, $"连接失败：{r.Error}");
    }

    public void Dispose() => _http.Dispose();
}
