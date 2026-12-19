using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LegadoPC.Core.Rule;

/// <summary>
/// 轻量 JSONPath 求值器：支持 $.a.b、$['a']、$[0]、[-1]、[*]、[a,b]、[start:end:step]、
/// ..递归、[?(@.x == 'y')] 过滤表达式、通配与正则匹配。输出语义对齐 Legado（多结果返回数组）。
/// </summary>
public static class JsonPathEngine
{
    public static JToken? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var s = json.Trim();
        if (!(s.StartsWith('{') || s.StartsWith('[') || s.StartsWith('"'))) return null;
        try
        {
            using var reader = new JsonTextReader(new StringReader(s))
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Decimal,
                SupportMultipleContent = false
            };
            var token = JToken.ReadFrom(reader);
            return token;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsJsonString(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.TrimStart();
        return (t.StartsWith('{') && t.TrimEnd().EndsWith('}')) || (t.StartsWith('[') && t.TrimEnd().EndsWith(']'));
    }

    /// <summary>读取路径，返回 null（无结果）、单个 JToken 或 JArray（多个结果）。</summary>
    public static JToken? Read(JToken? root, string path)
    {
        if (root == null) return null;
        path = path.Trim();
        if (path.Length == 0) return root;
        var steps = ParseSteps(path);
        if (steps == null) return null;
        var current = new List<JToken> { root };
        foreach (var step in steps)
        {
            var next = new List<JToken>();
            foreach (var node in current) step.Apply(node, next);
            current = next;
            if (current.Count == 0) return null;
        }
        if (current.Count == 1) return current[0];
        return new JArray(current);
    }

    public static List<JToken> ReadAll(JToken? root, string path)
    {
        var r = Read(root, path);
        if (r == null) return new List<JToken>();
        if (r is JArray arr) return arr.ToList();
        return new List<JToken> { r };
    }

    public static string ToText(JToken? token)
    {
        if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return "";
        if (token is JValue v)
        {
            return v.Type switch
            {
                JTokenType.String => v.Value?.ToString() ?? "",
                JTokenType.Boolean => (bool)v.Value! ? "true" : "false",
                JTokenType.Date => v.Value?.ToString() ?? "",
                _ => Convert.ToString(v.Value, CultureInfo.InvariantCulture) ?? ""
            };
        }
        return token.ToString(Formatting.None);
    }

    // ------------------------------------------------------------------ 解析

    private abstract class Step
    {
        public abstract void Apply(JToken node, List<JToken> output);
    }

    private sealed class PropertyStep(string name) : Step
    {
        public override void Apply(JToken node, List<JToken> output)
        {
            if (node is JObject obj)
            {
                if (obj.TryGetValue(name, StringComparison.Ordinal, out var val)) output.Add(val);
            }
            else if (node is JArray arr)
            {
                foreach (var item in arr)
                    if (item is JObject o && o.TryGetValue(name, StringComparison.Ordinal, out var val)) output.Add(val);
            }
        }
    }

    private sealed class WildcardStep : Step
    {
        public override void Apply(JToken node, List<JToken> output)
        {
            switch (node)
            {
                case JObject obj:
                    output.AddRange(obj.Properties().Select(p => p.Value));
                    break;
                case JArray arr:
                    output.AddRange(arr);
                    break;
            }
        }
    }

    private sealed class IndexStep(int index) : Step
    {
        public override void Apply(JToken node, List<JToken> output)
        {
            if (node is JArray arr)
            {
                var idx = index < 0 ? arr.Count + index : index;
                if (idx >= 0 && idx < arr.Count) output.Add(arr[idx]);
            }
            else if (index == 0)
            {
                output.Add(node);
            }
        }
    }

    private sealed class SliceStep(int? start, int? end, int step) : Step
    {
        public override void Apply(JToken node, List<JToken> output)
        {
            if (node is not JArray arr) return;
            var len = arr.Count;
            var st = step == 0 ? 1 : step;
            if (st > 0)
            {
                var s = start ?? 0; if (s < 0) s += len;
                var e = end ?? len; if (e < 0) e += len;
                s = Math.Clamp(s, 0, len); e = Math.Clamp(e, 0, len);
                for (var i = s; i < e; i += st) output.Add(arr[i]);
            }
            else
            {
                var s = start ?? len - 1; if (s < 0) s += len;
                var e = end ?? -1;
                if (end != null && e < 0) e += len;
                s = Math.Min(s, len - 1);
                for (var i = s; i > e && i >= 0; i += st) output.Add(arr[i]);
            }
        }
    }

    private sealed class UnionStep(List<Step> steps) : Step
    {
        public override void Apply(JToken node, List<JToken> output)
        {
            foreach (var s in steps) s.Apply(node, output);
        }
    }

    private sealed class RecursiveStep(string name) : Step
    {
        public override void Apply(JToken node, List<JToken> output)
        {
            void Walk(JToken n)
            {
                if (name == "*")
                {
                    output.Add(n);
                }
                else if (n is JObject o)
                {
                    if (o.TryGetValue(name, StringComparison.Ordinal, out var val)) output.Add(val);
                }
                if (n is JObject obj)
                {
                    foreach (var p in obj.Properties()) Walk(p.Value);
                }
                else if (n is JArray arr)
                {
                    foreach (var item in arr) Walk(item);
                }
            }
            Walk(node);
        }
    }

    private sealed class RecursiveWildcardStep : Step
    {
        public override void Apply(JToken node, List<JToken> output)
        {
            void Walk(JToken n)
            {
                switch (n)
                {
                    case JObject obj:
                        foreach (var p in obj.Properties()) { output.Add(p.Value); Walk(p.Value); }
                        break;
                    case JArray arr:
                        foreach (var item in arr) { output.Add(item); Walk(item); }
                        break;
                }
            }
            Walk(node);
        }
    }

    private sealed class FilterStep(Func<JToken, JToken?, bool> predicate) : Step
    {
        public override void Apply(JToken node, List<JToken> output)
        {
            switch (node)
            {
                case JArray arr:
                    foreach (var item in arr)
                        if (predicate(item, item)) output.Add(item);
                    break;
                case JObject obj:
                    foreach (var p in obj.Properties())
                        if (predicate(p.Value, p.Value)) output.Add(p.Value);
                    break;
            }
        }
    }

    private static List<Step>? ParseSteps(string path)
    {
        var steps = new List<Step>();
        var i = 0;
        if (path[i] == '$') i++;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                if (i + 1 < path.Length && path[i + 1] == '.')
                {
                    i += 2;
                    if (i >= path.Length) return null;
                    if (path[i] == '*') { steps.Add(new RecursiveWildcardStep()); i++; continue; }
                    if (path[i] == '[')
                    {
                        // $..['name'] / $..[*]
                        var inner = ReadBracketed(path, ref i);
                        if (inner == null) return null;
                        inner = inner.Trim();
                        if (inner == "*") { steps.Add(new RecursiveWildcardStep()); continue; }
                        if (!TryUnquote(inner, out var n2)) return null;
                        steps.Add(new RecursiveStep(n2));
                        continue;
                    }
                    var startName = i;
                    while (i < path.Length && path[i] != '.' && path[i] != '[') i++;
                    steps.Add(new RecursiveStep(path[startName..i]));
                    continue;
                }
                i++;
                if (i >= path.Length) return null;
                if (path[i] == '*') { steps.Add(new WildcardStep()); i++; continue; }
                var start = i;
                while (i < path.Length && path[i] != '.' && path[i] != '[') i++;
                var name = path[start..i];
                if (name.Length == 0) return null;
                steps.Add(new PropertyStep(name));
            }
            else if (path[i] == '[')
            {
                var inner = ReadBracketed(path, ref i);
                if (inner == null) return null;
                inner = inner.Trim();
                if (inner.Length == 0) return null;
                if (inner == "*") { steps.Add(new WildcardStep()); continue; }
                if (inner.StartsWith('?'))
                {
                    var expr = inner[1..].Trim();
                    if (expr.StartsWith('(') && expr.EndsWith(')')) expr = expr[1..^1];
                    var pred = FilterParser.Parse(expr);
                    if (pred == null) return null;
                    steps.Add(new FilterStep((node, root) => pred(node, root)));
                    continue;
                }
                if (inner.Contains(':'))
                {
                    var parts = inner.Split(':');
                    if (parts.Length > 3) return null;
                    int? s = null, e = null; var step = 1;
                    if (!string.IsNullOrWhiteSpace(parts[0])) { if (!int.TryParse(parts[0].Trim(), out var sv)) return null; s = sv; }
                    if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1])) { if (!int.TryParse(parts[1].Trim(), out var ev)) return null; e = ev; }
                    if (parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2])) { if (!int.TryParse(parts[2].Trim(), out var st)) return null; step = st; }
                    steps.Add(new SliceStep(s, e, step));
                    continue;
                }
                var items = SplitTopLevel(inner, ',');
                var unionSteps = new List<Step>();
                foreach (var raw in items)
                {
                    var it = raw.Trim();
                    if (it.Length == 0) return null;
                    if (int.TryParse(it, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
                        unionSteps.Add(new IndexStep(idx));
                    else if (TryUnquote(it, out var key))
                        unionSteps.Add(new PropertyStep(key));
                    else if (it == "*")
                        unionSteps.Add(new WildcardStep());
                    else
                        return null;
                }
                steps.Add(unionSteps.Count == 1 ? unionSteps[0] : new UnionStep(unionSteps));
            }
            else
            {
                // 容错：无 $ 前缀或直接属性名
                var start = i;
                while (i < path.Length && path[i] != '.' && path[i] != '[') i++;
                steps.Add(new PropertyStep(path[start..i]));
            }
        }
        return steps;
    }

    private static string? ReadBracketed(string path, ref int i)
    {
        // path[i] == '['
        var depth = 0;
        var start = i + 1;
        var inSingle = false;
        var inDouble = false;
        for (var j = i; j < path.Length; j++)
        {
            var c = path[j];
            if (inSingle) { if (c == '\\') { j++; continue; } if (c == '\'') inSingle = false; continue; }
            if (inDouble) { if (c == '\\') { j++; continue; } if (c == '"') inDouble = false; continue; }
            if (c == '\'') { inSingle = true; continue; }
            if (c == '"') { inDouble = true; continue; }
            if (c == '[') depth++;
            else if (c == ']')
            {
                depth--;
                if (depth == 0)
                {
                    var inner = path[start..j];
                    i = j + 1;
                    return inner;
                }
            }
        }
        return null;
    }

    private static List<string> SplitTopLevel(string s, char sep)
    {
        var list = new List<string>();
        var depth = 0;
        var inSingle = false;
        var inDouble = false;
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (inSingle) { if (c == '\\') { i++; continue; } if (c == '\'') inSingle = false; continue; }
            if (inDouble) { if (c == '\\') { i++; continue; } if (c == '"') inDouble = false; continue; }
            if (c == '\'') { inSingle = true; continue; }
            if (c == '"') { inDouble = true; continue; }
            if (c == '(' || c == '[') depth++;
            else if (c == ')' || c == ']') depth--;
            else if (c == sep && depth == 0)
            {
                list.Add(s[start..i]);
                start = i + 1;
            }
        }
        list.Add(s[start..]);
        return list;
    }

    private static bool TryUnquote(string s, out string value)
    {
        value = "";
        if (s.Length >= 2 && ((s[0] == '\'' && s[^1] == '\'') || (s[0] == '"' && s[^1] == '"')))
        {
            value = UnescapeString(s[1..^1], s[0]);
            return true;
        }
        return false;
    }

    private static string UnescapeString(string s, char quote)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                var n = s[++i];
                sb.Append(n switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => n });
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ 过滤器表达式

    private static class FilterParser
    {
        public static Func<JToken, JToken, bool>? Parse(string expr)
        {
            var p = new Parser(expr);
            var node = p.ParseOr();
            if (node == null || !p.AtEnd) return null;
            return node;
        }

        private sealed class Parser(string expr)
        {
            private int _pos;
            public bool AtEnd => _pos >= expr.Length;

            private void SkipWs() { while (_pos < expr.Length && char.IsWhiteSpace(expr[_pos])) _pos++; }

            private bool Match(string s)
            {
                SkipWs();
                if (_pos + s.Length <= expr.Length && string.CompareOrdinal(expr, _pos, s, 0, s.Length) == 0)
                {
                    _pos += s.Length;
                    return true;
                }
                return false;
            }

            public Func<JToken, JToken, bool>? ParseOr()
            {
                var left = ParseAnd();
                if (left == null) return null;
                while (Match("||"))
                {
                    var right = ParseAnd();
                    if (right == null) return null;
                    var l = left; var r = right;
                    left = (n, root) => l(n, root) || r(n, root);
                }
                return left;
            }

            private Func<JToken, JToken, bool>? ParseAnd()
            {
                var left = ParseNot();
                if (left == null) return null;
                while (Match("&&"))
                {
                    var right = ParseNot();
                    if (right == null) return null;
                    var l = left; var r = right;
                    left = (n, root) => l(n, root) && r(n, root);
                }
                return left;
            }

            private Func<JToken, JToken, bool>? ParseNot()
            {
                SkipWs();
                if (Match("!") && !Match("="))
                {
                    var inner = ParseNot();
                    if (inner == null) return null;
                    return (n, root) => !inner(n, root);
                }
                return ParsePrimary();
            }

            private Func<JToken, JToken, bool>? ParsePrimary()
            {
                SkipWs();
                if (_pos < expr.Length && expr[_pos] == '(')
                {
                    // 可能是分组布尔表达式，也可能是比较左侧的操作数（由 ParseComparison 处理）
                    var save = _pos;
                    _pos++;
                    var inner = ParseOr();
                    SkipWs();
                    if (inner != null && _pos < expr.Length && expr[_pos] == ')')
                    {
                        _pos++;
                        // 若后面紧跟比较运算符，说明括号里是比较左操作数（几乎不会出现），否则返回布尔
                        var after = _pos;
                        SkipWs();
                        if (_pos < expr.Length && "=!<>".Contains(expr[_pos]))
                        {
                            _pos = save;
                        }
                        else
                        {
                            _pos = after;
                            return inner;
                        }
                    }
                    else
                    {
                        _pos = save;
                    }
                }
                return ParseComparison();
            }

            private Func<JToken, JToken, bool>? ParseComparison()
            {
                var left = ParseOperand();
                if (left == null) return null;
                SkipWs();
                string? op = null;
                foreach (var candidate in new[] { "==", "!=", ">=", "<=", "=~", ">", "<" })
                {
                    if (_pos + candidate.Length <= expr.Length && string.CompareOrdinal(expr, _pos, candidate, 0, candidate.Length) == 0)
                    {
                        op = candidate;
                        _pos += candidate.Length;
                        break;
                    }
                }
                if (op == null)
                {
                    // 单独操作数：真值/存在性判断
                    return (n, root) =>
                    {
                        var v = left(n, root);
                        if (v == null || v.Type == JTokenType.Null || v.Type == JTokenType.Undefined) return false;
                        if (v is JValue jv && jv.Value is bool b) return b;
                        if (v is JValue s && s.Value is string str) return str.Length > 0;
                        return true;
                    };
                }
                var right = ParseOperand();
                if (right == null) return null;
                var lf = left; var rf = right;
                return (n, root) =>
                {
                    var lv = lf(n, root);
                    var rv = rf(n, root);
                    return Compare(lv, rv, op);
                };
            }

            private Func<JToken, JToken, JToken?>? ParseOperand()
            {
                SkipWs();
                if (_pos >= expr.Length) return null;
                var c = expr[_pos];
                if (c == '@' || c == '$')
                {
                    _pos++;
                    var start = _pos;
                    var depth = 0;
                    var inSingle = false; var inDouble = false;
                    while (_pos < expr.Length)
                    {
                        var ch = expr[_pos];
                        if (inSingle) { if (ch == '\\') { _pos += 2; continue; } if (ch == '\'') inSingle = false; _pos++; continue; }
                        if (inDouble) { if (ch == '\\') { _pos += 2; continue; } if (ch == '"') inDouble = false; _pos++; continue; }
                        if (ch == '\'') { inSingle = true; _pos++; continue; }
                        if (ch == '"') { inDouble = true; _pos++; continue; }
                        if (ch == '[' || ch == '(') depth++;
                        else if (ch == ']' || ch == ')') depth--;
                        else if (depth == 0 && (char.IsWhiteSpace(ch) || ch == '=' || ch == '!' || ch == '<' || ch == '>' || ch == '&' || ch == '|'))
                            break;
                        _pos++;
                    }
                    var path = expr[start.._pos].Trim();
                    if (path.Length == 0) return null;
                    var isRoot = c == '$';
                    return (n, root) => isRoot ? root.SelectToken(path) ?? NullIfMissing(n, root, path) : n.SelectToken(path);
                }
                if (c == '\'' || c == '"')
                {
                    var quote = c;
                    _pos++;
                    var sb = new StringBuilder();
                    while (_pos < expr.Length && expr[_pos] != quote)
                    {
                        if (expr[_pos] == '\\' && _pos + 1 < expr.Length)
                        {
                            _pos++;
                            sb.Append(expr[_pos] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => expr[_pos] });
                            _pos++;
                        }
                        else sb.Append(expr[_pos++]);
                    }
                    _pos++; // closing quote
                    var val = new JValue(sb.ToString());
                    return (_, _) => val;
                }
                if (c == '/' || (c == 'r' && _pos + 1 < expr.Length && expr[_pos + 1] == '/'))
                {
                    // 正则字面量 /pattern/i
                    var isR = c == 'r' && _pos + 1 < expr.Length && expr[_pos + 1] == '/';
                    if (c == '/' || isR) { _pos += isR ? 1 : 0; }
                    _pos++; // skip '/'
                    var sb = new StringBuilder();
                    while (_pos < expr.Length && expr[_pos] != '/')
                    {
                        if (expr[_pos] == '\\' && _pos + 1 < expr.Length && expr[_pos + 1] == '/') { sb.Append('/'); _pos += 2; continue; }
                        sb.Append(expr[_pos++]);
                    }
                    _pos++; // closing '/'
                    var flags = "";
                    while (_pos < expr.Length && char.IsLetter(expr[_pos])) flags += expr[_pos++];
                    Regex? re = null;
                    try
                    {
                        var opts = RegexOptions.None;
                        if (flags.Contains('i')) opts |= RegexOptions.IgnoreCase;
                        re = new Regex(sb.ToString(), opts);
                    }
                    catch { }
                    return (_, _) => new JValue(re != null ? "re:" + sb + ":" + flags : sb.ToString());
                }
                if (c == '[')
                {
                    // 数组字面量：解析为 JArray（简化：支持字符串/数字）
                    var end = expr.IndexOf(']', _pos);
                    if (end < 0) return null;
                    var inner = expr[(_pos + 1)..end];
                    _pos = end + 1;
                    var arr = new JArray();
                    foreach (var part in SplitTopLevel(inner, ','))
                    {
                        var p = part.Trim();
                        if (TryUnquote(p, out var str)) arr.Add(str);
                        else if (decimal.TryParse(p, NumberStyles.Any, CultureInfo.InvariantCulture, out var d)) arr.Add(d);
                    }
                    return (_, _) => arr;
                }
                // 字面量
                var litStart = _pos;
                while (_pos < expr.Length && !char.IsWhiteSpace(expr[_pos]) && !"=!<>&|)".Contains(expr[_pos])) _pos++;
                var lit = expr[litStart.._pos];
                if (lit.Length == 0) return null;
                JToken litToken;
                if (lit == "null") litToken = JValue.CreateNull();
                else if (lit == "true") litToken = new JValue(true);
                else if (lit == "false") litToken = new JValue(false);
                else if (decimal.TryParse(lit, NumberStyles.Any, CultureInfo.InvariantCulture, out var num)) litToken = new JValue(num);
                else litToken = new JValue(lit);
                return (_, _) => litToken;
            }

            private static JToken? NullIfMissing(JToken n, JToken root, string path) => null;
        }

        private static JToken? SafeSelect(JToken node, string path)
        {
            try { return node.SelectToken(path); }
            catch { return null; }
        }

        private static bool Compare(JToken? left, JToken? right, string op)
        {
            if (op == "=~")
            {
                var lv = JsonPathEngine.ToText(left);
                var rv = JsonPathEngine.ToText(right);
                string pattern = rv;
                var opts = RegexOptions.None;
                if (rv.StartsWith("re:"))
                {
                    var parts = rv.Split(':');
                    if (parts.Length >= 2) pattern = parts[1];
                }
                try { return Regex.IsMatch(lv, pattern, opts); } catch { return false; }
            }
            var leftMissing = left == null || left.Type == JTokenType.Null || left.Type == JTokenType.Undefined;
            var rightMissing = right == null || right.Type == JTokenType.Null || right.Type == JTokenType.Undefined;
            if (op == "==" || op == "!=")
            {
                bool eq;
                if (leftMissing || rightMissing) eq = leftMissing && rightMissing;
                else eq = TokensEqual(left!, right!);
                return op == "==" ? eq : !eq;
            }
            if (leftMissing || rightMissing) return false;
            if (TryNumber(left!, out var ln) && TryNumber(right!, out var rn))
            {
                return op switch { ">" => ln > rn, "<" => ln < rn, ">=" => ln >= rn, "<=" => ln <= rn, _ => false };
            }
            var ls = JsonPathEngine.ToText(left);
            var rs = JsonPathEngine.ToText(right);
            var cmp = string.CompareOrdinal(ls, rs);
            return op switch { ">" => cmp > 0, "<" => cmp < 0, ">=" => cmp >= 0, "<=" => cmp <= 0, _ => false };
        }

        private static bool TokensEqual(JToken a, JToken b)
        {
            if (a is JValue av && b is JValue bv)
            {
                if (av.Value == null && bv.Value == null) return true;
                if (av.Value == null || bv.Value == null) return false;
                if (TryNumber(a, out var an) && TryNumber(b, out var bn)) return an == bn;
                return string.Equals(av.Value?.ToString(), bv.Value?.ToString(), StringComparison.Ordinal);
            }
            return JToken.DeepEquals(a, b);
        }

        private static bool TryNumber(JToken t, out decimal value)
        {
            value = 0;
            if (t is JValue v && v.Value != null)
            {
                if (v.Value is decimal d) { value = d; return true; }
                if (v.Value is long l) { value = l; return true; }
                if (v.Value is int i) { value = i; return true; }
                if (v.Value is double db) { value = (decimal)db; return true; }
                if (v.Type == JTokenType.String && decimal.TryParse(v.Value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)) { value = parsed; return true; }
            }
            return false;
        }
    }
}
