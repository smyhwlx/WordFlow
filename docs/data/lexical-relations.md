# Offline lexical-relation data

WordFlow builds `relations.sqlite3` during development from the verified vocabulary database, the pinned Open English WordNet 2025 core JSON archive, reviewed confusable groups, and reviewed misspellings. The desktop application never downloads or modifies these base relations at runtime.

## Layers and publication

- OEWN semantic relations are published only when their source and target senses exist. Synonyms share an OEWN synset and POS; antonyms and derivations preserve explicit sense references.
- Algorithmic spelling similarities live only in `algorithmic_candidate`. Published relations live in constrained `published_relation_base` and are exposed through the read-only `published_word_relation` view. Candidates cannot be relabelled into that view by an ordinary update.
- The 18 design-section 8.2 groups are reviewed, classified relations with Chinese contrast notes and collocations. Each ordered pair is stored for bidirectional discovery.
- Misspellings are directional mappings from invalid spelling text to a valid stable entry ID. Invalid spellings are not vocabulary entries.
- Personal relations belong in the user database; the immutable base relation database declares the supported `personal_confusable` kind but does not manufacture user data.

## Floating card spelling lookup

The spelling drawer uses the currently bound shortcut. It calls `GetConfusables` in
`SpellingOnly` mode. The lookup computes neighbors over the immutable learning
headwords, without publishing new relations or reading the limited build-time
`algorithmic_candidate` table. It caches the vocabulary in memory and calculates
one row of the graph when a card is queried. The control center also retains other
relation types and spelling corrections.

- Compare the entire pool case-insensitively. Each pair has the same score in both
  directions. An explicit user suppression is directional. No top-k cutoff is used.
  Five rows describe the viewport, and the search box covers all rows.
- Prioritize letter transpositions, repeated letters, single edits and letter moves.
  Compare remaining pairs using optimal string alignment distance, letters retained
  in order, matching ends and relative length. Discount shared common endings.
  Long shared blocks allow a different beginning or ending. Short strings of one
  letter are excluded from computed matches. Two-letter pairs require a swap.
- The display font only breaks close ties. The lowercase pairs in `GlyphBonus`
  are derived from Bahnschrift Regular 56 px masks, aligned by baseline and
  centered by mask width. Ink overlap is twice the sum of pixelwise minimum
  intensities divided by total ink in both masks, rounded to three decimals.
  Scores are heuristics, not probabilities. A real learning entry is required
  for every result. Reviewed spelling pairs retain their notes and collocations
  without a ranking bonus. Other rows describe the actual letter change.
- One-edit comparisons across lengths follow the motivation in
  [Yarkoni, Balota and Yap (2008)](https://doi.org/10.3758/PBR.15.5.971).
  [Letter position research](https://doi.org/10.1371/journal.pone.0298351)
  and [visual similarity experiments](https://pubmed.ncbi.nlm.nih.gov/27873186/)
  motivate treating swaps and glyph similarity separately. The thresholds and
  ranking are specific to WordFlow.

## Reproducible build

```powershell
powershell -ExecutionPolicy Bypass -File tools\vocabulary\download_oewn.ps1 -ExpectedSha256 7D749F6E2C39E6970E4997839DCF6E42FD281F3C2FAE0171D2192BAE8CFA4B51
python tools\vocabulary\build_relations.py --vocabulary data\ielts\vocabulary.sqlite3 --oewn data\sources\oewn\english-wordnet-2025-json.zip --curated data\curated\confusable_groups.csv --misspellings data\curated\misspellings.csv --source-registry data\curated\source_registry.json --approval-policy data\curated\relation_approval_policy.json --output data\ielts\relations.sqlite3 --report data\reports\relations-quality.json --manifest data\ielts\relations-manifest.json
```

The builder loads the repository-owned OEWN hash, byte count, URL, core edition, and license from the strict source registry; callers cannot substitute a hash. A separately hard-pinned `relation_approval_policy.json` anchors the exact 18 group identities, classifications and ordered member sets, the exact two directional misspellings, and whole-file hashes for the reviewed Chinese contrast and collocation content. Any policy or reviewed-input drift is rejected before staging or promotion. The builder checks archive integrity before parsing, uses synset `partOfSpeech` as canonical POS, stages and independently reconstructs all relation sets and metrics, and promotes database/report/manifest with rollback and manifest last. See the shipped OEWN and Princeton WordNet license files in `data/licenses`.
