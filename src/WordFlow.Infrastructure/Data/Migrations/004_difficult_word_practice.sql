CREATE INDEX ix_review_undo_target ON review_event(compensates_event_id) WHERE compensates_event_id IS NOT NULL;

-- Extra practice is evidence for the difficult-word list, not a scheduled review.
CREATE TABLE difficult_word_practice (
    id INTEGER PRIMARY KEY,
    card_id TEXT NOT NULL CHECK(length(card_id) = 36),
    occurred_at_utc TEXT NOT NULL CHECK(length(occurred_at_utc) = 28 AND datetime(occurred_at_utc) IS NOT NULL),
    rating TEXT NOT NULL CHECK(rating IN ('Again', 'Hard', 'Good'))
) STRICT;
CREATE INDEX ix_practice_card_time ON difficult_word_practice(card_id, occurred_at_utc);
