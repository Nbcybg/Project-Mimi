import assert from 'node:assert/strict';
import fs from 'node:fs';
import { test } from 'node:test';
import type { AgentEvent, ClientInfo, ClientMessage, ServerMessage } from '@mimi/shared';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { hangingModel, testCoreParts } from './core-helpers.ts';
import { fakeModels, replyingModel, scriptedModel, textStep } from './helpers.ts';

// WP2a: cancel-send reaches a message in every state (not arrived yet, queued, running) and
// abort with nothing running drops the chat's waiting rows. The same clientId is the identity.

const TOKEN = 'cancel-token';
const CATALOG = new ModelCatalog({
  lab: {
    name: 'Lab',
    npm: '@ai-sdk/openai-compatible',
    api: 'http://127.0.0.1:1/v1',
    env: [],
    models: { flash: { name: 'Flash' } },
  },
});

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

async function boot(options: { model?: ReturnType<typeof hangingModel>; env?: NodeJS.ProcessEnv } = {}) {
  const saved = { ...process.env };
  Object.assign(process.env, options.env ?? {});
  const model = options.model ?? hangingModel();
  const parts = testCoreParts({ settings: { model: 'lab/flash', provider: { lab: {} } } });
  const server = await startServer(
    { ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 },
    {
      settings: parts.settings,
      catalog: CATALOG,
      models: fakeModels({ chat: model, small: replyingModel([{ text: 'nothing' }]) }),
    },
  );
  const clients: Array<{ socket: WebSocket; inbox: ServerMessage[]; send: (message: ClientMessage) => void }> = [];

  const connect = async (clientInfo?: ClientInfo) => {
    const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
    const inbox: ServerMessage[] = [];
    socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
    await new Promise<void>((resolve, reject) => {
      socket.addEventListener('open', () => resolve(), { once: true });
      socket.addEventListener('error', () => reject(new Error('socket failed')), { once: true });
    });
    const send = (message: ClientMessage) => socket.send(JSON.stringify(message));
    send({ type: 'hello', role: 'client', token: TOKEN, ...(clientInfo ? { client: clientInfo } : {}) });
    const entry = { socket, inbox, send };
    clients.push(entry);
    return entry;
  };

  /** Waits for a message that arrives after `from` (an inbox length taken before the action). */
  const waitFor = async <T extends ServerMessage['type']>(
    inbox: ServerMessage[],
    type: T,
    timeoutMs = 4000,
    match: (message: Extract<ServerMessage, { type: T }>) => boolean = () => true,
    from = 0,
  ): Promise<Extract<ServerMessage, { type: T }>> => {
    const deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      for (let index = from; index < inbox.length; index++) {
        const message = inbox[index]!;
        if (message.type === type && match(message as never)) return message as Extract<ServerMessage, { type: T }>;
      }
      await sleep(20);
    }
    throw new Error(`no "${type}"; got ${inbox.slice(from).map((message) => message.type).join(', ')}`);
  };

  /** Sends a request and waits for its answer, ignoring anything that came before it. */
  const ask = async <T extends ServerMessage['type']>(
    client: { inbox: ServerMessage[]; send: (message: ClientMessage) => void },
    message: ClientMessage,
    type: T,
    match: (reply: Extract<ServerMessage, { type: T }>) => boolean = () => true,
  ) => {
    const from = client.inbox.length;
    client.send(message);
    return waitFor(client.inbox, type, 4000, match, from);
  };

  const openChat = async (client: Awaited<ReturnType<typeof connect>>) =>
    (await ask(client, { type: 'chat-create', kind: 'group', agents: ['mimi', 'tim'] }, 'chat-history')).chat.id;

  return {
    server,
    connect,
    waitFor,
    ask,
    openChat,
    async stop() {
      for (const client of clients) client.socket.close();
      await server.close();
      fs.rmSync(parts.root, { recursive: true, force: true });
      for (const key of Object.keys(process.env)) if (!(key in saved)) delete process.env[key];
      Object.assign(process.env, saved);
    },
  };
}

test('cancel-send before chat-send: the late message never starts a turn, and a retry stays cancelled', async () => {
  const app = await boot({ model: scriptedModel([textStep('must not run')]) });
  try {
    const client = await app.connect();
    await app.waitFor(client.inbox, 'welcome');
    const chatId = await app.openChat(client);

    const cancelled = await app.ask(client, { type: 'cancel-send', chatId, clientId: 'early-1' }, 'chat-cancelled');
    assert.deepEqual([cancelled.chatId, cancelled.clientId, cancelled.state], [chatId, 'early-1', 'dropped']);

    // The link reordered them: chat-send comes after the cancel. It is a tombstone, not a turn.
    const late = await app.ask(client, { type: 'chat-send', chatId, text: 'มาช้า', clientId: 'early-1' }, 'chat-cancelled', (message) => message.clientId === 'early-1');
    assert.equal(late.state, 'dropped');
    await sleep(300);
    assert.ok(!client.inbox.some((message) => message.type === 'busy' && message.chatId === chatId), 'no turn may start');
    assert.ok(!client.inbox.some((message) => message.type === 'chat-event' && (message.event as AgentEvent).type === 'run-start'));

    // A client that did not see the cancel answer retries with the same id: still nothing runs.
    await app.ask(client, { type: 'chat-send', chatId, text: 'มาช้า', clientId: 'early-1' }, 'chat-cancelled', (message) => message.clientId === 'early-1');
    await sleep(300);
    assert.ok(!client.inbox.some((message) => message.type === 'chat-event' && (message.event as AgentEvent).type === 'run-start'));
    assert.equal((await app.ask(client, { type: 'queue-list' }, 'queue')).items.length, 0);
  } finally {
    await app.stop();
  }
});

test('cancel-send of a queued message drops its row, and no turn starts for it', async () => {
  const app = await boot(); // every turn hangs until it is aborted
  try {
    const client = await app.connect();
    await app.waitFor(client.inbox, 'welcome');
    const chatId = await app.openChat(client);

    const started = client.inbox.length;
    client.send({ type: 'chat-send', chatId, text: 'first', clientId: 'run-1' });
    await app.waitFor(client.inbox, 'chat-event', 4000, (message) => (message.event as AgentEvent).type === 'run-start', started);
    await app.ask(client, { type: 'chat-send', chatId, text: 'second', clientId: 'queued-1' }, 'queue', (message) => message.items.some((item) => item.clientId === 'queued-1'));

    const queued = await app.ask(client, { type: 'queue-list' }, 'queue');
    assert.equal(queued.items.find((item) => item.clientId === 'queued-1')!.status, 'waiting');

    const cancelled = await app.ask(client, { type: 'cancel-send', chatId, clientId: 'queued-1' }, 'chat-cancelled', (message) => message.clientId === 'queued-1');
    assert.equal(cancelled.state, 'dropped');
    assert.ok(!(await app.ask(client, { type: 'queue-list' }, 'queue')).items.some((item) => item.clientId === 'queued-1'));

    // Ending the running turn must not pull the cancelled one in.
    const beforeFinish = client.inbox.length;
    client.send({ type: 'abort', chatId });
    await app.waitFor(client.inbox, 'chat-event', 4000, (message) => (message.event as AgentEvent).type === 'run-finish', beforeFinish);
    await sleep(400);
    const starts = client.inbox.filter((message) => message.type === 'chat-event' && (message.event as AgentEvent).type === 'run-start');
    assert.equal(starts.length, 1, 'only the first message ever started');
    assert.ok(!client.inbox.some((message) => message.type === 'chat-message' && message.message.role === 'user' && message.message.text === 'second'));
  } finally {
    await app.stop();
  }
});

test('cancel-send aborts only the running turn that belongs to that clientId', async () => {
  const app = await boot();
  try {
    const client = await app.connect();
    await app.waitFor(client.inbox, 'welcome');
    const chatId = await app.openChat(client);

    const started = client.inbox.length;
    client.send({ type: 'chat-send', chatId, text: 'running', clientId: 'run-1' });
    await app.waitFor(client.inbox, 'chat-event', 4000, (message) => (message.event as AgentEvent).type === 'run-start', started);
    await app.ask(client, { type: 'chat-send', chatId, text: 'behind it', clientId: 'other-1' }, 'queue', (message) => message.items.some((item) => item.clientId === 'other-1'));

    // The queued message is cancelled: the running one keeps going.
    const dropped = await app.ask(client, { type: 'cancel-send', chatId, clientId: 'other-1' }, 'chat-cancelled', (message) => message.clientId === 'other-1');
    assert.equal(dropped.state, 'dropped');
    await sleep(400);
    assert.ok(!client.inbox.some((message) => message.type === 'chat-event' && (message.event as AgentEvent).type === 'run-finish'), 'the running turn was not stopped');

    // The running message is cancelled by its own id: now the turn is aborted.
    const beforeAbort = client.inbox.length;
    const aborted = await app.ask(client, { type: 'cancel-send', chatId, clientId: 'run-1' }, 'chat-cancelled', (message) => message.clientId === 'run-1');
    assert.equal(aborted.state, 'aborted');
    const finish = await app.waitFor(client.inbox, 'chat-event', 4000, (message) => (message.event as AgentEvent).type === 'run-finish', beforeAbort);
    assert.equal((finish.event as Extract<AgentEvent, { type: 'run-finish' }>).reason, 'aborted');
    await sleep(400);
    const starts = client.inbox.filter((message) => message.type === 'chat-event' && (message.event as AgentEvent).type === 'run-start');
    assert.equal(starts.length, 1, 'the cancelled queued message did not start after the abort');
  } finally {
    await app.stop();
  }
});

test('a message sent first with stops replaces the running answer and goes before the queue', async () => {
  const app = await boot(); // every turn hangs until it is aborted
  try {
    const client = await app.connect({ platform: 'windows', api: 3, caps: ['send-first'] });
    const welcome = await app.waitFor(client.inbox, 'welcome');
    assert.ok(welcome.caps?.includes('send-first'));
    const chatId = await app.openChat(client);
    const started = client.inbox.length;
    client.send({ type: 'chat-send', chatId, text: 'running', clientId: 'run-1' });
    await app.waitFor(client.inbox, 'chat-event', 4000, (message) => (message.event as AgentEvent).type === 'run-start', started);
    const running = (id: string) => (message: Extract<ServerMessage, { type: 'queue' }>) => message.items.some((item) => item.status === 'running' && item.clientId === id);
    for (const id of ['wait-1', 'wait-2']) client.send({ type: 'chat-send', chatId, text: id, clientId: id });

    const from = client.inbox.length;
    client.send({ type: 'chat-send', chatId, text: 'me now', clientId: 'now-1', first: true, stops: 'run-1' });
    assert.equal((await app.waitFor(client.inbox, 'chat-cancelled', 4000, (message) => message.clientId === 'run-1', from)).state, 'aborted');
    const queue = await app.waitFor(client.inbox, 'queue', 4000, running('now-1'), from);
    assert.deepEqual(queue.items.map((item) => item.clientId), ['now-1', 'wait-1', 'wait-2']);
    assert.ok(!client.inbox.some((message) => message.type === 'queue' && running('wait-1')(message)), 'nothing waiting started in between');

    // A late stop names a turn that is over, or one still waiting: neither is stopped or dropped.
    const late = client.inbox.length;
    client.send({ type: 'chat-send', chatId, text: 'late', clientId: 'late-1', stops: 'run-1' });
    client.send({ type: 'chat-send', chatId, text: 'late', clientId: 'late-2', stops: 'wait-2' });
    for (const id of ['run-1', 'wait-2']) assert.equal((await app.waitFor(client.inbox, 'chat-cancelled', 4000, (message) => message.clientId === id, late)).state, 'unknown');
    const after = await app.ask(client, { type: 'queue-list' }, 'queue');
    assert.deepEqual(after.items.map((item) => [item.clientId, item.status]), [['now-1', 'running'], ['wait-1', 'waiting'], ['wait-2', 'waiting'], ['late-1', 'waiting'], ['late-2', 'waiting']]);
    client.send({ type: 'cancel-send', chatId, clientId: 'now-1' });
    await app.waitFor(client.inbox, 'queue', 4000, running('wait-1'), late);
  } finally {
    await app.stop();
  }
});

test('abort with nothing running drops the chat waiting rows instead of starting them', async () => {
  const app = await boot();
  try {
    const client = await app.connect();
    await app.waitFor(client.inbox, 'welcome');
    // Four turns fill the server's slots; the fifth chat's row waits for one.
    const chats: number[] = [];
    for (let index = 0; index < 5; index++) chats.push(await app.openChat(client));
    assert.equal(new Set(chats).size, 5, 'five different chats');
    for (let index = 0; index < 4; index++) {
      const from = client.inbox.length;
      client.send({ type: 'chat-send', chatId: chats[index]!, text: `hold ${index}`, clientId: `hold-${index}` });
      await app.waitFor(client.inbox, 'chat-event', 8000, (message) => message.chatId === chats[index] && (message.event as AgentEvent).type === 'run-start', from);
    }
    const full = await app.ask(client, { type: 'queue-list' }, 'queue');
    assert.equal(full.items.filter((item) => item.status === 'running').length, 4, 'all four slots are taken');

    client.send({ type: 'chat-send', chatId: chats[4]!, text: 'waiting for a slot', clientId: 'slot-1' });
    await app.waitFor(client.inbox, 'queue', 4000, (message) => message.items.some((item) => item.clientId === 'slot-1' && item.status === 'waiting'));

    // No turn is running in this chat (it waits for a slot): abort means its waiting messages.
    client.send({ type: 'abort', chatId: chats[4]! });
    await app.waitFor(client.inbox, 'queue', 4000, (message) => !message.items.some((item) => item.clientId === 'slot-1'));

    // Free a slot: the waiting job must find nothing and start no turn.
    const from = client.inbox.length;
    client.send({ type: 'abort', chatId: chats[0]! });
    await sleep(700);
    assert.ok(!client.inbox.slice(from).some((message) => message.type === 'chat-event' && message.chatId === chats[4]));
    assert.ok(!client.inbox.slice(from).some((message) => message.type === 'busy' && message.chatId === chats[4]), 'not even a busy flash');
  } finally {
    await app.stop();
  }
});

test('abortOnDisconnect is off by default, and on (opt-in) stops a silent turn nobody can see', async () => {
  // Default: the turn keeps running after the asking device leaves.
  const off = await boot();
  try {
    const asking = await off.connect();
    await off.waitFor(asking.inbox, 'welcome');
    const observer = await off.connect();
    await off.waitFor(observer.inbox, 'welcome');
    const chatId = await off.openChat(asking);
    const from = observer.inbox.length;
    asking.send({ type: 'chat-send', chatId, text: 'silent', clientId: 'gone-1' });
    await off.waitFor(observer.inbox, 'chat-event', 4000, (message) => message.chatId === chatId && (message.event as AgentEvent).type === 'run-start', from);
    asking.socket.close();
    await sleep(1200);
    assert.ok(!observer.inbox.some((message) => message.type === 'chat-event' && message.chatId === chatId && (message.event as AgentEvent).type === 'run-finish'), 'off by default');
  } finally {
    await off.stop();
  }

  // Opt-in: after the grace, the silent turn is aborted.
  const on = await boot({ env: { MIMI_ABORT_ON_DISCONNECT: '1', MIMI_ABORT_ON_DISCONNECT_SECONDS: '0.3' } });
  try {
    const asking = await on.connect();
    await on.waitFor(asking.inbox, 'welcome');
    const observer = await on.connect();
    await on.waitFor(observer.inbox, 'welcome');
    const chatId = await on.openChat(asking);
    const from = observer.inbox.length;
    asking.send({ type: 'chat-send', chatId, text: 'silent', clientId: 'gone-2' });
    await on.waitFor(observer.inbox, 'chat-event', 4000, (message) => message.chatId === chatId && (message.event as AgentEvent).type === 'run-start', from);
    asking.socket.close();
    const finish = await on.waitFor(observer.inbox, 'chat-event', 4000, (message) => message.chatId === chatId && (message.event as AgentEvent).type === 'run-finish', from);
    assert.equal((finish.event as Extract<AgentEvent, { type: 'run-finish' }>).reason, 'aborted');
  } finally {
    await on.stop();
  }
});

test('abortOnDisconnect counts only the asking socket, and a client coming back keeps the turn', async () => {
  const app = await boot({ env: { MIMI_ABORT_ON_DISCONNECT: '1', MIMI_ABORT_ON_DISCONNECT_SECONDS: '0.4' } });
  const finished = (inbox: ServerMessage[], chatId: number, from: number) =>
    inbox.slice(from).some((message) => message.type === 'chat-event' && message.chatId === chatId && (message.event as AgentEvent).type === 'run-finish');
  try {
    const asking = await app.connect();
    await app.waitFor(asking.inbox, 'welcome');
    const observer = await app.connect();
    await app.waitFor(observer.inbox, 'welcome');
    const bystander = await app.connect();
    await app.waitFor(bystander.inbox, 'welcome');
    const chatId = await app.openChat(asking);
    // The asking app is in the background: nobody can see the chat.
    asking.send({ type: 'presence', chatId, visible: false });

    // Another device (or a PC agent / notify-only service) leaving does not stop someone else's turn.
    const from = observer.inbox.length;
    asking.send({ type: 'chat-send', chatId, text: 'silent', clientId: 'owner-1' });
    await app.waitFor(observer.inbox, 'chat-event', 4000, (message) => message.chatId === chatId && (message.event as AgentEvent).type === 'run-start', from);
    bystander.socket.close();
    await sleep(1000);
    assert.ok(!finished(observer.inbox, chatId, from), 'a bystander leaving stopped the turn');

    // The asker leaves, then a client says hello inside the grace (the same device on a new socket).
    asking.socket.close();
    await sleep(100);
    const back = await app.connect();
    await app.waitFor(back.inbox, 'welcome');
    await sleep(1000);
    assert.ok(!finished(observer.inbox, chatId, from), 'a client that came back lost its turn');

    // Stopping it by hand still works.
    await app.ask(back, { type: 'cancel-send', chatId, clientId: 'owner-1' }, 'chat-cancelled', (message) => message.clientId === 'owner-1' && message.state === 'aborted');
  } finally {
    await app.stop();
  }
});

test('an old client (no client info / caps) keeps working while a new one cancels', async () => {
  const app = await boot({ model: scriptedModel([textStep('ok')]) });
  try {
    const old = await app.connect(); // no `client` object: API 1 behaviour
    await app.waitFor(old.inbox, 'welcome');
    const fresh = await app.connect({ platform: 'android', version: '9', api: 3, caps: ['chat-delta'] });
    await app.waitFor(fresh.inbox, 'welcome');
    const chatId = await app.openChat(old);

    const from = old.inbox.length;
    old.send({ type: 'chat-send', chatId, text: 'old client', clientId: 'old-1' });
    await app.waitFor(old.inbox, 'chat-ack', 4000, (message) => message.clientId === 'old-1', from);
    await app.waitFor(old.inbox, 'chat-event', 4000, (message) => (message.event as AgentEvent).type === 'run-finish', from);

    // A cancel for someone else's message is answered only to the socket that asked.
    await app.ask(fresh, { type: 'cancel-send', chatId, clientId: 'old-1' }, 'chat-cancelled', (message) => message.clientId === 'old-1');
    await sleep(300);
    assert.ok(!old.inbox.some((message) => message.type === 'chat-cancelled'), 'an old client never sees the new frame');
  } finally {
    await app.stop();
  }
});

test('cancel-send with a malformed clientId is ignored silently (N4)', async () => {
  const app = await boot({ model: scriptedModel([textStep('ok')]) });
  try {
    const client = await app.connect();
    await app.waitFor(client.inbox, 'welcome');
    const chatId = await app.openChat(client);

    // Same shape rule as chat-send (1-120 of [\w.:-]): overlong, spaced or slashed
    // ids are not tombstones worth keeping for 15 minutes, so they get no answer.
    const from = client.inbox.length;
    client.send({ type: 'cancel-send', chatId, clientId: 'x'.repeat(121) });
    client.send({ type: 'cancel-send', chatId, clientId: 'bad id/with spaces' });
    client.send({ type: 'cancel-send', chatId, clientId: '' });
    await sleep(600);
    assert.ok(
      !client.inbox.slice(from).some((message) => message.type === 'chat-cancelled'),
      'a malformed clientId is skipped silently: no reply, no tombstone',
    );

    // The boundary that does fit the rule still cancels (tombstone, then dropped).
    const boundary = 'y'.repeat(120);
    const cancelled = await app.ask(client, { type: 'cancel-send', chatId, clientId: boundary }, 'chat-cancelled', (message) => message.clientId === boundary);
    assert.equal(cancelled.state, 'dropped');
  } finally {
    await app.stop();
  }
});
