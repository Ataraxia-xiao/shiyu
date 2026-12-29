using Microsoft.Data.Sqlite;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;
using Shiyu.Infrastructure.Data;

namespace Shiyu.Infrastructure.Repositories;

public sealed class SqliteWordbookRepository : IWordbookRepository, IWordRepository
{
    private readonly SqliteDb _db;

    public SqliteWordbookRepository(SqliteDb db) => _db = db;

    private const string WordColumns = "w.id, w.spelling, w.phonetic_uk, w.phonetic_us, w.part_of_speech, w.meaning_cn, w.example_en, w.example_cn, w.mnemonic, w.difficulty, w.tags, w.collocation, w.synonyms";

    public Task<IReadOnlyList<Wordbook>> ListVisibleAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT id, slug, title, description, level, tags, is_builtin, owner_user_id, created_at
FROM wordbooks WHERE is_builtin = 1 OR owner_user_id = $u ORDER BY is_builtin DESC, created_at, id";
            cmd.Parameters.AddWithValue("$u", userId);
            var list = new List<Wordbook>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(ReadBook(r));
            return (IReadOnlyList<Wordbook>)list;
        }, ct);

    public Task<Wordbook?> GetByIdAsync(string id, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, slug, title, description, level, tags, is_builtin, owner_user_id, created_at FROM wordbooks WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? ReadBook(r) : null;
        }, ct);

    public Task<Wordbook?> GetBySlugAsync(string slug, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, slug, title, description, level, tags, is_builtin, owner_user_id, created_at FROM wordbooks WHERE slug = $slug";
            cmd.Parameters.AddWithValue("$slug", slug);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? ReadBook(r) : null;
        }, ct);

    public Task<int> CountWordsAsync(string bookId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM wordbook_words WHERE book_id = $b";
            cmd.Parameters.AddWithValue("$b", bookId);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        }, ct);

    public Task<IReadOnlyDictionary<string, int>> CountWordsPerBookAsync(CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT book_id, COUNT(*) FROM wordbook_words GROUP BY book_id";
            var dict = new Dictionary<string, int>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) dict[r.GetString(0)] = r.GetInt32(1);
            return (IReadOnlyDictionary<string, int>)dict;
        }, ct);

    public Task<IReadOnlyList<Word>> GetWordsAsync(string bookId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {WordColumns} FROM wordbook_words ww JOIN words w ON w.id = ww.word_id WHERE ww.book_id = $b ORDER BY ww.position, w.spelling";
            cmd.Parameters.AddWithValue("$b", bookId);
            var list = new List<Word>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(ReadWord(r));
            return (IReadOnlyList<Word>)list;
        }, ct);

    async Task<Word?> IWordRepository.GetByIdAsync(string id, CancellationToken ct)
        => await GetWordByIdAsync(id, ct);

    public Task<Word?> GetBySpellingAsync(string spelling, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {WordColumns} FROM words w WHERE w.spelling = $s COLLATE NOCASE LIMIT 1";
            cmd.Parameters.AddWithValue("$s", spelling.Trim());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? ReadWord(r) : null;
        }, ct);

    private Task<Word?> GetWordByIdAsync(string id, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {WordColumns} FROM words w WHERE w.id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? ReadWord(r) : null;
        }, ct);

    public Task<IReadOnlyList<string>> GetEnrolledBookIdsAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT book_id FROM user_wordbook WHERE user_id = $u";
            cmd.Parameters.AddWithValue("$u", userId);
            var list = new List<string>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
            return (IReadOnlyList<string>)list;
        }, ct);

    public Task EnrollAsync(string userId, string bookId, DateTimeOffset now, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO user_wordbook(user_id, book_id, enrolled_at) VALUES($u, $b, $t)";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$b", bookId);
            cmd.Parameters.AddWithValue("$t", DbConvert.Iso(now));
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task UnenrollAsync(string userId, string bookId, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM user_wordbook WHERE user_id = $u AND book_id = $b";
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$b", bookId);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task InsertBookAsync(Wordbook book, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO wordbooks(id, slug, title, description, level, tags, is_builtin, owner_user_id, created_at)
VALUES($id, $slug, $title, $desc, $level, $tags, $builtin, $owner, $created)";
            cmd.Parameters.AddWithValue("$id", book.Id);
            cmd.Parameters.AddWithValue("$slug", book.Slug);
            cmd.Parameters.AddWithValue("$title", book.Title);
            cmd.Parameters.AddWithValue("$desc", book.Description);
            cmd.Parameters.AddWithValue("$level", book.Level);
            cmd.Parameters.AddWithValue("$tags", book.Tags);
            cmd.Parameters.AddWithValue("$builtin", book.IsBuiltin ? 1 : 0);
            cmd.Parameters.AddWithValue("$owner", (object?)book.OwnerUserId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$created", DbConvert.Iso(book.CreatedAt));
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task<Word> UpsertWordAsync(Word word, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using (var find = conn.CreateCommand())
            {
                find.Transaction = tx;
                find.CommandText = "SELECT id FROM words WHERE spelling = $s COLLATE NOCASE";
                find.Parameters.AddWithValue("$s", word.Spelling.Trim());
                var existingId = await find.ExecuteScalarAsync(ct) as string;
                if (existingId is not null)
                {
                    await using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = @"UPDATE words SET
  phonetic_uk = CASE WHEN phonetic_uk = '' THEN $puk ELSE phonetic_uk END,
  phonetic_us = CASE WHEN phonetic_us = '' THEN $pus ELSE phonetic_us END,
  part_of_speech = CASE WHEN part_of_speech = '' THEN $pos ELSE part_of_speech END,
  meaning_cn = CASE WHEN meaning_cn = '' THEN $m ELSE meaning_cn END,
  example_en = CASE WHEN example_en = '' THEN $en ELSE example_en END,
  example_cn = CASE WHEN example_cn = '' THEN $cn ELSE example_cn END,
  mnemonic = CASE WHEN mnemonic = '' THEN $mn ELSE mnemonic END,
  collocation = CASE WHEN collocation = '' THEN $col ELSE collocation END,
  synonyms = CASE WHEN synonyms = '' THEN $syn ELSE synonyms END,
  tags = CASE WHEN tags = '' THEN $tags ELSE tags END
WHERE id = $id";
                    BindWordParams(upd, word);
                    upd.Parameters.AddWithValue("$id", existingId);
                    await upd.ExecuteNonQueryAsync(ct);
                    word.Id = existingId;
                    return word;
                }
            }

            var id = "w_" + Guid.NewGuid().ToString("N")[..12];
            await using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = @"INSERT INTO words(id, spelling, phonetic_uk, phonetic_us, part_of_speech, meaning_cn, example_en, example_cn, mnemonic, difficulty, tags, collocation, synonyms)
VALUES($id, $spelling, $puk, $pus, $pos, $m, $en, $cn, $mn, $diff, $tags, $col, $syn)";
                ins.Parameters.AddWithValue("$id", id);
                ins.Parameters.AddWithValue("$spelling", word.Spelling.Trim());
                BindWordParams(ins, word);
                await ins.ExecuteNonQueryAsync(ct);
            }
            word.Id = id;
            return word;
        }, ct);

    private static void BindWordParams(SqliteCommand cmd, Word word)
    {
        cmd.Parameters.AddWithValue("$puk", word.PhoneticUk ?? "");
        cmd.Parameters.AddWithValue("$pus", word.PhoneticUs ?? "");
        cmd.Parameters.AddWithValue("$pos", word.PartOfSpeech ?? "");
        cmd.Parameters.AddWithValue("$m", word.MeaningCn ?? "");
        cmd.Parameters.AddWithValue("$en", word.ExampleEn ?? "");
        cmd.Parameters.AddWithValue("$cn", word.ExampleCn ?? "");
        cmd.Parameters.AddWithValue("$mn", word.Mnemonic ?? "");
        cmd.Parameters.AddWithValue("$diff", Math.Clamp(word.Difficulty, 1, 5));
        cmd.Parameters.AddWithValue("$tags", word.Tags ?? "");
        cmd.Parameters.AddWithValue("$col", word.Collocation ?? "");
        cmd.Parameters.AddWithValue("$syn", word.Synonyms ?? "");
    }

    public Task AddWordToBookAsync(string bookId, string wordId, int position, CancellationToken ct = default)
        => _db.WriteAsync(async (conn, tx) =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT OR IGNORE INTO wordbook_words(book_id, word_id, position)
VALUES($b, $w, CASE WHEN $p >= 0 THEN $p ELSE (SELECT COALESCE(MAX(position), 0) + 1 FROM wordbook_words WHERE book_id = $b) END)";
            cmd.Parameters.AddWithValue("$b", bookId);
            cmd.Parameters.AddWithValue("$w", wordId);
            cmd.Parameters.AddWithValue("$p", position);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task<IReadOnlyList<Word>> SearchWordsAsync(string query, int limit, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"SELECT {WordColumns} FROM words w
WHERE w.spelling LIKE $q ESCAPE '\' OR w.meaning_cn LIKE $q ESCAPE '\'
ORDER BY CASE WHEN w.spelling LIKE $prefix ESCAPE '\' THEN 0 ELSE 1 END, w.spelling LIMIT $limit";
            var escaped = query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            cmd.Parameters.AddWithValue("$q", $"%{escaped}%");
            cmd.Parameters.AddWithValue("$prefix", $"{escaped}%");
            cmd.Parameters.AddWithValue("$limit", limit);
            var list = new List<Word>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(ReadWord(r));
            return (IReadOnlyList<Word>)list;
        }, ct);

    public Task<IReadOnlyDictionary<string, int>> CountLearnedPerBookAsync(string userId, CancellationToken ct = default)
        => _db.ReadAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT ww.book_id, COUNT(DISTINCT s.word_id)
FROM wordbook_words ww JOIN user_word_state s ON s.word_id = ww.word_id AND s.user_id = $u
WHERE s.state <> 0 GROUP BY ww.book_id";
            cmd.Parameters.AddWithValue("$u", userId);
            var dict = new Dictionary<string, int>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) dict[r.GetString(0)] = r.GetInt32(1);
            return (IReadOnlyDictionary<string, int>)dict;
        }, ct);

    internal static Wordbook ReadBook(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Slug = r.GetString(1),
        Title = r.GetString(2),
        Description = r.GetString(3),
        Level = r.GetString(4),
        Tags = r.GetString(5),
        IsBuiltin = r.GetInt32(6) != 0,
        OwnerUserId = DbConvert.StrNull(r, 7),
        CreatedAt = DbConvert.DateReq(r, 8),
    };

    internal static Word ReadWord(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Spelling = r.GetString(1),
        PhoneticUk = r.GetString(2),
        PhoneticUs = r.GetString(3),
        PartOfSpeech = r.GetString(4),
        MeaningCn = r.GetString(5),
        ExampleEn = r.GetString(6),
        ExampleCn = r.GetString(7),
        Mnemonic = r.GetString(8),
        Difficulty = r.GetInt32(9),
        Tags = r.GetString(10),
        Collocation = DbConvert.Str(r, 11),
        Synonyms = DbConvert.Str(r, 12),
    };
}
