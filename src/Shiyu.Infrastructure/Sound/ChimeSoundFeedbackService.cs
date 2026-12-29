using System.Runtime.InteropServices;
using System.Text;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Infrastructure.Sound;

/// <summary>
/// 答题音效：运行时合成短 WAV（不依赖外部音频资源），通过 Windows winmm PlaySound 异步播放。
/// 答对为明亮的「叮」铃音，答错为柔和下行双音，完成一轮为上行小旋律；音频失败不影响任何主流程。
/// </summary>
public sealed class ChimeSoundFeedbackService : ISoundFeedbackService, IDisposable
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndFileName = 0x00020000;
    private const int SampleRate = 44100;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern bool PlaySound([MarshalAs(UnmanagedType.LPWStr)] string? pszSound, IntPtr hmod, uint fdwSound);

    private readonly string? _correctPath;
    private readonly string? _wrongPath;
    private readonly string? _completePath;
    private readonly string? _tempDir;

    public bool Enabled { get; set; } = true;

    public bool IsAvailable => _correctPath is not null;

    public ChimeSoundFeedbackService()
    {
        try
        {
            // 每个进程使用独立临时目录，避免多实例互相覆盖/占用 wav 文件
            var dir = Path.Combine(Path.GetTempPath(), "shiyu-sfx", Environment.ProcessId.ToString());
            Directory.CreateDirectory(dir);
            _tempDir = dir;
            _correctPath = WriteWaveFile(dir, "correct.wav", CreateWave(BuildCorrect(), peak: 0.82));
            _wrongPath = WriteWaveFile(dir, "wrong.wav", CreateWave(BuildWrong(), peak: 0.45));
            _completePath = WriteWaveFile(dir, "complete.wav", CreateWave(BuildComplete(), peak: 0.82));
        }
        catch
        {
            _correctPath = null;
            _wrongPath = null;
            _completePath = null;
        }
    }

    public void PlayCorrect() => Play(_correctPath);

    public void PlayWrong() => Play(_wrongPath);

    public void PlayComplete() => Play(_completePath);

    public void Dispose()
    {
        try { PlaySound(null, IntPtr.Zero, 0); } catch { }
        if (_tempDir is not null)
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private void Play(string? path)
    {
        if (!Enabled || path is null) return;
        try { PlaySound(path, IntPtr.Zero, SndFileName | SndAsync | SndNoDefault); }
        catch { /* 音频设备不可用时静默忽略 */ }
    }

    /// <summary>答对「叮」：C6 主音 + 高八度泛音 + 轻微五度回响，快速起音后指数衰减，接近清脆铃音。</summary>
    private static double[] BuildCorrect()
    {
        var buffer = new double[(int)(SampleRate * 0.55)];
        AddTone(buffer, 1046.50, 1.00, 0.000, 0.52, 0.003, 0.145);
        AddTone(buffer, 2093.00, 0.30, 0.000, 0.34, 0.002, 0.085);
        AddTone(buffer, 3135.96, 0.10, 0.000, 0.22, 0.002, 0.050);
        AddTone(buffer, 1567.98, 0.22, 0.045, 0.30, 0.003, 0.110);
        return buffer;
    }

    /// <summary>答错：柔和的 G4 → Eb4 下行双音，音量较低，不刺耳。</summary>
    private static double[] BuildWrong()
    {
        var buffer = new double[(int)(SampleRate * 0.40)];
        AddTone(buffer, 392.00, 1.00, 0.000, 0.14, 0.008, 0.060);
        AddTone(buffer, 311.13, 0.95, 0.125, 0.22, 0.008, 0.085);
        return buffer;
    }

    /// <summary>一轮完成：C5-E5-G5-C6 上行琶音。</summary>
    private static double[] BuildComplete()
    {
        var buffer = new double[(int)(SampleRate * 0.78)];
        AddTone(buffer, 523.25, 0.95, 0.000, 0.46, 0.003, 0.180);
        AddTone(buffer, 659.25, 0.95, 0.085, 0.42, 0.003, 0.170);
        AddTone(buffer, 783.99, 0.95, 0.170, 0.38, 0.003, 0.160);
        AddTone(buffer, 1046.50, 1.00, 0.255, 0.50, 0.003, 0.190);
        AddTone(buffer, 2093.00, 0.22, 0.255, 0.24, 0.002, 0.070);
        return buffer;
    }

    private static void AddTone(double[] buffer, double freq, double amplitude, double startSec,
        double durationSec, double attackSec, double decaySec)
    {
        var start = (int)(startSec * SampleRate);
        var length = (int)(durationSec * SampleRate);
        for (var i = 0; i < length && start + i < buffer.Length; i++)
        {
            var t = i / (double)SampleRate;
            var attack = attackSec <= 0 ? 1.0 : Math.Min(1.0, t / attackSec);
            var envelope = attack * Math.Exp(-t / decaySec);
            buffer[start + i] += amplitude * Math.Sin(2 * Math.PI * freq * t) * envelope;
        }
    }

    private static string WriteWaveFile(string dir, string name, byte[] data)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static byte[] CreateWave(double[] samples, double peak)
    {
        var max = 0.0;
        foreach (var s in samples) max = Math.Max(max, Math.Abs(s));
        var gain = max <= 1e-9 ? 0 : peak / max;

        using var ms = new MemoryStream(samples.Length * 2 + 44);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        var dataBytes = samples.Length * 2;
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);              // PCM
        bw.Write((short)1);              // mono
        bw.Write(SampleRate);
        bw.Write(SampleRate * 2);        // byte rate
        bw.Write((short)2);              // block align
        bw.Write((short)16);             // bits per sample
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        foreach (var s in samples)
        {
            var v = (short)Math.Round(Math.Clamp(s * gain, -1.0, 1.0) * short.MaxValue);
            bw.Write(v);
        }
        bw.Flush();
        return ms.ToArray();
    }
}
