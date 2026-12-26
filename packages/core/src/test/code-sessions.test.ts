import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import Database from 'better-sqlite3';
import { CodeSessionError, CodeSessionStore } from '../chat/code-session-store.ts';
import { openDb } from '../db/db.ts';
import { type CodeTurnDeps, runCodeTurn } from '../chat/code-turn.ts';
import type { RunInput } from '../loop/agent-loop.ts';
import { TraceBudget } from '../mesh/budget.ts';
import { MessagesRepo } from '../db/messages-repo.ts';

function setup() {
  let tick = 0;
  const db = openDb(':memory:');
  const store = new CodeSessionStore(db, () => new Date(Date.UTC(2026, 11, 6, 10, 0, tick++)));
  return { db, store };
}

test('a new code session starts in build mode with the defaults and its own thread', () => {
  const { store } = setup();
  const a = store.create({ folder: 'C:/work/app' });
  const b = store.create({ folder: 'C:/work/app', title: '  Fix login  ', model: 'opencode/big-pickle', effort: 'high' });
  assert.equal(a.mode, 'build');
  assert.deepEqual([a.title, a.model, a.effort, a.pinned, a.archived, a.parentId, a.readAt], ['', '', '', false, false, null, null]);
  assert.match(a.thread, /^code-/);
  assert.notEqual(a.thread, b.thread);
  assert.deepEqual([b.title, b.model, b.effort], ['Fix login', 'opencode/big-pickle', 'high']);
});

test('a session needs a folder and a known mode and effort', () => {
  const { store } = setup();
  assert.throws(() => store.create({ folder: '  ' }), CodeSessionError);
  assert.throws(() => store.create({ folder: 'x', mode: 'root' as never }), /Unknown mode/);
  assert.throws(() => store.create({ folder: 'x', effort: 'extreme' }), /Unknown effort/);
  assert.throws(() => store.create({ folder: 'x', parentId: 99 }), /No session 99/);
  const s = store.create({ folder: 'x' });
  assert.throws(() => store.update(s.id, { mode: 'god' as never }), CodeSessionError);
  assert.equal(store.get(s.id)!.mode, 'build', 'a refused change leaves the session as it was');
});

test('update changes only what is given, and bypass is never the default', () => {
  const { store } = setup();
  const s = store.create({ folder: 'x', title: 't', model: 'a/b' });
  const u = store.update(s.id, { mode: 'plan', effort: 'max' });
  assert.deepEqual([u.mode, u.effort, u.title, u.model], ['plan', 'max', 't', 'a/b']);
  assert.equal(store.update(s.id, { effort: '' }).effort, '');
  assert.equal(store.update(s.id, { mode: 'bypass' }).mode, 'bypass');
  assert.equal(store.create({ folder: 'y' }).mode, 'build');
});

test('the list is newest first and leaves archived sessions out unless asked', () => {
  const { store } = setup();
  const one = store.create({ folder: 'a' });
  const two = store.create({ folder: 'b' });
  const three = store.create({ folder: 'a' });
  store.touch(one.id);
  assert.deepEqual(store.list().map((s) => s.id), [one.id, three.id, two.id]);
  store.organize(three.id, { archived: true });
  assert.deepEqual(store.list().map((s) => s.id), [one.id, two.id]);
  assert.deepEqual(store.list({ includeArchived: true }).map((s) => s.id), [one.id, three.id, two.id]);
  assert.deepEqual(store.list({ folder: 'a' }).map((s) => s.id), [one.id]);
});

test('nesting refuses itself, a missing parent and a loop; deleting the parent frees its children', () => {
  const { store } = setup();
  const a = store.create({ folder: 'x' });
  const b = store.create({ folder: 'x', parentId: a.id });
  const c = store.create({ folder: 'x', parentId: b.id });
  assert.throws(() => store.organize(a.id, { parentId: a.id }), /itself/);
  assert.throws(() => store.organize(a.id, { parentId: 999 }), /No session 999/);
  assert.throws(() => store.organize(a.id, { parentId: c.id }), /own children/);
  assert.equal(store.get(a.id)!.parentId, null);
  assert.equal(store.organize(c.id, { parentId: null }).parentId, null);
  store.organize(c.id, { parentId: b.id });
  assert.equal(store.delete(b.id), true);
  assert.equal(store.get(c.id)!.parentId, null);
  assert.equal(store.delete(b.id), false);
});

test('unread follows the same rule as the sessions of a chat', () => {
  const { store } = setup();
  const s = store.create({ folder: 'x' });
  assert.equal(store.unread(store.get(s.id)!), false, 'nothing has been said yet');
  store.touch(s.id);
  assert.equal(store.unread(store.get(s.id)!), true);
  store.markRead(s.id);
  assert.equal(store.unread(store.get(s.id)!), false);
  store.touch(s.id);
  assert.equal(store.unread(store.get(s.id)!), true);
  store.markRead(s.id);
  store.markUnread(s.id);
  assert.equal(store.get(s.id)!.readAt, null);
});

test('deleting a session hides its messages and leaves other threads alone', () => {
  const { db, store } = setup();
  const messages = new MessagesRepo(db);
  const s = store.create({ folder: 'x' });
  const other = store.create({ folder: 'x' });
  for (const thread of [s.thread, other.thread]) {
    db.prepare(`INSERT INTO messages (thread, trace_id, agent, role, content, text) VALUES (?, 't', 'code', 'user', '"hi"', 'hi')`).run(thread);
  }
  store.delete(s.id);
  assert.equal(messages.after(s.thread, 0).length, 0);
  assert.equal(messages.after(other.thread, 0).length, 1);
  assert.equal((db.prepare(`SELECT count(*) AS n FROM messages WHERE thread = ?`).get(s.thread) as { n: number }).n, 1, 'the log is kept');
  assert.equal(store.byThread(s.thread), undefined);
});

test('a mode written by a newer version reads as manual, the cautious one', () => {
  const { db, store } = setup();
  const s = store.create({ folder: 'x' });
  db.prepare(`UPDATE code_sessions SET mode = 'yolo' WHERE id = ?`).run(s.id);
  assert.equal(store.get(s.id)!.mode, 'manual');
});

test('migrating a populated v32 database adds the tables and keeps every row', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-code-sessions-'));
  const file = path.join(dir, 'mimi.db');
  try {
    const dbDir = path.join(import.meta.dirname, '..', 'db');
    const names = fs
      .readdirSync(dbDir)
      .filter((n) => /^(schema|\d{3}-.+)\.sql$/.test(n))
      .sort((a, b) => (a === 'schema.sql' ? -1 : b === 'schema.sql' ? 1 : a.localeCompare(b)));
    assert.equal(names.at(-1), '040-side-sessions.sql');
    const old = new Database(file);
    old.pragma('foreign_keys = ON');
    for (const n of names.slice(0, 32)) old.exec(fs.readFileSync(path.join(dbDir, n), 'utf8'));
    old.pragma('user_version = 32');
    old.exec(`INSERT INTO chats (kind, title, agents) VALUES ('direct', 'Mimi', '["mimi"]')`);
    old.exec(`INSERT INTO sessions (chat_id, thread, title, pinned) VALUES (1, 's-1', 'old', 1)`);
    old.exec(`INSERT INTO messages (thread, trace_id, agent, role, content, text) VALUES ('s-1', 't', 'mimi', 'user', '"hi"', 'hi')`);
    old.close();

    const db = openDb(file);
    assert.equal(db.pragma('user_version', { simple: true }), 40);
    assert.deepEqual(db.prepare(`SELECT title, pinned FROM sessions`).all(), [{ title: 'old', pinned: 1 }]);
    assert.deepEqual(db.prepare(`SELECT side, brief, finish_round, finished_upto FROM sessions`).all(), [{ side: 0, brief: '', finish_round: 0, finished_upto: 0 }], 'old rows stay main sessions');
    assert.equal((db.prepare(`SELECT count(*) AS n FROM messages`).get() as { n: number }).n, 1);
    assert.equal((db.prepare(`SELECT count(*) AS n FROM code_sessions`).get() as { n: number }).n, 0);
    assert.equal((db.prepare(`SELECT count(*) AS n FROM code_events`).get() as { n: number }).n, 0);
    assert.ok((db.prepare(`PRAGMA table_info(tool_calls)`).all() as Array<{ name: string }>).some((column) => column.name === 'input'));
    // The main chat list does not see a code session.
    new CodeSessionStore(db).create({ folder: 'x' });
    assert.equal((db.prepare(`SELECT count(*) AS n FROM sessions`).get() as { n: number }).n, 1);
    assert.equal((db.pragma('foreign_key_check') as unknown[]).length, 0);
    db.close();
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('a section is a name on the session: nested sessions go and stay with their parent, and an empty name takes them out', () => {
  const db = openDb(':memory:');
  const store = new CodeSessionStore(db);
  const parent = store.create({ folder: '/work/shop' });
  const child = store.create({ folder: '/work/shop', parentId: parent.id });
  const grandchild = store.create({ folder: '/work/shop', parentId: child.id });
  const other = store.create({ folder: '/work/blog' });
  const sections = () => [parent, child, grandchild, other].map((session) => store.get(session.id)!.section);
  assert.deepEqual(sections(), ['', '', '', '']);

  store.organize(parent.id, { section: '  งานด่วน \n ' });
  assert.deepEqual(sections(), ['งานด่วน', 'งานด่วน', 'งานด่วน', '']);
  assert.equal(store.create({ folder: '/work/shop', parentId: parent.id }).section, 'งานด่วน', 'a new child starts in its parent section');
  store.organize(other.id, { parentId: parent.id });
  assert.equal(store.get(other.id)!.section, 'งานด่วน', 'nesting takes the parent section');
  store.organize(other.id, { pinned: true });
  assert.equal(store.get(other.id)!.section, 'งานด่วน', 'other changes leave it');

  store.organize(parent.id, { section: '' });
  assert.deepEqual(sections(), ['', '', '', '']);
  store.organize(parent.id, { section: 'x'.repeat(100) });
  assert.equal(store.get(parent.id)!.section.length, 60);
  db.close();
});

test('a turn that breaks in the middle leaves its failure in the log; one whose words never got there does not', async () => {
  const db = openDb(':memory:');
  const sessions = new CodeSessionStore(db);
  const messages = new MessagesRepo(db);
  const session = sessions.create({ folder: 'P:/work' });
  const turn = async (stored: boolean) => {
    const items = runCodeTurn(
      {
        sessions,
        messages,
        run: async function* (input: RunInput) {
          if (stored) {
            const id = messages.append({ thread: session.thread, traceId: input.traceId!, agent: 'code', role: 'user', content: input.userText, text: input.userText! });
            yield { type: 'run-start', userMessageId: Number(id) } as never;
          }
          throw new Error('the provider went away');
        } as CodeTurnDeps['run'],
        compact: async () => {},
        budgetFor: () => new TraceBudget({ maxTokens: 1000, maxRounds: 10, maxMs: 1000 }),
        endTrace: () => {},
        hasTool: () => true,
      },
      { session, text: 'build it' },
    );
    await assert.rejects(async () => { for await (const _ of items) { /* the caller only listens */ } }, /went away/);
    return messages.timelineAfter(session.thread, 0, 50).map((row) => row.text);
  };
  assert.deepEqual(await turn(false), []);
  const log = await turn(true);
  assert.equal(log[0], 'build it');
  assert.match(log[1]!, /^ผิดพลาด \[E-[A-Z0-9-]+\]: .*went away/);
  assert.equal(log.length, 2);
});
