using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Shiyu.App.ViewModels;

namespace Shiyu.App.Views;

public partial class StudyView : UserControl
{
    private Window? _window;

    public StudyView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _window = Window.GetWindow(this);
        if (_window is not null)
        {
            _window.PreviewKeyDown -= OnWindowKeyDown;
            _window.PreviewKeyDown += OnWindowKeyDown;
        }
        Focus();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null) _window.PreviewKeyDown -= OnWindowKeyDown;
        _window = null;
        // 切换导航离开学习页时停止计时器并结算未完成的会话
        if (DataContext is StudyViewModel vm) _ = vm.OnLeaveAsync();
    }

    private void OnTogglePhoneticClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is StudyViewModel vm) vm.TogglePhonetic();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not StudyViewModel vm || vm.IsFinished) return;
        if (Keyboard.FocusedElement is TextBox) return;
        switch (e.Key)
        {
            case Key.Space:
                if (vm.FlipCommand.CanExecute(null)) vm.FlipCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.D1 or Key.NumPad1:
                vm.RateAgainCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.D2 or Key.NumPad2:
                vm.RateHardCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.D3 or Key.NumPad3:
                vm.RateGoodCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.D4 or Key.NumPad4:
                vm.RateEasyCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                vm.ExitStudyCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
