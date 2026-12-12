import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import { PcAgent } from '@mimi/pc-agent';
import type { AgentView, ClientMessage, ServerMessage } from '@mimi/shared';
import { parseAgentFile, serializeAgent } from '../agents/loader.ts';
import { AGENT_PRESETS, presetOf } from '../agents/presets.ts';
import { runAgent } from '../loop/agent-loop.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { makeTestCore, testCoreParts } from './core-helpers.ts';
import { collect, fakeModels, scriptedModel, textStep } from './helpers.ts';

const preset = (id: string) => AGENT_PRESETS.find((entry) => entry.id === id)!;
const remove = (dir: string) => fs.promises.rm(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });

function makeRepo(folder: string) {
  fs.mkdirSync(path.join(folder, '.git', 'hooks'), { recursive: true });
  fs.writeFileSync(path.join(folder, '.git', 'config'), '[core]\n');
  fs.writeFileSync(path.join(folder, 'README.md'), 'IN-THE-REPO');
  return folder;
}

function writeAgent(root: string, name: string, frontmatter: string) {
  fs.mkdirSync(path.join(root, 'user', 'agents', name), { recursive: true });
  fs.writeFileSync(path.join(root, 'user', 'agents', name, 'agent.md'), `---\nname: ${name}\nmodel: test/${name}\n${frontmatter}\n---\nYou are ${name}.`);
}

test('presets: coder needs a repository and pc-helper a folder; secretary and researcher need none', () => {
  assert.deepEqual(
    AGENT_PRESETS.map((entry) => [entry.id, entry.requiresFolder ?? null]),
    [['secretary', null], ['researcher', null], ['pc-helper', 'folder'], ['coder', 'repo']],
  );
  assert.equal(presetOf(`\n${preset('coder').systemPrompt}\n`)?.id, 'coder');
  assert.equal(presetOf('You are something else.'), undefined);
  const text = serializeAgent(parseAgentFile('---\nname: a\nworking_folder: /work/repo\nrequires_folder: repo\n---\nHi'));
  assert.match(text, /working_folder: \/work\/repo/);
  assert.match(text, /requires_folder: repo/);
});

async function serverWithClient(t: TestContext) {
  const parts = testCoreParts();
  const server = await startServer({ ...parts.config, token: 'p-token', host: '127.0.0.1', port: 0 }, { settings: parts.settings, catalog: new ModelCatalog(), models: parts.coreOptions.models });
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  const stop: Array<() => void> = [() => socket.close()];
  const dirs = [parts.root];
  t.after(async () => {
    for (const close of stop) close();
    await server.close();
    for (const dir of dirs) await remove(dir);
  });
  const inbox: ServerMessage[] = [];
  socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  socket.send(JSON.stringify({ type: 'hello', role: 'client', token: 'p-token' }));
  const ask = async <T extends ServerMessage['type']>(message: ClientMessage, type: T) => {
    const from = inbox.length;
    socket.send(JSON.stringify(message));
    const deadline = Date.now() + 10_000;
    while (Date.now() < deadline) {
      const found = inbox.slice(from).find((reply): reply is Extract<ServerMessage, { type: T }> => reply.type === type);
      if (found) return found;
      await new Promise((resolve) => setTimeout(resolve, 20));
    }
    throw new Error(`no "${type}"; got ${inbox.slice(from).map((reply) => (reply.type === 'error' ? `error: ${reply.message}` : reply.type)).join(', ')}`);
  };
  // What an app sends when it copies a preset: its fields, with no preset id.
  const copy = (id: string, name: string, extra: Partial<AgentView> = {}) => {
    const from = preset(id);
    return {
      name, displayName: from.displayName, description: from.description, intro: '', systemPrompt: from.systemPrompt, models: {}, tools: from.tools,
      skills: [], canMessage: [], budgets: { maxRounds: 5, maxTokens: 10_000 }, ...extra,
    } as AgentView;
  };
  const agentIn = (reply: Extract<ServerMessage, { type: 'agents' }>, name: string) => reply.agents.find((entry) => entry.name === name)!;
  return { parts, server, ask, copy, agentIn, stop, dirs, allowed: parts.config.allowedDirs[0]! };
}

test('server: no app can create coder or pc-helper without choosing a folder', async (t) => {
  const { server, ask, copy, agentIn, allowed } = await serverWithClient(t);
  const plain = path.join(allowed, 'documents');
  fs.mkdirSync(plain, { recursive: true });
  const repo = makeRepo(path.join(allowed, 'repo'));
  const refused = async (view: AgentView, why: RegExp) => {
    assert.match((await ask({ type: 'agent-save', agent: view }, 'error')).message, why);
    assert.ok(!server.core.agents.names().includes(view.name), `${view.name} was not made`);
  };
  // An older app sends neither field: the preset is told by its instructions.
  for (const id of ['coder', 'pc-helper']) {
    await refused(copy(id, 'bare'), /ต้องเลือก.*workingFolder/);
    await refused(copy(id, 'bare', { privateWorkspace: false }), /ต้องเลือก/);
    await refused(copy(id, 'bare', { workingFolder: '  ' }), /ต้องเลือก/);
  }
  // Saying so is enough too, whatever the instructions were changed to.
  await refused(copy('coder', 'bare', { systemPrompt: 'Edit my code.', requiresFolder: 'repo' }), /ต้องเลือก git repo/);
  // Neither the first allowed folder nor anything outside it will do, and coder needs a repository.
  await refused(copy('coder', 'bare', { workingFolder: allowed }), /would reach agents' own folders/);
  await refused(copy('pc-helper', 'bare', { workingFolder: os.tmpdir() }), /not inside the folders/);
  await refused(copy('coder', 'bare', { workingFolder: plain }), /ไม่ใช่ git repo/);

  const dev = await ask({ type: 'agent-save', agent: copy('coder', 'dev', { workingFolder: repo }) }, 'agents');
  assert.deepEqual([agentIn(dev, 'dev').requiresFolder, agentIn(dev, 'dev').workingFolder, agentIn(dev, 'dev').privateWorkspace], ['repo', repo, true]);
  const tim = await ask({ type: 'agent-save', agent: copy('pc-helper', 'filer', { workingFolder: plain }) }, 'agents');
  assert.deepEqual([agentIn(tim, 'filer').requiresFolder, agentIn(tim, 'filer').workingFolder], ['folder', plain]);
  // An app that does not know the field keeps it; clearing it is refused.
  const edited = await ask({ type: 'agent-save', agent: copy('coder', 'dev', { description: 'edited', systemPrompt: 'Reworded.' }), renameFrom: 'dev' }, 'agents');
  assert.deepEqual([agentIn(edited, 'dev').requiresFolder, agentIn(edited, 'dev').workingFolder], ['repo', repo]);
  assert.match((await ask({ type: 'agent-save', agent: copy('coder', 'dev', { workingFolder: '' }), renameFrom: 'dev' }, 'error')).message, /ต้องเลือก/);

  // Secretary and researcher work with an empty folder of their own.
  for (const id of ['secretary', 'researcher']) {
    const made = await ask({ type: 'agent-save', agent: copy(id, `new-${id}`) }, 'agents');
    assert.deepEqual([agentIn(made, `new-${id}`).privateWorkspace, agentIn(made, `new-${id}`).workingFolder, agentIn(made, `new-${id}`).requiresFolder], [true, '', undefined]);
  }
});

test('the chosen folder is where relative paths start, and .git is only read', async (t) => {
  const target = await makeTestCore();
  t.after(() => target.cleanup());
  const allowed = target.config.allowedDirs[0]!;
  const repo = makeRepo(path.join(allowed, 'repo'));
  writeAgent(target.root, 'dev', `workspace: private\nworking_folder: '${repo}'\nrequires_folder: repo\ntools: [read_file, write_file, copy_path]`);
  const run = (tool: string, input: unknown, agent = 'dev') =>
    target.core.deps.executor.execute(target.core.tools.get(tool)!, input, { traceId: 't', thread: 't', agent, allowedDirs: target.config.allowedDirs });

  assert.match(await run('read_file', { path: 'README.md' }), /IN-THE-REPO/);
  await run('write_file', { path: 'src/new.ts', content: 'x' });
  assert.ok(fs.existsSync(path.join(repo, 'src', 'new.ts')));
  assert.ok(!fs.existsSync(path.join(allowed, 'mimi-workspaces', 'Agents', 'dev', 'src')), 'not the empty folder of its own');
  fs.writeFileSync(path.join(allowed, 'other.txt'), 'THEIRS');
  await assert.rejects(run('read_file', { path: path.join(allowed, 'other.txt') }), /outside the allowed folders/);

  assert.match(await run('read_file', { path: '.git/config' }), /core/);
  for (const hook of ['.git/hooks/pre-commit', '.GIT/config', '.git./hooks/post-checkout', path.join(repo, 'sub', '.git', 'config')]) {
    await assert.rejects(run('write_file', { path: hook, content: 'evil' }), /\.git folder/, hook);
  }
  await assert.rejects(run('copy_path', { from: 'README.md', to: '.git/hooks/pre-commit' }), /\.git folder/);
  assert.ok(!fs.existsSync(path.join(repo, '.git', 'hooks', 'pre-commit')));
  await run('copy_path', { from: '.git/config', to: 'config.backup' });

  // A folder that is gone is an error, never a quiet switch to the agent's own empty folder.
  fs.renameSync(repo, `${repo}-moved`);
  await assert.rejects(run('write_file', { path: 'after.txt', content: 'x' }), /E-WORKSPACE/);
  await assert.rejects(run('read_file', { path: 'README.md' }), /E-WORKSPACE/);
  assert.ok(!fs.existsSync(path.join(allowed, 'mimi-workspaces', 'Agents', 'dev', 'after.txt')));
  assert.ok(!fs.existsSync(path.join(allowed, 'after.txt')));
});

test('an agent that needs a folder and has none does not run; an agent on all folders starts in its own', async (t) => {
  const target = await makeTestCore();
  t.after(() => target.cleanup());
  const allowed = target.config.allowedDirs[0]!;
  const folder = path.join(allowed, 'photos');
  fs.mkdirSync(folder, { recursive: true });
  fs.writeFileSync(path.join(allowed, 'top.txt'), 'TOP');
  writeAgent(target.root, 'unset', 'requires_folder: folder\ntools: [read_file, write_file]');
  writeAgent(target.root, 'wide', `working_folder: '${folder}'\nrequires_folder: folder\ntools: [read_file, write_file]`);
  const run = (agent: string, tool: string, input: unknown) =>
    target.core.deps.executor.execute(target.core.tools.get(tool)!, input, { traceId: 't', thread: 't', agent, allowedDirs: target.config.allowedDirs });

  await assert.rejects(run('unset', 'write_file', { path: 'x.txt', content: 'x' }), /E-WORKSPACE.*none is set/);
  assert.ok(!fs.existsSync(path.join(allowed, 'x.txt')), 'not the first allowed folder');
  const model = scriptedModel([textStep('hi')]);
  await assert.rejects(
    collect(runAgent({ ...target.core.deps, models: fakeModels({ chat: model }) }, { agent: { ...target.core.agents.get('unset'), models: {} }, userText: 'hi', traceId: 'u' })),
    /E-WORKSPACE.*none is set/,
  );
  assert.equal(model.doStreamCalls.length, 0);

  await run('wide', 'write_file', { path: 'note.txt', content: 'x' });
  assert.ok(fs.existsSync(path.join(folder, 'note.txt')));
  assert.match(await run('wide', 'read_file', { path: path.join(allowed, 'top.txt') }), /TOP/);
});

test('the Overseer cannot make a coder or pc-helper without the user choosing a folder', async (t) => {
  const target = await makeTestCore();
  t.after(() => target.cleanup());
  writeAgent(target.root, 'mimi', 'tools: [read_file]');
  const overseer = { ...target.core.agents.get('mimi'), name: 'overseer', overseerPowers: true, tools: [] };
  const save = (target.core.deps.extraTools?.(overseer, { agent: overseer }) ?? []).find((tool) => tool.name === 'agent_save')!;
  for (const id of ['coder', 'pc-helper']) {
    await assert.rejects(
      async () => save.execute(save.inputSchema.parse({ name: 'made', systemPrompt: preset(id).systemPrompt, tools: ['read_file'], workspace: 'shared' }), { traceId: 't', thread: 't', agent: 'overseer', allowedDirs: [] }, {}),
      /the user chooses when creating it/,
    );
  }
  assert.ok(!target.core.agents.names().includes('made'));
});

test('pc: the working folder is checked against this machine’s own folders, and the PC says whether a folder is a repository', async (t) => {
  const { server, ask, copy, agentIn, stop, dirs } = await serverWithClient(t);
  const pcRoot = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-pc-')));
  const elsewhere = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-else-')));
  dirs.push(pcRoot, elsewhere);
  const repo = makeRepo(path.join(pcRoot, 'repo'));
  const plain = path.join(pcRoot, 'plain');
  fs.mkdirSync(plain);
  const agent = new PcAgent({ url: `ws://127.0.0.1:${server.port}/ws`, token: 'p-token', allowedDirs: [pcRoot], name: 'pc', reconnect: false, consent: false });
  stop.unshift(() => agent.stop());
  agent.start();
  const deadline = Date.now() + 10_000;
  while (!server.pc.online && Date.now() < deadline) await new Promise((resolve) => setTimeout(resolve, 20));
  assert.equal(server.pc.online, true);

  // The repository is on the PC, so the PC is the one asked.
  assert.match((await ask({ type: 'agent-save', agent: copy('coder', 'dev', { workingFolder: plain }) }, 'error')).message, /ไม่ใช่ git repo/);
  assert.match((await ask({ type: 'agent-save', agent: copy('coder', 'dev', { workingFolder: elsewhere }) }, 'error')).message, /not inside the folders/);
  assert.ok(!server.core.agents.names().includes('dev'));
  const made = await ask({ type: 'agent-save', agent: copy('coder', 'dev', { workingFolder: repo }) }, 'agents');
  assert.equal(agentIn(made, 'dev').workingFolder, repo);

  // A core that has been tampered with writes its own requests.
  const execute = (agent as unknown as { execute(request: unknown): Promise<void> }).execute.bind(agent);
  const replies: Array<{ ok: boolean; output: string }> = [];
  (agent as unknown as { send(message: { type: string; ok: boolean; output: string }): void }).send = (message) => {
    if (message.type === 'tool-result') replies.push(message);
  };
  const forge = async (extra: Record<string, unknown>, tool: string, input: unknown) => {
    replies.length = 0;
    await execute({ type: 'tool-exec', id: 'x', tool, input, traceId: 't', thread: 't', agent: 'dev', ...extra });
    return replies[0]!;
  };
  for (const extra of [{ workingFolder: elsewhere }, { workspace: 'dev', workingFolder: elsewhere }, { workspace: 'dev', workingFolder: pcRoot }]) {
    const reply = await forge(extra, 'write_file', { path: 'x.txt', content: 'x' });
    assert.equal(reply.ok, false, JSON.stringify(extra));
  }
  assert.deepEqual(fs.readdirSync(elsewhere), []);
  assert.ok(!fs.existsSync(path.join(pcRoot, 'x.txt')));
  assert.equal((await forge({ workingFolder: plain }, 'write_file', { path: 'a.txt', content: 'x' })).ok, true);
  assert.ok(fs.existsSync(path.join(plain, 'a.txt')));
  assert.equal((await forge({ workspace: 'dev', workingFolder: repo }, 'write_file', { path: 'b.txt', content: 'x' })).ok, true);
  assert.ok(fs.existsSync(path.join(repo, 'b.txt')));
  const hook = await forge({ workspace: 'dev', workingFolder: repo }, 'write_file', { path: '.git/hooks/pre-commit', content: 'evil' });
  assert.match(hook.output, /\.git folder/);
  assert.ok(!fs.existsSync(path.join(repo, '.git', 'hooks', 'pre-commit')));
});
