using System.Text.Json;
using Shiyu.Application;
using Shiyu.Application.Common;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Application.Data;

public sealed record ExportSummary(string FilePath, int StateCount, int LogCount, int ChatCount);

/// <summary>数据导出/导入（JSON）与重置进度；不包含 AI 密钥等敏感明文。</summary>
public sealed class DataTransferService
{
    private const int MaxImportStates = 5000;
    private const int MaxImportLogs = 20000;

    private readonly IStudyRepository _study;
    private readonly IChatRepository _chats;
    private readonly IAchievementRepository _achievements;
    private readonly IClock _clock;
    private readonly IAppMetaRepository? _meta;

    public DataTransferService(IStudyRepository study, IChatRepository chats, IAchievementRepository achievements, IClock clock,
        IAppMetaRepository? meta = null)
    {
        _study = study;
        _chats = chats;
        _achievements = achievements;
        _clock = clock;
        _meta = meta;
    }

    public async Task<ExportSummary> ExportAsync(string userId, string filePath, CancellationToken ct = default)
    {
        var states = await _study.GetAllStatesAsync(userId, ct);
        var logs = await _study.GetAllLogsAsync(userId, ct);
        var chats = await _chats.GetByUserAsync(userId, 2000, ct);

        var payload = new ExportPayload
        {
            SchemaVersion = 1,
            ExportedAt = _clock.UtcNow,
            States = states.Select(ToDto).ToList(),
            Logs = logs.Select(l => new ExportLog
            {
                Id = l.Id, WordId = l.WordId, SessionId = l.SessionId, Rating = (int)l.Rating,
                PrevState = (int)l.PrevState, NextState = (int)l.NextState, ElapsedMs = l.ElapsedMs, CreatedAt = l.CreatedAt,
            }).ToList(),
            Sessions = new List<ExportSession>(),
            ChatMessages = chats.Select(m => new ExportChat
            {
                Id = m.Id, SessionId = m.Scene, Role = m.Role, Content = m.Content, CreatedAt = m.CreatedAt,
            }).ToList(),
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(filePath, json, ct);
        return new ExportSummary(filePath, payload.States.Count, payload.Logs.Count, payload.ChatMessages.Count);
    }

    public async Task<OperationResult<string>> ImportAsync(string userId, string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath)) return OperationResult<string>.Fail("文件不存在");
        ExportPayload? payload;
        try
        {
            var json = await File.ReadAllTextAsync(filePath, ct);
            payload = JsonSerializer.Deserialize<ExportPayload>(json);
        }
        catch (Exception ex)
        {
            return OperationResult<string>.Fail("文件不是有效的拾语导出文件：" + ex.Message);
        }
        if (payload is null) return OperationResult<string>.Fail("文件内容为空");
        if (payload.SchemaVersion <= 0 || payload.SchemaVersion > 1) return OperationResult<string>.Fail("不支持的导出文件版本");
        payload.States ??= new();
        payload.Logs ??= new();
        payload.ChatMessages ??= new();
        if (payload.States.Count > MaxImportStates || payload.Logs.Count > MaxImportLogs) return OperationResult<string>.Fail("导入数据量过大");

        int importedStates = 0, importedLogs = 0;
        foreach (var s in payload.States)
        {
            var state = new UserWordState
            {
                UserId = userId, WordId = s.WordId, State = (WordState)s.State, EaseFactor = s.EaseFactor,
                IntervalDays = s.IntervalDays, Repetitions = s.Repetitions, Lapses = s.Lapses,
                DueAt = s.DueAt, LastReviewedAt = s.LastReviewedAt, FirstLearnedAt = s.FirstLearnedAt,
                UpdatedAt = _clock.UtcNow,
            };
            try { await _study.ImportStateAsync(state, ct); importedStates++; }
            catch { /* 单词不存在于本地词库则跳过 */ }
        }
        foreach (var l in payload.Logs)
        {
            var log = new ReviewLog
            {
                Id = l.Id, UserId = userId, WordId = l.WordId, SessionId = null, Rating = (ReviewRating)l.Rating,
                PrevState = (WordState)l.PrevState, NextState = (WordState)l.NextState, ElapsedMs = Math.Max(0, l.ElapsedMs), CreatedAt = l.CreatedAt,
            };
            try { if (await _study.ImportLogAsync(log, ct)) importedLogs++; }
            catch { /* 关联单词不存在则跳过 */ }
        }
        return OperationResult<string>.Ok($"导入完成：学习状态 {importedStates} 条，复习日志 {importedLogs} 条（对话与设置不导入）");
    }

    public async Task ResetProgressAsync(string userId, CancellationToken ct = default)
    {
        await _study.ResetProgressAsync(userId, ct);
        await _achievements.ClearAsync(userId, ct);
        if (_meta is not null)
        {
            // 成就的辅助计数（AI 对话标记 / 造句批改次数）也属于学习进度，一并清理
            try { await _meta.DeleteAsync("flag:ai_chat:" + userId, ct); } catch { }
            try { await _meta.DeleteAsync("counter:writing:" + userId, ct); } catch { }
        }
    }

    public async Task ResetAllAsync(string userId, CancellationToken ct = default)
    {
        await ResetProgressAsync(userId, ct);
        await _chats.DeleteByUserAsync(userId, ct);
    }

    private static ExportState ToDto(UserWordState s) => new()
    {
        WordId = s.WordId, State = (int)s.State, EaseFactor = s.EaseFactor, IntervalDays = s.IntervalDays,
        Repetitions = s.Repetitions, Lapses = s.Lapses, DueAt = s.DueAt, LastReviewedAt = s.LastReviewedAt, FirstLearnedAt = s.FirstLearnedAt,
    };

    private sealed class ExportPayload
    {
        public int SchemaVersion { get; set; }
        public DateTimeOffset ExportedAt { get; set; }
        public List<ExportState> States { get; set; } = new();
        public List<ExportLog> Logs { get; set; } = new();
        public List<ExportSession> Sessions { get; set; } = new();
        public List<ExportChat> ChatMessages { get; set; } = new();
    }

    private sealed class ExportState
    {
        public string WordId { get; set; } = "";
        public int State { get; set; }
        public double EaseFactor { get; set; }
        public int IntervalDays { get; set; }
        public int Repetitions { get; set; }
        public int Lapses { get; set; }
        public DateTimeOffset? DueAt { get; set; }
        public DateTimeOffset? LastReviewedAt { get; set; }
        public DateTimeOffset? FirstLearnedAt { get; set; }
    }

    private sealed class ExportLog
    {
        public string Id { get; set; } = "";
        public string WordId { get; set; } = "";
        public string? SessionId { get; set; }
        public int Rating { get; set; }
        public int PrevState { get; set; }
        public int NextState { get; set; }
        public int ElapsedMs { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
    }

    private sealed class ExportSession
    {
        public string Id { get; set; } = "";
        public int BudgetMinutes { get; set; }
        public int Mode { get; set; }
        public int Status { get; set; }
        public int PlannedCount { get; set; }
        public int ReviewedCount { get; set; }
        public int NewCount { get; set; }
        public int AgainCount { get; set; }
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset? EndedAt { get; set; }
    }

    private sealed class ExportChat
    {
        public string Id { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string Role { get; set; } = "";
        public string Content { get; set; } = "";
        public DateTimeOffset CreatedAt { get; set; }
    }
}
