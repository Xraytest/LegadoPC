using System.Globalization;
using System.Text;
using LegadoPC.Core.Http;
using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Utils;

namespace LegadoPC.Core.Tts;

public sealed class HttpTtsException : Exception
{
    public bool Retryable { get; }
    public HttpTtsException(string message, bool retryable = false) : base(message) { Retryable = retryable; }
}

/// <summary>
/// HTTP TTS 请求模板：{{speakText}} / {{speakSpeed}} 与任意 JS 表达式（如 {{encodeURIComponent(speakText)}}、
/// {{JSON.stringify(speakText)}}），用于 URL、请求头值与 POST 请求体。
/// </summary>
public static class TtsTemplate
{
    public static string Expand(string? template, string speakText, double speakSpeed, RuleRuntime? runtime)
    {
        if (string.IsNullOrEmpty(template)) return "";
        if (!template.Contains("{{")) return template;
        return RuleAnalyzer.InnerRuleBraces(template, "{{", inner =>
        {
            var ctx = new JsRunContext
            {
                runtime = runtime,
                content = speakText,
                speakText = speakText,
                speakSpeed = speakSpeed,
                extra = new Dictionary<string, object?> { ["speakText"] = speakText, ["speakSpeed"] = speakSpeed }
            };
            var value = JsRunner.Evaluate(inner, ctx);
            return AnalyzeUrl.FormatJs(value);
        });
    }

    /// <summary>对展开后的 URL 做查询参数编码（文本直写中文/空格会被编码为 UTF-8；已编码片段保持不变）。</summary>
    public static string EncodeUrl(string rawUrl, string? charset = null)
    {
        rawUrl = rawUrl.Trim();
        var hash = rawUrl.IndexOf('#');
        var frag = "";
        if (hash >= 0) { frag = rawUrl[hash..]; rawUrl = rawUrl[..hash]; }

        var q = rawUrl.IndexOf('?');
        var basePart = q >= 0 ? rawUrl[..q] : rawUrl;
        var query = q >= 0 ? rawUrl[(q + 1)..] : null;

        // 路径中的非 ASCII / 空格编码，保留已存在的百分号转义
        var sb = new StringBuilder(basePart.Length + 16);
        for (var i = 0; i < basePart.Length; i++)
        {
            var c = basePart[i];
            if (c == '%' && i + 2 < basePart.Length && Uri.IsHexDigit(basePart[i + 1]) && Uri.IsHexDigit(basePart[i + 2]))
            {
                sb.Append(basePart, i, 3);
                i += 2;
            }
            else if (c > 127 || c == ' ')
            {
                sb.Append(Uri.EscapeDataString(c.ToString()));
            }
            else sb.Append(c);
        }
        var result = sb.ToString();
        if (query != null)
        {
            var enc = string.IsNullOrEmpty(charset) ? null : EncodingUtils.ForCharset(charset);
            result += "?" + EncodeQueryPreserving(query, enc);
        }
        return result + frag;
    }

    private static string EncodeQueryPreserving(string query, Encoding? enc)
    {
        // 逐段编码：兼容已编码的值，同时把中文/空格编码为 UTF-8
        var sb = new StringBuilder(query.Length + 16);
        var pos = 0;
        while (pos <= query.Length)
        {
            if (sb.Length > 0) sb.Append('&');
            var amp = query.IndexOf('&', pos);
            if (amp < 0) amp = query.Length;
            if (amp == pos && pos == query.Length) break;
            var seg = query[pos..amp];
            var eq = seg.IndexOf('=');
            if (eq >= 0)
            {
                var k = seg[..eq];
                var v = seg[(eq + 1)..];
                sb.Append(UrlUtils.IsEncodedQuery(k) ? k : UrlUtils.QueryEncode(k, enc ?? Encoding.UTF8));
                sb.Append('=');
                sb.Append(UrlUtils.IsEncodedQuery(v) ? v : UrlUtils.QueryEncode(v, enc ?? Encoding.UTF8));
            }
            else
            {
                sb.Append(UrlUtils.IsEncodedQuery(seg) ? seg : UrlUtils.QueryEncode(seg, enc ?? Encoding.UTF8));
            }
            pos = amp + 1;
        }
        return sb.ToString();
    }
}

/// <summary>根据 HttpTtsSource 生成请求（GET/POST、模板、请求头、超时）。</summary>
public static class HttpTtsRequestBuilder
{
    public static FetchRequest BuildRequest(HttpTtsSource source, string speakText, double speakSpeed, RuleRuntime? runtime)
    {
        if (source == null) throw new HttpTtsException("未配置 TTS 服务");
        var rawUrl = TtsTemplate.Expand(source.url, speakText, speakSpeed, runtime);
        rawUrl = rawUrl.Trim();
        if (rawUrl.Length == 0) throw new HttpTtsException("TTS 服务地址为空");
        if (!rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new HttpTtsException("TTS 服务地址必须以 http:// 或 https:// 开头：" + rawUrl);

        var method = string.IsNullOrWhiteSpace(source.method) ? "GET" : source.method.Trim().ToUpperInvariant();
        if (method != "GET" && method != "POST") method = "GET";

        var url = TtsTemplate.EncodeUrl(rawUrl);
        var headers = ParseHeaders(source.header);
        foreach (var key in headers.Keys.ToList())
            headers[key] = TtsTemplate.Expand(headers[key], speakText, speakSpeed, runtime);

        var req = new FetchRequest
        {
            url = url,
            method = method,
            timeoutMs = Math.Clamp(source.timeoutSeconds <= 0 ? 30 : source.timeoutSeconds, 3, 300) * 1000,
            retry = 0
        };

        if (method == "GET")
        {
            headers.Remove("Content-Type");
        }
        else
        {
            var bodyText = TtsTemplate.Expand(source.body ?? "", speakText, speakSpeed, runtime);
            if (bodyText.Length > 0)
            {
                req.body = Encoding.UTF8.GetBytes(bodyText);
                if (!headers.Keys.Any(k => k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
                {
                    var trimmed = bodyText.TrimStart();
                    if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
                        headers["Content-Type"] = "application/json; charset=utf-8";
                    else if (trimmed.StartsWith('<'))
                        headers["Content-Type"] = "application/xml; charset=utf-8";
                    else if (bodyText.Contains('=') || bodyText.Contains('&'))
                        headers["Content-Type"] = "application/x-www-form-urlencoded; charset=utf-8";
                    else
                        headers["Content-Type"] = "text/plain; charset=utf-8";
                }
            }
            else if (!headers.Keys.Any(k => k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
            {
                headers["Content-Type"] = "application/x-www-form-urlencoded";
            }
        }

        foreach (var kv in headers) req.headers[kv.Key] = kv.Value;
        return req;
    }

    public static Dictionary<string, string> ParseHeaders(string? header)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var parsed = AnalyzeUrl.ParseHeaderJson(header);
        if (parsed != null)
        {
            foreach (var kv in parsed) dict[kv.Key] = kv.Value;
            return dict;
        }
        if (string.IsNullOrWhiteSpace(header)) return dict;
        foreach (var line in header.Split('\n'))
        {
            var idx = line.IndexOf(':');
            if (idx > 0) dict[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }
        return dict;
    }
}
