import fs from 'node:fs';
import path from 'node:path';
import { LocalConsent, PcAgent, type ConsentRequest } from '@mimi/pc-agent';
import type { ClientMessage, ServerMessage } from '@mimi/shared';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';
import { fakeModels, replyingModel, type scriptedModel } from './helpers.ts';

const TOKEN = 'code-work-token';
export const CATALOG = new ModelCatalog({
  lab: {
    name: 'Lab',
    npm: '@ai-sdk/openai-compatible',
    api: 'http://127.0.0.1:1/v1',
    env: [],
    models: { flash: { name: 'Flash' }, coder: { name: 'Coder' }, reviewer: { name: 'Reviewer' } },
  },
});

type Scripted = ReturnType<typeof scriptedModel>;

export interface HarnessOptions {
  mimi: Scripted;
  /** Models by `provider/model` name, for coding sessions that name one. */
  models?: Record<string, Scripted>;
  /** The coding sessions' default model. */
  chat?: Scripted;
  /** The core is on another machine: no local tools, a real PC agent does the work. */
  remote?: boolean;
  /** Answers the questions on the PC's screen (remote only). */
  say?: (request: ConsentRequest) => boolean;
}

/** A core with Mimi in a chat, coding sessions with scripted models, and (optionally) a PC of its own. */
export async function codeHarness(options: HarnessOptions) {
  const parts = testCoreParts({ settings: { model: 'lab/flash', provider: { lab: {} } } });
  // A database on disk, so a restart of the core finds what the last one left.
  const config = { ...parts.config, dbPath: path.join(parts.root, 'mimi.db'), token: TOKEN, host: '127.0.0.1', port: 0, ...(options.remote ? { localPcTools: false } : {}) };
  const boot = () =>
    startServer(config, {
      settings: parts.settings,
      catalog: CATALOG,
      models: fakeModels({
        chat: options.chat ?? options.mimi,
        small: replyingModel([{ text: 'nothing' }]),
        byModel: { mimi: options.mimi, ...options.models },
      }),
    });
  let server = await boot();

  // Where the code lives: the PC's folders are not the core's when the core is somewhere else.
  const allowed = options.remote ? path.join(parts.root, 'pc-disk') : parts.config.allowedDirs[0]!;
  fs.mkdirSync(allowed, { recursive: true });

  const asked: ConsentRequest[] = [];
  const inbox: ServerMessage[] = [];
  let socket: WebSocket;
  let pc: PcAgent | undefined;
  const send = (message: ClientMessage) => socket.send(JSON.stringify(message));
  const until = async <T>(find: () => T | undefined, what = 'something'): Promise<T> => {
    const deadline = Date.now() + 20_000;
    for (;;) {
      const found = find();
      if (found !== undefined && found !== false) return found;
      if (Date.now() > deadline) throw new Error(`timed out waiting for ${what}; got ${[...new Set(inbox.map((reply) => reply.type))].join(', ')}`);
      await new Promise((resolve) => setTimeout(resolve, 25));
    }
  };
  const frame = <T extends ServerMessage['type']>(type: T, match: (reply: Extract<ServerMessage, { type: T }>) => boolean = () => true, from = 0) =>
    until(() => inbox.slice(from).find((reply): reply is Extract<ServerMessage, { type: T }> => reply.type === type && match(reply as never)), type);

  const connect = async () => {
    socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
    socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
    await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
    const from = inbox.length;
    send({ type: 'hello', role: 'client', token: TOKEN });
    await frame('welcome', () => true, from);
  };
  const connectPc = async () => {
    pc = new PcAgent({
      url: `ws://127.0.0.1:${server.port}/ws`,
      token: TOKEN,
      allowedDirs: [allowed],
      name: 'test-pc',
      consent: new LocalConsent({
        prompt: {
          ask: async (request) => {
            asked.push(request);
            return (options.say ?? (() => true))(request);
          },
        },
      }),
    });
    const from = inbox.length;
    pc.start();
    await frame('pc-status', (reply) => reply.online, from);
  };
  await connect();
  if (options.remote) await connectPc();

  send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
  const chatId = (await frame('chat-history')).chat.id;

  /** Sends the user's words to Mimi and answers each permission card as it comes, until the turn ends. */
  const say = async (text: string, answer: (tool: string, summary: string) => boolean = () => true) => {
    const from = inbox.length;
    const cards: Array<{ tool: string; summary: string; noGrant?: boolean }> = [];
    const done = new Set<string>();
    send({ type: 'chat-send', chatId, text, attachments: [] });
    await until(() => {
      for (const reply of inbox.slice(from)) {
        if (reply.type !== 'chat-event' || reply.event.type !== 'permission-request' || done.has(reply.event.request.id)) continue;
        const request = reply.event.request;
        done.add(request.id);
        cards.push({ tool: request.tool, summary: request.summary, ...(request.noGrant ? { noGrant: true } : {}) });
        send({ type: 'permission-response', requestId: request.id, allow: answer(request.tool, request.summary) });
      }
      return inbox.slice(from).find((reply) => reply.type === 'chat-event' && reply.event.type === 'run-finish');
    }, 'the end of Mimi\'s turn');
    const results = inbox.slice(from).flatMap((reply) => (reply.type === 'chat-event' && reply.event.type === 'tool-result' ? [reply.event.result] : []));
    return { cards, results };
  };

  /** The newest messages of Mimi's chat. */
  const chatMessages = async () => {
    const from = inbox.length;
    send({ type: 'chat-open', chatId });
    return (await frame('chat-history', () => true, from)).messages;
  };

  return {
    parts,
    inbox,
    send,
    until,
    frame,
    say,
    chatMessages,
    chatId,
    allowed,
    asked,
    get server() {
      return server;
    },
    get pc() {
      return pc;
    },
    /** The core restarts on the same address; the client connects again, and the PC agent does so by itself (with what it remembers). */
    async restartCore() {
      const port = server.port;
      socket.close();
      await server.close();
      config.port = port;
      server = await boot();
      await connect();
    },
    async stopPc() {
      const from = inbox.length;
      pc?.stop();
      pc = undefined;
      await frame('pc-status', (reply) => !reply.online, from);
    },
    startPc: connectPc,
    async stop() {
      socket.close();
      pc?.stop();
      await server.close();
      // A command that was just killed may hold its folder for a moment (Windows).
      for (let wait = 0; ; wait++) {
        try {
          fs.rmSync(parts.root, { recursive: true, force: true });
          break;
        } catch (error) {
          if (wait > 50) throw error;
          await new Promise((resolve) => setTimeout(resolve, 200));
        }
      }
    },
  };
}
