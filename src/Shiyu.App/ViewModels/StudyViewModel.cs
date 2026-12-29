using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shiyu.App.Infrastructure;
using Shiyu.Application;
using Shiyu.Application.Ai;
using Shiyu.Application.Profile;
using Shiyu.Application.Study;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.App.ViewModels;

public sealed partial class PracticeOptionVm : ObservableObject
{
    public string Label { get; init; } = "";
    public string Text { get; init; } = "";
    public int Index { get; init; }
    [ObservableProperty] private bool isSelected;
    [ObservableProperty] private bool showRight;
    [ObservableProperty] private bool showWrong;
}

public sealed partial class StudyViewModel : ObservableObject, IPageViewModel
{
    private readonly ProfileService _profiles;
    private readonly StudyService _study;
    private readonly SettingsService _settings;
    private readonly AiService _ai;
    private readonly ISpeechService _speech;
    private readonly ISpeechRecognitionService _recognition;
    private readonly ISoundFeedbackService _sound;
    private readonly AppNavigation _nav;
    private readonly IEventBus _bus;

    private readonly List<StudyCardDto> _cards = new();
    private readonly HashSet<string> _requeued = new();
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _cardWatch = new();
    private string _userId = ProfileService.LocalUserId;
    private string _sessionId = "";
    private int _index;
    private DateTimeOffset _startTime;
    private bool _submitting;
    private bool _isWordPlan;
    private bool _sessionClosed = true;

    [ObservableProperty] private int budgetMinutes = 15;
    [ObservableProperty] private int budgetWords;
    [ObservableProperty] private StudyMode mode = StudyMode.Standard;
    [ObservableProperty] private string modeLabel = "标准模式";
    [ObservableProperty] private string counterText = "0 / 0";
    [ObservableProperty] private double progressPercent;
    [ObservableProperty] private string timerText = "00:00";
    [ObservableProperty] private bool isFlipped;
    [ObservableProperty] private bool isEmpty;
    [ObservableProperty] private bool isFinished;
    [ObservableProperty] private bool hasCards;

    // 当前卡片
    [ObservableProperty] private string wordText = "";
    [ObservableProperty] private string phonetic = "";
    [ObservableProperty] private string partOfSpeech = "";
    [ObservableProperty] private string meaning = "";
    [ObservableProperty] private string exampleEn = "";
    [ObservableProperty] private string exampleCn = "";
    [ObservableProperty] private string mnemonic = "";
    [ObservableProperty] private string collocation = "";
    [ObservableProperty] private string synonyms = "";
    [ObservableProperty] private string bookTitle = "";
    [ObservableProperty] private string stateTag = "新词";
    [ObservableProperty] private string lastFeedback = "";
    [ObservableProperty] private bool isUsPhonetic = false;
    [ObservableProperty] private string phoneticLabel = "美";

    // 雅思专项训练（听力听写 / 例句填空 / 同义替换 / 口语跟读）
    [ObservableProperty] private bool isPracticeMode;
    [ObservableProperty] private bool showFlashcard;
    [ObservableProperty] private bool showPractice;
    [ObservableProperty] private string practiceTitle = "";
    [ObservableProperty] private string practicePrompt = "";
    [ObservableProperty] private string practiceHint = "";
    [ObservableProperty] private string practiceInput = "";
    [ObservableProperty] private bool practiceInputVisible;
    [ObservableProperty] private bool practiceOptionsVisible;
    [ObservableProperty] private bool practiceResultVisible;
    [ObservableProperty] private bool practiceCorrect;
    [ObservableProperty] private string practiceResultText = "";
    [ObservableProperty] private string practiceDetail = "";
    [ObservableProperty] private bool practiceSpeakVisible;
    [ObservableProperty] private bool practiceSentenceSpeakVisible;
    [ObservableProperty] private string practiceSpeakLabel = "🔊 再听一遍";
    [ObservableProperty] private string practiceReplayLabel = "🔊 听例句";
    // 口语跟读
    [ObservableProperty] private bool showSpeakingControls;
    [ObservableProperty] private bool speakingRecognizerAvailable;
    [ObservableProperty] private string speakingEngineNote = "";
    [ObservableProperty] private bool isListening;
    [ObservableProperty] private string speakingStatus = "";
    [ObservableProperty] private string speakingButtonText = "🎤 开始跟读";
    public ObservableCollection<PracticeOptionVm> PracticeOptions { get; } = new();
    [ObservableProperty] private string emptyTitle = "这一轮暂时没有可学的词";
    [ObservableProperty] private string emptyHint = "可能今天到期的复习已清空，或者还没有加入词书。加入一本词书，马上就能开始。";

    // AI 增强
    [ObservableProperty] private bool isAiPanelVisible;
    [ObservableProperty] private bool isAiLoading;
    [ObservableProperty] private string aiNotice = "";
    [ObservableProperty] private string aiMemoryTip = "";
    [ObservableProperty] private string aiConfusable = "";
    public ObservableCollection<AiExample> AiExamples { get; } = new();

    // 总结
    [ObservableProperty] private string summarySub = "";
    [ObservableProperty] private int sumTotal;
    [ObservableProperty] private int sumNew;
    [ObservableProperty] private int sumReview;
    [ObservableProperty] private int sumAgain;
    [ObservableProperty] private string sumAccuracy = "0%";
    [ObservableProperty] private string summaryStreakNote = "";

    public StudyViewModel(ProfileService profiles, StudyService study, SettingsService settings, AiService ai,
        ISpeechService speech, ISpeechRecognitionService recognition, ISoundFeedbackService sound, AppNavigation nav, IEventBus bus)
    {
        _profiles = profiles;
        _study = study;
        _settings = settings;
        _ai = ai;
        _speech = speech;
        _recognition = recognition;
        _sound = sound;
        _nav = nav;
        _bus = bus;
        SpeakingRecognizerAvailable = recognition.IsEnglishAvailable;
        SpeakingEngineNote = recognition.StatusDescription;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => UpdateTimer();
    }

    public async Task InitializeAsync(object? arg)
    {
        // 若上一轮会话尚未结算（例如直接重新进入学习页），先关闭旧会话并停止旧计时器
        await CloseSessionIfOpenAsync();
        _timer.Stop();
        _speech.Stop();

        var start = arg as StudyStartArg ?? new StudyStartArg(15, StudyMode.Standard);
        BudgetMinutes = start.Minutes;
        BudgetWords = start.WordTarget;
        Mode = start.Mode;
        IsPracticeMode = TimeBudget.IsPracticeMode(Mode);
        _isWordPlan = Mode == StudyMode.Standard && BudgetWords > 0;
        ModeLabel = Mode switch
        {
            StudyMode.Quick => "极速复习 · 只刷到期词",
            StudyMode.Dictation => "雅思听力 · 听写",
            StudyMode.Cloze => "雅思阅读 · 例句填空",
            StudyMode.Synonym => "雅思阅读 · 同义替换",
            StudyMode.Speaking => "雅思口语 · 跟读",
            _ => _isWordPlan ? $"{BudgetWords} 词 · 词卡学习" : $"{BudgetMinutes} 分钟 · 标准模式",
        };
        (EmptyTitle, EmptyHint) = Mode switch
        {
            StudyMode.Dictation => ("当前没有可听写的词", "先加入词书或等复习到期，再回来做听力听写。"),
            StudyMode.Cloze => ("当前没有可挖空的例句", "例句填空需要带真题例句的词书：《雅思词汇真经》或《剑桥商务英语 BEC》。先加入并学习，或等待复习到期。"),
            StudyMode.Synonym => ("当前没有同义替换题", "同义替换来自《雅思阅读考点词 538》《雅思听力同义替换 179》等词书；加入后先学一部分词，即可开始专项训练。"),
            StudyMode.Speaking => ("当前没有可跟读的内容", "先加入词书或等复习到期，再回来做口语跟读。"),
            _ => ("这一轮暂时没有可学的词", "可能今天到期的复习已清空，或者还没有加入词书。加入一本词书，马上就能开始。"),
        };

        var user = await _profiles.GetCurrentUserAsync();
        _userId = user.Id;

        var session = _isWordPlan
            ? await _study.CreateWordSessionAsync(_userId, BudgetWords, Mode)
            : await _study.CreateSessionAsync(_userId, BudgetMinutes, Mode);
        _sessionId = session.SessionId;
        _sessionClosed = false;
        _cards.Clear();
        _cards.AddRange(session.Cards);
        _requeued.Clear();
        _index = 0;
        IsFinished = false;
        IsEmpty = _cards.Count == 0;
        HasCards = _cards.Count > 0;
        LastFeedback = "";
        IsFlipped = false;
        IsAiPanelVisible = false;
        ShowFlashcard = false;
        ShowPractice = false;
        _startTime = DateTimeOffset.UtcNow;
        UpdateTimer();
        _timer.Start();

        if (HasCards) LoadCard(_cards[0]);
        else _timer.Stop();
    }

    private void UpdateTimer()
    {
        var elapsed = DateTimeOffset.UtcNow - _startTime;
        TimerText = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
    }

    private void LoadCard(StudyCardDto card)
    {
        var w = card.Word;
        WordText = w.Spelling;
        IsUsPhonetic = false;
        Phonetic = string.IsNullOrWhiteSpace(w.PhoneticUs) ? w.PhoneticUk : w.PhoneticUs;
        PhoneticLabel = "美";
        PartOfSpeech = w.PartOfSpeech;
        Meaning = w.MeaningCn;
        ExampleEn = w.ExampleEn;
        ExampleCn = w.ExampleCn;
        Mnemonic = string.IsNullOrWhiteSpace(w.Mnemonic) ? "" : "💡 记忆：" + w.Mnemonic;
        Collocation = string.IsNullOrWhiteSpace(w.Collocation) ? "" : "搭配：" + w.Collocation;
        Synonyms = string.IsNullOrWhiteSpace(w.Synonyms) ? "" : "同义替换：" + w.Synonyms;
        BookTitle = card.BookTitle;
        StateTag = card.IsNew ? "新词" : "复习";
        IsFlipped = false;
        LastFeedback = "";
        IsAiPanelVisible = false;
        AiExamples.Clear();
        AiNotice = "";
        AiMemoryTip = "";
        AiConfusable = "";
        CounterText = $"{_index + 1} / {_cards.Count}";
        ProgressPercent = _cards.Count == 0 ? 0 : _index * 100.0 / _cards.Count;
        _cardWatch.Restart();

        ShowFlashcard = HasCards && !IsPracticeMode;
        ShowPractice = HasCards && IsPracticeMode;
        if (IsPracticeMode) LoadPracticeCard(card);
        else ResetPracticeState();
    }

    private void ResetPracticeState()
    {
        PracticeTitle = "";
        PracticePrompt = "";
        PracticeHint = "";
        PracticeInput = "";
        PracticeInputVisible = false;
        PracticeOptionsVisible = false;
        PracticeResultVisible = false;
        PracticeCorrect = false;
        PracticeResultText = "";
        PracticeDetail = "";
        PracticeSpeakVisible = false;
        PracticeSentenceSpeakVisible = false;
        PracticeSpeakLabel = "🔊 再听一遍";
        PracticeReplayLabel = "🔊 听例句";
        ShowSpeakingControls = false;
        IsListening = false;
        SpeakingStatus = "";
        SpeakingButtonText = "🎤 开始跟读";
        PracticeOptions.Clear();
    }

    private void LoadPracticeCard(StudyCardDto card)
    {
        ResetPracticeState();
        var w = card.Word;
        PracticeTitle = card.PracticeMode switch
        {
            StudyMode.Dictation => "🎧 雅思听力 · 听写",
            StudyMode.Cloze => "📖 雅思阅读 · 例句填空",
            StudyMode.Synonym => "🔄 雅思阅读 · 同义替换",
            StudyMode.Speaking => "🎤 雅思口语 · 跟读",
            _ => "专项训练",
        };
        PracticeSpeakVisible = card.PracticeMode is StudyMode.Dictation or StudyMode.Cloze or StudyMode.Synonym;
        PracticeSpeakLabel = card.PracticeMode switch
        {
            StudyMode.Dictation => "🔊 再听一遍",
            StudyMode.Cloze => "🔊 听单词",
            StudyMode.Synonym => "🔊 听单词",
            _ => "🔊 再听一遍",
        };
        PracticeSentenceSpeakVisible = card.PracticeMode == StudyMode.Cloze && !string.IsNullOrWhiteSpace(w.ExampleEn);
        PracticeReplayLabel = card.PracticeMode == StudyMode.Speaking ? "🔊 听示范" : "🔊 听例句";

        switch (card.PracticeMode)
        {
            case StudyMode.Dictation:
            {
                PracticePrompt = string.IsNullOrWhiteSpace(w.MeaningCn) ? "听发音，写出你听到的单词或短语" : $"{w.PartOfSpeech} {w.MeaningCn}".Trim();
                var phonetic = string.IsNullOrWhiteSpace(Phonetic) ? "" : $"/{Phonetic}/ · ";
                var letters = w.Spelling.Count(char.IsLetter);
                var spaceNote = w.Spelling.Contains(' ') ? "（含空格）" : "";
                PracticeHint = $"{phonetic}共 {letters} 个字母{spaceNote} · 点击「再听一遍」重播";
                PracticeInputVisible = true;
                PracticeOptionsVisible = false;
                _ = _speech.SpeakAsync(w.Spelling, americanAccent: true);
                break;
            }
            case StudyMode.Cloze:
                PracticePrompt = card.PracticePrompt;
                PracticeHint = $"{w.PartOfSpeech} {w.MeaningCn}".Trim();
                PracticeInputVisible = true;
                PracticeOptionsVisible = false;
                break;
            case StudyMode.Synonym:
            {
                PracticePrompt = w.Spelling;
                PracticeHint = $"{w.PartOfSpeech} {w.MeaningCn}".Trim();
                PracticeInputVisible = false;
                PracticeOptionsVisible = true;
                for (var i = 0; i < card.PracticeOptions.Count; i++)
                    PracticeOptions.Add(new PracticeOptionVm { Label = ((char)('A' + i)).ToString(), Text = card.PracticeOptions[i], Index = i });
                break;
            }
            case StudyMode.Speaking:
            {
                var sentence = (w.ExampleEn ?? "").Trim();
                var target = string.IsNullOrWhiteSpace(card.PracticePrompt)
                    ? (sentence.Length > 0 ? sentence : w.Spelling)
                    : card.PracticePrompt.Trim();
                PracticePrompt = target;
                var meaning = $"{w.PartOfSpeech} {w.MeaningCn}".Trim();
                PracticeHint = sentence.Length > 0 && !string.IsNullOrWhiteSpace(w.ExampleCn)
                    ? $"{meaning} · {w.ExampleCn.Trim()}"
                    : meaning;
                PracticeInputVisible = false;
                PracticeOptionsVisible = false;
                ShowSpeakingControls = true;
                _ = _speech.SpeakAsync(target, americanAccent: true);
                break;
            }
        }
    }

    public void TogglePhonetic()
    {
        var card = CurrentCard();
        if (card is null) return;
        IsUsPhonetic = !IsUsPhonetic;
        var w = card.Word;
        Phonetic = IsUsPhonetic
            ? (string.IsNullOrWhiteSpace(w.PhoneticUs) ? w.PhoneticUk : w.PhoneticUs)
            : (string.IsNullOrWhiteSpace(w.PhoneticUk) ? w.PhoneticUs : w.PhoneticUk);
        PhoneticLabel = IsUsPhonetic ? "美" : "英";
    }

    private StudyCardDto? CurrentCard() => _index >= 0 && _index < _cards.Count ? _cards[_index] : null;

    [RelayCommand]
    private void Flip()
    {
        if (!HasCards || IsFinished || IsPracticeMode) return;
        IsFlipped = !IsFlipped;
    }

    [RelayCommand]
    private void Speak()
    {
        var card = CurrentCard();
        if (card is null) return;
        var text = IsPracticeMode
            ? (card.PracticeMode == StudyMode.Speaking ? card.PracticeAnswer : card.Word.Spelling)
            : (IsFlipped ? $"{card.Word.Spelling}. {card.Word.ExampleEn}" : card.Word.Spelling);
        _ = _speech.SpeakAsync(text, americanAccent: true);
    }

    [RelayCommand]
    private void SpeakExample()
    {
        var card = CurrentCard();
        if (card is null) return;
        var text = string.IsNullOrWhiteSpace(card.Word.ExampleEn) ? card.Word.Spelling : card.Word.ExampleEn;
        _ = _speech.SpeakAsync(text, americanAccent: true);
    }

    [RelayCommand]
    private void StopSpeak() => _speech.Stop();

    [RelayCommand]
    private async Task Rate(string ratingText)
    {
        if (_submitting || IsFinished || !HasCards || IsPracticeMode) return;
        if (!int.TryParse(ratingText, out var ratingInt) || ratingInt is < 1 or > 4) return;
        if (!IsFlipped) { IsFlipped = true; return; } // 未翻面先翻面，避免误评

        var card = CurrentCard();
        if (card is null) return;
        _submitting = true;
        try
        {
            if (!await SubmitCardRatingAsync(card, (ReviewRating)ratingInt)) return;
            if (ratingInt >= 3) _sound.PlayCorrect();
            else if (ratingInt == 1) _sound.PlayWrong();
            await AdvanceAsync();
        }
        finally
        {
            _submitting = false;
        }
    }

    private async Task<bool> SubmitCardRatingAsync(StudyCardDto card, ReviewRating rating)
    {
        var elapsedMs = (int)_cardWatch.ElapsedMilliseconds;
        var outcome = await _study.SubmitReviewAsync(_userId, _sessionId, card.Word.Id, Guid.NewGuid().ToString("N"), rating, elapsedMs);
        if (!outcome.Success)
        {
            LastFeedback = "保存失败：" + outcome.Error;
            return false;
        }
        LastFeedback = outcome.NextState switch
        {
            WordState.Learning => "再记一下 · 约 10 分钟后再次出现",
            WordState.Relearning => "没关系 · 10 分钟后再复习它",
            WordState.Mastered => "🎉 已掌握！",
            _ => outcome.DueAt is { } due ? $"下次复习：{due.ToLocalTime():M 月 d 日}" : "已安排复习",
        };
        // Again 的词在当轮末尾重现一次，强化记忆
        if (rating == ReviewRating.Again && _requeued.Add(card.Word.Id))
            _cards.Add(card with { IsNew = false });
        return true;
    }

    private async Task AdvanceAsync()
    {
        _index++;
        if (_index >= _cards.Count)
        {
            _sound.PlayComplete();
            await FinishInternalAsync();
            return;
        }
        LoadCard(_cards[_index]);
    }

    // ===== 雅思专项训练交互 =====

    [RelayCommand]
    private async Task SubmitPractice()
    {
        if (!IsPracticeMode || IsFinished || !HasCards || PracticeResultVisible || _submitting) return;
        var card = CurrentCard();
        if (card is null) return;
        if (card.PracticeMode is not (StudyMode.Dictation or StudyMode.Cloze)) return;
        var input = (PracticeInput ?? "").Trim();
        if (input.Length == 0) return;
        var correct = StudyService.AnswersMatch(card.PracticeAnswer, input);
        await CompletePracticeAsync(card, correct);
    }

    [RelayCommand]
    private async Task SelectPracticeOption(PracticeOptionVm option)
    {
        if (!IsPracticeMode || IsFinished || !HasCards || PracticeResultVisible || _submitting) return;
        var card = CurrentCard();
        if (card is null || card.PracticeMode != StudyMode.Synonym) return;
        if (option.Index < 0 || option.Index >= PracticeOptions.Count) return;
        option.IsSelected = true;
        await CompletePracticeAsync(card, option.Index == card.PracticeAnswerIndex);
    }

    private async Task CompletePracticeAsync(StudyCardDto card, bool correct)
    {
        _submitting = true;
        try
        {
            if (card.PracticeMode == StudyMode.Synonym)
            {
                foreach (var o in PracticeOptions)
                {
                    o.ShowRight = o.Index == card.PracticeAnswerIndex;
                    o.ShowWrong = o.IsSelected && o.Index != card.PracticeAnswerIndex;
                }
            }

            var saved = await SubmitCardRatingAsync(card, correct ? ReviewRating.Good : ReviewRating.Again);
            PracticeCorrect = correct;
            PracticeResultVisible = true;
            if (!saved)
            {
                PracticeResultText = LastFeedback;
                PracticeDetail = "";
                return;
            }

            if (correct) _sound.PlayCorrect();
            else _sound.PlayWrong();
            var answerLine = correct ? "✅ 回答正确！" : $"❌ 正确答案：{card.PracticeAnswer}";
            if (!correct && card.PracticeMode == StudyMode.Dictation && !string.IsNullOrWhiteSpace(PracticeInput))
                answerLine += $"（你的答案：{PracticeInput.Trim()}）";
            PracticeResultText = $"{answerLine} · {LastFeedback}";
            PracticeDetail = BuildPracticeDetail(card);
            if (card.PracticeMode != StudyMode.Synonym) PracticeInputVisible = false;
        }
        finally
        {
            _submitting = false;
        }
    }

    private static string BuildPracticeDetail(StudyCardDto card)
    {
        var w = card.Word;
        var lines = new List<string>();
        var phonetic = string.IsNullOrWhiteSpace(w.PhoneticUs) ? w.PhoneticUk : w.PhoneticUs;
        var head = $"{w.Spelling}" + (string.IsNullOrWhiteSpace(phonetic) ? "" : $" /{phonetic}/") + " " + $"{w.PartOfSpeech} {w.MeaningCn}".Trim();
        lines.Add(head.Trim());
        if (!string.IsNullOrWhiteSpace(w.Synonyms)) lines.Add($"同义替换：{w.Synonyms}");
        if (!string.IsNullOrWhiteSpace(w.ExampleEn)) lines.Add($"例句：{w.ExampleEn}" + (string.IsNullOrWhiteSpace(w.ExampleCn) ? "" : $"\n{w.ExampleCn}"));
        if (!string.IsNullOrWhiteSpace(w.Collocation)) lines.Add($"常用搭配：{w.Collocation}");
        if (!string.IsNullOrWhiteSpace(w.Mnemonic)) lines.Add($"记忆：{w.Mnemonic}");
        return string.Join("\n", lines);
    }

    [RelayCommand]
    private async Task StartSpeaking()
    {
        if (Mode != StudyMode.Speaking || IsFinished || !HasCards || PracticeResultVisible || _submitting || IsListening) return;
        var card = CurrentCard();
        if (card is null) return;
        if (!_recognition.IsEnglishAvailable)
        {
            SpeakingStatus = "未检测到英文语音识别引擎，暂时无法录音评分。" + _recognition.StatusDescription;
            return;
        }

        var expected = string.IsNullOrWhiteSpace(card.PracticeAnswer) ? card.Word.Spelling : card.PracticeAnswer.Trim();
        _speech.Stop();
        IsListening = true;
        SpeakingButtonText = "🎤 正在听…";
        SpeakingStatus = "请大声读出上面的内容，读完后停顿约 1 秒会自动识别…";
        try
        {
            var result = await _recognition.RecognizeAsync(expected, TimeSpan.FromSeconds(15));
            if (!result.Available)
            {
                SpeakingStatus = result.Error ?? _recognition.StatusDescription;
                return;
            }
            if (!result.Success)
            {
                SpeakingStatus = result.Error ?? "没有听清，请靠近麦克风再试一次。";
                return;
            }

            var eval = SpeakingEvaluator.Evaluate(expected, result.RecognizedText, result.Confidence);
            var detail = BuildSpeakingDetail(card, expected, result.RecognizedText, eval);
            var title = $"🎯 跟读评分 {eval.Score} 分 · {eval.Feedback}";
            await CompleteSpeakingAsync(card, eval.Passed, title, detail);
        }
        catch (Exception ex)
        {
            SpeakingStatus = "语音识别出错：" + ex.Message;
        }
        finally
        {
            IsListening = false;
            SpeakingButtonText = "🎤 开始跟读";
            if (PracticeResultVisible) SpeakingStatus = "";
        }
    }

    [RelayCommand]
    private void OpenSpeechSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:regionlanguage") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SpeakingStatus = "无法打开系统语言设置，请手动前往 Windows「设置 → 时间和语言 → 语言和区域」添加 English (United States)。" + ex.Message;
        }
    }

    [RelayCommand]
    private void SpeakingSelfGood() => _ = SelfAssessSpeakingAsync(true);

    [RelayCommand]
    private void SpeakingSelfAgain() => _ = SelfAssessSpeakingAsync(false);

    private async Task SelfAssessSpeakingAsync(bool good)
    {
        if (Mode != StudyMode.Speaking || IsFinished || !HasCards || PracticeResultVisible || _submitting || IsListening) return;
        var card = CurrentCard();
        if (card is null) return;
        var expected = string.IsNullOrWhiteSpace(card.PracticeAnswer) ? card.Word.Spelling : card.PracticeAnswer.Trim();
        var detail = BuildSpeakingDetail(card, expected, "", null);
        await CompleteSpeakingAsync(card, good, good ? "✅ 跟读完成（自评）" : "😅 标记为需要再练（自评）", detail);
    }

    private async Task CompleteSpeakingAsync(StudyCardDto card, bool passed, string resultTitle, string detail)
    {
        _submitting = true;
        try
        {
            IsListening = false;
            SpeakingStatus = "";
            SpeakingButtonText = "🎤 开始跟读";
            ShowSpeakingControls = false;
            var saved = await SubmitCardRatingAsync(card, passed ? ReviewRating.Good : ReviewRating.Again);
            PracticeCorrect = passed;
            PracticeResultVisible = true;
            if (!saved)
            {
                PracticeResultText = LastFeedback;
                PracticeDetail = "";
                return;
            }
            if (passed) _sound.PlayCorrect();
            else _sound.PlayWrong();
            PracticeResultText = $"{resultTitle} · {LastFeedback}";
            PracticeDetail = detail;
        }
        finally
        {
            _submitting = false;
        }
    }

    private static string BuildSpeakingDetail(StudyCardDto card, string expected, string recognized, SpeakingEvaluation? eval)
    {
        var w = card.Word;
        var lines = new List<string> { $"目标：{expected}" };
        if (eval is not null)
        {
            lines.Add($"识别：{recognized}");
            lines.Add($"内容匹配 {eval.TextSimilarity:P0} · 识别置信度 {eval.Confidence:P0}");
        }
        else
        {
            lines.Add("未进行机器识别，本次按自评记录。");
        }
        var meaning = $"{w.PartOfSpeech} {w.MeaningCn}".Trim();
        if (meaning.Length > 0) lines.Add(meaning);
        if (!string.IsNullOrWhiteSpace(w.ExampleCn)) lines.Add("译文：" + w.ExampleCn.Trim());
        return string.Join("\n", lines);
    }

    [RelayCommand]
    private async Task NextPractice()
    {
        if (!PracticeResultVisible || _submitting) return;
        PracticeResultVisible = false;
        await AdvanceAsync();
    }

    [RelayCommand]
    private void RateAgain() => _ = Rate("1");
    [RelayCommand]
    private void RateHard() => _ = Rate("2");
    [RelayCommand]
    private void RateGood() => _ = Rate("3");
    [RelayCommand]
    private void RateEasy() => _ = Rate("4");

    [RelayCommand]
    private async Task ToggleAiCard()
    {
        if (IsAiPanelVisible) { IsAiPanelVisible = false; return; }
        IsAiPanelVisible = true;
        var card = CurrentCard();
        if (card is null) return;
        IsAiLoading = true;
        try
        {
            var result = await _ai.ExplainWordAsync(_userId, card.Word.Id);
            AiExamples.Clear();
            foreach (var ex in result.Examples) AiExamples.Add(ex);
            AiMemoryTip = result.MemoryTip;
            AiConfusable = result.Confusable;
            AiNotice = result.Degraded
                ? "AI 暂不可用，已降级为本地例句与记忆提示。"
                : result.FromCache ? "来自本地 AI 缓存（30 天内有效）。" : $"AI 增强内容 · {result.Word}";
        }
        finally
        {
            IsAiLoading = false;
        }
    }

    [RelayCommand]
    private async Task ExitStudy()
    {
        if (IsFinished || !HasCards) { _nav.Go("dashboard", null); return; }
        if (_index > 0) { await FinishInternalAsync(); return; }
        await CloseSessionIfOpenAsync();
        _nav.Go("dashboard", null);
    }

    /// <summary>页面卸载（切换导航）时调用：停止计时器并结算未完成的会话（按服务层判定记为 Abandoned）。</summary>
    public async Task OnLeaveAsync()
    {
        _speech.Stop();
        await CloseSessionIfOpenAsync();
    }

    private async Task CloseSessionIfOpenAsync()
    {
        _timer.Stop();
        if (_sessionClosed || string.IsNullOrEmpty(_sessionId)) return;
        _sessionClosed = true;
        try { await _study.FinishSessionAsync(_userId, _sessionId); }
        catch { /* 离开页面时结算失败不影响后续导航 */ }
    }

    private async Task FinishInternalAsync()
    {
        _timer.Stop();
        _speech.Stop();
        ProgressPercent = 100;
        CounterText = $"{_cards.Count} / {_cards.Count}";
        _sessionClosed = true;
        var summary = await _study.FinishSessionAsync(_userId, _sessionId);
        SumTotal = summary.ReviewedCount;
        SumNew = summary.NewCount;
        SumReview = Math.Max(0, summary.ReviewedCount - summary.NewCount);
        SumAgain = summary.AgainCount;
        SumAccuracy = $"{summary.Accuracy:0.#}%";
        SummarySub = Mode switch
        {
            StudyMode.Quick => "极速复习 · 只刷到期词",
            StudyMode.Dictation => "雅思听力 · 听写训练",
            StudyMode.Cloze => "雅思阅读 · 例句填空训练",
            StudyMode.Synonym => "雅思阅读 · 同义替换训练",
            StudyMode.Speaking => "雅思口语 · 跟读训练",
            _ => _isWordPlan ? $"{BudgetWords} 词 · 词卡学习" : $"{BudgetMinutes} 分钟学习",
        } + (summary.CheckedIn ? " · 已完成今日保底打卡" : "");
        SummaryStreakNote = summary.CheckedIn ? "🔥 连续打卡已记录" : "完成 3 个词即算今日打卡";
        IsFinished = true;
        HasCards = false;
        ShowFlashcard = false;
        ShowPractice = false;
        PracticeResultVisible = false;
        _bus.Publish(new ReviewSessionFinishedEvent(summary));
    }

    [RelayCommand]
    private void SummaryDone() => _nav.Go("dashboard", null);

    [RelayCommand]
    private void SummaryGoAi() => _nav.Go("ai", null);

    [RelayCommand]
    private void GoWordbooks() => _nav.Go("wordbooks", null);

    [RelayCommand]
    private void GoAi() => _nav.Go("ai", null);
}

public sealed record ReviewSessionFinishedEvent(SessionSummary Summary);
