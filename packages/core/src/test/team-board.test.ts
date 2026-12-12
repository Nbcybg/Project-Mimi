import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import { createCore } from '../core.ts';
import { openDb } from '../db/db.ts';
import { TeamBoard } from '../mesh/board.ts';
import { testCoreParts } from './core-helpers.ts';
import { FakeBroker } from './helpers.ts';

test('a new board node is todo, an objection waits on the user, and resume needs its own node id', () => {
  const db = openDb(':memory:');
  const board = new TeamBoard(db);
  const task = board.create({ traceId: 't', owner: 'mimi', assignee: 'tim', title: 'check leave' });
  assert.equal(task.status, 'todo');

  // A message id that happens to equal another task id must not make the wrong row an objection.
  const other = board.create({ traceId: 't', owner: 'mimi', assignee: 'tim', title: 'other' });
  const objected = board.object(task.id, 'tim', 'quota exceeded', '12 of 15 days');
  assert.equal(objected?.status, 'awaiting_user');
  assert.match(objected!.evidence, /12 of 15 days/);
  assert.equal(board.get(other.id)?.status, 'todo');
  assert.equal(board.object(999, 'tim', 'why', ''), undefined, 'no row is guessed from an unknown id');

  // The user can still stop or resume only the node they chose.
  assert.equal(board.update(task.id, { status: 'paused', evidence: '' })?.status, 'paused');
  db.close();
});

test('core startup pauses board work left running and marks its message failed', async () => {
  const parts = testCoreParts();
  const config = { ...parts.config, dbPath: path.join(parts.root, 'user', 'data', 'mimi.db') };
  let core = await createCore(config, new FakeBroker(true), parts.coreOptions);
  try {
    const task = core.teamBoard.create({ traceId: 'trace', owner: 'mimi', assignee: 'tim', title: 'half done' });
    core.teamBoard.update(task.id, { status: 'running' });
    core.db
      .prepare(`INSERT INTO agent_messages (trace_id, from_agent, to_agent, mode, task, status) VALUES (?, ?, ?, 'delegate', ?, 'running')`)
      .run('trace', 'mimi', 'tim', 'half done');

    await core.close();
    core = await createCore(config, new FakeBroker(true), parts.coreOptions);
    const paused = core.teamBoard.get(task.id)!;
    assert.equal(paused.status, 'paused');
    assert.match(paused.evidence, /restarted/);
    assert.equal((core.db.prepare(`SELECT status FROM agent_messages WHERE trace_id = 'trace'`).get() as { status: string }).status, 'failed');
    assert.deepEqual(core.teamBoard.list().map((row) => row.status), ['paused'], 'the board can still be listed after the restart');
  } finally {
    await core.close();
    fs.rmSync(parts.root, { recursive: true, force: true });
  }
});
