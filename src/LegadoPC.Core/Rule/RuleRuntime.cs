using System.Collections.Concurrent;
using LegadoPC.Core.Http;

namespace LegadoPC.Core.Rule;

/// <summary>JS 规则可访问的内存缓存（cache.get/put/delete）。</summary>
public sealed class JsCache
{
    private sealed record Entry(string Value, long ExpireAtMs);
    private readonly ConcurrentDictionary<string, Entry> _map = new();

    public string? get(string? key)
    {
        if (key == null) return null;
        if (!_map.TryGetValue(key, out var e)) return null;
        if (e.ExpireAtMs > 0 && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > e.ExpireAtMs)
        {
            _map.TryRemove(key, out _);
            return null;
        }
        return e.Value;
    }

    public string put(string? key, object? value, double timeoutSeconds = 0)
    {
        if (key == null) return "";
        var expire = timeoutSeconds > 0 ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (long)(timeoutSeconds * 1000) : 0;
        _map[key] = new Entry(value?.ToString() ?? "", expire);
        return "";
    }

    public void delete(string? key)
    {
        if (key != null) _map.TryRemove(key, out _);
    }

    public void Clear() => _map.Clear();
}

/// <summary>规则执行运行环境：HTTP、JS 缓存、日志。</summary>
public sealed class RuleRuntime
{
    public HttpService Http { get; }
    public JsCache Cache { get; } = new();
    public Action<string>? LogSink { get; set; }
    private readonly ConcurrentQueue<string> _recentLogs = new();

    public RuleRuntime(HttpService http, Action<string>? logSink = null)
    {
        Http = http;
        LogSink = logSink;
    }

    public void Log(string message)
    {
        _recentLogs.Enqueue($"[{DateTime.Now:HH:mm:ss}] {message}");
        while (_recentLogs.Count > 500) _recentLogs.TryDequeue(out _);
        try { LogSink?.Invoke(message); } catch { }
    }

    public IReadOnlyCollection<string> RecentLogs => _recentLogs.ToArray();
}
