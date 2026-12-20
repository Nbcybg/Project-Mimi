import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { ServerMessage } from '@mimi/shared';
import { WebSocket } from 'ws';
import { PeerLink } from '../server/peer-link.ts';

/** The bits of a WebSocket PeerLink uses, without a network. */
class FakeSocket {
  bufferedAmount = 0;
  readyState = WebSocket.OPEN;
  readonly sent: ServerMessage[] = [];
  /** What ws would run once each frame has left, in send order. */
  readonly callbacks: Array<() => void> = [];
  _socket = { bytesWritten: 0, writableLength: 0 };
  send(text: string, callback?: () => void): void {
    this.sent.push(JSON.parse(text) as ServerMessage);
    if (callback) this.callbacks.push(callback);
  }
}

const peerOf = (socket: FakeSocket, options: { caps?: string[]; notifyOnly?: boolean; now?: () => number } = {}) =>
  new PeerLink(socket as unknown as WebSocket, {
    caps: (options.caps ?? []) as never,
    ...(options.notifyOnly === undefined ? {} : { notifyOnly: options.notifyOnly }),
    ...(options.now ? { now: options.now } : {}),
  });

test('peer-link: queued data still moving keeps a slow client alive', () => {
  let now = 1_000;
  const socket = new FakeSocket();
  const peer = peerOf(socket, { now: () => now });
  // The first sample only sets the baseline.
  socket.bufferedAmount = 150_000;
  socket._socket.writableLength = 150_000;
  now += 30_000;
  assert.equal(peer.progress(), false);
  // Then the queue shrinks: that is progress.
  socket.bufferedAmount = 120_000;
  socket._socket.writableLength = 120_000;
  now += 30_000;
  assert.equal(peer.progress(), true, 'the queue shrank');
  now += 60_000;
  assert.equal(peer.stale(90_000), false, 'progress 60 s ago is inside the window');
  now += 30_000;
  // Nothing moved since: the queue is exactly where it was and no bytes were written.
  assert.equal(peer.progress(), false);
  assert.equal(peer.stale(90_000), true);
});

test('peer-link: bytes accepted by the socket count as progress even when the queue stays full', () => {
  let now = 1_000;
  const socket = new FakeSocket();
  const peer = peerOf(socket, { now: () => now });
  socket.bufferedAmount = 200_000;
  socket._socket.writableLength = 200_000;
  socket._socket.bytesWritten = 50_000;
  now += 30_000;
  assert.equal(peer.progress(), false, 'the first sample is only the baseline');
  // The client is still reading slowly: as many bytes leave the transport buffer
  // for the kernel as the server writes, so the queued amount stays put while
  // bytesWritten (and bytesWritten - queued) grow.
  socket._socket.bytesWritten = 230_000;
  now += 30_000;
  assert.equal(peer.progress(), true, 'the kernel took more bytes');
  now += 90_000;
  assert.equal(peer.stale(90_000), true, 'nothing in and nothing out for the window');
});

test('peer-link: a dead client the server keeps writing to is not progress (N1)', () => {
  // Regression for N1: once the peer stops reading and the kernel buffers are
  // full, every new frame grows both bufferedAmount/writableLength and
  // bytesWritten by the same amount. Counting raw bytesWritten would call
  // that "progress" forever and never cut the socket.
  let now = 1_000;
  const socket = new FakeSocket();
  const peer = peerOf(socket, { now: () => now });
  socket.bufferedAmount = 200_000;
  socket._socket.writableLength = 200_000;
  socket._socket.bytesWritten = 500_000;
  now += 30_000;
  assert.equal(peer.progress(), false, 'the first sample is only the baseline');
  for (let round = 0; round < 3; round += 1) {
    socket.bufferedAmount += 50_000;
    socket._socket.writableLength += 50_000;
    socket._socket.bytesWritten += 50_000;
    now += 30_000;
    assert.equal(peer.progress(), false, `round ${round + 1}: queued and written grew together, nothing left`);
  }
  assert.equal(peer.stale(90_000), true, 'no pong and nothing actually left for the window: stale');
});

test('peer-link: any message or pong resets the dead window', () => {
  let now = 1_000;
  const socket = new FakeSocket();
  const peer = peerOf(socket, { now: () => now });
  now += 80_000;
  peer.touch();
  now += 80_000;
  assert.equal(peer.stale(90_000), false);
  now += 20_000;
  assert.equal(peer.stale(90_000), true);
});

test('peer-link: text deltas merge for a chat-delta client and keep their order', () => {
  const socket = new FakeSocket();
  const peer = peerOf(socket, { caps: ['chat-delta'] });
  const delta = (text: string): Extract<ServerMessage, { type: 'chat-event' }> => ({ type: 'chat-event', chatId: 1, sessionId: 2, agent: 'mimi', event: { type: 'text-delta', text } });
  peer.chatEvent(delta('สวัสดี'));
  peer.chatEvent(delta('ค่ะ '));
  peer.chatEvent(delta('นายท่าน'));
  assert.equal(socket.sent.length, 0, 'nothing goes out before the timer or the flush');
  peer.flush();
  assert.equal(socket.sent.length, 1);
  const merged = socket.sent[0] as Extract<ServerMessage, { type: 'chat-event' }>;
  assert.deepEqual(merged.event, { type: 'text-delta', text: 'สวัสดีค่ะ นายท่าน' });
});

test('peer-link: thinking and a tool being written reach only a client that declared `thinking`', () => {
  const chatEvent = (event: Extract<ServerMessage, { type: 'chat-event' }>['event']): Extract<ServerMessage, { type: 'chat-event' }> => ({ type: 'chat-event', chatId: 1, sessionId: 2, agent: 'mimi', event });

  const socket = new FakeSocket();
  const peer = peerOf(socket, { caps: ['thinking'] });
  peer.chatEvent(chatEvent({ type: 'reasoning-delta', text: 'คิดอยู่' }));
  peer.chatEvent(chatEvent({ type: 'tool-input-start', id: 'c1', name: 'write_file' }));
  assert.deepEqual(
    socket.sent.map((message) => (message.type === 'chat-event' ? message.event : message.type)),
    [{ type: 'reasoning-delta', text: 'คิดอยู่' }, { type: 'tool-input-start', id: 'c1', name: 'write_file' }],
  );

  // Without the capability the client gets exactly what it got before: neither event.
  const plain = new FakeSocket();
  const old = peerOf(plain);
  old.chatEvent(chatEvent({ type: 'reasoning-delta', text: 'คิดอยู่' }));
  old.chatEvent(chatEvent({ type: 'tool-input-start', id: 'c1', name: 'write_file' }));
  old.flush();
  assert.equal(plain.sent.length, 0);
});

test('peer-link: reasoning deltas merge among themselves, never into the answer text', () => {
  const socket = new FakeSocket();
  const peer = peerOf(socket, { caps: ['chat-delta', 'thinking'] });
  const chatEvent = (event: Extract<ServerMessage, { type: 'chat-event' }>['event']) => peer.chatEvent({ type: 'chat-event', chatId: 1, sessionId: 2, agent: 'mimi', event });
  chatEvent({ type: 'reasoning-delta', text: 'คิด ' });
  chatEvent({ type: 'reasoning-delta', text: 'ต่อ' });
  chatEvent({ type: 'text-delta', text: 'ตอบ' });
  chatEvent({ type: 'reasoning-delta', text: 'อีก' });
  peer.flush();
  assert.deepEqual(
    socket.sent.map((message) => (message.type === 'chat-event' ? message.event : message.type)),
    [{ type: 'reasoning-delta', text: 'คิด ต่อ' }, { type: 'text-delta', text: 'ตอบ' }, { type: 'reasoning-delta', text: 'อีก' }],
    'the order of thinking and answering is kept',
  );
});

test('peer-link: a non-delta event flushes the text before it; a plain client gets every delta', () => {
  const socket = new FakeSocket();
  const peer = peerOf(socket, { caps: ['chat-delta'] });
  peer.chatEvent({ type: 'chat-event', chatId: 1, sessionId: 2, agent: 'mimi', event: { type: 'text-delta', text: 'a' } });
  peer.chatEvent({ type: 'chat-event', chatId: 1, sessionId: 2, agent: 'mimi', event: { type: 'text-delta', text: 'b' } });
  peer.chatEvent({ type: 'chat-event', chatId: 1, sessionId: 2, agent: 'mimi', event: { type: 'run-finish', traceId: 't', reason: 'stop', rounds: 1, usage: { inputTokens: 0, outputTokens: 0, cachedTokens: 0, costUsd: 0 }, contextTokens: 0, text: 'ab' } });
  assert.deepEqual(
    socket.sent.map((message) => (message.type === 'chat-event' ? message.event.type : message.type)),
    ['text-delta', 'run-finish'],
  );

  const plain = new FakeSocket();
  const old = peerOf(plain);
  old.chatEvent({ type: 'chat-event', chatId: 1, sessionId: 2, agent: 'mimi', event: { type: 'text-delta', text: 'a' } });
  old.chatEvent({ type: 'chat-event', chatId: 1, sessionId: 2, agent: 'mimi', event: { type: 'text-delta', text: 'b' } });
  assert.equal(plain.sent.length, 2, 'an old client keeps one frame per delta');
});

test('peer-link: subscription and notify-only filters', () => {
  const socket = new FakeSocket();
  const peer = peerOf(socket, { caps: ['chat-subscribe'] });
  assert.equal(peer.subscribed(1), false, 'nothing subscribed yet');
  peer.chatId = 1;
  assert.equal(peer.subscribed(1), true);
  assert.equal(peer.subscribed(2), false);

  const quiet = peerOf(new FakeSocket(), { notifyOnly: true });
  assert.equal(quiet.accepts({ type: 'notification', notification: { kind: 'info', title: 'a', body: 'b' } }), true);
  assert.equal(quiet.accepts({ type: 'error', message: 'x' }), true);
  assert.equal(quiet.accepts({ type: 'chats', chats: [] }), false);
  assert.equal(quiet.accepts({ type: 'chat-event', chatId: 1, sessionId: 1, agent: 'a', event: { type: 'text-delta', text: 'x' } }), false);
});

test('peer-link: a full queue keeps only the newest snapshot per type', () => {
  const socket = new FakeSocket();
  const peer = peerOf(socket);
  socket.bufferedAmount = 128 * 1024;
  assert.equal(peer.canSend({ type: 'chats', chats: [] }), false);
  assert.equal(peer.canSend({ type: 'chats', chats: [{ id: 7, kind: 'direct', title: 't', agents: ['a'], lastMessageAt: null, preview: '', unread: false }] }), false);
  // A real event is never parked.
  assert.equal(peer.canSend({ type: 'error', message: 'x' }), true);
  socket.bufferedAmount = 0;
  peer.pump();
  const sent = socket.sent.filter((message): message is Extract<ServerMessage, { type: 'chats' }> => message.type === 'chats');
  assert.equal(sent.length, 1, 'the older snapshot was replaced, not queued twice');
  assert.equal(sent[0]!.chats[0]!.id, 7);
});

test('peer-link: parked snapshots go out when the frame before them has left, without a drain event', () => {
  const socket = new FakeSocket();
  const peer = peerOf(socket);
  // A big frame first: ws gets a callback that runs once it has left.
  peer.send({ type: 'error', message: 'x'.repeat(4096) });
  assert.equal(socket.callbacks.length, 1);
  socket.bufferedAmount = 128 * 1024;
  assert.equal(peer.canSend({ type: 'chats', chats: [] }), false, 'parked while the queue is full');
  // The callback while the queue is still full sends nothing and keeps the snapshot.
  socket.callbacks[0]!();
  assert.equal(socket.sent.filter((message) => message.type === 'chats').length, 0);
  socket.bufferedAmount = 0;
  socket.callbacks[0]!();
  assert.equal(socket.sent.filter((message) => message.type === 'chats').length, 1, 'the parked snapshot went out without a drain event');
});

test('peer-link: a steady stream of deltas still goes out every ~180 ms, not only when it stops', async () => {
  // Regression: the timer was re-armed on every delta, so text sent every 25 ms waited
  // for the end of the turn (found by agent B through slow-link).
  const socket = new FakeSocket();
  const peer = peerOf(socket, { caps: ['chat-delta'] });
  const started = Date.now();
  const frameTimes: number[] = [];
  const send = socket.send.bind(socket);
  socket.send = (text: string) => {
    frameTimes.push(Date.now() - started);
    send(text);
  };
  for (let at = 0; at < 40; at += 1) {
    peer.chatEvent({ type: 'chat-event', chatId: 1, sessionId: 1, agent: 'mimi', event: { type: 'text-delta', text: `${at},` } });
    await new Promise((resolve) => setTimeout(resolve, 25));
  }
  const duringStream = frameTimes.filter((at) => at < 950).length;
  peer.flush();
  assert.ok(duringStream >= 3, `frames while streaming: ${frameTimes.join(', ')}`);
  assert.ok(frameTimes.length < 20, `deltas are still merged: ${frameTimes.length} frames`);
  const text = socket.sent.map((message) => (message.type === 'chat-event' && message.event.type === 'text-delta' ? message.event.text : '')).join('');
  assert.equal(text, Array.from({ length: 40 }, (_, at) => `${at},`).join(''));
});

test('peer-link: parked snapshots keep one per agent, merge ui, and never roll a client back', () => {
  const socket = new FakeSocket();
  const peer = peerOf(socket);
  socket.bufferedAmount = 128 * 1024;
  const status = (agent: string, mood: string) => ({ type: 'status', agent, status: { mood } }) as unknown as ServerMessage;
  assert.equal(peer.canSend(status('a', 'happy')), false);
  assert.equal(peer.canSend(status('b', 'sad')), false);
  assert.equal(peer.canSend(status('a', 'calm')), false);
  assert.equal(peer.canSend({ type: 'ui', values: { x: '1', y: '1' } }), false);
  assert.equal(peer.canSend({ type: 'ui', values: { y: '2' } }), false);
  // A frame that confirms a save is what a client waits for: never parked.
  assert.equal(peer.canSend({ type: 'settings', settings: {} as never, saved: true }), true);
  // An older parked list must not arrive after a newer one sent straight away (a reply).
  assert.equal(peer.canSend({ type: 'chats', chats: [] }), false);
  peer.send({ type: 'chats', chats: [{ id: 9, kind: 'direct', title: 'new', agents: ['a'], lastMessageAt: null, preview: '', unread: false }] });
  socket.bufferedAmount = 0;
  peer.pump();
  const statuses = socket.sent.filter((message) => message.type === 'status') as Array<{ agent: string; status: { mood: string } }>;
  assert.deepEqual(statuses.map((entry) => `${entry.agent}:${entry.status.mood}`), ['a:calm', 'b:sad']);
  const ui = socket.sent.filter((message) => message.type === 'ui') as Array<{ values: Record<string, string> }>;
  assert.deepEqual(ui.map((entry) => entry.values), [{ x: '1', y: '2' }]);
  const chats = socket.sent.filter((message) => message.type === 'chats') as Array<{ chats: unknown[] }>;
  assert.equal(chats.length, 1, 'the parked empty list was dropped');
  assert.equal(chats[0]!.chats.length, 1);
});

test('peer-link: notify-only gets errors meant for it, not a failed turn of some chat', () => {
  const quiet = peerOf(new FakeSocket(), { notifyOnly: true });
  assert.equal(quiet.accepts({ type: 'error', message: 'turn failed', chatId: 3 }), false);
  assert.equal(quiet.accepts({ type: 'error', message: 'job failed', codeId: 2 }), false);
  assert.equal(quiet.accepts({ type: 'ui', values: { a: '1' } }), false);
});
