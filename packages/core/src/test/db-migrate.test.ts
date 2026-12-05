import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import Database from 'better-sqlite3';
import { openDb } from '../db/db.ts';

// A database from before the team tables (schema v27) that already holds agent messages
// answering each other: the v31 rebuild of agent_messages must keep every row.
test('migrating a populated v27 database keeps rows that point at each other', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-migrate-'));
  const file = path.join(dir, 'mimi.db');
  try {
    // The old database: migrations up to 027 only.
    const dbDir = path.join(import.meta.dirname, '..', 'db');
    const names = fs
      .readdirSync(dbDir)
      .filter((n) => /^(schema|\d{3}-.+)\.sql$/.test(n))
      .sort((a, b) => (a === 'schema.sql' ? -1 : b === 'schema.sql' ? 1 : a.localeCompare(b)));
    const old = new Database(file);
    old.pragma('foreign_keys = ON');
    for (const n of names.slice(0, 27)) old.exec(fs.readFileSync(path.join(dbDir, n), 'utf8'));
    old.pragma('user_version = 27');
    old.exec("INSERT INTO agent_messages (trace_id, from_agent, to_agent, task) VALUES ('t', 'a', 'b', 'first')");
    old.exec("INSERT INTO agent_messages (trace_id, from_agent, to_agent, task, reply_to) VALUES ('t', 'b', 'a', 'answer', 1)");
    old.close();

    const db = openDb(file);
    assert.equal(db.pragma('user_version', { simple: true }), names.length);
    const rows = db.prepare('SELECT id, reply_to FROM agent_messages ORDER BY id').all();
    assert.deepEqual(rows, [{ id: 1, reply_to: null }, { id: 2, reply_to: 1 }]);
    assert.equal(db.pragma('foreign_keys', { simple: true }), 1, 'foreign keys are back on after migrating');
    assert.equal((db.pragma('foreign_key_check') as unknown[]).length, 0);
    db.close();
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});
