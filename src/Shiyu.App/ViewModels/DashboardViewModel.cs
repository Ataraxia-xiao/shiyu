using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shiyu.App.Infrastructure;
using Shiyu.Application;
using Shiyu.Application.Profile;
using Shiyu.Application.Stats;
using Shiyu.Application.Study;
using Shiyu.Domain;

namespace Shiyu.App.ViewModels;

public sealed record ForecastBar(string Label, int Count, double HeightPercent);

public sealed record PlanChip(int Value, string Title, string Sub, bool IsSelected);

public sealed record PracticeModeChip(StudyMode Mode, string Icon, string Title, string Sub, bool IsSelected)
{
    public string ModeKey => Mode.ToString();
}

public sealed partial class DashboardViewModel : ObservableObject, IPageViewModel
{
    private readonly ProfileService _profiles;
    private readonly StudyService _study;
    private readonly StatsService _stats;
    private readonly SettingsService _settings;
    private readonly AppNavigation _nav;
    private string _userId = ProfileService.LocalUserId;
    private int _previewVersion;

    [ObservableProperty] private string greeting = "你好，今天想刷多少词？";
    [ObservableProperty] private string dateChip = "";
    [ObservableProperty] private string planTitle = "今天想刷多少词？";
    [ObservableProperty] private int selectedMinutes = 15;
    [ObservableProperty] private int selectedWordCount = 60;
    [ObservableProperty] private string previewReview = "0";
    [ObservableProperty] private string previewNew = "0";
    [ObservableProperty] private string previewTotal = "0";
    [ObservableProperty] private string previewTime = "0 分钟";
    [ObservableProperty] private string previewModeLabel = "词卡学习";
    [ObservableProperty] private StudyMode selectedPracticeMode = StudyMode.Standard;
    [ObservableProperty] private int todayReviewed;
    [ObservableProperty] private int dailyTarget = 60;
    [ObservableProperty] private double goalPercent;
    [ObservableProperty] private string goalCenterText = "0";
    [ObservableProperty] private string goalCenterSub = "/ 60 词";
    [ObservableProperty] private int dueCount;
    [ObservableProperty] private int newAvailable;
    [ObservableProperty] private int streakDays;
    [ObservableProperty] private bool hasEnrolledBooks;
    [ObservableProperty] private string streakNote = "";

    public ObservableCollection<WordbookSummary> EnrolledBooks { get; } = new();
    public ObservableCollection<ForecastBar> Forecast { get; } = new();
    public ObservableCollection<PlanChip> PlanChips { get; } = new();
    public ObservableCollection<PracticeModeChip> PracticeModes { get; } = new();

    public DashboardViewModel(ProfileService profiles, StudyService study, StatsService stats, SettingsService settings, AppNavigation nav)
    {
        _profiles = profiles;
        _study = study;
        _stats = stats;
        _settings = settings;
        _nav = nav;
        BuildPlanChips();
        BuildPracticeModes();
    }

    private void BuildPracticeModes()
    {
        PracticeModes.Clear();
        PracticeModes.Add(new PracticeModeChip(StudyMode.Standard, "🃏", "词卡学习", "翻卡评分 · 雅思/商务词库", SelectedPracticeMode == StudyMode.Standard));
        PracticeModes.Add(new PracticeModeChip(StudyMode.Dictation, "🎧", "听力听写", "听音拼写", SelectedPracticeMode == StudyMode.Dictation));
        PracticeModes.Add(new PracticeModeChip(StudyMode.Cloze, "📖", "例句填空", "真题挖空", SelectedPracticeMode == StudyMode.Cloze));
        PracticeModes.Add(new PracticeModeChip(StudyMode.Synonym, "🔄", "同义替换", "考点四选一", SelectedPracticeMode == StudyMode.Synonym));
        PracticeModes.Add(new PracticeModeChip(StudyMode.Speaking, "🎤", "口语跟读", "跟读评分", SelectedPracticeMode == StudyMode.Speaking));
    }

    private bool IsWordPlan => SelectedPracticeMode == StudyMode.Standard;

    private void BuildPlanChips()
    {
        PlanChips.Clear();
        if (IsWordPlan)
        {
            PlanTitle = "今天想刷多少词？";
            var defs = new[]
            {
                (30, "30", "词 · 摸鱼"),
                (60, "60", "词 · 标准"),
                (100, "100", "词 · 深度"),
                (150, "150", "词 · 加练"),
            };
            foreach (var (count, title, sub) in defs)
                PlanChips.Add(new PlanChip(count, title, sub, count == SelectedWordCount));
        }
        else
        {
            PlanTitle = "我现在有…";
            var defs = new[]
            {
                (5, "5", "分钟 · 摸鱼"),
                (15, "15", "分钟 · 标准"),
                (30, "30", "分钟 · 深度"),
                (45, "45", "分钟 · 加练"),
            };
            foreach (var (minutes, title, sub) in defs)
                PlanChips.Add(new PlanChip(minutes, title, sub, minutes == SelectedMinutes));
        }
    }

    public async Task InitializeAsync(object? arg)
    {
        var user = await _profiles.GetCurrentUserAsync();
        _userId = user.Id;
        var now = DateTimeOffset.Now;
        var hello = now.Hour < 12 ? "上午好" : now.Hour < 18 ? "下午好" : "晚上好";
        Greeting = $"{hello}，今天想刷多少词？";
        DateChip = $"{now.Month} 月 {now.Day} 日 · {WeekdayCn(now.DayOfWeek)}";

        var settings = await _settings.GetAsync(user.Id);
        SelectedMinutes = settings.DailyMinutes is 5 or 15 or 30 or 45 ? settings.DailyMinutes : 15;
        SelectedWordCount = WordPlan.NearestPreset(settings.DailyWords);
        BuildPlanChips();
        BuildPracticeModes();

        var d = await _stats.GetDashboardAsync(user.Id);
        TodayReviewed = d.TodayReviewed;
        DailyTarget = d.DailyTarget;
        GoalPercent = DailyTarget <= 0 ? 0 : Math.Min(1, TodayReviewed * 1.0 / DailyTarget);
        GoalCenterText = d.TodayReviewed.ToString();
        GoalCenterSub = $"/ {d.DailyTarget} 词";
        DueCount = d.DueCount;
        NewAvailable = d.NewAvailable;
        StreakDays = d.StreakDays;
        StreakNote = d.CheckedInToday ? "今日已打卡 ✓" : "完成 3 个词即算今日打卡";

        EnrolledBooks.Clear();
        foreach (var b in d.EnrolledBooks) EnrolledBooks.Add(b);
        HasEnrolledBooks = d.EnrolledBooks.Count > 0;

        Forecast.Clear();
        var max = Math.Max(1, d.Forecast.Count == 0 ? 1 : d.Forecast.Max(x => x.Count));
        foreach (var f in d.Forecast)
            Forecast.Add(new ForecastBar(f.Label, f.Count, Math.Max(4, f.Count * 100.0 / max)));

        await RefreshPreviewAsync();
    }

    private static string WeekdayCn(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日",
    };

    private static string DescribeMode(StudyMode mode, int minutes) => mode switch
    {
        StudyMode.Dictation => $"雅思听力 · 听写专项（{minutes} 分钟预算）",
        StudyMode.Cloze => $"雅思阅读 · 例句填空专项（{minutes} 分钟预算）",
        StudyMode.Synonym => $"雅思阅读 · 同义替换专项（{minutes} 分钟预算）",
        StudyMode.Speaking => $"雅思口语 · 跟读专项（{minutes} 分钟预算）",
        _ => $"标准模式 · 词卡学习（{minutes} 分钟预算）",
    };

    private async Task RefreshPreviewAsync()
    {
        var version = ++_previewVersion;
        var user = await _profiles.GetCurrentUserAsync();
        if (IsWordPlan)
        {
            var wordCount = SelectedWordCount;
            var p = await _study.GetWordPlanPreviewAsync(user.Id, wordCount, StudyMode.Standard);
            if (version != _previewVersion) return; // 快速点击时丢弃旧预览结果
            PreviewReview = p.ReviewCount.ToString();
            PreviewNew = p.NewCount.ToString();
            PreviewTotal = (p.ReviewCount + p.NewCount).ToString();
            PreviewTime = $"{p.EstimatedMinutes} 分钟";
            PreviewModeLabel = $"词卡学习 · 目标 {wordCount} 词";
        }
        else
        {
            var minutes = SelectedMinutes;
            var mode = SelectedPracticeMode;
            var p = await _study.GetPlanPreviewAsync(user.Id, minutes, mode);
            if (version != _previewVersion) return;
            PreviewReview = p.ReviewCount.ToString();
            PreviewNew = p.NewCount.ToString();
            PreviewTotal = (p.ReviewCount + p.NewCount).ToString();
            PreviewTime = $"{p.EstimatedMinutes} 分钟";
            PreviewModeLabel = DescribeMode(mode, minutes);
        }
    }

    [RelayCommand]
    private async Task SelectPracticeMode(string modeKey)
    {
        if (!Enum.TryParse<StudyMode>(modeKey, true, out var mode) || mode == StudyMode.Quick) return;
        SelectedPracticeMode = mode;
        BuildPracticeModes();
        BuildPlanChips();
        await RefreshPreviewAsync();
    }

    [RelayCommand]
    private async Task SelectPlanChip(int value)
    {
        if (value <= 0) return;
        if (IsWordPlan)
        {
            SelectedWordCount = value;
            var s = await _settings.GetAsync(_userId);
            await _settings.SavePreferencesAsync(_userId, value, s.Level, s.Theme, s.NewWordsPerSession);
        }
        else
        {
            SelectedMinutes = value;
            await _settings.SaveDailyMinutesAsync(_userId, value);
        }
        BuildPlanChips();
        await RefreshPreviewAsync();
    }

    [RelayCommand]
    private void StartStudy()
    {
        if (IsWordPlan)
            _nav.Go("study", new StudyStartArg(0, StudyMode.Standard, SelectedWordCount));
        else
            _nav.Go("study", new StudyStartArg(SelectedMinutes, SelectedPracticeMode));
    }

    [RelayCommand]
    private void GoWordbooks() => _nav.Go("wordbooks", null);

    [RelayCommand]
    private void GoAi() => _nav.Go("ai", null);

    [RelayCommand]
    private void StartQuick() => _nav.Go("study", new StudyStartArg(5, StudyMode.Quick));
}
