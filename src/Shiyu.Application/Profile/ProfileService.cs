using System.Text.RegularExpressions;
using Shiyu.Application.Common;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Application.Profile;

/// <summary>档案与本地账号：默认本地档案免登录，可选注册/登录本地账号（PBKDF2 哈希）。</summary>
public sealed class ProfileService
{
    private readonly IUserRepository _users;
    private readonly ISettingsRepository _settings;
    private readonly IAppMetaRepository _meta;
    private readonly IPasswordHasher _hasher;
    private readonly IClock _clock;
    private readonly IWordbookRepository? _books;

    public const string LocalUserId = "local";
    public const string CurrentUserKey = "current_user_id";
    public const string OnboardedKeyPrefix = "onboarded:";

    private static readonly Regex UsernameRegex = new("^[A-Za-z0-9_]{3,20}$", RegexOptions.Compiled);

    public ProfileService(IUserRepository users, ISettingsRepository settings, IAppMetaRepository meta, IPasswordHasher hasher, IClock clock,
        IWordbookRepository? books = null)
    {
        _users = users;
        _settings = settings;
        _meta = meta;
        _hasher = hasher;
        _clock = clock;
        _books = books;
    }

    public async Task<User> EnsureLocalProfileAsync(CancellationToken ct = default)
    {
        var local = await _users.GetLocalAsync(ct);
        if (local is null)
        {
            local = new User { Id = LocalUserId, DisplayName = "本地档案", IsLocal = true, CreatedAt = _clock.UtcNow };
            await _users.InsertAsync(local, ct);
        }
        if (await _settings.GetAsync(local.Id, ct) is null)
            await _settings.UpsertAsync(new UserSettings { UserId = local.Id }, ct);

        var cur = await _meta.GetAsync(CurrentUserKey, ct);
        if (string.IsNullOrEmpty(cur) || await _users.GetByIdAsync(cur, ct) is null)
            await _meta.SetAsync(CurrentUserKey, local.Id, ct);

        return local;
    }

    public async Task<User> GetCurrentUserAsync(CancellationToken ct = default)
    {
        await EnsureLocalProfileAsync(ct);
        var id = await _meta.GetAsync(CurrentUserKey, ct) ?? LocalUserId;
        return await _users.GetByIdAsync(id, ct) ?? (await _users.GetLocalAsync(ct))!;
    }

    public async Task<bool> HasOnboardedAsync(string userId, CancellationToken ct = default)
        => await _meta.GetAsync(OnboardedKeyPrefix + userId, ct) == "1";

    public async Task<IReadOnlyList<User>> ListProfilesAsync(CancellationToken ct = default)
    {
        await EnsureLocalProfileAsync(ct);
        return await _users.ListAsync(ct);
    }

    public async Task CompleteOnboardingAsync(string userId, IReadOnlyCollection<string> bookIds, int dailyWords, string level, CancellationToken ct = default)
    {
        if (bookIds.Count == 0) throw new ArgumentException("至少选择一本词书", nameof(bookIds));
        var settings = await _settings.GetAsync(userId, ct) ?? new UserSettings { UserId = userId };
        settings.DailyWords = Math.Clamp(dailyWords, 10, 300);
        settings.Level = string.IsNullOrWhiteSpace(level) ? "中" : level.Trim();
        await _settings.UpsertAsync(settings, ct);
        if (_books is not null)
        {
            var now = _clock.UtcNow;
            foreach (var bookId in bookIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal))
                await _books.EnrollAsync(userId, bookId, now, ct);
        }
        await _meta.SetAsync(OnboardedKeyPrefix + userId, "1", ct);
    }

    public async Task<OperationResult<User>> RegisterAsync(string username, string password, string? displayName, CancellationToken ct = default)
    {
        await EnsureLocalProfileAsync(ct);
        username = (username ?? "").Trim();
        if (!UsernameRegex.IsMatch(username))
            return OperationResult<User>.Fail("用户名需为 3~20 位字母、数字或下划线");
        if (string.IsNullOrEmpty(password) || password.Length < 6)
            return OperationResult<User>.Fail("密码至少 6 位");
        if (await _users.GetByUsernameAsync(username, ct) is not null)
            return OperationResult<User>.Fail("用户名已存在，请换一个或直接登录");

        var user = new User
        {
            Id = "u_" + Guid.NewGuid().ToString("N")[..12],
            Username = username,
            PasswordHash = _hasher.Hash(password),
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? username : displayName.Trim(),
            IsLocal = false,
            CreatedAt = _clock.UtcNow,
        };
        await _users.InsertAsync(user, ct);
        await _settings.UpsertAsync(new UserSettings { UserId = user.Id }, ct);
        await _meta.SetAsync(CurrentUserKey, user.Id, ct);
        return OperationResult<User>.Ok(user);
    }

    public async Task<OperationResult<User>> LoginAsync(string username, string password, CancellationToken ct = default)
    {
        await EnsureLocalProfileAsync(ct);
        username = (username ?? "").Trim();
        var user = await _users.GetByUsernameAsync(username, ct);
        if (user is null || string.IsNullOrEmpty(user.PasswordHash))
            return OperationResult<User>.Fail("账号不存在");
        if (!_hasher.Verify(password ?? "", user.PasswordHash))
            return OperationResult<User>.Fail("密码不正确");
        await _meta.SetAsync(CurrentUserKey, user.Id, ct);
        return OperationResult<User>.Ok(user);
    }

    public async Task<OperationResult<User>> SwitchToAsync(string userId, CancellationToken ct = default)
    {
        await EnsureLocalProfileAsync(ct);
        var user = await _users.GetByIdAsync(userId, ct);
        if (user is null) return OperationResult<User>.Fail("档案不存在");
        await _meta.SetAsync(CurrentUserKey, user.Id, ct);
        return OperationResult<User>.Ok(user);
    }
}
