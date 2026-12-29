using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shiyu.App.Controls;
using Shiyu.App.Infrastructure;
using Shiyu.Application;
using Shiyu.Application.Profile;
using Shiyu.Application.Stats;

namespace Shiyu.App.ViewModels;

public sealed record ForecastRow(string Label, int Count, double WidthPercent);
public sealed record DailyBar(string Label, int Count, double Height, bool IsToday);

public sealed partial class StatsViewModel : ObservableObject, IPageViewModel
{
    private readonly ProfileService _profiles;
    private readonly StatsService _stats;
    private readonly AchievementService _achievements;

    [ObservableProperty] private string totalTimeValue = "0";
    [ObservableProperty] private string totalTimeUnit = "分钟";
    [ObservableProperty] private string totalReviewsText = "0";
    [ObservableProperty] private string accuracyText = "0%";
    [ObservableProperty] private string masteredText = "0";
    [ObservableProperty] private string longestStreakText = "最长连续 0 天";
    [ObservableProperty] private string weekDeltaText = "";
    [ObservableProperty] private string masteredDeltaText = "";
    [ObservableProperty] private string masteryTotalText = "0";
    [ObservableProperty] private string masteryLegendText = "";
    [ObservableProperty] private string achievementHeadline = "已经解锁 0 / 9 枚徽章";
    [ObservableProperty] private string weeklySummary = "";
    [ObservableProperty] private IReadOnlyList<DonutSegment>? masterySegments;

    public ObservableCollection<HeatCell> HeatCells { get; } = new();
    public ObservableCollection<DailyBar> Daily14 { get; } = new();
    public ObservableCollection<ForecastRow> Forecast { get; } = new();
    public ObservableCollection<AchievementDto> Achievements { get; } = new();
    public ObservableCollection<MasteryLegendItem> MasteryLegend { get; } = new();

    public StatsViewModel(ProfileService profiles, StatsService stats, AchievementService achievements)
    {
        _profiles = profiles;
        _stats = stats;
        _achievements = achievements;
    }

    public async Task InitializeAsync(object? arg)
    {
        var user = await _profiles.GetCurrentUserAsync();
        var d = await _stats.GetOverviewAsync(user.Id);

        if (d.TotalMinutes >= 60)
        {
            TotalTimeValue = $"{d.TotalMinutes / 60.0:0.#}";
            TotalTimeUnit = "小时";
        }
        else
        {
            TotalTimeValue = d.TotalMinutes.ToString();
            TotalTimeUnit = "分钟";
        }
        TotalReviewsText = d.TotalReviews.ToString("N0");
        AccuracyText = $"{d.Accuracy:0.#}%";
        MasteredText = d.MasteredCount.ToString();
        WeekDeltaText = $"+{d.WeeklyReport.Reviews} 次本周";
        MasteredDeltaText = $"+{d.WeeklyReport.MasteredNew} 本周";
        WeeklySummary = $"本周学习 {d.WeeklyReport.DaysStudied} 天 · 评分 {d.WeeklyReport.Reviews} 次 · 正确率 {d.WeeklyReport.Accuracy:0.#}% · 新掌握 {d.WeeklyReport.MasteredNew} 词";

        // 掌握度分布
        var dist = d.Distribution;
        var total = Math.Max(1, dist.Total);
        MasteryTotalText = dist.Total.ToString();
        MasterySegments = new List<DonutSegment>
        {
            new(dist.Mastered, Brush("PrimaryBrush")),
            new(dist.Review, Brush("AmberBrush")),
            new(dist.Learning, Brush("VioletBrush")),
            new(dist.New, Brush("LineStrongBrush")),
        };
        MasteryLegend.Clear();
        MasteryLegend.Add(new MasteryLegendItem("已掌握", dist.Mastered, "PrimaryBrush"));
        MasteryLegend.Add(new MasteryLegendItem("复习中", dist.Review, "AmberBrush"));
        MasteryLegend.Add(new MasteryLegendItem("学习中", dist.Learning, "VioletBrush"));
        MasteryLegend.Add(new MasteryLegendItem("未学习", dist.New, "LineStrongBrush"));
        MasteryLegendText = $"{dist.Mastered} / {dist.Total}";

        HeatCells.Clear();
        foreach (var c in d.Heatmap) HeatCells.Add(c);

        Daily14.Clear();
        var maxDaily = Math.Max(1, d.Daily14.Count == 0 ? 1 : d.Daily14.Max(x => x.Count));
        for (var i = 0; i < d.Daily14.Count; i++)
        {
            var day = d.Daily14[i];
            var height = Math.Max(3, day.Count * 100.0 / maxDaily);
            Daily14.Add(new DailyBar(day.Label, day.Count, height, i == d.Daily14.Count - 1));
        }

        Forecast.Clear();
        var maxF = Math.Max(1, d.Forecast.Count == 0 ? 1 : d.Forecast.Max(x => x.Count));
        foreach (var f in d.Forecast)
            Forecast.Add(new ForecastRow(f.Label, f.Count, Math.Max(4, f.Count * 100.0 / maxF)));

        // 最长连续：从热力图日期与 dashboard 无法直接拿到时用周报替代，这里由 Achievement 评估顺带取
        var badges = await _achievements.EvaluateAsync(user.Id);
        Achievements.Clear();
        foreach (var b in badges) Achievements.Add(b);
        AchievementHeadline = $"已经解锁 {badges.Count(b => b.Unlocked)} / {badges.Count} 枚徽章";

        LongestStreakText = $"最长连续 {d.LongestStreakDays} 天";
    }

    private static Brush Brush(string resourceKey)
        => System.Windows.Application.Current?.TryFindResource(resourceKey) as Brush ?? Brushes.Transparent;
}

public sealed record MasteryLegendItem(string Label, int Count, string BrushKey)
{
    public Brush Brush => System.Windows.Application.Current?.TryFindResource(BrushKey) as Brush ?? Brushes.Transparent;
}
