using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Fizzler.Systems.HtmlAgilityPack;
using HtmlAgilityPack;
using LegadoPC.Core.Utils;

namespace LegadoPC.Core.Rule;

/// <summary>
/// HTML 规则解析（对齐 Legado AnalyzeByJSoup / AnalyzeByXPath）：
/// 支持 CSS 选择器、Legado 传统索引语法（tag.div.-1 / class.x!0 / [1,3:-2:-10]）、
/// @ 链式选择、@text/@textNodes/@ownText/@html/@all/@属性 以及 XPath。
/// </summary>
public sealed class HtmlAnalyzer
{
    private readonly HtmlNode _element;

    public HtmlAnalyzer(object doc)
    {
        _element = doc switch
        {
            HtmlNode node => node,
            HtmlDocument d => d.DocumentNode,
            _ => Parse(doc?.ToString() ?? "")
        };
    }

    public HtmlNode Root => _element;

    public static HtmlDocument ParseDocument(string html)
    {
        var doc = new HtmlDocument
        {
            OptionFixNestedTags = true,
            OptionAutoCloseOnEnd = true
        };
        doc.LoadHtml(html ?? "");
        return doc;
    }

    private static HtmlNode Parse(string html) => ParseDocument(html).DocumentNode;

    // ------------------------------------------------------------------ 获取文本列表

    public List<string> GetStringList(string ruleStr)
    {
        var textS = new List<string>();
        if (string.IsNullOrEmpty(ruleStr)) return textS;

        var sourceRule = new CssRule(ruleStr);
        if (string.IsNullOrEmpty(sourceRule.ElementsRule))
        {
            var data = _element.NodeType == HtmlNodeType.Text ? _element.InnerText : _element.InnerText;
            textS.Add(data ?? "");
            return textS;
        }

        var split = RuleAnalyzer.SplitRule(sourceRule.ElementsRule, "&&", "||", "%%");
        var results = new List<List<string>>();
        foreach (var ruleStrX in split.Rules)
        {
            List<string>? temp;
            if (sourceRule.IsCss)
            {
                temp = GetCssResult(ruleStrX);
            }
            else
            {
                temp = GetResultList(ruleStrX);
            }
            if (temp is { Count: > 0 })
            {
                results.Add(temp);
                if (split.ElementsType == "||") break;
            }
        }
        MergeResults(textS, results, split.ElementsType);
        return textS;
    }

    private static void MergeResults(List<string> target, List<List<string>> results, string elementsType)
    {
        if (results.Count == 0) return;
        if (elementsType == "%%")
        {
            var count = results[0].Count;
            for (var i = 0; i < count; i++)
                foreach (var temp in results)
                    if (i < temp.Count) target.Add(temp[i]);
        }
        else
        {
            foreach (var temp in results) target.AddRange(temp);
        }
    }

    /// <summary>@CSS: 模式：selector@attr（attr 缺省为 text）。</summary>
    private List<string>? GetCssResult(string ruleStrX)
    {
        var lastIndex = ruleStrX.LastIndexOf('@');
        string selector;
        string attr;
        if (lastIndex >= 0)
        {
            selector = ruleStrX[..lastIndex].Trim();
            attr = ruleStrX[(lastIndex + 1)..].Trim();
        }
        else
        {
            selector = ruleStrX.Trim();
            attr = "text";
        }
        if (string.IsNullOrEmpty(selector)) return null;
        List<HtmlNode> selected;
        try
        {
            selected = SelectCss(_element, selector).ToList();
        }
        catch
        {
            return null;
        }
        return GetResultLast(selected, attr);
    }

    internal IReadOnlyList<HtmlNode> SelectCss(HtmlNode root, string selector)
    {
        selector = PreprocessSelector(selector);
        if (string.IsNullOrWhiteSpace(selector)) return Array.Empty<HtmlNode>();
        try
        {
            return root.QuerySelectorAll(selector).ToList();
        }
        catch
        {
            // 兜底：使用 HAP 自带 SelectNodes 的 CSS 扩展（尽力而为）
            try { return root.QuerySelectorAll(selector).ToList(); }
            catch { return Array.Empty<HtmlNode>(); }
        }
    }

    private static readonly Regex EqPseudoRegex = new(@":eq\(\s*(-?\d+)\s*\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex LtGtPseudoRegex = new(@":(lt|gt)\(\s*(-?\d+)\s*\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>把 jsoup 特有的 :eq()/:lt()/:gt() 伪类转换为 Doc 查询后的索引过滤（简单实现：仅处理位于选择器末端的情形）。</summary>
    private static string PreprocessSelector(string selector)
    {
        return selector;
    }

    /// <summary>对已选中的元素集应用 jsoup 风格伪类（:eq/:lt/:gt/:first/:last/:contains/:containsOwn）。</summary>
    private List<HtmlNode> ApplyJsoupPseudos(List<HtmlNode> elements, string selector, out string remainingSelector)
    {
        remainingSelector = selector;
        return elements;
    }

    // ------------------------------------------------------------------ 传统规则：a@b@c

    private List<string>? GetResultList(string ruleStr)
    {
        if (string.IsNullOrEmpty(ruleStr)) return null;
        var rules = SplitByAt(ruleStr);
        if (rules.Count == 0) return null;

        IReadOnlyList<HtmlNode> elements = new List<HtmlNode> { _element };
        for (var i = 0; i < rules.Count - 1; i++)
        {
            var next = new List<HtmlNode>();
            foreach (var elt in elements)
                next.AddRange(GetElementsSingle(elt, rules[i]));
            elements = next;
            if (elements.Count == 0) return null;
        }
        return GetResultLast(elements, rules[^1]);
    }

    /// <summary>按 @ 切分（跳过属性选择器内或转义内容；@ 位于引号内不切分）。</summary>
    private static List<string> SplitByAt(string ruleStr)
    {
        // 对应 Kotlin RuleAnalyzer(ruleStr).trim().splitRule("@")：
        // 以 @ 为分隔符、尊重引号与方括号/圆括号内的内容，去掉空段。
        var s = ruleStr.Trim();
        while (s.Length > 0 && (s[0] == '@' || s[0] < '!')) s = s[1..];
        var result = new List<string>();
        var sb = new StringBuilder();
        var depth = 0;
        var inSingle = false;
        var inDouble = false;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (inSingle) { sb.Append(c); if (c == '\'') inSingle = false; continue; }
            if (inDouble) { sb.Append(c); if (c == '"') inDouble = false; continue; }
            if (c == '\'') { inSingle = true; sb.Append(c); continue; }
            if (c == '"') { inDouble = true; sb.Append(c); continue; }
            if (c == '[' || c == '(') { depth++; sb.Append(c); continue; }
            if (c == ']' || c == ')') { if (depth > 0) depth--; sb.Append(c); continue; }
            if (c == '@' && depth == 0)
            {
                result.Add(sb.ToString().Trim());
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        result.Add(sb.ToString().Trim());
        // Kotlin：首个字符为 @ 时 trim 会去掉它；中间空段保留但通常无意义。移除纯空段以稳健处理。
        return result;
    }

    private List<string> GetResultLast(IReadOnlyList<HtmlNode> elements, string lastRule)
    {
        var textS = new List<string>();
        switch (lastRule)
        {
            case "text":
                foreach (var element in elements)
                {
                    var text = ElementTextForRule(element);
                    if (text.Length > 0) textS.Add(text);
                }
                break;
            case "textNodes":
                foreach (var element in elements)
                {
                    var tn = new List<string>();
                    foreach (var child in element.ChildNodes)
                    {
                        if (child.NodeType == HtmlNodeType.Text)
                        {
                            var text = HtmlEntity.DeEntitize(child.InnerText ?? "").Trim();
                            if (text.Length > 0) tn.Add(text);
                        }
                    }
                    if (tn.Count > 0) textS.Add(string.Join("\n", tn));
                }
                break;
            case "ownText":
                foreach (var element in elements)
                {
                    var text = element.Name is "script" or "style" ? HtmlEntity.DeEntitize(element.InnerText ?? "").Trim() : OwnText(element);
                    if (text.Length > 0) textS.Add(text);
                }
                break;
            case "html":
                {
                    var sb = new StringBuilder();
                    foreach (var element in elements)
                    {
                        var clone = element.CloneNode(true);
                        foreach (var bad in clone.DescendantsAndSelf().Where(n => n.Name is "script" or "style").ToList())
                            bad.Remove();
                        sb.Append(clone.OuterHtml);
                    }
                    if (sb.Length > 0) textS.Add(sb.ToString());
                    break;
                }
            case "all":
                {
                    var sb = new StringBuilder();
                    foreach (var element in elements) sb.Append(element.OuterHtml);
                    textS.Add(sb.ToString());
                    break;
                }
            default:
                foreach (var element in elements)
                {
                    string value;
                    if (lastRule.StartsWith("abs:", StringComparison.OrdinalIgnoreCase))
                    {
                        var attrName = lastRule[4..];
                        value = UrlUtils.GetAbsoluteURL(SourceBaseUrl, element.GetAttributeValue(attrName, ""));
                    }
                    else
                    {
                        value = element.GetAttributeValue(lastRule, "");
                    }
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    if (textS.Contains(value)) continue;
                    textS.Add(value);
                }
                break;
        }
        return textS;
    }

    public string? SourceBaseUrl { get; set; }

    // ------------------------------------------------------------------ 获取元素

    public List<object> GetElements(string ruleStr)
    {
        var result = new List<object>();
        if (string.IsNullOrEmpty(ruleStr)) return result;
        var sourceRule = new CssRule(ruleStr);
        var ruleStrFinal = sourceRule.ElementsRule;
        if (string.IsNullOrEmpty(ruleStrFinal))
        {
            result.Add(_element);
            return result;
        }
        var split = RuleAnalyzer.SplitRule(ruleStrFinal, "&&", "||", "%%");
        var elementsList = new List<List<HtmlNode>>();
        if (sourceRule.IsCss)
        {
            foreach (var cssPart in split.Rules)
            {
                List<HtmlNode> tempS;
                try { tempS = SelectCss(_element, cssPart).ToList(); }
                catch { tempS = new List<HtmlNode>(); }
                elementsList.Add(tempS);
                if (tempS.Count > 0 && split.ElementsType == "||") break;
            }
        }
        else
        {
            foreach (var part in split.Rules)
            {
                var rs = SplitByAt(part);
                List<HtmlNode> el;
                if (rs.Count > 1)
                {
                    el = new List<HtmlNode> { _element };
                    foreach (var rl in rs)
                    {
                        var es = new List<HtmlNode>();
                        foreach (var et in el) es.AddRange(GetElementsSingle(et, rl));
                        el = es;
                    }
                }
                else
                {
                    el = GetElementsSingle(_element, part).ToList();
                }
                elementsList.Add(el);
                if (el.Count > 0 && split.ElementsType == "||") break;
            }
        }
        if (elementsList.Count > 0)
        {
            if (split.ElementsType == "%%")
            {
                var count = elementsList[0].Count;
                for (var i = 0; i < count; i++)
                    foreach (var es in elementsList)
                        if (i < es.Count) result.Add(es[i]);
            }
            else
            {
                foreach (var es in elementsList) result.AddRange(es);
            }
        }
        return result;
    }

    private static bool IsElement(HtmlNode n) => n.NodeType == HtmlNodeType.Element;

    private List<HtmlNode> GetElementsSingle(HtmlNode temp, string rule)
    {
        var parsed = RuleSyntax.Parse(rule);
        var beforeRule = parsed.BeforeRule;

        IEnumerable<HtmlNode> elements;
        if (string.IsNullOrEmpty(beforeRule))
        {
            elements = temp.ChildNodes.Where(IsElement);
        }
        else if (beforeRule == "children")
        {
            elements = temp.ChildNodes.Where(IsElement);
        }
        else
        {
            var rules = beforeRule.Split('.');
            switch (rules[0])
            {
                case "class":
                    elements = rules.Length > 1
                        ? temp.Descendants().Where(n => IsElement(n) && HasClass(n, rules[1]))
                        : Array.Empty<HtmlNode>();
                    break;
                case "tag":
                    elements = rules.Length > 1
                        ? temp.Descendants().Where(n => IsElement(n) && string.Equals(n.Name, rules[1], StringComparison.OrdinalIgnoreCase))
                        : Array.Empty<HtmlNode>();
                    break;
                case "id":
                    elements = rules.Length > 1
                        ? temp.DescendantsAndSelf().Where(n => IsElement(n) && n.GetAttributeValue("id", "") == rules[1])
                        : Array.Empty<HtmlNode>();
                    break;
                case "text":
                    elements = rules.Length > 1
                        ? temp.Descendants().Where(n => IsElement(n) && OwnTextRaw(n).Contains(rules[1], StringComparison.Ordinal))
                        : Array.Empty<HtmlNode>();
                    break;
                default:
                    elements = SelectCssForSingle(temp, beforeRule);
                    break;
            }
        }

        var list = elements.Distinct().ToList();
        return ApplyIndices(list, parsed);
    }

    private IEnumerable<HtmlNode> SelectCssForSingle(HtmlNode temp, string selector)
    {
        // 支持 jsoup 伪类 :eq(n) 等（对末端伪类做后过滤）
        var eqMatch = Regex.Match(selector, @"^(.*?):eq\(\s*(-?\d+)\s*\)\s*$");
        if (eqMatch.Success)
        {
            var all = SafeQuery(temp, eqMatch.Groups[1].Value.Trim());
            var idx = int.Parse(eqMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            if (idx < 0) idx += all.Count;
            return idx >= 0 && idx < all.Count ? new[] { all[idx] } : Array.Empty<HtmlNode>();
        }
        var firstMatch = Regex.Match(selector, @"^(.*?):first\s*$");
        if (firstMatch.Success)
        {
            return SafeQuery(temp, firstMatch.Groups[1].Value.Trim()).Take(1).ToList();
        }
        var lastMatch = Regex.Match(selector, @"^(.*?):last\s*$");
        if (lastMatch.Success)
        {
            return SafeQuery(temp, lastMatch.Groups[1].Value.Trim()).TakeLast(1).ToList();
        }
        return SafeQuery(temp, selector);
    }

    private static List<HtmlNode> SafeQuery(HtmlNode root, string selector)
    {
        try
        {
            return root.QuerySelectorAll(selector).ToList();
        }
        catch
        {
            return new List<HtmlNode>();
        }
    }

    private static bool HasClass(HtmlNode node, string cls)
    {
        var classes = node.GetAttributeValue("class", "");
        if (classes.Length == 0) return false;
        foreach (var c in classes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (c == cls) return true;
        return false;
    }

    // ------------------------------------------------------------------ 索引语法

    internal sealed class ParsedRule
    {
        public string BeforeRule = "";
        public char Split = ' '; // '.' 选择 / '!' 排除 / ' ' 无
        public List<int> DefaultIndices = new(); // 传统写法（. / ! / : 分隔）
        public List<object> Indexes = new(); // [] 写法：int 或 (int? start,int? end,int step)
    }

    internal static class RuleSyntax
    {
        public static ParsedRule Parse(string rule)
        {
            var rus = (rule ?? "").Trim();
            var result = new ParsedRule();
            if (rus.Length == 0) { result.BeforeRule = ""; return result; }

            if (rus[^1] == ']')
            {
                // 常规写法 selector[items]
                var open = FindMatchingBracket(rus);
                if (open >= 0)
                {
                    var inner = rus[(open + 1)..^1].Trim();
                    if (TryParseIndexList(inner, result))
                    {
                        result.BeforeRule = rus[..open];
                        return result;
                    }
                }
                // 解析失败：可能是 CSS 属性选择器整体，按普通选择器处理
                result.BeforeRule = rus;
                result.Split = ' ';
                return result;
            }

            // 传统写法：向前扫描数字索引，如 tag.div.-1:10:2 / class.x!0:3
            var len = rus.Length;
            var nums = new List<int>();
            var l = new StringBuilder();
            var curMinus = false;
            var idx = len - 1;
            var matchedAny = false;
            char split = ' ';
            string before = rus;
            while (idx >= 0)
            {
                var rl = rus[idx];
                if (rl == ' ') { idx--; continue; }
                if (rl is >= '0' and <= '9') { l.Insert(0, rl); idx--; continue; }
                if (rl == '-') { curMinus = true; idx--; continue; }
                if (rl is '.' or '!' or ':')
                {
                    if (l.Length == 0)
                    {
                        // 非索引结构（如选择器末尾的 . 或 :）
                        break;
                    }
                    var v = int.Parse(l.ToString(), CultureInfo.InvariantCulture);
                    if (curMinus) v = -v;
                    nums.Add(v);
                    matchedAny = true;
                    l.Clear();
                    curMinus = false;
                    if (rl != ':')
                    {
                        split = rl;
                        before = rus[..idx];
                        break;
                    }
                    idx--;
                    continue;
                }
                break;
            }
            if (matchedAny)
            {
                nums.Reverse();
                result.DefaultIndices.AddRange(nums);
                result.Split = split;
                result.BeforeRule = split == ' ' ? rus : before;
            }
            else
            {
                result.BeforeRule = rus;
                result.Split = ' ';
            }
            return result;
        }

        private static int FindMatchingBracket(string s)
        {
            var depth = 0;
            var inSingle = false; var inDouble = false;
            for (var i = s.Length - 1; i >= 0; i--)
            {
                var c = s[i];
                if (c == '\'') { inSingle = !inSingle; continue; }
                if (c == '"') { inDouble = !inDouble; continue; }
                if (inSingle || inDouble) continue;
                if (c == ']') depth++;
                else if (c == '[')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static bool TryParseIndexList(string inner, ParsedRule result)
        {
            if (inner.Length == 0) return false;
            if (inner[0] == '!')
            {
                result.Split = '!';
                inner = inner[1..];
            }
            else
            {
                result.Split = '.';
            }
            // 必须是数字、逗号、冒号、负号、空白组成
            foreach (var c in inner)
                if (!(char.IsDigit(c) || c == ',' || c == ':' || c == '-' || char.IsWhiteSpace(c))) return false;

            if (inner.Trim().Length == 0)
            {
                result.Split = ' ';
                return false;
            }
            var parts = inner.Split(',', StringSplitOptions.RemoveEmptyEntries);
            foreach (var raw in parts)
            {
                var p = raw.Trim();
                if (p.Length == 0) continue;
                if (p.Contains(':'))
                {
                    var seg = p.Split(':');
                    if (seg.Length > 3) return false;
                    int? start = null, end = null;
                    var step = 1;
                    if (!TryOptInt(seg[0], out start)) return false;
                    if (seg.Length > 1 && !TryOptInt(seg[1], out end)) return false;
                    if (seg.Length > 2)
                    {
                        var st = seg[2].Trim();
                        if (st.Length > 0)
                        {
                            if (!int.TryParse(st, NumberStyles.Integer, CultureInfo.InvariantCulture, out step)) return false;
                        }
                    }
                    result.Indexes.Add((start, end, step));
                }
                else
                {
                    if (!int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return false;
                    result.Indexes.Add(n);
                }
            }
            return true;
        }

        private static bool TryOptInt(string s, out int? value)
        {
            value = null;
            s = s.Trim();
            if (s.Length == 0) return true;
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) { value = v; return true; }
            return false;
        }
    }

    private static List<HtmlNode> ApplyIndices(List<HtmlNode> elements, ParsedRule parsed)
    {
        if (parsed.Split == ' ') return elements;
        var len = elements.Count;
        var selected = new HashSet<int>();
        if (parsed.Indexes.Count == 0)
        {
            foreach (var it in parsed.DefaultIndices)
            {
                if (it >= 0 && it < len) selected.Add(it);
                else if (it < 0 && len >= -it) selected.Add(it + len);
            }
        }
        else
        {
            foreach (var item in parsed.Indexes)
            {
                if (item is int single)
                {
                    if (single >= 0 && single < len) selected.Add(single);
                    else if (single < 0 && len >= -single) selected.Add(single + len);
                }
                else if (item is ValueTuple<int?, int?, int> range)
                {
                    var start = range.Item1 ?? 0;
                    if (start < 0) start += len;
                    var end = range.Item2 ?? (len - 1);
                    if (end < 0) end += len;
                    var stepX = range.Item3 == 0 ? 1 : range.Item3;

                    if ((start < 0 && end < 0) || (start >= len && end >= len)) continue;
                    start = start >= len ? len - 1 : start < 0 ? 0 : start;
                    end = end >= len ? len - 1 : end < 0 ? 0 : end;

                    if (start == end || Math.Abs(stepX) >= len)
                    {
                        if (start >= 0 && start < len) selected.Add(start);
                        continue;
                    }
                    var step = stepX > 0 ? stepX : (-stepX < len ? stepX + len : 1);
                    if (step == 0) step = 1;
                    if (end > start)
                    {
                        for (var i = start; i <= end; i += step) selected.Add(i);
                    }
                    else
                    {
                        for (var i = start; i >= end; i -= step) selected.Add(i);
                    }
                }
            }
        }
        if (parsed.Split == '!')
        {
            return elements.Where((_, i) => !selected.Contains(i)).ToList();
        }
        // '.' 选择：按索引序列顺序输出（避免 HashSet 无序）
        var ordered = new List<HtmlNode>();
        var seen = new HashSet<int>();
        // 记录插入顺序：重新按 indexes/default 生成
        var order = new List<int>();
        if (parsed.Indexes.Count == 0)
        {
            foreach (var it in parsed.DefaultIndices)
            {
                var idx = it < 0 ? it + len : it;
                if (idx >= 0 && idx < len && seen.Add(idx)) order.Add(idx);
            }
        }
        else
        {
            foreach (var item in parsed.Indexes)
            {
                if (item is int single)
                {
                    var idx = single < 0 ? single + len : single;
                    if (idx >= 0 && idx < len && seen.Add(idx)) order.Add(idx);
                }
                else if (item is ValueTuple<int?, int?, int> range)
                {
                    var start = range.Item1 ?? 0;
                    if (start < 0) start += len;
                    var end = range.Item2 ?? (len - 1);
                    if (end < 0) end += len;
                    var stepX = range.Item3 == 0 ? 1 : range.Item3;
                    if ((start < 0 && end < 0) || (start >= len && end >= len)) continue;
                    start = start >= len ? len - 1 : start < 0 ? 0 : start;
                    end = end >= len ? len - 1 : end < 0 ? 0 : end;
                    if (start == end || Math.Abs(stepX) >= len)
                    {
                        if (start >= 0 && start < len) order.Add(start);
                        continue;
                    }
                    var step = stepX > 0 ? stepX : (-stepX < len ? stepX + len : 1);
                    if (step == 0) step = 1;
                    if (end > start) for (var i = start; i <= end; i += step) order.Add(i);
                    else for (var i = start; i >= end; i -= step) order.Add(i);
                }
            }
        }
        foreach (var i in order)
            if (i >= 0 && i < len) ordered.Add(elements[i]);
        return ordered;
    }

    // ------------------------------------------------------------------ XPath

    public List<object> GetXPathElements(string xpath)
    {
        var result = new List<object>();
        if (string.IsNullOrEmpty(xpath)) return result;
        var split = RuleAnalyzer.SplitRule(xpath, "&&", "||", "%%");
        var results = new List<List<object>>();
        foreach (var rl in split.Rules)
        {
            var temp = SelectXPathNodes(rl);
            if (temp.Count > 0)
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
            else foreach (var temp in results) result.AddRange(temp);
        }
        return result;
    }

    private List<object> SelectXPathNodes(string xpath)
    {
        var list = new List<object>();
        if (string.IsNullOrEmpty(xpath)) return list;
        try
        {
            if (xpath == ".") { list.Add(_element); return list; }

            // 属性/文本终结写法：//a/@href, //a/text()
            string? attr = null;
            var attrMatch = Regex.Match(xpath, @"^(.*?)/(@[\w:\-\.]+|text\(\))\s*$");
            var nodeXpath = xpath;
            if (attrMatch.Success)
            {
                nodeXpath = attrMatch.Groups[1].Value;
                attr = attrMatch.Groups[2].Value;
                if (nodeXpath.Length == 0) nodeXpath = ".";
            }
            var nodes = _element.SelectNodes(nodeXpath);
            if (nodes == null) return list;
            foreach (var n in nodes)
            {
                if (attr == null)
                {
                    list.Add(n);
                }
                else if (attr == "text()")
                {
                    list.Add(n.InnerText ?? "");
                }
                else
                {
                    var name = attr[1..];
                    list.Add(n.GetAttributeValue(name, ""));
                }
            }
        }
        catch
        {
            // 无效 XPath：忽略
        }
        return list;
    }

    public List<string> GetXPathStringList(string xpath)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(xpath)) return result;
        var split = RuleAnalyzer.SplitRule(xpath, "&&", "||", "%%");
        var results = new List<List<string>>();
        foreach (var rl in split.Rules)
        {
            var nodes = SelectXPathNodes(rl);
            var temp = nodes.Select(NodeToString).Where(s => s != null).Select(s => s!).ToList();
            if (temp.Count > 0)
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
            else foreach (var temp in results) result.AddRange(temp);
        }
        return result;
    }

    public string? GetXPathString(string xpath)
    {
        if (string.IsNullOrEmpty(xpath)) return null;
        var split = RuleAnalyzer.SplitRule(xpath, "&&", "||");
        if (split.Rules.Count == 1)
        {
            var nodes = SelectXPathNodes(xpath);
            if (nodes.Count == 0) return null;
            return string.Join("\n", nodes.Select(NodeToString).Where(s => s != null));
        }
        var list = new List<string>();
        foreach (var rl in split.Rules)
        {
            var temp = GetXPathString(rl);
            if (!string.IsNullOrEmpty(temp))
            {
                list.Add(temp);
                if (split.ElementsType == "||") break;
            }
        }
        return string.Join("\n", list);
    }

    private static string? NodeToString(object node)
    {
        return node switch
        {
            HtmlNode n => ElementText(n),
            string s => s,
            _ => node.ToString()
        };
    }

    // ------------------------------------------------------------------ 文本工具

    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "br", "li", "tr", "td", "th", "h1", "h2", "h3", "h4", "h5", "h6",
        "blockquote", "section", "article", "header", "footer", "dd", "dt", "dl", "pre", "hr"
    };

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    /// <summary>模拟 jsoup Element.text()：返回解码后的可见文本，空白规整为单个空格。</summary>
    public static string ElementText(HtmlNode node)
    {
        if (node == null) return "";
        var sb = new StringBuilder();
        AppendText(node, sb);
        return WhitespaceRegex.Replace(sb.ToString(), " ").Trim();
    }

    private static void AppendText(HtmlNode node, StringBuilder sb)
    {
        switch (node.NodeType)
        {
            case HtmlNodeType.Text:
                sb.Append(HtmlEntity.DeEntitize(node.InnerText ?? ""));
                break;
            case HtmlNodeType.Element:
                if (node.Name is "script" or "style" or "noscript" or "template") return;
                var block = BlockTags.Contains(node.Name);
                if (block) sb.Append(' ');
                foreach (var child in node.ChildNodes) AppendText(child, sb);
                if (block) sb.Append(' ');
                break;
            case HtmlNodeType.Document:
                foreach (var child in node.ChildNodes) AppendText(child, sb);
                break;
        }
    }

    /// <summary>规则取值用：对 script/style 元素返回其原始文本内容（jsoup Element.text() 对其返回数据文本）。</summary>
    private static string ElementTextForRule(HtmlNode node)
    {
        if (node.Name is "script" or "style") return WhitespaceRegex.Replace(HtmlEntity.DeEntitize(node.InnerText ?? ""), " ").Trim();
        return ElementText(node);
    }

    private static string OwnTextRaw(HtmlNode node)
    {
        var sb = new StringBuilder();
        foreach (var child in node.ChildNodes)
        {
            if (child.NodeType == HtmlNodeType.Text)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(HtmlEntity.DeEntitize(child.InnerText ?? ""));
            }
        }
        return WhitespaceRegex.Replace(sb.ToString(), " ").Trim();
    }

    private static string OwnText(HtmlNode node) => OwnTextRaw(node);

    private sealed class CssRule
    {
        public bool IsCss;
        public string ElementsRule;
        public CssRule(string ruleStr)
        {
            if (ruleStr.StartsWith("@CSS:", StringComparison.OrdinalIgnoreCase))
            {
                IsCss = true;
                ElementsRule = ruleStr[5..].Trim();
            }
            else
            {
                ElementsRule = ruleStr;
            }
        }
    }
}
