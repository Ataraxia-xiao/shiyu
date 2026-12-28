using Shiyu.Application;
using Shiyu.Application.Common;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Application.Stats;

public sealed record AchievementDef(string Id, string Icon, string Title, string Description);

/// <summary>成就徽章：评估条件并自动解锁，只在首次解锁时返回。</summary>
public sealed class AchievementService
{
    private readonly IAchievementRepository _achievements;
    private readonly IStudyRepository _study;
    private readonly IAppMetaRepository _meta;
    private readonly IClock _clock;

    public static readonly IReadOnlyList<AchievementDef> Definitions = new List<AchievementDef>
    {
        new("first_checkin", "🔥", "初次打卡", "完成首日保底打卡（3 次评分）"),
        new("streak_3", "🌱", "连续 3 天", "连续 3 天完成保底打卡"),
        new("streak_7", "🌿", "连续 7 天", "连续 7 天完成保底打卡"),
        new("streak_30", "🏆", "连续 30 天", "连续 30 天完成保底打卡"),
        new("reviews_100", "📚", "评分 100 次", "累计完成 100 次单词评分"),
        new("mastered_50", "🧠", "掌握 50 词", "累计掌握 50 个单词"),
        new("ai_chat", "💬", "首次 AI 对话", "完成第一次 AI 情景对话"),
        new("writing_10", "✍️", "批改 10 句", "累计完成 10 次 AI 造句批改"),
        new("quick_5", "🧭", "完成极速复习", "完成一次极速复习会话（只刷到期词）"),
    };

    public const string AiChatFlagPrefix = "flag:ai_chat:";
    public const string WritingCounterPrefix = "counter:writing:";

    public AchievementService(IAchievementRepository achievements, IStudyRepository study, IAppMetaRepository meta, IClock clock)
    {
        _achievements = achievements;
        _study = study;
        _meta = meta;
        _clock = clock;
    }

    public async Task<IReadOnlyList<AchievementDto>> EvaluateAsync(string userId, CancellationToken ct = default)
    {
        var today = LocalDay.LocalDate(_clock.UtcNow);
        var daily = await _study.GetDailyReviewCountsAsync(userId, _clock.UtcNow.AddDays(-400), ct);
        var streak = StreakCalculator.Current(daily, today);
        var everCheckedIn = daily.Any(d => d.Count >= StreakCalculator.CheckinMinReviews);
        var totalReviews = await _study.CountReviewsTotalAsync(userId, ct);
        var states = await _study.CountStatesAsync(userId, ct);
        states.TryGetValue(WordState.Mastered, out var mastered);
        var hasQuick = await _study.HasCompletedQuickSessionAsync(userId, ct);
        var hasChat = await _meta.GetAsync(AiChatFlagPrefix + userId, ct) == "1";
        var writingCount = int.TryParse(await _meta.GetAsync(WritingCounterPrefix + userId, ct), out var w) ? w : 0;

        var unlocked = (await _achievements.GetUnlockedIdsAsync(userId, ct)).ToHashSet();
        var now = _clock.UtcNow;

        var conditions = new Dictionary<string, (bool Met, string Progress)>
        {
            ["first_checkin"] = (everCheckedIn, everCheckedIn ? "已解锁" : "完成 1 次保底打卡"),
            ["streak_3"] = (streak >= 3, $"{streak} / 3 天"),
            ["streak_7"] = (streak >= 7, $"{streak} / 7 天"),
            ["streak_30"] = (streak >= 30, $"{streak} / 30 天"),
            ["reviews_100"] = (totalReviews >= 100, $"{totalReviews} / 100 次"),
            ["mastered_50"] = (mastered >= 50, $"{mastered} / 50 词"),
            ["ai_chat"] = (hasChat, hasChat ? "已解锁" : "去 AI 助手聊一次"),
            ["writing_10"] = (writingCount >= 10, $"{Math.Min(writingCount, 10)} / 10 句"),
            ["quick_5"] = (hasQuick, hasQuick ? "已解锁" : "完成一次极速复习"),
        };

        foreach (var def in Definitions)
        {
            if (!conditions.TryGetValue(def.Id, out var c)) continue;
            if (c.Met && unlocked.Add(def.Id))
            {
                await _achievements.UnlockAsync(userId, def.Id, now, ct);
            }
        }

        return Definitions.Select(def =>
        {
            var isUnlocked = unlocked.Contains(def.Id);
            var progress = isUnlocked ? "已解锁" : conditions.TryGetValue(def.Id, out var c) ? c.Progress : "";
            return new AchievementDto(def.Id, def.Icon, def.Title, def.Description, isUnlocked, progress);
        }).ToList();
    }

    public async Task MarkAiChatAsync(string userId, CancellationToken ct = default)
        => await _meta.SetAsync(AiChatFlagPrefix + userId, "1", ct);

    public async Task IncrementWritingAsync(string userId, CancellationToken ct = default)
    {
        var key = WritingCounterPrefix + userId;
        var cur = int.TryParse(await _meta.GetAsync(key, ct), out var v) ? v : 0;
        await _meta.SetAsync(key, (cur + 1).ToString(), ct);
    }
}
