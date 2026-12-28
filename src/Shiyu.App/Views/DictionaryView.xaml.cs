using System.Windows;
using System.Windows.Controls;
using Shiyu.App.ViewModels;

namespace Shiyu.App.Views;

public partial class DictionaryView : UserControl
{
    public DictionaryView()
    {
        InitializeComponent();
    }

    private async void OnPasteClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not WordLookupViewModel vm) return;
        string text;
        try { text = Clipboard.GetText() ?? ""; }
        catch { text = ""; }
        text = text.Trim();
        if (text.Length == 0)
        {
            vm.Notice = "剪贴板里没有可查的文字，先复制一个英文单词或短语。";
            return;
        }
        vm.Query = text;
        await vm.OpenAsync(text);
    }
}
