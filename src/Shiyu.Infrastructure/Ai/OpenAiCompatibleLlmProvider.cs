using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Infrastructure.Ai;

/// <summary>OpenAI 兼容 Chat Completions 客户端：支持非流式与 SSE 流式；超时与错误统一返回降级信号。</summary>
public sealed class OpenAiCompatibleLlmProvider : ILlmProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly string _fallbackBaseUrl;
    private readonly string _fallbackApiKey;
    private readonly string _fallbackModel;

    public OpenAiCompatibleLlmProvider(string? fallbackBaseUrl = null, string? fallbackApiKey = null, string? fallbackModel = null)
    {
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _fallbackBaseUrl = fallbackBaseUrl ?? "";
        _fallbackApiKey = fallbackApiKey ?? "";
        _fallbackModel = fallbackModel ?? "";
    }

    private static string Endpoint(AiConnectionConfig cfg)
    {
        var baseUrl = cfg.BaseUrl.Trim().TrimEnd('/');
        if (baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return baseUrl;
        if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return baseUrl + "/chat/completions";
        return baseUrl + "/v1/chat/completions";
    }

    private static object BuildBody(LlmRequest request, AiConnectionConfig cfg, bool stream)
    {
        var messages = request.Messages.Select(m => new Dictionary<string, object> { ["role"] = m.Role, ["content"] = m.Content }).ToArray();
        var body = new Dictionary<string, object>
        {
            ["model"] = cfg.Model,
            ["messages"] = messages,
            ["temperature"] = request.Temperature,
            ["max_tokens"] = request.MaxTokens,
            ["stream"] = stream,
        };
        return body;
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, AiConnectionConfig config, CancellationToken ct = default)
    {
        if (!config.IsConfigured)
            return new LlmResponse("", config.Model, true, "AI 未配置");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Max(3000, config.TimeoutMs));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint(config));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
            req.Content = new StringContent(JsonSerializer.Serialize(BuildBody(request, config, false)), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            var text = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            if (!resp.IsSuccessStatusCode)
                return new LlmResponse("", config.Model, true, $"HTTP {(int)resp.StatusCode}");
            using var doc = JsonDocument.Parse(text);
            var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
            return new LlmResponse(content, config.Model, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 调用方主动取消：向上传播，不伪装成超时降级
            throw;
        }
        catch (OperationCanceledException)
        {
            return new LlmResponse("", config.Model, true, "请求超时");
        }
        catch (Exception ex)
        {
            return new LlmResponse("", config.Model, true, ex.Message);
        }
    }

    public async IAsyncEnumerable<string> StreamAsync(LlmRequest request, AiConnectionConfig config, [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (!config.IsConfigured) yield break;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Max(3000, config.TimeoutMs));

        using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint(config));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        req.Headers.Accept.ParseAdd("text/event-stream");
        req.Content = new StringContent(JsonSerializer.Serialize(BuildBody(request, config, true)), Encoding.UTF8, "application/json");

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("请求超时");
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"上游返回 HTTP {(int)resp.StatusCode}");

            await using var stream = await resp.Content.ReadAsStreamAsync(timeoutCts.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var idleTimeoutMs = Math.Max(10000, config.TimeoutMs);
            while (true)
            {
                // 每次读取前重置空闲超时，避免长回复被整体超时截断
                timeoutCts.CancelAfter(idleTimeoutMs);
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException("流式读取超时");
                }

                if (line is null) break;
                if (line.Length == 0 || line.StartsWith(':')) continue;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line["data:".Length..].Trim();
                if (data == "[DONE]") break;

                string? delta = null;
                try
                {
                    using var doc = JsonDocument.Parse(data);
                    if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                    {
                        var c0 = choices[0];
                        if (c0.TryGetProperty("delta", out var d) && d.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String)
                            delta = contentEl.GetString();
                    }
                }
                catch { /* 忽略单条坏数据 */ }
                if (!string.IsNullOrEmpty(delta)) yield return delta;
            }
        }
    }

    public void Dispose() => _http.Dispose();
}
