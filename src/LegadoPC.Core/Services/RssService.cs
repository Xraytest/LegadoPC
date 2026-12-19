using System.Xml.Linq;
using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Storage;
using LegadoPC.Core.Utils;
using Newtonsoft.Json.Linq;

namespace LegadoPC.Core.Services;

/// <summary>RSS/Atom 订阅抓取与解析（原生 XDocument，不使用 WebView）。</summary>
public sealed class RssService
{
    private readonly DataStore _store;
    private readonly RuleRuntime _runtime;

    public RssService(DataStore store, RuleRuntime runtime)
    {
        _store = store;
        _runtime = runtime;
    }

    public async Task<(int added, string? error)> FetchAsync(RssSource source, CancellationToken ct = default)
    {
        try
        {
            var headers = AnalyzeUrl.ParseHeaderJson(source.header) ?? new Dictionary<string, string>();
            var req = new Http.FetchRequest
            {
                url = source.rssSourceUrl,
                method = "GET",
                headers = headers,
                timeoutMs = _runtime.Http.DefaultTimeoutMs
            };
            var res = await _runtime.Http.FetchAsync(req, ct).ConfigureAwait(false);
            if (res.error != null) return (0, res.error);
            if (res.statusCode >= 400) return (0, $"HTTP {res.statusCode}");
            var articles = ParseFeed(res.body, res.url);
            var added = 0;
            lock (_store)
            {
                foreach (var article in articles)
                {
                    if (string.IsNullOrWhiteSpace(article.title)) continue;
                    var dup = _store.RssArticles.Any(a => a.rssSourceUrl == source.rssSourceUrl &&
                        ((!string.IsNullOrEmpty(article.link) && a.link == article.link) ||
                         (string.IsNullOrEmpty(article.link) && a.title == article.title && a.pubDate == article.pubDate)));
                    if (dup) continue;
                    _store.RssArticles.Add(article);
                    added++;
                }
                source.lastUpdateTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _store.SaveRss();
            }
            return (added, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return (0, ex.Message);
        }
    }

    public static List<RssArticle> ParseFeed(string body, string? sourceUrl)
    {
        var result = new List<RssArticle>();
        if (string.IsNullOrWhiteSpace(body)) return result;
        var trimmed = body.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            // JSON Feed
            try
            {
                var token = JToken.Parse(trimmed);
                var items = token is JArray arr ? arr : (token["items"] as JArray ?? new JArray());
                foreach (var item in items.OfType<JObject>())
                {
                    var a = new RssArticle
                    {
                        title = item["title"]?.ToString() ?? "",
                        link = item["url"]?.ToString() ?? item["external_url"]?.ToString(),
                        content = item["content_html"]?.ToString() ?? item["content_text"]?.ToString(),
                        description = item["summary"]?.ToString(),
                        pubDate = item["date_published"]?.ToString(),
                        author = item["authors"]?.FirstOrDefault()?["name"]?.ToString(),
                        image = item["image"]?.ToString() ?? item["banner_image"]?.ToString(),
                        rssSourceUrl = sourceUrl ?? ""
                    };
                    result.Add(a);
                }
                return result;
            }
            catch { return result; }
        }
        try
        {
            // 清理可能存在的非法控制字符
            var cleaned = new string(body.Where(c => c == '\n' || c == '\r' || c == '\t' || c >= 0x20).ToArray());
            var doc = XDocument.Parse(cleaned, LoadOptions.None);
            var root = doc.Root;
            if (root == null) return result;
            var rootName = root.Name.LocalName;
            if (rootName.Equals("rss", StringComparison.OrdinalIgnoreCase))
            {
                var channel = root.Elements().FirstOrDefault(e => e.Name.LocalName == "channel") ?? root;
                foreach (var item in channel.Elements().Where(e => e.Name.LocalName == "item"))
                {
                    string? Val(params string[] names) => item.Elements().FirstOrDefault(e => names.Contains(e.Name.LocalName))?.Value?.Trim();
                    var enclosure = item.Elements().FirstOrDefault(e => e.Name.LocalName == "enclosure");
                    var media = item.Elements().FirstOrDefault(e => e.Name.LocalName == "content" && e.Name.NamespaceName.Contains("search.yahoo"));
                    var a = new RssArticle
                    {
                        title = HtmlUtils.StripHtml(Val("title")),
                        link = Val("link", "guid") ?? "",
                        description = Val("description", "summary"),
                        content = Val("encoded", "content") ?? Val("description"),
                        author = Val("creator", "author"),
                        pubDate = Val("pubDate", "published", "updated", "date"),
                        image = enclosure?.Attribute("url")?.Value ?? media?.Attribute("url")?.Value,
                        rssSourceUrl = sourceUrl ?? ""
                    };
                    result.Add(a);
                }
            }
            else if (rootName.Equals("feed", StringComparison.OrdinalIgnoreCase))
            {
                // Atom
                foreach (var entry in root.Elements().Where(e => e.Name.LocalName == "entry"))
                {
                    string? Val(params string[] names) => entry.Elements().FirstOrDefault(e => names.Contains(e.Name.LocalName))?.Value?.Trim();
                    var link = entry.Elements().Where(e => e.Name.LocalName == "link")
                        .OrderBy(e => e.Attribute("rel")?.Value == "alternate" ? 0 : 1)
                        .Select(e => e.Attribute("href")?.Value).FirstOrDefault();
                    var author = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "author")
                        ?.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value;
                    var contentEl = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "content");
                    var content = contentEl?.Value ?? Val("summary");
                    var a = new RssArticle
                    {
                        title = HtmlUtils.StripHtml(Val("title")),
                        link = link ?? "",
                        description = Val("summary"),
                        content = content,
                        author = author,
                        pubDate = Val("published", "updated"),
                        rssSourceUrl = sourceUrl ?? ""
                    };
                    result.Add(a);
                }
            }
        }
        catch
        {
            // 解析失败返回空
        }
        return result;
    }
}
