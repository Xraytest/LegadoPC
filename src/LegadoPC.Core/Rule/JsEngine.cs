using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using LegadoPC.Core.Http;
using LegadoPC.Core.Models;
using LegadoPC.Core.Utils;
using Newtonsoft.Json.Linq;

namespace LegadoPC.Core.Rule;

/// <summary>构造规则 JS 环境所需的上下文。</summary>
public sealed class JsRunContext
{
    public RuleRuntime? runtime;
    public BookSource? source;
    public Book? book;
    public BookChapter? chapter;
    public string? baseUrl;
    public object? result;
    public object? content;
    public int? page;
    public string? key;
    public string? title;
    public string? nextChapterUrl;
    public string? speakText;
    public double? speakSpeed;
    public string? redirectUrl;
    public Func<string, string>? getVar;
    public Action<string, string>? putVar;
    public Func<string, string>? ajax;
    public Dictionary<string, object?>? extra;

    public JsRunContext Clone() => (JsRunContext)MemberwiseClone();
}

/// <summary>供规则 JS 调用的 java 对象（方法名与 Legado JsExtensions 对齐）。</summary>
public sealed class JsJavaHelper
{
    private readonly JsRunContext _ctx;

    internal JsJavaHelper(JsRunContext ctx)
    {
        _ctx = ctx;
    }

    public string ajax(object? url)
    {
        var urlStr = url switch
        {
            null => "",
            string s => s,
            System.Collections.IEnumerable list => list.Cast<object?>().FirstOrDefault()?.ToString() ?? "",
            _ => url.ToString() ?? ""
        };
        urlStr = urlStr.Trim();
        if (urlStr.Length == 0) return "";
        try
        {
            if (_ctx.ajax != null)
            {
                return _ctx.ajax(urlStr);
            }
            var baseUrl = _ctx.baseUrl ?? _ctx.source?.bookSourceUrl ?? "";
            var absolute = UrlUtils.GetAbsoluteURL(baseUrl, urlStr);
            var au = new AnalyzeUrl(absolute, source: _ctx.source, book: _ctx.book, runtime: _ctx.runtime, redirectUrl: _ctx.redirectUrl);
            au.Analyze();
            var res = au.FetchSync();
            return res.error != null ? res.error : res.body;
        }
        catch (Exception ex)
        {
            _ctx.runtime?.Log("ajax error: " + ex.Message);
            return ex.Message;
        }
    }

    public string ajaxAll(object? urls)
    {
        // 返回 JSON 数组字符串以便 JS 解析
        var list = new List<string>();
        if (urls is System.Collections.IEnumerable en && urls is not string)
        {
            foreach (var u in en) list.Add(ajax(u));
        }
        return Newtonsoft.Json.JsonConvert.SerializeObject(list);
    }

    public string get(string key) => _ctx.getVar?.Invoke(key) ?? "";
    public string put(string key, object? value)
    {
        var str = ToStr(value);
        _ctx.putVar?.Invoke(key, str);
        return str;
    }

    public string base64Encode(object? s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(ToStr(s)));
    public string base64Decode(object? s)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(ToStr(s))); }
        catch { return ""; }
    }
    public string base64EncodeBytes(object? s) => base64Encode(s);
    public string md5Encode(object? s) => BookTextUtils.Md5Hex(ToStr(s));
    public string md5Encode16(object? s) => BookTextUtils.Md5Hex(ToStr(s)).Substring(8, 16);
    public string md5Encode16Lower(object? s) => md5Encode16(s);
    public string timeFormat(object? time, string? format = "yyyy/MM/dd HH:mm:ss")
    {
        long ts;
        if (time is double d) ts = (long)d;
        else long.TryParse(ToStr(time), out ts);
        return BookTextUtils.TimeFormat(ts, format ?? "yyyy/MM/dd HH:mm:ss");
    }
    public string htmlFormat(string? s) => HtmlFormatter.Format(s);
    public string encodeURI(object? s) => Uri.EscapeDataString(ToStr(s));
    public string encodeURIComponent(object? s) => Uri.EscapeDataString(ToStr(s));
    public string decodeURI(object? s) { try { return Uri.UnescapeDataString(ToStr(s)); } catch { return ToStr(s); } }
    public string log(object? msg) { _ctx.runtime?.Log(ToStr(msg)); return ""; }
    public string logType(object? msg) { _ctx.runtime?.Log(ToStr(msg)); return ""; }
    public string toast(object? msg) { _ctx.runtime?.Log(ToStr(msg)); return ""; }
    public string getString(object? s) => ToStr(s);

    internal static string ToStr(object? v)
    {
        if (v == null) return "";
        if (v is string s) return s;
        if (v is bool b) return b ? "true" : "false";
        if (v is double d)
        {
            if (Math.Abs(d - Math.Truncate(d)) < 1e-9 && Math.Abs(d) < 1e15) return ((long)d).ToString(CultureInfo.InvariantCulture);
            return d.ToString("R", CultureInfo.InvariantCulture);
        }
        if (v is decimal dec) return dec.ToString(CultureInfo.InvariantCulture);
        if (v is JToken jt) return JsonPathEngine.ToText(jt);
        if (v is System.Collections.IEnumerable en && v is not string)
        {
            var parts = new List<string>();
            foreach (var item in en) parts.Add(ToStr(item));
            return string.Join("\n", parts);
        }
        return v.ToString() ?? "";
    }
}

/// <summary>Jint 驱动的 JS 规则求值器（纯 .NET JS 解释器，不使用浏览器/WebView）。</summary>
public static class JsRunner
{
    public static object? Evaluate(string code, JsRunContext ctx)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        try
        {
            var engine = new Engine(options =>
            {
                options.TimeoutInterval(TimeSpan.FromSeconds(8));
                options.MaxStatements(2_000_000);
                options.LimitMemory(128_000_000);
                options.Strict(false);
                options.Interop.AllowGetType = false;
                options.Interop.AllowSystemReflection = false;
            });

            BindCommon(engine, ctx);
            if (ctx.source != null && !string.IsNullOrWhiteSpace(ctx.source.jsLib))
            {
                try { engine.Execute(ctx.source.jsLib); }
                catch (Exception ex) { ctx.runtime?.Log("jsLib: " + ex.Message); }
            }
            var value = engine.Evaluate(code);
            return ToClr(engine, value);
        }
        catch (Exception ex)
        {
            ctx.runtime?.Log("JS 执行出错: " + ex.Message);
            return null;
        }
    }

    private static void BindCommon(Engine engine, JsRunContext ctx)
    {
        engine.SetValue("source", ctx.source);
        engine.SetValue("book", ctx.book);
        engine.SetValue("chapter", ctx.chapter);
        BindValue(engine, "result", ctx.result);
        BindValue(engine, "src", ctx.content ?? ctx.result);
        engine.SetValue("baseUrl", ctx.baseUrl ?? "");
        engine.SetValue("redirectUrl", ctx.redirectUrl ?? ctx.baseUrl ?? "");
        engine.SetValue("title", ctx.title ?? ctx.chapter?.title ?? ctx.book?.name ?? "");
        engine.SetValue("bookName", ctx.book?.name ?? "");
        engine.SetValue("nextChapterUrl", ctx.nextChapterUrl ?? "");
        if (ctx.key != null) engine.SetValue("key", ctx.key);
        if (ctx.page != null) engine.SetValue("page", (double)ctx.page.Value);
        if (ctx.speakText != null) engine.SetValue("speakText", ctx.speakText);
        if (ctx.speakSpeed != null) engine.SetValue("speakSpeed", (double)ctx.speakSpeed.Value);
        if (ctx.extra != null)
        {
            foreach (var kv in ctx.extra) engine.SetValue(kv.Key, kv.Value);
        }
        if (ctx.runtime != null)
        {
            engine.SetValue("cache", new JsCacheHelper(ctx.runtime.Cache));
            engine.SetValue("cookie", ctx.runtime.Http.Cookies);
        }
        // java helper 始终可用（base64/md5 等工具不依赖 runtime；ajax 需要 runtime）
        engine.SetValue("java", new JsJavaHelperAdapter(ctx));
    }

    private static void BindValue(Engine engine, string name, object? value)
    {
        if (value is JToken jt)
        {
            BindJToken(engine, name, jt);
            return;
        }
        if (value == null) { engine.SetValue(name, JsValue.Null); return; }
        if (value is string or bool or double or int or long or decimal or float) { engine.SetValue(name, value); return; }
        if (value is System.Collections.IEnumerable en)
        {
            var list = new List<object?>();
            foreach (var item in en) list.Add(item is JToken t ? (t is JValue v ? v.Value : t.ToString(Newtonsoft.Json.Formatting.None)) : item?.ToString());
            engine.SetValue(name, list);
            return;
        }
        var text = value.ToString() ?? "";
        engine.SetValue(name, text);
    }

    private static void BindJToken(Engine engine, string name, JToken token)
    {
        if (token is JValue jv)
        {
            switch (jv.Type)
            {
                case JTokenType.Null:
                case JTokenType.Undefined:
                    engine.SetValue(name, JsValue.Null);
                    break;
                case JTokenType.Boolean:
                    engine.SetValue(name, (bool)jv.Value!);
                    break;
                case JTokenType.Integer:
                case JTokenType.Float:
                    engine.SetValue(name, Convert.ToDouble(jv.Value, CultureInfo.InvariantCulture));
                    break;
                default:
                    engine.SetValue(name, jv.Value?.ToString() ?? "");
                    break;
            }
            return;
        }
        var json = token.ToString(Newtonsoft.Json.Formatting.None);
        var quoted = Newtonsoft.Json.JsonConvert.SerializeObject(json);
        // 用 JSON.parse 生成纯 JS 对象/数组，避免 CLR 互操作差异
        engine.Execute("var " + name + " = JSON.parse(" + quoted + ");");
    }

    private static object? ToClr(Engine engine, JsValue v)
    {
        if (v.IsNull() || v.IsUndefined()) return null;
        if (v.IsString()) return v.AsString();
        if (v.IsNumber())
        {
            var d = v.AsNumber();
            return d;
        }
        if (v.IsBoolean()) return v.AsBoolean();
        if (v.IsArray() || v.IsObject())
        {
            try
            {
                var stringify = engine.GetValue("JSON").Get("stringify");
                if (!stringify.IsNull() && !stringify.IsUndefined())
                {
                    var jsonVal = engine.Invoke(stringify, v);
                    if (jsonVal.IsString())
                    {
                        var text = jsonVal.AsString();
                        try { return JToken.Parse(text); } catch { return text; }
                    }
                }
            }
            catch { }
            return v.ToObject();
        }
        return v.ToObject();
    }
}

/// <summary>轻量 java 适配器（供 AnalyzeRule 之外的调用，如 AnalyzeUrl 的 JS）。</summary>
internal sealed class JsJavaHelperAdapter
{
    private readonly JsRunContext _ctx;
    private readonly JsJavaHelper _helper;

    public JsJavaHelperAdapter(JsRunContext ctx)
    {
        _ctx = ctx;
        _helper = new JsJavaHelper(ctx);
    }

    public string ajax(object? url) => _helper.ajax(url);
    public string ajaxAll(object? urls) => _helper.ajaxAll(urls);
    public string get(string key) => _ctx.getVar?.Invoke(key) ?? "";
    public string put(string key, object? value)
    {
        var s = JsJavaHelper.ToStr(value);
        _ctx.putVar?.Invoke(key, s);
        return s;
    }
    public string base64Encode(object? s) => _helper.base64Encode(s);
    public string base64Decode(object? s) => _helper.base64Decode(s);
    public string base64EncodeBytes(object? s) => _helper.base64EncodeBytes(s);
    public string md5Encode(object? s) => _helper.md5Encode(s);
    public string md5Encode16(object? s) => _helper.md5Encode16(s);
    public string md5Encode16Lower(object? s) => _helper.md5Encode16Lower(s);
    public string timeFormat(object? time, string? format = "yyyy/MM/dd HH:mm:ss") => _helper.timeFormat(time, format);
    public string htmlFormat(string? s) => _helper.htmlFormat(s);
    public string encodeURI(object? s) => _helper.encodeURI(s);
    public string encodeURIComponent(object? s) => _helper.encodeURIComponent(s);
    public string decodeURI(object? s) => _helper.decodeURI(s);
    public string log(object? msg) => _helper.log(msg);
    public string logType(object? msg) => _helper.logType(msg);
    public string toast(object? msg) => _helper.toast(msg);
    public string getString(object? s) => _helper.getString(s);
}

internal sealed class JsCacheHelper
{
    private readonly JsCache _cache;
    public JsCacheHelper(JsCache cache) => _cache = cache;
    public string? get(string? key) => _cache.get(key);
    public string put(string? key, object? value, double timeout = 0) => _cache.put(key, value, timeout);
    public void delete(string? key) => _cache.delete(key);
}
