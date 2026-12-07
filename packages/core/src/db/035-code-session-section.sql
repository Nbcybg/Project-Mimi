-- Schema v35: the user's own sections of the Code session list. A section is only a name on the
-- session ('' = none, so it is listed under its project folder); it exists while a session carries it.
-- Additive only: one new column with a default, no table is rebuilt.

ALTER TABLE code_sessions ADD COLUMN section TEXT NOT NULL DEFAULT '';
