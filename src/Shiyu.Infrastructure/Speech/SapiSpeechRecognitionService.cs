using System.Speech.Recognition;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Infrastructure.Speech;

/// <summary>
/// Windows 原生离线口语识别（SAPI）：自动检测本机是否安装英文识别引擎。
/// 仅做「读出的内容是否接近目标」的判断；逐音素发音准确度需要云端语音评测服务。
/// </summary>
public sealed class SapiSpeechRecognitionService : ISpeechRecognitionService
{
    private readonly RecognizerInfo? _englishRecognizer;

    public SapiSpeechRecognitionService()
    {
        try
        {
            var installed = SpeechRecognitionEngine.InstalledRecognizers();
            _englishRecognizer = installed.FirstOrDefault(r =>
                (r.Culture?.Name ?? "").StartsWith("en", StringComparison.OrdinalIgnoreCase));
            if (_englishRecognizer is not null)
            {
                IsEnglishAvailable = true;
                StatusDescription = $"英文语音识别已就绪（{_englishRecognizer.Culture.Name}）· 离线识别判断内容匹配与置信度，逐音素发音评分需云端评测";
            }
            else
            {
                IsEnglishAvailable = false;
                var names = installed.Count == 0
                    ? "未安装任何识别引擎"
                    : "仅有 " + string.Join("、", installed.Select(r => $"{r.Culture.Name}（{r.Name}）"));
                StatusDescription = $"未检测到英文语音识别引擎：{names}。请在 Windows「设置 → 时间和语言 → 语言和区域」添加 English (United States)，并在其「语言选项」中安装「语音识别」，重启拾语后自动启用识别评分；当前可先听示范跟读并自评。";
            }
        }
        catch (Exception ex)
        {
            _englishRecognizer = null;
            IsEnglishAvailable = false;
            StatusDescription = "本机语音识别不可用：" + ex.Message + "。可先听示范跟读并自评。";
        }
    }

    public bool IsEnglishAvailable { get; }

    public string StatusDescription { get; }

    public Task<SpeechRecognitionResult> RecognizeAsync(string expectedText, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!IsEnglishAvailable || _englishRecognizer is null)
            return Task.FromResult(new SpeechRecognitionResult(false, false, "", 0, StatusDescription));

        return Task.Run(async () =>
        {
            ct.ThrowIfCancellationRequested();
            SpeechRecognitionEngine? engine = null;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                engine = new SpeechRecognitionEngine(_englishRecognizer);
                engine.InitialSilenceTimeout = TimeSpan.FromSeconds(8);
                engine.EndSilenceTimeout = TimeSpan.FromSeconds(1.1);
                engine.EndSilenceTimeoutAmbiguous = TimeSpan.FromSeconds(1.3);
                var phrase = BuildGrammarPhrase(expectedText);
                if (phrase.Length > 0)
                {
                    try
                    {
                        // 语法必须指定识别器语言，否则在中文系统上会因语言不匹配而被静默丢弃
                        var builder = new GrammarBuilder { Culture = _englishRecognizer.Culture };
                        builder.Append(phrase);
                        engine.LoadGrammar(new Grammar(builder));
                    }
                    catch { /* 目标短语语法失败时退回听写语法 */ }
                }
                engine.LoadGrammar(new DictationGrammar());
                engine.SetInputToDefaultAudioDevice();

                var wait = timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(12) : timeout;
                timeoutCts.CancelAfter(wait);
                var completion = new TaskCompletionSource<RecognizeCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                engine.RecognizeCompleted += (_, e) => completion.TrySetResult(e);
                using var registration = timeoutCts.Token.Register(() =>
                {
                    try { engine.RecognizeAsyncCancel(); } catch { }
                    completion.TrySetCanceled(timeoutCts.Token);
                });

                engine.RecognizeAsync(RecognizeMode.Single);
                RecognizeCompletedEventArgs completed;
                try
                {
                    completed = await completion.Task.ConfigureAwait(false);
                }
                catch (TaskCanceledException)
                {
                    // 区分调用方取消与超时未说话
                    if (ct.IsCancellationRequested)
                        return new SpeechRecognitionResult(true, false, "", 0, "已取消录音。");
                    return new SpeechRecognitionResult(true, false, "", 0, "没有听到清晰的英文朗读，请靠近麦克风再试一次。");
                }

                if (ct.IsCancellationRequested)
                    return new SpeechRecognitionResult(true, false, "", 0, "已取消录音。");
                if (completed.Error is not null) throw completed.Error;

                var result = completed.Result;
                if (result is null)
                    return new SpeechRecognitionResult(true, false, "", 0, "没有听到清晰的英文朗读，请靠近麦克风再试一次。");

                var text = (result.Text ?? "").Trim();
                if (text.Length == 0)
                    return new SpeechRecognitionResult(true, false, "", 0, "没有听清内容，请再大声读一遍。");

                return new SpeechRecognitionResult(true, true, text, result.Confidence, null);
            }
            catch (OperationCanceledException)
            {
                return new SpeechRecognitionResult(true, false, "", 0, "已取消录音。");
            }
            catch (Exception ex)
            {
                return new SpeechRecognitionResult(true, false, "", 0,
                    "无法使用麦克风或语音识别失败：" + ex.Message + "。请确认麦克风已连接，并在系统设置中允许应用访问麦克风。");
            }
            finally
            {
                try { engine?.Dispose(); } catch { }
            }
        }, ct);
    }

    private static string BuildGrammarPhrase(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var cleaned = new string(text.Select(c => char.IsLetterOrDigit(c) || c == '\'' || char.IsWhiteSpace(c) ? c : ' ').ToArray());
        return string.Join(" ", cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
