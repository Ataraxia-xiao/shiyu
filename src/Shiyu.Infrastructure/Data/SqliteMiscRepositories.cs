using Microsoft.Data.Sqlite;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;
using Shiyu.Infrastructure.Data;

namespace Shiyu.Infrastructure.Repositories;

public sealed class SqliteUserRepository : IUserRepository
{
    private readonly SqliteDb _db;
    public SqliteUserRepository(SqliteDb db) => _db = db;

    private const string Cols = "id, username, password_hash, display_name, is_local, created_at";

    public Task<User?> GetLocalAsync(CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {Cols} FROM users WHERE is_local = 1 LIMIT 1";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? Read(r) : null;
        }, ct);

    public Task<User?> GetByIdAsync(string id, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {Cols} FROM users WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? Read(r) : null;
        }, ct);

    public Task<User?> GetByUsernameAsync(string username, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {Cols} FROM users WHERE username = $u COLLATE NOCASE";
            cmd.Parameters.AddWithValue("$u", username);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? Read(r) : null;
        }, ct);

    public Task<IReadOnlyList<User>> ListAsync(CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {Cols} FROM users ORDER BY is_local DESC, created_at";
            var list = new List<User>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(Read(r));
            return (IReadOnlyList<User>)list;
        }, ct);

    public Task InsertAsync(User user, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"INSERT INTO users({Cols}) VALUES($id, $u, $p, $d, $l, $c)";
            cmd.Parameters.AddWithValue("$id", user.Id);
            cmd.Parameters.AddWithValue("$u", (object?)user.Username ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$p", (object?)user.PasswordHash ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$d", user.DisplayName);
            cmd.Parameters.AddWithValue("$l", user.IsLocal ? 1 : 0);
            cmd.Parameters.AddWithValue("$c", DbConvert.Iso(user.CreatedAt));
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    private static User Read(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Username = DbConvert.StrNull(r, 1),
        PasswordHash = DbConvert.StrNull(r, 2),
        DisplayName = r.GetString(3),
        IsLocal = r.GetInt32(4) != 0,
        CreatedAt = DbConvert.DateReq(r, 5),
    };
}

public sealed class SqliteSettingsRepository : ISettingsRepository
{
    private readonly SqliteDb _db;
    public SqliteSettingsRepository(SqliteDb db) => _db = db;

    public Task<UserSettings?> GetAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT user_id, daily_minutes, level, theme, new_words_per_session, ai_base_url, ai_model, ai_api_key_protected, ai_timeout_ms, daily_words, sound_enabled
FROM user_settings WHERE user_id = $u";
            cmd.Parameters.AddWithValue("$u", userId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;
            return new UserSettings
            {
                UserId = r.GetString(0),
                DailyMinutes = r.GetInt32(1),
                Level = r.GetString(2),
                Theme = r.GetString(3),
                NewWordsPerSession = r.GetInt32(4),
                AiBaseUrl = r.GetString(5),
                AiModel = r.GetString(6),
                AiApiKeyProtected = r.GetString(7),
                AiTimeoutMs = r.GetInt32(8),
                DailyWords = r.GetInt32(9),
                SoundEnabled = r.GetInt32(10) != 0,
            };
        }, ct);

    public Task UpsertAsync(UserSettings s, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO user_settings(user_id, daily_minutes, level, theme, new_words_per_session, ai_base_url, ai_model, ai_api_key_protected, ai_timeout_ms, daily_words, sound_enabled)
VALUES($u, $dm, $lv, $th, $nw, $url, $model, $key, $to, $dw, $sd)
ON CONFLICT(user_id) DO UPDATE SET
  daily_minutes = excluded.daily_minutes, level = excluded.level, theme = excluded.theme,
  new_words_per_session = excluded.new_words_per_session, ai_base_url = excluded.ai_base_url,
  ai_model = excluded.ai_model, ai_api_key_protected = excluded.ai_api_key_protected, ai_timeout_ms = excluded.ai_timeout_ms,
  daily_words = excluded.daily_words, sound_enabled = excluded.sound_enabled";
            cmd.Parameters.AddWithValue("$u", s.UserId);
            cmd.Parameters.AddWithValue("$dm", s.DailyMinutes);
            cmd.Parameters.AddWithValue("$lv", s.Level);
            cmd.Parameters.AddWithValue("$th", s.Theme);
            cmd.Parameters.AddWithValue("$nw", s.NewWordsPerSession);
            cmd.Parameters.AddWithValue("$url", s.AiBaseUrl ?? "");
            cmd.Parameters.AddWithValue("$model", s.AiModel ?? "");
            cmd.Parameters.AddWithValue("$key", s.AiApiKeyProtected ?? "");
            cmd.Parameters.AddWithValue("$to", s.AiTimeoutMs);
            cmd.Parameters.AddWithValue("$dw", s.DailyWords);
            cmd.Parameters.AddWithValue("$sd", s.SoundEnabled ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);
}

public sealed class SqliteAppMetaRepository : IAppMetaRepository
{
    private readonly SqliteDb _db;
    public SqliteAppMetaRepository(SqliteDb db) => _db = db;

    public Task<string?> GetAsync(string key, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM meta WHERE key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            return await cmd.ExecuteScalarAsync(ct) as string;
        }, ct);

    public Task SetAsync(string key, string value, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO meta(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task DeleteAsync(string key, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM meta WHERE key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);
}

public sealed class SqliteAchievementRepository : IAchievementRepository
{
    private readonly SqliteDb _db;
    public SqliteAchievementRepository(SqliteDb db) => _db = db;

    public Task<IReadOnlyList<string>> GetUnlockedIdsAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT achievement_id FROM user_achievements WHERE user_id = $u";
            cmd.Parameters.AddWithValue("$u", userId);
            var list = new List<string>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
            return (IReadOnlyList<string>)list;
        }, ct);

    public Task<bool> UnlockAsync(string userId, string achievementId, DateTimeOffset now, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO user_achievements(user_id, achievement_id, unlocked_at) VALUES($u, $a, $t)";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$a", achievementId);
            cmd.Parameters.AddWithValue("$t", DbConvert.Iso(now));
            return await cmd.ExecuteNonQueryAsync(ct) > 0;
        }, ct);

    public Task ClearAsync(string userId, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM user_achievements WHERE user_id = $u";
            cmd.Parameters.AddWithValue("$u", userId);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);
}

public sealed class SqliteAiCacheRepository : IAiCacheRepository
{
    private readonly SqliteDb _db;
    public SqliteAiCacheRepository(SqliteDb db) => _db = db;

    public Task<AiCacheEntry?> GetAsync(string key, DateTimeOffset now, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT cache_key, feature, content, model, created_at, expires_at FROM ai_cache WHERE cache_key = $k AND expires_at > $now";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$now", DbConvert.Iso(now));
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;
            return new AiCacheEntry
            {
                CacheKey = r.GetString(0),
                Feature = r.GetString(1),
                Content = r.GetString(2),
                Model = r.GetString(3),
                CreatedAt = DbConvert.DateReq(r, 4),
                ExpiresAt = DbConvert.DateReq(r, 5),
            };
        }, ct);

    public Task SetAsync(AiCacheEntry entry, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            // 顺手清理已过期缓存，避免表无限增长
            await using (var clean = conn.CreateCommand())
            {
                clean.Transaction = tx;
                clean.CommandText = "DELETE FROM ai_cache WHERE expires_at <= $now";
                clean.Parameters.AddWithValue("$now", DbConvert.Iso(entry.CreatedAt));
                await clean.ExecuteNonQueryAsync(ct);
            }
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO ai_cache(cache_key, feature, content, model, created_at, expires_at)
VALUES($k, $f, $c, $m, $cr, $ex)
ON CONFLICT(cache_key) DO UPDATE SET feature = excluded.feature, content = excluded.content, model = excluded.model, created_at = excluded.created_at, expires_at = excluded.expires_at";
            cmd.Parameters.AddWithValue("$k", entry.CacheKey);
            cmd.Parameters.AddWithValue("$f", entry.Feature);
            cmd.Parameters.AddWithValue("$c", entry.Content);
            cmd.Parameters.AddWithValue("$m", entry.Model);
            cmd.Parameters.AddWithValue("$cr", DbConvert.Iso(entry.CreatedAt));
            cmd.Parameters.AddWithValue("$ex", DbConvert.Iso(entry.ExpiresAt));
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task DeleteByPrefixAsync(string prefix, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"DELETE FROM ai_cache WHERE cache_key LIKE $p ESCAPE '\'";
            var escaped = prefix.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            cmd.Parameters.AddWithValue("$p", escaped + "%");
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);
}

public sealed class SqliteChatRepository : IChatRepository
{
    private readonly SqliteDb _db;
    public SqliteChatRepository(SqliteDb db) => _db = db;

    public Task AddAsync(ChatMessage message, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO chat_messages(id, user_id, scene, role, content, created_at) VALUES($id, $u, $s, $r, $c, $t)";
            cmd.Parameters.AddWithValue("$id", message.Id);
            cmd.Parameters.AddWithValue("$u", message.UserId);
            cmd.Parameters.AddWithValue("$s", message.Scene);
            cmd.Parameters.AddWithValue("$r", message.Role);
            cmd.Parameters.AddWithValue("$c", message.Content);
            cmd.Parameters.AddWithValue("$t", DbConvert.Iso(message.CreatedAt));
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task<IReadOnlyList<ChatMessage>> GetRecentAsync(string userId, string scene, int limit, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT id, user_id, scene, role, content, created_at FROM (
  SELECT * FROM chat_messages WHERE user_id = $u AND scene = $s ORDER BY created_at DESC LIMIT $l
) ORDER BY created_at";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$s", scene);
            cmd.Parameters.AddWithValue("$l", limit);
            return await ReadList(cmd, ct);
        }, ct);

    public Task<IReadOnlyList<ChatMessage>> GetByUserAsync(string userId, int limit, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, user_id, scene, role, content, created_at FROM chat_messages WHERE user_id = $u ORDER BY created_at DESC LIMIT $l";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$l", limit);
            return await ReadList(cmd, ct);
        }, ct);

    public Task DeleteByUserAsync(string userId, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM chat_messages WHERE user_id = $u";
            cmd.Parameters.AddWithValue("$u", userId);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    private static async Task<IReadOnlyList<ChatMessage>> ReadList(SqliteCommand cmd, CancellationToken ct)
    {
        var list = new List<ChatMessage>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new ChatMessage
            {
                Id = r.GetString(0),
                UserId = r.GetString(1),
                Scene = r.GetString(2),
                Role = r.GetString(3),
                Content = r.GetString(4),
                CreatedAt = DbConvert.DateReq(r, 5),
            });
        }
        return list;
    }
}
