using Newtonsoft.Json;

namespace LegadoPC.Core.Models;

/// <summary>书源类型：0 文本，1 音频，2 图片，3 文件。</summary>
public static class BookSourceType
{
    public const int Text = 0;
    public const int Audio = 1;
    public const int Image = 2;
    public const int File = 3;
}

public static class BookType
{
    public const int Text = 0;
    public const int Audio = 1;
    public const int Image = 2;
    public const int File = 3;
    public const string LocalTag = "loc";
}

/// <summary>
/// 兼容“规则可为 JSON 对象、也可为 JSON 字符串”的双形态反序列化器（对齐 Legado 书源格式）。
/// </summary>
public sealed class FlexibleObjectConverter<T> : JsonConverter<T?> where T : class
{
    private static readonly JsonSerializerSettings PlainSettings = new()
    {
        NullValueHandling = NullValueHandling.Ignore,
        MissingMemberHandling = MissingMemberHandling.Ignore,
        DateParseHandling = DateParseHandling.None,
        FloatParseHandling = FloatParseHandling.Decimal
    };

    private static readonly JsonSerializer PlainSerializer = JsonSerializer.Create(PlainSettings);

    public override T? ReadJson(JsonReader reader, Type objectType, T? existingValue, bool hasExistingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null) return null;
        if (reader.TokenType == JsonToken.String)
        {
            var s = reader.Value as string;
            if (string.IsNullOrWhiteSpace(s)) return null;
            var trimmed = s.Trim();
            if (!trimmed.StartsWith("{")) return null;
            try { return JsonConvert.DeserializeObject<T>(trimmed, PlainSettings); }
            catch { return null; }
        }
        if (reader.TokenType == JsonToken.StartObject)
        {
            var token = Newtonsoft.Json.Linq.JObject.Load(reader);
            try { return token.ToObject<T>(PlainSerializer); }
            catch { return null; }
        }
        reader.Skip();
        return null;
    }

    public override void WriteJson(JsonWriter writer, T? value, JsonSerializer serializer)
    {
        if (value == null) { writer.WriteNull(); return; }
        var token = Newtonsoft.Json.Linq.JToken.FromObject(value, PlainSerializer);
        token.WriteTo(writer);
    }
}

public class BookListRuleBase
{
    public string? bookList { get; set; }
    public string? name { get; set; }
    public string? author { get; set; }
    public string? intro { get; set; }
    public string? kind { get; set; }
    public string? lastChapter { get; set; }
    public string? updateTime { get; set; }
    public string? bookUrl { get; set; }
    public string? coverUrl { get; set; }
    public string? wordCount { get; set; }
}

public class SearchRule : BookListRuleBase
{
    public string? checkKeyWord { get; set; }
}

public class ExploreRule : BookListRuleBase
{
}

public class BookInfoRule
{
    public string? init { get; set; }
    public string? name { get; set; }
    public string? author { get; set; }
    public string? intro { get; set; }
    public string? kind { get; set; }
    public string? lastChapter { get; set; }
    public string? updateTime { get; set; }
    public string? coverUrl { get; set; }
    public string? tocUrl { get; set; }
    public string? wordCount { get; set; }
    public string? canReName { get; set; }
    public string? downloadUrls { get; set; }
}

public class TocRule
{
    public string? preUpdateJs { get; set; }
    public string? chapterList { get; set; }
    public string? chapterName { get; set; }
    public string? chapterUrl { get; set; }
    public string? formatJs { get; set; }
    public string? isVolume { get; set; }
    public string? isVip { get; set; }
    public string? isPay { get; set; }
    public string? updateTime { get; set; }
    public string? nextTocUrl { get; set; }
}

public class ContentRule
{
    public string? content { get; set; }
    public string? title { get; set; }
    public string? nextContentUrl { get; set; }
    public string? webJs { get; set; }
    public string? sourceRegex { get; set; }
    public string? replaceRegex { get; set; }
    public string? imageStyle { get; set; }
    public string? imageDecode { get; set; }
    public string? payAction { get; set; }
}

/// <summary>书源（沿用 Legado 书源 JSON 字段名）。</summary>
public class BookSource
{
    public string bookSourceUrl { get; set; } = "";
    public string bookSourceName { get; set; } = "";
    public string? bookSourceGroup { get; set; }
    public int bookSourceType { get; set; } = BookSourceType.Text;
    public string? bookUrlPattern { get; set; }
    public int customOrder { get; set; }
    public bool enabled { get; set; } = true;
    public bool enabledExplore { get; set; } = true;
    public string? jsLib { get; set; }
    public bool? enabledCookieJar { get; set; } = true;
    public string? concurrentRate { get; set; }
    public string? header { get; set; }
    public string? loginUrl { get; set; }
    public string? loginUi { get; set; }
    public string? loginCheckJs { get; set; }
    public string? coverDecodeJs { get; set; }
    public string? bookSourceComment { get; set; }
    public string? variableComment { get; set; }
    public long lastUpdateTime { get; set; }
    public long respondTime { get; set; } = 180000;
    public int weight { get; set; }
    public string? exploreUrl { get; set; }
    public string? exploreScreen { get; set; }
    public ExploreRule? ruleExplore { get; set; }
    public string? searchUrl { get; set; }
    public SearchRule? ruleSearch { get; set; }
    public BookInfoRule? ruleBookInfo { get; set; }
    public TocRule? ruleToc { get; set; }
    public ContentRule? ruleContent { get; set; }

    [JsonIgnore] public Dictionary<string, string> variables { get; } = new();

    public SearchRule GetSearchRule() => ruleSearch ??= new SearchRule();
    public ExploreRule GetExploreRule() => ruleExplore ??= new ExploreRule();
    public BookInfoRule GetBookInfoRule() => ruleBookInfo ??= new BookInfoRule();
    public TocRule GetTocRule() => ruleToc ??= new TocRule();
    public ContentRule GetContentRule() => ruleContent ??= new ContentRule();

    public string getDisplayNameGroup() =>
        string.IsNullOrWhiteSpace(bookSourceGroup) ? bookSourceName : $"{bookSourceName} ({bookSourceGroup})";

    public int getBookType() => bookSourceType;
}

public static class RuleStringExtensions
{
    /// <summary>按 Legado 约定把规则字段统一为字符串（字符串本身或数组取首项）。</summary>
    public static string? Str(this string? v) => v;
}
