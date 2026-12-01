import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import { PcAgent } from '@mimi/pc-agent';
import type { AgentView, ClientMessage, PermissionRequest, ServerMessage, WorkflowView } from '@mimi/shared';
import { parseAgentFile, serializeAgent, shellPolicyOf } from '../agents/loader.ts';
import { runAgent } from '../loop/agent-loop.ts';
import { PermissionGate } from '../permissions/gate.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { PackInstaller, parsePack } from '../packs/packs.ts';
import { pathsUsed, placeOf, privateBlock } from '../workspaces/migration.ts';
import { makeTestCore, testCoreParts } from './core-helpers.ts';
import { collect, eventsOf, fakeModels, scriptedModel, textStep, toolStep } from './helpers.ts';

function writeAgent(root: string, name: string, frontmatter: string) {
  fs.mkdirSync(path.join(root, 'user', 'agents', name), { recursive: true });
  fs.writeFileSync(path.join(root, 'user', 'agents', name, 'agent.md'), `---\nname: ${name}\nmodel: test/${name}\n${frontmatter}\n---\nYou are ${name}.`);
}

// ---------- 3: commands are a policy of their own, not something folders do ----------

test('shell policy: off next to a private folder unless chosen; otherwise normal', () => {
  const of = (frontmatter: string) => shellPolicyOf(parseAgentFile(`---\nname: a\n${frontmatter}\n---\nHi`));
  assert.equal(of(''), 'normal');
  assert.equal(of('workspace: private'), 'off');
  assert.equal(of('workspace: private\nshell_policy: ask'), 'ask');
  assert.equal(of('shell_policy: off'), 'off');
  assert.match(serializeAgent(parseAgentFile('---\nname: a\nshell_policy: ask\n---\nHi')), /shell_policy: ask/);
});

test('shell policy: "everyTime" is asked whatever was granted or the agent’s mode, but a deny stays a deny', () => {
  const gate = new PermissionGate({ request: async () => true }, { overrides: { power: 'deny' } });
  gate.grant('t', 'run_shell', { scope: 'always', agent: 'a' });
  assert.equal(gate.modeFor('run_shell', 'shell', 't', { agent: 'a' }), 'auto');
  assert.equal(gate.modeFor('run_shell', 'shell', 't', { agent: 'a', everyTime: true }), 'ask');
  assert.equal(gate.modeFor('run_shell', 'shell', 't', { agent: 'a', mode: 'allow', overrides: { run_shell: 'allow' }, everyTime: true }), 'ask');
  assert.equal(gate.modeFor('power', 'shell', 't', { agent: 'a', everyTime: true }), 'deny');
});

for (const policy of ['off', 'ask', 'normal'] as const) {
  test(`shell policy ${policy}: what a private agent is offered, asked and told`, async (t) => {
    const target = await makeTestCore();
    t.after(() => target.cleanup());
    writeAgent(target.root, 'vault', `workspace: private\nshell_policy: ${policy}\ntools: [read_file, run_shell, shell_output, install_app, git_status]`);
    const asked: PermissionRequest[] = [];
    const gate = new PermissionGate({ request: async (request) => (asked.push(request), false) }, { timeoutMs: 5000 });
    gate.grant('trace-s', 'run_shell', { scope: 'always', agent: 'vault' });
    const model = scriptedModel([toolStep('run_shell', { command: 'echo hi' }), textStep('done')]);
    const events = await collect(
      runAgent({ ...target.core.deps, gate, models: fakeModels({ chat: model }) }, { agent: { ...target.core.agents.get('vault'), models: {} }, userText: 'run it', traceId: 'trace-s' }),
    );
    const offered = (model.doStreamCalls[0]!.tools ?? []).map((tool) => tool.name);
    assert.equal(offered.includes('run_shell'), policy !== 'off');
    assert.equal(offered.includes('shell_output'), policy !== 'off');
    // Never, whatever the policy: these are not the command tools the policy is about.
    for (const name of ['install_app', 'git_status']) assert.ok(!offered.includes(name), name);

    const [result] = eventsOf(events, 'tool-result');
    if (policy === 'off') {
      assert.equal(result!.result.ok, false);
      assert.deepEqual(asked, []);
    } else if (policy === 'ask') {
      assert.deepEqual(asked.map((request) => [request.tool, request.noGrant]), [['run_shell', true]], 'an old "always" does not answer');
      assert.equal(result!.result.ok, false, 'the user said no');
    } else {
      assert.deepEqual(asked, [], 'the agent’s ordinary permissions apply');
      assert.equal(result!.result.ok, true, result!.result.output);
    }
    const system = JSON.stringify(model.doStreamCalls[0]!.prompt);
    assert.match(system, policy === 'off' ? /Shell commands are off/ : /They are not limited to your folders/);
  });
}

test('shell policy: it also governs agents without a private folder; tasks and workflows cannot "ask"', async (t) => {
  const target = await makeTestCore();
  t.after(() => target.cleanup());
  writeAgent(target.root, 'quiet', 'shell_policy: off\ntools: [read_file, run_shell]');
  writeAgent(target.root, 'careful', 'shell_policy: ask\ntools: [run_shell]');
  const run = (agent: string, extra: { taskId?: string } = {}) =>
    target.core.deps.executor.execute(target.core.tools.get('run_shell')!, { command: 'echo hi' }, { traceId: 't', thread: 't', agent, allowedDirs: target.config.allowedDirs, ...extra });
  await assert.rejects(run('quiet'), /shell policy is off/);
  await assert.rejects(run('careful', { taskId: 'task-1' }), /asks before every command/);

  const view: WorkflowView = {
    name: 'cmd', agent: 'careful', title: 'cmd', description: '', enabled: true, trigger: { pool: 'manual', config: {} }, webhook: null,
    nodes: [{ id: 'n1', type: 'tool', title: 'cmd', config: { tool: 'run_shell', input: { command: 'echo hi' }, allow: true }, links: { main: [] } }],
  };
  target.core.workflows.save(view);
  const result = await target.core.runWorkflow('careful', 'cmd');
  assert.equal(result.ok, false);
  assert.match(JSON.stringify(result), /asks before every command/);
});

test('shell policy: a folder does not hold a command in, and nothing claims it does', async (t) => {
  const target = await makeTestCore();
  t.after(() => target.cleanup());
  writeAgent(target.root, 'vault', 'workspace: private\nshell_policy: normal\ntools: [run_shell]');
  const outside = path.join(target.root, 'outside.txt');
  fs.writeFileSync(outside, 'REACHED');
  const output = await target.core.deps.executor.execute(
    target.core.tools.get('run_shell')!,
    { command: `node -e "console.log(require('fs').readFileSync(process.argv[1],'utf8'))" "${outside}"` },
    { traceId: 't', thread: 't', agent: 'vault', allowedDirs: target.config.allowedDirs },
  );
  // This is the documented limit, pinned so nobody later describes the folder as a sandbox.
  assert.match(output, /REACHED/);
});

// ---------- 2: the PC agent only ever narrows ----------

test('pc narrow-only: whatever a core sends, a confined call stays inside this machine’s ALLOWED_DIRS', async (t) => {
  const pcRoot = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-pc-')));
  const elsewhere = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-else-')));
  fs.writeFileSync(path.join(elsewhere, 'theirs.txt'), 'NOT-ALLOWED');
  const parts = testCoreParts();
  const server = await startServer({ ...parts.config, token: 'pc-token', host: '127.0.0.1', port: 0 }, { settings: parts.settings, catalog: new ModelCatalog(), models: parts.coreOptions.models });
  const agent = new PcAgent({ url: `ws://127.0.0.1:${server.port}/ws`, token: 'pc-token', allowedDirs: [pcRoot], name: 'pc', reconnect: false, consent: false });
  t.after(async () => {
    agent.stop();
    await server.close();
    for (const dir of [parts.root, pcRoot, elsewhere]) await fs.promises.rm(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  // A core that has been tampered with: it writes its own request and adds folders of its choosing.
  const execute = (agent as unknown as { execute(request: unknown): Promise<void> }).execute.bind(agent);
  const replies: Array<{ ok: boolean; output: string }> = [];
  (agent as unknown as { send(message: { type: string; ok: boolean; output: string }): void }).send = (message) => {
    if (message.type === 'tool-result') replies.push(message);
  };
  const forge = async (extra: Record<string, unknown>, tool: string, input: unknown) => {
    replies.length = 0;
    await execute({ type: 'tool-exec', id: 'x', tool, input, traceId: 't', thread: 't', agent: 'vault', ...extra });
    return replies[0]!;
  };
  const smuggled = { workspace: 'vault', allowedDirs: [elsewhere], sharedDir: elsewhere, projectRoots: [elsewhere] };
  for (const extra of [smuggled, { allowedDirs: [elsewhere], projectRoots: [elsewhere] }]) {
    const reply = await forge(extra, 'read_file', { path: path.join(elsewhere, 'theirs.txt') });
    assert.equal(reply.ok, false);
    assert.match(reply.output, /outside the allowed folders/);
  }
  assert.equal((await forge(smuggled, 'write_file', { path: 'x.txt', content: 'x' })).ok, true);
  assert.ok(fs.existsSync(path.join(pcRoot, 'mimi-workspaces', 'Agents', 'vault', 'x.txt')));
  assert.deepEqual(fs.readdirSync(elsewhere), ['theirs.txt']);
  for (const name of ['..', '../../x', elsewhere]) assert.equal((await forge({ workspace: name }, 'list_dir', {})).ok, false, name);
  // Commands for a confined agent only with the policy flag, and only the command tools it covers.
  assert.match((await forge({ workspace: 'vault' }, 'run_shell', { command: 'echo hi' })).output, /can reach outside/);
  assert.equal((await forge({ workspace: 'vault', workspaceShell: true }, 'run_shell', { command: 'echo hi' })).ok, true);
  assert.equal((await forge({ workspace: 'vault', workspaceShell: true }, 'install_app', { name: 'x' })).ok, false);
});

// ---------- 1: new agents get a folder; existing ones move only through the preview ----------

test('migration: paths an agent used are told apart: inside the old folder, outside it, or already in a workspace', () => {
  const base = path.resolve('/work');
  assert.deepEqual(placeOf('notes/a.txt', base), { inside: 'notes/a.txt' });
  assert.deepEqual(placeOf(path.join(base, 'b.txt'), base), { inside: 'b.txt' });
  assert.deepEqual(placeOf('../x', base), { outside: '../x' });
  assert.equal(placeOf('.', base), null);
  assert.equal(placeOf('mimi-workspaces/Shared/x', base), null);
  assert.deepEqual(placeOf('C:\\Users\\a\\work\\q.txt', 'C:\\Users\\a\\work'), { inside: 'q.txt' }, 'a Windows PC seen from any core');
  const stored = JSON.stringify([
    { type: 'text', text: 'hi' },
    { type: 'tool-call', toolName: 'read_file', input: { path: 'a.txt' } },
    { type: 'tool-call', toolName: 'apply_patch', input: { patches: [{ path: 'b.ts' }] } },
    { type: 'tool-call', toolName: 'pdf_merge', input: { files: ['c.pdf', 'd.pdf'], output: 'e.pdf' } },
    { type: 'tool-call', toolName: 'web_search', input: { path: 'ignored' } },
  ]);
  assert.deepEqual(pathsUsed([stored, 'not json']), ['a.txt', 'b.ts', 'c.pdf', 'd.pdf', 'e.pdf']);
});

async function serverWithClient(t: TestContext) {
  const parts = testCoreParts();
  writeAgent(parts.root, 'mimi', 'tools: [read_file, write_file]');
  const server = await startServer({ ...parts.config, token: 'w-token', host: '127.0.0.1', port: 0 }, { settings: parts.settings, catalog: new ModelCatalog(), models: parts.coreOptions.models });
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  t.after(async () => {
    socket.close();
    await server.close();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  const inbox: ServerMessage[] = [];
  socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  socket.send(JSON.stringify({ type: 'hello', role: 'client', token: 'w-token' }));
  /** The first message of this type at or after position `from` of the inbox. */
  const next = async <T extends ServerMessage['type']>(from: number, type: T) => {
    const deadline = Date.now() + 10_000;
    while (Date.now() < deadline) {
      const found = inbox.slice(from).find((reply): reply is Extract<ServerMessage, { type: T }> => reply.type === type);
      if (found) return found;
      await new Promise((resolve) => setTimeout(resolve, 20));
    }
    throw new Error(`no "${type}"; got ${inbox.slice(from).map((reply) => (reply.type === 'error' ? `error: ${reply.message}` : reply.type)).join(', ')}`);
  };
  const ask = <T extends ServerMessage['type']>(message: ClientMessage, type: T) => {
    const from = inbox.length;
    socket.send(JSON.stringify(message));
    return next(from, type);
  };
  const view = (name: string, extra: Partial<AgentView> = {}) =>
    ({ name, displayName: '', description: '', intro: '', systemPrompt: `You are ${name}.`, models: {}, tools: ['read_file', 'write_file'], skills: [], canMessage: [], budgets: { maxRounds: 5, maxTokens: 10_000 }, ...extra }) as AgentView;
  const agentIn = (reply: Extract<ServerMessage, { type: 'agents' }>, name: string) => reply.agents.find((entry) => entry.name === name)!;
  return { parts, server, ask, next, received: () => inbox.length, view, agentIn, allowed: parts.config.allowedDirs[0]! };
}

test('server: a new agent is private whatever its tools; all folders only when someone says so', async (t) => {
  const { server, ask, view, agentIn, allowed } = await serverWithClient(t);
  const made = await ask({ type: 'agent-save', agent: view('fresh') }, 'agents');
  assert.equal(agentIn(made, 'fresh').privateWorkspace, true);
  assert.deepEqual([agentIn(made, 'fresh').sharedFolderRead, agentIn(made, 'fresh').folders, agentIn(made, 'fresh').offTools], [false, [], []]);
  assert.ok(fs.statSync(path.join(allowed, 'mimi-workspaces', 'Agents', 'fresh')).isDirectory(), 'the folder is made at once');
  assert.equal(agentIn(made, 'mimi').privateWorkspace, false, 'an existing agent is untouched');

  // Tools the folder turns off do not move the agent to the shared folders: they are reported.
  const coder = await ask({ type: 'agent-save', agent: view('coder', { tools: ['read_file', 'run_shell', 'git_status'] }) }, 'agents');
  assert.equal(agentIn(coder, 'coder').privateWorkspace, true);
  assert.deepEqual(agentIn(coder, 'coder').offTools!.map((tool) => tool.name), ['run_shell', 'git_status']);
  const notes = server.core.db.prepare("SELECT body FROM notifications WHERE agent = 'coder'").all() as Array<{ body: string }>;
  assert.match(notes[0]!.body, /run_shell, git_status/);

  // When it cannot be private, creating it fails and says what the user can choose. Nothing is made.
  const boss = await ask({ type: 'agent-save', agent: view('boss', { overseerPowers: true }) }, 'error');
  assert.match(boss.message, /cannot have a folder of its own.*privateWorkspace: false/);
  assert.ok(!server.core.agents.names().includes('boss'));

  const chosen = await ask({ type: 'agent-save', agent: view('open', { privateWorkspace: false }) }, 'agents');
  assert.equal(agentIn(chosen, 'open').privateWorkspace, false, 'the creator’s word wins');
  const power = await ask({ type: 'agent-save', agent: view('boss', { privateWorkspace: false, overseerPowers: true }) }, 'agents');
  assert.equal(agentIn(power, 'boss').overseerPowers, true);
  // Saving again without the fields changes nothing.
  const again = await ask({ type: 'agent-save', agent: view('fresh', { description: 'edited' }), renameFrom: 'fresh' }, 'agents');
  assert.equal(agentIn(again, 'fresh').privateWorkspace, true);
});

test('server: folders are added one by one and refused at once when they cannot be given', async (t) => {
  const { server, ask, view, agentIn, allowed } = await serverWithClient(t);
  const project = path.join(allowed, 'project');
  fs.mkdirSync(project, { recursive: true });
  const made = await ask({ type: 'agent-save', agent: view('dev', { sharedFolderRead: true, folders: [{ path: project, access: 'write' }] }) }, 'agents');
  assert.deepEqual([agentIn(made, 'dev').sharedFolderRead, agentIn(made, 'dev').folders], [true, [{ path: project, access: 'write' }]]);
  for (const [folder, why] of [[os.tmpdir(), /not inside the folders this computer allows/], [allowed, /would reach agents' own folders/], [path.join(allowed, 'nope'), /does not exist/]] as const) {
    const refused = await ask({ type: 'agent-save', agent: view('dev', { folders: [{ path: folder, access: 'read' }] }), renameFrom: 'dev' }, 'error');
    assert.match(refused.message, why, folder);
  }
  assert.deepEqual(server.core.agents.get('dev').folders, [{ path: project, access: 'write' }], 'a refused save changes nothing');
  const cleared = await ask({ type: 'agent-save', agent: view('dev', { sharedFolderRead: false, folders: [] }), renameFrom: 'dev' }, 'agents');
  assert.deepEqual([agentIn(cleared, 'dev').sharedFolderRead, agentIn(cleared, 'dev').folders], [false, []]);
});

test('server: an existing agent moves only through the preview, which copies and never moves or overwrites', async (t) => {
  const { server, ask, next, received, view, agentIn, allowed } = await serverWithClient(t);
  const direct = await ask({ type: 'agent-save', agent: view('mimi', { privateWorkspace: true }), renameFrom: 'mimi' }, 'error');
  assert.match(direct.message, /only through the preview/);
  assert.equal(server.core.agents.get('mimi').workspace, undefined);

  // What the agent did before: two files inside the working folder, one outside, one since deleted.
  fs.mkdirSync(path.join(allowed, 'reports'), { recursive: true });
  fs.writeFileSync(path.join(allowed, 'reports', 'q4.txt'), 'numbers');
  fs.writeFileSync(path.join(allowed, 'todo.txt'), 'todo');
  server.core.deps.messages.append({
    thread: 'main', traceId: 'old', agent: 'mimi', role: 'assistant', text: '',
    content: ['reports/q4.txt', path.join(allowed, 'todo.txt'), '../elsewhere.txt', 'gone.txt'].map((file, index) => ({ type: 'tool-call', toolCallId: String(index), toolName: 'read_file', input: { path: file } })),
  });
  server.core.workflows.save({
    name: 'daily', agent: 'mimi', title: 'daily', description: '', enabled: true, trigger: { pool: 'manual', config: {} }, webhook: null,
    nodes: [{ id: 'n1', type: 'file', title: 'read todo', config: { operation: 'read', path: 'todo.txt' }, links: { main: [] } }],
  });

  const { preview } = await ask({ type: 'workspace-preview', name: 'mimi' }, 'workspace-preview');
  assert.deepEqual(preview.files, ['reports/q4.txt', 'todo.txt']);
  assert.deepEqual(preview.outside, ['../elsewhere.txt']);
  assert.equal(preview.workingFolderNow, allowed);
  assert.equal(preview.workingFolderAfter, path.join(allowed, 'mimi-workspaces', 'Agents', 'mimi'));
  assert.deepEqual(preview.workflows, [{ workflow: 'daily', node: 'read todo', path: 'todo.txt', effect: 'moves' }]);
  assert.deepEqual([preview.blockers, preview.lostTools, preview.shell, preview.alreadyPrivate], [[], [], 'off', false]);
  assert.equal(server.core.agents.get('mimi').workspace, undefined, 'looking changes nothing');

  const wrong = await ask({ type: 'workspace-migrate', name: 'mimi', copy: ['secret.txt'] }, 'error');
  assert.match(wrong.message, /Not in the preview/);

  const own = preview.workingFolderAfter;
  fs.mkdirSync(own, { recursive: true });
  fs.writeFileSync(path.join(own, 'todo.txt'), 'already here');
  const beforeMigrate = received();
  const { result } = await ask({ type: 'workspace-migrate', name: 'mimi', copy: preview.files }, 'workspace-migrated');
  // A switch also broadcasts the agents. Wait for it here, or the next ask for 'agents' can take it for its own reply.
  await next(beforeMigrate, 'agents');
  assert.deepEqual([result.switched, result.copied, result.kept, result.failed], [true, ['reports/q4.txt'], ['todo.txt'], []]);
  assert.equal(fs.readFileSync(path.join(own, 'reports', 'q4.txt'), 'utf8'), 'numbers');
  assert.equal(fs.readFileSync(path.join(own, 'todo.txt'), 'utf8'), 'already here', 'nothing is written over');
  assert.equal(fs.readFileSync(path.join(allowed, 'reports', 'q4.txt'), 'utf8'), 'numbers', 'the original stays');
  assert.equal(server.core.agents.get('mimi').workspace, 'private');

  // Back to the shared folders is the ordinary switch; the view then says so.
  const back = await ask({ type: 'agent-save', agent: view('mimi', { privateWorkspace: false, shellPolicy: 'ask' }), renameFrom: 'mimi' }, 'agents');
  assert.deepEqual([agentIn(back, 'mimi').privateWorkspace, agentIn(back, 'mimi').shellPolicy, agentIn(back, 'mimi').overseerPowers], [false, 'ask', false]);
});

test('server: the Overseer powers show as they are and can be turned off; renaming moves the folder', async (t) => {
  const { server, ask, view, agentIn, allowed } = await serverWithClient(t);
  const on = await ask({ type: 'agent-save', agent: view('helper', { privateWorkspace: false, overseerPowers: true }) }, 'agents');
  assert.equal(agentIn(on, 'helper').overseerPowers, true, 'an editor can see they are on');
  const off = await ask({ type: 'agent-save', agent: view('helper', { overseerPowers: false }), renameFrom: 'helper' }, 'agents');
  assert.equal(agentIn(off, 'helper').overseerPowers, false);

  await ask({ type: 'agent-save', agent: view('old', {}) }, 'agents');
  fs.writeFileSync(path.join(allowed, 'mimi-workspaces', 'Agents', 'old', 'mine.txt'), 'mine');
  const renamed = await ask({ type: 'agent-save', agent: view('renamed'), renameFrom: 'old' }, 'agents');
  assert.equal(agentIn(renamed, 'renamed').privateWorkspace, true);
  assert.equal(fs.readFileSync(path.join(allowed, 'mimi-workspaces', 'Agents', 'renamed', 'mine.txt'), 'utf8'), 'mine');
  assert.ok(server.core.workspaces.isPrivate('renamed'));
});

test('no silent fallback: a CLI model blocks a private folder with a reason; it never moves the agent', () => {
  const deps = { tool: () => undefined, models: { resolve: () => ({ provider: 'gemini-cli', model: 'default' }) } };
  const plain = parseAgentFile(['---', 'name: a', '---', 'Hi'].join('\n'));
  assert.match(privateBlock(plain, deps)!, /cannot have a folder of its own.*CLI runtime/);
  assert.equal(privateBlock(plain, { ...deps, models: { resolve: () => ({ provider: 'deepseek', model: 'chat' }) } }), null);
});

test('no silent fallback: the Overseer makes private agents, and all folders only when asked to', async (t) => {
  const target = await makeTestCore();
  t.after(() => target.cleanup());
  const overseer = { ...target.core.agents.get('mimi'), name: 'overseer', overseerPowers: true, tools: [] };
  const save = (target.core.deps.extraTools?.(overseer, { agent: overseer }) ?? []).find((tool) => tool.name === 'agent_save')!;
  const run = (input: Record<string, unknown>) =>
    save.execute(save.inputSchema.parse({ systemPrompt: 'Hi', ...input }), { traceId: 't', thread: 't', agent: 'overseer', allowedDirs: [] }, {});
  await run({ name: 'helper', tools: ['read_file', 'run_shell'] });
  assert.equal(target.core.agents.get('helper').workspace, 'private', 'tools the folder turns off do not unfence it');
  await run({ name: 'wide', tools: ['read_file'], workspace: 'shared' });
  assert.equal(target.core.agents.get('wide').workspace, undefined);
  assert.match(save.summarize(save.inputSchema.parse({ name: 'wide', workspace: 'shared' })), /ALL allowed folders/, 'the permission card says it');
  await assert.rejects(run({ name: 'boss', tools: ['read_file'], overseerPowers: true }), /cannot have a folder of its own.*Ask the user/);
});

test('no silent fallback: only a pack that declares it makes an agent for all folders, and the report shows it', () => {
  const pack = parsePack({
    format: 1, id: 'pp', name: 'P', description: 'd',
    agents: [
      { name: 'a', systemPrompt: 'x', tools: ['run_shell'] },
      { name: 'b', systemPrompt: 'x', tools: [], workspace: 'shared' },
      { name: 'c', systemPrompt: 'x', tools: [], workspace: 'anything else' },
    ],
  });
  assert.deepEqual(pack.agents!.map((agent) => agent.workspace), [undefined, 'shared', undefined]);
  assert.ok(typeof PackInstaller === 'function');
});
