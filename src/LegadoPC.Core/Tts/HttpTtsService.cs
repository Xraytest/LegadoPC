using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using LegadoPC.Core.Http;
using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Utils;

namespace LegadoPC.Core.Tts;

public sealed record TtsAudio(byte[] Bytes, string Extension, string? ContentType);

/// <summary>朗读音频提供者：按句子文本与语速返回本地音频文件路径（实现可带缓存/预取）。</summary>
public interface ITtsAudioProvider
{
    Task<string> GetAudioFileAsync(HttpTtsSource source, string text, double speakSpeed, CancellationToken ct = default);
}

/// <summary>
/// HTTP TTS 客户端：展开地址/请求体模板，向用户配置的 TTS 服务发起 HTTP 请求获取音频，
/// 校验响应并落盘缓存（LRU 容量上限）。只通过 HTTP 请求工作，不调用任何系统语音合成。
/// </summary>
public sealed class HttpTtsService : ITtsAudioProvider
{
    private readonly RuleRuntime _runtime;
    private readonly string _cacheDir;
    private readonly long _maxCacheBytes;
    private readonly object _cacheLock = new();

    public HttpTtsService(RuleRuntime runtime, string cacheDir, long maxCacheBytes = 256L * 1024 * 1024)
    {
        _runtime = runtime;
        _cacheDir = cacheDir;
        _maxCacheBytes = Math.Max(4 * 1024 * 1024, maxCacheBytes);
        try { Directory.CreateDirectory(_cacheDir); } catch { }
    }

    public string CacheDirectory => _cacheDir;

    public static string CacheKey(HttpTtsSource source, string text, double speakSpeed)
    {
        var raw = $"{source.id}\n{source.method}\n{source.url}\n{source.body}\n{source.header}\n{speakSpeed.ToString("0.##", CultureInfo.InvariantCulture)}\n{text}";
        return BookTextUtils.Sha1Hex(raw);
    }

    public string? FindCachedFile(string key)
    {
        try
        {
            if (!Directory.Exists(_cacheDir)) return null;
            foreach (var ext in new[] { ".wav", ".mp3", ".m4a", ".wma" })
            {
                var path = Path.Combine(_cacheDir, key + ext);
                if (File.Exists(path) && new FileInfo(path).Length > 0)
                {
                    try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch { }
                    return path;
                }
            }
        }
        catch { }
        return null;
    }

    public async Task<string> GetAudioFileAsync(HttpTtsSource source, string text, double speakSpeed, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new HttpTtsException("朗读文本为空");
        var key = CacheKey(source, text, speakSpeed);
        var cached = FindCachedFile(key);
        if (cached != null) return cached;
        var audio = await SynthesizeWithRetryAsync(source, text, speakSpeed, 2, null, ct).ConfigureAwait(false);
        return SaveToCache(key, audio);
    }

    /// <summary>测试服务：真实发起一次请求并返回耗时、内容类型、大小与格式。</summary>
    public async Task<TtsProbeResult> ProbeAsync(HttpTtsSource source, string text, double speakSpeed, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var audio = await SynthesizeWithRetryAsync(source, text, speakSpeed, 1, null, ct).ConfigureAwait(false);
            sw.Stop();
            var key = CacheKey(source, text, speakSpeed);
            SaveToCache(key, audio);
            return new TtsProbeResult
            {
                success = true,
                elapsedMs = sw.ElapsedMilliseconds,
                contentType = audio.ContentType,
                bytes = audio.Bytes.Length,
                extension = audio.Extension
            };
        }
        catch (OperationCanceledException)
        {
            return new TtsProbeResult { success = false, error = "请求已取消/超时", elapsedMs = sw.ElapsedMilliseconds };
        }
        catch (Exception ex)
        {
            return new TtsProbeResult { success = false, error = ex.Message, elapsedMs = sw.ElapsedMilliseconds };
        }
    }

    public async Task<TtsAudio> SynthesizeWithRetryAsync(HttpTtsSource source, string text, double speakSpeed, int retries, Action<string>? onRetry, CancellationToken ct)
    {
        var attempts = Math.Max(0, retries) + 1;
        Exception? last = null;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await SynthesizeOnceAsync(source, text, speakSpeed, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (HttpTtsException ex)
            {
                last = ex;
                if (!ex.Retryable || attempt + 1 >= attempts) throw;
                onRetry?.Invoke(ex.Message);
            }
            catch (Exception ex)
            {
                last = ex;
                if (attempt + 1 >= attempts) throw new HttpTtsException(ex.Message, false);
                onRetry?.Invoke(ex.Message);
            }
            try { await Task.Delay(280 * (attempt + 1), ct).ConfigureAwait(false); } catch (OperationCanceledException) { throw; }
        }
        throw last as HttpTtsException ?? new HttpTtsException(last?.Message ?? "请求失败");
    }

    public async Task<TtsAudio> SynthesizeOnceAsync(HttpTtsSource source, string text, double speakSpeed, CancellationToken ct)
    {
        var req = HttpTtsRequestBuilder.BuildRequest(source, text, speakSpeed, _runtime);
        var res = await _runtime.Http.FetchAsync(req, ct).ConfigureAwait(false);
        if (res.error != null) throw new HttpTtsException("请求 TTS 服务失败：" + res.error, retryable: true);
        var bodySnippet = Snippet(res.body);
        if (res.statusCode >= 400)
        {
            var retryable = res.statusCode >= 500 || res.statusCode == 429 || res.statusCode == 408;
            throw new HttpTtsException($"TTS 服务返回 HTTP {res.statusCode}" + (bodySnippet.Length > 0 ? "：" + bodySnippet : ""), retryable);
        }

        var contentType = res.contentType ?? "";
        var media = contentType.Split(';')[0].Trim().ToLowerInvariant();
        if (media.Contains("json") || media.StartsWith("text/") || media.Contains("html") || media.Contains("xml"))
        {
            throw new HttpTtsException("TTS 服务返回了错误响应" + (bodySnippet.Length > 0 ? "：" + bodySnippet : "（无内容）"), retryable: false);
        }
        if (!string.IsNullOrWhiteSpace(source.contentType))
        {
            try
            {
                if (!Regex.IsMatch(media, source.contentType!.Trim(), RegexOptions.IgnoreCase))
                    throw new HttpTtsException($"响应 Content-Type 为 {media}，不符合配置的内容类型规则“{source.contentType}”", retryable: false);
            }
            catch (ArgumentException)
            {
                throw new HttpTtsException("内容类型正则表达式无效：" + source.contentType, retryable: false);
            }
        }
        if (res.bytes.Length == 0) throw new HttpTtsException("TTS 服务返回了空音频", retryable: true);
        var (ext, error) = DetectAudio(res.bytes, media);
        if (ext == null) throw new HttpTtsException(error ?? "TTS 服务未返回受支持的音频", retryable: false);
        return new TtsAudio(res.bytes, ext, contentType);
    }

    /// <summary>识别音频格式：支持 WAV / MP3 / M4A(AAC) / WMA（Windows Media Foundation 原生可播放）。</summary>
    public static (string? ext, string? error) DetectAudio(byte[] b, string mediaTypeLower)
    {
        string? magic = null;
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'A' && b[10] == 'V' && b[11] == 'E') magic = "wav";
        else if (b.Length >= 3 && b[0] == 'I' && b[1] == 'D' && b[2] == '3') magic = "mp3";
        else if (b.Length >= 2 && b[0] == 0xFF && (b[1] & 0xE0) == 0xE0) magic = "mp3";
        else if (b.Length >= 4 && b[0] == 'O' && b[1] == 'g' && b[2] == 'g' && b[3] == 'S') magic = "ogg";
        else if (b.Length >= 4 && b[0] == 'f' && b[1] == 'L' && b[2] == 'a' && b[3] == 'C') magic = "flac";
        else if (b.Length >= 12 && b[0] == 0x30 && b[1] == 0x26 && b[2] == 0xB2 && b[3] == 0x75) magic = "wma";
        else if (b.Length >= 12 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p') magic = "m4a";

        if (magic is "ogg" or "flac")
            return (null, $"TTS 服务返回了 {magic.ToUpperInvariant()} 音频，Windows 原生播放不支持该格式，请让服务返回 MP3 或 WAV");
        if (magic != null) return (magic, null);

        if (mediaTypeLower is "audio/mpeg" or "audio/mp3" or "audio/mpeg3" or "audio/x-mpeg") return ("mp3", null);
        if (mediaTypeLower is "audio/wav" or "audio/x-wav" or "audio/wave" or "audio/vnd.wave") return ("wav", null);
        if (mediaTypeLower is "audio/mp4" or "audio/m4a" or "audio/x-m4a" or "audio/aac" or "audio/aacp") return ("m4a", null);
        if (mediaTypeLower is "audio/x-ms-wma" or "audio/wma") return ("wma", null);
        return (null, $"TTS 服务返回的内容不是受支持的音频（Content-Type: {(mediaTypeLower.Length == 0 ? "未知" : mediaTypeLower)}，{b.Length} 字节）；请确认地址模板返回 MP3 / WAV 音频流");
    }

    private string SaveToCache(string key, TtsAudio audio)
    {
        var path = Path.Combine(_cacheDir, key + "." + audio.Extension);
        lock (_cacheLock)
        {
            try
            {
                Directory.CreateDirectory(_cacheDir);
                var tmp = path + ".tmp";
                File.WriteAllBytes(tmp, audio.Bytes);
                File.Move(tmp, path, true);
            }
            catch
            {
                // 缓存失败不影响本次播放：写入临时文件返回
                var tmp = Path.Combine(Path.GetTempPath(), "legadopc-tts-" + key + "." + audio.Extension);
                File.WriteAllBytes(tmp, audio.Bytes);
                return tmp;
            }
            PruneCacheUnsafe(path);
        }
        return path;
    }

    private void PruneCacheUnsafe(string keepPath)
    {
        try
        {
            var files = new DirectoryInfo(_cacheDir).GetFiles("*.*").Where(f => !f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)).ToList();
            var total = files.Sum(f => f.Length);
            if (total <= _maxCacheBytes) return;
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= _maxCacheBytes) break;
                if (string.Equals(f.FullName, keepPath, StringComparison.OrdinalIgnoreCase)) continue;
                try { total -= f.Length; f.Delete(); } catch { }
            }
        }
        catch { }
    }

    public (int files, long bytes) GetCacheStats()
    {
        try
        {
            if (!Directory.Exists(_cacheDir)) return (0, 0);
            var files = Directory.GetFiles(_cacheDir).Where(f => !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)).ToList();
            return (files.Count, files.Sum(f => new FileInfo(f).Length));
        }
        catch { return (0, 0); }
    }

    public void ClearCache()
    {
        lock (_cacheLock)
        {
            try { if (Directory.Exists(_cacheDir)) Directory.Delete(_cacheDir, true); } catch { }
            try { Directory.CreateDirectory(_cacheDir); } catch { }
        }
    }

    private static string Snippet(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        var s = Regex.Replace(body, @"\s+", " ").Trim();
        return s.Length > 160 ? s[..160] + "…" : s;
    }
}
