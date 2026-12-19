using System.IO.Compression;
using System.Text;
using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Services;
using LegadoPC.Core.Storage;

namespace LegadoPC.Core.Tests;

public class ServiceTests
{
    private static LibraryService NewLibrary(TestFixtures.Env env) => new(env.store, env.runtime);

    // ------------------------------------------------------------------ 搜索

    [Fact]
    public async Task Search_CssSource_ParsesAllFields()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var source = TestFixtures.CssSource(env.server.BaseUrl);
            var result = await lib.Web.SearchBookAsync(source, "星河");
            Assert.Null(result.error);
            Assert.Equal(2, result.books.Count);
            var b = result.books[0];
            Assert.Equal("星河彼岸", b.name);
            Assert.Equal("林远", b.author);
            Assert.Equal("科幻,冒险", b.kind);
            Assert.Equal("一个关于远航与归来的故事。", b.intro);
            Assert.Equal("第十章 归途", b.latestChapterTitle);
            Assert.Equal("12.5万字", b.wordCount);
            Assert.Equal(env.server.BaseUrl + "/cover/1.png", b.coverUrl);
            Assert.Equal(env.server.BaseUrl + "/book/1", b.bookUrl);
            Assert.Equal(source.bookSourceUrl, b.origin);
            Assert.Equal("测试书源·CSS", b.originName);

            var searchReq = env.server.Requests.Last(r => r.Path == "/search");
            Assert.Equal("GET", searchReq.Method);
            Assert.Equal("星河", searchReq.Query["q"]);
            Assert.Equal("1", searchReq.Query["page"]);
        }
        finally { env.Cleanup(); }
    }

    [Fact]
    public async Task Search_Page2_AndKeywordVariants()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var source = TestFixtures.CssSource(env.server.BaseUrl);
            var page2 = await lib.Web.SearchBookAsync(source, "星河", page: 2);
            Assert.Single(page2.books);
            Assert.Equal("搜索第二页之书", page2.books[0].name);
            var three = await lib.Web.SearchBookAsync(source, "第三");
            Assert.Equal(3, three.books.Count);
            Assert.Contains(three.books, b => b.name == "第三本书");
        }
        finally { env.Cleanup(); }
    }

    [Fact]
    public async Task Search_JsonPostSource_UsesPostFormAndJsonRules()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var source = TestFixtures.JsonPostSource(env.server.BaseUrl);
            var result = await lib.Web.SearchBookAsync(source, "接口 词");
            Assert.Null(result.error);
            Assert.Single(result.books);
            var b = result.books[0];
            Assert.Equal("JSON 之书", b.name);
            Assert.Equal("测试作者", b.author);
            Assert.Equal("来自 JSON 接口的书。", b.intro);
            Assert.Equal(env.server.BaseUrl + "/cover/9.png", b.coverUrl);
            Assert.Equal(env.server.BaseUrl + "/book/9", b.bookUrl);
            Assert.Equal("第2章 接口", b.latestChapterTitle);

            var req = env.server.Requests.Last(r => r.Path == "/postsearch");
            Assert.Equal("POST", req.Method);
            Assert.Contains("kw=", req.Body);
            Assert.StartsWith("application/x-www-form-urlencoded", req.Header("Content-Type"));
            var form = TestServer.ParseQuery(req.Body);
            Assert.Equal("接口 词", form["kw"]);
            Assert.Equal("1", form["p"]);
        }
        finally { env.Cleanup(); }
    }

    // ------------------------------------------------------------------ 发现

    [Fact]
    public async Task Explore_KindsAndPagination()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var source = TestFixtures.CssSource(env.server.BaseUrl);
            var kinds = lib.Web.GetExploreKinds(source);
            Assert.Equal(new[] { "推荐", "科幻" }, kinds.Select(k => k.title));
            Assert.Equal("/explore/recommend?page={{page}}", kinds[0].url);

            var p1 = await lib.Web.ExploreBookAsync(source, kinds[0].url!, 1);
            Assert.Null(p1.error);
            Assert.Equal(2, p1.books.Count);
            Assert.Equal("星河彼岸", p1.books[0].name);
            Assert.Equal("推荐位。", p1.books[0].intro);
            Assert.Equal(env.server.BaseUrl + "/book/1", p1.books[0].bookUrl);

            var p2 = await lib.Web.ExploreBookAsync(source, kinds[1].url!, 2);
            Assert.Single(p2.books);
            Assert.Equal("发现第二页", p2.books[0].name);
            var req = env.server.Requests.Last(r => r.Path == "/explore/scifi");
            Assert.Equal("2", req.Query["page"]);
        }
        finally { env.Cleanup(); }
    }

    [Fact]
    public void Explore_JsonKindsFormat()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var source = TestFixtures.CssSource(env.server.BaseUrl);
            source.exploreUrl = "[{\"title\":\"推荐\",\"url\":\"/explore/recommend\"},{\"title\":\"科幻\",\"url\":\"/explore/scifi\"}]";
            var kinds = lib.Web.GetExploreKinds(source);
            Assert.Equal(2, kinds.Count);
            Assert.Equal("推荐", kinds[0].title);
            Assert.Equal("/explore/scifi", kinds[1].url);
        }
        finally { env.Cleanup(); }
    }

    // ------------------------------------------------------------------ 详情/目录/正文

    [Fact]
    public async Task BookInfo_TocPagination_And_ContentPagination()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var source = TestFixtures.CssSource(env.server.BaseUrl);
            var book = new Book
            {
                bookUrl = env.server.BaseUrl + "/book/1",
                origin = source.bookSourceUrl,
                originName = source.bookSourceName,
                originOrder = source.customOrder,
            };
            await lib.Web.GetBookInfoAsync(source, book, true);
            Assert.Equal("星河彼岸", book.name);
            Assert.Equal("林远", book.author);
            Assert.Equal("科幻,冒险", book.kind);
            Assert.Contains("这是《星河彼岸》的简介", book.intro);
            Assert.Equal(env.server.BaseUrl + "/cover/1.png", book.coverUrl);
            Assert.Equal(env.server.BaseUrl + "/toc/1", book.tocUrl);
            Assert.Equal("第5章 最新", book.latestChapterTitle);

            var toc = await lib.Web.GetChapterListAsync(source, book);
            Assert.Equal(5, toc.Count);
            Assert.Equal(new[] { "第一章 启航", "第二章 星图", "第三章 暗流", "第四章 异乡", "第五章 归途" }, toc.Select(c => c.title));
            Assert.Equal(Enumerable.Range(0, 5), toc.Select(c => c.index));
            Assert.Equal(env.server.BaseUrl + "/chapter/1/1", toc[0].getAbsoluteURL());
            // 目录翻页请求
            Assert.Contains(env.server.Requests, r => r.Path == "/toc/1" && r.Query.GetValueOrDefault("page") == "2");

            var content = await lib.Web.GetContentAsync(source, book, toc[0], toc[1].getAbsoluteURL());
            Assert.Contains("夜色像一块浸了墨的绒布", content);
            Assert.Contains("船员们正在整理补给", content);
            Assert.Contains("第二页", content);
            Assert.DoesNotContain("请支持正版", content);
            Assert.DoesNotContain("<div", content);

            // 普通章节（无分页）
            var content2 = await lib.Web.GetContentAsync(source, book, toc[1], toc[2].getAbsoluteURL());
            Assert.Contains("第二章 星图 的正文第一段", content2);
            Assert.DoesNotContain("第二页", content2);
        }
        finally { env.Cleanup(); }
    }

    [Fact]
    public async Task Search_AddToShelf_ReadWithCache_AndRefresh()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var source = TestFixtures.CssSource(env.server.BaseUrl);
            env.store.UpsertSource(source);
            var search = await lib.Web.SearchBookAsync(source, "星河");
            var book = lib.AddFromSearchBook(search.books[0]);
            Assert.Equal("星河彼岸", book.name);
            Assert.NotNull(env.store.GetBook(book.bookUrl));

            var toc = await lib.GetTocAsync(book);
            Assert.Equal(5, toc.Count);
            Assert.Equal(5, book.totalChapterNum);
            Assert.Equal("第五章 归途", book.latestChapterTitle);

            // 再取走缓存
            var toc2 = await lib.GetTocAsync(book);
            Assert.Equal(5, toc2.Count);

            var read = await lib.GetReadContentAsync(book, toc[0], toc);
            Assert.Equal("第一章 启航", read.title);
            var joined = string.Join("\n", read.paragraphs);
            Assert.Contains("夜色像一块浸了墨的绒布", joined);
            Assert.Contains("船员们正在整理补给", joined);
            Assert.DoesNotContain(read.paragraphs, p => p == "第一章 启航"); // 去重复标题
            Assert.StartsWith("夜色像一块浸了墨的绒布", read.paragraphs[0]);
            Assert.DoesNotContain("请支持正版", joined);
            Assert.True(env.store.HasCachedChapter(book.bookUrl, 0));

            // 已缓存章节不再发起网络请求
            var before = env.server.Requests.Count;
            var again = await lib.GetRawContentAsync(book, toc[0], toc);
            Assert.Equal(before, env.server.Requests.Count);
            Assert.Equal(await lib.GetRawContentAsync(book, toc[0], toc), again);

            // 更新进度
            book.durChapterIndex = 1;
            book.durChapterTitle = toc[1].title;
            env.store.UpsertBook(book);
            var reloaded = env.store.GetBook(book.bookUrl)!;
            Assert.Equal(1, reloaded.durChapterIndex);

            // 离线批量缓存
            var cached = await lib.CacheChaptersAsync(book, toc, 1, 2);
            Assert.Equal(2, cached);
            Assert.True(env.store.HasCachedChapter(book.bookUrl, 1));
            Assert.True(env.store.HasCachedChapter(book.bookUrl, 2));
        }
        finally { env.Cleanup(); }
    }

    // ------------------------------------------------------------------ 多源搜索

    [Fact]
    public async Task SearchService_MergesAndDedupesSources()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var s1 = TestFixtures.CssSource(env.server.BaseUrl);
            var s2 = TestFixtures.CssSource(env.server.BaseUrl + "?mirror=2");
            s2.bookSourceName = "测试书源·镜像";
            var s3 = TestFixtures.JsonPostSource(env.server.BaseUrl);
            var progress = new List<string>();
            var svc = new SearchService(lib.Web, env.store);
            var merged = await svc.SearchAllAsync(new[] { s1, s2, s3 }, "星河",
                new Progress<(BookSource, SearchSourceResult)>(p => { lock (progress) progress.Add(p.Item1.bookSourceName); }));
            // Progress<T> 异步回调，稍等
            await Task.Delay(100);
            Assert.Equal(3, merged.Count);
            var xy = merged.First(b => b.name == "星河彼岸");
            Assert.Equal(2, xy.origins.Count);
            Assert.Contains(s1.bookSourceUrl, xy.origins);
            Assert.Contains(s2.bookSourceUrl, xy.origins);

            // 排序：精确匹配优先
            Assert.Equal("星河彼岸", merged[0].name);
            var jsonResult = await svc.SearchAllAsync(new[] { s3 }, "接口");
            Assert.Equal("JSON 之书", jsonResult[0].name);
        }
        finally { env.Cleanup(); }
    }

    // ------------------------------------------------------------------ HTTP

    [Fact]
    public async Task Http_Cookie_Redirect_Gbk()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            // Cookie 持久化与 JS cookie 访问
            var au = new AnalyzeUrl(env.server.BaseUrl + "/cookie-test", runtime: env.runtime);
            au.Analyze();
            var r1 = await au.FetchAsync();
            Assert.Contains("none", r1.body);
            var au2 = new AnalyzeUrl(env.server.BaseUrl + "/cookie-test", runtime: env.runtime);
            au2.Analyze();
            var r2 = await au2.FetchAsync();
            Assert.Contains("ok", r2.body);
            Assert.Contains("sid=abc", env.http.Cookies.GetCookieHeader(new Uri(env.server.BaseUrl + "/")));
            Assert.Contains("sid=abc", env.http.Cookies.getCookie(env.server.BaseUrl + "/x"));
            // 新实例读取持久化文件
            var http2 = new LegadoPC.Core.Http.HttpService(Path.Combine(env.store.Root, "cookies.json"));
            Assert.Contains("sid=abc", http2.Cookies.GetCookieHeader(new Uri(env.server.BaseUrl + "/")));
            http2.Dispose();

            // 重定向
            var au3 = new AnalyzeUrl(env.server.BaseUrl + "/redir", runtime: env.runtime);
            au3.Analyze();
            var r3 = await au3.FetchAsync();
            Assert.Null(r3.error);
            Assert.True(r3.isRedirect);
            Assert.Contains("/search", r3.url);
            Assert.Contains("book-item", r3.body);

            // GBK 页面解码与规则提取
            var au4 = new AnalyzeUrl(env.server.BaseUrl + "/gbk", runtime: env.runtime);
            au4.Analyze();
            var r4 = await au4.FetchAsync();
            Assert.Contains("这是GBK编码的中文正文", r4.body);
            var rule = new AnalyzeRule(env.runtime);
            rule.SetContent(r4.body, r4.url);
            Assert.Equal("这是GBK编码的中文正文。", rule.GetString("id.content@text"));
        }
        finally { env.Cleanup(); }
    }

    // ------------------------------------------------------------------ 书源测试

    [Fact]
    public async Task SourceTester_AllStepsPass()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var tester = new BookSourceTester(lib.Web);
            var result = await tester.TestAsync(TestFixtures.CssSource(env.server.BaseUrl), "星河");
            Assert.True(result.success, string.Join("\n", result.steps.Select(s => $"{s.name}: {s.success} {s.message}")));
            Assert.Equal(5, result.steps.Count);
            Assert.All(result.steps, s => Assert.True(s.success, s.name + ": " + s.message));
            Assert.Contains("星河彼岸", result.steps[0].message);
            Assert.Contains("共 5 章", result.steps[3].message);
        }
        finally { env.Cleanup(); }
    }

    // ------------------------------------------------------------------ 替换净化

    [Fact]
    public async Task ReplaceRules_ApplyToContentAndTitle()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            env.store.UpsertReplaceRule(new ReplaceRule { id = 1, name = "去广告", pattern = "广告：请支持正版阅读", replacement = "", scopeContent = true, isRegex = true, isEnabled = true });
            env.store.UpsertReplaceRule(new ReplaceRule { id = 2, name = "标题净化", pattern = "第(.)章", replacement = "卷$1", scopeTitle = true, scopeContent = false, isRegex = true, isEnabled = true });
            env.store.UpsertReplaceRule(new ReplaceRule { id = 3, name = "限定书", pattern = "夜色", replacement = "XX", scope = "别的书", scopeContent = true, isRegex = true, isEnabled = true });

            var source = TestFixtures.CssSource(env.server.BaseUrl);
            env.store.UpsertSource(source);
            var book = new Book { bookUrl = env.server.BaseUrl + "/book/1", name = "星河彼岸", origin = source.bookSourceUrl, originName = source.bookSourceName };
            await lib.Web.GetBookInfoAsync(source, book, true);
            var toc = await lib.Web.GetChapterListAsync(source, book);
            var read = await lib.GetReadContentAsync(book, toc[0], toc);
            Assert.Equal("卷一 启航", read.title);
            var joined = string.Join("\n", read.paragraphs);
            Assert.Contains("夜色像一块浸了墨的绒布", joined); // 限定别书的规则不生效
            Assert.DoesNotContain("广告", joined);

            // 非法正则不影响其他规则
            env.store.UpsertReplaceRule(new ReplaceRule { id = 4, name = "坏规则", pattern = "([a-z", replacement = "x", scopeContent = true, isRegex = true });
            env.store.UpsertReplaceRule(new ReplaceRule { id = 5, name = "非正则", pattern = "船员们", replacement = "众人", scopeContent = true, isRegex = false });
            var read2 = await lib.GetReadContentAsync(book, toc[0], toc);
            Assert.Contains("众人正在整理补给", string.Join("\n", read2.paragraphs));

            // 关闭净化
            book.useReplaceRule = false;
            var read3 = await lib.GetReadContentAsync(book, toc[0], toc);
            Assert.Equal("第一章 启航", read3.title);
            Assert.Contains("船员们正在整理补给", string.Join("\n", read3.paragraphs));
        }
        finally { env.Cleanup(); }
    }

    [Fact]
    public void ReplaceProcessor_ScopeMatching()
    {
        var rules = new List<ReplaceRule>
        {
            new() { id = 1, name = "global", pattern = "a", replacement = "1", scopeContent = true },
            new() { id = 2, name = "specific", pattern = "b", replacement = "2", scope = "星河彼岸,other", scopeContent = true },
            new() { id = 3, name = "regexScope", pattern = "c", replacement = "3", scope = "^星.*$", scopeContent = true },
            new() { id = 4, name = "excluded", pattern = "d", replacement = "4", excludeScope = "星河彼岸", scopeContent = true },
        };
        var effective = ReplaceProcessor.GetEffectiveRules(rules, "星河彼岸", "origin", false);
        Assert.Equal(new[] { "global", "specific", "regexScope" }, effective.Select(r => r.name));
        Assert.Equal("123d", ReplaceProcessor.Apply("abcd", effective));
    }

    [Fact]
    public void ReadContentFormatter_ChineseConvertAndTitleDedupe()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var settings = env.store.Settings;
            settings.chineseConvert = 1;
            var book = new Book { name = "星河彼岸", origin = "o", useReplaceRule = false };
            var chapter = new BookChapter { title = "第一章 啟航" };
            var raw = "第一章 啟航\n這是繁體正文的測試。\n\n第二段：繼續航行。";
            var formatted = ReadContentFormatter.Format(book, chapter, raw, env.store, settings);
            Assert.Equal("第一章 启航", formatted.title);
            Assert.Equal(new[] { "这是繁体正文的测试。", "第二段：继续航行。" }, formatted.paragraphs);

            settings.chineseConvert = 2;
            var back = ReadContentFormatter.Format(book, new BookChapter { title = "第一章 启航" }, "这是简体。", env.store, settings);
            Assert.Equal("這是簡體。", back.paragraphs[0]);
        }
        finally { env.Cleanup(); }
    }

    // ------------------------------------------------------------------ 本地 TXT

    [Fact]
    public async Task Txt_Import_ParseChapters_And_Read()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var path = Path.Combine(env.store.Root, "星河彼岸.txt");
            var text = "星河彼岸\n作者：林远\n\n第一章 启航\n夜色渐深，船队离开了港口。\n这是第一章的第二段。\n第二章 星图\n星图上标注着新的航线。\n第三章 归途\n他们终于回到了故乡。\n";
            File.WriteAllText(path, text, new UTF8Encoding(false));
            var book = lib.Local.ImportFile(path);
            Assert.True(book.isLocal);
            Assert.Equal("local:" + Path.GetFullPath(path), book.bookUrl);
            Assert.Equal("星河彼岸", book.name);
            Assert.Equal(4, book.totalChapterNum);
            Assert.Equal("第三章 归途", book.latestChapterTitle);

            var toc = await lib.GetTocAsync(book);
            Assert.Equal(4, toc.Count);
            Assert.Equal(new[] { "前言", "第一章 启航", "第二章 星图", "第三章 归途" }, toc.Select(c => c.title));

            var read = await lib.GetReadContentAsync(book, toc[1], toc);
            Assert.Equal("第一章 启航", read.title);
            Assert.Equal(new[] { "夜色渐深，船队离开了港口。", "这是第一章的第二段。" }, read.paragraphs);

            var read2 = await lib.GetReadContentAsync(book, toc[3], toc);
            Assert.Equal(new[] { "他们终于回到了故乡。" }, read2.paragraphs);

            var preface = await lib.GetReadContentAsync(book, toc[0], toc);
            Assert.Contains("作者：林远", string.Join("\n", preface.paragraphs));

            // 重复导入返回已有书籍
            var again = lib.Local.ImportFile(path);
            Assert.Equal(book.bookUrl, again.bookUrl);
            Assert.Single(env.store.Books);

            // 从书架移除不会删除本地文件
            lib.RemoveFromShelf(book);
            Assert.Empty(env.store.Books);
            Assert.True(File.Exists(path));
        }
        finally { env.Cleanup(); }
    }

    [Fact]
    public async Task Txt_GbkEncoding_NoHeadingSplit_AndRefresh()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var gbk = Encoding.GetEncoding("GBK");
            // 1) GBK 编码 + 中文标题
            var p1 = Path.Combine(env.store.Root, "gbk小说.txt");
            var text1 = "第一章 开端\r\n这是GBK正文内容。\r\n第二章 发展\r\n又一段GBK正文。\r\n";
            File.WriteAllBytes(p1, gbk.GetBytes(text1));
            var b1 = lib.Local.ImportFile(p1);
            var toc1 = await lib.GetTocAsync(b1);
            Assert.Equal(new[] { "第一章 开端", "第二章 发展" }, toc1.Select(c => c.title));
            var read = await lib.GetReadContentAsync(b1, toc1[0], toc1);
            Assert.Equal(new[] { "这是GBK正文内容。" }, read.paragraphs);

            // 2) 无章节标题：按字数分节
            var p2 = Path.Combine(env.store.Root, "无标题长文.txt");
            var sb = new StringBuilder();
            for (var i = 0; i < 900; i++) sb.Append($"第{i}行，这是一段没有任何章节标题的长文本内容，用于测试自动分节功能。\n");
            File.WriteAllText(p2, sb.ToString(), new UTF8Encoding(false));
            var b2 = lib.Local.ImportFile(p2);
            var toc2 = await lib.GetTocAsync(b2);
            Assert.True(toc2.Count > 1, "应按长度分为多节");
            Assert.Equal("第1节", toc2[0].title);
            var read2 = await lib.GetReadContentAsync(b2, toc2[0], toc2);
            Assert.NotEmpty(read2.paragraphs);

            // 3) 刷新目录（文件更新后）
            File.AppendAllText(p1, "第三章 结局\r\n新增章节内容。\r\n", gbk);
            lib.Local.RefreshBook(b1);
            var toc1b = await lib.GetTocAsync(b1, forceRefresh: true);
            Assert.Equal(3, toc1b.Count);
            Assert.Equal("第三章 结局", toc1b[2].title);
        }
        finally { env.Cleanup(); }
    }

    // ------------------------------------------------------------------ 本地 EPUB

    [Fact]
    public async Task Epub_Import_ChaptersImagesAndCover()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var epubPath = Path.Combine(env.store.Root, "测试EPUB.epub");
            CreateEpub(epubPath, useNcx: false);
            var book = lib.Local.ImportFile(epubPath);
            Assert.Equal("测试EPUB", book.name);
            Assert.Equal("测试作者", book.author);
            Assert.Equal("一本用于测试的电子书。", book.intro);
            Assert.NotNull(book.coverUrl);
            Assert.NotNull(env.store.GetCoverPath(book.coverUrl));
            Assert.Equal(2, book.totalChapterNum);

            var toc = await lib.GetTocAsync(book);
            Assert.Equal(new[] { "第一章 EPUB", "第二章 EPUB" }, toc.Select(c => c.title));
            var read = await lib.GetReadContentAsync(book, toc[0], toc);
            Assert.Equal("第一章 EPUB", read.title);
            var text = string.Join("\n", read.paragraphs);
            Assert.Contains("正文一", text);
            Assert.Contains("正文二", text);
            // 图片被提取到缓存目录并可访问
            var imgLine = read.paragraphs.FirstOrDefault(p => p.Contains("<img"));
            Assert.NotNull(imgLine);
            var src = imgLine!.Split("src=\"")[1].Split('"')[0];
            Assert.True(File.Exists(src), "图片应已提取: " + src);
            Assert.Equal(TestFixtures.TinyPng, await File.ReadAllBytesAsync(src));

            var read2 = await lib.GetReadContentAsync(book, toc[1], toc);
            Assert.Contains("第二章的正文", string.Join("\n", read2.paragraphs));
        }
        finally { env.Cleanup(); }
    }

    [Fact]
    public async Task Epub_NcxToc_Import()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var lib = NewLibrary(env);
            var epubPath = Path.Combine(env.store.Root, "ncx.epub");
            CreateEpub(epubPath, useNcx: true);
            var book = lib.Local.ImportFile(epubPath);
            var toc = await lib.GetTocAsync(book);
            Assert.Equal(2, toc.Count);
            Assert.Equal("NCX 第一章", toc[0].title);
            Assert.Equal("NCX 第二章", toc[1].title);
            var read = await lib.GetReadContentAsync(book, toc[0], toc);
            Assert.Contains("正文一", string.Join("\n", read.paragraphs));
        }
        finally { env.Cleanup(); }
    }

    private static void CreateEpub(string path, bool useNcx)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        void Add(string name, string content, CompressionLevel level = CompressionLevel.Optimal)
        {
            var e = zip.CreateEntry(name, level);
            using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
            sw.Write(content);
        }
        Add("mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        Add("META-INF/container.xml", """
<?xml version="1.0"?>
<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
</container>
""");
        var ncxManifest = useNcx ? "<item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>" : "";
        var navManifest = useNcx ? "" : "<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>";
        var spineAttr = useNcx ? " toc=\"ncx\"" : "";
        Add("OEBPS/content.opf", $"""
<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
    <dc:title>测试EPUB</dc:title><dc:creator>测试作者</dc:creator><dc:description>&lt;p&gt;一本用于测试的电子书。&lt;/p&gt;</dc:description>
    <meta name="cover" content="cover-img"/>
  </metadata>
  <manifest>
    <item id="cover-img" href="images/cover.png" media-type="image/png" properties="cover-image"/>
    <item id="c1" href="chap1.xhtml" media-type="application/xhtml+xml"/>
    <item id="c2" href="chap2.xhtml" media-type="application/xhtml+xml"/>
    {ncxManifest}{navManifest}
  </manifest>
  <spine{spineAttr}>
    <itemref idref="c1"/><itemref idref="c2"/>
  </spine>
</package>
""");
        Add("OEBPS/chap1.xhtml", """
<?xml version="1.0" encoding="utf-8"?>
<html xmlns="http://www.w3.org/1999/xhtml"><head><title>一</title></head><body>
<h1>第一章 EPUB</h1><p>正文一。</p><img src="images/pic.png" alt="图"/><p>正文二。</p>
</body></html>
""");
        Add("OEBPS/chap2.xhtml", """
<?xml version="1.0" encoding="utf-8"?>
<html xmlns="http://www.w3.org/1999/xhtml"><head><title>二</title></head><body>
<h1>第二章 EPUB</h1><p>第二章的正文内容。</p>
</body></html>
""");
        if (useNcx)
        {
            Add("OEBPS/toc.ncx", """
<?xml version="1.0" encoding="utf-8"?>
<ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1"><navMap>
  <navPoint id="n1" playOrder="1"><navLabel><text>NCX 第一章</text></navLabel><content src="chap1.xhtml"/></navPoint>
  <navPoint id="n2" playOrder="2"><navLabel><text>NCX 第二章</text></navLabel><content src="chap2.xhtml"/></navPoint>
</navMap></ncx>
""");
        }
        else
        {
            Add("OEBPS/nav.xhtml", """
<?xml version="1.0" encoding="utf-8"?>
<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><body>
<nav epub:type="toc"><ol>
  <li><a href="chap1.xhtml">第一章 EPUB</a></li>
  <li><a href="chap2.xhtml">第二章 EPUB</a></li>
</ol></nav></body></html>
""");
        }
        void AddBytes(string name, byte[] bytes)
        {
            var e = zip.CreateEntry(name, CompressionLevel.NoCompression);
            using var s = e.Open();
            s.Write(bytes);
        }
        AddBytes("OEBPS/images/pic.png", TestFixtures.TinyPng);
        AddBytes("OEBPS/images/cover.png", TestFixtures.TinyPng);
    }

    // ------------------------------------------------------------------ RSS

    [Fact]
    public async Task Rss_FetchRssAndAtom_Dedupes()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var rss = new RssService(env.store, env.runtime);
            var s = new RssSource { rssSourceUrl = env.server.BaseUrl + "/rss.xml", rssSourceName = "测试订阅" };
            env.store.RssSources.Add(s);
            var (added, error) = await rss.FetchAsync(s);
            Assert.Null(error);
            Assert.Equal(2, added);
            Assert.Equal(2, env.store.RssArticles.Count);
            var a1 = env.store.RssArticles.First(a => a.title == "第一条订阅");
            Assert.Equal("作者甲", a1.author);
            Assert.Equal("http://example.com/a1", a1.link);
            Assert.Contains("正文一", a1.content);
            Assert.Equal("http://example.com/img1.jpg", a1.image);
            var (added2, _) = await rss.FetchAsync(s);
            Assert.Equal(0, added2);
            Assert.Equal(2, env.store.RssArticles.Count);

            var atom = new RssSource { rssSourceUrl = env.server.BaseUrl + "/atom.xml", rssSourceName = "Atom" };
            var (added3, err3) = await rss.FetchAsync(atom);
            Assert.Null(err3);
            Assert.Equal(1, added3);
            var aa = env.store.RssArticles.First(a => a.title == "Atom 文章");
            Assert.Equal("http://example.com/atom1", aa.link);
            Assert.Equal("作者乙", aa.author);
            Assert.Contains("Atom 正文", aa.content);

            // 无效地址
            var bad = new RssSource { rssSourceUrl = env.server.BaseUrl + "/missing.xml", rssSourceName = "坏订阅" };
            var (addedBad, errBad) = await rss.FetchAsync(bad);
            Assert.Equal(0, addedBad);
            Assert.NotNull(errBad);
        }
        finally { env.Cleanup(); }
    }

    // ------------------------------------------------------------------ 备份

    [Fact]
    public void Backup_ExportImport_Roundtrip()
    {
        var env = TestFixtures.CreateEnv();
        try
        {
            var book = new Book { bookUrl = "https://x.test/book/1", name = "备份书", author = "作者", origin = "https://x.test", coverUrl = "https://x.test/c.png" };
            env.store.UpsertBook(book);
            env.store.UpsertSource(TestFixtures.CssSource("https://x.test"));
            env.store.UpsertReplaceRule(new ReplaceRule { id = 42, name = "规则", pattern = "a", replacement = "b" });
            env.store.AddBookmark(new Bookmark { bookUrl = book.bookUrl, chapterIndex = 2, chapterTitle = "第二章", position = 1, excerpt = "摘录" });
            env.store.RssSources.Add(new RssSource { rssSourceUrl = "https://x.test/rss", rssSourceName = "源" });
            env.store.Settings.readerFontSize = 26;
            env.store.SaveSettings();
            env.store.ExtendedVariables["txt_toc"] = "1";
            env.store.SaveVariables();
            env.store.SaveCover(book.coverUrl!, TestFixtures.TinyPng);

            var zipPath = Path.Combine(env.store.Root, "backup.zip");
            var backup = new BackupService(env.store);
            backup.Export(zipPath);
            Assert.True(File.Exists(zipPath));

            var dir2 = Path.Combine(Path.GetTempPath(), "legadopc-tests", "import-" + Guid.NewGuid().ToString("N"));
            var store2 = new DataStore(dir2);
            var summary = new BackupService(store2).Import(zipPath);
            Assert.Equal(1, summary.books);
            Assert.Equal(1, summary.sources);
            Assert.Equal(1, summary.replaceRules);
            Assert.Equal(1, summary.bookmarks);
            Assert.Equal(1, summary.covers);
            Assert.Equal("备份书", store2.Books[0].name);
            Assert.Equal("测试书源·CSS", store2.Sources[0].bookSourceName);
            Assert.Equal(42, store2.ReplaceRules[0].id);
            Assert.Equal(26, store2.Settings.readerFontSize);
            Assert.Equal("1", store2.ExtendedVariables["txt_toc"]);
            Assert.NotNull(store2.GetCoverPath(book.coverUrl));
            Assert.Single(store2.Bookmarks);
            Assert.Single(store2.RssSources);

            // 非法压缩包
            var badZip = Path.Combine(store2.Root, "bad.zip");
            using (var z = ZipFile.Open(badZip, ZipArchiveMode.Create)) { }
            Assert.Throws<InvalidDataException>(() => new BackupService(store2).Import(badZip));
        }
        finally { env.Cleanup(); }
    }

    // ------------------------------------------------------------------ 书源 JSON 兼容

    [Fact]
    public void SourcesJson_ParsesLegadoFormats()
    {
        // 规则字段为 JSON 字符串（Legado 兼容），以及单个对象 / 数组 / bookSources 包装
        var json = """
{
  "bookSourceUrl": "https://compat.test",
  "bookSourceName": "兼容书源",
  "bookSourceGroup": "分组A",
  "enabled": true,
  "header": "{\"User-Agent\":\"UA/1.0\"}",
  "searchUrl": "/s?q={{key}}",
  "ruleSearch": "{\"bookList\":\"class.item\",\"name\":\"class.name@text\",\"bookUrl\":\"class.name@href\"}",
  "ruleBookInfo": "{\"name\":\"tag.h1@text\"}",
  "ruleToc": "{\"chapterList\":\"tag.a\",\"chapterName\":\"text\",\"chapterUrl\":\"href\"}",
  "ruleContent": "{\"content\":\"id.content@html\"}"
}
""";
        var sources = DataStore.ParseSourcesJson(json, out var errors);
        Assert.Empty(errors);
        Assert.Single(sources);
        var s = sources[0];
        Assert.Equal("兼容书源", s.bookSourceName);
        Assert.Equal("分组A", s.bookSourceGroup);
        Assert.NotNull(s.ruleSearch);
        Assert.Equal("class.item", s.ruleSearch!.bookList);
        Assert.Equal("class.name@text", s.ruleSearch.name);
        Assert.Equal("tag.a", s.ruleToc!.chapterList);
        Assert.Equal("id.content@html", s.ruleContent!.content);
        Assert.Equal("tag.h1@text", s.ruleBookInfo!.name);

        // 数组
        var arr = "[" + json + "," + json.Replace("https://compat.test", "https://compat2.test") + "]";
        var two = DataStore.ParseSourcesJson(arr, out var e2);
        Assert.Empty(e2);
        Assert.Equal(2, two.Count);

        // bookSources 包装
        var wrapped = "{\"bookSources\":[" + json + "]}";
        Assert.Single(DataStore.ParseSourcesJson(wrapped, out _));

        // 缺少 URL 的条目报错
        var bad = "[{\"bookSourceName\":\"no url\"}]";
        var none = DataStore.ParseSourcesJson(bad, out var errs);
        Assert.Empty(none);
        Assert.NotEmpty(errs);

        // 导出再解析一致
        var exported = DataStore.SourcesToJson(two);
        var round = DataStore.ParseSourcesJson(exported, out var e3);
        Assert.Empty(e3);
        Assert.Equal(2, round.Count);
        Assert.Equal("https://compat2.test", round[1].bookSourceUrl);
        Assert.Equal("class.item", round[1].ruleSearch!.bookList);
    }
}
