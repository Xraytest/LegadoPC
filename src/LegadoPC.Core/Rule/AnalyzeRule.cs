using System.Text.RegularExpressions;
using HtmlAgilityPack;
using LegadoPC.Core.Http;
using LegadoPC.Core.Models;
using LegadoPC.Core.Utils;
using Newtonsoft.Json.Linq;

namespace LegadoPC.Core.Rule;

/// <summary>
/// 核心规则引擎（对齐 Legado AnalyzeRule）：支持 HTML/CSS/XPath、JSONPath、正则、JS 模板、
/// 变量 @put/@get、$n 捕获、## 替换以及 &amp;&amp; / || / %% 组合。
/// </summary>
public sealed class AnalyzeRule
{
    private readonly RuleRuntime? _runtime;
    private readonly BookSource? _source;
    private Book? _book;
    private BookChapter? _chapter;
    private object? _content;
    private string? _baseUrl;
    private string? _redirectUrl;
    private string? _nextChapterUrl;
    private bool _isJson;
    private JToken? _json;
    private bool _preUpdateJs;
    private readonly bool _isRegex;
    private int _evalJsCallCount;
    private readonly Dictionary<string, string> _localVars = new();

    private HtmlAnalyzer? _cachedHtml;
    private object? _cachedHtmlOwner;

    public AnalyzeRule(RuleRuntime? runtime = null, BookSource? source = null, Book? book = null, BookChapter? chapter = null, bool preUpdateJs = false)
    {
        _runtime = runtime;
        _source = source;
        _book = book;
        _chapter = chapter;
        _preUpdateJs = preUpdateJs;
        _isRegex = false;
    }

    public BookSource? Source => _source;
    public Book? Book => _book;
    public BookChapter? Chapter => _chapter;
    public object? Content => _content;
    public string? BaseUrl => _baseUrl;
    public string? RedirectUrl => _redirectUrl;

    public void SetBook(Book? book) => _book = book;
    public void SetSource(BookSource? source) { /* source is readonly per instance; kept for API symmetry */ }

    public AnalyzeRule SetContent(object? content, string? baseUrl = null)
    {
        _content = content ?? "";
        _cachedHtml = null;
        _cachedHtmlOwner = null;
        _json = null;
        _isJson = false;
        if (_content is JToken jt)
        {
            _json = jt;
            _isJson = true;
        }
        else if (_content is string s)
        {
            if (JsonPathEngine.IsJsonString(s))
            {
                var parsed = JsonPathEngine.Parse(s);
                if (parsed != null)
                {
                    _json = parsed;
                    _isJson = true;
                }
            }
        }
        if (baseUrl != null) _baseUrl = baseUrl;
        _evalJsCallCount = 0;
        return this;
    }

    public AnalyzeRule SetBaseUrl(string? baseUrl)
    {
        if (baseUrl != null) _baseUrl = baseUrl;
        _cachedHtml = null;
        return this;
    }

    public void SetRedirectUrl(string? url)
    {
        if (!string.IsNullOrEmpty(url) && !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            _redirectUrl = url;
            _cachedHtml = null;
        }
    }

    public void SetChapter(BookChapter? chapter) => _chapter = chapter;
    public void SetNextChapterUrl(string? nextChapterUrl) => _nextChapterUrl = nextChapterUrl;

    private string EffectiveBase => _redirectUrl ?? _baseUrl ?? _source?.bookSourceUrl ?? "";
    private string ResolveUrl(string url) => UrlUtils.GetAbsoluteURL(EffectiveBase, url);

    // ------------------------------------------------------------------ 规则切分

    private static readonly Regex JsPattern = new(@"<js>([\w\W]*?)</js>|@js:([\w\W]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PutPattern = new(@"@put:(\{[^}]+?\})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EvalPattern = new(@"@get:\{[^}]+?\}|\{\{[\w\W]*?\}\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RegexParamPattern = new(@"\$\d{1,2}", RegexOptions.Compiled);

    public enum Mode { XPath, Json, Default, Js, Regex }

    public List<SourceRule> SplitSourceRule(string? ruleStr, bool allInOne = false)
    {
        var ruleList = new List<SourceRule>();
        if (string.IsNullOrEmpty(ruleStr)) return ruleList;
        var mMode = Mode.Default;
        var start = 0;
        if (allInOne && ruleStr.StartsWith(':'))
        {
            mMode = Mode.Regex;
            start = 1;
        }
        else if (_isRegex)
        {
            mMode = Mode.Regex;
        }
        foreach (Match m in JsPattern.Matches(ruleStr))
        {
            if (m.Index > start)
            {
                var tmp = ruleStr[start..m.Index].Trim();
                if (tmp.Length > 0) ruleList.Add(new SourceRule(tmp, mMode, this, _isJson));
            }
            var js = m.Groups[2].Success && m.Groups[2].Value.Length > 0 ? m.Groups[2].Value : (m.Groups[1].Success ? m.Groups[1].Value : m.Value);
            ruleList.Add(new SourceRule(js, Mode.Js, this, _isJson));
            start = m.Index + m.Length;
        }
        if (ruleStr.Length > start)
        {
            var tmp = ruleStr[start..].Trim();
            if (tmp.Length > 0) ruleList.Add(new SourceRule(tmp, mMode, this, _isJson));
        }
        return ruleList;
    }

    public sealed class SourceRule
    {
        public Mode mode;
        public string rule = "";
        public string replaceRegex = "";
        public string replacement = "";
        public bool replaceFirst;
        public Dictionary<string, string> putMap = new();
        private readonly List<string> _ruleParam = new();
        private readonly List<int> _ruleType = new();
        private const int GetRuleType = -2;
        private const int JsRuleType = -1;
        private const int DefaultRuleType = 0;

        public int ParamSize => _ruleParam.Count;

        private readonly AnalyzeRule _owner;
        private readonly bool _isJsOrRegexModeInitial;

        internal SourceRule(string ruleStr, Mode mode, AnalyzeRule owner, bool isJson)
        {
            _owner = owner;
            this.mode = mode;
            switch (mode)
            {
                case Mode.Js:
                case Mode.Regex:
                    rule = ruleStr;
                    break;
                default:
                    if (ruleStr.StartsWith("@CSS:", StringComparison.OrdinalIgnoreCase))
                    {
                        this.mode = Mode.Default;
                        rule = ruleStr;
                    }
                    else if (ruleStr.StartsWith("@@"))
                    {
                        this.mode = Mode.Default;
                        rule = ruleStr[2..];
                    }
                    else if (ruleStr.StartsWith("@XPath:", StringComparison.OrdinalIgnoreCase))
                    {
                        this.mode = Mode.XPath;
                        rule = ruleStr[7..];
                    }
                    else if (ruleStr.StartsWith("@Json:", StringComparison.OrdinalIgnoreCase))
                    {
                        this.mode = Mode.Json;
                        rule = ruleStr[6..];
                    }
                    else if (isJson || ruleStr.StartsWith("$.") || ruleStr.StartsWith("$["))
                    {
                        this.mode = Mode.Json;
                        rule = ruleStr;
                    }
                    else if (ruleStr.StartsWith('/'))
                    {
                        this.mode = Mode.XPath;
                        rule = ruleStr;
                    }
                    else
                    {
                        rule = ruleStr;
                    }
                    break;
            }
            _isJsOrRegexModeInitial = this.mode is Mode.Js or Mode.Regex;

            // 分离 @put
            rule = SplitPutRule(rule, putMap);

            // @get / {{ }} 拆分
            var start = 0;
            var matches = EvalPattern.Matches(rule);
            if (matches.Count > 0)
            {
                var firstTmp = rule[..matches[0].Index];
                if (this.mode != Mode.Js && this.mode != Mode.Regex &&
                    (matches[0].Index == 0 || !firstTmp.Contains("##")))
                {
                    this.mode = Mode.Regex;
                }
                foreach (Match m in matches)
                {
                    if (m.Index > start)
                    {
                        SplitRegex(rule[start..m.Index]);
                    }
                    var token = m.Value;
                    if (token.StartsWith("@get:", StringComparison.OrdinalIgnoreCase))
                    {
                        _ruleType.Add(GetRuleType);
                        _ruleParam.Add(token[6..^1]);
                    }
                    else if (token.StartsWith("{{"))
                    {
                        _ruleType.Add(JsRuleType);
                        _ruleParam.Add(token[2..^2]);
                    }
                    else
                    {
                        SplitRegex(token);
                    }
                    start = m.Index + m.Length;
                }
            }
            if (rule.Length > start)
            {
                SplitRegex(rule[start..]);
            }
        }

        private static string SplitPutRule(string ruleStr, Dictionary<string, string> putMap)
        {
            var ms = PutPattern.Matches(ruleStr);
            if (ms.Count == 0) return ruleStr;
            var result = ruleStr;
            foreach (Match m in ms)
            {
                result = result.Replace(m.Value, "");
                var jsonStr = m.Groups[1].Value;
                try
                {
                    var obj = JObject.Parse(jsonStr);
                    foreach (var p in obj.Properties())
                    {
                        putMap[p.Name] = p.Value.Type == JTokenType.String ? p.Value.Value<string>() ?? "" : p.Value.ToString(Newtonsoft.Json.Formatting.None);
                    }
                }
                catch
                {
                    // 非规范 JSON 忽略
                }
            }
            return result;
        }

        private void SplitRegex(string ruleStr)
        {
            var parts = ruleStr.Split("##");
            var first = parts[0];
            var start = 0;
            foreach (Match m in RegexParamPattern.Matches(first))
            {
                if (m.Index > start)
                {
                    _ruleType.Add(DefaultRuleType);
                    _ruleParam.Add(first[start..m.Index]);
                }
                if (mode != Mode.Js && mode != Mode.Regex) mode = Mode.Regex;
                var num = int.Parse(m.Value[1..]);
                _ruleType.Add(num);
                _ruleParam.Add(m.Value);
                start = m.Index + m.Length;
            }
            if (ruleStr.Length > start)
            {
                _ruleType.Add(DefaultRuleType);
                var tail = ruleStr[start..];
                if (tail.Length > 0) _ruleParam.Add(tail);
            }
        }

        public void MakeUpRule(object? result)
        {
            if (_ruleParam.Count > 0)
            {
                var info = new System.Text.StringBuilder();
                var list = result as IList<string>;
                for (var i = _ruleParam.Count - 1; i >= 0; i--)
                {
                    var regType = _ruleType[i];
                    if (regType > DefaultRuleType)
                    {
                        string? picked = null;
                        if (list != null)
                        {
                            if (list.Count > regType) picked = list[regType];
                        }
                        else
                        {
                            picked = _ruleParam[i];
                        }
                        if (picked != null) info.Insert(0, picked);
                    }
                    else if (regType == JsRuleType)
                    {
                        var param = _ruleParam[i];
                        if (IsRule(param))
                        {
                            var sub = _owner.SplitSourceRule(param);
                            info.Insert(0, _owner.GetStringInternal(sub, null, false, true));
                        }
                        else
                        {
                            var jsEval = _owner.EvalJS(param, result);
                            var s = FormatJsValue(jsEval);
                            if (s != null) info.Insert(0, s);
                        }
                    }
                    else if (regType == GetRuleType)
                    {
                        info.Insert(0, _owner.Get(_ruleParam[i]));
                    }
                    else
                    {
                        info.Insert(0, _ruleParam[i]);
                    }
                }
                rule = info.ToString();
            }
            var arr = rule.Split("##");
            rule = arr[0].Trim();
            if (arr.Length > 1) replaceRegex = arr[1];
            if (arr.Length > 2) replacement = arr[2];
            if (arr.Length > 3) replaceFirst = true;
        }

        private static string? FormatJsValue(object? jsEval)
        {
            switch (jsEval)
            {
                case null: return null;
                case string s: return s;
                case double d when d % 1.0 == 0: return d.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                case JToken jt: return jt is JValue jv ? JsonPathEngine.ToText(jv) : jt.ToString(Newtonsoft.Json.Formatting.None);
                default: return JsJavaHelper.ToStr(jsEval);
            }
        }

        private static bool IsRule(string ruleStr) =>
            ruleStr.StartsWith('@') || ruleStr.StartsWith("$.") || ruleStr.StartsWith("$[") || ruleStr.StartsWith("//");
    }

    private SourceRule CreateRule(string ruleStr, Mode mode)
    {
        return new SourceRule(ruleStr, mode, this, _isJson);
    }

    // ------------------------------------------------------------------ 对外取值 API

    public string GetString(string? ruleStr, object? mContent = null, bool isUrl = false, bool unescape = true)
    {
        if (string.IsNullOrEmpty(ruleStr)) return "";
        var rules = SplitSourceRule(ruleStr);
        return GetStringInternal(rules, mContent, isUrl, unescape);
    }

    public string GetString(string? ruleStr, bool unescape)
    {
        if (string.IsNullOrEmpty(ruleStr)) return "";
        var rules = SplitSourceRule(ruleStr);
        return GetStringInternal(rules, null, false, unescape);
    }

    internal string GetStringInternal(List<SourceRule> rules, object? mContent, bool isUrl, bool unescape)
    {
        object? result = null;
        var content = mContent ?? _content;
        if (content != null && rules.Count > 0)
        {
            result = content;
            if (content is JObject jo && rules[0].mode is Mode.Default or Mode.Regex)
            {
                var sr = rules[0];
                PutRule(sr.putMap);
                sr.MakeUpRule(result);
                string? val;
                if (sr.ParamSize > 1 || sr.rule.Contains("{{") || sr.rule.Contains("@get:"))
                {
                    val = sr.rule;
                }
                else
                {
                    val = jo.TryGetValue(sr.rule, out var t) ? JsonPathEngine.ToText(t) : null;
                }
                if (sr.replaceRegex.Length > 0 && val != null) val = ReplaceRegexValue(val, sr);
                result = val;
            }
            else
            {
                foreach (var sr in rules)
                {
                    PutRule(sr.putMap);
                    sr.MakeUpRule(result);
                    if (result == null) continue;
                    var rule = sr.rule;
                    if (rule.Length > 0 || sr.replaceRegex.Length == 0)
                    {
                        switch (sr.mode)
                        {
                            case Mode.Js:
                                result = EvalJS(rule, result);
                                break;
                            case Mode.Json:
                                result = JsonGetString(result, rule);
                                break;
                            case Mode.XPath:
                                result = GetHtml(result).GetXPathString(rule);
                                break;
                            case Mode.Default:
                                result = isUrl
                                    ? GetHtml(result).GetStringList(rule).FirstOrDefault() ?? ""
                                    : HtmlGetString(result, rule);
                                break;
                            default:
                                result = rule;
                                break;
                        }
                    }
                    if (result != null && sr.replaceRegex.Length > 0)
                    {
                        result = ReplaceRegexValue(ToResultString(result), sr);
                    }
                }
            }
        }
        if (result == null) result = "";
        var resultStr = result as string ?? ToResultString(result);
        var str = unescape && resultStr.Contains('&') ? HtmlUtils.UnescapeHtml(resultStr) : resultStr;
        if (isUrl)
        {
            return string.IsNullOrWhiteSpace(str) ? (_baseUrl ?? "") : ResolveUrl(str);
        }
        return str;
    }

    private string HtmlGetString(object content, string rule)
    {
        var list = GetHtml(content).GetStringList(rule);
        if (list.Count == 0) return "";
        if (list.Count == 1) return list[0];
        return string.Join("\n", list);
    }

    public List<string>? GetStringList(string? ruleStr, object? mContent = null, bool isUrl = false)
    {
        if (string.IsNullOrEmpty(ruleStr)) return null;
        var rules = SplitSourceRule(ruleStr);
        return GetStringListInternal(rules, mContent, isUrl);
    }

    internal List<string>? GetStringListInternal(List<SourceRule> rules, object? mContent, bool isUrl)
    {
        object? result = null;
        var content = mContent ?? _content;
        if (content != null && rules.Count > 0)
        {
            result = content;
            if (content is JObject jo && rules[0].mode is Mode.Default or Mode.Regex && mContent != null)
            {
                var sr = rules[0];
                PutRule(sr.putMap);
                sr.MakeUpRule(result);
                var val = sr.ParamSize > 1 || sr.rule.Contains("{{") || sr.rule.Contains("@get:")
                    ? sr.rule
                    : (jo.TryGetValue(sr.rule, out var t) ? JsonPathEngine.ToText(t) : null);
                if (val != null && sr.replaceRegex.Length > 0) val = ReplaceRegexValue(val, sr);
                result = val;
            }
            else
            {
                foreach (var sr in rules)
                {
                    PutRule(sr.putMap);
                    sr.MakeUpRule(result);
                    if (result == null) continue;
                    var rule = sr.rule;
                    if (rule.Length > 0)
                    {
                        switch (sr.mode)
                        {
                            case Mode.Js:
                                result = EvalJS(rule, result);
                                break;
                            case Mode.Json:
                                result = JsonGetStringList(result, rule);
                                break;
                            case Mode.XPath:
                                result = GetHtml(result).GetXPathStringList(rule).Cast<object>().ToList();
                                break;
                            case Mode.Default:
                                result = GetHtml(result).GetStringList(rule).Cast<object>().ToList();
                                break;
                            default:
                                result = rule;
                                break;
                        }
                    }
                    if (result != null && sr.replaceRegex.Length > 0)
                    {
                        if (result is IEnumerable<object> en)
                        {
                            result = en.Select(o => ReplaceRegexValue(ToResultString(o), sr)).ToList();
                        }
                        else
                        {
                            result = ReplaceRegexValue(ToResultString(result), sr);
                        }
                    }
                }
            }
        }
        if (result == null) return null;
        if (result is string s)
        {
            result = s.Split('\n').ToList();
        }
        List<string> list;
        if (result is JArray ja)
        {
            list = ja.Select(JsonPathEngine.ToText).ToList();
        }
        else if (result is JValue jv)
        {
            list = new List<string> { JsonPathEngine.ToText(jv) };
        }
        else if (result is IEnumerable<object?> eo)
        {
            list = eo.Select(o => o == null ? "" : (o is string str ? str : o is JToken tk ? JsonPathEngine.ToText(tk) : o.ToString() ?? "")).ToList();
        }
        else if (result is System.Collections.IEnumerable en2 && result is not string)
        {
            list = en2.Cast<object?>().Select(o => o?.ToString() ?? "").ToList();
        }
        else
        {
            list = new List<string> { ToResultString(result) };
        }
        if (isUrl)
        {
            var urlList = new List<string>();
            foreach (var item in list)
            {
                var abs = ResolveUrl(item);
                if (!string.IsNullOrEmpty(abs) && !urlList.Contains(abs)) urlList.Add(abs);
            }
            return urlList;
        }
        return list;
    }

    public List<object> GetElements(string ruleStr)
    {
        var result = new List<object>();
        if (string.IsNullOrEmpty(ruleStr)) return result;
        var rules = SplitSourceRule(ruleStr, true);
        object? current = _content;
        foreach (var sr in rules)
        {
            PutRule(sr.putMap);
            sr.MakeUpRule(current);
            if (current == null) continue;
            var rule = sr.rule;
            switch (sr.mode)
            {
                case Mode.Regex:
                    current = AnalyzeByRegex.GetElements(ToResultString(current), rule.Split("&&"));
                    break;
                case Mode.Js:
                    current = EvalJS(rule, current);
                    break;
                case Mode.Json:
                    current = JsonGetElements(current, rule);
                    break;
                case Mode.XPath:
                    current = GetHtml(current).GetXPathElements(rule).Cast<object>().ToList();
                    break;
                default:
                    current = GetHtml(current).GetElements(rule).Cast<object>().ToList();
                    break;
            }
            if (current != null && sr.replaceRegex.Length > 0 && current is not IEnumerable<object>)
            {
                current = ReplaceRegexValue(ToResultString(current), sr);
            }
        }
        if (current == null) return result;
        switch (current)
        {
            case JArray ja:
                result.AddRange(ja.Cast<object>());
                break;
            case JObject jo:
                result.Add(jo);
                break;
            case List<object> lo:
                result.AddRange(lo);
                break;
            case string s:
                result.AddRange(s.Split('\n').Cast<object>());
                break;
            case System.Collections.IEnumerable en:
                foreach (var o in en) if (o != null) result.Add(o);
                break;
            default:
                result.Add(current);
                break;
        }
        return result;
    }

    public object? GetElement(string ruleStr)
    {
        if (string.IsNullOrEmpty(ruleStr)) return null;
        var list = GetElements(ruleStr);
        return list.Count > 0 ? list[0] : null;
    }

    private void PutRule(Dictionary<string, string> putMap)
    {
        foreach (var kv in putMap)
        {
            Put(kv.Key, GetString(kv.Value));
        }
    }

    // ------------------------------------------------------------------ JSON

    private static JToken? ToJsonToken(object? content)
    {
        switch (content)
        {
            case JToken jt: return jt;
            case string s:
                if (content is string && JsonPathEngine.IsJsonString(s)) return JsonPathEngine.Parse(s);
                return null;
            default:
                var text = content?.ToString();
                if (text != null && JsonPathEngine.IsJsonString(text)) return JsonPathEngine.Parse(text);
                return null;
        }
    }

    private string? JsonGetString(object content, string rule)
    {
        var token = ToJsonToken(content);
        if (token == null) return null;
        var split = RuleAnalyzer.SplitRule(rule, "&&", "||");
        if (split.Rules.Count == 1)
        {
            var r = split.Rules[0];
            var hasInner = false;
            var replaced = RuleAnalyzer.InnerRuleBraces(r, "{", inner =>
            {
                hasInner = true;
                return GetString(inner);
            });
            if (hasInner && replaced != r)
            {
                return replaced;
            }
            return JsonReadString(token, r);
        }
        var texts = new List<string>();
        foreach (var rl in split.Rules)
        {
            var temp = JsonGetString(content, rl);
            if (!string.IsNullOrEmpty(temp))
            {
                texts.Add(temp);
                if (split.ElementsType == "||") break;
            }
        }
        return string.Join("\n", texts);
    }

    private static string? JsonReadString(JToken token, string path)
    {
        try
        {
            var read = JsonPathEngine.Read(token, path);
            if (read == null) return null;
            if (read is JArray arr)
            {
                return string.Join("\n", arr.Select(JsonPathEngine.ToText));
            }
            return JsonPathEngine.ToText(read);
        }
        catch
        {
            return null;
        }
    }

    private List<string>? JsonGetStringList(object content, string rule)
    {
        var token = ToJsonToken(content);
        if (token == null) return null;
        var result = new List<string>();
        if (string.IsNullOrEmpty(rule)) return result;
        var split = RuleAnalyzer.SplitRule(rule, "&&", "||", "%%");
        if (split.Rules.Count == 1)
        {
            var r = split.Rules[0];
            var hasInner = false;
            var replaced = RuleAnalyzer.InnerRuleBraces(r, "{", inner =>
            {
                hasInner = true;
                return GetString(inner);
            });
            if (hasInner && replaced != r)
            {
                result.Add(replaced);
                return result;
            }
            try
            {
                var read = JsonPathEngine.Read(token, r);
                if (read == null) return result;
                if (read is JArray arr)
                {
                    foreach (var item in arr) result.Add(JsonPathEngine.ToText(item));
                }
                else
                {
                    result.Add(JsonPathEngine.ToText(read));
                }
            }
            catch { }
            return result;
        }
        var results = new List<List<string>>();
        foreach (var rl in split.Rules)
        {
            var temp = JsonGetStringList(content, rl);
            if (temp is { Count: > 0 })
            {
                results.Add(temp);
                if (split.ElementsType == "||") break;
            }
        }
        if (results.Count > 0)
        {
            if (split.ElementsType == "%%")
            {
                var count = results[0].Count;
                for (var i = 0; i < count; i++)
                    foreach (var temp in results)
                        if (i < temp.Count) result.Add(temp[i]);
            }
            else
            {
                foreach (var temp in results) result.AddRange(temp);
            }
        }
        return result;
    }

    private object? JsonGetElements(object content, string rule)
    {
        var token = ToJsonToken(content);
        if (token == null) return null;
        var split = RuleAnalyzer.SplitRule(rule, "&&", "||", "%%");
        if (split.Rules.Count == 1)
        {
            try
            {
                return JsonPathEngine.Read(token, split.Rules[0]);
            }
            catch
            {
                return null;
            }
        }
        var results = new List<List<object>>();
        foreach (var rl in split.Rules)
        {
            var temp = JsonGetElements(content, rl);
            var list = new List<object>();
            if (temp is JArray ja) list.AddRange(ja.Cast<object>());
            else if (temp != null) list.Add(temp);
            if (list.Count > 0)
            {
                results.Add(list);
                if (split.ElementsType == "||") break;
            }
        }
        var all = new List<object>();
        if (results.Count > 0)
        {
            if (split.ElementsType == "%%")
            {
                var count = results[0].Count;
                for (var i = 0; i < count; i++)
                    foreach (var temp in results)
                        if (i < temp.Count) all.Add(temp[i]);
            }
            else
            {
                foreach (var temp in results) all.AddRange(temp);
            }
        }
        return all;
    }

    // ------------------------------------------------------------------ JS

    public object? EvalJS(string jsStr, object? result = null)
    {
        var ctx = new JsRunContext
        {
            runtime = _runtime,
            source = _source,
            book = _book,
            chapter = _chapter,
            baseUrl = _baseUrl,
            result = result,
            content = _content,
            title = _chapter?.title ?? _book?.name,
            nextChapterUrl = _nextChapterUrl,
            redirectUrl = EffectiveBase,
            getVar = Get,
            putVar = (k, v) => Put(k, v),
            ajax = null
        };
        // ajax 在 Evaluate 内通过 ctx.ajax 为空时走默认 AnalyzeUrl 逻辑
        _evalJsCallCount++;
        return JsRunner.Evaluate(jsStr, ctx);
    }

    // ------------------------------------------------------------------ 变量

    public string Put(string key, string value)
    {
        if (_chapter != null) _chapter.putVariable(key, value);
        else if (_book != null) _book.putVariable(key, value);
        else if (_source != null) _source.variables[key] = value;
        else _localVars[key] = value;
        return value;
    }

    public string Get(string key)
    {
        switch (key)
        {
            case "bookName":
                if (_book != null) return _book.name;
                break;
            case "title":
                if (_chapter != null) return _chapter.title;
                break;
        }
        var v = _chapter?.getVariable(key);
        if (!string.IsNullOrEmpty(v)) return v;
        v = _book?.getVariable(key);
        if (!string.IsNullOrEmpty(v)) return v;
        if (_source != null && _source.variables.TryGetValue(key, out var sv) && !string.IsNullOrEmpty(sv)) return sv;
        if (_localVars.TryGetValue(key, out var lv) && !string.IsNullOrEmpty(lv)) return lv;
        return "";
    }

    // ------------------------------------------------------------------ 替换

    private string ReplaceRegexValue(string result, SourceRule sr)
    {
        if (string.IsNullOrEmpty(sr.replaceRegex)) return result;
        var replacement = sr.replacement;
        Regex? regex = null;
        try { regex = new Regex(sr.replaceRegex); } catch { }
        if (sr.replaceFirst)
        {
            if (regex != null)
            {
                try
                {
                    var m = regex.Match(result);
                    if (!m.Success) return "";
                    var only = m.Value;
                    var first = regex.Match(only);
                    if (!first.Success) return only;
                    return only[..first.Index] + first.Result(replacement) + only[(first.Index + first.Length)..];
                }
                catch
                {
                    return replacement;
                }
            }
            return replacement;
        }
        if (regex != null)
        {
            try { return regex.Replace(result, replacement); }
            catch { return result.Replace(sr.replaceRegex, replacement); }
        }
        return result.Replace(sr.replaceRegex, replacement);
    }

    private static string ToResultString(object? result)
    {
        return result switch
        {
            null => "",
            string s => s,
            JToken jt => JsonPathEngine.ToText(jt),
            HtmlNode node => HtmlAnalyzer.ElementText(node),
            IList<string> ls => string.Join("\n", ls),
            IEnumerable<object?> en => string.Join("\n", en.Select(o => o is JToken t ? JsonPathEngine.ToText(t) : o?.ToString() ?? "")),
            _ => result.ToString() ?? ""
        };
    }

    // ------------------------------------------------------------------ HTML 分析器缓存

    private HtmlAnalyzer GetHtml(object content)
    {
        if (ReferenceEquals(content, _content) && _cachedHtml != null) return _cachedHtml;
        HtmlAnalyzer analyzer;
        if (content is HtmlNode node)
        {
            analyzer = new HtmlAnalyzer(node);
        }
        else if (content is HtmlDocument doc)
        {
            analyzer = new HtmlAnalyzer(doc);
        }
        else
        {
            var text = content is JToken jt ? jt.ToString(Newtonsoft.Json.Formatting.None) : content.ToString() ?? "";
            analyzer = new HtmlAnalyzer(text);
        }
        analyzer.SourceBaseUrl = EffectiveBase;
        if (ReferenceEquals(content, _content))
        {
            _cachedHtml = analyzer;
            _cachedHtmlOwner = content;
        }
        return analyzer;
    }
}

/// <summary>对齐 Legado AnalyzeByRegex：以 && 分隔的多级正则；末级取全匹配与各捕获组。</summary>
public static class AnalyzeByRegex
{
    public static List<string>? GetElement(string res, string[] regs, int index = 0)
    {
        if (regs.Length == 0 || index >= regs.Length) return null;
        Regex regex;
        try { regex = new Regex(regs[index]); } catch { return null; }
        var m = regex.Match(res);
        if (!m.Success) return null;
        if (index + 1 == regs.Length)
        {
            var info = new List<string>();
            for (var g = 0; g <= m.Groups.Count - 1; g++)
                info.Add(m.Groups[g].Value);
            return info;
        }
        else
        {
            var result = new System.Text.StringBuilder();
            do
            {
                result.Append(m.Value);
                m = m.NextMatch();
            } while (m.Success);
            return GetElement(result.ToString(), regs, index + 1);
        }
    }

    public static List<List<string>> GetElements(string res, string[] regs, int index = 0)
    {
        var books = new List<List<string>>();
        if (regs.Length == 0 || index >= regs.Length) return books;
        Regex regex;
        try { regex = new Regex(regs[index]); } catch { return books; }
        var m = regex.Match(res);
        if (!m.Success) return books;
        if (index + 1 == regs.Length)
        {
            do
            {
                var info = new List<string>();
                for (var g = 0; g <= m.Groups.Count - 1; g++)
                    info.Add(m.Groups[g].Value);
                books.Add(info);
                m = m.NextMatch();
            } while (m.Success);
            return books;
        }
        else
        {
            var result = new System.Text.StringBuilder();
            do
            {
                result.Append(m.Value);
                m = m.NextMatch();
            } while (m.Success);
            return GetElements(result.ToString(), regs, index + 1);
        }
    }
}
