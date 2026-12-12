// Sends one message to the mimi chat through the core's WebSocket, like another client would.
// node apps/tauri/scripts/send-message.mjs "text"
import WebSocket from 'ws';

const TOKEN = process.env.MIMI_BASELINE_TOKEN ?? 'baseline-token-0123456789abcdefghij';
const TEXT = process.argv[2] ?? 'stream test';
const ws = new WebSocket('ws://127.0.0.1:8787/ws');
const send = (message) => ws.send(JSON.stringify(message));
let chats = [];
let sent = false;
let created = false;

ws.on('open', () => send({ type: 'hello', role: 'client', token: TOKEN }));
ws.on('message', (data) => {
  const message = JSON.parse(String(data));
  if (message.type === 'welcome') send({ type: 'chats-list' });
  if (message.type === 'chats') {
    chats = message.chats;
    if (sent) process.exit(0);
    const chat = chats.find((c) => (c.agents || []).includes('mimi')) ?? chats[0];
    if (!chat) {
      // A fresh test core has agents but no chats yet: make one so this script stays repeatable.
      if (!created) {
        created = true;
        console.log('no chat yet; creating a direct chat with mimi');
        send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
      }
      return;
    }
    console.log(`sending to chat ${chat.id}: ${TEXT}`);
    send({ type: 'chat-send', chatId: chat.id, text: TEXT, clientId: `probe-${Date.now()}` });
    sent = true;
  }
  if (message.type === 'error') console.error('core error:', message.message);
});
ws.on('error', (error) => {
  console.error(error.message);
  process.exit(1);
});
setTimeout(() => process.exit(0), 8000);
