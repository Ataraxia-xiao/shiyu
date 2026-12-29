using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shiyu.Application;
using Shiyu.Application.Lexicon;
using Shiyu.Application.Profile;

namespace Shiyu.App.ViewModels;

public sealed partial class OnboardingBook : ObservableObject
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Hint { get; init; } = "";
    public string Badge { get; init; } = "";

    [ObservableProperty] private bool isSelected;
}

public sealed record OnboardingOption(string Value, string Title, string Code, string Hint, bool IsSelected);

public sealed partial class OnboardingViewModel : ObservableObject
{
    private readonly ProfileService _profiles;
    private readonly WordbookService _books;

    public event Action? Completed;
    private bool _completing;

    [ObservableProperty] private int step = 1;
    [ObservableProperty] private string stepLabel = "第 1 / 3 步";
    [ObservableProperty] private string title = "先选几本词书";
    [ObservableProperty] private string description = "内置雅思真经、阅读 538、听力同义替换 179 与剑桥商务 BEC 等千词级词书。至少选 1 本，之后随时能改。";
    [ObservableProperty] private string nextLabel = "下一步";
    [ObservableProperty] private string errorText = "";
    [ObservableProperty] private int selectedWords = 60;
    [ObservableProperty] private string selectedLevel = "中";

    public ObservableCollection<OnboardingBook> Books { get; } = new();
    public ObservableCollection<OnboardingOption> WordOptions { get; } = new();
    public ObservableCollection<OnboardingOption> LevelOptions { get; } = new();

    public bool CanGoBack => Step > 1;

    public OnboardingViewModel(ProfileService profiles, WordbookService books)
    {
        _profiles = profiles;
        _books = books;
    }

    public async Task InitializeAsync(object? arg)
    {
        Step = 1;
        ErrorText = "";
        var user = await _profiles.GetCurrentUserAsync();
        var list = await _books.ListAsync(user.Id);
        Books.Clear();
        var badges = new[] { "职", "雅", "口", "日", "旅", "会" };
        var idx = 0;
        foreach (var b in list.Where(x => x.IsBuiltin))
        {
            Books.Add(new OnboardingBook
            {
                Id = b.Id,
                Title = b.Title,
                Hint = b.Description.Length > 14 ? b.Description[..14] + "…" : b.Description,
                Badge = b.Id switch
                {
                    "book_ielts_zhenjing" => "雅",
                    "book_ielts_root" => "词",
                    "book_bec_business" => "商",
                    "book_ielts_reading_538" => "阅",
                    "book_ielts_listening_179" => "听",
                    _ => badges[idx % badges.Length],
                },
                IsSelected = b.Id is "book_ielts_zhenjing" or "book_bec_business",
            });
            idx++;
        }

        WordOptions.Clear();
        WordOptions.Add(new OnboardingOption("30", "30", "词", "摸鱼 · 碎片刷", SelectedWords == 30));
        WordOptions.Add(new OnboardingOption("60", "60", "词", "日常节奏 · 推荐", SelectedWords == 60));
        WordOptions.Add(new OnboardingOption("100", "100", "词", "深度投入", SelectedWords == 100));
        WordOptions.Add(new OnboardingOption("150", "150", "词", "冲刺加练", SelectedWords == 150));

        LevelOptions.Clear();
        LevelOptions.Add(new OnboardingOption("初", "初", "A2–B1", "能读懂简单句子，词汇量还在积累", SelectedLevel == "初"));
        LevelOptions.Add(new OnboardingOption("中", "中", "B1–B2", "能读技术文档，想提升职场与雅思表达", SelectedLevel == "中"));
        LevelOptions.Add(new OnboardingOption("高", "高", "B2–C1", "读写流畅，主攻地道表达与高阶词汇", SelectedLevel == "高"));

        ApplyStepTexts();
    }

    partial void OnStepChanged(int value)
    {
        ApplyStepTexts();
        OnPropertyChanged(nameof(CanGoBack));
        BackCommand.NotifyCanExecuteChanged();
    }

    private void ApplyStepTexts()
    {
        StepLabel = $"第 {Step} / 3 步";
        (Title, Description, NextLabel) = Step switch
        {
            1 => ("先选几本词书", "内置雅思真经、阅读 538、听力同义替换 179 与剑桥商务 BEC 等千词级词书。至少选 1 本，之后随时能改。", "下一步"),
            2 => ("每天想背多少词？", "词卡学习会把复习和新词一起算进目标词数；听写、填空、同义替换仍按专项时间预算排课，之后都能在设置里改。", "下一步"),
            _ => ("你的英语大概在什么水平？", "只影响例句和 AI 内容的难度，之后可在设置里随时调整。", "开始使用"),
        };
    }

    [RelayCommand]
    private void ToggleBook(OnboardingBook book)
    {
        book.IsSelected = !book.IsSelected;
        ErrorText = "";
    }

    [RelayCommand]
    private void SelectWords(string value)
    {
        if (!int.TryParse(value, out var words)) return;
        SelectedWords = words;
        for (var i = 0; i < WordOptions.Count; i++)
            WordOptions[i] = WordOptions[i] with { IsSelected = WordOptions[i].Value == value };
    }

    [RelayCommand]
    private void SelectLevel(string value)
    {
        SelectedLevel = value;
        for (var i = 0; i < LevelOptions.Count; i++)
            LevelOptions[i] = LevelOptions[i] with { IsSelected = LevelOptions[i].Value == value };
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        ErrorText = "";
        if (Step > 1) Step--;
    }

    [RelayCommand]
    private async Task Next()
    {
        if (Step == 1)
        {
            var selected = Books.Where(b => b.IsSelected).Select(b => b.Id).ToList();
            if (selected.Count == 0)
            {
                ErrorText = "至少选择 1 本词书，才能生成你的学习队列。";
                return;
            }
            ErrorText = "";
            Step = 2;
            return;
        }
        if (Step == 2)
        {
            Step = 3;
            return;
        }

        if (_completing) return;
        _completing = true;
        try
        {
            var user = await _profiles.GetCurrentUserAsync();
            var bookIds = Books.Where(b => b.IsSelected).Select(b => b.Id).ToList();
            // 引导完成与选书入册在 ProfileService 中一并处理
            await _profiles.CompleteOnboardingAsync(user.Id, bookIds, SelectedWords, SelectedLevel);
            Completed?.Invoke();
        }
        finally
        {
            _completing = false;
        }
    }
}
