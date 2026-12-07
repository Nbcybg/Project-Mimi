-- Unattended coding jobs: code, check, review, fix, until the checks pass. Kept here so a job
-- survives a restart of the core. The permission to run unattended is NOT stored: only the PC holds it.
CREATE TABLE code_jobs (
  id TEXT PRIMARY KEY,
  title TEXT NOT NULL,
  folder TEXT NOT NULL,
  state TEXT NOT NULL,
  phase TEXT NOT NULL,
  reason TEXT NOT NULL DEFAULT '',
  spec TEXT NOT NULL,
  progress TEXT NOT NULL,
  origin_chat_id INTEGER NOT NULL,
  origin_session_id INTEGER NOT NULL,
  origin_agent TEXT NOT NULL DEFAULT '',
  created_at TEXT NOT NULL,
  updated_at TEXT NOT NULL
);
