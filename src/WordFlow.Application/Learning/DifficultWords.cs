using WordFlow.Application.Ports;
using WordFlow.Domain.Learning;
using WordFlow.Domain.Scheduling;

namespace WordFlow.Application.Learning;

public sealed record WordHistory(Guid Id, MemoryState Memory, DateTimeOffset Due,
    DateTimeOffset? ProtectedUntil, IReadOnlyList<RecallAttempt> Attempts);

public interface IDifficultWordStore
{
    Task<IReadOnlyList<WordHistory>> ReadAsync(CancellationToken ct);
    Task<bool> PracticeAsync(Guid id, Rating rating, DateTimeOffset at, DateTimeOffset dayStart, CancellationToken ct);
}

public sealed record DifficultWord(VocabularyWord Word, DifficultyProfile Profile,
    DateTimeOffset Due, bool PracticedToday);

public sealed class DifficultWords(IDifficultWordStore store, IVocabularyRepository vocabulary,
    IFsrsScheduler scheduler, TimeProvider clock)
{
    private IReadOnlyDictionary<Guid, VocabularyWord>? words;

    public async Task<IReadOnlyList<DifficultWord>> LoadAsync(CancellationToken ct)
    {
        var histories = await store.ReadAsync(ct).ConfigureAwait(false);
        if (histories.Count == 0) return [];
        var pool = words ??= (await vocabulary.GetSpellingPoolAsync(ct).ConfigureAwait(false))
            .Where(w => w.IsLearningHeadword).ToDictionary(w => w.WordId);
        var now = clock.GetUtcNow();
        var start = StartOfDay(now);
        var result = new List<DifficultWord>();
        foreach (var item in histories)
        {
            ct.ThrowIfCancellationRequested();
            if (!pool.TryGetValue(item.Id, out var word)) continue;
            var recall = scheduler.Retrievability(item.Memory, now < item.Memory.LastReviewAt ? item.Memory.LastReviewAt : now);
            var today = item.Attempts.Where(a => a.Practice && a.At >= start).ToArray();
            var until = item.ProtectedUntil;
            if (today.Count(a => a.Rating == Rating.Again) >= 3)
            {
                var tomorrow = StartOfDay(start.AddHours(36));
                if (until is null || tomorrow > until) until = tomorrow;
            }
            var profile = DifficultWordPolicy.Evaluate(item.Attempts, recall, item.Due, until, now, clock.LocalTimeZone);
            if (profile is not null) result.Add(new(word, profile, item.Due, today.Length > 0));
        }
        return result.OrderBy(w => w.Profile.ProtectedUntil.HasValue)
            .ThenByDescending(w => w.Profile.Priority).ThenBy(w => w.Due)
            .ThenBy(w => w.Word.Lemma, StringComparer.Ordinal).ToArray();
    }

    public Task<bool> PracticeAsync(Guid id, Rating rating, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return store.PracticeAsync(id, rating, now, StartOfDay(now), ct);
    }

    private DateTimeOffset StartOfDay(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTimeToUtc(TimeZoneInfo.ConvertTime(at, clock.LocalTimeZone).Date, clock.LocalTimeZone);
}
