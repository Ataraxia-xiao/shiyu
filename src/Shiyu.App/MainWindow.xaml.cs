using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Shiyu.App.Controls;
using Shiyu.App.ViewModels;
using Shiyu.Application.Lexicon;

namespace Shiyu.App;

public partial class MainWindow : Window
{
    private readonly TextBlockSelection _selection = new();
    private TextBlock? _dragBlock;
    private TextPointer? _dragAnchor;
    private Point _dragStartPoint;
    private bool _draggingSelection;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnPreviewMouseLeftButtonDown), true);
        AddHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler(OnPreviewMouseMove), true);
        AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnLookupMouseUp), true);
        AddHandler(UIElement.PreviewMouseRightButtonUpEvent, new MouseButtonEventHandler(OnLookupMouseUp), true);
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged), true);
        PreviewKeyDown += OnWindowPreviewKeyDown;
        LookupCard.CloseRequested += () => LookupPopup.IsOpen = false;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            LookupCard.DataContext = vm.Lookup;
            try { await vm.InitializeAsync(); }
            catch (Exception ex) { MessageBox.Show("初始化界面失败：" + ex.Message, "拾语", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            var handled = false;
            if (_selection.HasSelection)
            {
                _selection.Clear();
                handled = true;
            }
            if (LookupPopup.IsOpen)
            {
                LookupPopup.IsOpen = false;
                handled = true;
            }
            if (handled) e.Handled = true;
            return;
        }

        // 拖选文本后支持 Ctrl+C 复制（包括阅读短文、AI 对话等 TextBlock 文本）
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _selection.HasSelection)
        {
            try
            {
                var text = _selection.GetSelectedText();
                if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
            }
            catch { /* 剪贴板被占用时忽略 */ }
            e.Handled = true;
        }
    }

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source)
        {
            var textBlock = FindAncestor<TextBlock>(source);
            if (textBlock is not null && !IsInsideInteractive(textBlock))
            {
                _selection.Clear();
                var anchor = TextBlockSelection.PointerAt(textBlock, e.GetPosition(textBlock));
                _dragBlock = anchor is null ? null : textBlock;
                _dragAnchor = anchor;
                _dragStartPoint = e.GetPosition(this);
                _draggingSelection = false;
                return;
            }
        }
        _selection.Clear();
        ResetDrag();
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragBlock is null || _dragAnchor is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            ResetDrag();
            return;
        }
        if (!_draggingSelection)
        {
            var delta = e.GetPosition(this) - _dragStartPoint;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _draggingSelection = true;
            _selection.Start(_dragBlock, _dragAnchor);
        }
        var focus = TextBlockSelection.PointerAt(_dragBlock, e.GetPosition(_dragBlock));
        if (focus is not null) _selection.Extend(_dragBlock, focus);
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0 || e.HorizontalChange != 0) _selection.Clear();
    }

    private void ResetDrag()
    {
        _dragBlock = null;
        _dragAnchor = null;
        _draggingSelection = false;
    }

    /// <summary>左键或右键点击界面中的英文单词：提取单词并弹出释义卡片；右键点击选区则查询选中的短语。</summary>
    private async void OnLookupMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (e.OriginalSource is not DependencyObject source) return;

        var isRight = e.ChangedButton == MouseButton.Right;
        string? term = null;
        var suppressContextMenu = false;

        if (!isRight)
        {
            var wasDragging = _draggingSelection;
            ResetDrag();
            if (wasDragging)
            {
                // 刚完成拖拽选区，不弹出查词卡片
                return;
            }
        }

        var textBlock = FindAncestor<TextBlock>(source);
        if (textBlock is not null)
        {
            // 按钮、菜单等交互控件里的文字不触发查词，避免干扰点击操作
            if (IsInsideInteractive(textBlock)) return;
            var pointerInBlock = e.GetPosition(textBlock);
            if (isRight && _selection.HitTest(textBlock, pointerInBlock))
            {
                term = _selection.GetSelectedText();
                suppressContextMenu = true;
            }
            else
            {
                if (isRight && _selection.HasSelection) _selection.Clear();
                var pointer = textBlock.GetPositionFromPoint(pointerInBlock, true);
                var blockText = GetTextBlockText(textBlock);
                if (pointer is not null && blockText.Length > 0)
                {
                    var offset = textBlock.ContentStart.GetOffsetToPosition(pointer);
                    term = SelectionWordExtractor.ExtractWordAt(blockText, offset);
                }
            }
        }
        else
        {
            var textBox = FindAncestor<TextBox>(source);
            if (textBox is not null)
            {
                // 输入框：右键已选中文本时查词；只读文本支持任意点击查词
                if (textBox.SelectionLength > 0 && isRight)
                {
                    term = textBox.SelectedText;
                    suppressContextMenu = true;
                }
                else if (textBox.IsReadOnly)
                {
                    var index = textBox.GetCharacterIndexFromPoint(e.GetPosition(textBox), true);
                    if (index >= 0) term = SelectionWordExtractor.ExtractWordAt(textBox.Text, index);
                }
                else
                {
                    return;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(term) || !term.Any(char.IsLetter)) return;
        if (suppressContextMenu) e.Handled = true;

        var pos = e.GetPosition(RootGrid);
        LookupCard.DataContext = vm.Lookup;
        LookupPopup.PlacementTarget = RootGrid;
        LookupPopup.HorizontalOffset = Math.Clamp(pos.X + 14, 0, Math.Max(0, RootGrid.ActualWidth - 404));
        LookupPopup.VerticalOffset = Math.Clamp(pos.Y + 14, 0, Math.Max(0, RootGrid.ActualHeight - 420));
        LookupPopup.IsOpen = true;
        try
        {
            await vm.Lookup.OpenAsync(term);
        }
        catch { /* 查词失败不打断主流程 */ }
    }

    /// <summary>TextBlock 使用 Inlines（如 MarkdownTextBlock）时 Text 属性为空，需要按 Run 顺序拼接全文。</summary>
    private static string GetTextBlockText(TextBlock block)
    {
        if (!string.IsNullOrEmpty(block.Text)) return block.Text;
        var sb = new StringBuilder();
        AppendInlines(block.Inlines, sb);
        return sb.ToString();
    }

    private static void AppendInlines(InlineCollection inlines, StringBuilder sb)
    {
        foreach (var inline in inlines)
        {
            if (inline is Run run) sb.Append(run.Text);
            else if (inline is LineBreak) sb.Append('\n');
            else if (inline is Span span) AppendInlines(span.Inlines, sb);
        }
    }

    private static bool IsInsideInteractive(DependencyObject element)
    {
        var current = element;
        while (current is not null && current is not Window)
        {
            if (current is ButtonBase || current is MenuItem || current is ComboBox || current is ComboBoxItem ||
                current is TabItem || current is ListBoxItem || current is TreeViewItem || current is Slider)
                return true;
            current = GetParent(current);
        }
        return false;
    }

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        var current = element;
        while (current is not null)
        {
            if (current is T match) return match;
            current = GetParent(current);
        }
        return null;
    }

    private static DependencyObject? GetParent(DependencyObject element)
    {
        if (element is ContentElement content)
        {
            var parent = ContentOperations.GetParent(content);
            if (parent is not null) return parent;
            if (content is FrameworkContentElement fce) return fce.Parent;
        }
        if (element is Visual || element is Visual3D)
            return VisualTreeHelper.GetParent(element);
        return LogicalTreeHelper.GetParent(element);
    }
}
