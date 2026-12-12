import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { test } from 'node:test';
import type { AgentView, ClientMessage, ServerMessage } from '@mimi/shared';
import { simulateReadableStream } from 'ai';
import { MockLanguageModelV4 } from 'ai/test';
import { WebSocket as WsClient } from 'ws';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';
import { textStep } from './helpers.ts';

// Measures what a client really pulls through scripts/slow-link.mjs, and how long it waits,
// before and after the API 3 capabilities. Off by default (it moves megabytes and takes
// minutes); run with:
//   MIMI_MEASURE=1 node --test --test-timeout=900000 packages/core/src/test/realtime-measure.test.ts
// The numbers it prints are what HANDOFF.md records; nothing here is estimated.
const ENABLED = process.env.MIMI_MEASURE === '1';

const ROOT = path.resolve(import.meta.dirname, '../../../..');
const SCRIPT = path.join(ROOT, 'scripts', 'slow-link.mjs');
const TOKEN = 'measure-token';

/**
 * Real Thai prose (this repo's own plan, mixed Thai, English and code like a real answer),
 * not a few repeated words: compression must not look better than a real chat.
 */
const CORPUS = (() => {
  const source = fs.readFileSync(path.join(ROOT, 'docs', 'plan-2026-12-09-slow-network-cancel-resources.md'), 'utf8');
  const start = source.indexOf('## 1.');
  return source.slice(start, start + 3_000);
})();
/** Characters per streamed delta: about one token of Thai, as providers stream it. */
const DELTA_CHARS = 3;

type Chunk = ReturnType<typeof textStep>[number];

interface Link {
  port: number;
  stats: { up: number; down: number; connections: number };
  close(): Promise<void>;
}

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

/** The answer as a model streams it: one small delta every `delayMs` (0 = as fast as possible). */
function streamed(text: string, delayMs: number): MockLanguageModelV4 {
  const chunks: Chunk[] = [{ type: 'text-start', id: 't1' }];
  for (let at = 0; at < text.length; at += DELTA_CHARS) chunks.push({ type: 'text-delta', id: 't1', delta: text.slice(at, at + DELTA_CHARS) });
  chunks.push({ type: 'text-end', id: 't1' }, ...textStep('').slice(3));
  const short = textStep('รับทราบค่ะ');
  return new MockLanguageModelV4({
    doStream: async (options) => {
      // "เล่ายาว" in the newest user message asks for the long answer; anything else gets a short reply.
      const last = [...options.prompt].reverse().find((message) => message.role === 'user');
      const long = JSON.stringify(last ?? '').includes('เล่ายาว');
      return {
        stream: simulateReadableStream({ chunks: long ? chunks : short, chunkDelayInMs: long ? delayMs : 0, initialDelayInMs: 0 }),
      };
    },
  });
}

class Client {
  readonly received: Array<{ at: number; message: ServerMessage }> = [];
  readonly socket: WsClient;
  readonly openedAt: number;
  closedAt: number | null = null;

  constructor(socket: WsClient, openedAt: number) {
    this.socket = socket;
    this.openedAt = openedAt;
    socket.on('message', (data) => {
      this.received.push({ at: Date.now(), message: JSON.parse(String(data)) as ServerMessage });
    });
    socket.on('close', () => {
      this.closedAt = Date.now();
    });
  }

  static async open(url: string, hello: { client?: Record<string, unknown>; notifyOnly?: boolean } = {}, deflate = false): Promise<Client> {
    const started = Date.now();
    const socket = new WsClient(url, { perMessageDeflate: deflate });
    await new Promise<void>((resolve, reject) => {
      socket.once('open', () => resolve());
      socket.once('error', reject);
    });
    const client = new Client(socket, started);
    client.send({ type: 'hello', role: 'client', token: TOKEN, ...hello } as never);
    return client;
  }

  send(message: ClientMessage): void {
    this.socket.send(JSON.stringify(message));
  }

  async waitFor<T extends ServerMessage['type']>(
    type: T,
    match: (message: Extract<ServerMessage, { type: T }>) => boolean = () => true,
    timeoutMs = 60_000,
    from = 0,
  ): Promise<{ at: number; message: Extract<ServerMessage, { type: T }> }> {
    const deadline = Date.now() + timeoutMs;
    let seen = from;
    while (Date.now() < deadline) {
      for (; seen < this.received.length; seen += 1) {
        const entry = this.received[seen]!;
        if (entry.message.type === type && match(entry.message as never)) return entry as { at: number; message: Extract<ServerMessage, { type: T }> };
      }
      if (this.closedAt !== null) throw new Error(`socket closed while waiting for ${type}`);
      await sleep(20);
    }
    throw new Error(`no "${type}" within ${timeoutMs} ms; got ${this.received.map((entry) => entry.message.type).join(', ')}`);
  }

  close(): void {
    this.socket.close();
  }
}

/** Waits until the link stopped moving bytes for `quietMs`. */
async function settle(link: Link, quietMs = 1500): Promise<void> {
  let last = -1;
  let still = Date.now();
  while (Date.now() - still < quietMs) {
    if (link.stats.down !== last) {
      last = link.stats.down;
      still = Date.now();
    }
    await sleep(100);
  }
}

async function boot(model: MockLanguageModelV4, options: { bigAgent?: boolean } = {}) {
  // `tim` answers the timed turns: a 403-tool `mimi` is refused by the untrusted+shell rule.
  const parts = testCoreParts({ models: { mimi: model, tim: model } });
  let server = await startServer({ ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 }, parts.coreOptions);
  if (options.bigAgent) {
    // Give `mimi` the whole tool pool, as the owner's 401-tool agent has: what makes the old
    // welcome and `agents-list` heavy. Written to its file, then the core starts again.
    const admin = await Client.open(`ws://127.0.0.1:${server.port}/ws`);
    await admin.waitFor('welcome');
    admin.send({ type: 'agents-list' });
    const names = (await admin.waitFor('agents')).message.tools.map((tool) => tool.name);
    admin.close();
    await server.close();
    const file = path.join(parts.config.agentsDir, 'mimi', 'agent.md');
    fs.writeFileSync(file, fs.readFileSync(file, 'utf8').replace(/^tools: \[.*\]$/m, `tools: [${names.join(', ')}]`));
    server = await startServer({ ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 }, parts.coreOptions);
  }
  const { startSlowLink } = (await import(pathToFileURL(SCRIPT).href)) as { startSlowLink: (options: Record<string, unknown>) => Promise<Link> };
  return {
    server,
    direct: `ws://127.0.0.1:${server.port}/ws`,
    link: (rates: { down: number; up: number; latency: number }) =>
      startSlowLink({ listenHost: '127.0.0.1', listenPort: 0, targetHost: '127.0.0.1', targetPort: server.port, ...rates, quiet: true }),
    async stop() {
      await server.close();
      fs.rmSync(parts.root, { recursive: true, force: true });
    },
  };
}

/** The size of the full `agents-list` answer and how many tools `mimi` really holds. */
async function agentsSize(direct: string): Promise<{ bytes: number; mimiTools: number }> {
  const admin = await Client.open(direct);
  await admin.waitFor('welcome');
  admin.send({ type: 'agents-list' });
  const list = (await admin.waitFor('agents')).message;
  admin.close();
  const mimi = list.agents.find((agent) => agent.name === 'mimi') as AgentView;
  return { bytes: Buffer.byteLength(JSON.stringify(list)), mimiTools: mimi.tools.length };
}

const OLD_BURST: ClientMessage[] = [
  { type: 'overseer-get' },
  { type: 'agents-list' },
  { type: 'settings-get' },
  { type: 'chats-list' },
  { type: 'skills-list' },
  { type: 'tools-list' },
  { type: 'workflows-list' },
  { type: 'secrets-list' },
  { type: 'mail-watch' },
  { type: 'calendar-sync' },
] as ClientMessage[];
const LAZY_START: ClientMessage[] = [{ type: 'chats-list' }, { type: 'settings-get' }, { type: 'agents-list', summary: true }] as ClientMessage[];
const NEW_CAPS = ['chat-delta', 'chat-subscribe', 'welcome-lite'];
/**
 * slow-link.mjs waits the whole latency before each chunk it reads, one chunk after another,
 * so 300 ms also caps it at ~3 chunks a second (a real link pipelines its delay). Small frames
 * every ~180 ms then fall behind for that reason alone: MIMI_MEASURE_LATENCY_MS=0 measures
 * bandwidth only.
 */
const LATENCY_MS = Number(process.env.MIMI_MEASURE_LATENCY_MS ?? 300);

test('measure: bytes through slow-link, old client vs API 3 capabilities', { skip: !ENABLED, timeout: 600_000 }, async () => {
  const app = await boot(streamed(CORPUS, 0));
  const rows: string[] = [];
  try {
    const sender = await Client.open(app.direct);
    await sender.waitFor('welcome');
    sender.send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
    const chat = (await sender.waitFor('chat-history')).message.chat.id;
    let turns = 0;

    const measure = async (label: string, options: { caps?: string[]; notifyOnly?: boolean; deflate?: boolean }, run: (client: Client) => Promise<void>) => {
      const link = await app.link({ down: 128 * 1024, up: 32 * 1024, latency: 20 });
      const client = await Client.open(
        `ws://127.0.0.1:${link.port}/ws`,
        {
          ...(options.caps ? { client: { platform: 'android', api: 3, caps: options.caps } } : {}),
          ...(options.notifyOnly ? { notifyOnly: true } : {}),
        },
        options.deflate ?? false,
      );
      const welcome = (await client.waitFor('welcome')).message;
      const welcomeBytes = Buffer.byteLength(JSON.stringify(welcome));
      link.stats.down = 0;
      link.stats.up = 0;
      await run(client);
      await settle(link, 600);
      rows.push(`${label.padEnd(40)} welcome=${welcomeBytes} B  down=${link.stats.down} B  up=${link.stats.up} B`);
      client.close();
      await sleep(100);
      await link.close();
    };

    const oneTurn = async (client: Client) => {
      turns += 1;
      client.send({ type: 'chat-open', chatId: chat });
      client.send({ type: 'chat-send', chatId: chat, text: 'เล่ายาว ๆ', clientId: `measure-${turns}` });
      await client.waitFor('busy', (message) => message.chatId === chat && message.done === true, 120_000);
    };

    await measure('old client (no caps, no deflate)', {}, oneTurn);
    await measure('old client + deflate (e.g. a browser)', { deflate: true }, oneTurn);
    await measure('chat-delta (no deflate)', { caps: ['chat-delta'] }, oneTurn);
    await measure('chat-delta + deflate', { caps: ['chat-delta'], deflate: true }, oneTurn);
    await measure('notify-only during one turn', { caps: ['notify-only'], notifyOnly: true }, async (service) => {
      turns += 1;
      sender.send({ type: 'chat-send', chatId: chat, text: 'เล่ายาว notify', clientId: `measure-${turns}` });
      await service.waitFor('notification', (message) => message.notification.kind === 'message', 120_000);
      await sender.waitFor('busy', (message) => message.chatId === chat && message.done === true, 120_000);
    });

    console.log(`\n# slow-link bytes, one answer of ${CORPUS.length} Thai/mixed characters in ${Math.ceil(CORPUS.length / DELTA_CHARS)} deltas`);
    for (const row of rows) console.log(`# ${row}`);
    assert.equal(rows.length, 5);
  } finally {
    await app.stop();
  }
});

test('measure: WP1 timings at 5 KB/s down, 3 KB/s up, 300 ms (old client vs API 3)', { skip: !ENABLED, timeout: 900_000 }, async () => {
  // About 40 tokens a second, as a fast model streams.
  const app = await boot(streamed(CORPUS, 25), { bigAgent: true });
  const lines: string[] = [];
  const failures: string[] = [];
  try {
    const agents = await agentsSize(app.direct);
    lines.push(`full agents-list with mimi holding the whole tool pool (${agents.mimiTools} tools): ${agents.bytes} B`);
    const observer = await Client.open(app.direct);
    await observer.waitFor('welcome');
    observer.send({ type: 'chat-create', kind: 'direct', agents: ['tim'] });
    const chat = (await observer.waitFor('chat-history')).message.chat.id;

    for (const profile of [
      { label: 'old client', caps: [] as string[], deflate: false, burst: OLD_BURST },
      { label: 'API 3 + deflate', caps: NEW_CAPS, deflate: true, burst: LAZY_START },
    ]) {
      const link = await app.link({ down: 5 * 1024, up: 3 * 1024, latency: LATENCY_MS });
      const client = await Client.open(
        `ws://127.0.0.1:${link.port}/ws`,
        profile.caps.length > 0 ? { client: { platform: 'android', api: 3, caps: profile.caps } } : {},
        profile.deflate,
      );
      try {
      // (1) open the app: chat list and settings (ready to type).
      const welcome = await client.waitFor('welcome', () => true, 120_000);
      for (const message of profile.burst) client.send(message);
      client.send({ type: 'presence', chatId: chat, visible: true });
      client.send({ type: 'chat-open', chatId: chat });
      const chats = await client.waitFor('chats', () => true, 300_000);
      const settings = await client.waitFor('settings', () => true, 300_000);
      const history = await client.waitFor('chat-history', () => true, 300_000);
      const ready = Math.max(chats.at, settings.at, history.at) - client.openedAt;
      await settle(link);
      const startBytes = link.stats.down;
      lines.push(
        `${profile.label}: welcome at ${welcome.at - client.openedAt} ms, chat list + settings + open chat at ${ready} ms, ` +
          `start-up down ${startBytes} B (welcome frame ${Buffer.byteLength(JSON.stringify(welcome.message))} B)`,
      );

      // (2) a 200-character message reaches the server.
      const slug = profile.label.replace(/[^\w]+/g, '-');
      const id = `${slug}-send`;
      const sentAt = Date.now();
      client.send({ type: 'chat-send', chatId: chat, text: 'ก'.repeat(200), clientId: id });
      const ack = await client.waitFor('chat-ack', (message) => message.clientId === id, 120_000);
      await client.waitFor('busy', (message) => message.chatId === chat && message.done === true, 120_000);
      lines.push(`${profile.label}: chat-send (200 chars) -> chat-ack ${ack.at - sentAt} ms`);
      await settle(link);

      // (3) a long answer streams; how far behind the server does the text arrive?
      const before = link.stats.down;
      const fromObserver = observer.received.length;
      const fromClient = client.received.length;
      const streamId = `${slug}-stream`;
      client.send({ type: 'chat-send', chatId: chat, text: 'เล่ายาว ๆ', clientId: streamId });
      const emitted = await observer.waitFor('chat-event', (message) => message.event.type === 'run-finish', 300_000, fromObserver);
      const arrived = await client.waitFor('chat-event', (message) => message.event.type === 'run-finish', 600_000, fromClient);
      const firstDelta = observer.received.slice(fromObserver).find((entry) => entry.message.type === 'chat-event' && entry.message.event.type === 'text-delta');
      const text = client.received
        .slice(fromClient)
        .flatMap((entry) => (entry.message.type === 'chat-event' && entry.message.event.type === 'text-delta' ? [entry.message.event.text] : []))
        .join('');
      const frames = client.received.slice(fromClient).filter((entry) => entry.message.type === 'chat-event' && entry.message.event.type === 'text-delta').length;
      await settle(link);
      lines.push(
        `${profile.label}: stream of ${CORPUS.length} chars took the server ${emitted.at - (firstDelta?.at ?? emitted.at)} ms; ` +
          `run-finish reached the client ${arrived.at - emitted.at} ms after the server sent it; ` +
          `${frames} text frames, ${link.stats.down - before} B down; socket ${client.closedAt === null ? 'stayed open' : 'CLOSED'}`,
      );
      assert.equal(text, CORPUS, `${profile.label}: the streamed text arrived whole and in order`);
      assert.equal(client.closedAt, null, `${profile.label}: the socket was not dropped`);
      } catch (error) {
        const last = client.received.slice(-5).map((entry) => entry.message.type).join(', ');
        const errors = client.received.flatMap((entry) => (entry.message.type === 'error' ? [entry.message.message] : [])).join(' | ');
        if (errors) failures.push(`${profile.label}: server errors: ${errors.slice(0, 400)}`);
        failures.push(`${profile.label}: ${(error as Error).message.slice(0, 300)} (last frames: ${last}; closed: ${client.closedAt !== null})`);
      } finally {
        client.close();
        await sleep(200);
        await link.close();
      }
    }
    observer.close();
  } finally {
    console.log(`\n# WP1 timings through slow-link (5 KB/s down, 3 KB/s up, ${LATENCY_MS} ms latency)`);
    for (const line of lines) console.log(`# ${line}`);
    for (const line of failures) console.log(`# FAILED ${line}`);
    await app.stop();
  }
  assert.deepEqual(failures, []);
});
