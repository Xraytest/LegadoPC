using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LegadoPC.Core.Utils;

namespace LegadoPC.Core.Http;

public sealed class FetchRequest
{
    public string url { get; set; } = "";
    public string method { get; set; } = "GET";
    public Dictionary<string, string> headers { get; set; } = new();
    public byte[]? body { get; set; }
    public string? charset { get; set; }
    public int timeoutMs { get; set; } = 30000;
    public int retry { get; set; }
}

public sealed class FetchedResponse
{
    public string url { get; set; } = "";
    public string body { get; set; } = "";
    public byte[] bytes { get; set; } = Array.Empty<byte>();
    public int statusCode { get; set; }
    public string? contentType { get; set; }
    public bool isRedirect { get; set; }
    public string? error { get; set; }
    public HttpStatusCode Status => (HttpStatusCode)statusCode;
    public bool IsSuccess => error == null && statusCode is >= 200 and < 300;
}

/// <summary>HTTP 抓取服务：自动 Cookie、压缩、编码检测、重试与超时。</summary>
public sealed class HttpService : IDisposable
{
    private readonly HttpClient _client;
    private readonly HttpClientHandler _handler;
    public CookieStore Cookies { get; }
    public string DefaultUserAgent { get; set; } = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    public string? Proxy { get; set; }
    public int DefaultTimeoutMs { get; set; } = 30000;

    public HttpService(string? cookieFile = null, string? proxy = null)
    {
        Cookies = new CookieStore(cookieFile);
        Proxy = proxy;
        _handler = new HttpClientHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10
        };
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            try
            {
                _handler.Proxy = new WebProxy(proxy);
                _handler.UseProxy = true;
            }
            catch { }
        }
        _client = new HttpClient(_handler) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        _client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
    }

    public void ApplyProxy(string? proxy)
    {
        // 简单实现：重建客户端（仅在设置更改时调用）
        Proxy = proxy;
    }

    public FetchedResponse Fetch(FetchRequest req, CancellationToken ct = default)
    {
        return FetchAsync(req, ct).GetAwaiter().GetResult();
    }

    public async Task<FetchedResponse> FetchAsync(FetchRequest req, CancellationToken ct = default)
    {
        var attempts = Math.Max(0, req.retry) + 1;
        Exception? last = null;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await FetchOnceAsync(req, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                if (attempt + 1 < attempts)
                {
                    try { await Task.Delay(300 * (attempt + 1), ct).ConfigureAwait(false); } catch { }
                }
            }
        }
        return new FetchedResponse
        {
            url = req.url,
            error = last?.Message ?? "网络请求失败",
            statusCode = 0
        };
    }

    private async Task<FetchedResponse> FetchOnceAsync(FetchRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.url)) throw new InvalidOperationException("URL 为空");
        var uri = new Uri(req.url);
        using var request = new HttpRequestMessage(new HttpMethod(string.IsNullOrEmpty(req.method) ? "GET" : req.method.ToUpperInvariant()), uri);

        var hasUserAgent = false;
        var hasContentType = false;
        foreach (var kv in req.headers)
        {
            var key = kv.Key.Trim();
            if (key.Length == 0) continue;
            if (key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) hasUserAgent = true;
            if (key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) hasContentType = true;
            if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
            if (key.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
            request.Headers.TryAddWithoutValidation(key, kv.Value);
        }
        if (!hasUserAgent) request.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);

        var cookieHeader = Cookies.GetCookieHeader(uri);
        if (!string.IsNullOrEmpty(cookieHeader))
        {
            // 若调用方显式给了 Cookie 且 jar 也有，合并（显式优先同名）
            if (request.Headers.TryGetValues("Cookie", out var explicitCookies))
            {
                var merged = MergeCookies(string.Join("; ", explicitCookies), cookieHeader);
                request.Headers.Remove("Cookie");
                request.Headers.TryAddWithoutValidation("Cookie", merged);
            }
            else
            {
                request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            }
        }

        if (req.body != null && (request.Method == HttpMethod.Post || request.Method == HttpMethod.Put || request.Method == HttpMethod.Patch || req.body.Length > 0))
        {
            request.Content = new ByteArrayContent(req.body);
            if (hasContentType && req.headers.TryGetValue("Content-Type", out var ctValue) ||
                req.headers.Any(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
            {
                var ctHeader = req.headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value;
                if (!string.IsNullOrEmpty(ctHeader))
                    request.Content.Headers.TryAddWithoutValidation("Content-Type", ctHeader);
            }
            else
            {
                request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/x-www-form-urlencoded");
            }
        }

        var timeout = req.timeoutMs > 0 ? req.timeoutMs : DefaultTimeoutMs;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);

        var bytes = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
        var finalUri = response.RequestMessage?.RequestUri ?? uri;
        if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            Cookies.StoreFromResponse(finalUri, setCookies);
            Cookies.Save();
        }
        var contentType = response.Content.Headers.ContentType?.ToString();
        var charsetFromHeader = contentType;
        string? charsetHint = req.charset;
        string body;
        var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
        if (mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
            mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ||
            mediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
            mediaType.StartsWith("application/octet-stream", StringComparison.OrdinalIgnoreCase))
        {
            body = "";
        }
        else
        {
            body = EncodingUtils.Decode(bytes, charsetFromHeader, charsetHint);
        }
        return new FetchedResponse
        {
            url = finalUri.ToString(),
            bytes = bytes,
            body = body,
            statusCode = (int)response.StatusCode,
            contentType = contentType,
            isRedirect = finalUri.ToString() != req.url
        };
    }

    private static string MergeCookies(string explicitCookies, string jarCookies)
    {
        if (string.IsNullOrEmpty(jarCookies)) return explicitCookies;
        if (string.IsNullOrEmpty(explicitCookies)) return jarCookies;
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in jarCookies.Split(';'))
        {
            var p = part.Trim();
            var eq = p.IndexOf('=');
            if (eq > 0) dict[p[..eq].Trim()] = p;
        }
        foreach (var part in explicitCookies.Split(';'))
        {
            var p = part.Trim();
            var eq = p.IndexOf('=');
            if (eq > 0) dict[p[..eq].Trim()] = p;
        }
        return string.Join("; ", dict.Values);
    }

    public void Dispose()
    {
        Cookies.Save();
        _client.Dispose();
        _handler.Dispose();
    }
}
