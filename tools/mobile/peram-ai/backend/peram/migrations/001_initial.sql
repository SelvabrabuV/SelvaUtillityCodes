CREATE TABLE device (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL,
    token_sha256 TEXT NOT NULL UNIQUE,
    created_at TEXT NOT NULL,
    revoked_at TEXT
);
CREATE TABLE search_cache (
    key TEXT PRIMARY KEY,
    offers_json TEXT NOT NULL,
    retrieved_at TEXT NOT NULL
);
CREATE TABLE session_cache (
    session_id TEXT NOT NULL,
    key TEXT NOT NULL REFERENCES search_cache(key) ON DELETE CASCADE,
    PRIMARY KEY (session_id, key)
);
-- Counts calls so the limits hold across restarts. It keeps no query, photo or location.
CREATE TABLE usage (
    id INTEGER PRIMARY KEY,
    kind TEXT NOT NULL CHECK (kind IN ('search', 'vision')),
    session_id TEXT,
    at TEXT NOT NULL,
    input_tokens INTEGER,
    output_tokens INTEGER
);
CREATE INDEX usage_kind_at ON usage(kind, at);
