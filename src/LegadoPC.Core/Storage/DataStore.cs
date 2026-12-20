using System.Text;
using LegadoPC.Core.Models;
using LegadoPC.Core.Utils;
using Newtonsoft.Json;

namespace LegadoPC.Core.Storage;

/// <summary>本地数据仓库：JSON 持久化 + 章节/封面缓存（线程安全、原子写入）。</summary>
public sealed class DataStore
{
    private readonly object _lock = new();
    public string Root { get; }
    private string ChaptersDir => Path.Combine(Root, "chapters");
    private string CoversDir => Path.Combine(Root, "covers");
    private string CacheDir => Path.Combine(Root, "cache");

    public List<Book> Books { get; private set; } = new();
    public List<BookSource> Sources { get; private set; } = new();
    public List<ReplaceRule> ReplaceRules { get; private set; } = new();
    public List<Bookmark> Bookmarks { get; private set; } = new();
    public List<RssSource> RssSources { get; private set; } = new();
    public List<HttpTtsSource> HttpTtsSources { get; private set; } = new();
    public List<RssArticle> RssArticles { get; private set; } = new();
    public List<SearchKeyword> SearchKeywords { get; private set; } = new();
    public List<ReadingSession> ReadingSessions { get; private set; } = new();
    public Dictionary<string, string> ExtendedVariables { get; private set; } = new();
    public AppSettings Settings { get; private set; } = new();

    public void SetSettings(AppSettings settings)
    {
        Settings = settings ?? new AppSettings();
        SaveSettings();
    }

    public DataStore(string? root = null)
    {
        Root = string.IsNullOrWhiteSpace(root)
            ? Environment.GetEnvironmentVariable("LEGADOPC_DATA_DIR") is { Length: > 0 } env ? env : DefaultRoot()
            : root;
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ChaptersDir);
        Directory.CreateDirectory(CoversDir);
        Directory.CreateDirectory(CacheDir);
        LoadAll();
    }

    public static string DefaultRoot()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LegadoPC");
    }

    private string FilePath(string name) => Path.Combine(Root, name);

    private T Load<T>(string name, Func<T> fallback) where T : class
    {
        var path = FilePath(name);
        if (!File.Exists(path)) return fallback();
        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            return JsonConvert.DeserializeObject<T>(json, LegadoPC.Core.Models.Settings.DefaultSettings) ?? fallback();
        }
        catch
        {
            // 文件损坏时备份原文件，避免静默丢失
            try { File.Copy(path, path + ".corrupt", true); } catch { }
            return fallback();
        }
    }

    private void LoadAll()
    {
        lock (_lock)
        {
            Books = Load<List<Book>>("books.json", () => new List<Book>());
            Sources = Load<List<BookSource>>("sources.json", () => new List<BookSource>());
            ReplaceRules = Load<List<ReplaceRule>>("replace_rules.json", () => new List<ReplaceRule>());
            Bookmarks = Load<List<Bookmark>>("bookmarks.json", () => new List<Bookmark>());
            RssSources = Load<List<RssSource>>("rss_sources.json", () => new List<RssSource>());
            HttpTtsSources = Load<List<HttpTtsSource>>("tts_sources.json", () => new List<HttpTtsSource>());
            RssArticles = Load<List<RssArticle>>("rss_articles.json", () => new List<RssArticle>());
            SearchKeywords = Load<List<SearchKeyword>>("search_keywords.json", () => new List<SearchKeyword>());
            ReadingSessions = Load<List<ReadingSession>>("reading_sessions.json", () => new List<ReadingSession>());
            ExtendedVariables = Load<Dictionary<string, string>>("variables.json", () => new Dictionary<string, string>());
            Settings = Load<AppSettings>("settings.json", () => new AppSettings());
        }
    }

    public void Save(string name, object value)
    {
        lock (_lock)
        {
            var path = FilePath(name);
            var tmp = path + ".tmp";
            var json = JsonConvert.SerializeObject(value, Formatting.Indented, LegadoPC.Core.Models.Settings.DefaultSettings);
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
    }

    // ------------------------------------------------------------------ 书籍

    public void SaveBooks() => Save("books.json", Books);
    public void SaveSources() => Save("sources.json", Sources);
    public void SaveReplaceRules() => Save("replace_rules.json", ReplaceRules);
    public void SaveBookmarks() => Save("bookmarks.json", Bookmarks);
    public void SaveRss() { Save("rss_sources.json", RssSources); Save("rss_articles.json", RssArticles); }
    public void SaveTtsSources() => Save("tts_sources.json", HttpTtsSources);
    public void SaveSearchKeywords() => Save("search_keywords.json", SearchKeywords);
    public void SaveReadingSessions() => Save("reading_sessions.json", ReadingSessions);
    public void SaveSettings() => Save("settings.json", Settings);
    public void SaveVariables() => Save("variables.json", ExtendedVariables);

    public Book? GetBook(string bookUrl)
    {
        lock (_lock) return Books.FirstOrDefault(b => b.bookUrl == bookUrl);
    }

    public List<Book> SnapshotBooks()
    {
        lock (_lock) return Books.ToList();
    }

    public void UpsertBook(Book book)
    {
        lock (_lock)
        {
            var index = Books.FindIndex(b => b.bookUrl == book.bookUrl);
            if (index >= 0) Books[index] = book; else Books.Add(book);
        }
        SaveBooks();
    }

    public void RemoveBook(string bookUrl)
    {
        lock (_lock)
        {
            Books.RemoveAll(b => b.bookUrl == bookUrl);
            Bookmarks.RemoveAll(b => b.bookUrl == bookUrl);
        }
        SaveBooks();
        SaveBookmarks();
        DeleteBookCache(bookUrl);
    }

    public void AddBookmark(Bookmark bookmark)
    {
        lock (_lock) Bookmarks.Add(bookmark);
        SaveBookmarks();
    }

    public void RemoveBookmark(string id)
    {
        lock (_lock) Bookmarks.RemoveAll(b => b.id == id);
        SaveBookmarks();
    }

    public List<Bookmark> GetBookmarks(string bookUrl)
    {
        lock (_lock) return Bookmarks.Where(b => b.bookUrl == bookUrl).OrderBy(b => b.chapterIndex).ThenBy(b => b.position).ToList();
    }

    // ------------------------------------------------------------------ 书源

    public void UpsertSource(BookSource source)
    {
        lock (_lock)
        {
            var index = Sources.FindIndex(s => s.bookSourceUrl == source.bookSourceUrl);
            if (index >= 0) Sources[index] = source; else Sources.Add(source);
        }
        SaveSources();
    }

    public void RemoveSource(string url)
    {
        lock (_lock) Sources.RemoveAll(s => s.bookSourceUrl == url);
        SaveSources();
    }

    // ------------------------------------------------------------------ 替换规则

    public void UpsertReplaceRule(ReplaceRule rule)
    {
        lock (_lock)
        {
            var index = ReplaceRules.FindIndex(r => r.id == rule.id);
            if (index >= 0) ReplaceRules[index] = rule; else ReplaceRules.Add(rule);
        }
        SaveReplaceRules();
    }

    public void RemoveReplaceRule(long id)
    {
        lock (_lock) ReplaceRules.RemoveAll(r => r.id == id);
        SaveReplaceRules();
    }

    // ------------------------------------------------------------------ 阅读记录/会话

    public void AddReadingSession(ReadingSession session)
    {
        lock (_lock) ReadingSessions.Add(session);
        SaveReadingSessions();
    }

    public long GetTotalReadingSeconds()
    {
        lock (_lock) return ReadingSessions.Sum(s => s.seconds);
    }

    public long GetBookReadingSeconds(string bookUrl)
    {
        lock (_lock) return ReadingSessions.Where(s => s.bookUrl == bookUrl).Sum(s => s.seconds);
    }

    public void AddSearchKeyword(string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        lock (_lock)
        {
            SearchKeywords.RemoveAll(k => k.word == word);
            SearchKeywords.Insert(0, new SearchKeyword { word = word, time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            if (SearchKeywords.Count > 50) SearchKeywords.RemoveRange(50, SearchKeywords.Count - 50);
        }
        SaveSearchKeywords();
    }

    // ------------------------------------------------------------------ 章节缓存

    public string GetBookCacheDir(string bookUrl) => Path.Combine(ChaptersDir, BookTextUtils.Sha1Hex(bookUrl));

    public string GetChapterCachePath(string bookUrl, int index) => Path.Combine(GetBookCacheDir(bookUrl), index + ".txt");

    public bool HasCachedChapter(string bookUrl, int index) => File.Exists(GetChapterCachePath(bookUrl, index));

    public void SaveChapterContent(string bookUrl, int index, string content)
    {
        try
        {
            var dir = GetBookCacheDir(bookUrl);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, index + ".txt");
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
        catch
        {
            // 缓存失败不影响阅读
        }
    }

    public string? GetCachedChapterContent(string bookUrl, int index)
    {
        try
        {
            var path = GetChapterCachePath(bookUrl, index);
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        }
        catch { return null; }
    }

    public List<int> GetCachedChapterIndices(string bookUrl)
    {
        var result = new List<int>();
        var dir = GetBookCacheDir(bookUrl);
        if (!Directory.Exists(dir)) return result;
        foreach (var f in Directory.EnumerateFiles(dir, "*.txt"))
        {
            if (int.TryParse(Path.GetFileNameWithoutExtension(f), out var idx)) result.Add(idx);
        }
        result.Sort();
        return result;
    }

    public void DeleteBookCache(string bookUrl)
    {
        try
        {
            var dir = GetBookCacheDir(bookUrl);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch { }
    }

    public void ClearChapterCache()
    {
        try
        {
            if (Directory.Exists(ChaptersDir)) Directory.Delete(ChaptersDir, true);
            Directory.CreateDirectory(ChaptersDir);
        }
        catch { }
    }

    // ------------------------------------------------------------------ 封面缓存

    public string? GetCoverPath(string? coverUrl)
    {
        if (string.IsNullOrWhiteSpace(coverUrl)) return null;
        var path = Path.Combine(CoversDir, BookTextUtils.Sha1Hex(coverUrl) + ".img");
        return File.Exists(path) && new FileInfo(path).Length > 0 ? path : null;
    }

    public string SaveCover(string coverUrl, byte[] bytes)
    {
        var dir = CoversDir;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, BookTextUtils.Sha1Hex(coverUrl) + ".img");
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, true);
        }
        catch { }
        return path;
    }

    public void ClearCoverCache()
    {
        try
        {
            if (Directory.Exists(CoversDir)) Directory.Delete(CoversDir, true);
            Directory.CreateDirectory(CoversDir);
        }
        catch { }
    }

    public long GetCacheSizeBytes()
    {
        long total = 0;
        foreach (var dir in new[] { ChaptersDir, CoversDir, CacheDir })
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                total += Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            }
            catch { }
        }
        return total;
    }

    public string TtsCacheDir => Path.Combine(CacheDir, "tts");

    public void ClearTtsCache()
    {
        try { if (Directory.Exists(TtsCacheDir)) Directory.Delete(TtsCacheDir, true); } catch { }
        Directory.CreateDirectory(TtsCacheDir);
    }

    public (int files, long bytes) GetTtsCacheStats()
    {
        try
        {
            if (!Directory.Exists(TtsCacheDir)) return (0, 0);
            var files = Directory.GetFiles(TtsCacheDir);
            return (files.Length, files.Sum(f => new FileInfo(f).Length));
        }
        catch { return (0, 0); }
    }

    public void ClearAllCaches()
    {
        ClearChapterCache();
        ClearCoverCache();
        try { if (Directory.Exists(CacheDir)) Directory.Delete(CacheDir, true); } catch { }
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(TtsCacheDir);
    }

    // ------------------------------------------------------------------ HTTP TTS 服务

    public void UpsertTtsSource(HttpTtsSource source)
    {
        lock (_lock)
        {
            var index = HttpTtsSources.FindIndex(s => s.id == source.id);
            if (index >= 0) HttpTtsSources[index] = source; else HttpTtsSources.Add(source);
        }
        SaveTtsSources();
    }

    public void RemoveTtsSource(long id)
    {
        lock (_lock) HttpTtsSources.RemoveAll(s => s.id == id);
        SaveTtsSources();
    }

    /// <summary>解析 HTTP TTS 服务 JSON（单个对象、数组、{httpTTS:[...]} 或 Legado 导出格式）。</summary>
    public static List<HttpTtsSource> ParseTtsSourcesJson(string json, out List<string> errors)
    {
        errors = new List<string>();
        var result = new List<HttpTtsSource>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var token = Newtonsoft.Json.Linq.JToken.Parse(json);
            IEnumerable<Newtonsoft.Json.Linq.JToken> items;
            if (token is Newtonsoft.Json.Linq.JArray arr) items = arr;
            else if (token is Newtonsoft.Json.Linq.JObject jo)
            {
                if (jo["httpTTS"] is Newtonsoft.Json.Linq.JArray inner) items = inner;
                else if (jo["httpTts"] is Newtonsoft.Json.Linq.JArray inner2) items = inner2;
                else items = new[] { token };
            }
            else { errors.Add("不是有效的 TTS 服务 JSON"); return result; }
            foreach (var item in items)
            {
                try
                {
                    var src = item.ToObject<HttpTtsSource>(JsonSerializer.Create(Models.Settings.DefaultSettings));
                    if (src == null || string.IsNullOrWhiteSpace(src.url)) { errors.Add("TTS 服务缺少 url，已跳过"); continue; }
                    if (string.IsNullOrWhiteSpace(src.name)) src.name = src.url;
                    result.Add(src);
                }
                catch (Exception ex) { errors.Add($"TTS 服务解析失败：{ex.Message}"); }
            }
        }
        catch (Exception ex) { errors.Add("JSON 解析失败：" + ex.Message); }
        return result;
    }

    public static string TtsSourcesToJson(IEnumerable<HttpTtsSource> sources)
    {
        return JsonConvert.SerializeObject(sources.ToList(), Formatting.Indented, Models.Settings.DefaultSettings);
    }

    // ------------------------------------------------------------------ 书源导入导出辅助

    /// <summary>解析书源 JSON 文本（支持单个对象、数组、{bookSources:[...]}、换行分隔 JSON）。</summary>
    public static List<BookSource> ParseSourcesJson(string json, out List<string> errors)
    {
        errors = new List<string>();
        var result = new List<BookSource>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var token = Newtonsoft.Json.Linq.JToken.Parse(json);
            IEnumerable<Newtonsoft.Json.Linq.JToken> items;
            if (token is Newtonsoft.Json.Linq.JArray arr) items = arr;
            else if (token is Newtonsoft.Json.Linq.JObject jo)
            {
                if (jo["bookSources"] is Newtonsoft.Json.Linq.JArray inner) items = inner;
                else items = new[] { token };
            }
            else
            {
                errors.Add("不是有效的书源 JSON");
                return result;
            }
            foreach (var item in items)
            {
                try
                {
                    var source = item.ToObject<BookSource>(JsonSerializer.Create(Models.Settings.DefaultSettings));
                    if (source == null || string.IsNullOrWhiteSpace(source.bookSourceUrl))
                    {
                        errors.Add("书源缺少 bookSourceUrl，已跳过");
                        continue;
                    }
                    result.Add(source);
                }
                catch (Exception ex)
                {
                    errors.Add($"书源解析失败：{ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add("JSON 解析失败：" + ex.Message);
        }
        return result;
    }

    public static string SourcesToJson(IEnumerable<BookSource> sources)
    {
        return JsonConvert.SerializeObject(sources.ToList(), Formatting.Indented, Models.Settings.DefaultSettings);
    }
}
