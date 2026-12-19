using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HtmlAgilityPack;
using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Storage;
using LegadoPC.Core.Utils;
using Newtonsoft.Json;

namespace LegadoPC.Core.Services;

/// <summary>本地书籍：TXT（编码识别、章节正则切分）与 EPUB（OPF/NCX/Nav、章节与图片提取）。</summary>
public sealed class LocalBookService
{
    private readonly DataStore _store;
    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTime mtime, string text)> _txtCache = new();

    public LocalBookService(DataStore store) { _store = store; }

    public static readonly string[] SupportedExtensions = { ".txt", ".epub" };

    public static bool IsSupported(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return SupportedExtensions.Contains(ext);
    }

    // 常见 TXT 章节标题规则
    private static readonly Regex[] DefaultTocRegexes =
    {
        new(@"(?m)^[ \t　]*(?:正文[ \t　]*)?第[0-9零一二三四五六七八九十百千万两〇]{1,12}[章回节卷集部篇话][^\r\n]{0,60}\r?$", RegexOptions.Compiled),
        new(@"(?m)^[ \t　]*(?:Chapter|CHAPTER|chapter)[ \t]*[0-9零一二三四五六七八九十]{1,6}[^\r\n]{0,60}\r?$", RegexOptions.Compiled),
        new(@"(?m)^[ \t　]*[0-9]{1,4}[、.．][ \t　]*\S[^\r\n]{0,40}\r?$", RegexOptions.Compiled)
    };

    // ------------------------------------------------------------------ 导入

    public Book ImportFile(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("文件不存在", path);
        if (!IsSupported(path)) throw new NotSupportedException("仅支持导入 TXT 与 EPUB 文件");
        var bookUrl = "local:" + path;
        var existing = _store.GetBook(bookUrl);
        if (existing != null) return existing;

        var ext = Path.GetExtension(path).ToLowerInvariant();
        Book book;
        if (ext == ".txt") book = ImportTxt(path, bookUrl);
        else book = ImportEpub(path, bookUrl);
        book.origin = BookType.LocalTag;
        book.originName = "本地";
        book.bookUrl = bookUrl;
        book.lastCheckTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        book.latestChapterTime = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
        _store.UpsertBook(book);
        return book;
    }

    public void RefreshBook(Book book)
    {
        if (!book.isLocal) return;
        var path = GetLocalPath(book);
        if (!File.Exists(path)) throw new FileNotFoundException("本地文件不存在", path);
        // 清除旧目录缓存后重新解析
        try
        {
            var tocPath = Path.Combine(_store.GetBookCacheDir(book.bookUrl), "toc.json");
            if (File.Exists(tocPath)) File.Delete(tocPath);
        }
        catch { }
        lock (_lock) { _txtCache.Remove(path); }
        if (Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            var (toc, _, encName) = ParseTxtToc(path, null);
            book.charset = encName;
            SaveToc(book.bookUrl, toc);
            book.totalChapterNum = toc.Count;
            book.latestChapterTitle = toc.Count > 0 ? toc[^1].title : null;
        }
        else
        {
            var toc = ExtractEpub(path, book, out _);
            SaveToc(book.bookUrl, toc);
            book.totalChapterNum = toc.Count;
            book.latestChapterTitle = toc.Count > 0 ? toc[^1].title : null;
        }
        _store.UpsertBook(book);
    }

    public static string GetLocalPath(Book book)
    {
        var url = book.bookUrl;
        if (url.StartsWith("local:", StringComparison.OrdinalIgnoreCase)) return url[6..];
        return url;
    }

    private Book ImportTxt(string path, string bookUrl)
    {
        var (toc, firstText, encName) = ParseTxtToc(path, null);
        var book = new Book
        {
            bookUrl = bookUrl,
            name = BookTextUtils.FormatBookName(Path.GetFileNameWithoutExtension(path)),
            author = "",
            kind = "本地 TXT",
            origin = BookType.LocalTag,
            originName = "本地",
            charset = encName,
            type = BookType.Text,
            totalChapterNum = toc.Count,
            latestChapterTitle = toc.Count > 0 ? toc[^1].title : null,
            intro = BuildIntro(firstText),
        };
        SaveToc(bookUrl, toc);
        return book;
    }

    private static string BuildIntro(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(3);
        var intro = string.Join("\n", lines);
        return intro.Length > 160 ? intro[..160] + "…" : intro;
    }

    private (List<BookChapter> toc, string firstText, string encName) ParseTxtToc(string path, string? charsetHint)
    {
        var (text, encName) = ReadTxtText(path, charsetHint);
        var toc = SplitTxtChapters(text, path);
        var firstText = toc.Count > 0 && toc[0].start.HasValue && toc[0].end.HasValue
            ? text[(int)toc[0].start.Value..(int)toc[0].end.Value]
            : text;
        return (toc, firstText, encName);
    }

    private (string text, string encName) ReadTxtText(string path, string? charsetHint)
    {
        var mtime = File.GetLastWriteTimeUtc(path);
        lock (_lock)
        {
            if (_txtCache.TryGetValue(path, out var cached) && cached.mtime == mtime && string.IsNullOrEmpty(charsetHint))
                return (cached.text, "utf-8");
        }
        var bytes = File.ReadAllBytes(path);
        Encoding? explicitEnc = null;
        if (!string.IsNullOrEmpty(charsetHint))
        {
            try { explicitEnc = Encoding.GetEncoding(charsetHint); } catch { explicitEnc = null; }
        }
        string text;
        string encName;
        if (explicitEnc != null)
        {
            text = explicitEnc.GetString(bytes);
            encName = explicitEnc.WebName;
        }
        else
        {
            text = EncodingUtils.Decode(bytes, null, null);
            encName = DetectEncodingName(bytes);
        }
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        lock (_lock) { _txtCache[path] = (mtime, text); }
        return (text, encName);
    }

    private static string DetectEncodingName(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return "utf-8";
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return "utf-16";
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return "utf-16BE";
        var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
        var m = Regex.Match(head, @"<meta[^>]+charset\s*=\s*[""']?\s*([\w\-]+)", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
        try
        {
            _ = new UTF8Encoding(false, true).GetString(bytes);
            return "utf-8";
        }
        catch { return "gb18030"; }
    }

    private List<BookChapter> SplitTxtChapters(string text, string path)
    {
        var chapters = new List<BookChapter>();
        var matches = new List<Match>();
        // 依次尝试规则，优先第一个能匹配到 >=2 个章节的规则（避免误切）
        foreach (var rx in DefaultTocRegexes)
        {
            var ms = rx.Matches(text);
            if (ms.Count >= 2)
            {
                matches = ms.Cast<Match>().ToList();
                break;
            }
        }
        if (matches.Count == 0)
        {
            // 若规则只匹配到 1 个也使用；否则整文切块
            foreach (var rx in DefaultTocRegexes)
            {
                var ms = rx.Matches(text);
                if (ms.Count == 1) { matches = ms.Cast<Match>().ToList(); break; }
            }
        }
        if (matches.Count == 0)
        {
            return SplitByLength(text, path, 4000, 12000);
        }
        // 合并过近的标题（同一行重复匹配）
        var valid = new List<Match>();
        foreach (var m in matches)
        {
            if (valid.Count > 0 && m.Index < valid[^1].Index + valid[^1].Length + 1) continue;
            valid.Add(m);
        }
        if (valid.Count == 0) return SplitByLength(text, path, 4000, 12000);

        // 前言
        if (valid[0].Index > 0)
        {
            var pre = text[..valid[0].Index];
            if (pre.Trim().Length > 0)
            {
                chapters.Add(new BookChapter
                {
                    title = "前言",
                    url = "txt",
                    baseUrl = path,
                    start = 0,
                    end = valid[0].Index
                });
            }
        }
        for (var i = 0; i < valid.Count; i++)
        {
            var m = valid[i];
            var headingEnd = m.Index + m.Length;
            var nextStart = i + 1 < valid.Count ? valid[i + 1].Index : text.Length;
            var title = m.Value.Trim();
            chapters.Add(new BookChapter
            {
                title = title.Length > 80 ? title[..80] : title,
                url = "txt",
                baseUrl = path,
                start = m.Index,
                end = nextStart
            });
        }
        return chapters;
    }

    private List<BookChapter> SplitByLength(string text, string path, int chunkSize, int singleThreshold)
    {
        var chapters = new List<BookChapter>();
        if (text.Length <= singleThreshold)
        {
            chapters.Add(new BookChapter { title = "正文", url = "txt", baseUrl = path, start = 0, end = text.Length });
            return chapters;
        }
        var pos = 0;
        var index = 1;
        while (pos < text.Length)
        {
            var end = Math.Min(text.Length, pos + chunkSize);
            if (end < text.Length)
            {
                var nl = text.LastIndexOf('\n', end - 1, Math.Min(400, end - pos));
                if (nl > pos) end = nl + 1;
            }
            chapters.Add(new BookChapter
            {
                title = $"第{index}节",
                url = "txt",
                baseUrl = path,
                start = pos,
                end = end
            });
            pos = end;
            index++;
        }
        return chapters;
    }

    // ------------------------------------------------------------------ EPUB

    private Book ImportEpub(string path, string bookUrl)
    {
        var book = new Book
        {
            bookUrl = bookUrl,
            name = Path.GetFileNameWithoutExtension(path),
            origin = BookType.LocalTag,
            originName = "本地",
            kind = "本地 EPUB",
            type = BookType.Text,
        };
        var toc = ExtractEpub(path, book, out var meta);
        if (!string.IsNullOrWhiteSpace(meta.title)) book.name = meta.title!;
        book.author = meta.author ?? "";
        book.intro = meta.description;
        if (meta.coverBytes != null && meta.coverKey != null)
        {
            _store.SaveCover(meta.coverKey, meta.coverBytes);
            book.coverUrl = meta.coverKey;
        }
        book.totalChapterNum = toc.Count;
        book.latestChapterTitle = toc.Count > 0 ? toc[^1].title : null;
        SaveToc(bookUrl, toc);
        return book;
    }

    private sealed class EpubMeta
    {
        public string? title;
        public string? author;
        public string? description;
        public byte[]? coverBytes;
        public string? coverKey;
    }

    private List<BookChapter> ExtractEpub(string path, Book book, out EpubMeta meta)
    {
        meta = new EpubMeta();
        var chapters = new List<BookChapter>();
        var cacheDir = _store.GetBookCacheDir(book.bookUrl);
        var epubDir = Path.Combine(cacheDir, "epub");
        try
        {
            if (Directory.Exists(epubDir)) Directory.Delete(epubDir, true);
        }
        catch { }
        Directory.CreateDirectory(epubDir);
        var imagesDir = Path.Combine(epubDir, "images");
        Directory.CreateDirectory(imagesDir);

        using var zip = ZipFile.OpenRead(path);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            var key = NormalizeZipPath(e.FullName);
            entries[key] = e;
        }
        ZipArchiveEntry? Find(string? name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var key = NormalizeZipPath(name.TrimStart('/'));
            if (entries.TryGetValue(key, out var e)) return e;
            // 尝试 URL 解码
            try
            {
                var decoded = NormalizeZipPath(Uri.UnescapeDataString(name).TrimStart('/'));
                if (entries.TryGetValue(decoded, out var e2)) return e2;
            }
            catch { }
            return null;
        }
        static string NormalizeZipPath(string p)
        {
            p = p.Replace('\\', '/');
            var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var stack = new List<string>();
            foreach (var seg in parts)
            {
                if (seg == ".") continue;
                if (seg == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); continue; }
                stack.Add(seg);
            }
            return string.Join("/", stack);
        }
        static string CombineZipDir(string file, string rel)
        {
            var dir = file.Contains('/') ? file[..(file.LastIndexOf('/') + 1)] : "";
            var combined = dir + rel.Replace('\\', '/');
            var parts = combined.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var stack = new List<string>();
            foreach (var seg in parts)
            {
                if (seg == ".") continue;
                if (seg == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); continue; }
                stack.Add(seg);
            }
            return string.Join("/", stack);
        }
        string? ReadEntryText(ZipArchiveEntry? e)
        {
            if (e == null) return null;
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return EncodingUtils.Decode(ms.ToArray());
        }

        // 1. container.xml
        var containerEntry = Find("META-INF/container.xml");
        if (containerEntry == null) throw new InvalidDataException("EPUB 缺少 META-INF/container.xml");
        var containerXml = ReadEntryText(containerEntry);
        if (containerXml == null) throw new InvalidDataException("EPUB container.xml 无法读取");
        var containerDoc = XDocument.Parse(containerXml);
        var rootfile = containerDoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile");
        var opfPath = rootfile?.Attribute("full-path")?.Value;
        if (string.IsNullOrEmpty(opfPath)) throw new InvalidDataException("EPUB 未找到 OPF 文件");
        var opfEntry = Find(opfPath);
        if (opfEntry == null) throw new InvalidDataException("EPUB OPF 文件缺失");
        var opfXml = ReadEntryText(opfEntry);
        if (opfXml == null) throw new InvalidDataException("EPUB OPF 无法读取");
        var opf = XDocument.Parse(opfXml);

        static string Local(XElement e) => e.Name.LocalName;
        static string? Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

        // 元数据
        var metadata = opf.Descendants().FirstOrDefault(e => Local(e) == "metadata");
        if (metadata != null)
        {
            meta.title = metadata.Descendants().FirstOrDefault(e => Local(e) == "title")?.Value.Trim();
            meta.author = metadata.Descendants().FirstOrDefault(e => Local(e) == "creator")?.Value.Trim();
            var desc = metadata.Descendants().FirstOrDefault(e => Local(e) == "description")?.Value;
            if (!string.IsNullOrWhiteSpace(desc)) meta.description = HtmlUtils.StripHtml(desc);
        }

        // manifest / spine
        var manifest = new Dictionary<string, (string href, string mediaType, string properties)>();
        var manifestEl = opf.Descendants().FirstOrDefault(e => Local(e) == "manifest");
        if (manifestEl != null)
        {
            foreach (var item in manifestEl.Elements().Where(e => Local(e) == "item"))
            {
                var id = Attr(item, "id") ?? "";
                var href = Attr(item, "href") ?? "";
                manifest[id] = (href, Attr(item, "media-type") ?? "", Attr(item, "properties") ?? "");
            }
        }
        var spineEl = opf.Descendants().FirstOrDefault(e => Local(e) == "spine");
        var spineTocId = spineEl != null ? Attr(spineEl, "toc") : null;
        var spineIds = new List<string>();
        if (spineEl != null)
        {
            foreach (var itemref in spineEl.Elements().Where(e => Local(e) == "itemref"))
            {
                var idref = Attr(itemref, "idref");
                if (!string.IsNullOrEmpty(idref) && manifest.ContainsKey(idref)) spineIds.Add(idref);
            }
        }

        // 2. 目录标题映射（NCX / Nav）
        var tocTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // zip path -> title
        void ParseNavPoints(XElement parent, string basePath)
        {
            foreach (var navPoint in parent.Elements().Where(e => Local(e) == "navPoint"))
            {
                var label = navPoint.Elements().FirstOrDefault(e => Local(e) == "navLabel")?.Value.Trim();
                var src = navPoint.Elements().FirstOrDefault(e => Local(e) == "content") is { } c ? Attr(c, "src") : null;
                if (!string.IsNullOrEmpty(src))
                {
                    var file = src.Split('#')[0];
                    var full = CombineZipDir(basePath, file);
                    if (!string.IsNullOrEmpty(label) && !tocTitles.ContainsKey(full)) tocTitles[full] = label;
                }
                ParseNavPoints(navPoint, basePath);
            }
        }
        var ncxId = spineTocId ?? manifest.FirstOrDefault(kv => kv.Value.mediaType.Contains("dtbncx", StringComparison.OrdinalIgnoreCase)).Key;
        if (!string.IsNullOrEmpty(ncxId) && manifest.TryGetValue(ncxId, out var ncxItem))
        {
            try
            {
                var ncxPath = CombineZipDir(opfPath, ncxItem.href);
                var ncxXml = ReadEntryText(Find(ncxPath));
                if (!string.IsNullOrEmpty(ncxXml))
                {
                    var ncx = XDocument.Parse(ncxXml);
                    var navMap = ncx.Descendants().FirstOrDefault(e => Local(e) == "navMap");
                    if (navMap != null) ParseNavPoints(navMap, ncxPath);
                }
            }
            catch { }
        }
        // EPUB3 nav
        var navItem = manifest.Values.FirstOrDefault(v => v.properties.Split(' ').Contains("nav"));
        if (!string.IsNullOrEmpty(navItem.href))
        {
            try
            {
                var navPath = CombineZipDir(opfPath, navItem.href);
                var navXml = ReadEntryText(Find(navPath));
                if (!string.IsNullOrEmpty(navXml))
                {
                    var doc = new HtmlDocument();
                    doc.LoadHtml(navXml);
                    var nav = doc.DocumentNode.SelectSingleNode("//nav[*[local-name()='type']='toc']") ?? doc.DocumentNode.SelectSingleNode("//nav");
                    if (nav != null)
                    {
                        foreach (var a in nav.SelectNodes(".//a[@href]") ?? new HtmlNodeCollection(null))
                        {
                            var href = a.GetAttributeValue("href", "");
                            var file = href.Split('#')[0];
                            var title = HtmlEntity.DeEntitize(a.InnerText).Trim();
                            if (file.Length == 0 || title.Length == 0) continue;
                            var full = CombineZipDir(navPath, file);
                            if (!tocTitles.ContainsKey(full)) tocTitles[full] = title;
                        }
                    }
                }
            }
            catch { }
        }

        // 3. 封面
        string? coverHref = null;
        var metaCover = metadata?.Elements().FirstOrDefault(e => Local(e) == "meta" && (Attr(e, "name") == "cover"));
        if (metaCover != null)
        {
            var coverId = Attr(metaCover, "content");
            if (!string.IsNullOrEmpty(coverId) && manifest.TryGetValue(coverId, out var ci)) coverHref = ci.href;
        }
        if (coverHref == null)
        {
            var coverItem = manifest.Values.FirstOrDefault(v => v.properties.Split(' ').Contains("cover-image"));
            if (!string.IsNullOrEmpty(coverItem.href)) coverHref = coverItem.href;
        }
        if (!string.IsNullOrEmpty(coverHref))
        {
            var coverPath = CombineZipDir(opfPath, coverHref);
            var ce = Find(coverPath);
            if (ce != null)
            {
                using var s = ce.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                meta.coverBytes = ms.ToArray();
                meta.coverKey = "epub-cover:" + book.bookUrl;
            }
        }

        // 4. 逐 spine 章节提取
        var index = 0;
        foreach (var id in spineIds)
        {
            var item = manifest[id];
            var href = item.href;
            if (string.IsNullOrEmpty(href)) continue;
            var media = item.mediaType.ToLowerInvariant();
            var chapterPath = CombineZipDir(opfPath, href);
            var entry = Find(chapterPath);
            if (entry == null) continue;
            var isHtml = media.Contains("html") || href.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || href.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase) || href.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
            if (!isHtml)
            {
                // 图片类 spine（如漫画）暂按图片引用处理：生成仅含图片的章节
                if (media.StartsWith("image/"))
                {
                    var imgFile = ExtractImage(entry, imagesDir, chapterPath);
                    var imgPath = Path.Combine(imagesDir, imgFile).Replace('\\', '/');
                    var txtPath = Path.Combine(epubDir, index + ".txt");
                    File.WriteAllText(txtPath, $"<img src=\"{imgPath}\">", new UTF8Encoding(false));
                    chapters.Add(new BookChapter
                    {
                        title = $"插图 {index + 1}",
                        url = "epub:" + index,
                        baseUrl = book.bookUrl,
                        bookUrl = book.bookUrl,
                    });
                    index++;
                }
                continue;
            }
            var html = ReadEntryText(entry) ?? "";
            var htmlDoc = new HtmlDocument { OptionFixNestedTags = true };
            htmlDoc.LoadHtml(html);
            var body = htmlDoc.DocumentNode.SelectSingleNode("//body") ?? htmlDoc.DocumentNode;
            // 删除脚本/样式
            foreach (var bad in body.Descendants().Where(n => n.Name is "script" or "style").ToList()) bad.Remove();
            // 图片提取与 src 重写
            foreach (var img in body.Descendants().Where(n => n.Name == "img").ToList())
            {
                var src = img.GetAttributeValue("src", "");
                if (string.IsNullOrEmpty(src)) src = img.GetAttributeValue("data-src", "");
                if (string.IsNullOrEmpty(src) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                var imgZipPath = CombineZipDir(chapterPath, src.Split('?', '#')[0]);
                var imgEntry = Find(imgZipPath);
                if (imgEntry == null) { img.Remove(); continue; }
                var imgFile = ExtractImage(imgEntry, imagesDir, imgZipPath);
                var abs = Path.Combine(imagesDir, imgFile).Replace('\\', '/');
                img.SetAttributeValue("src", abs);
            }
            var title = tocTitles.TryGetValue(chapterPath, out var t) && !string.IsNullOrWhiteSpace(t)
                ? t
                : (htmlDoc.DocumentNode.SelectSingleNode("//title")?.InnerText.Trim() is { Length: > 0 } dt ? dt : $"第{chapters.Count + 1}节");
            var raw = body.InnerHtml;
            var formatted = HtmlFormatter.FormatKeepImg(raw, null);
            if (formatted.Contains('&')) formatted = HtmlUtils.UnescapeHtml(formatted);
            var contentPath = Path.Combine(epubDir, index + ".txt");
            File.WriteAllText(contentPath, formatted, new UTF8Encoding(false));
            chapters.Add(new BookChapter
            {
                title = HtmlEntity.DeEntitize(title).Trim(),
                url = "epub:" + index,
                baseUrl = book.bookUrl,
                bookUrl = book.bookUrl,
            });
            index++;
        }
        // 若 spine 为空或未得到章节：尝试按 manifest 中的 html 顺序
        if (chapters.Count == 0)
        {
            throw new InvalidDataException("EPUB 中未解析到可读章节");
        }
        return chapters;
    }

    private static string ExtractImage(ZipArchiveEntry entry, string imagesDir, string zipPath)
    {
        var ext = Path.GetExtension(zipPath);
        if (string.IsNullOrEmpty(ext)) ext = ".img";
        var file = BookTextUtils.Sha1Hex(zipPath) + ext.ToLowerInvariant();
        var dest = Path.Combine(imagesDir, file);
        if (!File.Exists(dest))
        {
            using var s = entry.Open();
            using var fs = File.Create(dest);
            s.CopyTo(fs);
        }
        return file;
    }

    // ------------------------------------------------------------------ 目录与正文

    private string GetTocPath(string bookUrl) => Path.Combine(_store.GetBookCacheDir(bookUrl), "toc.json");

    private void SaveToc(string bookUrl, List<BookChapter> toc)
    {
        var dir = _store.GetBookCacheDir(bookUrl);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "toc.json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonConvert.SerializeObject(toc, Formatting.None), new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    public List<BookChapter> GetToc(Book book)
    {
        if (!book.isLocal) throw new InvalidOperationException("不是本地书籍");
        var path = GetTocPath(book.bookUrl);
        if (File.Exists(path))
        {
            try
            {
                var list = JsonConvert.DeserializeObject<List<BookChapter>>(File.ReadAllText(path, Encoding.UTF8));
                if (list is { Count: > 0 })
                {
                    for (var i = 0; i < list.Count; i++) { list[i].index = i; if (string.IsNullOrEmpty(list[i].bookUrl)) list[i].bookUrl = book.bookUrl; }
                    return list;
                }
            }
            catch { }
        }
        var localPath = GetLocalPath(book);
        if (!File.Exists(localPath)) throw new FileNotFoundException("本地文件不存在", localPath);
        List<BookChapter> toc;
        if (Path.GetExtension(localPath).Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            var (t, _, _) = ParseTxtToc(localPath, book.charset);
            toc = t;
        }
        else
        {
            toc = ExtractEpub(localPath, book, out _);
        }
        for (var i = 0; i < toc.Count; i++) { toc[i].index = i; toc[i].bookUrl = book.bookUrl; }
        SaveToc(book.bookUrl, toc);
        return toc;
    }

    public string GetContent(Book book, BookChapter chapter)
    {
        if (!book.isLocal) throw new InvalidOperationException("不是本地书籍");
        var localPath = GetLocalPath(book);
        if (!File.Exists(localPath)) throw new FileNotFoundException("本地文件不存在", localPath);
        var ext = Path.GetExtension(localPath).ToLowerInvariant();
        if (ext == ".txt")
        {
            var (text, _) = ReadTxtTextCached(localPath, book.charset);
            if (chapter.start.HasValue && chapter.end.HasValue)
            {
                var s = (int)Math.Clamp(chapter.start.Value, 0, text.Length);
                var e = (int)Math.Clamp(chapter.end.Value, s, text.Length);
                var raw = text[s..e];
                // 去掉首行标题
                var nl = raw.IndexOf('\n');
                if (nl >= 0)
                {
                    var firstLine = raw[..nl].Trim();
                    if (firstLine.Length > 0 && (firstLine == chapter.title || firstLine.StartsWith(chapter.title))) raw = raw[(nl + 1)..];
                }
                return raw.Trim('\n');
            }
            // 无偏移量的目录（旧缓存/单章）：整文返回
            return text;
        }
        else
        {
            // EPUB: url = epub:{index}
            var idx = 0;
            if (chapter.url.StartsWith("epub:")) int.TryParse(chapter.url[5..], out idx);
            var cacheDir = _store.GetBookCacheDir(book.bookUrl);
            var contentPath = Path.Combine(cacheDir, "epub", idx + ".txt");
            if (!File.Exists(contentPath))
            {
                // 重新解包提取
                GetToc(book);
            }
            if (!File.Exists(contentPath)) throw new FileNotFoundException("章节缓存缺失，请刷新目录");
            return File.ReadAllText(contentPath, Encoding.UTF8);
        }
    }

    private (string text, string encName) ReadTxtTextCached(string path, string? charsetHint)
    {
        var (text, enc) = ReadTxtText(path, charsetHint);
        return (text, enc);
    }
}
