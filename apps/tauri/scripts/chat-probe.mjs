// Drives the isolated test core like another Mimi client, for Android AN1/AN3 measurements.
//
//   node apps/tauri/scripts/chat-probe.mjs create <agent> [agent...]
//   node apps/tauri/scripts/chat-probe.mjs create-group <title> <agent> [agent...]
//   node apps/tauri/scripts/chat-probe.mjs send <chatId> <text...>
//   node apps/tauri/scripts/chat-probe.mjs stream <agent> <text...>
//   node apps/tauri/scripts/chat-probe.mjs list
//   node apps/tauri/scripts/chat-probe.mjs watch
//
// Env: MIMI_TEST_URL (ws://127.0.0.1:8789/ws), MIMI_TEST_TOKEN.
import WebSocket from 'ws';

const TOKEN = process.env.MIMI_TEST_TOKEN ?? 'baseline-token-0123456789abcdefghij';
const URL = process.env.MIMI_TEST_URL ?? 'ws://127.0.0.1:8789/ws';
const [command, ...args] = process.argv.slice(2);

const ws = new WebSocket(URL);
const send = (message) => ws.send(JSON.stringify(message));
const openChats = new Map(); // chatId -> title/agent from chat-history
let pending = null;
let streaming = 0;
let finished = false;

function finish(code = 0) {
  if (finished) return;
  finished = true;
  try {
    ws.close();
  } catch {
    // already closed
  }
  setTimeout(() => process.exit(code), 150);
}

function onWelcome() {
  switch (command) {
    case 'create':
      pending = { kind: 'chat', agents: args };
      send({ type: 'chat-create', kind: 'direct', agents: args });
      break;
    case 'create-group':
      pending = { kind: 'chat', agents: args.slice(1) };
      send({ type: 'chat-create', kind: 'group', title: args[0], agents: args.slice(1) });
      break;
    case 'send':
      pending = { kind: 'turn', chatId: Number(args[0]) };
      send({ type: 'chat-send', chatId: Number(args[0]), text: args.slice(1).join(' '), clientId: `probe-${Date.now()}` });
      break;
    case 'stream':
      pending = { kind: 'chat' };
      send({ type: 'chat-create', kind: 'direct', agents: [args[0]] });
      break;
    case 'list':
      send({ type: 'chats-list' });
      break;
    case 'watch':
      console.log('watching');
      break;
    default:
      console.error(`unknown command: ${command}`);
      finish(2);
  }
}

ws.on('open', () => send({ type: 'hello', role: 'client', token: TOKEN, name: 'chat-probe' }));
ws.on('message', (data) => {
  const text = String(data);
  const message = JSON.parse(text);
  if (message.type === 'welcome') {
    onWelcome();
    return;
  }
  if (command === 'watch' || streaming > 0 || process.env.MIMI_TEST_VERBOSE) {
    const size = Buffer.byteLength(text);
    console.log(`${message.type} ${size}B${message.type === 'event' ? ` ${message.event?.type ?? ''}` : ''}`);
  }
  if (message.type === 'chats') {
    for (const chat of message.chats) console.log(`chat ${chat.id} ${chat.kind} ${chat.title ?? ''} agents=${(chat.agents ?? []).join(',')}`);
    if (command === 'list') finish();
  }
  if (message.type === 'chat-history') {
    const chatId = message.chat?.id ?? message.chatId;
    openChats.set(chatId, true);
    console.log(`chat-history chatId=${chatId} messages=${(message.messages ?? []).length}`);
    if (pending?.kind === 'chat') {
      pending = null;
      if (command === 'stream') {
        streaming = 1;
        send({ type: 'chat-send', chatId, text: args.slice(1).join(' '), clientId: `probe-${Date.now()}` });
        console.log(`streaming in chat ${chatId}`);
      } else {
        finish();
      }
    }
  }
  if (message.type === 'notification') {
    console.log(`notification chatId=${message.notification?.chatId ?? '-'} title=${message.notification?.title ?? '-'} id=${message.notification?.id ?? '-'}`);
  }
  if (message.type === 'busy' && message.done) {
    console.log(`turn done chatId=${message.chatId}`);
    if (pending?.kind === 'turn' || streaming > 0) finish();
  }
  if (message.type === 'error') {
    console.error(`core error: ${message.message}`);
    finish(1);
  }
});
ws.on('error', (error) => {
  console.error(error.message);
  finish(1);
});
setTimeout(() => {
  console.error('timeout');
  finish(1);
}, Number(process.env.MIMI_TEST_TIMEOUT_MS ?? 120000));
