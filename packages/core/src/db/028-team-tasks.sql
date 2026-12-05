-- Team work board (plan 2026-12-01, item 1): a persistent tree of work handed between agents.
CREATE TABLE IF NOT EXISTS team_tasks (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  trace_id TEXT NOT NULL,
  parent_id INTEGER REFERENCES team_tasks(id) ON DELETE SET NULL,
  message_id INTEGER,
  owner TEXT NOT NULL,
  assignee TEXT NOT NULL,
  title TEXT NOT NULL,
  status TEXT NOT NULL DEFAULT 'todo',
  result TEXT NOT NULL DEFAULT '',
  evidence TEXT NOT NULL DEFAULT '',
  tokens INTEGER NOT NULL DEFAULT 0,
  budget_tokens INTEGER NOT NULL DEFAULT 0,
  created_at TEXT NOT NULL,
  updated_at TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS team_tasks_trace ON team_tasks(trace_id);
CREATE INDEX IF NOT EXISTS team_tasks_message ON team_tasks(message_id);
