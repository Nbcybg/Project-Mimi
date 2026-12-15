import fs from 'node:fs';
import path from 'node:path';
import Database from 'better-sqlite3';

export type Db = Database.Database;

/** Ordered schema migrations; index + 1 is the resulting `user_version`. */
const MIGRATIONS = [
  'schema.sql',
  '002-memory.sql',
  '003-triggers.sql',
  '004-chats.sql',
  '005-trigger-webhooks.sql',
  '006-chat-meta.sql',
  '007-workflow-runs.sql',
  '008-workflow-approvals.sql',
  '009-knowledge.sql',
  '010-notifications.sql',
  '011-knowledge-agents.sql',
  '012-file-snapshots.sql',
  '013-parked-runs.sql',
  '014-video-attachments.sql',
  '015-message-marks.sql',
  '016-speech.sql',
  '017-attachment-hash.sql',
  '018-session-read.sql',
  '019-attachment-caption.sql',
  '020-attachment-expiry.sql',
  '021-notification-agent.sql',
  '022-tasks.sql',
  '023-tool-calls.sql',
  '024-native-push.sql',
  '025-turn-queue.sql',
  '026-file-transfers.sql',
  '027-channel-links.sql',
  '028-team-tasks.sql',
  '029-channel-teams.sql',
  '030-session-organization.sql',
  '031-team-objection.sql',
  '032-message-cards.sql',
  '033-code-sessions.sql',
  '034-code-activity.sql',
  '035-code-session-section.sql',
  '036-code-origin.sql',
  '037-code-jobs.sql',
  '038-code-folders-queue.sql',
  '039-usage-detail.sql',
  '040-side-sessions.sql',
];

function migrate(db: Db): void {
  const current = db.pragma('user_version', { simple: true }) as number;
  if (current >= MIGRATIONS.length) return;
  // SQLite's way to rebuild a table (copy, DROP, RENAME): foreign keys are switched off for the
  // migration (the pragma does nothing inside a transaction), the result is checked, then they
  // come back on. With them on, DROP TABLE of a table that has rows pointing at each other
  // (agent_messages.reply_to) fails on a real database although it passes on an empty one.
  db.pragma('foreign_keys = OFF');
  try {
    for (let version = current; version < MIGRATIONS.length; version++) {
      const file = MIGRATIONS[version]!;
      const sql = fs.readFileSync(path.join(import.meta.dirname, file), 'utf8');
      db.transaction(() => {
        // Rows that were already orphaned before this migration are not its doing: only more of them fail it.
        const before = (db.pragma('foreign_key_check') as unknown[]).length;
        db.exec(sql);
        const after = (db.pragma('foreign_key_check') as unknown[]).length;
        if (after > before) throw new Error(`Migration ${file} left ${after - before} broken foreign key(s)`);
        db.pragma(`user_version = ${version + 1}`);
      })();
    }
  } finally {
    db.pragma('foreign_keys = ON');
  }
}

/** Opens (and migrates) the database. Pass `:memory:` for tests. */
export function openDb(dbPath: string): Db {
  if (dbPath !== ':memory:') fs.mkdirSync(path.dirname(dbPath), { recursive: true });
  const db = new Database(dbPath);
  db.pragma('journal_mode = WAL');
  db.pragma('foreign_keys = ON');
  migrate(db);
  return db;
}
