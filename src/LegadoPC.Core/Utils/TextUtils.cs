using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LegadoPC.Core.Utils;

public static class EncodingUtils
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void RegisterProviders()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    static EncodingUtils()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly Regex HeaderCharsetRegex = new(@"charset\s*=\s*[""']?([\w\-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MetaCharsetRegex = new(@"<meta[^>]+charset\s*=\s*[""']?\s*([\w\-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex XmlEncodingRegex = new(@"<\?xml[^>]+encoding\s*=\s*[""']([\w\-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static Encoding? GetEncodingOrNull(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset)) return null;
        charset = charset.Trim().Trim('"', '\'');
        if (charset.Equals("escape", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            return Normalize(Encoding.GetEncoding(charset));
        }
        catch
        {
            return null;
        }
    }

    private static Encoding Normalize(Encoding enc)
    {
        // GB2312/GBK 统一用 GB18030 超集解码，避免生僻字乱码
        if (enc.CodePage == 936 || enc.CodePage == 54936) return Encoding.GetEncoding("GB18030");
        if (enc is UTF8Encoding) return new UTF8Encoding(false, false);
        return enc;
    }

    public static string Decode(byte[] bytes, string? contentType = null, string? hintCharset = null)
    {
        if (bytes.Length == 0) return "";

        // BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        var explicitEnc = TryResolveCharset(hintCharset) ?? TryResolveFromHeader(contentType);
        if (explicitEnc != null) return explicitEnc.GetString(bytes);

        var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
        var m = MetaCharsetRegex.Match(head);
        if (!m.Success) m = XmlEncodingRegex.Match(head);
        if (m.Success)
        {
            var enc = TryResolveCharset(m.Groups[1].Value);
            if (enc != null) return enc.GetString(bytes);
        }

        // 无声明：尝试严格 UTF-8
        try
        {
            var strict = new UTF8Encoding(false, true);
            return strict.GetString(bytes);
        }
        catch
        {
            // 回退 GB18030
            try { return Encoding.GetEncoding("GB18030").GetString(bytes); }
            catch { return Encoding.UTF8.GetString(bytes); }
        }
    }

    private static Encoding? TryResolveFromHeader(string? contentType)
    {
        if (string.IsNullOrEmpty(contentType)) return null;
        var m = HeaderCharsetRegex.Match(contentType);
        return m.Success ? TryResolveCharset(m.Groups[1].Value) : null;
    }

    private static Encoding? TryResolveCharset(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset)) return null;
        var enc = GetEncodingOrNull(charset);
        if (enc == null) return null;
        return Normalize(enc);
    }

    /// <summary>把字符串按指定编码编码为字节（表单/请求体使用）。</summary>
    public static Encoding ForCharset(string? charset)
    {
        return GetEncodingOrNull(charset) ?? Encoding.UTF8;
    }
}

public static class HtmlUtils
{
    public static string UnescapeHtml(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (!s.Contains('&')) return s;
        return WebUtility.HtmlDecode(s);
    }

    public static string StripHtml(string? html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var noTags = Regex.Replace(html, "<[^>]+>", " ");
        noTags = WebUtility.HtmlDecode(noTags);
        return Regex.Replace(noTags, @"\s+", " ").Trim();
    }
}

public static class BookTextUtils
{
    private static readonly Regex NameRegex = new(@"\s+作\s*者.*|\s+\S+\s+著", RegexOptions.Compiled);
    private static readonly Regex AuthorRegex = new(@"^\s*作\s*者[:：\s]+|\s+著", RegexOptions.Compiled);

    public static string FormatBookName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        return NameRegex.Replace(name, "").Trim();
    }

    public static string FormatBookAuthor(string? author)
    {
        if (string.IsNullOrEmpty(author)) return "";
        return AuthorRegex.Replace(author, "").Trim();
    }

    public static string FormatWordCount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return text.Trim();
    }

    public static bool IsTrue(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return false;
        v = v.Trim().ToLowerInvariant();
        return v is "1" or "true" or "是" or "yes" or "vip" or "付费";
    }

    public static string Md5Hex(string input)
    {
        var bytes = System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static string Sha1Hex(string input)
    {
        var bytes = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static string TimeFormat(long timestamp, string format)
    {
        DateTimeOffset dto;
        try
        {
            dto = timestamp > 100000000000 ? DateTimeOffset.FromUnixTimeMilliseconds(timestamp) : DateTimeOffset.FromUnixTimeSeconds(timestamp);
        }
        catch { return ""; }
        var dt = dto.LocalDateTime;
        // 兼容 Java SimpleDateFormat 常见占位
        var f = format
            .Replace("yyyy", dt.ToString("yyyy"))
            .Replace("MM", dt.ToString("MM"))
            .Replace("dd", dt.ToString("dd"))
            .Replace("HH", dt.ToString("HH"))
            .Replace("mm", dt.ToString("mm"))
            .Replace("ss", dt.ToString("ss"));
        return f;
    }
}
