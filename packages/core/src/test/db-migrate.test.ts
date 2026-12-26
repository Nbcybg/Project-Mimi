import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import Database from 'better-sqlite3';
import { openDb } from '../db/db.ts';

// What a server on 0.11.1 has (schema v39), with every kind of chat row filled in, opened by this version.
test('migrating a populated v39 database (0.11.1) keeps every row and the chats still open', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-migrate-39-'));
  const file = path.join(dir, 'mimi.db');
  let db: ReturnType<typeof openDb> | undefined;
  let old: InstanceType<typeof Database> | undefined;
  try {
    const dbDir = path.join(import.meta.dirname, '..', 'db');
    const names = fs
      .readdirSync(dbDir)
      .filter((n) => /^(schema|\d{3}-.+)\.sql$/.test(n))
      .sort((a, b) => (a === 'schema.sql' ? -1 : b === 'schema.sql' ? 1 : a.localeCompare(b)));
    old = new Database(file);
    // Rows that point at nothing are fine here: what counts is that none is lost or changed.
    old.pragma('foreign_keys = OFF');
    for (const n of names.slice(0, 39)) old.exec(fs.readFileSync(path.join(dbDir, n), 'utf8'));
    old.pragma('user_version = 39');
    const tables = (old.prepare("SELECT name, sql FROM sqlite_master WHERE type = 'table' AND sql NOT LIKE 'CREATE VIRTUAL%' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '%_fts%'").all() as Array<{ name: string; sql: string }>);
    const filled: string[] = [];
    for (const { name: table, sql } of tables) {
      const columns = old.prepare(`PRAGMA table_info("${table}")`).all() as Array<{ name: string; type: string; notnull: number; dflt_value: string | null; pk: number }>;
      const needed = columns.filter((column) => column.notnull && column.dflt_value === null && !(column.pk && /INT/i.test(column.type)));
      const values = needed.map((column) => new RegExp(`${column.name} IN \\('([^']+)'`).exec(sql)?.[1] ?? (/INT|REAL|NUM/i.test(column.type) ? 1 : 'x'));
      try {
        old.prepare(needed.length ? `INSERT INTO "${table}" (${needed.map((column) => `"${column.name}"`).join(', ')}) VALUES (${needed.map(() => '?').join(', ')})` : `INSERT INTO "${table}" DEFAULT VALUES`).run(...values);
        filled.push(table);
      } catch {
        // a rule this simple row does not meet
      }
    }
    for (const table of ['sessions', 'messages', 'attachments']) assert.ok(filled.includes(table), `${table} has a row`);
    assert.ok(filled.length > tables.length * 0.8, `only ${filled.length} of ${tables.length} tables could be filled`);
    const rowsOf = (db: InstanceType<typeof Database>) => Object.fromEntries(filled.map((table) => [table, db.prepare(`SELECT * FROM "${table}"`).all() as Array<Record<string, unknown>>]));
    const before = rowsOf(old);
    old.close();

    db = openDb(file);
    assert.equal(db.pragma('user_version', { simple: true }), names.length);
    assert.equal(db.pragma('integrity_check', { simple: true }), 'ok');
    const after = rowsOf(db as unknown as InstanceType<typeof Database>);
    for (const table of filled) {
      assert.equal(after[table]!.length, before[table]!.length, table);
      before[table]!.forEach((row, index) => assert.deepEqual({ ...after[table]![index], ...row }, after[table]![index], table));
    }
    assert.deepEqual(db.prepare('SELECT side, brief, finish_round, finished_upto FROM sessions').get(), { side: 0, brief: '', finish_round: 0, finished_upto: 0 });
    db.close();
    // A second start finds nothing left to do.
    openDb(file).close();
  } finally {
    // Windows does not delete an open file, and that error would hide the real one.
    if (old?.open) old.close();
    if (db?.open) db.close();
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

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
