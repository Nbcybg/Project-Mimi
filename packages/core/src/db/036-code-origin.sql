-- Schema v36: which chat a coding session was started from, so what it did can be reported back there.
-- Additive only: three new columns with defaults or NULL, no table is rebuilt, and no foreign key:
-- a deleted chat only means there is nowhere to report to.

ALTER TABLE code_sessions ADD COLUMN origin_chat_id INTEGER;
ALTER TABLE code_sessions ADD COLUMN origin_session_id INTEGER;
ALTER TABLE code_sessions ADD COLUMN origin_agent TEXT NOT NULL DEFAULT '';
