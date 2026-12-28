using System.Text.RegularExpressions;

namespace Shiyu.Application.Study;

public sealed record SpeakingEvaluation(
    int Score, bool Passed, string Feedback, double TextSimilarity, double Confidence);

/// <summary>
/// 口语跟读纯函数评测：把识别文本与目标文本做词级/字符级相似度比较，再结合识别置信度给出 0~100 分。
/// 只判断「读出的内容是否接近目标 + 引擎置信度」，不等同于逐音素发音评测。
/// </summary>
public static class SpeakingEvaluator
{
    private static readonly Regex TokenRegex = new(@"[A-Za-z0-9']+", RegexOptions.Compiled);

    public static SpeakingEvaluation Evaluate(string? expected, string? recognized, double confidence)
    {
        var target = Normalize(expected);
        var actual = Normalize(recognized);
        var conf = double.IsNaN(confidence) || double.IsInfinity(confidence) ? 0 : Math.Clamp(confidence, 0, 1);
        if (target.Length == 0)
            return new SpeakingEvaluation(0, false, "缺少跟读文本", 0, conf);
        if (actual.Length == 0)
            return new SpeakingEvaluation(0, false, "没有听清，先听示范再读一遍", 0, conf);

        var targetTokens = Tokenize(target);
        var actualTokens = Tokenize(actual);
        if (targetTokens.Count == 0 || actualTokens.Count == 0)
            return new SpeakingEvaluation(0, false, "没有听清，先听示范再读一遍", 0, conf);

        var similarity = targetTokens.Count == 1 && actualTokens.Count == 1
            ? CharSimilarity(targetTokens[0], actualTokens[0])
            : TokenSimilarity(targetTokens, actualTokens);

        var score = (int)Math.Round(Math.Clamp(similarity * 0.75 + conf * 0.25, 0, 1) * 100);
        var singleWord = targetTokens.Count == 1;
        var passed = similarity >= (singleWord ? 0.85 : 0.65) && score >= (singleWord ? 62 : 66);

        var feedback = passed
            ? score >= 85
                ? "发音很标准，继续保持！"
                : "读得不错，基本准确，注意重音与连读"
            : similarity >= 0.5
                ? "听到了部分内容，对照示范再慢读一遍"
                : "和示范差距较大，先听示范再跟读";

        return new SpeakingEvaluation(score, passed, feedback, similarity, conf);
    }

    /// <summary>目标文本与识别文本的相似度（0~1）：单字按字符相似度，多词按词级编辑距离。</summary>
    public static double Similarity(string? expected, string? recognized)
    {
        var target = Normalize(expected);
        var actual = Normalize(recognized);
        if (target.Length == 0 || actual.Length == 0) return 0;
        var targetTokens = Tokenize(target);
        var actualTokens = Tokenize(actual);
        if (targetTokens.Count == 0 || actualTokens.Count == 0) return 0;
        return targetTokens.Count == 1 && actualTokens.Count == 1
            ? CharSimilarity(targetTokens[0], actualTokens[0])
            : TokenSimilarity(targetTokens, actualTokens);
    }

    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return Regex.Replace(text.Trim().ToLowerInvariant(), @"\s+", " ");
    }

    private static List<string> Tokenize(string normalized)
        => TokenRegex.Matches(normalized).Select(m => m.Value).Where(t => t.Length > 0).ToList();

    private static double TokenSimilarity(IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        var distance = Levenshtein(expected, actual);
        return Math.Clamp(1.0 - (double)distance / Math.Max(expected.Count, actual.Count), 0, 1);
    }

    private static double CharSimilarity(string expected, string actual)
    {
        var a = expected.Select(c => c.ToString()).ToList();
        var b = actual.Select(c => c.ToString()).ToList();
        var distance = Levenshtein(a, b);
        return Math.Clamp(1.0 - (double)distance / Math.Max(expected.Length, actual.Length), 0, 1);
    }

    private static int Levenshtein(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var prev = new int[b.Count + 1];
        var cur = new int[b.Count + 1];
        for (var j = 0; j <= b.Count; j++) prev[j] = j;
        for (var i = 1; i <= a.Count; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Count; j++)
            {
                var cost = string.Equals(a[i - 1], b[j - 1], StringComparison.Ordinal) ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Count];
    }
}
