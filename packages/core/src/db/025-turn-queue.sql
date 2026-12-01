-- Schema v25: chat messages waiting for their turn are rows, not promises, so a restart
-- does not lose them. A row is removed when its turn is over.

CREATE TABLE IF NOT EXISTS turn_queue (
  id          INTEGER PRIMARY KEY AUTOINCREMENT,
  chat_id     INTEGER NOT NULL,
  -- waiting | running | paused (by the user) | held (was waiting when the core stopped)
  -- | interrupted (was running when the core stopped)
  status      TEXT NOT NULL,
  payload     TEXT NOT NULL,
  client_id   TEXT,
  -- The stored user message, once there is one: running the row again would say it twice.
  message_id  INTEGER,
  created_at  TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS turn_queue_chat ON turn_queue (chat_id, id);
