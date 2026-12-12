import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { test } from 'node:test';
import type { ClientMessage } from '@mimi/shared';
import { API_VERSION } from '@mimi/shared';
import { RemoteClient, socketUrl, type RemoteOptions } from '../cli/remote-client.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';
import { fakeModels, replyingModel, scriptedModel, textStep } from './helpers.ts';

const TOKEN = 'remote-token';
const CATALOG = new ModelCatalog({
  lab: {
    name: 'Lab',
    npm: '@ai-sdk/openai-compatible',
    api: 'http://127.0.0.1:1/v1',
    env: [],
    models: { flash: { name: 'Flash' } },
  },
});

/** Runs the real CLI file in a child process, as a person would. */
function runCli(args: string[], env: NodeJS.ProcessEnv = {}): Promise<string> {
  return new Promise((resolve, reject) => {
    const child = spawn(process.execPath, ['packages/core/src/cli/remote.ts', ...args], {
      cwd: process.cwd(),
      stdio: ['ignore', 'pipe', 'pipe'],
      windowsHide: true,
      env: { ...process.env, ...env },
    });
    let out = '';
    let err = '';
    const timer = setTimeout(() => {
      child.kill();
      reject(new Error(`timed out: stdout=${JSON.stringify(out)} stderr=${JSON.stringify(err)}`));
    }, 15_000);
    child.stdout.on('data', (chunk) => { out += String(chunk); });
    child.stderr.on('data', (chunk) => { err += String(chunk); });
    child.on('error', reject);
    child.on('close', (code) => {
      clearTimeout(timer);
      code === 0 ? resolve(out) : reject(new Error(`exit ${code}: stdout=${JSON.stringify(out)} stderr=${JSON.stringify(err)}`));
    });
  });
}

async function boot() {
  const parts = testCoreParts({ settings: { model: 'lab/flash', provider: { lab: {} } } });
  const server = await startServer(
    { ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 },
    {
      settings: parts.settings,
      catalog: CATALOG,
      models: fakeModels({
        chat: scriptedModel([textStep('คำตอบจาก remote core')]),
        small: replyingModel([{ text: 'nothing' }]),
      }),
    },
  );
  return {
    server,
    http: `http://127.0.0.1:${server.port}`,
    options: { server: `http://127.0.0.1:${server.port}`, token: TOKEN, agent: 'mimi' } satisfies RemoteOptions,
    async stop() {
      await server.close();
    },
  };
}

test('a remote CLI address is a ws URL; remote http is refused', () => {
  assert.equal(socketUrl('127.0.0.1:8787'), 'ws://127.0.0.1:8787/ws');
  assert.equal(socketUrl('http://localhost:8787'), 'ws://localhost:8787/ws');
  assert.equal(socketUrl('https://mimi.example.com'), 'wss://mimi.example.com/ws');
  assert.throws(() => socketUrl('http://mimi.example.com'), /https/);
});

test('the CLI talks to the running core: status, a chat answer, triggers and a workflow', async () => {
  const app = await boot();
  const client = new RemoteClient(app.options);
  try {
    const welcome = await client.connect();
    assert.equal(welcome.api, API_VERSION);

    const status = await client.status();
    assert.ok(status.agents.includes('mimi'));
    assert.equal(status.defaultModel, 'lab/flash');
    assert.deepEqual(status.busyChats, []);

    const answer = await client.askTurn('สวัสดี');
    assert.equal(answer.text, 'คำตอบจาก remote core');
    assert.equal(answer.reason, 'stop');
    assert.ok(answer.model.length > 0);

    // This second process only used the socket: the server's own scheduler is the only one.
    assert.equal((await client.listTriggers()).length, 0);

    // The CLI must be able to fire a saved workflow through the same client connection.
    const save = client.ask(
      {
        type: 'workflow-save',
        workflow: {
          name: 'remote-flow',
          agent: 'mimi',
          title: 'Remote flow',
          description: '',
          enabled: true,
          trigger: { pool: 'manual', config: {} },
          webhook: null,
          nodes: [{ id: 'n1', type: 'set', title: 'set', config: { fields: {} }, links: { main: [] } }],
        },
      } satisfies ClientMessage,
      'workflows',
    );
    await save;
    const result = await client.runWorkflow('mimi', 'remote-flow');
    assert.ok(typeof result === 'object' && result !== null);
    assert.equal((result as { ok: boolean }).ok, true);
  } finally {
    client.close();
    await app.stop();
  }
});

test('the --json CLI prints one answer and exits without starting a core', async () => {
  const app = await boot();
  try {
    const output = await runCli(['--server', app.http, '--token', TOKEN, '--agent', 'mimi', '--json', 'ask', 'สวัสดี']);
    const answer = JSON.parse(output) as { text: string; reason: string };
    assert.equal(answer.text, 'คำตอบจาก remote core');
    assert.equal(answer.reason, 'stop');
  } finally {
    await app.stop();
  }
});

test('workflow --json prints JSON, while the plain form prints a short readable summary', async () => {
  const app = await boot();
  const client = new RemoteClient(app.options);
  try {
    await client.connect();
    await client.ask(
      {
        type: 'workflow-save',
        workflow: {
          name: 'remote-flow',
          agent: 'mimi',
          title: 'Remote flow',
          description: '',
          enabled: true,
          trigger: { pool: 'manual', config: {} },
          webhook: null,
          nodes: [{ id: 'n1', type: 'set', title: 'set', config: { fields: {} }, links: { main: [] } }],
        },
      } satisfies ClientMessage,
      'workflows',
    );

    const json = await runCli(['--server', app.http, '--token', TOKEN, '--json', 'workflow', 'mimi', 'remote-flow']);
    const result = JSON.parse(json) as { name: string; ok: boolean };
    assert.equal(result.name, 'remote-flow');
    assert.equal(result.ok, true);

    const plain = await runCli(['--server', app.http, '--token', TOKEN, 'workflow', 'mimi', 'remote-flow']);
    assert.match(plain, /^remote-flow \(mimi\) — ok$/m);
    assert.doesNotMatch(plain, /^\s*\{/, 'the plain form is not raw JSON');
  } finally {
    client.close();
    await app.stop();
  }
});
