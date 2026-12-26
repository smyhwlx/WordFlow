using WordFlow.Domain.Learning;
using WordFlow.Domain.Scheduling;

namespace WordFlow.Domain.Tests.Learning;

public sealed class DifficultWordPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private static RecallAttempt At(int day, Rating rating, bool practice = false) => new(Now.AddDays(day), rating, practice);
    private static DifficultyProfile? Profile(params RecallAttempt[] history) =>
        DifficultWordPolicy.Evaluate(history, .96, Now.AddDays(1), null, Now, TimeZoneInfo.Utc);

    [Fact]
    public void A_single_new_word_or_same_day_retry_does_not_create_a_persistent_problem()
    {
        Assert.Null(Profile(At(-1, Rating.Again), At(-1, Rating.Again), At(-1, Rating.Good)));
        Assert.Null(Profile(At(-1, Rating.Hard), At(-1, Rating.Hard)));
        Assert.Equal(DifficultyTag.Persistent, Profile(At(-1, Rating.Again), At(0, Rating.Again))!.Tags);
        Assert.Equal(DifficultyTag.Uncertain, Profile(At(-1, Rating.Hard), At(0, Rating.Hard))!.Tags);
    }

    [Fact]
    public void Days_use_the_learners_local_calendar()
    {
        var t = new DateTimeOffset(2026, 12, 24, 15, 59, 0, TimeSpan.Zero);
        RecallAttempt[] attempts = [new(t, Rating.Again), new(t.AddMinutes(2), Rating.Again)];
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        Assert.Null(Profile(attempts));
        Assert.Equal(2, DifficultWordPolicy.Evaluate(attempts, .96, Now, null, Now, zone)!.FailureDays);
    }

    [Fact]
    public void Graduation_needs_three_clean_days_and_new_lapse_reopens_the_word()
    {
        RecallAttempt[] attempts = [At(-5, Rating.Again), At(-4, Rating.Again), At(-4, Rating.Good, true),
            At(-3, Rating.Good), At(-3, Rating.Good, true), At(-2, Rating.Good)];
        Assert.Equal(2, Profile(attempts)!.CleanDays);
        Assert.Equal(DifficultyTag.Persistent, Profile(attempts)!.Tags);
        Assert.Equal(DifficultyTag.Mastered, Profile([.. attempts, At(-1, Rating.Good, true)])!.Tags);
        Assert.Equal(DifficultyTag.Relapsed, Profile([.. attempts, At(-1, Rating.Good), At(0, Rating.Again)])!.Tags);
        Assert.Equal(DifficultyTag.Relapsed, Profile(At(-2, Rating.Good), At(-1, Rating.Good), At(0, Rating.Again))!.Tags);
        Assert.Null(Profile(At(-2, Rating.Good), At(-1, Rating.Good), At(0, Rating.Good)));
    }

    [Fact]
    public void Risk_requires_due_card_and_low_recall_and_protection_stops_at_boundary()
    {
        var one = At(-2, Rating.Good);
        DifficultyProfile? Read(double recall, DateTimeOffset due, DateTimeOffset? until = null) =>
            DifficultWordPolicy.Evaluate([one], recall, due, until, Now, TimeZoneInfo.Utc);
        Assert.Null(Read(.85, Now));
        Assert.Null(Read(.84, Now.AddMinutes(1)));
        Assert.Equal(DifficultyTag.AtRisk, Read(.84, Now)!.Tags);
        Assert.Equal(Now.AddHours(1), Read(.95, Now, Now.AddHours(1))!.ProtectedUntil);
        Assert.Null(Read(.95, Now, Now));
    }

    [Fact]
    public void Repeated_misses_outrank_ambivalence_and_success_reduces_priority()
    {
        var urgent = Profile(At(-2, Rating.Again), At(-1, Rating.Again))!;
        var improved = Profile(At(-2, Rating.Again), At(-1, Rating.Again), At(0, Rating.Good))!;
        var hard = Profile(At(-2, Rating.Hard), At(-1, Rating.Hard))!;
        Assert.True(urgent.Priority > improved.Priority);
        Assert.True(urgent.Priority > hard.Priority);
    }
}
