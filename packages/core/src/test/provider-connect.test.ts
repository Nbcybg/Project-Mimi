import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import path from 'node:path';
import { test } from 'node:test';
import type { ClientMessage, ServerMessage } from '@mimi/shared';
import { ModelCatalog } from '../providers/catalog.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';

/** Minimal stand-in provider: /v1/models answers only for the good key, unless told to fail. */
async function fakeProvider() {
  let failModels = false;
  const seen: Array<{ url: string; authorization: string | null; userAgent: string | null; session: string | null }> = [];
  const oneHeader = (value: string | string[] | undefined): string | null => (Array.isArray(value) ? value[0] ?? null : value ?? null);
  const server = http.createServer((request, response) => {
    seen.push({
      url: request.url ?? '',
      authorization: request.headers.authorization ?? null,
      userAgent: oneHeader(request.headers['user-agent']),
      session: oneHeader(request.headers['x-opencode-session']),
    });
    if (request.url === '/v1/models' && !failModels && request.headers.authorization === 'Bearer good') {
      response.writeHead(200, { 'content-type': 'application/json' }).end(
        JSON.stringify({ data: [{ id: 'm1', context_length: 64_000, cost: { input: 1, output: 2 } }] }),
      );
    } else {
      response.writeHead(401, { 'content-type': 'application/json' }).end(JSON.stringify({ error: 'bad key' }));
    }
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  return {
    url: `http://127.0.0.1:${(server.address() as AddressInfo).port}/v1`,
    seen,
    setFailModels: (value: boolean) => {
      failModels = value;
    },
    close: () => new Promise<void>((resolve) => server.close(() => resolve())),
  };
}

async function wsClient(url: string, token: string) {
  const socket = new WebSocket(url);
  const inbox: ServerMessage[] = [];
  let wake: (() => void) | null = null;
  socket.addEventListener('message', (event) => {
    inbox.push(JSON.parse(String(event.data)) as ServerMessage);
    wake?.();
  });
  await new Promise<void>((resolve, reject) => {
    socket.addEventListener('open', () => resolve(), { once: true });
    socket.addEventListener('error', () => reject(new Error('websocket failed')), { once: true });
  });
  const send = (message: ClientMessage) => socket.send(JSON.stringify(message));
  send({ type: 'hello', role: 'client', token });
  const waitFor = async <T extends ServerMessage['type']>(type: T, from = 0): Promise<Extract<ServerMessage, { type: T }>> => {
    const deadline = Date.now() + 10_000;
    while (Date.now() < deadline) {
      const found = inbox.slice(from).find((message) => message.type === type) as Extract<ServerMessage, { type: T }> | undefined;
      if (found) return found;
      await new Promise<void>((resolve) => {
        const timer = setTimeout(resolve, 100);
        wake = () => {
          clearTimeout(timer);
          resolve();
        };
      });
    }
    throw new Error(`timed out; got ${inbox.slice(from).map((reply) => reply.type).join(', ')}`);
  };
  const ask = <T extends ServerMessage['type']>(message: ClientMessage, type: T) => {
    const from = inbox.length;
    send(message);
    return waitFor(type, from);
  };
  return { ask, send, waitFor, inbox, close: () => socket.close() };
}

async function boot(catalog: ModelCatalog) {
  const parts = testCoreParts();
  const server = await startServer({ ...parts.config, token: 'app-token', host: '127.0.0.1', port: 0 }, { settings: parts.settings, catalog });
  const client = await wsClient(`ws://127.0.0.1:${server.port}/ws`, 'app-token');
  const providerFile = (id: string) =>
    JSON.parse(fs.readFileSync(path.join(parts.root, 'user', 'providers', `${id}.json`), 'utf8')) as {
      def: Record<string, unknown> & { api?: string; options?: Record<string, unknown>; npm?: string };
      models: string[];
    };
  const cleanup = async () => {
    client.close();
    await server.close();
    fs.rmSync(parts.root, { recursive: true, force: true });
  };
  return { parts, server, client, providerFile, cleanup };
}

test('azure: changing the resource name rewrites the stored endpoint, in update and in a prefilled connect form', async () => {
  const askedUrls: string[] = [];
  const originalFetch = globalThis.fetch;
  globalThis.fetch = (async (input: string | URL | Request, init?: RequestInit) => {
    const url = String(input);
    if (url.includes('.openai.azure.com')) {
      askedUrls.push(url);
      return Response.json({ data: [{ id: 'dep-1' }] });
    }
    return originalFetch(input, init);
  }) as typeof fetch;
  const catalog = new ModelCatalog({
    azure: {
      name: 'Microsoft Azure',
      npm: '@ai-sdk/azure',
      env: ['AZURE_OPENAI_API_KEY'],
      models: { 'gpt-x': { name: 'GPT X' } },
    },
  });
  const app = await boot(catalog);
  try {
    await app.client.ask({ type: 'provider-connect', id: 'azure', apiKey: 'good', azureResourceName: 'res-a' }, 'settings');
    let def = app.providerFile('azure').def;
    assert.equal(def.api, 'https://res-a.openai.azure.com/openai/v1');
    assert.equal(def.options?.resourceName, 'res-a');

    // Edit only the resource name: def.api must follow, or baseURL keeps winning over it.
    await app.client.ask({ type: 'provider-update', id: 'azure', azureResourceName: 'res-b' }, 'settings');
    def = app.providerFile('azure').def;
    assert.equal(def.api, 'https://res-b.openai.azure.com/openai/v1', 'update rewrites an Azure-shaped api');
    assert.equal(def.options?.resourceName, 'res-b');

    // The connect form arrives prefilled with the stored (old) URL plus the new resource name:
    // discovery must go to the new resource and the stored endpoint must move with it.
    await app.client.ask(
      { type: 'provider-connect', id: 'azure', apiKey: 'good', azureResourceName: 'res-c', baseURL: 'https://res-b.openai.azure.com/openai/v1' },
      'settings',
    );
    def = app.providerFile('azure').def;
    assert.equal(def.api, 'https://res-c.openai.azure.com/openai/v1');
    assert.ok(askedUrls.some((url) => url.startsWith('https://res-c.openai.azure.com/')), `discovery asked ${askedUrls.join(', ')}`);
  } finally {
    globalThis.fetch = originalFetch;
    await app.cleanup();
  }
});

test('azure: a refused key (401) is an error and is never stored as connected', async () => {
  const originalFetch = globalThis.fetch;
  globalThis.fetch = (async (input: string | URL | Request, init?: RequestInit) => {
    const url = String(input);
    if (url.includes('.openai.azure.com')) return Response.json({ error: 'denied' }, { status: 401 });
    return originalFetch(input, init);
  }) as typeof fetch;
  const catalog = new ModelCatalog({
    azure: {
      name: 'Microsoft Azure',
      npm: '@ai-sdk/azure',
      env: ['AZURE_OPENAI_API_KEY'],
      models: { 'gpt-x': { name: 'GPT X' } },
    },
  });
  const app = await boot(catalog);
  try {
    const refused = await app.client.ask(
      { type: 'provider-connect', id: 'azure-2', catalogId: 'azure', apiKey: 'bad', azureResourceName: 'res-x' },
      'error',
    );
    assert.match(refused.message, /rejected the API key \(HTTP 401\)/);
    assert.equal(app.server.core.auth.has('azure-2'), false, 'the refused key is not stored');
    assert.equal(fs.existsSync(path.join(app.parts.root, 'user', 'providers', 'azure-2.json')), false, 'no provider was saved');
  } finally {
    globalThis.fetch = originalFetch;
    await app.cleanup();
  }
});

test('re-list with a new key: a failed listing is an error and the old key stays (never a silent "saved")', async () => {
  const provider = await fakeProvider();
  const catalog = new ModelCatalog({
    lab: {
      name: 'Lab',
      npm: '@ai-sdk/openai-compatible',
      api: provider.url,
      env: ['LAB_API_KEY'],
      models: { m1: { name: 'M1' } },
    },
  });
  const app = await boot(catalog);
  try {
    await app.client.ask({ type: 'provider-connect', id: 'lab', apiKey: 'good' }, 'settings');
    assert.equal(app.server.core.auth.get('lab'), 'good');
    assert.ok(Object.keys(app.server.core.providerPricing.all()['lab'] ?? {}).length > 0, 'the good listing cached prices');

    provider.setFailModels(true);
    const refused = await app.client.ask({ type: 'provider-connect', id: 'lab', apiKey: 'brand-new-key' }, 'error');
    assert.match(refused.message, /rejected the API key|HTTP 401/);
    assert.equal(app.server.core.auth.get('lab'), 'good', 'the key the user sent was not saved, and the old one remains');
  } finally {
    await app.cleanup();
    await provider.close();
  }
});

test('copilot: connecting with an explicit API key works as a plain provider while the plan is not signed in', async () => {
  const provider = await fakeProvider();
  const catalog = new ModelCatalog({
    'github-copilot': {
      name: 'GitHub Copilot',
      npm: '@ai-sdk/openai-compatible',
      api: provider.url,
      env: ['COPILOT_GITHUB_TOKEN'],
      models: { m1: { name: 'M1' } },
    },
  });
  const app = await boot(catalog);
  try {
    // The fake accepts only "Bearer good"; the explicit key is the credential, no device flow.
    const connected = await app.client.ask({ type: 'provider-connect', id: 'github-copilot', apiKey: 'good' }, 'settings');
    assert.equal(app.server.core.copilotPlan.connected, false);
    assert.equal(connected.settings.providers.find((entry) => entry.id === 'github-copilot')?.connected, true);
    assert.equal(app.server.core.auth.get('github-copilot'), 'good');
    // A fresh catalog provider stores no npm of its own (the catalog supplies it on read).
    assert.equal(app.providerFile('github-copilot').def.npm ?? '@ai-sdk/openai-compatible', '@ai-sdk/openai-compatible');
  } finally {
    await app.cleanup();
    await provider.close();
  }
});

test('gateway connect: model discovery sends the gateway user-agent and session headers', async () => {
  const provider = await fakeProvider();
  const catalog = new ModelCatalog({
    'opencode-go': {
      name: 'OpenCode Go',
      npm: '@ai-sdk/openai-compatible',
      api: provider.url,
      env: ['OPENCODE_GO_API_KEY'],
      models: { m1: { name: 'M1' } },
    },
  });
  const app = await boot(catalog);
  try {
    await app.client.ask({ type: 'provider-connect', id: 'opencode-go', apiKey: 'good' }, 'settings');
    const listing = provider.seen.find((entry) => entry.url === '/v1/models');
    assert.ok(listing, 'connect listed the models');
    assert.equal(listing.userAgent, 'mimi/0.4.0', 'discovery identifies itself like the SDK client does');
    assert.ok(listing.session, 'discovery carries the x-opencode-session the gateway requires');
  } finally {
    await app.cleanup();
    await provider.close();
  }
});

test('provider-update: changing catalogId re-points an existing instance (and naming itself clears the canonical)', async () => {
  const provider = await fakeProvider();
  const catalog = new ModelCatalog({
    lab: { name: 'Lab', npm: '@ai-sdk/openai-compatible', api: provider.url, env: ['LAB_API_KEY'], models: { m1: { name: 'M1' } } },
    other: { name: 'Other', npm: '@ai-sdk/openai-compatible', api: provider.url, env: ['OTHER_API_KEY'], models: { m1: { name: 'M1' } } },
  });
  const app = await boot(catalog);
  try {
    await app.client.ask({ type: 'provider-connect', id: 'lab-2', catalogId: 'lab', apiKey: 'good' }, 'settings');
    assert.equal(app.providerFile('lab-2').def.canonical, 'lab');
    await app.client.ask({ type: 'provider-update', id: 'lab-2', catalogId: 'other' }, 'settings');
    assert.equal(app.providerFile('lab-2').def.canonical, 'other', 'the update frame re-points the instance');
    await app.client.ask({ type: 'provider-update', id: 'lab-2', catalogId: 'lab-2' }, 'settings');
    assert.equal(app.providerFile('lab-2').def.canonical, undefined, 'naming the instance itself clears the canonical');
  } finally {
    await app.cleanup();
    await provider.close();
  }
});

test('bedrock: AWS_PROFILE/AWS_REGION from the environment are used, and no default region is written when nothing is set', async () => {
  const catalog = new ModelCatalog({
    'amazon-bedrock': {
      name: 'Amazon Bedrock',
      npm: '@ai-sdk/amazon-bedrock',
      env: ['AWS_ACCESS_KEY_ID', 'AWS_SECRET_ACCESS_KEY', 'AWS_REGION'],
      models: { 'bedrock-m1': { name: 'Bedrock M1' } },
    },
  });
  const savedEnv = { profile: process.env.AWS_PROFILE, region: process.env.AWS_REGION, defaultRegion: process.env.AWS_DEFAULT_REGION };
  const app = await boot(catalog);
  try {
    process.env.AWS_PROFILE = 'env-profile';
    process.env.AWS_REGION = 'ap-northeast-1';
    delete process.env.AWS_DEFAULT_REGION;
    await app.client.ask({ type: 'provider-connect', id: 'amazon-bedrock' }, 'settings');
    let options = app.providerFile('amazon-bedrock').def.options ?? {};
    assert.equal(options.profile, 'env-profile');
    assert.equal(options.region, 'ap-northeast-1');

    delete process.env.AWS_PROFILE;
    delete process.env.AWS_REGION;
    await app.client.ask({ type: 'provider-connect', id: 'amazon-bedrock-2', catalogId: 'amazon-bedrock' }, 'settings');
    options = app.providerFile('amazon-bedrock-2').def.options ?? {};
    assert.equal(options.profile, undefined);
    assert.equal(options.region, undefined, 'no hardcoded us-east-1 is written when nothing set a region');
  } finally {
    if (savedEnv.profile === undefined) delete process.env.AWS_PROFILE;
    else process.env.AWS_PROFILE = savedEnv.profile;
    if (savedEnv.region === undefined) delete process.env.AWS_REGION;
    else process.env.AWS_REGION = savedEnv.region;
    if (savedEnv.defaultRegion === undefined) delete process.env.AWS_DEFAULT_REGION;
    else process.env.AWS_DEFAULT_REGION = savedEnv.defaultRegion;
    await app.cleanup();
  }
});
