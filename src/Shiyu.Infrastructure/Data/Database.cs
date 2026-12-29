using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shiyu.Domain;

namespace Shiyu.Infrastructure.Data;

/// <summary>SQLite 连接与并发控制：WAL + busy_timeout + 进程内单写锁 + 每次操作短事务。</summary>
public sealed class SqliteDb : IDisposable
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public string DbPath { get; }

    public SqliteDb(string dbPath)
    {
        DbPath = dbPath;
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
        }.ToString();
    }

    public async Task<SqliteConnection> OpenAsync(CancellationToken ct = default)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        // journal_mode 是数据库持久化设置，仅在 InitializeAsync 中设置一次；其余 PRAGMA 是连接级的
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        await cmd.ExecuteNonQueryAsync(ct);
        return conn;
    }

    /// <summary>在写锁内执行一个短事务：串行化写入，避免并发评分/会话写入时 SQLITE_BUSY。</summary>
    public async Task<T> WriteAsync<T>(Func<SqliteConnection, SqliteTransaction, Task<T>> work, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            await using var conn = await OpenAsync(ct);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            var result = await work(conn, tx);
            await tx.CommitAsync(ct);
            return result;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task WriteAsync(Func<SqliteConnection, SqliteTransaction, Task> work, CancellationToken ct = default)
        => await WriteAsync<object?>(async (c, t) => { await work(c, t); return null; }, ct);

    public async Task<T> ReadAsync<T>(Func<SqliteConnection, Task<T>> work, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        return await work(conn);
    }

    public void Dispose() => _writeGate.Dispose();
}

public static class DbConvert
{
    public static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    public static string? Iso(DateTimeOffset? value) => value is null ? null : Iso(value.Value);
    public static DateTimeOffset Parse(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    public static DateTimeOffset? ParseNullable(string? value) => string.IsNullOrEmpty(value) ? null : Parse(value);
    public static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    public static string Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetString(i);
    public static string? StrNull(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    public static DateTimeOffset? Date(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Parse(r.GetString(i));
    public static DateTimeOffset DateReq(SqliteDataReader r, int i) => Parse(r.GetString(i));
}

/// <summary>建表 + 内置词书种子数据（幂等）：自动迁移旧表结构、清理过期内置词书、批量高效写入新词书。</summary>
public sealed class DatabaseInitializer
{
    private readonly SqliteDb _db;

    public DatabaseInitializer(SqliteDb db) => _db = db;

    private const string SeedDataVersion = "2026.12-ielts-bec-v1";
    private static readonly string[] DefaultEnrollBookIds = { "book_ielts_zhenjing", "book_bec_business" };

    private const string Ddl = @"
CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS users (
  id TEXT PRIMARY KEY, username TEXT UNIQUE NULL, password_hash TEXT NULL,
  display_name TEXT NOT NULL, is_local INTEGER NOT NULL, created_at TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS user_settings (
  user_id TEXT PRIMARY KEY, daily_minutes INTEGER NOT NULL, level TEXT NOT NULL, theme TEXT NOT NULL,
  new_words_per_session INTEGER NOT NULL, ai_base_url TEXT NOT NULL, ai_model TEXT NOT NULL,
  ai_api_key_protected TEXT NOT NULL, ai_timeout_ms INTEGER NOT NULL,
  daily_words INTEGER NOT NULL DEFAULT 60, sound_enabled INTEGER NOT NULL DEFAULT 1);
CREATE TABLE IF NOT EXISTS wordbooks (
  id TEXT PRIMARY KEY, slug TEXT UNIQUE NOT NULL, title TEXT NOT NULL, description TEXT NOT NULL,
  level TEXT NOT NULL, tags TEXT NOT NULL, is_builtin INTEGER NOT NULL, owner_user_id TEXT NULL, created_at TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS words (
  id TEXT PRIMARY KEY, spelling TEXT NOT NULL, phonetic_uk TEXT NOT NULL, phonetic_us TEXT NOT NULL,
  part_of_speech TEXT NOT NULL, meaning_cn TEXT NOT NULL, example_en TEXT NOT NULL, example_cn TEXT NOT NULL,
  mnemonic TEXT NOT NULL, collocation TEXT NOT NULL DEFAULT '', synonyms TEXT NOT NULL DEFAULT '',
  difficulty INTEGER NOT NULL, tags TEXT NOT NULL);
CREATE UNIQUE INDEX IF NOT EXISTS idx_words_spelling ON words(spelling COLLATE NOCASE);
CREATE TABLE IF NOT EXISTS wordbook_words (
  book_id TEXT NOT NULL, word_id TEXT NOT NULL, position INTEGER NOT NULL,
  PRIMARY KEY (book_id, word_id),
  FOREIGN KEY (book_id) REFERENCES wordbooks(id) ON DELETE CASCADE,
  FOREIGN KEY (word_id) REFERENCES words(id) ON DELETE CASCADE);
CREATE TABLE IF NOT EXISTS user_wordbook (
  user_id TEXT NOT NULL, book_id TEXT NOT NULL, enrolled_at TEXT NOT NULL,
  PRIMARY KEY (user_id, book_id),
  FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE,
  FOREIGN KEY (book_id) REFERENCES wordbooks(id) ON DELETE CASCADE);
CREATE TABLE IF NOT EXISTS user_word_state (
  user_id TEXT NOT NULL, word_id TEXT NOT NULL, state INTEGER NOT NULL, ease_factor REAL NOT NULL,
  interval_days INTEGER NOT NULL, repetitions INTEGER NOT NULL, lapses INTEGER NOT NULL,
  due_at TEXT NULL, last_reviewed_at TEXT NULL, first_learned_at TEXT NULL, updated_at TEXT NOT NULL,
  PRIMARY KEY (user_id, word_id),
  FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE,
  FOREIGN KEY (word_id) REFERENCES words(id) ON DELETE CASCADE);
CREATE INDEX IF NOT EXISTS idx_state_due ON user_word_state(user_id, due_at);
CREATE TABLE IF NOT EXISTS review_logs (
  id TEXT PRIMARY KEY, user_id TEXT NOT NULL, session_id TEXT NULL, word_id TEXT NOT NULL,
  rating INTEGER NOT NULL, prev_state INTEGER NOT NULL, next_state INTEGER NOT NULL,
  elapsed_ms INTEGER NOT NULL, created_at TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS idx_logs_user_time ON review_logs(user_id, created_at);
CREATE TABLE IF NOT EXISTS study_sessions (
  id TEXT PRIMARY KEY, user_id TEXT NOT NULL, budget_minutes INTEGER NOT NULL, mode INTEGER NOT NULL,
  status INTEGER NOT NULL, planned_count INTEGER NOT NULL, reviewed_count INTEGER NOT NULL,
  new_count INTEGER NOT NULL, again_count INTEGER NOT NULL, started_at TEXT NOT NULL, ended_at TEXT NULL);
CREATE INDEX IF NOT EXISTS idx_sessions_user ON study_sessions(user_id, started_at);
CREATE TABLE IF NOT EXISTS user_achievements (
  user_id TEXT NOT NULL, achievement_id TEXT NOT NULL, unlocked_at TEXT NOT NULL,
  PRIMARY KEY (user_id, achievement_id));
CREATE TABLE IF NOT EXISTS ai_cache (
  cache_key TEXT PRIMARY KEY, feature TEXT NOT NULL, content TEXT NOT NULL,
  model TEXT NOT NULL, created_at TEXT NOT NULL, expires_at TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS chat_messages (
  id TEXT PRIMARY KEY, user_id TEXT NOT NULL, scene TEXT NOT NULL, role TEXT NOT NULL,
  content TEXT NOT NULL, created_at TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS idx_chat_user_time ON chat_messages(user_id, created_at);
";

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using (var conn = await _db.OpenAsync(ct))
        {
            await using (var wal = conn.CreateCommand())
            {
                wal.CommandText = "PRAGMA journal_mode=WAL;";
                await wal.ExecuteNonQueryAsync(ct);
            }
            using var cmd = conn.CreateCommand();
            cmd.CommandText = Ddl;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await EnsureWordColumnsAsync(ct);
        await EnsureUserSettingsColumnsAsync(ct);
        await SeedBuiltinBooksAsync(ct);
    }

    /// <summary>老版本数据库的 words 表没有搭配/同义替换列，启动时按需 ALTER TABLE 迁移。</summary>
    private async Task EnsureWordColumnsAsync(CancellationToken ct)
    {
        await _db.WriteAsync(async (conn, tx) =>
        {
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var info = conn.CreateCommand())
            {
                info.Transaction = tx;
                info.CommandText = "PRAGMA table_info(words)";
                await using var r = await info.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) columns.Add(r.GetString(1));
            }
            foreach (var (name, ddl) in new[]
                     {
                         ("collocation", "ALTER TABLE words ADD COLUMN collocation TEXT NOT NULL DEFAULT ''"),
                         ("synonyms", "ALTER TABLE words ADD COLUMN synonyms TEXT NOT NULL DEFAULT ''"),
                     })
            {
                if (columns.Contains(name)) continue;
                await using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = ddl;
                await alter.ExecuteNonQueryAsync(ct);
            }
        }, ct);
    }

    /// <summary>老版本数据库的 user_settings 表缺少新偏好的列（daily_words / sound_enabled），启动时按需 ALTER TABLE 迁移。</summary>
    private async Task EnsureUserSettingsColumnsAsync(CancellationToken ct)
    {
        await _db.WriteAsync(async (conn, tx) =>
        {
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var info = conn.CreateCommand())
            {
                info.Transaction = tx;
                info.CommandText = "PRAGMA table_info(user_settings)";
                await using var r = await info.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) columns.Add(r.GetString(1));
            }
            foreach (var (name, ddl) in new[]
                     {
                         ("daily_words", "ALTER TABLE user_settings ADD COLUMN daily_words INTEGER NOT NULL DEFAULT 60"),
                         ("sound_enabled", "ALTER TABLE user_settings ADD COLUMN sound_enabled INTEGER NOT NULL DEFAULT 1"),
                     })
            {
                if (columns.Contains(name)) continue;
                await using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = ddl;
                await alter.ExecuteNonQueryAsync(ct);
            }
        }, ct);
    }

    private async Task SeedBuiltinBooksAsync(CancellationToken ct)
    {
        // 版本号一致时直接跳过：不反序列化 3MB+ 种子资源，也不逐词 upsert
        var currentVersion = await _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM meta WHERE key = 'seed_data_version'";
            return await cmd.ExecuteScalarAsync(ct) as string;
        }, ct);
        if (string.Equals(currentVersion, SeedDataVersion, StringComparison.Ordinal)) return;

        var assembly = Assembly.GetExecutingAssembly();
        var resources = assembly.GetManifestResourceNames()
            .Where(n => n.Contains(".Data.Seed.", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        if (resources.Count == 0) return;

        var books = new List<SeedBook>();
        var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        foreach (var resource in resources)
        {
            SeedBook? book;
            await using (var stream = assembly.GetManifestResourceStream(resource))
            {
                if (stream is null) continue;
                book = await JsonSerializer.DeserializeAsync<SeedBook>(stream, jsonOptions, ct);
            }
            if (book is null || string.IsNullOrWhiteSpace(book.Id) || book.Words.Count == 0) continue;
            books.Add(book);
        }
        if (books.Count == 0) return;

        var seedIds = books.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        var now = DbConvert.Iso(DateTimeOffset.UtcNow);

        await _db.WriteAsync(async (conn, tx) =>
        {
            // 1) 清理已下线的旧内置词书（如四六级/程序员等占位词书），保留用户自建词书
            var obsolete = new List<string>();
            await using (var q = conn.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT id FROM wordbooks WHERE is_builtin = 1";
                await using var r = await q.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var id = r.GetString(0);
                    if (!seedIds.Contains(id)) obsolete.Add(id);
                }
            }
            foreach (var id in obsolete)
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM wordbooks WHERE id = $id";
                del.Parameters.AddWithValue("$id", id);
                await del.ExecuteNonQueryAsync(ct);
            }
            if (obsolete.Count > 0)
            {
                // 旧词书删除后，清理不再被任何词书引用的孤立词条（关联学习状态随外键级联清理）
                await using var orphan = conn.CreateCommand();
                orphan.Transaction = tx;
                orphan.CommandText = "DELETE FROM words WHERE id NOT IN (SELECT DISTINCT word_id FROM wordbook_words)";
                await orphan.ExecuteNonQueryAsync(ct);
            }

            // 2) 复用预编译命令批量写入，避免上万词条逐条重建命令
            await using var maxPos = conn.CreateCommand();
            maxPos.Transaction = tx;
            maxPos.CommandText = "SELECT COALESCE(MAX(position), 0) FROM wordbook_words WHERE book_id = $b";
            maxPos.Parameters.Add("$b", SqliteType.Text);

            await using var insBook = conn.CreateCommand();
            insBook.Transaction = tx;
            insBook.CommandText = @"INSERT INTO wordbooks(id, slug, title, description, level, tags, is_builtin, owner_user_id, created_at)
VALUES($id, $slug, $title, $desc, $level, $tags, 1, NULL, $created)
ON CONFLICT(id) DO UPDATE SET
  slug = excluded.slug, title = excluded.title, description = excluded.description,
  level = excluded.level, tags = excluded.tags";
            insBook.Parameters.Add("$id", SqliteType.Text);
            insBook.Parameters.Add("$slug", SqliteType.Text);
            insBook.Parameters.Add("$title", SqliteType.Text);
            insBook.Parameters.Add("$desc", SqliteType.Text);
            insBook.Parameters.Add("$level", SqliteType.Text);
            insBook.Parameters.Add("$tags", SqliteType.Text);
            insBook.Parameters.Add("$created", SqliteType.Text);

            await using var insWord = conn.CreateCommand();
            insWord.Transaction = tx;
            insWord.CommandText = @"INSERT INTO words(id, spelling, phonetic_uk, phonetic_us, part_of_speech, meaning_cn, example_en, example_cn, mnemonic, difficulty, tags, collocation, synonyms)
VALUES($id, $spelling, $puk, $pus, $pos, $meaning, $en, $cn, $mn, $diff, $tags, $col, $syn)
ON CONFLICT(spelling) DO UPDATE SET
  phonetic_uk = CASE WHEN words.phonetic_uk = '' THEN excluded.phonetic_uk ELSE words.phonetic_uk END,
  phonetic_us = CASE WHEN words.phonetic_us = '' THEN excluded.phonetic_us ELSE words.phonetic_us END,
  meaning_cn = CASE WHEN words.meaning_cn = '' THEN excluded.meaning_cn ELSE words.meaning_cn END,
  example_en = CASE WHEN words.example_en = '' THEN excluded.example_en ELSE words.example_en END,
  example_cn = CASE WHEN words.example_cn = '' THEN excluded.example_cn ELSE words.example_cn END,
  mnemonic = CASE WHEN words.mnemonic = '' THEN excluded.mnemonic ELSE words.mnemonic END,
  collocation = CASE WHEN words.collocation = '' THEN excluded.collocation ELSE words.collocation END,
  synonyms = CASE WHEN words.synonyms = '' THEN excluded.synonyms ELSE words.synonyms END
RETURNING id";
            foreach (var p in new[] { "$id", "$spelling", "$puk", "$pus", "$pos", "$meaning", "$en", "$cn", "$mn", "$diff", "$tags", "$col", "$syn" })
                insWord.Parameters.Add(p, SqliteType.Text);

            await using var insLink = conn.CreateCommand();
            insLink.Transaction = tx;
            insLink.CommandText = "INSERT OR IGNORE INTO wordbook_words(book_id, word_id, position) VALUES($b, $w, $p)";
            insLink.Parameters.Add("$b", SqliteType.Text);
            insLink.Parameters.Add("$w", SqliteType.Text);
            insLink.Parameters.Add("$p", SqliteType.Integer);

            foreach (var book in books)
            {
                insBook.Parameters["$id"].Value = book.Id;
                insBook.Parameters["$slug"].Value = book.Slug;
                insBook.Parameters["$title"].Value = book.Title;
                insBook.Parameters["$desc"].Value = book.Description ?? "";
                insBook.Parameters["$level"].Value = book.Level ?? "";
                insBook.Parameters["$tags"].Value = book.Tags ?? "";
                insBook.Parameters["$created"].Value = now;
                await insBook.ExecuteNonQueryAsync(ct);

                maxPos.Parameters["$b"].Value = book.Id;
                var pos = Convert.ToInt32(await maxPos.ExecuteScalarAsync(ct));
                foreach (var w in book.Words)
                {
                    var spelling = (w.Spelling ?? "").Trim();
                    if (spelling.Length == 0) continue;
                    pos++;
                    var fallbackId = WordId(spelling);
                    insWord.Parameters["$id"].Value = fallbackId;
                    insWord.Parameters["$spelling"].Value = spelling;
                    insWord.Parameters["$puk"].Value = w.PhoneticUk ?? w.Phonetic ?? "";
                    insWord.Parameters["$pus"].Value = w.PhoneticUs ?? w.Phonetic ?? "";
                    insWord.Parameters["$pos"].Value = w.PartOfSpeech ?? "";
                    insWord.Parameters["$meaning"].Value = w.MeaningCn ?? "";
                    insWord.Parameters["$en"].Value = w.ExampleEn ?? "";
                    insWord.Parameters["$cn"].Value = w.ExampleCn ?? "";
                    insWord.Parameters["$mn"].Value = w.Mnemonic ?? "";
                    insWord.Parameters["$diff"].Value = w.Difficulty <= 0 ? 2 : Math.Clamp(w.Difficulty, 1, 5);
                    insWord.Parameters["$tags"].Value = w.Tags ?? "";
                    insWord.Parameters["$col"].Value = w.Collocation ?? "";
                    insWord.Parameters["$syn"].Value = w.Synonyms ?? "";

                    // 若该拼写已存在于其他词书/自定义词库，RETURNING 返回真实 id，避免外键错位
                    var actualId = Convert.ToString(await insWord.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
                    if (string.IsNullOrEmpty(actualId)) actualId = fallbackId;

                    insLink.Parameters["$b"].Value = book.Id;
                    insLink.Parameters["$w"].Value = actualId;
                    insLink.Parameters["$p"].Value = pos;
                    await insLink.ExecuteNonQueryAsync(ct);
                }
            }

            // 3) 老用户从旧版占位词书迁移后若尚未加入任何词书，自动加入雅思真经与 BEC 商务两本默认词书
            if (obsolete.Count > 0)
            {
                foreach (var defaultId in DefaultEnrollBookIds)
                {
                    if (!seedIds.Contains(defaultId)) continue;
                    await using var enroll = conn.CreateCommand();
                    enroll.Transaction = tx;
                    enroll.CommandText = @"INSERT OR IGNORE INTO user_wordbook(user_id, book_id, enrolled_at)
SELECT u.id, $b, $t FROM users u
WHERE EXISTS (SELECT 1 FROM meta m WHERE m.key = 'onboarded:' || u.id AND m.value = '1')
  AND NOT EXISTS (SELECT 1 FROM user_wordbook uw WHERE uw.user_id = u.id)";
                    enroll.Parameters.AddWithValue("$b", defaultId);
                    enroll.Parameters.AddWithValue("$t", now);
                    await enroll.ExecuteNonQueryAsync(ct);
                }
            }

            await using var ver = conn.CreateCommand();
            ver.Transaction = tx;
            ver.CommandText = "INSERT INTO meta(key, value) VALUES('seed_data_version', $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value";
            ver.Parameters.AddWithValue("$v", SeedDataVersion);
            await ver.ExecuteNonQueryAsync(ct);
        }, ct);
    }

    public static string WordId(string spelling)
    {
        var normalized = spelling.Trim().ToLowerInvariant();
        var bytes = global::System.Security.Cryptography.SHA1.HashData(global::System.Text.Encoding.UTF8.GetBytes(normalized));
        return "w_" + Convert.ToHexString(bytes)[..10].ToLowerInvariant();
    }

    private sealed class SeedBook
    {
        public string Id { get; set; } = "";
        public string Slug { get; set; } = "";
        public string Title { get; set; } = "";
        public string? Description { get; set; }
        public string? Level { get; set; }
        public string? Tags { get; set; }
        public List<SeedWord> Words { get; set; } = new();
    }

    private sealed class SeedWord
    {
        public string Spelling { get; set; } = "";
        public string? Phonetic { get; set; }
        public string? PhoneticUk { get; set; }
        public string? PhoneticUs { get; set; }
        public string? PartOfSpeech { get; set; }
        public string? MeaningCn { get; set; }
        public string? ExampleEn { get; set; }
        public string? ExampleCn { get; set; }
        public string? Mnemonic { get; set; }
        public string? Collocation { get; set; }
        public string? Synonyms { get; set; }
        public int Difficulty { get; set; }
        public string? Tags { get; set; }
    }
}
