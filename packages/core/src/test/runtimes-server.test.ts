import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import type { ClientMessage, ServerMessage } from '@mimi/shared';
import { ModelCatalog } from '../providers/catalog.ts';
import { RuntimeService } from '../providers/runtimes/service.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';
import { fakeModels, scriptedModel, textStep } from './helpers.ts';

const FAKE = fileURLToPath(new URL('./fixtures/fake-acp-agent.mjs', import.meta.url));
const TOKEN = 'runtime-token';

test('server: runtimes and local servers are listed, connected as providers, installed and removed', async (t) => {
  const parts = testCoreParts();
  const installs: string[] = [];
  const runtimes = new RuntimeService({
    dir: path.join(parts.root, 'user/data/runtimes'),
    cwd: () => path.join(parts.root, 'user/workspace'),
    env: { ...process.env, PATH: '', Path: '', MIMI_GEMINI_PATH: FAKE },
    fetchFn: (async (input: string | URL) => {
      const url = String(input);
      if (url.endsWith(':11434/api/tags')) return Response.json({ models: [{ name: 'llama:8b' }] });
      if (url.endsWith(':11434/api/show')) return Response.json({ capabilities: ['completion', 'tools'] });
      throw new Error('refused');
    }) as typeof fetch,
    npm: async (args, cwd) => {
      installs.push(args[1]!);
      const root = path.join(cwd, 'node_modules/@qwen-code/qwen-code');
      fs.mkdirSync(root, { recursive: true });
      fs.writeFileSync(path.join(root, 'package.json'), JSON.stringify({ bin: { qwen: 'cli.js' } }));
      fs.writeFileSync(path.join(root, 'cli.js'), '');
    },
  });
  const server = await startServer(
    { ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 },
    { settings: parts.settings, catalog: new ModelCatalog(), runtimes, models: fakeModels({ chat: scriptedModel([textStep('ok')]) }) },
  );
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  t.after(async () => {
    socket.close();
    await server.close();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  const inbox: ServerMessage[] = [];
  socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  socket.send(JSON.stringify({ type: 'hello', role: 'client', token: TOKEN }));

  /** Sends `message` and waits for the first later reply of `type` that matches. */
  const ask = async <T extends ServerMessage['type']>(message: ClientMessage, type: T, match: (reply: Extract<ServerMessage, { type: T }>) => boolean = () => true) => {
    const from = inbox.length;
    socket.send(JSON.stringify(message));
    const deadline = Date.now() + 15_000;
    while (Date.now() < deadline) {
      const found = inbox.slice(from).find((reply): reply is Extract<ServerMessage, { type: T }> => reply.type === type && match(reply as never));
      if (found) return found;
      await new Promise((resolve) => setTimeout(resolve, 25));
    }
    throw new Error(`no "${type}" reply; got ${inbox.slice(from).map((reply) => (reply.type === 'error' ? `error: ${reply.message}` : reply.type)).join(', ')}`);
  };

  const listed = await ask({ type: 'runtimes-list' }, 'runtimes');
  const byId = (reply: typeof listed, id: string) => reply.runtimes.find((entry) => entry.id === id)!;
  assert.deepEqual([byId(listed, 'gemini').installed, byId(listed, 'gemini').source, byId(listed, 'qwen').installed], [true, 'override', false]);
  assert.deepEqual(listed.local.map((entry) => [entry.id, entry.running, entry.models, entry.connected]), [['ollama', true, ['llama:8b'], false], ['lmstudio', false, [], false], ['vllm', false, [], false]]);

  assert.equal(byId(listed, 'antigravity-cli').providerId, 'antigravity');
  assert.equal(byId(listed, 'antigravity-cli').pathEnv, 'MIMI_ANTIGRAVITY_PATH');

  // The server sends the settings first and the runtime list after it. Wait for the list, or the next step takes it for its own.
  await ask({ type: 'runtime-connect', id: 'gemini' }, 'runtimes', (reply) => reply.saved === true);
  const settings = inbox.find((reply): reply is Extract<ServerMessage, { type: 'settings' }> => reply.type === 'settings' && reply.saved === true)!;
  assert.ok(settings.settings.curated?.some((entry) => entry.id === 'openai' && entry.category === 'apikey' && entry.logoSlug === 'openai-icon'));
  assert.ok(settings.settings.curated?.some((entry) => entry.id === 'google-ultra' && entry.category === 'plan'));
  assert.ok(settings.settings.curated?.some((entry) => entry.id === 'vllm' && entry.category === 'local'));
  assert.deepEqual(settings.settings.models.map((model) => model.ref).filter((ref) => ref.startsWith('gemini-cli/')), ['gemini-cli/default', 'gemini-cli/fast', 'gemini-cli/smart']);

  const local = await ask({ type: 'local-connect', id: 'ollama' }, 'runtimes', (reply) => reply.saved === true);
  assert.equal(local.local[0]!.connected, true);
  assert.equal(byId(local as never, 'gemini').connected, true);
  // "Fetch models again" from the providers page goes to the same place, with no key or URL.
  await ask({ type: 'provider-connect', id: 'ollama' }, 'settings', (reply) => reply.saved === true);
  await ask({ type: 'provider-connect', id: 'gemini-cli' }, 'settings', (reply) => reply.saved === true);

  const refused = await ask({ type: 'local-connect', id: 'lmstudio' }, 'error');
  assert.match(refused.message, /LM Studio is not answering/);
  const missing = await ask({ type: 'runtime-connect', id: 'qwen' }, 'error');
  assert.match(missing.message, /Qwen Code is not installed.*MIMI_QWEN_PATH/);

  const installed = await ask({ type: 'runtime-install', id: 'qwen' }, 'runtimes', (reply) => reply.saved === true);
  assert.deepEqual([byId(installed as never, 'qwen').installed, byId(installed as never, 'qwen').source, byId(installed as never, 'qwen').updateAvailable], [true, 'managed', false]);
  assert.equal(installs.length, 1);
  const removed = await ask({ type: 'runtime-uninstall', id: 'qwen' }, 'runtimes', (reply) => reply.saved === true);
  assert.equal(byId(removed as never, 'qwen').installed, false);
  const unknown = await ask({ type: 'runtime-install', id: 'nope' }, 'error');
  assert.match(unknown.message, /Unknown runtime/);
});
