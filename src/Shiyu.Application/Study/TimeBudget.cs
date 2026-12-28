using Shiyu.Domain;

namespace Shiyu.Application.Study;

/// <summary>
/// 时间预算：把「我现在有 N 分钟」换算成专项训练队列规模。纯函数，零 IO。
/// 闪卡复习约 15 秒/词、新词约 25 秒/词；听写/填空/同义替换专项需要输入与辨析，按 25/40 秒估算。
/// 词卡学习改用词数排课（见 <see cref="WordPlan"/>）；极速复习最多 30 个到期复习，无到期时兜底 10 个新词。
/// </summary>
public static class TimeBudget
{
    public const int ReviewSeconds = 15;
    public const int NewSeconds = 25;
    public const int PracticeReviewSeconds = 25;
    public const int PracticeNewSeconds = 40;
    public const int QuickMaxReviews = 30;
    public const int QuickFallbackNew = 10;

    public static bool IsPracticeMode(StudyMode mode)
        => mode is StudyMode.Dictation or StudyMode.Cloze or StudyMode.Synonym or StudyMode.Speaking;

    public static (int ReviewCap, int NewCap) Compute(int budgetMinutes, StudyMode mode, int newPerSessionLimit)
    {
        var minutes = Math.Clamp(budgetMinutes, 1, 240);
        if (mode == StudyMode.Quick)
            return (QuickMaxReviews, 0);

        var practice = IsPracticeMode(mode);
        var reviewSeconds = practice ? PracticeReviewSeconds : ReviewSeconds;
        var newSeconds = practice ? PracticeNewSeconds : NewSeconds;
        var reviewRatio = practice ? 0.55 : 0.6;
        var newRatio = practice ? 0.35 : 0.3;

        var reviewCap = (int)Math.Floor(minutes * 60 * reviewRatio / reviewSeconds);
        var newByTime = (int)Math.Floor(minutes * 60 * newRatio / newSeconds);
        var newCap = Math.Clamp(Math.Min(Math.Max(0, newPerSessionLimit), newByTime), 0, practice ? 60 : 80);
        return (reviewCap, newCap);
    }

    public static int EstimateMinutes(int reviewCount, int newCount, StudyMode mode = StudyMode.Standard)
    {
        var practice = IsPracticeMode(mode);
        var reviewSeconds = practice ? PracticeReviewSeconds : ReviewSeconds;
        var newSeconds = practice ? PracticeNewSeconds : NewSeconds;
        return Math.Max(1, (int)Math.Ceiling((reviewCount * reviewSeconds + newCount * newSeconds) / 60.0));
    }
}
