import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import type { ClientMessage, ServerMessage, WorkflowView } from '@mimi/shared';
import type { MockLanguageModelV4 } from 'ai/test';
import { TurnQueueStore, queuedView } from '../chat/turn-queue.ts';
import { openDb } from '../db/db.ts';
import { type ChatTurnEvent } from '../chat/engine.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { hangingModel, makeTestCore, testCoreParts, type TestCore } from './core-helpers.ts';
import { fakeModels, replyingModel, scriptedModel, textStep } from './helpers.ts';

const TOKEN = 'side-token';

async function turn(
  target: TestCore,
  input: { chatId: number; text: string; sessionId?: number; canSide?: boolean },
) {
  const items: ChatTurnEvent[] = [];
  for await (const item of target.core.engine.runTurn(input)) items.push(item);
  return {
    items,
    session: items.find((item) => item.type === 'session')!,
    userMessage: items.find((item) => item.type === 'user-message'),
  };
}

const promptsOf = (model: MockLanguageModelV4): string[] => model.doStreamCalls.map((call) => JSON.stringify(call.prompt));

const threadTexts = (target: { core: TestCore['core'] }, thread: string) =>
  target.core.deps.messages.page(thread, undefined, 50).map((message) => `${message.role}:${message.text}`);

test('engine routing: an explicit session is honoured, a plain send still lands in the main room', async () => {
  const mimi = scriptedModel([textStep('ตอบห้องหลักค่ะ'), textStep('ตอบห้องลูกค่ะ')]);
  const target = await makeTestCore({ models: { mimi } });
  const chats = target.core.chats;
  const chat = chats.directChat('mimi');
  const other = chats.directChat('tim');
  const otherSession = chats.currentSession(other.id, 60_000).session;

  const mainTurn = await turn(target, { chatId: chat.id, text: 'MAINSECRET ความลับห้องหลัก' });
  assert.ok(mainTurn.session.type === 'session');
  const main = mainTurn.session.session;
  chats.describe(main.id, { summary: 'MAINSUMMARY ความสรุปของห้องหลัก' });

  // A side room that already holds the agent's opening words (as opening it leaves it).
  const side = chats.newSideSession({ chatId: chat.id, parentId: main.id, title: 'Quiz', brief: 'เล่นเกมทายคำ' });
  target.core.deps.messages.append({ thread: side.thread, traceId: 't-open', agent: 'mimi', role: 'assistant', content: 'OPENING มาเล่นกัน', text: 'OPENING มาเล่นกัน' });
  const freshSide = chats.newSideSession({ chatId: chat.id, parentId: main.id, title: 'Fresh', brief: 'วาดรูป' });
  let contextCalls = 0;
  target.core.sideSessions.context = (session) => `SIDECONTEXT-${++contextCalls} brief=${session.brief}`;

  const sideTurn = await turn(target, { chatId: chat.id, text: 'ขอคำใบ้หน่อย', sessionId: side.id, canSide: true });
  assert.ok(sideTurn.session.type === 'session');
  assert.deepEqual([sideTurn.session.session.id, sideTurn.session.started], [side.id, false], 'the exact room, not a new one');
  assert.deepEqual(threadTexts(target, side.thread), ['assistant:OPENING มาเล่นกัน', 'user:ขอคำใบ้หน่อย', 'assistant:ตอบห้องลูกค่ะ']);
  assert.deepEqual(threadTexts(target, main.thread), ['user:MAINSECRET ความลับห้องหลัก', 'assistant:ตอบห้องหลักค่ะ'], 'the main room is untouched');
  const sidePrompt = promptsOf(mimi).at(-1)!;
  assert.match(sidePrompt, /SIDECONTEXT-1 brief=เล่นเกมทายคำ/, 'the first side message carries the side context');
  assert.doesNotMatch(sidePrompt, /MAINSECRET|MAINSUMMARY/, 'no main-room history or carry-over summary leaks in');

  // A fresh side room (no messages at all) also gets the side context, not carry-over.
  await turn(target, { chatId: chat.id, text: 'เริ่มวาด', sessionId: freshSide.id });
  const freshPrompt = promptsOf(mimi).at(-1)!;
  assert.match(freshPrompt, /SIDECONTEXT-2 brief=วาดรูป/);
  assert.doesNotMatch(freshPrompt, /MAINSUMMARY/, 'carry-over never serves a side room');

  // The second user message of the side room gets no new side context (the first
  // message's context rides along in history, like carry-over always has).
  await turn(target, { chatId: chat.id, text: 'อีกรอบ', sessionId: side.id });
  assert.equal(contextCalls, 2, 'side context is asked for once per side room, at its first user message');

  // Without a sessionId the message lands in the current main room, newer side rooms or not.
  const plain = await turn(target, { chatId: chat.id, text: 'กลับมาห้องหลัก' });
  assert.ok(plain.session.type === 'session');
  assert.equal(plain.session.session.id, main.id);
  assert.equal(chats.defaultSession(chat.id)?.id, main.id);

  // Another chat's session (or a missing one) is an error, and nothing rotates or is stored.
  const sessionCount = chats.sessions(chat.id).length;
  const otherCount = target.core.deps.messages.page(otherSession.thread, undefined, 10).length;
  await assert.rejects(turn(target, { chatId: chat.id, text: 'ผิดห้อง', sessionId: otherSession.id }), /does not belong to chat/);
  await assert.rejects(turn(target, { chatId: chat.id, text: 'ผิดห้อง', sessionId: 999_999 }), /does not exist/);
  assert.equal(chats.sessions(chat.id).length, sessionCount, 'no new session was started');
  assert.equal(chats.defaultSession(chat.id)?.id, main.id);
  assert.equal(target.core.deps.messages.page(otherSession.thread, undefined, 10).length, otherCount, 'nothing was stored in the other chat');
  await target.cleanup();
});

test('core: postUserMessage honours an explicit session; forking a side room keeps it a side room', async () => {
  const target = await makeTestCore({});
  const chats = target.core.chats;
  const chat = chats.directChat('mimi');
  const other = chats.directChat('tim');
  const otherSession = chats.currentSession(other.id, 60_000).session;
  const main = chats.currentSession(chat.id, 60_000).session;
  target.core.deps.messages.append({ thread: main.thread, traceId: 't', agent: 'mimi', role: 'user', content: 'ห้องหลัก', text: 'ห้องหลัก' });
  const side = chats.newSideSession({ chatId: chat.id, parentId: main.id, title: 'Quiz', brief: 'brief-หนึ่ง' });
  target.core.deps.messages.append({ thread: side.thread, traceId: 't', agent: 'mimi', role: 'assistant', content: 'เปิดห้อง', text: 'เปิดห้อง' });

  const intoSide = target.core.postUserMessage(chat.id, 'ลงห้องลูก', [], side.id);
  assert.equal(intoSide.sessionId, side.id);
  assert.equal(threadTexts(target, side.thread).at(-1), 'user:ลงห้องลูก');

  const intoMain = target.core.postUserMessage(chat.id, 'ลงห้องหลัก');
  assert.equal(intoMain.sessionId, main.id, 'no sessionId: the current main room, even with a newer side room');
  assert.throws(() => target.core.postUserMessage(chat.id, 'ผิดห้อง', [], otherSession.id), /does not belong to chat/);
  assert.throws(() => target.core.postUserMessage(chat.id, 'ผิดห้อง', [], 999_999), /does not exist/);

  const sideFork = target.core.forkSession(side.id);
  assert.deepEqual([sideFork.side, sideFork.parentId, sideFork.brief], [true, main.id, 'brief-หนึ่ง'], 'a fork of a side room stays under the same main room');
  assert.deepEqual(threadTexts(target, sideFork.thread), threadTexts(target, side.thread), 'the conversation is copied');
  assert.equal(chats.defaultSession(chat.id)?.id, main.id, 'the fork does not become the default room');

  const mainFork = target.core.forkSession(main.id);
  assert.deepEqual([mainFork.side, mainFork.parentId], [false, main.id], 'a main fork still nests under its original');
  await target.cleanup();
});

test('turn queue: a sessionId rides the stored payload across a claim', () => {
  const store = new TurnQueueStore(openDb(':memory:'));
  const added = store.add(7, { text: 'เข้าห้องลูก', attachments: [], sessionId: 42, canSide: true, clientId: 'c-side' });
  assert.deepEqual([added.payload.sessionId, added.payload.canSide], [42, true]);
  assert.equal(queuedView(added).sessionId, 42, 'the queue view names the room');
  const claimed = store.claimNext(7)!;
  assert.deepEqual([claimed.payload.sessionId, claimed.payload.canSide, claimed.payload.clientId], [42, true, 'c-side']);
});

/** A test project (root + file database) removed once every server started on it is closed. */
function project(t: TestContext) {
  const parts = Object.assign(testCoreParts(), { stops: [] as Array<() => Promise<void>> });
  t.after(async () => {
    for (const stop of parts.stops) await stop();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  return parts;
}

const until = async (check: () => boolean, what: string, ms = 10_000): Promise<void> => {
  const deadline = Date.now() + ms;
  while (Date.now() < deadline) {
    if (check()) return;
    await new Promise((resolve) => setTimeout(resolve, 20));
  }
  throw new Error(`timed out: ${what}`);
};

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
  const waitFrame = async <T extends ServerMessage['type']>(
    from: number,
    type: T,
    match: (frame: Extract<ServerMessage, { type: T }>) => boolean = () => true,
    what: string = type,
  ): Promise<Extract<ServerMessage, { type: T }>> => {
    let found: Extract<ServerMessage, { type: T }> | undefined;
    await until(() => {
      found = inbox.slice(from).find((frame): frame is Extract<ServerMessage, { type: T }> => frame.type === type && match(frame as never));
      return found !== undefined;
    }, what);
    return found!;
  };
  /** Sends a message and waits for its turn to finish (in `sessionId`'s room when given). */
  const finished = async (message: ClientMessage, from: number, sessionId?: number) => {
    send(message);
    return waitFrame(from, 'chat-event', (frame) => {
      const event = frame.event as { type?: string };
      return event.type === 'run-finish' && (sessionId === undefined || frame.sessionId === sessionId);
    }, 'run-finish');
  };
  let open = true;
  const stop = async () => {
    if (!open) return;
    open = false;
    socket.close();
    await server.close();
  };
  parts.stops.push(stop);
  return { server, inbox, send, stop, waitFrame, finished };
}

const workflow = (overrides: Partial<WorkflowView> = {}): WorkflowView => ({
  name: 'flow',
  agent: 'mimi',
  title: 'Flow',
  description: '',
  enabled: true,
  trigger: { pool: 'manual', config: {} },
  webhook: null,
  nodes: [],
  ...overrides,
});

test('server routing: side sends, frames, duplicates, triggers, update and fork', async (t) => {
  const parts = project(t);
  const mimi = scriptedModel([textStep('ตอบห้องหลักค่ะ'), textStep('ตอบห้องลูกค่ะ'), textStep('ตอบพื้นค่ะ')]);
  const app = await boot(parts, mimi);
  const core = app.server.core;
  await app.waitFrame(0, 'welcome');

  let mark = app.inbox.length;
  app.send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
  const opened = await app.waitFrame(mark, 'chat-history');
  const chatId = opened.chat.id;

  mark = app.inbox.length;
  await app.finished({ type: 'chat-send', chatId, text: 'MAINSECRET ห้องหลัก', clientId: 'm-1' }, mark);
  const main = core.chats.defaultSession(chatId)!;
  mark = app.inbox.length;
  app.send({ type: 'chat-open', chatId });
  const mainHistory = await app.waitFrame(mark, 'chat-history');
  assert.deepEqual([mainHistory.session?.id, mainHistory.defaultSessionId, mainHistory.sessions[0]?.id], [main.id, main.id, main.id]);

  const side = core.chats.newSideSession({ chatId, parentId: main.id, title: 'Quiz', brief: 'เล่นเกมทายคำ' });
  core.deps.messages.append({ thread: side.thread, traceId: 't-open', agent: 'mimi', role: 'assistant', content: 'OPENING มาเล่นกัน', text: 'OPENING มาเล่นกัน' });
  core.sideSessions.context = () => 'SIDECONTEXT-SERVER';

  // Into the side room: stored there, announced with chat-sessions only, prompt stays clean.
  mark = app.inbox.length;
  await app.finished({ type: 'chat-send', chatId, text: 'ขอคำใบ้', sessionId: side.id, canSide: true, clientId: 's-1' }, mark, side.id);
  await app.waitFrame(mark, 'chat-sessions', (frame) => frame.sessions.some((entry) => entry.id === side.id), 'chat-sessions for the side turn');
  const sinceSide = app.inbox.slice(mark);
  assert.ok(!sinceSide.some((frame) => frame.type === 'chat-session' && frame.session.id === side.id), 'no chat-session names a side room');
  assert.ok(sinceSide.some((frame) => frame.type === 'chat-sessions' && frame.defaultSessionId === main.id), 'chat-sessions names the main room');
  assert.deepEqual(threadTexts({ core }, side.thread), ['assistant:OPENING มาเล่นกัน', 'user:ขอคำใบ้', 'assistant:ตอบห้องลูกค่ะ']);
  assert.deepEqual(threadTexts({ core }, main.thread), ['user:MAINSECRET ห้องหลัก', 'assistant:ตอบห้องหลักค่ะ'], 'the main room is untouched');
  const sidePrompt = promptsOf(mimi).at(-1)!;
  assert.match(sidePrompt, /SIDECONTEXT-SERVER/);
  assert.doesNotMatch(sidePrompt, /MAINSECRET/, 'the side prompt carries no main-room history');

  // The chat list and the widget still follow the main room (its preview, not the side reply).
  mark = app.inbox.length;
  app.send({ type: 'chats-list' });
  const chatsFrame = await app.waitFrame(mark, 'chats');
  assert.equal(chatsFrame.chats.find((entry) => entry.id === chatId)?.preview, 'ตอบห้องหลักค่ะ');
  const widget = (await (await fetch(`http://127.0.0.1:${app.server.port}/api/widget`, { headers: { authorization: `Bearer ${TOKEN}` } })).json()) as {
    chats: Array<{ id: number; preview: string }>;
  };
  assert.equal(widget.chats.find((entry) => entry.id === chatId)?.preview, 'ตอบห้องหลักค่ะ', 'the widget follows the main room too');

  // A plain send afterwards still lands in the main room and announces it with chat-session.
  mark = app.inbox.length;
  await app.finished({ type: 'chat-send', chatId, text: 'ข้อความห้องหลัก' }, mark, main.id);
  assert.ok(app.inbox.slice(mark).some((frame) => frame.type === 'chat-session' && frame.session.id === main.id), 'the main room is announced as before');
  assert.equal(threadTexts({ core }, main.thread).at(-1), 'assistant:ตอบพื้นค่ะ');

  // The same clientId again: acknowledged as a duplicate, and the history is the side room's.
  mark = app.inbox.length;
  app.send({ type: 'chat-send', chatId, text: 'ขอคำใบ้', sessionId: side.id, clientId: 's-1' });
  const ack = await app.waitFrame(mark, 'chat-ack', (frame) => frame.clientId === 's-1' && frame.duplicate === true);
  assert.equal(ack.duplicate, true);
  const dupHistory = await app.waitFrame(mark, 'chat-history');
  assert.equal(dupHistory.session?.id, side.id, 'a duplicate answers with the room it was sent to');
  assert.equal(threadTexts({ core }, side.thread).filter((entry) => entry === 'user:ขอคำใบ้').length, 1, 'stored once');

  // A session of another chat is an error; nothing lands anywhere and no room rotates.
  app.send({ type: 'chat-create', kind: 'direct', agents: ['tim'] });
  const otherId = core.chats.directChat('tim').id;
  const otherSession = core.chats.currentSession(otherId, 60_000).session;
  const roomsBefore = core.chats.sessions(chatId).length;
  mark = app.inbox.length;
  app.send({ type: 'chat-send', chatId, text: 'ผิดห้อง', sessionId: otherSession.id });
  const failure = await app.waitFrame(mark, 'error', (frame) => frame.requestType === 'chat-send');
  assert.match(failure.message, /does not belong to chat/);
  assert.equal(core.chats.sessions(chatId).length, roomsBefore);
  assert.ok(!threadTexts({ core }, main.thread).includes('user:ผิดห้อง'));
  assert.ok(!threadTexts({ core }, side.thread).includes('user:ผิดห้อง'));

  // session-context without a sessionId measures the main room, not the newer side room.
  mark = app.inbox.length;
  app.send({ type: 'session-context', chatId });
  const context = await app.waitFrame(mark, 'session-context');
  assert.equal(context.sessionId, main.id);

  // Chat triggers: the plain send is taken by the workflow, the side send is answered by the agent.
  core.workflows.save(
    workflow({
      name: 'note',
      trigger: { pool: 'chat', config: { match: 'starts_with', pattern: '/จด', reply: 'workflow_only' } },
      nodes: [{ id: 'n1', type: 'chat', title: 'ตอบ', config: { text: 'จดแล้ว: {{ $json.rest }}' }, links: { main: [] } }],
    }),
  );
  const callsBefore = mimi.doStreamCalls.length;
  app.send({ type: 'chat-send', chatId, text: '/จด ซื้อนม' });
  await until(() => threadTexts({ core }, main.thread).includes('assistant:จดแล้ว: ซื้อนม'), 'workflow answer in the main room');
  assert.equal(mimi.doStreamCalls.length, callsBefore, 'a consumed trigger does not reach the agent');
  assert.equal(core.workflowRuns.list('mimi/note').length, 1);

  mark = app.inbox.length;
  await app.finished({ type: 'chat-send', chatId, text: '/จด ซื้อนม', sessionId: side.id }, mark, side.id);
  await until(() => threadTexts({ core }, side.thread).includes('user:/จด ซื้อนม'), 'the side message stored');
  assert.ok(mimi.doStreamCalls.length > callsBefore, 'the agent answered in the side room');
  await new Promise((resolve) => setTimeout(resolve, 250));
  assert.equal(core.workflowRuns.list('mimi/note').length, 1, 'chat triggers never take a side-room message');

  // session-update: a side room ignores parentId, and is announced with chat-sessions.
  mark = app.inbox.length;
  app.send({ type: 'session-update', sessionId: side.id, title: 'Quiz 2', parentId: otherSession.id });
  await app.waitFrame(mark, 'chat-sessions', (frame) => frame.sessions.some((entry) => entry.id === side.id && entry.title === 'Quiz 2'), 'side update announced');
  assert.equal(core.chats.getSession(side.id)?.parentId, main.id, 'a side room cannot be re-nested');
  assert.equal(core.chats.getSession(side.id)?.title, 'Quiz 2');
  assert.ok(!app.inbox.slice(mark).some((frame) => frame.type === 'chat-session' && frame.session.id === side.id));

  // ... while updating the current main room still goes out as chat-session.
  mark = app.inbox.length;
  app.send({ type: 'session-update', sessionId: main.id, title: 'ห้องหลักใหม่' });
  await app.waitFrame(mark, 'chat-session', (frame) => frame.session.id === main.id && frame.session.title === 'ห้องหลักใหม่', 'main update announced');

  // Forking the side room: the fork is a side room of the same main room, announced as chat-sessions.
  mark = app.inbox.length;
  app.send({ type: 'session-update', sessionId: side.id, fork: true });
  const forkHistory = await app.waitFrame(mark, 'chat-history', (frame) => frame.session !== null && frame.session.id !== side.id && frame.session.id !== main.id, 'fork history');
  const fork = core.chats.getSession(forkHistory.session!.id)!;
  assert.deepEqual([fork.side, fork.parentId, fork.brief], [true, main.id, side.brief]);
  assert.ok(!app.inbox.slice(mark).some((frame) => frame.type === 'chat-session' && frame.session.id === fork.id), 'a side fork is not announced as chat-session');
  assert.equal(core.chats.defaultSession(chatId)?.id, main.id);
});

test('server: a queued side-room turn survives a restart and still lands in its room', async (t) => {
  const parts = project(t);
  const first = await boot(parts, hangingModel());
  first.send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
  const chatId = await first.waitFrame(0, 'chat-history').then((frame) => frame.chat.id);
  first.send({ type: 'chat-send', chatId, text: 'first', clientId: 'q-1' });
  await until(() => first.inbox.some((frame) => frame.type === 'chat-message' && frame.message.text === 'first'), 'first message stored');
  const core1 = first.server.core;
  const main = core1.chats.defaultSession(chatId)!;
  const side = core1.chats.newSideSession({ chatId, parentId: main.id, title: 'Quiz', brief: 'เล่นเกม' });

  first.send({ type: 'chat-send', chatId, text: 'side-queued', sessionId: side.id, canSide: true, clientId: 'q-side' });
  const queued = await first.waitFrame(0, 'queue', (frame) => frame.items.some((item) => item.sessionId === side.id), 'queued side turn named');
  assert.ok(queued.items.some((item) => item.text === 'side-queued' && item.sessionId === side.id));
  const stored = core1.db.prepare(`SELECT payload FROM turn_queue WHERE client_id = 'q-side'`).get() as { payload: string };
  assert.deepEqual([JSON.parse(stored.payload).sessionId, JSON.parse(stored.payload).canSide], [side.id, true], 'the row itself carries the room');
  await first.stop();

  const answering = scriptedModel([textStep('ตอบแล้วค่ะ')]);
  const second = await boot(parts, answering);
  const core2 = second.server.core;
  await second.waitFrame(0, 'queue', (frame) => frame.items.some((item) => item.sessionId === side.id && item.text === 'side-queued'), 'side turn still queued after restart');
  const mark = second.inbox.length;
  second.send({ type: 'queue-resume', chatId });
  await until(() => threadTexts({ core: core2 }, side.thread).includes('user:side-queued'), 'side turn ran in its room');
  await second.waitFrame(mark, 'chat-event', (frame) => (frame.event as { type?: string }).type === 'run-finish' && frame.sessionId === side.id, 'side turn finished');
  assert.ok(threadTexts({ core: core2 }, side.thread).some((entry) => entry === 'assistant:ตอบแล้วค่ะ'));
  assert.ok(!threadTexts({ core: core2 }, main.thread).includes('user:side-queued'), 'never in the main room');
});
