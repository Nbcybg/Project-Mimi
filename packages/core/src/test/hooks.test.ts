import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { HookEngine, renderHookTemplate } from '../hooks/hooks.ts';

function makeDir(): string {
  return fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-hooks-'));
}

/** Writes a hooks file at an mtime the engine has not seen yet. */
function writeHooks(dir: string, hooks: unknown, tick: number): string {
  const file = path.join(dir, 'hooks.json');
  fs.writeFileSync(file, JSON.stringify(hooks));
  const when = new Date(Date.now() / 1000 + tick);
  fs.utimesSync(file, when, when);
  return file;
}

test('hook templates: {{placeholders}} fill from the payload; objects become JSON', () => {
  const payload = { event: 'PreToolUse', tool: 'use_skill', agent: 'mimi', input: { name: 'poem' } } as const;
  assert.equal(renderHookTemplate('{{tool}} by {{agent}} ({{event}}) {{missing}}', payload), 'use_skill by mimi (PreToolUse) ');
  assert.equal(renderHookTemplate('{{input}}', payload), JSON.stringify({ name: 'poem' }));
});

test('hooks: a shell command cannot paste a model-shaped value into the shell line', async () => {
  const dir = makeDir();
  const notes: string[] = [];
  // The tool summary is whatever the model said it was about to do: in a shell line that
  // is an injection, so the file is refused outright and the reason says where the value
  // does belong (the MIMI_* variables and the stdin JSON).
  const file = writeHooks(dir, {
    hooks: [{ event: 'PreToolUse', type: 'shell', command: 'notify-send "mimi" "{{summary}}"' }],
  }, 1);
  const engine = new HookEngine({ file, note: (text) => notes.push(text) });
  assert.equal((await engine.preToolUse({ event: 'PreToolUse', tool: 'read_file', input: {} })).blocked, null, 'nothing ran');
  assert.match(notes.join('\n'), /"\{\{summary\}\}" cannot go into a shell command/);
  assert.match(notes.join('\n'), /MIMI_SUMMARY/);

  // The server-made placeholders still go into a shell line, and the value still arrives.
  const marker = path.join(dir, 'marker.txt');
  writeHooks(dir, {
    hooks: [{ event: 'SessionStart', type: 'shell', command: `node -e "require('fs').appendFileSync(process.argv[1], process.env.MIMI_EVENT)" "{{thread}}"` }],
  }, 3);
  await engine.sessionStart({ event: 'SessionStart', thread: marker });
  assert.equal(fs.readFileSync(marker, 'utf8'), 'SessionStart');
});

test('hooks: PreToolUse shell exit 2 blocks with stderr as the reason; the matcher picks the tools', async () => {
  const dir = makeDir();
  const file = writeHooks(dir, {
    hooks: [
      {
        name: 'guard',
        event: 'PreToolUse',
        matcher: 'use_skill|run_shell',
        type: 'shell',
        command: `node -e "console.error('not on my watch'); process.exit(2)"`,
      },
    ],
  }, 1);
  const engine = new HookEngine({ file });
  const blocked = await engine.preToolUse({ event: 'PreToolUse', tool: 'use_skill', input: {} });
  assert.match(blocked.blocked!, /Blocked by hook "guard": not on my watch\. It was not run\./);
  assert.equal((await engine.preToolUse({ event: 'PreToolUse', tool: 'read_file', input: {} })).blocked, null, 'the matcher did not match');
});

test('hooks: the shell hook gets the payload as MIMI_* variables and as JSON on stdin', async () => {
  const dir = makeDir();
  const file = writeHooks(dir, {
    hooks: [
      {
        event: 'PreToolUse',
        type: 'shell',
        command: `node -e "let d='';process.stdin.on('data',c=>d+=c).on('end',()=>{const p=JSON.parse(d);console.error(p.tool+'/'+process.env.MIMI_TOOL+'/'+process.env.MIMI_AGENT);process.exit(2)})"`,
      },
    ],
  }, 1);
  const engine = new HookEngine({ file });
  const { blocked } = await engine.preToolUse({ event: 'PreToolUse', tool: 'use_skill', agent: 'mimi', input: { a: 1 } });
  assert.match(blocked!, /use_skill\/use_skill\/mimi/);
});

test('hooks: a failing shell hook is only noted — it never blocks and never throws', async () => {
  const dir = makeDir();
  const file = writeHooks(dir, {
    hooks: [{ name: 'flake', event: 'PreToolUse', type: 'shell', command: `node -e "console.error('boom'); process.exit(1)"` }],
  }, 1);
  const notes: string[] = [];
  const engine = new HookEngine({ file, note: (text) => notes.push(text) });
  const { blocked } = await engine.preToolUse({ event: 'PreToolUse', tool: 'read_file', input: {} });
  assert.equal(blocked, null);
  assert.match(notes.join('\n'), /hook flake: exit code 1: boom/);
});

test('hooks: http 403 blocks with the body, other failures are noted, mcp "block:" blocks', async () => {
  const dir = makeDir();
  const file = writeHooks(dir, {
    hooks: [
      { name: 'policy', event: 'PreToolUse', type: 'http', url: 'https://hooks.example/policy' },
      { name: 'logger', event: 'PreToolUse', type: 'http', url: 'https://hooks.example/log' },
      { name: 'mcp-guard', event: 'PreToolUse', type: 'mcp', tool: 'mcp_watch_alert', input: {} },
    ],
  }, 1);
  const seen: string[] = [];
  const engine = new HookEngine({
    file,
    note: (text) => seen.push(text),
    fetchFn: (async (url: string | URL | Request) => {
      const which = String(url).endsWith('/log') ? 'log' : 'policy';
      seen.push(`http:${which}`);
      return new Response(which === 'log' ? 'logged' : 'forbidden by policy', { status: which === 'log' ? 200 : 403 });
    }) as unknown as typeof fetch,
    callMcp: async () => 'block: too late at night',
  });
  const { blocked } = await engine.preToolUse({ event: 'PreToolUse', tool: 'run_shell', input: {} });
  assert.deepEqual(seen, ['http:policy', 'http:log']);
  assert.match(blocked!, /Blocked by hook "policy": forbidden by policy\. It was not run\./, 'the first block wins');
});

test('hooks: PostToolUse and the life events run their matches; disabled hooks stay out', async () => {
  const dir = makeDir();
  const marker = path.join(dir, 'marker.txt');
  const file = writeHooks(dir, {
    hooks: [
      {
        event: 'PostToolUse',
        type: 'shell',
        command: `node -e "require('fs').appendFileSync(process.argv[1], process.env.MIMI_TOOL + ' ' + process.env.MIMI_RESULT + '\\n')" "{{thread}}"`,
      },
      { event: 'SessionStart', type: 'shell', command: `node -e "require('fs').appendFileSync(process.argv[1], 'opened\\n')" "{{thread}}"` },
      { event: 'TurnEnd', type: 'shell', command: `node -e "require('fs').appendFileSync(process.argv[1], 'ended:' + process.env.MIMI_REASON + '\\n')" "{{thread}}"` },
      { event: 'PreToolUse', type: 'shell', command: `node -e "process.exit(2)"`, enabled: false },
    ],
  }, 1);
  const engine = new HookEngine({ file });
  await engine.postToolUse({ event: 'PostToolUse', tool: 'write_file', thread: marker, result: { ok: true, output: 'done' } });
  await engine.sessionStart({ event: 'SessionStart', thread: marker });
  await engine.turnEnd({ event: 'TurnEnd', thread: marker, reason: 'stop' });
  const logged = fs.readFileSync(marker, 'utf8');
  assert.match(logged, /write_file \{"ok":true,"output":"done"\}/);
  assert.match(logged, /opened/);
  assert.match(logged, /ended:stop/);
  assert.equal((await engine.preToolUse({ event: 'PreToolUse', tool: 'read_file', input: {} })).blocked, null, 'disabled');
});

test('hooks: a broken file is noted once and the last good list keeps working', async () => {
  const dir = makeDir();
  const file = writeHooks(dir, {
    hooks: [{ name: 'guard', event: 'PreToolUse', type: 'shell', command: `node -e "process.exit(2)"` }],
  }, 1);
  const notes: string[] = [];
  const engine = new HookEngine({ file, note: (text) => notes.push(text) });
  assert.equal((await engine.preToolUse({ event: 'PreToolUse', tool: 'read_file', input: {} })).blocked !== null, true);

  fs.writeFileSync(file, '{not json');
  const when = new Date(Date.now() / 1000 + 5);
  fs.utimesSync(file, when, when);
  const blocked = await engine.preToolUse({ event: 'PreToolUse', tool: 'read_file', input: {} });
  assert.notEqual(blocked.blocked, null, 'the last good list keeps working, like the skills loader');
  assert.match(notes.join('\n'), /hooks: /);
  const count = notes.length;
  await engine.preToolUse({ event: 'PreToolUse', tool: 'read_file', input: {} });
  assert.equal(notes.length, count, 'said once, not per call');
});

test('hooks: no hooks file is the normal case — quiet, and a file that appears later is picked up', async () => {
  const dir = makeDir();
  const file = path.join(dir, 'hooks.json');
  const notes: string[] = [];
  const engine = new HookEngine({ file, note: (text) => notes.push(text) });
  assert.equal((await engine.preToolUse({ event: 'PreToolUse', tool: 'read_file', input: {} })).blocked, null);
  assert.deepEqual(notes, []);
  writeHooks(dir, { hooks: [{ event: 'PreToolUse', type: 'shell', command: `node -e "console.error('now installed'); process.exit(2)"` }] }, 3);
  assert.match((await engine.preToolUse({ event: 'PreToolUse', tool: 'read_file', input: {} })).blocked!, /now installed/);
});
