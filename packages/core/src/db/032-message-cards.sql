-- Schema v32: a reply can carry cards (a product comparison and the like) next to its text.
-- JSON array of { type, data, fallback }; NULL for every message that has none. Additive only:
-- no table is rebuilt, so no CHECK or foreign key is touched.

ALTER TABLE messages ADD COLUMN cards TEXT;
