using Newtonsoft.Json;

namespace LegadoPC.Core.Models;

/// <summary>
/// 在线朗读（HTTP TTS）服务配置。字段兼容 Legado 的 HttpTTS 实体（id/name/url/contentType/header 等），
/// 并扩展 method/body/enabled/customOrder/timeoutSeconds 以支持 POST 等更多服务端接口。
/// </summary>
public class HttpTtsSource
{
    public long id { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public string name { get; set; } = "";
    /// <summary>请求地址模板：支持 {{speakText}}、{{speakSpeed}} 与任意 JS 表达式，如 {{encodeURIComponent(speakText)}}。</summary>
    public string url { get; set; } = "";
    /// <summary>期望的响应 Content-Type 正则（可留空；空时自动拒绝 text/* 与 JSON 错误响应）。</summary>
    public string? contentType { get; set; }
    /// <summary>请求头（JSON 对象，或每行 Key: Value）。</summary>
    public string? header { get; set; }
    /// <summary>HTTP 方法：GET / POST。</summary>
    public string method { get; set; } = "GET";
    /// <summary>POST 请求体模板（支持 {{speakText}}、{{speakSpeed}} 与 JS 表达式；JSON/表单均可）。</summary>
    public string? body { get; set; }
    public bool enabled { get; set; } = true;
    public int customOrder { get; set; }
    public int timeoutSeconds { get; set; } = 30;

    // ---- Legado HttpTTS 兼容字段（导入/导出保留） ----
    public string? concurrentRate { get; set; }
    public string? loginUrl { get; set; }
    public string? loginUi { get; set; }
    public string? jsLib { get; set; }
    public bool? enabledCookieJar { get; set; }
    public string? loginCheckJs { get; set; }
    public long lastUpdateTime { get; set; }

    [JsonIgnore] public string displayName => string.IsNullOrWhiteSpace(name) ? url : name;
    [JsonIgnore] public string displaySummary => $"{(string.IsNullOrWhiteSpace(method) ? "GET" : method.ToUpperInvariant())} {url}";
}

public sealed class TtsProbeResult
{
    public bool success { get; set; }
    public string? error { get; set; }
    public long elapsedMs { get; set; }
    public string? contentType { get; set; }
    public long bytes { get; set; }
    public string? extension { get; set; }
    public bool fromCache { get; set; }
}
