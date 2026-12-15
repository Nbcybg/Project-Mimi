import assert from 'node:assert/strict';
import { test } from 'node:test';
import { type AgentEvent, isAlwaysAskTool, type SideSessionData, type StoredMessage, type ToolContext } from '@mimi/shared';
import type { AgentCatalog } from '../agents/loader.ts';
import { ChatStore, type Session } from '../chat/chat-store.ts';
import { createSessionTools } from '../chat/session-tools.ts';
import { SideSessions, type SideSummarize } from '../chat/side-sessions.ts';
import { createSideTools } from '../chat/side-tools.ts';
import { type Db, openDb } from '../db/db.ts';
import { MessagesRepo } from '../db/messages-repo.ts';
import { runAgent } from '../loop/agent-loop.ts';
import { ToolRegistry, type ToolDefinition } from '../tools/registry.ts';
import { collect, eventsOf, makeAgent, makeHarness, scriptedModel, textStep, toolStep } from './helpers.ts';

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

interface World {
  db: Db;
  chats: ChatStore;
  messages: MessagesRepo;
  sideSessions: SideSessions;
  direct: ReturnType<ChatStore['directChat']>;
  main: Session;
  changed: number[];
  summarizeCalls: number[];
  setBusy(busy: boolean): void;
  busyNow(): boolean;
  setSummarize(summarize: SideSummarize): void;
  say(thread: string, role: 'user' | 'assistant', text: string): number;
}

/** A direct chat with one main session, and side sessions over a fake summariser and host. */
function makeWorld(db: Db = openDb(':memory:')): World {
  const chats = new ChatStore(db);
  const messages = new MessagesRepo(db);
  const changed: number[] = [];
  const summarizeCalls: number[] = [];
  let busy = false;
  let impl: SideSummarize = async (session) => {
    const summary = `สรุปของ ${session.title}`;
    // The real `summarize` files its own title (and the summary) here; the finish must undo the title.
    chats.describe(session.id, { title: 'ชื่อจากตัวสรุป', summary });
    return { title: 'ชื่อจากตัวสรุป', summary };
  };
  const sideSessions = new SideSessions({
    chats,
    messages,
    agents: {
      get(name: string) {
        if (name !== 'mimi') throw new Error(`No agent ${name}.`);
        return makeAgent({ name: 'mimi' });
      },
    } as unknown as AgentCatalog,
    summarize: (session, agent, traceId, signal) => {
      summarizeCalls.push(session.id);
      return impl(session, agent, traceId, signal);
    },
    host: { busy: () => busy, changed: (chatId) => changed.push(chatId) },
  });
  const direct = chats.directChat('mimi');
  const main = chats.currentSession(direct.id, 60_000).session;
  const world: World = {
    db,
    chats,
    messages,
    sideSessions,
    direct,
    main,
    changed,
    summarizeCalls,
    setBusy: (value) => {
      busy = value;
    },
    busyNow: () => busy,
    setSummarize: (summarize) => {
      impl = summarize;
    },
    say: (thread, role, text) => {
      const id = messages.append({ thread, traceId: 'side-test', agent: 'mimi', role, content: text, text });
      const session = chats.sessionByThread(thread);
      if (session) chats.touch(session.id);
      return id;
    },
  };
  world.say(main.thread, 'user', 'มิมิ มาเล่นยากซี่กัน');
  return world;
}

function makeContext(thread: string, extra: Partial<ToolContext> = {}): { context: ToolContext; emitted: AgentEvent[] } {
  const emitted: AgentEvent[] = [];
  const context: ToolContext = {
    traceId: 'side-test',
    thread,
    agent: 'mimi',
    allowedDirs: [],
    ...extra,
    emit: (event) => emitted.push(event),
  };
  return { context, emitted };
}

function offered(tools: ToolDefinition<any>[], name: string): ToolDefinition<any> {
  const tool = tools.find((candidate) => candidate.name === name);
  assert.ok(tool, `tool ${name} is offered`);
  return tool;
}

const sideDataOf = (message: StoredMessage): SideSessionData | undefined =>
  message.cards?.find((card) => card.type === 'side_session')?.data as SideSessionData | undefined;

/** The `report` messages (with their cards) posted into a thread, oldest first. */
function reportsIn(world: World, thread: string): StoredMessage[] {
  return world.messages
    .page(thread, undefined, 100)
    .filter((message) => sideDataOf(message)?.kind === 'report');
}

async function openRoom(world: World, input: { title?: string; brief?: string; opening?: string } = {}): Promise<Session> {
  return world.sideSessions.open({
    chatId: world.direct.id,
    parentId: world.main.id,
    agent: 'mimi',
    title: input.title ?? 'ยากซี่',
    brief: input.brief ?? 'เกมทายคำ: มิมิใบ้ทีละคำ ผู้ใช้ตอบ',
    opening: input.opening ?? 'มาเล่นยากซี่กัน ฉันจะใบ้ทีละคำ',
  });
}

test('open_side_session: confirmation is always asked; approved opens the room plus the opened card in the main room', async () => {
  const world = makeWorld();
  const mainStep = world.say(world.main.thread, 'assistant', 'มาเล่นยากซี่กันเถอะ');
  const tools = createSideTools(world.sideSessions, world.main.thread);
  const open = offered(tools, 'open_side_session');
  assert.equal(open.risk, 'write');
  assert.equal(isAlwaysAskTool('open_side_session'), true, 'every opening is asked on its own card, with no grant');
  assert.equal(open.inputSchema.safeParse({ title: 'x'.repeat(81), brief: 'b' }).success, false, 'title is capped at 80');
  assert.equal(open.inputSchema.safeParse({ title: 't', brief: 'x'.repeat(4001) }).success, false, 'brief is capped at 4000');
  assert.equal(
    open.inputSchema.safeParse({ title: 't', brief: 'b', opening: 'x'.repeat(1001) }).success,
    false,
    'opening is capped at 1000',
  );

  const { context, emitted } = makeContext(world.main.thread, { messageId: mainStep });
  const result = await open.execute({ title: 'ยากซี่', brief: 'เกมทายคำ', opening: 'มาเล่นยากซี่กัน ฉันจะใบ้ทีละคำ' }, context);

  const side = world.chats.sessions(world.direct.id).find((session) => session.side)!;
  assert.deepEqual([side.parentId, side.title, side.brief, side.side], [world.main.id, 'ยากซี่', 'เกมทายคำ', true]);
  assert.deepEqual(
    world.messages.page(side.thread, undefined, 10).map((message) => [message.role, message.agent, message.text]),
    [['assistant', 'mimi', 'มาเล่นยากซี่กัน ฉันจะใบ้ทีละคำ']],
    'the opening words are the first message of the room',
  );
  const expected: SideSessionData = { chatId: world.direct.id, sessionId: side.id, title: 'ยากซี่', kind: 'opened', round: 0 };
  assert.deepEqual(sideDataOf(world.messages.get(mainStep)!), expected, 'the card is kept under the message that called the tool');
  assert.deepEqual(
    emitted.flatMap((event) => (event.type === 'card' ? [event.card.data as SideSessionData] : [])),
    [expected],
    'the card is also emitted live',
  );
  assert.match(result, /Do not do that activity here in this main room/);
  assert.match(result, /tap the card/);
  assert.ok(world.changed.includes(world.direct.id), 'the host is told the chat changed');

  // The same tool, called from inside the room it opened, refuses: rooms sit one level deep.
  await assert.rejects(
    open.execute({ title: 'ซ้อน', brief: 'ห้องซ้อนห้อง', opening: '' }, makeContext(side.thread, { messageId: mainStep }).context),
    /already a side session/,
  );
  assert.equal(world.chats.sessions(world.direct.id).filter((session) => session.side).length, 1, 'no second room was made');
});

test('open_side_session through the gate: denied means no room; approved means a room', async () => {
  async function run(approve: boolean) {
    const model = scriptedModel([
      toolStep('open_side_session', { title: 'ยากซี่', brief: 'เกมทายคำ', opening: 'มาเล่นยากซี่กัน' }),
      textStep('ok'),
    ]);
    const harness = makeHarness(model, { approve });
    const world = makeWorld(harness.db);
    harness.deps.tools = new ToolRegistry().register(...createSideTools(world.sideSessions, world.main.thread));
    const events = await collect(
      runAgent(harness.deps, {
        agent: makeAgent({ tools: ['open_side_session'] }),
        userText: 'มิมิ มาเล่นยากซี่กัน',
        thread: world.main.thread,
      }),
    );
    return { harness, world, events };
  }

  const denied = await run(false);
  assert.equal(denied.harness.broker.requests.length, 1, 'the user was asked');
  assert.equal(denied.harness.broker.requests[0]!.tool, 'open_side_session');
  assert.equal(denied.harness.broker.requests[0]!.noGrant, true, 'the confirmation offers no "never ask again"');
  assert.match(denied.harness.broker.requests[0]!.summary, /เปิดห้องลูก: ยากซี่/);
  assert.equal(denied.world.chats.sessions(denied.world.direct.id).filter((session) => session.side).length, 0, 'no room on a denial');
  assert.equal(eventsOf(denied.events, 'tool-result')[0]!.result.ok, false);

  const approved = await run(true);
  assert.equal(approved.harness.broker.requests.length, 1);
  const side = approved.world.chats.sessions(approved.world.direct.id).find((session) => session.side)!;
  assert.equal(side.parentId, approved.world.main.id);
  const cardEvents = eventsOf(approved.events, 'card');
  assert.equal(cardEvents.length, 1);
  assert.deepEqual(cardEvents[0]!.card.data, {
    chatId: approved.world.direct.id,
    sessionId: side.id,
    title: 'ยากซี่',
    kind: 'opened',
    round: 0,
  } satisfies SideSessionData);
  const kept = approved.world.messages.timeline(approved.world.main.thread, undefined, 100).find((message) => sideDataOf(message));
  assert.equal(sideDataOf(kept!)?.sessionId, side.id, 'the card is stored in the main room history');
});

test('side tools are offered by room: open in the main room, finish in the side room, none in a group or without a chat', async () => {
  const world = makeWorld();
  assert.deepEqual(
    createSideTools(world.sideSessions, world.main.thread).map((tool) => tool.name),
    ['open_side_session'],
  );

  const side = await openRoom(world);
  assert.deepEqual(
    createSideTools(world.sideSessions, side.thread).map((tool) => tool.name),
    ['finish_side_session'],
    'inside a side room only finishing is offered (opening a room under a room is out)',
  );
  const finish = offered(createSideTools(world.sideSessions, side.thread), 'finish_side_session');
  assert.equal(finish.risk, 'read');
  await assert.rejects(
    finish.execute({}, makeContext(world.main.thread).context),
    /only available inside a side session/,
    'even when called directly, finishing refuses in the main room',
  );

  const group = world.chats.createChat({ kind: 'group', agents: ['mimi', 'tim'] });
  const groupSession = world.chats.newSession(group.id, false);
  assert.deepEqual(createSideTools(world.sideSessions, groupSession.thread), [], 'no side tools in a group chat');
  assert.deepEqual(createSideTools(world.sideSessions, ''), [], 'no side tools without a chat thread');
  assert.deepEqual(createSideTools(world.sideSessions, 'no-such-thread'), [], 'no side tools for an unknown thread');

  await assert.rejects(
    world.sideSessions.open({ chatId: group.id, parentId: groupSession.id, agent: 'mimi', title: 'x', brief: 'y' }),
    /one-to-one/,
  );
  await assert.rejects(
    world.sideSessions.open({ chatId: world.direct.id, parentId: side.id, agent: 'mimi', title: 'x', brief: 'y' }),
    /one level only/,
  );
  const other = world.chats.directChat('tim');
  await assert.rejects(
    world.sideSessions.open({ chatId: other.id, parentId: world.main.id, agent: 'tim', title: 'x', brief: 'y' }),
    /is not in chat/,
  );

  const quiet = await world.sideSessions.open({
    chatId: world.direct.id,
    parentId: world.main.id,
    agent: 'mimi',
    title: 'เงียบ',
    brief: 'ห้องที่ไม่มีข้อความเปิด',
    opening: '',
  });
  assert.deepEqual(world.messages.page(quiet.thread, undefined, 5), [], 'no opening words, no first message');
});

test('context: a side room is told its brief, its opening words and to finish when the user is done', async () => {
  const world = makeWorld();
  const side = await openRoom(world, { brief: 'เล่นเกมทายคำ ตอบถูกได้แต้ม', opening: 'มาเล่นยากซี่กัน ฉันจะใบ้ทีละคำ' });
  const text = world.sideSessions.context(side);
  assert.match(text, /side session \(ห้องลูก\)/);
  assert.match(text, new RegExp(`under the main session ${world.main.id}`));
  assert.match(text, /เล่นเกมทายคำ ตอบถูกได้แต้ม/);
  assert.match(text, /มาเล่นยากซี่กัน ฉันจะใบ้ทีละคำ/, 'the opening the history sanitiser would drop is repeated here');
  assert.match(text, /stay with this activity/);
  assert.match(text, /finish_side_session/);
  assert.equal(world.sideSessions.context(world.main), '', 'a main session gets no extra lines');

  const bare = await world.sideSessions.open({
    chatId: world.direct.id,
    parentId: world.main.id,
    agent: 'mimi',
    title: 'เปล่า',
    brief: 'ห้องเปล่า',
  });
  assert.match(world.sideSessions.context(bare), /ห้องเปล่า/);
  assert.match(world.sideSessions.context(bare), /not said anything/);
});

test('finish: summarises since the last finish, keeps the room title, and posts a quoted report card to the main room', async () => {
  const world = makeWorld();
  const side = await openRoom(world);
  world.say(side.thread, 'user', 'คำใบ้หน่อย');
  world.say(side.thread, 'assistant', 'ใบ้ว่าเลี้ยงง่าย นอนเก่ง');
  const last = world.say(side.thread, 'user', 'ตอบว่าแมว');

  assert.equal(await world.sideSessions.finish(side.id), 1);
  const updated = world.chats.getSession(side.id)!;
  assert.deepEqual([updated.finishRound, updated.finishedUpto, updated.title], [1, last, 'ยากซี่'], 'the summariser title is undone');
  assert.equal(updated.summary, 'สรุปของ ยากซี่', 'the summary itself is kept on the room');
  assert.deepEqual(world.summarizeCalls, [side.id]);

  const reports = reportsIn(world, world.main.thread);
  assert.equal(reports.length, 1);
  assert.match(reports[0]!.text, /^\*\*ยากซี่\*\* · ห้องลูกจบแล้ว \(รอบที่ 1\)/);
  assert.match(reports[0]!.text, /^> สรุปของ ยากซี่$/m, 'the summary is quoted');
  assert.deepEqual(sideDataOf(reports[0]!), {
    chatId: world.direct.id,
    sessionId: side.id,
    title: 'ยากซี่',
    kind: 'report',
    round: 1,
  } satisfies SideSessionData);
  assert.deepEqual(reportsIn(world, side.thread), [], 'no report is posted inside the side room');
  assert.equal(world.changed.at(-1), world.direct.id);
  const firstText = reports[0]!.text;

  // Back in the room, play on, finish again: a second card is appended, the first is untouched.
  world.say(side.thread, 'user', 'เล่นต่ออีกรอบ');
  world.say(side.thread, 'assistant', 'ได้เลย ใบ้ต่อ');
  assert.equal(await world.sideSessions.finish(side.id), 2);
  const again = reportsIn(world, world.main.thread);
  assert.equal(again.length, 2);
  assert.equal(again[0]!.text, firstText, 'the earlier report is not rewritten');
  assert.equal(sideDataOf(again[1]!)?.round, 2);
  assert.equal(world.chats.getSession(side.id)!.finishRound, 2);
});

test('finish: with nothing new it errors without summarising, and a second finish right after posts no second card', async () => {
  const world = makeWorld();
  const side = await openRoom(world);
  await assert.rejects(world.sideSessions.finish(side.id), /ยังไม่มีอะไรใหม่ให้สรุป/);
  assert.deepEqual(world.summarizeCalls, [], 'the opening words alone are nothing to summarise');
  assert.deepEqual(reportsIn(world, world.main.thread), []);
  assert.equal(world.chats.getSession(side.id)!.finishRound, 0);

  world.say(side.thread, 'user', 'เริ่มเล่น');
  assert.equal(await world.sideSessions.finish(side.id), 1);
  await assert.rejects(world.sideSessions.finish(side.id), /ยังไม่มีอะไรใหม่ให้สรุป/);
  assert.deepEqual(world.summarizeCalls, [side.id], 'still only the one summary');
  assert.equal(reportsIn(world, world.main.thread).length, 1, 'still only the one card');
});

test('finish: pressing finish twice at once shares one summary and one card', async () => {
  const world = makeWorld();
  world.setSummarize(async (session) => {
    await sleep(30);
    const summary = 'สรุปสองครั้งติด';
    world.chats.describe(session.id, { title: 'ชื่ออื่น', summary });
    return { title: 'ชื่ออื่น', summary };
  });
  const side = await openRoom(world);
  world.say(side.thread, 'user', 'เล่นจบแล้ว');
  const rounds = await Promise.all([world.sideSessions.finish(side.id), world.sideSessions.finish(side.id)]);
  assert.deepEqual(rounds, [1, 1]);
  assert.deepEqual(world.summarizeCalls, [side.id]);
  assert.equal(reportsIn(world, world.main.thread).length, 1);
});

test('finish: a failed summary marks nothing and posts nothing; the next finish retries', async () => {
  const world = makeWorld();
  world.setSummarize(async () => {
    throw new Error('model down');
  });
  const side = await openRoom(world);
  const last = world.say(side.thread, 'user', 'เล่นเสร็จแล้ว');

  await assert.rejects(world.sideSessions.finish(side.id), /model down/);
  const after = world.chats.getSession(side.id)!;
  assert.deepEqual([after.finishRound, after.finishedUpto, after.title], [0, 0, 'ยากซี่']);
  assert.deepEqual(reportsIn(world, world.main.thread), []);

  world.setSummarize(async (session) => {
    world.chats.describe(session.id, { title: 'ชื่ออื่น', summary: 'สรุปหลังลองใหม่' });
    return { title: 'ชื่ออื่น', summary: 'สรุปหลังลองใหม่' };
  });
  assert.equal(await world.sideSessions.finish(side.id), 1);
  assert.equal(world.chats.getSession(side.id)!.finishedUpto, last);
  assert.equal(reportsIn(world, world.main.thread).length, 1);
});

test('finish: the report goes to the current main session, or to the parent when the current main has no user message yet', async () => {
  async function scenario(currentMainHasUser: boolean) {
    const world = makeWorld();
    const side = await openRoom(world);
    world.say(side.thread, 'user', 'เล่นเสร็จ');
    const newer = world.chats.newSession(world.direct.id, false);
    if (currentMainHasUser) world.say(newer.thread, 'user', 'เรื่องอื่นในห้องหลักใหม่');
    await world.sideSessions.finish(side.id);
    return { world, newer };
  }

  const quiet = await scenario(false);
  assert.equal(reportsIn(quiet.world, quiet.world.main.thread).length, 1, 'an untouched new main session is skipped');
  assert.equal(reportsIn(quiet.world, quiet.newer.thread).length, 0);

  const busy = await scenario(true);
  assert.equal(reportsIn(busy.world, busy.newer.thread).length, 1, 'the current main session takes the report');
  assert.equal(reportsIn(busy.world, busy.world.main.thread).length, 0);
});

test('finish waits for the chat to go idle, and stops at once when aborted', async () => {
  const waiting = makeWorld();
  let busyWhenSummarised: boolean | undefined;
  waiting.setSummarize(async (session) => {
    busyWhenSummarised = waiting.busyNow();
    const summary = `สรุป ${session.title}`;
    waiting.chats.describe(session.id, { title: 'ชื่ออื่น', summary });
    return { title: 'ชื่ออื่น', summary };
  });
  const side = await openRoom(waiting);
  waiting.say(side.thread, 'user', 'ยังเล่นอยู่');
  waiting.setBusy(true);
  const pending = waiting.sideSessions.finish(side.id);
  await sleep(80);
  assert.deepEqual(waiting.summarizeCalls, [], 'nothing is summarised while the chat is busy');
  waiting.setBusy(false);
  assert.equal(await pending, 1);
  assert.equal(busyWhenSummarised, false);
  assert.equal(reportsIn(waiting, waiting.main.thread).length, 1);

  const aborted = makeWorld();
  const other = await openRoom(aborted);
  aborted.say(other.thread, 'user', 'เล่นอยู่เหมือนกัน');
  aborted.setBusy(true);
  const controller = new AbortController();
  const assertion = assert.rejects(
    aborted.sideSessions.finish(other.id, controller.signal),
    (error: Error) => error.name === 'AbortError' || /abort/i.test(error.message),
  );
  await sleep(30);
  controller.abort();
  await assertion;
  assert.deepEqual(aborted.summarizeCalls, []);
  assert.equal(aborted.chats.getSession(other.id)!.finishRound, 0);
  assert.deepEqual(reportsIn(aborted, aborted.main.thread), []);
});

test('finish: a turn that starts while summarising is waited out, and messages arriving meanwhile wait for the next finish', async () => {
  const world = makeWorld();
  let first = true;
  world.setSummarize(async (session) => {
    const summary = `สรุป ${session.title}`;
    world.chats.describe(session.id, { title: 'ชื่ออื่น', summary });
    if (first) {
      first = false;
      // A new turn begins in this chat while the summary is being made, and the user writes
      // once more in the side room: that message is not in this summary.
      world.setBusy(true);
      setTimeout(() => world.setBusy(false), 900);
      world.say(side.thread, 'user', 'ข้อความระหว่างสรุป');
    }
    return { title: 'ชื่ออื่น', summary };
  });
  const side = await openRoom(world);
  const last = world.say(side.thread, 'user', 'เล่นเสร็จแล้ว');

  const started = Date.now();
  assert.equal(await world.sideSessions.finish(side.id), 1);
  assert.ok(Date.now() - started >= 800, 'the report waited for the turn that began mid-summary');
  assert.equal(world.chats.getSession(side.id)!.finishedUpto, last, 'marked only up to the summarised stretch');
  assert.equal(reportsIn(world, world.main.thread).length, 1);

  assert.equal(await world.sideSessions.finish(side.id), 2, 'the meanwhile message is finished next time');
  assert.equal(reportsIn(world, world.main.thread).length, 2);
});

test('finish_side_session only queues: it returns while the turn runs, and the queued finish posts after the chat idles', async () => {
  const world = makeWorld();
  const side = await openRoom(world);
  world.say(side.thread, 'user', 'พอแล้ว จบเกม');
  const finish = offered(createSideTools(world.sideSessions, side.thread), 'finish_side_session');

  world.setBusy(true);
  const result = await finish.execute({}, makeContext(side.thread).context);
  assert.match(result, /queued/);
  assert.deepEqual(world.summarizeCalls, [], 'the tool did not wait for the idle chat');

  world.setBusy(false);
  // Joining the queued run (as the room button would) returns its round.
  assert.equal(await world.sideSessions.finish(side.id), 1);
  assert.equal(reportsIn(world, world.main.thread).length, 1);
});

test('list_sessions says which rows are side sessions and under which session', async () => {
  const world = makeWorld();
  const side = await openRoom(world);
  const list = offered(createSessionTools(world.chats, world.messages), 'list_sessions');
  const out = await list.execute({ limit: 15 }, makeContext(world.main.thread).context);
  const lines = out.split('\n');
  const sideLine = lines.find((line) => line.startsWith(`- session ${side.id}`))!;
  assert.match(sideLine, new RegExp(`side session \\(ห้องลูก\\) under session ${world.main.id}`));
  const mainLine = lines.find((line) => line.startsWith(`- session ${world.main.id}`))!;
  assert.doesNotMatch(mainLine, /side session/, 'the main session row is not marked');
});

test('finish refuses a session that is not a side session', async () => {
  const world = makeWorld();
  await assert.rejects(world.sideSessions.finish(world.main.id), /not a side session/);
  await assert.rejects(world.sideSessions.finish(999_999), /No session #999999/);
  assert.deepEqual(world.summarizeCalls, []);
});
