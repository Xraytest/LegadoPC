using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LegadoPC.Core.Sync;

/// <summary>legado-sync 服务的 HTTP 客户端：Bearer 鉴权、可选证书 SHA-256 指纹钉扎、长轮询。</summary>
public sealed class ProgressSyncClient : IDisposable
{
    public const string ApiPrefix = "/legado-sync/v1";

    private readonly HttpClient _http;
    private readonly string _apiBase;
    private readonly string _token;
    private readonly string _fingerprint;

    public string ServerUrl { get; }

    public ProgressSyncClient(string serverUrl, string token, string? certFingerprint, int timeoutSeconds = 45)
    {
        ServerUrl = NormalizeServerUrl(serverUrl);
        _apiBase = ServerUrl + ApiPrefix;
        _token = (token ?? "").Trim();
        _fingerprint = NormalizeFingerprint(certFingerprint);
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
        };
        if (_fingerprint.Length > 0)
        {
            handler.ServerCertificateCustomValidationCallback = (request, cert, chain, errors) =>
            {
                if (request.RequestUri != null && request.RequestUri.Scheme == Uri.UriSchemeHttp) return true;
                if (cert == null) return false;
                return string.Equals(FingerprintOf(cert), _fingerprint, StringComparison.OrdinalIgnoreCase);
            };
        }
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static string NormalizeServerUrl(string? url)
    {
        var s = (url ?? "").Trim().TrimEnd('/');
        if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("同步服务器地址必须以 http:// 或 https:// 开头");
        return s;
    }

    public static string NormalizeFingerprint(string? fp)
    {
        if (string.IsNullOrWhiteSpace(fp)) return "";
        var sb = new StringBuilder();
        foreach (var ch in fp)
        {
            if (char.IsWhiteSpace(ch) || ch == ':' || ch == '-') continue;
            sb.Append(char.ToUpperInvariant(ch));
        }
        return sb.ToString();
    }

    public static string FingerprintOf(X509Certificate2 cert)
    {
        var hash = SHA256.HashData(cert.RawData);
        return Convert.ToHexString(hash);
    }

    public static string FingerprintOfBytes(byte[] der)
    {
        return Convert.ToHexString(SHA256.HashData(der));
    }

    public Task<SyncHealthResponse> HealthAsync(CancellationToken ct) =>
        SendAsync<SyncHealthResponse>(HttpMethod.Get, "/health", null, 10, auth: false, ct, root: true);

    public Task<SyncStatusResponse> StatusAsync(CancellationToken ct) =>
        SendAsync<SyncStatusResponse>(HttpMethod.Get, "/status", null, 15, auth: true, ct);

    public Task<SyncPullResponse> PullAsync(long since, CancellationToken ct) =>
        SendAsync<SyncPullResponse>(HttpMethod.Get, "/progress?since=" + Math.Max(0, since), null, 30, auth: true, ct);

    public Task<SyncPushResponse> PushAsync(string deviceId, string deviceName, string platform,
        IReadOnlyList<SyncProgressItem> items, CancellationToken ct)
    {
        var payload = new JObject
        {
            ["deviceId"] = deviceId ?? "",
            ["deviceName"] = deviceName ?? "",
            ["platform"] = platform ?? "",
            ["items"] = JArray.FromObject(items.Select(i => new JObject
            {
                ["name"] = i.name,
                ["author"] = i.author,
                ["bookUrl"] = i.bookUrl,
                ["chapterIndex"] = i.chapterIndex,
                ["chapterTitle"] = i.chapterTitle,
                ["chapterPos"] = i.chapterPos,
                ["chapterTime"] = i.chapterTime,
                ["totalChapters"] = i.totalChapters,
            })),
        };
        return SendAsync<SyncPushResponse>(HttpMethod.Post, "/progress", payload, 30, auth: true, ct);
    }

    public Task<SyncPullResponse> WaitEventsAsync(long since, string deviceId, string deviceName, string platform,
        int waitSeconds, CancellationToken ct)
    {
        var wait = Math.Clamp(waitSeconds, 0, 30);
        var q = $"/events?since={Math.Max(0, since)}&wait={wait}"
                + "&deviceId=" + Uri.EscapeDataString(deviceId ?? "")
                + "&deviceName=" + Uri.EscapeDataString(deviceName ?? "")
                + "&platform=" + Uri.EscapeDataString(platform ?? "");
        return SendAsync<SyncPullResponse>(HttpMethod.Get, q, null, wait + 20, auth: true, ct);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string relative, JObject? body, int timeoutSeconds, bool auth, CancellationToken ct, bool root = false)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(3, timeoutSeconds)));
        using var req = new HttpRequestMessage(method, (root ? ServerUrl : _apiBase) + relative);
        if (auth && _token.Length > 0) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body != null)
        {
            req.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
        }
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"连接同步服务器超时（{ServerUrl}）");
        }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var (code, detail) = ParseError(text);
                var message = resp.StatusCode switch
                {
                    System.Net.HttpStatusCode.Unauthorized => "同步密钥无效或缺失（401）",
                    _ => string.IsNullOrWhiteSpace(detail) ? $"同步服务器返回 HTTP {(int)resp.StatusCode}" : detail,
                };
                throw new SyncApiException((int)resp.StatusCode, code, message);
            }
            try
            {
                var result = JsonConvert.DeserializeObject<T>(text);
                if (result == null) throw new SyncApiException((int)resp.StatusCode, "bad_response", "同步服务器返回了空响应");
                return result;
            }
            catch (JsonException)
            {
                throw new SyncApiException((int)resp.StatusCode, "bad_response", "同步服务器响应格式无法解析");
            }
        }
    }

    private static (string code, string detail) ParseError(string text)
    {
        try
        {
            var obj = JObject.Parse(text);
            var code = obj.Value<string>("error") ?? "";
            var detail = obj.Value<string>("detail") ?? "";
            if (string.IsNullOrEmpty(detail) && !string.IsNullOrEmpty(code)) detail = code;
            return (code, detail);
        }
        catch
        {
            return ("", "");
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
