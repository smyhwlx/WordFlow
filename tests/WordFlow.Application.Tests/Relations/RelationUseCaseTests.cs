using System.Data.Common;
using WordFlow.Application.Ports;
using WordFlow.Application.Relations;

namespace WordFlow.Application.Tests.Relations;

public sealed class RelationUseCaseTests
{
    [Fact]
    public async Task Spelling_drawer_searches_the_whole_pool_in_both_directions_without_a_degree_cap()
    {
        var words = new[] { "form", "farm", "foam", "fork", "fort", "firm", "from", "table", "norm", "Form" }
            .Select((word, i) => Word(i + 1, word)).Append(Word(15, "forms") with { IsLearningHeadword = false }).ToArray();
        var repository = new FakeRelations([new(Id(1), Id(8), RelationKinds.TopicConfusable, RelationDirection.Forward)],
            [new("foorm", Id(1))]);
        var query = new GetConfusables(repository, new FakeVocabulary(words, []), TimeProvider.System);
        var matches = await Spellings(query, 1);
        Assert.Equal("from", matches[0].Spelling);
        Assert.Equal(7, matches.Count);
        Assert.All(matches, m => Assert.Equal(RelationKinds.SpellingSimilar, m.RelationType));
        Assert.DoesNotContain(matches, m => m.WordId == Id(1) || m.WordId == Id(10) || m.WordId == Id(15));
        Assert.Contains(matches, m => m.Spelling == "foam");
        Assert.Contains(matches, m => m.Spelling == "fort");
        Assert.Contains(await Spellings(query, 7), m => m.Spelling == "form");
    }

    [Theory]
    [InlineData("desert", "dessert", "deserve", "desertion")]
    [InlineData("quite", "quiet", "quote", "quilt")]
    [InlineData("affect", "effect", "affected", "affection")]
    [InlineData("lose", "loose", "love", "sole")]
    [InlineData("later", "latter", "layer", "lateral")]
    [InlineData("conversation", "conservation", "conversational", "conversion")]
    [InlineData("form", "from", "farm", "formal")]
    [InlineData("adapt", "adept", "adopt", "adaptive")]
    public async Task Ranks_by_shape_even_when_a_more_distant_word_has_reviewed_notes(
        string source, string first, string second, string third)
    {
        var words = new[] { Word(1, source), Word(2, first), Word(3, second), Word(4, third) };
        var relations = new FakeRelations([new(Id(1), Id(4), RelationKinds.SpellingSimilar,
            RelationDirection.Bidirectional, Contrast: "原有辨析")]);
        foreach (var pool in new[] { words, words.Reverse().ToArray() })
        {
            var query = new GetConfusables(relations, new FakeVocabulary(pool, []), TimeProvider.System);
            var matches = await Spellings(query, 1);
            Assert.Equal(new[] { first, second, third }, matches.Select(m => m.Spelling));
            Assert.Equal("原有辨析", matches[2].Contrast);
        }
    }

    [Theory]
    [InlineData("sensible", "sensitive")]
    [InlineData("eliminate", "illuminate")]
    [InlineData("adapt", "adopt")]
    [InlineData("quite", "quiet")]
    [InlineData("desert", "dessert")]
    [InlineData("affect", "effect")]
    [InlineData("later", "latter")]
    [InlineData("angle", "angel")]
    [InlineData("form", "from")]
    [InlineData("trial", "trail")]
    [InlineData("accept", "except")]
    [InlineData("personal", "personnel")]
    [InlineData("conserve", "converse")]
    [InlineData("corporate", "correlate")]
    [InlineData("broad", "board")]
    public async Task Finds_visual_neighbors_even_without_reviewed_edges(string a, string b)
    {
        var query = new GetConfusables(new FakeRelations([]), new FakeVocabulary([Word(1, a), Word(2, b)], []), TimeProvider.System);
        Assert.Equal(b, Assert.Single(await Spellings(query, 1)).Spelling);
        Assert.Equal(a, Assert.Single(await Spellings(query, 2)).Spelling);
    }

    [Fact]
    public async Task Honors_suppression_and_does_not_pad_with_generic_suffixes_or_invalid_spellings()
    {
        var words = new[] { Word(1, "station"), Word(2, "stating"), Word(3, "function"), Word(4, "statue"),
            Word(5, "situation") with { IsLearningHeadword = false }, Word(6, "stations") };
        var repository = new FakeRelations([new(Id(1), Id(6), RelationKinds.SpellingSimilar,
            RelationDirection.Bidirectional, Contrast: "辨析")], [new("staion", Id(1))]);
        var query = new GetConfusables(repository, new FakeVocabulary(words, []), TimeProvider.System);
        Assert.Contains(await Spellings(query, 1), x => x.Spelling == "stating");
        await repository.SetOverrideAsync(new(Id(1), Id(2), RelationKinds.SpellingSimilar, false), default);
        var results = await Spellings(query, 1);
        Assert.Equal("辨析", Assert.Single(results, x => x.Spelling == "stations").Contrast);
        Assert.DoesNotContain(results, x => x.WordId is null || x.WordId == Id(2) || x.WordId == Id(3) || x.WordId == Id(5));
        Assert.Contains(await Spellings(query, 2), x => x.Spelling == "station");
    }

    private static async Task<IReadOnlyList<ConfusableItem>> Spellings(GetConfusables query, int id) =>
        Assert.IsType<Success<IReadOnlyList<ConfusableItem>>>(await query.HandleAsync(new(Id(id), SpellingOnly: true), default)).Value;

    [Fact]
    public async Task No_relations_returns_a_successful_empty_result()
    {
        var source = Word(1, "plain");
        var vocabulary = new FakeVocabulary([source], []);
        var relations = new FakeRelations([]);

        var synonyms = await new GetSynonyms(relations, vocabulary, TimeProvider.System)
            .HandleAsync(new(source.WordId), default);
        var confusables = await new GetConfusables(relations, vocabulary, TimeProvider.System)
            .HandleAsync(new(source.WordId), default);

        Assert.Empty(Assert.IsType<Success<IReadOnlyList<SynonymGroup>>>(synonyms).Value);
        Assert.Empty(Assert.IsType<Success<IReadOnlyList<ConfusableItem>>>(confusables).Value);
    }

    [Fact]
    public async Task Synonyms_return_every_page_grouped_by_source_sense_and_POS_in_stable_order()
    {
        var source = Word(1, "run");
        var words = Enumerable.Range(1, 503).Select(i => Word(i, $"term-{i:000}")).ToArray();
        var relations = Enumerable.Range(2, 502).Select(i => new WordRelation(
            source.WordId, Id(i), RelationKinds.Synonym, RelationDirection.Bidirectional,
            i % 2 == 0 ? "sense-b" : "sense-a", $"target-{i}", i % 2 == 0 ? "v" : "n"))
            .Reverse().ToArray();
        var senses = new[]
        {
            new VocabularySense("sense-a", source.WordId, "noun sense", "n"),
            new VocabularySense("sense-b", source.WordId, "verb sense", "v"),
        };

        var result = await new GetSynonyms(new FakeRelations(relations), new FakeVocabulary(words, senses), TimeProvider.System)
            .HandleAsync(new(source.WordId), default);

        var groups = Assert.IsType<Success<IReadOnlyList<SynonymGroup>>>(result).Value;
        Assert.Equal(2, groups.Count);
        Assert.Equal(new[] { "sense-a", "sense-b" }, groups.Select(x => x.SourceSenseId));
        Assert.Equal(502, groups.Sum(x => x.Words.Count));
        Assert.All(groups, group => Assert.Equal(group.Words.OrderBy(x => x.Lemma, StringComparer.Ordinal).Select(x => x.WordId), group.Words.Select(x => x.WordId)));
    }

    [Fact]
    public async Task Synonyms_preserve_duplicate_target_senses_and_every_curated_evidence_row()
    {
        var source = Word(1, "run");
        var target = Word(2, "operate");
        var relations = new[]
        {
            new WordRelation(source.WordId, target.WordId, RelationKinds.Synonym, RelationDirection.Bidirectional,
                "source-sense", "target-sense-a", "v", "machines", "operate machinery"),
            new WordRelation(source.WordId, target.WordId, RelationKinds.Synonym, RelationDirection.Bidirectional,
                "source-sense", "target-sense-b", "v", "events", "run an event"),
        };
        var senses = new[] { new VocabularySense("source-sense", source.WordId, "to manage or function", "v") };

        var result = await new GetSynonyms(new FakeRelations(relations), new FakeVocabulary([source, target], senses), TimeProvider.System)
            .HandleAsync(new(source.WordId), default);

        var words = Assert.Single(Assert.IsType<Success<IReadOnlyList<SynonymGroup>>>(result).Value).Words;
        Assert.Equal(2, words.Count);
        Assert.Equal(["target-sense-a", "target-sense-b"], words.Select(x => x.TargetSenseId));
        Assert.Equal(["machines", "events"], words.Select(x => x.Contrast));
        Assert.Equal(["operate machinery", "run an event"], words.Select(x => x.Collocation));
    }

    [Fact]
    public async Task Confusables_return_all_verified_kinds_and_targeted_misspellings_without_flattening()
    {
        var source = Word(1, "stimulate");
        var target = Word(2, "stipulate");
        var repository = new FakeRelations([
            new(source.WordId, target.WordId, RelationKinds.SpellingSimilar, RelationDirection.Bidirectional),
            new(source.WordId, Id(3), RelationKinds.Synonym, RelationDirection.Bidirectional, "s", "t", "v"),
        ], [new("stimuate", source.WordId)]);
        var vocabulary = new FakeVocabulary([source, target, Word(3, "encourage")], []);

        var result = await new GetConfusables(repository, vocabulary, TimeProvider.System)
            .HandleAsync(new(source.WordId), default);

        var items = Assert.IsType<Success<IReadOnlyList<ConfusableItem>>>(result).Value;
        Assert.Collection(items,
            item => { Assert.Equal(RelationKinds.Misspelling, item.RelationType); Assert.Equal("stimuate → stimulate", item.Spelling); },
            item => { Assert.Equal(RelationKinds.SpellingSimilar, item.RelationType); Assert.Equal(target.WordId, item.WordId); });
    }

    [Fact]
    public async Task Confusables_include_every_supported_kind_across_multiple_pages()
    {
        var source = Word(1, "source");
        var kinds = RelationKinds.Confusable.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var words = Enumerable.Range(1, 603).Select(i => Word(i, $"word-{i:000}")).ToArray();
        var rows = Enumerable.Range(2, 602).Select(i => new WordRelation(
            source.WordId, Id(i), kinds[(i - 2) % kinds.Length], RelationDirection.Forward)).ToArray();
        var corrections = Enumerable.Range(1, 501).Select(i => new MisspellingRelation($"typo-{i:000}", source.WordId));

        var result = await new GetConfusables(new FakeRelations(rows, corrections), new FakeVocabulary(words, []), TimeProvider.System)
            .HandleAsync(new(source.WordId), default);

        var items = Assert.IsType<Success<IReadOnlyList<ConfusableItem>>>(result).Value;
        Assert.Equal(1103, items.Count);
        Assert.Equal(kinds, items.Where(x => x.WordId.HasValue).Select(x => x.RelationType).Distinct().OrderBy(x => x, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(PagingFault.UnderreportedTotal)]
    [InlineData(PagingFault.ChangingTotal)]
    [InlineData(PagingFault.PrematureEmpty)]
    [InlineData(PagingFault.IgnoredOffset)]
    [InlineData(PagingFault.Overfull)]
    [InlineData(PagingFault.ConcurrentMutation)]
    [InlineData(PagingFault.TerminalUnderreportFull)]
    [InlineData(PagingFault.TerminalUnderreportShort)]
    [InlineData(PagingFault.TerminalUnderreportEmpty)]
    public async Task Malformed_pages_propagate_as_corrupt_data(PagingFault fault)
    {
        var source = Word(1, "source");
        var words = Enumerable.Range(1, 603).Select(i => Word(i, $"word-{i:000}")).ToArray();
        var rows = Enumerable.Range(2, 602).Select(i => new WordRelation(source.WordId, Id(i), RelationKinds.PersonalConfusable, RelationDirection.Forward)).ToArray();
        var repository = new FaultyRelations(rows, fault);

        await Assert.ThrowsAsync<InvalidDataException>(() => new GetConfusables(repository, new FakeVocabulary(words, []), TimeProvider.System)
            .HandleAsync(new(source.WordId), default));
    }

    [Fact]
    public async Task Personal_override_can_add_or_suppress_and_is_directionally_exact()
    {
        var source = Word(1, "source");
        var target = Word(2, "target");
        var vocabulary = new FakeVocabulary([source, target], []);
        var repository = new FakeRelations([]);
        var update = new UpdatePersonalRelation(repository, vocabulary, TimeProvider.System);

        var added = await update.HandleAsync(new(source.WordId, target.WordId, RelationKinds.PersonalConfusable, true), default);
        var visible = await new GetConfusables(repository, vocabulary, TimeProvider.System).HandleAsync(new(source.WordId), default);
        var suppressed = await update.HandleAsync(new(source.WordId, target.WordId, RelationKinds.PersonalConfusable, false), default);
        var empty = await new GetConfusables(repository, vocabulary, TimeProvider.System).HandleAsync(new(source.WordId), default);

        Assert.IsType<Success<UserRelationOverride>>(added);
        Assert.Single(Assert.IsType<Success<IReadOnlyList<ConfusableItem>>>(visible).Value);
        Assert.IsType<Success<UserRelationOverride>>(suppressed);
        Assert.Empty(Assert.IsType<Success<IReadOnlyList<ConfusableItem>>>(empty).Value);
        Assert.Empty((await repository.GetRelationsAsync(target.WordId, new PageRequest(0, 500), default)).Items);
    }

    [Fact]
    public async Task Missing_words_storage_failures_cancellation_and_corruption_have_distinct_boundaries()
    {
        var vocabulary = new FakeVocabulary([], []);
        var repository = new FakeRelations([]);
        var handler = new GetSynonyms(repository, vocabulary, TimeProvider.System);
        Assert.IsType<NotFound<IReadOnlyList<SynonymGroup>>>(await handler.HandleAsync(new(Id(1)), default));

        vocabulary.Failure = new TransientStorageException("busy", new IOException());
        Assert.IsType<StorageFailure<IReadOnlyList<SynonymGroup>>>(await handler.HandleAsync(new(Id(1)), default));

        vocabulary.Failure = new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => handler.HandleAsync(new(Id(1)), default));

        vocabulary.Failure = new InvalidDataException("corrupt");
        await Assert.ThrowsAsync<InvalidDataException>(() => handler.HandleAsync(new(Id(1)), default));
    }

    [Theory]
    [InlineData("synonym")]
    [InlineData("misspelling")]
    [InlineData("not-a-real-kind")]
    public async Task Illegal_personal_relation_types_are_rejected_without_writing(string kind)
    {
        var vocabulary = new FakeVocabulary([Word(1, "a"), Word(2, "b")], []);
        var repository = new FakeRelations([]);
        var handler = new UpdatePersonalRelation(repository, vocabulary, TimeProvider.System);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => handler.HandleAsync(new(Id(1), Id(2), kind, true), default));

        Assert.Empty(repository.Overrides);
    }

    private static VocabularyWord Word(int id, string lemma) => new(Id(id), lemma, id, true);
    private static Guid Id(int value) => new(value, 0, 0, new byte[8]);
    private sealed class FakeDbException : DbException;

    private sealed class FakeVocabulary(IEnumerable<VocabularyWord> words, IEnumerable<VocabularySense> senses) : IVocabularyRepository
    {
        private readonly VocabularyWord[] allWords = words.ToArray();
        private readonly VocabularySense[] allSenses = senses.ToArray();
        public Exception? Failure { get; set; }
        public Task<Page<VocabularyWord>> GetWordsAsync(PageRequest page, CancellationToken ct) =>
            Task.FromResult(new Page<VocabularyWord>(allWords.Skip(page.Offset).Take(page.Limit).ToArray(), allWords.Length, page.Offset + Math.Min(page.Limit, Math.Max(0, allWords.Length - page.Offset)) < allWords.Length, "words:v1"));
        public Task<VocabularyWord?> GetWordAsync(Guid wordId, CancellationToken ct)
        {
            if (Failure is not null) throw Failure;
            return Task.FromResult(allWords.SingleOrDefault(x => x.WordId == wordId));
        }
        public Task<ExhaustionProbe> ProbeWordsEndAsync(int offset, string snapshotId, CancellationToken ct) => Task.FromResult(new ExhaustionProbe(offset >= allWords.Length, "words:v1"));
        public Task<Page<VocabularySense>> GetSensesAsync(Guid wordId, PageRequest page, CancellationToken ct)
        {
            var matches = allSenses.Where(x => x.WordId == wordId).ToArray();
            var items = matches.Skip(page.Offset).Take(page.Limit).ToArray();
            return Task.FromResult(new Page<VocabularySense>(items, matches.Length, page.Offset + items.Length < matches.Length, "senses:v1"));
        }
        public Task<ExhaustionProbe> ProbeSensesEndAsync(Guid wordId, int offset, string snapshotId, CancellationToken ct) => Task.FromResult(new ExhaustionProbe(offset >= allSenses.Count(x => x.WordId == wordId), "senses:v1"));
    }

    private sealed class FakeRelations(IEnumerable<WordRelation> builtIn, IEnumerable<MisspellingRelation>? misspellings = null) : IRelationRepository
    {
        private readonly WordRelation[] corpus = builtIn.ToArray();
        private readonly MisspellingRelation[] corrections = misspellings?.ToArray() ?? [];
        public List<UserRelationOverride> Overrides { get; } = [];
        public Task<IReadOnlySet<Guid>> GetSuppressedSpellingsAsync(Guid sourceWordId, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<Guid>>(Overrides.Where(x => x.SourceWordId == sourceWordId &&
                x.RelationType == RelationKinds.SpellingSimilar && !x.IsEnabled).Select(x => x.TargetWordId).ToHashSet());

        public Task<Page<WordRelation>> GetRelationsAsync(Guid sourceWordId, PageRequest page, CancellationToken ct)
        {
            var merged = corpus.Where(x => x.SourceWordId == sourceWordId).ToDictionary(
                x => (x.TargetWordId, x.RelationType, x.SourceSenseId, x.TargetSenseId, x.Contrast, x.Collocation));
            foreach (var item in Overrides.Where(x => x.SourceWordId == sourceWordId))
            {
                foreach (var key in merged.Keys.Where(key => key.TargetWordId == item.TargetWordId && key.RelationType == item.RelationType).ToArray()) merged.Remove(key);
                if (item.IsEnabled)
                {
                    var relation = new WordRelation(sourceWordId, item.TargetWordId, item.RelationType, RelationDirection.Forward);
                    merged[(relation.TargetWordId, relation.RelationType, relation.SourceSenseId, relation.TargetSenseId, relation.Contrast, relation.Collocation)] = relation;
                }
            }
            var all = merged.Values.OrderBy(x => x.RelationType, StringComparer.Ordinal).ThenBy(x => x.TargetWordId).ToArray();
            var items = all.Skip(page.Offset).Take(page.Limit).ToArray();
            return Task.FromResult(new Page<WordRelation>(items, all.Length, page.Offset + items.Length < all.Length, "relations:v1"));
        }
        public async Task<ExhaustionProbe> ProbeRelationsEndAsync(Guid sourceWordId, int offset, string snapshotId, CancellationToken ct) => new((await GetRelationsAsync(sourceWordId, new PageRequest(offset, 1), ct)).Items.Count == 0, "relations:v1");

        public Task<Page<MisspellingRelation>> GetMisspellingsAsync(Guid targetWordId, PageRequest page, CancellationToken ct)
        {
            var all = corrections.Where(x => x.TargetWordId == targetWordId).OrderBy(x => x.Spelling, StringComparer.Ordinal).ToArray();
            var items = all.Skip(page.Offset).Take(page.Limit).ToArray();
            return Task.FromResult(new Page<MisspellingRelation>(items, all.Length, page.Offset + items.Length < all.Length, "misspellings:v1"));
        }
        public async Task<ExhaustionProbe> ProbeMisspellingsEndAsync(Guid targetWordId, int offset, string snapshotId, CancellationToken ct) => new((await GetMisspellingsAsync(targetWordId, new PageRequest(offset, 1), ct)).Items.Count == 0, "misspellings:v1");

        public Task SetOverrideAsync(UserRelationOverride relationOverride, CancellationToken ct)
        {
            Overrides.RemoveAll(x => x.SourceWordId == relationOverride.SourceWordId && x.TargetWordId == relationOverride.TargetWordId && x.RelationType == relationOverride.RelationType);
            Overrides.Add(relationOverride);
            return Task.CompletedTask;
        }
    }

    public enum PagingFault { UnderreportedTotal, ChangingTotal, PrematureEmpty, IgnoredOffset, Overfull, ConcurrentMutation, TerminalUnderreportFull, TerminalUnderreportShort, TerminalUnderreportEmpty }

    private sealed class FaultyRelations(WordRelation[] rows, PagingFault fault) : IRelationRepository
    {
        private int calls;
        public Task<Page<WordRelation>> GetRelationsAsync(Guid sourceWordId, PageRequest page, CancellationToken ct)
        {
            calls++;
            if (fault == PagingFault.PrematureEmpty && calls == 2) return Task.FromResult(new Page<WordRelation>([], rows.Length, true, "fault:v1"));
            var offset = fault == PagingFault.IgnoredOffset ? 0 : page.Offset;
            var take = fault == PagingFault.Overfull ? page.Limit + 1 : page.Limit;
            var terminal = fault is PagingFault.TerminalUnderreportFull or PagingFault.TerminalUnderreportShort or PagingFault.TerminalUnderreportEmpty;
            var reported = fault switch
            {
                PagingFault.TerminalUnderreportShort => 200,
                PagingFault.TerminalUnderreportEmpty => 0,
                _ => 500
            };
            var total = fault == PagingFault.UnderreportedTotal || terminal ? reported : fault == PagingFault.ChangingTotal && calls > 1 ? rows.Length + 1 : rows.Length;
            var hasMore = fault == PagingFault.UnderreportedTotal ? true : (bool?)null;
            var items = rows.Skip(offset).Take(terminal ? reported : take).ToArray();
            var snapshot = fault == PagingFault.ConcurrentMutation && calls > 1 ? "fault:v2" : "fault:v1";
            return Task.FromResult(new Page<WordRelation>(items, total, terminal ? false : hasMore ?? offset + items.Length < total, snapshot));
        }
        public Task<Page<MisspellingRelation>> GetMisspellingsAsync(Guid targetWordId, PageRequest page, CancellationToken ct) => Task.FromResult(new Page<MisspellingRelation>([], 0, false, "misspellings:v1"));
        public Task<ExhaustionProbe> ProbeRelationsEndAsync(Guid sourceWordId, int offset, string snapshotId, CancellationToken ct) => Task.FromResult(new ExhaustionProbe(offset >= rows.Length, "fault:v1"));
        public Task<ExhaustionProbe> ProbeMisspellingsEndAsync(Guid targetWordId, int offset, string snapshotId, CancellationToken ct) => Task.FromResult(new ExhaustionProbe(true, "misspellings:v1"));
        public Task<IReadOnlySet<Guid>> GetSuppressedSpellingsAsync(Guid sourceWordId, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());

        public Task SetOverrideAsync(UserRelationOverride relationOverride, CancellationToken ct) => Task.CompletedTask;
    }
}
