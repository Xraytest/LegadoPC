namespace LegadoPC.Core.Rule;

/// <summary>规则切分结果：分段规则与首个命中的组合类型（&& / || / %%）。</summary>
public sealed class RuleSplitResult
{
    public List<string> Rules { get; } = new();
    public string ElementsType { get; set; } = "";
}

/// <summary>
/// 规则切分与内嵌规则处理（对齐 Legado RuleAnalyzer）：
/// 仅在括号/引号之外切分 &amp;&amp;、||、%%，避免破坏 CSS 选择器、JSONPath 过滤器与 JS 表达式。
/// </summary>
public static class RuleAnalyzer
{
    public static RuleSplitResult SplitRule(string? rule, params string[] separators)
    {
        var result = new RuleSplitResult();
        if (string.IsNullOrEmpty(rule))
        {
            result.Rules.Add("");
            return result;
        }
        if (separators == null || separators.Length == 0) separators = new[] { "&&", "||", "%%" };

        var start = 0;
        var i = 0;
        var bracketDepth = 0; // [] ()
        var inSingle = false;
        var inDouble = false;
        var firstSep = "";
        var sb = new List<string>();
        while (i < rule.Length)
        {
            var c = rule[i];
            if (inSingle)
            {
                if (c == '\\' && i + 1 < rule.Length) { i += 2; continue; }
                if (c == '\'') inSingle = false;
                i++;
                continue;
            }
            if (inDouble)
            {
                if (c == '\\' && i + 1 < rule.Length) { i += 2; continue; }
                if (c == '"') inDouble = false;
                i++;
                continue;
            }
            if (c == '\'') { inSingle = true; i++; continue; }
            if (c == '"') { inDouble = true; i++; continue; }
            if (c == '\\' && i + 1 < rule.Length) { i += 2; continue; }

            if (c == '[' || c == '(' || c == '{') { bracketDepth++; i++; continue; }
            if (c == ']' || c == ')' || c == '}') { if (bracketDepth > 0) bracketDepth--; i++; continue; }

            if (bracketDepth == 0)
            {
                var matched = false;
                foreach (var sep in separators)
                {
                    if (string.IsNullOrEmpty(sep)) continue;
                    if (i + sep.Length <= rule.Length && string.CompareOrdinal(rule, i, sep, 0, sep.Length) == 0)
                    {
                        sb.Add(rule[start..i]);
                        if (firstSep.Length == 0) firstSep = sep;
                        i += sep.Length;
                        start = i;
                        matched = true;
                        break;
                    }
                }
                if (matched) continue;
            }
            i++;
        }
        sb.Add(rule[start..]);
        result.Rules.AddRange(sb);
        result.ElementsType = firstSep;
        return result;
    }

    /// <summary>
    /// 替换内嵌规则块，如 {{js}} / {$....}。起始标记后可含平衡花括号内容。
    /// fr 返回 null/空串表示匹配失败、保留原文。
    /// </summary>
    public static string InnerRuleBraces(string input, string openPrefix, Func<string, string?> fr)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var sb = new System.Text.StringBuilder();
        var i = 0;
        var last = 0;
        var braceRel = openPrefix.IndexOf('{');
        if (braceRel < 0) return input;
        var openBraceCount = openPrefix.Count(c => c == '{');
        while (i < input.Length)
        {
            var idx = input.IndexOf(openPrefix, i, StringComparison.Ordinal);
            if (idx < 0) break;
            // 从 openPrefix 中首个 '{' 开始做平衡匹配
            var braceStart = idx + braceRel;
            if (braceStart < 0 || braceStart >= input.Length || input[braceStart] != '{') { i = idx + openPrefix.Length; continue; }
            var end = FindBalancedBraceEnd(input, braceStart);
            if (end < 0)
            {
                // 不平衡：跳过这个起始标记，继续向后找
                sb.Append(input, last, idx + openPrefix.Length - last);
                last = idx + openPrefix.Length;
                i = last;
                continue;
            }
            var contentStart = idx + openPrefix.Length; // openPrefix 结束处
            var innerEnd = end - (openBraceCount - 1);
            if (innerEnd < contentStart) innerEnd = contentStart;
            var inner = input[contentStart..innerEnd]; // 不包含首尾花括号
            string? replaced;
            try { replaced = fr(inner); }
            catch { replaced = null; }
            if (!string.IsNullOrEmpty(replaced))
            {
                sb.Append(input, last, idx - last);
                sb.Append(replaced);
                i = end + 1;
                last = i;
            }
            else
            {
                // 替换结果为空/null：保留原文并跳过起始标记
                sb.Append(input, last, contentStart - last);
                last = contentStart;
                i = contentStart;
            }
        }
        if (last == 0) return input;
        sb.Append(input, last, input.Length - last);
        return sb.ToString();
    }

    public static int FindBalancedBraceEnd(string input, int braceStart)
    {
        var depth = 0;
        var inSingle = false;
        var inDouble = false;
        for (var i = braceStart; i < input.Length; i++)
        {
            var c = input[i];
            if (inSingle)
            {
                if (c == '\\') { i++; continue; }
                if (c == '\'') inSingle = false;
                continue;
            }
            if (inDouble)
            {
                if (c == '\\') { i++; continue; }
                if (c == '"') inDouble = false;
                continue;
            }
            if (c == '\'') { inSingle = true; continue; }
            if (c == '"') { inDouble = true; continue; }
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }
}
