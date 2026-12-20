import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import zlib from 'node:zlib';
import { API_VERSION, type AgentEvent, type ClientInfo, type ClientMessage, type ServerMessage } from '@mimi/shared';
import { simulateReadableStream } from 'ai';
import { MockLanguageModelV4 } from 'ai/test';
import { WebSocket as WsClient } from 'ws';
import { renderIconPng } from '../app/icon.ts';
import { decodePng, imageVariant } from '../server/image-resize.ts';
import { startServer } from '../server/server.ts';
import { UploadSessions } from '../server/upload-sessions.ts';
import { testCoreParts } from './core-helpers.ts';
import { scriptedModel, textStep } from './helpers.ts';

const TOKEN = 'realtime-token';

interface Hello {
  token?: string;
  name?: string;
  client?: ClientInfo;
  notifyOnly?: boolean;
}

/** A UI client over ws (so a test can choose whether to offer perMessageDeflate). */
class Client {
  readonly received: ServerMessage[] = [];
  readonly socket: WsClient;
  private readonly waiters: Array<() => void> = [];
  closeCode: number | null = null;

  private constructor(socket: WsClient) {
    this.socket = socket;
    socket.on('message', (data) => {
      this.received.push(JSON.parse(String(data)) as ServerMessage);
      this.waiters.splice(0).forEach((wake) => wake());
    });
    socket.on('close', (code) => {
      this.closeCode = code;
      this.waiters.splice(0).forEach((wake) => wake());
    });
  }

  static async open(url: string, hello: Hello = {}, options: { deflate?: boolean } = {}): Promise<Client> {
    const socket = new WsClient(url, { perMessageDeflate: options.deflate ?? false });
    const client = new Client(socket);
    await new Promise<void>((resolve, reject) => {
      socket.once('open', () => resolve());
      socket.once('error', (error) => reject(error));
    });
    client.send({
      type: 'hello',
      role: 'client',
      token: hello.token ?? TOKEN,
      ...(hello.name ? { name: hello.name } : {}),
      ...(hello.client ? { client: hello.client } : {}),
      ...(hello.notifyOnly ? { notifyOnly: true } : {}),
    });
    return client;
  }

  send(message: ClientMessage): void {
    this.socket.send(JSON.stringify(message));
  }

  async waitFor<T extends ServerMessage['type']>(
    type: T,
    match: (message: Extract<ServerMessage, { type: T }>) => boolean = () => true,
    timeoutMs = 8000,
    from = 0,
  ): Promise<Extract<ServerMessage, { type: T }>> {
    const deadline = Date.now() + timeoutMs;
    let seen = from;
    while (Date.now() < deadline) {
      for (; seen < this.received.length; seen += 1) {
        const message = this.received[seen]!;
        if (message.type === type && match(message as never)) return message as Extract<ServerMessage, { type: T }>;
      }
      if (this.closeCode !== null) throw new Error(`socket closed (${this.closeCode}) while waiting for ${type}`);
      await new Promise<void>((resolve) => {
        const timer = setTimeout(resolve, Math.max(10, deadline - Date.now()));
        this.waiters.push(() => {
          clearTimeout(timer);
          resolve();
        });
      });
    }
    throw new Error(`no "${type}" within ${timeoutMs} ms; got ${this.received.map((message) => message.type).join(', ')}`);
  }

  chatEvents(): AgentEvent[] {
    return this.received.flatMap((message) => (message.type === 'chat-event' ? [message.event] : []));
  }

  close(): void {
    this.socket.close();
  }
}

async function boot(model = scriptedModel([textStep('ok')])) {
  const parts = testCoreParts({ models: { mimi: model } });
  const server = await startServer({ ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 }, parts.coreOptions);
  const http = `http://127.0.0.1:${server.port}`;
  return {
    server,
    url: `ws://127.0.0.1:${server.port}/ws`,
    http,
    api: (pathname: string, init: RequestInit = {}, token: string | null = TOKEN) =>
      fetch(`${http}${pathname}`, { ...init, headers: { ...(token ? { authorization: `Bearer ${token}` } : {}), ...init.headers } }),
    async stop() {
      await server.close();
      fs.rmSync(parts.root, { recursive: true, force: true });
    },
  };
}

/** Opens a chat and returns its id (only messages after the request count). */
async function newChat(client: Client, agent = 'mimi'): Promise<number> {
  const from = client.received.length;
  client.send({ type: 'chat-create', kind: 'direct', agents: [agent] });
  return (await client.waitFor('chat-history', () => true, 8000, from)).chat.id;
}

test('api 3: welcome-lite, agents-summary and agents-list without the tool pool', async () => {
  const app = await boot();
  try {
    const old = await Client.open(app.url);
    const oldWelcome = await old.waitFor('welcome');
    assert.equal(oldWelcome.lite, undefined, 'an undeclared client keeps the old welcome');
    assert.ok(oldWelcome.agents.every((agent) => typeof agent.description === 'string'));

    const lite = await Client.open(app.url, { client: { platform: 'android', api: 3, caps: ['welcome-lite'] } });
    const welcome = await lite.waitFor('welcome');
    assert.equal(welcome.api, API_VERSION);
    assert.equal(welcome.lite, true);
    assert.deepEqual(welcome.caps, ['welcome-lite']);
    assert.ok(welcome.agents.length >= 3);
    assert.ok(welcome.agents.every((agent) => agent.description === undefined), 'names only');

    lite.send({ type: 'agents-list', summary: true, limit: 2 });
    const summary = await lite.waitFor('agents-summary');
    assert.deepEqual([summary.offset, summary.agents.length, summary.hasMore, summary.defaultAgent], [0, 2, true, 'mimi']);
    assert.deepEqual(summary.agents.map((agent) => agent.name), ['mimi', 'scout']);
    lite.send({ type: 'agents-list', summary: true, offset: 2, limit: 2 });
    assert.equal((await lite.waitFor('agents-summary', (message) => message.offset === 2)).hasMore, false);

    lite.send({ type: 'agents-list', tools: false });
    const withoutTools = await lite.waitFor('agents');
    assert.equal(withoutTools.tools.length, 0);
    assert.ok(withoutTools.agents.length >= 3);

    old.send({ type: 'agents-list' });
    assert.ok((await old.waitFor('agents')).tools.length > 0, 'an old client still gets the tool pool');
  } finally {
    await app.stop();
  }
});

test('api 3: text deltas are merged for a chat-delta client and still complete', async () => {
  const answer = 'ก'.repeat(3_000);
  const chunks = Array.from({ length: Math.ceil(answer.length / 32) }, (_, at) => answer.slice(at * 32, at * 32 + 32));
  const stream = [
    { type: 'text-start' as const, id: 't1' },
    ...chunks.map((delta) => ({ type: 'text-delta' as const, id: 't1', delta })),
    { type: 'text-end' as const, id: 't1' },
    ...textStep('').slice(3),
  ];
  const app = await boot(scriptedModel([stream]));
  try {
    const old = await Client.open(app.url);
    const merged = await Client.open(app.url, { client: { platform: 'android', api: 3, caps: ['chat-delta'] } });
    await Promise.all([old.waitFor('welcome'), merged.waitFor('welcome')]);
    const chatId = await newChat(old);
    old.send({ type: 'chat-send', chatId, text: 'เล่ายาว ๆ', clientId: 'delta-1' });
    await Promise.all([old.waitFor('chat-event', (message) => message.event.type === 'run-finish'), merged.waitFor('chat-event', (message) => message.event.type === 'run-finish')]);

    const textOf = (client: Client) =>
      client
        .chatEvents()
        .flatMap((event) => (event.type === 'text-delta' ? [event.text] : []))
        .join('');
    const frames = (client: Client) => client.chatEvents().filter((event) => event.type === 'text-delta').length;
    assert.equal(textOf(old), answer);
    assert.equal(textOf(merged), answer);
    assert.ok(frames(old) > 50, `an old client gets one frame per delta (${frames(old)})`);
    assert.ok(frames(merged) * 5 <= frames(old), `a chat-delta client gets merged frames (${frames(merged)})`);
  } finally {
    await app.stop();
  }
});

test('api 3: thinking and a tool being written reach only a `thinking` client, and the live snapshot has them', async () => {
  let release!: () => void;
  const held = new Promise<void>((resolve) => {
    release = resolve;
  });
  let call = 0;
  const model = new MockLanguageModelV4({
    doStream: async () => {
      call += 1;
      if (call > 1) return { stream: simulateReadableStream({ chunks: textStep('เสร็จแล้ว') }) };
      return {
        stream: new ReadableStream({
          start(controller) {
            controller.enqueue({ type: 'reasoning-start', id: 'r1' });
            controller.enqueue({ type: 'reasoning-delta', id: 'r1', delta: 'คิดเรื่องคำตอบ' });
            controller.enqueue({ type: 'tool-input-start', id: 'call-9', toolName: 'write_file' });
            held.then(() => {
              controller.enqueue({ type: 'tool-input-delta', id: 'call-9', delta: '{"path":"a.txt","content":"x"}' });
              controller.enqueue({ type: 'tool-input-end', id: 'call-9' });
              controller.enqueue({ type: 'tool-call', toolCallId: 'call-9', toolName: 'write_file', input: '{"path":"a.txt","content":"x"}' });
              controller.enqueue({
                type: 'finish',
                finishReason: { unified: 'tool-calls', raw: undefined },
                usage: {
                  inputTokens: { total: 10, noCache: 10, cacheRead: 0, cacheWrite: undefined },
                  outputTokens: { total: 5, text: 5, reasoning: undefined },
                },
              });
              controller.close();
            });
          },
        }),
      };
    },
  });
  const app = await boot(model);
  try {
    const plain = await Client.open(app.url);
    const thinking = await Client.open(app.url, { client: { platform: 'windows', api: 3, caps: ['thinking'] } });
    await Promise.all([plain.waitFor('welcome'), thinking.waitFor('welcome')]);
    const chatId = await newChat(plain);
    plain.send({ type: 'chat-send', chatId, text: 'คิดแล้วเขียนไฟล์', clientId: 'think-1' });
    await thinking.waitFor('chat-event', (message) => message.event.type === 'tool-input-start');

    const seen = thinking.chatEvents();
    assert.equal(seen.flatMap((event) => (event.type === 'reasoning-delta' ? [event.text] : [])).join(''), 'คิดเรื่องคำตอบ');
    assert.deepEqual(seen.find((event) => event.type === 'tool-input-start'), { type: 'tool-input-start', id: 'call-9', name: 'write_file' });
    assert.equal(JSON.stringify(seen).includes('tool-input-delta'), false, 'the arguments never stream');
    assert.equal(
      plain.chatEvents().some((event) => event.type === 'reasoning-delta' || event.type === 'tool-input-start'),
      false,
      'a client without the capability sees neither',
    );

    // A client that joins mid-answer gets the same state from the live snapshot.
    const late = await Client.open(app.url);
    await late.waitFor('welcome');
    late.send({ type: 'chat-open', chatId });
    const history = await late.waitFor('chat-history', (message) => message.live != null);
    assert.equal(history.live?.thinking, true);
    assert.ok(history.live?.thinkingSince && !Number.isNaN(Date.parse(history.live.thinkingSince)), 'a start time to count from');
    assert.equal(history.live?.writingTool, 'write_file');

    release();
    await thinking.waitFor('chat-event', (message) => message.event.type === 'run-finish', 15_000);
  } finally {
    release();
    await app.stop();
  }
});

test('api 3: a model that thinks without revealing text still sends one empty reasoning-delta and a start time', async () => {
  let release!: () => void;
  const held = new Promise<void>((resolve) => {
    release = resolve;
  });
  let call = 0;
  const model = new MockLanguageModelV4({
    doStream: async () => {
      call += 1;
      if (call > 1) return { stream: simulateReadableStream({ chunks: textStep('จบ') }) };
      return {
        stream: new ReadableStream({
          start(controller) {
            controller.enqueue({ type: 'reasoning-start', id: 'r1' });
            held.then(() => {
              controller.enqueue({ type: 'reasoning-end', id: 'r1' });
              controller.enqueue({ type: 'text-start', id: 't1' });
              controller.enqueue({ type: 'text-delta', id: 't1', delta: 'จบ' });
              controller.enqueue({ type: 'text-end', id: 't1' });
              controller.enqueue({
                type: 'finish',
                finishReason: { unified: 'stop', raw: undefined },
                usage: {
                  inputTokens: { total: 1, noCache: 1, cacheRead: 0, cacheWrite: undefined },
                  outputTokens: { total: 1, text: 1, reasoning: undefined },
                },
              });
              controller.close();
            });
          },
        }),
      };
    },
  });
  const app = await boot(model);
  try {
    const thinking = await Client.open(app.url, { client: { platform: 'windows', api: 3, caps: ['thinking'] } });
    const plain = await Client.open(app.url);
    await Promise.all([thinking.waitFor('welcome'), plain.waitFor('welcome')]);
    const chatId = await newChat(plain);
    plain.send({ type: 'chat-send', chatId, text: 'เงียบ ๆ', clientId: 'empty-think-1' });
    await thinking.waitFor('chat-event', (message) => message.event.type === 'reasoning-delta');

    // One empty delta says "thinking began"; no text follows it.
    const reasoning = thinking.chatEvents().flatMap((event) => (event.type === 'reasoning-delta' ? [event.text] : []));
    assert.deepEqual(reasoning, ['']);
    assert.equal(plain.chatEvents().some((event) => event.type === 'reasoning-delta'), false, 'a client without the capability sees nothing');

    // A client joining now learns it from the live snapshot, though no reasoning text exists.
    const late = await Client.open(app.url);
    await late.waitFor('welcome');
    late.send({ type: 'chat-open', chatId });
    const history = await late.waitFor('chat-history', (message) => message.live != null);
    assert.equal(history.live?.thinking, true);
    assert.ok(history.live?.thinkingSince && !Number.isNaN(Date.parse(history.live.thinkingSince)));

    release();
    await thinking.waitFor('chat-event', (message) => message.event.type === 'run-finish', 15_000);
  } finally {
    release();
    await app.stop();
  }
});

test('api 3: chat-subscribe only gets chat-event of the chat it opened', async () => {
  const app = await boot(scriptedModel([textStep('ตอบ')]));
  try {
    const sender = await Client.open(app.url);
    const watcher = await Client.open(app.url);
    const subscriber = await Client.open(app.url, { client: { platform: 'android', api: 3, caps: ['chat-subscribe'] } });
    await Promise.all([sender.waitFor('welcome'), watcher.waitFor('welcome'), subscriber.waitFor('welcome')]);
    const first = await newChat(sender, 'mimi');
    const second = await newChat(sender, 'tim');
    subscriber.send({ type: 'chat-open', chatId: first });
    await subscriber.waitFor('chat-history');

    sender.send({ type: 'chat-send', chatId: second, text: 'ในแชตที่สอง', clientId: 'sub-2' });
    await sender.waitFor('chat-event', (message) => message.event.type === 'run-finish');
    assert.equal(subscriber.received.some((message) => message.type === 'chat-event' && message.chatId === second), false, 'other chats are quiet');
    assert.ok(subscriber.received.some((message) => message.type === 'busy' && message.chatId === second), 'the small busy frame still comes');
    assert.ok(watcher.received.some((message) => message.type === 'chat-event' && message.chatId === second), 'an old client still gets it');

    sender.send({ type: 'chat-send', chatId: first, text: 'ในแชตที่หนึ่ง', clientId: 'sub-1' });
    await sender.waitFor('chat-event', (message) => message.event.type === 'run-finish' && message.chatId === first);
    assert.ok(subscriber.received.some((message) => message.type === 'chat-event' && message.chatId === first));
  } finally {
    await app.stop();
  }
});

test('api 3: notify-only gets a short welcome, notifications and pong only', async () => {
  const app = await boot(scriptedModel([textStep('สวัสดีจาก agent')]));
  try {
    const service = await Client.open(app.url, { client: { platform: 'android', api: 3 }, notifyOnly: true });
    const welcome = await service.waitFor('welcome');
    assert.equal(welcome.notifyOnly, true);
    assert.equal(welcome.lite, true);
    assert.equal(welcome.busy, false);
    assert.deepEqual(welcome.pendingPermissions, []);
    assert.ok(welcome.agents.every((agent) => agent.description === undefined));

    const sender = await Client.open(app.url);
    await sender.waitFor('welcome');
    const chatId = await newChat(sender);
    sender.send({ type: 'chat-send', chatId, text: 'ทำงานเบื้องหลัง', clientId: 'quiet-1' });
    await sender.waitFor('chat-event', (message) => message.event.type === 'run-finish');
    const note = await service.waitFor('notification', (message) => message.notification.kind === 'message');
    assert.equal(note.notification.chatId, chatId);
    assert.equal(
      service.received.some((message) => message.type === 'chat-event' || message.type === 'chat-message' || message.type === 'busy' || message.type === 'chats'),
      false,
      'nothing but the notification',
    );
    service.send({ type: 'ping' });
    await service.waitFor('pong');
  } finally {
    await app.stop();
  }
});

test('api 3: a chunked upload resumes at its offset and finishes into an attachment', async () => {
  const app = await boot();
  try {
    const begin = await app.api('/api/upload/begin?name=big.txt&mime=text/plain&size=10', { method: 'POST' });
    assert.equal(begin.status, 200);
    const session = (await begin.json()) as { id: string; offset: number; chunkSize: number; maxBytes: number };
    assert.deepEqual([session.offset, session.chunkSize, session.maxBytes], [0, 256 * 1024, 25 * 1024 * 1024]);

    const put = (offset: number, body: string) => app.api(`/api/upload/${session.id}?offset=${offset}`, { method: 'PUT', body });
    assert.equal(((await (await put(0, '01234')).json()) as { offset: number }).offset, 5);
    assert.equal(((await (await app.api(`/api/upload/${session.id}`)).json()) as { offset: number }).offset, 5);
    // The client was not sure the first chunk arrived and sent it again: no duplicate bytes.
    assert.equal(((await (await put(0, '01234')).json()) as { offset: number }).offset, 5);
    const wrong = await put(7, 'x');
    assert.equal(wrong.status, 409);
    assert.equal(((await wrong.json()) as { offset: number }).offset, 5);

    const last = await put(5, '56789');
    const done = (await last.json()) as { done: boolean; attachment: { id: string; name: string; size: number } };
    assert.equal(done.done, true);
    assert.deepEqual([done.attachment.name, done.attachment.size], ['big.txt', 10]);
    assert.equal(await (await app.api(`/api/files/${done.attachment.id}`)).text(), '0123456789');
    // The answer to the last chunk was lost on the way: asking again costs nothing.
    const asked = (await (await app.api(`/api/upload/${session.id}`)).json()) as { offset: number; done: boolean; attachment: { id: string } };
    assert.deepEqual([asked.offset, asked.done, asked.attachment.id], [10, true, done.attachment.id]);
    const again = (await (await put(5, '56789')).json()) as { done: boolean; attachment: { id: string } };
    assert.deepEqual([again.done, again.attachment.id], [true, done.attachment.id], 'a repeated last chunk gives the same file');
    const finishedAgain = (await (await app.api(`/api/upload/${session.id}/finish`, { method: 'POST' })).json()) as { attachment: { id: string } };
    assert.equal(finishedAgain.attachment.id, done.attachment.id, 'finish twice: one file');
    assert.equal((await put(10, 'x')).status, 409, 'a finished upload takes no more bytes');
    assert.equal((await app.api(`/api/upload/${session.id}`, { method: 'DELETE' })).status, 200);
    assert.equal((await app.api(`/api/upload/${session.id}`)).status, 404, 'gone once dropped');

    // Unknown size: the client says when it is done.
    const open = (await (await app.api('/api/upload/begin?name=note.bin', { method: 'POST' })).json()) as { id: string };
    await app.api(`/api/upload/${open.id}?offset=0`, { method: 'PUT', body: 'abc' });
    const finished = (await (await app.api(`/api/upload/${open.id}/finish`, { method: 'POST' })).json()) as { done: boolean; attachment: { size: number } };
    assert.deepEqual([finished.done, finished.attachment.size], [true, 3]);

    // The one-shot endpoint of older apps is untouched.
    const oneShot = await app.api('/api/upload?name=old.txt', { method: 'POST', body: 'old' });
    assert.equal(oneShot.status, 200);
  } finally {
    await app.stop();
  }
});

test('api 3: an upload that keeps moving outlives the idle TTL; an abandoned one does not', async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-upload-ttl-'));
  let uploads: UploadSessions | undefined;
  try {
    uploads = new UploadSessions({ maxBytes: 1024, ttlMs: 300, dir });
    const moving = uploads.begin({ name: 'slow.bin' });
    const abandoned = uploads.begin({ name: 'gone.bin' });
    // 10 KB at 3 KB/s takes longer than any fixed lifetime: each chunk keeps it alive.
    for (let at = 0; at < 6; at += 1) {
      await new Promise((resolve) => setTimeout(resolve, 120));
      uploads.append(moving.id, at, Buffer.from('x'));
    }
    assert.equal(uploads.get(moving.id)?.offset, 6, 'still there after twice the TTL');
    assert.equal(uploads.get(abandoned.id), undefined, 'the untouched one expired');
  } finally {
    uploads?.close?.();
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('api 3: stale .part files are swept on open and periodically, live ones kept (N3)', async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-upload-sweep-'));
  let uploads: UploadSessions | undefined;
  const agedPart = (name: string): string => {
    const file = path.join(dir, name);
    fs.writeFileSync(file, 'x');
    const old = new Date(Date.now() - 60_000);
    fs.utimesSync(file, old, old);
    return file;
  };
  try {
    // Leftovers of a core that closed before sweeping: older than the TTL.
    const stale = agedPart('stale.part');
    const fresh = path.join(dir, 'fresh.part');
    fs.writeFileSync(fresh, 'x');
    const notAPart = agedPart('notes.txt');

    uploads = new UploadSessions({ maxBytes: 1024, ttlMs: 5000, dir });
    assert.equal(fs.existsSync(stale), false, 'older than the TTL: swept when the core opens');
    assert.equal(fs.existsSync(fresh), true, 'within the TTL: another core may still own it');
    assert.equal(fs.existsSync(notAPart), true, 'only .part files are swept');

    // A live upload in this core: its file is backdated past the TTL by mtime,
    // but the session is still moving, so the periodic sweep must keep it.
    const session = uploads.begin({ name: 'live.bin' });
    uploads.append(session.id, 0, Buffer.from('abc'));
    const past = new Date(Date.now() - 60_000);
    fs.utimesSync(session.file, past, past);
    // An orphan that appears after opening can only go via the periodic sweep.
    const later = agedPart('later.part');
    await new Promise((resolve) => setTimeout(resolve, 3500));
    assert.equal(fs.existsSync(later), false, 'swept periodically with no new request');
    assert.equal(fs.existsSync(session.file), true, 'a live session file is never swept');
    assert.equal(uploads.get(session.id)?.offset, 3);
  } finally {
    uploads?.close?.();
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('api 3: ?w= shrinks a PNG and leaves formats it cannot decode alone', async () => {
  const app = await boot();
  try {
    const png = renderIconPng(256);
    await app.api('/api/agent-image/mimi/avatar', { method: 'POST', headers: { 'content-type': 'image/png' }, body: png });
    const small = Buffer.from(await (await app.api('/api/agent-image/mimi/avatar?w=64')).arrayBuffer());
    assert.equal(decodePng(small)?.width, 64);
    assert.ok(small.length < png.length, `a smaller file (${small.length} < ${png.length})`);
    const full = Buffer.from(await (await app.api('/api/agent-image/mimi/avatar')).arrayBuffer());
    assert.deepEqual(full, png, 'no width: the original bytes');

    const uploaded = (await (await app.api('/api/upload?name=a.png', { method: 'POST', headers: { 'content-type': 'image/png' }, body: png })).json()) as { id: string };
    const fromFiles = Buffer.from(await (await app.api(`/api/files/${uploaded.id}?w=32`)).arrayBuffer());
    assert.equal(decodePng(fromFiles)?.width, 32);

    const jpeg = Buffer.from([0xff, 0xd8, 0xff, 0xe0, 0x00, 0x10, 0x4a, 0x46]);
    const photo = (await (await app.api('/api/upload?name=a.jpg', { method: 'POST', headers: { 'content-type': 'image/jpeg' }, body: jpeg })).json()) as { id: string };
    const back = Buffer.from(await (await app.api(`/api/files/${photo.id}?w=32`)).arrayBuffer());
    assert.deepEqual(back, jpeg, 'a format without a decoder is answered with the original');
  } finally {
    await app.stop();
  }
});

/** One PNG chunk, for building bomb fixtures below. */
function pngChunk(type: string, body: Buffer): Buffer {
  const length = Buffer.alloc(4);
  length.writeUInt32BE(body.length);
  const typeAndBody = Buffer.concat([Buffer.from(type, 'ascii'), body]);
  const crc = Buffer.alloc(4);
  crc.writeUInt32BE(zlib.crc32(typeAndBody) >>> 0);
  return Buffer.concat([length, typeAndBody, crc]);
}

/** A greyscale 8-bit PNG whose IDAT is the deflate of `raw` (filter byte 0 rows inflate as given). */
function greyPng(width: number, height: number, raw: Buffer): Buffer {
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(width, 0);
  ihdr.writeUInt32BE(height, 4);
  ihdr.set([8, 0, 0, 0, 0], 8);
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    pngChunk('IHDR', ihdr),
    pngChunk('IDAT', zlib.deflateSync(raw)),
    pngChunk('IEND', Buffer.alloc(0)),
  ]);
}

test('api 3: ?w= refuses a PNG bomb instead of decoding it (N2)', () => {
  // 8000x8000 grey pixels, all zero rows: a ~62 KB file that used to allocate
  // ~320 MB and block the event loop for ~830 ms before answering shrunk.
  let bomb: Buffer;
  {
    const raw = Buffer.alloc((8000 + 1) * 8000);
    bomb = greyPng(8000, 8000, raw);
  }
  assert.ok(bomb.length < 200_000, `the bomb file itself is small (${bomb.length} bytes)`);
  const started = Date.now();
  const refused = imageVariant(bomb, 'image/png', 64);
  const took = Date.now() - started;
  assert.equal(refused.resized, false, 'over the pixel cap: the original comes back unresized');
  assert.equal(refused.data, bomb, 'the very same bytes, no decode happened');
  assert.ok(took < 1000, `refusing the bomb took ${took} ms`);

  // The inflated bytes run far past what the IHDR dimensions allow (the
  // declared 1000x1000 grey image needs ~1 MB of rows, IDAT expands to 20 MB).
  const wide = greyPng(1000, 1000, Buffer.alloc(20_000_000));
  const refusedWide = imageVariant(wide, 'image/png', 64);
  assert.equal(refusedWide.resized, false, 'inflating past the declared size: the original comes back');
  assert.equal(refusedWide.data, wide);

  // A file over the byte cap is not decoded at all, however valid its header.
  const padded = Buffer.concat([renderIconPng(256), Buffer.alloc(26 * 1024 * 1024)]);
  const refusedBytes = imageVariant(padded, 'image/png', 64);
  assert.equal(refusedBytes.resized, false, 'over the byte cap: the original comes back');
  assert.equal(refusedBytes.data, padded);
});

test('api 3: perMessageDeflate is negotiated when asked for and never required', async () => {
  const app = await boot();
  try {
    const compressed = await Client.open(app.url, {}, { deflate: true });
    assert.match(String(compressed.socket.extensions), /permessage-deflate/);
    await compressed.waitFor('welcome');
    compressed.send({ type: 'ping' });
    await compressed.waitFor('pong');

    // What a proxy that swallows the extension leaves: a plain connection that must work.
    const plain = await Client.open(app.url, {}, { deflate: false });
    assert.ok(!String(plain.socket.extensions).includes('permessage-deflate'));
    await plain.waitFor('welcome');
    plain.send({ type: 'ping' });
    await plain.waitFor('pong');
  } finally {
    await app.stop();
  }
});

test('api 3: MIMI_WS_DEFLATE=0 turns compression off', async () => {
  const before = process.env.MIMI_WS_DEFLATE;
  process.env.MIMI_WS_DEFLATE = '0';
  const app = await boot();
  try {
    const client = await Client.open(app.url, {}, { deflate: true });
    assert.ok(!String(client.socket.extensions).includes('permessage-deflate'));
    await client.waitFor('welcome');
  } finally {
    await app.stop();
    if (before === undefined) delete process.env.MIMI_WS_DEFLATE;
    else process.env.MIMI_WS_DEFLATE = before;
  }
});

test('api 3: /ws?deflate=0 withdraws the offer for one connection (a browser cannot)', async () => {
  const app = await boot();
  try {
    const client = await Client.open(`${app.url}?deflate=0`, {}, { deflate: true });
    assert.ok(!String(client.socket.extensions).includes('permessage-deflate'), 'the offer was withdrawn');
    await client.waitFor('welcome');
    // Another connection on the same server still compresses.
    const other = await Client.open(app.url, {}, { deflate: true });
    assert.match(String(other.socket.extensions), /permessage-deflate/);
    await other.waitFor('welcome');
  } finally {
    await app.stop();
  }
});

test('api 3: a notify-only connection does not get ui changes of other devices', async () => {
  const app = await boot();
  try {
    const service = await Client.open(app.url, { client: { platform: 'android', api: 3, caps: ['notify-only'] } });
    await service.waitFor('welcome');
    const watcher = await Client.open(app.url);
    await watcher.waitFor('welcome');
    const setter = await Client.open(app.url);
    await setter.waitFor('welcome');
    setter.send({ type: 'ui-set', values: { 'mimi.theme': 'dark' } });
    await watcher.waitFor('ui', (message) => message.values['mimi.theme'] === 'dark');
    service.send({ type: 'ping' });
    await service.waitFor('pong');
    assert.deepEqual(service.received.map((message) => message.type), ['welcome', 'pong']);
  } finally {
    await app.stop();
  }
});

test('api 3: MIMI_HELLO_TIMEOUT_SECONDS shortens the hello wait', async () => {
  const before = process.env.MIMI_HELLO_TIMEOUT_SECONDS;
  process.env.MIMI_HELLO_TIMEOUT_SECONDS = '1';
  const app = await boot();
  try {
    const silent = new WsClient(app.url);
    await new Promise<void>((resolve, reject) => {
      silent.once('open', () => resolve());
      silent.once('error', reject);
    });
    const code = await new Promise<number>((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error('the hello timer did not fire')), 8_000);
      silent.once('close', (closed) => {
        clearTimeout(timer);
        resolve(closed);
      });
    });
    assert.equal(code, 4001);
  } finally {
    await app.stop();
    if (before === undefined) delete process.env.MIMI_HELLO_TIMEOUT_SECONDS;
    else process.env.MIMI_HELLO_TIMEOUT_SECONDS = before;
  }
});

test('api 3: MIMI_WS_DEAD_SECONDS keeps a live idle client and still drops one that stops answering', async () => {
  const before = process.env.MIMI_WS_DEAD_SECONDS;
  process.env.MIMI_WS_DEAD_SECONDS = '1';
  const app = await boot();
  try {
    // A normal ws client answers pings by itself: idle is not dead.
    const live = await Client.open(app.url);
    await live.waitFor('welcome');
    await new Promise((resolve) => setTimeout(resolve, 2_500));
    assert.equal(live.closeCode, null, 'an idle client that answers pings stays');
    live.send({ type: 'ping' });
    await live.waitFor('pong');

    // autoPong off stands in for a phone that went away without closing the socket.
    const gone = new WsClient(app.url, { autoPong: false });
    await new Promise<void>((resolve, reject) => {
      gone.once('open', () => resolve());
      gone.once('error', reject);
    });
    gone.send(JSON.stringify({ type: 'hello', role: 'client', token: TOKEN }));
    const closed = new Promise<number>((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error('the heartbeat did not cut a client that stopped answering')), 10_000);
      gone.once('close', (code) => {
        clearTimeout(timer);
        resolve(code);
      });
    });
    assert.equal(await closed, 1006, 'no pong and nothing queued: the heartbeat cuts it');
  } finally {
    await app.stop();
    if (before === undefined) delete process.env.MIMI_WS_DEAD_SECONDS;
    else process.env.MIMI_WS_DEAD_SECONDS = before;
  }
});

/** A model that streams forever: one huge delta, then a steady drip of frames. */
function endlessModel(): MockLanguageModelV4 {
  return new MockLanguageModelV4({
    doStream: async (options) => ({
      stream: new ReadableStream({
        start(controller) {
          controller.enqueue({ type: 'text-start', id: 't1' });
          let first = true;
          const timer = setInterval(() => {
            const delta = first ? 'x'.repeat(1_000_000) : 'x'.repeat(32_000);
            first = false;
            try {
              controller.enqueue({ type: 'text-delta', id: 't1', delta });
            } catch {
              // the turn is over
            }
          }, 100);
          timer.unref?.();
          const stop = () => {
            clearInterval(timer);
            try {
              controller.close();
            } catch {
              // already closed
            }
          };
          options.abortSignal?.addEventListener('abort', stop, { once: true });
        },
        cancel() {},
      }),
    }),
  });
}

test('api 3: MIMI_WS_DEAD_SECONDS cuts a client that stopped reading while frames keep coming (N1)', { timeout: 60_000 }, async () => {
  const before = process.env.MIMI_WS_DEAD_SECONDS;
  process.env.MIMI_WS_DEAD_SECONDS = '3';
  const app = await boot(endlessModel());
  let client: Client | undefined;
  let raw: { pause(): void; resume(): void } | undefined;
  try {
    client = await Client.open(app.url);
    await client.waitFor('welcome');
    const chatId = await newChat(client);
    client.send({ type: 'chat-send', chatId, text: 'stream forever', clientId: 'dead-traffic-1' });
    // Stop reading at TCP level in the same tick: the server keeps writing
    // frames into this socket every heartbeat round from now on.
    raw = (client.socket as unknown as { _socket: { pause(): void; resume(): void } })._socket;
    raw.pause();
    // Well past the 3 s dead window, with new frames queued throughout. On the
    // old byte counter every heartbeat looks like progress and nothing is cut.
    await new Promise((resolve) => setTimeout(resolve, 10_000));
    raw.resume();
    const deadline = Date.now() + 6_000;
    while (client.closeCode === null && Date.now() < deadline) {
      await new Promise((resolve) => setTimeout(resolve, 50));
    }
    assert.equal(client.closeCode, 1006, 'the heartbeat cuts a socket that stopped reading even while frames keep being queued to it');
  } finally {
    try {
      client?.socket.terminate();
    } catch {
      // already gone
    }
    await app.stop();
    if (before === undefined) delete process.env.MIMI_WS_DEAD_SECONDS;
    else process.env.MIMI_WS_DEAD_SECONDS = before;
  }
});
