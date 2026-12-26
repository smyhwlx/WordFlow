namespace WordFlow.Application.Relations;

// A symmetric score, independent of the number or ordering of other neighbors.
// A zero means that there is too little evidence to suggest this pair.
internal static class SpellingNeighbors
{
    public static int Score(string a, string b)
    {
        int length = Math.Max(a.Length, b.Length);
        int shorter = Math.Min(a.Length, b.Length);
        int budget = length switch { < 5 => 1, < 8 => 2, < 10 => 3, _ => 4 };
        if (shorter < 2 || length - shorter > budget || a == b) return 0;

        int start = a.AsSpan().CommonPrefixLength(b);
        int end = 0;
        while (end < shorter - start && a[^(end + 1)] == b[^(end + 1)]) end++;
        var x = a.AsSpan(start, a.Length - start - end);
        var y = b.AsSpan(start, b.Length - start - end);
        int edges = start + end;
        int tie = start * 3 + end * 2 + (start > 0 && end > 0 ? 5 : 0);
        if (IsSwap(x, y)) return (x.Length == 2 ? (start == 0 ? 1150 : 1200) : 1090) + tie;
        if (IsShift(x, y)) return 1080 + tie;
        if (length < 3) return 0;
        if (Math.Max(x.Length, y.Length) == 1)
        {
            if (x.Length == y.Length) return 1100 + tie + GlyphBonus(x[0], y[0]);
            var longer = a.Length > b.Length ? a : b;
            if (start > 0 && longer[start - 1] == longer[start]) return 1170 + tie;
            return (start > 0 && end > 0 ? 1090 : 1070) + tie;
        }
        if (shorter < 4) return 0;

        // A long distinctive block can survive a changed ending (sensible / sensitive)
        // or beginning (eliminate / illuminate). A productive suffix alone is insufficient.
        int anchor = Math.Max(start, end);
        bool longPrefix = start >= 5 && start * 9 >= length * 5;
        bool longSuffix = end >= 5 && end * 5 >= length * 3;
        if (longPrefix || longSuffix) budget = Math.Max(budget, length - anchor);
        int distance = Distance(x, y, budget);
        if (distance > budget) return 0;

        // Count letters preserved in order, even when an insertion shifts the rest.
        int shared = edges + SharedInOrder(x, y);
        bool strongBlock = longPrefix || (longSuffix && shared > end && shared * 10 >= length * 7);
        if (Math.Min(x.Length, y.Length) == 0 && shared * 3 >= length * 2) strongBlock = true;
        if (!strongBlock && shared * 4 < length * 3)
        {
            if (3 * shared < 2 * length || (anchor < 4 && (start < 3 || end < 3))) return 0;
            if (distance >= 3 && (start < 3 || end < 3)) return 0;
        }
        if (distance >= 3 && !strongBlock && shared * 5 < length * 4 &&
            (start < 2 || end < 2)) return 0;
        // Common endings alone should not tie unrelated stems together.
        if (distance >= 3 && end >= 4 && shared == end) return 0;
        if (end >= 3)
        {
            int suffix = CommonEndingLength(a.AsSpan(a.Length - end));
            if (suffix > 0 && shared < shorter)
            {
                if ((shared - suffix) * 2 <= length - suffix) return 0;
                // Do not match just a common prefix plus an ending, e.g. con…tion.
                if (distance >= 3 && start >= 3 && (shared - suffix - 3) * 2 < length - suffix - 3) return 0;
            }
        }

        int visual = 0;
        if (x.Length == y.Length)
            for (int i = 0; i < x.Length; i++)
                if (x[i] != y[i]) visual += GlyphBonus(x[i], y[i]);
        return 800 + 100 * shared / length - 100 * distance / length + tie + anchor * 2
            - (length - shorter) * 6 + visual / distance;
    }

    // Small tie-breaker from the card font, never a reason to add a neighbor.
    // Bahnschrift Regular, 56 px, centered on a common baseline. Ink Dice >= .85/.80/.75.
    private static int GlyphBonus(char a, char b) => (a < b ? (a, b) : (b, a)) switch
    {
        ('h','n') or ('b','h') or ('g','q') or ('d','q') or ('b','p') or ('e','o') => 12,
        ('l','t') or ('f','t') or ('o','p') or ('b','o') or ('o','q') or ('d','o') or
        ('a','e') or ('d','g') or ('n','p') or ('b','n') => 8,
        ('o','u') or ('e','s') or ('n','o') or ('f','l') or ('g','o') or ('n','u') or
        ('a','s') or ('c','o') or ('a','o') or ('p','u') or ('c','e') or ('b','u') => 4,
        _ => 0,
    };

    private static readonly string[] Endings =
    [
        "ization", "ication", "ational", "ation", "ition", "ution", "ative", "tion", "sion", "ment",
        "ness", "able", "ible", "ious", "ally", "ical", "ing", "ion", "ous", "ity", "ive"
    ];

    private static int CommonEndingLength(ReadOnlySpan<char> tail)
    {
        foreach (string ending in Endings)
            if (tail.EndsWith(ending, StringComparison.Ordinal)) return ending.Length;
        return 0;
    }

    private static int SharedInOrder(ReadOnlySpan<char> x, ReadOnlySpan<char> y)
    {
        Span<int> row = y.Length < 64 ? stackalloc int[y.Length + 1] : new int[y.Length + 1];
        row.Clear();
        foreach (var letter in x)
        {
            int diagonal = 0;
            for (int j = 1; j <= y.Length; j++)
            {
                int above = row[j];
                row[j] = letter == y[j - 1] ? diagonal + 1 : Math.Max(above, row[j - 1]);
                diagonal = above;
            }
        }
        return row[^1];
    }

    // A letter moves inside the word, e.g. broad / board.
    private static bool IsShift(ReadOnlySpan<char> x, ReadOnlySpan<char> y) =>
        x.Length == y.Length && x.Length >= 3 &&
        ((x[0] == y[^1] && x[1..].SequenceEqual(y[..^1])) ||
         (y[0] == x[^1] && y[1..].SequenceEqual(x[..^1])));

    private static bool IsSwap(ReadOnlySpan<char> x, ReadOnlySpan<char> y) =>
        x.Length == y.Length && x.Length >= 2 && x[0] == y[^1] && x[^1] == y[0] &&
        x[1..^1].SequenceEqual(y[1..^1]);

    // Optimal string alignment: an adjacent transposition is one edit, even in a larger change.
    private static int Distance(ReadOnlySpan<char> x, ReadOnlySpan<char> y, int budget)
    {
        if (x.IsEmpty || y.IsEmpty) return Math.Max(x.Length, y.Length);
        int width = y.Length + 1;
        Span<int> rows = width <= 64 ? stackalloc int[3 * width] : new int[3 * width];
        var older = rows[..width];
        var previous = rows.Slice(width, width);
        var current = rows[(2 * width)..];
        for (int j = 0; j <= y.Length; j++) previous[j] = j;
        for (int i = 1; i <= x.Length; i++)
        {
            int best = current[0] = i;
            for (int j = 1; j <= y.Length; j++)
            {
                int cost = Math.Min(previous[j], current[j - 1]) + 1;
                cost = Math.Min(cost, previous[j - 1] + (x[i - 1] == y[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && x[i - 1] == y[j - 2] && x[i - 2] == y[j - 1])
                    cost = Math.Min(cost, older[j - 2] + 1);
                current[j] = cost;
                best = Math.Min(best, cost);
            }
            if (best > budget) return budget + 1;
            var reuse = older;
            older = previous;
            previous = current;
            current = reuse;
        }
        return previous[^1];
    }

    public static string Contrast(string a, string b)
    {
        int start = a.AsSpan().CommonPrefixLength(b);
        int end = 0;
        while (end < Math.Min(a.Length, b.Length) - start && a[^(end + 1)] == b[^(end + 1)]) end++;
        string x = a[start..^end], y = b[start..^end];
        if (IsSwap(x, y) || IsShift(x, y)) return $"字母换位 · {x} ↔ {y}";
        if (x.Length == 0) return $"比 {a} 多了 {y}";
        if (y.Length == 0) return $"比 {a} 少了 {x}";
        string where = start == 0 ? "词首" : end == 0 ? "词尾" : "词中";
        return $"{where}不同 · {x} → {y}";
    }
}
