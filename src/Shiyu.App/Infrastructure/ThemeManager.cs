using System.Windows;
using System.Windows.Media;

namespace Shiyu.App.Infrastructure;

/// <summary>主题切换：直接替换应用级画刷资源，所有 DynamicResource 引用即时刷新。</summary>
public static class ThemeManager
{
    private static readonly Dictionary<string, string> Light = new()
    {
        ["BgBrush"] = "#F6F4EE", ["SurfaceBrush"] = "#FFFFFF", ["Surface2Brush"] = "#FBFAF6",
        ["InkBrush"] = "#1C2421", ["MutedBrush"] = "#6B7570", ["FaintBrush"] = "#9AA39E",
        ["PrimaryBrush"] = "#1F6F5C", ["PrimaryHoverBrush"] = "#185A4B", ["PrimarySoftBrush"] = "#E3F0EB",
        ["AmberBrush"] = "#D98E2B", ["AmberSoftBrush"] = "#FBF0DF",
        ["RoseBrush"] = "#C95B5B", ["RoseSoftBrush"] = "#F8E7E5", ["VioletBrush"] = "#5A6EA8",
        ["LineBrush"] = "#E7E2D6", ["LineStrongBrush"] = "#D8D2C3", ["TrackBrush"] = "#ECE7DB",
        ["SelectionBrush"] = "#591F6F5C",
        ["Heat0Brush"] = "#EEEADF", ["Heat1Brush"] = "#CBE7DD", ["Heat2Brush"] = "#93CDBB",
        ["Heat3Brush"] = "#4FA98F", ["Heat4Brush"] = "#1F6F5C",
    };

    private static readonly Dictionary<string, string> Dark = new()
    {
        ["BgBrush"] = "#121614", ["SurfaceBrush"] = "#1B211E", ["Surface2Brush"] = "#222A26",
        ["InkBrush"] = "#E8EDE9", ["MutedBrush"] = "#98A59F", ["FaintBrush"] = "#6F7C76",
        ["PrimaryBrush"] = "#4FBF9F", ["PrimaryHoverBrush"] = "#63D0B1", ["PrimarySoftBrush"] = "#1E3A33",
        ["AmberBrush"] = "#E7A64B", ["AmberSoftBrush"] = "#3A2E1C",
        ["RoseBrush"] = "#E27D7D", ["RoseSoftBrush"] = "#3A2523", ["VioletBrush"] = "#8A9EDB",
        ["LineBrush"] = "#2C3832", ["LineStrongBrush"] = "#3A4740", ["TrackBrush"] = "#2A342F",
        ["SelectionBrush"] = "#594FBF9F",
        ["Heat0Brush"] = "#232C28", ["Heat1Brush"] = "#1E4438", ["Heat2Brush"] = "#2C6B57",
        ["Heat3Brush"] = "#3F9A7E", ["Heat4Brush"] = "#6BD3B4",
    };

    public static bool IsDark { get; private set; }

    public static void Apply(bool dark)
    {
        IsDark = dark;
        var map = dark ? Dark : Light;
        var res = System.Windows.Application.Current?.Resources;
        if (res is null) return;
        foreach (var (key, hex) in map)
            res[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        res["BrandGradientBrush"] = dark
            ? new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#2E6B5A"), (Color)ColorConverter.ConvertFromString("#3B8E77"), 45)
            : new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#1F6F5C"), (Color)ColorConverter.ConvertFromString("#2E8B74"), 45);
    }
}
