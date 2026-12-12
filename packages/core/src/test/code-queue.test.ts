import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import type { ClientMessage, ServerMessage } from '@mimi/shared';
import { buildCodeSessionAgent } from '../chat/code-session-agent.ts';
import type { CodeSession } from '../chat/code-session-store.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';
import { fakeModels, replyingModel, scriptedModel, textStep, toolStep } from './helpers.ts';

const TOKEN = 'code-queue-token';
const CATALOG = new ModelCatalog({ lab: { name: 'Lab', npm: '@ai-sdk/openai-compatible', api: 'http://127.0.0.1:1/v1', env: [], models: { flash: { name: 'Flash' } } } });

async function boot(chat: ReturnType<typeof scriptedModel>) {
  const parts = testCoreParts({ settings: { model: 'lab/flash', provider: { lab: {} } } });
  const server = await startServer(
    { ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 },
    { settings: parts.settings, catalog: CATALOG, models: fakeModels({ chat, small: replyingModel([{ text: 'nothing' }]) }) },
  );
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  const inbox: ServerMessage[] = [];
  socket.addEventListener('message', (event) => void inbox.push(JSON.parse(String(event.data)) as ServerMessage));
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  socket.send(JSON.stringify({ type: 'hello', role: 'client', token: TOKEN }));
  const send = (message: ClientMessage) => socket.send(JSON.stringify(message));
  const until = async <T extends ServerMessage['type']>(type: T, match: (reply: Extract<ServerMessage, { type: T }>) => boolean = () => true, from = 0) => {
    const deadline = Date.now() + 8000;
    while (Date.now() < deadline) {
      const found = inbox.slice(from).find((reply): reply is Extract<ServerMessage, { type: T }> => reply.type === type && match(reply as never));
      if (found) return found;
      await new Promise((resolve) => setTimeout(resolve, 20));
    }
    throw new Error(`no "${type}" frame; got ${inbox.slice(from).map((reply) => reply.type).join(', ')}`);
  };
  const ask = async <T extends ServerMessage['type']>(message: ClientMessage, type: T, match?: (reply: Extract<ServerMessage, { type: T }>) => boolean) => {
    const from = inbox.length;
    send(message);
    return until(type, match, from);
  };
  await until('welcome');
  const allowed = parts.config.allowedDirs[0]!;
  const project = path.join(allowed, 'shop');
  const assets = path.join(allowed, 'assets');
  fs.mkdirSync(project, { recursive: true });
  fs.mkdirSync(assets, { recursive: true });
  return {
    inbox, send, ask, until, project, assets, allowed,
    async stop() {
      socket.close();
      await server.close();
      fs.rmSync(parts.root, { recursive: true, force: true });
    },
  };
}

type App = Awaited<ReturnType<typeof boot>>;
const history = async (app: App, id: number) => (await app.ask({ type: 'code-open', id }, 'code-history', (frame) => frame.id === id)).messages.map((m) => [m.role, m.text]);

/** A session whose first turn stops at a permission question, so it stays busy until the test answers. */
async function busySession(app: App) {
  const session = (await app.ask({ type: 'code-session-create', folder: app.project, mode: 'manual' }, 'code-session')).session;
  const from = app.inbox.length;
  app.send({ type: 'code-send', id: session.id, text: 'first' });
  const asked = await app.until('code-event', (frame) => frame.id === session.id && frame.event.type === 'permission-request', from);
  const requestId = (asked.event as { request: { id: string } }).request.id;
  return { session, answer: () => app.send({ type: 'permission-response', requestId, allow: true, scope: 'once' }) };
}

const write = () => toolStep('write_file', { path: 'a.txt', content: 'x' }, 'w');

test('a message sent with "queue" while a session works waits, then runs by itself after the turn ends well', async () => {
  const app = await boot(scriptedModel([write(), textStep('one'), textStep('two')]));
  try {
    const { session, answer } = await busySession(app);
    const queued = await app.ask({ type: 'code-send', id: session.id, text: 'second', clientId: 'q-1', queue: true }, 'code-queue');
    assert.deepEqual(queued.items.map((item) => [item.text, item.paused]), [['second', false]]);

    const from = app.inbox.length;
    answer();
    const second = await app.until('code-message', (frame) => frame.id === session.id && frame.message.text === 'second', from);
    assert.equal(second.message.clientId, 'q-1');
    await app.until('code-turn-messages', (frame) => frame.id === session.id && frame.messages.some((m) => m.text === 'two'), from);
    assert.deepEqual((await app.ask({ type: 'code-open', id: session.id }, 'code-queue')).items, []);
  } finally {
    await app.stop();
  }
});

test('stopping a turn holds the queue until it is resumed; a held message can be taken out', async () => {
  const app = await boot(scriptedModel([write(), textStep('two')]));
  try {
    const { session } = await busySession(app);
    await app.ask({ type: 'code-send', id: session.id, text: 'second', queue: true }, 'code-queue');
    await app.ask({ type: 'code-send', id: session.id, text: 'third', queue: true }, 'code-queue', (frame) => frame.items.length === 2);

    const from = app.inbox.length;
    app.send({ type: 'code-abort', id: session.id });
    await app.until('code-sessions', (frame) => frame.sessions.find((s) => s.id === session.id)?.running === false, from);
    const held = await app.until('code-queue', (frame) => frame.id === session.id, from);
    assert.deepEqual(held.items.map((item) => [item.text, item.paused]), [['second', true], ['third', true]]);
    assert.ok(!app.inbox.slice(from).some((frame) => frame.type === 'code-message'), 'nothing started after the stop');

    const left = await app.ask({ type: 'code-queue-cancel', id: session.id, queueId: held.items[1]!.id }, 'code-queue');
    assert.deepEqual(left.items.map((item) => item.text), ['second']);

    const resumed = app.inbox.length;
    app.send({ type: 'code-queue-resume', id: session.id });
    await app.until('code-turn-messages', (frame) => frame.id === session.id && frame.messages.some((m) => m.text === 'two'), resumed);
  } finally {
    await app.stop();
  }
});

test('a fork with words leaves out the running turn and sends the words in the copy', async () => {
  const app = await boot(scriptedModel([textStep('hello'), write(), textStep('from the fork'), textStep('done')]));
  try {
    const session = (await app.ask({ type: 'code-session-create', folder: app.project, mode: 'manual', extraFolders: [app.assets] }, 'code-session')).session;
    const first = app.inbox.length;
    app.send({ type: 'code-send', id: session.id, text: 'hi' });
    await app.until('code-turn-messages', (frame) => frame.id === session.id, first);
    const busy = app.inbox.length;
    app.send({ type: 'code-send', id: session.id, text: 'long job' });
    await app.until('code-event', (frame) => frame.id === session.id && frame.event.type === 'permission-request', busy);

    const from = app.inbox.length;
    app.send({ type: 'code-session-fork', id: session.id, text: 'side question', clientId: 'f-1' });
    const fork = (await app.until('code-session', () => true, from)).session;
    assert.deepEqual([fork.parentId, fork.extraFolders], [session.id, [app.assets]]);
    await app.until('code-turn-messages', (frame) => frame.id === fork.id, from);
    assert.deepEqual(await history(app, fork.id), [['user', 'hi'], ['assistant', 'hello'], ['user', 'side question'], ['assistant', 'from the fork']]);
    // The original still waits at its question: stop it before the server goes.
    const stopping = app.inbox.length;
    app.send({ type: 'code-abort', id: session.id });
    await app.until('code-sessions', (frame) => frame.sessions.find((s) => s.id === session.id)?.running === false, stopping);
  } finally {
    await app.stop();
  }
});

test('added folders are checked like the project folder, never repeat it, and the agent is told about them', async () => {
  const app = await boot(scriptedModel([textStep('ok')]));
  try {
    const session = (await app.ask({ type: 'code-session-create', folder: app.project }, 'code-session')).session;
    assert.deepEqual(session.extraFolders, []);
    const changed = await app.ask(
      { type: 'code-session-update', id: session.id, extraFolders: [app.assets, app.project, app.assets] },
      'code-sessions',
      (frame) => (frame.sessions.find((s) => s.id === session.id)?.extraFolders?.length ?? 0) > 0,
    );
    assert.deepEqual(changed.sessions.find((s) => s.id === session.id)!.extraFolders, [app.assets]);

    const refused = await app.ask({ type: 'code-session-update', id: session.id, extraFolders: [path.join(app.allowed, 'missing')] }, 'error');
    assert.match(refused.message, /does not exist/);
    const outside = await app.ask({ type: 'code-session-create', folder: app.project, extraFolders: [path.parse(app.allowed).root] }, 'error');
    assert.ok(outside.message.length > 0);

    const prompt = buildCodeSessionAgent({ id: 1, folder: app.project, extraFolders: [app.assets], mode: 'build', model: '', title: '' } as unknown as CodeSession).systemPrompt;
    assert.ok(prompt.includes(app.assets));
    const plain = buildCodeSessionAgent({ id: 1, folder: app.project, extraFolders: [], mode: 'build', model: '', title: '' } as unknown as CodeSession).systemPrompt;
    assert.ok(!plain.includes('added these folders'));
  } finally {
    await app.stop();
  }
});
