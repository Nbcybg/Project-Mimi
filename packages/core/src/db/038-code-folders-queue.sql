-- Folders a code session works in besides its project folder (a JSON list of full paths),
-- and the messages that wait for the session's running turn to finish.
ALTER TABLE code_sessions ADD COLUMN extra_folders TEXT NOT NULL DEFAULT '[]';

CREATE TABLE code_queue (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  session_id INTEGER NOT NULL REFERENCES code_sessions(id) ON DELETE CASCADE,
  status     TEXT NOT NULL DEFAULT 'waiting', -- waiting | paused
  text       TEXT NOT NULL,
  options    TEXT NOT NULL DEFAULT '{}',      -- what the message was sent with (style, off, canAsk, clientId)
  created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
CREATE INDEX idx_code_queue_session ON code_queue (session_id, id);
