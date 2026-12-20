using System.IO;
using System.Windows.Media.Imaging;
using LegadoPC.Core.Http;
using LegadoPC.Core.Models;
using LegadoPC.Core.Rule;
using LegadoPC.Core.Services;
using LegadoPC.Core.Storage;
using LegadoPC.Core.Sync;
using LegadoPC.Core.Tts;

namespace LegadoPC.App.Services;

/// <summary>应用级服务容器（启动时初始化一次）。</summary>
public static class AppServices
{
    public static DataStore Store { get; private set; } = null!;
    public static HttpService Http { get; private set; } = null!;
    public static RuleRuntime Runtime { get; private set; } = null!;
    public static LibraryService Library { get; private set; } = null!;
    public static SearchService Search { get; private set; } = null!;
    public static RssService Rss { get; private set; } = null!;
    public static BackupService Backup { get; private set; } = null!;
    public static BookSourceTester Tester { get; private set; } = null!;
    public static HttpTtsService Tts { get; private set; } = null!;
    public static ProgressSyncService Sync { get; private set; } = null!;

    /// <summary>测试注入点：为朗读控制器提供音频播放后端（默认 WPF MediaPlayer）。</summary>
    public static Func<IAudioPlayback>? AudioPlaybackFactory { get; set; }

    public static IAudioPlayback CreateAudioPlayback()
    {
        return AudioPlaybackFactory != null ? AudioPlaybackFactory() : new MediaPlayerAudioPlayback();
    }

    public static string Version => "1.3.0";

    public const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public static void Initialize(string? dataDir)
    {
        Store = new DataStore(dataDir);
        var proxy = string.IsNullOrWhiteSpace(Store.Settings.proxy) ? null : Store.Settings.proxy;
        Http = new HttpService(Path.Combine(Store.Root, "cookies.json"), proxy)
        {
            DefaultUserAgent = string.IsNullOrWhiteSpace(Store.Settings.userAgent) ? DefaultUserAgent : Store.Settings.userAgent,
            DefaultTimeoutMs = Math.Max(3, Store.Settings.timeoutSeconds) * 1000
        };
        Runtime = new RuleRuntime(Http, msg => { /* 可在调试时输出 */ });
        Library = new LibraryService(Store, Runtime);
        Search = new SearchService(Library.Web, Store);
        Rss = new RssService(Store, Runtime);
        Backup = new BackupService(Store);
        Tester = new BookSourceTester(Library.Web);
        Tts = new HttpTtsService(Runtime, Store.TtsCacheDir);
        Sync = new ProgressSyncService(Store);
    }

    public static void StartSync() => Sync.Start();

    public static void ApplyNetworkSettings()
    {
        Http.DefaultUserAgent = string.IsNullOrWhiteSpace(Store.Settings.userAgent)
            ? DefaultUserAgent
            : Store.Settings.userAgent;
        Http.DefaultTimeoutMs = Math.Max(3, Store.Settings.timeoutSeconds) * 1000;
    }

    public static void Shutdown()
    {
        try { Sync?.Stop(); } catch { }
        try { Store.SaveSettings(); } catch { }
        try { Http.Dispose(); } catch { }
    }
}

/// <summary>封面与正文图片加载（本地文件 / 网络缓存），返回冻结的位图可跨线程使用。</summary>
public static class ImageLoader
{
    private static readonly SemaphoreSlim DownloadGate = new(6, 6);

    public static BitmapSource? LoadFromFile(string path, int decodePixelWidth = 0)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            return Decode(bytes, decodePixelWidth);
        }
        catch { return null; }
    }

    public static BitmapSource? Decode(byte[]? bytes, int decodePixelWidth = 0)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodePixelWidth > 0) bmp.DecodePixelWidth = decodePixelWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>加载封面：支持本地路径、缓存键、http(s) 地址（下载并缓存）。</summary>
    public static async Task<BitmapSource?> LoadCoverAsync(string? url, DataStore store, HttpService http, int decodePixelWidth = 480)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            // 1. 本地文件路径（EPUB 封面等缓存键走 store.GetCoverPath）
            var cached = store.GetCoverPath(url);
            if (cached != null) return LoadFromFile(cached, decodePixelWidth);
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("epub-cover:", StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(url)) return LoadFromFile(url, decodePixelWidth);
                return null;
            }
            if (url.StartsWith("epub-cover:", StringComparison.OrdinalIgnoreCase)) return null;

            // 2. 网络下载
            await DownloadGate.WaitAsync().ConfigureAwait(false);
            try
            {
                cached = store.GetCoverPath(url);
                if (cached != null) return LoadFromFile(cached, decodePixelWidth);
                var req = new FetchRequest { url = url, timeoutMs = 15000, headers = { ["Accept"] = "image/*,*/*;q=0.8" } };
                var res = await http.FetchAsync(req).ConfigureAwait(false);
                if (res.error != null || res.bytes.Length == 0) return null;
                if (res.body.Length == 0 && res.bytes.Length > 0 && res.contentType != null && res.contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    store.SaveCover(url, res.bytes);
                }
                return Decode(res.bytes, decodePixelWidth);
            }
            finally { DownloadGate.Release(); }
        }
        catch { return null; }
    }

    /// <summary>加载正文内图片：http 下载并缓存到 covers 目录；本地路径直接读取。</summary>
    public static async Task<BitmapSource?> LoadContentImageAsync(string src, DataStore store, HttpService http)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        try
        {
            if (File.Exists(src)) return LoadFromFile(src);
            if (src.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(src, UriKind.Absolute, out var fileUri))
            {
                return LoadFromFile(fileUri.LocalPath);
            }
            if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var cached = store.GetCoverPath(src);
                if (cached != null) return LoadFromFile(cached);
                await DownloadGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    cached = store.GetCoverPath(src);
                    if (cached != null) return LoadFromFile(cached);
                    var req = new FetchRequest { url = src, timeoutMs = 20000, headers = { ["Accept"] = "image/*,*/*;q=0.8" } };
                    var res = await http.FetchAsync(req).ConfigureAwait(false);
                    if (res.error != null || res.bytes.Length == 0) return null;
                    if (res.contentType != null && res.contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        store.SaveCover(src, res.bytes);
                    return Decode(res.bytes);
                }
                finally { DownloadGate.Release(); }
            }
        }
        catch { }
        return null;
    }
}
