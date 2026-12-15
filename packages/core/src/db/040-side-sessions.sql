-- Schema v40: side sessions (ห้องลูก) — a side room nested under a main session of a direct
-- chat, with its own conversation. Existing rows are main sessions (side = 0) and keep their
-- defaults; brief/finish tracking stay empty/zero until a side session is opened and finished.
ALTER TABLE sessions ADD COLUMN side INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sessions ADD COLUMN brief TEXT NOT NULL DEFAULT '';
ALTER TABLE sessions ADD COLUMN finish_round INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sessions ADD COLUMN finished_upto INTEGER NOT NULL DEFAULT 0;
