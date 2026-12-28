using System.Windows;
using System.Windows.Controls;

namespace Shiyu.App.Views;

public partial class WordLookupCard : UserControl
{
    public event Action? CloseRequested;

    public WordLookupCard()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
