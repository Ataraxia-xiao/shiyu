using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Infrastructure.Data;

/// <summary>
/// 内置基础英汉词典：首次使用时从嵌入资源加载到内存，支持精确查词、词形变化还原和前缀推荐。
/// 数据来源：ECDICT（常用 15,000 词精简版），不依赖网络。
/// </summary>
public sealed class EmbeddedDictionary : IDictionaryStore
{
    private readonly Lazy<Store> _store = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    public int Count => _store.Value.Entries.Count;

    public DictionaryEntry? LookupExact(string word)
    {
        var key = Normalize(word);
        if (key.Length == 0) return null;
        return _store.Value.Exact.TryGetValue(key, out var entry) ? entry : null;
    }

    public DictionaryHit? Lookup(string word)
    {
        var key = Normalize(word);
        if (key.Length == 0) return null;
        var store = _store.Value;
        if (store.Exact.TryGetValue(key, out var entry))
            return new DictionaryHit(entry, key, false);
        if (store.Forms.TryGetValue(key, out var baseWord) && store.Exact.TryGetValue(baseWord, out var baseEntry))
            return new DictionaryHit(baseEntry, key, true);
        return null;
    }

    public IReadOnlyList<DictionaryEntry> Suggest(string query, int limit)
    {
        var key = Normalize(query);
        if (key.Length == 0 || limit <= 0) return Array.Empty<DictionaryEntry>();
        var store = _store.Value;
        return store.Entries
            .Where(e => e.Word.StartsWith(key, StringComparison.OrdinalIgnoreCase) ||
                        e.Word.Contains(key, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Word.StartsWith(key, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(e => e.Word.Length)
            .ThenBy(e => e.Word, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Clamp(limit, 1, 20))
            .ToList();
    }

    private static string Normalize(string? value)
        => (value ?? "").Trim().Replace('’', '\'').ToLowerInvariant();

    private static Store Load()
    {
        var assembly = typeof(EmbeddedDictionary).Assembly;
        var resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("common-dictionary.json", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("未找到内置基础词典资源 common-dictionary.json");
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("无法读取内置基础词典资源");
        var seed = JsonSerializer.Deserialize<List<SeedEntry>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? new List<SeedEntry>();

        var entries = new List<DictionaryEntry>(seed.Count);
        var exact = new Dictionary<string, DictionaryEntry>(seed.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var s in seed)
        {
            var word = Normalize(s.Word);
            if (word.Length == 0) continue;
            var entry = new DictionaryEntry
            {
                Word = word,
                Phonetic = (s.Phonetic ?? "").Trim(),
                PartOfSpeech = (s.PartOfSpeech ?? "").Trim(),
                MeaningCn = (s.MeaningCn ?? "").Trim(),
                Forms = (s.Forms ?? "").Trim(),
            };
            if (entry.MeaningCn.Length == 0) continue;
            if (exact.ContainsKey(word)) continue;
            entries.Add(entry);
            exact[word] = entry;
        }

        var forms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Forms)) continue;
            foreach (var form in entry.Forms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (form.Length == 0 || form == entry.Word) continue;
                if (!exact.ContainsKey(form)) forms.TryAdd(form, entry.Word);
            }
        }

        return new Store(entries, exact, forms);
    }

    private sealed class Store
    {
        public Store(List<DictionaryEntry> entries, Dictionary<string, DictionaryEntry> exact, Dictionary<string, string> forms)
        {
            Entries = entries;
            Exact = exact;
            Forms = forms;
        }

        public List<DictionaryEntry> Entries { get; }
        public Dictionary<string, DictionaryEntry> Exact { get; }
        public Dictionary<string, string> Forms { get; }
    }

    private sealed class SeedEntry
    {
        [JsonPropertyName("w")] public string? Word { get; set; }
        [JsonPropertyName("p")] public string? Phonetic { get; set; }
        [JsonPropertyName("pos")] public string? PartOfSpeech { get; set; }
        [JsonPropertyName("m")] public string? MeaningCn { get; set; }
        [JsonPropertyName("f")] public string? Forms { get; set; }
    }
}
