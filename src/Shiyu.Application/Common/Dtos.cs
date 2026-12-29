using Shiyu.Domain;

namespace Shiyu.Application;

public sealed record WordbookSummary(
    string Id, string Slug, string Title, string Description, string Level, string Tags,
    bool IsBuiltin, bool IsEnrolled, int TotalWords, int LearnedWords)
{
    public string BadgeChar => string.IsNullOrEmpty(Title) ? "词" : Title[..1];
    public double ProgressPercent => TotalWords == 0 ? 0 : Math.Min(100, LearnedWords * 100.0 / TotalWords);
    public string ProgressText => IsEnrolled ? $"已学 {LearnedWords} / {TotalWords} 词" : $"共 {TotalWords} 词";
    public string ActionText => IsEnrolled ? "继续学习" : "加入学习计划";
}

public sealed record PlanPreviewDto(
    int BudgetMinutes, StudyMode Mode, int ReviewCount, int NewCount,
    int EstimatedMinutes, int DueAvailable, int NewAvailable);

public sealed record StudyCardDto(Word Word, string BookTitle, bool IsNew)
{
    /// <summary>该卡片所属训练模式；Standard/Quick 为普通闪卡，其余为雅思专项题型。</summary>
    public StudyMode PracticeMode { get; init; } = StudyMode.Standard;
    /// <summary>专项题干：Cloze 为挖空例句，Synonym 为考点词，Dictation 为提示语。</summary>
    public string PracticePrompt { get; init; } = "";
    /// <summary>专项标准答案：听写/填空为拼写，同义替换为正确同义词。</summary>
    public string PracticeAnswer { get; init; } = "";
    /// <summary>同义替换四选一选项。</summary>
    public IReadOnlyList<string> PracticeOptions { get; init; } = Array.Empty<string>();
    public int PracticeAnswerIndex { get; init; } = -1;
}

public sealed record StudySessionDto(string SessionId, int BudgetMinutes, StudyMode Mode, IReadOnlyList<StudyCardDto> Cards);

public sealed record ReviewOutcome(
    bool Success, bool Duplicate, string? Error, string WordId, WordState NextState,
    DateTimeOffset? DueAt, int SessionReviewed, int SessionAgain, int SessionNew, bool BecameMastered)
{
    public static ReviewOutcome Fail(string error) => new(false, false, error, "", WordState.New, null, 0, 0, 0, false);
}

public sealed record SessionSummary(
    string SessionId, int ReviewedCount, int NewCount, int AgainCount,
    double Accuracy, int ElapsedSeconds, bool CheckedIn, int StreakDays);

public sealed record DayCount(string Label, int Count, DateOnly Date);

public sealed record HeatCell(DateOnly Date, int Count, int Level, bool IsFuture);

public sealed record DashboardDto(
    int TodayReviewed, int DailyTarget, int DueCount, int NewAvailable,
    int StreakDays, int LongestStreakDays, bool CheckedInToday, string DisplayName,
    IReadOnlyList<WordbookSummary> EnrolledBooks, IReadOnlyList<DayCount> Forecast);

public sealed record MasteryDistribution(int New, int Learning, int Review, int Mastered)
{
    public int Total => New + Learning + Review + Mastered;
}

public sealed record WeeklyReportDto(
    int DaysStudied, int Reviews, double Accuracy, int MasteredNew,
    int LastWeekReviews, double LastWeekAccuracy);

public sealed record StatsOverviewDto(
    int TotalMinutes, int TotalReviews, double Accuracy, int MasteredCount,
    MasteryDistribution Distribution, IReadOnlyList<DayCount> Daily14,
    IReadOnlyList<HeatCell> Heatmap, IReadOnlyList<DayCount> Forecast,
    WeeklyReportDto WeeklyReport)
{
    public int LongestStreakDays { get; init; }
}

public sealed record AchievementDto(
    string Id, string Icon, string Title, string Description,
    bool Unlocked, string ProgressText);

public sealed record SettingsSnapshot(
    UserSettings Settings, bool HasApiKey, string MaskedApiKey, bool AiConfigured, string AiModelDisplay);

public sealed record ImportResult(int Added, int Skipped, int Failed, IReadOnlyList<string> Errors);

public sealed record DataTransferResult(bool Success, string Message, int States, int Logs, int Books);

public sealed record AiStatus(bool Configured, string Message);
