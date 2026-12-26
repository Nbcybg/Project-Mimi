import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import type { ClientMessage, ServerMessage } from '@mimi/shared';
import { loadConfig } from '../config.ts';
import { openDb } from '../db/db.ts';
import { Compactor, type CompactorDeps } from '../memory/compactor.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { discoverModels } from '../providers/discovery.ts';
import { estimateCost, estimateCostDetailed } from '../providers/pricing.ts';
import { ProviderPriceCache } from '../providers/price-cache.ts';
import { parseModelRef, ProviderRegistry, userPricesFromUi } from '../providers/registry.ts';
import { parseSettings } from '../providers/settings.ts';
import { startServer } from '../server/server.ts';
import { UsageLogger } from '../usage/logger.ts';
import { costByDayAndAgent, formatCostTable, UNKNOWN_PRICE_NOTE } from '../usage/report.ts';
import { makeAgent } from './helpers.ts';
import { testCoreParts } from './core-helpers.ts';

// Recorded 2026-12-11 from the public /models endpoints (see the fixture's own note).
// No test in this file touches the network: `fetchFn` serves the recording.
const fixture = JSON.parse(
  fs.readFileSync(path.join(import.meta.dirname, 'fixtures/provider-models-2026-12-11.json'), 'utf8'),
) as {
  recordedAt: string;
  openrouter: unknown;
  opencodeGo: unknown;
  opencodeZen: unknown;
};
const serving = (body: unknown) =>
  (async () => Response.json(body)) as typeof fetch;
const near = (actual: number | null, expected: number) =>
  assert.ok(actual !== null && Math.abs(actual - expected) < 1e-9, `${actual} != ${expected}`);

test('fixture: recorded from the real /models endpoints on the stated date', () => {
  assert.equal(fixture.recordedAt, '2026-12-11T21:25:03Z');
});

test('discovery: OpenRouter dialect (per-token strings scaled to per-1M, cache fields, limits)', async () => {
  const models = await discoverModels({
    npm: '@ai-sdk/openai-compatible',
    baseURL: 'https://openrouter.example/api/v1',
    apiKey: undefined,
    fetchFn: serving(fixture.openrouter),
  });
  const mini = models.find((model) => model.id === 'openai/gpt-4o-mini')!;
  assert.deepEqual(mini.cost, { input: 0.15, output: 0.6, cache_read: 0.075 });
  assert.equal(mini.contextLimit, 128_000);
  assert.equal(mini.outputLimit, 16_384);
  assert.deepEqual(mini.limit, { context: 128_000, output: 16_384 });

  // No cache-read field upstream: cost stays partial (the registry bills cache at input rate).
  const chat = models.find((model) => model.id === 'deepseek/deepseek-chat')!;
  assert.deepEqual(chat.cost, { input: 0.32, output: 0.89 });

  // "-1 = variable" pricing is not a price: unknown, never zero.
  const auto = models.find((model) => model.id === 'openrouter/auto')!;
  assert.equal(auto.cost, undefined);
  assert.equal(estimateCost(null, { inputTokens: 1000, cachedTokens: 0, outputTokens: 1000 }), null);
});

test('discovery: OpenCode dialect (per-1M prices, limits, multipliers kept verbatim)', async () => {
  const models = await discoverModels({
    npm: '@ai-sdk/openai-compatible',
    baseURL: 'https://opencode.example/zen/go/v1',
    apiKey: undefined,
    fetchFn: serving(fixture.opencodeGo),
  });
  const deepseek = models.find((model) => model.id === 'deepseek-v4.1-flash')!;
  assert.equal(deepseek.cost?.input, 0.15);
  assert.equal(deepseek.cost?.output, 0.6);
  assert.equal(deepseek.cost?.cache_read, 0.003);
  assert.equal(deepseek.cost?.multipliers?.length, 1);
  assert.equal(deepseek.contextLimit, 1_000_000);
  assert.equal(deepseek.outputLimit, 384_000);

  const glm = models.find((model) => model.id === 'glm-5.3-flash')!;
  assert.deepEqual({ input: glm.cost?.input, output: glm.cost?.output, cache: glm.cost?.cache_read, ctx: glm.contextLimit }, {
    input: 0.15,
    output: 0.5,
    cache: 0.03,
    ctx: 1_000_000,
  });
  const mimo = models.find((model) => model.id === 'mimo-v2.6-flash')!;
  assert.deepEqual({ input: mimo.cost?.input, output: mimo.cost?.output, cache: mimo.cost?.cache_read }, {
    input: 0.14,
    output: 0.28,
    cache: 0.0028,
  });
});

test('discovery: models.dev dialect (cost.input per 1M) and no-fields means unknown', async () => {
  const body = {
    data: [
      { id: 'priced', cost: { input: 2, output: 3, cache_read: 0.5 }, limit: { context: 200_000, output: 8192 } },
      { id: 'unpriced', context_length: 32_000 },
    ],
  };
  const models = await discoverModels({
    npm: '@ai-sdk/openai-compatible',
    baseURL: 'https://example.test/v1',
    apiKey: 'k',
    fetchFn: serving(body),
  });
  assert.deepEqual(models.find((model) => model.id === 'priced')?.cost, { input: 2, output: 3, cache_read: 0.5 });
  assert.deepEqual(models.find((model) => model.id === 'priced')?.limit, { context: 200_000, output: 8192 });
  assert.equal(models.find((model) => model.id === 'unpriced')?.cost, undefined);
});

// 2026-12-07 is a Monday; 2026-12-05 is the Saturday before it.
const peak = { inputTokens: 1_000_000, cachedTokens: 0, outputTokens: 0 };
async function deepseekCost() {
  const models = await discoverModels({
    npm: '@ai-sdk/openai-compatible',
    baseURL: 'https://opencode.example/zen/go/v1',
    apiKey: undefined,
    fetchFn: serving(fixture.opencodeGo),
  });
  return models.find((model) => model.id === 'deepseek-v4.1-flash')!.cost!;
}

test('pricing: the fixture peak rule doubles deepseek only in its weekday windows (UTC)', async () => {
  const cost = await deepseekCost();
  const asCost = {
    input: cost.input,
    output: cost.output,
    cacheRead: cost.cache_read ?? cost.input,
    cacheWrite: cost.input,
    multipliers: cost.multipliers,
  };
  near(estimateCost(asCost, { ...peak, at: new Date('2026-12-07T02:00:00Z') }), 0.3, );
  near(estimateCost(asCost, { ...peak, at: new Date('2026-12-07T07:30:00Z') }), 0.3);
  near(estimateCost(asCost, { ...peak, at: new Date('2026-12-07T12:00:00Z') }), 0.15);
  near(estimateCost(asCost, { ...peak, at: new Date('2026-12-05T02:00:00Z') }), 0.15, );
  const detailed = estimateCostDetailed(asCost, { ...peak, at: new Date('2026-12-07T02:00:00Z') });
  assert.deepEqual({ unknown: detailed.unknown, uncertain: detailed.uncertain, multiplier: detailed.multiplier }, {
    unknown: false,
    uncertain: false,
    multiplier: 2,
  });
});

test('pricing: date and batch rules from the zen recording; unknown keys stay uncertain at base price', async () => {
  const models = await discoverModels({
    npm: '@ai-sdk/openai-compatible',
    baseURL: 'https://opencode.example/zen/v1',
    apiKey: undefined,
    fetchFn: serving(fixture.opencodeZen),
  });
  const asCost = (model: (typeof models)[number]) => ({
    input: model.cost!.input,
    output: model.cost!.output,
    cacheRead: model.cost!.cache_read ?? model.cost!.input,
    cacheWrite: model.cost!.input,
    multipliers: model.cost!.multipliers,
  });
  const argon = asCost(models.find((model) => model.id === 'gemini-4-argon')!);
  // Before 2026-12-01 the date rule halves it; on/after, only a batch call is halved.
  near(estimateCost(argon, { ...peak, at: new Date('2026-11-30T12:00:00Z') }), argon.input / 2);
  near(estimateCost(argon, { ...peak, at: new Date('2026-12-11T12:00:00Z') }), argon.input);
  near(estimateCost(argon, { ...peak, at: new Date('2026-12-11T12:00:00Z'), batch: true }), argon.input / 2);
  near(estimateCost(argon, { ...peak, at: new Date('2026-11-30T12:00:00Z'), batch: true }), argon.input / 4);

  // `service_tier` is outside the whitelist: base price, flagged uncertain, never guessed.
  const opus = asCost(models.find((model) => model.id === 'claude-opus-4-8')!);
  const normal = estimateCostDetailed(opus, { ...peak, at: new Date('2026-12-11T12:00:00Z') });
  near(normal.costUsd, opus.input);
  assert.equal(normal.uncertain, true);
  const batched = estimateCostDetailed(opus, { ...peak, at: new Date('2026-12-11T12:00:00Z'), batch: true });
  near(batched.costUsd, opus.input / 2, );
  assert.equal(batched.uncertain, true, 'the known batch rule still applies beside the unknown tier rule');
});

test('registry: price priority user > provider API > catalog, and provider limits reach contextLimit', async () => {
  const cost = await deepseekCost();
  const catalog = new ModelCatalog({
    lab: {
      name: 'Lab',
      npm: '@ai-sdk/openai-compatible',
      api: 'https://lab.example/v1',
      env: ['LAB_KEY'],
      models: {
        'deepseek-v4.1-flash': { name: 'Catalog copy', limit: { context: 128_000 }, cost: { input: 9, output: 9, cache_read: 9 } },
        'catalog-only': { name: 'Catalog only', cost: { input: 1, output: 2 } },
        'priceless': { name: 'No price anywhere' },
      },
    },
  });
  let userPrices = {};
  const registry = new ProviderRegistry(catalog, {}, { LAB_KEY: 'k' }, {
    userPrices: () => userPrices,
    providerPricing: () => ({
      lab: {
        'deepseek-v4.1-flash': {
          cost: { input: cost.input, output: cost.output, cache_read: cost.cache_read, multipliers: cost.multipliers },
          limit: { context: 1_000_000, output: 384_000 },
        },
      },
    }),
  });

  const fromProvider = registry.info(parseModelRef('lab/deepseek-v4.1-flash'));
  assert.equal(fromProvider.costSource, 'provider');
  assert.deepEqual({ input: fromProvider.cost?.input, output: fromProvider.cost?.output, cache: fromProvider.cost?.cacheRead }, {
    input: 0.15,
    output: 0.6,
    cache: 0.003,
  });
  assert.equal(fromProvider.cost?.multipliers?.length, 1);
  assert.equal(fromProvider.contextLimit, 1_000_000, 'provider limit, not the catalog/hand-typed 128k');
  assert.equal(fromProvider.outputLimit, 384_000);

  userPrices = userPricesFromUi({ 'mimi.modelPrice.lab/deepseek-v4.1-flash': JSON.stringify({ input: 3, output: 4 }) });
  const fromUser = registry.info(parseModelRef('lab/deepseek-v4.1-flash'));
  assert.equal(fromUser.costSource, 'user');
  assert.deepEqual({ input: fromUser.cost?.input, output: fromUser.cost?.output, cache: fromUser.cost?.cacheRead }, {
    input: 3,
    output: 4,
    cache: 3,
  });

  const catalogOnly = registry.info(parseModelRef('lab/catalog-only'));
  assert.equal(catalogOnly.costSource, 'catalog');
  assert.equal(catalogOnly.cost?.input, 1);

  const priceless = registry.info(parseModelRef('lab/priceless'));
  assert.equal(priceless.cost, null);
  assert.equal(priceless.costSource, undefined);
});

test('cache: records to the user-data file, goes stale by TTL, and a failed refresh keeps the old copy', async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-prices-'));
  try {
    const file = path.join(dir, 'data/provider-pricing.json');
    let now = Date.parse('2026-12-11T00:00:00Z');
    const cache = new ProviderPriceCache(file, { now: () => now, ttlMs: 12 * 3_600_000 });
    const discovered = await discoverModels({
      npm: '@ai-sdk/openai-compatible',
      baseURL: 'https://opencode.example/zen/go/v1',
      apiKey: undefined,
      fetchFn: serving(fixture.opencodeGo),
    });
    cache.record('lab', discovered);
    assert.ok(fs.existsSync(file));
    assert.equal(cache.get('lab', 'deepseek-v4.1-flash')?.cost?.cache_read, 0.003);
    assert.equal(cache.isStale('lab'), false);
    now += 13 * 3_600_000;
    assert.equal(cache.isStale('lab'), true, 'past the 6-24h refresh window');

    const failed = await cache.refresh('lab', async () => {
      throw new Error('provider unreachable');
    });
    assert.deepEqual({ ok: failed.ok, stale: failed.stale }, { ok: false, stale: true });
    assert.equal(cache.get('lab', 'deepseek-v4.1-flash')?.cost?.input, 0.15, 'the cached copy survived the failed refresh');

    const refreshed = await cache.refresh('lab', async () => discovered);
    assert.equal(refreshed.ok, true);
    assert.equal(cache.isStale('lab', now), false);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('usage: an unpriced call is recorded unknown (not $0), reports say so, and web-role calls use the same prices', async () => {
  const db = openDb(':memory:');
  const logger = new UsageLogger(db);
  const cost = await deepseekCost();
  const priced = {
    ref: { provider: 'lab' as const, model: 'deepseek-v4.1-flash' },
    name: 'DeepSeek',
    npm: '@ai-sdk/openai-compatible',
    baseURL: undefined,
    contextLimit: 1_000_000,
    outputLimit: undefined,
    cost: {
      input: cost.input,
      output: cost.output,
      cacheRead: cost.cache_read ?? cost.input,
      cacheWrite: cost.input,
      multipliers: cost.multipliers,
    },
    costSource: 'provider' as const,
    imageInput: false,
    toolCall: true,
    textOutput: true,
    options: {},
  };
  const unpriced = { ...priced, ref: { provider: 'lab' as const, model: 'mystery' }, cost: null, costSource: undefined };

  // The web digest role (WP5 5c) bills through the same logger with kind 'web'.
  const webPeak = logger.logCall({
    runId: null,
    traceId: 't',
    agent: 'mimi',
    kind: 'web',
    model: priced,
    inputTokens: 1_000_000,
    cachedTokens: 0,
    outputTokens: 0,
    durationMs: 1,
    at: new Date('2026-12-07T02:00:00Z'),
  });
  near(webPeak.costUsd, 0.3);
  const unknown = logger.logCall({
    runId: null,
    traceId: 't',
    agent: 'mimi',
    kind: 'chat',
    model: unpriced,
    inputTokens: 1000,
    cachedTokens: 0,
    outputTokens: 1000,
    durationMs: 1,
  });
  assert.equal(unknown.costUnknown, true);

  const row = db.prepare('SELECT capability, cost_usd, cost_unknown FROM usage_log ORDER BY id DESC LIMIT 1').get() as {
    capability: string;
    cost_usd: number;
    cost_unknown: number;
  };
  assert.deepEqual(row, { capability: 'chat', cost_usd: 0, cost_unknown: 1 });

  const detailed = logger.spentSinceDetailed('1970-01-01T00:00:00Z');
  assert.deepEqual({ total: detailed.total, unknownCalls: detailed.unknownCalls, incomplete: detailed.incomplete }, {
    total: 0.3,
    unknownCalls: 1,
    incomplete: true,
  });

  const byDay = costByDayAndAgent(db, '+00:00', 3650);
  assert.equal(byDay.find((entry) => entry.agent === 'mimi')?.unknownCalls, 1);
  const table = formatCostTable(byDay);
  assert.ok(table.includes(UNKNOWN_PRICE_NOTE), table);
  assert.match(table, /total: \$0\.3000\*/);
});

test('compaction: the provider limit drives the window (0.65 threshold), context_cap still caps it', async () => {
  const dead = () => {
    throw new Error('not used');
  };
  const models = {
    resolve: () => parseModelRef('lab/deepseek-v4.1-flash'),
    info: (ref: ReturnType<typeof parseModelRef>) => ({
      ref,
      name: 'DeepSeek',
      npm: '',
      baseURL: undefined,
      contextLimit: 1_000_000,
      outputLimit: undefined,
      cost: null,
      imageInput: false,
      toolCall: false,
      textOutput: true,
      options: {},
    }),
    languageModel: dead,
  };
  const agent = makeAgent({ tools: [] });
  const uncapped = new Compactor({
    models,
    settings: { auto: true, threshold: 0.65, keep_recent: 0.25, summary_budget: 0.15 },
  } as unknown as CompactorDeps);
  assert.equal(uncapped.contextWindow(agent), 1_000_000, 'no more compacting at a hand-typed 128k');
  const capped = new Compactor({
    models,
    settings: { auto: true, threshold: 0.65, keep_recent: 0.25, summary_budget: 0.15, context_cap: 128_000 },
  } as unknown as CompactorDeps);
  assert.equal(capped.contextWindow(agent), 128_000, 'the user cap still wins when set');
});

/** The repo root, from `packages/core/src/test/`. */
const REPO_ROOT = path.resolve(import.meta.dirname, '../../../..');

test('example config: neutral defaults, no owner provider/gateway/model/price, and a fresh root falls back to it', () => {
  const raw = fs.readFileSync(path.join(REPO_ROOT, 'mimi.example.json'), 'utf8');
  const parsed = parseSettings(JSON.parse(raw) as unknown, {});
  assert.equal(parsed.model, 'example/example', 'placeholder only: the wizard makes the real choice');
  assert.deepEqual(parsed.provider, {});
  assert.equal(parsed.compaction.context_cap, undefined, 'no hand-typed context cap from any one machine');
  for (const owner of ['opencode', 'zen/go', 'deepseek-v4.1-flash', 'glm-5.3-flash', 'mimo-v2.6-flash', 'OPENCODE_API_KEY']) {
    assert.ok(!raw.includes(owner), `example config must not mention ${owner}`);
  }

  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-example-'));
  try {
    fs.copyFileSync(path.join(REPO_ROOT, 'mimi.example.json'), path.join(dir, 'mimi.example.json'));
    const config = loadConfig({ MIMI_ROOT: dir, MIMI_DB: ':memory:' });
    assert.equal(config.settingsPath, path.join(dir, 'mimi.example.json'));
    assert.equal(loadConfig({ MIMI_ROOT: dir, MIMI_DB: ':memory:', MIMI_CONFIG: 'personal.json' }).settingsPath, path.join(dir, 'personal.json'));
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('pack simulation: a core/ tree built from the example config carries no owner provider, gateway, model or price', () => {
  const stage = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-pack-'));
  try {
    const core = path.join(stage, 'core');
    fs.mkdirSync(path.join(core, 'packages'), { recursive: true });
    // The same file selection scripts/pack-core.mjs uses (tests/fixtures stay out).
    const skip = new Set(['node_modules', 'test', 'tests', '__tests__', 'fixtures', 'e2e']);
    for (const name of ['core', 'shared', 'pc-agent']) {
      fs.cpSync(path.join(REPO_ROOT, 'packages', name), path.join(core, 'packages', name), {
        recursive: true,
        filter: (source) => {
          const base = path.basename(source);
          return !skip.has(base) && !base.startsWith('._') && !/\.(test|spec)\.[cm]?[jt]s$/.test(base);
        },
      });
    }
    const manifest = JSON.parse(fs.readFileSync(path.join(REPO_ROOT, 'package.json'), 'utf8')) as Record<string, unknown>;
    manifest.workspaces = ['packages/core', 'packages/shared', 'packages/pc-agent'];
    delete manifest.devDependencies;
    fs.writeFileSync(path.join(core, 'package.json'), JSON.stringify(manifest, null, 2));
    // The final pack step (pending the owner's confirmation) ships the example as the config.
    fs.copyFileSync(path.join(REPO_ROOT, 'mimi.example.json'), path.join(core, 'mimi.json'));

    // The owner's own gateway, models and config names. (Generic provider support in the
    // code — e.g. a runtime adapter naming its env var — is not any one customer's choice.)
    const ownerTokens = [
      'opencode.ai/zen/go/v1',
      'zen/go/v1',
      'deepseek-v4.1-flash',
      'glm-5.3-flash',
      'mimo-v2.6-flash',
      'OpenCode Zen Gateway',
    ];
    const offenders: string[] = [];
    const walk = (dir: string) => {
      for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
        const file = path.join(dir, entry.name);
        if (entry.isDirectory()) walk(file);
        else {
          const text = fs.readFileSync(file, 'utf8');
          for (const token of ownerTokens) if (text.includes(token)) offenders.push(`${path.relative(stage, file)}: ${token}`);
        }
      }
    };
    walk(core);
    assert.deepEqual(offenders, []);
  } finally {
    fs.rmSync(stage, { recursive: true, force: true });
  }
});

/** Minimal stand-in provider serving the recorded OpenCode listing at `/v1/models`. */
async function fixtureProvider() {
  const server = http.createServer((request, response) => {
    if (request.url === '/v1/models') {
      response.writeHead(200, { 'content-type': 'application/json' }).end(JSON.stringify(fixture.opencodeGo));
    } else {
      response.writeHead(404).end();
    }
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  return {
    url: `http://127.0.0.1:${(server.address() as AddressInfo).port}/v1`,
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
    for (;;) {
      const found = inbox.slice(from).find((message) => message.type === type) as Extract<ServerMessage, { type: T }> | undefined;
      if (found) return found;
      if (Date.now() > deadline) throw new Error(`timed out waiting for ${type}`);
      await new Promise<void>((resolve) => {
        wake = resolve;
        setTimeout(resolve, 100);
      });
    }
  };
  return { send, waitFor, inbox, close: () => socket.close() };
}

test('wizard path on the example config: connect a provider and choose a model without editing any file', async () => {
  const provider = await fixtureProvider();
  const parts = testCoreParts();
  const example = parseSettings(JSON.parse(fs.readFileSync(path.join(REPO_ROOT, 'mimi.example.json'), 'utf8')) as unknown, {});
  const server = await startServer(
    { ...parts.config, token: 'app-token', host: '127.0.0.1', port: 0 },
    { settings: example, catalog: new ModelCatalog(), models: parts.coreOptions.models },
  );
  const client = await wsClient(`ws://127.0.0.1:${server.port}/ws`, 'app-token');
  try {
    let from = client.inbox.length;
    await client.send({ type: 'settings-get' });
    const before = (await client.waitFor('settings', from)).settings;
    assert.deepEqual(before.providers, [], 'a fresh install has no provider chosen');
    assert.equal(before.defaults.model, '', 'nor a model: the placeholder must not look like a choice');

    from = client.inbox.length;
    await client.send({ type: 'provider-connect', id: 'lab', name: 'Lab', baseURL: provider.url, apiKey: 'sk-test' });
    const connected = (await client.waitFor('settings', from)).settings;
    const deepseek = connected.models.find((model) => model.ref === 'lab/deepseek-v4.1-flash')!;
    assert.ok(deepseek, 'the provider listing became the model choices');
    assert.equal(connected.defaults.model, '', 'connecting chooses no model: the wizard still asks for one');
    assert.equal(deepseek.costSource, 'provider');
    assert.equal(deepseek.cost?.input, 0.15);
    assert.equal(deepseek.contextLimit, 1_000_000);
    assert.ok(fs.existsSync(parts.config.providerPricingPath), 'prices cached in user data, not in any shipped file');

    // The wizard's model choice, then a price of the user's own on top of it.
    from = client.inbox.length;
    await client.send({ type: 'settings-save', defaults: { model: 'lab/deepseek-v4.1-flash' } });
    await client.waitFor('settings', from);
    await client.send({ type: 'ui-set', values: { 'mimi.modelPrice.lab/deepseek-v4.1-flash': JSON.stringify({ input: 3, output: 4 }) } });
    from = client.inbox.length;
    await client.send({ type: 'settings-get' });
    const after = (await client.waitFor('settings', from)).settings;
    const own = after.models.find((model) => model.ref === 'lab/deepseek-v4.1-flash')!;
    assert.equal(own.costSource, 'user');
    assert.equal(own.cost?.input, 3);
    assert.equal(after.defaults.model, 'lab/deepseek-v4.1-flash');
  } finally {
    client.close();
    await server.close();
    await provider.close();
    fs.rmSync(parts.root, { recursive: true, force: true });
  }
});
