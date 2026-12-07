import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { RiskLevel } from '@mimi/shared';
import { PLAN_WRITE_TOOL, PermissionGate, type SessionMode, type ToolPermission } from '../permissions/gate.ts';
import { FakeBroker } from './helpers.ts';

const MODES: SessionMode[] = ['plan', 'manual', 'auto', 'build', 'bypass'];
const THREAD = 'code-thread';

/** A gate whose thread `code-thread` is a Code session in `mode`; any other thread is an ordinary chat. */
function gateIn(mode: SessionMode | undefined, settings: Record<string, ToolPermission> = {}) {
  return new PermissionGate(new FakeBroker(true), { overrides: settings, sessionMode: (thread) => (thread === THREAD ? mode : undefined) });
}

type Cell = 'auto' | 'ask' | 'deny';
/** One row per kind of call, one column per mode (plan, manual, auto, build, bypass). */
const TABLE: Array<{ tool: string; risk: RiskLevel; modes: [Cell, Cell, Cell, Cell, Cell] }> = [
  { tool: 'read_file', risk: 'read', modes: ['auto', 'auto', 'auto', 'auto', 'auto'] },
  { tool: 'write_file', risk: 'write', modes: ['deny', 'ask', 'auto', 'auto', 'auto'] },
  { tool: 'edit_file', risk: 'write', modes: ['deny', 'ask', 'auto', 'auto', 'auto'] },
  { tool: 'apply_patch', risk: 'write', modes: ['deny', 'ask', 'auto', 'auto', 'auto'] },
  { tool: 'git_commit', risk: 'write', modes: ['deny', 'ask', 'ask', 'auto', 'auto'] },
  { tool: 'run_shell', risk: 'shell', modes: ['deny', 'ask', 'ask', 'auto', 'auto'] },
  { tool: 'delete_path', risk: 'delete', modes: ['deny', 'ask', 'ask', 'auto', 'auto'] },
  { tool: 'web_fetch', risk: 'network', modes: ['deny', 'ask', 'ask', 'auto', 'auto'] },
  // The plan file is the one thing a plan session may write, and it is saved without a question in every mode.
  { tool: PLAN_WRITE_TOOL, risk: 'write', modes: ['auto', 'auto', 'auto', 'auto', 'auto'] },
  // Mail, money and vault secrets are confirmed every time, in every mode that lets them run at all.
  { tool: 'gmail_send', risk: 'network', modes: ['deny', 'ask', 'ask', 'ask', 'ask'] },
  { tool: 'browser_fill_secret', risk: 'write', modes: ['deny', 'ask', 'ask', 'ask', 'ask'] },
];

test('the five modes: what each one does with each kind of call', () => {
  for (const row of TABLE) {
    const got = MODES.map((mode) => gateIn(mode).modeFor(row.tool, row.risk, 'trace', { thread: THREAD, agent: 'code-1' }));
    assert.deepEqual(got, row.modes, `${row.tool} (${row.risk}) in plan, manual, auto, build, bypass`);
  }
});

test('a thread that is not a Code session is not affected, whatever the lookup says elsewhere', () => {
  const gate = gateIn('bypass');
  assert.equal(gate.modeFor('run_shell', 'shell', 'trace', { thread: 'chat-9', agent: 'mimi' }), 'ask');
  assert.equal(gate.modeFor('run_shell', 'shell', 'trace', { agent: 'mimi' }), 'ask', 'no thread at all');
  assert.equal(gateIn(undefined).modeFor('run_shell', 'shell', 'trace', { thread: THREAD }), 'ask', 'a session the store no longer has');
});

test('a tool the user denied stays denied in every mode, even for the plan file and read-only tools', () => {
  for (const mode of MODES) {
    const gate = gateIn(mode, { write_file: 'deny', read_file: 'deny', [PLAN_WRITE_TOOL]: 'deny' });
    for (const tool of ['write_file', 'read_file', PLAN_WRITE_TOOL]) {
      assert.equal(gate.modeFor(tool, tool === 'read_file' ? 'read' : 'write', 'trace', { thread: THREAD }), 'deny', `${mode}: ${tool} (settings)`);
    }
    assert.equal(gateIn(mode).modeFor('run_shell', 'shell', 'trace', { thread: THREAD, overrides: { run_shell: 'deny' } }), 'deny', `${mode}: agent deny`);
  }
});

test('a rule of the user that says "ask" holds in auto and build, and bypass is the mode that skips it', () => {
  const ask = { run_shell: 'ask', write_file: 'ask' } as const;
  const modes = (settings: Record<string, ToolPermission>, overrides?: Record<string, ToolPermission>) =>
    MODES.map((mode) => [gateIn(mode, settings).modeFor('run_shell', 'shell', 'trace', { thread: THREAD, ...(overrides ? { overrides } : {}) }), gateIn(mode, settings).modeFor('write_file', 'write', 'trace', { thread: THREAD, ...(overrides ? { overrides } : {}) })]);
  assert.deepEqual(modes(ask), [['deny', 'deny'], ['ask', 'ask'], ['ask', 'ask'], ['ask', 'ask'], ['auto', 'auto']]);
  // The same rule set on the session's own agent.
  assert.deepEqual(modes({}, { run_shell: 'ask', write_file: 'ask' }), [['deny', 'deny'], ['ask', 'ask'], ['ask', 'ask'], ['ask', 'ask'], ['auto', 'auto']]);
});

test('an "allow" rule or a grant never lets a plan session change anything', () => {
  const gate = gateIn('plan', { write_file: 'allow' });
  assert.equal(gate.modeFor('write_file', 'write', 'trace', { thread: THREAD }), 'deny');
  assert.equal(gate.modeFor('run_shell', 'shell', 'trace', { thread: THREAD, overrides: { run_shell: 'allow' } }), 'deny');
  gate.grant('trace', 'run_shell', { scope: 'always', agent: 'code-1' });
  gate.grant('trace', 'write_file', { scope: 'session', thread: THREAD, agent: 'code-1' });
  assert.equal(gate.modeFor('run_shell', 'shell', 'trace', { thread: THREAD, agent: 'code-1' }), 'deny');
  assert.equal(gate.modeFor('write_file', 'write', 'trace', { thread: THREAD, agent: 'code-1' }), 'deny');
});

test('grants still cover a manual session, and a call the user must confirm each time asks in every mode', () => {
  const gate = gateIn('manual');
  assert.equal(gate.modeFor('run_shell', 'shell', 'trace', { thread: THREAD, agent: 'code-1' }), 'ask');
  gate.grant('trace', 'run_shell', { scope: 'session', thread: THREAD, agent: 'code-1' });
  assert.equal(gate.modeFor('run_shell', 'shell', 'trace', { thread: THREAD, agent: 'code-1' }), 'auto');
  for (const mode of MODES.filter((m) => m !== 'plan')) {
    assert.equal(gateIn(mode).modeFor('run_shell', 'shell', 'trace', { thread: THREAD, everyTime: true }), 'ask', `${mode}: everyTime`);
  }
  assert.equal(gateIn('plan').modeFor('run_shell', 'shell', 'trace', { thread: THREAD, everyTime: true }), 'deny');
});

test('decide() follows the mode: plan refuses without asking, bypass runs without asking, manual asks', async () => {
  const ask = (gate: PermissionGate, tool: string, risk: RiskLevel) =>
    gate.decide(gate.createRequest({ traceId: 'trace', thread: THREAD, agent: 'code-1', tool, risk, input: {}, summary: 'x' }));
  for (const [mode, expected, asked] of [
    ['plan', { allow: false, reason: 'denied' }, 0],
    ['manual', { allow: true, via: 'user' }, 1],
    ['bypass', { allow: true, via: 'auto' }, 0],
  ] as const) {
    const broker = new FakeBroker(true);
    const gate = new PermissionGate(broker, { sessionMode: () => mode });
    assert.deepEqual(await ask(gate, 'run_shell', 'shell'), expected, mode);
    assert.equal(broker.requests.length, asked, `${mode}: questions asked`);
  }
});

test('through the real loop: the mode of the session that owns the thread decides, with no agent file involved', async () => {
  const { runAgent } = await import('../loop/agent-loop.ts');
  const { buildCodeSessionAgent } = await import('../chat/code-session-agent.ts');
  const { collect, eventsOf, scriptedModel, textStep, toolStep } = await import('./helpers.ts');
  const { makeTestCore } = await import('./core-helpers.ts');

  const outcomes: Record<string, { asked: number; ran: boolean }> = {};
  for (const mode of MODES) {
    const model = scriptedModel([toolStep('write_memory', { path: 'people/somchai', description: 'x', content: 'likes tea' }), textStep('done')]);
    const testCore = await makeTestCore({ models: { mimi: model } });
    try {
      const { core } = testCore;
      const session = core.codeSessions.create({ folder: testCore.config.allowedDirs[0]!, mode, model: 'test/mimi' });
      // A tool of the core stands in for a tool that changes things: the point is the gate, not the tool.
      const agent = { ...buildCodeSessionAgent(session), tools: ['read_memory', 'write_memory'], permissions: undefined, permissionMode: 'ask' as const };
      const events = await collect(runAgent(core.deps, { agent, userText: 'remember it', thread: session.thread }));
      const result = eventsOf(events, 'tool-result').find((event) => event.result.name === 'write_memory');
      outcomes[mode] = { asked: eventsOf(events, 'permission-request').length, ran: result?.result.ok === true };
    } finally {
      await testCore.cleanup();
    }
  }
  assert.deepEqual(outcomes, {
    plan: { asked: 0, ran: false },
    manual: { asked: 1, ran: true },
    auto: { asked: 1, ran: true },
    build: { asked: 0, ran: true },
    bypass: { asked: 0, ran: true },
  });
});
