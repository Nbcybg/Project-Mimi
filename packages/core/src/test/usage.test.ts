import assert from 'node:assert/strict';
import { test } from 'node:test';
import { openDb } from '../db/db.ts';
import { estimateCost } from '../providers/pricing.ts';
import type { ModelCost, ModelInfo } from '../providers/registry.ts';
import { UsageLogger, outcomeForCall, sanitizeUsageHeaders } from '../usage/logger.ts';
import { httpStatusOf } from '../errors.ts';
import { costByDayAndAgent, formatCallsTable, formatCostTable, recentCalls } from '../usage/report.ts';

const cost: ModelCost = { input: 1, output: 2, cacheRead: 0.1, cacheWrite: 1.25 };
const model: ModelInfo = {
  ref: { provider: 'deepseek', model: 'm' },
  name: 'm',
  npm: '@ai-sdk/deepseek',
  baseURL: undefined,
  textOutput: true,
  contextLimit: 100_000,
  outputLimit: undefined,
  cost,
  imageInput: false,
  toolCall: true,
  options: {},
};
const near = (actual: number | null, expected: number) =>
  assert.ok(actual !== null && Math.abs(actual - expected) < 1e-9, `${actual} != ${expected}`);

test('cost: cached input is billed at the cache-read rate', () => {
  // 600k uncached * $1 + 400k cached * $0.1 + 500k output * $2, per 1M
  near(estimateCost(cost, { inputTokens: 1_000_000, cachedTokens: 400_000, outputTokens: 500_000 }), 1.64);
});

test('cost: cache writes are billed at the cache-write rate', () => {
  // 100k uncached * $1 + 400k read * $0.1 + 500k written * $1.25
  near(
    estimateCost(cost, { inputTokens: 1_000_000, cachedTokens: 400_000, cacheWriteTokens: 500_000, outputTokens: 0 }),
    0.765,
  );
});

test('cost: prompts over 200k tokens use the higher tier when the model has one', () => {
  const tiered: ModelCost = { ...cost, over200k: { input: 2, output: 4, cacheRead: 0.2, cacheWrite: 2.5 } };
  near(estimateCost(tiered, { inputTokens: 100_000, cachedTokens: 0, outputTokens: 0 }), 0.1);
  near(estimateCost(tiered, { inputTokens: 300_000, cachedTokens: 0, outputTokens: 0 }), 0.6);
});

test('cost: models without a known price are unknown, never $0', () => {
  assert.equal(estimateCost(null, { inputTokens: 1000, cachedTokens: 0, outputTokens: 1000 }), null);
});

test('logger writes one usage row per call and closes the run', () => {
  const db = openDb(':memory:');
  const logger = new UsageLogger(db);
  const runId = logger.startRun({ traceId: 't1', agent: 'mimi', model: model.ref });

  const snapshot = logger.logCall({
    runId,
    traceId: 't1',
    agent: 'mimi',
    kind: 'chat',
    model,
    inputTokens: 1000,
    cachedTokens: 400,
    cacheWriteTokens: 100,
    outputTokens: 500,
    durationMs: 12,
  });
  logger.logCall({ runId: null, traceId: 't1', agent: 'mimi', kind: 'memory', model, inputTokens: 50, cachedTokens: 0, outputTokens: 5, durationMs: 3 });
  logger.finishRun(runId, { status: 'stop', rounds: 1, usage: snapshot, durationMs: 15 });

  const rows = db.prepare('SELECT * FROM usage_log ORDER BY id').all() as Record<string, unknown>[];
  assert.equal(rows.length, 2);
  assert.deepEqual(
    { cached: rows[0]!.cached_tokens, written: rows[0]!.cache_write_tokens, kind: rows[0]!.capability },
    { cached: 400, written: 100, kind: 'chat' },
  );
  assert.deepEqual({ run: rows[1]!.run_id, kind: rows[1]!.capability }, { run: null, kind: 'memory' });
  const run = db.prepare('SELECT status, rounds FROM agent_runs').get() as Record<string, unknown>;
  assert.deepEqual(run, { status: 'stop', rounds: 1 });

  const calls = recentCalls(db, 5);
  assert.deepEqual(calls.map((call) => call.kind), ['memory', 'chat']);
  assert.match(formatCallsTable(calls), /deepseek\/m.*40%/);
});

test('the graph counts the conversation only: helper calls and budget refusals are not steps', () => {
  const db = openDb(':memory:');
  const logger = new UsageLogger(db);
  const call = (kind: 'chat' | 'web', input: number, output: number, extra: { outcome?: 'reject' } = {}) =>
    logger.logCall({ runId: null, traceId: `t-${kind}-${input}`, agent: 'mimi', kind, model, inputTokens: input, outputTokens: output, cachedTokens: 0, durationMs: 1, ...extra });
  call('chat', 40_000, 100);
  call('chat', 60_000, 200);
  call('web', 900, 50);
  call('chat', 0, 0, { outcome: 'reject' });

  const steps = logger.callsOf('mimi');
  assert.deepEqual(steps.map((step) => step.contextTokens), [40_000, 60_000]);
  assert.equal(steps.length, 2);
  // What was spent still counts every kind.
  assert.equal(logger.totalsOf('mimi').tokens, 40_100 + 60_200 + 950);
});

test('the turn counts only what came after the newest user message, and its edits and errors in SQL', () => {
  const db = openDb(':memory:');
  const logger = new UsageLogger(db);
  const message = (at: string) =>
    db.prepare(`INSERT INTO messages (thread, trace_id, agent, role, content, text, created_at) VALUES ('th', 't', 'user', 'user', '"hi"', 'hi', ?)`).run(at);
  const usage = (at: string, input: number, output: number, cost: number, unknown = 0) =>
    db
      .prepare(`INSERT INTO usage_log (trace_id, agent, capability, provider, model, input_tokens, output_tokens, cost_usd, cost_unknown, created_at) VALUES ('t', 'mimi', 'chat', 'deepseek', 'm', ?, ?, ?, ?, ?)`)
      .run(input, output, cost, unknown, at);
  const tool = (at: string, name: string, ok: number) =>
    db.prepare(`INSERT INTO tool_calls (created_at, trace_id, agent, tool, ok, duration_ms) VALUES (?, 't', 'mimi', ?, ?, 1)`).run(at, name, ok);

  message('2026-01-01T00:00:00.000Z');
  usage('2026-01-01T00:00:05.000Z', 1000, 10, 0.001);
  tool('2026-01-01T00:00:06.000Z', 'write_file', 1);
  message('2026-01-01T00:01:00.000Z');
  usage('2026-01-01T00:01:05.000Z', 2000, 20, 0.002);
  usage('2026-01-01T00:01:06.000Z', 0, 0, 0, 1);
  tool('2026-01-01T00:01:07.000Z', 'write_file', 1);
  tool('2026-01-01T00:01:08.000Z', 'edit_file', 1);
  tool('2026-01-01T00:01:09.000Z', 'apply_patch', 0);
  tool('2026-01-01T00:01:10.000Z', 'read_file', 1);

  assert.deepEqual(logger.turnOf('mimi', 'th'), {
    startedAt: '2026-01-01T00:01:00.000Z',
    tokens: 2020,
    edits: 2,
    errors: 1,
    costUsd: 0.002,
    unknownCalls: 1,
  });
  assert.equal(logger.turnOf('mimi', 'nobody'), undefined);
});

test('usage detail: outcome/http/ttft/reasoning/cache are stored and sent back, headers are allowlisted', () => {
  const db = openDb(':memory:');
  const logger = new UsageLogger(db);
  logger.logCall({
    runId: null, traceId: 'trace-1', agent: 'mimi', kind: 'chat', model,
    inputTokens: 1000, cachedTokens: 400, cacheWriteTokens: 10, outputTokens: 200, reasoningTokens: 50,
    durationMs: 842,
    outcome: 'success', httpStatus: 200, ttftMs: 120, stopReason: 'end_turn',
    endpoint: 'https://example.com/v1/chat', method: 'POST', streaming: true,
    protocol: '@ai-sdk/openai-compatible', product: 'deepseek', sessionId: 'ses-1',
    userAgent: 'Mimi-Core', location: 'HOST · Asia/Bangkok',
    headers: { Accept: 'application/json', 'Content-Type': 'application/json', Authorization: 'Bearer secret', 'x-opencode-session': 'ses-1', 'x-other': 'drop' },
  });
  logger.logCall({
    runId: null, traceId: 'trace-2', agent: 'mimi', kind: 'chat', model,
    inputTokens: 0, outputTokens: 0, cachedTokens: 0, durationMs: 30,
    outcome: 'fail', httpStatus: 429, ttftMs: null, stopReason: '— (error)',
  });
  logger.logCall({
    runId: null, traceId: 'trace-3', agent: 'tim', kind: 'chat', model,
    inputTokens: 0, outputTokens: 0, cachedTokens: 0, durationMs: 0,
    outcome: 'reject', httpStatus: null, stopReason: 'rejected: budget',
  });

  const rows = logger.recentModels(10);
  assert.equal(rows.length, 3);
  const [reject, fail, success] = rows as any[];
  assert.equal(success.outcome, 'success');
  assert.equal(success.httpStatus, 200);
  assert.equal(success.ttftMs, 120);
  assert.equal(success.durationMs, 842);
  assert.equal(success.reasoningTokens, 50);
  assert.equal(success.cacheReadTokens, 400);
  assert.equal(success.cacheWriteTokens, 10);
  assert.equal(success.requestId, 'trace-1');
  assert.equal(success.stopReason, 'end_turn');
  assert.equal(success.streaming, true);
  assert.deepEqual(success.headers, { accept: 'application/json', 'content-type': 'application/json', 'x-opencode-session': 'ses-1' });
  assert.ok(!JSON.stringify(rows).includes('secret'), 'Authorization must never be stored or sent');
  assert.ok(!JSON.stringify(rows).includes('drop'), 'non-allowlisted headers must be dropped');
  assert.equal(fail.outcome, 'fail');
  assert.equal(fail.httpStatus, 429);
  assert.equal(reject.outcome, 'reject');
  assert.equal(reject.httpStatus, null);
  assert.equal(reject.ttftMs, null);
});

test('usage detail: outcome classification and http status extraction', () => {
  assert.equal(outcomeForCall({ httpStatus: 500 }), 'fail');
  assert.equal(outcomeForCall({ httpStatus: 200 }), 'success');
  assert.equal(outcomeForCall({ rejected: true }), 'reject');
  assert.equal(outcomeForCall({ aborted: true }), 'cancel');
  assert.equal(outcomeForCall({ outcome: 'cancel', httpStatus: 200 }), 'cancel');
  assert.equal(httpStatusOf(Object.assign(new Error('rate'), { statusCode: 429 })), 429);
  assert.equal(httpStatusOf(Object.assign(new Error('bad'), { response: { status: 400 } })), 400);
  assert.equal(httpStatusOf(new Error('plain')), null);
  assert.deepEqual(sanitizeUsageHeaders({ Authorization: 'Bearer x', 'User-Agent': 'Mimi' }), { 'user-agent': 'Mimi' });
  assert.deepEqual(sanitizeUsageHeaders(new Headers({ accept: 'text/event-stream', authorization: 'Bearer y' })), { accept: 'text/event-stream' });
});

test('usage detail: a failed call with no tokens does not mark spending incomplete, a successful unknown-price call does', () => {
  const db = openDb(':memory:');
  const logger = new UsageLogger(db);
  const freeModel = { ...model, cost: null };
  logger.logCall({ runId: null, traceId: 'f1', agent: 'mimi', kind: 'chat', model: freeModel, inputTokens: 0, outputTokens: 0, cachedTokens: 0, durationMs: 5, outcome: 'fail', httpStatus: 500 });
  logger.logCall({ runId: null, traceId: 'rn1', agent: 'mimi', kind: 'chat', model: freeModel, inputTokens: 0, outputTokens: 0, cachedTokens: 0, durationMs: 5, outcome: 'reject', httpStatus: null });
  const rows = logger.recentModels(10) as any[];
  assert.equal(rows.find((r) => r.requestId === 'f1').costUnknown, undefined, 'a fail billed nothing: not an unknown price');
  assert.equal(rows.find((r) => r.requestId === 'rn1').costUnknown, undefined, 'a reject billed nothing either: not an unknown price');
  // A successful call at an unknown price is the one that must stay flagged.
  logger.logCall({ runId: null, traceId: 'ok1', agent: 'mimi', kind: 'chat', model: freeModel, inputTokens: 100, outputTokens: 10, cachedTokens: 0, durationMs: 5, outcome: 'success', httpStatus: 200 });
  const after = logger.recentModels(10) as any[];
  assert.equal(after.find((r) => r.requestId === 'ok1').costUnknown, true, 'unknown price on a real answer stays unknown, never $0');
  assert.equal(logger.spentSinceDetailed('1970-01-01').incomplete, true);
});

test('recentModels filters by sinceHours on the server side', () => {
  const db = openDb(':memory:');
  const logger = new UsageLogger(db);
  logger.logCall({ runId: null, traceId: 'now', agent: 'mimi', kind: 'chat', model, inputTokens: 10, outputTokens: 1, cachedTokens: 0, durationMs: 1 });
  const threeHoursAgo = new Date(Date.now() - 3 * 3600_000).toISOString();
  db.prepare(`INSERT INTO usage_log (trace_id, agent, capability, provider, model, input_tokens, output_tokens, cached_tokens, cost_usd, created_at) VALUES ('old', 'mimi', 'chat', 'deepseek', 'm', 10, 1, 0, 0, ?)`)
    .run(threeHoursAgo);
  assert.deepEqual(logger.recentModels({ limit: 10, sinceHours: 1 }).map((r) => r.requestId), ['now']);
  assert.equal(logger.recentModels({ limit: 10, sinceHours: 24 }).length, 2);
  assert.equal(logger.recentModels(10).length, 2, 'the plain numeric form still works (old clients)');
  // Legacy rows without detail fields read back as nulls, never guessed values.
  const legacy = logger.recentModels({ limit: 10, sinceHours: 24 }).find((r) => r.requestId === 'old') as any;
  assert.equal(legacy.httpStatus, null);
  assert.equal(legacy.ttftMs, null);
  assert.equal(legacy.outcome, 'success');
});

test('report groups by local day and agent', () => {
  const db = openDb(':memory:');
  const insert = db.prepare(
    `INSERT INTO usage_log (trace_id, agent, capability, provider, model, input_tokens, output_tokens, cached_tokens, cost_usd, created_at)
     VALUES ('t', ?, 'chat', 'deepseek', 'm', ?, ?, ?, ?, ?)`,
  );
  const iso = new Date(Date.now() - 3_600_000).toISOString();
  insert.run('mimi', 100, 10, 50, 0.01, iso);
  insert.run('mimi', 200, 20, 50, 0.02, iso);
  insert.run('tim', 300, 30, 0, 0.5, iso);

  const rows = costByDayAndAgent(db, '+00:00');
  assert.equal(rows.length, 2);
  const mimi = rows.find((row) => row.agent === 'mimi')!;
  assert.deepEqual(
    { calls: mimi.calls, input: mimi.inputTokens, output: mimi.outputTokens, cached: mimi.cachedTokens },
    { calls: 2, input: 300, output: 30, cached: 100 },
  );
  near(mimi.costUsd, 0.03);

  const table = formatCostTable(rows);
  assert.match(table, /mimi/);
  assert.match(table, /33%/);
  assert.match(table, /total: \$0\.5300/);
  assert.equal(formatCostTable([]), 'No usage recorded yet.');
});
