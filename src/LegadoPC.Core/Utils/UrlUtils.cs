using System.Text.RegularExpressions;

namespace LegadoPC.Core.Utils;

public static class UrlUtils
{
    public static string GetAbsoluteURL(string? baseUrl, string? url)
    {
        if (string.IsNullOrEmpty(url)) return baseUrl ?? "";
        url = url.Trim();
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("local:", StringComparison.OrdinalIgnoreCase))
            return url;
        if (string.IsNullOrEmpty(baseUrl)) return url;

        if (url.StartsWith("//"))
        {
            var scheme = Scheme(baseUrl);
            return scheme + ":" + url;
        }

        if (!TryParseBase(baseUrl, out var scheme2, out var host, out var basePath, out var query))
        {
            return url;
        }

        if (url.StartsWith('#')) return baseUrl.Split('#')[0] + url;

        if (url.StartsWith('?'))
        {
            var origin = $"{scheme2}://{host}{basePath}";
            return origin + url;
        }

        if (url.StartsWith('/'))
        {
            return $"{scheme2}://{host}{url}";
        }

        // 相对路径：基于 baseUrl 目录
        var dir = basePath;
        var lastSlash = dir.LastIndexOf('/');
        dir = lastSlash >= 0 ? dir[..(lastSlash + 1)] : "/";

        // 处理 ../ 与 ./
        var combined = dir + url;
        return $"{scheme2}://{host}{NormalizePath(combined)}";
    }

    private static string NormalizePath(string path)
    {
        var queryIndex = path.IndexOfAny(new[] { '?', '#' });
        var suffix = "";
        if (queryIndex >= 0)
        {
            suffix = path[queryIndex..];
            path = path[..queryIndex];
        }
        var trailingSlash = path.EndsWith('/');
        var segments = path.Split('/');
        var stack = new List<string>();
        foreach (var seg in segments)
        {
            if (seg == ".") continue;
            if (seg == "..")
            {
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                continue;
            }
            stack.Add(seg);
        }
        var result = string.Join("/", stack);
        if (!result.StartsWith('/')) result = "/" + result;
        if (trailingSlash && !result.EndsWith('/')) result += "/";
        return result + suffix;
    }

    private static string Scheme(string url)
    {
        var i = url.IndexOf("://", StringComparison.Ordinal);
        return i > 0 ? url[..i] : "https";
    }

    private static bool TryParseBase(string baseUrl, out string scheme, out string host, out string path, out string query)
    {
        scheme = "https"; host = ""; path = "/"; query = "";
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)) return false;
        scheme = uri.Scheme;
        host = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        path = string.IsNullOrEmpty(uri.AbsolutePath) ? "/" : uri.AbsolutePath;
        query = uri.Query;
        return true;
    }

    public static string GetBaseUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
        return $"{uri.Scheme}://{(uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}")}";
    }

    public static string GetHost(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
        return uri.Host;
    }

    public static string GetSubDomain(string url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        var host = GetHost(url);
        var parts = host.Split('.');
        if (parts.Length <= 2) return host;
        return string.Join(".", parts[^2..]);
    }

    private static readonly Regex QueryPercentRegex = new("%[0-9A-Fa-f]{2}", RegexOptions.Compiled);
    private static readonly Regex UnreservedFormRegex = new(@"^[A-Za-z0-9\-_.* ]*$", RegexOptions.Compiled);
    private static readonly Regex QueryAllowedRegex = new(@"^[A-Za-z0-9\-_.~!$&()*+,/:;=?@\[\]^`{|}]*$", RegexOptions.Compiled);

    public static bool IsEncodedForm(string s)
    {
        // 已编码：不含需要编码的字符（中文、&、=、?、#等），或全部 % 均为合法转义
        if (string.IsNullOrEmpty(s)) return true;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '%')
            {
                if (i + 2 >= s.Length || !Uri.IsHexDigit(s[i + 1]) || !Uri.IsHexDigit(s[i + 2])) return false;
                i += 2;
                continue;
            }
            if (c > 127) return false;
            if (c == '&' || c == '=' || c == '?' || c == '#' || c == '+' || c == '\r' || c == '\n' || c == '\t' || c == ' ') return false;
        }
        return true;
    }

    public static bool IsEncodedQuery(string s)
    {
        if (string.IsNullOrEmpty(s)) return true;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '%')
            {
                if (i + 2 >= s.Length || !Uri.IsHexDigit(s[i + 1]) || !Uri.IsHexDigit(s[i + 2])) return false;
                i += 2;
                continue;
            }
            if (c > 127) return false;
            if (c == ' ' || c == '\r' || c == '\n' || c == '\t' || c == '"' || c == '<' || c == '>') return false;
        }
        return true;
    }

    /// <summary>表单编码（空格为 +），与 java.net.URLEncoder 对齐。</summary>
    public static string FormEncode(string value, System.Text.Encoding encoding)
    {
        return Uri.EscapeDataString(value).Replace("%20", "+");
    }

    /// <summary>查询参数编码（空格为 %20，保留 !$&()*+,/:;=?@[] 等）。</summary>
    public static string QueryEncode(string value, System.Text.Encoding encoding)
    {
        return Uri.EscapeDataString(value);
    }

    /// <summary>对形如 a=b&amp;c=d 的参数串逐项编码（保留已编码过的项）。</summary>
    public static string EncodeParams(string paramsStr, string? charset, bool isQuery)
    {
        var encoding = EncodingUtils.GetEncodingOrNull(charset);
        var checkEncoded = encoding == null;
        if (isQuery && encoding != null)
        {
            if (IsEncodedQuery(paramsStr)) return paramsStr;
            return QueryEncodePreservingStructure(paramsStr, encoding);
        }

        var sb = new System.Text.StringBuilder();
        var len = paramsStr.Length;
        var pos = 0;
        while (pos <= len)
        {
            if (sb.Length > 0) sb.Append('&');
            var ampOffset = paramsStr.IndexOf('&', pos);
            if (ampOffset == -1) ampOffset = len;
            var eqOffset = paramsStr.IndexOf('=', pos);
            string key, valueRaw;
            bool hasValue;
            if (eqOffset == -1 || eqOffset > ampOffset)
            {
                key = paramsStr[pos..ampOffset];
                valueRaw = "";
                hasValue = false;
            }
            else
            {
                key = paramsStr[pos..eqOffset];
                valueRaw = paramsStr[(eqOffset + 1)..ampOffset];
                hasValue = true;
            }
            sb.Append(EncodeComponent(key, checkEncoded, encoding, isQuery));
            if (hasValue)
            {
                sb.Append('=');
                sb.Append(EncodeComponent(valueRaw, checkEncoded, encoding, isQuery));
            }
            pos = ampOffset + 1;
        }
        return sb.ToString();
    }

    private static string EncodeComponent(string value, bool checkEncoded, System.Text.Encoding? encoding, bool isQuery)
    {
        var already = isQuery ? IsEncodedQuery(value) : IsEncodedForm(value);
        if (checkEncoded && already) return value;
        if (encoding == null) return Uri.EscapeDataString(value).Replace("%20", "+");
        return isQuery ? QueryEncode(value, encoding) : FormEncode(value, encoding);
    }

    private static string QueryEncodePreservingStructure(string paramsStr, System.Text.Encoding encoding)
    {
        // 已整体编码（如 %E4%B8%AD&page=2）：保留结构，确保合法
        var sb = new System.Text.StringBuilder();
        var pos = 0;
        var len = paramsStr.Length;
        while (pos <= len)
        {
            if (sb.Length > 0) sb.Append('&');
            var amp = paramsStr.IndexOf('&', pos);
            if (amp == -1) amp = len;
            var segment = paramsStr[pos..amp];
            var eq = segment.IndexOf('=');
            if (eq >= 0)
            {
                sb.Append(IsEncodedQuery(segment[..eq]) ? segment[..eq] : QueryEncode(segment[..eq], encoding));
                sb.Append('=');
                var v = segment[(eq + 1)..];
                sb.Append(IsEncodedQuery(v) ? v : QueryEncode(v, encoding));
            }
            else
            {
                sb.Append(IsEncodedQuery(segment) ? segment : QueryEncode(segment, encoding));
            }
            pos = amp + 1;
        }
        return sb.ToString().TrimEnd('&');
    }
}
