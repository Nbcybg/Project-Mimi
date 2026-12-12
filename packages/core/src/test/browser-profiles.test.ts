import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import {
  browserProfileForgetTool,
  browserTools,
  closeBrowserSession,
  findBrowserExecutable,
  profileDirOf,
} from '@mimi/pc-agent';
import type { ClientMessage, ServerMessage } from '@mimi/shared';
import { newBrowserProfileId, parseAgentFile, serializeAgent } from '../agents/loader.ts';
import { PcHub } from '../server/pc-hub.ts';
import { startServer } from '../server/server.ts';
import { BrowserProfileExecutor, type ToolExecutor } from '../tools/executor.ts';
import type { ToolContext, ToolDefinition } from '../tools/registry.ts';
import { testCoreParts } from './core-helpers.ts';

const context: ToolContext = { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] };

test('a profile id is the only thing that picks a folder, and never leaves its place', () => {
  const env = { MIMI_BROWSER_PROFILE: path.join(os.tmpdir(), 'p') };
  const id = newBrowserProfileId();
  assert.match(id, /^p-[0-9a-f]{16}$/);
  assert.notEqual(id, newBrowserProfileId());
  assert.equal(profileDirOf(undefined, env), path.resolve(env.MIMI_BROWSER_PROFILE));
  assert.equal(profileDirOf(id, env), path.join(`${path.resolve(env.MIMI_BROWSER_PROFILE)}-agents`, id));
  for (const bad of ['..', '../../x', 'mimi', 'p-123', `${id}/..`, '']) assert.throws(() => profileDirOf(bad, env), /not a browser profile id/, bad);
});

test('every browser tool call gets the calling agent’s profile, whatever the caller put there', async () => {
  const seen: Array<string | undefined> = [];
  const next: ToolExecutor = { execute: async (_tool, _input, ctx) => (seen.push(ctx.browserProfile), 'ok') };
  const executor = new BrowserProfileExecutor(next, (agent) => (agent === 'own' ? 'p-aaaaaaaaaaaaaaaa' : undefined));
  const tool = (name: string) => ({ name }) as ToolDefinition;
  await executor.execute(tool('browser_open'), {}, { ...context, agent: 'own' });
  await executor.execute(tool('browser_fill_secret'), {}, { ...context, agent: 'own' });
  await executor.execute(tool('browser_open'), {}, { ...context, agent: 'other', browserProfile: 'p-aaaaaaaaaaaaaaaa' });
  assert.deepEqual(seen, ['p-aaaaaaaaaaaaaaaa', 'p-aaaaaaaaaaaaaaaa', undefined]);
});

test('a PC agent that cannot keep profiles apart is not given the call', async () => {
  const sent: string[] = [];
  const hub = new PcHub();
  const socket = { send: (data: string) => sent.push(data), close: () => {} };
  const hello = { type: 'hello' as const, role: 'pc' as const, token: '', name: 'old-pc', allowedDirs: [], tools: ['browser_open', 'read_file'] };
  hub.attach(socket, hello);
  await assert.rejects(hub.execute('browser_open', {}, { ...context, browserProfile: 'p-aaaaaaaaaaaaaaaa' }), /E-CONFIG.*browser of its own.*Update Mimi/s);
  assert.equal(sent.length, 0);
  hub.attach(socket, { ...hello, browserProfiles: true });
  void hub.execute('browser_open', {}, { ...context, browserProfile: 'p-aaaaaaaaaaaaaaaa' }).catch(() => {});
  assert.equal((JSON.parse(sent.at(-1)!) as { browserProfile?: string }).browserProfile, 'p-aaaaaaaaaaaaaaaa');
  hub.detach(socket);
});

test('the agent file keeps the profile, and a made-up one is not accepted', () => {
  const id = newBrowserProfileId();
  const source = `---\nname: a\nbrowser_profile: ${id}\n---\nHi.`;
  assert.equal(parseAgentFile(source).browserProfile, id);
  assert.match(serializeAgent(parseAgentFile(source)), new RegExp(`browser_profile: ${id}`));
  assert.equal(parseAgentFile('---\nname: a\n---\nHi.').browserProfile, undefined);
  assert.throws(() => parseAgentFile('---\nname: a\nbrowser_profile: ../shared\n---\nHi.'), /invalid frontmatter/);
});

/** Points the PC tools of this process at throwaway profiles. */
function browserEnv(t: TestContext): string {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-profiles-'));
  const before = { ...process.env };
  process.env.MIMI_BROWSER_PROFILE = path.join(dir, 'shared');
  process.env.MIMI_BROWSER_HEADLESS = '1';
  process.env.MIMI_BROWSER_ALLOW_LOCAL = '1';
  t.after(async () => {
    await closeBrowserSession();
    for (const key of ['MIMI_BROWSER_PROFILE', 'MIMI_BROWSER_HEADLESS', 'MIMI_BROWSER_ALLOW_LOCAL']) {
      if (before[key] === undefined) delete process.env[key];
      else process.env[key] = before[key];
    }
    await fs.promises.rm(dir, { recursive: true, force: true, maxRetries: 40, retryDelay: 250 });
  });
  return dir;
}

test('a new agent gets a browser of its own; an existing one keeps what it has until switched', async (t) => {
  browserEnv(t);
  const parts = testCoreParts({});
  // An agent from before browser profiles, with the app's default model (the test models are not connected providers).
  fs.mkdirSync(path.join(parts.root, 'user/agents/old'), { recursive: true });
  fs.writeFileSync(path.join(parts.root, 'user/agents/old/agent.md'), ['---', 'name: old', '---', 'I was here.'].join('\n'));
  const server = await startServer({ ...parts.config, token: 'test-token', host: '127.0.0.1', port: 0, localPcTools: true }, parts.coreOptions);
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  const received: ServerMessage[] = [];
  socket.addEventListener('message', (event) => received.push(JSON.parse(String(event.data)) as ServerMessage));
  t.after(async () => {
    socket.close();
    await server.close();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  const ask = async <T extends ServerMessage['type']>(message: ClientMessage, type: T) => {
    const from = received.length;
    socket.send(JSON.stringify(message));
    const deadline = Date.now() + 8000;
    for (;;) {
      const found = received.slice(from).find((entry): entry is Extract<ServerMessage, { type: T }> => entry.type === type);
      if (found) return found;
      const failed = received.slice(from).find((entry) => entry.type === 'error');
      if (failed && failed.type === 'error' && type !== 'error') throw new Error(failed.message);
      if (Date.now() > deadline) throw new Error(`no ${type}`);
      await new Promise((resolve) => setTimeout(resolve, 20));
    }
  };
  await ask({ type: 'hello', role: 'client', token: 'test-token', name: 'test' }, 'welcome');
  const list = async () => (await ask({ type: 'agents-list' }, 'agents')).agents;
  const file = (name: string) => fs.readFileSync(path.join(parts.root, 'user/agents', name, 'agent.md'), 'utf8');
  const idOf = (name: string) => /browser_profile: (\S+)/.exec(file(name))?.[1];
  const view = async (name: string) => (await list()).find((agent) => agent.name === name)!;

  // The agents that were already there use the shared browser, and saving them does not move them.
  assert.equal((await view('old')).browserProfile, 'shared');
  const { browserProfile: _left, ...old } = await view('old');
  await ask({ type: 'agent-save', agent: old, renameFrom: 'old' }, 'agents');
  assert.equal(idOf('old'), undefined);

  const base = { displayName: '', description: '', systemPrompt: 'Hi.', models: {}, tools: [], canMessage: [], skills: [], budgets: { maxRounds: 4, maxTokens: 1000 }, privateWorkspace: false };
  await ask({ type: 'agent-save', agent: { ...base, name: 'fresh' } }, 'agents');
  const first = idOf('fresh')!;
  assert.match(first, /^p-[0-9a-f]{16}$/);
  assert.equal((await view('fresh')).browserProfile, 'own');

  // A rename keeps the logins.
  await ask({ type: 'agent-save', agent: { ...(await view('fresh')), name: 'renamed' }, renameFrom: 'fresh' }, 'agents');
  assert.equal(idOf('renamed'), first);

  // Back to the shared browser: its own data is deleted, and a later own one is new.
  fs.mkdirSync(profileDirOf(first), { recursive: true });
  fs.writeFileSync(path.join(profileDirOf(first), 'Cookies'), 'secret');
  await ask({ type: 'agent-save', agent: { ...(await view('renamed')), browserProfile: 'shared' }, renameFrom: 'renamed' }, 'agents');
  assert.equal(idOf('renamed'), undefined);
  await waitFor(() => !fs.existsSync(profileDirOf(first)));
  await ask({ type: 'agent-save', agent: { ...(await view('renamed')), browserProfile: 'own' }, renameFrom: 'renamed' }, 'agents');
  const second = idOf('renamed')!;
  assert.notEqual(second, first);

  // Deleting the agent deletes its logins; an agent of the same name starts empty.
  fs.mkdirSync(profileDirOf(second), { recursive: true });
  await ask({ type: 'agent-delete', name: 'renamed' }, 'agents');
  await waitFor(() => !fs.existsSync(profileDirOf(second)));
  await ask({ type: 'agent-save', agent: { ...base, name: 'renamed' } }, 'agents');
  assert.notEqual(idOf('renamed'), second);
});

async function waitFor(check: () => boolean, timeoutMs = 5000): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (!check()) {
    if (Date.now() > deadline) throw new Error('timed out');
    await new Promise((resolve) => setTimeout(resolve, 25));
  }
}

test('real browsers: cookies stay with their agent, and are still there after the browser restarts', async (t) => {
  if (!findBrowserExecutable()) return t.skip('no Edge or Chrome on this machine');
  browserEnv(t);
  const site = http.createServer((request, response) => {
    const url = new URL(request.url ?? '/', 'http://site');
    const sign = url.searchParams.get('as');
    // A cookie with an age is one the browser keeps on disk, as a login is.
    if (sign) response.setHeader('set-cookie', `who=${sign}; Max-Age=3600; Path=/`);
    response.setHeader('content-type', 'text/html; charset=utf-8');
    response.end(`<title>site</title><p>signed in as [${/who=(\w+)/.exec(request.headers.cookie ?? '')?.[1] ?? 'nobody'}]</p>`);
  });
  await new Promise<void>((resolve) => site.listen(0, '127.0.0.1', resolve));
  t.after(() => {
    site.closeAllConnections();
    site.close();
  });
  const address = `http://127.0.0.1:${(site.address() as AddressInfo).port}/`;
  const run = (name: string, input: object, profile?: string) => {
    const tool = browserTools.find((entry) => entry.name === name)!;
    return tool.execute(input as never, { ...context, ...(profile ? { browserProfile: profile } : {}) }, {});
  };
  const who = async (profile?: string) => /signed in as \[(\w+)\]/.exec(await run('browser_open', { url: address }, profile))?.[1];
  const alice = newBrowserProfileId();
  const bob = newBrowserProfileId();

  await run('browser_open', { url: `${address}?as=alice` }, alice);
  await run('browser_open', { url: `${address}?as=everyone` });
  assert.equal(await who(alice), 'alice');
  assert.equal(await who(bob), 'nobody', 'another agent is not signed in');
  assert.equal(await who(), 'everyone');
  await run('browser_open', { url: `${address}?as=bob` }, bob);
  assert.deepEqual([await who(alice), await who(bob), await who()], ['alice', 'bob', 'everyone']);

  // Closing writes the profile to disk; the next call starts the browser again from it.
  await run('browser_close', {}, alice);
  await run('browser_close', {}, bob);
  await run('browser_close', {});
  assert.deepEqual([await who(alice), await who(bob), await who()], ['alice', 'bob', 'everyone'], 'after a restart');

  await browserProfileForgetTool.execute({ profile: alice }, context, {});
  assert.equal(fs.existsSync(profileDirOf(alice)), false);
  assert.deepEqual([await who(alice), await who(bob)], ['nobody', 'bob'], 'forgetting one leaves the others');
});
