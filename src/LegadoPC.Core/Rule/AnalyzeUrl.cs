using System.Text;
using System.Text.RegularExpressions;
using LegadoPC.Core.Http;
using LegadoPC.Core.Models;
using LegadoPC.Core.Utils;
using Newtonsoft.Json.Linq;

namespace LegadoPC.Core.Rule;

/// <summary>
/// URL 规则解析（对齐 Legado AnalyzeUrl）：支持 @js/&lt;js&gt;、{{js}} 模板、&lt;1,2,3&gt; 分页、
/// ,{JSON} 请求选项（method/headers/body/charset/retry/js）、查询参数编码与相对地址解析。
/// </summary>
public sealed class AnalyzeUrl
{
    private static readonly Regex JsPattern = new(@"<js>([\w\W]*?)</js>|@js:([\w\W]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PagePattern = new(@"<(.*?)>", RegexOptions.Compiled);
    public static readonly Regex ParamPattern = new(@"\s*,\s*(?=\{)", RegexOptions.Compiled);

    private readonly string _mUrl;
    private readonly string? _key;
    private readonly int? _page;
    private readonly string? _speakText;
    private readonly int? _speakSpeed;
    private string _baseUrl;
    private readonly BookSource? _source;
    private readonly Book? _book;
    private readonly BookChapter? _chapter;
    private readonly RuleRuntime? _runtime;
    private readonly string? _redirectUrl;
    private readonly int _timeoutMs;

    public string ruleUrl { get; private set; } = "";
    public string url { get; private set; } = "";
    public string urlNoQuery { get; private set; } = "";
    public string? type { get; private set; }
    public Dictionary<string, string> headerMap { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string method { get; private set; } = "GET";
    private string? _bodyText;
    private string? _encodedForm;
    private string? _encodedQuery;
    private string? _charset;
    private int _retry;
    private string? _proxy;
    private string? webJs;
    private bool _useWebView;
    private readonly Dictionary<string, string> _variables = new();

    public AnalyzeUrl(
        string mUrl,
        string? key = null,
        int? page = null,
        string? speakText = null,
        int? speakSpeed = null,
        string baseUrl = "",
        BookSource? source = null,
        Book? book = null,
        BookChapter? chapter = null,
        RuleRuntime? runtime = null,
        string? redirectUrl = null,
        int timeoutMs = 0)
    {
        _mUrl = mUrl ?? "";
        _key = key;
        _page = page;
        _speakText = speakText;
        _speakSpeed = speakSpeed;
        _baseUrl = baseUrl ?? "";
        _source = source;
        _book = book;
        _chapter = chapter;
        _runtime = runtime;
        _redirectUrl = redirectUrl;
        _timeoutMs = timeoutMs;

        var pm = ParamPattern.Match(_baseUrl);
        if (pm.Success) _baseUrl = _baseUrl[..pm.Index];

        LoadSourceHeaders();
    }

    private void LoadSourceHeaders()
    {
        var header = _source?.header;
        if (!string.IsNullOrWhiteSpace(header))
        {
            var parsed = ParseHeaderJson(header);
            if (parsed != null)
            {
                foreach (var kv in parsed) headerMap[kv.Key] = kv.Value;
            }
        }
        if (headerMap.TryGetValue("proxy", out var proxy))
        {
            _proxy = proxy;
            headerMap.Remove("proxy");
        }
    }

    public static Dictionary<string, string>? ParseHeaderJson(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        try
        {
            var token = JToken.Parse(header);
            if (token is JObject jo)
            {
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in jo.Properties())
                    dict[p.Name] = p.Value.Type == JTokenType.String ? p.Value.Value<string>() ?? "" : p.Value.ToString(Newtonsoft.Json.Formatting.None);
                return dict;
            }
            if (token is JArray ja)
            {
                // 兼容 ["Key: Value"] 形式
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in ja)
                {
                    var s = item.ToString();
                    var idx = s.IndexOf(':');
                    if (idx > 0) dict[s[..idx].Trim()] = s[(idx + 1)..].Trim();
                }
                return dict;
            }
        }
        catch
        {
            // 非 JSON：按行解析 Key: Value
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in header.Split('\n'))
            {
                var idx = line.IndexOf(':');
                if (idx > 0) dict[line[..idx].Trim()] = line[(idx + 1)..].Trim();
            }
            return dict.Count > 0 ? dict : null;
        }
        return null;
    }

    private object? EvalJs(string jsStr, object? result)
    {
        var ctx = new JsRunContext
        {
            runtime = _runtime,
            source = _source,
            book = _book,
            chapter = _chapter,
            baseUrl = _baseUrl,
            result = result,
            content = result,
            page = _page,
            key = _key,
            speakText = _speakText,
            speakSpeed = _speakSpeed,
            redirectUrl = _redirectUrl,
            getVar = Get,
            putVar = (k, v) => Put(k, v),
            ajax = null
        };
        return JsRunner.Evaluate(jsStr, ctx);
    }

    public string Put(string key, string value)
    {
        _variables[key] = value;
        if (_chapter != null) _chapter.putVariable(key, value);
        else if (_book != null) _book.putVariable(key, value);
        return value;
    }

    public string Get(string key)
    {
        if (key == "bookName" && _book != null) return _book.name;
        if (key == "title" && _chapter != null) return _chapter.title;
        if (_variables.TryGetValue(key, out var v) && v.Length > 0) return v;
        var cv = _chapter?.getVariable(key);
        if (!string.IsNullOrEmpty(cv)) return cv;
        var bv = _book?.getVariable(key);
        if (!string.IsNullOrEmpty(bv)) return bv;
        return "";
    }

    public void Analyze()
    {
        ruleUrl = _mUrl;
        AnalyzeJs();
        ReplaceKeyPageJs();
        ParseUrl();
    }

    private void AnalyzeJs()
    {
        var matches = JsPattern.Matches(ruleUrl);
        if (matches.Count == 0) return;
        var start = 0;
        var result = ruleUrl;
        foreach (Match m in matches)
        {
            if (m.Index > start)
            {
                var text = ruleUrl[start..m.Index].Trim();
                if (text.Length > 0) result = text.Replace("@result", result);
            }
            var js = m.Groups[2].Success && m.Groups[2].Value.Length > 0 ? m.Groups[2].Value : m.Groups[1].Value;
            var eval = EvalJs(js, result);
            result = FormatJs(eval);
            start = m.Index + m.Length;
        }
        if (ruleUrl.Length > start)
        {
            var text = ruleUrl[start..].Trim();
            if (text.Length > 0) result = text.Replace("@result", result);
        }
        ruleUrl = result;
    }

    public static string FormatJs(object? eval)
    {
        switch (eval)
        {
            case null: return "";
            case string s: return s;
            case double d when Math.Abs(d % 1.0) < 1e-9: return d.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            case JToken jt: return jt is JValue jv ? JsonPathEngine.ToText(jv) : jt.ToString(Newtonsoft.Json.Formatting.None);
            default: return JsJavaHelper.ToStr(eval);
        }
    }

    private void ReplaceKeyPageJs()
    {
        // {{js}} 模板
        if (ruleUrl.Contains("{{") && ruleUrl.Contains("}}"))
        {
            var replaced = RuleAnalyzer.InnerRuleBraces(ruleUrl, "{{", inner => FormatJs(EvalJs(inner, null)));
            if (!string.IsNullOrEmpty(replaced)) ruleUrl = replaced;
        }
        // <1,2,3> 分页
        if (_page.HasValue)
        {
            var matches = PagePattern.Matches(ruleUrl);
            foreach (Match m in matches)
            {
                var pages = m.Groups[1].Value.Split(',');
                var chosen = _page.Value <= pages.Length
                    ? pages[Math.Max(0, _page.Value - 1)].Trim()
                    : pages[^1].Trim();
                ruleUrl = ruleUrl.Replace(m.Value, chosen);
            }
        }
    }

    private void ParseUrl()
    {
        var optionMatch = ParamPattern.Match(ruleUrl);
        var urlNoOption = optionMatch.Success ? ruleUrl[..optionMatch.Index] : ruleUrl;
        url = UrlUtils.GetAbsoluteURL(_baseUrl, urlNoOption);
        var newBase = UrlUtils.GetBaseUrl(url);
        if (!string.IsNullOrEmpty(newBase)) _baseUrl = newBase;

        if (optionMatch.Success)
        {
            var optionStr = ruleUrl[(optionMatch.Index + optionMatch.Length)..];
            JObject? option = null;
            try { option = JObject.Parse(optionStr); } catch { }
            if (option != null)
            {
                var m = GetStr(option, "method");
                if (!string.IsNullOrEmpty(m) && m.Equals("POST", StringComparison.OrdinalIgnoreCase)) method = "POST";
                var headers = option["headers"];
                if (headers != null)
                {
                    if (headers is JObject hjo)
                    {
                        foreach (var p in hjo.Properties())
                            headerMap[p.Name] = p.Value.Type == JTokenType.String ? p.Value.Value<string>() ?? "" : p.Value.ToString(Newtonsoft.Json.Formatting.None);
                    }
                    else if (headers.Type == JTokenType.String)
                    {
                        var parsed = ParseHeaderJson(headers.Value<string>());
                        if (parsed != null) foreach (var kv in parsed) headerMap[kv.Key] = kv.Value;
                    }
                }
                var bodyTok = option["body"];
                if (bodyTok != null)
                {
                    _bodyText = bodyTok.Type == JTokenType.String ? bodyTok.Value<string>() ?? "" : bodyTok.ToString(Newtonsoft.Json.Formatting.None);
                }
                type = GetStr(option, "type");
                _charset = GetStr(option, "charset");
                var retryVal = GetStr(option, "retry");
                if (!string.IsNullOrEmpty(retryVal) && int.TryParse(retryVal, out var rv)) _retry = rv;
                var webViewTok = option["webView"];
                _useWebView = webViewTok != null && (webViewTok.Type == JTokenType.Boolean ? webViewTok.Value<bool>() : bool.TryParse(webViewTok.ToString(), out var wv) && wv);
                webJs = GetStr(option, "webJs");
                var jsStr = GetStr(option, "js");
                if (!string.IsNullOrEmpty(jsStr))
                {
                    var evaluated = EvalJs(jsStr, url);
                    var newUrl = FormatJs(evaluated);
                    if (!string.IsNullOrEmpty(newUrl)) url = newUrl;
                }
            }
        }
        urlNoQuery = url;
        if (method == "GET")
        {
            var pos = url.IndexOf('?');
            if (pos != -1)
            {
                _encodedQuery = UrlUtils.EncodeParams(url[(pos + 1)..], _charset, true);
                urlNoQuery = url[..pos];
            }
        }
        else if (method == "POST")
        {
            if (_bodyText != null)
            {
                var trimmed = _bodyText.Trim();
                var isJson = trimmed.StartsWith('{') || trimmed.StartsWith('[');
                var isXml = trimmed.StartsWith('<');
                var hasContentType = headerMap.ContainsKey("Content-Type");
                if (!isJson && !isXml && !hasContentType)
                {
                    _encodedForm = UrlUtils.EncodeParams(_bodyText, _charset, false);
                }
            }
        }
    }

    private static string? GetStr(JObject obj, string name)
    {
        var t = obj[name];
        if (t == null || t.Type == JTokenType.Null) return null;
        return t.Type == JTokenType.String ? t.Value<string>() : t.ToString(Newtonsoft.Json.Formatting.None);
    }

    public int timeoutMs => _timeoutMs;

    public FetchRequest BuildRequest()
    {
        var req = new FetchRequest
        {
            method = method,
            charset = _charset,
            retry = _retry,
            timeoutMs = _timeoutMs
        };
        foreach (var kv in headerMap) req.headers[kv.Key] = kv.Value;

        if (method == "GET")
        {
            req.headers.Remove("Content-Type");
            req.url = string.IsNullOrEmpty(_encodedQuery) ? urlNoQuery : urlNoQuery + "?" + _encodedQuery;
            return req;
        }

        req.url = urlNoQuery;
        var encoding = EncodingUtils.ForCharset(_charset);
        string? payload;
        if (!string.IsNullOrEmpty(_encodedForm))
        {
            payload = _encodedForm;
            if (!req.headers.ContainsKey("Content-Type")) req.headers["Content-Type"] = "application/x-www-form-urlencoded";
        }
        else
        {
            payload = _bodyText;
            if (!string.IsNullOrEmpty(payload) && !req.headers.ContainsKey("Content-Type"))
            {
                var trimmed = payload.TrimStart();
                if (trimmed.StartsWith('{') || trimmed.StartsWith('[')) req.headers["Content-Type"] = "application/json; charset=utf-8";
                else if (trimmed.StartsWith('<')) req.headers["Content-Type"] = "application/xml; charset=utf-8";
            }
        }
        if (payload != null) req.body = encoding.GetBytes(payload);
        return req;
    }

    public async Task<FetchedResponse> FetchAsync(CancellationToken ct = default)
    {
        if (_runtime == null) throw new InvalidOperationException("缺少 RuleRuntime，无法发起网络请求");
        if (type != null)
        {
            // 返回二进制内容的十六进制（与 Legado 对齐，用于图片/文件类规则）
            var r = await _runtime.Http.FetchAsync(BuildRequest(), ct).ConfigureAwait(false);
            var hex = Convert.ToHexString(r.bytes).ToLowerInvariant();
            r.body = hex;
            return r;
        }
        return await _runtime.Http.FetchAsync(BuildRequest(), ct).ConfigureAwait(false);
    }

    public FetchedResponse FetchSync(CancellationToken ct = default)
    {
        return FetchAsync(ct).GetAwaiter().GetResult();
    }

    public bool isPost() => method == "POST";
    public RuleRuntime? runtime => _runtime;
    public BookSource? source => _source;
}
