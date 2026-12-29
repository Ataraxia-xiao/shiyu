using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shiyu.App.Infrastructure;
using Shiyu.Application.Ai;
using Shiyu.Application.Profile;
using Shiyu.Application.Stats;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.App.ViewModels;

public sealed partial class ChatBubble : ObservableObject
{
    public bool IsUser { get; init; }
    /// <summary>界面内置的开场白，不参与发送给模型的历史消息。</summary>
    public bool IsIntro { get; init; }
    public string Avatar => IsUser ? "我" : "AI";
    [ObservableProperty] private string text = "";
}

public sealed partial class QuizOptionVm : ObservableObject
{
    public string Label { get; init; } = "";
    public string Text { get; init; } = "";
    public int Index { get; init; }
    public QuizQuestionVm? Parent { get; init; }
    [ObservableProperty] private bool isSelected;
    [ObservableProperty] private bool showRight;
    [ObservableProperty] private bool showWrong;
}

public sealed partial class QuizQuestionVm : ObservableObject
{
    public string Title { get; init; } = "";
    public int AnswerIndex { get; init; }
    public string Explanation { get; init; } = "";
    public ObservableCollection<QuizOptionVm> Options { get; } = new();
    [ObservableProperty] private bool hasAnswered;
    [ObservableProperty] private string resultText = "";
}

public sealed partial class AiViewModel : ObservableObject, IPageViewModel
{
    private readonly ProfileService _profiles;
    private readonly SettingsService _settings;
    private readonly AiService _ai;
    private readonly IChatRepository _chats;
    private readonly IWordbookRepository _books;
    private readonly IWordRepository _words;
    private readonly AchievementService _achievements;
    private readonly IStudyRepository _study;
    private readonly IClock _clock;
    private readonly ISoundFeedbackService _sound;

    private string _userId = ProfileService.LocalUserId;
    private string _level = "中";

    [ObservableProperty] private string activeTab = "wordcard";
    [ObservableProperty] private string aiStatusText = "AI 未配置 · 使用内置模板降级";
    [ObservableProperty] private bool isAiConfigured;

    // 单词 AI 卡片
    [ObservableProperty] private string wordQuery = "";
    [ObservableProperty] private bool hasWordCard;
    [ObservableProperty] private bool isWordCardLoading;
    [ObservableProperty] private string wcWord = "";
    [ObservableProperty] private string wcPhonetic = "";
    [ObservableProperty] private string wcMeaning = "";
    [ObservableProperty] private string wcNotice = "";
    [ObservableProperty] private string wcMemoryTip = "";
    [ObservableProperty] private string wcConfusable = "";
    public ObservableCollection<AiExample> WcExamples { get; } = new();

    // 情景对话
    [ObservableProperty] private string selectedScene = "雅思口语 Part 1";
    [ObservableProperty] private string chatInput = "";
    [ObservableProperty] private bool isChatBusy;
    [ObservableProperty] private string chatNotice = "";
    public ObservableCollection<string> Scenes { get; } = new(AiScenes.All);
    public ObservableCollection<string> Suggestions { get; } = new();
    public ObservableCollection<ChatBubble> ChatMessages { get; } = new();

    // 造句批改
    [ObservableProperty] private string writingPrompt = "";
    [ObservableProperty] private string writingInput = "";
    [ObservableProperty] private bool isWritingBusy;
    [ObservableProperty] private bool hasFeedback;
    [ObservableProperty] private string scoreText = "";
    [ObservableProperty] private string feedbackComment = "";
    [ObservableProperty] private string feedbackNotice = "";
    public ObservableCollection<WritingIssue> WritingIssues { get; } = new();
    public ObservableCollection<string> BetterExpressions { get; } = new();

    // 分级阅读
    [ObservableProperty] private bool isReadingBusy;
    [ObservableProperty] private string readingTitle = "点击「换一篇」生成雅思风格短文";
    [ObservableProperty] private string readingNotice = "";
    [ObservableProperty] private string readingTargetWords = "";
    [ObservableProperty] private string readingText = "";
    public ObservableCollection<QuizQuestionVm> ReadingQuestions { get; } = new();

    // 专项测验
    [ObservableProperty] private bool isQuizBusy;
    [ObservableProperty] private string quizTitle = "根据你最近的生词生成 5 道雅思风格测验";
    [ObservableProperty] private string quizNotice = "";
    public ObservableCollection<QuizQuestionVm> QuizQuestions { get; } = new();

    public AiViewModel(ProfileService profiles, SettingsService settings, AiService ai, IChatRepository chats,
        IWordbookRepository books, IWordRepository words, AchievementService achievements, IStudyRepository study, IClock clock,
        ISoundFeedbackService sound)
    {
        _profiles = profiles;
        _settings = settings;
        _ai = ai;
        _chats = chats;
        _books = books;
        _words = words;
        _achievements = achievements;
        _study = study;
        _clock = clock;
        _sound = sound;
    }

    public async Task InitializeAsync(object? arg)
    {
        var user = await _profiles.GetCurrentUserAsync();
        _userId = user.Id;
        var snapshot = await _settings.GetSnapshotAsync(_userId);
        _level = snapshot.Settings.Level;
        IsAiConfigured = snapshot.AiConfigured;
        AiStatusText = snapshot.AiConfigured
            ? $"AI 已配置 · {snapshot.AiModelDisplay}"
            : "AI 未配置 · 使用内置模板降级";
        if (arg is string tab && !string.IsNullOrEmpty(tab)) ActiveTab = tab;
        await LoadSceneAsync(SelectedScene);
    }

    [RelayCommand]
    private void SelectTab(string tab) => ActiveTab = tab;

    // ===== 单词 AI 卡片 =====

    [RelayCommand]
    private async Task GenerateWordCard()
    {
        var query = (WordQuery ?? "").Trim();
        if (query.Length == 0) { WcNotice = "先输入一个英文单词或中文释义。"; return; }
        IsWordCardLoading = true;
        try
        {
            var candidates = await _books.SearchWordsAsync(query, 1);
            if (candidates.Count == 0)
            {
                HasWordCard = false;
                WcNotice = $"词库里暂时没有找到「{query}」。可以在「词书 → 导入」里添加它。";
                return;
            }
            var word = candidates[0];
            var card = await _ai.ExplainWordAsync(_userId, word.Id);
            WcWord = word.Spelling;
            WcPhonetic = word.PhoneticUs;
            WcMeaning = $"{word.PartOfSpeech} {word.MeaningCn}".Trim();
            WcExamples.Clear();
            foreach (var ex in card.Examples) WcExamples.Add(ex);
            WcMemoryTip = card.MemoryTip;
            WcConfusable = card.Confusable;
            WcNotice = card.Degraded
                ? "AI 暂不可用，已降级为本地例句与记忆提示。"
                : card.FromCache ? "来自本地 AI 缓存（30 天内有效）。" : "AI 生成内容";
            HasWordCard = true;
            await _achievements.EvaluateAsync(_userId);
        }
        catch (Exception ex)
        {
            WcNotice = "生成单词卡失败：" + ex.Message;
        }
        finally
        {
            IsWordCardLoading = false;
        }
    }

    // ===== 情景对话 =====

    [RelayCommand]
    private async Task SelectScene(string scene)
    {
        if (IsChatBusy)
        {
            ChatNotice = "正在回复中，请等这条消息结束后再切换场景。";
            return;
        }
        SelectedScene = scene;
        await LoadSceneAsync(scene);
    }

    private async Task LoadSceneAsync(string scene)
    {
        ChatMessages.Clear();
        Suggestions.Clear();
        if (AiScenes.Suggestions.TryGetValue(scene, out var s))
            foreach (var item in s) Suggestions.Add(item);
        ChatNotice = "";

        var recent = await _chats.GetRecentAsync(_userId, scene, 20);
        foreach (var m in recent)
            ChatMessages.Add(new ChatBubble { IsUser = m.Role == "user", Text = m.Content });

        if (ChatMessages.Count == 0)
        {
            ChatMessages.Add(new ChatBubble
            {
                IsUser = false,
                IsIntro = true,
                Text = scene switch
                {
                    "雅思口语 Part 1" => "Let's talk about your daily routine. What do you usually do after work?\n中文提示：回答习惯用一般现在时，加上频率副词 usually / often，并补充一句原因。",
                    "雅思口语 Part 2&3" => "Let's do a Part 2 topic: Describe a person who influenced you. You have one minute to prepare.\n中文提示：可按「人物是谁 → 一件具体的事 → 对你的影响」三段展开。",
                    "雅思写作 Task 2" => "Here is a Task 2 question: Some people believe online learning is as effective as classroom learning. What is your opinion?\n中文提示：先写 clear position，再用两个理由 + 例子支撑。",
                    "商务会议" => "Thanks for joining. Could we start with your update on the project?\n中文提示：可用 \"We're on track to ...\" 或 \"The main blocker is ...\" 开头。",
                    "职场邮件与汇报" => "Hi, could you give me a quick written update on the project?\n中文提示：用 \"Purpose → Progress → Risk → Next step\" 四句结构最清晰。",
                    "商务谈判" => "Thanks for your proposal. The price is higher than we expected. How can we move forward?\n中文提示：可用 \"If you can ..., we would be willing to ...\" 提条件交换。",
                    _ => "Hi! What would you like to talk about today?",
                },
            });
        }
    }

    [RelayCommand]
    private async Task UseSuggestion(string text)
    {
        ChatInput = text;
        await SendChat();
    }

    [RelayCommand]
    private async Task SendChat()
    {
        var message = (ChatInput ?? "").Trim();
        if (message.Length == 0 || IsChatBusy) return;
        ChatInput = "";
        IsChatBusy = true;
        ChatNotice = "";
        var scene = SelectedScene;
        var now = _clock.UtcNow;
        var history = ChatMessages.Where(m => !m.IsIntro)
            .Select(m => new LlmMessage(m.IsUser ? "user" : "assistant", m.Text)).ToList();

        ChatMessages.Add(new ChatBubble { IsUser = true, Text = message });
        var aiBubble = new ChatBubble { IsUser = false, Text = "思考中…" };
        ChatMessages.Add(aiBubble);

        StreamHandle? handle = null;
        try
        {
            await _chats.AddAsync(new ChatMessage { Id = Guid.NewGuid().ToString("N"), UserId = _userId, Scene = scene, Role = "user", Content = message, CreatedAt = now });
            handle = await _ai.StartChatStreamAsync(_userId, scene, _level, history, message, CancellationToken.None);
            if (handle.IsFallback) ChatNotice = handle.Notice ?? "使用本地降级回复";

            var sb = new System.Text.StringBuilder();
            aiBubble.Text = "";
            try
            {
                await foreach (var chunk in handle.Chunks)
                {
                    sb.Append(chunk);
                    aiBubble.Text = sb.ToString();
                }
            }
            catch (Exception ex)
            {
                // 流尚未产出内容时直接降级；已产出部分内容时保留并标注中断
                if (sb.Length == 0)
                {
                    ChatNotice = $"AI 暂不可用（{ex.Message}），已使用本地降级回复。";
                    sb.Append(AiService.FallbackChatReply(scene, message));
                }
                else
                {
                    sb.Append($"\n[流式回复中断：{ex.Message}]");
                }
                aiBubble.Text = sb.ToString();
            }

            var finalText = sb.ToString();
            if (!string.IsNullOrWhiteSpace(finalText))
            {
                await _chats.AddAsync(new ChatMessage { Id = Guid.NewGuid().ToString("N"), UserId = _userId, Scene = scene, Role = "assistant", Content = finalText, CreatedAt = _clock.UtcNow });
                await _achievements.MarkAiChatAsync(_userId);
                await _achievements.EvaluateAsync(_userId);
            }
        }
        catch (Exception ex)
        {
            ChatNotice = $"AI 暂不可用（{ex.Message}），已使用本地降级回复。";
            var fallback = AiService.FallbackChatReply(scene, message);
            aiBubble.Text = fallback;
            try
            {
                await _chats.AddAsync(new ChatMessage { Id = Guid.NewGuid().ToString("N"), UserId = _userId, Scene = scene, Role = "assistant", Content = fallback, CreatedAt = _clock.UtcNow });
            }
            catch { /* 降级回复落库失败不影响界面展示 */ }
        }
        finally
        {
            handle?.Dispose();
            IsChatBusy = false;
        }
    }

    // ===== 造句批改 =====

    [RelayCommand]
    private async Task CheckWriting()
    {
        var input = (WritingInput ?? "").Trim();
        if (input.Length < 3) { FeedbackNotice = "先写一个完整的英文句子（至少 3 个字符）。"; return; }
        IsWritingBusy = true;
        try
        {
            var feedback = await _ai.CheckWritingAsync(_userId, input, string.IsNullOrWhiteSpace(WritingPrompt) ? null : WritingPrompt.Trim());
            ScoreText = $"{feedback.Score:0.#} / 5";
            FeedbackComment = feedback.Comment;
            FeedbackNotice = feedback.Degraded ? "AI 暂不可用，已降级为本地规则检查。" : "AI 批改结果";
            WritingIssues.Clear();
            foreach (var i in feedback.Issues) WritingIssues.Add(i);
            BetterExpressions.Clear();
            foreach (var b in feedback.BetterExpressions) BetterExpressions.Add(b);
            HasFeedback = true;
            if (feedback.Score >= 4) _sound.PlayCorrect();
            else if (feedback.Score < 2.5) _sound.PlayWrong();
            await _achievements.EvaluateAsync(_userId);
        }
        catch (Exception ex)
        {
            FeedbackNotice = "批改失败：" + ex.Message;
        }
        finally
        {
            IsWritingBusy = false;
        }
    }

    // ===== 分级阅读 =====

    [RelayCommand]
    private async Task CreateReading()
    {
        if (IsReadingBusy) return;
        IsReadingBusy = true;
        try
        {
            var targetWords = await CollectRecentWordsAsync(3);
            var material = await _ai.CreateReadingAsync(_userId, targetWords);
            ReadingTitle = material.Title;
            ReadingNotice = material.Degraded ? "AI 暂不可用，已降级为本地雅思风格短文。" : "AI 生成的雅思风格短文";
            ReadingTargetWords = material.TargetWords.Count > 0 ? string.Join(" · ", material.TargetWords) : "—";
            ReadingText = material.Text;
            ReadingQuestions.Clear();
            foreach (var q in material.Questions) ReadingQuestions.Add(BuildQuestionVm(q.Question, q.Options, q.AnswerIndex, q.Explanation));
        }
        catch (Exception ex)
        {
            ReadingNotice = "生成阅读短文失败：" + ex.Message;
        }
        finally
        {
            IsReadingBusy = false;
        }
    }

    // ===== 专项测验 =====

    [RelayCommand]
    private async Task GenerateQuiz()
    {
        if (IsQuizBusy) return;
        IsQuizBusy = true;
        try
        {
            var words = await CollectRecentWordsAsync(10);
            var set = await _ai.GenerateQuizAsync(_userId, words);
            QuizTitle = set.Title;
            QuizNotice = set.Degraded ? "AI 暂不可用，已降级为本地雅思题库。" : "AI 生成的雅思风格测验";
            QuizQuestions.Clear();
            foreach (var q in set.Questions) QuizQuestions.Add(BuildQuestionVm(q.Question, q.Options, q.AnswerIndex, q.Explanation));
        }
        catch (Exception ex)
        {
            QuizNotice = "生成测验失败：" + ex.Message;
        }
        finally
        {
            IsQuizBusy = false;
        }
    }

    /// <summary>优先取最近「忘记」的词，不足时用最近学过的词补齐。</summary>
    private async Task<List<string>> CollectRecentWordsAsync(int count)
    {
        var words = new List<string>();
        var again = await _study.GetRecentAgainWordsAsync(_userId, count);
        foreach (var w in again) words.Add(w.Spelling);
        if (words.Count < count)
        {
            var states = await _study.GetAllStatesAsync(_userId);
            foreach (var s in states.OrderByDescending(x => x.UpdatedAt).Take(count * 2))
            {
                if (words.Count >= count) break;
                var w = await _words.GetByIdAsync(s.WordId);
                if (w is not null && !words.Contains(w.Spelling, StringComparer.OrdinalIgnoreCase)) words.Add(w.Spelling);
            }
        }
        return words;
    }

    private static QuizQuestionVm BuildQuestionVm(string title, IReadOnlyList<string> options, int answerIndex, string explanation)
    {
        var vm = new QuizQuestionVm { Title = title, AnswerIndex = answerIndex, Explanation = explanation };
        for (var i = 0; i < options.Count; i++)
        {
            vm.Options.Add(new QuizOptionVm { Label = ((char)('A' + i)).ToString(), Text = options[i], Index = i, Parent = vm });
        }
        return vm;
    }

    [RelayCommand]
    private void AnswerOption(QuizOptionVm option)
    {
        var parent = option.Parent;
        if (parent is null || parent.HasAnswered) return;
        option.IsSelected = true;
        parent.HasAnswered = true;
        foreach (var o in parent.Options)
        {
            o.ShowRight = o.Index == parent.AnswerIndex;
            o.ShowWrong = o.IsSelected && o.Index != parent.AnswerIndex;
        }
        var right = parent.Options.FirstOrDefault(o => o.Index == parent.AnswerIndex);
        var isCorrect = option.Index == parent.AnswerIndex;
        parent.ResultText = isCorrect
            ? $"✅ 回答正确！{(string.IsNullOrWhiteSpace(parent.Explanation) ? "" : parent.Explanation)}"
            : $"正确答案：{right?.Label}。{(string.IsNullOrWhiteSpace(parent.Explanation) ? "" : parent.Explanation)}";
        if (isCorrect) _sound.PlayCorrect();
        else _sound.PlayWrong();
    }
}
