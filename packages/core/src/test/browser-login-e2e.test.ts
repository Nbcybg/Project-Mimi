import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { after, test } from 'node:test';
import { PcAgent, browserTools, setBrowserSession, type AnyBrowserSession } from '@mimi/pc-agent';
import type { AgentEvent, PcLoginView, ServerMessage } from '@mimi/shared';
import { runAgent } from '../loop/agent-loop.ts';
import { loadConfig } from '../config.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { parseSettings } from '../providers/settings.ts';
import { startServer, type MimiServer } from '../server/server.ts';
import { fakeModels, makeAgent, makeHarness, replyingModel, scriptedModel, textStep, toolStep, collect, eventsOf } from './helpers.ts';
import { makeTestRoot } from './core-helpers.ts';
import { createBrowserLoginTool, resolveBrowserLogin, wireBrowserLogin } from '../tools/browser-login-tools.ts';

const TOKEN = 'test-token';

after(() => {
  setBrowserSession(null);
  wireBrowserLogin(undefined);
});

/** What the user typed into the sign-in window (and a "cookie" the site set): must never reach anyone. */
const TYPED_PASSWORD = 'dummy-secret-opensesame-42';
const SESSION_COOKIE = 'dummy-cookie-token-99';

/** A scripted stand-in for the PC's browser, holding what the user typed. */
function fakeSession() {
  const calls: string[] = [];
  const session = {
    calls,
    /** What the user typed into the window; nothing below ever hands it to anyone. */
    typed: '',
    async run<T>(job: () => Promise<T>): Promise<T> {
      return job();
    },
    async showWindow(): Promise<void> {
      calls.push('showWindow');
    },
    async open(url: string) {
      calls.push(`open:${url}`);
      return { url, title: 'Sign in' };
    },
    async snapshot() {
      calls.push('snapshot');
      return {
        url: 'https://site.test/login',
        title: 'Sign in',
        text: 'Please sign in',
        truncated: false,
        items: [{ ref: 'e1', tag: 'input', type: 'password', name: 'Password', sensitive: true }],
        scroll: { y: 0, height: 800, view: 800 },
      };
    },
    async close() {
      calls.push('close');
    },
  };
  return session as unknown as AnyBrowserSession & { calls: string[]; typed: string };
}

/** Every text cell of every table, searched for one needle: the whole DB, not only the obvious tables. */
function dbHits(db: ReturnType<typeof makeHarness>['db'], needle: string): string[] {
  const hits: string[] = [];
  const tables = db.prepare("SELECT name FROM sqlite_master WHERE type='table'").all() as Array<{ name: string }>;
  for (const { name } of tables) {
    const rows = db.prepare(`SELECT * FROM "${name}"`).all() as Array<Record<string, unknown>>;
    for (const row of rows) {
      for (const [column, value] of Object.entries(row)) {
        const text =
          typeof value === 'string'
            ? value
            : typeof value === 'number' || typeof value === 'bigint'
              ? String(value)
              : Buffer.isBuffer(value)
                ? value.toString('utf8')
                : null;
        if (text !== null && text.includes(needle)) hits.push(`${name}.${column}`);
      }
    }
  }
  return hits;
}

test('WP5 5e end to end: the agent asks, the user signs in in the window, the password never shows up anywhere', async () => {
  const browser = fakeSession();
  setBrowserSession(browser); // the shared profile: this harness has no per-agent profile wrapper
  const announced: PcLoginView[] = [];
  const ended: Array<{ id: string; outcome: string }> = [];
  wireBrowserLogin({
    pc: {
      get online() {
        return false;
      },
      get allowedDirs() {
        return [];
      },
      execute: () => Promise.reject(new Error('the socket is not used in this harness')),
    },
    localPcTools: true,
    pcName: () => 'test-pc',
    sessionOf: () => undefined,
    agentName: (agent) => agent,
    announce: (view) => announced.push(view),
    ended: (id, outcome) => ended.push({ id, outcome }),
  });

  const model = scriptedModel([
    toolStep('browser_request_login', { url: 'https://site.test/login', reason: 'อ่านหน้าบัญชี' }),
    toolStep('browser_snapshot', {}),
    textStep('อ่านหน้าต่อได้แล้ว'),
  ]);
  const harness = makeHarness(model, { extraTools: [createBrowserLoginTool(), ...browserTools] });
  const agent = makeAgent({ tools: ['browser_request_login', 'browser_snapshot'] });

  // The user "types" their password once the window is up (and the site sets its cookie there too).
  const run = collect(runAgent(harness.deps, { agent, userText: 'ช่วยล็อกอินหน้าบัญชีให้หน่อย แล้วอ่านหน้านั้นต่อ' }));
  while (announced.length === 0) await new Promise((resolve) => setTimeout(resolve, 5));
  browser.typed = TYPED_PASSWORD; // nothing below ever asks for this value
  assert.equal(resolveBrowserLogin(announced[0]!.id, 'done'), true, 'the card\'s "finished" button ends the wait');

  const events = await run;
  const results = eventsOf(events, 'tool-result');
  assert.equal(results.length, 2);
  // The sign-in tool answers with the outcome and nothing else: not the page, not the field, not the secret.
  assert.equal(results[0]!.result.ok, true);
  assert.match(results[0]!.result.output, /user has signed in at https:\/\/site\.test\/login/);
  assert.doesNotMatch(results[0]!.result.output, new RegExp(`${TYPED_PASSWORD}|Please sign in|Sign in`));
  // The snapshot afterwards shows the password field as a secret field, never its value.
  assert.equal(results[1]!.result.ok, true);
  assert.match(results[1]!.result.output, /input\(password\) "Password"/);
  assert.match(results[1]!.result.output, /secret field/);
  assert.doesNotMatch(results[1]!.result.output, new RegExp(TYPED_PASSWORD));
  // The permission system asked about the network call before any of this ran (WP5 5e: per the system).
  assert.ok(
    harness.broker.requests.some((request) => request.tool === 'browser_request_login' && request.risk === 'network'),
    'the network risk was asked about',
  );
  assert.deepEqual(ended, [{ id: announced[0]!.id, outcome: 'done' }]);

  // The whole test DB — chat history, tool calls, usage, logs, everything — never saw the secret.
  assert.deepEqual(dbHits(harness.db, TYPED_PASSWORD), [], 'the typed password must not be anywhere in the DB');
  assert.deepEqual(dbHits(harness.db, SESSION_COOKIE), [], 'a session cookie must not be anywhere in the DB either');
});

/** Boots the real server with an agent that has the sign-in tool, and a PC agent next to it. */
async function bootWithPc(model: ReturnType<typeof scriptedModel>): Promise<{
  server: MimiServer;
  url: string;
  root: string;
  stop(): Promise<void>;
}> {
  const root = makeTestRoot();
  fs.writeFileSync(
    path.join(root, 'user/agents/mimi/agent.md'),
    ['---', 'name: mimi', 'description: Secretary', 'model: test/mimi', 'tools: [browser_request_login, browser_snapshot]', '---', 'You are Mimi.'].join('\n'),
  );
  const config = loadConfig({ MIMI_ROOT: root, MIMI_DB: ':memory:', PERMISSION_TIMEOUT_MS: '8000', PORT: '0', MIMI_TOKEN: TOKEN });
  const server = await startServer(
    { ...config, token: TOKEN, host: '127.0.0.1', port: 0, localPcTools: false },
    {
      settings: parseSettings({ model: 'test/chat' }, {}),
      catalog: new ModelCatalog(),
      models: fakeModels({ chat: scriptedModel([textStep('ok')]), small: replyingModel([{ text: 'nothing' }]), byModel: { mimi: model } }),
    },
  );
  return {
    server,
    url: `ws://127.0.0.1:${server.port}/ws`,
    root,
    async stop() {
      await server.close();
      fs.rmSync(root, { recursive: true, force: true });
    },
  };
}

/** The same two steps every time: one sign-in call, then the closing line. */
const loginModel = () =>
  scriptedModel([
    toolStep('browser_request_login', { url: 'https://site.test/login', reason: 'อ่านหน้าบัญชี' }),
    textStep('ล็อกอินเสร็จแล้ว อ่านหน้าต่อได้'),
  ]);

/** A UI client as the Windows app would be: built-in WebSocket, JSON frames. */
class Client {
  readonly received: ServerMessage[] = [];
  private readonly waiters: Array<() => void> = [];
  private readonly socket: WebSocket;

  private constructor(socket: WebSocket) {
    this.socket = socket;
    socket.addEventListener('message', (event) => {
      this.received.push(JSON.parse(String(event.data)) as ServerMessage);
      this.waiters.splice(0).forEach((wake) => wake());
    });
  }

  static async open(url: string): Promise<Client> {
    const socket = new WebSocket(url);
    const client = new Client(socket);
    await new Promise<void>((resolve, reject) => {
      socket.addEventListener('open', () => resolve());
      socket.addEventListener('error', () => reject(new Error('connection failed')));
    });
    client.send({ type: 'hello', role: 'client', token: TOKEN, name: 'test' });
    return client;
  }

  send(message: unknown): void {
    this.socket.send(JSON.stringify(message));
  }

  async waitFor<T extends ServerMessage>(match: (message: ServerMessage) => message is T, timeoutMs = 8000): Promise<T> {
    const deadline = Date.now() + timeoutMs;
    for (;;) {
      const found = this.received.find(match);
      if (found) return found;
      if (Date.now() > deadline) throw new Error(`timed out; received: ${this.received.map((message) => message.type).join(', ')}`);
      await new Promise<void>((resolve) => {
        const timer = setTimeout(resolve, deadline - Date.now());
        this.waiters.push(() => {
          clearTimeout(timer);
          resolve();
        });
      });
    }
  }

  events(): AgentEvent[] {
    return this.received.flatMap((message) => (message.type === 'event' ? [message.event] : []));
  }

  close(): void {
    this.socket.close();
  }
}

test('over the wire: the card goes up on every client, its button ends the wait, and PC offline says so', async () => {
  // First without the PC agent: the permission is granted, the tool answers "PC offline" like every other PC tool (WP5 5e).
  {
    const booted = await bootWithPc(loginModel());
    const client = await Client.open(booted.url);
    await client.waitFor((message): message is Extract<ServerMessage, { type: 'welcome' }> => message.type === 'welcome');
    try {
      client.send({ type: 'send', text: 'ช่วยล็อกอินหน้าบัญชี' });
      const asked = await client.waitFor(
        (message): message is Extract<ServerMessage, { type: 'event' }> => message.type === 'event' && message.event.type === 'permission-request',
      );
      client.send({
        type: 'permission-response',
        requestId: (asked.event as Extract<AgentEvent, { type: 'permission-request' }>).request.id,
        allow: true,
      });
      await client.waitFor(
        (message): message is Extract<ServerMessage, { type: 'event' }> => message.type === 'event' && message.event.type === 'run-finish',
      );
      const failed = client
        .events()
        .find((event): event is Extract<AgentEvent, { type: 'tool-result' }> => event.type === 'tool-result');
      assert.ok(failed, 'the tool call did run');
      assert.equal(failed.result.ok, false);
      assert.match(failed.result.output, /PC offline/);
    } finally {
      client.close();
      await booted.stop();
    }
  }

  // Now with the PC agent connected and a scripted browser behind it.
  const booted = await bootWithPc(loginModel());
  const browser = fakeSession();
  setBrowserSession(browser);
  const client = await Client.open(booted.url);
  await client.waitFor((message): message is Extract<ServerMessage, { type: 'welcome' }> => message.type === 'welcome');
  const pc = new PcAgent({ url: booted.url, token: TOKEN, allowedDirs: [], name: 'test-pc', reconnect: false });
  pc.start();
  try {
    await client.waitFor((message): message is Extract<ServerMessage, { type: 'pc-status' }> => message.type === 'pc-status' && message.online);

    client.send({ type: 'send', text: 'ช่วยล็อกอินหน้าบัญชี' });
    // The permission system asks about the network call first; nothing runs before that.
    const asked = await client.waitFor(
      (message): message is Extract<ServerMessage, { type: 'event' }> => message.type === 'event' && message.event.type === 'permission-request',
    );
    const request = (asked.event as Extract<AgentEvent, { type: 'permission-request' }>).request;
    assert.deepEqual({ tool: request.tool, risk: request.risk, agent: request.agent }, { tool: 'browser_request_login', risk: 'network', agent: 'mimi' });
    assert.ok(!browser.calls.includes('open:https://site.test/login'), 'nothing opened before approval');
    client.send({ type: 'permission-response', requestId: request.id, allow: true });

    const card = await client.waitFor((message): message is Extract<ServerMessage, { type: 'pc-login-request' }> => message.type === 'pc-login-request');
    assert.deepEqual(
      { url: card.request.url, reason: card.request.reason, agent: card.request.agent, pcName: card.request.pcName },
      { url: 'https://site.test/login', reason: 'อ่านหน้าบัญชี', agent: 'mimi', pcName: 'test-pc' },
    );
    // The window is up; the user types their password in it.
    await new Promise((resolve) => setTimeout(resolve, 50));
    assert.ok(browser.calls.includes('showWindow'), `the window was made visible, got: ${browser.calls.join(', ')}`);
    assert.ok(browser.calls.includes('open:https://site.test/login'), 'the page went up on the PC');

    // A client that connects while the wait is running is replayed the card (welcome.pcLogins).
    const late = await Client.open(booted.url);
    const welcome = await late.waitFor((message): message is Extract<ServerMessage, { type: 'welcome' }> => message.type === 'welcome');
    assert.deepEqual(welcome.pcLogins?.map((login) => login.id), [card.request.id]);

    // The card's "finished" button: pc-login-done travels to the PC and ends the wait.
    client.send({ type: 'pc-login-done', id: card.request.id, outcome: 'done' });
    const done = await client.waitFor((message): message is Extract<ServerMessage, { type: 'pc-login-done' }> => message.type === 'pc-login-done');
    assert.deepEqual({ id: done.id, outcome: done.outcome }, { id: card.request.id, outcome: 'done' });
    const finished = await client.waitFor(
      (message): message is Extract<ServerMessage, { type: 'event' }> => message.type === 'event' && message.event.type === 'run-finish',
    );
    assert.equal(finished.event.type, 'run-finish');
    const result = client.events().find((event): event is Extract<AgentEvent, { type: 'tool-result' }> => event.type === 'tool-result');
    assert.ok(result, 'the tool call did run');
    assert.equal(result.result.ok, true);
    assert.match(result.result.output, /user has signed in at https:\/\/site\.test\/login/);
    assert.doesNotMatch(result.result.output, /Sign in|Please sign in/);

    // A late press finds nothing, and a client that connects after sees no card.
    client.send({ type: 'pc-login-done', id: card.request.id, outcome: 'cancel' });
    await new Promise((resolve) => setTimeout(resolve, 50));
    const after = await Client.open(booted.url);
    const welcomeAfter = await after.waitFor((message): message is Extract<ServerMessage, { type: 'welcome' }> => message.type === 'welcome');
    assert.deepEqual(welcomeAfter.pcLogins, []);
    after.close();
    late.close();
  } finally {
    pc.stop();
    client.close();
    await booted.stop();
  }
});
