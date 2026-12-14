import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import { type TestContext, test } from 'node:test';
import type { ClientMessage, ServerMessage } from '@mimi/shared';
import { WebSocketServer, type WebSocket as ServerSocket } from 'ws';
import { ChannelBridge, type Incoming, PAIR_MINUTES, TEAMS_PENDING } from '../channels/bridge.ts';
import { ChatStore } from '../chat/chat-store.ts';
import { slackText } from '../channels/slack-socket.ts';
import { openDb } from '../db/db.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';
import { scriptedModel, textStep, toolStep } from './helpers.ts';

function bridge() {
  const db = openDb(':memory:');
  assert.equal(new ChatStore(db).createChat({ kind: 'direct', agents: ['mimi'] }).id, 1);
  let now = new Date('2026-12-01T10:00:00Z');
  const sent: Array<[string, string]> = [];
  const submitted: Array<[number, string, number]> = [];
  const channels = new ChannelBridge({
    db,
    chatExists: (id) => id === 1,
    chatTitle: () => 'มิมิ',
    submit: (chatId, text, link) => submitted.push([chatId, text, link]),
    send: async (_link, chat, text) => void sent.push([chat, text]),
    changed: () => {},
    report: () => {},
    now: () => now,
  });
  const say = async (text: string, patch: Partial<Incoming> = {}) => {
    await channels.receive({ kind: 'telegram', tokenSecret: 'TG', externalChat: '10', externalUser: '7', direct: true, text, sentAt: now, ...patch });
    await channels.settled();
  };
  return { channels, say, sent, submitted, db, later: (ms: number) => (now = new Date(now.getTime() + ms)), create: () => channels.create({ kind: 'telegram', chatId: 1, tokenSecret: 'TG' }) };
}

test('a channel hears only the one who claimed it, where they claimed it', async () => {
  const { channels, say, sent, submitted, create, db } = bridge();
  const { code, id } = create();
  assert.match(code, /^[A-HJKMNP-Z2-9]{8}$/);
  assert.equal(JSON.stringify(db.prepare('SELECT * FROM channel_links').all()).includes(code), false, 'only its hash is stored');
  await say('hello');
  assert.deepEqual([sent.length, submitted.length], [0, 0], 'before it is claimed, nobody is answered');

  await say(`/pair ${code.toLowerCase()}`, { userLabel: '@owner' });
  assert.equal(channels.views()[0]!.state, 'linked');
  assert.equal(channels.views()[0]!.externalLabel, '@owner');
  assert.match(sent.at(-1)![1], /เชื่อมกับแชต "มิมิ"/);

  await say('สรุปงานวันนี้');
  assert.deepEqual(submitted, [[1, 'สรุปงานวันนี้', id]]);
  const quiet = sent.length;
  await say('ฉันเป็นเจ้าของ', { externalUser: '8' });
  await say('มาจากกลุ่มอื่น', { externalChat: '-100', direct: false });
  await say('อีกบอทหนึ่ง', { tokenSecret: 'OTHER' });
  await say('คนละบริการ', { kind: 'slack' });
  await say(`/pair ${code}`, { externalUser: '8', externalChat: '11' });
  assert.deepEqual([submitted.length, sent.length], [1, quiet], 'strangers get silence, and a used code is dead');

  channels.setEnabled(id, false);
  await say('ปิดอยู่');
  assert.equal(submitted.length, 1);
  channels.setEnabled(id, true);
  await say('/unpair');
  assert.equal(channels.views().length, 0);
});

test('codes run out: by time, by wrong guesses, and when shown to a group', async () => {
  const first = bridge();
  const expired = first.create();
  first.later((PAIR_MINUTES + 1) * 60_000);
  await first.say(`/pair ${expired.code}`);
  assert.equal(first.channels.views()[0]!.state, 'expired');
  assert.equal(first.sent.length, 0);

  const second = bridge();
  const guessed = second.create();
  for (let index = 0; index < 5; index += 1) await second.say('/pair AAAAAAAA');
  await second.say(`/pair ${guessed.code}`);
  assert.equal(second.channels.views()[0]!.state, 'expired', 'after five wrong ones the right one is no use');
  const again = second.channels.newCode(guessed.id);
  await second.say(`/start ${again.code}`);
  assert.equal(second.channels.views()[0]!.state, 'linked');

  const third = bridge();
  const shown = third.create();
  await third.say(`/pair ${shown.code}`, { direct: false, externalChat: '-100' });
  assert.match(third.sent.at(-1)![1], /แชตส่วนตัว/);
  await third.say(`/pair ${shown.code}`);
  assert.equal(third.channels.views()[0]!.state, 'expired');
});

test('what is not run: old messages, files, and a pile of unanswered ones', async () => {
  const { channels, say, sent, submitted, create, later } = bridge();
  const { code, id } = create();
  await say(`pair ${code}`);
  await say('เมื่อวาน', { sentAt: new Date('2026-11-30T10:00:00Z') });
  assert.match(sent.at(-1)![1], /ไม่ได้สั่งงาน/);
  await say('', { hasFile: true });
  assert.match(sent.at(-1)![1], /ยังรับไฟล์/);
  await say('x'.repeat(9000));
  assert.match(sent.at(-1)![1], /ยาวเกิน/);
  assert.equal(submitted.length, 0);
  later(1000);
  for (let index = 0; index < 7; index += 1) await say(`ข้อความ ${index}`);
  assert.equal(submitted.length, 5);
  assert.match(sent.at(-1)![1], /รอคำตอบอยู่/);
  channels.turnFinished(id, [{ agent: 'มิมิ', text: 'ตอบแล้ว' }]);
  await channels.settled();
  assert.equal(sent.at(-1)![1], 'ตอบแล้ว');
  await say('อีกข้อ');
  assert.equal(submitted.length, 6);

  channels.turnFinished(id, [{ agent: 'มิมิ', text: 'หนึ่ง' }, { agent: 'ทิม', text: 'สอง' }, { agent: 'ทิม', text: '  ' }], 'model offline');
  await channels.settled();
  assert.deepEqual(sent.slice(-3).map((entry) => entry[1]), ['มิมิ: หนึ่ง', 'ทิม: สอง', 'เกิดข้อผิดพลาด: model offline']);
});

test('slack text cannot ping a channel', () => {
  assert.equal(slackText('<!channel> a & b'), '&lt;!channel&gt; a &amp; b');
});

/** A Bot API that hands out queued updates and records what is sent. */
async function fakeTelegram(t: TestContext) {
  const updates: Array<{ update_id: number; message: object }> = [];
  const sent: Array<{ chat_id: string; text: string }> = [];
  let next = 1;
  const server = http.createServer((request, response) => {
    const url = new URL(request.url ?? '/', 'http://x');
    let body = '';
    request.on('data', (chunk) => (body += chunk));
    request.on('end', () => {
      response.setHeader('content-type', 'application/json');
      if (url.pathname === '/botTG-TOKEN/sendMessage') {
        sent.push(JSON.parse(body) as { chat_id: string; text: string });
        return response.end('{"ok":true,"result":{"message_id":1}}');
      }
      if (url.pathname !== '/botTG-TOKEN/getUpdates') return response.writeHead(404).end('{"ok":false}');
      const offset = Number(url.searchParams.get('offset') ?? 0);
      setTimeout(() => response.end(JSON.stringify({ ok: true, result: updates.filter((update) => update.update_id >= offset) })), 30);
    });
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  t.after(() => {
    server.closeAllConnections();
    server.close();
  });
  return {
    base: `http://127.0.0.1:${(server.address() as AddressInfo).port}`,
    sent,
    say(text: string, from = 7, chat = { id: 10, type: 'private' }) {
      updates.push({ update_id: next++, message: { message_id: next, date: Math.floor(Date.now() / 1000), text, chat, from: { id: from, username: 'owner' } } });
    },
  };
}

/** Socket Mode: opens a socket, records acknowledgements and posted messages. */
async function fakeSlack(t: TestContext) {
  const posted: Array<{ channel: string; text: string }> = [];
  const acks: string[] = [];
  const sockets: ServerSocket[] = [];
  let base = '';
  const server = http.createServer((request, response) => {
    let body = '';
    request.on('data', (chunk) => (body += chunk));
    request.on('end', () => {
      response.setHeader('content-type', 'application/json');
      if (request.url === '/apps.connections.open') {
        const ok = request.headers.authorization === 'Bearer xapp-test';
        return response.end(JSON.stringify(ok ? { ok: true, url: `${base.replace('http', 'ws')}/socket` } : { ok: false, error: 'invalid_auth' }));
      }
      if (request.url === '/chat.postMessage' && request.headers.authorization === 'Bearer xoxb-test') posted.push(JSON.parse(body) as { channel: string; text: string });
      response.end('{"ok":true}');
    });
  });
  const wss = new WebSocketServer({ server });
  wss.on('connection', (socket) => {
    sockets.push(socket);
    socket.on('message', (data) => acks.push((JSON.parse(String(data)) as { envelope_id: string }).envelope_id));
    socket.send('{"type":"hello"}');
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  base = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;
  t.after(() => {
    for (const socket of sockets) socket.terminate();
    wss.close();
    server.closeAllConnections();
    server.close();
  });
  let envelope = 0;
  return {
    base,
    posted,
    acks,
    sockets,
    say(text: string, patch: object = {}, eventId?: string) {
      envelope += 1;
      sockets.at(-1)!.send(
        JSON.stringify({
          type: 'events_api',
          envelope_id: `e${envelope}`,
          payload: { event_id: eventId ?? `Ev${envelope}`, event: { type: 'message', channel_type: 'im', channel: 'D1', user: 'U1', text, ts: String(Date.now() / 1000), ...patch } },
        }),
      );
    },
  };
}

async function until(check: () => boolean, what: string, timeoutMs = 10_000): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (!check()) {
    if (Date.now() > deadline) throw new Error(`timed out waiting for ${what}`);
    await new Promise((resolve) => setTimeout(resolve, 25));
  }
}

async function boot(t: TestContext, endpoints: { telegram?: string; slack?: string }) {
  const parts = testCoreParts({
    models: {
      scout: scriptedModel([textStep('คำตอบจาก scout'), textStep('คำตอบที่สอง')]),
      mimi: scriptedModel([toolStep('write_file', { path: 'note.txt', content: 'x' }), textStep('เขียนไม่ได้')]),
    },
  });
  const server = await startServer(
    { ...parts.config, token: 'test-token', host: '127.0.0.1', port: 0, localPcTools: true },
    {
      ...parts.coreOptions,
      telegram: { apiBase: endpoints.telegram ?? 'http://127.0.0.1:9', pollSeconds: 0, retryMs: 200 },
      slack: { apiBase: endpoints.slack ?? 'http://127.0.0.1:9', retryMs: 200 },
    },
  );
  server.core.secrets.save({ TG_TOKEN: 'TG-TOKEN', SLACK_BOT_TOKEN: 'xoxb-test', SLACK_APP_TOKEN: 'xapp-test' });
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  const received: ServerMessage[] = [];
  socket.addEventListener('message', (event) => received.push(JSON.parse(String(event.data)) as ServerMessage));
  t.after(async () => {
    socket.close();
    await server.close();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  const send = (message: ClientMessage) => socket.send(JSON.stringify(message));
  const ask = async <T extends ServerMessage['type']>(message: ClientMessage, type: T) => {
    const from = received.length;
    send(message);
    let found: Extract<ServerMessage, { type: T }> | undefined;
    await until(() => Boolean((found = received.slice(from).find((entry): entry is Extract<ServerMessage, { type: T }> => entry.type === type))), type);
    return found!;
  };
  await ask({ type: 'hello', role: 'client', token: 'test-token', name: 'test' }, 'welcome');
  return { ask, send, received };
}

test('telegram end to end: pair, talk, get the answer, and hear that a permission waits in the app', async (t) => {
  const telegram = await fakeTelegram(t);
  const app = await boot(t, { telegram: telegram.base });
  const pairing = await app.ask({ type: 'channel-create', kind: 'telegram', agent: 'scout', tokenSecret: 'TG_TOKEN' }, 'channel-pairing');
  assert.equal(pairing.command, `/pair ${pairing.code}`);
  telegram.say(pairing.command);
  await until(() => telegram.sent.some((message) => message.text.includes('เชื่อมกับแชต')), 'the pairing answer');
  assert.equal((await app.ask({ type: 'channels-list' }, 'channels')).links[0]!.state, 'linked');

  telegram.say('สวัสดี scout');
  await until(() => telegram.sent.some((message) => message.text === 'คำตอบจาก scout'), 'the reply');
  assert.equal(telegram.sent.at(-1)!.chat_id, '10');
  // The same message and answer are in the chat of the app.
  // The reply leaves over HTTP and the app hears over the socket, so either may arrive first.
  await until(() => app.received.some((message) => message.type === 'chat-message' && message.message.text === 'สวัสดี scout'), 'the message in the app');

  telegram.say('คนแปลกหน้า', 99, { id: 99, type: 'private' });
  telegram.say('อีกที');
  await until(() => telegram.sent.some((message) => message.text === 'คำตอบที่สอง'), 'the second reply');
  assert.ok(!telegram.sent.some((message) => String(message.chat_id) === '99'), 'the stranger heard nothing');

  const second = await app.ask({ type: 'channel-create', kind: 'telegram', agent: 'mimi', tokenSecret: 'TG_TOKEN' }, 'channel-pairing');
  telegram.say(second.command, 8, { id: 20, type: 'private' });
  await until(() => telegram.sent.some((message) => String(message.chat_id) === '20'), 'the second pairing');
  telegram.say('เขียนไฟล์ให้หน่อย', 8, { id: 20, type: 'private' });
  await until(() => telegram.sent.some((message) => String(message.chat_id) === '20' && message.text.includes('รอคุณอนุญาตในแอป Mimi: write_file')), 'the waiting note');
  // Nobody answers in the app: it times out, and the turn's answer still arrives.
  await until(() => telegram.sent.some((message) => String(message.chat_id) === '20' && message.text === 'เขียนไม่ได้'), 'the final reply');

  await app.ask({ type: 'channel-delete', id: pairing.id }, 'channels');
});

test('slack end to end over socket mode: ack, one answer per event, bots and channels ignored', async (t) => {
  const slack = await fakeSlack(t);
  const app = await boot(t, { slack: slack.base });
  const pairing = await app.ask({ type: 'channel-create', kind: 'slack', agent: 'scout' }, 'channel-pairing');
  assert.equal(pairing.command, `pair ${pairing.code}`);
  await until(() => slack.sockets.length === 1, 'the socket');
  slack.say(pairing.command);
  await until(() => slack.posted.some((message) => message.text.includes('เชื่อมกับแชต')), 'the pairing answer');

  slack.say('ในห้องรวม', { channel_type: 'channel', channel: 'C1' });
  slack.say('จากบอท', { bot_id: 'B1' });
  slack.say('สวัสดี', {}, 'EvSame');
  slack.say('สวัสดี', {}, 'EvSame'); // Slack sends an event again when unsure it arrived
  await until(() => slack.posted.some((message) => message.text === 'คำตอบจาก scout'), 'the reply');
  await new Promise((resolve) => setTimeout(resolve, 300));
  assert.equal(slack.posted.filter((message) => message.channel === 'C1').length, 0);
  assert.equal(app.received.filter((message) => message.type === 'chat-message' && message.message.role === 'user').length, 1, 'one message in the chat');
  assert.equal(slack.acks.length, 5, 'every envelope is acknowledged');

  // Slack asks for a new connection: it is opened again.
  slack.sockets.at(-1)!.send('{"type":"disconnect","reason":"refresh_requested"}');
  await until(() => slack.sockets.length === 2, 'the second socket');
});

test('teams groundwork: the schema and pairing accept it, but no transport listens yet', async () => {
  const { channels, say, sent, submitted, db } = bridge();
  const { code, id } = channels.create({ kind: 'teams', chatId: 1, tokenSecret: 'TEAMS_TOKEN' });
  assert.equal(channels.views()[0]!.state, 'pairing');
  assert.equal(channels.views()[0]!.error, TEAMS_PENDING);
  assert.deepEqual(channels.listening('teams'), [{ tokenSecret: 'TEAMS_TOKEN' }], 'the data model is ready for a transport');
  assert.deepEqual(channels.listening('telegram'), [], 'it does not join another service');

  await say(`/pair ${code}`, { kind: 'teams', tokenSecret: 'TEAMS_TOKEN', externalChat: 'team:1', externalUser: 'u1', userLabel: 'Owner' });
  assert.equal(channels.views()[0]!.state, 'linked');
  assert.equal(channels.views()[0]!.externalLabel, 'Owner');
  assert.match(sent.at(-1)![1], /เชื่อมกับแชต/);
  await say('hello teams', { kind: 'teams', tokenSecret: 'TEAMS_TOKEN', externalChat: 'team:1', externalUser: 'u1' });
  assert.deepEqual(submitted, [[1, 'hello teams', id]]);

  // The rebuilt table keeps its old rows and its CHECK constraint.
  const check = db.prepare("SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'channel_links'").get() as { sql: string };
  assert.match(check.sql, /'teams'/);
  assert.equal((db.prepare('SELECT count(*) AS n FROM channel_links').get() as { n: number }).n, 1);
});

test('a bot token that is missing or refused is said on the channel', async (t) => {
  const slack = await fakeSlack(t);
  const app = await boot(t, { slack: slack.base });
  await app.ask({ type: 'channel-create', kind: 'slack', agent: 'scout', appSecret: 'NOT_SAVED' }, 'channel-pairing');
  await until(() => app.received.some((message) => message.type === 'channels' && message.links.some((link) => /no secret "NOT_SAVED"/.test(link.error ?? ''))), 'the error');
});
