import assert from 'node:assert/strict';
import fs from 'node:fs';
import { test } from 'node:test';
import type { ClientMessage, ServerMessage } from '@mimi/shared';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';
import { fakeModels, replyingModel, scriptedModel, textStep, toolStep } from './helpers.ts';

const TOKEN = 'stored-tools-token';
const CATALOG = new ModelCatalog({
  lab: { name: 'Lab', npm: '@ai-sdk/openai-compatible', api: 'http://127.0.0.1:1/v1', env: [], models: { flash: { name: 'Flash' } } },
});

async function boot(chat = scriptedModel([textStep('ok')])) {
  const parts = testCoreParts({ settings: { model: 'lab/flash', provider: { lab: {} } } });
  const server = await startServer(
    { ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 },
    { settings: parts.settings, catalog: CATALOG, models: fakeModels({ chat, small: replyingModel([{ text: 'nothing' }]) }) },
  );
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  const inbox: ServerMessage[] = [];
  socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  const send = (message: ClientMessage) => socket.send(JSON.stringify(message));
  send({ type: 'hello', role: 'client', token: TOKEN });
  /** Sends `message` and waits for the first later reply of that type. */
  const ask = async <T extends ServerMessage['type']>(message: ClientMessage, type: T) => {
    const from = inbox.length;
    send(message);
    const deadline = Date.now() + 5000;
    while (Date.now() < deadline) {
      const found = inbox.slice(from).find((reply): reply is Extract<ServerMessage, { type: T }> => reply.type === type);
      if (found) return found;
      await new Promise((resolve) => setTimeout(resolve, 50));
    }
    throw new Error(`no "${type}" reply; got ${inbox.slice(from).map((reply) => reply.type).join(', ')}`);
  };
  return {
    server,
    ask,
    async stop() {
      socket.close();
      await server.close();
      fs.rmSync(parts.root, { recursive: true, force: true });
    },
  };
}

test('a stored answer gives every tool call its id and input, and the failed one says so', async () => {
  const app = await boot();
  try {
    const chat = app.server.core.chats.directChat('mimi');
    const session = app.server.core.chats.currentSession(chat.id, 60_000).session;
    const messages = app.server.core.deps.messages;
    messages.append({ thread: session.thread, traceId: 't', agent: 'mimi', role: 'user', content: 'สองอย่าง', text: 'สองอย่าง' });
    const answer = messages.append({
      thread: session.thread,
      traceId: 't',
      agent: 'mimi',
      role: 'assistant',
      content: [
        { type: 'tool-call', toolCallId: 'call-ok', toolName: 'write_file', input: { path: 'note.txt', content: 'hello' } },
        { type: 'tool-call', toolCallId: 'call-bad', toolName: 'write_file', input: { path: 'nowhere/note.txt', content: 'x'.repeat(20_000) } },
      ],
      text: '',
    });
    messages.append({
      thread: session.thread,
      traceId: 't',
      agent: 'mimi',
      role: 'tool',
      content: [{ type: 'tool-result', toolCallId: 'call-ok', output: { type: 'text', value: 'เขียนแล้ว' } }],
      text: 'เขียนแล้ว',
    });
    const longOutput = `${'ย'.repeat(20_000)}จบ`;
    messages.append({
      thread: session.thread,
      traceId: 't',
      agent: 'mimi',
      role: 'tool',
      content: [{ type: 'tool-result', toolCallId: 'call-bad', output: { type: 'error-text', value: longOutput } }],
      text: longOutput,
    });

    const history = await app.ask({ type: 'chat-open', chatId: chat.id, sessionId: session.id }, 'chat-history');
    const tools = history.messages.find((message) => message.id === answer)!.tools;
    assert.equal(tools.length, 2);

    const done = tools[0]!;
    assert.equal(done.name, 'write_file');
    assert.equal(done.id, 'call-ok');
    assert.equal(done.ok, true);
    assert.equal(done.output, 'เขียนแล้ว');
    assert.deepEqual(done.input, { path: 'note.txt', content: 'hello' });
    assert.ok(done.summary.length > 0, 'the one-line summary stays');

    const failed = tools[1]!;
    assert.equal(failed.id, 'call-bad');
    assert.equal(failed.ok, false);
    const failedOutput = failed.output ?? '';
    assert.ok(failedOutput.length > 0, 'a failed call keeps its error');
    assert.ok(failedOutput.length < 8100, 'a long output is cut to a size a client can draw');
    assert.ok(failedOutput.startsWith('ย'.repeat(100)), 'the start is kept');
    assert.ok(failedOutput.endsWith('จบ'), 'the end is kept: what failed is usually at the bottom');
    // Long input strings are cut like a Code session's (one budget for the whole input).
    const given = failed.input as { path: string; content: string };
    assert.equal(given.path, 'nowhere/note.txt');
    assert.ok(given.content.length <= 16_000);
    assert.ok(given.content.endsWith('…'));
  } finally {
    await app.stop();
  }
});

test('a call that never got a result keeps its id and input but says neither worked nor failed', async () => {
  const app = await boot();
  try {
    const chat = app.server.core.chats.directChat('mimi');
    const session = app.server.core.chats.currentSession(chat.id, 60_000).session;
    const messages = app.server.core.deps.messages;
    messages.append({ thread: session.thread, traceId: 't', agent: 'mimi', role: 'user', content: 'ลอง', text: 'ลอง' });
    const answer = messages.append({
      thread: session.thread,
      traceId: 't',
      agent: 'mimi',
      role: 'assistant',
      content: [{ type: 'tool-call', toolCallId: 'call-running', toolName: 'write_file', input: { path: 'a.txt', content: 'x' } }],
      text: '',
    });

    const history = await app.ask({ type: 'chat-open', chatId: chat.id, sessionId: session.id }, 'chat-history');
    const [tool] = history.messages.find((message) => message.id === answer)!.tools;
    assert.deepEqual([tool!.id, tool!.ok, tool!.output], ['call-running', undefined, undefined]);
    assert.deepEqual(tool!.input, { path: 'a.txt', content: 'x' });
  } finally {
    await app.stop();
  }
});

test('the stored answer sent when a turn ends carries its tool results, so a finished row does not look running', async () => {
  const app = await boot(scriptedModel([toolStep('workflow_list', {}, 'call-live'), textStep('เสร็จ')]));
  try {
    const chat = app.server.core.chats.directChat('mimi');
    await app.ask({ type: 'chat-open', chatId: chat.id }, 'chat-history');
    const saved = await app.ask({ type: 'chat-send', chatId: chat.id, text: 'ลองเครื่องมือ' }, 'chat-turn-messages');
    const tool = saved.messages.flatMap((message) => message.tools).find((entry) => entry.id === 'call-live');
    assert.ok(tool, 'the tool call is in the stored answer');
    assert.equal(typeof tool.ok, 'boolean', 'it says whether it worked');
    assert.ok((tool.output ?? '').length > 0, 'and what it gave back');
  } finally {
    await app.stop();
  }
});
