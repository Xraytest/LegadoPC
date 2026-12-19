using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LegadoPC.Core.Tts;

namespace LegadoPC.App.Services;

/// <summary>
/// Windows 原生音频播放后端（WPF MediaPlayer / Windows Media Foundation，非 Web 技术）。
/// 支持 MP3 / WAV / M4A(AAC) / WMA；所有调用与事件均封送到 UI 线程。
/// </summary>
public sealed class MediaPlayerAudioPlayback : IAudioPlayback
{
    private readonly Dispatcher _dispatcher;
    private MediaPlayer? _player;
    private int _activeToken;
    private bool _disposed;

    public event Action<int>? PlaybackEnded;
    public event Action<int, string>? PlaybackFailed;

    public MediaPlayerAudioPlayback()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    private void OnUi(Action action)
    {
        if (_disposed) return;
        try
        {
            if (_dispatcher.CheckAccess()) action();
            else _dispatcher.Invoke(action);
        }
        catch { }
    }

    private void EnsurePlayer()
    {
        if (_player != null) return;
        _player = new MediaPlayer();
        _player.MediaEnded += (_, _) =>
        {
            var token = _activeToken;
            if (token != 0 && !_disposed) PlaybackEnded?.Invoke(token);
        };
        _player.MediaFailed += (_, e) =>
        {
            var token = _activeToken;
            if (token != 0 && !_disposed) PlaybackFailed?.Invoke(token, e.ErrorException?.Message ?? "音频解码或播放失败");
        };
    }

    public Task PlayFileAsync(string filePath, double volume, int token, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_disposed)
        {
            tcs.TrySetException(new ObjectDisposedException(nameof(MediaPlayerAudioPlayback)));
            return tcs.Task;
        }
        void Start()
        {
            try
            {
                if (_disposed) { tcs.TrySetCanceled(); return; }
                EnsurePlayer();
                _activeToken = 0;
                try { _player!.Stop(); _player.Close(); } catch { }
                _player!.Volume = Math.Clamp(volume / 100.0, 0, 1);
                _player.Open(new Uri(Path.GetFullPath(filePath)));
                _activeToken = token;
                _player.Play();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }
        try
        {
            if (_dispatcher.CheckAccess()) Start();
            else _dispatcher.BeginInvoke(new Action(Start));
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
        return tcs.Task;
    }

    public void Pause() => OnUi(() =>
    {
        if (_activeToken != 0 && _player != null) _player.Pause();
    });

    public void Resume() => OnUi(() =>
    {
        if (_activeToken != 0 && _player != null) _player.Play();
    });

    public void Stop() => OnUi(() =>
    {
        _activeToken = 0;
        try { _player?.Stop(); _player?.Close(); } catch { }
    });

    public void SetVolume(double volume) => OnUi(() =>
    {
        if (_player != null) _player.Volume = Math.Clamp(volume / 100.0, 0, 1);
    });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            void Close() { _activeToken = 0; try { _player?.Stop(); _player?.Close(); } catch { } _player = null; }
            if (_dispatcher.CheckAccess()) Close();
            else _dispatcher.BeginInvoke(new Action(Close));
        }
        catch { }
    }
}
