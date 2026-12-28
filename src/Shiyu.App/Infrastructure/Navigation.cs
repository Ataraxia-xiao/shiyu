using CommunityToolkit.Mvvm.ComponentModel;

namespace Shiyu.App.Infrastructure;

/// <summary>页面间导航中枢：解耦页面 ViewModel 与主窗口，避免相互直接引用。</summary>
public sealed class AppNavigation
{
    public event Action<string, object?>? Navigated;
    public event Action? ProfileChanged;

    public void Go(string page, object? arg = null) => Navigated?.Invoke(page, arg);
    public void NotifyProfileChanged() => ProfileChanged?.Invoke();
}

public interface IPageViewModel
{
    Task InitializeAsync(object? arg);
}

public sealed partial class NavItem : ObservableObject
{
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public string Icon { get; init; } = "";

    [ObservableProperty]
    private bool isActive;
}

public sealed record StudyStartArg(int Minutes, Domain.StudyMode Mode, int WordTarget = 0);
