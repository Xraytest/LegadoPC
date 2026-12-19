using System.Text.RegularExpressions;
using LegadoPC.Core.Http;
using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LegadoPC.Core.Services;

public sealed class ExploreKind
{
    public string title { get; set; } = "";
    public string? url { get; set; }
}

public sealed class SearchSourceResult
{
    public List<SearchBook> books { get; set; } = new();
    public string? error { get; set; }
    public bool cancelled { get; set; }
}

public sealed class WebBookException(string message) : Exception(message);

/// <summary>网络书籍流程：搜索、发现、详情、目录、正文（对齐 Legado WebBook/BookList/BookInfo/BookChapterList/BookContent）。</summary>
public sealed class WebBookService
{
    private readonly RuleRuntime _runtime;
    public WebBookService(RuleRuntime runtime) { _runtime = runtime; }

    // ------------------------------------------------------------------ 搜索

    public async Task<SearchSourceResult> SearchBookAsync(BookSource source, string key, int page = 1, CancellationToken ct = default)
    {
        var output = new SearchSourceResult();
        try
        {
            if (string.IsNullOrWhiteSpace(source.searchUrl))
            {
                output.error = "搜索 URL 为空";
                return output;
            }
            ct.ThrowIfCancellationRequested();
            var analyzeUrl = new AnalyzeUrl(source.searchUrl, key: key, page: page, baseUrl: source.bookSourceUrl, source: source, runtime: _runtime, timeoutMs: _runtime.Http.DefaultTimeoutMs);
            analyzeUrl.Analyze();
            var res = await analyzeUrl.FetchAsync(ct).ConfigureAwait(false);
            if (res.error != null) throw new WebBookException(res.error);
            if (res.statusCode >= 400) throw new WebBookException($"HTTP {res.statusCode}");
            ct.ThrowIfCancellationRequested();
            var body = res.body;
            body = RunLoginCheck(source, body);
            output.books = AnalyzeBookList(source, analyzeUrl, res.url, body, isSearch: true, isRedirect: res.isRedirect, ct);
            return output;
        }
        catch (OperationCanceledException)
        {
            output.cancelled = true;
            return output;
        }
        catch (Exception ex)
        {
            output.error = ex.Message;
            return output;
        }
    }

    private string RunLoginCheck(BookSource source, string body)
    {
        if (string.IsNullOrWhiteSpace(source.loginCheckJs)) return body;
        try
        {
            var rule = new AnalyzeRule(_runtime, source);
            rule.SetContent(body);
            var r = rule.EvalJS(source.loginCheckJs!, body);
            if (r is string s && s.Length > 0) return s;
        }
        catch (Exception ex)
        {
            _runtime.Log("loginCheckJs: " + ex.Message);
        }
        return body;
    }

    // ------------------------------------------------------------------ 发现

    public List<ExploreKind> GetExploreKinds(BookSource source)
    {
        var kinds = new List<ExploreKind>();
        var exploreUrl = source.exploreUrl;
        if (string.IsNullOrWhiteSpace(exploreUrl)) return kinds;
        try
        {
            var ruleStr = exploreUrl;
            if (exploreUrl.StartsWith("<js>", StringComparison.OrdinalIgnoreCase) || exploreUrl.StartsWith("@js:", StringComparison.OrdinalIgnoreCase))
            {
                var cacheKey = "exploreKinds:" + source.bookSourceUrl;
                var cached = _runtime.Cache.get(cacheKey);
                if (string.IsNullOrEmpty(cached))
                {
                    var jsStr = exploreUrl.StartsWith("@")
                        ? exploreUrl[4..]
                        : exploreUrl[4..Math.Max(4, exploreUrl.LastIndexOf('<'))];
                    var eval = JsRunner.Evaluate(jsStr, new JsRunContext
                    {
                        runtime = _runtime,
                        source = source,
                        baseUrl = source.bookSourceUrl,
                        getVar = k => "",
                        putVar = (k, v) => { }
                    });
                    cached = eval switch
                    {
                        null => "",
                        string s => s,
                        JToken jt => jt is JValue jv ? JsonPathEngine.ToText(jv) : jt.ToString(Formatting.None),
                        double d when d % 1 == 0 => d.ToString("0"),
                        _ => JsJavaHelper.ToStr(eval)
                    };
                    cached = cached.Trim();
                    if (cached.Length > 0) _runtime.Cache.put(cacheKey, cached);
                }
                ruleStr = cached;
            }
            if (string.IsNullOrWhiteSpace(ruleStr)) return kinds;
            var trimmed = ruleStr.Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                try
                {
                    var arr = JArray.Parse(trimmed);
                    foreach (var item in arr)
                    {
                        if (item is JObject jo)
                        {
                            var k = new ExploreKind
                            {
                                title = jo["title"]?.ToString() ?? jo["name"]?.ToString() ?? "",
                                url = jo["url"]?.ToString()
                            };
                            if (k.title.Length > 0) kinds.Add(k);
                        }
                        else if (item.Type == JTokenType.String)
                        {
                            var s = item.ToString();
                            var parts = s.Split("::", 2);
                            kinds.Add(new ExploreKind { title = parts[0].Trim(), url = parts.Length > 1 ? parts[1].Trim() : null });
                        }
                    }
                    if (kinds.Count > 0) return kinds;
                }
                catch
                {
                    // 继续按 :: 解析
                }
            }
            foreach (var kindStr in Regex.Split(ruleStr, @"(&&|\n)+"))
            {
                if (string.IsNullOrWhiteSpace(kindStr)) continue;
                var kindCfg = kindStr.Split("::", 2);
                kinds.Add(new ExploreKind { title = kindCfg[0].Trim(), url = kindCfg.Length > 1 ? kindCfg[1].Trim() : null });
            }
        }
        catch (Exception ex)
        {
            kinds.Add(new ExploreKind { title = "ERROR:" + ex.Message, url = null });
        }
        return kinds;
    }

    public async Task<SearchSourceResult> ExploreBookAsync(BookSource source, string url, int page = 1, CancellationToken ct = default)
    {
        var output = new SearchSourceResult();
        try
        {
            ct.ThrowIfCancellationRequested();
            var analyzeUrl = new AnalyzeUrl(url, page: page, baseUrl: source.bookSourceUrl, source: source, runtime: _runtime, timeoutMs: _runtime.Http.DefaultTimeoutMs);
            analyzeUrl.Analyze();
            var res = await analyzeUrl.FetchAsync(ct).ConfigureAwait(false);
            if (res.error != null) throw new WebBookException(res.error);
            if (res.statusCode >= 400) throw new WebBookException($"HTTP {res.statusCode}");
            ct.ThrowIfCancellationRequested();
            var body = RunLoginCheck(source, res.body);
            output.books = AnalyzeBookList(source, analyzeUrl, res.url, body, isSearch: false, isRedirect: res.isRedirect, ct);
            return output;
        }
        catch (OperationCanceledException)
        {
            output.cancelled = true;
            return output;
        }
        catch (Exception ex)
        {
            output.error = ex.Message;
            return output;
        }
    }

    // ------------------------------------------------------------------ 书籍列表解析

    private List<SearchBook> AnalyzeBookList(BookSource source, AnalyzeUrl analyzeUrl, string baseUrl, string body, bool isSearch, bool isRedirect, CancellationToken ct)
    {
        var bookList = new List<SearchBook>();
        var analyzeRule = new AnalyzeRule(_runtime, source);
        analyzeRule.SetContent(body, baseUrl);
        analyzeRule.SetRedirectUrl(baseUrl);

        bool isDetailPage = false;
        if (isSearch && !string.IsNullOrWhiteSpace(source.bookUrlPattern))
        {
            try
            {
                if (Regex.IsMatch(baseUrl, source.bookUrlPattern)) isDetailPage = true;
            }
            catch { }
        }

        BookListRuleBase bookListRule;
        if (isSearch) bookListRule = source.GetSearchRule();
        else
        {
            var exploreRule = source.GetExploreRule();
            bookListRule = string.IsNullOrWhiteSpace(exploreRule.bookList) ? source.GetSearchRule() : exploreRule;
        }

        if (isDetailPage)
        {
            var sb = GetInfoItem(source, analyzeRule, analyzeUrl, body, baseUrl, isRedirect, isSearch: false);
            if (sb != null) { sb.infoHtml = body; bookList.Add(sb); }
            return bookList;
        }

        var ruleList = bookListRule.bookList ?? "";
        var reverse = false;
        if (ruleList.StartsWith('-')) { reverse = true; ruleList = ruleList[1..]; }
        else if (ruleList.StartsWith('+')) { ruleList = ruleList[1..]; }

        List<object> collections;
        try
        {
            collections = analyzeRule.GetElements(ruleList);
        }
        catch (Exception ex)
        {
            _runtime.Log("列表规则出错: " + ex.Message);
            collections = new List<object>();
        }
        ct.ThrowIfCancellationRequested();

        if (collections.Count == 0 && string.IsNullOrWhiteSpace(source.bookUrlPattern))
        {
            var sb = GetInfoItem(source, analyzeRule, analyzeUrl, body, baseUrl, isRedirect, isSearch: false);
            if (sb != null) { sb.infoHtml = body; bookList.Add(sb); }
            return bookList;
        }

        foreach (var item in collections)
        {
            ct.ThrowIfCancellationRequested();
            var sb = GetSearchItem(source, analyzeRule, item, baseUrl, bookListRule);
            if (sb != null)
            {
                if (baseUrl == sb.bookUrl) sb.infoHtml = body;
                bookList.Add(sb);
            }
        }

        // 去重
        var seen = new HashSet<string>();
        var deduped = new List<SearchBook>();
        foreach (var b in bookList)
        {
            var key = b.bookUrl + "\u0001" + b.name + "\u0001" + b.author;
            if (seen.Add(key)) deduped.Add(b);
        }
        bookList = deduped;
        if (reverse) bookList.Reverse();
        return bookList;
    }

    private SearchBook? GetInfoItem(BookSource source, AnalyzeRule analyzeRule, AnalyzeUrl analyzeUrl, string body, string baseUrl, bool isRedirect, bool isSearch)
    {
        var sb = new SearchBook();
        sb.origin = source.bookSourceUrl;
        sb.originName = source.bookSourceName;
        sb.originOrder = source.customOrder;
        sb.type = source.getBookType();
        sb.bookUrl = isRedirect ? baseUrl : ResolveDetailUrl(analyzeUrl, baseUrl);
        var rule = source.GetBookInfoRule();
        TryField(() => sb.name = BookTextUtils.FormatBookName(analyzeRule.GetString(rule.name)));
        TryField(() => sb.author = BookTextUtils.FormatBookAuthor(analyzeRule.GetString(rule.author)));
        TryField(() => sb.intro = HtmlFormatter.Format(analyzeRule.GetString(rule.intro)));
        TryField(() => sb.kind = analyzeRule.GetStringList(rule.kind)?.Aggregate("", (a, b) => a.Length == 0 ? b : a + "," + b));
        TryField(() => sb.latestChapterTitle = analyzeRule.GetString(rule.lastChapter));
        TryField(() => sb.wordCount = analyzeRule.GetString(rule.wordCount));
        TryField(() =>
        {
            var cover = analyzeRule.GetString(rule.coverUrl);
            if (!string.IsNullOrEmpty(cover)) sb.coverUrl = UrlUtils.GetAbsoluteURL(baseUrl, cover);
        });
        if (string.IsNullOrWhiteSpace(sb.name)) return null;
        return sb;
    }

    private static string ResolveDetailUrl(AnalyzeUrl analyzeUrl, string baseUrl)
    {
        try
        {
            // 优先使用重定向后的 baseUrl（Legado：非重定向时使用 analyzeUrl 的最终 url）
            return string.IsNullOrEmpty(baseUrl) ? analyzeUrl.url : baseUrl;
        }
        catch { return baseUrl; }
    }

    private SearchBook? GetSearchItem(BookSource source, AnalyzeRule analyzeRule, object item, string baseUrl, BookListRuleBase rules)
    {
        var sb = new SearchBook();
        sb.type = source.getBookType();
        sb.origin = source.bookSourceUrl;
        sb.originName = source.bookSourceName;
        sb.originOrder = source.customOrder;
        analyzeRule.SetContent(item);

        TryField(() => sb.name = BookTextUtils.FormatBookName(analyzeRule.GetString(rules.name)));
        if (string.IsNullOrEmpty(sb.name)) return null;
        TryField(() => sb.author = BookTextUtils.FormatBookAuthor(analyzeRule.GetString(rules.author)));
        TryField(() => sb.kind = analyzeRule.GetStringList(rules.kind)?.Aggregate("", (a, b) => a.Length == 0 ? b : a + "," + b));
        TryField(() => sb.wordCount = BookTextUtils.FormatWordCount(analyzeRule.GetString(rules.wordCount)));
        TryField(() => sb.latestChapterTitle = analyzeRule.GetString(rules.lastChapter));
        TryField(() => sb.intro = HtmlFormatter.Format(analyzeRule.GetString(rules.intro)));
        TryField(() =>
        {
            var cover = analyzeRule.GetString(rules.coverUrl);
            if (!string.IsNullOrEmpty(cover)) sb.coverUrl = UrlUtils.GetAbsoluteURL(baseUrl, cover);
        });
        TryField(() =>
        {
            sb.bookUrl = analyzeRule.GetString(rules.bookUrl, isUrl: true);
            if (string.IsNullOrEmpty(sb.bookUrl)) sb.bookUrl = baseUrl;
        });
        return sb;
    }

    private void TryField(Action action)
    {
        try { action(); }
        catch (Exception ex) { _runtime.Log("字段解析出错: " + ex.Message); }
    }

    // ------------------------------------------------------------------ 书籍详情

    public async Task<Book> GetBookInfoAsync(BookSource source, Book book, bool canReName = true, CancellationToken ct = default)
    {
        try
        {
            book.type = source.getBookType();
            if (!string.IsNullOrEmpty(source.bookSourceUrl) && book.origin == source.bookSourceUrl)
            {
                // 保持来源信息
                book.originName = source.bookSourceName;
                book.originOrder = source.customOrder;
            }
            string body, baseUrl;
            if (!string.IsNullOrEmpty(book.infoHtml))
            {
                body = book.infoHtml!;
                baseUrl = book.bookUrl;
                ct.ThrowIfCancellationRequested();
            }
            else
            {
                var analyzeUrl = new AnalyzeUrl(book.bookUrl, baseUrl: source.bookSourceUrl, source: source, book: book, runtime: _runtime, timeoutMs: _runtime.Http.DefaultTimeoutMs);
                analyzeUrl.Analyze();
                var res = await analyzeUrl.FetchAsync(ct).ConfigureAwait(false);
                if (res.error != null) throw new WebBookException(res.error);
                if (res.statusCode >= 400) throw new WebBookException($"HTTP {res.statusCode}");
                body = RunLoginCheck(source, res.body);
                baseUrl = res.url;
            }
            var analyzeRule = new AnalyzeRule(_runtime, source, book);
            analyzeRule.SetContent(body, baseUrl);
            analyzeRule.SetRedirectUrl(baseUrl);
            var rule = source.GetBookInfoRule();
            if (!string.IsNullOrWhiteSpace(rule.init))
            {
                var initEl = analyzeRule.GetElement(rule.init!);
                if (initEl != null) analyzeRule.SetContent(initEl);
            }
            var mCanReName = canReName && !string.IsNullOrWhiteSpace(rule.canReName);
            TryField(() =>
            {
                var name = BookTextUtils.FormatBookName(analyzeRule.GetString(rule.name));
                if (name.Length > 0 && (mCanReName || string.IsNullOrEmpty(book.name))) book.name = name;
            });
            TryField(() =>
            {
                var author = BookTextUtils.FormatBookAuthor(analyzeRule.GetString(rule.author));
                if (author.Length > 0 && (mCanReName || string.IsNullOrEmpty(book.author))) book.author = author;
            });
            TryField(() =>
            {
                var kind = analyzeRule.GetStringList(rule.kind)?.Aggregate("", (a, b) => a.Length == 0 ? b : a + "," + b);
                if (!string.IsNullOrEmpty(kind)) book.kind = kind;
            });
            TryField(() => book.wordCount = BookTextUtils.FormatWordCount(analyzeRule.GetString(rule.wordCount)));
            TryField(() =>
            {
                var lc = analyzeRule.GetString(rule.lastChapter);
                if (!string.IsNullOrEmpty(lc)) book.latestChapterTitle = lc;
            });
            TryField(() =>
            {
                var intro = HtmlFormatter.Format(analyzeRule.GetString(rule.intro));
                if (!string.IsNullOrEmpty(intro)) book.intro = intro;
            });
            TryField(() =>
            {
                var cover = analyzeRule.GetString(rule.coverUrl);
                if (!string.IsNullOrEmpty(cover)) book.coverUrl = UrlUtils.GetAbsoluteURL(baseUrl, cover);
            });
            TryField(() =>
            {
                book.tocUrl = analyzeRule.GetString(rule.tocUrl, isUrl: true);
                if (string.IsNullOrEmpty(book.tocUrl)) book.tocUrl = baseUrl;
                if (book.tocUrl == baseUrl) book.tocHtml = body;
            });
            return book;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new WebBookException("获取详情失败：" + ex.Message);
        }
    }

    // ------------------------------------------------------------------ 目录

    public async Task<List<BookChapter>> GetChapterListAsync(BookSource source, Book book, CancellationToken ct = default)
    {
        try
        {
            var tocUrl = string.IsNullOrEmpty(book.tocUrl) ? book.bookUrl : book.tocUrl!;
            string body, baseUrl, redirectUrl;
            if (!string.IsNullOrEmpty(book.tocHtml) && book.tocUrl == book.bookUrl)
            {
                body = book.tocHtml!;
                baseUrl = tocUrl;
                redirectUrl = tocUrl;
            }
            else
            {
                var au = new AnalyzeUrl(tocUrl, baseUrl: source.bookSourceUrl, source: source, book: book, runtime: _runtime, timeoutMs: _runtime.Http.DefaultTimeoutMs);
                au.Analyze();
                var res = await au.FetchAsync(ct).ConfigureAwait(false);
                if (res.error != null) throw new WebBookException(res.error);
                if (res.statusCode >= 400) throw new WebBookException($"HTTP {res.statusCode}");
                body = RunLoginCheck(source, res.body);
                baseUrl = res.url;
                redirectUrl = res.url;
            }
            var tocRule = source.GetTocRule();
            var nextUrlList = new List<string> { redirectUrl };
            var reverse = false;
            var listRule = tocRule.chapterList ?? "";
            if (listRule.StartsWith('-')) { reverse = true; listRule = listRule[1..]; }
            else if (listRule.StartsWith('+')) { listRule = listRule[1..]; }

            var chapterList = new List<BookChapter>();
            var first = AnalyzeChapterList(source, book, baseUrl, redirectUrl, body, tocRule, listRule, ct);
            chapterList.AddRange(first.Chapters);
            var nextUrls = first.NextUrls;

            if (nextUrls.Count == 1)
            {
                var nextUrl = nextUrls[0];
                while (!string.IsNullOrEmpty(nextUrl) && !nextUrlList.Contains(nextUrl))
                {
                    ct.ThrowIfCancellationRequested();
                    nextUrlList.Add(nextUrl);
                    var au = new AnalyzeUrl(nextUrl, source: source, book: book, runtime: _runtime, timeoutMs: _runtime.Http.DefaultTimeoutMs);
                    au.Analyze();
                    var res = await au.FetchAsync(ct).ConfigureAwait(false);
                    if (res.error != null || string.IsNullOrEmpty(res.body)) break;
                    var data = AnalyzeChapterList(source, book, nextUrl, res.url, res.body, tocRule, listRule, ct);
                    nextUrl = data.NextUrls.FirstOrDefault() ?? "";
                    chapterList.AddRange(data.Chapters);
                }
            }
            else if (nextUrls.Count > 1)
            {
                var tasks = nextUrls.Select(async urlStr =>
                {
                    var au = new AnalyzeUrl(urlStr, source: source, book: book, runtime: _runtime, timeoutMs: _runtime.Http.DefaultTimeoutMs);
                    au.Analyze();
                    var res = await au.FetchAsync(ct).ConfigureAwait(false);
                    if (res.error != null || string.IsNullOrEmpty(res.body)) return new List<BookChapter>();
                    return AnalyzeChapterList(source, book, urlStr, res.url, res.body!, tocRule, listRule, ct, getNextUrl: false).Chapters;
                }).ToList();
                var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                foreach (var r in results) chapterList.AddRange(r);
            }

            if (chapterList.Count == 0) throw new WebBookException("目录为空");

            if (!reverse) chapterList.Reverse();
            // 去重
            var seen = new HashSet<string>();
            var list = new List<BookChapter>();
            foreach (var c in chapterList)
            {
                var key = c.url + "\u0001" + c.title + "\u0001" + c.baseUrl;
                if (seen.Add(key)) list.Add(c);
            }
            if (!book.reverseToc) list.Reverse();
            for (var i = 0; i < list.Count; i++) list[i].index = i;

            // formatJs
            if (!string.IsNullOrWhiteSpace(tocRule.formatJs))
            {
                for (var i = 0; i < list.Count; i++)
                {
                    var chapter = list[i];
                    var ctx = new JsRunContext
                    {
                        runtime = _runtime,
                        source = source,
                        book = book,
                        chapter = chapter,
                        title = chapter.title,
                        baseUrl = baseUrl,
                        extra = new Dictionary<string, object?> { ["index"] = (double)(i + 1), ["gInt"] = 0d, ["chapter"] = chapter, ["title"] = chapter.title }
                    };
                    try
                    {
                        var r = JsRunner.Evaluate(tocRule.formatJs, ctx);
                        var s = r == null ? null : JsJavaHelper.ToStr(r);
                        if (!string.IsNullOrEmpty(s)) chapter.title = s;
                    }
                    catch (Exception ex) { _runtime.Log("格式化标题出错: " + ex.Message); }
                }
            }

            book.totalChapterNum = list.Count;
            book.lastCheckTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            book.latestChapterTitle = list.Count > 0 ? list[^1].title : book.latestChapterTitle;
            if (book.durChapterIndex >= list.Count) book.durChapterIndex = Math.Max(0, list.Count - 1);
            book.durChapterTitle = list.Count > 0 ? list[Math.Min(book.durChapterIndex, list.Count - 1)].title : "";
            return list;
        }
        catch (OperationCanceledException) { throw; }
        catch (WebBookException) { throw; }
        catch (Exception ex)
        {
            throw new WebBookException("获取目录失败：" + ex.Message);
        }
    }

    private sealed class ChapterPageResult
    {
        public List<BookChapter> Chapters { get; } = new();
        public List<string> NextUrls { get; } = new();
    }

    private ChapterPageResult AnalyzeChapterList(BookSource source, Book book, string baseUrl, string redirectUrl, string body, TocRule tocRule, string listRule, CancellationToken ct, bool getNextUrl = true)
    {
        var result = new ChapterPageResult();
        var analyzeRule = new AnalyzeRule(_runtime, source, book);
        analyzeRule.SetContent(body, baseUrl);
        analyzeRule.SetRedirectUrl(redirectUrl);
        var elements = analyzeRule.GetElements(listRule);
        if (getNextUrl && !string.IsNullOrWhiteSpace(tocRule.nextTocUrl))
        {
            var nextList = analyzeRule.GetStringList(tocRule.nextTocUrl, isUrl: true);
            if (nextList != null)
            {
                foreach (var item in nextList)
                    if (item != redirectUrl) result.NextUrls.Add(item);
            }
        }
        if (elements.Count == 0) return result;

        var chapters = result.Chapters;
        var seen = new HashSet<string>();
        for (var index = 0; index < elements.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var item = elements[index];
            analyzeRule.SetContent(item);
            var chapter = new BookChapter { bookUrl = book.bookUrl, baseUrl = redirectUrl };
            analyzeRule.SetChapter(chapter);
            TryField(() => chapter.title = analyzeRule.GetString(tocRule.chapterName));
            TryField(() => chapter.url = analyzeRule.GetString(tocRule.chapterUrl));
            TryField(() => chapter.tag = analyzeRule.GetString(tocRule.updateTime));
            string isVolume = "";
            TryField(() => isVolume = analyzeRule.GetString(tocRule.isVolume));
            chapter.isVolume = BookTextUtils.IsTrue(isVolume);
            if (string.IsNullOrEmpty(chapter.url))
            {
                chapter.url = chapter.isVolume ? chapter.title + index : baseUrl;
            }
            if (chapter.title.Length == 0) continue;
            TryField(() => chapter.isVip = BookTextUtils.IsTrue(analyzeRule.GetString(tocRule.isVip)));
            TryField(() => chapter.isPay = BookTextUtils.IsTrue(analyzeRule.GetString(tocRule.isPay)));
            var key = chapter.url + "\u0001" + chapter.title + "\u0001" + chapter.baseUrl;
            if (seen.Add(key)) chapters.Add(chapter);
        }
        return result;
    }

    // ------------------------------------------------------------------ 正文

    public async Task<string> GetContentAsync(BookSource source, Book book, BookChapter chapter, string? nextChapterUrl = null, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var chapterUrl = chapter.getAbsoluteURL();
            var au = new AnalyzeUrl(chapterUrl, source: source, book: book, chapter: chapter, runtime: _runtime, timeoutMs: _runtime.Http.DefaultTimeoutMs);
            au.Analyze();
            var res = await au.FetchAsync(ct).ConfigureAwait(false);
            if (res.error != null) throw new WebBookException(res.error);
            if (res.statusCode >= 400) throw new WebBookException($"HTTP {res.statusCode}");
            var body = RunLoginCheck(source, res.body);
            return await AnalyzeContentFlowAsync(source, book, chapter, chapterUrl, res.url, body, nextChapterUrl, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (WebBookException) { throw; }
        catch (Exception ex)
        {
            throw new WebBookException("获取正文失败：" + ex.Message);
        }
    }

    private sealed class ContentPageResult
    {
        public string Content { get; set; } = "";
        public List<string> NextUrls { get; } = new();
    }

    private async Task<string> AnalyzeContentFlowAsync(BookSource source, Book book, BookChapter chapter, string baseUrl, string redirectUrl, string body, string? nextChapterUrl, CancellationToken ct)
    {
        var contentRule = source.GetContentRule();
        var contentList = new List<string>();

        // 正文标题规则
        if (!string.IsNullOrWhiteSpace(contentRule.title))
        {
            try
            {
                var titleRule = new AnalyzeRule(_runtime, source, book, chapter);
                titleRule.SetContent(body, baseUrl);
                titleRule.SetRedirectUrl(redirectUrl);
                var title = titleRule.GetString(contentRule.title);
                if (!string.IsNullOrWhiteSpace(title))
                {
                    chapter.title = title;
                }
            }
            catch (Exception ex) { _runtime.Log("获取正文标题出错: " + ex.Message); }
        }

        var first = AnalyzeContentPage(source, book, baseUrl, redirectUrl, body, contentRule, chapter, nextChapterUrl, ct);
        contentList.Add(first.Content);
        var nextUrlList = new List<string> { redirectUrl };

        if (first.NextUrls.Count == 1)
        {
            var nextUrl = first.NextUrls[0];
            while (!string.IsNullOrEmpty(nextUrl) && !nextUrlList.Contains(nextUrl))
            {
                ct.ThrowIfCancellationRequested();
                if (!string.IsNullOrEmpty(nextChapterUrl) &&
                    UrlUtils.GetAbsoluteURL(redirectUrl, nextUrl) == UrlUtils.GetAbsoluteURL(redirectUrl, nextChapterUrl))
                    break;
                nextUrlList.Add(nextUrl);
                try
                {
                    var au = new AnalyzeUrl(nextUrl, source: source, book: book, runtime: _runtime, timeoutMs: _runtime.Http.DefaultTimeoutMs);
                    au.Analyze();
                    var res = await au.FetchAsync(ct).ConfigureAwait(false);
                    if (res.error != null || string.IsNullOrEmpty(res.body)) break;
                    var page = AnalyzeContentPage(source, book, nextUrl, res.url, res.body, contentRule, chapter, nextChapterUrl, ct, getNextPageUrl: true);
                    nextUrl = page.NextUrls.FirstOrDefault() ?? "";
                    contentList.Add(page.Content);
                }
                catch (OperationCanceledException) { throw; }
                catch { break; }
            }
        }
        else if (first.NextUrls.Count > 1)
        {
            var tasks = first.NextUrls.Select(async pageUrl =>
            {
                try
                {
                    var au = new AnalyzeUrl(pageUrl, source: source, book: book, runtime: _runtime, timeoutMs: _runtime.Http.DefaultTimeoutMs);
                    au.Analyze();
                    var res = await au.FetchAsync(ct).ConfigureAwait(false);
                    if (res.error != null || res.body == null) return "";
                    return AnalyzeContentPage(source, book, pageUrl, res.url, res.body, contentRule, chapter, nextChapterUrl, ct, getNextPageUrl: false).Content;
                }
                catch (OperationCanceledException) { throw; }
                catch { return ""; }
            }).ToList();
            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            contentList.AddRange(results);
        }

        var contentStr = string.Join("\n", contentList);
        // 全文替换规则（contentRule.replaceRegex）
        if (!string.IsNullOrWhiteSpace(contentRule.replaceRegex))
        {
            contentStr = string.Join("\n", contentStr.Split('\n').Select(l => l.Trim()));
            var rr = new AnalyzeRule(_runtime, source, book, chapter);
            rr.SetContent(contentStr);
            rr.SetRedirectUrl(redirectUrl);
            contentStr = rr.GetString(contentRule.replaceRegex, contentStr, isUrl: false, unescape: false);
            contentStr = string.Join("\n", contentStr.Split('\n').Select(l => "　　" + l));
        }
        if (!chapter.isVolume && string.IsNullOrWhiteSpace(contentStr))
        {
            throw new WebBookException("内容为空");
        }
        return contentStr;
    }

    private ContentPageResult AnalyzeContentPage(BookSource source, Book book, string baseUrl, string redirectUrl, string body, ContentRule contentRule, BookChapter chapter, string? nextChapterUrl, CancellationToken ct, bool getNextPageUrl = true)
    {
        var result = new ContentPageResult();
        var analyzeRule = new AnalyzeRule(_runtime, source, book, chapter);
        analyzeRule.SetContent(body, baseUrl);
        analyzeRule.SetRedirectUrl(redirectUrl);
        analyzeRule.SetChapter(chapter);
        analyzeRule.SetNextChapterUrl(nextChapterUrl);
        var content = analyzeRule.GetString(contentRule.content, unescape: false);
        content = HtmlFormatter.FormatKeepImg(content, redirectUrl);
        if (content.Contains('&')) content = HtmlUtils.UnescapeHtml(content);
        result.Content = content;
        if (getNextPageUrl && !string.IsNullOrWhiteSpace(contentRule.nextContentUrl))
        {
            var nexts = analyzeRule.GetStringList(contentRule.nextContentUrl, isUrl: true);
            if (nexts != null) result.NextUrls.AddRange(nexts);
        }
        return result;
    }
}
