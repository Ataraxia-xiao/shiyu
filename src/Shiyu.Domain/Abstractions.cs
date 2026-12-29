using Shiyu.Domain.Srs;

namespace Shiyu.Domain.Abstractions;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public interface IAppLogger
{
    void Info(string message);
    void Warn(string message, Exception? ex = null);
    void Error(string message, Exception? ex = null);
}

public interface IUserRepository
{
    Task<User?> GetLocalAsync(CancellationToken ct = default);
    Task<User?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<User?> GetByUsernameAsync(string username, CancellationToken ct = default);
    Task<IReadOnlyList<User>> ListAsync(CancellationToken ct = default);
    Task InsertAsync(User user, CancellationToken ct = default);
}

public interface ISettingsRepository
{
    Task<UserSettings?> GetAsync(string userId, CancellationToken ct = default);
    Task UpsertAsync(UserSettings settings, CancellationToken ct = default);
}

public interface IAppMetaRepository
{
    Task<string?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(string key, string value, CancellationToken ct = default);
    Task DeleteAsync(string key, CancellationToken ct = default);
}

public interface IWordbookRepository
{
    Task<IReadOnlyList<Wordbook>> ListVisibleAsync(string userId, CancellationToken ct = default);
    Task<Wordbook?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<Wordbook?> GetBySlugAsync(string slug, CancellationToken ct = default);
    Task<int> CountWordsAsync(string bookId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, int>> CountWordsPerBookAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Word>> GetWordsAsync(string bookId, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetEnrolledBookIdsAsync(string userId, CancellationToken ct = default);
    Task EnrollAsync(string userId, string bookId, DateTimeOffset now, CancellationToken ct = default);
    Task UnenrollAsync(string userId, string bookId, CancellationToken ct = default);
    Task InsertBookAsync(Wordbook book, CancellationToken ct = default);
    Task<Word> UpsertWordAsync(Word word, CancellationToken ct = default);
    Task AddWordToBookAsync(string bookId, string wordId, int position, CancellationToken ct = default);
    Task<IReadOnlyList<Word>> SearchWordsAsync(string query, int limit, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, int>> CountLearnedPerBookAsync(string userId, CancellationToken ct = default);
}

public interface IWordRepository
{
    Task<Word?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<Word?> GetBySpellingAsync(string spelling, CancellationToken ct = default);
}

public sealed record DictionaryHit(DictionaryEntry Entry, string Query, bool FromInflection);

/// <summary>内置基础词典（内存加载）：查词与推荐近似词。</summary>
public interface IDictionaryStore
{
    int Count { get; }
    DictionaryEntry? LookupExact(string word);
    DictionaryHit? Lookup(string word);
    IReadOnlyList<DictionaryEntry> Suggest(string query, int limit);
}

public sealed record QueueEntry(Word Word, UserWordState? State, string BookTitle);

public interface IStudyRepository
{
    Task<int> CountDueAsync(string userId, DateTimeOffset now, CancellationToken ct = default);
    Task<IReadOnlyList<QueueEntry>> GetDueAsync(string userId, DateTimeOffset now, int limit, CancellationToken ct = default);
    Task<int> CountNewAvailableAsync(string userId, CancellationToken ct = default);
    Task<IReadOnlyList<QueueEntry>> GetNewAsync(string userId, int limit, CancellationToken ct = default);
     Task<UserWordState?> GetStateAsync(string userId, string wordId, CancellationToken ct = default);
     Task<ReviewLog?> GetLogAsync(string reviewId, CancellationToken ct = default);
     Task<ReviewCommitResult> CommitReviewAsync(ReviewLog log, UserWordState nextState, bool wasNew, CancellationToken ct = default);
     Task<bool> HasCompletedQuickSessionAsync(string userId, CancellationToken ct = default);
     Task<IReadOnlyList<UserWordState>> GetAllStatesAsync(string userId, CancellationToken ct = default);
     Task<IReadOnlyList<ReviewLog>> GetAllLogsAsync(string userId, CancellationToken ct = default);
     Task ResetProgressAsync(string userId, CancellationToken ct = default);
    Task ImportStateAsync(UserWordState state, CancellationToken ct = default);
    Task<bool> ImportLogAsync(ReviewLog log, CancellationToken ct = default);
    Task<ImportBatchResult> ImportBatchAsync(IReadOnlyList<UserWordState> states, IReadOnlyList<ReviewLog> logs, CancellationToken ct = default);
    Task CreateSessionAsync(StudySession session, CancellationToken ct = default);
    Task<StudySession?> GetSessionAsync(string id, CancellationToken ct = default);
    Task FinishSessionAsync(string id, string userId, DateTimeOffset endedAt, CancellationToken ct = default);
    Task AbandonSessionAsync(string id, string userId, DateTimeOffset endedAt, CancellationToken ct = default);
    Task<int> CountReviewsSinceAsync(string userId, DateTimeOffset from, CancellationToken ct = default);
    Task<IReadOnlyList<ReviewLog>> GetLogsBetweenAsync(string userId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
    Task<int> CountReviewsTotalAsync(string userId, CancellationToken ct = default);
    Task<int> CountCorrectTotalAsync(string userId, CancellationToken ct = default);
    Task<long> SumElapsedMsAsync(string userId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<WordState, int>> CountStatesAsync(string userId, CancellationToken ct = default);
    Task<IReadOnlyList<(DateTimeOffset Day, int Count)>> GetDailyReviewCountsAsync(string userId, DateTimeOffset from, CancellationToken ct = default);
    Task<IReadOnlyList<(DateTimeOffset Day, int Count)>> GetForecastAsync(string userId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
    Task<IReadOnlyList<Word>> GetRecentAgainWordsAsync(string userId, int limit, CancellationToken ct = default);
}

public sealed record ReviewCommitResult(bool Inserted, ReviewLog StoredLog, UserWordState? StoredState);

public sealed record ImportBatchResult(int StatesImported, int StatesSkipped, int LogsImported, int LogsSkipped, string? FirstError);

public interface IAchievementRepository
{
    Task<IReadOnlyList<string>> GetUnlockedIdsAsync(string userId, CancellationToken ct = default);
    Task<bool> UnlockAsync(string userId, string achievementId, DateTimeOffset now, CancellationToken ct = default);
    Task ClearAsync(string userId, CancellationToken ct = default);
}

public interface IAiCacheRepository
{
    Task<AiCacheEntry?> GetAsync(string key, DateTimeOffset now, CancellationToken ct = default);
    Task SetAsync(AiCacheEntry entry, CancellationToken ct = default);
    Task DeleteByPrefixAsync(string prefix, CancellationToken ct = default);
}

public interface IChatRepository
{
    Task AddAsync(ChatMessage message, CancellationToken ct = default);
    Task<IReadOnlyList<ChatMessage>> GetRecentAsync(string userId, string scene, int limit, CancellationToken ct = default);
    Task<IReadOnlyList<ChatMessage>> GetByUserAsync(string userId, int limit, CancellationToken ct = default);
    Task DeleteByUserAsync(string userId, CancellationToken ct = default);
}

public interface IEventBus
{
    void Publish<T>(T evt) where T : notnull;
    IDisposable Subscribe<T>(Action<T> handler) where T : notnull;
}

public sealed record LlmMessage(string Role, string Content);

public sealed record LlmRequest(IReadOnlyList<LlmMessage> Messages, double Temperature = 0.7, int MaxTokens = 900);

public sealed record LlmResponse(string Content, string Model, bool Degraded, string? Error = null);

public sealed record AiConnectionConfig(string BaseUrl, string ApiKey, string Model, int TimeoutMs)
{
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(BaseUrl) &&
        !string.IsNullOrWhiteSpace(ApiKey) &&
        !string.IsNullOrWhiteSpace(Model);
}

public interface IAiConfigResolver
{
    AiConnectionConfig Resolve(UserSettings settings);
}

public interface ILlmProvider
{
    Task<LlmResponse> CompleteAsync(LlmRequest request, AiConnectionConfig config, CancellationToken ct = default);
    IAsyncEnumerable<string> StreamAsync(LlmRequest request, AiConnectionConfig config, CancellationToken ct = default);
}

public interface ISpeechService
{
    bool IsAvailable { get; }
    /// <summary>发起朗读：再次调用会打断上一次朗读；Task 在语音入队后完成，不等待播放结束（调用方均为 fire-and-forget）。</summary>
    Task SpeakAsync(string text, bool americanAccent, CancellationToken ct = default);
    void Stop();
}

public sealed record SpeechRecognitionResult(
    bool Available, bool Success, string RecognizedText, double Confidence, string? Error);

/// <summary>口语跟读识别：优先使用本机 Windows 英文语音识别；不可用时返回明确原因。</summary>
public interface ISpeechRecognitionService
{
    bool IsEnglishAvailable { get; }
    string StatusDescription { get; }
    Task<SpeechRecognitionResult> RecognizeAsync(string expectedText, TimeSpan timeout, CancellationToken ct = default);
}

/// <summary>答题音效：答对「叮」、答错提示音、一轮完成小旋律。音频不可用时静默降级，不影响主流程。</summary>
public interface ISoundFeedbackService
{
    bool IsAvailable { get; }
    bool Enabled { get; set; }
    void PlayCorrect();
    void PlayWrong();
    void PlayComplete();
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);
}

public interface ISecretProtector
{
    string Protect(string plainText);
    string Unprotect(string protectedValue);
}
