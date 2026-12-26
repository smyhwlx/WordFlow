using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using WordFlow.Application;
using WordFlow.Application.Learning;
using WordFlow.Application.Ports;
using WordFlow.Application.Relations;
using WordFlow.Domain.Learning;

namespace WordFlow.App.ViewModels;

public sealed record SlashedWordRow(Guid WordId, string Word, string Phonetic, string Chinese, DateTimeOffset? SlashedAt)
{
    public string LocalSlashedAt => SlashedAt?.ToLocalTime().ToString("yyyy/MM/dd HH:mm") ?? "—";
}

public sealed record DailyTrendPoint(DateOnly Day, int Reviewed)
{
    public int Peak { get; init; } = 1;
    public bool IsToday { get; init; }
    public string Label => IsToday ? "今天" : Day.ToString("MM/dd");
    public double BarHeight => 56.0 * Reviewed / Peak;
}

public sealed class ControlCenterViewModel : INotifyPropertyChanged, IDisposable
{
    public const int SuggestionLimit = VocabularyPrefixMatcher.DefaultLimit;

    private readonly ILearningProgressReader progressReader;
    private readonly SuggestionState vocabularySuggestion = new(nameof(IsVocabularySuggestionOpen));
    private readonly SuggestionState confusableSuggestion = new(nameof(IsConfusableSuggestionOpen));
    private readonly SynchronizationContext? context;
    private readonly TimeProvider clock;
    private readonly IVocabularyRepository? vocabulary;
    private readonly GetConfusables? getConfusables;
    private readonly ILearningStore? learningStore;
    private readonly RestoreSlashedWords? restoreSlashedWords;
    private readonly LearningDataChangeNotifier? dataChanges;
    private IReadOnlyList<VocabularyWord>? vocabularyCache;
    private Task<IReadOnlyList<VocabularyWord>>? vocabularyLoad;
    private int reviewedToday;
    private int? queueTotal;
    private int slashedTotal;
    private bool loading;
    private string vocabularyQuery = "";
    private string confusableQuery = "";
    private string libraryStatus = "输入单词后搜索本地 IELTS 词库";
    private string confusableStatus = "输入单词后查看本地易混关系";
    private string slashedStatus = "尚未加载已斩词汇";
    private int slashedPage = 1;
    private int slashedPageSize = 100;
    private int slashedCount;
    private SlashedWordRow? selectedSlashedWord;
    private bool dailyPlanSubscribed;
    private bool alwaysOnTopEnabled;
    private CancellationTokenSource? dataChangeRefreshCancellation;
    private bool disposed;

    public ControlCenterViewModel(
        DailyPlanSettingsViewModel dailyPlan,
        ShortcutSettingsViewModel shortcuts,
        PronunciationSettingsViewModel pronunciation,
        ThemeSettingsViewModel theme,
        ILearningProgressReader progressReader,
        SynchronizationContext? context = null,
        IVocabularyRepository? vocabulary = null,
        GetConfusables? getConfusables = null,
        ILearningStore? learningStore = null,
        RestoreSlashedWords? restoreSlashedWords = null,
        IDailyQueueStore? dailyQueueStore = null,
        TimeProvider? clock = null,
        bool alwaysOnTopEnabled = true,
        LearningDataChangeNotifier? dataChanges = null,
        DifficultWords? difficultWords = null)
    {
        DailyPlan = dailyPlan ?? throw new ArgumentNullException(nameof(dailyPlan));
        Shortcuts = shortcuts ?? throw new ArgumentNullException(nameof(shortcuts));
        Pronunciation = pronunciation ?? throw new ArgumentNullException(nameof(pronunciation));
        Theme = theme ?? throw new ArgumentNullException(nameof(theme));
        this.progressReader = progressReader ?? throw new ArgumentNullException(nameof(progressReader));
        this.context = context;
        this.clock = clock ?? TimeProvider.System;
        this.vocabulary = vocabulary;
        this.getConfusables = getConfusables;
        if (difficultWords is not null && getConfusables is not null)
            Difficult = new DifficultWordsViewModel(difficultWords, getConfusables, shortcuts.Labels, pronunciation);
        this.learningStore = learningStore;
        this.restoreSlashedWords = restoreSlashedWords;
        this.alwaysOnTopEnabled = alwaysOnTopEnabled;
        this.dataChanges = dataChanges;
        LearningHistory = dailyQueueStore is null ? null : new LearningHistoryViewModel(dailyQueueStore, this.clock, context);
        if (dataChanges is not null) dataChanges.CommittedDataChanged += OnCommittedDataChanged;
    }

    public DailyPlanSettingsViewModel DailyPlan { get; }
    public ShortcutSettingsViewModel Shortcuts { get; }
    public PronunciationSettingsViewModel Pronunciation { get; }
    public ThemeSettingsViewModel Theme { get; }
    public DifficultWordsViewModel? Difficult { get; }
    public LearningHistoryViewModel? LearningHistory { get; }
    public ObservableCollection<VocabularyWord> VocabularyResults { get; } = [];
    public ObservableCollection<ConfusableRow> ConfusableResults { get; } = [];
    public ObservableCollection<SlashedWordRow> SlashedWords { get; } = [];
    public ObservableCollection<DailyTrendPoint> SevenDayTrend { get; } = [];
    public ObservableCollection<WordSuggestion> VocabularySuggestions => vocabularySuggestion.Items;
    public ObservableCollection<WordSuggestion> ConfusableSuggestions => confusableSuggestion.Items;

    public int ReviewedToday { get => reviewedToday; private set => Set(ref reviewedToday, value); }
    public int SlashedTotal { get => slashedTotal; private set => Set(ref slashedTotal, value); }
    public int DailyTarget => queueTotal ?? DailyPlan.NewLimit + DailyPlan.SoftReviewLimit;
    public int RemainingToday => Math.Max(0, DailyTarget - ReviewedToday);
    public double ProgressRatio => DailyTarget == 0 ? 0 : Math.Clamp((double)ReviewedToday / DailyTarget, 0, 1);
    public string TodayHint => RemainingToday == 0 ? "当前任务已完成" : $"还剩 {RemainingToday} 次  ·  约 {EstimatedMinutes} 分钟";
    public int EstimatedMinutes => Math.Max(0, (int)Math.Ceiling(RemainingToday * 0.35));
    public bool IsLoading { get => loading; private set => Set(ref loading, value); }
    public string Version => Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "本地构建";
    public string OfflineStatus => "完全离线 · 数据仅保存在本机";
    public bool AlwaysOnTopEnabled { get => alwaysOnTopEnabled; set => Set(ref alwaysOnTopEnabled, value); }

    public string VocabularyQuery
    {
        get => vocabularyQuery;
        set
        {
            if (!Set(ref vocabularyQuery, value)) return;
            ScheduleSuggestions(vocabularySuggestion, value);
        }
    }

    public string ConfusableQuery
    {
        get => confusableQuery;
        set
        {
            if (!Set(ref confusableQuery, value)) return;
            ScheduleSuggestions(confusableSuggestion, value);
        }
    }

    public bool IsVocabularySuggestionOpen => vocabularySuggestion.IsOpen;
    public bool IsConfusableSuggestionOpen => confusableSuggestion.IsOpen;
    internal Task VocabularySuggestionRefresh => vocabularySuggestion.Pending;
    internal Task ConfusableSuggestionRefresh => confusableSuggestion.Pending;

    public string LibraryStatus { get => libraryStatus; private set => Set(ref libraryStatus, value); }
    public string ConfusableStatus { get => confusableStatus; private set => Set(ref confusableStatus, value); }
    public string SlashedStatus { get => slashedStatus; private set => Set(ref slashedStatus, value); }
    public int SlashedPage { get => slashedPage; private set { if (Set(ref slashedPage, value)) { Raise(nameof(SlashedRange)); Raise(nameof(CanGoPreviousSlashed)); Raise(nameof(CanGoNextSlashed)); } } }
    public int SlashedPageSize { get => slashedPageSize; set { if (Set(ref slashedPageSize, value)) { SlashedPage = 1; Raise(nameof(SlashedRange)); } } }
    public int SlashedCount { get => slashedCount; private set { if (Set(ref slashedCount, value)) { Raise(nameof(SlashedRange)); Raise(nameof(SlashedPageCount)); Raise(nameof(CanGoNextSlashed)); } } }
    public int SlashedPageCount => Math.Max(1, (int)Math.Ceiling((double)SlashedCount / Math.Max(1, SlashedPageSize)));
    public bool CanGoPreviousSlashed => SlashedPage > 1;
    public bool CanGoNextSlashed => SlashedPage < SlashedPageCount;
    public string SlashedRange => SlashedCount == 0 ? "0 条" : $"第 {(SlashedPage - 1) * SlashedPageSize + 1}–{Math.Min(SlashedPage * SlashedPageSize, SlashedCount)} 条，共 {SlashedCount} 条";
    public SlashedWordRow? SelectedSlashedWord { get => selectedSlashedWord; set => Set(ref selectedSlashedWord, value); }
    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await DailyPlan.RestoreAsync(ct).ConfigureAwait(false);
        await Pronunciation.RestoreAsync(ct).ConfigureAwait(false);
        await RefreshProgressAsync(ct).ConfigureAwait(false);
        if (!dailyPlanSubscribed)
        {
            DailyPlan.PropertyChanged += OnDailyPlanChanged;
            dailyPlanSubscribed = true;
        }
    }

    public async Task RefreshProgressAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        try
        {
            Task historyLoad = LearningHistory?.LoadAsync(ct) ?? Task.CompletedTask;
            DateOnly today = GetDashboardDay(clock);
            var snapshot = await progressReader.GetDailyStatisticsAsync(today, ct).ConfigureAwait(false);
            var trend = new List<DailyTrendPoint>();
            for (int offset = 6; offset >= 0; offset--)
            {
                DateOnly day = today.AddDays(-offset);
                var point = await progressReader.GetDailyStatisticsAsync(day, ct).ConfigureAwait(false);
                trend.Add(new DailyTrendPoint(day, point.ReviewedToday));
            }
            Publish(() =>
            {
                queueTotal = snapshot.QueueTotal;
                Raise(nameof(DailyTarget));
                ReviewedToday = snapshot.ReviewedToday;
                SlashedTotal = snapshot.SlashedTotal;
                SevenDayTrend.Clear();
                var peak = Math.Max(1, trend.Max(point => point.Reviewed));
                foreach (var point in trend)
                    SevenDayTrend.Add(point with { Peak = peak, IsToday = point.Day == today });
                Raise(nameof(RemainingToday)); Raise(nameof(ProgressRatio)); Raise(nameof(EstimatedMinutes)); Raise(nameof(TodayHint));
            });
            await historyLoad.ConfigureAwait(false);
        }
        finally { Publish(() => IsLoading = false); }
    }

    public Task SaveDailyPlanAsync(CancellationToken ct = default) => DailyPlan.SaveAsync(ct);

    /// <summary>Warms the headword cache so the first keystroke already has candidates.</summary>
    public async Task PrepareVocabularyAsync(CancellationToken ct = default)
    {
        if (vocabulary is null) return;
        try { await GetVocabularyAsync(ct).ConfigureAwait(false); }
        catch { /* The explicit search surfaces storage errors; preloading stays silent. */ }
    }

    public async Task SearchVocabularyAsync(CancellationToken ct = default)
    {
        ClearSuggestions(vocabularySuggestion);
        if (vocabulary is null) { LibraryStatus = "词库服务尚未连接"; return; }
        string query = VocabularyQuery.Trim();
        if (query.Length == 0) { VocabularyResults.Clear(); LibraryStatus = "请输入英文单词或中文释义"; return; }
        var all = await GetVocabularyAsync(ct).ConfigureAwait(false);
        var matches = all.Where(word => word.Lemma.Contains(query, StringComparison.OrdinalIgnoreCase)
                || word.Chinese.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(word => word.Lemma.Equals(query, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(word => word.Lemma.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(word => word.Lemma.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(200).ToArray();
        Publish(() =>
        {
            VocabularyResults.Clear();
            foreach (var word in matches) VocabularyResults.Add(word);
            LibraryStatus = matches.Length == 0 ? "本地词库中未找到匹配词条" : $"找到 {matches.Length} 条（最多显示 200 条）";
        });
    }

    public async Task SearchConfusablesAsync(CancellationToken ct = default)
    {
        ClearSuggestions(confusableSuggestion);
        if (vocabulary is null || getConfusables is null) { ConfusableStatus = "易混词服务尚未连接"; return; }
        string query = ConfusableQuery.Trim();
        var all = await GetVocabularyAsync(ct).ConfigureAwait(false);
        var word = all.FirstOrDefault(item => string.Equals(item.Lemma, query, StringComparison.OrdinalIgnoreCase));
        if (word is null) { ConfusableResults.Clear(); ConfusableStatus = "本地词库中没有完全匹配的词条，请输入完整单词或从下拉候选中选择"; return; }
        var result = await getConfusables.HandleAsync(new GetConfusablesRequest(word.WordId), ct).ConfigureAwait(false);
        Publish(() =>
        {
            ConfusableResults.Clear();
            if (result is Success<IReadOnlyList<ConfusableItem>> success)
            {
                foreach (var item in success.Value) ConfusableResults.Add(new ConfusableRow(item));
                ConfusableStatus = success.Value.Count == 0 ? "暂无可靠易混词" : $"{word.Lemma} · {success.Value.Count} 条易混关系";
            }
            else ConfusableStatus = result switch { StorageFailure<IReadOnlyList<ConfusableItem>> failure => failure.Message, NotFound<IReadOnlyList<ConfusableItem>> missing => missing.Message, _ => "无法读取易混关系" };
        });
    }

    /// <summary>Applies a picked suggestion and runs the page search for it.</summary>
    public async Task CommitVocabularySuggestionAsync(WordSuggestion? suggestion, CancellationToken ct = default)
    {
        if (suggestion is null) return;
        SetVocabularyQuerySilently(suggestion.Lemma);
        ClearSuggestions(vocabularySuggestion);
        await SearchVocabularyAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Applies a picked suggestion and loads its confusable relations.</summary>
    public async Task CommitConfusableSuggestionAsync(WordSuggestion? suggestion, CancellationToken ct = default)
    {
        if (suggestion is null) return;
        SetConfusableQuerySilently(suggestion.Lemma);
        ClearSuggestions(confusableSuggestion);
        await SearchConfusablesAsync(ct).ConfigureAwait(false);
    }

    public void DismissSuggestions(bool confusable)
    {
        if (disposed) return;
        ClearSuggestions(confusable ? confusableSuggestion : vocabularySuggestion);
    }

    public async Task LoadSlashedPageAsync(CancellationToken ct = default)
    {
        if (learningStore is null || vocabulary is null) { SlashedStatus = "学习记录服务尚未连接"; return; }
        int skip = Math.Max(0, (SlashedPage - 1) * SlashedPageSize);
        var page = await learningStore.GetSlashedCardsAsync(new PageRequest(skip, SlashedPageSize), ct).ConfigureAwait(false);
        SlashedCount = page.TotalCount;
        var rows = new List<SlashedWordRow>();
        foreach (var card in page.Items)
        {
            var word = await vocabulary.GetWordAsync(card.Id, ct).ConfigureAwait(false);
            rows.Add(new SlashedWordRow(card.Id, word?.Lemma ?? card.Id.ToString("D"), word?.Phonetic ?? "", word?.Chinese ?? "", card.Slash.SlashedAt));
        }
        Publish(() =>
        {
            SlashedWords.Clear();
            foreach (var row in rows) SlashedWords.Add(row);
            SlashedStatus = SlashedCount == 0 ? "还没有已斩词汇" : SlashedRange;
        });
    }

    public async Task ChangeSlashedPageAsync(int delta, CancellationToken ct = default)
    {
        int next = Math.Clamp(SlashedPage + delta, 1, SlashedPageCount);
        if (next == SlashedPage) return;
        SlashedPage = next; Raise(nameof(SlashedRange));
        await LoadSlashedPageAsync(ct).ConfigureAwait(false);
    }

    public async Task RestoreSelectedSlashedAsync(CancellationToken ct = default)
    {
        if (SelectedSlashedWord is null || learningStore is null || restoreSlashedWords is null) { SlashedStatus = "请先选择一个已斩词汇"; return; }
        var selected = SelectedSlashedWord;
        var projection = await learningStore.GetCardProjectionAsync(selected.WordId, ct).ConfigureAwait(false);
        if (projection is null) { SlashedStatus = "该词的学习状态不存在"; return; }
        var result = await restoreSlashedWords.HandleAsync(new RestoreSlashedWordRequest(Guid.NewGuid(), Guid.NewGuid(), projection.Card.Id, projection.Revision, RestoreMode.Scheduled), ct).ConfigureAwait(false);
        if (result is Success<CardState>)
        {
            await LoadSlashedPageAsync(ct).ConfigureAwait(false);
            await RefreshProgressAsync(ct).ConfigureAwait(false);
            Publish(() => SlashedStatus = $"已恢复 {selected.Word}   ·   {SlashedRange}");
        }
        else Publish(() => SlashedStatus = "取消斩失败，请刷新后重试");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (dataChanges is not null) dataChanges.CommittedDataChanged -= OnCommittedDataChanged;
        var cancellation = Interlocked.Exchange(ref dataChangeRefreshCancellation, null);
        if (cancellation is not null)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
        if (dailyPlanSubscribed) DailyPlan.PropertyChanged -= OnDailyPlanChanged;
        Shortcuts.Dispose();
        Pronunciation.Dispose();
    }

    private Task<IReadOnlyList<VocabularyWord>> GetVocabularyAsync(CancellationToken ct)
    {
        if (vocabularyCache is not null) return Task.FromResult(vocabularyCache);
        if (vocabulary is null) return Task.FromResult<IReadOnlyList<VocabularyWord>>([]);
        // A single in-flight load is shared by every keystroke, so typing cannot fan out
        // into dozens of page reads against the offline corpus.
        return vocabularyLoad ??= LoadVocabularyAsync(ct);
    }

    private async Task<IReadOnlyList<VocabularyWord>> LoadVocabularyAsync(CancellationToken ct)
    {
        try
        {
            var words = new List<VocabularyWord>();
            int offset = 0;
            while (true)
            {
                var page = await vocabulary!.GetWordsAsync(new PageRequest(offset, 500), ct).ConfigureAwait(false);
                words.AddRange(page.Items.Where(item => item.IsLearningHeadword));
                offset += page.Items.Count;
                if (page.HasMore != true || page.Items.Count == 0) break;
            }
            vocabularyCache = words;
            return words;
        }
        finally
        {
            vocabularyLoad = null;
        }
    }

    private void ScheduleSuggestions(SuggestionState state, string? query) =>
        state.Pending = RefreshSuggestionsAsync(state, query);

    private async Task RefreshSuggestionsAsync(SuggestionState state, string? query)
    {
        int generation = ++state.Generation;
        string needle = (query ?? "").Trim();
        if (needle.Length == 0 || vocabulary is null)
        {
            Publish(() => PublishSuggestions(state, generation, []));
            return;
        }

        IReadOnlyList<VocabularyWord> words;
        try { words = await GetVocabularyAsync(CancellationToken.None).ConfigureAwait(false); }
        catch { Publish(() => PublishSuggestions(state, generation, [])); return; }

        // Matching happens off the UI thread; only the publish below touches bound state.
        var matches = VocabularyPrefixMatcher.Match(words, needle, SuggestionLimit);
        Publish(() => PublishSuggestions(state, generation, matches));
    }

    private void PublishSuggestions(SuggestionState state, int generation, IReadOnlyList<VocabularyWord> matches)
    {
        if (disposed || generation != state.Generation) return;
        state.Items.Clear();
        foreach (var word in matches) state.Items.Add(new WordSuggestion(word));
        SetSuggestionOpen(state, matches.Count > 0);
    }

    private void ClearSuggestions(SuggestionState state)
    {
        state.Generation++;
        state.Items.Clear();
        SetSuggestionOpen(state, false);
    }

    private void SetSuggestionOpen(SuggestionState state, bool open)
    {
        if (state.IsOpen == open) return;
        state.IsOpen = open;
        Raise(state.OpenProperty);
    }

    private void SetVocabularyQuerySilently(string value)
    {
        if (string.Equals(vocabularyQuery, value, StringComparison.Ordinal)) return;
        vocabularyQuery = value;
        Raise(nameof(VocabularyQuery));
    }

    private void SetConfusableQuerySilently(string value)
    {
        if (string.Equals(confusableQuery, value, StringComparison.Ordinal)) return;
        confusableQuery = value;
        Raise(nameof(ConfusableQuery));
    }

    private sealed class SuggestionState(string openProperty)
    {
        public string OpenProperty { get; } = openProperty;
        public ObservableCollection<WordSuggestion> Items { get; } = [];
        public bool IsOpen { get; set; }
        public int Generation { get; set; }
        public Task Pending { get; set; } = Task.CompletedTask;
    }

    private void OnDailyPlanChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(DailyPlanSettingsViewModel.NewLimit) or nameof(DailyPlanSettingsViewModel.SoftReviewLimit) or nameof(DailyPlanSettingsViewModel.Plan))
        { Raise(nameof(DailyTarget)); Raise(nameof(RemainingToday)); Raise(nameof(ProgressRatio)); Raise(nameof(EstimatedMinutes)); Raise(nameof(TodayHint)); }
    }

    private void OnCommittedDataChanged(object? sender, EventArgs args)
    {
        if (disposed) return;
        if (context is not null && context != SynchronizationContext.Current)
        {
            context.Post(_ => ScheduleDataChangeRefresh(), null);
            return;
        }
        ScheduleDataChangeRefresh();
    }

    private void ScheduleDataChangeRefresh()
    {
        if (disposed) return;
        var next = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref dataChangeRefreshCancellation, next);
        previous?.Cancel();
        _ = RefreshAfterDataChangeAsync(next);
    }

    private async Task RefreshAfterDataChangeAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(75), cancellation.Token);
            await RefreshProgressAsync(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch { }
        finally
        {
            Interlocked.CompareExchange(ref dataChangeRefreshCancellation, null, cancellation);
            cancellation.Dispose();
        }
    }

    internal static DateOnly GetDashboardDay(TimeProvider clock) =>
        DateOnly.FromDateTime((clock ?? throw new ArgumentNullException(nameof(clock))).GetLocalNow().DateTime);

    private void Publish(Action action)
    {
        if (disposed) return;
        if (context is null || context == SynchronizationContext.Current) action();
        else context.Post(_ => { if (!disposed) action(); }, null);
    }
    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null) { if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; Raise(name); return true; }
    private void Raise(string? name) => PropertyChanged?.Invoke(this, new(name));
}
