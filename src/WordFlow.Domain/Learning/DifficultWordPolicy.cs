using WordFlow.Domain.Scheduling;

namespace WordFlow.Domain.Learning;

[Flags]
public enum DifficultyTag
{
    None = 0, Persistent = 1, Uncertain = 2, Relapsed = 4, AtRisk = 8, Mastered = 16,
}

public sealed record RecallAttempt(DateTimeOffset At, Rating Rating, bool Practice = false);

public sealed record DifficultyProfile(
    DifficultyTag Tags, int Priority, int FailureDays, int UncertainDays, int CleanDays,
    double Recall, DateTimeOffset? ProtectedUntil, IReadOnlyList<RecallAttempt> History);

public static class DifficultWordPolicy
{
    // A correct answer ten minutes after a miss does not count as a clean day.
    // Replay after every edit/undo. A new struggle after graduation starts a fresh cycle.
    public static DifficultyProfile? Evaluate(
        IReadOnlyList<RecallAttempt> history, double recall, DateTimeOffset due,
        DateTimeOffset? protectedUntil, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (history.Count == 0) return null;
        var tags = DifficultyTag.None;
        int misses = 0, uncertain = 0, weak = 0, clean = 0;
        bool graduated = false;
        DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        foreach (var day in history.GroupBy(a => Day(a.At)).OrderBy(g => g.Key))
        {
            int failures = day.Count(a => a.Rating == Rating.Again);
            bool hard = day.Any(a => a.Rating == Rating.Hard);
            if (failures == 0 && !hard)
            {
                clean++;
                if (clean == 3 && tags != DifficultyTag.None)
                {
                    graduated = true;
                    tags = DifficultyTag.None;
                    misses = uncertain = weak = 0;
                }
                continue;
            }

            if ((failures > 0 && clean >= 2) || graduated) tags |= DifficultyTag.Relapsed;
            clean = 0;
            weak++;
            if (failures > 0) misses++;
            if (hard) uncertain++;
            if (misses >= 2 || failures >= 3) tags |= DifficultyTag.Persistent;
            if (uncertain >= 2 || (weak >= 3 && uncertain > 0)) tags |= DifficultyTag.Uncertain;
            if (tags != DifficultyTag.None) graduated = false;
        }

        if (protectedUntil <= now) protectedUntil = null;
        if (protectedUntil.HasValue) tags |= DifficultyTag.Persistent;
        if (due <= now && recall < 0.85) tags |= DifficultyTag.AtRisk;
        if (tags == DifficultyTag.None)
        {
            if (!graduated) return null;
            tags = DifficultyTag.Mastered;
        }

        // Use different study days for frequency, not the number of retries in a sitting.
        int priority = 12 * Math.Min(misses, 5) + 6 * Math.Min(uncertain, 5)
            + (tags.HasFlag(DifficultyTag.Relapsed) ? 15 : 0)
            + (int)Math.Round(50 * (1 - recall))
            + (history[^1].Rating switch { Rating.Again => 20, Rating.Hard => 10, _ => 0 })
            + (history.Any(a => a.Rating == Rating.Good) ? 0 : 24)
            - 8 * Math.Min(clean, 3);
        return new(tags, priority, misses, uncertain, clean, recall, protectedUntil, history);
    }
}
