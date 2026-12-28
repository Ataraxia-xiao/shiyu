using System.Windows;
using System.Windows.Controls;
using Shiyu.App.ViewModels;

namespace Shiyu.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private async void OnSubmitAccountClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var password = AccountPasswordBox.Password;
        await vm.SubmitAccountAsync(password);
        if (string.IsNullOrEmpty(vm.AccountError)) AccountPasswordBox.Password = "";
    }

    private async void OnSaveAiClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        await vm.SaveAiAsync(AiKeyBox.Password);
        AiKeyBox.Password = "";
    }
}
