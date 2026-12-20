using System.Security.Cryptography;
using System.Text;
using LegadoPC.Core.Models;
using LegadoPC.Core.Storage;

namespace LegadoPC.Core.Sync;

/// <summary>
/// 阅读进度实时同步服务（与界面无关，可在沙箱测试中直接驱动）。
/// 机制：
///  - 启动时拉取服务端全量快照并与本地书架合并（chapterTime 新者胜出），再把本机已读进度推送合并；
///  - 之后保持 /events 长轮询，服务端有新进度时立即收到并应用到本地（实时，通常 &lt; 1 秒）；
///  - 本地翻页 / 换章调用 <see cref="NotifyLocalProgress"/>，去抖 600ms 后推送；
///  - 推送冲突时以服务端返回的权威记录为准（若他端更新则回写本地）。
/// </summary>
public sealed class ProgressSyncService : IDisposable
{
    public const string Platform = "windows";
    public const string DefaultServerUrl = "https://47.114.118.194:18500";
    public const string DefaultCertFingerprint = "DD:04:F5:3B:AD:2E:21:A4:97:72:A3:FD:BB:CE:B6:00:D7:5C:B0:EF:60:73:48:E4:96:08:C7:D3:40:3A:28:89";

    private readonly DataStore _store;
    private readonly object _gate = new();
    private readonly Dictionary<string, SyncProgressItem> _pending = new();
    private readonly HashSet<string> _pushedSinceStart = new();
    private ProgressSyncClient? _client;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private long _since;
    private bool _needSnapshot = true;
    private int _debounceGen;
    private bool _firstPushDone;
    private SyncState _state = SyncState.Disabled;
    private string _statusMessage = "实时同步未启用";
    private string? _lastError;
    private long _lastSyncAtMs;
    private IReadOnlyList<SyncDeviceInfo> _devices = Array.Empty<SyncDeviceInfo>();

    public ProgressSyncService(DataStore store)
    {
        _store = store;
        var s = _store.Settings;
        if (string.IsNullOrWhiteSpace(s.syncDeviceId))
        {
            s.syncDeviceId = Guid.NewGuid().ToString("N");
            try { _store.SaveSettings(); } catch { }
        }
    }

    public event Action? StatusChanged;
    public event Action<SyncProgressItem, Book>? RemoteProgressApplied;
    public event Action? BookshelfChanged;

    public SyncState State { get { lock (_gate) return _state; } }
    public string StatusMessage { get { lock (_gate) return _statusMessage; } }
    public string? LastError { get { lock (_gate) return _lastError; } }
    public long RemoteSeq { get { lock (_gate) return _since; } }
    public long LastSyncAtMs { get { lock (_gate) return _lastSyncAtMs; } }
    public IReadOnlyList<SyncDeviceInfo> Devices { get { lock (_gate) return _devices; } }
    public bool IsRunning { get { lock (_gate) return _loopCts != null; } }
    public string DeviceId => string.IsNullOrWhiteSpace(_store.Settings.syncDeviceId) ? "" : _store.Settings.syncDeviceId;
    public string DeviceName => string.IsNullOrWhiteSpace(_store.Settings.syncDeviceName) ? Environment.MachineName : _store.Settings.syncDeviceName.Trim();

    // ------------------------------------------------------------------ 纯函数工具

    /// <summary>书目标识归一化：NFC + 去除全部空白 + 小写（与服务端 normalize_text 一致）。</summary>
    public static string NormalizeText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var nfc = value.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(nfc.Length);
        foreach (var ch in nfc)
        {
            if (char.IsWhiteSpace(ch)) continue;
            sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    public static string ComputeBookKey(string? name, string? author)
    {
        var raw = NormalizeText(name) + "|" + NormalizeText(author);
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }

    public Book? FindLocalBook(SyncProgressItem item)
    {
        var n = NormalizeText(item.name);
        var a = NormalizeText(item.author);
        if (n.Length == 0) return null;
        try
        {
            return _store.Books.FirstOrDefault(b => NormalizeText(b.name) == n && NormalizeText(b.author) == a);
        }
        catch
        {
            return null;
        }
    }

    public static SyncProgressItem BuildItem(Book book, string? deviceId = null, string? deviceName = null)
    {
        return new SyncProgressItem
        {
            key = ComputeBookKey(book.name, book.author),
            name = book.name ?? "",
            author = book.author ?? "",
            bookUrl = book.bookUrl ?? "",
            chapterIndex = Math.Max(0, book.durChapterIndex),
            chapterTitle = book.durChapterTitle ?? "",
            chapterPos = Math.Clamp(book.durChapterPos, 0, 1000),
            chapterTime = book.durChapterTime,
            totalChapters = Math.Max(0, book.totalChapterNum),
            deviceId = deviceId ?? "",
            deviceName = deviceName ?? "",
        };
    }

    // ------------------------------------------------------------------ 生命周期

    public void Start()
    {
        ProgressSyncClient? client = null;
        CancellationToken ct;
        lock (_gate)
        {
            if (_loopCts != null) return;
            var s = _store.Settings;
            if (!s.syncEnabled)
            {
                _state = SyncState.Disabled;
                _statusMessage = "实时同步未启用";
                _lastError = null;
            }
            else if (string.IsNullOrWhiteSpace(s.syncToken))
            {
                _state = SyncState.Disabled;
                _statusMessage = "未配置同步密钥";
                _lastError = null;
            }
            else
            {
                try
                {
                    client = new ProgressSyncClient(s.syncServerUrl, s.syncToken, s.syncCertFingerprint);
                    _client = client;
                    _loopCts = new CancellationTokenSource();
                    _since = 0;
                    _needSnapshot = true;
                    _firstPushDone = false;
                    _pending.Clear();
                    _pushedSinceStart.Clear();
                    _state = SyncState.Connecting;
                    _statusMessage = "正在连接同步服务器…";
                    _lastError = null;
                    ct = _loopCts.Token;
                    _loopTask = Task.Run(() => RunLoopAsync(client, ct));
                }
                catch (Exception ex)
                {
                    client = null;
                    _state = SyncState.Error;
                    _lastError = ex.Message;
                    _statusMessage = "同步配置有误：" + ex.Message;
                }
            }
        }
        StatusChanged?.Invoke();
    }

    /// <summary>停止当前同步循环（不修改设置）。</summary>
    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? task;
        ProgressSyncClient? client;
        lock (_gate)
        {
            cts = _loopCts;
            task = _loopTask;
            client = _client;
            _loopCts = null;
            _loopTask = null;
            _client = null;
        }
        // 退出 / 重启前尽力把尚未推送的本地进度发出去
        try
        {
            if (client != null && cts != null && !cts.IsCancellationRequested)
            {
                bool hasPending;
                lock (_gate) hasPending = _pending.Count > 0;
                if (hasPending) Task.Run(() => FlushPendingAsync(cts.Token)).Wait(2000);
            }
        }
        catch { }
        try { cts?.Cancel(); } catch { }
        try { task?.Wait(1500); } catch { }
        try { client?.Dispose(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    /// <summary>按当前设置重启同步（保存设置后调用）。</summary>
    public void Restart()
    {
        Stop();
        lock (_gate)
        {
            _state = SyncState.Disabled;
            _statusMessage = "实时同步未启用";
            _lastError = null;
        }
        Start();
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------------ 本地进度变更 → 推送

    /// <summary>阅读器翻页 / 换章 / 关闭窗口时调用；去抖后推送到服务端。</summary>
    public void NotifyLocalProgress(Book book)
    {
        if (book == null || book.durChapterTime <= 0) return;
        CancellationToken ct;
        int gen;
        lock (_gate)
        {
            if (_loopCts == null) return;
            var item = BuildItem(book, DeviceId, DeviceName);
            _pending[book.bookUrl ?? ""] = item;
            _debounceGen++;
            gen = _debounceGen;
            ct = _loopCts.Token;
        }
        _ = DebounceFlushAsync(gen, ct);
    }

    private async Task DebounceFlushAsync(int gen, CancellationToken ct)
    {
        try { await Task.Delay(600, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        lock (_gate)
        {
            if (gen != _debounceGen || _client == null) return;
        }
        try
        {
            await FlushPendingAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch
        {
            // 推送失败保留 pending，由同步循环在下一轮重试
        }
    }

    private async Task<int> FlushPendingAsync(CancellationToken ct)
    {
        ProgressSyncClient? client;
        List<SyncProgressItem> items;
        lock (_gate)
        {
            client = _client;
            if (client == null || _pending.Count == 0) return 0;
            items = _pending.Values.ToList();
        }
        var resp = await client.PushAsync(DeviceId, DeviceName, Platform, items, ct).ConfigureAwait(false);
        UpdateSince(resp.seq);
        lock (_gate)
        {
            foreach (var sent in items)
            {
                if (_pending.TryGetValue(sent.bookUrl ?? "", out var cur) && cur.chapterTime == sent.chapterTime && cur.chapterPos == sent.chapterPos)
                    _pending.Remove(sent.bookUrl ?? "");
            }
        }
        var appliedLocally = 0;
        foreach (var r in resp.results)
        {
            if (r.record == null) continue;
            if (r.record.deviceId == DeviceId) continue; // 本机记录被接受
            if (ApplyRemoteRecord(r.record)) appliedLocally++;
        }
        TouchSyncTime();
        return appliedLocally;
    }

    // ------------------------------------------------------------------ 远端 → 本地

    private bool ApplyRemoteRecord(SyncProgressItem record)
    {
        if (record == null || string.IsNullOrWhiteSpace(record.name)) return false;
        var book = FindLocalBook(record);
        if (book == null) return false;
        if (record.chapterTime <= book.durChapterTime) return false;
        book.durChapterIndex = Math.Max(0, record.chapterIndex);
        book.durChapterTitle = record.chapterTitle ?? "";
        book.durChapterPos = Math.Clamp(record.chapterPos, 0, 1000);
        book.durChapterTime = record.chapterTime;
        if (book.totalChapterNum <= 0 && record.totalChapters > 0) book.totalChapterNum = record.totalChapters;
        _store.UpsertBook(book);
        try { RemoteProgressApplied?.Invoke(record, book); } catch { }
        try { BookshelfChanged?.Invoke(); } catch { }
        return true;
    }

    private int ApplyRemoteItems(IEnumerable<SyncProgressItem> items)
    {
        var applied = 0;
        foreach (var item in items)
        {
            if (item == null) continue;
            if (!string.IsNullOrEmpty(item.deviceId) && item.deviceId == DeviceId) continue;
            if (ApplyRemoteRecord(item)) applied++;
        }
        return applied;
    }

    private List<Book> CollectLocalBooks()
    {
        try
        {
            return _store.SnapshotBooks().Where(b => b.durChapterTime > 0).ToList();
        }
        catch
        {
            return new List<Book>();
        }
    }

    private static string NameKey(string? name, string? author) => NormalizeText(name) + "|" + NormalizeText(author);

    /// <summary>启动时只推送"服务端没有、或本机进度比服务端更新"的书，避免把刚合并来的远端进度回推成自己的设备。</summary>
    private List<Book> CollectBooksToPush(IEnumerable<SyncProgressItem> serverSnapshot)
    {
        var remoteTimes = new Dictionary<string, long>();
        foreach (var r in serverSnapshot)
        {
            if (r == null || string.IsNullOrWhiteSpace(r.name)) continue;
            var k = NameKey(r.name, r.author);
            if (!remoteTimes.TryGetValue(k, out var t) || r.chapterTime > t) remoteTimes[k] = r.chapterTime;
        }
        return CollectLocalBooks().Where(b =>
        {
            var k = NameKey(b.name, b.author);
            return !remoteTimes.TryGetValue(k, out var t) || b.durChapterTime > t;
        }).ToList();
    }

    private async Task<(int pushed, int appliedLocally)> PushBooksAsync(ProgressSyncClient client, IReadOnlyList<Book> books, CancellationToken ct)
    {
        if (books.Count == 0) return (0, 0);
        var items = books.Select(b => BuildItem(b, DeviceId, DeviceName)).ToList();
        var resp = await client.PushAsync(DeviceId, DeviceName, Platform, items, ct).ConfigureAwait(false);
        UpdateSince(resp.seq);
        var appliedLocally = 0;
        foreach (var r in resp.results)
        {
            if (r.record == null) continue;
            if (r.record.deviceId == DeviceId) continue;
            if (ApplyRemoteRecord(r.record)) appliedLocally++;
        }
        TouchSyncTime();
        return (items.Count, appliedLocally);
    }

    // ------------------------------------------------------------------ 同步循环

    private async Task RunLoopAsync(ProgressSyncClient client, CancellationToken ct)
    {
        var backoff = 2000;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                bool snapshot;
                lock (_gate) snapshot = _needSnapshot;
                if (snapshot)
                {
                    SetState(SyncState.Connecting, "正在连接同步服务器…");
                    var snap = await client.PullAsync(0, ct).ConfigureAwait(false);
                    UpdateSince(snap.seq);
                    ApplyRemoteItems(snap.items);
                    var books = CollectBooksToPush(snap.items);
                    await PushBooksAsync(client, books, ct).ConfigureAwait(false);
                    lock (_gate) { _needSnapshot = false; _firstPushDone = true; }
                    await RefreshDevicesAsync(client, ct).ConfigureAwait(false);
                    backoff = 2000;
                    SetState(SyncState.Connected, BuildConnectedMessage());
                    continue;
                }

                // 先推送离线期间积压的本地进度
                try { await FlushPendingAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch { /* 下一轮错误处理统一退避 */ }

                var since = RemoteSeq;
                SetState(SyncState.Connected, BuildConnectedMessage());
                var ev = await client.WaitEventsAsync(since, DeviceId, DeviceName, Platform, 25, ct).ConfigureAwait(false);
                if (ev.reset)
                {
                    lock (_gate) _needSnapshot = true;
                    continue;
                }
                UpdateSince(ev.seq);
                if (ev.items.Count > 0)
                {
                    ApplyRemoteItems(ev.items);
                    TouchSyncTime();
                    await RefreshDevicesAsync(client, ct).ConfigureAwait(false);
                    SetState(SyncState.Connected, BuildConnectedMessage());
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    _lastError = ex.Message;
                    _state = SyncState.Error;
                    _statusMessage = "同步出错：" + ex.Message + "（将自动重试）";
                    _needSnapshot = true;
                }
                StatusChanged?.Invoke();
                try { await Task.Delay(backoff, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                backoff = Math.Min(backoff * 2, 30000);
            }
        }
    }

    private async Task RefreshDevicesAsync(ProgressSyncClient client, CancellationToken ct)
    {
        try
        {
            var st = await client.StatusAsync(ct).ConfigureAwait(false);
            lock (_gate) _devices = st.devices ?? new List<SyncDeviceInfo>();
        }
        catch (OperationCanceledException) { throw; }
        catch { /* 状态刷新失败不影响同步 */ }
    }

    private string BuildConnectedMessage()
    {
        lock (_gate)
        {
            var n = _devices.Count;
            return n > 0 ? $"已连接 · 实时同步中 · {n} 台设备" : "已连接 · 实时同步中";
        }
    }

    private void SetState(SyncState state, string message)
    {
        bool changed;
        lock (_gate)
        {
            changed = _state != state || _statusMessage != message;
            _state = state;
            _statusMessage = message;
            if (state != SyncState.Error) _lastError = null;
        }
        if (changed) StatusChanged?.Invoke();
    }

    private void TouchSyncTime()
    {
        lock (_gate) _lastSyncAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    private void UpdateSince(long seq)
    {
        lock (_gate)
        {
            if (seq > _since) _since = seq;
        }
    }

    /// <summary>立即同步：拉取全量并合并、推送本机已读进度、刷新设备列表。返回可展示的结果文本。</summary>
    public async Task<string> ManualSyncAsync(CancellationToken ct = default)
    {
        var s = _store.Settings;
        if (!s.syncEnabled) return "实时同步未启用";
        if (string.IsNullOrWhiteSpace(s.syncToken)) return "未配置同步密钥";
        using var client = new ProgressSyncClient(s.syncServerUrl, s.syncToken, s.syncCertFingerprint);
        var prevState = State;
        SetState(SyncState.Syncing, "正在同步…");
        try
        {
            var snap = await client.PullAsync(0, ct).ConfigureAwait(false);
            UpdateSince(snap.seq);
            var appliedRemote = ApplyRemoteItems(snap.items);
            var books = CollectBooksToPush(snap.items);
            var (pushed, appliedFromPush) = await PushBooksAsync(client, books, ct).ConfigureAwait(false);
            await RefreshDevicesAsync(client, ct).ConfigureAwait(false);
            var totalApplied = appliedRemote + appliedFromPush;
            SetState(SyncState.Connected, BuildConnectedMessage());
            return $"同步完成：上传 {pushed} 本，应用远端进度 {totalApplied} 本";
        }
        catch (Exception ex)
        {
            if (IsRunning)
            {
                lock (_gate) { _lastError = ex.Message; _needSnapshot = true; }
                SetState(SyncState.Connected, BuildConnectedMessage());
                return "同步失败：" + ex.Message;
            }
            lock (_gate)
            {
                _lastError = ex.Message;
                _state = SyncState.Error;
                _statusMessage = "同步出错：" + ex.Message;
            }
            StatusChanged?.Invoke();
            return "同步失败：" + ex.Message;
        }
    }

    /// <summary>测试连接（不改变当前同步状态）。成功返回说明文本，失败抛出异常由调用方展示。</summary>
    public static async Task<string> TestConnectionAsync(string serverUrl, string token, string? fingerprint, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("请先填写同步密钥");
        using var client = new ProgressSyncClient(serverUrl, token, fingerprint, 15);
        var health = await client.HealthAsync(ct).ConfigureAwait(false);
        if (!health.ok) throw new InvalidOperationException("服务器健康检查未通过");
        var status = await client.StatusAsync(ct).ConfigureAwait(false);
        var devices = status.devices?.Count ?? 0;
        return $"连接成功：{health.name} {health.version} · 服务器已存 {status.books} 本进度 · {devices} 台设备";
    }
}
