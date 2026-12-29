using Shiyu.Application;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Application.Profile;

/// <summary>设置读写：偏好设置 + AI 配置（API Key 经 DPAPI 加密保存，界面只显示掩码）。</summary>
public sealed class SettingsService
{
    private readonly ISettingsRepository _repo;
    private readonly ISecretProtector _secret;
    private readonly IAiConfigResolver _resolver;

    public SettingsService(ISettingsRepository repo, ISecretProtector secret, IAiConfigResolver resolver)
    {
        _repo = repo;
        _secret = secret;
        _resolver = resolver;
    }

    public async Task<UserSettings> GetAsync(string userId, CancellationToken ct = default)
        => await _repo.GetAsync(userId, ct) ?? new UserSettings { UserId = userId };

    public async Task SavePreferencesAsync(string userId, int dailyWords, string level, string theme, int newWordsPerSession, CancellationToken ct = default)
    {
        var s = await GetAsync(userId, ct);
        s.DailyWords = Math.Clamp(dailyWords, 10, 300);
        s.Level = string.IsNullOrWhiteSpace(level) ? "中" : level.Trim();
        s.Theme = string.IsNullOrWhiteSpace(theme) ? "Light" : theme.Trim();
        s.NewWordsPerSession = Math.Clamp(newWordsPerSession, 0, 80);
        await _repo.UpsertAsync(s, ct);
    }

    public async Task SaveDailyMinutesAsync(string userId, int dailyMinutes, CancellationToken ct = default)
    {
        var s = await GetAsync(userId, ct);
        s.DailyMinutes = Math.Clamp(dailyMinutes, 1, 240);
        await _repo.UpsertAsync(s, ct);
    }

    public async Task SaveSoundEnabledAsync(string userId, bool enabled, CancellationToken ct = default)
    {
        var s = await GetAsync(userId, ct);
        s.SoundEnabled = enabled;
        await _repo.UpsertAsync(s, ct);
    }

    /// <param name="apiKeyPlain">null 表示保持原 Key 不变；空字符串表示清空 Key；其余为新的明文 Key。</param>
    public async Task SaveAiConfigAsync(string userId, string baseUrl, string? apiKeyPlain, string model, int timeoutMs, CancellationToken ct = default)
    {
        var s = await GetAsync(userId, ct);
        s.AiBaseUrl = (baseUrl ?? "").Trim();
        s.AiModel = (model ?? "").Trim();
        s.AiTimeoutMs = Math.Clamp(timeoutMs, 3000, 180000);
        if (apiKeyPlain is not null)
            s.AiApiKeyProtected = string.IsNullOrWhiteSpace(apiKeyPlain) ? "" : _secret.Protect(apiKeyPlain.Trim());
        await _repo.UpsertAsync(s, ct);
    }

    public async Task ClearAiApiKeyAsync(string userId, CancellationToken ct = default)
    {
        var s = await GetAsync(userId, ct);
        s.AiApiKeyProtected = "";
        await _repo.UpsertAsync(s, ct);
    }

    public async Task<SettingsSnapshot> GetSnapshotAsync(string userId, CancellationToken ct = default)
    {
        var s = await GetAsync(userId, ct);
        var plain = SafeUnprotect(s.AiApiKeyProtected);
        var hasKey = !string.IsNullOrEmpty(plain);
        var masked = hasKey ? MaskKey(plain) : "";
        var cfg = _resolver.Resolve(s);
        return new SettingsSnapshot(s, hasKey, masked, cfg.IsConfigured, string.IsNullOrWhiteSpace(cfg.Model) ? "未配置模型" : cfg.Model);
    }

    public async Task<AiConnectionConfig> ResolveAiAsync(string userId, CancellationToken ct = default)
    {
        var s = await GetAsync(userId, ct);
        return _resolver.Resolve(s);
    }

    private string SafeUnprotect(string protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue)) return "";
        try { return _secret.Unprotect(protectedValue); }
        catch { return ""; }
    }

    private static string MaskKey(string key)
    {
        if (key.Length <= 4) return "****";
        var tail = key[^4..];
        // 保留常见前缀（如 sk-），不硬编码假定所有 Key 都以 sk- 开头
        var dash = key.IndexOf('-');
        if (dash is >= 1 and <= 4) return key[..(dash + 1)] + "****" + tail;
        return "****" + tail;
    }
}
