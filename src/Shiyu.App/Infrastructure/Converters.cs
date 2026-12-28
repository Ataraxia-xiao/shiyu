using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Shiyu.App.Infrastructure;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var b = value is bool v && v;
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility vis && (vis == Visibility.Visible) != Invert;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is bool b ? !b : true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is bool b ? !b : false;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        var has = value is not null && !(value is string s && string.IsNullOrWhiteSpace(s));
        if (Invert) has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string s && !string.IsNullOrWhiteSpace(s) ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class EqualsToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class EqualsToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? parameter?.ToString() ?? "" : Binding.DoNothing;
}

/// <summary>把数值映射为固定倍率的像素长度（柱状图高度用）。</summary>
public sealed class ScaledHeightConverter : IValueConverter
{
    public double MaxHeight { get; set; } = 100;
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var v = System.Convert.ToDouble(value ?? 0, CultureInfo.InvariantCulture);
        var max = System.Convert.ToDouble(parameter ?? 10, CultureInfo.InvariantCulture);
        if (max <= 0) max = 1;
        return Math.Max(3, Math.Min(1.0, v / max) * MaxHeight);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class DayCountToHeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not Shiyu.Application.DayCount dc) return 3.0;
        var max = System.Convert.ToDouble(parameter ?? 10, CultureInfo.InvariantCulture);
        if (max <= 0) max = 1;
        return Math.Max(3, Math.Min(1.0, dc.Count / max) * 80);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class HeatLevelToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var level = value is int i ? i : 0;
        var dark = Infrastructure.ThemeManager.IsDark;
        var hex = level switch
        {
            0 => dark ? "#232C28" : "#EEEADF",
            1 => dark ? "#1E4438" : "#CBE7DD",
            2 => dark ? "#2C6B57" : "#93CDBB",
            3 => dark ? "#3F9A7E" : "#4FA98F",
            _ => dark ? "#6BD3B4" : "#1F6F5C",
        };
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class BoolToTagBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var res = System.Windows.Application.Current?.Resources;
        var unlocked = value is bool b && b;
        return res?[unlocked ? "PrimarySoftBrush" : "Surface2Brush"] as Brush ?? Brushes.Transparent;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>0~1 百分比 → 单段环形图数据（今日目标环）。</summary>
public sealed class PercentToDonutSegmentsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var p = value is double d ? Math.Clamp(d, 0, 1) : 0;
        if (p <= 0) return Array.Empty<Controls.DonutSegment>();
        var brush = System.Windows.Application.Current?.TryFindResource("PrimaryBrush") as Brush
                    ?? new SolidColorBrush(Color.FromRgb(31, 111, 92));
        return new[] { new Controls.DonutSegment(p, brush) };
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>百分比(0~100) 映射为像素高度，parameter 为柱状图最大像素高度。</summary>
public sealed class PercentToHeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var p = System.Convert.ToDouble(value ?? 0, CultureInfo.InvariantCulture);
        var max = System.Convert.ToDouble(parameter ?? 80, CultureInfo.InvariantCulture);
        if (max <= 0) max = 80;
        return Math.Max(2.0, Math.Min(100.0, p) / 100.0 * max);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is int i && i > 0 ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class MultiBoolToVisibilityConverter : IMultiValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var all = values.All(v => v is bool b && b);
        if (Invert) all = !all;
        return all ? Visibility.Visible : Visibility.Collapsed;
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
