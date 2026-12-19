using LegadoPC.Core.Models;

namespace LegadoPC.Core.Tts;

/// <summary>音频播放后端（生产实现：WPF MediaPlayer；测试可注入假实现）。</summary>
public interface IAudioPlayback : IDisposable
{
    /// <summary>开始播放指定本地音频文件；完成/失败通过事件以 token 回传。</summary>
    Task PlayFileAsync(string filePath, double volume, int token, CancellationToken ct);
    void Pause();
    void Resume();
    void Stop();
    void SetVolume(double volume);
    event Action<int>? PlaybackEnded;
    event Action<int, string>? PlaybackFailed;
}

public enum TtsPlaybackState { Idle, Buffering, Playing, Paused, Completed, Error }

public sealed class TtsPlaybackOptions
{
    /// <summary>语速模板变量 speakSpeed 数值（Legado：0..10，默认 5）。</summary>
    public double Speed { get; set; } = 5;
    /// <summary>播放音量 0..100。</summary>
    public double Volume { get; set; } = 100;
    public bool AutoNextChapter { get; set; } = true;
    public int PrefetchCount { get; set; } = 2;
    /// <summary>定时停止（TimeSpan.Zero = 关闭）。</summary>
    public TimeSpan SleepAfter { get; set; } = TimeSpan.Zero;
    /// <summary>单句请求失败后的重试次数。</summary>
    public int MaxRetries { get; set; } = 1;
}

public sealed class TtsProgress
{
    public int ChapterSerial { get; init; }
    public string ChapterTitle { get; init; } = "";
    public int SentenceIndex { get; init; }
    public int SentenceCount { get; init; }
    public TtsSentence? Sentence { get; init; }
    public TtsPlaybackState State { get; init; }
    public bool Paused { get; init; }
}

/// <summary>
/// HTTP TTS 朗读控制器：句子队列播放、预取与缓存复用、暂停/继续/停止、上一句/下一句、
/// 章节自动续读、失败重试与跳过、定时停止。与界面/音频设备解耦，便于沙箱测试。
/// </summary>
public sealed class TtsPlaybackController : IDisposable
{
    private readonly ITtsAudioProvider _provider;
    private readonly IAudioPlayback _playback;
    private readonly Func<TimeSpan, CancellationToken, Task>? _delayOverride;

    private readonly object _inflightLock = new();
    private readonly Dictionary<(int chapter, int index, long speed), Task<string>> _inflight = new();

    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _sleepCts;
    private long _runId;
    private int _playToken;
    private int _activePlayToken;
    private int _chapterSerial;
    private TtsChapterQueue _queue = new();
    private int _index;
    private HttpTtsSource? _source;
    private Func<CancellationToken, Task<TtsChapterQueue?>>? _loader;
    private TtsPlaybackOptions _options = new();
    private TaskCompletionSource<bool>? _playbackDone;
    private bool _paused;
    private bool _audioStarted;
    private string? _lastPlaybackError;
    private int _consecutiveFailures;
    private bool _disposed;

    public TtsPlaybackState State { get; private set; } = TtsPlaybackState.Idle;
    public TtsProgress? Current { get; private set; }
    public bool IsActive => State is TtsPlaybackState.Buffering or TtsPlaybackState.Playing or TtsPlaybackState.Paused;
    public bool IsPaused => _paused;
    public HttpTtsSource? ActiveSource => _source;
    public TtsPlaybackOptions Options => _options;

    public event Action<TtsProgress>? ProgressChanged;
    public event Action<TtsPlaybackState>? StateChanged;
    /// <summary>非致命提示（请求重试、单句失败、定时结束、错误原因等）。</summary>
    public event Action<string>? Notice;

    public TtsPlaybackController(ITtsAudioProvider provider, IAudioPlayback playback, Func<TimeSpan, CancellationToken, Task>? delayOverride = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _delayOverride = delayOverride;
        _playback.PlaybackEnded += OnPlaybackEnded;
        _playback.PlaybackFailed += OnPlaybackFailed;
    }

    // ------------------------------------------------------------------ 对外控制

    public void Start(
        TtsChapterQueue chapter,
        int startSentence,
        HttpTtsSource source,
        TtsPlaybackOptions? options = null,
        Func<CancellationToken, Task<TtsChapterQueue?>>? nextChapterLoader = null)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(TtsPlaybackController));
        CancelRun();
        CancelSleep();
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _queue = chapter ?? new TtsChapterQueue();
        _index = Math.Clamp(startSentence, 0, Math.Max(0, _queue.Sentences.Count - 1));
        _loader = nextChapterLoader;
        _options = options ?? new TtsPlaybackOptions();
        _paused = false;
        _audioStarted = false;
        _consecutiveFailures = 0;
        _chapterSerial++;
        ClearInflight();
        var (id, cts) = PrepareRun();
        StartSleep(id);
        SetState(TtsPlaybackState.Buffering);
        RaiseProgress();
        LaunchRun(id, cts);
    }

    public void Pause()
    {
        if (!IsActive || _paused) return;
        _paused = true;
        if (_audioStarted && State == TtsPlaybackState.Playing)
        {
            try { _playback.Pause(); } catch { }
        }
        SetState(TtsPlaybackState.Paused);
        RaiseProgress();
    }

    public void Resume()
    {
        if (!IsActive || !_paused) return;
        _paused = false;
        if (_audioStarted)
        {
            try { _playback.Resume(); } catch { }
            SetState(TtsPlaybackState.Playing);
        }
        else
        {
            SetState(TtsPlaybackState.Buffering);
        }
        RaiseProgress();
    }

    public void TogglePause()
    {
        if (_paused) Resume(); else Pause();
    }

    public void Stop()
    {
        CancelRun();
        CancelSleep();
        _paused = false;
        _audioStarted = false;
        _consecutiveFailures = 0;
        if (State != TtsPlaybackState.Idle)
        {
            Current = null;
            SetState(TtsPlaybackState.Idle);
        }
    }

    /// <summary>下一句（越过本章末句时自动进入下一章）。</summary>
    public void Next()
    {
        if (!IsActive) return;
        RestartAt(_index + 1);
    }

    /// <summary>上一句。</summary>
    public void Previous()
    {
        if (!IsActive) return;
        RestartAt(Math.Max(0, _index - 1));
    }

    /// <summary>调整语速（speakSpeed 0..10），对之后请求的句子生效。</summary>
    public void UpdateSpeed(double speed)
    {
        _options.Speed = Math.Clamp(speed, 0, 10);
    }

    public void UpdateVolume(double volume)
    {
        _options.Volume = Math.Clamp(volume, 0, 100);
        try { _playback.SetVolume(_options.Volume); } catch { }
    }

    public void UpdateAutoNext(bool autoNext) => _options.AutoNextChapter = autoNext;
    public void UpdatePrefetch(int count) => _options.PrefetchCount = Math.Clamp(count, 0, 5);

    /// <summary>重新设置定时停止（在运行中调用会重启计时）。</summary>
    public void SetSleep(TimeSpan after)
    {
        _options.SleepAfter = after < TimeSpan.Zero ? TimeSpan.Zero : after;
        CancelSleep();
        if (IsActive) StartSleep(_runId);
    }

    public TimeSpan SleepAfter => _options.SleepAfter;

    // ------------------------------------------------------------------ 运行主循环

    private (long id, CancellationTokenSource cts) PrepareRun()
    {
        var id = ++_runId;
        var cts = new CancellationTokenSource();
        _runCts = cts;
        return (id, cts);
    }

    private void LaunchRun(long id, CancellationTokenSource cts)
    {
        _ = RunAsync(id, cts.Token);
    }

    private async Task RunAsync(long id, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!await EnsureCurrentAsync(ct).ConfigureAwait(true))
                {
                    CompleteRun(id);
                    return;
                }
                var sentence = _queue.Sentences[_index];
                if (!_paused && State != TtsPlaybackState.Buffering) SetState(TtsPlaybackState.Buffering);
                RaiseProgress();
                StartPrefetch(ct);

                string? file = null;
                Exception? last = null;
                var attempts = Math.Max(0, _options.MaxRetries) + 1;
                for (var a = 0; a < attempts; a++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        file = await GetAudioAsync(_chapterSerial, _index, sentence.Text, ct).WaitAsync(ct).ConfigureAwait(true);
                        last = null;
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        last = ex;
                        var retryable = ex is not HttpTtsException httpEx || httpEx.Retryable;
                        if (retryable && a + 1 < attempts)
                        {
                            Notify($"朗读请求失败：{ex.Message}，正在重试…");
                            await DelayAsync(TimeSpan.FromMilliseconds(240), ct).ConfigureAwait(true);
                        }
                        else break;
                    }
                }
                if (file == null)
                {
                    _consecutiveFailures++;
                    Notify($"第 {_index + 1} 句朗读失败：{last?.Message ?? "请求失败"}");
                    if (_consecutiveFailures >= 5)
                    {
                        FailRun(id, "TTS 服务连续 5 次失败，已停止朗读");
                        return;
                    }
                    _index++;
                    continue;
                }
                _consecutiveFailures = 0;
                ct.ThrowIfCancellationRequested();

                _lastPlaybackError = null;
                var token = ++_playToken;
                _activePlayToken = token;
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _playbackDone = done;
                _audioStarted = false;
                try
                {
                    await _playback.PlayFileAsync(file, _options.Volume, token, ct).ConfigureAwait(true);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    _playbackDone = null;
                    _activePlayToken = 0;
                    _consecutiveFailures++;
                    Notify("音频播放失败：" + ex.Message);
                    if (_consecutiveFailures >= 5) { FailRun(id, "音频播放连续失败，已停止朗读"); return; }
                    _index++;
                    continue;
                }
                _audioStarted = true;
                if (_paused)
                {
                    try { _playback.Pause(); } catch { }
                    SetState(TtsPlaybackState.Paused);
                    RaiseProgress();
                }
                else
                {
                    SetState(TtsPlaybackState.Playing);
                    RaiseProgress();
                }

                var ok = await done.Task.ConfigureAwait(true);
                ct.ThrowIfCancellationRequested();
                _playbackDone = null;
                _audioStarted = false;
                _activePlayToken = 0;
                if (!ok)
                {
                    _consecutiveFailures++;
                    Notify("音频播放失败：" + (_lastPlaybackError ?? "未知错误"));
                    if (_consecutiveFailures >= 5) { FailRun(id, "音频播放连续失败，已停止朗读"); return; }
                }
                else
                {
                    _consecutiveFailures = 0;
                }
                _index++;
            }
        }
        catch (OperationCanceledException)
        {
            // Stop / Next / Previous / 定时停止 / 新一次 Start
        }
        catch (Exception ex)
        {
            FailRun(id, "朗读出现异常：" + ex.Message);
        }
    }

    private async Task<bool> EnsureCurrentAsync(CancellationToken ct)
    {
        if (_queue.Sentences.Count > 0 && _index >= 0 && _index < _queue.Sentences.Count) return true;
        if (_queue.Sentences.Count == 0 && _index == 0 && _loader == null) return false;
        if (!_options.AutoNextChapter || _loader == null) return false;
        SetState(TtsPlaybackState.Buffering);
        var next = await _loader(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        if (next == null || next.Sentences.Count == 0) return false;
        _queue = next;
        _chapterSerial++;
        _index = 0;
        ClearInflight();
        return true;
    }

    private async Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        if (_delayOverride != null) { await _delayOverride(delay, ct).ConfigureAwait(true); return; }
        await Task.Delay(delay, ct).ConfigureAwait(true);
    }

    private void RestartAt(int newIndex)
    {
        if (_source == null) return;
        CancelRun();
        _index = Math.Max(0, newIndex);
        _paused = false;
        _audioStarted = false;
        _consecutiveFailures = 0;
        ClearInflight();
        var (id, cts) = PrepareRun();
        SetState(TtsPlaybackState.Buffering);
        RaiseProgress();
        LaunchRun(id, cts);
    }

    private void CompleteRun(long id)
    {
        if (id != _runId) return;
        CancelSleep();
        _paused = false;
        _audioStarted = false;
        ClearInflight();
        SetState(TtsPlaybackState.Completed);
    }

    private void FailRun(long id, string message)
    {
        if (id != _runId) return;
        Notify(message);
        CancelSleep();
        CancelRun();
        _paused = false;
        _audioStarted = false;
        ClearInflight();
        SetState(TtsPlaybackState.Error);
    }

    private void CancelRun()
    {
        _activePlayToken = 0;
        _playbackDone?.TrySetCanceled();
        _playbackDone = null;
        _audioStarted = false;
        try { _playback.Stop(); } catch { }
        var cts = _runCts;
        _runCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
        _runId++;
        ClearInflight();
    }

    // ------------------------------------------------------------------ 预取与请求

    private void StartPrefetch(CancellationToken ct)
    {
        var count = Math.Clamp(_options.PrefetchCount, 0, 5);
        if (count == 0 || _source == null) return;
        var serial = _chapterSerial;
        var max = Math.Min(_queue.Sentences.Count - 1, _index + count);
        for (var i = _index + 1; i <= max; i++)
        {
            var text = _queue.Sentences[i].Text;
            _ = GetAudioAsync(serial, i, text, ct);
        }
    }

    private Task<string> GetAudioAsync(int serial, int index, string text, CancellationToken ct)
    {
        var speed = _options.Speed;
        var speedKey = (long)Math.Round(speed * 100);
        var key = (serial, index, speedKey);
        lock (_inflightLock)
        {
            if (_inflight.TryGetValue(key, out var existing) && !existing.IsFaulted && !existing.IsCanceled)
                return existing;
            var source = _source ?? throw new HttpTtsException("未选择 TTS 服务");
            var task = _provider.GetAudioFileAsync(source, text, speed, ct);
            _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            _inflight[key] = task;
            return task;
        }
    }

    private void ClearInflight()
    {
        lock (_inflightLock) _inflight.Clear();
    }

    // ------------------------------------------------------------------ 定时停止

    private void StartSleep(long runId)
    {
        CancelSleep();
        if (_options.SleepAfter <= TimeSpan.Zero) return;
        var cts = new CancellationTokenSource();
        _sleepCts = cts;
        _ = SleepLoopAsync(runId, _options.SleepAfter, cts);
    }

    private async Task SleepLoopAsync(long runId, TimeSpan after, CancellationTokenSource cts)
    {
        try
        {
            if (_delayOverride != null) await _delayOverride(after, cts.Token).ConfigureAwait(true);
            else await Task.Delay(after, cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested || _disposed) return;
            if (runId != _runId || !IsActive) return;
            Notice?.Invoke("定时朗读结束，已停止朗读");
            CancelRun();
            CancelSleep();
            _paused = false;
            _audioStarted = false;
            Current = null;
            SetState(TtsPlaybackState.Idle);
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            try { cts.Dispose(); } catch { }
        }
    }

    private void CancelSleep()
    {
        var cts = _sleepCts;
        _sleepCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
        }
    }

    // ------------------------------------------------------------------ 事件

    private void OnPlaybackEnded(int token)
    {
        if (token != _activePlayToken) return;
        _playbackDone?.TrySetResult(true);
    }

    private void OnPlaybackFailed(int token, string message)
    {
        if (token != _activePlayToken) return;
        _lastPlaybackError = message;
        _playbackDone?.TrySetResult(false);
    }

    private void SetState(TtsPlaybackState state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }

    private void RaiseProgress()
    {
        var sentence = _queue.Sentences.Count > 0 && _index >= 0 && _index < _queue.Sentences.Count ? _queue.Sentences[_index] : null;
        Current = new TtsProgress
        {
            ChapterSerial = _chapterSerial,
            ChapterTitle = _queue.ChapterTitle,
            SentenceIndex = _index,
            SentenceCount = _queue.Sentences.Count,
            Sentence = sentence,
            State = State,
            Paused = _paused
        };
        ProgressChanged?.Invoke(Current);
    }

    private void Notify(string message) => Notice?.Invoke(message);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _playback.PlaybackEnded -= OnPlaybackEnded;
        _playback.PlaybackFailed -= OnPlaybackFailed;
        try { CancelRun(); } catch { }
        try { CancelSleep(); } catch { }
        try { _playback.Dispose(); } catch { }
    }
}
