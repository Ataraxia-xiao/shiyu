using Microsoft.Data.Sqlite;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;
using Shiyu.Infrastructure.Data;
using Shiyu.Infrastructure.Repositories;

namespace Shiyu.Infrastructure.Repositories;

/// <summary>学习队列、评分提交（幂等）、会话、统计查询的 SQLite 实现。</summary>
public sealed class SqliteStudyRepository : IStudyRepository
{
    private readonly SqliteDb _db;
    public SqliteStudyRepository(SqliteDb db) => _db = db;

    private const string WordCols = "w.id, w.spelling, w.phonetic_uk, w.phonetic_us, w.part_of_speech, w.meaning_cn, w.example_en, w.example_cn, w.mnemonic, w.difficulty, w.tags, w.collocation, w.synonyms";

    private const string EnrolledFilter = @"w.id IN (
  SELECT ww.word_id FROM wordbook_words ww JOIN user_wordbook uw ON uw.book_id = ww.book_id WHERE uw.user_id = $u)";

    private const string BookTitleExpr = @"COALESCE((
  SELECT wb.title FROM wordbook_words ww2 JOIN wordbooks wb ON wb.id = ww2.book_id
  WHERE ww2.word_id = w.id ORDER BY wb.is_builtin DESC, wb.created_at LIMIT 1), '')";

    public Task<int> CountDueAsync(string userId, DateTimeOffset now, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT COUNT(*) FROM user_word_state s
WHERE s.user_id = $u AND s.state <> 0 AND s.due_at IS NOT NULL AND s.due_at <= $now
  AND s.word_id IN (
    SELECT ww.word_id FROM wordbook_words ww JOIN user_wordbook uw ON uw.book_id = ww.book_id WHERE uw.user_id = $u)";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$now", DbConvert.Iso(now));
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        }, ct);

    public Task<IReadOnlyList<QueueEntry>> GetDueAsync(string userId, DateTimeOffset now, int limit, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"SELECT {WordCols}, {BookTitleExpr}, s.due_at
FROM user_word_state s JOIN words w ON w.id = s.word_id
WHERE s.user_id = $u AND s.state <> 0 AND s.due_at IS NOT NULL AND s.due_at <= $now AND {EnrolledFilter}
ORDER BY s.due_at ASC LIMIT $limit";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$now", DbConvert.Iso(now));
            cmd.Parameters.AddWithValue("$limit", limit);
            return await ReadQueue(cmd, ct);
        }, ct);

    public Task<int> CountNewAvailableAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"SELECT COUNT(DISTINCT w.id) FROM words w
WHERE {EnrolledFilter} AND NOT EXISTS (SELECT 1 FROM user_word_state s WHERE s.user_id = $u AND s.word_id = w.id)";
            cmd.Parameters.AddWithValue("$u", userId);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        }, ct);

    public Task<IReadOnlyList<QueueEntry>> GetNewAsync(string userId, int limit, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"SELECT {WordCols}, {BookTitleExpr}, NULL
FROM (
  SELECT ww.word_id, MIN(ww.position) AS pos FROM wordbook_words ww
  JOIN user_wordbook uw ON uw.book_id = ww.book_id AND uw.user_id = $u
  GROUP BY ww.word_id
) firsts JOIN words w ON w.id = firsts.word_id
WHERE NOT EXISTS (SELECT 1 FROM user_word_state s WHERE s.user_id = $u AND s.word_id = w.id)
ORDER BY firsts.pos, w.spelling LIMIT $limit";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$limit", limit);
            return await ReadQueue(cmd, ct);
        }, ct);

    private static async Task<IReadOnlyList<QueueEntry>> ReadQueue(SqliteCommand cmd, CancellationToken ct)
    {
        var list = new List<QueueEntry>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var word = SqliteWordbookRepository.ReadWord(r);
            var bookTitle = DbConvert.Str(r, 13);
            list.Add(new QueueEntry(word, null, bookTitle));
        }
        return list;
    }

    public Task<UserWordState?> GetStateAsync(string userId, string wordId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT user_id, word_id, state, ease_factor, interval_days, repetitions, lapses, due_at, last_reviewed_at, first_learned_at, updated_at
FROM user_word_state WHERE user_id = $u AND word_id = $w";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$w", wordId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? ReadState(r) : null;
        }, ct);

    public Task<ReviewLog?> GetLogAsync(string reviewId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, user_id, session_id, word_id, rating, prev_state, next_state, elapsed_ms, created_at FROM review_logs WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", reviewId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? ReadLog(r) : null;
        }, ct);

    public Task<ReviewCommitResult> CommitReviewAsync(ReviewLog log, UserWordState nextState, bool wasNew, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            int inserted;
            await using (var insLog = conn.CreateCommand())
            {
                insLog.Transaction = tx;
                insLog.CommandText = @"INSERT OR IGNORE INTO review_logs(id, user_id, session_id, word_id, rating, prev_state, next_state, elapsed_ms, created_at)
VALUES($id, $u, $s, $w, $r, $p, $n, $e, $t)";
                insLog.Parameters.AddWithValue("$id", log.Id);
                insLog.Parameters.AddWithValue("$u", log.UserId);
                insLog.Parameters.AddWithValue("$s", (object?)log.SessionId ?? DBNull.Value);
                insLog.Parameters.AddWithValue("$w", log.WordId);
                insLog.Parameters.AddWithValue("$r", (int)log.Rating);
                insLog.Parameters.AddWithValue("$p", (int)log.PrevState);
                insLog.Parameters.AddWithValue("$n", (int)log.NextState);
                insLog.Parameters.AddWithValue("$e", log.ElapsedMs);
                insLog.Parameters.AddWithValue("$t", DbConvert.Iso(log.CreatedAt));
                inserted = await insLog.ExecuteNonQueryAsync(ct);
            }

            if (inserted == 0)
            {
                // 并发重复提交：回读首次提交结果（与日志记录保持一致）
                ReviewLog? storedLog = null;
                UserWordState? storedState = null;
                await using (var q = conn.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "SELECT id, user_id, session_id, word_id, rating, prev_state, next_state, elapsed_ms, created_at FROM review_logs WHERE id = $id";
                    q.Parameters.AddWithValue("$id", log.Id);
                    await using var r = await q.ExecuteReaderAsync(ct);
                    if (await r.ReadAsync(ct)) storedLog = ReadLog(r);
                }
                var storedUserId = storedLog?.UserId ?? log.UserId;
                var storedWordId = storedLog?.WordId ?? log.WordId;
                await using (var qs = conn.CreateCommand())
                {
                    qs.Transaction = tx;
                    qs.CommandText = @"SELECT user_id, word_id, state, ease_factor, interval_days, repetitions, lapses, due_at, last_reviewed_at, first_learned_at, updated_at
FROM user_word_state WHERE user_id = $u AND word_id = $w";
                    qs.Parameters.AddWithValue("$u", storedUserId);
                    qs.Parameters.AddWithValue("$w", storedWordId);
                    await using var r = await qs.ExecuteReaderAsync(ct);
                    if (await r.ReadAsync(ct)) storedState = ReadState(r);
                }
                return new ReviewCommitResult(false, storedLog ?? log, storedState);
            }

            await using (var upsert = conn.CreateCommand())
            {
                upsert.Transaction = tx;
                upsert.CommandText = @"INSERT INTO user_word_state(user_id, word_id, state, ease_factor, interval_days, repetitions, lapses, due_at, last_reviewed_at, first_learned_at, updated_at)
VALUES($u, $w, $s, $e, $i, $r, $l, $d, $lr, $fl, $up)
ON CONFLICT(user_id, word_id) DO UPDATE SET
  state = excluded.state, ease_factor = excluded.ease_factor, interval_days = excluded.interval_days,
  repetitions = excluded.repetitions, lapses = excluded.lapses, due_at = excluded.due_at,
  last_reviewed_at = excluded.last_reviewed_at, first_learned_at = excluded.first_learned_at, updated_at = excluded.updated_at";
                upsert.Parameters.AddWithValue("$u", nextState.UserId);
                upsert.Parameters.AddWithValue("$w", nextState.WordId);
                upsert.Parameters.AddWithValue("$s", (int)nextState.State);
                upsert.Parameters.AddWithValue("$e", nextState.EaseFactor);
                upsert.Parameters.AddWithValue("$i", nextState.IntervalDays);
                upsert.Parameters.AddWithValue("$r", nextState.Repetitions);
                upsert.Parameters.AddWithValue("$l", nextState.Lapses);
                upsert.Parameters.AddWithValue("$d", (object?)DbConvert.Iso(nextState.DueAt) ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$lr", (object?)DbConvert.Iso(nextState.LastReviewedAt) ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$fl", (object?)DbConvert.Iso(nextState.FirstLearnedAt) ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$up", DbConvert.Iso(nextState.UpdatedAt));
                await upsert.ExecuteNonQueryAsync(ct);
            }

            if (!string.IsNullOrEmpty(log.SessionId))
            {
                await using var s = conn.CreateCommand();
                s.Transaction = tx;
                s.CommandText = @"UPDATE study_sessions SET
  reviewed_count = reviewed_count + 1,
  again_count = again_count + $again,
  new_count = new_count + $isNew
WHERE id = $id AND user_id = $u";
                s.Parameters.AddWithValue("$again", log.Rating == ReviewRating.Again ? 1 : 0);
                s.Parameters.AddWithValue("$isNew", wasNew ? 1 : 0);
                s.Parameters.AddWithValue("$id", log.SessionId);
                s.Parameters.AddWithValue("$u", log.UserId);
                await s.ExecuteNonQueryAsync(ct);
            }

            return new ReviewCommitResult(true, log, nextState);
        }, ct);

    public Task<bool> HasCompletedQuickSessionAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM study_sessions WHERE user_id = $u AND mode = 1 AND status = 1";
            cmd.Parameters.AddWithValue("$u", userId);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
        }, ct);

    public Task<IReadOnlyList<UserWordState>> GetAllStatesAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT user_id, word_id, state, ease_factor, interval_days, repetitions, lapses, due_at, last_reviewed_at, first_learned_at, updated_at
FROM user_word_state WHERE user_id = $u";
            cmd.Parameters.AddWithValue("$u", userId);
            var list = new List<UserWordState>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(ReadState(r));
            return (IReadOnlyList<UserWordState>)list;
        }, ct);

    public Task<IReadOnlyList<ReviewLog>> GetAllLogsAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, user_id, session_id, word_id, rating, prev_state, next_state, elapsed_ms, created_at FROM review_logs WHERE user_id = $u ORDER BY created_at";
            cmd.Parameters.AddWithValue("$u", userId);
            var list = new List<ReviewLog>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(ReadLog(r));
            return (IReadOnlyList<ReviewLog>)list;
        }, ct);

    public Task ResetProgressAsync(string userId, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            foreach (var table in new[] { "user_word_state", "review_logs", "study_sessions" })
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"DELETE FROM {table} WHERE user_id = $u";
                cmd.Parameters.AddWithValue("$u", userId);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }, ct);

    public Task ImportStateAsync(UserWordState state, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT OR REPLACE INTO user_word_state(user_id, word_id, state, ease_factor, interval_days, repetitions, lapses, due_at, last_reviewed_at, first_learned_at, updated_at)
VALUES($u, $w, $s, $e, $i, $r, $l, $d, $lr, $fl, $up)";
            cmd.Parameters.AddWithValue("$u", state.UserId);
            cmd.Parameters.AddWithValue("$w", state.WordId);
            cmd.Parameters.AddWithValue("$s", (int)state.State);
            cmd.Parameters.AddWithValue("$e", state.EaseFactor);
            cmd.Parameters.AddWithValue("$i", state.IntervalDays);
            cmd.Parameters.AddWithValue("$r", state.Repetitions);
            cmd.Parameters.AddWithValue("$l", state.Lapses);
            cmd.Parameters.AddWithValue("$d", (object?)DbConvert.Iso(state.DueAt) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$lr", (object?)DbConvert.Iso(state.LastReviewedAt) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$fl", (object?)DbConvert.Iso(state.FirstLearnedAt) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$up", DbConvert.Iso(state.UpdatedAt));
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task<bool> ImportLogAsync(ReviewLog log, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT OR IGNORE INTO review_logs(id, user_id, session_id, word_id, rating, prev_state, next_state, elapsed_ms, created_at)
VALUES($id, $u, NULL, $w, $r, $p, $n, $e, $t)";
            cmd.Parameters.AddWithValue("$id", log.Id);
            cmd.Parameters.AddWithValue("$u", log.UserId);
            cmd.Parameters.AddWithValue("$w", log.WordId);
            cmd.Parameters.AddWithValue("$r", (int)log.Rating);
            cmd.Parameters.AddWithValue("$p", (int)log.PrevState);
            cmd.Parameters.AddWithValue("$n", (int)log.NextState);
            cmd.Parameters.AddWithValue("$e", log.ElapsedMs);
            cmd.Parameters.AddWithValue("$t", DbConvert.Iso(log.CreatedAt));
            return await cmd.ExecuteNonQueryAsync(ct) > 0;
        }, ct);

    public Task<ImportBatchResult> ImportBatchAsync(IReadOnlyList<UserWordState> states, IReadOnlyList<ReviewLog> logs, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            int statesImported = 0, statesSkipped = 0, logsImported = 0, logsSkipped = 0;
            string? firstError = null;

            if (states.Count > 0)
            {
                await using var stateCmd = conn.CreateCommand();
                stateCmd.Transaction = tx;
                stateCmd.CommandText = @"INSERT OR REPLACE INTO user_word_state(user_id, word_id, state, ease_factor, interval_days, repetitions, lapses, due_at, last_reviewed_at, first_learned_at, updated_at)
VALUES($u, $w, $s, $e, $i, $r, $l, $d, $lr, $fl, $up)";
                foreach (var (name, type) in new[]
                         {
                             ("$u", SqliteType.Text), ("$w", SqliteType.Text), ("$s", SqliteType.Integer), ("$e", SqliteType.Real),
                             ("$i", SqliteType.Integer), ("$r", SqliteType.Integer), ("$l", SqliteType.Integer),
                             ("$d", SqliteType.Text), ("$lr", SqliteType.Text), ("$fl", SqliteType.Text), ("$up", SqliteType.Text),
                         })
                    stateCmd.Parameters.Add(name, type);
                foreach (var state in states)
                {
                    stateCmd.Parameters["$u"].Value = state.UserId;
                    stateCmd.Parameters["$w"].Value = state.WordId;
                    stateCmd.Parameters["$s"].Value = (int)state.State;
                    stateCmd.Parameters["$e"].Value = state.EaseFactor;
                    stateCmd.Parameters["$i"].Value = state.IntervalDays;
                    stateCmd.Parameters["$r"].Value = state.Repetitions;
                    stateCmd.Parameters["$l"].Value = state.Lapses;
                    stateCmd.Parameters["$d"].Value = (object?)DbConvert.Iso(state.DueAt) ?? DBNull.Value;
                    stateCmd.Parameters["$lr"].Value = (object?)DbConvert.Iso(state.LastReviewedAt) ?? DBNull.Value;
                    stateCmd.Parameters["$fl"].Value = (object?)DbConvert.Iso(state.FirstLearnedAt) ?? DBNull.Value;
                    stateCmd.Parameters["$up"].Value = DbConvert.Iso(state.UpdatedAt);
                    try { await stateCmd.ExecuteNonQueryAsync(ct); statesImported++; }
                    catch (Exception ex) { statesSkipped++; firstError ??= $"状态 {state.WordId}: {ex.Message}"; }
                }
            }

            if (logs.Count > 0)
            {
                await using var logCmd = conn.CreateCommand();
                logCmd.Transaction = tx;
                logCmd.CommandText = @"INSERT OR IGNORE INTO review_logs(id, user_id, session_id, word_id, rating, prev_state, next_state, elapsed_ms, created_at)
VALUES($id, $u, NULL, $w, $r, $p, $n, $e, $t)";
                foreach (var (name, type) in new[]
                         {
                             ("$id", SqliteType.Text), ("$u", SqliteType.Text), ("$w", SqliteType.Text),
                             ("$r", SqliteType.Integer), ("$p", SqliteType.Integer), ("$n", SqliteType.Integer),
                             ("$e", SqliteType.Integer), ("$t", SqliteType.Text),
                         })
                    logCmd.Parameters.Add(name, type);
                foreach (var log in logs)
                {
                    logCmd.Parameters["$id"].Value = log.Id;
                    logCmd.Parameters["$u"].Value = log.UserId;
                    logCmd.Parameters["$w"].Value = log.WordId;
                    logCmd.Parameters["$r"].Value = (int)log.Rating;
                    logCmd.Parameters["$p"].Value = (int)log.PrevState;
                    logCmd.Parameters["$n"].Value = (int)log.NextState;
                    logCmd.Parameters["$e"].Value = log.ElapsedMs;
                    logCmd.Parameters["$t"].Value = DbConvert.Iso(log.CreatedAt);
                    try
                    {
                        if (await logCmd.ExecuteNonQueryAsync(ct) > 0) logsImported++;
                        else logsSkipped++; // 同一幂等键已存在
                    }
                    catch (Exception ex) { logsSkipped++; firstError ??= $"日志 {log.Id}: {ex.Message}"; }
                }
            }

            return new ImportBatchResult(statesImported, statesSkipped, logsImported, logsSkipped, firstError);
        }, ct);

    public Task CreateSessionAsync(StudySession session, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO study_sessions(id, user_id, budget_minutes, mode, status, planned_count, reviewed_count, new_count, again_count, started_at, ended_at)
VALUES($id, $u, $bm, $mode, $status, $pc, 0, 0, 0, $st, NULL)";
            cmd.Parameters.AddWithValue("$id", session.Id);
            cmd.Parameters.AddWithValue("$u", session.UserId);
            cmd.Parameters.AddWithValue("$bm", session.BudgetMinutes);
            cmd.Parameters.AddWithValue("$mode", (int)session.Mode);
            cmd.Parameters.AddWithValue("$status", (int)session.Status);
            cmd.Parameters.AddWithValue("$pc", session.PlannedCount);
            cmd.Parameters.AddWithValue("$st", DbConvert.Iso(session.StartedAt));
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task<StudySession?> GetSessionAsync(string id, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT id, user_id, budget_minutes, mode, status, planned_count, reviewed_count, new_count, again_count, started_at, ended_at
FROM study_sessions WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;
            return ReadSession(r);
        }, ct);

    public Task FinishSessionAsync(string id, string userId, DateTimeOffset endedAt, CancellationToken ct = default)
        => SetSessionStatusAsync(id, userId, SessionStatus.Completed, endedAt, ct);

    public Task AbandonSessionAsync(string id, string userId, DateTimeOffset endedAt, CancellationToken ct = default)
        => SetSessionStatusAsync(id, userId, SessionStatus.Abandoned, endedAt, ct);

    private Task SetSessionStatusAsync(string id, string userId, SessionStatus status, DateTimeOffset endedAt, CancellationToken ct)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            // 只更新属于该用户的会话；重复结束时不覆盖首次 ended_at
            cmd.CommandText = "UPDATE study_sessions SET status = $s, ended_at = COALESCE(ended_at, $t) WHERE id = $id AND user_id = $u";
            cmd.Parameters.AddWithValue("$s", (int)status);
            cmd.Parameters.AddWithValue("$t", DbConvert.Iso(endedAt));
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$u", userId);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task<int> CountReviewsSinceAsync(string userId, DateTimeOffset from, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM review_logs WHERE user_id = $u AND created_at >= $from";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$from", DbConvert.Iso(from));
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        }, ct);

    public Task<IReadOnlyList<ReviewLog>> GetLogsBetweenAsync(string userId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT id, user_id, session_id, word_id, rating, prev_state, next_state, elapsed_ms, created_at
FROM review_logs WHERE user_id = $u AND created_at >= $from AND created_at < $to ORDER BY created_at";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$from", DbConvert.Iso(from));
            cmd.Parameters.AddWithValue("$to", DbConvert.Iso(to));
            var list = new List<ReviewLog>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(ReadLog(r));
            return (IReadOnlyList<ReviewLog>)list;
        }, ct);

    public Task<int> CountReviewsTotalAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM review_logs WHERE user_id = $u";
            cmd.Parameters.AddWithValue("$u", userId);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        }, ct);

    public Task<int> CountCorrectTotalAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM review_logs WHERE user_id = $u AND rating >= 2";
            cmd.Parameters.AddWithValue("$u", userId);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        }, ct);

    public Task<long> SumElapsedMsAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(SUM(elapsed_ms), 0) FROM review_logs WHERE user_id = $u";
            cmd.Parameters.AddWithValue("$u", userId);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        }, ct);

    public Task<IReadOnlyDictionary<WordState, int>> CountStatesAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT state, COUNT(*) FROM user_word_state WHERE user_id = $u GROUP BY state";
            cmd.Parameters.AddWithValue("$u", userId);
            var dict = new Dictionary<WordState, int>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) dict[(WordState)r.GetInt32(0)] = r.GetInt32(1);
            return (IReadOnlyDictionary<WordState, int>)dict;
        }, ct);

    public Task<IReadOnlyList<(DateTimeOffset Day, int Count)>> GetDailyReviewCountsAsync(string userId, DateTimeOffset from, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT created_at FROM review_logs WHERE user_id = $u AND created_at >= $from";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$from", DbConvert.Iso(from));
            var list = new List<DateTimeOffset>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(DbConvert.Parse(r.GetString(0)));
            // 按本地自然日分组（用本地零点对应的 UTC 时刻作为代表值，便于 LocalDay.LocalDate 再取回同一天）
            return (IReadOnlyList<(DateTimeOffset Day, int Count)>)list
                .GroupBy(d => Shiyu.Application.Common.LocalDay.LocalDate(d))
                .Select(g => (Shiyu.Application.Common.LocalDay.StartUtcOf(g.Key), g.Count()))
                .OrderBy(x => x.Item1)
                .ToList();
        }, ct);

    public Task<IReadOnlyList<(DateTimeOffset Day, int Count)>> GetForecastAsync(string userId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT due_at FROM user_word_state s
WHERE s.user_id = $u AND s.state <> 0 AND s.due_at IS NOT NULL AND s.due_at >= $from AND s.due_at < $to
  AND s.word_id IN (
    SELECT ww.word_id FROM wordbook_words ww JOIN user_wordbook uw ON uw.book_id = ww.book_id WHERE uw.user_id = $u)";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$from", DbConvert.Iso(from));
            cmd.Parameters.AddWithValue("$to", DbConvert.Iso(to));
            var list = new List<DateTimeOffset>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(DbConvert.Parse(r.GetString(0)));
            return (IReadOnlyList<(DateTimeOffset Day, int Count)>)list
                .GroupBy(d => Shiyu.Application.Common.LocalDay.LocalDate(d))
                .Select(g => (Shiyu.Application.Common.LocalDay.StartUtcOf(g.Key), g.Count()))
                .OrderBy(x => x.Item1)
                .ToList();
        }, ct);

    public Task<IReadOnlyList<Word>> GetRecentAgainWordsAsync(string userId, int limit, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"SELECT DISTINCT {WordCols} FROM review_logs l JOIN words w ON w.id = l.word_id
WHERE l.user_id = $u AND l.rating = 1 ORDER BY l.created_at DESC LIMIT $limit";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$limit", limit);
            var list = new List<Word>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(SqliteWordbookRepository.ReadWord(r));
            return (IReadOnlyList<Word>)list;
        }, ct);

    private static UserWordState ReadState(SqliteDataReader r) => new()
    {
        UserId = r.GetString(0),
        WordId = r.GetString(1),
        State = (WordState)r.GetInt32(2),
        EaseFactor = r.GetDouble(3),
        IntervalDays = r.GetInt32(4),
        Repetitions = r.GetInt32(5),
        Lapses = r.GetInt32(6),
        DueAt = DbConvert.Date(r, 7),
        LastReviewedAt = DbConvert.Date(r, 8),
        FirstLearnedAt = DbConvert.Date(r, 9),
        UpdatedAt = DbConvert.DateReq(r, 10),
    };

    private static ReviewLog ReadLog(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        UserId = r.GetString(1),
        SessionId = DbConvert.StrNull(r, 2),
        WordId = r.GetString(3),
        Rating = (ReviewRating)r.GetInt32(4),
        PrevState = (WordState)r.GetInt32(5),
        NextState = (WordState)r.GetInt32(6),
        ElapsedMs = r.GetInt32(7),
        CreatedAt = DbConvert.DateReq(r, 8),
    };

    private static StudySession ReadSession(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        UserId = r.GetString(1),
        BudgetMinutes = r.GetInt32(2),
        Mode = (StudyMode)r.GetInt32(3),
        Status = (SessionStatus)r.GetInt32(4),
        PlannedCount = r.GetInt32(5),
        ReviewedCount = r.GetInt32(6),
        NewCount = r.GetInt32(7),
        AgainCount = r.GetInt32(8),
        StartedAt = DbConvert.DateReq(r, 9),
        EndedAt = DbConvert.Date(r, 10),
    };
}
