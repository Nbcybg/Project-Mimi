-- Schema v26: the manifest of files one agent hands another. The files sit in the shared
-- folder, where agents can write; this record sits here, where they cannot.

CREATE TABLE IF NOT EXISTS file_transfers (
  id          TEXT PRIMARY KEY,
  owner       TEXT NOT NULL,
  -- NULL: any agent may take it.
  recipient   TEXT,
  name        TEXT NOT NULL,
  size        INTEGER NOT NULL,
  sha256      TEXT NOT NULL,
  note        TEXT NOT NULL DEFAULT '',
  -- Which machine holds the copy: 'core' or 'pc'.
  location    TEXT NOT NULL,
  trace_id    TEXT NOT NULL,
  created_at  TEXT NOT NULL
);

-- Every attempt to take a file, the ones that failed the check included.
CREATE TABLE IF NOT EXISTS file_receipts (
  id          INTEGER PRIMARY KEY AUTOINCREMENT,
  transfer_id TEXT NOT NULL,
  agent       TEXT NOT NULL,
  ok          INTEGER NOT NULL,
  detail      TEXT NOT NULL,
  created_at  TEXT NOT NULL
);
