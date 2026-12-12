-- Teams joins the outside chat channels (Telegram, Slack). The hosted/billing model is
-- still undecided, so no Teams transport listens yet; this only lets the data model hold
-- such a link and keeps the pairing flow transport-agnostic. SQLite cannot edit a CHECK
-- constraint in place, so the table is rebuilt with the same columns and rows.
CREATE TABLE channel_links_next (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  kind TEXT NOT NULL CHECK (kind IN ('telegram', 'slack', 'teams')),
  token_secret TEXT NOT NULL,
  -- Slack only: the app-level token that opens the connection.
  app_secret TEXT,
  chat_id INTEGER NOT NULL REFERENCES chats(id) ON DELETE CASCADE,
  external_chat TEXT,
  external_user TEXT,
  external_label TEXT,
  pair_hash TEXT,
  pair_expires TEXT,
  pair_failures INTEGER NOT NULL DEFAULT 0,
  enabled INTEGER NOT NULL DEFAULT 1,
  created_at TEXT NOT NULL
);
INSERT INTO channel_links_next (id, kind, token_secret, app_secret, chat_id, external_chat, external_user, external_label, pair_hash, pair_expires, pair_failures, enabled, created_at)
  SELECT id, kind, token_secret, app_secret, chat_id, external_chat, external_user, external_label, pair_hash, pair_expires, pair_failures, enabled, created_at FROM channel_links;
DROP TABLE channel_links;
ALTER TABLE channel_links_next RENAME TO channel_links;
