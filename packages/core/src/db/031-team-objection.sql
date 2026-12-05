-- A team helper that objects has its own message status: a row left on 'running' tells the
-- owner (and the audit screen) that the work is still in flight. SQLite cannot edit a CHECK
-- constraint in place, so the table is rebuilt with the same columns and rows.
CREATE TABLE agent_messages_next (
  id              INTEGER PRIMARY KEY AUTOINCREMENT,
  trace_id        TEXT NOT NULL,
  from_agent      TEXT NOT NULL,
  to_agent        TEXT NOT NULL,
  mode            TEXT NOT NULL DEFAULT 'delegate' CHECK (mode IN ('delegate', 'handoff')),
  task            TEXT NOT NULL,
  context         TEXT NOT NULL DEFAULT '',
  expected_result TEXT NOT NULL DEFAULT '',
  reply_to        INTEGER REFERENCES agent_messages (id),
  result          TEXT,
  status          TEXT NOT NULL DEFAULT 'pending'
                  CHECK (status IN ('pending', 'running', 'replied', 'failed', 'timeout', 'objected')),
  hop_count       INTEGER NOT NULL DEFAULT 0,
  created_at      TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
INSERT INTO agent_messages_next (id, trace_id, from_agent, to_agent, mode, task, context, expected_result, reply_to, result, status, hop_count, created_at)
  SELECT id, trace_id, from_agent, to_agent, mode, task, context, expected_result, reply_to, result, status, hop_count, created_at FROM agent_messages;
DROP TABLE agent_messages;
ALTER TABLE agent_messages_next RENAME TO agent_messages;
CREATE INDEX IF NOT EXISTS idx_agent_messages_inbox ON agent_messages (to_agent, status);
CREATE INDEX IF NOT EXISTS idx_agent_messages_trace ON agent_messages (trace_id);
