-- Schema v34: what the Activity tab of a Code session shows beyond the tool calls. Additive only.
-- tool_calls.input: a one-line description of what the call was asked to do (the tool's own summary, 300 characters at most).
-- code_events: the questions the agent asked the user, how they were answered, and mode changes.
ALTER TABLE tool_calls ADD COLUMN input TEXT;

CREATE TABLE code_events (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  session_id INTEGER NOT NULL REFERENCES code_sessions(id) ON DELETE CASCADE,
  created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
  kind       TEXT NOT NULL,            -- permission | mode
  summary    TEXT NOT NULL,
  detail     TEXT NOT NULL DEFAULT ''
);
CREATE INDEX idx_code_events_session ON code_events (session_id, id);
