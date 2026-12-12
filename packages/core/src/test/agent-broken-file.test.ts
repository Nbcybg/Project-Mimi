import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import type { ClientMessage, ServerMessage } from '@mimi/shared';
import { saveAgent } from '../agents/loader.ts';
import { type MimiServer, startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';

const TOKEN = 'test-token';
/** What a person writes by hand: `displayName` is not a key (`display_name` is). */
const BROKEN = '---\nname: broken\ndisplayName: Broken\n---\nHello.';
const GOOD = '---\nname: broken\ndisplay_name: Mended\n---\nHello.';

type Of<T extends ServerMessage['type']> = Extract<ServerMessage, { type: T }>;

async function boot(prepare: (agentsDir: string) => void = () => {}) {
  const parts = testCoreParts();
  prepare(path.join(parts.root, 'user/agents'));
  const server: MimiServer = await startServer({ ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0, localPcTools: false }, parts.coreOptions);
  const sockets: WebSocket[] = [];
  return {
    server,
    agentsDir: parts.config.agentsDir,
    async client() {
      const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
      sockets.push(socket);
      const received: ServerMessage[] = [];
      const wakes: Array<() => void> = [];
      socket.addEventListener('message', (event) => {
        received.push(JSON.parse(String(event.data)) as ServerMessage);
        wakes.splice(0).forEach((wake) => wake());
      });
      await new Promise<void>((resolve, reject) => {
        socket.addEventListener('open', () => resolve());
        socket.addEventListener('error', () => reject(new Error('connection failed')));
      });
      const send = (message: ClientMessage) => socket.send(JSON.stringify(message));
      /** The next message of this type; each one is handed out once. */
      const next = async <T extends ServerMessage['type']>(type: T): Promise<Of<T>> => {
        const deadline = Date.now() + 4000;
        while (true) {
          const index = received.findIndex((message) => message.type === type);
          if (index >= 0) return received.splice(index, 1)[0] as Of<T>;
          if (Date.now() > deadline) throw new Error(`no "${type}"; received: ${received.map((message) => JSON.stringify(message).slice(0, 200)).join(' | ')}`);
          await new Promise<void>((resolve) => {
            const timer = setTimeout(resolve, 100);
            wakes.push(() => {
              clearTimeout(timer);
              resolve();
            });
          });
        }
      };
      send({ type: 'hello', role: 'client', token: TOKEN, name: 'test' });
      return { send, next };
    },
    async stop() {
      for (const socket of sockets) socket.close();
      await server.close();
      fs.rmSync(parts.root, { recursive: true, force: true });
    },
  };
}

const brokenFile = (agentsDir: string) => path.join(agentsDir, 'broken', 'agent.md');
const writeBroken = (agentsDir: string, source = BROKEN) => {
  fs.mkdirSync(path.join(agentsDir, 'broken'), { recursive: true });
  fs.writeFileSync(brokenFile(agentsDir), source);
};

test('one invalid agent file does not stop the server; the others work and the file is named', async () => {
  const app = await boot((agentsDir) => writeBroken(agentsDir));
  try {
    const client = await app.client();
    const welcome = await client.next('welcome');
    assert.deepEqual(welcome.agents.map((agent) => agent.name), ['mimi', 'scout', 'tim']);

    client.send({ type: 'agents-list' });
    assert.deepEqual((await client.next('agents')).agents.map((agent) => agent.name), ['mimi', 'scout', 'tim']);

    client.send({ type: 'notifications-list' });
    const about = (await client.next('notifications')).items.filter((item) => item.body.includes(brokenFile(app.agentsDir)));
    assert.equal(about.length, 1, 'said once, however often the agents were read');
    assert.match(about[0]!.title, /broken/);
    assert.match(about[0]!.body, /displayName/, 'the reason is there too');
  } finally {
    await app.stop();
  }
});

test('a file that goes bad while the server runs is reported, and the agent returns once it is mended', async () => {
  const app = await boot();
  try {
    const client = await app.client();
    await client.next('welcome');
    writeBroken(app.agentsDir);

    client.send({ type: 'agents-list' });
    assert.ok(!(await client.next('agents')).agents.some((agent) => agent.name === 'broken'));
    const told = await client.next('notification');
    assert.ok(told.notification.body.includes(brokenFile(app.agentsDir)));

    writeBroken(app.agentsDir, GOOD);
    client.send({ type: 'agents-list' });
    assert.ok((await client.next('agents')).agents.some((agent) => agent.name === 'broken'));

    // A later client is still welcomed after it breaks again.
    writeBroken(app.agentsDir, 'no frontmatter at all');
    const second = await app.client();
    assert.equal((await second.next('welcome')).agents.length, 3);
  } finally {
    await app.stop();
  }
});

test('the app never writes over a broken agent file, and healthy agents can still be saved and deleted', async () => {
  const app = await boot((agentsDir) => {
    writeBroken(agentsDir);
    // A healthy agent that may message the broken one keeps that right through a save.
    const scout = path.join(agentsDir, 'scout', 'agent.md');
    fs.writeFileSync(scout, fs.readFileSync(scout, 'utf8').replace('can_message: [tim]', 'can_message: [tim, broken]'));
  });
  try {
    const client = await app.client();
    await client.next('welcome');
    client.send({ type: 'agents-list' });
    const agents = (await client.next('agents')).agents;
    // The test models are not real providers, which the editor would refuse.
    const view = (name: string) => ({ ...agents.find((agent) => agent.name === name)!, models: {} });

    client.send({ type: 'agent-save', agent: { ...view('tim'), name: 'broken', canMessage: [] } } as ClientMessage);
    assert.match((await client.next('error')).message, /agent\.md/);
    client.send({ type: 'agent-save', agent: { ...view('tim'), name: 'tim2', canMessage: [] }, renameFrom: 'broken' } as ClientMessage);
    assert.match((await client.next('error')).message, /agent\.md/);
    assert.equal(fs.readFileSync(brokenFile(app.agentsDir), 'utf8'), BROKEN);

    client.send({ type: 'agent-save', agent: { ...view('scout'), description: 'still editable' }, renameFrom: 'scout' } as ClientMessage);
    const saved = await client.next('agents');
    assert.equal(saved.agents.find((agent) => agent.name === 'scout')!.description, 'still editable');
    assert.deepEqual(app.server.core.agents.get('scout').canMessage, ['tim', 'broken']);

    client.send({ type: 'agent-delete', name: 'tim' });
    assert.deepEqual((await client.next('agents')).agents.map((agent) => agent.name), ['mimi', 'scout']);
    assert.deepEqual(app.server.core.agents.get('mimi').canMessage, ['scout']);
    assert.equal(fs.readFileSync(brokenFile(app.agentsDir), 'utf8'), BROKEN);
  } finally {
    await app.stop();
  }
});

test('asking for the broken agent by name says why, and its name is not free', async () => {
  const app = await boot((agentsDir) => writeBroken(agentsDir));
  try {
    const { agents } = app.server.core;
    assert.throws(() => agents.get('broken'), /displayName/);
    assert.ok(agents.has('broken'), 'it is still there, so nothing may treat the name as free');
    assert.deepEqual(agents.problems().map(({ name, file }) => ({ name, file })), [{ name: 'broken', file: brokenFile(app.agentsDir) }]);
    // Every writer goes through saveAgent (editor, Overseer, rollback, packs).
    assert.throws(() => saveAgent(app.agentsDir, { ...agents.get('tim'), name: 'broken' }), /displayName/);
    assert.equal(fs.readFileSync(brokenFile(app.agentsDir), 'utf8'), BROKEN);
  } finally {
    await app.stop();
  }
});
