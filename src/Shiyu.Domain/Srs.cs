namespace Shiyu.Domain.Srs;

public sealed record SrsState(
    WordState State,
    double EaseFactor,
    int IntervalDays,
    int Repetitions,
    int Lapses,
    DateTimeOffset? DueAt,
    DateTimeOffset? LastReviewedAt)
{
    public static SrsState Initial => new(WordState.New, SrsEngine.DefaultEaseFactor, 0, 0, 0, null, null);

    public static SrsState FromEntity(UserWordState entity) => new(
        entity.State, entity.EaseFactor, entity.IntervalDays, entity.Repetitions,
        entity.Lapses, entity.DueAt, entity.LastReviewedAt);

    public void ApplyTo(UserWordState entity, DateTimeOffset now)
    {
        entity.State = State;
        entity.EaseFactor = EaseFactor;
        entity.IntervalDays = IntervalDays;
        entity.Repetitions = Repetitions;
        entity.Lapses = Lapses;
        entity.DueAt = DueAt;
        entity.LastReviewedAt = LastReviewedAt;
        entity.UpdatedAt = now;
    }
}

public sealed record SrsResult(SrsState Next, bool IsLapse);

/// <summary>
/// SM-2 改良调度算法：纯函数、无 IO、时间由参数注入，便于确定性测试。
/// </summary>
public static class SrsEngine
{
    public const double DefaultEaseFactor = 2.5;
    public const double MinEaseFactor = 1.3;
    public const double MaxEaseFactor = 3.5;
    public const int MaxIntervalDays = 180;
    public const int AgainDelayMinutes = 10;
    public const int MasteredMinRepetitions = 4;
    public const int MasteredMinIntervalDays = 21;

    public static SrsResult Schedule(SrsState prev, ReviewRating rating, DateTimeOffset now)
    {
        var ef = prev.EaseFactor <= 0 ? DefaultEaseFactor : prev.EaseFactor;
        var state = prev.State;
        var interval = prev.IntervalDays;
        var reps = prev.Repetitions;
        var lapses = prev.Lapses;
        var isLapse = false;
        var learningLike = state is WordState.New or WordState.Learning or WordState.Relearning;

        switch (rating)
        {
            case ReviewRating.Again:
                isLapse = state is WordState.Review or WordState.Mastered;
                ef = Math.Max(MinEaseFactor, ef - 0.20);
                lapses += 1;
                state = state == WordState.Relearning
                    ? WordState.Relearning
                    : (state is WordState.New or WordState.Learning ? WordState.Learning : WordState.Relearning);
                interval = 0;
                reps = 0;
                return new SrsResult(
                    new SrsState(state, Round(ef), interval, reps, lapses, now.AddMinutes(AgainDelayMinutes), now),
                    isLapse);

            case ReviewRating.Hard:
                ef = Math.Max(MinEaseFactor, ef - 0.15);
                if (learningLike)
                {
                    interval = 1;
                    state = state == WordState.Relearning ? WordState.Relearning : WordState.Learning;
                    reps = prev.Repetitions + 1;
                }
                else
                {
                    interval = Clamp((int)Math.Round(Math.Max(1, prev.IntervalDays) * 1.2));
                    reps = prev.Repetitions + 1;
                    state = WordState.Review;
                }
                break;

            case ReviewRating.Good:
                if (learningLike)
                {
                    interval = 1;
                    reps = 1;
                    state = WordState.Review;
                }
                else
                {
                    interval = Clamp((int)Math.Round(Math.Max(1, prev.IntervalDays) * ef));
                    reps = prev.Repetitions + 1;
                    state = WordState.Review;
                }
                break;

            case ReviewRating.Easy:
                ef = Math.Min(MaxEaseFactor, ef + 0.15);
                if (learningLike)
                {
                    interval = 2;
                    reps = 1;
                    state = WordState.Review;
                }
                else
                {
                    interval = Clamp((int)Math.Round(Math.Max(1, prev.IntervalDays) * ef * 1.3));
                    reps = prev.Repetitions + 1;
                    state = WordState.Review;
                }
                break;
        }

        if (state == WordState.Review && reps >= MasteredMinRepetitions && interval >= MasteredMinIntervalDays)
        {
            state = WordState.Mastered;
        }

        return new SrsResult(
            new SrsState(state, Round(ef), interval, reps, lapses, now.AddDays(interval), now),
            isLapse);
    }

    public static bool IsDue(SrsState state, DateTimeOffset now)
        => state.State != WordState.New && state.DueAt is { } due && due <= now;

    private static int Clamp(int days) => Math.Clamp(days, 1, MaxIntervalDays);

    private static double Round(double ef) => Math.Round(ef, 3);
}
