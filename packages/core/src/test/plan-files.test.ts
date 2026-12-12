import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { createPlanWriteTool } from '../chat/plan-write-tool.ts';
import { MAX_PLAN_BYTES, PlanFileError, PlanFiles, slugPart } from '../chat/plan-files.ts';
import { CodeSessionStore } from '../chat/code-session-store.ts';
import { loadConfig } from '../config.ts';
import { openDb } from '../db/db.ts';
import { collect, eventsOf, scriptedModel, textStep, toolStep } from './helpers.ts';
import { makeTestCore } from './core-helpers.ts';

const NOW = new Date(2026, 11, 6, 15, 0, 0); // 6 December 2026, local time

function sandbox() {
  const base = fs.mkdtempSync(path.join(fs.realpathSync(os.tmpdir()), 'plans-'));
  const dir = path.join(base, 'plan');
  return { base, dir, files: new PlanFiles(dir, () => NOW), clean: () => fs.rmSync(base, { recursive: true, force: true }) };
}
const entries = (dir: string) => fs.readdirSync(dir).filter((name) => !name.startsWith('.')).sort();

test('names are made from letters and digits of any language, and are never empty or reserved', () => {
  assert.equal(slugPart('Checkout Flow!', 'x'), 'checkout-flow');
  assert.equal(slugPart('ระบบตะกร้าสินค้า ใหม่', 'x'), 'ระบบตะกร้าสินค้า-ใหม่', 'Thai stays Thai, with its vowel and tone marks');
  assert.equal(slugPart('../../etc/passwd', 'x'), 'etc-passwd');
  assert.equal(slugPart('C:\\Windows\\System32', 'x'), 'c-windows-system32');
  assert.equal(slugPart('a/b\\c:d*e?f"g<h>i|j', 'x'), 'a-b-c-d-e-f-g-h-i-j');
  assert.equal(slugPart('  ...  ', 'plan'), 'plan');
  assert.equal(slugPart('', 'plan'), 'plan');
  for (const reserved of ['CON', 'nul', 'Aux', 'PRN', 'COM1', 'lpt9', 'com¹']) assert.equal(slugPart(reserved, 'plan'), 'plan', reserved);
  assert.equal(slugPart('console', 'x'), 'console', 'only the whole name is reserved');
  assert.equal(slugPart('ก'.repeat(100), 'x').length, 40, 'cut by characters');
  assert.equal(slugPart('\u0e31\u0e31abc', 'x'), 'abc', 'a mark with nothing to combine with is dropped');
});

test('a plan is saved under a name the core makes, inside the plan folder', () => {
  const s = sandbox();
  try {
    const saved = s.files.write({ thread: 'code-1', project: 'shop', title: 'Checkout flow', markdown: '# Plan\n- step' });
    assert.equal(saved.file, 'shop-checkout-flow-2026-12-06.md');
    assert.equal(saved.path, path.join(s.dir, saved.file));
    assert.equal(saved.created, true);
    assert.equal(fs.readFileSync(saved.path, 'utf8'), '# Plan\n- step');
    assert.deepEqual(entries(s.dir), ['shop-checkout-flow-2026-12-06.md']);
  } finally {
    s.clean();
  }
});

test('no title or project can place a file anywhere but directly in the plan folder', () => {
  const s = sandbox();
  try {
    const nasty = ['../../evil', '..', '.', '../', '..\\..\\evil', 'C:\\Windows\\evil', '/etc/passwd', '\\\\server\\share\\x', 'a\u202eb', 'x'.repeat(500), 'CON', 'nul.txt', '....', 'a:b:stream'];
    for (const text of nasty) {
      const saved = s.files.write({ thread: 'code-1', project: text, title: text.length > 120 ? text.slice(0, 100) : text, markdown: 'x' });
      assert.equal(path.dirname(saved.path), s.dir, text);
      assert.match(saved.file, /^[^/\\:*?"<>|]+\.md$/, text);
      assert.ok(fs.existsSync(saved.path));
    }
    // Nothing was made next to the plan folder or above it.
    assert.deepEqual(fs.readdirSync(s.base), ['plan']);
    assert.ok(entries(s.dir).every((name) => name.endsWith('.md')));
  } finally {
    s.clean();
  }
});

test('a session replaces only its own plan; another session or an unknown file is never overwritten', () => {
  const s = sandbox();
  try {
    const first = s.files.write({ thread: 'code-1', project: 'shop', title: 'Plan', markdown: 'one' });
    const again = s.files.write({ thread: 'code-1', project: 'shop', title: 'Plan', markdown: 'two' });
    assert.deepEqual([again.file, again.created, again.createdAt], [first.file, false, first.createdAt]);
    assert.equal(fs.readFileSync(first.path, 'utf8'), 'two');

    // Another session with the same project and title gets a name of its own; the first file is untouched.
    const other = s.files.write({ thread: 'code-2', project: 'shop', title: 'Plan', markdown: 'theirs' });
    assert.equal(other.file, 'shop-plan-2026-12-06-2.md');
    assert.equal(fs.readFileSync(first.path, 'utf8'), 'two');
    assert.equal(s.files.write({ thread: 'code-2', project: 'shop', title: 'Plan', markdown: 'theirs 2' }).file, other.file, 'and it replaces its own');

    // The same session with another title that makes the same name does not replace the earlier one either.
    const sameName = s.files.write({ thread: 'code-1', project: 'shop', title: 'PLAN!', markdown: 'three' });
    assert.notEqual(sameName.file, first.file);
    assert.equal(fs.readFileSync(first.path, 'utf8'), 'two');

    // A file somebody put there by hand is not in the index: it is left alone.
    fs.writeFileSync(path.join(s.dir, 'shop-hand-2026-12-06.md'), 'mine');
    const beside = s.files.write({ thread: 'code-1', project: 'shop', title: 'hand', markdown: 'plan' });
    assert.equal(beside.file, 'shop-hand-2026-12-06-2.md');
    assert.equal(fs.readFileSync(path.join(s.dir, 'shop-hand-2026-12-06.md'), 'utf8'), 'mine');
  } finally {
    s.clean();
  }
});

test('a link or a folder in the way is never written through', () => {
  const s = sandbox();
  const outside = fs.mkdtempSync(path.join(fs.realpathSync(os.tmpdir()), 'outside-'));
  try {
    fs.mkdirSync(s.dir, { recursive: true });
    // A junction (a folder link) named like the file we are about to make, leading out of the plan folder.
    const name = 'shop-plan-2026-12-06.md';
    try {
      fs.symlinkSync(outside, path.join(s.dir, name), 'junction');
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code === 'EPERM') return;
      throw error;
    }
    const saved = s.files.write({ thread: 'code-1', project: 'shop', title: 'plan', markdown: 'inside' });
    assert.equal(saved.file, 'shop-plan-2026-12-06-2.md');
    assert.deepEqual(fs.readdirSync(outside), [], 'nothing went through the link');
    // A folder named like the file is in the way too.
    fs.mkdirSync(path.join(s.dir, 'shop-dir-2026-12-06.md'));
    assert.equal(s.files.write({ thread: 'code-1', project: 'shop', title: 'dir', markdown: 'x' }).file, 'shop-dir-2026-12-06-2.md');
  } finally {
    fs.rmSync(outside, { recursive: true, force: true });
    s.clean();
  }
});

test('size, emptiness and odd content are refused with nothing written', () => {
  const s = sandbox();
  try {
    const write = (title: string, markdown: string) => () => s.files.write({ thread: 'code-1', project: 'shop', title, markdown });
    assert.throws(write('t', ' \n '), PlanFileError);
    assert.throws(write('   ', 'x'), /needs a title/);
    assert.throws(write('t'.repeat(121), 'x'), /longer than 120/);
    assert.throws(write('t', 'a\0b'), /NUL/);
    assert.throws(write('t', 'x'.repeat(MAX_PLAN_BYTES + 1)), /limit is 256 KB/);
    assert.throws(write('t', 'ก'.repeat(Math.floor(MAX_PLAN_BYTES / 3) + 1)), /limit is 256 KB/, 'counted in bytes, not characters');
    assert.throws(() => s.files.write({ thread: '', project: 'shop', title: 't', markdown: 'x' }), /belongs to a session/);
    assert.deepEqual(fs.existsSync(s.dir) ? entries(s.dir) : [], []);
    assert.ok(s.files.write({ thread: 'code-1', project: 'shop', title: 'exactly', markdown: 'x'.repeat(MAX_PLAN_BYTES) }).created, 'the limit itself is allowed');
  } finally {
    s.clean();
  }
});

test('a session lists, reads and removes its own plans only; a damaged or edited index grants nothing', () => {
  const s = sandbox();
  try {
    const mine = s.files.write({ thread: 'code-1', project: 'shop', title: 'one', markdown: 'M' });
    const theirs = s.files.write({ thread: 'code-2', project: 'shop', title: 'two', markdown: 'T' });
    assert.deepEqual(s.files.list('code-1').map((plan) => plan.file), [mine.file]);
    assert.equal(s.files.read('code-1', mine.file), 'M');
    assert.throws(() => s.files.read('code-1', theirs.file), /No such plan/);
    assert.throws(() => s.files.read('code-1', '../plan/' + mine.file), /No such plan/);
    assert.throws(() => s.files.read('code-1', path.join(s.dir, mine.file)), /No such plan/);
    assert.equal(s.files.remove('code-1', theirs.file), false);
    assert.ok(fs.existsSync(theirs.path));

    // Deleted by hand: no longer listed.
    fs.rmSync(mine.path);
    assert.deepEqual(s.files.list('code-1'), []);
    assert.equal(s.files.remove('code-1', mine.file), true, 'its entry is cleaned up');
    assert.equal(s.files.remove('code-1', mine.file), false);

    // An index that points outside the folder is ignored for those entries.
    const secret = path.join(s.base, 'secret.md');
    fs.writeFileSync(secret, 'secret');
    fs.writeFileSync(path.join(s.dir, '.index.json'), JSON.stringify({ '../secret.md': { thread: 'code-1', title: 'x', createdAt: '', updatedAt: '' }, '..\\secret.md': { thread: 'code-1' }, '.hidden.md': { thread: 'code-1' }, [theirs.file]: { thread: 'code-2', title: 'two', createdAt: 'a', updatedAt: 'b' } }));
    assert.deepEqual(s.files.list('code-1'), []);
    assert.equal(s.files.remove('code-1', '../secret.md'), false);
    assert.equal(fs.readFileSync(secret, 'utf8'), 'secret');

    // A broken index: nothing is known, so nothing is overwritten.
    fs.writeFileSync(path.join(s.dir, '.index.json'), '{not json');
    assert.equal(s.files.write({ thread: 'code-2', project: 'shop', title: 'two', markdown: 'again' }).file, 'shop-two-2026-12-06-2.md');
    assert.equal(fs.readFileSync(theirs.path, 'utf8'), 'T');
  } finally {
    s.clean();
  }
});

test('plan_write: the model gives a title and text only, and it works only inside a Code session; deleting the session keeps the plan', async () => {
  const s = sandbox();
  try {
    const db = openDb(':memory:');
    const sessions = new CodeSessionStore(db);
    const session = sessions.create({ folder: path.join(s.base, 'My Shop') });
    const tool = createPlanWriteTool(s.files, sessions);
    const context = { traceId: 't', thread: session.thread, agent: 'code-1', allowedDirs: [s.base] };

    // A path in the input is not part of the tool; it is dropped, never used.
    const parsed = tool.inputSchema.parse({ title: 'Checkout', markdown: '# Plan', path: '/etc/evil', file: '../../evil.md' });
    assert.deepEqual(Object.keys(parsed).sort(), ['markdown', 'title']);

    const text = await tool.execute(parsed, context);
    assert.match(text, /^Saved the plan as my-shop-checkout-2026-\d\d-\d\d\.md in /);
    const [plan] = s.files.list(session.thread);
    assert.equal(fs.readFileSync(plan!.path, 'utf8'), '# Plan');
    assert.match(await tool.execute(parsed, context), /^Updated the plan/);

    await assert.rejects(() => tool.execute(parsed, { ...context, thread: 'chat-5' }), /only inside a Code session/);
    await assert.rejects(() => tool.execute({ title: 'x', markdown: 'x'.repeat(MAX_PLAN_BYTES + 1) }, context), /limit is 256 KB/);

    // The plan is a hand-off: it outlives the session that wrote it.
    assert.equal(sessions.delete(session.id), true);
    assert.ok(fs.existsSync(plan!.path));
    assert.equal(s.files.list(session.thread).length, 1);
    assert.equal(tool.risk, 'write');
  } finally {
    s.clean();
  }
});

test('where the plan folder is: MIMI_PLAN_DIR, else next to a MIMI_ROOT install, else the home folder', () => {
  const root = path.join(os.tmpdir(), 'mimi-plan-root');
  assert.equal(loadConfig({ MIMI_ROOT: root, MIMI_PLAN_DIR: 'my-plans' }).planDir, path.resolve(root, 'my-plans'));
  assert.equal(loadConfig({ MIMI_ROOT: root }).planDir, path.join(root, 'plan'));
  const home = path.join(os.tmpdir(), 'mimi-plan-home');
  const planDir = loadConfig({ USERPROFILE: home, HOME: home, MIMI_USER: path.join(home, 'u') }).planDir;
  assert.equal(planDir, path.join(home, '.mimi', 'plan'));
  assert.ok(!planDir.startsWith(path.join(home, 'u')) && !planDir.includes(`${path.sep}Documents${path.sep}`), 'not in the user data, not in Documents/Mimi');
});

test('through the real loop: a plan session may save its plan (no question) and nothing else', async () => {
  const { runAgent } = await import('../loop/agent-loop.ts');
  const { buildCodeSessionAgent } = await import('../chat/code-session-agent.ts');
  const model = scriptedModel([toolStep('plan_write', { title: 'Checkout', markdown: '# Plan\n1. do it' }, 'a'), toolStep('write_memory', { path: 'people/x', description: 'x', content: 'no' }, 'b'), textStep('done')]);
  const testCore = await makeTestCore({ models: { mimi: model } });
  try {
    const { core, config } = testCore;
    const session = core.codeSessions.create({ folder: config.allowedDirs[0]!, mode: 'plan', model: 'test/mimi' });
    const agent = { ...buildCodeSessionAgent(session), tools: ['plan_write', 'write_memory'], permissions: undefined, permissionMode: 'ask' as const };
    assert.ok(buildCodeSessionAgent(session, (name) => core.deps.tools.get(name) !== undefined).tools.includes('plan_write'), 'the coding agent is offered plan_write');
    const events = await collect(runAgent(core.deps, { agent, userText: 'plan it', thread: session.thread }));
    assert.equal(eventsOf(events, 'permission-request').length, 0, 'no question in plan mode');
    const results = new Map(eventsOf(events, 'tool-result').map((event) => [event.result.name, event.result.ok]));
    assert.deepEqual([results.get('plan_write'), results.get('write_memory')], [true, false]);
    const [plan] = core.planFiles.list(session.thread);
    assert.equal(path.dirname(plan!.path), config.planDir);
    assert.equal(fs.readFileSync(plan!.path, 'utf8'), '# Plan\n1. do it');
  } finally {
    await testCore.cleanup();
  }
});
