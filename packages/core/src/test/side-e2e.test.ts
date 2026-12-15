import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import type { ClientMessage, ServerMessage, SideSessionData, StoredMessage } from '@mimi/shared';
import type { MockLanguageModelV4 } from 'ai/test';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { reactiveModel, testCoreParts } from './core-helpers.ts';
import { fakeModels, replyingModel, textStep, toolStep } from './helpers.ts';

const TOKEN = 'side-e2e-token';
const MAIN_SECRET = 'MAINSECRET-รหัสลับห้องหลัก';

/**
 * The scripted model plays Mimi by looking at the latest user message of the prompt
 * it was sent (history carries every earlier message, so "includes" checks on the
 * whole prompt would replay old turns). Tool results are matched on the prompt text,
 * which only holds them inside the turn that called the tool.
 */
function mimiModel(): MockLanguageModelV4 {
  let opens = 0;
  return reactiveModel((promptJson) => {
    if (promptJson.includes('Opened side session #')) return textStep('กดการ์ดเข้าห้องลูกได้เลยค่ะ');
    if (promptJson.includes('Finishing this side session is queued')) return textStep('จบเกมแล้ว สรุปจะไปโผล่ที่ห้องหลักค่ะ');
    const prompt = JSON.parse(promptJson) as Array<{ role: string; content?: unknown }>;
    // The user’s own words are the first text part of the last user message; the `<context>`
    // block after them (time, and in a side room the brief and opening words) is not theirs.
    const lastUser = [...prompt].reverse().find((message) => message.role === 'user');
    const parts = Array.isArray(lastUser?.content) ? (lastUser.content as Array<{ type?: string; text?: string }>) : [];
    const text = parts.find((part) => part.type === 'text' && !part.text?.startsWith('<context>'))?.text ?? '';
    if (text.includes('มาเล่นยากซี่กัน')) {
      return toolStep(
        'open_side_session',
        { title: 'ยากซี่', brief: 'เกมทายคำ ใบ้ทีละคำ ผู้ใช้ตอบชื่อสัตว์', opening: 'มาเล่นยากซี่กัน ฉันจะใบ้ทีละคำ' },
        `open-${++opens}`,
      );
    }
    if (text.includes('พอแล้ว')) return toolStep('finish_side_session', {}, 'finish-1');
    if (text.includes('ตอบว่านกฮูก')) return textStep('ถูกค่ะ คำตอบคือ นกฮูก');
    if (text.includes('เล่นต่ออีกรอบ')) return textStep('ใบ้คำที่สอง: ตาโต อยู่กลางคืน บินเงียบ');
    if (text.includes('ตอบว่าแมว')) return textStep('ถูกค่ะ คำตอบคือ แมว');
    if (text.includes('ใบ้คำแรกหน่อย')) return textStep('ใบ้ว่าเลี้ยงง่าย นอนเก่ง');
    return textStep('โอเคค่ะ');
  });
}

const sideDataOf = (message: StoredMessage): SideSessionData | undefined =>
  message.cards?.find((card) => card.type === 'side_session')?.data as SideSessionData | undefined;

test('e2e: open a side room, play, finish (round 1), play on, finish again (round 2)', async (t) => {
  const parts = Object.assign(testCoreParts(), { stops: [] as Array<() => Promise<void>> });
  t.after(async () => {
    for (const stop of parts.stops) await stop();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });

  // The summariser files its own title on purpose: the room must keep the title it opened with.
  const small = replyingModel([
    (prompt) => ({
      text: `TITLE: ชื่อที่ตัวสรุปตั้ง\nSUMMARY: ${prompt.includes('ตอบว่านกฮูก') ? 'รอบสอง: ผู้ใช้เล่นต่อและตอบว่านกฮูก' : 'รอบแรก: ผู้ใช้ตอบว่าแมวและจบเกม'}`,
    }),
  ]);
  const mimi = mimiModel();
  const server = await startServer(
    { ...parts.config, dbPath: path.join(parts.root, 'e2e.db'), token: TOKEN, host: '127.0.0.1', port: 0 },
    { settings: parts.settings, catalog: new ModelCatalog(), models: fakeModels({ chat: mimi, small, byModel: { mimi } }) },
  );
  const core = server.core;
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  const inbox: ServerMessage[] = [];
  socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  parts.stops.push(async () => {
    socket.close();
    await server.close();
  });
  const send = (message: ClientMessage) => socket.send(JSON.stringify(message));
  send({ type: 'hello', role: 'client', token: TOKEN });

  const until = async (check: () => boolean, what: string, ms = 15_000): Promise<void> => {
    const deadline = Date.now() + ms;
    while (Date.now() < deadline) {
      if (check()) return;
      await new Promise((resolve) => setTimeout(resolve, 20));
    }
    throw new Error(`timed out: ${what}`);
  };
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
  await waitFrame(0, 'welcome');

  interface Asked {
    tool: string;
    noGrant?: boolean;
  }
  /** Sends a chat message, approving every permission card the way the user would, and waits for the turn to end. */
  async function say(message: Extract<ClientMessage, { type: 'chat-send' }>, sessionId?: number): Promise<Asked[]> {
    const from = inbox.length;
    const asked: Asked[] = [];
    const answered = new Set<string>();
    send(message);
    await until(() => {
      for (const frame of inbox.slice(from)) {
        if (frame.type !== 'chat-event' || frame.event.type !== 'permission-request' || answered.has(frame.event.request.id)) continue;
        answered.add(frame.event.request.id);
        asked.push({ tool: frame.event.request.tool, ...(frame.event.request.noGrant ? { noGrant: true } : {}) });
        send({ type: 'permission-response', requestId: frame.event.request.id, allow: true });
      }
      return inbox.slice(from).some((frame) => {
        if (frame.type !== 'chat-event' || frame.event.type !== 'run-finish') return false;
        return sessionId === undefined || frame.sessionId === sessionId;
      });
    }, `run-finish for "${message.text}"`);
    return asked;
  }

  const threadTexts = (thread: string) => core.deps.messages.page(thread, undefined, 100).map((message) => `${message.role}:${message.text}`);
  // `timeline`, not `page`: the assistant step that called the tool carries no text, so `page` drops it.
  const sideCardsIn = (thread: string, kind: 'opened' | 'report') =>
    core.deps.messages
      .timeline(thread, undefined, 100)
      .filter((message) => sideDataOf(message)?.kind === kind)
      .map((message) => ({ message, data: sideDataOf(message)! }));

  let mark = inbox.length;
  send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
  const chatId = (await waitFrame(mark, 'chat-history')).chat.id;

  // 1) In the main room the user invites a game; Mimi proposes the side room (asked, approved) and
  //    the model then sends the user to the card instead of playing in the main room.
  const asked1 = await say(
    { type: 'chat-send', chatId, text: `มิมิ มาเล่นยากซี่กัน ${MAIN_SECRET}`, canSide: true, clientId: 'e-1' },
  );
  assert.deepEqual(asked1, [{ tool: 'open_side_session', noGrant: true }], 'opening a room always asks, with no grant offered');
  const main = core.chats.defaultSession(chatId)!;
  const side = core.chats.sessions(chatId).find((session) => session.side)!;
  assert.deepEqual([side.parentId, side.title], [main.id, 'ยากซี่']);
  const opened = sideCardsIn(main.thread, 'opened');
  assert.deepEqual(
    opened.map(({ data }) => data),
    [{ chatId, sessionId: side.id, title: 'ยากซี่', kind: 'opened', round: 0 }],
    'the opened card is kept in the main room',
  );
  assert.deepEqual(threadTexts(side.thread), ['assistant:มาเล่นยากซี่กัน ฉันจะใบ้ทีละคำ'], 'the opening words are the room’s first message');
  assert.deepEqual(sideCardsIn(side.thread, 'report'), []);

  // 2) Playing in the side room: the prompt carries the room’s own context and nothing of the main room.
  mark = inbox.length;
  await say({ type: 'chat-send', chatId, text: 'ใบ้คำแรกหน่อย', sessionId: side.id, canSide: true, clientId: 'e-2' }, side.id);
  assert.deepEqual(threadTexts(side.thread), [
    'assistant:มาเล่นยากซี่กัน ฉันจะใบ้ทีละคำ',
    'user:ใบ้คำแรกหน่อย',
    'assistant:ใบ้ว่าเลี้ยงง่าย นอนเก่ง',
  ]);
  assert.deepEqual(threadTexts(main.thread).filter((line) => line.startsWith('user:')), [`user:มิมิ มาเล่นยากซี่กัน ${MAIN_SECRET}`], 'nothing of the game lands in the main room');
  const sidePrompt = JSON.stringify(mimi.doStreamCalls.at(-1)!.prompt);
  assert.match(sidePrompt, /เกมทายคำ ใบ้ทีละคำ ผู้ใช้ตอบชื่อสัตว์/, 'the brief is in the side prompt');
  assert.match(sidePrompt, /มาเล่นยากซี่กัน ฉันจะใบ้ทีละคำ/, 'the opening words are repeated in the side context');
  assert.doesNotMatch(sidePrompt, /MAINSECRET/, 'no main-room history leaks into the side prompt');
  assert.ok(
    !inbox.slice(mark).some((frame) => frame.type === 'chat-session' && frame.session.id === side.id),
    'a side turn never announces itself as the current session',
  );

  await say({ type: 'chat-send', chatId, text: 'ตอบว่าแมว', sessionId: side.id, canSide: true, clientId: 'e-3' }, side.id);

  // 3) The user is done: Mimi calls finish_side_session (queued behind the turn), and the report
  //    card lands in the main room once the chat is idle.
  await say({ type: 'chat-send', chatId, text: 'พอแล้ว จบเกมนี้', sessionId: side.id, canSide: true, clientId: 'e-4' }, side.id);
  await until(() => sideCardsIn(main.thread, 'report').length === 1, 'round 1 report in the main room');
  const round1 = sideCardsIn(main.thread, 'report')[0]!;
  assert.deepEqual(round1.data, { chatId, sessionId: side.id, title: 'ยากซี่', kind: 'report', round: 1 });
  assert.match(round1.message.text, /^\*\*ยากซี่\*\* · ห้องลูกจบแล้ว \(รอบที่ 1\)/);
  assert.match(round1.message.text, /^รอบแรก: ผู้ใช้ตอบว่าแมวและจบเกม$/m, 'the summary is in the report');
  const afterRound1 = core.chats.getSession(side.id)!;
  assert.deepEqual([afterRound1.finishRound, afterRound1.title], [1, 'ยากซี่'], 'the summariser’s own title is undone');
  assert.deepEqual(sideCardsIn(side.thread, 'report'), [], 'no report inside the side room');

  // 4) Back in the room the user plays on; the room button (session-finish frame) finishes round 2,
  //    appending a second card without touching the first.
  await say({ type: 'chat-send', chatId, text: 'เล่นต่ออีกรอบ ใบ้คำใหม่หน่อย', sessionId: side.id, canSide: true, clientId: 'e-5' }, side.id);
  await say({ type: 'chat-send', chatId, text: 'ตอบว่านกฮูก', sessionId: side.id, canSide: true, clientId: 'e-6' }, side.id);
  mark = inbox.length;
  send({ type: 'session-finish', sessionId: side.id });
  await until(() => sideCardsIn(main.thread, 'report').length === 2, 'round 2 report in the main room');
  const reports = sideCardsIn(main.thread, 'report');
  assert.equal(reports[0]!.message.text, round1.message.text, 'the round 1 report is not rewritten');
  assert.deepEqual(reports[1]!.data, { chatId, sessionId: side.id, title: 'ยากซี่', kind: 'report', round: 2 });
  assert.match(reports[1]!.message.text, /^รอบสอง: ผู้ใช้เล่นต่อและตอบว่านกฮูก$/m);
  assert.equal(core.chats.getSession(side.id)!.finishRound, 2);
  const round2Transcript = JSON.stringify(small.doGenerateCalls.at(-1)!.prompt);
  assert.match(round2Transcript, /ตอบว่านกฮูก/);
  assert.doesNotMatch(round2Transcript, /ตอบว่าแมว/, 'round 2 is summarised from what came after round 1 only');
  assert.ok(!inbox.slice(mark).some((frame) => frame.type === 'error'), 'the button finish answered without an error');

  // 5) Finishing once more with nothing new: an error back to the client, and still exactly two cards.
  const before = sideCardsIn(main.thread, 'report').length;
  send({ type: 'session-finish', sessionId: side.id });
  const failure = await waitFrame(mark, 'error', (frame) => frame.requestType === 'session-finish', 'empty finish error');
  assert.match(failure.message, /ยังไม่มีอะไรใหม่ให้สรุป/);
  assert.equal(sideCardsIn(main.thread, 'report').length, before);
});
