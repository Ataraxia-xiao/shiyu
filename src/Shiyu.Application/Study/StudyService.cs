using System.Text.RegularExpressions;
using Shiyu.Application;
using Shiyu.Application.Common;
using Shiyu.Application.Stats;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;
using Shiyu.Domain.Srs;

namespace Shiyu.Application.Study;

/// <summary>学习用例：计划预览、创建会话、提交评分（幂等）、结束会话。</summary>
public sealed class StudyService
{
    private readonly IStudyRepository _study;
    private readonly ISettingsRepository _settings;
    private readonly IClock _clock;
    private readonly IEventBus _bus;
    private readonly IAppLogger _log;
    private readonly SemaphoreSlim _reviewGate = new(1, 1);

    public StudyService(IStudyRepository study, ISettingsRepository settings, IClock clock, IEventBus bus, IAppLogger log)
    {
        _study = study;
        _settings = settings;
        _clock = clock;
        _bus = bus;
        _log = log;
    }

    public async Task<PlanPreviewDto> GetPlanPreviewAsync(string userId, int minutes, StudyMode mode, CancellationToken ct = default)
    {
        var settings = await _settings.GetAsync(userId, ct) ?? new UserSettings { UserId = userId };
        var (reviewCap, newCap) = TimeBudget.Compute(minutes, mode, settings.NewWordsPerSession);
        var now = _clock.UtcNow;
        var due = await _study.CountDueAsync(userId, now, ct);
        var newAvail = await _study.CountNewAvailableAsync(userId, ct);

        int reviewCount, newCount;
        if (mode == StudyMode.Quick)
        {
            reviewCount = Math.Min(due, TimeBudget.QuickMaxReviews);
            newCount = reviewCount == 0 ? Math.Min(newAvail, TimeBudget.QuickFallbackNew) : 0;
        }
        else
        {
            reviewCount = Math.Min(due, reviewCap);
            newCount = Math.Min(newAvail, newCap);
        }

        var est = TimeBudget.EstimateMinutes(reviewCount, newCount);
        return new PlanPreviewDto(minutes, mode, reviewCount, newCount, est, due, newAvail);
    }

    /// <summary>词卡学习按总词数排课：到期复习优先，剩余名额补新词。</summary>
    public async Task<PlanPreviewDto> GetWordPlanPreviewAsync(string userId, int targetWords, StudyMode mode = StudyMode.Standard, CancellationToken ct = default)
    {
        var target = Math.Clamp(targetWords, 1, WordPlan.MaxWords);
        var now = _clock.UtcNow;
        var due = await _study.CountDueAsync(userId, now, ct);
        var newAvail = await _study.CountNewAvailableAsync(userId, ct);

        var reviewCount = Math.Min(due, target);
        var newCount = Math.Min(newAvail, Math.Max(0, target - reviewCount));
        var est = TimeBudget.EstimateMinutes(reviewCount, newCount, mode);
        // 词数排课没有分钟预算，BudgetMinutes 固定为 0，预计耗时见 EstimatedMinutes
        return new PlanPreviewDto(0, mode, reviewCount, newCount, est, due, newAvail);
    }

    /// <summary>按总词数创建词卡学习会话；词数目标包含到期复习与新词，仅支持标准词卡模式。</summary>
    public async Task<StudySessionDto> CreateWordSessionAsync(string userId, int targetWords, StudyMode mode = StudyMode.Standard, CancellationToken ct = default)
    {
        if (mode != StudyMode.Standard)
            throw new ArgumentException("按词数排课仅支持标准词卡模式（其他模式请按分钟预算创建会话）", nameof(mode));

        var preview = await GetWordPlanPreviewAsync(userId, targetWords, mode, ct);
        var now = _clock.UtcNow;
        var cards = new List<StudyCardDto>();

        if (preview.ReviewCount > 0)
        {
            var dueEntries = await _study.GetDueAsync(userId, now, preview.ReviewCount, ct);
            foreach (var e in dueEntries.Take(preview.ReviewCount))
                cards.Add(new StudyCardDto(e.Word, string.IsNullOrEmpty(e.BookTitle) ? "复习" : e.BookTitle, false));
        }
        if (preview.NewCount > 0)
        {
            var newEntries = await _study.GetNewAsync(userId, preview.NewCount, ct);
            foreach (var e in newEntries.Take(preview.NewCount))
                cards.Add(new StudyCardDto(e.Word, string.IsNullOrEmpty(e.BookTitle) ? "新词" : e.BookTitle, true));
        }

        var session = new StudySession
        {
            Id = Guid.NewGuid().ToString("N"),
            UserId = userId,
            BudgetMinutes = Math.Clamp(preview.EstimatedMinutes, 1, 240),
            Mode = mode,
            Status = SessionStatus.Active,
            PlannedCount = cards.Count,
            StartedAt = now,
        };
        await _study.CreateSessionAsync(session, ct);
        return new StudySessionDto(session.Id, session.BudgetMinutes, session.Mode, cards);
    }

    public async Task<StudySessionDto> CreateSessionAsync(string userId, int minutes, StudyMode mode, CancellationToken ct = default)
    {
        var preview = await GetPlanPreviewAsync(userId, minutes, mode, ct);
        var now = _clock.UtcNow;
        var cards = new List<StudyCardDto>();

        if (TimeBudget.IsPracticeMode(mode))
        {
            cards.AddRange(await BuildPracticeCardsAsync(userId, preview, mode, now, ct));
        }
        else
        {
            if (preview.ReviewCount > 0)
            {
                var dueEntries = await _study.GetDueAsync(userId, now, preview.ReviewCount, ct);
                foreach (var e in dueEntries.Take(preview.ReviewCount))
                    cards.Add(new StudyCardDto(e.Word, string.IsNullOrEmpty(e.BookTitle) ? "复习" : e.BookTitle, false));
            }
            if (preview.NewCount > 0)
            {
                var newEntries = await _study.GetNewAsync(userId, preview.NewCount, ct);
                foreach (var e in newEntries.Take(preview.NewCount))
                    cards.Add(new StudyCardDto(e.Word, string.IsNullOrEmpty(e.BookTitle) ? "新词" : e.BookTitle, true));
            }
        }

        var session = new StudySession
        {
            Id = Guid.NewGuid().ToString("N"),
            UserId = userId,
            BudgetMinutes = Math.Clamp(minutes, 1, 240),
            Mode = mode,
            Status = SessionStatus.Active,
            PlannedCount = cards.Count,
            StartedAt = now,
        };
        await _study.CreateSessionAsync(session, ct);
        return new StudySessionDto(session.Id, session.BudgetMinutes, session.Mode, cards);
    }

    /// <summary>
    /// 提交一次评分。reviewId 为幂等键：重复提交（含并发）直接返回首次结果，不重复调度、不重复计数。
    /// </summary>
    public async Task<ReviewOutcome> SubmitReviewAsync(
        string userId, string sessionId, string wordId, string reviewId,
        ReviewRating rating, int elapsedMs, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reviewId)) return ReviewOutcome.Fail("缺少幂等键 reviewId");
        if (string.IsNullOrWhiteSpace(wordId)) return ReviewOutcome.Fail("缺少单词 ID");
        if (rating is < ReviewRating.Again or > ReviewRating.Easy) return ReviewOutcome.Fail("评分不合法");

        await _reviewGate.WaitAsync(ct);
        try
        {
            // 先查是否已提交过（快速路径）
            var existingLog = await _study.GetLogAsync(reviewId, ct);
            if (existingLog is not null)
            {
                if (!string.Equals(existingLog.UserId, userId, StringComparison.Ordinal))
                    return ReviewOutcome.Fail("reviewId 已被其他档案使用");
                var stored = await _study.GetStateAsync(userId, existingLog.WordId, ct);
                var s = string.IsNullOrEmpty(sessionId) ? null : await _study.GetSessionAsync(sessionId, ct);
                if (s is not null && s.UserId != userId) s = null;
                return new ReviewOutcome(true, true, null, existingLog.WordId, stored?.State ?? existingLog.NextState,
                    stored?.DueAt, s?.ReviewedCount ?? 0, s?.AgainCount ?? 0, s?.NewCount ?? 0, false);
            }

            var now = _clock.UtcNow;
            var prevEntity = await _study.GetStateAsync(userId, wordId, ct);
            var wasNew = prevEntity is null || prevEntity.State == WordState.New;
            var prevState = prevEntity is null ? SrsState.Initial : SrsState.FromEntity(prevEntity);
            var result = SrsEngine.Schedule(prevState, rating, now);

            var nextEntity = prevEntity ?? new UserWordState { UserId = userId, WordId = wordId, EaseFactor = SrsEngine.DefaultEaseFactor };
            result.Next.ApplyTo(nextEntity, now);
            if (wasNew && nextEntity.FirstLearnedAt is null) nextEntity.FirstLearnedAt = now;
            var becameMastered = prevState.State != WordState.Mastered && result.Next.State == WordState.Mastered;

            var log = new ReviewLog
            {
                Id = reviewId,
                UserId = userId,
                SessionId = string.IsNullOrEmpty(sessionId) ? null : sessionId,
                WordId = wordId,
                Rating = rating,
                PrevState = prevState.State,
                NextState = result.Next.State,
                ElapsedMs = Math.Max(0, elapsedMs),
                CreatedAt = now,
            };

            var commit = await _study.CommitReviewAsync(log, nextEntity, wasNew, ct);
            var session = string.IsNullOrEmpty(sessionId) ? null : await _study.GetSessionAsync(sessionId, ct);
            if (session is not null && session.UserId != userId) session = null;

            if (!commit.Inserted)
            {
                var stored = commit.StoredState;
                return new ReviewOutcome(true, true, null, wordId, stored?.State ?? result.Next.State,
                    stored?.DueAt, session?.ReviewedCount ?? 0, session?.AgainCount ?? 0, session?.NewCount ?? 0, false);
            }

            _bus.Publish(new ReviewCompletedEvent(userId, wordId, rating, wasNew, becameMastered));
            return new ReviewOutcome(true, false, null, wordId, nextEntity.State, nextEntity.DueAt,
                session?.ReviewedCount ?? 0, session?.AgainCount ?? 0, session?.NewCount ?? 0, becameMastered);
        }
        catch (Exception ex)
        {
            _log.Error("提交评分失败", ex);
            return ReviewOutcome.Fail("保存评分失败：" + ex.Message);
        }
        finally
        {
            _reviewGate.Release();
        }
    }

    public async Task<SessionSummary> FinishSessionAsync(string userId, string sessionId, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var session = await _study.GetSessionAsync(sessionId, ct);
        if (session is null || session.UserId != userId)
            return new SessionSummary(sessionId, 0, 0, 0, 0, 0, false, 0);

        // 只有完成计划中的卡片才标记 Completed；中途退出标记 Abandoned，避免解锁“完成极速复习”等成就
        var completed = session.PlannedCount > 0 && session.ReviewedCount >= session.PlannedCount;
        if (completed)
            await _study.FinishSessionAsync(sessionId, userId, now, ct);
        else
            await _study.AbandonSessionAsync(sessionId, userId, now, ct);

        var reviewed = session.ReviewedCount;
        var again = session.AgainCount;
        var correct = Math.Max(0, reviewed - again);
        var accuracy = reviewed == 0 ? 0 : Math.Round(correct * 100.0 / reviewed, 1);
        var elapsed = (int)Math.Max(0, (now - session.StartedAt).TotalSeconds);
        var todayCount = await _study.CountReviewsSinceAsync(userId, LocalDay.StartUtc(now), ct);
        var daily = await _study.GetDailyReviewCountsAsync(userId, now.AddDays(-400), ct);
        var streak = StreakCalculator.Current(daily, LocalDay.LocalDate(now));
        return new SessionSummary(sessionId, reviewed, session.NewCount, again, accuracy, elapsed,
            todayCount >= StreakCalculator.CheckinMinReviews, streak);
    }

    // ---------- 雅思专项训练：听力听写 / 例句填空 / 同义替换 ----------

    private static readonly string[] FallbackSynonymDistractors =
    {
        "increase", "decrease", "important", "change", "method", "result", "advantage", "problem",
        "improve", "support", "difficult", "significant", "demonstrate", "approximately", "sustainable", "benefit",
    };

    private async Task<List<StudyCardDto>> BuildPracticeCardsAsync(
        string userId, PlanPreviewDto preview, StudyMode mode, DateTimeOffset now, CancellationToken ct)
    {
        var target = preview.ReviewCount + preview.NewCount;
        var cards = new List<StudyCardDto>();
        if (target <= 0) return cards;

        // 专项题型对词条内容有要求（例句/同义替换），多取几倍候选再过滤
        var fetchLimit = Math.Max(80, target * 8);
        var due = preview.ReviewCount > 0
            ? await _study.GetDueAsync(userId, now, fetchLimit, ct)
            : Array.Empty<QueueEntry>();
        var fresh = preview.NewCount > 0
            ? await _study.GetNewAsync(userId, fetchLimit, ct)
            : Array.Empty<QueueEntry>();

        var distractors = new List<string>();
        if (mode == StudyMode.Synonym)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in due.Concat(fresh))
                foreach (var syn in SplitSynonyms(entry.Word.Synonyms))
                    if (seen.Add(syn)) distractors.Add(syn);
            foreach (var fallback in FallbackSynonymDistractors)
                if (seen.Add(fallback)) distractors.Add(fallback);
        }

        var reviewAdded = 0;
        foreach (var entry in due)
        {
            if (reviewAdded >= preview.ReviewCount) break;
            var card = TryBuildPracticeCard(entry, false, mode, distractors);
            if (card is null) continue;
            cards.Add(card);
            reviewAdded++;
        }

        var newAdded = 0;
        foreach (var entry in fresh)
        {
            if (newAdded >= preview.NewCount) break;
            var card = TryBuildPracticeCard(entry, true, mode, distractors);
            if (card is null) continue;
            cards.Add(card);
            newAdded++;
        }

        return cards;
    }

    private static StudyCardDto? TryBuildPracticeCard(QueueEntry entry, bool isNew, StudyMode mode, IReadOnlyList<string> distractorPool)
    {
        var word = entry.Word;
        var bookTitle = string.IsNullOrEmpty(entry.BookTitle) ? (isNew ? "新词" : "复习") : entry.BookTitle;
        var spelling = (word.Spelling ?? "").Trim();
        if (spelling.Length == 0) return null;

        switch (mode)
        {
            case StudyMode.Dictation:
                return new StudyCardDto(word, bookTitle, isNew)
                {
                    PracticeMode = mode,
                    PracticePrompt = "听发音，写出你听到的单词或短语",
                    PracticeAnswer = spelling,
                };

            case StudyMode.Cloze:
            {
                var prompt = BuildClozePrompt(word);
                if (prompt is null) return null;
                return new StudyCardDto(word, bookTitle, isNew)
                {
                    PracticeMode = mode,
                    PracticePrompt = prompt,
                    PracticeAnswer = spelling,
                };
            }

            case StudyMode.Synonym:
            {
                var syns = SplitSynonyms(word.Synonyms);
                if (syns.Count == 0) return null;
                var correct = syns[0];
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { correct, spelling };
                foreach (var s in syns) used.Add(s);

                var options = new List<string> { correct };
                foreach (var candidate in distractorPool)
                {
                    var c = candidate.Trim();
                    if (c.Length == 0 || !used.Add(c)) continue;
                    options.Add(c);
                    if (options.Count >= 4) break;
                }
                if (options.Count < 4) return null;

                Shuffle(options);
                var answerIndex = options.FindIndex(o => string.Equals(o, correct, StringComparison.OrdinalIgnoreCase));
                return new StudyCardDto(word, bookTitle, isNew)
                {
                    PracticeMode = mode,
                    PracticePrompt = spelling,
                    PracticeAnswer = correct,
                    PracticeOptions = options,
                    PracticeAnswerIndex = answerIndex,
                };
            }

            case StudyMode.Speaking:
            {
                var sentence = (word.ExampleEn ?? "").Trim();
                var target = sentence.Length > 0 ? sentence : spelling;
                return new StudyCardDto(word, bookTitle, isNew)
                {
                    PracticeMode = mode,
                    PracticePrompt = target,
                    PracticeAnswer = target,
                };
            }

            default:
                return null;
        }
    }

    /// <summary>把真题例句中的目标词按整词边界替换成空格，避免把 adjusting 挖成 ____ing。</summary>
    public static string? BuildClozePrompt(Word word)
    {
        var example = (word.ExampleEn ?? "").Trim();
        var spelling = (word.Spelling ?? "").Trim();
        if (example.Length < 10 || spelling.Length < 2) return null;
        var pattern = $@"(?<![A-Za-z]){Regex.Escape(spelling)}(?![A-Za-z])";
        if (!Regex.IsMatch(example, pattern, RegexOptions.IgnoreCase)) return null;
        return Regex.Replace(example, pattern, "____", RegexOptions.IgnoreCase);
    }

    public static IReadOnlyList<string> SplitSynonyms(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        return raw
            .Split(new[] { '/', ';', '；', '|', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>听写/填空答案比较：忽略大小写与多余空白。</summary>
    public static bool AnswersMatch(string? expected, string? input)
    {
        var e = NormalizeAnswer(expected);
        return e.Length > 0 && string.Equals(e, NormalizeAnswer(input), StringComparison.Ordinal);
    }

    public static string NormalizeAnswer(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var collapsed = Regex.Replace(text.Trim().ToLowerInvariant(), @"\s+", " ");
        return collapsed.Trim(' ', '.', ',', ';', ':', '!', '?', '。', '，', '；', '：', '！', '？');
    }

    private static void Shuffle<T>(IList<T> list)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = Random.Shared.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
