import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { after, test } from 'node:test';
import type { AuthStore } from '../providers/auth-store.ts';
import { bedrockProfileCredentials } from '../providers/bedrock-credentials.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { CopilotPlan } from '../providers/copilot-plan.ts';
import { discoverModels } from '../providers/discovery.ts';
import { buildCuratedView, CURATED_PROVIDERS } from '../providers/curated.ts';
import { BUNDLED, ProviderRegistry } from '../providers/registry.ts';
import { adapterById } from '../providers/runtimes/adapters.ts';

const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-curated-'));
after(() => fs.rmSync(tmp, { recursive: true, force: true }));

test('curated: the card list is the three categories in display order, with logos where devicons has one', () => {
  const byCategory = (category: string) => CURATED_PROVIDERS.filter((entry) => entry.category === category).map((entry) => entry.id);
  assert.deepEqual(byCategory('apikey'), [
    'anthropic', 'openai', 'google', 'azure', 'amazon-bedrock', 'xai', 'meta', 'zai', 'deepseek',
    'nvidia', 'minimax', 'moonshotai', 'alibaba', 'cohere', 'cerebras', 'chutes', 'digitalocean',
    'fireworks-ai', 'groq', 'huggingface', 'mistral', 'ollama-cloud', 'openrouter', 'orcarouter',
    'siliconflow', 'vultr', 'venice', 'vercel', 'opencode', 'xiaomi', 'togetherai',
    'elevenlabs', 'typecast', 'byteplus-speech',
  ]);
  assert.deepEqual(byCategory('plan'), ['claude-agent', 'chatgpt', 'github-copilot', 'opencode-go', 'google-ultra']);
  assert.deepEqual(byCategory('local'), ['ollama', 'lmstudio', 'vllm']);
  assert.equal(new Set(CURATED_PROVIDERS.map((entry) => entry.id)).size, CURATED_PROVIDERS.length, 'card ids are unique');
  // No devicons slug exists for these four: the UI falls back to a monogram.
  assert.deepEqual(
    CURATED_PROVIDERS.filter((entry) => entry.logoSlug === null).map((entry) => entry.id),
    ['chutes', 'orcarouter', 'siliconflow', 'xiaomi', 'elevenlabs', 'typecast', 'byteplus-speech'],
  );
  const special = (id: string) => CURATED_PROVIDERS.find((entry) => entry.id === id)?.special;
  assert.equal(special('azure'), 'azure-resource-name');
  assert.equal(special('amazon-bedrock'), 'bedrock-profile-region');
  assert.equal(special('google-ultra'), 'antigravity');
});

test('curated view: instances land on their card, multi-key and plan ids included', () => {
  const view = buildCuratedView(
    [
      { id: 'openai', name: 'OpenAI', connected: true, models: 3 },
      { id: 'openai-2', name: 'OpenAI', connected: true, models: 2, canonical: 'openai' },
      { id: 'chatgpt-plan', name: 'ChatGPT (plan)', connected: true, models: 4 },
      { id: 'claude-subscription', name: 'Claude (plan)', connected: true, models: 3 },
      { id: 'antigravity', name: 'Google AI Ultra (Antigravity)', connected: true, models: 1 },
      { id: 'vllm', name: 'vLLM', connected: true, models: 1 },
      { id: 'my-server', name: 'My server', connected: true, models: 1 },
    ],
    (catalogId) => (catalogId === 'openai' ? 'https://api.openai.com/v1' : null),
  );
  const card = (id: string) => view.find((entry) => entry.id === id)!;
  assert.deepEqual(card('openai').instances.map((instance) => instance.id), ['openai', 'openai-2']);
  assert.equal(card('openai').instances[1]!.canonical, 'openai');
  assert.equal(card('openai').baseURL, 'https://api.openai.com/v1');
  assert.deepEqual(card('chatgpt').instances.map((instance) => instance.id), ['chatgpt-plan']);
  assert.deepEqual(card('claude-agent').instances.map((instance) => instance.id), ['claude-subscription']);
  assert.deepEqual(card('google-ultra').instances.map((instance) => instance.id), ['antigravity']);
  assert.deepEqual(card('vllm').instances.map((instance) => instance.id), ['vllm']);
  assert.equal(view.some((entry) => entry.instances.some((instance) => instance.id === 'my-server')), false, 'custom providers stay unmapped');
});

test('registry: a canonical instance merges its catalog definition and keeps its own credential and list', () => {
  const catalog = new ModelCatalog({
    openai: {
      name: 'OpenAI',
      npm: '@ai-sdk/openai',
      env: ['OPENAI_API_KEY'],
      models: { 'gpt-x': { name: 'GPT X', limit: { context: 128000 }, cost: { input: 1, output: 2 } } },
    },
  });
  const auth = { get: (id: string) => (id === 'openai-2' ? 'sk-second' : undefined) } as unknown as AuthStore;
  const registry = new ProviderRegistry(catalog, {}, {}, {
    auth,
    extra: () => ({ 'openai-2': { name: 'OpenAI', canonical: 'openai', models: {} } }),
    listed: () => ({ 'openai-2': ['gpt-x', 'gpt-y'] }),
  });
  const described = registry.describe('openai-2');
  assert.deepEqual([described.canonical, described.npm, described.models['gpt-x']?.name], ['openai', '@ai-sdk/openai', 'GPT X']);
  assert.equal(registry.credentialFor('openai-2'), 'sk-second', 'the instance has its own key, not the first instance\'s');
  assert.deepEqual(
    registry.available().filter((entry) => entry.id === 'openai-2')[0]?.models.map((model) => model.ref.model),
    ['gpt-x', 'gpt-y'],
  );
  assert.equal(registry.info({ provider: 'openai-2', model: 'gpt-x' }).cost?.input, 1, 'catalog cost merges through canonical');
});

test('discovery: SDK-default providers list models at their fixed address with no URL typed', async () => {
  const asked: string[] = [];
  const fetchFn = (async (input: string | URL) => {
    asked.push(String(input));
    return Response.json({ data: [{ id: 'm1' }] });
  }) as typeof fetch;
  for (const [npm, url] of [
    ['@ai-sdk/openai', 'https://api.openai.com/v1/models'],
    ['@ai-sdk/xai', 'https://api.x.ai/v1/models'],
    ['@ai-sdk/groq', 'https://api.groq.com/openai/v1/models'],
    ['@ai-sdk/togetherai', 'https://api.together.xyz/v1/models'],
  ] as const) {
    assert.deepEqual(await discoverModels({ npm, baseURL: undefined, apiKey: 'k', fetchFn }), [{ id: 'm1', name: undefined, contextLimit: undefined, outputLimit: undefined }]);
    assert.equal(asked.pop(), url);
  }
});

test('antigravity: the Google AI Ultra adapter is `agy acp` behind MIMI_ANTIGRAVITY_PATH', () => {
  const adapter = adapterById('antigravity-cli')!;
  assert.deepEqual([adapter.bin, adapter.args, adapter.pathEnv, adapter.providerId], ['agy', ['acp'], 'MIMI_ANTIGRAVITY_PATH', 'antigravity']);
  assert.match(adapter.loginHint, /agy acp --login/);
});

test('bedrock: a named AWS profile resolves from the shared credentials files', () => {
  const file = path.join(tmp, 'credentials');
  fs.writeFileSync(file, '[default]\naws_access_key_id = AKDEFAULT\naws_secret_access_key = secret-default\n\n[work]\naws_access_key_id = AKWORK\naws_secret_access_key = secret-work\naws_session_token = tok-work\n');
  const env = { AWS_SHARED_CREDENTIALS_FILE: file, AWS_CONFIG_FILE: path.join(tmp, 'no-config') } as NodeJS.ProcessEnv;
  assert.deepEqual(bedrockProfileCredentials('work', env), { accessKeyId: 'AKWORK', secretAccessKey: 'secret-work', sessionToken: 'tok-work' });
  assert.throws(() => bedrockProfileCredentials('missing', env), /no credentials/);
});

test('bedrock: an SSO profile says plainly that a named profile reads static credentials only', () => {
  const file = path.join(tmp, 'credentials-sso');
  fs.writeFileSync(
    file,
    '[sso]\nsso_start_url = https://example.awsapps.com/start\nsso_region = ap-northeast-1\nsso_account_id = 123456789012\nsso_role_name = Admin\n',
  );
  const env = { AWS_SHARED_CREDENTIALS_FILE: file, AWS_CONFIG_FILE: path.join(tmp, 'no-config') } as NodeJS.ProcessEnv;
  assert.throws(() => bedrockProfileCredentials('sso', env), /static credentials only/);
  assert.throws(() => bedrockProfileCredentials('sso', env), /SSO/);
});

/** GitHub, as far as the Copilot device flow goes: device code, polling, session exchange. */
function fakeGitHub() {
  let pending = 2;
  let exchanges = 0;
  let clock = Date.now();
  const seen: Array<{ url: string; auth?: string }> = [];
  const fetchFn = (async (input: string | URL | Request, init?: RequestInit) => {
    const url = String(input);
    seen.push({ url, auth: new Headers(init?.headers).get('authorization') ?? undefined });
    if (url === 'https://github.com/login/device/code') {
      const body = new URLSearchParams(String(init?.body ?? ''));
      assert.equal(body.get('client_id'), 'Iv1.b507a08c87ecfe98');
      return Response.json({ device_code: 'dc-1', user_code: '1234-ABCD', verification_uri: 'https://github.com/login/device', expires_in: 600, interval: 1 });
    }
    if (url === 'https://github.com/login/oauth/access_token') {
      const body = new URLSearchParams(String(init?.body ?? ''));
      assert.equal(body.get('device_code'), 'dc-1');
      if (pending > 0) {
        pending--;
        return Response.json({ error: 'authorization_pending' }, { status: 401 });
      }
      return Response.json({ access_token: 'gho_test' });
    }
    if (url === 'https://api.github.com/copilot_internal/v2/token') {
      assert.equal(new Headers(init?.headers).get('authorization'), 'Bearer gho_test');
      exchanges++;
      return Response.json({ token: `cop_${exchanges}`, expires_at: Math.floor((clock + 1800_000) / 1000) });
    }
    throw new Error(`unexpected ${url}`);
  }) as typeof fetch;
  return {
    fetchFn,
    seen,
    exchanges: () => exchanges,
    setClock: (ms: number) => {
      clock = ms;
    },
    now: () => clock,
  };
}

test('bedrock: AWS_PROFILE/AWS_REGION from the environment count as the credential setup', () => {
  const catalog = new ModelCatalog({
    'amazon-bedrock': {
      name: 'Amazon Bedrock',
      npm: '@ai-sdk/amazon-bedrock',
      env: ['AWS_ACCESS_KEY_ID', 'AWS_SECRET_ACCESS_KEY'],
      models: { 'bedrock-m1': { name: 'Bedrock M1' } },
    },
  });
  const fromEnv = new ProviderRegistry(catalog, {}, { AWS_PROFILE: 'work', AWS_REGION: 'eu-west-1' });
  assert.equal(fromEnv.hasCredentials('amazon-bedrock'), true, 'an env profile is a usable credential setup');
  const bare = new ProviderRegistry(catalog, {}, {});
  assert.equal(bare.hasCredentials('amazon-bedrock'), false, 'with neither profile nor stored provider it does not claim to be ready');
});

test('copilot plan: device flow polls, exchanges, refreshes near expiry, lists models and disconnects', async () => {
  const github = fakeGitHub();
  const file = path.join(tmp, 'copilot-plan.json');
  const plan = new CopilotPlan(file, { fetchFn: github.fetchFn, now: github.now, sleep: async () => {} });
  const flow = await plan.start();
  assert.deepEqual([flow.url, flow.deviceCode], ['https://github.com/login/device', '1234-ABCD']);
  await flow.done;
  assert.equal(plan.connected, true);
  assert.equal(await plan.accessToken(), 'cop_1');
  assert.equal(github.exchanges(), 1, 'a still-valid token is not exchanged again');
  assert.match(fs.readFileSync(file, 'utf8'), /gho_test/, 'tokens persist in the plan file');

  // Inside the refresh margin: one shared re-exchange for concurrent calls.
  github.setClock(github.now() + 1800_000);
  const [one, two] = await Promise.all([plan.accessToken(), plan.accessToken()]);
  assert.deepEqual([one, two], ['cop_2', 'cop_2']);
  assert.equal(github.exchanges(), 2);

  // Listing models goes through the signed fetch (global fetch is the transport there).
  const original = globalThis.fetch;
  let signed: { url: string; auth: string | null } | undefined;
  globalThis.fetch = (async (input: string | URL | Request, init?: RequestInit) => {
    signed = { url: String(input), auth: new Headers(init?.headers).get('authorization') };
    return Response.json({ data: [{ id: 'gpt-5-mini' }, { id: 'claude-sonnet-4.5' }] });
  }) as typeof fetch;
  try {
    const models = await plan.listModels();
    assert.deepEqual(models.map((model) => model.id), ['claude-sonnet-4.5', 'gpt-5-mini']);
  } finally {
    globalThis.fetch = original;
  }
  assert.deepEqual(signed, { url: 'https://api.githubcopilot.com/models', auth: 'Bearer cop_2' });

  // A fresh process picks the sign-in up; disconnect forgets it.
  const again = new CopilotPlan(file, { fetchFn: github.fetchFn, now: github.now, sleep: async () => {} });
  assert.equal(again.connected, true);
  again.disconnect();
  assert.equal(again.connected, false);
  await assert.rejects(again.accessToken(), /not connected/);
});

test('catalog: a model with limit 0 does not drop its whole provider, and 0 reads as the default limit', () => {
  const catalog = new ModelCatalog({
    openai: {
      name: 'OpenAI',
      npm: '@ai-sdk/openai',
      env: ['OPENAI_API_KEY'],
      models: {
        'gpt-image-2': { name: 'GPT Image 2', limit: { context: 0, output: 0 } },
        'gpt-x': { name: 'GPT X', limit: { context: 200_000, output: 32_000 } },
      },
    },
  });
  assert.ok(catalog.provider('openai'), 'the provider still parses when one model reports limit 0');
  const registry = new ProviderRegistry(catalog, {}, {});
  const image = registry.info({ provider: 'openai', model: 'gpt-image-2' });
  assert.equal(image.contextLimit, 128_000, '0 means unknown, so the default context limit applies');
  assert.equal(image.outputLimit, undefined, '0 means unknown output limit, not zero');
  assert.equal(registry.info({ provider: 'openai', model: 'gpt-x' }).contextLimit, 200_000, 'real limits are untouched');
});

test('curated: every API-key card resolves to an SDK that ships (bundled factory or a declared dependency)', () => {
  // The catalog npm each card id carries on models.dev (fixture — no network in tests).
  const catalogNpm: Record<string, string> = {
    anthropic: '@ai-sdk/anthropic',
    openai: '@ai-sdk/openai',
    google: '@ai-sdk/google',
    azure: '@ai-sdk/azure',
    'amazon-bedrock': '@ai-sdk/amazon-bedrock',
    xai: '@ai-sdk/xai',
    meta: '@ai-sdk/openai',
    zai: '@ai-sdk/openai-compatible',
    deepseek: '@ai-sdk/openai-compatible',
    nvidia: '@ai-sdk/openai-compatible',
    minimax: '@ai-sdk/anthropic',
    moonshotai: '@ai-sdk/openai-compatible',
    alibaba: '@ai-sdk/openai-compatible',
    cohere: '@ai-sdk/cohere',
    cerebras: '@ai-sdk/cerebras',
    chutes: '@ai-sdk/openai-compatible',
    digitalocean: '@ai-sdk/openai-compatible',
    'fireworks-ai': '@ai-sdk/openai-compatible',
    groq: '@ai-sdk/groq',
    huggingface: '@ai-sdk/openai-compatible',
    mistral: '@ai-sdk/mistral',
    'ollama-cloud': '@ai-sdk/openai-compatible',
    openrouter: '@openrouter/ai-sdk-provider',
    orcarouter: '@ai-sdk/openai-compatible',
    siliconflow: '@ai-sdk/openai-compatible',
    vultr: '@ai-sdk/openai-compatible',
    venice: 'venice-ai-sdk-provider',
    vercel: '@ai-sdk/gateway',
    opencode: '@ai-sdk/openai-compatible',
    xiaomi: '@ai-sdk/openai-compatible',
    togetherai: '@ai-sdk/togetherai',
    elevenlabs: '@ai-sdk/elevenlabs',
    typecast: 'mimi:typecast',
    'byteplus-speech': 'mimi:seed-tts-3',
  };
  const raw: Record<string, unknown> = {};
  for (const entry of CURATED_PROVIDERS.filter((candidate) => candidate.category === 'apikey')) {
    const npm = catalogNpm[entry.id];
    assert.ok(npm, `fixture catalog npm missing for curated card "${entry.id}" — add it when a card is added`);
    raw[entry.id] = { name: entry.name, npm, env: [`${entry.id.toUpperCase()}_API_KEY`], models: { m1: { name: 'M1', limit: { context: 128_000 } } } };
  }
  const corePackage = JSON.parse(fs.readFileSync(path.resolve(import.meta.dirname, '../../package.json'), 'utf8')) as { dependencies?: Record<string, string> };
  const declared = new Set(Object.keys(corePackage.dependencies ?? {}));
  const registry = new ProviderRegistry(new ModelCatalog(raw), {}, {});
  for (const entry of CURATED_PROVIDERS.filter((candidate) => candidate.category === 'apikey')) {
    const described = registry.describe(entry.id);
    const basePackage = described.npm.split('/').slice(0, described.npm.startsWith('@') ? 2 : 1).join('/');
    assert.ok(
      BUNDLED[described.npm] !== undefined || declared.has(basePackage),
      `"${entry.id}" resolves to "${described.npm}", which is neither bundled nor declared in packages/core/package.json`,
    );
  }
  // The OpenAI-compatible swaps also carry the vendor's fixed base URL, or the generic
  // client cannot be called at all (it refuses to start without one).
  for (const id of ['xai', 'groq', 'cerebras', 'mistral', 'openrouter', 'venice']) {
    const described = registry.describe(id);
    assert.equal(described.npm, '@ai-sdk/openai-compatible', id);
    assert.ok(described.api?.startsWith('https://'), `${id} needs a fixed base URL for the generic client`);
  }
  assert.equal(registry.describe('cohere').npm, '@ai-sdk/cohere', 'Cohere is not OpenAI-compatible: its own SDK ships as a dependency');
});

test('registry: request headers handed to the SDK are reported on the model info, with a stable gateway session', () => {
  const catalog = new ModelCatalog({
    'opencode-go': {
      name: 'OpenCode Go',
      npm: '@ai-sdk/openai-compatible',
      api: 'https://opencode.ai/inference/go/openai/v1',
      env: [],
      options: { headers: { 'x-custom': 'yes' } },
      models: { 'gpt-x': { name: 'GPT X' } },
    },
    plain: {
      name: 'Plain',
      npm: '@ai-sdk/openai-compatible',
      api: 'https://plain.example/v1',
      env: [],
      models: { 'gpt-x': { name: 'GPT X' } },
    },
  });
  const registry = new ProviderRegistry(catalog, {}, {});
  const first = registry.info({ provider: 'opencode-go', model: 'gpt-x' });
  const second = registry.info({ provider: 'opencode-go', model: 'gpt-x' });
  assert.equal(first.requestHeaders?.['x-custom'], 'yes', 'configured provider headers are handed to the SDK');
  assert.equal(first.requestHeaders?.['user-agent'], 'mimi/0.4.0');
  assert.equal(first.requestHeaders?.['x-opencode-session'], second.requestHeaders?.['x-opencode-session'], 'the same session the client sends, stable across calls');
  assert.equal(registry.info({ provider: 'plain', model: 'gpt-x' }).requestHeaders, undefined, 'a plain provider claims no headers it did not set');
});

test('registry: discovery headers carry the gateway identity (stable session) plus configured headers, and nothing for a plain provider', () => {
  const catalog = new ModelCatalog({
    'opencode-go': {
      name: 'OpenCode Go',
      npm: '@ai-sdk/openai-compatible',
      api: 'https://opencode.ai/inference/go/openai/v1',
      env: [],
      options: { headers: { 'x-custom': 'yes' } },
      models: { 'gpt-x': { name: 'GPT X' } },
    },
    plain: {
      name: 'Plain',
      npm: '@ai-sdk/openai-compatible',
      api: 'https://plain.example/v1',
      env: [],
      models: { 'gpt-x': { name: 'GPT X' } },
    },
  });
  const registry = new ProviderRegistry(catalog, {}, {});
  const first = registry.discoveryHeaders('opencode-go', 'https://opencode.ai/inference/go/openai/v1');
  const second = registry.discoveryHeaders('opencode-go', 'https://opencode.ai/inference/go/openai/v1');
  assert.equal(first['user-agent'], 'mimi/0.4.0', 'the same user-agent the SDK client sends');
  assert.ok(first['x-opencode-session'], 'the gateway session a listing needs, like a call does');
  assert.equal(first['x-opencode-session'], second['x-opencode-session'], 'stable across listings, like the client session');
  assert.equal(first['x-custom'], 'yes', 'configured provider headers ride along');
  assert.deepEqual(registry.discoveryHeaders('plain', 'https://plain.example/v1'), {}, 'a plain provider sends no invented headers');
});

test('copilot: an env token works through the plain provider path while the plan is not signed in', async () => {
  const catalog = new ModelCatalog({
    'github-copilot': {
      name: 'GitHub Copilot',
      npm: '@ai-sdk/openai-compatible',
      api: 'https://api.githubcopilot.com',
      env: ['COPILOT_GITHUB_TOKEN'],
      models: { 'gpt-x': { name: 'GPT X' } },
    },
  });
  const planWithCountingFetch = (connected: boolean) => {
    let accesses = 0;
    const stub = {
      connected,
      get authFetch() {
        accesses++;
        return (async () => {
          throw new Error('the plan signing fetch must not be used here');
        }) as typeof fetch;
      },
    };
    return { stub: stub as unknown as CopilotPlan, accesses: () => accesses };
  };

  // Not signed in, token in the environment: the plain path, no plan fetch consulted.
  const signedOut = planWithCountingFetch(false);
  const withToken = new ProviderRegistry(catalog, {}, { COPILOT_GITHUB_TOKEN: 'ghp_env' }, { copilotPlan: signedOut.stub });
  assert.equal(withToken.credentialFor('github-copilot'), 'ghp_env');
  assert.ok(await withToken.languageModel({ provider: 'github-copilot', model: 'gpt-x' }));
  assert.equal(signedOut.accesses(), 0, 'a disconnected plan is never consulted when a token exists');

  // Signed in and no explicit key anywhere: the plan branch (its signing fetch) is used.
  const signedIn = planWithCountingFetch(true);
  const planOnly = new ProviderRegistry(catalog, {}, {}, { copilotPlan: signedIn.stub });
  assert.ok(await planOnly.languageModel({ provider: 'github-copilot', model: 'gpt-x' }));
  assert.ok(signedIn.accesses() > 0, 'the signed-in plan supplies the signing fetch');

  // Signed in but an explicit token exists: the explicit key wins over the plan.
  const signedInWithToken = planWithCountingFetch(true);
  const explicit = new ProviderRegistry(catalog, {}, { COPILOT_GITHUB_TOKEN: 'ghp_env' }, { copilotPlan: signedInWithToken.stub });
  assert.ok(await explicit.languageModel({ provider: 'github-copilot', model: 'gpt-x' }));
  assert.equal(signedInWithToken.accesses(), 0, 'an explicit key beats the plan branch');
});
