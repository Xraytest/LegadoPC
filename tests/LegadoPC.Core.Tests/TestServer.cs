using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LegadoPC.Core.Tests;

public sealed class TestRequest
{
    public string Method { get; set; } = "GET";
    public string Target { get; set; } = "/";
    public string Path { get; set; } = "/";
    public Dictionary<string, string> Query { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public byte[] BodyBytes { get; set; } = Array.Empty<byte>();
    public string Body => Encoding.UTF8.GetString(BodyBytes);
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
    public string? QueryValue(string name) => Query.TryGetValue(name, out var v) ? v : null;
}

public sealed class TestResponse
{
    public int Status { get; set; } = 200;
    public string ContentType { get; set; } = "text/html; charset=utf-8";
    public byte[] BodyBytes { get; set; } = Array.Empty<byte>();
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static TestResponse Html(string html, int status = 200, string contentType = "text/html; charset=utf-8")
        => new() { Status = status, ContentType = contentType, BodyBytes = Encoding.UTF8.GetBytes(html) };

    public static TestResponse Text(string text, string contentType = "text/plain; charset=utf-8", int status = 200)
        => new() { Status = status, ContentType = contentType, BodyBytes = Encoding.UTF8.GetBytes(text) };

    public static TestResponse FromBytes(byte[] bytes, string contentType = "application/octet-stream", int status = 200)
        => new() { Status = status, ContentType = contentType, BodyBytes = bytes };

    public static TestResponse Json(string json, int status = 200)
        => new() { Status = status, ContentType = "application/json; charset=utf-8", BodyBytes = Encoding.UTF8.GetBytes(json) };

    public static TestResponse Redirect(string location)
        => new() { Status = 302, ContentType = "text/html", Headers = { ["Location"] = location }, BodyBytes = Array.Empty<byte>() };
}

/// <summary>测试用极简 HTTP 服务器（TcpListener 实现，无需管理员权限）。</summary>
public sealed class TestServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public Func<TestRequest, TestResponse> Handler { get; set; }
    public List<TestRequest> Requests { get; } = new();

    public TestServer(Func<TestRequest, TestResponse> handler)
    {
        Handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client));
            }
            catch
            {
                break;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        try
        {
            using var c = client;
            using var stream = c.GetStream();
            var reader = new BufferedReader(stream);
            var requestLine = await reader.ReadLineAsync().ConfigureAwait(false);
            if (string.IsNullOrEmpty(requestLine)) return;
            var parts = requestLine.Split(' ');
            if (parts.Length < 2) return;
            var method = parts[0];
            var target = parts[1];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? line;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync().ConfigureAwait(false)))
            {
                var idx = line.IndexOf(':');
                if (idx > 0)
                {
                    var key = line[..idx].Trim();
                    var val = line[(idx + 1)..].Trim();
                    headers[key] = headers.TryGetValue(key, out var existing) ? existing + "; " + val : val;
                }
            }
            var body = Array.Empty<byte>();
            if (headers.TryGetValue("Content-Length", out var clStr) && int.TryParse(clStr, out var cl) && cl > 0)
            {
                // 读取剩余缓冲 + 精确长度
                body = await reader.ReadExactAsync(cl).ConfigureAwait(false);
            }
            string path = target, queryStr = "";
            var qIdx = target.IndexOf('?');
            if (qIdx >= 0) { path = target[..qIdx]; queryStr = target[(qIdx + 1)..]; }
            var req = new TestRequest
            {
                Method = method,
                Target = target,
                Path = path,
                Query = ParseQuery(queryStr),
                Headers = headers,
                BodyBytes = body
            };
            lock (Requests) Requests.Add(req);
            TestResponse resp;
            try { resp = Handler(req); }
            catch (Exception ex)
            {
                resp = TestResponse.Text("handler error: " + ex.Message, "text/plain; charset=utf-8", 500);
            }
            var sb = new StringBuilder();
            sb.Append($"HTTP/1.1 {resp.Status} {Reason(resp.Status)}\r\n");
            sb.Append($"Content-Type: {resp.ContentType}\r\n");
            sb.Append($"Content-Length: {resp.BodyBytes.Length}\r\n");
            sb.Append("Connection: close\r\n");
            foreach (var h in resp.Headers) sb.Append($"{h.Key}: {h.Value}\r\n");
            sb.Append("\r\n");
            var headBytes = Encoding.UTF8.GetBytes(sb.ToString());
            await stream.WriteAsync(headBytes).ConfigureAwait(false);
            if (resp.BodyBytes.Length > 0) await stream.WriteAsync(resp.BodyBytes).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }
        catch
        {
            // 忽略连接错误
        }
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK", 201 => "Created", 204 => "No Content", 301 => "Moved Permanently", 302 => "Found",
        304 => "Not Modified", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found",
        500 => "Internal Server Error", 502 => "Bad Gateway", _ => "Status"
    };

    public static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query)) return dict;
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var key = eq >= 0 ? part[..eq] : part;
            var val = eq >= 0 ? part[(eq + 1)..] : "";
            key = Decode(key); val = Decode(val);
            if (dict.ContainsKey(key)) dict[key] += "," + val; else dict[key] = val;
        }
        return dict;
    }

    private static string Decode(string s)
    {
        try { return Uri.UnescapeDataString(s.Replace('+', ' ')); } catch { return s; }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        _cts.Dispose();
    }

    private sealed class BufferedReader
    {
        private readonly Stream _stream;
        private readonly byte[] _buf = new byte[8192];
        private int _start, _end;

        public BufferedReader(Stream stream) { _stream = stream; }

        private async Task<bool> FillAsync()
        {
            if (_start < _end) return true;
            _start = 0;
            _end = await _stream.ReadAsync(_buf.AsMemory(0, _buf.Length)).ConfigureAwait(false);
            return _end > 0;
        }

        public async Task<string?> ReadLineAsync()
        {
            var sb = new List<byte>();
            while (true)
            {
                if (!await FillAsync().ConfigureAwait(false))
                    return sb.Count == 0 ? null : Encoding.UTF8.GetString(sb.ToArray());
                var b = _buf[_start++];
                if (b == (byte)'\n')
                {
                    if (sb.Count > 0 && sb[^1] == (byte)'\r') sb.RemoveAt(sb.Count - 1);
                    return Encoding.UTF8.GetString(sb.ToArray());
                }
                sb.Add(b);
            }
        }

        public async Task<byte[]> ReadExactAsync(int length)
        {
            var result = new byte[length];
            var pos = 0;
            var available = _end - _start;
            if (available > 0)
            {
                var take = Math.Min(available, length);
                Buffer.BlockCopy(_buf, _start, result, 0, take);
                _start += take;
                pos += take;
            }
            while (pos < length)
            {
                var n = await _stream.ReadAsync(result.AsMemory(pos, length - pos)).ConfigureAwait(false);
                if (n <= 0) break;
                pos += n;
            }
            return pos == length ? result : result[..pos];
        }
    }
}
