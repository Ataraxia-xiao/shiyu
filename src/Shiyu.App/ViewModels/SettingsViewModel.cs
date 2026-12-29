using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Shiyu.App.Infrastructure;
using Shiyu.Application.Data;
using Shiyu.Application.Profile;
using Shiyu.Application.Stats;
using Shiyu.Application.Study;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.App.ViewModels;

public sealed record LevelOption(string Value, string Title, string Hint, bool IsSelected);
public sealed record DailyOption(int Words, string Label, bool IsSelected);

public sealed partial class SettingsViewModel : ObservableObject, IPageViewModel
{
    private readonly ProfileService _profiles;
    private readonly SettingsService _settings;
    private readonly DataTransferService _data;
    private readonly StatsService _stats;
    private readonly ILlmProvider _llm;
    private readonly AppNavigation _nav;
    private readonly ISoundFeedbackService _sound;

    private string _userId = ProfileService.LocalUserId;

    // 账号与档案
    [ObservableProperty] private string currentProfileTitle = "当前：本地档案（免登录）";
    [ObservableProperty] private string currentProfileHint = "默认使用本地档案，打开即学。也可以创建带密码的本地账号，供多人或分场景使用。";
    [ObservableProperty] private bool isAccountPanelOpen;
    [ObservableProperty] private bool isRegisterMode = true;
    [ObservableProperty] private string accountModeLabel = "已有账号？去登录";
    public string AccountSubmitLabel => IsRegisterMode ? "注册并切换" : "登录并切换";
    [ObservableProperty] private string accountUsername = "";
    [ObservableProperty] private string accountDisplayName = "";
    [ObservableProperty] private string accountError = "";
    [ObservableProperty] private string accountStatus = "";
    public ObservableCollection<User> Profiles { get; } = new();

    // 学习设置
    [ObservableProperty] private string levelLabel = "B2 · 中级";
    [ObservableProperty] private string themeLabel = "浅色";
    [ObservableProperty] private string soundLabel = "开启";
    [ObservableProperty] private int newWordsPerSession = 12;
    public ObservableCollection<DailyOption> DailyOptions { get; } = new();
    public ObservableCollection<LevelOption> LevelOptions { get; } = new();
    private int _dailyWords = WordPlan.DefaultWords;

    // AI 配置
    [ObservableProperty] private string aiBaseUrl = "";
    [ObservableProperty] private string aiModel = "";
    [ObservableProperty] private string aiKeyPlaceholder = "尚未保存 API Key";
    [ObservableProperty] private bool hasApiKey;
    [ObservableProperty] private string aiStatusText = "未配置 · 将使用内置模板降级";
    [ObservableProperty] private string aiMessage = "";
    [ObservableProperty] private bool isAiBusy;

    // 数据
    [ObservableProperty] private string dataPathText = "";
    [ObservableProperty] private string dataMessage = "";
    [ObservableProperty] private bool isDataBusy;

    public SettingsViewModel(ProfileService profiles, SettingsService settings, DataTransferService data, StatsService stats,
        ILlmProvider llm, AppNavigation nav, ISoundFeedbackService sound)
    {
        _profiles = profiles;
        _settings = settings;
        _data = data;
        _stats = stats;
        _llm = llm;
        _nav = nav;
        _sound = sound;
    }

    public async Task InitializeAsync(object? arg)
    {
        DataPathText = $"数据目录：{AppPaths.DataDirectory}";
        await ReloadAllAsync();
        DataMessage = "";
        AccountStatus = "";
        AccountError = "";
    }

    private async Task ReloadAllAsync()
    {
        var user = await _profiles.GetCurrentUserAsync();
        _userId = user.Id;
        CurrentProfileTitle = user.IsLocal ? "当前：本地档案（免登录）" : $"当前：{user.DisplayName}（@{user.Username}）";
        CurrentProfileHint = user.IsLocal
            ? "默认使用本地档案，打开即学。也可以创建带密码的本地账号，供多人或分场景使用。"
            : "数据按账号隔离存储在本机。可随时切换回本地档案或新建账号。";

        Profiles.Clear();
        foreach (var p in await _profiles.ListProfilesAsync()) Profiles.Add(p);

        var snapshot = await _settings.GetSnapshotAsync(_userId);
        var s = snapshot.Settings;
        _dailyWords = WordPlan.NearestPreset(s.DailyWords);
        BuildDailyOptions();
        BuildLevelOptions(s.Level);
        LevelLabel = s.Level switch
        {
            "初" => "A2–B1 · 初级",
            "高" => "B2–C1 · 高级",
            _ => "B1–B2 · 中级",
        };
        ThemeLabel = string.Equals(s.Theme, "Dark", StringComparison.OrdinalIgnoreCase) ? "深色" : "浅色";
        SoundLabel = s.SoundEnabled ? "开启" : "关闭";
        _sound.Enabled = s.SoundEnabled;
        NewWordsPerSession = s.NewWordsPerSession;

        AiBaseUrl = s.AiBaseUrl;
        AiModel = s.AiModel;
        HasApiKey = snapshot.HasApiKey;
        AiKeyPlaceholder = snapshot.HasApiKey ? snapshot.MaskedApiKey : "尚未保存 API Key";
        AiStatusText = snapshot.AiConfigured
            ? $"已配置 · {snapshot.AiModelDisplay}"
            : "未配置 · 将使用内置模板降级";
    }

    private void BuildDailyOptions()
    {
        DailyOptions.Clear();
        foreach (var words in WordPlan.Presets)
            DailyOptions.Add(new DailyOption(words, $"{words} 词", words == _dailyWords));
    }

    private void BuildLevelOptions(string selected)
    {
        LevelOptions.Clear();
        LevelOptions.Add(new LevelOption("初", "初", "A2–B1", selected == "初"));
        LevelOptions.Add(new LevelOption("中", "中", "B1–B2", selected == "中"));
        LevelOptions.Add(new LevelOption("高", "高", "B2–C1", selected == "高"));
    }

    // ===== 学习设置 =====

    [RelayCommand]
    private async Task SelectDaily(int words)
    {
        if (words <= 0) return;
        _dailyWords = words;
        BuildDailyOptions();
        await SavePrefsAsync();
    }

    [RelayCommand]
    private async Task SelectLevel(string level)
    {
        BuildLevelOptions(level);
        LevelLabel = level switch
        {
            "初" => "A2–B1 · 初级",
            "高" => "B2–C1 · 高级",
            _ => "B1–B2 · 中级",
        };
        await SavePrefsAsync();
    }

    [RelayCommand]
    private async Task ToggleTheme()
    {
        var snapshot = await _settings.GetSnapshotAsync(_userId);
        var next = !string.Equals(snapshot.Settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase);
        ThemeManager.Apply(next);
        ThemeLabel = next ? "深色" : "浅色";
        await _settings.SavePreferencesAsync(_userId, snapshot.Settings.DailyWords, snapshot.Settings.Level, next ? "Dark" : "Light", snapshot.Settings.NewWordsPerSession);
        _nav.NotifyProfileChanged();
    }

    [RelayCommand]
    private async Task ToggleSound()
    {
        var snapshot = await _settings.GetSnapshotAsync(_userId);
        var next = !snapshot.Settings.SoundEnabled;
        await _settings.SaveSoundEnabledAsync(_userId, next);
        _sound.Enabled = next;
        SoundLabel = next ? "开启" : "关闭";
        if (next) _sound.PlayCorrect();
        _nav.NotifyProfileChanged();
    }

    private async Task SavePrefsAsync()
    {
        var snapshot = await _settings.GetSnapshotAsync(_userId);
        var level = LevelOptions.FirstOrDefault(l => l.IsSelected)?.Value ?? snapshot.Settings.Level;
        await _settings.SavePreferencesAsync(_userId, _dailyWords, level, snapshot.Settings.Theme, snapshot.Settings.NewWordsPerSession);
        _nav.NotifyProfileChanged();
    }

    [RelayCommand]
    private async Task DecreaseNewWords()
    {
        var snapshot = await _settings.GetSnapshotAsync(_userId);
        var next = Math.Max(0, snapshot.Settings.NewWordsPerSession - 2);
        await _settings.SavePreferencesAsync(_userId, _dailyWords, snapshot.Settings.Level, snapshot.Settings.Theme, next);
        NewWordsPerSession = next;
    }

    [RelayCommand]
    private async Task IncreaseNewWords()
    {
        var snapshot = await _settings.GetSnapshotAsync(_userId);
        var next = Math.Min(80, snapshot.Settings.NewWordsPerSession + 2);
        await _settings.SavePreferencesAsync(_userId, _dailyWords, snapshot.Settings.Level, snapshot.Settings.Theme, next);
        NewWordsPerSession = next;
    }

    // ===== 账号与档案 =====

    [RelayCommand]
    private void ToggleAccountPanel()
    {
        IsAccountPanelOpen = !IsAccountPanelOpen;
        AccountError = "";
        AccountStatus = "";
    }

    [RelayCommand]
    private void SwitchAccountMode()
    {
        IsRegisterMode = !IsRegisterMode;
        AccountModeLabel = IsRegisterMode ? "已有账号？去登录" : "没有账号？去注册";
        OnPropertyChanged(nameof(AccountSubmitLabel));
        AccountError = "";
    }

    public async Task SubmitAccountAsync(string password)
    {
        AccountError = "";
        AccountStatus = "";
        if (string.IsNullOrWhiteSpace(AccountUsername)) { AccountError = "请输入用户名（3~20 位字母、数字或下划线）"; return; }
        if (string.IsNullOrEmpty(password) || password.Length < 6) { AccountError = "密码至少 6 位"; return; }

        if (IsRegisterMode)
        {
            var r = await _profiles.RegisterAsync(AccountUsername, password, AccountDisplayName);
            if (!r.Success) { AccountError = r.Error ?? "注册失败"; return; }
            AccountStatus = $"注册成功，已切换到「{r.Value!.DisplayName}」。新档案默认使用本地词库，可在引导中选词书。";
            AccountUsername = "";
            AccountDisplayName = "";
            IsAccountPanelOpen = false;
            await ReloadAllAsync();
            _nav.NotifyProfileChanged();
            return;
        }

        var login = await _profiles.LoginAsync(AccountUsername, password);
        if (!login.Success) { AccountError = login.Error ?? "登录失败"; return; }
        AccountStatus = $"已登录并切换到「{login.Value!.DisplayName}」。";
        AccountUsername = "";
        IsAccountPanelOpen = false;
        await ReloadAllAsync();
        _nav.NotifyProfileChanged();
    }

    [RelayCommand]
    private async Task SwitchToProfile(User profile)
    {
        var r = await _profiles.SwitchToAsync(profile.Id);
        if (!r.Success) { AccountStatus = r.Error ?? "切换失败"; return; }
        AccountStatus = $"已切换到「{profile.DisplayName}」。";
        await ReloadAllAsync();
        _nav.NotifyProfileChanged();
    }

    // ===== AI 配置 =====

    public async Task SaveAiAsync(string apiKeyInput)
    {
        AiMessage = "";
        IsAiBusy = true;
        try
        {
            // null 表示不改动已保存的 Key；空字符串表示清除
            string? keyToSave = apiKeyInput.Length == 0 ? null : apiKeyInput;
            await _settings.SaveAiConfigAsync(_userId, AiBaseUrl, keyToSave, AiModel, 30000);
            var snapshot = await _settings.GetSnapshotAsync(_userId);
            HasApiKey = snapshot.HasApiKey;
            AiKeyPlaceholder = snapshot.HasApiKey ? snapshot.MaskedApiKey : "尚未保存 API Key";
            AiStatusText = snapshot.AiConfigured
                ? $"已配置 · {snapshot.AiModelDisplay}"
                : "未配置 · 将使用内置模板降级";
            AiMessage = snapshot.AiConfigured ? "配置已保存（API Key 使用 Windows DPAPI 加密）。" : "已保存，但 Base URL / API Key / Model 尚未填全，AI 功能仍走降级模板。";
        }
        catch (Exception ex)
        {
            AiMessage = "保存失败：" + ex.Message;
        }
        finally
        {
            IsAiBusy = false;
        }
    }

    [RelayCommand]
    private async Task ClearAiKey()
    {
        await _settings.SaveAiConfigAsync(_userId, AiBaseUrl, "", AiModel, 30000);
        await ReloadAllAsync();
        AiMessage = "已清除保存的 API Key。";
    }

    [RelayCommand]
    private async Task TestAi()
    {
        AiMessage = "";
        IsAiBusy = true;
        try
        {
            var cfg = await _settings.ResolveAiAsync(_userId);
            if (!cfg.IsConfigured)
            {
                AiMessage = "尚未配置完整（Base URL / API Key / Model），无法测试。";
                return;
            }
            var resp = await _llm.CompleteAsync(new LlmRequest(new[] { new LlmMessage("user", "Reply with OK only.") }, 0, 8), cfg);
            AiMessage = resp.Degraded ? $"连接失败：{resp.Error ?? "未知错误"}" : $"连接成功！模型 {resp.Model} 返回：{resp.Content.Trim()}";
        }
        catch (Exception ex)
        {
            AiMessage = "测试失败：" + ex.Message;
        }
        finally
        {
            IsAiBusy = false;
        }
    }

    // ===== 数据 =====

    [RelayCommand]
    private async Task ExportData()
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出学习数据",
            Filter = "JSON 文件 (*.json)|*.json",
            FileName = $"shiyu-backup-{DateTime.Now:yyyyMMdd-HHmm}.json",
            InitialDirectory = Directory.Exists(AppPaths.BackupDirectory) ? AppPaths.BackupDirectory : AppPaths.DataDirectory,
        };
        if (dialog.ShowDialog() != true) return;
        IsDataBusy = true;
        try
        {
            var summary = await _data.ExportAsync(_userId, dialog.FileName);
            DataMessage = $"已导出：学习状态 {summary.StateCount} 条，复习日志 {summary.LogCount} 条，对话 {summary.ChatCount} 条 → {summary.FilePath}";
        }
        catch (Exception ex)
        {
            DataMessage = "导出失败：" + ex.Message;
        }
        finally
        {
            IsDataBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportData()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择拾语备份文件",
            Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;
        IsDataBusy = true;
        try
        {
            var result = await _data.ImportAsync(_userId, dialog.FileName);
            DataMessage = result.Success ? (result.Value ?? "导入完成") : (result.Error ?? "导入失败");
            _nav.NotifyProfileChanged();
        }
        finally
        {
            IsDataBusy = false;
        }
    }

    [RelayCommand]
    private async Task ResetProgress()
    {
        var confirm = MessageBox.Show("确定要清空学习进度吗？\n\n将删除本档案的复习状态、评分日志、会话与成就；词书与 AI 配置会保留。此操作不可恢复。",
            "重置学习进度", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        IsDataBusy = true;
        try
        {
            await _data.ResetProgressAsync(_userId);
            DataMessage = "学习进度已重置。";
            _nav.NotifyProfileChanged();
        }
        catch (Exception ex)
        {
            DataMessage = "重置失败：" + ex.Message;
        }
        finally
        {
            IsDataBusy = false;
        }
    }

    [RelayCommand]
    private async Task ResetAll()
    {
        var confirm = MessageBox.Show("确定要清空学习进度与 AI 对话记录吗？\n\n此操作不可恢复。",
            "清空全部数据", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        IsDataBusy = true;
        try
        {
            await _data.ResetAllAsync(_userId);
            DataMessage = "学习进度与对话记录已清空。";
            _nav.NotifyProfileChanged();
        }
        catch (Exception ex)
        {
            DataMessage = "清空失败：" + ex.Message;
        }
        finally
        {
            IsDataBusy = false;
        }
    }
}
