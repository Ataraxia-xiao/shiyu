using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Shiyu.App.Controls;

public sealed record DonutSegment(double Value, Brush Brush);

/// <summary>轻量环形图：用 OnRender 画弧段，支持单段进度环（首页目标）与多段分布环（统计掌握度）。</summary>
public sealed class DonutChart : FrameworkElement
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments), typeof(IReadOnlyList<DonutSegment>), typeof(DonutChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CenterTextProperty = DependencyProperty.Register(
        nameof(CenterText), typeof(string), typeof(DonutChart),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CenterSubProperty = DependencyProperty.Register(
        nameof(CenterSub), typeof(string), typeof(DonutChart),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(DonutChart),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<DonutSegment>? Segments
    {
        get => (IReadOnlyList<DonutSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public string CenterText
    {
        get => (string)GetValue(CenterTextProperty);
        set => SetValue(CenterTextProperty, value);
    }

    public string CenterSub
    {
        get => (string)GetValue(CenterSubProperty);
        set => SetValue(CenterSubProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        var thickness = Math.Max(2, Thickness);
        var center = new Point(w / 2, h / 2);
        var radius = Math.Min(w, h) / 2 - thickness / 2 - 2;
        if (radius <= 1) return;

        var trackBrush = (TryFindResource("TrackBrush") as Brush) ?? new SolidColorBrush(Color.FromRgb(236, 231, 219));
        var trackPen = new Pen(trackBrush, thickness);
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        var segments = Segments;
        var total = segments?.Sum(s => Math.Max(0, s.Value)) ?? 0;
        if (segments is not null && total > 0)
        {
            var startAngle = -90.0;
            foreach (var seg in segments)
            {
                var value = Math.Max(0, seg.Value);
                if (value <= 0) continue;
                var sweep = Math.Min(359.99, value / total * 360.0);
                var start = PointOnCircle(center, radius, startAngle);
                var end = PointOnCircle(center, radius, startAngle + sweep);
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(start, false, false);
                    ctx.ArcTo(end, new Size(radius, radius), 0, sweep > 180, SweepDirection.Clockwise, true, false);
                }
                geo.Freeze();
                dc.DrawGeometry(null, new Pen(seg.Brush, thickness) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat }, geo);
                startAngle += sweep;
            }
        }

        // 圆心文字
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ink = (TryFindResource("InkBrush") as Brush) ?? Brushes.Black;
        var muted = (TryFindResource("MutedBrush") as Brush) ?? Brushes.Gray;
        var family = (TryFindResource("AppFont") as FontFamily) ?? new FontFamily("Segoe UI");

        if (!string.IsNullOrEmpty(CenterText))
        {
            var big = new FormattedText(CenterText, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                Math.Max(16, radius * 0.5), ink, dpi);
            dc.DrawText(big, new Point(center.X - big.Width / 2, center.Y - big.Height / 2 - (string.IsNullOrEmpty(CenterSub) ? 0 : big.Height * 0.28)));
        }
        if (!string.IsNullOrEmpty(CenterSub))
        {
            var sm = new FormattedText(CenterSub, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                Math.Max(10, radius * 0.2), muted, dpi);
            dc.DrawText(sm, new Point(center.X - sm.Width / 2, center.Y + sm.Height * 0.42));
        }
    }

    private static Point PointOnCircle(Point center, double radius, double angleDegrees)
    {
        var rad = angleDegrees * Math.PI / 180.0;
        return new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
    }
}
