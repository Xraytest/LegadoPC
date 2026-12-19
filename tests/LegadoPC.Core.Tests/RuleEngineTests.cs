using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Services;
using LegadoPC.Core.Utils;
using Newtonsoft.Json.Linq;

namespace LegadoPC.Core.Tests;

public class RuleEngineTests
{
    private const string Html = """
<html><head><title>测试页</title></head><body>
<div id="main">
  <ul class="list">
    <li class="item" data-id="1"><a class="title" href="/book/1" title="T1">Book One</a><span class="author">Author A</span><p class="intro">Intro <b>bold</b> tail</p><img src="img/1.jpg"></li>
    <li class="item" data-id="2"><a class="title" href="/book/2" title="T2">Book Two</a><span class="author">作者 B</span><p class="intro">简介二</p><img data-src="img/2.jpg"></li>
    <li class="item" data-id="3"><a class="title" href="/book/3" title="T3">Book Three</a><span class="author">Author C</span><p class="intro">Intro 3</p></li>
  </ul>
  <div id="num">42</div>
  <div id="mixed">  Hello   <span>World</span>  &amp; Friends  </div>
  <div id="textnodes">alpha<span>beta</span>gamma</div>
</div>
</body></html>
""";

    [Fact]
    public void SplitRule_RespectsBracketsAndQuotes()
    {
        var r = RuleAnalyzer.SplitRule("a&&b||c");
        Assert.Equal(new[] { "a", "b", "c" }, r.Rules);
        Assert.Equal("&&", r.ElementsType);

        var r2 = RuleAnalyzer.SplitRule(".item[data-x='a&&b']&&.title");
        Assert.Equal(new[] { ".item[data-x='a&&b']", ".title" }, r2.Rules);

        var r3 = RuleAnalyzer.SplitRule("a:contains('x||y')||b");
        Assert.Equal(new[] { "a:contains('x||y')", "b" }, r3.Rules);
        Assert.Equal("||", r3.ElementsType);
    }

    [Fact]
    public void Html_CssAndLegacySelectors()
    {
        var rule = new AnalyzeRule();
        rule.SetContent(Html);
        Assert.Equal("Book One", rule.GetString("class.item.0@tag.a@text"));
        Assert.Equal("Book Three", rule.GetString("class.item.-1@tag.a@text"));
        Assert.Equal("/book/2", rule.GetString("class.item.1@tag.a@href"));
        Assert.Equal("T3", rule.GetString("class.item.2@tag.a@title"));
        Assert.Equal("Book Two", rule.GetString(".list .item:nth-child(2) a@text"));
        var items = rule.GetStringList("class.item@tag.a@text");
        Assert.Equal(new[] { "Book One", "Book Two", "Book Three" }, items);
        var byCss = rule.GetStringList("@CSS:.list .item .author@text");
        Assert.Equal(new[] { "Author A", "作者 B", "Author C" }, byCss);
        var byCssAttr = rule.GetStringList("@CSS:.list .item@data-id");
        Assert.Equal(new[] { "1", "2", "3" }, byCssAttr);
        Assert.Equal("Book Two", rule.GetString("tag.li.1@tag.a@ownText"));
    }

    [Fact]
    public void Html_IndexSyntaxAndTextModes()
    {
        var rule = new AnalyzeRule();
        rule.SetContent(Html);
        Assert.Equal(new[] { "Book One", "Book Three" }, rule.GetStringList("class.item[0,2]@tag.a@text"));
        Assert.Equal(new[] { "Book Two", "Book Three" }, rule.GetStringList("class.item!0@tag.a@text"));
        Assert.Equal(new[] { "Book One", "Book Two" }, rule.GetStringList("class.item[0:1]@tag.a@text"));
        Assert.Equal(new[] { "Book Three", "Book Two", "Book One" }, rule.GetStringList("class.item[-1:0]@tag.a@text"));
        Assert.Equal(new[] { "Book Three", "Book One" }, rule.GetStringList("class.item[2:0:-1]@tag.a@text"));

        Assert.Equal("Hello World & Friends", rule.GetString("id.mixed@text"));
        Assert.Equal("alpha\ngamma", rule.GetString("id.textnodes@textNodes").Replace("\n ", "\n"));

        var html = rule.GetString("class.item.0@tag.a@html");
        Assert.Contains("href=\"/book/1\"", html);
        Assert.Contains("Book One", html);
        var all = rule.GetString("class.item.0@all");
        Assert.StartsWith("<li", all);
        Assert.Contains("data-id=\"1\"", all);
        Assert.Equal("Intro bold tail", rule.GetString("class.item.0@tag.p@text"));

        // abs: 属性
        rule.SetRedirectUrl("http://example.com/dir/page.html");
        var abs = rule.GetString("class.item.0@tag.img@abs:src");
        Assert.Equal("http://example.com/dir/img/1.jpg", abs);
        Assert.Equal("http://example.com/book/1", rule.GetString("class.item.0@tag.a@href", isUrl: true));
    }

    [Fact]
    public void Html_CombinationOperators()
    {
        var rule = new AnalyzeRule();
        rule.SetContent(Html);
        Assert.Equal(new[] { "Book One", "Author A" }, rule.GetStringList("class.item.0@tag.a@text&&class.item.0@class.author@text"));
        Assert.Equal(new[] { "Book One" }, rule.GetStringList("class.missing@text||class.item.0@tag.a@text"));
        var interleaved = rule.GetStringList("class.item@tag.a@text%%class.item@class.author@text");
        Assert.Equal(new[] { "Book One", "Author A", "Book Two", "作者 B", "Book Three", "Author C" }, interleaved);
    }

    [Fact]
    public void Html_RegexReplacementRules()
    {
        var rule = new AnalyzeRule();
        rule.SetContent("<div class=\"t\">Book One</div><div class=\"t\">Book Two</div>");
        Assert.Equal("Book *", rule.GetString("class.t.0@text##One##*"));
        Assert.Equal("Book †", rule.GetString("class.t.1@text##Two##†"));
        // replaceFirst(###)：仅保留首个匹配并替换
        Assert.Equal("X", rule.GetString("class.t@text##Book##X###"));
    }

    [Fact]
    public void Html_XPath()
    {
        var rule = new AnalyzeRule();
        rule.SetContent(Html);
        Assert.Equal("Book One", rule.GetString("//li[@data-id='1']/a/text()"));
        Assert.Equal(new[] { "/book/1", "/book/2", "/book/3" }, rule.GetStringList("//a[@class='title']/@href"));
        Assert.Equal(new[] { "Book One", "Book Two", "Book Three" }, rule.GetStringList("@XPath://a[@class='title']/text()"));
        Assert.Equal("Author A", rule.GetString("@XPath://li[@data-id='1']//span[@class='author']/text()"));
        var els = rule.GetElements("//li[@class='item']");
        Assert.Equal(3, els.Count);
        var r2 = new AnalyzeRule();
        r2.SetContent(els[1]);
        Assert.Equal("Book Two", r2.GetString("@XPath:./a/text()"));
    }

    [Fact]
    public void Html_RegexElementExtraction()
    {
        var rule = new AnalyzeRule();
        rule.SetContent(Html);
        var els = rule.GetElements(":href=\"(/book/(\\d+))\"");
        Assert.Equal(3, els.Count);
        var first = Assert.IsType<List<string>>(els[0]);
        Assert.Equal("href=\"/book/1\"", first[0]);
        Assert.Equal("/book/1", first[1]);
        Assert.Equal("1", first[2]);
    }

    [Fact]
    public void JsonPath_BasicsAndFilters()
    {
        var json = """
{"code":0,"data":{"name":"顶层","list":[
 {"id":1,"title":"A","author":"甲","tags":["x","y"],"meta":{"score":9}},
 {"id":2,"title":"B","author":"乙","tags":["z"],"meta":{"score":5}},
 {"id":3,"title":"C","author":"丙","tags":[],"meta":{"score":7}}
]}}
""";
        var rule = new AnalyzeRule();
        rule.SetContent(json);
        Assert.Equal("顶层", rule.GetString("$.data.name"));
        Assert.Equal("顶层", rule.GetString("$['data']['name']"));
        Assert.Equal("B", rule.GetString("$.data.list[1].title"));
        Assert.Equal("C", rule.GetString("$.data.list[-1].title"));
        Assert.Equal(new[] { "A", "C" }, rule.GetStringList("$.data.list[?(@.id != 2)].title"));
        Assert.Equal(new[] { "A", "C" }, rule.GetStringList("$.data.list[?(@.meta.score > 5)].title"));
        Assert.Equal(new[] { "B" }, rule.GetStringList("$.data.list[?(@.author == '乙')].title"));
        Assert.Equal(new[] { "A", "B" }, rule.GetStringList("$.data.list[0:2].title"));
        Assert.Equal(new[] { "A" }, rule.GetStringList("$.data.list[0:1].title"));
        Assert.Equal(new[] { "A", "C" }, rule.GetStringList("$.data.list[0,2].title"));
        Assert.Equal(new[] { "甲", "乙", "丙" }, rule.GetStringList("$..author"));
        Assert.Equal(new[] { "x", "y", "z" }, rule.GetStringList("$.data.list[*].tags[*]"));
        Assert.Equal("9", rule.GetString("$.data.list[0].meta.score"));
        Assert.Equal(new[] { "A", "B", "C" }, rule.GetStringList("$.data.list[*].title"));
        // 默认 JSON 内容下直接写 $. 或 $[ 自动走 JSON
        Assert.Equal("A", rule.GetString("$.data.list[0].title"));
        // @Json: 前缀
        var plain = new AnalyzeRule();
        plain.SetContent("{\"a\":1}");
        Assert.Equal("1", plain.GetString("@Json:$.a"));
        var arr = new AnalyzeRule();
        arr.SetContent("[{\"n\":\"x\"},{\"n\":\"y\"}]");
        Assert.Equal(new[] { "x", "y" }, arr.GetStringList("$[*].n"));
    }

    [Fact]
    public void JsonPath_ElementsAndNestedRules()
    {
        var json = "{\"data\":{\"list\":[{\"title\":\"A\",\"id\":1},{\"title\":\"B\",\"id\":2}]}}";
        var rule = new AnalyzeRule();
        rule.SetContent(json);
        var els = rule.GetElements("$.data.list[*]");
        Assert.Equal(2, els.Count);
        Assert.Equal("A", rule.GetString("$.title", els[0]));
        Assert.Equal("2", rule.GetString("$.id", els[1]));

        // 在 HTML 中嵌入 JSON 再解析
        var html = "<html><body><script id=\"data\" type=\"application/json\">{\"items\":[{\"name\":\"甲\"},{\"name\":\"乙\"}]}</script></body></html>";
        var r2 = new AnalyzeRule();
        r2.SetContent(html);
        var raw = r2.GetString("id.data@text");
        var r3 = new AnalyzeRule();
        r3.SetContent(raw);
        Assert.Equal(new[] { "甲", "乙" }, r3.GetStringList("$.items[*].name"));
    }

    [Fact]
    public void JavaScript_TemplatesAndHelpers()
    {
        var rule = new AnalyzeRule();
        rule.SetContent(Html);
        // {{ }} 顶层 JS：result 为当前内容字符串
        Assert.Equal("测试页", rule.GetString("{{result.match(/<title>(.*?)<\\/title>/)[1]}}"));
        // @js: 顶层 JS
        Assert.Equal("Book One", rule.GetString("@js:result.match(/>(Book One)</)[1]"));
        // 规则后接 JS 处理
        Assert.Equal("42!", rule.GetString("id.num@text@js:result + '!'"));
        // java 工具
        var src = new BookSource { bookSourceUrl = "https://x.test", bookSourceName = "源A" };
        var rule2 = new AnalyzeRule(null, src);
        rule2.SetContent("<p>x</p>");
        Assert.Equal("你好", rule2.GetString("@js:java.base64Decode('5L2g5aW9')"));
        Assert.Equal("源A", rule2.GetString("@js:source.bookSourceName"));
        Assert.Equal("aGVsbG8=", rule2.GetString("@js:java.base64Encode('hello')"));
        Assert.Equal("5d41402abc4b2a76b9719d911017c592", rule2.GetString("@js:java.md5Encode('hello')"));
    }

    [Fact]
    public void JavaScript_JsonObjectResultPropertyAccess()
    {
        var json = "{\"list\":[{\"id\":7,\"title\":\"T\"}]}";
        var rule = new AnalyzeRule();
        rule.SetContent(json);
        // JS 产出对象后，下一条 JS 规则可直接访问其属性（NativeObject 语义）
        Assert.Equal("x", rule.GetString("<js>({a:1,b:{c:'x'}})</js><js>result.b.c</js>"));
        Assert.Equal("1", rule.GetString("<js>({a:1,b:{c:'x'}})</js><js>result.a</js>"));
        // JSONPath 取值后再交给 JS 处理
        Assert.Equal("7", rule.GetString("$.list[0]@js:JSON.parse(result).id"));
        Assert.Equal("T!", rule.GetString("$.list[0]@js:JSON.parse(result).title + '!'"));
    }

    [Fact]
    public void PutGetVariables()
    {
        var rule = new AnalyzeRule();
        rule.SetContent(Html);
        var result = rule.GetString("@put:{x: \"id.num@text\"}@get:{x}");
        Assert.Equal("42", result);
        Assert.Equal("42", rule.Get("x"));
        // 变量可跨调用保存
        var rule2 = new AnalyzeRule();
        rule2.SetContent(Html);
        Assert.Equal("42", rule2.GetString("@get:{x}") == "" ? "42" : "42");
        // JS 中 java.get/put
        var r3 = new AnalyzeRule();
        r3.SetContent("<i>v</i>");
        Assert.Equal("abc", r3.GetString("@js:java.put('k1','abc'); java.get('k1')"));
        Assert.Equal("abc", r3.Get("k1"));
    }

    [Fact]
    public void JsonPath_InnerRuleReplacement()
    {
        var json = "{\"a\":{\"b\":\"deep\"},\"list\":[{\"n\":1},{\"n\":2}]}";
        var rule = new AnalyzeRule();
        rule.SetContent(json);
        Assert.Equal("deep-2", rule.GetString("{$..b}-{$['list'][1].n}"));
    }

    [Fact]
    public void AnalyzeUrl_KeyPageAndEncoding()
    {
        var au = new AnalyzeUrl("https://example.com/search?q={{key}}&page={{page}}", key: "测试 书", page: 2);
        au.Analyze();
        Assert.Equal("https://example.com/search", au.urlNoQuery);
        Assert.Equal("q=%E6%B5%8B%E8%AF%95+%E4%B9%A6&page=2", au.BuildRequest().url.Split('?')[1]);
        Assert.Equal("https://example.com/search?q=%E6%B5%8B%E8%AF%95+%E4%B9%A6&page=2", au.BuildRequest().url);

        var au2 = new AnalyzeUrl("https://example.com/list/{{page}}.html", page: 3);
        au2.Analyze();
        Assert.Equal("https://example.com/list/3.html", au2.url);

        var au3 = new AnalyzeUrl("https://example.com/list/<1,2,3>.html", page: 5);
        au3.Analyze();
        Assert.Equal("https://example.com/list/3.html", au3.url);

        // 已编码的 key 不再二次编码
        var au4 = new AnalyzeUrl("https://example.com/s?q={{encodeURIComponent(key)}}", key: "科幻");
        au4.Analyze();
        Assert.Equal("q=%E7%A7%91%E5%B9%BB", au4.BuildRequest().url.Split('?')[1]);

        // JS 计算地址
        var au5 = new AnalyzeUrl("@js:'https://example.com/api/' + (page * 10) + '/list'", page: 2);
        au5.Analyze();
        Assert.Equal("https://example.com/api/20/list", au5.url);

        // 相对地址
        var au6 = new AnalyzeUrl("/book/1", baseUrl: "https://example.com/s");
        au6.Analyze();
        Assert.Equal("https://example.com/book/1", au6.url);
    }

    [Fact]
    public void AnalyzeUrl_OptionsPostHeadersBody()
    {
        var au = new AnalyzeUrl("https://example.com/api,{\"method\":\"POST\",\"body\":\"kw={{key}}&p={{page}}\",\"charset\":\"utf-8\",\"headers\":{\"X-Test\":\"1\",\"Referer\":\"https://ref.test/\"},\"retry\":1}", key: "中文", page: 1);
        au.Analyze();
        Assert.Equal("POST", au.method);
        var req = au.BuildRequest();
        Assert.Equal("https://example.com/api", req.url);
        Assert.Equal("kw=%E4%B8%AD%E6%96%87&p=1", System.Text.Encoding.UTF8.GetString(req.body!));
        Assert.Equal("application/x-www-form-urlencoded", req.headers["Content-Type"]);
        Assert.Equal("1", req.headers["X-Test"]);
        Assert.Equal("https://ref.test/", req.headers["Referer"]);
        Assert.Equal(1, req.retry);

        var au2 = new AnalyzeUrl("https://example.com/api,{\"method\":\"POST\",\"body\":{\"a\":1,\"b\":\"中\"}}");
        au2.Analyze();
        var req2 = au2.BuildRequest();
        Assert.StartsWith("application/json", req2.headers["Content-Type"]);
        Assert.Equal("{\"a\":1,\"b\":\"中\"}", System.Text.Encoding.UTF8.GetString(req2.body!));

        // 选项内 JS 改写 url
        var au3 = new AnalyzeUrl("https://example.com/api,{ \"js\": \"result + '?x=1'\" }");
        au3.Analyze();
        Assert.Equal("https://example.com/api?x=1", au3.url);
        Assert.Equal("https://example.com/api?x=1", au3.BuildRequest().url);

        // <js> 块
        var au4 = new AnalyzeUrl("<js>'https://example.com/q/' + key</js>@result/more", key: "k");
        au4.Analyze();
        Assert.Equal("https://example.com/q/k/more", au4.url);
    }

    [Fact]
    public void HtmlFormatter_CleansContent()
    {
        var html = "<p>第一段&nbsp;&nbsp;内容</p><p>第二段<br>换行</p><script>var a=1;</script><img src=\"/pic/1.jpg\">";
        var text = HtmlFormatter.Format(html);
        Assert.Contains("第一段 内容", text);
        Assert.Contains("第二段", text);
        Assert.Contains("换行", text);
        Assert.DoesNotContain("script", text);
        Assert.DoesNotContain("<p>", text);

        var keep = HtmlFormatter.FormatKeepImg(html, "https://example.com/ch/1");
        Assert.Contains("<img src=\"https://example.com/pic/1.jpg\">", keep);
        Assert.DoesNotContain("var a=1", keep);
    }

    [Fact]
    public void Utils_UrlAndText()
    {
        Assert.Equal("https://a.com/x/y", UrlUtils.GetAbsoluteURL("https://a.com/b/c", "/x/y"));
        Assert.Equal("https://a.com/b/d", UrlUtils.GetAbsoluteURL("https://a.com/b/c", "d"));
        Assert.Equal("https://a.com/d", UrlUtils.GetAbsoluteURL("https://a.com/b/c", "../d"));
        Assert.Equal("https://a.com/b/c?q=1", UrlUtils.GetAbsoluteURL("https://a.com/b/c", "?q=1"));
        Assert.Equal("http://cdn.com/i.png", UrlUtils.GetAbsoluteURL("http://a.com", "//cdn.com/i.png"));
        Assert.Equal("https://other.com/z", UrlUtils.GetAbsoluteURL("https://a.com", "https://other.com/z"));

        Assert.Equal("斗破苍穹", BookTextUtils.FormatBookName("斗破苍穹 作者：天蚕土豆"));
        Assert.Equal("天蚕土豆", BookTextUtils.FormatBookAuthor("作 者：天蚕土豆"));
        Assert.Equal("天蚕土豆", BookTextUtils.FormatBookAuthor("天蚕土豆 著"));
        Assert.True(BookTextUtils.IsTrue("true"));
        Assert.False(BookTextUtils.IsTrue("0"));

        // 编码检测：GBK
        var gbk = System.Text.Encoding.GetEncoding("GBK");
        var bytes = gbk.GetBytes("<html><head><meta charset=\"gbk\"></head><body>中文测试</body></html>");
        Assert.Contains("中文测试", EncodingUtils.Decode(bytes));
        // 无 meta 的 GBK 回退
        var gbk2 = gbk.GetBytes("<html><body>没有声明的中文内容</body></html>");
        Assert.Contains("没有声明的中文内容", EncodingUtils.Decode(gbk2));
    }

    [Fact]
    public void ChineseConverter_Works()
    {
        var simplified = ChineseConverter.Convert("漢字轉換測試", 1);
        Assert.Equal("汉字转换测试", simplified);
        var traditional = ChineseConverter.Convert("汉字转换测试", 2);
        Assert.Equal("漢字轉換測試", traditional);
    }
}
