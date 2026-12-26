using CommunityToolkit.Mvvm.ComponentModel;
using WordFlow.Application;
using WordFlow.Application.Learning;
using WordFlow.Application.Relations;
using WordFlow.Application.Shortcuts;
using WordFlow.Domain.Learning;
using WordFlow.Domain.Scheduling;

namespace WordFlow.App.ViewModels;

public sealed record DifficultWordRow(DifficultWord Entry)
{
    public Guid Id => Entry.Word.WordId;
    public string Word => Entry.Word.Lemma;
    public string Phonetic => Entry.Word.Phonetic;
    public string Meaning => Entry.Word.Chinese.Replace("\\n", "\n");
    public DifficultyTag Tags => Entry.Profile.Tags;
    public bool Available => Entry.Profile.ProtectedUntil is null;
    public string Categories => string.Join(" · ", DifficultWordsViewModel.Filters.Skip(1)
        .Where(f => Tags.HasFlag(f.Tag)).Select(f => f.Name));
    public string Recall => Entry.Profile.Recall.ToString("P0");
    public string Due => Entry.Due.ToLocalTime().ToString("MM/dd HH:mm");
    public string Status => Entry.Profile.ProtectedUntil is { } until
        ? $"休息至 {until.ToLocalTime():MM/dd HH:mm}" : Entry.PracticedToday ? "今日已练" : "可练习";
    public string Evidence => $"不认识 {Entry.Profile.History.Count(a => a.Rating == Rating.Again)} · 模糊 {Entry.Profile.History.Count(a => a.Rating == Rating.Hard)}";
    public string Recent => string.Join("   ", Entry.Profile.History.TakeLast(5).Select(a =>
        $"{a.At.ToLocalTime():MM/dd} {(a.Practice ? "练·" : "")}{RatingName(a.Rating)}"));
    private static string RatingName(Rating rating) => rating switch
    {
        Rating.Again => "不认识", Rating.Hard => "模糊", _ => "认识"
    };
}

public sealed class DifficultWordsViewModel(DifficultWords service, GetConfusables confusables, ShortcutLabelMap labels, PronunciationSettingsViewModel speech)
    : ObservableObject
{
    public sealed record Filter(string Name, DifficultyTag Tag);
    public static IReadOnlyList<Filter> Filters { get; } =
    [
        new("待巩固", DifficultyTag.None), new("顽固", DifficultyTag.Persistent),
        new("模糊", DifficultyTag.Uncertain), new("复发", DifficultyTag.Relapsed),
        new("高风险", DifficultyTag.AtRisk), new("已攻克", DifficultyTag.Mastered)
    ];

    private DifficultWordRow[] all = [], rows = [], round = [];
    private readonly HashSet<Guid> missed = [];
    private int index, generation, skipped;
    private bool revealed, saving, loading, loaded, loadFailed;
    private string search = "", notice = "", feedback = "";
    private Filter filter = Filters[0];
    private DifficultWordRow? selected;
    private IReadOnlyList<ConfusableItem> comparisons = [];

    public IReadOnlyList<Filter> Choices => Filters;
    public Filter Category { get => filter; set { if (value is not null && SetProperty(ref filter, value)) ApplyFilter(); } }
    public string Search { get => search; set { if (SetProperty(ref search, value)) ApplyFilter(); } }
    public IReadOnlyList<DifficultWordRow> Rows => rows;
    public DifficultWordRow? Selected { get => selected; set => SetProperty(ref selected, value); }
    public string Summary => loadFailed ? "困难词读取失败，请刷新重试" : !loaded ? "正在读取学习记录…" : $"待巩固 {all.Count(w => w.Tags != DifficultyTag.Mastered)}  ·  今日已练 {all.Count(w => w.Entry.PracticedToday)}  ·  已攻克 {all.Count(w => w.Tags == DifficultyTag.Mastered)}";
    public string Suggestion => !loaded || loadFailed ? "" : all.FirstOrDefault(w => w.Available && !w.Entry.PracticedToday && w.Tags != DifficultyTag.Mastered) is { } next
        ? $"建议先练 {next.Word}  ·  {next.Categories}" : "今天没有新的困难词需要加练";
    public string CountText => loading ? "正在整理学习记录…" : rows.Length == 0 ? "当前条件下没有匹配的单词" : $"共 {rows.Length} 个 · 今日可新练 {rows.Count(w => w.Available && !w.Entry.PracticedToday)} 个 · 选词查看释义";
    public string Notice { get => notice; private set => SetProperty(ref notice, value); }
    public string Feedback { get => feedback; private set => SetProperty(ref feedback, value); }
    public bool CanStart => !saving && !loading && rows.Any(w => w.Available);
    public IReadOnlyList<int> BatchSizes { get; } = [5, 10, 20, 30, 50];
    public bool CanStartBatch => !saving && !loading && rows.Any(w => w.Available && !w.Entry.PracticedToday);
    public bool Browsing => !Practicing;
    public bool Practicing => round.Length > 0;
    public DifficultWordRow? Current => round.ElementAtOrDefault(index);
    public bool CanReveal => Practicing && !revealed;
    public bool Revealed => revealed;
    public bool CanRate => revealed && !saving;
    public double RoundProgress => round.Length == 0 ? 0 : (double)index / round.Length;
    public string Progress => $"专项练习    {index + 1} / {round.Length}";
    public string AgainLabel => $"不认识   {labels[ShortcutAction.Again]}";
    public string HardLabel => $"模糊   {labels[ShortcutAction.Hard]}";
    public string GoodLabel => $"认识   {labels[ShortcutAction.Good]}";
    public string CompareLabel => $"形近辨析   {labels[ShortcutAction.ToggleConfusables]}";
    public IReadOnlyList<ConfusableItem> Comparisons => comparisons;
    public bool CanRetry => Browsing && !loading && all.Any(w => w.Available && missed.Contains(w.Id));

    public async Task RefreshAsync()
    {
        if (Practicing || saving) return;
        int request = ++generation;
        loading = true;
        NotifyList();
        try
        {
            var result = await Task.Run(() => service.LoadAsync(default));
            if (request != generation) return;
            if (loadFailed) Notice = "";
            loadFailed = false;
            loaded = true;
            all = result.Select(w => new DifficultWordRow(w)).ToArray();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            if (request != generation) return;
            loadFailed = true;
            loaded = true;
            all = [];
            ApplyFilter();
            Notice = $"读取困难词失败，请刷新重试。{ex.Message}";
        }
        finally
        {
            if (request == generation) { loading = false; NotifyList(); }
        }
    }

    private void ApplyFilter()
    {
        var id = Selected?.Id;
        var needle = search.Trim();
        rows = all.Where(w => filter.Tag == DifficultyTag.None ? w.Tags != DifficultyTag.Mastered : w.Tags.HasFlag(filter.Tag))
            .Where(w => w.Word.Contains(needle, StringComparison.OrdinalIgnoreCase) || w.Meaning.Contains(needle, StringComparison.Ordinal))
            .ToArray();
        OnPropertyChanged(nameof(Rows));
        Selected = rows.FirstOrDefault(w => w.Id == id);
        NotifyList();
    }

    private void NotifyList()
    {
        OnPropertyChanged(nameof(Summary)); OnPropertyChanged(nameof(Suggestion));
        OnPropertyChanged(nameof(CanStart)); OnPropertyChanged(nameof(CanStartBatch)); OnPropertyChanged(nameof(CanRetry)); OnPropertyChanged(nameof(CountText));
    }

    public void Start(bool retry = false, bool selectedOnly = false, int? batchSize = null)
    {
        if (Practicing || saving || loading) return;
        var candidates = retry ? all.Where(w => missed.Contains(w.Id)) :
            selectedOnly ? rows.Where(w => w.Id == Selected?.Id) : rows;
        var available = candidates.Where(w => w.Available);
        round = batchSize is int count ? available.Where(w => !w.Entry.PracticedToday).Take(count).ToArray()
            : available.OrderBy(w => w.Entry.PracticedToday).ToArray();
        if (round.Length == 0) { Notice = "这些词正在休息，稍后再练。"; return; }
        missed.Clear();
        index = skipped = 0;
        Notice = "";
        NextPrompt();
    }

    private void NextPrompt()
    {
        comparisons = [];
        Feedback = "";
        revealed = false;
        OnPropertyChanged(string.Empty);
    }

    public void Pronounce()
    {
        if (Current is { } word) Feedback = speech.Execute(word.Id, word.Word).AccessibleMessage;
    }

    public void Reveal()
    {
        if (!CanReveal) return;
        revealed = true;
        OnPropertyChanged(nameof(CanReveal)); OnPropertyChanged(nameof(Revealed)); OnPropertyChanged(nameof(CanRate));
    }

    public async Task CompareAsync()
    {
        if (Current is not { } word) return;
        Reveal();
        if (comparisons.Count > 0) { comparisons = []; OnPropertyChanged(nameof(Comparisons)); return; }
        try
        {
            var result = await confusables.HandleAsync(new(word.Id, SpellingOnly: true), default);
            if (Current != word) return;
            if (result is Success<IReadOnlyList<ConfusableItem>> success)
            {
                comparisons = success.Value.Select(w => w with { Chinese = w.Chinese.Replace("\\n", "\n") }).ToArray();
                OnPropertyChanged(nameof(Comparisons));
                Feedback = comparisons.Count == 0 ? "词池中暂无形近词" : "";
            }
            else Feedback = "形近词暂时无法读取";
        }
        catch (Exception) { if (Current == word) Feedback = "形近词暂时无法读取"; }
    }

    public async Task RateAsync(Rating rating)
    {
        if (!CanRate || Current is not { } word) return;
        saving = true;
        OnPropertyChanged(nameof(CanRate));
        try
        {
            if (!await service.PracticeAsync(word.Id, rating, default)) skipped++;
            else if (rating != Rating.Good) missed.Add(word.Id);
            index++;
        }
        catch (Exception ex) { Feedback = $"本次未保存，请重试。{ex.Message}"; return; }
        finally { saving = false; OnPropertyChanged(nameof(CanRate)); }
        if (index == round.Length) await FinishAsync();
        else NextPrompt();
    }

    public async Task FinishAsync()
    {
        if (!Practicing || saving) return;
        Notice = index == 0 ? "" : $"本轮已练 {index - skipped} 个，认识 {index - skipped - missed.Count} 个，待再练 {missed.Count} 个。"
            + (skipped == 0 ? "" : $"已跳过 {skipped} 个状态有变的词。");
        round = [];
        index = 0;
        NextPrompt();
        await RefreshAsync();
    }
}
