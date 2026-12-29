using System.Collections.Concurrent;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Application.Common;

public sealed record OperationResult<T>(bool Success, T? Value, string? Error)
{
    public static OperationResult<T> Ok(T value) => new(true, value, null);
    public static OperationResult<T> Fail(string error) => new(false, default, error);
}

public sealed record ReviewCompletedEvent(string UserId, string WordId, ReviewRating Rating, bool WasNew, bool BecameMastered);

/// <summary>进程内领域事件总线：发布方与订阅方完全解耦，订阅者异常不影响发布方。</summary>
public sealed class InMemoryEventBus : IEventBus
{
    private readonly ConcurrentDictionary<Type, List<Delegate>> _handlers = new();
    private readonly object _lock = new();
    private readonly IAppLogger? _log;

    public InMemoryEventBus(IAppLogger? log = null) => _log = log;

    public void Publish<T>(T evt) where T : notnull
    {
        if (!_handlers.TryGetValue(typeof(T), out var list)) return;
        Delegate[] snapshot;
        lock (_lock) snapshot = list.ToArray();
        foreach (var d in snapshot)
        {
            if (d is Action<T> h)
            {
                try { h(evt); }
                catch (Exception ex) { _log?.Error("事件订阅者异常", ex); /* 订阅者异常不影响主流程 */ }
            }
        }
    }

    public IDisposable Subscribe<T>(Action<T> handler) where T : notnull
    {
        lock (_lock)
        {
            var list = _handlers.GetOrAdd(typeof(T), _ => new List<Delegate>());
            list.Add(handler);
        }
        return new Unsubscriber<T>(this, handler);
    }

    private void Remove<T>(Action<T> handler)
    {
        lock (_lock)
        {
            if (_handlers.TryGetValue(typeof(T), out var list)) list.Remove(handler);
        }
    }

    private sealed class Unsubscriber<T> : IDisposable where T : notnull
    {
        private readonly InMemoryEventBus _bus;
        private readonly Action<T> _handler;
        public Unsubscriber(InMemoryEventBus bus, Action<T> handler) { _bus = bus; _handler = handler; }
        public void Dispose() => _bus.Remove(_handler);
    }
}

/// <summary>本地自然日换算（按本机时区），用于打卡、连续天数与每日统计。</summary>
public static class LocalDay
{
    public static DateTimeOffset StartUtc(DateTimeOffset utcNow)
    {
        var local = TimeZoneInfo.ConvertTime(utcNow, TimeZoneInfo.Local);
        var date = local.Date;
        var offset = TimeZoneInfo.Local.GetUtcOffset(date);
        return new DateTimeOffset(date, offset).ToUniversalTime();
    }

    public static DateOnly LocalDate(DateTimeOffset utc)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.Local).DateTime);

    public static DateTimeOffset StartUtcOf(DateOnly date)
    {
        var dt = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(dt, TimeZoneInfo.Local.GetUtcOffset(dt)).ToUniversalTime();
    }

    public static string WeekdayShort(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日",
    };
}

public static class JsonText
{
    /// <summary>从模型返回文本中提取第一个完整 JSON 对象（容忍 markdown 代码块包裹）。</summary>
    public static string? ExtractFirstJsonObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var start = text.IndexOf('{');
        if (start < 0) return null;
        var depth = 0;
        var inString = false;
        var escape = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"') inString = true;
            else if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return text.Substring(start, i - start + 1);
            }
        }
        return null;
    }
}
