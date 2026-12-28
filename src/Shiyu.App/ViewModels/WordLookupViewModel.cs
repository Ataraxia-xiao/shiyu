using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shiyu.App.Infrastructure;
using Shiyu.Application.Ai;
using Shiyu.Application.Lexicon;
using Shiyu.Application.Profile;
using Shiyu.Domain;
using Shiyu.Domain.Abstractions;

namespace Shiyu.App.ViewModels;

public sealed record LookupHistoryItem(string Word, string ShortMeaning);

/// <summary>查词视图模型（划词弹窗 + 词典页面共用）：本地词典优先，未收录时自动调用 AI（如已配置），可发音、加入我的词库。</summary>
public sealed partial class WordLookupViewModel : ObservableObject, IPageViewModel
{
    private readonly LookupService _lookup;
    private readonly WordbookService _books;
    private readonly AiService _ai;
    private readonly ProfileService _profiles;
    private readonly SettingsService _settings;
    private readonly ISpeechService _speech;

    private int _version;
    private string _userId = ProfileService.LocalUserId;
    private LookupResult? _current;
    private bool _aiConfigured;

    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool isAiLoading;
    [ObservableProperty] private string query = "";
    [ObservableProperty] private string word = "";
    [ObservableProperty] private string phonetic = "";
    [ObservableProperty] private string partOfSpeech = "";
    [ObservableProperty] private string meaning = "";
    [ObservableProperty] private string exampleEn = "";
    [ObservableProperty] private string exampleCn = "";
    [ObservableProperty] private string collocation = "";
    [ObservableProperty] private string synonyms = "";
    [ObservableProperty] private string mnemonic = "";
    [ObservableProperty] private string sourceText = "";
    [ObservableProperty] private string inflectionNote = "";
    [ObservableProperty] private string notice = "";
    [ObservableProperty] private string addStatus = "";
    [ObservableProperty] private string addButtonText = "＋ 加入我的词库";
    [ObservableProperty] private bool hasResult;
    [ObservableProperty] private bool canAdd;
    [ObservableProperty] private bool hasAiResult;
    [ObservableProperty] private bool hasSearched;

    public ObservableCollection<LookupSuggestion> Suggestions { get; } = new();
    public ObservableCollection<LookupHistoryItem> History { get; } = new();

    public Task InitializeAsync(object? arg) => arg is string term && !string.IsNullOrWhiteSpace(term)
        ? OpenAsync(term)
        : Task.CompletedTask;

    public string PhoneticDisplay => string.IsNullOrWhiteSpace(Phonetic) ? "" : $"/{Phonetic}/";

    partial void OnPhoneticChanged(string value) => OnPropertyChanged(nameof(PhoneticDisplay));

    public WordLookupViewModel(LookupService lookup, WordbookService books, AiService ai,
        ProfileService profiles, SettingsService settings, ISpeechService speech)
    {
        _lookup = lookup;
        _books = books;
        _ai = ai;
        _profiles = profiles;
        _settings = settings;
        _speech = speech;
    }

    public async Task OpenAsync(string rawSelection)
    {
        var term = SelectionWordExtractor.NormalizeSelection(rawSelection);
        if (term.Length == 0) return;
        var version = Interlocked.Increment(ref _version);

        Reset(term);
        IsBusy = true;

        LookupResult result;
        try
        {
            var user = await _profiles.GetCurrentUserAsync();
            _userId = user.Id;
            var snapshot = await _settings.GetSnapshotAsync(_userId);
            _aiConfigured = snapshot.AiConfigured;
            result = await _lookup.LookupAsync(term);
        }
        catch
        {
            result = LookupResult.NotFound(term);
            _aiConfigured = false;
        }
        if (version != _version) return;

        _current = result;
        IsBusy = false;
        HasSearched = true;

        if (result.Found)
        {
            ApplyLocalResult(result);
            return;
        }

        foreach (var s in result.Suggestions) Suggestions.Add(s);
        if (_aiConfigured)
        {
            Notice = "本地词库未收录，正在用 AI 查词…";
            await QueryAiCoreAsync(term, version);
        }
        else
        {
            Notice = "本地词库暂未收录。可在「设置 → AI 配置」后查任意词，或从下方近似词中选择。";
        }
    }

    private void Reset(string term)
    {
        Query = term;
        Word = term;
        Phonetic = "";
        PartOfSpeech = "";
        Meaning = "";
        ExampleEn = "";
        ExampleCn = "";
        Collocation = "";
        Synonyms = "";
        Mnemonic = "";
        SourceText = "";
        InflectionNote = "";
        Notice = "";
        AddStatus = "";
        AddButtonText = "＋ 加入我的词库";
        HasResult = false;
        CanAdd = false;
        HasAiResult = false;
        HasSearched = false;
        IsAiLoading = false;
        Suggestions.Clear();
        _current = null;
    }

    private void ApplyLocalResult(LookupResult r)
    {
        Word = r.Word;
        Phonetic = string.IsNullOrWhiteSpace(r.PhoneticUs) ? r.PhoneticUk : r.PhoneticUs;
        PartOfSpeech = r.PartOfSpeech;
        Meaning = r.MeaningCn;
        ExampleEn = r.ExampleEn;
        ExampleCn = r.ExampleCn;
        Collocation = string.IsNullOrWhiteSpace(r.Collocation) ? "" : "常用搭配：" + r.Collocation;
        Synonyms = string.IsNullOrWhiteSpace(r.Synonyms) ? "" : "同义替换：" + r.Synonyms;
        Mnemonic = string.IsNullOrWhiteSpace(r.Mnemonic) ? "" : "记忆：" + r.Mnemonic;
        InflectionNote = r.FromInflection && !string.Equals(Query, r.Word, StringComparison.OrdinalIgnoreCase)
            ? $"词形还原：{Query} → {r.Word}"
            : "";
        SourceText = r.FromInflection ? r.Source + " · 词形还原" : r.Source;
        HasResult = true;
        CanAdd = true;
        Notice = "";
        PushHistory(Word, Meaning);
    }

    private void PushHistory(string word, string meaning)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        var existing = History.FirstOrDefault(h => string.Equals(h.Word, word, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) History.Remove(existing);
        History.Insert(0, new LookupHistoryItem(word, ShortMeaning(meaning)));
        while (History.Count > 12) History.RemoveAt(History.Count - 1);
    }

    private static string ShortMeaning(string? meaning)
    {
        var text = (meaning ?? "").Replace("\r", "").Replace("\n", "；").Trim();
        return text.Length <= 42 ? text : text[..41] + "…";
    }

    private async Task QueryAiCoreAsync(string term, int version)
    {
        IsAiLoading = true;
        Notice = "";
        try
        {
            var def = await _ai.DefineAsync(_userId, term);
            if (version != _version) return;
            if (def.Degraded || string.IsNullOrWhiteSpace(def.MeaningCn))
            {
                Notice = "AI 暂不可用（或触发限流），可稍后重试；也可以在「设置 → AI 配置」检查接口。";
                return;
            }
            Word = string.IsNullOrWhiteSpace(def.Word) ? term : def.Word;
            Phonetic = def.Phonetic;
            PartOfSpeech = def.PartOfSpeech;
            Meaning = def.MeaningCn;
            ExampleEn = def.ExampleEn;
            ExampleCn = def.ExampleCn;
            Collocation = "";
            Synonyms = "";
            Mnemonic = "";
            if (!string.Equals(Word, term, StringComparison.OrdinalIgnoreCase))
                InflectionNote = $"已按原形查询：{term} → {Word}";
            SourceText = def.FromCache ? "AI 释义 · 缓存" : "AI 释义";
            HasResult = true;
            HasAiResult = true;
            CanAdd = true;
            Notice = "";
            PushHistory(Word, Meaning);
        }
        catch
        {
            if (version == _version)
                Notice = "AI 查词失败，请稍后重试。";
        }
        finally
        {
            if (version == _version) IsAiLoading = false;
        }
    }

    [RelayCommand]
    private async Task Lookup()
    {
        var term = SelectionWordExtractor.NormalizeSelection(Query);
        if (term.Length == 0)
        {
            if (HasSearched) Reset(Query?.Trim() ?? "");
            Notice = "请输入或粘贴要查询的英文单词或短语。";
            return;
        }
        await OpenAsync(Query ?? "");
    }

    [RelayCommand]
    private void ClearHistory() => History.Clear();

    [RelayCommand]
    private async Task LookupSuggestion(string? suggestion)
    {
        if (string.IsNullOrWhiteSpace(suggestion)) return;
        await OpenAsync(suggestion);
    }

    [RelayCommand]
    private void Speak()
    {
        if (!string.IsNullOrWhiteSpace(Word))
            _ = _speech.SpeakAsync(Word, americanAccent: true);
    }

    [RelayCommand]
    private async Task AddToPersonal()
    {
        if (!CanAdd || string.IsNullOrWhiteSpace(Word)) return;
        CanAdd = false;
        var word = BuildWord();
        var result = await _books.AddToPersonalBookAsync(_userId, word);
        if (result.Success)
        {
            AddStatus = "已加入「我的词库」";
            AddButtonText = "✓ 已加入";
        }
        else
        {
            CanAdd = true;
            AddStatus = result.Error ?? "添加失败";
        }
    }

    private Word BuildWord()
    {
        if (_current is { Found: true } r && !HasAiResult &&
            string.Equals(r.Word, Word, StringComparison.OrdinalIgnoreCase))
        {
            return new Word
            {
                Spelling = r.Word,
                PhoneticUk = r.PhoneticUk,
                PhoneticUs = r.PhoneticUs,
                PartOfSpeech = r.PartOfSpeech,
                MeaningCn = r.MeaningCn,
                ExampleEn = r.ExampleEn,
                ExampleCn = r.ExampleCn,
                Mnemonic = r.Mnemonic,
                Collocation = r.Collocation,
                Synonyms = r.Synonyms,
                Difficulty = 3,
                Tags = "查词收藏",
            };
        }
        return new Word
        {
            Spelling = Word,
            PhoneticUk = Phonetic,
            PhoneticUs = Phonetic,
            PartOfSpeech = PartOfSpeech,
            MeaningCn = Meaning,
            ExampleEn = ExampleEn,
            ExampleCn = ExampleCn,
            Difficulty = 3,
            Tags = HasAiResult ? "查词收藏,AI" : "查词收藏",
        };
    }
}
