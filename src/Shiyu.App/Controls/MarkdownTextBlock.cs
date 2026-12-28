using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Shiyu.App.Controls;

/// <summary>
/// 支持 **加粗** 标记的只读文本块：用于分级阅读短文高亮目标词，同时保持整段自动换行。
/// </summary>
public sealed class MarkdownTextBlock : TextBlock
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(MarkdownTextBlock),
        new FrameworkPropertyMetadata("", OnMarkdownChanged));

    public string Markdown
    {
        get => (string)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public MarkdownTextBlock()
    {
        TextWrapping = TextWrapping.Wrap;
    }

    private static void OnMarkdownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var tb = (MarkdownTextBlock)d;
        tb.Inlines.Clear();
        var text = e.NewValue as string ?? "";
        var bold = false;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                if (i > start) AddRun(tb, text.Substring(start, i - start), bold);
                bold = !bold;
                i++;
                start = i + 1;
            }
        }
        if (start < text.Length) AddRun(tb, text.Substring(start), bold);
    }

    private static void AddRun(MarkdownTextBlock tb, string content, bool bold)
    {
        var run = new Run(content);
        if (bold)
        {
            run.FontWeight = FontWeights.SemiBold;
            if (tb.TryFindResource("PrimaryBrush") is Brush brush) run.Foreground = brush;
        }
        tb.Inlines.Add(run);
    }
}
