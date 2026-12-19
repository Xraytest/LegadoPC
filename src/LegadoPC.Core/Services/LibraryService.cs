using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Storage;
using Newtonsoft.Json;

namespace LegadoPC.Core.Services;

/// <summary>书架与阅读内容调度：本地/网络书籍的统一入口。</summary>
public sealed class LibraryService
{
    private readonly DataStore _store;
    private readonly RuleRuntime _runtime;
    private readonly WebBookService _web;
    private readonly LocalBookService _local;

    public LibraryService(DataStore store, RuleRuntime runtime)
    {
        _store = store;
        _runtime = runtime;
        _web = new WebBookService(runtime);
        _local = new LocalBookService(store);
    }

    public DataStore Store => _store;
    public WebBookService Web => _web;
    public LocalBookService Local => _local;

    // ------------------------------------------------------------------ 书架

    public Book AddFromSearchBook(SearchBook sb)
    {
        var existing = _store.GetBook(sb.bookUrl);
        if (existing != null) return existing;
        var book = new Book
        {
            bookUrl = sb.bookUrl,
            name = sb.name,
            author = sb.author,
            kind = sb.kind,
            coverUrl = sb.coverUrl,
            intro = sb.intro,
            latestChapterTitle = sb.latestChapterTitle,
            origin = sb.origin,
            originName = sb.originName,
            originOrder = sb.originOrder,
            type = sb.type,
            totalChapterNum = 0,
            durChapterIndex = 0,
            durChapterPos = 0,
            latestChapterTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            lastCheckTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            canUpdate = true,
        };
        book.variable = new Dictionary<string, string>(sb.variable);
        _store.UpsertBook(book);
        return book;
    }

    public void RemoveFromShelf(Book book)
    {
        _store.RemoveBook(book.bookUrl);
        try
        {
            var tocPath = Path.Combine(_store.GetBookCacheDir(book.bookUrl), "toc.json");
            if (File.Exists(tocPath)) File.Delete(tocPath);
        }
        catch { }
    }

    public BookSource? FindSource(Book book)
    {
        return _store.Sources.FirstOrDefault(s => s.bookSourceUrl == book.origin);
    }

    public bool IsSourceAvailable(Book book) => book.isLocal || FindSource(book) != null;

    // ------------------------------------------------------------------ 目录

    private string TocPath(Book book) => Path.Combine(_store.GetBookCacheDir(book.bookUrl), "toc.json");

    public List<BookChapter>? LoadCachedToc(Book book)
    {
        var path = TocPath(book);
        if (!File.Exists(path)) return null;
        try
        {
            var list = JsonConvert.DeserializeObject<List<BookChapter>>(File.ReadAllText(path));
            if (list != null && list.Count > 0)
            {
                for (var i = 0; i < list.Count; i++) { list[i].index = i; list[i].bookUrl = book.bookUrl; }
                return list;
            }
        }
        catch { }
        return null;
    }

    public void SaveToc(Book book, List<BookChapter> toc)
    {
        var dir = _store.GetBookCacheDir(book.bookUrl);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "toc.json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonConvert.SerializeObject(toc, Formatting.None));
        File.Move(tmp, path, true);
    }

    private void ClearChapterContents(Book book)
    {
        var dir = _store.GetBookCacheDir(book.bookUrl);
        if (!Directory.Exists(dir)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.txt"))
            {
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    /// <summary>获取目录（网络书优先缓存；forceRefresh=true 强制重新拉取）。</summary>
    public async Task<List<BookChapter>> GetTocAsync(Book book, bool forceRefresh = false, CancellationToken ct = default)
    {
        if (book.isLocal)
        {
            var toc = _local.GetToc(book);
            book.totalChapterNum = toc.Count;
            if (toc.Count > 0)
            {
                if (book.durChapterIndex >= toc.Count) book.durChapterIndex = toc.Count - 1;
                book.durChapterTitle = toc[book.durChapterIndex].title;
                book.latestChapterTitle = toc[^1].title;
            }
            return toc;
        }
        if (!forceRefresh)
        {
            var cached = LoadCachedToc(book);
            if (cached != null && cached.Count > 0)
            {
                if (book.totalChapterNum != cached.Count)
                {
                    book.totalChapterNum = cached.Count;
                    _store.UpsertBook(book);
                }
                return cached;
            }
        }
        var source = FindSource(book) ?? throw new WebBookException("书源不存在或已被删除");
        if (string.IsNullOrEmpty(book.tocUrl) && string.IsNullOrEmpty(book.tocHtml))
        {
            // 新加入书架的书籍：先解析详情页以获得目录地址
            await _web.GetBookInfoAsync(source, book, false, ct).ConfigureAwait(false);
        }
        var fetched = await _web.GetChapterListAsync(source, book, ct).ConfigureAwait(false);
        // 目录变化时清除旧章节缓存
        ClearChapterContents(book);
        for (var i = 0; i < fetched.Count; i++) fetched[i].index = i;
        if (fetched.Count > 0)
        {
            if (book.durChapterIndex >= fetched.Count) book.durChapterIndex = 0;
            book.durChapterTitle = fetched[book.durChapterIndex].title;
            book.latestChapterTitle = fetched[^1].title;
        }
        book.totalChapterNum = fetched.Count;
        _store.UpsertBook(book);
        SaveToc(book, fetched);
        return fetched;
    }

    // ------------------------------------------------------------------ 正文

    /// <summary>获取原始正文（不含全局替换净化）：带本地/网络缓存。</summary>
    public async Task<string> GetRawContentAsync(Book book, BookChapter chapter, IReadOnlyList<BookChapter>? toc = null, CancellationToken ct = default)
    {
        if (book.isLocal)
        {
            return _local.GetContent(book, chapter);
        }
        var cached = _store.GetCachedChapterContent(book.bookUrl, chapter.index);
        if (cached != null) return cached;
        var source = FindSource(book) ?? throw new WebBookException("书源不存在或已被删除");
        var nextChapterUrl = toc != null && chapter.index + 1 < toc.Count ? toc[chapter.index + 1].getAbsoluteURL() : null;
        var content = await _web.GetContentAsync(source, book, chapter, nextChapterUrl, ct).ConfigureAwait(false);
        _store.SaveChapterContent(book.bookUrl, chapter.index, content);
        return content;
    }

    /// <summary>获取用于阅读器展示的正文（应用替换净化、简繁转换、分页段落）。</summary>
    public async Task<ReadContentFormatter.FormatResult> GetReadContentAsync(Book book, BookChapter chapter, IReadOnlyList<BookChapter>? toc = null, CancellationToken ct = default)
    {
        var raw = await GetRawContentAsync(book, chapter, toc, ct).ConfigureAwait(false);
        return ReadContentFormatter.Format(book, chapter, raw, _store, _store.Settings);
    }

    // ------------------------------------------------------------------ 详情/换源

    public async Task RefreshBookInfoAsync(Book book, bool canReName = false, CancellationToken ct = default)
    {
        if (book.isLocal) throw new WebBookException("本地书籍不支持刷新详情");
        var source = FindSource(book) ?? throw new WebBookException("书源不存在或已被删除");
        await _web.GetBookInfoAsync(source, book, canReName, ct).ConfigureAwait(false);
        _store.UpsertBook(book);
    }

    /// <summary>换源：将书架书籍切换到候选来源，随后需重新获取详情与目录。</summary>
    public void SwitchSource(Book book, SearchBook candidate)
    {
        if (string.IsNullOrEmpty(candidate.origin)) throw new InvalidOperationException("候选来源缺少书源地址");
        book.bookUrl = candidate.bookUrl;
        book.origin = candidate.origin;
        book.originName = candidate.originName;
        book.originOrder = candidate.originOrder;
        book.type = candidate.type;
        book.totalChapterNum = 0;
        book.latestChapterTitle = candidate.latestChapterTitle;
        book.durChapterIndex = 0;
        book.durChapterPos = 0;
        book.durChapterTitle = null;
        book.infoHtml = null;
        book.tocHtml = null;
        book.tocUrl = null;
        _store.UpsertBook(book);
    }

    // ------------------------------------------------------------------ 离线缓存

    /// <summary>下载章节缓存（网络书）。返回成功缓存的章节数。</summary>
    public async Task<int> CacheChaptersAsync(Book book, IReadOnlyList<BookChapter> toc, int startIndex, int count, CancellationToken ct = default, Action<int>? onProgress = null)
    {
        if (book.isLocal) return 0;
        var done = 0;
        var end = Math.Min(toc.Count, startIndex + count);
        for (var i = Math.Max(0, startIndex); i < end; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (_store.HasCachedChapter(book.bookUrl, toc[i].index))
            {
                done++;
                onProgress?.Invoke(done);
                continue;
            }
            try
            {
                await GetRawContentAsync(book, toc[i], toc, ct).ConfigureAwait(false);
                done++;
                onProgress?.Invoke(done);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _runtime.Log($"缓存章节 {toc[i].title} 失败: {ex.Message}");
                break;
            }
        }
        return done;
    }

    public bool IsChapterCached(Book book, int index) => book.isLocal || _store.HasCachedChapter(book.bookUrl, index);
}
