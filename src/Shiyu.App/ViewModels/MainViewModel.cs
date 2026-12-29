using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Shiyu.App.Infrastructure;
using Shiyu.Application.Common;
using Shiyu.Application.Profile;
using Shiyu.Application.Stats;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;
using Shiyu.Infrastructure.Data;

namespace Shiyu.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IServiceProvider _sp;
    private readonly AppNavigation _nav;
    private readonly ProfileService _profiles;
    private readonly SettingsService _settings;
    private readonly StatsService _stats;
    private readonly ISoundFeedbackService _sound;
    private readonly DatabaseInitializer _initializer;
    private readonly IAppLogger _log;
    private int _navVersion;
    private string _basePageSub = "";

    [ObservableProperty] private object? currentView;
    [ObservableProperty] private string pageTitle = "首页";
    [ObservableProperty] private string pageSub = "";
    [ObservableProperty] private string todayText = "今日 0 / 60 词";
    [ObservableProperty] private string streakText = "连续 0 天";
    [ObservableProperty] private string avatarChar = "本";
    [ObservableProperty] private bool isDarkTheme;
    [ObservableProperty] private bool isOnboardingVisible;

    public ObservableCollection<NavItem> NavItems { get; } = new()
    {
        new NavItem { Key = "dashboard", Label = "首页", Icon = "🏠" },
        new NavItem { Key = "wordbooks", Label = "词书", Icon = "📚" },
        new NavItem { Key = "dictionary", Label = "词典", Icon = "📖" },
        new NavItem { Key = "ai", Label = "AI 助手", Icon = "✨" },
        new NavItem { Key = "stats", Label = "统计", Icon = "📈" },
        new NavItem { Key = "settings", Label = "设置", Icon = "⚙" },
    };

    public OnboardingViewModel Onboarding { get; }
    public WordLookupViewModel Lookup { get; }

    public MainViewModel(IServiceProvider sp, AppNavigation nav, ProfileService profiles, SettingsService settings, StatsService stats,
        OnboardingViewModel onboarding, WordLookupViewModel lookup, ISoundFeedbackService sound,
        DatabaseInitializer initializer, IEventBus bus, IAppLogger log)
    {
        _sp = sp;
        _nav = nav;
        _profiles = profiles;
        _settings = settings;
        _stats = stats;
        _sound = sound;
        _initializer = initializer;
        _log = log;
        Onboarding = onboarding;
        Lookup = lookup;
        _nav.Navigated += (page, arg) => _ = SafeNavigateAsync(page, arg);
        _nav.ProfileChanged += () => _ = SafeRefreshAllAsync();
        Onboarding.Completed += () => _ = SafeFinishOnboardingAsync();
        bus.Subscribe<ReviewSessionFinishedEvent>(evt => { _ = SafeRefreshTopBarAsync(); });
    }

    private async Task SafeNavigateAsync(string page, object? arg)
    {
        try { await NavigateAsync(page, arg); }
        catch (Exception ex) { _log.Error("页面导航失败：" + page, ex); }
    }

    private async Task SafeRefreshAllAsync()
    {
        try { await RefreshAllAsync(); }
        catch (Exception ex) { _log.Error("刷新档案状态失败", ex); }
    }

    private async Task SafeFinishOnboardingAsync()
    {
        try { await FinishOnboardingAsync(); }
        catch (Exception ex) { _log.Error("完成引导失败", ex); }
    }

    private async Task SafeRefreshTopBarAsync()
    {
        try { await RefreshTopBarAsync(); }
        catch (Exception ex) { _log.Error("刷新顶栏失败", ex); }
    }

    public async Task InitializeAsync()
    {
        // 数据库建库/迁移/首次写入内置词库放到窗口显示之后、后台线程执行（Microsoft.Data.Sqlite 的 async 实际同步，需 Task.Run 避免卡 UI）
        await Task.Run(async () =>
        {
            await _initializer.InitializeAsync();
            await _profiles.EnsureLocalProfileAsync();
        });
        var user = await _profiles.GetCurrentUserAsync();
        AvatarChar = string.IsNullOrEmpty(user.DisplayName) ? "本" : user.DisplayName[..1];
        var snapshot = await _settings.GetSnapshotAsync(user.Id);
        _sound.Enabled = snapshot.Settings.SoundEnabled;
        ThemeManager.Apply(string.Equals(snapshot.Settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase));
        IsDarkTheme = ThemeManager.IsDark;

        if (!await _profiles.HasOnboardedAsync(user.Id))
        {
            IsOnboardingVisible = true;
            await Onboarding.InitializeAsync(null);
            return;
        }
        await NavigateAsync("dashboard", null);
    }

    private async Task FinishOnboardingAsync()
    {
        IsOnboardingVisible = false;
        await NavigateAsync("dashboard", null);
    }

    public async Task NavigateAsync(string page, object? arg)
    {
        var version = Interlocked.Increment(ref _navVersion);
        object vm;
        switch (page)
        {
            case "study":
                vm = _sp.GetRequiredService<StudyViewModel>();
                PageTitle = "学习";
                PageSub = "翻卡 → 诚实评分 → 算法安排下次复习";
                break;
            case "wordbooks":
                vm = _sp.GetRequiredService<WordbooksViewModel>();
                PageTitle = "词书";
                PageSub = "雅思备考与职场商务，双轨积累正宗的千词级词库";
                break;
            case "dictionary":
                vm = _sp.GetRequiredService<WordLookupViewModel>();
                PageTitle = "词典";
                PageSub = "复制或输入不认识的单词、短语，马上看释义";
                break;
            case "ai":
                vm = _sp.GetRequiredService<AiViewModel>();
                PageTitle = "AI 助手";
                PageSub = "AI 是增强层：没配置模型也能正常背单词";
                break;
            case "stats":
                vm = _sp.GetRequiredService<StatsViewModel>();
                PageTitle = "统计";
                PageSub = "看见积累：每一次翻卡都会变成曲线和热力图";
                break;
            case "settings":
                vm = _sp.GetRequiredService<SettingsViewModel>();
                PageTitle = "设置";
                PageSub = "数据全部保存在本机，随时可导出带走";
                break;
            default:
                vm = _sp.GetRequiredService<DashboardViewModel>();
                PageTitle = "首页";
                PageSub = "词卡按单词数排课，专项按时间预算。选好目标，其余交给拾语。";
                break;
        }

        foreach (var item in NavItems) item.IsActive = item.Key == page;
        if (page == "study") { foreach (var item in NavItems) item.IsActive = false; }

        _basePageSub = PageSub;
        CurrentView = vm;
        if (vm is IPageViewModel pageVm)
            await pageVm.InitializeAsync(arg);
        if (version != _navVersion) return; // 已被更新的导航接管，避免旧请求覆盖状态
        await RefreshTopBarAsync();
    }

    public async Task RefreshTopBarAsync()
    {
        try
        {
            var user = await _profiles.GetCurrentUserAsync();
            var d = await _stats.GetDashboardAsync(user.Id);
            StreakText = $"连续 {d.StreakDays} 天";
            TodayText = $"今日 {d.TodayReviewed} / {d.DailyTarget} 词";
            var now = DateTimeOffset.Now;
            var greeting = now.Hour < 12 ? "上午" : now.Hour < 18 ? "下午" : "晚上";
            var dateGreeting = $"{now:yyyy 年 M 月 d 日} · {greeting}好";
            PageSub = string.IsNullOrEmpty(_basePageSub) ? dateGreeting : $"{_basePageSub} · {dateGreeting}";
        }
        catch { /* 顶栏统计失败不影响主流程 */ }
    }

    [RelayCommand]
    private async Task Navigate(string key) => await NavigateAsync(key, null);

    [RelayCommand]
    private async Task ToggleTheme()
    {
        var user = await _profiles.GetCurrentUserAsync();
        var snapshot = await _settings.GetSnapshotAsync(user.Id);
        var next = !string.Equals(snapshot.Settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase);
        ThemeManager.Apply(next);
        IsDarkTheme = next;
        await _settings.SavePreferencesAsync(user.Id, snapshot.Settings.DailyWords, snapshot.Settings.Level, next ? "Dark" : "Light", snapshot.Settings.NewWordsPerSession);
    }

    public async Task RefreshAllAsync()
    {
        var user = await _profiles.GetCurrentUserAsync();
        AvatarChar = string.IsNullOrEmpty(user.DisplayName) ? "本" : user.DisplayName[..1];
        try
        {
            var snapshot = await _settings.GetSnapshotAsync(user.Id);
            _sound.Enabled = snapshot.Settings.SoundEnabled;
        }
        catch { /* 设置读取失败不影响主流程 */ }
        if (!await _profiles.HasOnboardedAsync(user.Id))
        {
            // 设置页新建/登录的新档案没有引导标记，回到主流程时弹出三步引导
            IsOnboardingVisible = true;
            await Onboarding.InitializeAsync(null);
            return;
        }
        await RefreshTopBarAsync();
    }
}
