import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import type { AgentEvent, ClientMessage, ServerMessage } from '@mimi/shared';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';
import { fakeModels, replyingModel, scriptedModel, textStep, toolStep } from './helpers.ts';

const TOKEN = 'card-token';
const CATALOG = new ModelCatalog({
  lab: { name: 'Lab', npm: '@ai-sdk/openai-compatible', api: 'http://127.0.0.1:1/v1', env: [], models: { flash: { name: 'Flash' } } },
});

/** A turn where the agent shows a comparison card: the card streams, is stored, and comes back with the history. */
test('a comparison card streams to the chat, is kept with its message, and is in the history of a client that opens the chat later', async () => {
  const mimi = scriptedModel([
    toolStep('show_comparison', {
      products: [{ name: 'Kit A', price: '฿1,520', rating: 5, reviews: 15 }, { name: 'Kit B', price: '฿990' }],
      specs: [{ label: 'สเกล', values: ['1/72 และ 1/48', '1/72 เท่านั้น'] }],
    }),
    textStep('A เหมาะกับนักสะสม ส่วน B ถูกกว่าค่ะ'),
  ]);
  const parts = testCoreParts({ settings: { model: 'lab/flash', provider: { lab: {} } } });
  fs.mkdirSync(path.join(parts.root, 'user', 'agents', 'mimi'), { recursive: true });
  fs.writeFileSync(path.join(parts.root, 'user', 'agents', 'mimi', 'agent.md'), '---\nname: mimi\nmodel: lab/flash\ntools: [show_comparison]\n---\nYou are Mimi.');
  const server = await startServer(
    { ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 },
    { settings: parts.settings, catalog: CATALOG, models: fakeModels({ chat: mimi, small: replyingModel([{ text: 'nothing' }]), byModel: { mimi } }) },
  );
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  const inbox: ServerMessage[] = [];
  socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  const send = (message: ClientMessage) => socket.send(JSON.stringify(message));
  const until = async <T>(find: () => T | undefined): Promise<T> => {
    const deadline = Date.now() + 8000;
    for (;;) {
      const found = find();
      if (found !== undefined) return found;
      if (Date.now() > deadline) throw new Error(`timed out; got ${inbox.map((reply) => reply.type).join(', ')}`);
      await new Promise((resolve) => setTimeout(resolve, 50));
    }
  };
  try {
    send({ type: 'hello', role: 'client', token: TOKEN });
    send({ type: 'chat-create', kind: 'direct', agents: ['mimi'] });
    const chatId = (await until(() => inbox.find((reply) => reply.type === 'chat-history')) as Extract<ServerMessage, { type: 'chat-history' }>).chat.id;
    send({ type: 'chat-send', chatId, text: 'เทียบโมเดลสองชุดนี้ให้หน่อย', attachments: [] });

    const events = (): AgentEvent[] => inbox.flatMap((reply) => (reply.type === 'chat-event' ? [reply.event] : []));
    await until(() => events().find((event) => event.type === 'run-finish'));
    const streamed = events().find((event) => event.type === 'card');
    assert.ok(streamed?.type === 'card', 'the card is streamed while the turn runs');
    assert.equal(streamed.card.type, 'comparison_products');
    assert.match(streamed.card.fallback, /\| ราคา \| ฿1,520 \| ฿990 \|/);

    // A client that opens the chat afterwards gets the card from the history.
    const before = inbox.length;
    send({ type: 'chat-open', chatId });
    const history = await until(() => inbox.slice(before).find((reply): reply is Extract<ServerMessage, { type: 'chat-history' }> => reply.type === 'chat-history'));
    const withCard = history.messages.filter((message) => message.cards?.length);
    assert.equal(withCard.length, 1);
    assert.equal(withCard[0]!.role, 'assistant');
    assert.deepEqual(withCard[0]!.cards, [streamed.card]);
    assert.equal(history.messages.filter((message) => message.role === 'assistant' && !message.cards).length >= 1, true, 'the written answer is a separate message');
  } finally {
    socket.close();
    await server.close();
    fs.rmSync(parts.root, { recursive: true, force: true });
  }
});
