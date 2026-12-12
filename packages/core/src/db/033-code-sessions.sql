-- Schema v33: Code sessions, the coding conversations of the Workspace window. They live in their
-- own table and are not chats: a chat belongs to agents, and the main chat list must not see these.
-- Additive only: one new table, no existing table is rebuilt, so no CHECK or foreign key of another
-- table is touched. mode and effort have no CHECK on purpose; the store validates them, so a new
-- mode later needs no table rebuild.
--
-- Column names and meaning follow `sessions` (030, 018) so the menu and the session-update
-- protocol can be shared: pinned, archived, parent_id, read_at, created_at, last_message_at.

CREATE TABLE code_sessions (
  id              INTEGER PRIMARY KEY AUTOINCREMENT,
  thread          TEXT NOT NULL UNIQUE, -- the message thread that holds the conversation
  title           TEXT NOT NULL DEFAULT '',
  folder          TEXT NOT NULL,        -- the project folder this session works in
  mode            TEXT NOT NULL DEFAULT 'build', -- plan | manual | auto | build | bypass
  model           TEXT NOT NULL DEFAULT '',      -- provider/model; '' = the default model
  effort          TEXT NOT NULL DEFAULT '',      -- '' = the model's default
  pinned          INTEGER NOT NULL DEFAULT 0,
  archived        INTEGER NOT NULL DEFAULT 0,
  parent_id       INTEGER REFERENCES code_sessions(id) ON DELETE SET NULL, -- nested or forked under
  read_at         TEXT,                 -- NULL until the user first opens it
  created_at      TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
  last_message_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
CREATE INDEX idx_code_sessions_folder ON code_sessions (folder, last_message_at);
CREATE INDEX idx_code_sessions_parent ON code_sessions (parent_id);
