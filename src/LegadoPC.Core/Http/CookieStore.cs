using System.Globalization;
using System.Net;
using System.Text;
using Newtonsoft.Json;

namespace LegadoPC.Core.Http;

public sealed class CookieEntry
{
    public string domain { get; set; } = "";
    public string name { get; set; } = "";
    public string value { get; set; } = "";
    public string path { get; set; } = "/";
    public bool hostOnly { get; set; } = true;
    public bool secure { get; set; }
    public bool httpOnly { get; set; }
    public long expiresUtc { get; set; } // 0 = session

    [JsonIgnore]
    public bool IsExpired => expiresUtc > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expiresUtc;
}

/// <summary>可持久化的 Cookie 罐（按域/路径匹配，支持 JS cookie.getCookie/setCookie）。</summary>
public sealed class CookieStore
{
    private readonly object _lock = new();
    private readonly List<CookieEntry> _cookies = new();
    private readonly string? _filePath;
    private bool _dirty;

    public CookieStore(string? filePath = null)
    {
        _filePath = filePath;
        Load();
    }

    private void Load()
    {
        if (string.IsNullOrEmpty(_filePath) || !File.Exists(_filePath)) return;
        try
        {
            var json = File.ReadAllText(_filePath);
            var list = JsonConvert.DeserializeObject<List<CookieEntry>>(json);
            if (list != null)
            {
                lock (_lock) _cookies.AddRange(list.Where(c => !c.IsExpired));
            }
        }
        catch
        {
            // 损坏的 cookie 文件忽略
        }
    }

    public void Save(bool force = false)
    {
        if (string.IsNullOrEmpty(_filePath)) return;
        if (!_dirty && !force) return;
        List<CookieEntry> snapshot;
        lock (_lock)
        {
            _cookies.RemoveAll(c => c.IsExpired);
            snapshot = _cookies.ToList();
            _dirty = false;
        }
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(snapshot, Formatting.Indented));
            File.Move(tmp, _filePath, true);
        }
        catch
        {
            // 忽略持久化失败
        }
    }

    public string GetCookieHeader(Uri uri)
    {
        var host = uri.Host;
        var path = uri.AbsolutePath;
        if (string.IsNullOrEmpty(path)) path = "/";
        var isSecure = uri.Scheme == Uri.UriSchemeHttps;
        List<CookieEntry> matched;
        lock (_lock)
        {
            _cookies.RemoveAll(c => c.IsExpired);
            matched = _cookies.Where(c => MatchDomain(c, host) && MatchPath(c, path) && (!c.secure || isSecure)).ToList();
        }
        if (matched.Count == 0) return "";
        // 同名取路径更长的
        var byName = matched
            .GroupBy(c => c.name)
            .Select(g => g.OrderByDescending(c => c.path.Length).First())
            .Select(c => $"{c.name}={c.value}");
        return string.Join("; ", byName);
    }

    private static bool MatchDomain(CookieEntry c, string host)
    {
        if (c.hostOnly) return string.Equals(c.domain, host, StringComparison.OrdinalIgnoreCase);
        var d = c.domain.TrimStart('.');
        return string.Equals(host, d, StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchPath(CookieEntry c, string requestPath)
    {
        var cp = string.IsNullOrEmpty(c.path) ? "/" : c.path;
        if (cp == "/") return true;
        if (!requestPath.StartsWith(cp, StringComparison.Ordinal)) return false;
        return requestPath.Length == cp.Length || cp.EndsWith('/') || requestPath[cp.Length] == '/';
    }

    /// <summary>解析并保存响应 Set-Cookie 头。</summary>
    public void StoreFromResponse(Uri requestUri, IEnumerable<string> setCookieHeaders)
    {
        foreach (var header in setCookieHeaders)
        {
            var entry = ParseSetCookie(header, requestUri);
            if (entry == null) continue;
            lock (_lock)
            {
                var existing = _cookies.FirstOrDefault(c =>
                    c.name == entry.name && c.domain.Equals(entry.domain, StringComparison.OrdinalIgnoreCase) && c.path == entry.path && c.hostOnly == entry.hostOnly);
                if (existing != null) _cookies.Remove(existing);
                if (entry.IsExpired || entry.value == "")
                {
                    // Max-Age=0 / 空值代表删除
                    if (entry.value == "" && entry.expiresUtc > 0) { _dirty = true; continue; }
                }
                _cookies.Add(entry);
                _dirty = true;
            }
        }
    }

    private static CookieEntry? ParseSetCookie(string header, Uri requestUri)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        var parts = header.Split(';');
        var nv = parts[0];
        var eq = nv.IndexOf('=');
        if (eq <= 0) return null;
        var entry = new CookieEntry
        {
            name = nv[..eq].Trim(),
            value = nv[(eq + 1)..].Trim(),
            domain = requestUri.Host,
            hostOnly = true,
            path = DefaultPath(requestUri.AbsolutePath)
        };
        for (var i = 1; i < parts.Length; i++)
        {
            var p = parts[i].Trim();
            if (p.Length == 0) continue;
            var peq = p.IndexOf('=');
            var key = (peq >= 0 ? p[..peq] : p).Trim().ToLowerInvariant();
            var val = peq >= 0 ? p[(peq + 1)..].Trim() : "";
            switch (key)
            {
                case "domain":
                    if (val.Length > 0)
                    {
                        entry.domain = val.TrimStart('.').ToLowerInvariant();
                        entry.hostOnly = false;
                    }
                    break;
                case "path":
                    if (val.StartsWith('/')) entry.path = val;
                    break;
                case "expires":
                    if (DateTimeOffset.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                        entry.expiresUtc = dto.ToUnixTimeSeconds();
                    break;
                case "max-age":
                    if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sec))
                        entry.expiresUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + sec;
                    break;
                case "secure":
                    entry.secure = true;
                    break;
                case "httponly":
                    entry.httpOnly = true;
                    break;
            }
        }
        return entry;
    }

    private static string DefaultPath(string requestPath)
    {
        if (string.IsNullOrEmpty(requestPath) || !requestPath.StartsWith('/')) return "/";
        var lastSlash = requestPath.LastIndexOf('/');
        if (lastSlash <= 0) return "/";
        return requestPath[..lastSlash];
    }

    // ---- JS cookie API（Legado 风格：按 url/domain 存取） ----

    public string getCookie(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        if (!url.Contains("://")) url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
        return GetCookieHeader(uri);
    }

    public void setCookie(string? url, string? cookie)
    {
        if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(cookie)) return;
        if (!url.Contains("://")) url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        // 支持 "a=1; b=2" 或整段 Set-Cookie
        foreach (var part in cookie.Split(';'))
        {
            var p = part.Trim();
            if (p.Length == 0) continue;
            var eq = p.IndexOf('=');
            if (eq <= 0) continue;
            var name = p[..eq].Trim();
            var value = p[(eq + 1)..].Trim();
            // 跳过属性名
            if (name.Equals("path", StringComparison.OrdinalIgnoreCase) || name.Equals("domain", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("expires", StringComparison.OrdinalIgnoreCase) || name.Equals("max-age", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("httponly", StringComparison.OrdinalIgnoreCase) || name.Equals("secure", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("samesite", StringComparison.OrdinalIgnoreCase)) continue;
            lock (_lock)
            {
                var existing = _cookies.FirstOrDefault(c => c.name == name && c.domain.Equals(uri.Host, StringComparison.OrdinalIgnoreCase) && c.hostOnly);
                if (existing != null) _cookies.Remove(existing);
                _cookies.Add(new CookieEntry { name = name, value = value, domain = uri.Host, hostOnly = true, path = "/" });
                _dirty = true;
            }
        }
        Save();
    }

    public void replaceCookie(string? url, string? cookie)
    {
        if (string.IsNullOrEmpty(url)) return;
        if (!url.Contains("://")) url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        lock (_lock)
        {
            _cookies.RemoveAll(c => c.hostOnly && c.domain.Equals(uri.Host, StringComparison.OrdinalIgnoreCase));
            _dirty = true;
        }
        setCookie(url, cookie);
    }

    public void deleteCookie(string? url)
    {
        if (string.IsNullOrEmpty(url)) return;
        if (!url.Contains("://")) url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        lock (_lock)
        {
            _cookies.RemoveAll(c => c.hostOnly && c.domain.Equals(uri.Host, StringComparison.OrdinalIgnoreCase));
            _dirty = true;
        }
        Save();
    }

    public int Count
    {
        get { lock (_lock) { _cookies.RemoveAll(c => c.IsExpired); return _cookies.Count; } }
    }

    public void Clear()
    {
        lock (_lock) { _cookies.Clear(); _dirty = true; }
        Save(true);
    }
}
