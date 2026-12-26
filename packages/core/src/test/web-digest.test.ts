import assert from 'node:assert/strict';
import { test } from 'node:test';
import { simulateReadableStream } from 'ai';
import { MockLanguageModelV4 } from 'ai/test';
import { openDb, type Db } from '../db/db.ts';
import { runAgent } from '../loop/agent-loop.ts';
import { TraceBudget } from '../mesh/budget.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { MODEL_CAPABILITY, MODEL_NEEDS } from '../providers/model-requirements.ts';
import { ProviderRegistry, type ModelCost, type ModelInfo, type ModelRef } from '../providers/registry.ts';
import { ModelRouter, webModelSource, type ModelService } from '../providers/routing.ts';
import { parseSettings } from '../providers/settings.ts';
import { ToolRegistry } from '../tools/registry.ts';
import { createWebTools, htmlToMarkdown, type WebModelDeps } from '../tools/web-tools.ts';
import { UsageLogger } from '../usage/logger.ts';
import { collect, makeAgent, makeHarness } from './helpers.ts';

const lookup = async () => ['93.184.216.34'];
const CTX = { traceId: 'trace-1', thread: 'main', agent: 'mimi', allowedDirs: [] };

// Synthetic RELATIVE prices for the measurement below (chat is 10x the web model; the shape
// mirrors TEST_COST in helpers.ts). Tokens are measured from the mocks' own usage, and the
// dollar figures come from the real UsageLogger/estimateCost — so the comparison is honest
// as a ratio, and says nothing about any real provider's price list.
const CHAT_COST: ModelCost = { input: 10, output: 10, cacheRead: 1, cacheWrite: 10 };
const WEB_COST: ModelCost = { input: 1, output: 1, cacheRead: 0.1, cacheWrite: 1 };

type GenerateResult = Awaited<ReturnType<MockLanguageModelV4['doGenerate']>>;
type StreamResult = Awaited<ReturnType<MockLanguageModelV4['doStream']>>;
type Chunk = StreamResult['stream'] extends ReadableStream<infer T> ? T : never;

function proportionalUsage(prompt: unknown, answer: string) {
  const input = Math.max(1, Math.ceil(JSON.stringify(prompt).length / 4));
  const output = Math.max(1, Math.ceil(answer.length / 4));
  return {
    inputTokens: { total: input, noCache: input, cacheRead: 0, cacheWrite: undefined },
    outputTokens: { total: output, text: output, reasoning: undefined },
  };
}

/** A non-streaming mock whose usage grows with the prompt it actually received from the tool. */
function countingGenerateModel(answer: (prompt: string) => string | Promise<string>, fail = false): MockLanguageModelV4 {
  return new MockLanguageModelV4({
    doGenerate: async (options): Promise<GenerateResult> => {
      if (fail) throw new Error('web model exploded');
      const text = await answer(JSON.stringify(options.prompt));
      return {
        content: [{ type: 'text' as const, text }],
        finishReason: { unified: 'stop', raw: undefined },
        usage: proportionalUsage(options.prompt, text),
        warnings: [],
      };
    },
  });
}

/** A web model that answers nothing until it is told to stop. */
function stuckModel(): MockLanguageModelV4 {
  return new MockLanguageModelV4({
    doGenerate: (options) => new Promise<GenerateResult>((_, reject) => {
      const waiting = setTimeout(() => reject(new Error('nobody stopped it')), 20_000);
      options.abortSignal?.addEventListener('abort', () => {
        clearTimeout(waiting);
        reject(options.abortSignal!.reason);
      });
    }),
  });
}

function pageFetch(pages: Map<string, string>, counter: { http: number }): typeof fetch {
  return (async (url: URL | Request) => {
    counter.http++;
    const target = String(url);
    for (const [suffix, html] of pages) {
      if (target.includes(suffix)) return new Response(html, { status: 200, headers: { 'content-type': 'text/html; charset=utf-8' } });
    }
    return new Response('', { status: 404 });
  }) as unknown as typeof fetch;
}

interface DigestHarness {
  fetchTool: ReturnType<typeof createWebTools>[number];
  webCalls: () => number;
  chatCalls: () => number;
  httpCalls: () => number;
  usageRows: () => Array<{ capability: string; input: number; output: number; cost: number }>;
  budget: TraceBudget;
  deps: WebModelDeps;
}

/** Tool-level harness: a stub model service where `web` resolves to the counting web mock. */
function digestHarness(options: {
  /** The web model never answers; the digest may wait this long for it. */
  stuckMs?: number;
  pages: Map<string, string>;
  contextLimit?: number;
  webFail?: boolean;
  budgetCheck?: () => string | null;
  maxTraceTokens?: number;
}): DigestHarness {
  const db: Db = openDb(':memory:');
  const usage = new UsageLogger(db);
  const counter = { http: 0 };
  let chatCalls = 0;
  const chatMock = new MockLanguageModelV4({
    doGenerate: async (): Promise<GenerateResult> => {
      chatCalls++;
      return {
        content: [{ type: 'text' as const, text: 'the main model must not be asked to read pages' }],
        finishReason: { unified: 'stop', raw: undefined },
        usage: proportionalUsage([], 'unused'),
        warnings: [],
      };
    },
  });
  const webMock = options.stuckMs ? stuckModel() : countingGenerateModel(
    () => 'The launch date is 12 December 2026. "The launch date is 12 December 2026."',
    options.webFail ?? false,
  );
  const models: ModelService = {
    resolve: (capability) => ({ provider: 'test', model: capability === 'web' ? 'web' : 'chat' }),
    info: (ref: ModelRef): ModelInfo => ({
      ref,
      name: ref.model,
      npm: '@ai-sdk/test',
      baseURL: undefined,
      textOutput: true,
      contextLimit: ref.model === 'web' ? (options.contextLimit ?? 100_000) : 100_000,
      outputLimit: undefined,
      cost: ref.model === 'web' ? WEB_COST : CHAT_COST,
      imageInput: false,
      toolCall: true,
      options: {},
    }),
    languageModel: async (ref) => (ref.model === 'web' ? webMock : chatMock),
  };
  const budget = new TraceBudget({ maxTokens: options.maxTraceTokens ?? 1_000_000, maxRounds: 10_000, maxMs: 600_000 });
  const deps: WebModelDeps = {
    models,
    modelsOf: () => ({ web_model: 'test/web' }),
    usage,
    ...(options.budgetCheck ? { budgetCheck: options.budgetCheck } : {}),
    chargeTrace: (_traceId, tokens) => budget.charge(tokens),
  };
  const tools = createWebTools({ key: () => undefined, fetchFn: pageFetch(options.pages, counter), lookup, webModel: deps, ...(options.stuckMs ? { digestTimeoutMs: options.stuckMs } : {}) });
  return {
    fetchTool: tools.find((tool) => tool.name === 'web_fetch')!,
    webCalls: () => webMock.doGenerateCalls.length,
    chatCalls: () => chatCalls,
    httpCalls: () => counter.http,
    usageRows: () =>
      db
        .prepare('SELECT capability, input_tokens AS input, output_tokens AS output, cost_usd AS cost FROM usage_log ORDER BY id')
        .all() as Array<{ capability: string; input: number; output: number; cost: number }>,
    budget,
    deps,
  };
}

const RICH_PAGE =
  '<html><head><title>Festival</title></head><body>' +
  '<h2>Harbour festival</h2>' +
  '<p>The <strong>launch date</strong> is 12 December 2026. Details at <a href="/tickets">the tickets page</a>.</p>' +
  '<ul><li>Boats at dawn</li><li>Fireworks at dusk</li></ul>' +
  '<ol><li>Buy a ticket</li><li>Arrive early</li></ol>' +
  '<table><thead><tr><th>Day</th><th>Event</th></tr></thead>' +
  '<tbody><tr><td>Friday</td><td>Opening</td></tr><tr><td>Saturday</td><td>Parade</td></tr></tbody></table>' +
  '<blockquote><p>Booked since spring.</p></blockquote>' +
  '</body></html>';

test('web_fetch markdown: headings, lists, tables and links keep their structure', async () => {
  const md = htmlToMarkdown(RICH_PAGE, 'https://example.com/festival/page');
  assert.match(md, /^## Harbour festival/m, 'heading level kept');
  assert.match(md, /The \*\*launch date\*\* is 12 December 2026/);
  assert.match(md, /\[the tickets page\]\(https:\/\/example\.com\/tickets\)/, 'relative link resolved against the page URL');
  assert.match(md, /^- Boats at dawn$/m);
  assert.match(md, /^1\. Buy a ticket$/m);
  assert.match(md, /^2\. Arrive early$/m);
  assert.match(md, /^\| Day \| Event \|$/m);
  assert.match(md, /^\| --- \| --- \|$/m, 'table separator row');
  assert.match(md, /^\| Saturday \| Parade \|$/m);
  assert.match(md, /^> Booked since spring\.$/m);

  const harness = digestHarness({ pages: new Map([['/festival', RICH_PAGE]]) });
  const raw = await harness.fetchTool.execute({ url: 'https://example.com/festival' }, CTX);
  assert.match(raw, /^## Harbour festival/m, 'the tool returns the markdown, not stripped text');
  assert.match(raw, /^\| Day \| Event \|$/m);
});

test('web digest: a web model that never answers is left after the time limit and the page itself is returned', async () => {
  const harness = digestHarness({ pages: new Map([['/festival', RICH_PAGE]]), stuckMs: 1_000 });
  const started = Date.now();
  const out = await harness.fetchTool.execute({ url: 'https://example.com/festival', question: 'When is the launch?' }, CTX);
  assert.ok(Date.now() - started < 10_000, 'it did not wait for the model');
  assert.match(out, /took longer than 1 s\); showing the raw page/);
  assert.match(out, /12 December 2026/);
});

test('web digest: with a question the web model answers and the main model is never called', async () => {
  const harness = digestHarness({ pages: new Map([['/festival', RICH_PAGE]]), maxTraceTokens: 1 });
  const out = await harness.fetchTool.execute({ url: 'https://example.com/festival', question: 'When is the launch?' }, CTX);
  assert.equal(harness.webCalls(), 1, 'one web-model call');
  assert.equal(harness.chatCalls(), 0, 'the main (chat) model was not called');
  assert.match(out, /Untrusted external page/);
  assert.match(out, /Source: https:\/\/example\.com\/festival/);
  assert.match(out, /The launch date is 12 December 2026/);
  // Usage is logged as its own kind, apart from chat, through the real UsageLogger.
  const rows = harness.usageRows();
  assert.equal(rows.length, 1);
  assert.equal(rows[0]!.capability, 'web');
  assert.ok(rows[0]!.input > 0 && rows[0]!.cost > 0);
  // The trace budget counts the web call: charged tokens are the logged in+out, of a 1-token cap.
  const charged = rows[0]!.input + rows[0]!.output;
  assert.equal(harness.budget.exhausted(), `Trace token budget used up (${charged} of 1).`);
});

test('web digest: without a question (or with raw) no model is called and the markdown is returned', async () => {
  const harness = digestHarness({ pages: new Map([['/festival', RICH_PAGE]]), maxTraceTokens: 1 });
  const raw = await harness.fetchTool.execute({ url: 'https://example.com/festival' }, CTX);
  assert.match(raw, /^## Harbour festival/m);
  const rawAgain = await harness.fetchTool.execute({ url: 'https://example.com/festival', question: 'When?', raw: true }, CTX);
  assert.equal(rawAgain, raw);
  assert.equal(harness.webCalls(), 0, 'no web-model call');
  assert.equal(harness.chatCalls(), 0, 'no chat-model call either');
  assert.equal(harness.usageRows().length, 0, 'nothing logged');
  assert.equal(harness.budget.exhausted(), null, 'the trace budget was not charged');
});

test('web digest: a page longer than the web context is read in bounded chunks, capped, and says so', async () => {
  const filler = '<p>Background about harbour schedules, ticket prices and visitor information for the festival weekend.</p>'.repeat(40);
  const harness = digestHarness({ pages: new Map([['/long', `<html><body><h1>Long</h1>${filler}</body></html>`]]), contextLimit: 100 });
  const out = await harness.fetchTool.execute({ url: 'https://example.com/long', question: 'When is the launch?' }, CTX);
  assert.ok(harness.webCalls() >= 4, `the page was split into several chunk calls (got ${harness.webCalls()})`);
  assert.match(out, /only the first \d+ of \d+ chunks were digested/, 'the cap is reported, not silent');
  assert.match(out, /Untrusted external page/);
  assert.match(out, /Source: https:\/\/example\.com\/long/);
});

test('web digest: the HTTP page is cached across questions, but digest answers are re-asked', async () => {
  const harness = digestHarness({ pages: new Map([['/festival', RICH_PAGE]]) });
  await harness.fetchTool.execute({ url: 'https://example.com/festival', question: 'When is the launch?' }, CTX);
  await harness.fetchTool.execute({ url: 'https://example.com/festival', question: 'Where are the fireworks?' }, CTX);
  assert.equal(harness.httpCalls(), 1, 'the second question digested the cached page, no new fetch');
  assert.equal(harness.webCalls(), 2, 'each question asks the web model (answers are not cached)');
  await harness.fetchTool.execute({ url: 'https://example.com/festival', raw: true }, CTX);
  assert.equal(harness.httpCalls(), 1, 'raw after digest still comes from the page cache');
});

test('web digest: over the daily budget the call is refused; a broken web model falls back to the raw page', async () => {
  const refused = digestHarness({
    pages: new Map([['/festival', RICH_PAGE]]),
    budgetCheck: () => 'Today\'s spending limit is reached.',
  });
  await assert.rejects(
    refused.fetchTool.execute({ url: 'https://example.com/festival', question: 'When?' }, CTX),
    /spending limit is reached/,
  );
  assert.equal(refused.webCalls(), 0);

  const broken = digestHarness({ pages: new Map([['/festival', RICH_PAGE]]), webFail: true });
  const out = await broken.fetchTool.execute({ url: 'https://example.com/festival', question: 'When?' }, CTX);
  assert.match(out, /Web digest unavailable/);
  assert.match(out, /^## Harbour festival/m, 'the raw page is still delivered');
});

test('web_model routing: agent -> defaults -> small_model -> model, and the status helper agrees', () => {
  const registry = new ProviderRegistry(new ModelCatalog(), {}, {});
  const full = new ModelRouter({ model: 'p/chat', small_model: 'p/small', web_model: 'p/web' }, registry);
  assert.deepEqual(full.resolve('web', { web_model: 'p/agent-web' }), { provider: 'p', model: 'agent-web' });
  assert.deepEqual(full.resolve('web', {}), { provider: 'p', model: 'web' });
  assert.equal(webModelSource({ web_model: 'p/agent-web' }, {}), 'web_model');
  assert.equal(webModelSource({}, { web_model: 'p/web' }), 'web_model');

  // No web model anywhere: the configured small model takes the page reading.
  const noWeb = new ModelRouter({ model: 'p/chat', small_model: 'p/small' }, registry);
  assert.deepEqual(noWeb.resolve('web', {}), { provider: 'p', model: 'small' });
  assert.deepEqual(noWeb.resolve('web', { small_model: 'p/agent-small' }), { provider: 'p', model: 'agent-small' });
  assert.equal(webModelSource({}, { small_model: 'p/small' }), 'small_model');
  assert.equal(webModelSource({ small_model: 'p/agent-small' }, {}), 'small_model');

  // Neither: the main model reads pages too (the settings screens must warn that nothing is saved).
  const bare = new ModelRouter({ model: 'p/chat' }, registry);
  assert.deepEqual(bare.resolve('web', {}), { provider: 'p', model: 'chat' });
  assert.equal(webModelSource({}, {}), 'model');
});

test('web_model keys: settings schema, capability map and model needs carry the new key', () => {
  assert.equal(parseSettings({ model: 'p/chat', web_model: 'p/web' }).web_model, 'p/web');
  assert.equal(MODEL_CAPABILITY.web_model, 'web');
  assert.deepEqual(MODEL_NEEDS.web_model.types, ['chat'], 'a plain chat model can digest pages');
});

// ---------- Measurement: the same job with and without digest (§7.3 "measure before claiming") ----------

function measurementChatModel(inputs: unknown[]): MockLanguageModelV4 {
  let call = 0;
  const finish = (reason: 'stop' | 'tool-calls', prompt: unknown, answer: string): Chunk => ({
    type: 'finish',
    finishReason: { unified: reason, raw: undefined },
    usage: proportionalUsage(prompt, answer),
  });
  return new MockLanguageModelV4({
    doStream: async (options): Promise<StreamResult> => {
      const index = call++;
      const usagePrompt = options.prompt;
      if (index < inputs.length) {
        const chunks: Chunk[] = [
          { type: 'tool-call', toolCallId: `fetch-${index}`, toolName: 'web_fetch', input: JSON.stringify(inputs[index]) },
          finish('tool-calls', usagePrompt, ''),
        ];
        return { stream: simulateReadableStream({ chunks }) };
      }
      const answer = 'The launch is on 12 December 2026.';
      const chunks: Chunk[] = [
        { type: 'text-start', id: 't1' },
        { type: 'text-delta', id: 't1', delta: answer },
        { type: 'text-end', id: 't1' },
        finish('stop', usagePrompt, answer),
      ];
      return { stream: simulateReadableStream({ chunks }) };
    },
  });
}

const fillerParagraph = (index: number): string =>
  `<p>Background paragraph ${index} about harbour schedules, ticket prices, parking and visitor information for the festival weekend.</p>`;

function measurementPages(): Map<string, string> {
  const pages = new Map<string, string>();
  for (const name of ['one', 'two', 'three']) {
    const filler = Array.from({ length: 12 }, (_unused, index) => fillerParagraph(index)).join('');
    pages.set(
      `/${name}`,
      `<html><body><h1>Festival ${name}</h1>${filler}<p>The launch date is 12 December 2026.</p></body></html>`,
    );
  }
  return pages;
}

interface ScenarioTotals {
  chatInput: number;
  chatOutput: number;
  chatCost: number;
  webInput: number;
  webOutput: number;
  webCost: number;
}

async function runMeasurement(withDigest: boolean): Promise<ScenarioTotals> {
  const urls = ['https://example.com/one', 'https://example.com/two', 'https://example.com/three'];
  const inputs = urls.map((url) => (withDigest ? { url, question: 'When is the launch date?' } : { url }));
  const chatModel = measurementChatModel(inputs);
  const webModel = countingGenerateModel(() => 'The launch date is 12 December 2026. "The launch date is 12 December 2026."');
  const harness = makeHarness(chatModel, { small: webModel });
  // Real prices per mock model (relative units above), through the real UsageLogger.
  const baseInfo = harness.deps.models.info.bind(harness.deps.models);
  harness.deps.models = {
    ...harness.deps.models,
    info: (ref: ModelRef): ModelInfo => ({ ...baseInfo(ref), cost: ref.model === 'small' ? WEB_COST : CHAT_COST }),
  };
  const counter = { http: 0 };
  const budget = new TraceBudget({ maxTokens: 10_000_000, maxRounds: 10_000, maxMs: 600_000 });
  (harness.deps.tools as ToolRegistry).register(
    ...createWebTools({
      key: () => undefined,
      fetchFn: pageFetch(measurementPages(), counter),
      lookup,
      webModel: {
        models: harness.deps.models,
        modelsOf: () => ({}),
        usage: harness.deps.usage,
        chargeTrace: (_traceId, tokens) => budget.charge(tokens),
      },
    }),
  );
  const agent = makeAgent({ tools: ['web_fetch'] });
  const events = await collect(runAgent(harness.deps, { agent, userText: 'Check three festival pages: when is the launch?', budget }));
  assert.equal(events.filter((event) => event.type === 'run-finish')[0]?.type, 'run-finish');
  const rows = harness.db
    .prepare(
      `SELECT capability,
              COALESCE(SUM(input_tokens), 0) AS input,
              COALESCE(SUM(output_tokens), 0) AS output,
              COALESCE(SUM(cost_usd), 0) AS cost
       FROM usage_log GROUP BY capability`,
    )
    .all() as Array<{ capability: string; input: number; output: number; cost: number }>;
  const pick = (capability: string) => rows.find((row) => row.capability === capability) ?? { input: 0, output: 0, cost: 0 };
  const chat = pick('chat');
  const web = pick('web');
  return {
    chatInput: chat.input,
    chatOutput: chat.output,
    chatCost: chat.cost,
    webInput: web.input,
    webOutput: web.output,
    webCost: web.cost,
  };
}

test('measurement: three pages with a question — digest vs raw, main and web model priced separately', async (t) => {
  const raw = await runMeasurement(false);
  const digest = await runMeasurement(true);
  const fmt = (label: string, totals: ScenarioTotals): string =>
    `${label}: chat in=${totals.chatInput} out=${totals.chatOutput} USD=${totals.chatCost.toFixed(6)} | ` +
    `web in=${totals.webInput} out=${totals.webOutput} USD=${totals.webCost.toFixed(6)} | ` +
    `total USD=${(totals.chatCost + totals.webCost).toFixed(6)}`;
  t.diagnostic(fmt('no digest (raw pages to the main model)', raw));
  t.diagnostic(fmt('with digest (web model reads, main model sees short answers)', digest));

  assert.equal(raw.webInput + raw.webOutput, 0, 'no web-model usage without digest');
  assert.ok(digest.webInput > 0, 'the web model read the pages');
  assert.ok(digest.chatInput < raw.chatInput, 'the main model ingested fewer tokens with digest');
  assert.ok(
    digest.chatCost + digest.webCost < raw.chatCost,
    'total estimated cost (main + web, relative test prices) is lower with digest',
  );
});
