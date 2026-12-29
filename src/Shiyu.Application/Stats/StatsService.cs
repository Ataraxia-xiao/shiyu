using Shiyu.Application;
using Shiyu.Application.Common;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Application.Stats;

/// <summary>统计查询：首页仪表盘、掌握度分布、热力图、14 天趋势、7 天预测、周报。</summary>
public sealed class StatsService
{
    private readonly IStudyRepository _study;
    private readonly IWordbookRepository _books;
    private readonly ISettingsRepository _settings;
    private readonly IUserRepository _users;
    private readonly IClock _clock;

    public StatsService(IStudyRepository study, IWordbookRepository books, ISettingsRepository settings, IUserRepository users, IClock clock)
    {
        _study = study;
        _books = books;
        _settings = settings;
        _users = users;
        _clock = clock;
    }

    public async Task<DashboardDto> GetDashboardAsync(string userId, CancellationToken ct = default)
    {
        var settings = await _settings.GetAsync(userId, ct) ?? new UserSettings { UserId = userId };
        var user = await _users.GetByIdAsync(userId, ct);
        var now = _clock.UtcNow;
        var todayStart = LocalDay.StartUtc(now);

        var todayReviewed = await _study.CountReviewsSinceAsync(userId, todayStart, ct);
        var due = await _study.CountDueAsync(userId, now, ct);
        var newAvail = await _study.CountNewAvailableAsync(userId, ct);
        var daily = await _study.GetDailyReviewCountsAsync(userId, now.AddDays(-400), ct);
        var today = LocalDay.LocalDate(now);
        var streak = StreakCalculator.Current(daily, today);
        var longest = StreakCalculator.Longest(daily);

        var books = await _books.ListVisibleAsync(userId, ct);
        var enrolledIds = (await _books.GetEnrolledBookIdsAsync(userId, ct)).ToHashSet();
        var learned = await _books.CountLearnedPerBookAsync(userId, ct);
        var totals = await _books.CountWordsPerBookAsync(ct);
        var enrolled = new List<WordbookSummary>();
        foreach (var b in books.Where(x => enrolledIds.Contains(x.Id)))
        {
            totals.TryGetValue(b.Id, out var total);
            learned.TryGetValue(b.Id, out var l);
            enrolled.Add(new WordbookSummary(b.Id, b.Slug, b.Title, b.Description, b.Level, b.Tags, b.IsBuiltin, true, total, l));
        }

        var forecast = await BuildForecastAsync(userId, now, ct);
        return new DashboardDto(todayReviewed, settings.DailyTargetWords, due, newAvail, streak, longest,
            todayReviewed >= StreakCalculator.CheckinMinReviews, user?.DisplayName ?? "本地档案", enrolled, forecast);
    }

    public async Task<StatsOverviewDto> GetOverviewAsync(string userId, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var today = LocalDay.LocalDate(now);

        var totalReviews = await _study.CountReviewsTotalAsync(userId, ct);
        var correct = await _study.CountCorrectTotalAsync(userId, ct);
        var accuracy = totalReviews == 0 ? 0 : Math.Round(correct * 100.0 / totalReviews, 1);
        var elapsedMs = await _study.SumElapsedMsAsync(userId, ct);
        var totalMinutes = (int)Math.Round(elapsedMs / 60000.0);

        var states = await _study.CountStatesAsync(userId, ct);
        states.TryGetValue(WordState.Mastered, out var mastered);
        states.TryGetValue(WordState.Review, out var review);
        states.TryGetValue(WordState.Learning, out var learning);
        states.TryGetValue(WordState.Relearning, out var relearning);
        var newCount = await _study.CountNewAvailableAsync(userId, ct);
        var dist = new MasteryDistribution(newCount, learning + relearning, review, mastered);

        var rawDaily = await _study.GetDailyReviewCountsAsync(userId, now.AddDays(-400), ct);
        var longestStreak = StreakCalculator.Longest(rawDaily);
        var dailyMap = rawDaily.GroupBy(x => LocalDay.LocalDate(x.Day)).ToDictionary(g => g.Key, g => g.Sum(x => x.Count));

        var daily14 = new List<DayCount>();
        for (var i = 13; i >= 0; i--)
        {
            var d = today.AddDays(-i);
            dailyMap.TryGetValue(d, out var c);
            daily14.Add(new DayCount(d.ToString("MM/dd"), c, d));
        }

        // 热力图：18 周 × 7 天；按「周一..周日各一行」组织数据，匹配 UniformGrid Rows=7 的行优先排布
        //（每个横行 = 一个星期几，每列 = 一周；这样列从左到右才是时间推进）
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var start = monday.AddDays(-7 * 17);
        var heatmap = new List<HeatCell>(18 * 7);
        for (var d = 0; d < 7; d++)
        {
            for (var w = 0; w < 18; w++)
            {
                var date = start.AddDays(w * 7 + d);
                var isFuture = date > today;
                dailyMap.TryGetValue(date, out var c);
                var level = isFuture || c == 0 ? 0 : c <= 5 ? 1 : c <= 15 ? 2 : c <= 30 ? 3 : 4;
                heatmap.Add(new HeatCell(date, isFuture ? 0 : c, level, isFuture));
            }
        }

        var forecast = await BuildForecastAsync(userId, now, ct);
        var weekly = await BuildWeeklyReportAsync(userId, now, ct);

        return new StatsOverviewDto(totalMinutes, totalReviews, accuracy, mastered, dist, daily14, heatmap, forecast, weekly)
        {
            LongestStreakDays = longestStreak,
        };
    }

    private async Task<IReadOnlyList<DayCount>> BuildForecastAsync(string userId, DateTimeOffset now, CancellationToken ct)
    {
        var today = LocalDay.LocalDate(now);
        var from = LocalDay.StartUtcOf(today);
        var to = LocalDay.StartUtcOf(today.AddDays(8));
        var raw = await _study.GetForecastAsync(userId, from, to, ct);
        var map = raw.GroupBy(x => LocalDay.LocalDate(x.Day)).ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
        map.TryGetValue(today, out var scheduledToday);
        var dueNow = await _study.CountDueAsync(userId, now, ct);

        var list = new List<DayCount>();
        for (var i = 0; i < 7; i++)
        {
            var d = today.AddDays(i);
            var count = i == 0 ? Math.Max(dueNow, scheduledToday) : (map.TryGetValue(d, out var c) ? c : 0);
            var label = i == 0 ? "今天" : i == 1 ? "明天" : LocalDay.WeekdayShort(d);
            list.Add(new DayCount(label, count, d));
        }
        return list;
    }

    private async Task<WeeklyReportDto> BuildWeeklyReportAsync(string userId, DateTimeOffset now, CancellationToken ct)
    {
        var today = LocalDay.LocalDate(now);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var lastMonday = monday.AddDays(-7);

        // 只查询本周与上周两个区间，避免把全部历史日志读进内存
        var thisWeekFrom = LocalDay.StartUtcOf(monday);
        var thisWeekTo = LocalDay.StartUtcOf(today.AddDays(1));
        var lastWeekFrom = LocalDay.StartUtcOf(lastMonday);
        var lastWeekTo = LocalDay.StartUtcOf(monday);
        var thisWeekLogs = await _study.GetLogsBetweenAsync(userId, thisWeekFrom, thisWeekTo, ct);
        var lastWeekLogs = await _study.GetLogsBetweenAsync(userId, lastWeekFrom, lastWeekTo, ct);

        // 正确率口径与总览/会话总结一致：Again 记为未掌握，Hard/Good/Easy 均记为正确
        static double AccuracyOf(IReadOnlyList<ReviewLog> logs)
            => logs.Count == 0 ? 0 : Math.Round(logs.Count(l => l.Rating >= ReviewRating.Hard) * 100.0 / logs.Count, 1);

        var daysStudied = thisWeekLogs.Select(l => LocalDay.LocalDate(l.CreatedAt)).Distinct().Count();
        var masteredNew = thisWeekLogs.Count(l =>
            l.Rating >= ReviewRating.Good && l.PrevState != WordState.Mastered && l.NextState == WordState.Mastered);

        return new WeeklyReportDto(
            daysStudied, thisWeekLogs.Count, AccuracyOf(thisWeekLogs), masteredNew,
            lastWeekLogs.Count, AccuracyOf(lastWeekLogs));
    }
}
