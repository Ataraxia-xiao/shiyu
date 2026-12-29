using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Shiyu.App.Controls;

/// <summary>
/// TextBlock 拖拽选区控制器：计算选区的文本与行级高亮矩形，并托管高亮 Adorner。
/// WPF 原生 TextBlock 不支持选择文本，这里通过 TextPointer 自行实现选区与高亮。
/// </summary>
public sealed class TextBlockSelection
{
    private const int MaxTraverseSteps = 50000;

    private TextBlock? _block;
    private TextPointer? _anchor;
    private TextPointer? _focus;
    private AdornerLayer? _layer;
    private TextSelectionAdorner? _adorner;
    private IReadOnlyList<Rect> _rects = Array.Empty<Rect>();

    public bool HasSelection => _block is not null && _anchor is not null && _focus is not null && _anchor.CompareTo(_focus) != 0;

    /// <summary>把鼠标在 TextBlock 内的坐标转换为最近的文本插入位置，超出文本块时自动贴到首尾。</summary>
    public static TextPointer? PointerAt(TextBlock block, Point pointInBlock)
    {
        if (block.ActualWidth <= 0 || block.ActualHeight <= 0) return null;

        var width = block.ActualWidth;
        var height = block.ActualHeight;
        var x = Math.Clamp(pointInBlock.X, 0, width);
        var y = Math.Clamp(pointInBlock.Y, 0, height);

        // 拖到文本块下方时选中到文末，拖到上方时回到文首
        if (pointInBlock.Y > height) x = width;
        if (pointInBlock.Y < 0)
        {
            x = 0;
            y = 0;
        }

        var pointer = block.GetPositionFromPoint(new Point(x, y), true);
        if (pointer is not null) return pointer;
        return pointInBlock.Y < 0 ? block.ContentStart : block.ContentEnd;
    }

    public void Start(TextBlock block, TextPointer anchor)
    {
        Clear();
        _block = block;
        _anchor = anchor;
        _focus = anchor;
        block.Unloaded += OnBlockUnloaded;
    }

    public bool Extend(TextBlock block, TextPointer focus)
    {
        if (_block is null || !ReferenceEquals(_block, block)) return false;
        _focus = focus;
        if (!HasSelection)
        {
            RemoveAdorner();
            _rects = Array.Empty<Rect>();
            return false;
        }
        Refresh();
        return _rects.Count > 0;
    }

    public void Clear()
    {
        RemoveAdorner();
        if (_block is not null) _block.Unloaded -= OnBlockUnloaded;
        _block = null;
        _anchor = null;
        _focus = null;
        _rects = Array.Empty<Rect>();
    }

    public string GetSelectedText()
    {
        if (!HasSelection) return "";
        var (start, end) = Ordered();
        return new TextRange(start, end).Text;
    }

    /// <summary>判断右键位置是否落在当前选区上（用于选区查短语）。</summary>
    public bool HitTest(TextBlock block, Point pointInBlock)
    {
        if (!HasSelection || !ReferenceEquals(_block, block)) return false;
        foreach (var r in _rects)
        {
            var inflated = r;
            inflated.Inflate(4, 4);
            if (inflated.Contains(pointInBlock)) return true;
        }
        var pointer = PointerAt(block, pointInBlock);
        if (pointer is null) return false;
        var (start, end) = Ordered();
        return pointer.CompareTo(start) >= 0 && pointer.CompareTo(end) <= 0;
    }

    private void Refresh()
    {
        if (_block is null || !HasSelection)
        {
            RemoveAdorner();
            _rects = Array.Empty<Rect>();
            return;
        }

        var (start, end) = Ordered();
        _rects = BuildRects(start, end);
        if (_rects.Count == 0)
        {
            RemoveAdorner();
            return;
        }

        EnsureAdorner();
        _adorner?.Update(_rects);
    }

    private void EnsureAdorner()
    {
        if (_adorner is not null || _block is null) return;
        _layer = AdornerLayer.GetAdornerLayer(_block);
        if (_layer is null) return;
        _adorner = new TextSelectionAdorner(_block);
        _layer.Add(_adorner);
    }

    private void RemoveAdorner()
    {
        if (_adorner is not null && _layer is not null)
        {
            try { _layer.Remove(_adorner); } catch { /* 图层已移除时忽略 */ }
        }
        _adorner = null;
        _layer = null;
    }

    private void OnBlockUnloaded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _block)) Clear();
    }

    private (TextPointer Start, TextPointer End) Ordered()
    {
        var anchor = _anchor!;
        var focus = _focus!;
        return anchor.CompareTo(focus) <= 0 ? (anchor, focus) : (focus, anchor);
    }

    /// <summary>
    /// 将选区文本范围转换为按行合并的高亮矩形。
    /// TextPointer.GetCharacterRect 返回的是插入点位置（宽度为 0），因此按同一行的插入点 X 范围合并。
    /// </summary>
    public static IReadOnlyList<Rect> BuildRects(TextPointer start, TextPointer end)
    {
        var carets = new List<Rect>();
        var cur = start;
        var guard = 0;
        while (cur is not null && guard++ < MaxTraverseSteps)
        {
            var rect = cur.GetCharacterRect(LogicalDirection.Forward);
            if (rect.Height > 0) carets.Add(rect);
            if (cur.CompareTo(end) >= 0) break;

            var next = cur.GetPositionAtOffset(1, LogicalDirection.Forward);
            if (next is null || next.CompareTo(cur) <= 0) break;
            cur = next;
        }

        var rects = new List<Rect>();
        foreach (var caret in carets)
        {
            if (rects.Count > 0)
            {
                var last = rects[^1];
                if (Math.Abs(last.Y - caret.Y) < 1.5)
                {
                    var left = Math.Min(last.X, caret.X);
                    var right = Math.Max(last.Right, caret.X);
                    var top = Math.Min(last.Y, caret.Y);
                    var bottom = Math.Max(last.Bottom, caret.Bottom);
                    rects[^1] = new Rect(left, top, Math.Max(0, right - left), bottom - top);
                    continue;
                }
            }
            rects.Add(new Rect(caret.X, caret.Y, 0, caret.Height));
        }
        // 单字符/行尾选区可能出现零宽矩形，补一个可见宽度
        for (var i = 0; i < rects.Count; i++)
        {
            if (rects[i].Width < 1) rects[i] = new Rect(rects[i].X, rects[i].Y, 2, rects[i].Height);
        }
        return rects;
    }
}

internal sealed class TextSelectionAdorner : Adorner
{
    private IReadOnlyList<Rect> _rects = Array.Empty<Rect>();

    public TextSelectionAdorner(UIElement adornedElement) : base(adornedElement)
    {
        IsHitTestVisible = false;
    }

    public void Update(IReadOnlyList<Rect> rects)
    {
        _rects = rects;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (_rects.Count == 0) return;
        var brush = (AdornedElement as FrameworkElement)?.TryFindResource("SelectionBrush") as Brush
                    ?? new SolidColorBrush(Color.FromArgb(0x59, 0x1F, 0x6F, 0x5C));
        foreach (var rect in _rects)
            drawingContext.DrawRoundedRectangle(brush, null, rect, 2.5, 2.5);
    }
}
