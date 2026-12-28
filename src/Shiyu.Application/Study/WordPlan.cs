namespace Shiyu.Application.Study;

/// <summary>词卡学习按词数排课的档位与归一化规则。</summary>
public static class WordPlan
{
    public const int DefaultWords = 60;
    public const int MinWords = 10;
    public const int MaxWords = 300;

    public static readonly IReadOnlyList<int> Presets = new[] { 30, 60, 100, 150 };

    public static int Normalize(int words)
        => Math.Clamp(words <= 0 ? DefaultWords : words, MinWords, MaxWords);

    public static int NearestPreset(int words)
    {
        var target = Normalize(words);
        var best = Presets[0];
        var bestDiff = Math.Abs(target - best);
        foreach (var p in Presets)
        {
            var diff = Math.Abs(target - p);
            if (diff < bestDiff)
            {
                best = p;
                bestDiff = diff;
            }
        }
        return best;
    }
}
