using System.Security.Cryptography;
using System.Text;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Infrastructure.System;

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public sealed class FileAppLogger : IAppLogger
{
    private readonly string _logPath;
    private readonly object _gate = new();

    public FileAppLogger(string logDirectory)
    {
        Directory.CreateDirectory(logDirectory);
        _logPath = Path.Combine(logDirectory, "shiyu.log");
    }

    public void Info(string message) => Write("INFO", message, null);

    public void Warn(string message, Exception? ex = null) => Write("WARN", message, ex);

    public void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private void Write(string level, string message, Exception? ex)
    {
        try
        {
            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}" + (ex is null ? "" : $" | {ex.GetType().Name}: {ex.Message}");
            lock (_gate)
            {
                if (File.Exists(_logPath) && new FileInfo(_logPath).Length > 2 * 1024 * 1024)
                    File.Move(_logPath, _logPath + ".old", overwrite: true);
                File.AppendAllText(_logPath, line + Environment.NewLine);
            }
        }
        catch { /* 日志失败不影响主流程 */ }
    }
}

/// <summary>本地密码哈希：PBKDF2-SHA256，10 万次迭代 + 随机盐，格式 pbkdf2$迭代$盐$哈希。</summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private const int Iterations = 120_000;

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public bool Verify(string password, string hash)
    {
        try
        {
            var parts = hash.Split('$');
            if (parts.Length != 4 || parts[0] != "pbkdf2") return false;
            var iterations = int.Parse(parts[1]);
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }
}

/// <summary>Windows DPAPI 加密 API Key（CurrentUser 范围），密文落库，明文不落盘。</summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Shiyu.Local.Secret.v1");

    public string Protect(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return "";
        var bytes = Encoding.UTF8.GetBytes(plainText);
        var protectedBytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
        return "dpapi:" + Convert.ToBase64String(protectedBytes);
    }

    public string Unprotect(string protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue)) return "";
        if (!protectedValue.StartsWith("dpapi:", StringComparison.Ordinal))
            return protectedValue; // 兼容历史明文（不推荐）
        var bytes = Convert.FromBase64String(protectedValue["dpapi:".Length..]);
        var plain = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(plain);
    }
}

/// <summary>AI 配置解析：界面保存值优先，其次环境变量占位（SHIYU_AI_BASE_URL / SHIYU_AI_API_KEY / SHIYU_AI_MODEL）。</summary>
public sealed class AiConfigResolver : IAiConfigResolver
{
    private readonly ISecretProtector _secret;

    public AiConfigResolver(ISecretProtector secret) => _secret = secret;

    public AiConnectionConfig Resolve(UserSettings settings)
    {
        var baseUrl = FirstNonEmpty(settings.AiBaseUrl, Environment.GetEnvironmentVariable("SHIYU_AI_BASE_URL"), Environment.GetEnvironmentVariable("OPENAI_BASE_URL"));
        var storedKey = SafeUnprotect(settings.AiApiKeyProtected);
        var apiKey = FirstNonEmpty(storedKey, Environment.GetEnvironmentVariable("SHIYU_AI_API_KEY"), Environment.GetEnvironmentVariable("OPENAI_API_KEY"));
        var model = FirstNonEmpty(settings.AiModel, Environment.GetEnvironmentVariable("SHIYU_AI_MODEL"), Environment.GetEnvironmentVariable("OPENAI_MODEL"));
        return new AiConnectionConfig(baseUrl, apiKey, model, settings.AiTimeoutMs <= 0 ? 30000 : settings.AiTimeoutMs);
    }

    private string SafeUnprotect(string protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue)) return "";
        try { return _secret.Unprotect(protectedValue); }
        catch { return ""; }
    }

    private static string FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";
}

/// <summary>轻量内存缓存（TTL），用于会话级数据（如 AI 最近结果）。</summary>
public sealed class MemoryCacheStore : ICacheStore
{
    private readonly global::System.Collections.Concurrent.ConcurrentDictionary<string, (object Value, DateTimeOffset Expires)> _map = new();
    private readonly IClock _clock;

    public MemoryCacheStore(IClock clock) => _clock = clock;

    public bool TryGet<T>(string key, out T? value)
    {
        if (_map.TryGetValue(key, out var entry) && entry.Expires > _clock.UtcNow)
        {
            value = (T)entry.Value;
            return true;
        }
        _map.TryRemove(key, out _);
        value = default;
        return false;
    }

    public void Set<T>(string key, T value, TimeSpan ttl)
        => _map[key] = (value!, _clock.UtcNow.Add(ttl));

    public void Remove(string key) => _map.TryRemove(key, out _);

    public void Clear() => _map.Clear();
}
