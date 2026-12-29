using System.Collections.Concurrent;
using System.Text.Json;
using Shiyu.Application.Common;
using Shiyu.Application.Stats;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Application.Ai;

/// <summary>AI 能力编排：优先真实 LLM，失败自动降级到本地模板并标注「AI 暂不可用，已降级」。</summary>
public sealed class AiService
{
    private readonly ILlmProvider _llm;
    private readonly IAiConfigResolver _resolver;
    private readonly ISettingsRepository _settings;
    private readonly IWordbookRepository _books;
    private readonly IWordRepository _words;
    private readonly IAiCacheRepository _cache;
    private readonly IStudyRepository _study;
    private readonly IAppMetaRepository _meta;
    private readonly IClock _clock;
    private readonly IAppLogger _log;

    private readonly SemaphoreSlim _flightLock = new(1, 1);
    private readonly Dictionary<string, Task<object>> _inFlight = new(StringComparer.Ordinal);
    private readonly Queue<DateTimeOffset> _rateWindow = new();
    private readonly object _rateLock = new();
    private readonly SemaphoreSlim _globalGate;
    private readonly int _rateLimitPerMinute;

    public AiService(ILlmProvider llm, IAiConfigResolver resolver, ISettingsRepository settings, IWordbookRepository books,
        IWordRepository words, IAiCacheRepository cache, IStudyRepository study, IAppMetaRepository meta,
        IClock clock, IAppLogger log, AiOptions? options = null)
    {
        _llm = llm;
        _resolver = resolver;
        _settings = settings;
        _books = books;
        _words = words;
        _cache = cache;
        _study = study;
        _meta = meta;
        _clock = clock;
        _log = log;
        var opts = options ?? new AiOptions();
        _rateLimitPerMinute = Math.Max(1, opts.RateLimitPerMinute);
        _globalGate = new SemaphoreSlim(Math.Max(1, opts.GlobalConcurrency));
    }

    private async Task<AiConnectionConfig> ResolveAsync(string userId, CancellationToken ct)
        => _resolver.Resolve(await _settings.GetAsync(userId, ct) ?? new UserSettings { UserId = userId });

    /// <summary>滑动窗口限流（默认每分钟 10 次，可由 AiOptions.RateLimitPerMinute 配置），避免误触上游限流；超限直接降级。</summary>
    private bool TryConsumeRateLimit()
    {
        var now = _clock.UtcNow;
        lock (_rateLock)
        {
            while (_rateWindow.Count > 0 && (now - _rateWindow.Peek()) > TimeSpan.FromMinutes(1))
                _rateWindow.Dequeue();
            if (_rateWindow.Count >= _rateLimitPerMinute) return false;
            _rateWindow.Enqueue(now);
            return true;
        }
    }

    private async Task<string> ResolveLevelLabelAsync(string userId, CancellationToken ct)
    {
        var level = (await _settings.GetAsync(userId, ct))?.Level;
        return level switch
        {
            "初" => "初级（A2-B1）",
            "高" => "高级（B2-C1）",
            _ => "中级（B1-B2）",
        };
    }

    /// <summary>单飞去重：同一 key 的并发请求只打一次上游。</summary>
    private async Task<T> SingleFlightAsync<T>(string key, Func<CancellationToken, Task<T>> factory, CancellationToken ct) where T : class
    {
        Task<object> task;
        TaskCompletionSource<object>? owned = null;
        await _flightLock.WaitAsync(ct);
        try
        {
            if (_inFlight.TryGetValue(key, out var existing))
            {
                task = existing;
            }
            else
            {
                // 先在锁内登记占位 Task，再在锁外执行工厂，避免工厂同步抛错时在 finally 里回头等同一把锁造成死锁
                owned = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                task = owned.Task;
                _inFlight[key] = task;
            }
        }
        finally { _flightLock.Release(); }

        if (owned is not null)
        {
            try
            {
                var value = await factory(CancellationToken.None);
                owned.TrySetResult(value);
            }
            catch (Exception ex)
            {
                owned.TrySetException(ex);
            }
            finally
            {
                await _flightLock.WaitAsync();
                try { _inFlight.Remove(key); } finally { _flightLock.Release(); }
            }
        }

        var result = await task.WaitAsync(ct);
        return (T)result;
    }

    private async Task<T?> CallLlmAsync<T>(string userId, LlmRequest request, Func<string, T?> parse, CancellationToken ct) where T : class
    {
        var cfg = await ResolveAsync(userId, ct);
        if (!cfg.IsConfigured) return null;
        if (!TryConsumeRateLimit())
        {
            _log.Warn("AI 触发本地限流，走降级模板");
            return null;
        }
        await _globalGate.WaitAsync(ct);
        try
        {
            var resp = await _llm.CompleteAsync(request, cfg, ct);
            if (resp.Degraded || string.IsNullOrWhiteSpace(resp.Content)) return null;
            return parse(resp.Content);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Error("LLM 调用失败，走降级模板", ex);
            return null;
        }
        finally { _globalGate.Release(); }
    }

    // ---------- 学习卡片增强 ----------

    public async Task<AiWordCard> ExplainWordAsync(string userId, string wordId, CancellationToken ct = default)
    {
        var word = await _words.GetByIdAsync(wordId, ct);
        if (word is null)
            return new AiWordCard("", "", "", Array.Empty<AiExample>(), "", "", true, false);

        var cacheKey = $"u:{userId}:word:{wordId}";
        var now = _clock.UtcNow;
        var cached = await _cache.GetAsync(cacheKey, now, ct);
        if (cached is not null && TryParseCard(cached.Content, word, out var cachedCard))
            return cachedCard! with { FromCache = true };

        var cfg = await ResolveAsync(userId, ct);
        if (!cfg.IsConfigured)
            return BuildFallbackCard(word);

        var card = await SingleFlightAsync(cacheKey, async token =>
        {
            var fresh = await _cache.GetAsync(cacheKey, _clock.UtcNow, token);
            if (fresh is not null && TryParseCard(fresh.Content, word, out var c2)) return c2! with { FromCache = true };

            var levelLabel = await ResolveLevelLabelAsync(userId, token);
            var parsed = await CallLlmAsync(userId, PromptBuilder.WordCard(word.Spelling, word.PhoneticUs, word.MeaningCn, word.ExampleEn, levelLabel, word.Collocation, word.Synonyms), ParseWordCard, token);
            if (parsed is null) return BuildFallbackCard(word);
            await _cache.SetAsync(new AiCacheEntry
            {
                CacheKey = cacheKey,
                Feature = "word_card",
                Content = JsonSerializer.Serialize(new PersistedCard
                {
                    Examples = parsed.Examples.Select(e => new PersistedExample { Scene = e.Scene, En = e.En, Cn = e.Cn }).ToList(),
                    MemoryTip = parsed.MemoryTip,
                    Confusable = parsed.Confusable,
                }),
                Model = cfg.Model,
                CreatedAt = _clock.UtcNow,
                ExpiresAt = _clock.UtcNow.AddDays(30),
            }, token);
            return parsed;
        }, ct);
        return card;
    }

    private static AiWordCard? ParseWordCard(string content)
        => ParseWordCardCore(content);

    private static AiWordCard? ParseWordCardCore(string content)
    {
        try
        {
            using var doc = JsonDocument.Parse(JsonText.ExtractFirstJsonObject(content)!);
            var root = doc.RootElement;
            var examples = new List<AiExample>();
            if (root.TryGetProperty("examples", out var ex) && ex.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in ex.EnumerateArray())
                {
                    examples.Add(new AiExample(Str(e, "scene"), Str(e, "en"), Str(e, "cn")));
                }
            }
            var tip = Str(root, "memoryTip");
            var confusable = Str(root, "confusable");
            if (examples.Count == 0 && tip.Length == 0 && confusable.Length == 0) return null;
            return new AiWordCard("", "", "", examples, tip, confusable, false, false);
        }
        catch { return null; }
    }

    private static bool TryParseCard(string json, Word word, out AiWordCard? card)
    {
        card = null;
        try
        {
            var parsed = JsonSerializer.Deserialize<PersistedCard>(json);
            if (parsed is null) return false;
            card = new AiWordCard(word.Spelling, word.PhoneticUs, word.MeaningCn,
                parsed.Examples.Select(e => new AiExample(e.Scene, e.En, e.Cn)).ToList(),
                parsed.MemoryTip, parsed.Confusable, false, false);
            return true;
        }
        catch { return false; }
    }

    private sealed class PersistedCard
    {
        public List<PersistedExample> Examples { get; set; } = new();
        public string MemoryTip { get; set; } = "";
        public string Confusable { get; set; } = "";
    }

    private sealed class PersistedExample
    {
        public string Scene { get; set; } = "";
        public string En { get; set; } = "";
        public string Cn { get; set; } = "";
    }

    private static AiWordCard BuildFallbackCard(Word word)
    {
        var examples = new List<AiExample>();
        if (!string.IsNullOrWhiteSpace(word.ExampleEn))
            examples.Add(new AiExample("雅思真题例句", word.ExampleEn, word.ExampleCn));
        if (examples.Count == 0)
            examples.Add(new AiExample("雅思", $"\"{word.Spelling}\" is a high-frequency IELTS synonym replacement.", "这是雅思阅读/听力中的高频同义替换考点。"));
        if (examples.Count < 2)
            examples.Add(new AiExample("商务", $"When writing a business email, try to use \"{word.Spelling}\" precisely.", "写商务邮件时，尽量准确使用这个词。"));
        var tip = string.IsNullOrWhiteSpace(word.Mnemonic) ? "可以尝试把单词拆成词根词缀记忆，或结合例句大声朗读 3 遍。" : word.Mnemonic;
        if (!string.IsNullOrWhiteSpace(word.Collocation)) tip += "\n常用搭配：" + word.Collocation;
        var confusable = !string.IsNullOrWhiteSpace(word.Synonyms)
            ? "雅思同义替换：" + word.Synonyms
            : "AI 暂不可用，已降级为本地例句与记忆提示。";
        return new AiWordCard(word.Spelling, word.PhoneticUs, word.MeaningCn, examples, tip, confusable, true, false);
    }

    // ---------- 划词查词（词典兜底） ----------

    public async Task<AiDefinition> DefineAsync(string userId, string query, CancellationToken ct = default)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0) return new AiDefinition("", "", "", "", "", "", true, false);
        if (query.Length > 200) query = query[..200];

        var cacheKey = $"u:{userId}:define:{query.ToLowerInvariant()}";
        var cached = await _cache.GetAsync(cacheKey, _clock.UtcNow, ct);
        if (cached is not null && TryReadPersistedDefinition(cached.Content, out var cachedDef))
            return cachedDef! with { Word = string.IsNullOrWhiteSpace(cachedDef.Word) ? query : cachedDef.Word, FromCache = true };

        var cfg = await ResolveAsync(userId, ct);
        if (!cfg.IsConfigured) return new AiDefinition(query, "", "", "", "", "", true, false);

        var result = await SingleFlightAsync(cacheKey, async token =>
        {
            var fresh = await _cache.GetAsync(cacheKey, _clock.UtcNow, token);
            if (fresh is not null && TryReadPersistedDefinition(fresh.Content, out var freshDef))
                return freshDef! with { Word = string.IsNullOrWhiteSpace(freshDef.Word) ? query : freshDef.Word, FromCache = true };

            var parsed = await CallLlmAsync(userId, PromptBuilder.WordDefinition(query), ParseDefinition, token);
            if (parsed is null) return new AiDefinition(query, "", "", "", "", "", true, false);
            if (string.IsNullOrWhiteSpace(parsed.Word)) parsed = parsed with { Word = query };

            var persisted = new PersistedDefinition
            {
                Word = parsed.Word,
                Phonetic = parsed.Phonetic,
                PartOfSpeech = parsed.PartOfSpeech,
                MeaningCn = parsed.MeaningCn,
                ExampleEn = parsed.ExampleEn,
                ExampleCn = parsed.ExampleCn,
            };
            await _cache.SetAsync(new AiCacheEntry
            {
                CacheKey = cacheKey,
                Feature = "word_definition",
                Content = JsonSerializer.Serialize(persisted),
                Model = cfg.Model,
                CreatedAt = _clock.UtcNow,
                ExpiresAt = _clock.UtcNow.AddDays(90),
            }, token);
            return parsed;
        }, ct);
        return result;
    }

    private static AiDefinition? ParseDefinition(string content)
    {
        try
        {
            var json = JsonText.ExtractFirstJsonObject(content);
            if (json is null) return null;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var meaning = Str(root, "meaning").Trim();
            if (meaning.Length == 0) return null;
            var word = Str(root, "word").Trim();
            var phonetic = Str(root, "phonetic").Trim();
            var pos = Str(root, "partOfSpeech").Trim();
            var exampleEn = Str(root, "exampleEn").Trim();
            var exampleCn = Str(root, "exampleCn").Trim();
            return new AiDefinition(word, TrimField(phonetic, 60), TrimField(pos, 24), TrimField(meaning, 220),
                TrimField(exampleEn, 260), TrimField(exampleCn, 220), false, false);
        }
        catch { return null; }
    }

    private static bool TryReadPersistedDefinition(string json, out AiDefinition? definition)
    {
        definition = null;
        try
        {
            var p = JsonSerializer.Deserialize<PersistedDefinition>(json);
            if (p is null || string.IsNullOrWhiteSpace(p.MeaningCn)) return false;
            definition = new AiDefinition(p.Word, p.Phonetic, p.PartOfSpeech, p.MeaningCn, p.ExampleEn, p.ExampleCn, false, false);
            return true;
        }
        catch { return false; }
    }

    private static string TrimField(string value, int max)
    {
        value = (value ?? "").Trim();
        return value.Length <= max ? value : value[..max];
    }

    private sealed class PersistedDefinition
    {
        public string Word { get; set; } = "";
        public string Phonetic { get; set; } = "";
        public string PartOfSpeech { get; set; } = "";
        public string MeaningCn { get; set; } = "";
        public string ExampleEn { get; set; } = "";
        public string ExampleCn { get; set; } = "";
    }

    // ---------- 造句批改 ----------

    public async Task<WritingFeedback> CheckWritingAsync(string userId, string sentence, string? prompt, CancellationToken ct = default)
    {
        sentence = (sentence ?? "").Trim();
        if (sentence.Length < 3) return FallbackWriting(sentence, "句子太短，先试着写一个完整的英文句子。");

        var result = await CallLlmAsync(userId, PromptBuilder.WritingCheck(sentence, prompt), ParseWriting, ct);
        // 降级批改也是一次完整的造句练习，同样计入批改次数（否则未配置 AI 时永远拿不到批改徽章）
        await TrackWritingAsync(userId, ct);
        if (result is null) return FallbackWriting(sentence, null);

        return result with { RawText = sentence };
    }

    private async Task TrackWritingAsync(string userId, CancellationToken ct)
    {
        try
        {
            var key = AchievementService.WritingCounterPrefix + userId;
            var cur = int.TryParse(await _meta.GetAsync(key, ct), out var v) ? v : 0;
            await _meta.SetAsync(key, (cur + 1).ToString(), ct);
        }
        catch { /* 统计失败不影响主流程 */ }
    }

    private static WritingFeedback? ParseWriting(string content)
    {
        try
        {
            using var doc = JsonDocument.Parse(JsonText.ExtractFirstJsonObject(content)!);
            var root = doc.RootElement;
            var score = root.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number ? Math.Clamp(s.GetDouble(), 1, 5) : 3.0;
            var comment = Str(root, "comment");
            var issues = new List<WritingIssue>();
            if (root.TryGetProperty("issues", out var iss) && iss.ValueKind == JsonValueKind.Array)
            {
                foreach (var i in iss.EnumerateArray())
                    issues.Add(new WritingIssue(Str(i, "original"), Str(i, "correction"), Str(i, "explanation")));
            }
            var better = new List<string>();
            if (root.TryGetProperty("better", out var b) && b.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in b.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString())) better.Add(x.GetString()!);
            }
            return new WritingFeedback(score, comment.Length == 0 ? "整体表达清晰。" : comment, issues, better, false, "");
        }
        catch { return null; }
    }

    public static WritingFeedback FallbackWriting(string sentence, string? reason)
    {
        var issues = new List<WritingIssue>();
        if (sentence.Contains("very like", StringComparison.OrdinalIgnoreCase))
            issues.Add(new WritingIssue("very like", "like ... very much", "very 一般不直接修饰动词 like，可用 like ... very much 或 really like"));
        if (sentence.Contains("how to", StringComparison.OrdinalIgnoreCase) && sentence.TrimEnd().EndsWith('?'))
            issues.Add(new WritingIssue("how to ...?", "How do I ...?", "疑问句需要助动词，how to 只能作陈述成分"));
        if (sentence.Contains("discuss about", StringComparison.OrdinalIgnoreCase))
            issues.Add(new WritingIssue("discuss about", "discuss", "discuss 是及物动词，后面直接接宾语，不加 about（雅思写作高频扣分点）"));
        if (sentence.Contains("In nowadays", StringComparison.OrdinalIgnoreCase) || sentence.StartsWith("Nowadays in", StringComparison.OrdinalIgnoreCase))
            issues.Add(new WritingIssue("In nowadays", "Nowadays", "nowadays 本身是副词，前面不需加 in"));
        if (System.Text.RegularExpressions.Regex.IsMatch(sentence, @"\bpeople is\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            issues.Add(new WritingIssue("people is", "people are", "people 是复数名词，谓语用 are"));
        var comment = issues.Count > 0 ? "已给出基础语法建议（AI 暂不可用，降级为本地规则检查）。" : "未发现明显低级错误（AI 暂不可用，降级为本地规则检查）。" + (reason ?? "");
        return new WritingFeedback(issues.Count == 0 ? 3.0 : 2.5, comment, issues,
            new[]
            {
                "雅思写作升级：Try linking two short sentences with a clear linker (for example, \"which\" or \"whereas\") to improve coherence.",
                "商务邮件表达：Start with a clear purpose sentence, then add the action you need from the reader.",
            }, true, sentence);
    }

    // ---------- 语境阅读 ----------

    public async Task<ReadingMaterial> CreateReadingAsync(string userId, IReadOnlyList<string> targetWords, CancellationToken ct = default)
    {
        var words = targetWords.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct().Take(5).ToList();
        if (words.Count == 0) words = new List<string> { "sustainable", "significant", "demonstrate" };

        var levelLabel = await ResolveLevelLabelAsync(userId, ct);
        var parsed = await CallLlmAsync(userId, PromptBuilder.Reading(levelLabel, words), (content) =>
        {
            try
            {
                using var doc = JsonDocument.Parse(JsonText.ExtractFirstJsonObject(content)!);
                var root = doc.RootElement;
                var text = Str(root, "text");
                if (text.Length < 20) return null;
                var qs = new List<ReadingQuestion>();
                if (root.TryGetProperty("questions", out var q) && q.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in q.EnumerateArray())
                    {
                        var opts = new List<string>();
                        if (item.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Array)
                            foreach (var x in o.EnumerateArray()) opts.Add(x.ToString());
                        if (opts.Count < 2) continue;
                        var ans = item.TryGetProperty("answerIndex", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 0;
                        qs.Add(new ReadingQuestion(Str(item, "question"), opts, Math.Clamp(ans, 0, opts.Count - 1), Str(item, "explanation")));
                    }
                }
                return new ReadingMaterial(Str(root, "title").Length == 0 ? "今天的小短文" : Str(root, "title"), text, words, qs, false);
            }
            catch { return null; }
        }, ct);

        return parsed ?? BuildFallbackReading(words);
    }

    private static ReadingMaterial BuildFallbackReading(IReadOnlyList<string> words)
    {
        var focus = words.Count > 0 ? words : new[] { "sustainable", "significant", "demonstrate" };
        var highlighted = string.Join(", ", focus.Select(w => $"**{w}**"));
        var text = "Urban planners are increasingly interested in how cities can grow without harming the environment. A recent **report** collected data from twelve cities and found that public transport and green spaces played a central role in reducing pollution. " +
                   "Researchers also noted that **policy** support matters: when governments invest in clean energy, companies are more willing to change their old habits. " +
                   $"Key IELTS-style vocabulary in this passage: {highlighted}. " +
                   "Such evidence is often used in IELTS Reading matching questions, where the writer replaces a key word with a synonym.";
        var target = focus.Where(w => text.Contains($"**{w}**", StringComparison.OrdinalIgnoreCase)).ToList();
        var questions = new List<ReadingQuestion>
        {
            new("What played a central role in reducing pollution according to the report?", new[] { "Public transport and green spaces", "Building more factories", "Moving offices out of cities" }, 0, "原文第一段：public transport and green spaces played a central role in reducing pollution。"),
            new("What makes companies more willing to change their old habits?", new[] { "Higher taxes on products", "Government investment in clean energy", "Fewer customers in cities" }, 1, "原文第二段：when governments invest in clean energy, companies are more willing to change。"),
        };
        return new ReadingMaterial("Can cities grow and stay green?", text, target, questions, true);
    }

    // ---------- 词汇测验 ----------

    public async Task<QuizSet> GenerateQuizAsync(string userId, IReadOnlyList<string> words, CancellationToken ct = default)
    {
        var pool = words.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct().Take(10).ToList();
        if (pool.Count < 2)
        {
            var states = await _study.GetAllStatesAsync(userId, ct);
            pool = states.OrderByDescending(s => s.Repetitions).Take(8).Select(s => s.WordId).ToList();
            var list = new List<string>();
            foreach (var id in pool)
            {
                var w = await _words.GetByIdAsync(id, ct);
                if (w is not null) list.Add(w.Spelling);
            }
            pool = list;
        }
        if (pool.Count < 2)
            return new QuizSet("雅思同义替换测验", new List<QuizQuestion>
            {
                new("选择 \"significant\" 最接近的同义替换", new[] { "considerable", "minor", "sudden", "temporary" }, 0, "significant = considerable，意为「相当大的、重要的」，雅思阅读常考同义替换。"),
                new("选择 \"demonstrate\" 最接近的同义替换", new[] { "hide", "show clearly", "refuse", "delay" }, 1, "demonstrate = show clearly，意为「证明、展示」。"),
                new("选择 \"sustainable\" 最接近的同义替换", new[] { "short-term", "expensive", "environmentally friendly", "rare" }, 2, "sustainable 意为「可持续的」，常与 development / growth 搭配。"),
                new("选择 \"approximately\" 最接近的同义替换", new[] { "exactly", "rarely", "quickly", "about" }, 3, "approximately = about，雅思小作文与阅读数据题高频。"),
                new("选择 \"benefit\" 最接近的同义替换", new[] { "advantage", "damage", "mistake", "delay" }, 0, "benefit = advantage，可作名词或动词表示「益处、受益」。"),
            }, true);

        var parsed = await CallLlmAsync(userId, PromptBuilder.Quiz(pool), ParseQuiz, ct);
        return parsed ?? BuildFallbackQuiz(pool);
    }

    private static QuizSet? ParseQuiz(string content)
    {
        try
        {
            using var doc = JsonDocument.Parse(JsonText.ExtractFirstJsonObject(content)!);
            var root = doc.RootElement;
            var qs = new List<QuizQuestion>();
            if (root.TryGetProperty("questions", out var q) && q.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in q.EnumerateArray())
                {
                    var opts = new List<string>();
                    if (item.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Array)
                        foreach (var x in o.EnumerateArray()) opts.Add(x.ToString());
                    if (opts.Count < 2) continue;
                    var ans = item.TryGetProperty("answerIndex", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 0;
                    qs.Add(new QuizQuestion(Str(item, "question"), opts, Math.Clamp(ans, 0, opts.Count - 1), Str(item, "explanation")));
                }
            }
            if (qs.Count == 0) return null;
            var title = Str(root, "title");
            return new QuizSet(title.Length == 0 ? "词汇测验" : title, qs, false);
        }
        catch { return null; }
    }

    private static QuizSet BuildFallbackQuiz(IReadOnlyList<string> pool)
    {
        var words = new List<Word>();
        // 本地降级：用词表 + 现成的干扰项生成简单选择题
        var qs = new List<QuizQuestion>();
        foreach (var spelling in pool.Take(5))
        {
            qs.Add(new QuizQuestion($"\"{spelling}\" 在雅思学术写作中最适合放在哪个句子？",
                new[] { $"The report uses \"{spelling}\" to describe a key trend.", $"She baked a delicious {spelling} pie.", $"The {spelling} was shining in the sky." },
                0, "AI 暂不可用，已降级为本地题库（结合学术语境判断）。"));
        }
        return new QuizSet("雅思语境测验", qs, true);
    }

    // ---------- AI 情景对话 ----------

    public async Task<StreamHandle> StartChatStreamAsync(string userId, string scene, string level, IReadOnlyList<LlmMessage> history, string userMessage, CancellationToken ct)
    {
        var cfg = await ResolveAsync(userId, ct);
        if (!cfg.IsConfigured || !TryConsumeRateLimit())
            return StreamHandle.Fallback(FallbackChatReply(scene, userMessage), !cfg.IsConfigured ? "尚未配置 AI 接口，已使用本地降级回复。" : "AI 调用过于频繁，已使用本地降级回复。");

        await _globalGate.WaitAsync(ct);
        try
        {
            var req = PromptBuilder.Chat(scene, level, history, userMessage);
            var stream = _llm.StreamAsync(req, cfg, ct);
            return StreamHandle.From(stream, () => _globalGate.Release());
        }
        catch (Exception ex)
        {
            _log.Error("AI 对话流启动失败，走降级", ex);
            _globalGate.Release();
            return StreamHandle.Fallback(FallbackChatReply(scene, userMessage), "AI 暂不可用，已使用本地降级回复。");
        }
    }

    public static string FallbackChatReply(string scene, string userMessage)
    {
        var trimmed = userMessage.Trim().TrimEnd('.', '!', '?', '。', '！');
        var clue = string.IsNullOrWhiteSpace(trimmed) ? "your idea" : trimmed;
        return scene switch
        {
            "雅思口语 Part 1" => $"That's interesting. You said \"{clue}\" — how often do you do that?\n中文提示：回答频率时可用 \"I usually ... twice a week.\"，并补一句原因。",
            "雅思口语 Part 2&3" => $"Thank you for sharing \"{clue}\". Why do you think people feel this way?\n中文提示：Part 3 可用 \"There are two main reasons. First, ... Second, ...\" 展开。",
            "雅思写作 Task 2" => $"Your point about \"{clue}\" is a good start. How would you support it with an example?\n中文提示：雅思写作可用 \"For instance, ...\" 或 \"A clear example is ...\" 举例论证。",
            "商务会议" => $"Thanks for the update on \"{clue}\". What action do we need to take next?\n中文提示：可用 \"Let's assign ... as the next step.\" 明确行动项。",
            "职场邮件与汇报" => $"Thanks for highlighting \"{clue}\". Could you clarify the timeline and the main risk?\n中文提示：邮件汇报可用 \"The main risk is ... and we plan to ...\"。",
            "商务谈判" => $"We appreciate your point about \"{clue}\", but we need better terms. What alternative can you offer?\n中文提示：谈判可用 \"If you can ..., we would be willing to ...\" 提条件交换。",
            _ => $"I see — you said \"{clue}\". Could you tell me a little more about it?\n中文提示：可以用 \"For example ...\" 展开说明。",
        };
    }

    // ---------- helpers ----------

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()) : "";
}

/// <summary>AI 流式回复句柄：正常流或降级单条流；Dispose 会归还并发额度（可重复调用）。</summary>
public sealed class StreamHandle : IDisposable
{
    public IAsyncEnumerable<string> Chunks { get; }
    public bool IsFallback { get; }
    public string? Notice { get; }
    public bool IsFromLlm { get; }
    private readonly Action? _onDispose;

    private StreamHandle(IAsyncEnumerable<string> chunks, bool isFallback, string? notice, bool isFromLlm, Action? onDispose = null)
    {
        Chunks = chunks;
        IsFallback = isFallback;
        Notice = notice;
        IsFromLlm = isFromLlm;
        _onDispose = onDispose;
    }

    public static StreamHandle From(IAsyncEnumerable<string> chunks, Action? onDispose = null)
    {
        if (onDispose is null) return new StreamHandle(chunks, false, null, true);
        var released = 0;
        void ReleaseOnce()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) onDispose();
        }
        return new StreamHandle(ReleaseOnComplete(chunks, ReleaseOnce), false, null, true, ReleaseOnce);
    }

    public static StreamHandle Fallback(string reply, string notice)
        => new(AsSingleChunk(reply), true, notice, false);

    public void Dispose() => _onDispose?.Invoke();

    private static async IAsyncEnumerable<string> ReleaseOnComplete(IAsyncEnumerable<string> source, Action release)
    {
        try
        {
            await foreach (var chunk in source.ConfigureAwait(false))
                yield return chunk;
        }
        finally
        {
            release();
        }
    }

    private static async IAsyncEnumerable<string> AsSingleChunk(string text)
    {
        await Task.CompletedTask;
        yield return text;
    }
}
