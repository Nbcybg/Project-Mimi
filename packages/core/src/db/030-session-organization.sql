-- Schema v30: sessions can be pinned, archived, marked as chapters and nested under
-- another session (the native app's session menu). Existing rows keep their defaults.
ALTER TABLE sessions ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sessions ADD COLUMN archived INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sessions ADD COLUMN is_chapter INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sessions ADD COLUMN parent_id INTEGER REFERENCES sessions(id) ON DELETE SET NULL;
CREATE INDEX idx_sessions_parent ON sessions (parent_id);
