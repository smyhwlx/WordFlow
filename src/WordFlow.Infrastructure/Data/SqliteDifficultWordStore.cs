using System.Globalization;
using WordFlow.Application.Learning;
using WordFlow.Domain.Learning;
using WordFlow.Domain.Scheduling;

namespace WordFlow.Infrastructure.Data;

public sealed class SqliteDifficultWordStore(SqliteConnectionFactory factory) : IDifficultWordStore
{
    public Task<IReadOnlyList<WordHistory>> ReadAsync(CancellationToken ct) =>
        SqliteStorageBoundary.TranslateAsync<IReadOnlyList<WordHistory>>(async () =>
        {
            await using var connection = await factory.OpenUserAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                WITH attempts AS (
                    SELECT r.card_id, r.occurred_at_utc, r.action, 0 AS practice, r.rowid AS seq
                    FROM review_event r
                    WHERE r.action IN ('Again','Hard','Good')
                      AND NOT EXISTS (SELECT 1 FROM review_event u WHERE u.compensates_event_id=r.event_id)
                    UNION ALL
                    SELECT card_id, occurred_at_utc, rating, 1, id FROM difficult_word_practice
                )
                SELECT c.card_id,c.difficulty,c.stability_days,c.last_review_at_utc,c.due_at_utc,
                       c.hard_word_protected_until_utc,a.occurred_at_utc,a.action,a.practice
                FROM card_state c JOIN attempts a ON a.card_id=c.card_id
                WHERE c.is_slashed=0 AND c.last_review_at_utc IS NOT NULL
                ORDER BY c.card_id,a.occurred_at_utc,a.practice,a.seq
                """;
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            var histories = new List<WordHistory>();
            var attempts = new List<RecallAttempt>();
            DateTimeOffset Time(int column) => DateTimeOffset.Parse(reader.GetString(column), CultureInfo.InvariantCulture);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var id = Guid.Parse(reader.GetString(0));
                if (histories.Count == 0 || histories[^1].Id != id)
                {
                    attempts = [];
                    var memory = new MemoryState(reader.GetDouble(1), reader.GetDouble(2), Time(3));
                    histories.Add(new(id, memory, Time(4), reader.IsDBNull(5) ? null : Time(5), attempts));
                }
                attempts.Add(new(Time(6), Enum.Parse<Rating>(reader.GetString(7)), reader.GetBoolean(8)));
            }
            return histories;
        });

    public Task<bool> PracticeAsync(Guid id, Rating rating, DateTimeOffset at, DateTimeOffset dayStart, CancellationToken ct) =>
        SqliteStorageBoundary.TranslateAsync(async () =>
        {
            await using var connection = await factory.OpenUserAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            // Recheck eligibility in the same statement as the write, including stale open sessions.
            command.CommandText = """
                INSERT INTO difficult_word_practice(card_id, occurred_at_utc, rating)
                SELECT card_id, $now, $rating FROM card_state
                WHERE card_id=$id AND is_slashed=0 AND last_review_at_utc IS NOT NULL
                  AND (hard_word_protected_until_utc IS NULL OR hard_word_protected_until_utc <= $now)
                  AND (SELECT COUNT(*) FROM difficult_word_practice
                       WHERE card_id=$id AND rating='Again' AND occurred_at_utc >= $start) < 3
                """;
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$now", MigrationRunner.UtcText(at));
            command.Parameters.AddWithValue("$start", MigrationRunner.UtcText(dayStart));
            command.Parameters.AddWithValue("$rating", rating.ToString());
            return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
        });
}
