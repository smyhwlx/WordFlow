using WordFlow.Application.Ports;

namespace WordFlow.Application.Relations;

public sealed record GetConfusablesRequest(Guid WordId, bool SpellingOnly = false);

public sealed record ConfusableItem(
    Guid? WordId,
    string Spelling,
    string RelationType,
    string Phonetic = "",
    string Chinese = "",
    string Contrast = "",
    string Collocation = "");

public sealed class GetConfusables
{
    private readonly IRelationRepository relations;
    private readonly IVocabularyRepository vocabulary;
    private readonly TimeProvider timeProvider;
    private (VocabularyWord Word, string Key)[]? pool;

    public GetConfusables(IRelationRepository relations, IVocabularyRepository vocabulary, TimeProvider timeProvider)
    {
        this.relations = relations ?? throw new ArgumentNullException(nameof(relations));
        this.vocabulary = vocabulary ?? throw new ArgumentNullException(nameof(vocabulary));
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<UseCaseResult<IReadOnlyList<ConfusableItem>>> HandleAsync(GetConfusablesRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        _ = timeProvider.GetUtcNow();
        try
        {
            var source = await vocabulary.GetWordAsync(request.WordId, ct).ConfigureAwait(false);
            if (source is null)
                return new NotFound<IReadOnlyList<ConfusableItem>>($"Word {request.WordId:D} was not found.");
            var all = await PagedReads.AllAsync(
                (page, token) => relations.GetRelationsAsync(request.WordId, page, token),
                (offset, snapshot, token) => relations.ProbeRelationsEndAsync(request.WordId, offset, snapshot, token), ct).ConfigureAwait(false);
            var items = new List<ConfusableItem>();
            foreach (var relation in all.Where(x => RelationKinds.Confusable.Contains(x.RelationType)))
            {
                var target = await vocabulary.GetWordAsync(relation.TargetWordId, ct).ConfigureAwait(false)
                    ?? throw new InvalidDataException($"Relation target {relation.TargetWordId:D} is missing from vocabulary.");
                if (!target.IsLearningHeadword) throw new InvalidDataException("A confusable relation targets a non-headword.");
                items.Add(new ConfusableItem(target.WordId, target.Lemma, relation.RelationType,
                    target.Phonetic, target.Chinese, relation.Contrast, relation.Collocation));
            }
            var spelling = await Task.Run(() => FindSpellingsAsync(source, items, ct), ct).ConfigureAwait(false);
            if (request.SpellingOnly) return new Success<IReadOnlyList<ConfusableItem>>(spelling);

            var misspellings = await PagedReads.AllAsync(
                (page, token) => relations.GetMisspellingsAsync(request.WordId, page, token),
                (offset, snapshot, token) => relations.ProbeMisspellingsEndAsync(request.WordId, offset, snapshot, token), ct).ConfigureAwait(false);
            items.AddRange(misspellings.Select(x => new ConfusableItem(null, $"{x.Spelling} → {source.Lemma}", RelationKinds.Misspelling,
                Chinese: "拼写纠正", Contrast: x.Contrast)));
            var ordered = items.OrderBy(x => x.RelationType, StringComparer.Ordinal)
                .ThenBy(x => x.Spelling, StringComparer.Ordinal)
                .ThenBy(x => x.WordId).ToArray();
            // Keep the full evidence and other relation types in the control center.
            var existing = items.Select(i => i.WordId).ToHashSet();
            return new Success<IReadOnlyList<ConfusableItem>>(ordered.Concat(spelling.Where(i => !existing.Contains(i.WordId))).ToArray());
        }
        catch (TransientStorageException exception)
        {
            return new StorageFailure<IReadOnlyList<ConfusableItem>>(exception.Message);
        }
    }

    private async Task<IReadOnlyList<ConfusableItem>> FindSpellingsAsync(
        VocabularyWord source, List<ConfusableItem> known, CancellationToken ct)
    {
        // The bundled vocabulary is immutable. Do not cache overrides or a cancelled load.
        var words = Volatile.Read(ref pool);
        if (words is null)
        {
            var headwords = await vocabulary.GetSpellingPoolAsync(ct).ConfigureAwait(false);
            words = headwords.Where(w => w.IsLearningHeadword).Select(w => (w, w.Lemma.ToLowerInvariant())).ToArray();
            Interlocked.CompareExchange(ref pool, words, null);
        }
        var hidden = await relations.GetSuppressedSpellingsAsync(source.WordId, ct).ConfigureAwait(false);
        var evidence = known.ToLookup(i => i.WordId);
        var key = source.Lemma.ToLowerInvariant();
        var matches = new List<(int Score, ConfusableItem Item)>();
        foreach (var (target, other) in words)
        {
            ct.ThrowIfCancellationRequested();
            var id = target.WordId;
            if (id == source.WordId || other == key || hidden.Contains(id)) continue;
            int score = SpellingNeighbors.Score(key, other);
            if (score == 0 && !evidence.Contains(id)) continue;
            var rows = evidence[id];
            var reviewed = rows.FirstOrDefault(i => i.RelationType == RelationKinds.SpellingSimilar);
            if (reviewed is not null)
            {
                matches.Add((score, reviewed));
                continue;
            }
            if (score == 0) continue;
            var existing = rows.FirstOrDefault();
            string contrast = existing?.Contrast ?? "";
            matches.Add((score, new ConfusableItem(id, target.Lemma, RelationKinds.SpellingSimilar,
                target.Phonetic, target.Chinese, contrast.Length > 0 ? contrast : SpellingNeighbors.Contrast(key, other),
                existing?.Collocation ?? "")));
        }
        return matches.OrderByDescending(m => m.Score).ThenBy(m => m.Item.Spelling, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Item.WordId).Select(m => m.Item).ToArray();
    }
}
