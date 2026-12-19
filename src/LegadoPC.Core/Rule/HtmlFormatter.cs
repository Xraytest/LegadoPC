using System.Text.RegularExpressions;
using LegadoPC.Core.Utils;

namespace LegadoPC.Core.Rule;

/// <summary>HTML 正文格式化（对齐 Legado HtmlFormatter）：清理标签与空白，保留图片。</summary>
public static class HtmlFormatter
{
    private static readonly Regex NbspRegex = new("(&nbsp;)+", RegexOptions.Compiled);
    private static readonly Regex EspRegex = new("(&ensp;|&emsp;)", RegexOptions.Compiled);
    private static readonly Regex NoPrintRegex = new("(&thinsp;|&zwnj;|&zwj;|\u2009|\u200C|\u200D)", RegexOptions.Compiled);
    private static readonly Regex WrapHtmlRegex = new("</?(?:div|p|br|hr|h\\d|article|dd|dl)[^>]*>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CommentRegex = new("<!--[^>]*-->", RegexOptions.Compiled);
    private static readonly Regex NotImgHtmlRegex = new("</?(?!img)[a-zA-Z]+(?=[ >])[^<>]*>", RegexOptions.Compiled);
    private static readonly Regex OtherHtmlRegex = new("</?[a-zA-Z]+(?=[ >])[^<>]*>", RegexOptions.Compiled);
    private static readonly Regex Indent1Regex = new(@"\s*\n+\s*", RegexOptions.Compiled);
    private static readonly Regex Indent2Regex = new(@"^[\n\s]+", RegexOptions.Compiled);
    private static readonly Regex LastRegex = new(@"[\n\s]+$", RegexOptions.Compiled);
    private static readonly Regex ScriptStyleRegex = new(@"<script\b[^>]*>[\s\S]*?</script>|<style\b[^>]*>[\s\S]*?</style>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex FormatImagePattern = new(
        "<img[^>]*\\ssrc\\s*=\\s*['\"]([^'\"{>]*\\{(?:[^{}]|\\{[^}>]+\\})+\\})['\"][^>]*>|<img[^>]*\\s(?:data-src|src)\\s*=\\s*['\"]([^'\">]+)['\"][^>]*>|<img[^>]*\\sdata-[^=>]*=\\s*['\"]([^'\">]*)['\"][^>]*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ParamPattern = new(@"\s*,\s*(?=\{)");

    public static string Format(string? html, Regex? otherRegex = null)
    {
        if (html == null) return "";
        otherRegex ??= OtherHtmlRegex;
        html = ScriptStyleRegex.Replace(html, "");
        return LastRegex.Replace(
            Indent2Regex.Replace(
                Indent1Regex.Replace(
                    otherRegex.Replace(
                        CommentRegex.Replace(
                            WrapHtmlRegex.Replace(
                                NoPrintRegex.Replace(
                                    EspRegex.Replace(
                                        NbspRegex.Replace(html, " "), " "), ""),
                            "\n"),
                        ""),
                    ""),
                "\n　　"),
            "　　"),
        "");
    }

    public static string FormatKeepImg(string? html, string? redirectUrl = null)
    {
        if (html == null) return "";
        var keepImgHtml = Format(html, NotImgHtmlRegex);
        var sb = new System.Text.StringBuilder();
        var appendPos = 0;
        foreach (Match m in FormatImagePattern.Matches(keepImgHtml))
        {
            var param = "";
            var raw = m.Groups[1].Success ? m.Groups[1].Value : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
            var urlPart = raw;
            var pm = ParamPattern.Match(raw);
            if (pm.Success)
            {
                param = "," + raw[(pm.Index + pm.Length)..];
                urlPart = raw[..pm.Index];
            }
            var abs = UrlUtils.GetAbsoluteURL(redirectUrl, urlPart);
            sb.Append(keepImgHtml, appendPos, m.Index - appendPos);
            sb.Append("<img src=\"").Append(abs).Append(param).Append("\">");
            appendPos = m.Index + m.Length;
        }
        if (appendPos < keepImgHtml.Length) sb.Append(keepImgHtml, appendPos, keepImgHtml.Length - appendPos);
        return sb.ToString();
    }
}
