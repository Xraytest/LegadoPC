using Newtonsoft.Json;

namespace LegadoPC.Core.Models;

/// <summary>Settings 承载 JSON 全局序列化配置。</summary>
public static class Settings
{
    public static readonly JsonSerializerSettings DefaultSettings = Create();

    public static JsonSerializerSettings Create()
    {
        return new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            DateParseHandling = DateParseHandling.None,
            FloatParseHandling = FloatParseHandling.Decimal,
            CheckAdditionalContent = false,
            Converters = { new FlexibleObjectConverter<SearchRule>(), new FlexibleObjectConverter<ExploreRule>(), new FlexibleObjectConverter<BookInfoRule>(), new FlexibleObjectConverter<TocRule>(), new FlexibleObjectConverter<ContentRule>() }
        };
    }
}

public class Book
{
    public string bookUrl { get; set; } = "";
    public string name { get; set; } = "";
    public string author { get; set; } = "";
    public string? kind { get; set; }
    public string? customTag { get; set; }
    public string? coverUrl { get; set; }
    public string? customCoverUrl { get; set; }
    public string? intro { get; set; }
    public string? customIntro { get; set; }
    public string? charset { get; set; }
    public int type { get; set; } = BookType.Text;
    public long group { get; set; }
    public string? latestChapterTitle { get; set; }
    public long latestChapterTime { get; set; }
    public long lastCheckTime { get; set; }
    public int totalChapterNum { get; set; }
    public string? durChapterTitle { get; set; }
    public int durChapterIndex { get; set; }
    public int durChapterPos { get; set; }
    public long durChapterTime { get; set; }
    public bool canUpdate { get; set; } = true;
    public int order { get; set; }
    public string origin { get; set; } = BookType.LocalTag;
    public string originName { get; set; } = "本地";
    public int originOrder { get; set; }
    public bool useReplaceRule { get; set; } = true;
    public bool reverseToc { get; set; }
    public bool pinned { get; set; }
    public bool isLocal => origin == BookType.LocalTag;
    public Dictionary<string, string> variable { get; set; } = new();

    [JsonIgnore] public string? wordCount { get; set; }
    [JsonIgnore] public string? infoHtml { get; set; }
    [JsonIgnore] public string? tocUrl { get; set; }
    [JsonIgnore] public string? tocHtml { get; set; }

    public string? getVariable(string key) => variable.TryGetValue(key, out var v) ? v : null;
    public void putVariable(string key, string value) => variable[key] = value;
}

public class BookChapter
{
    public string url { get; set; } = "";
    public string title { get; set; } = "";
    public bool isVolume { get; set; }
    public string baseUrl { get; set; } = "";
    public string bookUrl { get; set; } = "";
    public int index { get; set; }
    public bool isVip { get; set; }
    public bool isPay { get; set; }
    public string? tag { get; set; }
    public string? wordCount { get; set; }
    public long? start { get; set; }
    public long? end { get; set; }
    public Dictionary<string, string> variable { get; set; } = new();

    public string? getVariable(string key) => variable.TryGetValue(key, out var v) ? v : null;
    public void putVariable(string key, string value) => variable[key] = value;

    public string getAbsoluteURL()
    {
        if (string.IsNullOrEmpty(url)) return baseUrl;
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return url;
        return Utils.UrlUtils.GetAbsoluteURL(baseUrl, url);
    }
}

/// <summary>搜索结果（可聚合多个来源）。</summary>
public class SearchBook
{
    public string bookUrl { get; set; } = "";
    public string name { get; set; } = "";
    public string author { get; set; } = "";
    public string? kind { get; set; }
    public string? intro { get; set; }
    public string? coverUrl { get; set; }
    public string? latestChapterTitle { get; set; }
    public string? wordCount { get; set; }
    public string origin { get; set; } = "";
    public string originName { get; set; } = "";
    public int originOrder { get; set; }
    public int type { get; set; }
    public Dictionary<string, string> variable { get; set; } = new();

    /// <summary>合并结果时记录所有提供该书结果的来源。</summary>
    [JsonIgnore] public List<string> origins { get; set; } = new();
    /// <summary>合并结果时各来源的原始条目（供用户选择来源）。</summary>
    [JsonIgnore] public List<SearchBook> candidates { get; set; } = new();
    [JsonIgnore] public string? infoHtml { get; set; }
}

public class Bookmark
{
    public string id { get; set; } = Guid.NewGuid().ToString("N");
    public string bookUrl { get; set; } = "";
    public int chapterIndex { get; set; }
    public string chapterTitle { get; set; } = "";
    public int position { get; set; }
    public string excerpt { get; set; } = "";
    public string note { get; set; } = "";
    public long createdAt { get; set; } = DateTimeOffset.Now.ToUnixTimeMilliseconds();
}

public class ReplaceRule
{
    public long id { get; set; } = DateTimeOffset.Now.ToUnixTimeMilliseconds();
    public string name { get; set; } = "";
    public string? group { get; set; }
    public string pattern { get; set; } = "";
    public string replacement { get; set; } = "";
    public string? scope { get; set; }
    public bool scopeTitle { get; set; }
    public bool scopeContent { get; set; } = true;
    public string? excludeScope { get; set; }
    public bool isEnabled { get; set; } = true;
    public bool isRegex { get; set; } = true;
    public long timeoutMillisecond { get; set; } = 3000;
    public int order { get; set; }

    public string getDisplayNameGroup() => string.IsNullOrWhiteSpace(group) ? name : $"{name} ({group})";

    public bool isValid()
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        if (isRegex)
        {
            try { _ = new System.Text.RegularExpressions.Regex(pattern); }
            catch { return false; }
            if (pattern.EndsWith('|') && !pattern.EndsWith("\\|")) return false;
        }
        return true;
    }

    public bool MatchesBook(string bookName, string bookOrigin)
    {
        if (string.IsNullOrWhiteSpace(scope)) return true;
        var scopes = scope.Split(new[] { ',', ';', '，', '；' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var s in scopes)
        {
            if (s == bookName || s == bookOrigin) return true;
            try { if (System.Text.RegularExpressions.Regex.IsMatch(bookName, s)) return true; } catch { }
        }
        return false;
    }
}

public class RssSource
{
    public string rssSourceUrl { get; set; } = "";
    public string rssSourceName { get; set; } = "";
    public string? rssSourceGroup { get; set; }
    public bool enabled { get; set; } = true;
    public string? header { get; set; }
    public int customOrder { get; set; }
    public long lastUpdateTime { get; set; }
}

public class RssArticle
{
    public string id { get; set; } = Guid.NewGuid().ToString("N");
    public string rssSourceUrl { get; set; } = "";
    public string title { get; set; } = "";
    public string? author { get; set; }
    public string? link { get; set; }
    public string? pubDate { get; set; }
    public string? description { get; set; }
    public string? content { get; set; }
    public string? image { get; set; }
    public bool read { get; set; }
    public bool star { get; set; }
    public long createdAt { get; set; } = DateTimeOffset.Now.ToUnixTimeMilliseconds();
}

public class ReadingSession
{
    public long startAt { get; set; }
    public long endAt { get; set; }
    public long seconds { get; set; }
    public string bookUrl { get; set; } = "";
    public string bookName { get; set; } = "";
}

public class SearchKeyword
{
    public string word { get; set; } = "";
    public long time { get; set; }
}

public class AppSettings
{
    // 外观
    public string theme { get; set; } = "system"; // system | light | dark
    public string language { get; set; } = "zh-CN";

    // 阅读界面默认值
    public string readerTheme { get; set; } = "paper"; // paper | white | green | night | sepia | custom
    public string readerBgColor { get; set; } = "#F6F1E4";
    public string readerTextColor { get; set; } = "#2B2620";
    public string readerFontFamily { get; set; } = "Microsoft YaHei UI";
    public double readerFontSize { get; set; } = 20;
    public double readerLineHeight { get; set; } = 1.9;
    public double readerParagraphSpacing { get; set; } = 0.8;
    public double readerLetterSpacing { get; set; } = 0;
    public bool readerBold { get; set; }
    public string readerIndent { get; set; } = "　　";
    public string readerPageMode { get; set; } = "page"; // page | scroll
    public double readerPageWidth { get; set; } = 760;
    public bool readerShowStatusBar { get; set; } = true;
    public bool readerAutoCache { get; set; } = true;
    public int readerCacheNextCount { get; set; } = 3;
    public int chineseConvert { get; set; } // 0 不转换 1 繁转简 2 简转繁

    // 网络
    public string userAgent { get; set; } = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    public int timeoutSeconds { get; set; } = 30;
    public int searchThreads { get; set; } = 8;
    public string? proxy { get; set; }

    // 朗读（HTTP TTS 服务）
    public long ttsSourceId { get; set; } // 选中的 HTTP TTS 服务 id（0 = 首个启用服务）
    public int ttsRate { get; set; } = 0; // -5..+5，映射为 speakSpeed = 5 + ttsRate（0..10）
    public int ttsVolume { get; set; } = 100; // 0..100（播放音量）
    public bool ttsAutoNext { get; set; } = true; // 本章读完自动续下一章
    public bool ttsFollow { get; set; } = true; // 朗读时高亮并自动翻页/滚动跟随
    public bool ttsHighlight { get; set; } = true; // 高亮当前朗读句
    public int ttsPrefetch { get; set; } = 2; // 预取后续句数（0..5）

    // 阅读进度实时同步（legado-sync，ali01）
    public bool syncEnabled { get; set; } = true; // 启用后与手机版实时同步阅读进度
    public string syncServerUrl { get; set; } = "https://47.114.118.194:18500";
    public string syncToken { get; set; } = ""; // 同步密钥（仅保存在本机设置中，不写入仓库）
    public string syncCertFingerprint { get; set; } = "DD:04:F5:3B:AD:2E:21:A4:97:72:A3:FD:BB:CE:B6:00:D7:5C:B0:EF:60:73:48:E4:96:08:C7:D3:40:3A:28:89"; // 服务器自签证书 SHA-256 指纹（可留空则按系统 CA 校验）
    public string syncDeviceName { get; set; } = ""; // 留空使用计算机名
    public string syncDeviceId { get; set; } = ""; // 首次启动自动生成并持久化

    // 更新
    public bool autoCheckUpdateOnOpen { get; set; } = false;

    // 窗口
    public double windowWidth { get; set; } = 1180;
    public double windowHeight { get; set; } = 780;
    public double windowLeft { get; set; } = double.NaN;
    public double windowTop { get; set; } = double.NaN;
    public bool windowMaximized { get; set; }
    public string lastTab { get; set; } = "bookshelf";
    public string bookshelfViewMode { get; set; } = "grid"; // grid | list
    public string bookshelfSort { get; set; } = "recent"; // recent | name | update | manual
}
