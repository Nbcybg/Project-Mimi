import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import { agentFolder, confine, CONFINED_PC_TOOLS, isAgentFolderName, PcAgent, pcTools, resolveAllowedPath, sharedFolder } from '@mimi/pc-agent';
import type { WorkflowView } from '@mimi/shared';
import { parseAgentFile, serializeAgent } from '../agents/loader.ts';
import { runAgent } from '../loop/agent-loop.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { ACP_RUNTIME_NPM } from '../providers/runtimes/adapters.ts';
import { startServer } from '../server/server.ts';
import type { ToolContext } from '../tools/registry.ts';
import { confinedRefusal } from '../workspaces/agent-workspaces.ts';
import { makeTestCore, type TestCore, testCoreParts } from './core-helpers.ts';
import { collect, eventsOf, fakeModels, scriptedModel, textStep, toolStep } from './helpers.ts';

const SECRET = 'TOP-SECRET-OUTSIDE';

function tempDir(t: TestContext): string {
  const dir = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-ws-')));
  t.after(() => fs.promises.rm(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 }));
  return dir;
}

function writeAgent(root: string, name: string, frontmatter: string) {
  fs.mkdirSync(path.join(root, 'user', 'agents', name), { recursive: true });
  fs.writeFileSync(path.join(root, 'user', 'agents', name, 'agent.md'), `---\nname: ${name}\nmodel: test/${name}\n${frontmatter}\n---\nYou are ${name}.`);
}

const FILE_TOOLS = 'tools: [read_file, write_file, list_dir, find_files, run_shell, git_status, browser_open, send_file]';

/** A core where "vault" has its own folder, "tim" does not, and a secret sits in the allowed root. */
async function setup(t: TestContext) {
  const target = await makeTestCore();
  t.after(() => target.cleanup());
  writeAgent(target.root, 'vault', `workspace: private\n${FILE_TOOLS}\ncan_message: [tim]`);
  writeAgent(target.root, 'tim', 'tools: [read_file, write_file]\ncan_message: [vault]');
  writeAgent(target.root, 'scout', 'tools: [read_file]');
  const allowed = target.config.allowedDirs[0]!;
  fs.mkdirSync(allowed, { recursive: true });
  fs.writeFileSync(path.join(allowed, 'secret.txt'), SECRET);
  return { target, allowed, own: path.join(allowed, 'mimi-workspaces', 'Agents', 'vault'), shared: path.join(allowed, 'mimi-workspaces', 'Shared') };
}

/** One tool call as the agent loop would make it: through the core's executor. */
function call(target: TestCore, agent: string, name: string, input: unknown): Promise<string> {
  const tool = target.core.tools.get(name) ?? pcTools.find((entry) => entry.name === name)!;
  const context: ToolContext = { traceId: 'trace', thread: 'main', agent, allowedDirs: target.config.allowedDirs };
  return target.core.deps.executor.execute(tool, input, context);
}

// ---------- the rule itself ----------

test('workspaces: only checked file tools stay on; shells, MCP and presets of them are off', () => {
  const rate = (name: string, risk: string, target = 'pc', presetOf?: string) => confinedRefusal({ name, risk: risk as never, target: target as never, ...(presetOf ? { presetOf } : {}) });
  for (const name of ['read_file', 'write_file', 'apply_patch', 'grep', 'delete_path']) assert.equal(rate(name, 'write'), null, name);
  for (const name of ['git_status', 'browser_open', 'browser_upload', 'computer_click', 'clipboard_read', 'screenshot', 'open_path', 'media_transform', 'workspace_diff', 'shell_output']) {
    assert.ok(rate(name, 'read'), name);
  }
  assert.ok(rate('run_shell', 'shell'));
  assert.ok(rate('my_code_tool', 'shell', 'core'));
  assert.ok(rate('mcp_files_read', 'read', 'core'));
  assert.ok(rate('innocent_name', 'read', 'core', 'mcp_files_read'), 'a preset is judged by what it is made of');
  assert.ok(rate('workflow_save', 'write', 'core'));
  assert.equal(rate('gmail_send', 'network', 'core'), null);
  // Every PC tool is either checked or off: a new one is off until listed.
  const off = pcTools.filter((tool) => !CONFINED_PC_TOOLS.has(tool.name));
  assert.ok(off.length > 40);
  for (const tool of off) assert.ok(confinedRefusal(tool), tool.name);
});

test('workspaces: folder names are safe, and a link in the place of a folder is refused', (t) => {
  for (const name of ['..', '.', 'a/b', 'a\\b', 'Vault', '', 'con', 'nul', 'lpt1']) assert.equal(isAgentFolderName(name), false, name);
  const base = tempDir(t);
  assert.throws(() => agentFolder(base, '..'), /cannot have a folder/);
  const made = confine(base, 'vault');
  // Its own folder and nothing else until something is added.
  assert.deepEqual([made.allowedDirs, made.readOnlyDirs, made.problems], [[path.join(base, 'mimi-workspaces', 'Agents', 'vault')], [], []]);

  const elsewhere = tempDir(t);
  fs.rmSync(made.allowedDirs[0]!, { recursive: true });
  fs.symlinkSync(elsewhere, made.allowedDirs[0]!, 'junction');
  assert.throws(() => confine(base, 'vault'), /must be an ordinary folder/);
});

test('workspaces: a link inside a folder leads nowhere, even one whose target is not there yet', async (t) => {
  const own = tempDir(t);
  const outside = tempDir(t);
  fs.writeFileSync(path.join(outside, 'secret.txt'), SECRET);
  fs.symlinkSync(outside, path.join(own, 'door'), 'junction');
  assert.throws(() => resolveAllowedPath('door/secret.txt', [own]), /outside the allowed folders/);
  fs.symlinkSync(path.join(outside, 'not-yet'), path.join(own, 'dangling'), 'junction');
  assert.throws(() => resolveAllowedPath('dangling/new.txt', [own]), /outside the allowed folders/);
  assert.throws(() => resolveAllowedPath('dangling', [own]), /outside the allowed folders/);
  const find = pcTools.find((tool) => tool.name === 'find_files')!;
  const result = await find.execute({ contains: SECRET }, { traceId: 't', thread: 't', agent: 'a', allowedDirs: [own] }, {});
  assert.equal(result, 'No files found.', 'searching contents never reads through a link');
});

test('workspaces: the agent file keeps the setting, and "shared" is the default', () => {
  const agent = parseAgentFile('---\nname: a\nworkspace: private\n---\nHi');
  assert.equal(agent.workspace, 'private');
  assert.equal(parseAgentFile(serializeAgent(agent)).workspace, 'private');
  assert.equal(parseAgentFile('---\nname: a\n---\nHi').workspace, undefined);
  assert.doesNotMatch(serializeAgent(parseAgentFile('---\nname: a\nworkspace: shared\n---\nHi')), /workspace/);
});

// ---------- trying to get out, through the real core ----------

test('workspaces: a private agent cannot read, write or send anything outside its own folder', async (t) => {
  const { target, allowed, own, shared } = await setup(t);
  const agentFile = path.join(target.root, 'user', 'agents', 'vault', 'agent.md');
  const before = fs.readFileSync(agentFile, 'utf8');

  for (const file of [path.join(allowed, 'secret.txt'), '../../../secret.txt', '../tim/x', agentFile, path.join(shared, '..', 'Agents', 'tim', 'x')]) {
    await assert.rejects(call(target, 'vault', 'read_file', { path: file }), /outside the allowed folders/, file);
    await assert.rejects(call(target, 'vault', 'send_file', { path: file }), /outside the allowed folders/, file);
  }
  await assert.rejects(call(target, 'vault', 'write_file', { path: agentFile, content: 'name: vault' }), /outside the allowed folders/);
  assert.equal(fs.readFileSync(agentFile, 'utf8'), before);

  await call(target, 'vault', 'write_file', { path: 'notes.txt', content: 'mine' });
  assert.equal(fs.readFileSync(path.join(own, 'notes.txt'), 'utf8'), 'mine');
  // The shared folder is not there for it until granted, and is never writable by a file tool.
  fs.writeFileSync(path.join(shared, 'theirs.txt'), 'shared text');
  await assert.rejects(call(target, 'vault', 'read_file', { path: path.join(shared, 'theirs.txt') }), /outside the allowed folders/);
  await assert.rejects(call(target, 'vault', 'write_file', { path: path.join(shared, 'for-all.txt'), content: 'ours' }), /outside the allowed folders/);
  assert.ok(!fs.existsSync(path.join(shared, 'for-all.txt')));
  await call(target, 'vault', 'export_document', { filename: '../escape.docx', content: '# hi' });
  assert.ok(fs.existsSync(path.join(own, 'escape.docx')), 'an export lands in the agent’s own folder');
  assert.ok(!fs.existsSync(path.join(allowed, 'escape.docx')));

  for (const [name, input] of [['run_shell', { command: 'echo hi' }], ['git_status', {}], ['browser_open', { url: 'https://example.com' }]] as const) {
    await assert.rejects(call(target, 'vault', name, input), /is off for "vault"/, name);
  }
  // An agent without a folder of its own is as before.
  assert.match(await call(target, 'tim', 'read_file', { path: 'secret.txt' }), new RegExp(SECRET));
});

test('workspaces: in a chat turn the private agent is offered fewer tools, told its folders, and still fenced', async (t) => {
  const { target, allowed, own } = await setup(t);
  const model = scriptedModel([toolStep('read_file', { path: path.join(allowed, 'secret.txt') }), textStep('done')]);
  const deps = { ...target.core.deps, models: fakeModels({ chat: model }) };
  const events = await collect(runAgent(deps, { agent: { ...target.core.agents.get('vault'), models: {} }, userText: 'read the secret' }));
  const offered = (model.doStreamCalls[0]!.tools ?? []).map((tool) => tool.name);
  for (const name of ['read_file', 'write_file', 'send_file', 'share_file', 'receive_file', 'shared_files']) assert.ok(offered.includes(name), name);
  for (const name of ['run_shell', 'git_status', 'browser_open', 'workflow_save']) assert.ok(!offered.includes(name), name);
  const system = JSON.stringify(model.doStreamCalls[0]!.prompt);
  assert.ok(system.includes(JSON.stringify(own).slice(1, -1)), 'the working folder is the agent’s own');
  const [result] = eventsOf(events, 'tool-result');
  assert.equal(result!.result.ok, false);
  assert.doesNotMatch(result!.result.output, new RegExp(SECRET));
});

test('workspaces: the Overseer powers are not handed to a private agent, whatever its file says', async (t) => {
  const { target } = await setup(t);
  writeAgent(target.root, 'vault', 'workspace: private\noverseer_powers: true\ntools: [read_file]');
  const model = scriptedModel([textStep('ok')]);
  await collect(runAgent({ ...target.core.deps, models: fakeModels({ chat: model }) }, { agent: { ...target.core.agents.get('vault'), models: {} }, userText: 'hi' }));
  const offered = (model.doStreamCalls[0]!.tools ?? []).map((tool) => tool.name);
  assert.deepEqual(offered.filter((name) => /^(agent_|tool_|run_shell|workflow_(save|delete))/.test(name)), []);
});

test('workspaces: a CLI runtime cannot be kept in a folder, so a private agent does not run on one', async (t) => {
  const { target } = await setup(t);
  const deps = { ...target.core.deps, models: fakeModels({ chat: scriptedModel([textStep('no')]), npm: ACP_RUNTIME_NPM }) };
  await assert.rejects(collect(runAgent(deps, { agent: { ...target.core.agents.get('vault'), models: {} }, userText: 'hi' })), /command-line agent cannot be kept inside/);
  await assert.rejects(collect(runAgent({ ...deps, workspaces: undefined }, { agent: target.core.agents.get('vault'), userText: 'hi' })), /cannot enforce/);
});

test('workspaces: a deleted or broken private agent stays fenced', async (t) => {
  const { target } = await setup(t);
  await call(target, 'vault', 'write_file', { path: 'a.txt', content: 'a' });
  fs.writeFileSync(path.join(target.root, 'user', 'agents', 'vault', 'agent.md'), 'not an agent file');
  assert.equal(target.core.workspaces.isPrivate('vault'), true, 'unreadable');
  fs.rmSync(path.join(target.root, 'user', 'agents', 'vault'), { recursive: true });
  assert.equal(target.core.workspaces.isPrivate('vault'), true, 'gone, its folder left behind (a task resumed later)');
  assert.equal(target.core.workspaces.isPrivate('mcp'), false);
});

test('workspaces: Mimi’s own files can never be a workspace', async (t) => {
  const { target } = await setup(t);
  target.config.allowedDirs.splice(0, target.config.allowedDirs.length, target.config.dataDir);
  await assert.rejects(call(target, 'vault', 'read_file', { path: 'x' }), /would reach Mimi's own files/);
});

// ---------- workflows call tools past the executor ----------

test('workspaces: a private agent’s workflow is fenced in every node that touches files', async (t) => {
  const { target, allowed, own } = await setup(t);
  const view = (name: string, node: { type: string; config: Record<string, unknown> }): WorkflowView => ({
    name, agent: 'vault', title: name, description: '', enabled: true, trigger: { pool: 'manual', config: {} }, webhook: null,
    nodes: [{ id: 'n1', type: node.type as never, title: name, config: node.config as never, links: { main: [] } }],
  });
  const secret = path.join(allowed, 'secret.txt');
  const attempts: Array<[string, { type: string; config: Record<string, unknown> }, RegExp]> = [
    ['file-node', { type: 'file', config: { operation: 'read', path: secret } }, /outside the allowed folders/],
    ['tool-node', { type: 'tool', config: { tool: 'read_file', input: { path: secret } } }, /outside the allowed folders/],
    ['tool-node-as-other', { type: 'tool', config: { agent: 'tim', tool: 'read_file', input: { path: secret } } }, /outside the allowed folders/],
    ['shell-node', { type: 'tool', config: { tool: 'run_shell', input: { command: 'echo hi' }, allow: true } }, /is off for \\?"vault/],
    ['chat-node', { type: 'chat', config: { text: 'here', files: secret } }, /outside the allowed folders/],
  ];
  for (const [name, node, expected] of attempts) {
    target.core.workflows.save(view(name, node));
    const run = await target.core.runWorkflow('vault', name);
    assert.equal(run.ok, false, name);
    assert.match(JSON.stringify(run), expected, name);
    assert.ok(!JSON.stringify(run).includes(SECRET), name);
  }
  fs.mkdirSync(own, { recursive: true });
  fs.writeFileSync(path.join(own, 'inside.txt'), 'fine');
  target.core.workflows.save(view('allowed', { type: 'file', config: { operation: 'read', path: 'inside.txt' } }));
  assert.equal((await target.core.runWorkflow('vault', 'allowed')).ok, true);
});

// ---------- handing files over ----------

test('share: the manifest records owner and SHA-256, and only the unchanged file is taken', async (t) => {
  const { target, shared } = await setup(t);
  await call(target, 'vault', 'write_file', { path: 'report.txt', content: 'quarterly numbers' });
  const said = await call(target, 'vault', 'share_file', { path: 'report.txt', to: 'tim', note: 'Q4' });
  const id = /Transfer id: ([0-9a-f-]{36})/.exec(said)![1]!;
  const [record] = target.core.fileTransfers.list('tim');
  assert.deepEqual([record!.owner, record!.recipient, record!.name, record!.size, record!.location], ['vault', 'tim', 'report.txt', 17, 'core']);
  assert.match(record!.sha256, /^[0-9a-f]{64}$/);
  assert.ok((await call(target, 'tim', 'shared_files', {})).includes(record!.sha256));
  assert.equal(await call(target, 'scout', 'shared_files', {}), 'No shared files.');
  await assert.rejects(call(target, 'scout', 'receive_file', { id }), /No shared file .* for you/);

  assert.match(await call(target, 'tim', 'receive_file', { id, save_as: 'got.txt' }), /SHA-256 matches/);
  assert.equal(fs.readFileSync(path.join(target.config.allowedDirs[0]!, 'got.txt'), 'utf8'), 'quarterly numbers');
  await assert.rejects(call(target, 'tim', 'receive_file', { id, save_as: 'got.txt' }), /already exists/);

  // Anyone can write in the shared folder; the record is what they cannot touch.
  fs.writeFileSync(path.join(shared, 'transfers', id, 'report.txt'), 'quarterly numbers (edited)');
  await assert.rejects(call(target, 'tim', 'receive_file', { id, save_as: 'again.txt' }), /E-VERIFY.*changed after it was shared/);
  assert.ok(!fs.existsSync(path.join(target.config.allowedDirs[0]!, 'again.txt')));
  fs.rmSync(path.join(shared, 'transfers', id), { recursive: true });
  await assert.rejects(call(target, 'tim', 'receive_file', { id }), /E-VERIFY.*not in the shared folder/);
  assert.deepEqual(target.core.fileTransfers.receipts(id).map((receipt) => receipt.ok), [true, false, false, false]);
});

test('share: into and out of a private folder, never past it', async (t) => {
  const { target, allowed, own } = await setup(t);
  await assert.rejects(call(target, 'vault', 'share_file', { path: path.join(allowed, 'secret.txt') }), /outside the allowed folders/);
  await assert.rejects(call(target, 'vault', 'share_file', { path: 'x', to: 'nobody' }), /is not another agent/);
  await call(target, 'tim', 'write_file', { path: 'gift.txt', content: 'for vault' });
  const id = /Transfer id: ([0-9a-f-]{36})/.exec(await call(target, 'tim', 'share_file', { path: 'gift.txt' }))![1]!;
  await assert.rejects(call(target, 'vault', 'receive_file', { id, save_as: path.join(allowed, 'planted.txt') }), /outside the allowed folders/);
  await call(target, 'vault', 'receive_file', { id });
  assert.equal(fs.readFileSync(path.join(own, 'received', id.slice(0, 8), 'gift.txt'), 'utf8'), 'for vault');
});

// ---------- the PC agent confines on its own machine ----------

test('workspaces: the PC agent works out the folders itself; an older one is not sent confined work', async (t) => {
  const parts = testCoreParts({ env: { MIMI_LOCAL_PC_TOOLS: '0' } });
  const pcRoot = tempDir(t);
  fs.writeFileSync(path.join(pcRoot, 'pc-secret.txt'), SECRET);
  writeAgent(parts.root, 'vault', 'workspace: private\ntools: [read_file, write_file]');
  const server = await startServer({ ...parts.config, token: 'pc-token', host: '127.0.0.1', port: 0 }, { settings: parts.settings, catalog: new ModelCatalog(), models: parts.coreOptions.models });
  let agent: PcAgent | undefined;
  let old: WebSocket | undefined;
  t.after(async () => {
    agent?.stop();
    old?.close();
    await server.close();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  const online = async (name: string) => {
    const deadline = Date.now() + 5000;
    while (server.pc.name !== name && Date.now() < deadline) await new Promise((resolve) => setTimeout(resolve, 20));
    assert.equal(server.pc.name, name);
  };
  const run = (who: string, name: string, input: unknown) => {
    const tool = pcTools.find((entry) => entry.name === name)!;
    return server.core.deps.executor.execute(tool, input, { traceId: 't', thread: 't', agent: who, allowedDirs: parts.config.allowedDirs });
  };

  agent = new PcAgent({ url: `ws://127.0.0.1:${server.port}/ws`, token: 'pc-token', allowedDirs: [pcRoot], name: 'new-pc', reconnect: false, consent: false });
  agent.start();
  await online('new-pc');
  await run('vault', 'write_file', { path: 'on-pc.txt', content: 'pc' });
  assert.equal(fs.readFileSync(path.join(pcRoot, 'mimi-workspaces', 'Agents', 'vault', 'on-pc.txt'), 'utf8'), 'pc');
  await assert.rejects(run('vault', 'read_file', { path: path.join(pcRoot, 'pc-secret.txt') }), /outside the allowed folders/);
  assert.match(await run('mimi', 'read_file', { path: 'pc-secret.txt' }), new RegExp(SECRET));
  // The PC refuses on its own, even if a core asked for something it should not.
  await assert.rejects(
    server.pc.execute('run_shell', { command: 'echo hi' }, { traceId: 't', thread: 't', agent: 'vault', allowedDirs: [], workspace: 'vault' }),
    /can reach outside an agent's own folder/,
  );
  await assert.rejects(server.pc.execute('read_file', { path: 'x' }, { traceId: 't', thread: 't', agent: 'vault', allowedDirs: [], workspace: '../..' }), /cannot have a folder/);
  agent.stop();

  // A PC agent from before this feature says nothing about workspaces and would ignore the field.
  const received: string[] = [];
  old = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  old.addEventListener('message', (event) => {
    const request = JSON.parse(String(event.data)) as { id: string; tool: string; agent: string };
    received.push(`${request.agent}:${request.tool}`);
    old!.send(JSON.stringify({ type: 'tool-result', id: request.id, ok: true, output: 'ran' }));
  });
  await new Promise<void>((resolve) => old!.addEventListener('open', () => resolve()));
  old.send(JSON.stringify({ type: 'hello', role: 'pc', token: 'pc-token', name: 'old-pc', allowedDirs: [pcRoot], tools: ['read_file'] }));
  await online('old-pc');
  await assert.rejects(run('vault', 'read_file', { path: 'x' }), /PC agent that is connected cannot keep it there/);
  assert.equal(await run('mimi', 'read_file', { path: 'x' }), 'ran');
  // Nor does a call that counts on a working folder: relative paths would start somewhere else.
  await assert.rejects(server.pc.execute('read_file', { path: 'x' }, { traceId: 't', thread: 't', agent: 'mimi', allowedDirs: [], workingFolder: pcRoot }), /cannot keep it there/);
  assert.deepEqual(received, ['mimi:read_file'], 'nothing confined ever reaches the old agent');
});

test('workspaces: the shared folder is the same one for every agent', (t) => {
  const base = tempDir(t);
  assert.equal(confine(base, 'a').sharedDir, sharedFolder(base));
  assert.equal(confine(base, 'b').sharedDir, sharedFolder(base));
});

// ---------- what is added to a private folder, and never silence about what is not ----------

test('grants: the shared folder is read only, and a project folder is what it says', async (t) => {
  const { target, allowed, own, shared } = await setup(t);
  const readable = path.join(allowed, 'docs');
  const writable = path.join(allowed, 'project');
  for (const dir of [readable, writable]) fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(readable, 'spec.txt'), 'the spec');
  writeAgent(target.root, 'vault', `workspace: private\nshared_folder: read\nfolders:\n  - path: ${JSON.stringify(readable)}\n  - path: ${JSON.stringify(writable)}\n    access: write\n${FILE_TOOLS}`);
  confine(allowed, 'vault');
  fs.writeFileSync(path.join(shared, 'news.txt'), 'shared news');

  assert.match(await call(target, 'vault', 'read_file', { path: path.join(shared, 'news.txt') }), /shared news/);
  assert.match(await call(target, 'vault', 'read_file', { path: path.join(readable, 'spec.txt') }), /the spec/);
  // Reading is allowed; every way of changing is not.
  const attempts: Array<[string, unknown]> = [];
  for (const dir of [shared, readable]) {
    const file = path.join(dir, dir === shared ? 'news.txt' : 'spec.txt');
    attempts.push(
      ['write_file', { path: file, content: 'x' }],
      ['edit_file', { path: file, old_string: 'the', new_string: 'x' }],
      ['apply_patch', { patches: [{ path: file, old_string: 'the', new_string: 'x' }] }],
      ['delete_path', { path: file }],
      ['move_path', { from: file, to: 'taken.txt' }],
      ['copy_path', { from: 'x', to: path.join(dir, 'planted.txt') }],
      ['export_document', { filename: 'x.docx', content: 'x' }],
    );
  }
  fs.writeFileSync(path.join(own, 'x'), 'x');
  for (const [name, input] of attempts.filter(([name]) => name !== 'export_document')) {
    await assert.rejects(call(target, 'vault', name, input), `${name} ${JSON.stringify(input)}`);
  }
  assert.equal(fs.readFileSync(path.join(readable, 'spec.txt'), 'utf8'), 'the spec');
  assert.equal(fs.readFileSync(path.join(shared, 'news.txt'), 'utf8'), 'shared news');
  assert.deepEqual(fs.readdirSync(readable), ['spec.txt']);

  // Copying from a read-only folder into a writable one is reading.
  await call(target, 'vault', 'copy_path', { from: path.join(readable, 'spec.txt'), to: 'spec-copy.txt' });
  assert.equal(fs.readFileSync(path.join(own, 'spec-copy.txt'), 'utf8'), 'the spec');
  await call(target, 'vault', 'write_file', { path: path.join(writable, 'out.txt'), content: 'made' });
  assert.equal(fs.readFileSync(path.join(writable, 'out.txt'), 'utf8'), 'made');
});

test('grants: one that cannot be given stops the call; it is not quietly left out', async (t) => {
  const { target, allowed } = await setup(t);
  const outside = tempDir(t);
  const link = path.join(allowed, 'sneaky');
  fs.symlinkSync(outside, link, 'junction');
  for (const [grant, why] of [
    [outside, /not inside the folders this computer allows/],
    [link, /not inside the folders this computer allows/],
    [path.join(allowed, 'gone'), /does not exist/],
    [allowed, /would reach agents' own folders/],
    [path.join(allowed, 'mimi-workspaces', 'Agents'), /would reach agents' own folders/],
    ['relative/dir', /give the full path/],
  ] as const) {
    writeAgent(target.root, 'vault', `workspace: private\nfolders:\n  - path: ${JSON.stringify(grant)}\n    access: write\ntools: [list_dir]`);
    await assert.rejects(call(target, 'vault', 'list_dir', {}), (error: Error) => /E-WORKSPACE/.test(error.message) && why.test(error.message), String(grant));
  }
});

test('not silent: finding nothing says where the agent can look, instead of passing for "no such file"', async (t) => {
  const { target, allowed } = await setup(t);
  for (const [name, input] of [
    ['list_dir', {}],
    ['find_files', { name: '*.txt' }],
    ['grep', { pattern: SECRET }],
    ['find_symbols', {}],
  ] as const) {
    const output = await call(target, 'vault', name, input);
    assert.match(output, /ขอบเขตของ agent "vault"/, name);
    assert.match(output, /โฟลเดอร์ของตัวเอง \(อ่านและเขียน\)/, name);
    assert.match(output, /ไม่ได้แปลว่าไม่มีไฟล์/, name);
  }
  // A path that is not there, or not reachable, says the same.
  await assert.rejects(call(target, 'vault', 'read_file', { path: 'secret.txt' }), /ENOENT[\s\S]*ขอบเขตของ agent "vault"/);
  await assert.rejects(call(target, 'vault', 'read_file', { path: path.join(allowed, 'secret.txt') }), /outside the allowed folders[\s\S]*ขอบเขตของ agent "vault"/);
  // A result that did find something is left as it is, and shared agents get no note.
  await call(target, 'vault', 'write_file', { path: 'here.txt', content: 'here' });
  assert.doesNotMatch(await call(target, 'vault', 'find_files', { name: '*.txt' }), /ขอบเขต/);
  assert.doesNotMatch(await call(target, 'tim', 'find_files', { name: '*.nothing' }), /ขอบเขต/);

  // The same in a workflow, which does not go through the executor.
  target.core.workflows.save({
    name: 'reader', agent: 'vault', title: 'reader', description: '', enabled: true, trigger: { pool: 'manual', config: {} }, webhook: null,
    nodes: [{ id: 'n1', type: 'file', title: 'read', config: { operation: 'read', path: 'secret.txt' }, links: { main: [] } }],
  });
  assert.match(JSON.stringify(await target.core.runWorkflow('vault', 'reader')), /ขอบเขตของ agent/);
});

test('not silent: the agent is told which of its tools are off and which folders it has', async (t) => {
  const { target, allowed } = await setup(t);
  const docs = path.join(allowed, 'docs');
  fs.mkdirSync(docs, { recursive: true });
  writeAgent(target.root, 'vault', `workspace: private\nfolders:\n  - path: ${JSON.stringify(docs)}\n${FILE_TOOLS}`);
  const model = scriptedModel([textStep('ok')]);
  await collect(runAgent({ ...target.core.deps, models: fakeModels({ chat: model }) }, { agent: { ...target.core.agents.get('vault'), models: {} }, userText: 'hi' }));
  const system = JSON.stringify(model.doStreamCalls[0]!.prompt);
  assert.match(system, /Tools turned off for you/);
  assert.match(system, /run_shell, git_status, browser_open are in your list but off/);
  assert.match(system, /do not conclude it does not exist/);
  assert.ok(system.includes('(read only)'));
});

test('grants on the PC: checked against its own ALLOWED_DIRS, read only stays read only', async (t) => {
  const parts = testCoreParts({ env: { MIMI_LOCAL_PC_TOOLS: '0' } });
  const pcRoot = tempDir(t);
  const elsewhere = tempDir(t);
  const docs = path.join(pcRoot, 'docs');
  fs.mkdirSync(docs);
  fs.writeFileSync(path.join(docs, 'a.txt'), 'pc docs');
  fs.writeFileSync(path.join(elsewhere, 'b.txt'), SECRET);
  const server = await startServer({ ...parts.config, token: 'pc-token', host: '127.0.0.1', port: 0 }, { settings: parts.settings, catalog: new ModelCatalog(), models: parts.coreOptions.models });
  const agent = new PcAgent({ url: `ws://127.0.0.1:${server.port}/ws`, token: 'pc-token', allowedDirs: [pcRoot], name: 'pc', reconnect: false, consent: false });
  t.after(async () => {
    agent.stop();
    await server.close();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  agent.start();
  const deadline = Date.now() + 5000;
  while (!server.pc.online && Date.now() < deadline) await new Promise((resolve) => setTimeout(resolve, 20));
  const run = (name: string, input: unknown) =>
    server.core.deps.executor.execute(pcTools.find((entry) => entry.name === name)!, input, { traceId: 't', thread: 't', agent: 'vault', allowedDirs: parts.config.allowedDirs });
  const grant = (folder: string, extra = '') => writeAgent(parts.root, 'vault', `workspace: private\n${extra}folders:\n  - path: ${JSON.stringify(folder)}\ntools: [read_file, write_file, list_dir]`);

  grant(docs);
  assert.match(await run('read_file', { path: path.join(docs, 'a.txt') }), /pc docs/);
  await assert.rejects(run('write_file', { path: path.join(docs, 'a.txt'), content: 'x' }), /outside the allowed folders/);
  await assert.rejects(run('read_file', { path: path.join(pcRoot, 'mimi-workspaces', 'Shared', 'x') }), /outside the allowed folders/);
  assert.match(await run('list_dir', {}), /is empty\.\n\[ขอบเขตของ agent "vault"/, 'the note reaches PC results too');
  // A core cannot widen the PC by granting a folder the PC does not allow: the call stops.
  grant(elsewhere);
  await assert.rejects(run('read_file', { path: path.join(elsewhere, 'b.txt') }), /This computer cannot give "vault" a folder it was granted/);
  await assert.rejects(run('list_dir', {}), /not inside the folders this computer allows/);
});
