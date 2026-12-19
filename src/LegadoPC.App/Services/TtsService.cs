using System.Speech.Synthesis;
using System.Windows;

namespace LegadoPC.App.Services;

/// <summary>系统语音朗读（Windows 原生 SAPI，无 Web 依赖）。</summary>
public sealed class TtsService : IDisposable
{
    private SpeechSynthesizer? _synth;
    private bool _available;
    private bool _disposed;

    public event Action? SpeakCompleted;

    public TtsService()
    {
        try
        {
            _synth = new SpeechSynthesizer();
            _synth.SpeakCompleted += (_, _) => SpeakCompleted?.Invoke();
            _available = true;
        }
        catch
        {
            _available = false;
        }
    }

    public bool IsAvailable => _available && _synth != null;

    public List<string> GetVoices()
    {
        var list = new List<string>();
        if (!IsAvailable) return list;
        try
        {
            foreach (var v in _synth!.GetInstalledVoices())
            {
                if (v.Enabled) list.Add(v.VoiceInfo.Name);
            }
        }
        catch { }
        return list;
    }

    public void Configure(string? voiceName, int rate, int volume)
    {
        if (!IsAvailable) return;
        try
        {
            if (!string.IsNullOrEmpty(voiceName))
            {
                var voices = GetVoices();
                if (voices.Contains(voiceName)) _synth!.SelectVoice(voiceName);
            }
            _synth!.Rate = Math.Clamp(rate, -10, 10);
            _synth.Volume = Math.Clamp(volume, 0, 100);
        }
        catch { }
    }

    public void Speak(string text)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(text)) return;
        try
        {
            _synth!.SpeakAsync(text);
        }
        catch { }
    }

    public void Pause()
    {
        if (!IsAvailable) return;
        try { _synth!.Pause(); } catch { }
    }

    public void Resume()
    {
        if (!IsAvailable) return;
        try { _synth!.Resume(); } catch { }
    }

    public void Stop()
    {
        if (!IsAvailable) return;
        try { _synth!.SpeakAsyncCancelAll(); } catch { }
    }

    public bool IsSpeaking
    {
        get
        {
            if (!IsAvailable) return false;
            try { return _synth!.State is SynthesizerState.Speaking or SynthesizerState.Paused; }
            catch { return false; }
        }
    }

    public bool IsPaused
    {
        get
        {
            if (!IsAvailable) return false;
            try { return _synth!.State == SynthesizerState.Paused; }
            catch { return false; }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _synth?.SpeakAsyncCancelAll(); } catch { }
        try { _synth?.Dispose(); } catch { }
        _synth = null;
    }
}
