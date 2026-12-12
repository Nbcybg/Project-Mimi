-- A chat of an outside messenger (Telegram, Slack) joined to a chat of Mimi. Only the one
-- sender who proved themselves with the pairing code, in the one conversation they did it
-- in, is listened to. Secrets are names in the vault, never values.
CREATE TABLE IF NOT EXISTS channel_links (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  kind TEXT NOT NULL CHECK (kind IN ('telegram', 'slack')),
  token_secret TEXT NOT NULL,
  -- Slack only: the app-level token that opens the connection.
  app_secret TEXT,
  chat_id INTEGER NOT NULL REFERENCES chats(id) ON DELETE CASCADE,
  external_chat TEXT,
  external_user TEXT,
  external_label TEXT,
  -- sha256 of the one-time code, while the link waits to be claimed.
  pair_hash TEXT,
  pair_expires TEXT,
  pair_failures INTEGER NOT NULL DEFAULT 0,
  enabled INTEGER NOT NULL DEFAULT 1,
  created_at TEXT NOT NULL
);
