using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using Shiyu.App.ViewModels;

namespace Shiyu.App.Views;

public partial class AiView : UserControl
{
    private AiViewModel? _vm;

    public AiView()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        DataContextChanged += (_, _) =>
        {
            Detach();
            if (IsLoaded) Attach();
        };
    }

    private void Attach()
    {
        Detach();
        _vm = DataContext as AiViewModel;
        if (_vm is not null) _vm.ChatMessages.CollectionChanged += OnChatChanged;
    }

    private void Detach()
    {
        if (_vm is not null) _vm.ChatMessages.CollectionChanged -= OnChatChanged;
        _vm = null;
    }

    private void OnChatChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() => ChatScroll.ScrollToEnd()), System.Windows.Threading.DispatcherPriority.Background);
    }
}
