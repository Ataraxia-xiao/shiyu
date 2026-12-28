namespace Shiyu.Domain;

public sealed class User
{
    public string Id { get; set; } = "";
    public string? Username { get; set; }
    public string? PasswordHash { get; set; }
    public string DisplayName { get; set; } = "";
    public bool IsLocal { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class UserSettings
{
    public string UserId { get; set; } = "";
    public int DailyMinutes { get; set; } = 15;
    /// <summary>每日目标词数（词卡学习与首页目标环使用）。</summary>
    public int DailyWords { get; set; } = 60;
    public string Level { get; set; } = "中";
    public string Theme { get; set; } = "Light";
    public int NewWordsPerSession { get; set; } = 12;
    /// <summary>答题音效开关（答对「叮」、一轮完成小旋律）。</summary>
    public bool SoundEnabled { get; set; } = true;
    public string AiBaseUrl { get; set; } = "";
    public string AiModel { get; set; } = "";
    public string AiApiKeyProtected { get; set; } = "";
    public int AiTimeoutMs { get; set; } = 30000;

    /// <summary>每日目标词数（用于首页目标环）。</summary>
    public int DailyTargetWords => Math.Max(3, DailyWords);
}

public sealed class Wordbook
{
    public string Id { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Level { get; set; } = "";
    public string Tags { get; set; } = "";
    public bool IsBuiltin { get; set; }
    public string? OwnerUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public string BadgeChar => string.IsNullOrEmpty(Title) ? "词" : Title[..1];
}

public sealed class Word
{
    public string Id { get; set; } = "";
    public string Spelling { get; set; } = "";
    public string PhoneticUk { get; set; } = "";
    public string PhoneticUs { get; set; } = "";
    public string PartOfSpeech { get; set; } = "";
    public string MeaningCn { get; set; } = "";
    public string ExampleEn { get; set; } = "";
    public string ExampleCn { get; set; } = "";
    public string Mnemonic { get; set; } = "";
    /// <summary>常用搭配（雅思/商务写作高频搭配，多组用空格或分号分隔）。</summary>
    public string Collocation { get; set; } = "";
    /// <summary>同义替换（雅思阅读/听力考点替换，多个用 / 分隔）。</summary>
    public string Synonyms { get; set; } = "";
    public int Difficulty { get; set; } = 2;
    public string Tags { get; set; } = "";
}

/// <summary>内置基础词典词条（用于阅读划词查词，不进入学习队列）。</summary>
public sealed class DictionaryEntry
{
    public string Word { get; set; } = "";
    public string Phonetic { get; set; } = "";
    public string PartOfSpeech { get; set; } = "";
    public string MeaningCn { get; set; } = "";
    /// <summary>词形变化（过去式/分词/复数/比较级等，逗号分隔），用于把变形词还原到原形。</summary>
    public string Forms { get; set; } = "";

    public bool HasForm(string form)
    {
        if (string.IsNullOrWhiteSpace(Forms) || string.IsNullOrWhiteSpace(form)) return false;
        foreach (var f in Forms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (string.Equals(f, form, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

public sealed class UserWordState
{
    public string UserId { get; set; } = "";
    public string WordId { get; set; } = "";
    public WordState State { get; set; } = WordState.New;
    public double EaseFactor { get; set; } = 2.5;
    public int IntervalDays { get; set; }
    public int Repetitions { get; set; }
    public int Lapses { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? LastReviewedAt { get; set; }
    public DateTimeOffset? FirstLearnedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ReviewLog
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string? SessionId { get; set; }
    public string WordId { get; set; } = "";
    public ReviewRating Rating { get; set; }
    public WordState PrevState { get; set; }
    public WordState NextState { get; set; }
    public int ElapsedMs { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class StudySession
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public int BudgetMinutes { get; set; }
    public StudyMode Mode { get; set; }
    public SessionStatus Status { get; set; }
    public int PlannedCount { get; set; }
    public int ReviewedCount { get; set; }
    public int NewCount { get; set; }
    public int AgainCount { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
}

public sealed class UserAchievement
{
    public string UserId { get; set; } = "";
    public string AchievementId { get; set; } = "";
    public DateTimeOffset UnlockedAt { get; set; }
}

public sealed class AiCacheEntry
{
    public string CacheKey { get; set; } = "";
    public string Feature { get; set; } = "";
    public string Content { get; set; } = "";
    public string Model { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class ChatMessage
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Scene { get; set; } = "";
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
