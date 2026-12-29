using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shiyu.Domain;

namespace Shiyu.Application.Lexicon;

/// <summary>CSV / JSON 词书导入解析：逐行校验，错误行单独报告，不影响其他行。</summary>
public static class WordImportParser
{
    private static readonly Regex SpellingRegex = new(@"^[A-Za-z][A-Za-z\-' ]{0,40}$", RegexOptions.Compiled);

    public static (List<Word> Words, List<string> Errors) Parse(string fileName, string content)
    {
        var errors = new List<string>();
        var words = new List<Word>();
        if (string.IsNullOrWhiteSpace(content)) return (words, new List<string> { "文件内容为空" });

        if (fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || content.TrimStart().StartsWith('[') || content.TrimStart().StartsWith('{'))
            ParseJson(content, words, errors);
        else
            ParseCsv(content, words, errors);

        // 文件内去重
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deduped = new List<Word>();
        foreach (var w in words)
        {
            if (seen.Add(w.Spelling.Trim().ToLowerInvariant())) deduped.Add(w);
        }
        return (deduped, errors);
    }

    private static void ParseCsv(string content, List<Word> words, List<string> errors)
    {
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var startIndex = 0;
        // 表头探测：只看第一列是否等于常见表头名，避免首行单词含 word 子串（如 password）被误当表头丢弃
        var firstLine = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
        if (firstLine is not null)
        {
            var firstCol = Get(SplitCsvLine(firstLine.Trim()), 0).Trim().TrimStart('\uFEFF').ToLowerInvariant();
            if (firstCol is "word" or "spelling" or "english" or "单词" or "词汇" or "英文")
                startIndex = Array.IndexOf(lines, firstLine) + 1;
        }

        for (var i = startIndex; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (string.IsNullOrEmpty(line)) continue;
            var lineNo = i + 1;
            var cols = SplitCsvLine(line);
            try
            {
                var spelling = Get(cols, 0).Trim();
                if (spelling.Length == 0) { errors.Add($"第 {lineNo} 行：缺少单词"); continue; }
                if (!SpellingRegex.IsMatch(spelling)) { errors.Add($"第 {lineNo} 行：单词 \"{spelling}\" 格式不合法（仅允许字母、连字符、撇号、空格）"); continue; }
                var meaning = Get(cols, 3).Trim();
                if (meaning.Length == 0) { errors.Add($"第 {lineNo} 行：缺少中文释义"); continue; }

                words.Add(new Word
                {
                    Spelling = spelling,
                    PhoneticUk = Get(cols, 1).Trim(),
                    PhoneticUs = Get(cols, 1).Trim(),
                    PartOfSpeech = Get(cols, 2).Trim(),
                    MeaningCn = meaning,
                    ExampleEn = Get(cols, 4).Trim(),
                    ExampleCn = Get(cols, 5).Trim(),
                    Mnemonic = Get(cols, 6).Trim(),
                    Difficulty = int.TryParse(Get(cols, 7).Trim(), out var d) ? Math.Clamp(d, 1, 5) : 2,
                });
            }
            catch (Exception ex)
            {
                errors.Add($"第 {lineNo} 行：解析失败（{ex.Message}）");
            }
        }
    }

    private static void ParseJson(string content, List<Word> words, List<string> errors)
    {
        try
        {
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            JsonElement array;
            if (root.ValueKind == JsonValueKind.Array) array = root;
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("words", out var w) && w.ValueKind == JsonValueKind.Array) array = w;
            else { errors.Add("JSON 格式不合法：需要单词数组，或包含 words 数组的对象"); return; }

            var index = 0;
            foreach (var item in array.EnumerateArray())
            {
                index++;
                if (item.ValueKind != JsonValueKind.Object) { errors.Add($"第 {index} 项：不是对象"); continue; }
                var spelling = GetJson(item, "spelling", "word", "单词").Trim();
                if (spelling.Length == 0) { errors.Add($"第 {index} 项：缺少单词"); continue; }
                if (!SpellingRegex.IsMatch(spelling)) { errors.Add($"第 {index} 项：单词 \"{spelling}\" 格式不合法"); continue; }
                var meaning = GetJson(item, "meaning", "meaningCn", "meaning_cn", "释义").Trim();
                if (meaning.Length == 0) { errors.Add($"第 {index} 项（{spelling}）：缺少中文释义"); continue; }

                var phonetic = GetJson(item, "phonetic", "phoneticUs", "phonetic_uk", "音标").Trim();
                words.Add(new Word
                {
                    Spelling = spelling,
                    PhoneticUk = GetJson(item, "phoneticUk", "phonetic_uk").Trim() is { Length: > 0 } uk ? uk : phonetic,
                    PhoneticUs = GetJson(item, "phoneticUs", "phonetic_us").Trim() is { Length: > 0 } us ? us : phonetic,
                    PartOfSpeech = GetJson(item, "partOfSpeech", "part_of_speech", "pos", "词性").Trim(),
                    MeaningCn = meaning,
                    ExampleEn = GetJson(item, "exampleEn", "example_en", "example", "例句").Trim(),
                    ExampleCn = GetJson(item, "exampleCn", "example_cn", "例句翻译").Trim(),
                    Mnemonic = GetJson(item, "mnemonic", "助记").Trim(),
                    Difficulty = int.TryParse(GetJson(item, "difficulty", "难度"), out var d) ? Math.Clamp(d, 1, 5) : 2,
                });
            }
        }
        catch (JsonException ex)
        {
            errors.Add($"JSON 解析失败：{ex.Message}");
        }
    }

    private static string GetJson(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            if (item.TryGetProperty(name, out var v))
            {
                if (v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
                if (v.ValueKind == JsonValueKind.Number) return v.ToString();
            }
        }
        return "";
    }

    private static string Get(string[] cols, int index) => index < cols.Length ? cols[index] : "";

    private static string[] SplitCsvLine(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else inQuotes = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { result.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        result.Add(sb.ToString());
        return result.ToArray();
    }
}
