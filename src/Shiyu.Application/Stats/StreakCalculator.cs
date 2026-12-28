using Shiyu.Application.Common;

namespace Shiyu.Application.Stats;

/// <summary>
/// 连续打卡计算：按自然日，且当天需完成保底打卡（≥ 3 次评分）才算有效打卡日；
/// 今天还没达标不清零（从昨天往前数），但断签后当前连续归零。
/// </summary>
public static class StreakCalculator
{
    public const int CheckinMinReviews = 3;

    public static int Current(IReadOnlyList<(DateTimeOffset Day, int Count)> daily, DateOnly today)
    {
        var days = daily
            .Where(x => x.Count >= CheckinMinReviews)
            .Select(x => LocalDay.LocalDate(x.Day))
            .ToHashSet();
        if (days.Count == 0) return 0;

        var cursor = days.Contains(today) ? today : today.AddDays(-1);
        if (!days.Contains(cursor)) return 0;

        var streak = 0;
        while (days.Contains(cursor))
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }
        return streak;
    }

    public static int Longest(IReadOnlyList<(DateTimeOffset Day, int Count)> daily)
    {
        var dates = daily
            .Where(x => x.Count >= CheckinMinReviews)
            .Select(x => LocalDay.LocalDate(x.Day))
            .Distinct()
            .OrderBy(d => d)
            .ToList();
        var best = 0;
        var cur = 0;
        DateOnly? prev = null;
        foreach (var d in dates)
        {
            if (prev is { } p && p.AddDays(1) == d) cur++;
            else cur = 1;
            if (cur > best) best = cur;
            prev = d;
        }
        return best;
    }
}
