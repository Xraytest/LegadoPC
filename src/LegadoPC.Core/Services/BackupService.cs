using System.IO.Compression;
using System.Text;
using LegadoPC.Core.Models;
using LegadoPC.Core.Storage;
using Newtonsoft.Json;

namespace LegadoPC.Core.Services;

public sealed class BackupSummary
{
    public int books { get; set; }
    public int sources { get; set; }
    public int replaceRules { get; set; }
    public int bookmarks { get; set; }
    public int rssSources { get; set; }
    public int rssArticles { get; set; }
    public int ttsSources { get; set; }
    public int covers { get; set; }
}

/// <summary>备份与恢复：导出核心数据与封面为 zip；导入时按主键合并。</summary>
public sealed class BackupService
{
    private readonly DataStore _store;
    private static readonly string[] DataFiles =
    {
        "books.json", "sources.json", "replace_rules.json", "bookmarks.json",
        "rss_sources.json", "rss_articles.json", "tts_sources.json", "settings.json", "search_keywords.json",
        "reading_sessions.json", "variables.json"
    };

    public BackupService(DataStore store) { _store = store; }

    public void Export(string zipPath)
    {
        _store.SaveBooks();
        _store.SaveSources();
        _store.SaveReplaceRules();
        _store.SaveBookmarks();
        _store.SaveRss();
        _store.SaveTtsSources();
        _store.SaveSettings();
        _store.SaveSearchKeywords();
        _store.SaveReadingSessions();
        _store.SaveVariables();

        if (File.Exists(zipPath)) File.Delete(zipPath);
        var dir = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var manifest = zip.CreateEntry("manifest.json");
        using (var sw = new StreamWriter(manifest.Open(), new UTF8Encoding(false)))
        {
            sw.Write(JsonConvert.SerializeObject(new { app = "LegadoPC", format = 1, exportedAt = DateTimeOffset.Now.ToString("o") }, Formatting.Indented));
        }
        foreach (var name in DataFiles)
        {
            var path = Path.Combine(_store.Root, name);
            if (File.Exists(path)) zip.CreateEntryFromFile(path, "data/" + name, CompressionLevel.Optimal);
        }
        var covers = Path.Combine(_store.Root, "covers");
        if (Directory.Exists(covers))
        {
            foreach (var f in Directory.EnumerateFiles(covers))
            {
                if (f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                zip.CreateEntryFromFile(f, "data/covers/" + Path.GetFileName(f), CompressionLevel.Optimal);
            }
        }
    }

    public BackupSummary Import(string zipPath, bool merge = true)
    {
        var summary = new BackupSummary();
        if (!File.Exists(zipPath)) throw new FileNotFoundException("备份文件不存在", zipPath);
        using var zip = ZipFile.OpenRead(zipPath);
        var entries = zip.Entries.ToDictionary(e => e.FullName.Replace('\\', '/'), e => e, StringComparer.OrdinalIgnoreCase);

        T? ReadJson<T>(string name) where T : class
        {
            if (!entries.TryGetValue("data/" + name, out var e)) return null;
            using var sr = new StreamReader(e.Open(), Encoding.UTF8);
            var text = sr.ReadToEnd();
            try { return JsonConvert.DeserializeObject<T>(text, Models.Settings.DefaultSettings); }
            catch { return null; }
        }

        // 校验：至少包含一种可识别数据或 manifest
        var isBackup = entries.ContainsKey("manifest.json") || DataFiles.Any(f => entries.ContainsKey("data/" + f));
        if (!isBackup) throw new InvalidDataException("不是有效的 LegadoPC 备份文件");

        var books = ReadJson<List<Book>>("books.json");
        if (books != null)
        {
            lock (_store)
            {
                foreach (var b in books)
                {
                    if (merge)
                    {
                        var idx = _store.Books.FindIndex(x => x.bookUrl == b.bookUrl);
                        if (idx >= 0) _store.Books[idx] = b; else _store.Books.Add(b);
                    }
                    else _store.Books.Add(b);
                }
            }
            summary.books = books.Count;
            _store.SaveBooks();
        }
        var sources = ReadJson<List<BookSource>>("sources.json");
        if (sources != null)
        {
            lock (_store)
            {
                foreach (var s in sources)
                {
                    var idx = _store.Sources.FindIndex(x => x.bookSourceUrl == s.bookSourceUrl);
                    if (idx >= 0) _store.Sources[idx] = s; else _store.Sources.Add(s);
                }
            }
            summary.sources = sources.Count;
            _store.SaveSources();
        }
        var rules = ReadJson<List<ReplaceRule>>("replace_rules.json");
        if (rules != null)
        {
            lock (_store)
            {
                foreach (var r in rules)
                {
                    var idx = _store.ReplaceRules.FindIndex(x => x.id == r.id);
                    if (idx >= 0) _store.ReplaceRules[idx] = r; else _store.ReplaceRules.Add(r);
                }
            }
            summary.replaceRules = rules.Count;
            _store.SaveReplaceRules();
        }
        var bookmarks = ReadJson<List<Bookmark>>("bookmarks.json");
        if (bookmarks != null)
        {
            lock (_store)
            {
                foreach (var b in bookmarks)
                {
                    if (_store.Bookmarks.All(x => x.id != b.id)) _store.Bookmarks.Add(b);
                }
            }
            summary.bookmarks = bookmarks.Count;
            _store.SaveBookmarks();
        }
        var rssSources = ReadJson<List<RssSource>>("rss_sources.json");
        if (rssSources != null)
        {
            lock (_store)
            {
                foreach (var s in rssSources)
                {
                    var idx = _store.RssSources.FindIndex(x => x.rssSourceUrl == s.rssSourceUrl);
                    if (idx >= 0) _store.RssSources[idx] = s; else _store.RssSources.Add(s);
                }
            }
            summary.rssSources = rssSources.Count;
        }
        var rssArticles = ReadJson<List<RssArticle>>("rss_articles.json");
        if (rssArticles != null)
        {
            lock (_store)
            {
                foreach (var a in rssArticles)
                {
                    if (_store.RssArticles.All(x => x.id != a.id)) _store.RssArticles.Add(a);
                }
            }
            summary.rssArticles = rssArticles.Count;
        }
        _store.SaveRss();

        var ttsSources = ReadJson<List<HttpTtsSource>>("tts_sources.json");
        if (ttsSources != null)
        {
            lock (_store)
            {
                foreach (var t in ttsSources)
                {
                    var idx = _store.HttpTtsSources.FindIndex(x => x.id == t.id);
                    if (idx >= 0) _store.HttpTtsSources[idx] = t; else _store.HttpTtsSources.Add(t);
                }
            }
            summary.ttsSources = ttsSources.Count;
            _store.SaveTtsSources();
        }

        var settings = ReadJson<AppSettings>("settings.json");
        if (settings != null)
        {
            _store.SetSettings(settings);
        }
        var keywords = ReadJson<List<SearchKeyword>>("search_keywords.json");
        if (keywords != null)
        {
            lock (_store)
            {
                foreach (var k in keywords)
                    if (_store.SearchKeywords.All(x => x.word != k.word)) _store.SearchKeywords.Add(k);
            }
            _store.SaveSearchKeywords();
        }
        var sessions = ReadJson<List<ReadingSession>>("reading_sessions.json");
        if (sessions != null)
        {
            lock (_store)
            {
                foreach (var s in sessions)
                {
                    if (!_store.ReadingSessions.Any(x => x.startAt == s.startAt && x.bookUrl == s.bookUrl && x.endAt == s.endAt))
                        _store.ReadingSessions.Add(s);
                }
            }
            _store.SaveReadingSessions();
        }
        var variables = ReadJson<Dictionary<string, string>>("variables.json");
        if (variables != null)
        {
            foreach (var kv in variables) _store.ExtendedVariables[kv.Key] = kv.Value;
            _store.SaveVariables();
        }

        // 封面
        var coversDir = Path.Combine(_store.Root, "covers");
        Directory.CreateDirectory(coversDir);
        foreach (var kv in entries)
        {
            if (!kv.Key.StartsWith("data/covers/", StringComparison.OrdinalIgnoreCase)) continue;
            var fileName = kv.Key["data/covers/".Length..];
            if (fileName.Length == 0 || fileName.Contains('/') || fileName.Contains('\\')) continue;
            try
            {
                kv.Value.ExtractToFile(Path.Combine(coversDir, fileName), true);
                summary.covers++;
            }
            catch { }
        }
        return summary;
    }
}
