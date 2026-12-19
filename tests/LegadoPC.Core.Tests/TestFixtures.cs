using Newtonsoft.Json.Linq;
using System.IO.Compression;
using System.Text;
using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Storage;

namespace LegadoPC.Core.Tests;

/// <summary>一套完整的“测试书站”夹具：覆盖搜索/发现/详情/分页目录/分页正文/JSON POST/Cookie/GBK/RSS。</summary>
public static class TestFixtures
{
    public static readonly string[] ChapterTitles = { "第一章 启航", "第二章 星图", "第三章 暗流", "第四章 异乡", "第五章 归途", "第六章 重逢", "第七章 抉择", "第八章 远星", "第九章 风暴", "第十章 归途" };

    public static TestResponse Handle(TestRequest req)
    {
        var path = req.Path;
        var query = req.Query;
        if (path == "/search")
        {
            var q = query.GetValueOrDefault("q", "");
            var page = int.TryParse(query.GetValueOrDefault("page", "1"), out var p) ? p : 1;
            if (string.IsNullOrWhiteSpace(q)) return TestResponse.Html("<html><body><div id='results'></div></body></html>");
            var sb = new StringBuilder("<html><body><div id=\"results\">");
            if (page == 1)
            {
                sb.Append(BookItem(1, "星河彼岸", "林远", "科幻,冒险", "一个关于远航与归来的故事。", "第十章 归途", "12.5万字"));
                sb.Append(BookItem(2, "山海旧事", "苏青", "奇幻", "山海之间，旧事重提。", "第五章 终章", "8万字"));
                if (q.Contains("三")) sb.Append(BookItem(3, "第三本书", "王五", "都市", "额外结果。", "第一章", "1万字"));
            }
            else
            {
                sb.Append(BookItem(4, "搜索第二页之书", "分页作者", "历史", "第二页的结果。", "第二章 续", "3万字"));
            }
            sb.Append("</div></body></html>");
            return TestResponse.Html(sb.ToString());
        }
        if (path == "/postsearch")
        {
            // POST 表单：kw=...&p=...
            var form = TestServer.ParseQuery(req.Body);
            var kw = form.GetValueOrDefault("kw", "");
            if (req.Method != "POST") return TestResponse.Html("method not allowed", 405);
            var json = "{\"code\":0,\"data\":{\"list\":[{\"id\":9,\"title\":\"JSON 之书\",\"writer\":\"测试作者\",\"summary\":\"来自 JSON 接口的书。\",\"cover\":\"/cover/9.png\",\"latest\":\"第2章 接口\"}]},\"kw\":\"" + kw.Replace("\"", "\\\"") + "\"}";
            return TestResponse.Json(json);
        }
        if (path.StartsWith("/explore/"))
        {
            var page = int.TryParse(query.GetValueOrDefault("page", "1"), out var p) ? p : 1;
            var cat = path["/explore/".Length..];
            var sb = new StringBuilder("<html><body><div class=\"explore-list\">");
            if (page == 1)
            {
                sb.Append(BookItem(1, "星河彼岸", "林远", "科幻", "推荐位。", "第十章 归途", "12.5万字", "explore-item"));
                sb.Append(BookItem(2, "山海旧事", "苏青", "奇幻", "分类：" + cat, "第五章 终章", "8万字", "explore-item"));
            }
            else if (page == 2)
            {
                sb.Append(BookItem(5, "发现第二页", "探索者", cat, "第二页。", "第三章", "2万字", "explore-item"));
            }
            sb.Append("</div></body></html>");
            return TestResponse.Html(sb.ToString());
        }
        if (path.StartsWith("/book/"))
        {
            var id = int.TryParse(path["/book/".Length..], out var i) ? i : 1;
            var (title, author) = BookMeta(id);
            var html = $"""
<html><head><title>{title} - 详情</title></head><body>
<div class="book-info">
  <h1 class="book-name">{title}</h1>
  <span class="author">{author} 著</span>
  <div class="book-kind"><span>科幻</span><span>冒险</span></div>
  <div class="book-intro">这是《{title}》的简介。<br>第二行简介。</div>
  <img class="cover" src="/cover/{id}.png">
  <a class="toc-link" href="/toc/{id}">目录</a>
  <p class="latest">第{ChapterCount(id)}章 最新</p>
</div></body></html>
""";
            return TestResponse.Html(html);
        }
        if (path.StartsWith("/toc/"))
        {
            var id = int.TryParse(path["/toc/".Length..], out var i) ? i : 1;
            var page = int.TryParse(query.GetValueOrDefault("page", "1"), out var p) ? p : 1;
            var total = ChapterCount(id);
            var perPage = 3;
            var start = (page - 1) * perPage + 1;
            var sb = new StringBuilder("<html><body><div id=\"list\">");
            for (var n = start; n <= Math.Min(total, start + perPage - 1); n++)
            {
                sb.Append($"<a href=\"/chapter/{id}/{n}\">{ChapterTitle(id, n)}</a>");
            }
            sb.Append("</div>");
            if (start + perPage - 1 < total)
                sb.Append($"<a class=\"next\" href=\"/toc/{id}?page={page + 1}\">下一页</a>");
            sb.Append("</body></html>");
            return TestResponse.Html(sb.ToString());
        }
        if (path.StartsWith("/chapter/"))
        {
            var segs = path["/chapter/".Length..].Split('/');
            var id = int.TryParse(segs[0], out var i) ? i : 1;
            var n = segs.Length > 1 && int.TryParse(segs[1], out var nn) ? nn : 1;
            var p = int.TryParse(query.GetValueOrDefault("p", "1"), out var pp) ? pp : 1;
            var title = ChapterTitle(id, n);
            if (p == 1 && n == 1)
            {
                return TestResponse.Html($"""
<html><body><div id="content"><h2>{title}</h2><p>夜色像一块浸了墨的绒布，星光落在船舷上。</p><div class="ad">广告：请支持正版阅读</div><p>船员们正在整理补给，远处的灯塔忽明忽暗。</p></div>
<div class="pager"><a class="next" href="/chapter/{id}/{n}?p=2">下一页</a></div></body></html>
""");
            }
            if (p == 2)
            {
                return TestResponse.Html($"""
<html><body><div id="content"><p>{title} 的第二页：风从舷窗灌进来，带着海水的咸味。</p></div></body></html>
""");
            }
            return TestResponse.Html($"""
<html><body><div id="content"><h2>{title}</h2><p>{title} 的正文第一段，故事继续向前。</p><p>第二段：他们在黎明前抵达了新的港口。</p></div></body></html>
""");
        }
        if (path == "/gbk")
        {
            var gbk = Encoding.GetEncoding("GBK");
            var bytes = gbk.GetBytes("<html><body><div id=\"content\"><p>这是GBK编码的中文正文。</p></div></body></html>");
            return TestResponse.FromBytes(bytes, "text/html; charset=gbk");
        }
        if (path == "/cookie-test")
        {
            var cookie = req.Header("Cookie") ?? "";
            if (cookie.Contains("sid=abc"))
                return TestResponse.Html("<html><body><div class=\"token\">ok</div></body></html>");
            var resp = TestResponse.Html("<html><body><div class=\"token\">none</div></body></html>");
            resp.Headers["Set-Cookie"] = "sid=abc; Path=/";
            return resp;
        }
        if (path == "/redir")
        {
            return TestResponse.Redirect("/search?q=redir&page=1");
        }
        if (path == "/rss.xml")
        {
            var rss = """
<?xml version="1.0" encoding="UTF-8"?>
<rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:dc="http://purl.org/dc/elements/1.1/">
<channel><title>测试订阅</title>
<item><title>第一条订阅</title><link>http://example.com/a1</link><description>摘要一</description><content:encoded><![CDATA[<p>正文一</p>]]></content:encoded><dc:creator>作者甲</dc:creator><pubDate>Mon, 01 Dec 2025 10:00:00 GMT</pubDate><enclosure url="http://example.com/img1.jpg" type="image/jpeg"/></item>
<item><title>第二条订阅</title><link>http://example.com/a2</link><description>摘要二</description><pubDate> Tue, 02 Dec 2025 10:00:00 GMT</pubDate></item>
</channel></rss>
""";
            return TestResponse.Text(rss, "application/rss+xml; charset=utf-8");
        }
        if (path == "/atom.xml")
        {
            var atom = """
<?xml version="1.0" encoding="utf-8"?>
<feed xmlns="http://www.w3.org/2005/Atom"><title>Atom 测试</title>
<entry><title>Atom 文章</title><link rel="alternate" href="http://example.com/atom1"/><summary>Atom 摘要</summary><content type="html">&lt;p&gt;Atom 正文&lt;/p&gt;</content><author><name>作者乙</name></author><published>2025-12-03T10:00:00Z</published></entry>
</feed>
""";
            return TestResponse.Text(atom, "application/atom+xml; charset=utf-8");
        }
        if (path == "/tts/get")
        {
            // GET TTS：返回 WAV 或按 format=mp3 返回伪 MP3
            return TestResponse.FromBytes(TinyWav, "audio/wav");
        }
        if (path == "/tts/post")
        {
            var fmt = "";
            try { fmt = JObject.Parse(req.Body)["format"]?.ToString() ?? ""; } catch { }
            if (fmt == "mp3") return TestResponse.FromBytes(TinyMp3, "audio/mpeg");
            return TestResponse.FromBytes(TinyWav, "audio/wav");
        }
        if (path == "/tts/form")
        {
            var form = TestServer.ParseQuery(req.Body);
            if (form.GetValueOrDefault("speed") == "9") return TestResponse.FromBytes(TinyMp3, "audio/mpeg");
            return TestResponse.FromBytes(TinyWav, "audio/wav");
        }
        if (path == "/tts/error-json") return TestResponse.Json("{\"error\":\"quota exceeded\"}");
        if (path == "/tts/error-text") return TestResponse.Text("bad request: missing parameter");
        if (path == "/tts/badtype") return TestResponse.FromBytes(TinyWav, "audio/wav");
        if (path == "/tts/ogg") return TestResponse.FromBytes(new byte[] { (byte)'O', (byte)'g', (byte)'g', (byte)'S', 0, 2, 0, 0, 1, 2, 3, 4 }, "audio/ogg");
        if (path == "/tts/empty") return TestResponse.FromBytes(Array.Empty<byte>(), "audio/wav");
        if (path == "/tts/500") return TestResponse.Text("server boom", "text/plain", 500);
        if (path == "/tts/delay")
        {
            var ms = int.TryParse(query.GetValueOrDefault("ms", "120"), out var mm) ? Math.Clamp(mm, 0, 1200) : 120;
            Thread.Sleep(ms);
            return TestResponse.FromBytes(TinyWav, "audio/wav");
        }
        if (path.StartsWith("/cover/"))
        {
            // 1x1 PNG
            return TestResponse.FromBytes(TinyPng, "image/png");
        }
        if (path == "/image/img1.png")
        {
            return TestResponse.FromBytes(TinyPng, "image/png");
        }
        return TestResponse.Text("not found: " + path, "text/plain", 404);
    }

    public static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    /// <summary>有效的最小 16bit PCM 单声道 WAV（8kHz，60ms 静音）。</summary>
    public static readonly byte[] TinyWav = BuildWav(8000, 60);

    /// <summary>最小伪 MP3（ID3 头 + 填充，仅用于格式识别与测试）。</summary>
    public static readonly byte[] TinyMp3 = BuildFakeMp3();

    public static byte[] BuildWav(int sampleRate, int durationMs, short sample = 0)
    {
        var samples = Math.Max(1, sampleRate * durationMs / 1000);
        var dataBytes = samples * 2;
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, true);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        for (var i = 0; i < samples; i++) bw.Write(sample);
        bw.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildFakeMp3()
    {
        var data = new byte[256];
        data[0] = (byte)'I'; data[1] = (byte)'D'; data[2] = (byte)'3';
        data[3] = 3; data[4] = 0; data[5] = 0; data[6] = 0; data[7] = 0; data[8] = 0; data[9] = 0;
        return data;
    }

    private static (string title, string author) BookMeta(int id) => id switch
    {
        1 => ("星河彼岸", "林远"),
        2 => ("山海旧事", "苏青"),
        3 => ("第三本书", "王五"),
        4 => ("搜索第二页之书", "分页作者"),
        5 => ("发现第二页", "探索者"),
        9 => ("JSON 之书", "测试作者"),
        _ => ($"测试书籍{id}", "测试作者")
    };

    private static int ChapterCount(int id) => id == 1 ? 5 : 3;

    private static string ChapterTitle(int id, int n)
    {
        if (id == 1) return n switch { 1 => "第一章 启航", 2 => "第二章 星图", 3 => "第三章 暗流", 4 => "第四章 异乡", 5 => "第五章 归途", _ => $"第{n}章" };
        return $"第{n}章 测试章节{id}-{n}";
    }

    private static string BookItem(int id, string name, string author, string kind, string intro, string latest, string words, string cls = "book-item")
    {
        return $"""
<div class="{cls}" data-id="{id}">
  <a class="title" href="/book/{id}">{name}</a>
  <span class="author">{author}</span>
  <span class="kind">{kind}</span>
  <p class="intro">{intro}</p>
  <a class="cover" href="/book/{id}"><img src="/cover/{id}.png"></a>
  <span class="latest">{latest}</span>
  <span class="words">{words}</span>
</div>
""";
    }

    public static BookSource CssSource(string baseUrl) => new()
    {
        bookSourceUrl = baseUrl,
        bookSourceName = "测试书源·CSS",
        bookSourceGroup = "测试",
        enabled = true,
        enabledExplore = true,
        searchUrl = "/search?q={{key}}&page={{page}}",
        exploreUrl = "推荐::/explore/recommend?page={{page}}\n科幻::/explore/scifi?page={{page}}",
        ruleSearch = new SearchRule
        {
            bookList = "class.book-item",
            name = "class.title@text",
            author = "class.author@text",
            kind = "class.kind@text",
            intro = "class.intro@text",
            lastChapter = "class.latest@text",
            wordCount = "class.words@text",
            coverUrl = "class.cover@tag.img@src",
            bookUrl = "class.title@href",
        },
        ruleExplore = new ExploreRule
        {
            bookList = "class.explore-item",
            name = "class.title@text",
            author = "class.author@text",
            kind = "class.kind@text",
            intro = "class.intro@text",
            lastChapter = "class.latest@text",
            wordCount = "class.words@text",
            coverUrl = "class.cover@tag.img@src",
            bookUrl = "class.title@href",
        },
        ruleBookInfo = new BookInfoRule
        {
            name = "class.book-name@text",
            author = "class.author@text",
            kind = "class.book-kind@tag.span@text",
            intro = "class.book-intro@html",
            coverUrl = "tag.img.cover@src",
            tocUrl = "class.toc-link@href",
            lastChapter = "class.latest@text",
        },
        ruleToc = new TocRule
        {
            chapterList = "id.list@tag.a",
            chapterName = "text",
            chapterUrl = "href",
            nextTocUrl = "class.next@href",
        },
        ruleContent = new ContentRule
        {
            content = "id.content@html",
            nextContentUrl = "class.next@href",
            replaceRegex = "##广告：[^\\n]*##",
        }
    };

    public static BookSource JsonPostSource(string baseUrl) => new()
    {
        bookSourceUrl = baseUrl,
        bookSourceName = "测试书源·JSON",
        bookSourceGroup = "测试",
        searchUrl = "/postsearch,{\"method\":\"POST\",\"body\":\"kw={{key}}&p={{page}}\",\"charset\":\"utf-8\"}",
        ruleSearch = new SearchRule
        {
            bookList = "$.data.list[*]",
            name = "$.title",
            author = "$.writer",
            intro = "$.summary",
            lastChapter = "$.latest",
            coverUrl = "$.cover",
            bookUrl = "@js:'/book/' + result.id",
        },
        ruleBookInfo = CssSource(baseUrl).ruleBookInfo,
        ruleToc = CssSource(baseUrl).ruleToc,
        ruleContent = CssSource(baseUrl).ruleContent,
    };

    public sealed class Env
    {
        public required DataStore store { get; init; }
        public required RuleRuntime runtime { get; init; }
        public required TestServer server { get; init; }
        public required LegadoPC.Core.Http.HttpService http { get; init; }
        public required string dir { get; init; }

        public void Cleanup()
        {
            try { server.Dispose(); } catch { }
            try { http.Dispose(); } catch { }
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    public static Env CreateEnv()
    {
        var dir = Path.Combine(Path.GetTempPath(), "legadopc-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = new DataStore(dir);
        var server = new TestServer(Handle);
        var http = new LegadoPC.Core.Http.HttpService(Path.Combine(dir, "cookies.json"));
        var runtime = new RuleRuntime(http);
        return new Env { store = store, runtime = runtime, server = server, http = http, dir = dir };
    }
}
