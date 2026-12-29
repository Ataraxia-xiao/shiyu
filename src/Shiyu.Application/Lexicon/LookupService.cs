using System.Text;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.Application.Lexicon;

public sealed record LookupSuggestion(string Word, string MeaningCn);

public sealed record LookupResult(
    string Query,
    string Word,
    string PhoneticUk,
    string PhoneticUs,
    string PartOfSpeech,
    string MeaningCn,
    string ExampleEn,
    string ExampleCn,
    string Collocation,
    string Synonyms,
    string Mnemonic,
    bool Found,
    string Source,
    bool FromInflection,
    string Lemma,
    IReadOnlyList<LookupSuggestion> Suggestions)
{
    public static LookupResult NotFound(string query, IReadOnlyList<LookupSuggestion>? suggestions = null)
        => new(query, query, "", "", "", "", "", "", "", "", "", false, "未收录", false, "",
            suggestions ?? Array.Empty<LookupSuggestion>());
}

/// <summary>阅读划词查词：优先词书词库（含例句搭配），其次内置基础词典（支持词形还原），未收录时给出近似词建议。</summary>
public sealed class LookupService
{
    private const string BasicDictionaryLabel = "基础词典";

    private readonly IWordRepository _words;
    private readonly IWordbookRepository _books;
    private readonly IDictionaryStore _dictionary;

    public LookupService(IWordRepository words, IWordbookRepository books, IDictionaryStore dictionary)
    {
        _words = words;
        _books = books;
        _dictionary = dictionary;
    }

    public int BasicDictionaryCount => _dictionary.Count;

    public async Task<LookupResult> LookupAsync(string rawSelection, CancellationToken ct = default)
    {
        var query = SelectionWordExtractor.NormalizeSelection(rawSelection);
        if (query.Length == 0) return LookupResult.NotFound("");

        var term = query.ToLowerInvariant();
        var isPhrase = term.Contains(' ');

        // 1) 词书词库精确匹配（覆盖全部内置/自建词书，不要求已加入学习计划）
        var exactWord = await _words.GetBySpellingAsync(term, ct);
        if (exactWord is not null && exactWord.MeaningCn.Length > 0)
            return FromWord(query, exactWord, "词书词库", fromInflection: false, lemma: "");

        if (!isPhrase)
        {
            var lemmas = SelectionWordExtractor.LemmaCandidates(term);

            // 2) 基础词典精确匹配：若该拼写本身是某个原形的变形（如 studied/running），优先还原到原形
            var dictExact = _dictionary.LookupExact(term);
            if (dictExact is not null)
            {
                foreach (var lemma in lemmas)
                {
                    var baseEntry = _dictionary.LookupExact(lemma);
                    if (baseEntry is null || !baseEntry.HasForm(term)) continue;
                    var baseWord = await _words.GetBySpellingAsync(lemma, ct);
                    if (baseWord is not null && baseWord.MeaningCn.Length > 0)
                        return FromWord(query, baseWord, "词书词库", fromInflection: true, lemma: baseWord.Spelling);
                    return FromDictionary(query, baseEntry, fromInflection: true);
                }
                return FromDictionary(query, dictExact, fromInflection: false);
            }

            // 3) 词形还原后查词书词库
            foreach (var lemma in lemmas)
            {
                var w = await _words.GetBySpellingAsync(lemma, ct);
                if (w is not null && w.MeaningCn.Length > 0)
                    return FromWord(query, w, "词书词库", fromInflection: true, lemma: w.Spelling);
            }

            // 4) 基础词典按变形表还原（went → go、children → child 等不规则变化）
            var hit = _dictionary.Lookup(term);
            if (hit is not null)
                return FromDictionary(query, hit.Entry, fromInflection: hit.FromInflection || !string.Equals(hit.Entry.Word, term, StringComparison.OrdinalIgnoreCase));

            // 5) 词形还原后查基础词典（规则变化兜底）
            foreach (var lemma in lemmas)
            {
                var entry = _dictionary.LookupExact(lemma);
                if (entry is not null)
                    return FromDictionary(query, entry, fromInflection: true);
            }
        }
        else
        {
            // 短语：先尝试基础词典别名/精确匹配
            var hit = _dictionary.Lookup(term);
            if (hit is not null) return FromDictionary(query, hit.Entry, fromInflection: hit.FromInflection);
        }

        return LookupResult.NotFound(query, await BuildSuggestionsAsync(term, ct));
    }

    private LookupResult FromWord(string query, Word w, string source, bool fromInflection, string lemma)
        => new(query, w.Spelling, w.PhoneticUk, w.PhoneticUs, w.PartOfSpeech, w.MeaningCn,
            w.ExampleEn, w.ExampleCn, w.Collocation, w.Synonyms, w.Mnemonic,
            true, source, fromInflection, lemma, Array.Empty<LookupSuggestion>());

    private static LookupResult FromDictionary(string query, DictionaryEntry e, bool fromInflection)
        => new(query, e.Word, e.Phonetic, e.Phonetic, e.PartOfSpeech, e.MeaningCn,
            "", "", "", "", "", true, BasicDictionaryLabel, fromInflection, fromInflection ? e.Word : "",
            Array.Empty<LookupSuggestion>());

    private async Task<IReadOnlyList<LookupSuggestion>> BuildSuggestionsAsync(string term, CancellationToken ct)
    {
        var result = new List<LookupSuggestion>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in _dictionary.Suggest(term, 5))
        {
            if (seen.Add(e.Word))
                result.Add(new LookupSuggestion(e.Word, ShortMeaning(e.MeaningCn)));
        }
        try
        {
            var bookWords = await _books.SearchWordsAsync(term, 5, ct);
            foreach (var w in bookWords)
            {
                if (seen.Add(w.Spelling))
                    result.Add(new LookupSuggestion(w.Spelling, ShortMeaning(w.MeaningCn)));
            }
        }
        catch { /* 建议失败不影响查词主流程 */ }
        return result.Take(6).ToList();
    }

    private static string ShortMeaning(string meaning)
    {
        var text = (meaning ?? "").Replace("\r", "").Replace("\n", "；").Trim();
        return text.Length <= 42 ? text : text[..41] + "…";
    }
}

/// <summary>从段落文本/鼠标位置提取英文单词，并为常见词形变化生成原形候选。</summary>
public static class SelectionWordExtractor
{
    public static string ExtractWordAt(string? text, int index)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (index < 0) index = 0;
        if (index >= text.Length) index = text.Length - 1;
        if (index < 0) return "";

        // 命中空白/标点时，优先尝试左侧字符（鼠标落在词尾右侧很常见）
        if (!IsWordChar(text[index]) && index > 0 && IsWordChar(text[index - 1])) index--;

        if (!IsWordChar(text[index])) return "";
        var start = index;
        while (start > 0 && IsWordChar(text[start - 1])) start--;
        var end = index;
        while (end + 1 < text.Length && IsWordChar(text[end + 1])) end++;
        return TrimWordPunctuation(text.Substring(start, end - start + 1));
    }

    public static string NormalizeSelection(string? raw)
    {
        var text = (raw ?? "").Replace('’', '\'').Replace('‘', '\'').Replace('\u00A0', ' ').Trim();
        if (text.Length == 0) return "";
        // 去掉首尾标点；保留词内连字符和撇号
        var sb = new StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch)) sb.Append(' ');
            else if (char.IsLetterOrDigit(ch) || ch == '\'' || ch == '-') sb.Append(ch);
            else if (sb.Length > 0) break;
            else continue;
        }
        var cleaned = sb.ToString().Trim().Trim('\'', '-');
        cleaned = TrimWordPunctuation(cleaned);
        while (cleaned.Contains("  ")) cleaned = cleaned.Replace("  ", " ");
        // 所有格：student's / students' → student / students
        if (cleaned.EndsWith("'s", StringComparison.OrdinalIgnoreCase) && cleaned.Length > 2)
            cleaned = cleaned[..^2];
        else if (cleaned.EndsWith('\'') && cleaned.Length > 1)
            cleaned = cleaned[..^1];
        return cleaned;
    }

    /// <summary>返回常见规则词形变化对应的原形候选（按可信度排序）。</summary>
    public static IReadOnlyList<string> LemmaCandidates(string word)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? candidate, int minLength = 2)
        {
            if (string.IsNullOrEmpty(candidate) || candidate.Length < minLength) return;
            if (string.Equals(candidate, word, StringComparison.OrdinalIgnoreCase)) return;
            if (seen.Add(candidate)) list.Add(candidate);
        }

        var w = word.ToLowerInvariant();

        // 第三人称单数 / 名词复数
        if (w.Length > 4 && w.EndsWith("ies", StringComparison.Ordinal)) Add(w[..^3] + "y");
        if (w.Length > 3 && w.EndsWith("es", StringComparison.Ordinal))
        {
            // 先尝试只去掉 s（notes → note、cares → care、lives → live），再处理 -ves 与嘶音结尾的 -es
            Add(w[..^1]);
            if (w.Length > 4 && w.EndsWith("ves", StringComparison.Ordinal))
            {
                Add(w[..^3] + "f");
                Add(w[..^3] + "fe");
            }
            var stem = w[..^2];
            if (stem.EndsWith("s", StringComparison.Ordinal) || stem.EndsWith("x", StringComparison.Ordinal) ||
                stem.EndsWith("z", StringComparison.Ordinal) || stem.EndsWith("ch", StringComparison.Ordinal) ||
                stem.EndsWith("sh", StringComparison.Ordinal))
                Add(stem);
        }
        if (w.Length > 3 && w.EndsWith("s", StringComparison.Ordinal) && !w.EndsWith("ss", StringComparison.Ordinal))
            Add(w[..^1]);

        // 过去式 / 过去分词
        if (w.Length > 4 && w.EndsWith("ied", StringComparison.Ordinal)) Add(w[..^3] + "y");
        if (w.Length > 3 && w.EndsWith("ed", StringComparison.Ordinal))
        {
            Add(w[..^2]);
            Add(w[..^1]);
            AddDoubleConsonantReduced(w[..^2], seen, list);
            if (w.Length > 4 && w[^3] == w[^4] && IsConsonant(w[^3])) Add(w[..^3]);
        }

        // 现在分词 / 动名词
        if (w.Length > 5 && w.EndsWith("ying", StringComparison.Ordinal)) Add(w[..^4] + "ie");
        if (w.Length > 4 && w.EndsWith("ing", StringComparison.Ordinal))
        {
            Add(w[..^3]);
            Add(w[..^3] + "e");
            AddDoubleConsonantReduced(w[..^3], seen, list);
            if (w.Length > 5 && w[^4] == w[^5] && IsConsonant(w[^4])) Add(w[..^4]);
        }

        // 比较级 / 最高级
        if (w.Length > 4 && w.EndsWith("ier", StringComparison.Ordinal)) Add(w[..^3] + "y");
        if (w.Length > 5 && w.EndsWith("iest", StringComparison.Ordinal)) Add(w[..^4] + "y");
        if (w.Length > 4 && w.EndsWith("er", StringComparison.Ordinal))
        {
            Add(w[..^2]);
            Add(w[..^1]);
            AddDoubleConsonantReduced(w[..^2], seen, list);
        }
        if (w.Length > 5 && w.EndsWith("est", StringComparison.Ordinal))
        {
            Add(w[..^3]);
            Add(w[..^2]);
            AddDoubleConsonantReduced(w[..^3], seen, list);
        }

        // 副词（可信度略低，放在最后）
        if (w.Length > 4 && w.EndsWith("ily", StringComparison.Ordinal)) Add(w[..^3] + "y");
        if (w.Length > 4 && w.EndsWith("ly", StringComparison.Ordinal))
        {
            Add(w[..^2]);
            if (w.EndsWith("ally", StringComparison.Ordinal)) Add(w[..^4] + "al");
        }

        return list;
    }

    private static void AddDoubleConsonantReduced(string stem, HashSet<string> seen, List<string> list)
    {
        if (stem.Length >= 3 && stem[^1] == stem[^2] && IsConsonant(stem[^1]))
        {
            var reduced = stem[..^1];
            if (seen.Add(reduced)) list.Add(reduced);
        }
    }

    private static bool IsWordChar(char ch) => char.IsLetter(ch) || ch == '\'' || ch == '-' || ch == '’';

    private static bool IsConsonant(char ch)
    {
        ch = char.ToLowerInvariant(ch);
        return ch is >= 'a' and <= 'z' && ch is not ('a' or 'e' or 'i' or 'o' or 'u');
    }

    private static string TrimWordPunctuation(string word)
        => (word ?? "").Trim().Trim('\'', '-', '’', '‘');
}
