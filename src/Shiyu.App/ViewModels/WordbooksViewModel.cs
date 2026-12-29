using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Shiyu.App.Infrastructure;
using Shiyu.Application;
using Shiyu.Application.Common;
using Shiyu.Application.Lexicon;
using Shiyu.Domain;

namespace Shiyu.App.ViewModels;

public sealed partial class WordbooksViewModel : ObservableObject, IPageViewModel
{
    private readonly WordbookService _books;
    private readonly Application.Profile.ProfileService _profiles;

    [ObservableProperty] private string searchQuery = "";
    [ObservableProperty] private string statusMessage = "";
    [ObservableProperty] private bool hasSearchResults;
    [ObservableProperty] private bool isPreviewVisible;
    [ObservableProperty] private string previewTitle = "";
    [ObservableProperty] private string previewSub = "";
    [ObservableProperty] private bool isCreateVisible;
    [ObservableProperty] private string newBookTitle = "";
    [ObservableProperty] private string newBookDesc = "";
    [ObservableProperty] private string createError = "";
    [ObservableProperty] private bool isImporting;
    [ObservableProperty] private string importHint = "列：单词, 音标, 词性, 中文释义, 英文例句, 例句翻译, 助记（后三列可选）。导入前逐行校验，错误行不会污染已有数据。";

    public ObservableCollection<WordbookSummary> Books { get; } = new();
    public ObservableCollection<Word> SearchResults { get; } = new();
    public ObservableCollection<Word> PreviewWords { get; } = new();

    private string _userId = "";
    private string _previewBookId = "";

    public WordbooksViewModel(WordbookService books, Application.Profile.ProfileService profiles)
    {
        _books = books;
        _profiles = profiles;
    }

    public async Task InitializeAsync(object? arg)
    {
        var user = await _profiles.GetCurrentUserAsync();
        _userId = user.Id;
        // 每次进入词书页重置预览状态，避免上次预览的词书成为隐式导入目标
        IsPreviewVisible = false;
        _previewBookId = "";
        PreviewWords.Clear();
        await ReloadAsync();
        StatusMessage = "";
    }

    private async Task ReloadAsync()
    {
        var list = await _books.ListAsync(_userId);
        Books.Clear();
        foreach (var b in list) Books.Add(b);
    }

    [RelayCommand]
    private async Task Search()
    {
        SearchResults.Clear();
        if (string.IsNullOrWhiteSpace(SearchQuery))
        {
            HasSearchResults = false;
            return;
        }
        var results = await _books.SearchAsync(SearchQuery, 30);
        foreach (var w in results) SearchResults.Add(w);
        HasSearchResults = results.Count > 0;
    }

    [RelayCommand]
    private async Task ClearSearch()
    {
        SearchQuery = "";
        SearchResults.Clear();
        HasSearchResults = false;
        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task Enroll(WordbookSummary book)
    {
        if (book.IsEnrolled) return;
        await _books.EnrollAsync(_userId, book.Id);
        StatusMessage = $"已加入「{book.Title}」，可以开始学习了。";
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task Unenroll(WordbookSummary book)
    {
        if (!book.IsEnrolled) return;
        await _books.UnenrollAsync(_userId, book.Id);
        StatusMessage = $"已从学习计划移除「{book.Title}」（学习记录保留）。";
        await ReloadAsync();
    }

    private const int PreviewLimit = 200;

    [RelayCommand]
    private async Task Preview(WordbookSummary book)
    {
        var words = await _books.GetWordsAsync(book.Id);
        PreviewWords.Clear();
        foreach (var w in words.Take(PreviewLimit)) PreviewWords.Add(w);
        PreviewTitle = book.Title;
        PreviewSub = words.Count > PreviewLimit
            ? $"共 {book.TotalWords} 词（预览前 {PreviewLimit} 词） · {book.Level} · {book.Tags}"
            : $"{book.TotalWords} 词 · {book.Level} · {book.Tags}";
        _previewBookId = book.Id;
        IsPreviewVisible = true;
    }

    [RelayCommand]
    private void ClosePreview()
    {
        IsPreviewVisible = false;
        _previewBookId = "";
        PreviewWords.Clear();
    }

    [RelayCommand]
    private async Task AddSearchWordToPersonal(Word word)
    {
        var stored = await _books.AddToPersonalBookAsync(_userId, word);
        StatusMessage = stored.Success ? $"已把「{word.Spelling}」加入「我的词库」。" : (stored.Error ?? "添加失败");
        await ReloadAsync();
    }

    [RelayCommand]
    private void OpenCreate()
    {
        NewBookTitle = "";
        NewBookDesc = "";
        CreateError = "";
        IsCreateVisible = true;
    }

    [RelayCommand]
    private void CloseCreate() => IsCreateVisible = false;

    [RelayCommand]
    private async Task CreateBook()
    {
        var result = await _books.CreateCustomBookAsync(_userId, NewBookTitle, NewBookDesc);
        if (!result.Success)
        {
            CreateError = result.Error ?? "创建失败";
            return;
        }
        IsCreateVisible = false;
        StatusMessage = $"已创建词书「{NewBookTitle.Trim()}」，现在可以导入单词了。";
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task ImportFile()
    {
        var targetId = _previewBookId;
        if (string.IsNullOrEmpty(targetId))
        {
            var personal = await _books.EnsurePersonalBookAsync(_userId);
            targetId = personal.Id;
        }

        var dialog = new OpenFileDialog
        {
            Title = "选择词书文件（CSV / JSON）",
            Filter = "词书文件 (*.csv;*.txt;*.json)|*.csv;*.txt;*.json|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;

        IsImporting = true;
        try
        {
            var content = await File.ReadAllTextAsync(dialog.FileName);
            var result = await _books.ImportAsync(_userId, targetId, dialog.FileName, content);
            var errors = result.Errors.Count == 0 ? "" : $"；前几条错误：{string.Join("；", result.Errors.Take(3))}";
            StatusMessage = $"导入完成：新增 {result.Added} 词，跳过重复 {result.Skipped} 词，错误 {result.Failed} 行{errors}";
            await ReloadAsync();
            if (IsPreviewVisible && targetId == _previewBookId)
            {
                var words = await _books.GetWordsAsync(targetId);
                PreviewWords.Clear();
                foreach (var w in words.Take(PreviewLimit)) PreviewWords.Add(w);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = "导入失败：" + ex.Message;
        }
        finally
        {
            IsImporting = false;
        }
    }
}
