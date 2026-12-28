using System.Globalization;
using System.Speech.Synthesis;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Infrastructure.Speech;

/// <summary>Windows 原生离线朗读（SAPI）：优选中英双语语音，找不到对应口音时自动回退到默认语音。</summary>
public sealed class SapiSpeechService : ISpeechService, IDisposable
{
    private readonly SpeechSynthesizer _synth;
    private readonly object _gate = new();
    private bool _available;

    public SapiSpeechService()
    {
        _synth = new SpeechSynthesizer();
        try
        {
            _synth.SetOutputToDefaultAudioDevice();
            _available = _synth.GetInstalledVoices().Count > 0;
        }
        catch
        {
            _available = false;
        }
    }

    public bool IsAvailable => _available;

    public Task SpeakAsync(string text, bool americanAccent, CancellationToken ct = default)
    {
        if (!_available || string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;
        var clean = (text ?? "").Trim();
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                try
                {
                    _synth.SpeakAsyncCancelAll();
                    var voice = PickVoice(americanAccent);
                    if (voice is not null) _synth.SelectVoice(voice);
                    _synth.Rate = -1;
                    _synth.SpeakAsync(clean);
                }
                catch { /* 朗读失败不阻塞学习 */ }
            }
        }, ct);
    }

    public void Stop()
    {
        if (!_available) return;
        lock (_gate)
        {
            try { _synth.SpeakAsyncCancelAll(); } catch { }
        }
    }

    private string? PickVoice(bool american)
    {
        try
        {
            var voices = _synth.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo).ToList();
            var wanted = american ? "en-US" : "en-GB";
            var exact = voices.FirstOrDefault(v => (v.Culture?.Name ?? "").Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact.Name;
            var anyEnglish = voices.FirstOrDefault(v => (v.Culture?.Name ?? "").StartsWith("en", StringComparison.OrdinalIgnoreCase));
            return anyEnglish?.Name ?? voices.FirstOrDefault()?.Name;
        }
        catch { return null; }
    }

    public void Dispose()
    {
        try { _synth.Dispose(); } catch { }
    }
}
