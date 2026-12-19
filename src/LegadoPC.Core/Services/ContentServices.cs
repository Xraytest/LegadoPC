using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using LegadoPC.Core.Models;
using LegadoPC.Core.Storage;

namespace LegadoPC.Core.Services;

/// <summary>Windows NLS 简繁转换（LCMapStringEx），无需第三方词表。</summary>
public static class ChineseConverter
{
    private const uint LCMAP_SIMPLIFIED_CHINESE = 0x02000000;
    private const uint LCMAP_TRADITIONAL_CHINESE = 0x04000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int LCMapStringEx(
        string? lpLocaleName, uint dwMapFlags, string lpSrcStr, int cchSrc,
        [Out] char[] lpDestStr, int cchDest, IntPtr lpVersionInformation, IntPtr lpReserved, IntPtr sortHandle);

    /// <summary>type: 1 繁转简, 2 简转繁。</summary>
    public static string Convert(string? text, int type)
    {
        if (string.IsNullOrEmpty(text) || (type != 1 && type != 2)) return text ?? "";
        try
        {
            var flag = type == 1 ? LCMAP_SIMPLIFIED_CHINESE : LCMAP_TRADITIONAL_CHINESE;
            var dest = new char[text.Length * 2 + 16];
            var n = LCMapStringEx("zh-CN", flag, text, text.Length, dest, dest.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (n > 0) return new string(dest, 0, n);
            // 回退：逐段（含无效代理对时）
            var sb = new StringBuilder(text.Length);
            foreach (var ch in text)
            {
                var arr = new char[4];
                var m = LCMapStringEx("zh-CN", flag, ch.ToString(), 1, arr, arr.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (m > 0) sb.Append(arr, 0, m); else sb.Append(ch);
            }
            return sb.ToString();
        }
        catch
        {
            return text;
        }
    }
}

/// <summary>替换净化（对齐 Legado ContentProcessor 的替换部分）。</summary>
public static class ReplaceProcessor
{
    public static List<ReplaceRule> GetEffectiveRules(IEnumerable<ReplaceRule> allRules, string bookName, string bookOrigin, bool forTitle)
    {
        var result = new List<ReplaceRule>();
        foreach (var rule in allRules)
        {
            if (!rule.isEnabled) continue;
            if (string.IsNullOrEmpty(rule.pattern)) continue;
            if (forTitle ? !rule.scopeTitle : !rule.scopeContent) continue;
            if (!rule.MatchesBook(bookName, bookOrigin)) continue;
            if (!string.IsNullOrWhiteSpace(rule.excludeScope) && MatchesScope(rule.excludeScope!, bookName, bookOrigin)) continue;
            result.Add(rule);
        }
        return result.OrderBy(r => r.order).ThenBy(r => r.id).ToList();
    }

    private static bool MatchesScope(string scope, string bookName, string bookOrigin)
    {
        foreach (var s in scope.Split(new[] { ',', ';', '，', '；' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (s == bookName || s == bookOrigin) return true;
            try { if (Regex.IsMatch(bookName, s) || Regex.IsMatch(bookOrigin, s)) return true; } catch { }
        }
        return false;
    }

    public static string Apply(string text, IEnumerable<ReplaceRule> rules)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var current = text;
        foreach (var rule in rules)
        {
            if (string.IsNullOrEmpty(rule.pattern)) continue;
            try
            {
                if (rule.isRegex)
                {
                    var timeout = TimeSpan.FromMilliseconds(Math.Max(100, rule.timeoutMillisecond));
                    var rx = new Regex(rule.pattern, RegexOptions.None, timeout);
                    var next = rx.Replace(current, rule.replacement);
                    if (next != current) current = next;
                }
                else
                {
                    current = current.Replace(rule.pattern, rule.replacement);
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // 超时跳过该规则
            }
            catch
            {
                // 非法正则跳过
            }
        }
        return current;
    }

    public static string ApplyGlobal(string text, DataStore store, string bookName, string bookOrigin, bool forTitle)
    {
        var rules = GetEffectiveRules(store.ReplaceRules, bookName, bookOrigin, forTitle);
        return Apply(text, rules);
    }
}

/// <summary>把原始章节正文整理为阅读器使用的段落/标题（去重复标题、净化、简繁转换、分页段落）。</summary>
public static class ReadContentFormatter
{
    public sealed class FormatResult
    {
        public string title { get; set; } = "";
        public string content { get; set; } = "";
        public List<string> paragraphs { get; set; } = new();
        public int chineseConvert { get; set; }
    }

    public static FormatResult Format(Book book, BookChapter chapter, string? rawContent, DataStore store, AppSettings settings, bool includeTitle = false)
    {
        var result = new FormatResult();
        var useReplace = book.useReplaceRule;
        var title = chapter.title;
        if (useReplace && !string.IsNullOrEmpty(title))
        {
            title = ReplaceProcessor.ApplyGlobal(title, store, book.name, book.origin, forTitle: true);
        }
        if (settings.chineseConvert == 1) title = ChineseConverter.Convert(title, 1);
        else if (settings.chineseConvert == 2) title = ChineseConverter.Convert(title, 2);
        result.title = title;

        var content = rawContent ?? "";
        // 去除正文开头重复的章节标题
        if (content.Length > 0 && !string.IsNullOrEmpty(book.name))
        {
            try
            {
                var escapedName = Regex.Escape(book.name);
                var titlePattern = Regex.Escape(chapter.title).Replace("\\ ", "\\s*");
                var rx = new Regex(@"^(\s|\p{P}|" + escapedName + @")*" + titlePattern + @"(\s)*");
                var m = rx.Match(content);
                if (m.Success) content = content[m.Length..];
            }
            catch { }
        }
        // 正文净化
        if (useReplace)
        {
            content = ReplaceProcessor.ApplyGlobal(content, store, book.name, book.origin, forTitle: false);
        }
        // 简繁转换
        if (settings.chineseConvert == 1) content = ChineseConverter.Convert(content, 1);
        else if (settings.chineseConvert == 2) content = ChineseConverter.Convert(content, 2);

        // 规范化段落
        content = content.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = content.Split('\n');
        var paragraphs = new List<string>();
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim().Trim(' ');
            if (line.Length == 0)
            {
                // 保留图片行与段落分隔（连续空行折叠）
                continue;
            }
            paragraphs.Add(line);
        }
        result.content = string.Join("\n", paragraphs);
        result.paragraphs = paragraphs;
        result.chineseConvert = settings.chineseConvert;
        return result;
    }
}
