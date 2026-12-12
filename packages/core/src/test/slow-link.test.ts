import assert from 'node:assert/strict';
import { spawn, type ChildProcess } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { once } from 'node:events';
import fs from 'node:fs';
import net from 'node:net';
import type { AddressInfo } from 'node:net';
import path from 'node:path';
import { test } from 'node:test';
import type { ServerMessage } from '@mimi/shared';
import { MockLanguageModelV4 } from 'ai/test';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';
import { fakeModels, replyingModel, scriptedModel, textStep } from './helpers.ts';

// Runs the real core behind scripts/slow-link.mjs at a 5 KB/s link. The long test is off by
// default because it takes minutes and is expected to FAIL on today's server (the heartbeat
// kills a client that is alive but still reading a big frame): MIMI_SLOW_TEST=1 turns it on.
//   MIMI_SLOW_TEST=1 MIMI_SLOW_SECONDS=90 node --test packages/core/src/test/slow-link.test.ts
const ENABLED = process.env.MIMI_SLOW_TEST === '1';
const HOLD_SECONDS = Number(process.env.MIMI_SLOW_SECONDS ?? 300);
const DOWN = process.env.MIMI_SLOW_DOWN ?? '5kb';
const UP = process.env.MIMI_SLOW_UP ?? '5kb';
const LATENCY = process.env.MIMI_SLOW_LATENCY ?? '300ms';

const TOKEN = 'slow-token';
const CATALOG = new ModelCatalog({
  lab: {
    name: 'Lab',
    npm: '@ai-sdk/openai-compatible',
    api: 'http://127.0.0.1:1/v1',
    env: [],
    models: { flash: { name: 'Flash' } },
  },
});

const ROOT = path.resolve(import.meta.dirname, '../../../..');
const SCRIPT = path.join(ROOT, 'scripts', 'slow-link.mjs');

interface Proxy {
  port: number;
  stop: () => Promise<void>;
  /** False once the proxy process exited (a crash shows up here, not as a timeout). */
  alive: () => boolean;
}

async function startProxy(targetPort: number, extra: string[] = []): Promise<Proxy> {
  const child: ChildProcess = spawn(
    process.execPath,
    [SCRIPT, '--listen', '127.0.0.1:0', '--target', `127.0.0.1:${targetPort}`, '--quiet', ...extra],
    { stdio: ['ignore', 'pipe', 'pipe'] },
  );
  let stderr = '';
  child.stderr?.on('data', (data) => {
    stderr += String(data);
  });
  const port = await new Promise<number>((resolve, reject) => {
    let stdout = '';
    child.stdout?.on('data', (data) => {
      stdout += String(data);
      const match = /LISTEN [^:]+:(\d+)/.exec(stdout);
      if (match) resolve(Number(match[1]));
    });
    child.once('exit', (code) => reject(new Error(`slow-link exited (${code}): ${stderr}`)));
  });
  return {
    port,
    alive: () => child.exitCode === null && !child.killed,
    stop: () =>
      new Promise<void>((resolve) => {
        if (child.exitCode !== null) return resolve();
        child.once('exit', () => resolve());
        child.kill();
      }),
  };
}

async function listen(server: net.Server): Promise<number> {
  await new Promise<void>((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', resolve);
  });
  return (server.address() as AddressInfo).port;
}

async function closeServer(server: net.Server, peers: Set<net.Socket> = new Set()): Promise<void> {
  for (const peer of peers) peer.destroy();
  await new Promise<void>((resolve) => server.close(() => resolve()));
}

/** Collects what arrives on a plain TCP socket. */
function collect(socket: net.Socket) {
  const chunks: Buffer[] = [];
  socket.on('data', (chunk: Buffer) => chunks.push(chunk));
  return {
    bytes: () => chunks.reduce((sum, chunk) => sum + chunk.length, 0),
    buffer: () => Buffer.concat(chunks),
  };
}

function sleep(ms: number) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function waitFor<T extends ServerMessage['type']>(
  inbox: ServerMessage[],
  type: T,
  timeoutMs: number,
  match: (message: Extract<ServerMessage, { type: T }>) => boolean = () => true,
): Promise<Extract<ServerMessage, { type: T }>> {
  const deadline = Date.now() + timeoutMs;
  let seen = 0;
  while (Date.now() < deadline) {
    for (; seen < inbox.length; seen += 1) {
      const message = inbox[seen]!;
      if (message.type === type && match(message as never)) return message as Extract<ServerMessage, { type: T }>;
    }
    await sleep(50);
  }
  throw new Error(`no "${type}" within ${timeoutMs} ms; got ${inbox.map((message) => message.type).join(', ')}`);
}

interface Client {
  socket: WebSocket;
  inbox: ServerMessage[];
  bytes: () => number;
  closed: Promise<{ at: number; code: number; reason: string }>;
  send: (message: object) => void;
}

async function connect(port: number): Promise<Client> {
  const socket = new WebSocket(`ws://127.0.0.1:${port}/ws`);
  const inbox: ServerMessage[] = [];
  let bytes = 0;
  socket.addEventListener('message', (event) => {
    const text = String(event.data);
    bytes += Buffer.byteLength(text);
    inbox.push(JSON.parse(text) as ServerMessage);
  });
  const closed = new Promise<{ at: number; code: number; reason: string }>((resolve) => {
    socket.addEventListener('close', (event) => resolve({ at: Date.now(), code: event.code, reason: event.reason }));
  });
  await new Promise<void>((resolve, reject) => {
    socket.addEventListener('open', () => resolve(), { once: true });
    socket.addEventListener('error', () => reject(new Error('the socket failed to open')), { once: true });
  });
  return { socket, inbox, bytes: () => bytes, closed, send: (message) => socket.send(JSON.stringify(message)) };
}

async function boot(model = scriptedModel([textStep('ok')])) {
  const parts = testCoreParts({ settings: { model: 'lab/flash', provider: { lab: {} } } });
  const server = await startServer(
    { ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 },
    {
      settings: parts.settings,
      catalog: CATALOG,
      models: fakeModels({ chat: model, small: replyingModel([{ text: 'ok' }]) }),
    },
  );
  return {
    server,
    async stop() {
      await server.close();
      fs.rmSync(parts.root, { recursive: true, force: true });
    },
  };
}

/** A streamed answer made of many small deltas, like a real 2,000-token reply. */
function streamedText(text: string, chunkSize = 64): ReturnType<typeof textStep> {
  const chunks: ReturnType<typeof textStep> = [{ type: 'text-start', id: 't1' }];
  for (let at = 0; at < text.length; at += chunkSize) {
    chunks.push({ type: 'text-delta', id: 't1', delta: text.slice(at, at + chunkSize) });
  }
  chunks.push({ type: 'text-end', id: 't1' }, ...textStep('').slice(3));
  return chunks;
}

/** A model that keeps answering, one chunk every 50 ms, and says exactly when the abort reached it. */
function pacedModel(counter: { chunks: number; lastChunkAt: number; abortAt: number }) {
  return new MockLanguageModelV4({
    doStream: async (options) => {
      let timer: ReturnType<typeof setInterval> | undefined;
      return {
        stream: new ReadableStream({
          start(controller) {
            controller.enqueue({ type: 'text-start' as const, id: 't1' });
            timer = setInterval(() => {
              counter.chunks++;
              counter.lastChunkAt = Date.now();
              controller.enqueue({ type: 'text-delta' as const, id: 't1', delta: 'ก'.repeat(64) });
            }, 50);
            timer.unref?.();
            const stop = () => {
              counter.abortAt = Date.now();
              if (timer) clearInterval(timer);
              try {
                controller.close();
              } catch {
                // already closed
              }
            };
            options.abortSignal?.addEventListener('abort', stop, { once: true });
          },
          cancel() {
            if (timer) clearInterval(timer);
          },
        }),
      };
    },
  });
}

test('slow-link throttles a TCP stream', { timeout: 30_000 }, async () => {
  const peers = new Set<net.Socket>();
  const echo = net.createServer((socket) => {
    peers.add(socket);
    socket.on('close', () => peers.delete(socket));
    socket.pipe(socket);
  });
  await new Promise<void>((resolve) => echo.listen(0, '127.0.0.1', resolve));
  const port = (echo.address() as AddressInfo).port;
  const proxy = await startProxy(port, ['--down', '8kb', '--up', '8kb', '--latency', '20ms']);
  const client = net.connect(proxy.port, '127.0.0.1');
  peers.add(client);
  try {
    const payload = Buffer.alloc(16 * 1024, 7);
    const received: Buffer[] = [];
    let size = 0;
    const started = Date.now();
    await new Promise<void>((resolve, reject) => {
      client.once('connect', resolve);
      client.once('error', reject);
    });
    client.on('data', (chunk) => {
      received.push(chunk);
      size += chunk.length;
    });
    client.write(payload);
    while (size < payload.length && Date.now() - started < 15_000) await sleep(20);
    const elapsed = Date.now() - started;
    assert.equal(size, payload.length, `only ${size} of ${payload.length} bytes came back`);
    assert.deepEqual(Buffer.concat(received), payload);
    // 16 KB at 8 KB/s each way: about 2 s once the 8 KB burst is spent; well above 1 s, well below the cap.
    assert.ok(elapsed >= 1000, `16 KB round trip at 8 KB/s took only ${elapsed} ms`);
  } finally {
    for (const peer of peers) peer.destroy();
    await proxy.stop();
    await new Promise<void>((resolve) => echo.close(() => resolve()));
  }
});

test('slow-link: a client reset while it waits does not take the proxy down', { timeout: 30_000 }, async () => {
  const peers = new Set<net.Socket>();
  const upstream = net.createServer((socket) => {
    peers.add(socket);
    socket.on('close', () => peers.delete(socket));
    socket.on('error', () => {});
    const chunk = Buffer.alloc(64 * 1024, 1);
    for (let index = 0; index < 64; index += 1) if (!socket.write(chunk)) break;
  });
  const port = await listen(upstream);
  const proxy = await startProxy(port, ['--down', '64kb']);
  try {
    const client = net.connect(proxy.port, '127.0.0.1');
    peers.add(client);
    client.on('error', () => {});
    await once(client, 'connect');
    client.pause(); // never reads: the proxy has to wait for this socket to drain
    await sleep(1000);
    client.resetAndDestroy(); // ECONNRESET while the proxy is waiting to write
    await sleep(500);
    assert.ok(proxy.alive(), 'the proxy exited after the client reset');
    const again = net.connect(proxy.port, '127.0.0.1');
    peers.add(again);
    again.on('error', () => {});
    await once(again, 'connect'); // it still accepts connections
    again.destroy();
  } finally {
    await proxy.stop();
    await closeServer(upstream, peers);
  }
});

test('slow-link: a server close after 60 KB delivers all 60 KB', { timeout: 30_000 }, async () => {
  const payload = Buffer.alloc(60 * 1024, 7);
  const upstream = net.createServer((socket) => {
    socket.on('error', () => {});
    socket.end(payload);
  });
  const port = await listen(upstream);
  const proxy = await startProxy(port, ['--down', '128kb', '--latency', '50ms']);
  try {
    const client = net.connect(proxy.port, '127.0.0.1');
    client.on('error', () => {});
    const got = collect(client);
    await once(client, 'end');
    assert.equal(got.bytes(), payload.length, `only ${got.bytes()} of ${payload.length} bytes arrived`);
    assert.deepEqual(got.buffer(), payload);
  } finally {
    await proxy.stop();
    await closeServer(upstream);
  }
});

test('slow-link: --loss holds slices back instead of dropping bytes', { timeout: 90_000 }, async () => {
  const payload = randomBytes(512 * 1024);
  const upstream = net.createServer((socket) => {
    socket.on('error', () => {});
    socket.pipe(socket);
  });
  const port = await listen(upstream);
  const proxy = await startProxy(port, ['--loss', '3']);
  try {
    const client = net.connect(proxy.port, '127.0.0.1');
    client.on('error', () => {});
    const got = collect(client);
    const started = Date.now();
    client.write(payload);
    while (got.bytes() < payload.length && Date.now() - started < 60_000) await sleep(20);
    const elapsed = Date.now() - started;
    assert.equal(got.bytes(), payload.length, `only ${got.bytes()} of ${payload.length} bytes came back`);
    assert.deepEqual(got.buffer(), payload);
    // 1024 slices each way at 3%: a run with no retransmit wait is practically impossible.
    assert.ok(elapsed >= 200, `512 KB with 3% loss finished in ${elapsed} ms - no retransmit wait was paid`);
  } finally {
    await proxy.stop();
    await closeServer(upstream);
  }
});

test('slow-link: an outage holds traffic silently and comes back', { timeout: 30_000 }, async () => {
  const upstream = net.createServer((socket) => {
    socket.on('error', () => {});
    socket.pipe(socket);
  });
  const port = await listen(upstream);
  const proxy = await startProxy(port, ['--down', '32kb', '--up', '32kb', '--outage-after', '0.5', '--outage-for', '1']);
  try {
    const client = net.connect(proxy.port, '127.0.0.1');
    client.on('error', () => {});
    const arrivals: number[] = [];
    let bytes = 0;
    client.on('data', (chunk: Buffer) => {
      bytes += chunk.length;
      arrivals.push(Date.now());
    });
    const payload = Buffer.alloc(64 * 1024, 3);
    const started = Date.now();
    client.write(payload);
    while (bytes < payload.length && Date.now() - started < 20_000) await sleep(20);
    const elapsed = Date.now() - started;
    assert.equal(bytes, payload.length, `only ${bytes} of ${payload.length} bytes came back`);
    assert.ok(elapsed >= 900, `the outage did not hold the stream (finished in ${elapsed} ms)`);
    const gaps = arrivals.slice(1).map((at, index) => at - arrivals[index]!);
    assert.ok(Math.max(...gaps) >= 500, `no silent gap was seen (largest ${Math.max(...gaps)} ms)`);
  } finally {
    await proxy.stop();
    await closeServer(upstream);
  }
});

test('slow link: chat-send reaches the server within 10 s at 5 KB/s up', { skip: !ENABLED, timeout: 60_000 }, async () => {
  const app = await boot(scriptedModel([textStep('รับทราบ')]));
  const proxy = await startProxy(app.server.port, ['--down', DOWN, '--up', UP, '--latency', LATENCY]);
  try {
    const client = await connect(proxy.port);
    client.send({ type: 'hello', role: 'client', token: TOKEN });
    await waitFor(client.inbox, 'welcome', 10_000);
    client.send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
    const opened = await waitFor(client.inbox, 'chat-history', 15_000);
    const sentAt = Date.now();
    client.send({ type: 'chat-send', chatId: opened.chat.id, text: 'ก'.repeat(200), clientId: 'slow-send-1' });
    await waitFor(client.inbox, 'chat-ack', 10_000, (message) => message.clientId === 'slow-send-1');
    const took = Date.now() - sentAt;
    console.log(`# chat-send -> chat-ack at ${UP} up: ${took} ms`);
    assert.ok(took <= 10_000, `chat-send took ${took} ms (limit 10 s)`);
    client.socket.close();
  } finally {
    await proxy.stop();
    await app.stop();
  }
});

test('slow link: cancel-send stops a streaming turn at 5 KB/s, with real numbers', { skip: !ENABLED, timeout: 240_000 }, async () => {
  // WP2 criterion (3), server side: a cancel that travels over the slow link ends the model
  // call; no chunk is generated more than 1 s after the abort reached the provider.
  const counter = { chunks: 0, lastChunkAt: 0, abortAt: 0 };
  const app = await boot(pacedModel(counter));
  const proxy = await startProxy(app.server.port, ['--down', DOWN, '--up', UP, '--latency', LATENCY]);
  try {
    const client = await connect(proxy.port);
    client.send({ type: 'hello', role: 'client', token: TOKEN });
    await waitFor(client.inbox, 'welcome', 10_000);
    client.send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
    const opened = await waitFor(client.inbox, 'chat-history', 15_000);
    client.send({ type: 'chat-send', chatId: opened.chat.id, text: 'ก'.repeat(200), clientId: 'slow-cancel-1' });
    await waitFor(client.inbox, 'chat-event', 60_000, (message) => (message.event as { type?: string }).type === 'text-delta');
    const sentAt = Date.now();
    client.send({ type: 'cancel-send', chatId: opened.chat.id, clientId: 'slow-cancel-1' });
    const answer = await waitFor(client.inbox, 'chat-cancelled', 60_000, (message) => message.clientId === 'slow-cancel-1');
    const repliedAt = Date.now();
    const finish = await waitFor(client.inbox, 'chat-event', 120_000, (message) => (message.event as { type?: string }).type === 'run-finish');
    const finishAt = Date.now();
    await sleep(500);
    const lag = counter.lastChunkAt - counter.abortAt;
    console.log(
      `# cancel-send at ${DOWN}/${UP}: reached the provider ${counter.abortAt - sentAt} ms after sending; chat-cancelled (${answer.state}) ${repliedAt - sentAt} ms; run-finish ${finishAt - sentAt} ms; ` +
        `${counter.chunks} chunks made, last chunk ${lag} ms after the abort reached the provider`,
    );
    assert.equal(answer.state, 'aborted');
    assert.equal((finish.event as { reason?: string }).reason, 'aborted');
    assert.ok(counter.abortAt > 0, 'the abort reached the model');
    assert.ok(lag <= 1000, `the model made a chunk ${lag} ms after the abort`);
    client.socket.close();
  } finally {
    await proxy.stop();
    await app.stop();
  }
});

/** A model that answers nothing until it is stopped, and counts how many turns reached it. */
function silentModel(calls: { count: number }) {
  return new MockLanguageModelV4({
    doStream: async (options) => {
      calls.count++;
      return {
        stream: new ReadableStream({
          start(controller) {
            controller.enqueue({ type: 'stream-start' as const, warnings: [] });
            const stop = () => {
              try {
                controller.error(Object.assign(new Error('aborted'), { name: 'AbortError' }));
              } catch {
                // already closed
              }
            };
            if (options.abortSignal?.aborted) stop();
            else options.abortSignal?.addEventListener('abort', stop, { once: true });
          },
        }),
      };
    },
  });
}

test('slow link: cancel-send of a queued, a reordered and a repeated message starts no turn at 5 KB/s', { skip: !ENABLED, timeout: 240_000 }, async () => {
  // WP2 criteria (2), (4), (5), server side, through the proxy at 5 KB/s both ways.
  const calls = { count: 0 };
  const app = await boot(silentModel(calls));
  const proxy = await startProxy(app.server.port, ['--down', DOWN, '--up', UP, '--latency', LATENCY]);
  const observer = await connect(app.server.port);
  try {
    observer.send({ type: 'hello', role: 'client', token: TOKEN });
    await waitFor(observer.inbox, 'welcome', 10_000);
    const client = await connect(proxy.port);
    client.send({ type: 'hello', role: 'client', token: TOKEN });
    await waitFor(client.inbox, 'welcome', 15_000);
    client.send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
    const chatId = (await waitFor(client.inbox, 'chat-history', 30_000)).chat.id;
    /** Sends frames and times the first chat-cancelled for clientId that arrives after them (not an older one). */
    const timed = async (frames: object[], clientId: string) => {
      const from = client.inbox.length;
      const at = Date.now();
      for (const frame of frames) client.send(frame);
      const answer = await waitFor(client.inbox, 'chat-cancelled', 60_000, (message) => message.clientId === clientId && client.inbox.indexOf(message) >= from);
      return { state: answer.state, ms: Date.now() - at, from };
    };

    // A turn that keeps the chat busy, so the next message waits in the queue.
    client.send({ type: 'chat-send', chatId, text: 'กำลังคิด', clientId: 'slow-run' });
    await waitFor(observer.inbox, 'chat-event', 30_000, (message) => message.chatId === chatId && message.event.type === 'run-start');
    client.send({ type: 'chat-send', chatId, text: 'รอคิว', clientId: 'slow-queued' });
    await waitFor(observer.inbox, 'queue', 30_000, (message) => message.items.some((item) => item.clientId === 'slow-queued'));

    // (2) queued -> cancelled: the row goes, no turn for it. The observer (direct, not throttled)
    // sees the row leave: that is when the server acted, apart from the slow way back.
    const queueFrom = observer.inbox.length;
    const queuedAt = Date.now();
    const rowGone = waitFor(observer.inbox, 'queue', 60_000, (message) => observer.inbox.indexOf(message) >= queueFrom && !message.items.some((item) => item.clientId === 'slow-queued')).then(() => Date.now() - queuedAt);
    const queued = await timed([{ type: 'cancel-send', chatId, clientId: 'slow-queued' }], 'slow-queued');
    const serverDropMs = await rowGone;
    // (4) the cancel overtook its chat-send (the app sends cancels first): the late chat-send is a no-op.
    const reordered = await timed([{ type: 'cancel-send', chatId, clientId: 'slow-late' }, { type: 'chat-send', chatId, text: 'มาทีหลัง', clientId: 'slow-late' }], 'slow-late');
    const firstLate = client.inbox.findIndex((message, index) => index >= reordered.from && message.type === 'chat-cancelled' && message.clientId === 'slow-late');
    const lateAnswer = await waitFor(client.inbox, 'chat-cancelled', 30_000, (message) => message.clientId === 'slow-late' && client.inbox.indexOf(message) > firstLate);
    // (5) the app retries the cancelled message with the same clientId: still no turn.
    const repeated = await timed([{ type: 'chat-send', chatId, text: 'รอคิว', clientId: 'slow-queued' }], 'slow-queued');
    // The running turn is stopped too, and nothing queued starts after it.
    const running = await timed([{ type: 'cancel-send', chatId, clientId: 'slow-run' }], 'slow-run');
    await waitFor(observer.inbox, 'busy', 30_000, (message) => message.chatId === chatId && message.done === true);
    await sleep(3_000);

    const starts = observer.inbox.filter((message) => message.type === 'chat-event' && message.chatId === chatId && message.event.type === 'run-start').length;
    const acks = client.inbox.filter((message) => message.type === 'chat-ack' && (message.clientId === 'slow-late' || (message.clientId === 'slow-queued' && message.duplicate))).length;
    const stored = observer.inbox.filter((message) => message.type === 'chat-message' && message.message.role === 'user' && ['slow-queued', 'slow-late'].includes(message.message.clientId ?? '')).length;
    console.log(
      `# cancel at ${DOWN}/${UP} ${LATENCY}: queued -> ${queued.state} ${queued.ms} ms (row gone on the server ${serverDropMs} ms); reordered -> ${reordered.state} ${reordered.ms} ms (late chat-send -> ${lateAnswer.state}); ` +
        `repeat after cancel -> ${repeated.state} ${repeated.ms} ms; running -> ${running.state} ${running.ms} ms; turns started ${starts}, model calls ${calls.count}`,
    );
    assert.equal(queued.state, 'dropped');
    assert.equal(reordered.state, 'dropped');
    assert.equal(lateAnswer.state, 'dropped');
    assert.equal(repeated.state, 'dropped');
    assert.equal(running.state, 'aborted');
    assert.equal(starts, 1, 'only the first message ever started a turn');
    assert.equal(calls.count, 1, 'the model was asked once');
    assert.equal(acks, 0, 'no cancelled message was acknowledged as sent');
    assert.equal(stored, 0, 'no cancelled message was stored');
    client.socket.close();
  } finally {
    observer.socket.close();
    await proxy.stop();
    await app.stop();
  }
});

test('slow link: a 60 s outage keeps the socket, and a message sent in it starts one turn only', { skip: !ENABLED, timeout: 240_000 }, async () => {
  // WP1 criterion (5), server side: the link goes silent both ways for 60 s without closing.
  // The old heartbeat (pong within 30-60 s) cut such a socket; now nothing moving for less
  // than MIMI_WS_DEAD_SECONDS (90 s) is not death. The client's retry after the outage
  // carries the same clientId and must not start a second turn.
  const app = await boot(scriptedModel([textStep('รับทราบ')]));
  const proxy = await startProxy(app.server.port, ['--down', DOWN, '--up', UP, '--latency', LATENCY, '--outage-after', '10', '--outage-for', '60']);
  const observer = await connect(app.server.port);
  try {
    observer.send({ type: 'hello', role: 'client', token: TOKEN });
    await waitFor(observer.inbox, 'welcome', 10_000);
    const client = await connect(proxy.port);
    client.send({ type: 'hello', role: 'client', token: TOKEN });
    await waitFor(client.inbox, 'welcome', 10_000);
    client.send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
    const opened = await waitFor(client.inbox, 'chat-history', 9_000);
    const chatId = opened.chat.id;
    // Into the outage (it starts 10 s after the proxy did).
    await sleep(11_000);
    const sentAt = Date.now();
    client.send({ type: 'chat-send', chatId, text: 'ส่งตอนเน็ตหาย', clientId: 'outage-1' });
    // The app does not know the first try arrived: it tries again with the same id.
    await sleep(65_000);
    client.send({ type: 'chat-send', chatId, text: 'ส่งตอนเน็ตหาย', clientId: 'outage-1' });
    const ack = await waitFor(client.inbox, 'chat-ack', 60_000, (message) => message.clientId === 'outage-1');
    console.log(`# outage 60 s: chat-ack ${((Date.now() - sentAt) / 1000).toFixed(1)} s after the first try`);
    assert.ok(ack);
    await waitFor(observer.inbox, 'busy', 30_000, (message) => message.chatId === chatId && message.done === true);
    await sleep(3_000);
    const users = observer.inbox.filter((message) => message.type === 'chat-message' && message.message.role === 'user' && message.message.clientId === 'outage-1');
    const starts = observer.inbox.filter((message) => message.type === 'chat-event' && message.chatId === chatId && message.event.type === 'run-start');
    assert.equal(users.length, 1, 'the message was stored once');
    assert.equal(starts.length, 1, 'one turn, not two');
    client.send({ type: 'ping' });
    await waitFor(client.inbox, 'pong', 30_000);
    client.socket.close();
  } finally {
    observer.socket.close();
    await proxy.stop();
    await app.stop();
  }
});

const IDLE_SECONDS = Number(process.env.MIMI_SLOW_IDLE_SECONDS ?? 600);

test(`slow link: an idle client stays connected for ${IDLE_SECONDS} s`, { skip: !ENABLED || process.env.MIMI_SLOW_IDLE !== '1', timeout: (IDLE_SECONDS + 120) * 1000 }, async () => {
  // WP1 criterion (4), server side: no needless drop while nothing happens (MIMI_SLOW_IDLE=1).
  const app = await boot();
  const proxy = await startProxy(app.server.port, ['--down', DOWN, '--up', UP, '--latency', LATENCY]);
  try {
    const client = await connect(proxy.port);
    let closed = false;
    void client.closed.then(() => {
      closed = true;
    });
    client.send({ type: 'hello', role: 'client', token: TOKEN });
    await waitFor(client.inbox, 'welcome', 10_000);
    await sleep(IDLE_SECONDS * 1000);
    assert.equal(closed, false, 'the socket closed while idle');
    client.send({ type: 'ping' });
    await waitFor(client.inbox, 'pong', 30_000);
    console.log(`# idle ${IDLE_SECONDS} s at ${DOWN}: still connected, pong received`);
    client.socket.close();
  } finally {
    await proxy.stop();
    await app.stop();
  }
});

test(
  `slow link: the socket survives ${HOLD_SECONDS} s of a long stream at ${DOWN} down`,
  { skip: !ENABLED, timeout: (HOLD_SECONDS + 180) * 1000 },
  async () => {
    // ~200 KB of Thai text in 64-character deltas: at 5 KB/s the ping sent by the server's
    // 30 s heartbeat sits behind more than 30 s of data, so the 60 s dead check fires even
    // though the client is alive and reading. 70k characters keeps the whole stream short
    // enough to drain during the hold.
    // Compression stays off here: with it the frame shrinks 5-10x and this test would no
    // longer prove that liveness follows queued bytes, not pong alone.
    const savedDeflate = process.env.MIMI_WS_DEFLATE;
    process.env.MIMI_WS_DEFLATE = '0';
    const app = await boot(scriptedModel([streamedText('ก'.repeat(70_000))]));
    const proxy = await startProxy(app.server.port, ['--down', DOWN, '--up', UP, '--latency', LATENCY]);
    try {
      const client = await connect(proxy.port);
      client.send({ type: 'hello', role: 'client', token: TOKEN });
      await waitFor(client.inbox, 'welcome', 10_000);
      client.send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
      const opened = await waitFor(client.inbox, 'chat-history', 15_000);
      const startedAt = Date.now();
      client.send({ type: 'chat-send', chatId: opened.chat.id, text: 'เล่ายาว ๆ', clientId: 'slow-stream-1' });

      let closed: { at: number; code: number; reason: string } | null = null;
      void client.closed.then((info) => {
        closed = info;
      });
      await sleep(HOLD_SECONDS * 1000);

      // A pong can only come from a connection the server still has. Data queued before a
      // terminate can still be draining, so "the client saw no close yet" proves nothing;
      // this probe does.
      let pong = false;
      try {
        client.send({ type: 'ping' });
        await waitFor(client.inbox, 'pong', 90_000);
        pong = true;
      } catch {
        // reported below
      }
      const received = client.bytes();
      if (!pong) {
        const info = closed as { at: number; code: number; reason: string } | null;
        const state = info
          ? `the socket closed after ${((info.at - startedAt) / 1000).toFixed(1)} s (code ${info.code} "${info.reason}")`
          : 'the socket still looked open (buffered data can hide a terminated connection)';
        assert.fail(
          `no pong after ${HOLD_SECONDS} s at ${DOWN} down (${received} bytes received): ${state}. ` +
            'The server heartbeat dropped a client that was still reading (cause A).',
        );
      }
      console.log(`# ${HOLD_SECONDS} s at ${DOWN} down: pong received, ${received} bytes`);
      client.socket.close();
    } finally {
      await proxy.stop();
      await app.stop();
      if (savedDeflate === undefined) delete process.env.MIMI_WS_DEFLATE;
      else process.env.MIMI_WS_DEFLATE = savedDeflate;
    }
  },
);
