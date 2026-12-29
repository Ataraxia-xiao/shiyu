using Shiyu.Application;
using Shiyu.Application.Common;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Application.Lexicon;

public sealed class WordbookService
{
    private readonly IWordbookRepository _books;
    private readonly IClock _clock;

    public WordbookService(IWordbookRepository books, IClock clock)
    {
        _books = books;
        _clock = clock;
    }

    public async Task<IReadOnlyList<WordbookSummary>> ListAsync(string userId, CancellationToken ct = default)
    {
        var books = await _books.ListVisibleAsync(userId, ct);
        var enrolled = (await _books.GetEnrolledBookIdsAsync(userId, ct)).ToHashSet();
        var learned = await _books.CountLearnedPerBookAsync(userId, ct);
        var totals = await _books.CountWordsPerBookAsync(ct);
        var list = new List<WordbookSummary>();
        foreach (var b in books)
        {
            totals.TryGetValue(b.Id, out var total);
            learned.TryGetValue(b.Id, out var l);
            list.Add(new WordbookSummary(b.Id, b.Slug, b.Title, b.Description, b.Level, b.Tags, b.IsBuiltin, enrolled.Contains(b.Id), total, l));
        }
        return list;
    }

    public Task EnrollAsync(string userId, string bookId, CancellationToken ct = default)
        => _books.EnrollAsync(userId, bookId, _clock.UtcNow, ct);

    public Task UnenrollAsync(string userId, string bookId, CancellationToken ct = default)
        => _books.UnenrollAsync(userId, bookId, ct);

    public Task<IReadOnlyList<Word>> GetWordsAsync(string bookId, CancellationToken ct = default)
        => _books.GetWordsAsync(bookId, ct);

    public async Task<IReadOnlyList<Word>> SearchAsync(string query, int limit = 30, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<Word>();
        return await _books.SearchWordsAsync(query.Trim(), Math.Clamp(limit, 1, 100), ct);
    }

    public async Task<OperationResult<string>> CreateCustomBookAsync(string userId, string title, string? description, CancellationToken ct = default)
    {
        title = (title ?? "").Trim();
        if (title.Length == 0) return OperationResult<string>.Fail("词书名称不能为空");
        if (title.Length > 40) return OperationResult<string>.Fail("词书名称不能超过 40 个字");
        var book = new Wordbook
        {
            Id = "wb_" + Guid.NewGuid().ToString("N")[..10],
            Slug = "custom-" + Guid.NewGuid().ToString("N")[..10],
            Title = title,
            Description = string.IsNullOrWhiteSpace(description) ? "自定义词书" : description.Trim(),
            Level = "自定义",
            Tags = "自定义",
            IsBuiltin = false,
            OwnerUserId = userId,
            CreatedAt = _clock.UtcNow,
        };
        await _books.InsertBookAsync(book, ct);
        await _books.EnrollAsync(userId, book.Id, _clock.UtcNow, ct);
        return OperationResult<string>.Ok(book.Id);
    }

    public async Task<Wordbook> EnsurePersonalBookAsync(string userId, CancellationToken ct = default)
    {
        var slug = $"personal-{userId}";
        var existing = await _books.GetBySlugAsync(slug, ct);
        if (existing is not null) return existing;
        var book = new Wordbook
        {
            Id = "wb_" + Guid.NewGuid().ToString("N")[..10],
            Slug = slug,
            Title = "我的词库",
            Description = "查词收藏与手动添加的个人生词本。",
            Level = "自定义",
            Tags = "个人",
            IsBuiltin = false,
            OwnerUserId = userId,
            CreatedAt = _clock.UtcNow,
        };
        try
        {
            await _books.InsertBookAsync(book, ct);
        }
        catch
        {
            // 并发首次创建同一 slug 时，回读已创建的个人词库
            var raced = await _books.GetBySlugAsync(slug, ct);
            if (raced is not null) return raced;
            throw;
        }
        await _books.EnrollAsync(userId, book.Id, _clock.UtcNow, ct);
        return book;
    }

    /// <summary>把词条加入个人词库（不存在则新建词条并关联），已在词库则跳过。</summary>
    public async Task<OperationResult<string>> AddToPersonalBookAsync(string userId, Word word, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(word.Spelling)) return OperationResult<string>.Fail("单词为空");
        var book = await EnsurePersonalBookAsync(userId, ct);
        var stored = await _books.UpsertWordAsync(word, ct);
        await _books.AddWordToBookAsync(book.Id, stored.Id, -1, ct);
        return OperationResult<string>.Ok(stored.Spelling);
    }

    public async Task<ImportResult> ImportAsync(string userId, string bookId, string fileName, string content, CancellationToken ct = default)
    {
        var book = await _books.GetByIdAsync(bookId, ct);
        if (book is null) return new ImportResult(0, 0, 1, new[] { "目标词书不存在" });
        if (book.IsBuiltin || (book.OwnerUserId is not null && !string.Equals(book.OwnerUserId, userId, StringComparison.Ordinal)))
            return new ImportResult(0, 0, 1, new[] { "只能导入到自己的词书（内置词书不可修改）" });

        var (words, errors) = WordImportParser.Parse(fileName, content);
        var existingIds = (await _books.GetWordsAsync(bookId, ct)).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        int added = 0, skipped = 0;
        foreach (var w in words)
        {
            try
            {
                var stored = await _books.UpsertWordAsync(w, ct);
                if (existingIds.Add(stored.Id))
                {
                    await _books.AddWordToBookAsync(bookId, stored.Id, -1, ct);
                    added++;
                }
                else
                {
                    skipped++;
                }
            }
            catch (Exception ex)
            {
                errors.Add($"导入 \"{w.Spelling}\" 失败：{ex.Message}");
            }
        }
        return new ImportResult(added, skipped, errors.Count, errors);
    }
}
