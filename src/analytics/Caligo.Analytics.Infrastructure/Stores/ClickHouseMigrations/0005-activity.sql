CREATE TABLE IF NOT EXISTS site_activity
(
    event_id    UUID,
    kind        LowCardinality(String),
    user_id     String,
    subject     String,
    occurred_at DateTime64(3, 'UTC')
)
ENGINE = ReplacingMergeTree
PARTITION BY toYYYYMM(occurred_at)
ORDER BY (occurred_at, event_id)
TTL toDateTime(occurred_at) + INTERVAL 90 DAY
SETTINGS non_replicated_deduplication_window = 1000;
