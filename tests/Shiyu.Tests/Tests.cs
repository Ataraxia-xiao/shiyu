using System.Text;
using Shiyu.Application;
using Shiyu.Application.Ai;
using Shiyu.Application.Common;
using Shiyu.Application.Data;
using Shiyu.Application.Lexicon;
using Shiyu.Application.Profile;
using Shiyu.Application.Stats;
using Shiyu.Application.Study;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;
using Shiyu.Domain.Srs;
using Shiyu.Infrastructure.Data;
using Shiyu.Infrastructure.Repositories;
using Shiyu.Infrastructure.Sound;
using Shiyu.Infrastructure.Speech;
using Shiyu.Infrastructure.System;

namespace Shiyu.Tests;

// ===================== 测试替身 =====================

public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 24, 2, 0, 0, TimeSpan.Zero);
    public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
}

public sealed class NullLogger : IAppLogger
{
    public List<string> Errors { get; } = new();
    public void Info(string message) { }
    public void Warn(string message, Exception? ex = null) { }
    public void Error(string message, Exception? ex = null) { Errors.Add(message + ":" + ex?.Message); }
}

public sealed class PlainSecretProtector : ISecretProtector
{
    public string Protect(string plainText) => Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText));
    public string Unprotect(string protectedValue) => Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue));
}

public sealed class TestConfigResolver : IAiConfigResolver
{
    public AiConnectionConfig Resolve(UserSettings settings)
    {
        var key = "";
        if (!string.IsNullOrEmpty(settings.AiApiKeyProtected))
        {
            try { key = Encoding.UTF8.GetString(Convert.FromBase64String(settings.AiApiKeyProtected)); } catch { key = ""; }
        }
        return new AiConnectionConfig(settings.AiBaseUrl, key, settings.AiModel, settings.AiTimeoutMs);
    }
}

public sealed class CountingLlmProvider : ILlmProvider
{
    public int Calls;
    public Func<LlmRequest, string> Reply = _ => "{}";
    public async Task<LlmResponse> CompleteAsync(LlmRequest request, AiConnectionConfig config, CancellationToken ct = default)
    {
        Interlocked.Increment(ref Calls);
        await Task.Delay(60, ct);
        return new LlmResponse(Reply(request), config.Model, false);
    }
    public async IAsyncEnumerable<string> StreamAsync(LlmRequest request, AiConnectionConfig config, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        Interlocked.Increment(ref Calls);
        await Task.Yield();
        yield return "ok";
    }
}

// ===================== 临时 SQLite 测试环境 =====================

public sealed class TestEnv : IDisposable
{
    public string Dir { get; }
    public SqliteDb Db { get; }
    public FakeClock Clock { get; } = new();
    public NullLogger Log { get; } = new();
    public InMemoryEventBus Bus { get; } = new();

    public SqliteUserRepository Users { get; }
    public SqliteSettingsRepository Settings { get; }
    public SqliteAppMetaRepository Meta { get; }
    public SqliteWordbookRepository Books { get; }
    public SqliteStudyRepository StudyRepo { get; }
    public SqliteAchievementRepository Achievements { get; }
    public SqliteAiCacheRepository AiCache { get; }
    public SqliteChatRepository Chats { get; }
    public EmbeddedDictionary Dictionary { get; } = new();

    public ProfileService Profiles { get; }
    public SettingsService SettingsService { get; }
    public StudyService Study { get; }
    public WordbookService Wordbooks { get; }
    public StatsService Stats { get; }
    public AchievementService AchievementService { get; }
    public DataTransferService Data { get; }
    public LookupService Lookup { get; }

    private TestEnv(string dir)
    {
        Dir = dir;
        Db = new SqliteDb(Path.Combine(dir, "test.db"));
        Users = new SqliteUserRepository(Db);
        Settings = new SqliteSettingsRepository(Db);
        Meta = new SqliteAppMetaRepository(Db);
        Books = new SqliteWordbookRepository(Db);
        StudyRepo = new SqliteStudyRepository(Db);
        Achievements = new SqliteAchievementRepository(Db);
        AiCache = new SqliteAiCacheRepository(Db);
        Chats = new SqliteChatRepository(Db);

        Profiles = new ProfileService(Users, Settings, Meta, new Pbkdf2PasswordHasher(), Clock, Books);
        SettingsService = new SettingsService(Settings, new PlainSecretProtector(), new TestConfigResolver());
        Study = new StudyService(StudyRepo, Settings, Clock, Bus, Log);
        Wordbooks = new WordbookService(Books, Clock);
        Stats = new StatsService(StudyRepo, Books, Settings, Users, Clock);
        AchievementService = new AchievementService(Achievements, StudyRepo, Meta, Clock);
        Data = new DataTransferService(StudyRepo, Chats, Achievements, Clock);
        Lookup = new LookupService(Books, Books, Dictionary);
    }

    public static async Task<TestEnv> CreateAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "shiyu-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var env = new TestEnv(dir);
        await new DatabaseInitializer(env.Db).InitializeAsync();
        await env.Profiles.EnsureLocalProfileAsync();
        return env;
    }

    public AiService CreateAiService(ILlmProvider llm) =>
        new(llm, new TestConfigResolver(), Settings, Books, Books, AiCache, StudyRepo, Meta, Clock, Log, new AiOptions(100, 4));

    public void Dispose()
    {
        Db.Dispose();
        try { Directory.Delete(Dir, recursive: true); } catch { }
    }
}

// ===================== SRS 算法单测 =====================

public class SrsEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 24, 2, 0, 0, TimeSpan.Zero);

    private static SrsState ReviewState(double ef = 2.5, int interval = 10, int reps = 2, int lapses = 0)
        => new(WordState.Review, ef, interval, reps, lapses, T0, T0.AddDays(-interval));

    [Fact]
    public void New_Again_Becomes_Learning_With_10Min_Delay()
    {
        var r = SrsEngine.Schedule(SrsState.Initial, ReviewRating.Again, T0);
        Assert.Equal(WordState.Learning, r.Next.State);
        Assert.Equal(T0.AddMinutes(10), r.Next.DueAt);
        Assert.Equal(2.3, r.Next.EaseFactor, 3);
        Assert.Equal(0, r.Next.Repetitions);
        Assert.Equal(1, r.Next.Lapses);
        Assert.False(r.IsLapse);
    }

    [Fact]
    public void New_Hard_Becomes_Learning_One_Day()
    {
        var r = SrsEngine.Schedule(SrsState.Initial, ReviewRating.Hard, T0);
        Assert.Equal(WordState.Learning, r.Next.State);
        Assert.Equal(1, r.Next.IntervalDays);
        Assert.Equal(T0.AddDays(1), r.Next.DueAt);
        Assert.Equal(2.35, r.Next.EaseFactor, 3);
        Assert.Equal(1, r.Next.Repetitions);
    }

    [Fact]
    public void New_Good_Becomes_Review_One_Day()
    {
        var r = SrsEngine.Schedule(SrsState.Initial, ReviewRating.Good, T0);
        Assert.Equal(WordState.Review, r.Next.State);
        Assert.Equal(1, r.Next.IntervalDays);
        Assert.Equal(1, r.Next.Repetitions);
        Assert.Equal(2.5, r.Next.EaseFactor, 3);
        Assert.Equal(T0.AddDays(1), r.Next.DueAt);
    }

    [Fact]
    public void New_Easy_Becomes_Review_Two_Days_With_Boosted_Ease()
    {
        var r = SrsEngine.Schedule(SrsState.Initial, ReviewRating.Easy, T0);
        Assert.Equal(WordState.Review, r.Next.State);
        Assert.Equal(2, r.Next.IntervalDays);
        Assert.Equal(2.65, r.Next.EaseFactor, 3);
        Assert.Equal(1, r.Next.Repetitions);
    }

    [Fact]
    public void Review_Good_Multiplies_Interval_By_Ease()
    {
        var r = SrsEngine.Schedule(ReviewState(ef: 2.5, interval: 6), ReviewRating.Good, T0);
        Assert.Equal(15, r.Next.IntervalDays);
        Assert.Equal(WordState.Review, r.Next.State);
        Assert.Equal(3, r.Next.Repetitions);
    }

    [Fact]
    public void Review_Hard_Grows_Slowly_And_Lowers_Ease()
    {
        var r = SrsEngine.Schedule(ReviewState(ef: 2.5, interval: 10), ReviewRating.Hard, T0);
        Assert.Equal(12, r.Next.IntervalDays);
        Assert.Equal(2.35, r.Next.EaseFactor, 3);
        Assert.Equal(WordState.Review, r.Next.State);
    }

    [Fact]
    public void Review_Easy_Grows_Faster_And_Raises_Ease()
    {
        var r = SrsEngine.Schedule(ReviewState(ef: 2.5, interval: 10), ReviewRating.Easy, T0);
        Assert.Equal(34, r.Next.IntervalDays); // round(10 * 2.65 * 1.3)
        Assert.Equal(2.65, r.Next.EaseFactor, 3);
    }

    [Fact]
    public void Review_Again_Becomes_Relearning_And_Counts_Lapse()
    {
        var r = SrsEngine.Schedule(ReviewState(ef: 2.5, interval: 30, reps: 4, lapses: 0), ReviewRating.Again, T0);
        Assert.Equal(WordState.Relearning, r.Next.State);
        Assert.True(r.IsLapse);
        Assert.Equal(1, r.Next.Lapses);
        Assert.Equal(10, r.Next.DueAt!.Value.Subtract(T0).TotalMinutes);
        Assert.Equal(0, r.Next.Repetitions);
        Assert.Equal(2.3, r.Next.EaseFactor, 3);
    }

    [Fact]
    public void Relearning_Again_Stays_Relearning()
    {
        var prev = new SrsState(WordState.Relearning, 2.3, 0, 0, 1, T0, T0);
        var r = SrsEngine.Schedule(prev, ReviewRating.Again, T0);
        Assert.Equal(WordState.Relearning, r.Next.State);
        Assert.False(r.IsLapse);
        Assert.Equal(2, r.Next.Lapses);
    }

    [Fact]
    public void Relearning_Good_Returns_To_Review()
    {
        var prev = new SrsState(WordState.Relearning, 2.3, 0, 0, 1, T0, T0);
        var r = SrsEngine.Schedule(prev, ReviewRating.Good, T0);
        Assert.Equal(WordState.Review, r.Next.State);
        Assert.Equal(1, r.Next.IntervalDays);
        Assert.Equal(1, r.Next.Repetitions);
    }

    [Fact]
    public void EaseFactor_Never_Drops_Below_Floor()
    {
        var prev = new SrsState(WordState.Review, 1.35, 10, 2, 0, T0, T0);
        var r = SrsEngine.Schedule(prev, ReviewRating.Again, T0);
        Assert.Equal(SrsEngine.MinEaseFactor, r.Next.EaseFactor, 3);
        var prev2 = new SrsState(WordState.Review, 1.3, 10, 2, 0, T0, T0);
        var r2 = SrsEngine.Schedule(prev2, ReviewRating.Hard, T0);
        Assert.Equal(SrsEngine.MinEaseFactor, r2.Next.EaseFactor, 3);
    }

    [Fact]
    public void EaseFactor_Never_Exceeds_Ceiling()
    {
        var prev = new SrsState(WordState.Review, 3.45, 10, 2, 0, T0, T0);
        var r = SrsEngine.Schedule(prev, ReviewRating.Easy, T0);
        Assert.Equal(SrsEngine.MaxEaseFactor, r.Next.EaseFactor, 3);
    }

    [Fact]
    public void Interval_Is_Capped_At_Max()
    {
        var prev = ReviewState(ef: 2.5, interval: 150);
        var r = SrsEngine.Schedule(prev, ReviewRating.Good, T0);
        Assert.Equal(SrsEngine.MaxIntervalDays, r.Next.IntervalDays);
    }

    [Fact]
    public void Mastered_When_Reps_And_Interval_Requirements_Met()
    {
        var prev = ReviewState(ef: 2.5, interval: 10, reps: 3);
        var r = SrsEngine.Schedule(prev, ReviewRating.Good, T0);
        Assert.Equal(25, r.Next.IntervalDays);
        Assert.Equal(4, r.Next.Repetitions);
        Assert.Equal(WordState.Mastered, r.Next.State);
    }

    [Fact]
    public void Not_Mastered_When_Interval_Too_Short()
    {
        var prev = ReviewState(ef: 1.5, interval: 10, reps: 3);
        var r = SrsEngine.Schedule(prev, ReviewRating.Good, T0);
        Assert.Equal(15, r.Next.IntervalDays);
        Assert.Equal(WordState.Review, r.Next.State);
    }

    [Fact]
    public void Mastered_Again_Falls_Back_To_Relearning()
    {
        var prev = new SrsState(WordState.Mastered, 2.5, 40, 5, 0, T0, T0);
        var r = SrsEngine.Schedule(prev, ReviewRating.Again, T0);
        Assert.Equal(WordState.Relearning, r.Next.State);
        Assert.True(r.IsLapse);
        Assert.Equal(1, r.Next.Lapses);
    }

    [Fact]
    public void IsDue_Respects_State_And_Time()
    {
        var due = new SrsState(WordState.Review, 2.5, 1, 1, 0, T0, T0.AddDays(-1));
        Assert.True(SrsEngine.IsDue(due, T0));
        Assert.True(SrsEngine.IsDue(due, T0.AddMinutes(1)));
        Assert.False(SrsEngine.IsDue(due, T0.AddMinutes(-1)));
        Assert.False(SrsEngine.IsDue(SrsState.Initial, T0));
        var future = due with { DueAt = T0.AddDays(1) };
        Assert.False(SrsEngine.IsDue(future, T0));
    }

    [Fact]
    public void Schedule_Is_Pure_And_Deterministic()
    {
        var prev = ReviewState();
        var a = SrsEngine.Schedule(prev, ReviewRating.Good, T0);
        var b = SrsEngine.Schedule(prev, ReviewRating.Good, T0);
        Assert.Equal(a.Next, b.Next);
        Assert.Equal(prev, ReviewState());
    }
}

// ===================== 时间预算单测 =====================

public class TimeBudgetTests
{
    [Theory]
    [InlineData(5, 12, 3)]
    [InlineData(15, 36, 10)]
    [InlineData(30, 72, 12)]
    [InlineData(45, 108, 12)]
    public void Standard_Mode_Scales_With_Budget(int minutes, int expectedReviewCap, int expectedNewCap)
    {
        var (review, @new) = TimeBudget.Compute(minutes, StudyMode.Standard, newPerSessionLimit: 12);
        Assert.Equal(expectedReviewCap, review);
        Assert.Equal(expectedNewCap, @new);
    }

    [Fact]
    public void Quick_Mode_Takes_At_Most_QuickMax_Reviews_And_No_New_Words()
    {
        Assert.Equal((TimeBudget.QuickMaxReviews, 0), TimeBudget.Compute(5, StudyMode.Quick, 12));
        Assert.Equal((TimeBudget.QuickMaxReviews, 0), TimeBudget.Compute(120, StudyMode.Quick, 80));
    }

    [Fact]
    public void New_Words_Respect_Session_Limit_And_Zero_Is_Allowed()
    {
        Assert.Equal(0, TimeBudget.Compute(30, StudyMode.Standard, 0).NewCap);
        Assert.Equal(0, TimeBudget.Compute(30, StudyMode.Standard, -5).NewCap);
        Assert.Equal(2, TimeBudget.Compute(5, StudyMode.Standard, 2).NewCap);
        Assert.Equal(80, TimeBudget.Compute(240, StudyMode.Standard, 100).NewCap);
    }

    [Fact]
    public void Budget_Is_Clamped()
    {
        var low = TimeBudget.Compute(0, StudyMode.Standard, 12);
        Assert.Equal(2, low.ReviewCap); // floor(60*0.6/15)
        var high = TimeBudget.Compute(9999, StudyMode.Standard, 80);
        Assert.Equal((int)Math.Floor(240 * 60 * 0.6 / 15), high.ReviewCap);
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(12, 0, 3)]
    [InlineData(0, 3, 2)]
    [InlineData(12, 3, 5)]
    public void EstimateMinutes_Ceiling_With_Min_One(int reviews, int news, int expected)
    {
        Assert.Equal(expected, TimeBudget.EstimateMinutes(reviews, news));
    }
}

// ===================== 导入解析单测 =====================

public class WordImportParserTests
{
    [Fact]
    public void Csv_Skips_Header_Handles_Quotes_And_Dedupes()
    {
        var csv = "单词,音标,词性,中文释义,英文例句,例句翻译,助记\n" +
                  "deadline,/ˈdedlaɪn/,n.,截止日期,\"We must hit the deadline, no excuse.\",我们必须赶上截止日期。,死线\n" +
                  "Deadline,/ˈdedlaɪn/,n.,重复词,dup,dup,dup\n" +
                  "123bad,/x/,n.,非法单词,bad,bad,bad\n" +
                  "useful,/ˈjuːsfl/,adj.,有用的,,,\n";
        var (words, errors) = WordImportParser.Parse("test.csv", csv);
        Assert.Equal(2, words.Count);
        Assert.Equal("deadline", words[0].Spelling);
        Assert.Equal("We must hit the deadline, no excuse.", words[0].ExampleEn);
        Assert.Equal("有用的", words[1].MeaningCn);
        Assert.Single(errors);
        Assert.Contains("123bad", errors[0]);
    }

    [Fact]
    public void Csv_Reports_Missing_Meaning_Per_Line()
    {
        var csv = "apple,/ˈæpl/,n.,苹果,,,\nbanana,/bəˈnɑːnə/,n.,,,,\n";
        var (words, errors) = WordImportParser.Parse("t.csv", csv);
        Assert.Single(words);
        Assert.Single(errors);
        Assert.Contains("第 2 行", errors[0]);
    }

    [Fact]
    public void Json_Parses_Words_Array_And_Reports_Invalid_Items()
    {
        var json = "{\"words\":[" +
                   "{\"spelling\":\"align\",\"phonetic\":\"/əˈlaɪn/\",\"partOfSpeech\":\"v.\",\"meaningCn\":\"对齐\"}," +
                   "{\"spelling\":\"sync\",\"meaning\":\"同步\",\"example\":\"Let's sync later.\"}," +
                   "{\"spelling\":\"\",\"meaning\":\"空单词\"}," +
                   "{\"spelling\":\"alpha\",\"meaning\":\"\"}]}";
        var (words, errors) = WordImportParser.Parse("book.json", json);
        Assert.Equal(2, words.Count);
        Assert.Equal("同步", words[1].MeaningCn);
        Assert.Equal("Let's sync later.", words[1].ExampleEn);
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Empty_Content_Returns_Error()
    {
        var (words, errors) = WordImportParser.Parse("x.csv", "   ");
        Assert.Empty(words);
        Assert.Single(errors);
    }
}

// ===================== 集成测试：数据库 / 学习 / 幂等 / 并发 / 隔离 =====================

public class StudyIntegrationTests
{
    [Fact]
    public async Task Seed_Creates_Ielts_And_Bec_Builtin_Books_With_Thousands_Of_Words()
    {
        using var env = await TestEnv.CreateAsync();
        var list = await env.Wordbooks.ListAsync(ProfileService.LocalUserId);
        var builtin = list.Where(b => b.IsBuiltin).ToList();
        Assert.Equal(5, builtin.Count);
        Assert.Contains(builtin, b => b.Id == "book_ielts_zhenjing");
        Assert.Contains(builtin, b => b.Id == "book_ielts_root");
        Assert.Contains(builtin, b => b.Id == "book_bec_business");
        Assert.Contains(builtin, b => b.Id == "book_ielts_reading_538");
        Assert.Contains(builtin, b => b.Id == "book_ielts_listening_179");
        Assert.DoesNotContain(builtin, b => b.Title.Contains("四级") || b.Title.Contains("六级"));
        Assert.All(builtin, b => Assert.True(b.TotalWords >= 100, $"{b.Title} only has {b.TotalWords} words"));
        Assert.True(builtin.Sum(b => b.TotalWords) >= 8000, "内置词库总词条应达到千词级规模");
    }

    [Fact]
    public async Task Migration_Adds_New_Columns_And_Removes_Obsolete_Builtin_Books()
    {
        var dir = Path.Combine(Path.GetTempPath(), "shiyu-migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "legacy.db");
        try
        {
            using (var legacy = new SqliteDb(dbPath))
            {
                await using var conn = await legacy.OpenAsync();
                await using var cmd = conn.CreateCommand();
                // 模拟旧版表结构：words 无 collocation / synonyms 列，并含旧 CET 内置词书
                cmd.CommandText = @"
CREATE TABLE wordbooks (id TEXT PRIMARY KEY, slug TEXT UNIQUE NOT NULL, title TEXT NOT NULL, description TEXT NOT NULL,
  level TEXT NOT NULL, tags TEXT NOT NULL, is_builtin INTEGER NOT NULL, owner_user_id TEXT NULL, created_at TEXT NOT NULL);
CREATE TABLE words (id TEXT PRIMARY KEY, spelling TEXT NOT NULL, phonetic_uk TEXT NOT NULL, phonetic_us TEXT NOT NULL,
  part_of_speech TEXT NOT NULL, meaning_cn TEXT NOT NULL, example_en TEXT NOT NULL, example_cn TEXT NOT NULL,
  mnemonic TEXT NOT NULL, difficulty INTEGER NOT NULL, tags TEXT NOT NULL);
CREATE UNIQUE INDEX idx_words_spelling ON words(spelling COLLATE NOCASE);
CREATE TABLE wordbook_words (book_id TEXT NOT NULL, word_id TEXT NOT NULL, position INTEGER NOT NULL,
  PRIMARY KEY (book_id, word_id),
  FOREIGN KEY (book_id) REFERENCES wordbooks(id) ON DELETE CASCADE,
  FOREIGN KEY (word_id) REFERENCES words(id) ON DELETE CASCADE);
INSERT INTO wordbooks VALUES('book_cet4_core','cet4','大学英语四级核心','old','CET4','cet4',1,NULL,'2026-01-01T00:00:00Z');
INSERT INTO words VALUES('w_legacy','legacyword','','','n.','旧词','Legacy example sentence.','旧句','',2,'');
INSERT INTO wordbook_words VALUES('book_cet4_core','w_legacy',1);";
                await cmd.ExecuteNonQueryAsync();
            }

            using var db = new SqliteDb(dbPath);
            await new DatabaseInitializer(db).InitializeAsync();

            var columns = new List<string>();
            await db.ReadAsync(async conn =>
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA table_info(words)";
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) columns.Add(r.GetString(1));
                return 0;
            });
            Assert.Contains("collocation", columns);
            Assert.Contains("synonyms", columns);

            var bookIds = new List<string>();
            var legacyWordLeft = 0;
            await db.ReadAsync(async conn =>
            {
                await using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT id FROM wordbooks WHERE is_builtin = 1";
                    await using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync()) bookIds.Add(r.GetString(0));
                }
                await using (var cmd2 = conn.CreateCommand())
                {
                    cmd2.CommandText = "SELECT COUNT(1) FROM words WHERE id = 'w_legacy'";
                    legacyWordLeft = Convert.ToInt32(await cmd2.ExecuteScalarAsync());
                }
                return 0;
            });
            Assert.DoesNotContain("book_cet4_core", bookIds);
            Assert.Contains("book_ielts_zhenjing", bookIds);
            Assert.Contains("book_bec_business", bookIds);
            Assert.Equal(0, legacyWordLeft);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task CreateSession_Prefers_Review_Over_New_And_Respects_Quick_Quiz()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");

        var session = await env.Study.CreateSessionAsync(user, 15, StudyMode.Standard);
        Assert.NotEmpty(session.Cards);
        Assert.All(session.Cards, c => Assert.True(c.IsNew));
        Assert.True(session.Cards.Count <= 10); // 15 分钟新词上限

        // 学两个词：Good（明天到期）+ Again（10 分钟后到期）
        var w1 = session.Cards[0].Word.Id;
        var w2 = session.Cards[1].Word.Id;
        var r1 = await env.Study.SubmitReviewAsync(user, session.SessionId, w1, "rid-1", ReviewRating.Good, 1200);
        var r2 = await env.Study.SubmitReviewAsync(user, session.SessionId, w2, "rid-2", ReviewRating.Again, 800);
        Assert.True(r1.Success);
        Assert.Equal(WordState.Review, r1.NextState);
        Assert.Equal(WordState.Learning, r2.NextState);

        // 立刻预览：10 分钟内还没有到期项（Good 在明天，Again 在 10 分钟后）
        var p0 = await env.Study.GetPlanPreviewAsync(user, 5, StudyMode.Quick);
        Assert.Equal(0, p0.ReviewCount);

        // 11 分钟后：Again 的词到期，5 分钟极速模式优先取复习
        env.Clock.Advance(TimeSpan.FromMinutes(11));
        var p1 = await env.Study.GetPlanPreviewAsync(user, 5, StudyMode.Quick);
        Assert.Equal(1, p1.ReviewCount);
        var quick = await env.Study.CreateSessionAsync(user, 5, StudyMode.Quick);
        Assert.Equal(w2, quick.Cards[0].Word.Id);
        Assert.False(quick.Cards[0].IsNew);
        Assert.True(quick.Cards.Count <= TimeBudget.QuickMaxReviews);
    }

    [Fact]
    public async Task Quick_Mode_Without_Due_Falls_Back_To_New_Words()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");
        var preview = await env.Study.GetPlanPreviewAsync(user, 5, StudyMode.Quick);
        Assert.Equal(0, preview.ReviewCount);
        Assert.Equal(TimeBudget.QuickFallbackNew, preview.NewCount);
        var session = await env.Study.CreateSessionAsync(user, 5, StudyMode.Quick);
        Assert.Equal(TimeBudget.QuickFallbackNew, session.Cards.Count);
        Assert.All(session.Cards, c => Assert.True(c.IsNew));
    }

    [Fact]
    public async Task Word_Plan_Prioritizes_Due_Reviews_And_Fills_Rest_With_New_Words()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");

        var first = await env.Study.CreateWordSessionAsync(user, 60, StudyMode.Standard);
        Assert.Equal(60, first.Cards.Count);
        Assert.All(first.Cards, c => Assert.True(c.IsNew));

        for (var i = 0; i < 3; i++)
            await env.Study.SubmitReviewAsync(user, first.SessionId, first.Cards[i].Word.Id, $"wp-{i}", ReviewRating.Again, 800);

        env.Clock.Advance(TimeSpan.FromMinutes(11));
        var preview = await env.Study.GetWordPlanPreviewAsync(user, 10, StudyMode.Standard);
        Assert.Equal(3, preview.ReviewCount);
        Assert.Equal(7, preview.NewCount);
        Assert.True(preview.EstimatedMinutes >= 1);

        var second = await env.Study.CreateWordSessionAsync(user, 10, StudyMode.Standard);
        Assert.Equal(10, second.Cards.Count);
        Assert.Equal(3, second.Cards.Count(c => !c.IsNew));
        Assert.Equal(7, second.Cards.Count(c => c.IsNew));
    }

    [Fact]
    public async Task Daily_Target_Follows_Daily_Words_Preference()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        Assert.Equal(WordPlan.DefaultWords, (await env.Stats.GetDashboardAsync(user)).DailyTarget);
        await env.SettingsService.SavePreferencesAsync(user, 100, "中", "Light", 12);
        Assert.Equal(100, (await env.Stats.GetDashboardAsync(user)).DailyTarget);
    }

    [Fact]
    public async Task SubmitReview_Is_Idempotent_For_Same_ReviewId()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");
        var session = await env.Study.CreateSessionAsync(user, 15, StudyMode.Standard);
        var wordId = session.Cards[0].Word.Id;

        var first = await env.Study.SubmitReviewAsync(user, session.SessionId, wordId, "same-id", ReviewRating.Good, 1000);
        var second = await env.Study.SubmitReviewAsync(user, session.SessionId, wordId, "same-id", ReviewRating.Good, 1000);
        var third = await env.Study.SubmitReviewAsync(user, session.SessionId, wordId, "same-id", ReviewRating.Again, 1000);

        Assert.True(first.Success);
        Assert.False(first.Duplicate);
        Assert.True(second.Success);
        Assert.True(second.Duplicate);
        Assert.True(third.Duplicate);
        Assert.Equal(first.NextState, third.NextState);

        var logs = await env.StudyRepo.GetAllLogsAsync(user);
        Assert.Single(logs);
        var s = await env.StudyRepo.GetSessionAsync(session.SessionId);
        Assert.Equal(1, s!.ReviewedCount);
        Assert.Equal(0, s.AgainCount);
    }

    [Fact]
    public async Task Invalid_Review_Arguments_Are_Rejected()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");
        var session = await env.Study.CreateSessionAsync(user, 15, StudyMode.Standard);
        var wordId = session.Cards[0].Word.Id;
        Assert.False((await env.Study.SubmitReviewAsync(user, session.SessionId, wordId, "", ReviewRating.Good, 0)).Success);
        Assert.False((await env.Study.SubmitReviewAsync(user, session.SessionId, "", "id-x", ReviewRating.Good, 0)).Success);
        Assert.False((await env.Study.SubmitReviewAsync(user, session.SessionId, wordId, "id-y", (ReviewRating)9, 0)).Success);
    }

    [Fact]
    public async Task FinishSession_Computes_Summary_And_Checkin()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");
        var session = await env.Study.CreateSessionAsync(user, 15, StudyMode.Standard);
        await env.Study.SubmitReviewAsync(user, session.SessionId, session.Cards[0].Word.Id, "c1", ReviewRating.Good, 5000);
        await env.Study.SubmitReviewAsync(user, session.SessionId, session.Cards[1].Word.Id, "c2", ReviewRating.Easy, 5000);
        await env.Study.SubmitReviewAsync(user, session.SessionId, session.Cards[2].Word.Id, "c3", ReviewRating.Again, 5000);
        env.Clock.Advance(TimeSpan.FromSeconds(60));

        var summary = await env.Study.FinishSessionAsync(user, session.SessionId);
        Assert.Equal(3, summary.ReviewedCount);
        Assert.Equal(3, summary.NewCount);
        Assert.Equal(1, summary.AgainCount);
        Assert.Equal(66.7, summary.Accuracy, 1);
        Assert.True(summary.CheckedIn);

        var dash = await env.Stats.GetDashboardAsync(user);
        Assert.Equal(3, dash.TodayReviewed);
        Assert.True(dash.CheckedInToday);
        Assert.Equal(1, dash.StreakDays);
    }

    [Fact]
    public async Task Concurrent_Reviews_Are_Lossless_And_Deduplicated()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");
        var session = await env.Study.CreateSessionAsync(user, 15, StudyMode.Standard);
        var words = session.Cards.Select(c => c.Word.Id).ToArray();
        Assert.NotEmpty(words);

        // 400 个不同 reviewId + 100 个重复 reviewId，共 500 个并发提交
        var ids = new List<string>(500);
        for (var i = 0; i < 400; i++) ids.Add($"conc-{i}");
        for (var i = 0; i < 100; i++) ids.Add($"conc-{i}");

        var tasks = ids.Select((rid, idx) => Task.Run(async () =>
        {
            var rating = (ReviewRating)((idx % 4) + 1);
            return await env.Study.SubmitReviewAsync(user, session.SessionId, words[idx % words.Length], rid, rating, 500);
        })).ToArray();

        var outcomes = await Task.WhenAll(tasks);
        Assert.All(outcomes, o => Assert.True(o.Success, o.Error));
        Assert.Equal(100, outcomes.Count(o => o.Duplicate));

        var logs = await env.StudyRepo.GetAllLogsAsync(user);
        Assert.Equal(400, logs.Count);
        Assert.Equal(400, logs.Select(l => l.Id).Distinct().Count());
        var stored = await env.StudyRepo.GetSessionAsync(session.SessionId);
        Assert.Equal(400, stored!.ReviewedCount);
        Assert.Empty(env.Log.Errors);
    }

    [Fact]
    public async Task Local_Accounts_Isolate_Progress_And_Use_Hashed_Passwords()
    {
        using var env = await TestEnv.CreateAsync();
        const string local = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(local, "book_bec_business");
        var session = await env.Study.CreateSessionAsync(local, 15, StudyMode.Standard);
        await env.Study.SubmitReviewAsync(local, session.SessionId, session.Cards[0].Word.Id, "local-1", ReviewRating.Good, 100);

        var reg = await env.Profiles.RegisterAsync("tester_1", "secret123", "测试账号");
        Assert.True(reg.Success, reg.Error);
        var account = reg.Value!;
        Assert.NotEqual("secret123", account.PasswordHash);
        Assert.Contains("$", account.PasswordHash); // pbkdf2$iterations$salt$hash 格式

        // 新账号看不到本地档案的进度
        var accountDash = await env.Stats.GetDashboardAsync(account.Id);
        Assert.Equal(0, accountDash.TodayReviewed);
        Assert.Empty(accountDash.EnrolledBooks);

        // 重复用户名被拒绝
        var dup = await env.Profiles.RegisterAsync("tester_1", "secret123", null);
        Assert.False(dup.Success);

        // 错误密码被拒绝，正确密码可登录并切回本地档案
        Assert.False((await env.Profiles.LoginAsync("tester_1", "wrong-pass")).Success);
        Assert.True((await env.Profiles.LoginAsync("tester_1", "secret123")).Success);
        Assert.Equal(account.Id, (await env.Profiles.GetCurrentUserAsync()).Id);
        Assert.True((await env.Profiles.SwitchToAsync(local)).Success);
        Assert.Equal(local, (await env.Profiles.GetCurrentUserAsync()).Id);
        var localDash = await env.Stats.GetDashboardAsync(local);
        Assert.Equal(1, localDash.TodayReviewed);
    }

    [Fact]
    public async Task Import_Adds_Words_And_Skips_Duplicates()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        var created = await env.Wordbooks.CreateCustomBookAsync(user, "我的测试词书", "desc");
        Assert.True(created.Success);
        var bookId = created.Value!;
        var csv = "单词,音标,词性,中文释义\nserendipity,/ˌserənˈdɪpəti/,n.,意外发现珍宝的运气\nresilient,/rɪˈzɪliənt/,adj.,有韧性的\n123bad,/x/,n.,非法\n";
        var result = await env.Wordbooks.ImportAsync(user, bookId, "words.csv", csv);
        Assert.Equal(2, result.Added);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(1, result.Failed);
        var again = await env.Wordbooks.ImportAsync(user, bookId, "words.csv", csv);
        Assert.Equal(0, again.Added);
        Assert.Equal(2, again.Skipped);
        var words = await env.Wordbooks.GetWordsAsync(bookId);
        Assert.Equal(2, words.Count);
        Assert.Contains(words, w => w.Spelling == "serendipity");
    }

    [Fact]
    public async Task Data_Export_And_Import_Roundtrip_And_Reset()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");
        var session = await env.Study.CreateSessionAsync(user, 15, StudyMode.Standard);
        await env.Study.SubmitReviewAsync(user, session.SessionId, session.Cards[0].Word.Id, "exp-1", ReviewRating.Good, 3000);
        await env.Study.SubmitReviewAsync(user, session.SessionId, session.Cards[1].Word.Id, "exp-2", ReviewRating.Good, 3000);

        var backup = Path.Combine(env.Dir, "backup.json");
        var summary = await env.Data.ExportAsync(user, backup);
        Assert.Equal(2, summary.StateCount);
        Assert.Equal(2, summary.LogCount);

        await env.Data.ResetProgressAsync(user);
        Assert.Equal(0, (await env.Stats.GetDashboardAsync(user)).TodayReviewed);

        var imported = await env.Data.ImportAsync(user, backup);
        Assert.True(imported.Success, imported.Error);
        Assert.Equal(2, (await env.Stats.GetDashboardAsync(user)).TodayReviewed);
    }

    [Fact]
    public async Task Achievements_Unlock_On_First_Checkin_And_Quick_Session()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");
        var session = await env.Study.CreateSessionAsync(user, 5, StudyMode.Quick);
        for (var i = 0; i < Math.Min(3, session.Cards.Count); i++)
            await env.Study.SubmitReviewAsync(user, session.SessionId, session.Cards[i].Word.Id, $"ach-{i}", ReviewRating.Good, 1000);
        await env.Study.FinishSessionAsync(user, session.SessionId);
        var badges = await env.AchievementService.EvaluateAsync(user);
        Assert.Contains(badges, b => b.Unlocked);
        Assert.Contains(badges, b => b.Unlocked && b.Title.Contains("打卡"));
    }
}

// ===================== AI 降级 / 单飞 / 缓存 / 限流 =====================

public class AiServiceTests
{
    private static readonly string[] WordCardJson =
    {
        "{\"examples\":[{\"scene\":\"职场\",\"en\":\"We must meet the deadline.\",\"cn\":\"我们必须赶上截止日期。\"}],\"memoryTip\":\"死线记忆法\",\"confusable\":\"与 due 的区别\"}"
    };

    [Fact]
    public async Task Unconfigured_Ai_Falls_Back_To_Templates()
    {
        using var env = await TestEnv.CreateAsync();
        var llm = new CountingLlmProvider();
        var ai = env.CreateAiService(llm);
        var word = (await env.Wordbooks.GetWordsAsync("book_bec_business"))[0];

        var card = await ai.ExplainWordAsync(ProfileService.LocalUserId, word.Id);
        Assert.True(card.Degraded);
        Assert.NotEmpty(card.Examples);
        Assert.Equal(0, llm.Calls);

        var chat = await ai.StartChatStreamAsync(ProfileService.LocalUserId, "每日站会", "中", Array.Empty<LlmMessage>(), "Hello", CancellationToken.None);
        Assert.True(chat.IsFallback);
        var text = new StringBuilder();
        await foreach (var c in chat.Chunks) text.Append(c);
        Assert.NotEmpty(text.ToString());
        Assert.Equal(0, llm.Calls);
    }

    [Fact]
    public async Task Configured_Ai_Uses_SingleFlight_And_Cache()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.SettingsService.SaveAiConfigAsync(user, "https://example.invalid/v1", "sk-test-123456", "test-model", 30000);
        var llm = new CountingLlmProvider { Reply = _ => WordCardJson[0] };
        var ai = env.CreateAiService(llm);
        var word = (await env.Wordbooks.GetWordsAsync("book_bec_business"))[0];

        // 5 个并发相同请求 → 只调用一次上游
        var tasks = Enumerable.Range(0, 5).Select(_ => ai.ExplainWordAsync(user, word.Id)).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.Equal(1, llm.Calls);
        Assert.All(results, r => Assert.False(r.Degraded));

        // 再次请求命中缓存 → 仍然只有一次上游调用
        var cached = await ai.ExplainWordAsync(user, word.Id);
        Assert.True(cached.FromCache);
        Assert.Equal(1, llm.Calls);
        Assert.NotEmpty(cached.Examples);
    }

    [Fact]
    public async Task Upstream_Failure_Degrades_Gracefully()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.SettingsService.SaveAiConfigAsync(user, "https://example.invalid/v1", "sk-test-123456", "test-model", 30000);
        var llm = new FailingLlmProvider();
        var ai = env.CreateAiService(llm);
        var word = (await env.Wordbooks.GetWordsAsync("book_bec_business"))[0];

        var card = await ai.ExplainWordAsync(user, word.Id);
        Assert.True(card.Degraded);
        Assert.NotEmpty(card.Examples);

        var feedback = await ai.CheckWritingAsync(user, "I am work hard every day.", null);
        Assert.True(feedback.Degraded);
        Assert.InRange(feedback.Score, 1, 5);
    }

    [Fact]
    public async Task Settings_Masks_Api_Key_And_Clears_It()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.SettingsService.SaveAiConfigAsync(user, "https://x/v1", "sk-abcdef123456", "m1", 30000);
        var snap = await env.SettingsService.GetSnapshotAsync(user);
        Assert.True(snap.HasApiKey);
        Assert.True(snap.AiConfigured);
        Assert.DoesNotContain("abcdef", snap.MaskedApiKey);
        Assert.EndsWith("3456", snap.MaskedApiKey);
        var stored = await env.Settings.GetAsync(user);
        Assert.DoesNotContain("sk-abcdef123456", stored!.AiApiKeyProtected);

        // null 保持原 Key
        await env.SettingsService.SaveAiConfigAsync(user, "https://x/v2", null, "m2", 30000);
        Assert.True((await env.SettingsService.GetSnapshotAsync(user)).HasApiKey);
        // 空字符串清空 Key
        await env.SettingsService.SaveAiConfigAsync(user, "https://x/v2", "", "m2", 30000);
        var cleared = await env.SettingsService.GetSnapshotAsync(user);
        Assert.False(cleared.HasApiKey);
        Assert.False(cleared.AiConfigured);
    }

    private sealed class FailingLlmProvider : ILlmProvider
    {
        public Task<LlmResponse> CompleteAsync(LlmRequest request, AiConnectionConfig config, CancellationToken ct = default)
            => throw new HttpRequestException("simulated upstream failure");
        public async IAsyncEnumerable<string> StreamAsync(LlmRequest request, AiConnectionConfig config, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            throw new HttpRequestException("simulated upstream failure");
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }
    }
}

// ===================== 雅思专项训练：听写 / 例句填空 / 同义替换 =====================

public class IeltsPracticeTests
{
    [Fact]
    public async Task Dictation_Session_Builds_Spelling_Cards()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");
        var session = await env.Study.CreateSessionAsync(user, 15, StudyMode.Dictation);
        Assert.NotEmpty(session.Cards);
        Assert.All(session.Cards, c =>
        {
            Assert.Equal(StudyMode.Dictation, c.PracticeMode);
            Assert.Equal(c.Word.Spelling, c.PracticeAnswer);
            Assert.NotEmpty(c.PracticePrompt);
        });
    }

    [Fact]
    public async Task Cloze_Session_Uses_Whole_Word_Blanks()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");
        var session = await env.Study.CreateSessionAsync(user, 30, StudyMode.Cloze);
        Assert.NotEmpty(session.Cards);
        Assert.All(session.Cards, c =>
        {
            Assert.Equal(StudyMode.Cloze, c.PracticeMode);
            Assert.Contains("____", c.PracticePrompt);
            Assert.DoesNotContain("____ing", c.PracticePrompt, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task Synonym_Session_Provides_Four_Distinct_Options_With_Valid_Answer()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_ielts_listening_179");
        var session = await env.Study.CreateSessionAsync(user, 30, StudyMode.Synonym);
        Assert.NotEmpty(session.Cards);
        Assert.All(session.Cards, c =>
        {
            Assert.Equal(StudyMode.Synonym, c.PracticeMode);
            Assert.Equal(4, c.PracticeOptions.Count);
            Assert.Equal(4, c.PracticeOptions.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.InRange(c.PracticeAnswerIndex, 0, 3);
            Assert.Equal(c.PracticeAnswer, c.PracticeOptions[c.PracticeAnswerIndex], ignoreCase: true);
        });
    }

    [Fact]
    public void BuildClozePrompt_Respects_Word_Boundaries()
    {
        var exact = new Word { Spelling = "adjust", ExampleEn = "Students must adjust their study plan." };
        Assert.Equal("Students must ____ their study plan.", StudyService.BuildClozePrompt(exact));

        var inflected = new Word { Spelling = "adjust", ExampleEn = "She is adjusting to campus life." };
        Assert.Null(StudyService.BuildClozePrompt(inflected));

        var caseInsensitive = new Word { Spelling = "carbon", ExampleEn = "Carbon emissions keep rising." };
        Assert.Equal("____ emissions keep rising.", StudyService.BuildClozePrompt(caseInsensitive));

        var shortWord = new Word { Spelling = "a", ExampleEn = "This is a long example sentence." };
        Assert.Null(StudyService.BuildClozePrompt(shortWord));
    }

    [Fact]
    public void SplitSynonyms_Handles_Separators_And_Deduplicates()
    {
        var syns = StudyService.SplitSynonyms(" crucial / vital ; 关键；essential | Crucial ");
        Assert.Equal(new[] { "crucial", "vital", "关键", "essential" }, syns);
        Assert.Empty(StudyService.SplitSynonyms("   "));
        Assert.Empty(StudyService.SplitSynonyms(null));
    }

    [Fact]
    public void AnswersMatch_Ignores_Case_Whitespace_And_Punctuation()
    {
        Assert.True(StudyService.AnswersMatch("fresh water", "  Fresh   Water. "));
        Assert.True(StudyService.AnswersMatch("deadline", "DEADLINE"));
        Assert.False(StudyService.AnswersMatch("deadline", "dead lines"));
        Assert.False(StudyService.AnswersMatch("", ""));
    }
}

// ===================== 划词查词：基础词典 / 词形还原 / AI 兜底 =====================

public class LookupServiceTests
{
    [Fact]
    public async Task Basic_Dictionary_Loads_With_Common_Words()
    {
        using var env = await TestEnv.CreateAsync();
        Assert.True(env.Dictionary.Count >= 14000);
        var hello = env.Dictionary.LookupExact("hello");
        Assert.NotNull(hello);
        Assert.Contains("喂", hello!.MeaningCn);
        Assert.Equal("interj.", hello.PartOfSpeech);
        Assert.Equal("hello", env.Dictionary.Lookup("HELLO")?.Entry.Word);
    }

    [Fact]
    public async Task Lookup_Prefers_Rich_Wordbook_Entry()
    {
        using var env = await TestEnv.CreateAsync();
        var result = await env.Lookup.LookupAsync("atmosphere");
        Assert.True(result.Found);
        Assert.Equal("atmosphere", result.Word);
        Assert.Contains("大气", result.MeaningCn);
        Assert.NotEmpty(result.ExampleEn);
        Assert.Contains("词书", result.Source);
        Assert.False(result.FromInflection);
    }

    [Fact]
    public async Task Lookup_Falls_Back_To_Basic_Dictionary()
    {
        using var env = await TestEnv.CreateAsync();
        var result = await env.Lookup.LookupAsync("hello");
        Assert.True(result.Found);
        Assert.Equal("hello", result.Word);
        Assert.Contains("喂", result.MeaningCn);
        Assert.Equal("基础词典", result.Source);
    }

    [Theory]
    [InlineData("governments", "government")]
    [InlineData("studied", "study")]
    [InlineData("went", "go")]
    [InlineData("stopping", "stop")]
    [InlineData("studying", "study")]
    public async Task Lookup_Restores_Inflected_Forms_To_Base_Word(string selected, string expectedBase)
    {
        using var env = await TestEnv.CreateAsync();
        var result = await env.Lookup.LookupAsync(selected);
        Assert.True(result.Found);
        Assert.Equal(expectedBase, result.Word);
        Assert.True(result.FromInflection);
    }

    [Fact]
    public async Task Lookup_Not_Found_Returns_Suggestions()
    {
        using var env = await TestEnv.CreateAsync();
        var result = await env.Lookup.LookupAsync("comput");
        Assert.False(result.Found);
        Assert.Contains(result.Suggestions, s => s.Word.Equals("computer", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Lookup_Normalizes_Punctuation_And_Possessive()
    {
        using var env = await TestEnv.CreateAsync();
        var result = await env.Lookup.LookupAsync("  (Students') ");
        Assert.True(result.Found);
        Assert.Equal("student", result.Word);
    }

    [Fact]
    public async Task Ai_Definition_Uses_Cache_And_Degrades_When_Unconfigured()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        const string definitionJson =
            "{\"word\":\"serendipity\",\"phonetic\":\"/ˌserənˈdɪpəti/\",\"partOfSpeech\":\"n.\",\"meaning\":\"意外发现美好事物的运气\",\"exampleEn\":\"Finding this cafe was pure serendipity.\",\"exampleCn\":\"发现这家咖啡馆纯属意外之喜。\"}";

        var llm = new CountingLlmProvider { Reply = _ => definitionJson };
        var ai = env.CreateAiService(llm);

        var degraded = await ai.DefineAsync(user, "serendipity");
        Assert.True(degraded.Degraded);
        Assert.Equal(0, llm.Calls);

        await env.SettingsService.SaveAiConfigAsync(user, "https://example.invalid/v1", "sk-test-123456", "test-model", 30000);
        var first = await ai.DefineAsync(user, "serendipity");
        Assert.False(first.Degraded);
        Assert.False(first.FromCache);
        Assert.Equal("serendipity", first.Word);
        Assert.Contains("运气", first.MeaningCn);
        Assert.Equal(1, llm.Calls);

        var cached = await ai.DefineAsync(user, "Serendipity");
        Assert.True(cached.FromCache);
        Assert.Equal(1, llm.Calls);
    }

    [Fact]
    public void Selection_Extractor_And_Lemma_Candidates_Handle_Common_Cases()
    {
        Assert.Equal("Hello", SelectionWordExtractor.ExtractWordAt("Hello, world!", 1));
        Assert.Equal("Hello", SelectionWordExtractor.ExtractWordAt("Hello, world!", 5));
        Assert.Equal("world", SelectionWordExtractor.ExtractWordAt("Hello, world!", 8));
        Assert.Equal("", SelectionWordExtractor.ExtractWordAt("  !!", 1));

        Assert.Equal("studied", SelectionWordExtractor.NormalizeSelection(" (studied). "));
        Assert.Equal("student", SelectionWordExtractor.NormalizeSelection("student's"));
        Assert.Equal("students", SelectionWordExtractor.NormalizeSelection("students'"));
        Assert.Equal("well-known", SelectionWordExtractor.NormalizeSelection("“well-known”"));

        Assert.Contains("run", SelectionWordExtractor.LemmaCandidates("running"));
        Assert.Contains("stop", SelectionWordExtractor.LemmaCandidates("stopped"));
        Assert.Contains("study", SelectionWordExtractor.LemmaCandidates("studies"));
        Assert.Contains("happy", SelectionWordExtractor.LemmaCandidates("happier"));
        Assert.Contains("make", SelectionWordExtractor.LemmaCandidates("making"));
    }
}

// ===================== 口语跟读评测与排课单测 =====================

public class SpeakingEvaluatorTests
{
    [Fact]
    public void Exact_Sentence_With_High_Confidence_Scores_High()
    {
        var r = SpeakingEvaluator.Evaluate(
            "When a tornado touches the ground, it does a lot of damage.",
            "when a tornado touches the ground it does a lot of damage", 0.92);
        Assert.True(r.Passed);
        Assert.True(r.Score >= 85);
        Assert.Equal(1.0, r.TextSimilarity, 3);
    }

    [Fact]
    public void Exact_Single_Word_Passes_Even_Without_Confidence()
    {
        var r = SpeakingEvaluator.Evaluate("tornado", "Tornado.", 0);
        Assert.True(r.Passed);
        Assert.True(r.Score >= 70);
    }

    [Fact]
    public void Wrong_Word_Does_Not_Pass()
    {
        var r = SpeakingEvaluator.Evaluate("tornado", "tomato", 0.8);
        Assert.False(r.Passed);
        Assert.True(r.Score < 70);
    }

    [Fact]
    public void Empty_Recognition_Fails_With_Hint()
    {
        var r = SpeakingEvaluator.Evaluate("tornado", "", 0);
        Assert.False(r.Passed);
        Assert.Equal(0, r.Score);
        Assert.Contains("没有听清", r.Feedback);
    }

    [Fact]
    public void Partial_Sentence_Still_Passes_When_Close()
    {
        var r = SpeakingEvaluator.Evaluate(
            "The quick brown fox jumps over the lazy dog",
            "the quick brown fox jumps over the lazy", 0.8);
        Assert.True(r.Passed);
    }
}

public class SpeakingPracticeTests
{
    [Fact]
    public void Speaking_Similarity_Matches_Evaluator_Scoring()
    {
        Assert.Equal(1.0, SpeakingEvaluator.Similarity(
            "When a tornado touches the ground, it does a lot of damage.",
            "when a tornado touches the ground it does a lot of damage"), 3);
        Assert.True(SpeakingEvaluator.Similarity("tornado", "tomato") < 0.85);
    }

    [Fact]
    public async Task Recognition_Service_Reports_Status_And_Degrades_Without_English_Engine()
    {
        var svc = new SapiSpeechRecognitionService();
        Assert.False(string.IsNullOrWhiteSpace(svc.StatusDescription));
        if (!svc.IsEnglishAvailable)
        {
            var r = await svc.RecognizeAsync("tornado", TimeSpan.FromMilliseconds(100));
            Assert.False(r.Available);
            Assert.False(r.Success);
            Assert.False(string.IsNullOrWhiteSpace(r.Error));
        }
    }

    [Fact]
    public async Task Speaking_Practice_Cards_Use_Example_Sentence_Or_Word_Fallback()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");

        var session = await env.Study.CreateSessionAsync(user, 15, StudyMode.Speaking);
        Assert.NotEmpty(session.Cards);
        Assert.All(session.Cards, c =>
        {
            Assert.Equal(StudyMode.Speaking, c.PracticeMode);
            Assert.False(string.IsNullOrWhiteSpace(c.PracticeAnswer));
            Assert.Equal(c.PracticePrompt, c.PracticeAnswer);
            var sentence = (c.Word.ExampleEn ?? "").Trim();
            Assert.Equal(sentence.Length > 0 ? sentence : c.Word.Spelling, c.PracticeAnswer);
        });
    }
}

public class SoundFeedbackTests
{
    [Fact]
    public void Chime_Service_Generates_Three_Valid_Wav_Files()
    {
        using var svc = new ChimeSoundFeedbackService();
        Assert.True(svc.IsAvailable);
        var dir = Path.Combine(Path.GetTempPath(), "shiyu-sfx", Environment.ProcessId.ToString());
        foreach (var name in new[] { "correct.wav", "wrong.wav", "complete.wav" })
        {
            var path = Path.Combine(dir, name);
            Assert.True(File.Exists(path), name + " should exist");
            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 44);
            Assert.Equal((byte)'R', bytes[0]);
            Assert.Equal((byte)'I', bytes[1]);
            Assert.Equal((byte)'F', bytes[2]);
            Assert.Equal((byte)'F', bytes[3]);
        }
    }

    [Fact]
    public async Task Settings_RoundTrip_Sound_Switch()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.SettingsService.SaveSoundEnabledAsync(user, false);
        var snapshot = await env.SettingsService.GetSnapshotAsync(user);
        Assert.False(snapshot.Settings.SoundEnabled);
        await env.SettingsService.SaveSoundEnabledAsync(user, true);
        Assert.True((await env.SettingsService.GetSnapshotAsync(user)).Settings.SoundEnabled);
    }
}

// ===================== 评审缺陷回归测试 =====================

public class ReviewRegressionTests
{
    [Fact]
    public void Csv_First_Data_Row_Containing_Word_Is_Not_Treated_As_Header()
    {
        var csv = "password,/ˈpɑːswɜːd/,n.,密码,Enter the password.,输入密码。,\n" +
                  "apple,/ˈæpl/,n.,苹果,,,\n";
        var (words, errors) = WordImportParser.Parse("words.csv", csv);
        Assert.Empty(errors);
        Assert.Equal(2, words.Count);
        Assert.Equal("password", words[0].Spelling);
    }

    [Fact]
    public void Lemma_Candidates_Prefer_Dropping_S_Before_Over_Trimming_Es()
    {
        var notes = SelectionWordExtractor.LemmaCandidates("notes");
        Assert.Equal("note", notes[0]);
        Assert.DoesNotContain("not", notes);

        var cares = SelectionWordExtractor.LemmaCandidates("cares");
        Assert.Equal("care", cares[0]);
        Assert.DoesNotContain("car", cares);

        Assert.Contains("bus", SelectionWordExtractor.LemmaCandidates("buses"));
        Assert.Contains("watch", SelectionWordExtractor.LemmaCandidates("watches"));
    }

    [Fact]
    public async Task Import_Into_Builtin_Book_Is_Rejected()
    {
        using var env = await TestEnv.CreateAsync();
        var csv = "单词,音标,词性,中文释义\nalign,/əˈlaɪn/,v.,对齐\n";
        var result = await env.Wordbooks.ImportAsync(ProfileService.LocalUserId, "book_bec_business", "words.csv", csv);
        Assert.Equal(0, result.Added);
        Assert.True(result.Failed > 0);
        Assert.Contains("内置词书", result.Errors[0]);
    }

    [Fact]
    public async Task Abandoned_Quick_Session_Does_Not_Unlock_Quick_Achievement()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");

        var partial = await env.Study.CreateSessionAsync(user, 5, StudyMode.Quick);
        Assert.True(partial.Cards.Count > 1);
        await env.Study.SubmitReviewAsync(user, partial.SessionId, partial.Cards[0].Word.Id, "quick-partial", ReviewRating.Good, 1000);
        await env.Study.FinishSessionAsync(user, partial.SessionId);
        Assert.Equal(SessionStatus.Abandoned, (await env.StudyRepo.GetSessionAsync(partial.SessionId))!.Status);
        Assert.DoesNotContain(await env.AchievementService.EvaluateAsync(user), b => b.Id == "quick_5" && b.Unlocked);

        // 完成计划内全部卡片后才标记 Completed 并解锁极速复习徽章
        var full = await env.Study.CreateSessionAsync(user, 5, StudyMode.Quick);
        for (var i = 0; i < full.Cards.Count; i++)
            await env.Study.SubmitReviewAsync(user, full.SessionId, full.Cards[i].Word.Id, $"quick-full-{i}", ReviewRating.Good, 1000);
        await env.Study.FinishSessionAsync(user, full.SessionId);
        Assert.Equal(SessionStatus.Completed, (await env.StudyRepo.GetSessionAsync(full.SessionId))!.Status);
        Assert.Contains(await env.AchievementService.EvaluateAsync(user), b => b.Id == "quick_5" && b.Unlocked);
    }

    [Fact]
    public async Task Data_Import_Skips_Invalid_Records_And_Reports_Counts()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        var word = (await env.Wordbooks.GetWordsAsync("book_bec_business"))[0];
        var path = Path.Combine(env.Dir, "invalid.json");
        await File.WriteAllTextAsync(path,
            "{\"SchemaVersion\":1,\"States\":[{\"WordId\":\"x\",\"State\":99},{\"WordId\":\"w_missing\",\"State\":1}," +
            $"{{\"WordId\":\"{word.Id}\",\"State\":1,\"EaseFactor\":2.5,\"IntervalDays\":1}}]," +
            "\"Logs\":[{\"Id\":\"l1\",\"WordId\":\"w_missing\",\"Rating\":9,\"PrevState\":0,\"NextState\":1}]}");
        var result = await env.Data.ImportAsync(user, path);
        Assert.True(result.Success, result.Error);
        Assert.Contains("学习状态 1 条", result.Value);
        Assert.Contains("跳过 2 条", result.Value);
        Assert.Contains("状态", result.Value);
        // 前一条外键失败后，同一事务内的后续有效记录仍应导入成功
        var state = await env.StudyRepo.GetStateAsync(user, word.Id);
        Assert.NotNull(state);
        Assert.Equal(WordState.Learning, state!.State);
    }

    [Fact]
    public async Task Complete_Onboarding_Enrolls_Books_And_Saves_Settings()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Profiles.CompleteOnboardingAsync(user, new[] { "book_bec_business" }, 100, "高");
        Assert.True(await env.Profiles.HasOnboardedAsync(user));
        Assert.Contains("book_bec_business", await env.Books.GetEnrolledBookIdsAsync(user));
        var settings = await env.SettingsService.GetAsync(user);
        Assert.Equal(100, settings.DailyWords);
        Assert.Equal("高", settings.Level);
    }

    [Fact]
    public async Task Weekly_Accuracy_Counts_Hard_As_Correct()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.Wordbooks.EnrollAsync(user, "book_bec_business");
        var session = await env.Study.CreateSessionAsync(user, 15, StudyMode.Standard);
        await env.Study.SubmitReviewAsync(user, session.SessionId, session.Cards[0].Word.Id, "acc-1", ReviewRating.Good, 1000);
        await env.Study.SubmitReviewAsync(user, session.SessionId, session.Cards[1].Word.Id, "acc-2", ReviewRating.Hard, 1000);
        await env.Study.SubmitReviewAsync(user, session.SessionId, session.Cards[2].Word.Id, "acc-3", ReviewRating.Again, 1000);
        var overview = await env.Stats.GetOverviewAsync(user);
        Assert.Equal(66.7, overview.WeeklyReport.Accuracy, 1);
    }

    [Fact]
    public async Task Ai_Rate_Limit_Uses_Configured_Option_Value()
    {
        using var env = await TestEnv.CreateAsync();
        const string user = ProfileService.LocalUserId;
        await env.SettingsService.SaveAiConfigAsync(user, "https://example.invalid/v1", "sk-test-123456", "test-model", 30000);
        var json = "{\"examples\":[{\"scene\":\"职场\",\"en\":\"We must meet the deadline.\",\"cn\":\"必须赶上截止日期。\"}],\"memoryTip\":\"死线\",\"confusable\":\"due 的区别\"}";
        var llm = new CountingLlmProvider { Reply = _ => json };
        var ai = new AiService(llm, new TestConfigResolver(), env.Settings, env.Books, env.Books, env.AiCache, env.StudyRepo, env.Meta, env.Clock, env.Log, new AiOptions(1, 4));
        var words = await env.Wordbooks.GetWordsAsync("book_bec_business");

        var first = await ai.ExplainWordAsync(user, words[0].Id);
        Assert.False(first.Degraded);
        // 配置为 1 次/分钟：第二个不同词应触发本地限流并降级，不再请求上游
        var second = await ai.ExplainWordAsync(user, words[1].Id);
        Assert.True(second.Degraded);
        Assert.Equal(1, llm.Calls);
    }
}

