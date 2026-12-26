import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import type { ClientMessage, QueuedTurnView, ServerMessage } from '@mimi/shared';
import type { MockLanguageModelV4 } from 'ai/test';
import { TurnQueueStore } from '../chat/turn-queue.ts';
import { openDb } from '../db/db.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { hangingModel, reactiveModel, testCoreParts } from './core-helpers.ts';
import { fakeModels, replyingModel, textStep } from './helpers.ts';

const TOKEN = 'queue-token';

test('turn queue: first in, first out; pause keeps the order; leftovers wait for the user', () => {
  const store = new TurnQueueStore(openDb(':memory:'));
  const add = (text: string, chatId = 1) => store.add(chatId, { text, attachments: [], clientId: `c-${text}` });
  const a = add('a');
  add('b');
  add('other', 2);
  assert.equal(store.claimNext(1)!.payload.text, 'a');
  assert.equal(store.pause(1), 1, 'the running one goes on');
  assert.equal(add('c').status, 'paused', 'a new message does not overtake a paused queue');
  assert.equal(store.claimNext(1), undefined);
  assert.equal(store.claimNext(2)!.payload.text, 'other', 'chats are independent');
  assert.equal(store.resume(1), 2);
  assert.equal(store.claimNext(1)!.payload.text, 'b');
  store.setMessage(a.id, 99);

  assert.deepEqual(store.recover(), { held: 1, interrupted: 3 });
  assert.deepEqual(store.list(1).map((item) => [item.payload.text, item.status, item.messageId]), [['a', 'interrupted', 99], ['b', 'interrupted', undefined], ['c', 'held', undefined]]);
  assert.equal(add('d').status, 'waiting', 'what is left over does not block new messages');
  assert.equal(store.claimNext(1)!.payload.text, 'd');
  assert.ok(store.hasClient('c-a'));
  assert.equal(store.resume(1, a.id), 1);
  assert.equal(store.get(a.id)!.messageId, undefined);
  assert.equal(store.resume(2, a.id), 0, 'a row is only resumed through its own chat');
  assert.equal(store.removeChat(1), 4);
});

test('turn queue: a message sent to go first runs before those waiting, even in a paused queue', () => {
  const store = new TurnQueueStore(openDb(':memory:'));
  const add = (text: string, first = false) => store.add(1, { text, attachments: [], ...(first ? { first } : {}) });
  add('a');
  assert.equal(store.claimNext(1)!.payload.text, 'a');
  add('b');
  add('c');
  add('now', true);
  add('and now', true);
  assert.deepEqual(['1', '2', '3', '4'].map(() => store.claimNext(1)!.payload.text), ['now', 'and now', 'b', 'c']);

  add('d');
  store.pause(1);
  assert.equal(add('e').status, 'paused');
  assert.equal(add('first', true).status, 'waiting');
  assert.equal(store.claimNext(1)!.payload.text, 'first');
  assert.equal(store.claimNext(1), undefined, 'what the user paused stays paused');
});

/** A test project that is removed once every server started on it is closed. */
function project(t: TestContext) {
  const parts = Object.assign(testCoreParts(), { stops: [] as Array<() => Promise<void>> });
  t.after(async () => {
    for (const stop of parts.stops) await stop();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  return parts;
}

async function boot(parts: ReturnType<typeof project>, model: MockLanguageModelV4) {
  const server = await startServer(
    { ...parts.config, dbPath: path.join(parts.root, 'queue.db'), token: TOKEN, host: '127.0.0.1', port: 0 },
    { settings: parts.settings, catalog: new ModelCatalog(), models: fakeModels({ chat: model, small: replyingModel([{ text: 'nothing' }]), byModel: { mimi: model } }) },
  );
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  const inbox: ServerMessage[] = [];
  socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  const send = (message: ClientMessage) => socket.send(JSON.stringify(message));
  send({ type: 'hello', role: 'client', token: TOKEN });
  const until = async <T>(read: () => T | undefined | false, what: string): Promise<T> => {
    const deadline = Date.now() + 10_000;
    while (Date.now() < deadline) {
      const value = read();
      if (value) return value;
      await new Promise((resolve) => setTimeout(resolve, 20));
    }
    throw new Error(`timed out: ${what}; got ${inbox.map((message) => message.type).join(', ')}`);
  };
  const lastQueue = () => inbox.findLast((message) => message.type === 'queue') as Extract<ServerMessage, { type: 'queue' }> | undefined;
  const queueIs = (check: (items: QueuedTurnView[]) => boolean, what: string) => until(() => {
    const queue = lastQueue();
    return queue && check(queue.items) ? queue.items : undefined;
  }, what);
  let open = true;
  const stop = async () => {
    if (!open) return;
    open = false;
    socket.close();
    await server.close();
  };
  parts.stops.push(stop);
  return { server, inbox, send, until, queueIs, stop };
}

const shape = (items: QueuedTurnView[]) => items.map((item) => [item.text, item.status, item.sent]);
const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

test('server: queued messages survive a restart, wait for the user, then run in order', async (t) => {
  const parts = project(t);
  const first = await boot(parts, hangingModel());
  first.send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
  const chatId = await first.until(() => (first.inbox.find((message) => message.type === 'chat-history') as { chat: { id: number } } | undefined)?.chat.id, 'chat');
  first.send({ type: 'chat-send', chatId, text: 'one', clientId: 'q-1' });
  await first.until(() => first.inbox.some((message) => message.type === 'chat-message' && message.message.text === 'one'), 'first message stored');
  first.send({ type: 'chat-send', chatId, text: 'two', clientId: 'q-2' });
  first.send({ type: 'chat-send', chatId, text: 'three', clientId: 'q-3' });
  await first.queueIs((items) => same(shape(items), [['one', 'running', true], ['two', 'waiting', false], ['three', 'waiting', false]]), 'three queued');
  await first.stop();

  const seen: string[] = [];
  const answering = reactiveModel((prompt) => {
    const asked = [...prompt.matchAll(/"(one|two|three|four)"/g)].at(-1)?.[1] ?? '?';
    seen.push(asked);
    return textStep(`re:${asked}`);
  });
  const second = await boot(parts, answering);
  // A client that connects is told what is stopped; nothing has run by itself.
  await second.queueIs((items) => same(shape(items), [['one', 'interrupted', true], ['two', 'held', false], ['three', 'held', false]]), 'left over');
  assert.deepEqual(seen, []);
  // A phone that is not sure "two" arrived sends it again: it is the same message.
  second.send({ type: 'chat-send', chatId, text: 'two', clientId: 'q-2' });
  await second.until(() => second.inbox.some((message) => message.type === 'chat-ack' && message.duplicate === true), 'duplicate ack');

  // A new message is not stuck behind the leftovers.
  second.send({ type: 'chat-send', chatId, text: 'four', clientId: 'q-4' });
  await second.until(() => second.inbox.some((message) => message.type === 'chat-turn-messages'), 'four answered');
  await second.queueIs((items) => items.length === 3, 'four left the queue');
  assert.deepEqual(seen, ['four']);

  const held = (await second.queueIs((items) => items.length === 3, 'still three'));
  second.send({ type: 'queue-cancel', id: held[0]!.id });
  await second.queueIs((items) => same(shape(items), [['two', 'held', false], ['three', 'held', false]]), 'interrupted dropped');
  second.send({ type: 'queue-resume', chatId });
  await second.queueIs((items) => items.length === 0, 'all run');
  assert.deepEqual(seen, ['four', 'two', 'three']);
});

test('server: pause holds what is waiting, cancel stops what is running, a deleted chat takes its queue', async (t) => {
  const parts = project(t);
  const app = await boot(parts, hangingModel());
  app.send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
  const chatId = await app.until(() => (app.inbox.find((message) => message.type === 'chat-history') as { chat: { id: number } } | undefined)?.chat.id, 'chat');
  app.send({ type: 'chat-send', chatId, text: 'one' });
  app.send({ type: 'chat-send', chatId, text: 'two' });
  await app.queueIs((items) => items.length === 2 && items[0]!.status === 'running' && items[0]!.sent, 'running');
  app.send({ type: 'queue-pause', chatId });
  await app.queueIs((items) => items[1]?.status === 'paused', 'paused');
  app.send({ type: 'chat-send', chatId, text: 'three' });
  const items = await app.queueIs((list) => list.length === 3, 'three joins the pause');
  assert.deepEqual(items.map((item) => item.status), ['running', 'paused', 'paused']);

  app.send({ type: 'queue-cancel', id: items[0]!.id });
  await app.queueIs((list) => same(list.map((item) => item.text), ['two', 'three']), 'running stopped, paused stay put');
  app.send({ type: 'chat-delete', chatId });
  await app.queueIs((list) => list.length === 0, 'chat gone');
});
