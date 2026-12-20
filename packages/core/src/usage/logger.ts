import type { Capability, ModelUsageOutcome, ModelUsageView, RunFinishReason, UsageSnapshot } from '@mimi/shared';
import type { Db } from '../db/db.ts';
import { estimateCostDetailed, type TokenUsage } from '../providers/pricing.ts';
import type { ModelInfo, ModelRef } from '../providers/registry.ts';

/** What a model call was for. Background jobs are logged next to chat calls. */
export type UsageKind = Capability | 'memory' | 'embedding';

export interface RunStart {
  traceId: string;
  agent: string;
  model: ModelRef;
}

/** The only request headers a usage row may keep. Authorization / API keys are never stored. */
export const USAGE_HEADER_ALLOWLIST = ['accept', 'content-type', 'user-agent', 'x-opencode-session'] as const;

/** Keeps only allowlisted headers (lower-cased names, values clipped), from any header shape. */
export function sanitizeUsageHeaders(input: unknown): Record<string, string> {
  const out: Record<string, string> = {};
  const put = (name: unknown, value: unknown) => {
    const key = String(name ?? '').trim().toLowerCase();
    if (!(USAGE_HEADER_ALLOWLIST as readonly string[]).includes(key) || typeof value !== 'string' || !value) return;
    out[key] = value.slice(0, 500);
  };
  if (input instanceof Map) for (const [k, v] of input) put(k, v);
  else if (input && typeof input === 'object') {
    const anyInput = input as { get?: (name: string) => string | null; forEach?: (fn: (value: string, key: string) => void) => void };
    if (typeof anyInput.forEach === 'function' && typeof anyInput.get === 'function') anyInput.forEach((v, k) => put(k, v));
    else for (const [k, v] of Object.entries(input as Record<string, unknown>)) put(k, Array.isArray(v) ? v.join(', ') : v);
  }
  return out;
}

/**
 * Outcome of one call from what actually happened at the provider boundary:
 * an explicit reject/cancel wins; an HTTP error (>=400) is a fail; a status or a
 * completed call with no error is a success. Never guessed from the model name.
 */
export function outcomeForCall(detail: {
  outcome?: ModelUsageOutcome;
  httpStatus?: number | null;
  aborted?: boolean;
  rejected?: boolean;
}): ModelUsageOutcome {
  if (detail.outcome) return detail.outcome;
  if (detail.rejected) return 'reject';
  if (detail.aborted) return 'cancel';
  if (typeof detail.httpStatus === 'number' && detail.httpStatus >= 400) return 'fail';
  return 'success';
}

/** Per-call detail recorded at the provider boundary (see protocol.ts ModelUsageView). */
export interface CallDetail {
  outcome?: ModelUsageOutcome;
  httpStatus?: number | null;
  ttftMs?: number | null;
  stopReason?: string | null;
  endpoint?: string | null;
  method?: string | null;
  streaming?: boolean | null;
  protocol?: string | null;
  product?: string | null;
  sessionId?: string | null;
  userAgent?: string | null;
  location?: string | null;
  headers?: Record<string, string> | Map<string, string> | unknown;
}

export interface CallRecord extends TokenUsage, CallDetail {
  /** Null for background jobs that are not part of an agent run. */
  runId: number | null;
  traceId: string;
  agent: string;
  kind: UsageKind;
  model: ModelInfo;
  durationMs: number;
}

export interface RunEnd {
  status: RunFinishReason;
  rounds: number;
  usage: UsageSnapshot;
  durationMs: number;
  error?: string;
}

export interface ToolCallRecord {
  traceId: string;
  agent: string;
  tool: string;
  risk: string;
  ok: boolean;
  durationMs: number;
  error?: string;
  /** One line on what the call was asked to do (the tool's own summary). */
  input?: string;
}

export interface ToolStat {
  tool: string;
  calls: number;
  errors: number;
  errorRate: number;
  avgMs: number;
  lastError?: string;
}

/** Writes `agent_runs` (one row per run) and `usage_log` (one row per model call). */
export class UsageLogger {
  private readonly db: Db;

  constructor(db: Db) {
    this.db = db;
    // "Unknown price" is not $0: keep it in its own columns so totals, the daily budget
    // and reports can say the money figures are incomplete instead of quietly undercounting.
    const columns = (db.pragma('table_info(usage_log)') as Array<{ name: string }>).map((column) => column.name);
    if (!columns.includes('cost_unknown')) db.exec('ALTER TABLE usage_log ADD COLUMN cost_unknown INTEGER NOT NULL DEFAULT 0');
    if (!columns.includes('cost_uncertain')) db.exec('ALTER TABLE usage_log ADD COLUMN cost_uncertain INTEGER NOT NULL DEFAULT 0');
    // Per-call detail for the usage history screen. Old rows keep NULLs; the UIs show "—" for those,
    // never a guessed HTTP status / TTFT / header set.
    const detailColumns: Array<[string, string]> = [
      ['http_status', 'INTEGER'],
      ['outcome', 'TEXT'],
      ['ttft_ms', 'INTEGER'],
      ['reasoning_tokens', 'INTEGER'],
      ['stop_reason', 'TEXT'],
      ['endpoint', 'TEXT'],
      ['method', 'TEXT'],
      ['streaming', 'INTEGER'],
      ['protocol', 'TEXT'],
      ['product', 'TEXT'],
      ['session_id', 'TEXT'],
      ['user_agent', 'TEXT'],
      ['location', 'TEXT'],
      ['request_headers', 'TEXT'],
    ];
    for (const [name, type] of detailColumns) {
      if (!columns.includes(name)) db.exec(`ALTER TABLE usage_log ADD COLUMN ${name} ${type}`);
    }
    // The per-call tool log is for recent diagnosis, not an archive.
    db.prepare(`DELETE FROM tool_calls WHERE datetime(created_at) < datetime('now', '-90 days')`).run();
  }

  /** Estimated cost of every call since `sinceIso` (a UTC timestamp). */
  spentSince(sinceIso: string): number {
    return this.spentSinceDetailed(sinceIso).total;
  }

  /** What was spent since `sinceIso`, and whether any of it could not be priced at all. */
  spentSinceDetailed(sinceIso: string): { total: number; unknownCalls: number; uncertainCalls: number; incomplete: boolean } {
    const row = this.db
      .prepare(
        `SELECT COALESCE(SUM(cost_usd), 0) AS total,
                COALESCE(SUM(CASE WHEN cost_unknown = 1 THEN 1 ELSE 0 END), 0) AS unknownCalls,
                COALESCE(SUM(CASE WHEN cost_uncertain = 1 THEN 1 ELSE 0 END), 0) AS uncertainCalls
           FROM usage_log WHERE created_at >= ?`,
      )
      .get(sinceIso) as { total: number; unknownCalls: number; uncertainCalls: number };
    return { total: row.total, unknownCalls: row.unknownCalls, uncertainCalls: row.uncertainCalls, incomplete: row.unknownCalls > 0 };
  }

  startRun(run: RunStart): number {
    const result = this.db
      .prepare(`INSERT INTO agent_runs (trace_id, agent, provider, model) VALUES (?, ?, ?, ?)`)
      .run(run.traceId, run.agent, run.model.provider, run.model.model);
    return Number(result.lastInsertRowid);
  }

  /** Records one model call and returns its usage with the cost estimate filled in. */
  logCall(call: CallRecord): UsageSnapshot {
    // The call's own time/batch drive any conditional provider pricing; an unknown price
    // is stored as unknown (cost_usd 0 in the row, flagged), never presented as free.
    const estimate = estimateCostDetailed(call.model.cost, call);
    const costUsd = estimate.costUsd ?? 0;
    const outcome = outcomeForCall(call);
    // A failed/rejected/cancelled call that billed no tokens did not hide a price: it must not
    // mark the day's spending incomplete. A successful call with no known price still does.
    const billedNothing = outcome !== 'success' && call.inputTokens === 0 && call.outputTokens === 0;
    const unknown = estimate.unknown && !billedNothing;
    const headers = sanitizeUsageHeaders(call.headers);
    const numOrNull = (v: number | null | undefined) => (typeof v === 'number' && Number.isFinite(v) ? Math.round(v) : null);
    this.db
      .prepare(
        `INSERT INTO usage_log
           (run_id, trace_id, agent, capability, provider, model,
            input_tokens, output_tokens, cached_tokens, cache_write_tokens, cost_usd, cost_unknown, cost_uncertain, duration_ms,
            http_status, outcome, ttft_ms, reasoning_tokens, stop_reason, endpoint, method, streaming, protocol, product,
            session_id, user_agent, location, request_headers)
         VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
      )
      .run(
        call.runId,
        call.traceId,
        call.agent,
        call.kind,
        call.model.ref.provider,
        call.model.ref.model,
        call.inputTokens,
        call.outputTokens,
        call.cachedTokens,
        call.cacheWriteTokens ?? 0,
        costUsd,
        unknown ? 1 : 0,
        estimate.uncertain ? 1 : 0,
        call.durationMs,
        numOrNull(call.httpStatus),
        outcome,
        numOrNull(call.ttftMs),
        numOrNull(call.reasoningTokens),
        call.stopReason ?? null,
        call.endpoint ?? null,
        call.method ?? null,
        call.streaming === undefined || call.streaming === null ? null : call.streaming ? 1 : 0,
        call.protocol ?? null,
        call.product ?? null,
        call.sessionId ?? null,
        call.userAgent ?? (headers['user-agent'] || null),
        call.location ?? null,
        Object.keys(headers).length ? JSON.stringify(headers) : null,
      );
    return {
      inputTokens: call.inputTokens,
      outputTokens: call.outputTokens,
      cachedTokens: call.cachedTokens,
      costUsd,
      ...(unknown ? { costUnknown: true } : {}),
      ...(estimate.uncertain ? { costUncertain: true } : {}),
    };
  }

  /**
   * Recent model calls, newest first: which model actually answered, with its cost.
   * `sinceHours` filters on the server (the Hub history screen asks for 1h/1d/7d/30d instead of
   * pulling a month and cutting it on the client); the row cap stays bounded (200 by default,
   * 500 when a bounded window is asked explicitly).
   */
  recentModels(limitOrOptions: number | { limit?: number; sinceHours?: number } = 50): ModelUsageView[] {
    const options = typeof limitOrOptions === 'number' ? { limit: limitOrOptions } : limitOrOptions;
    const cap = options.sinceHours ? 500 : 200;
    const limit = Math.max(1, Math.min(Math.floor(options.limit ?? 50) || 50, cap));
    const sinceHours = options.sinceHours && Number.isFinite(options.sinceHours) ? Math.max(1, Math.min(Math.floor(options.sinceHours), 24 * 31)) : null;
    type Row = {
      id: number; created_at: string; agent: string; provider: string; model: string;
      input_tokens: number; output_tokens: number; cached_tokens: number; cache_write_tokens: number;
      cost_usd: number; cost_unknown: number; cost_uncertain: number; duration_ms: number;
      http_status: number | null; outcome: string | null; ttft_ms: number | null; reasoning_tokens: number | null;
      trace_id: string; stop_reason: string | null; endpoint: string | null; method: string | null;
      streaming: number | null; protocol: string | null; product: string | null;
      session_id: string | null; user_agent: string | null; location: string | null; request_headers: string | null;
    };
    const columns = `id, created_at, agent, provider, model, input_tokens, output_tokens, cached_tokens, cache_write_tokens,
      cost_usd, cost_unknown, cost_uncertain, duration_ms, http_status, outcome, ttft_ms, reasoning_tokens,
      trace_id, stop_reason, endpoint, method, streaming, protocol, product, session_id, user_agent, location, request_headers`;
    const rows = (sinceHours
      ? this.db.prepare(`SELECT ${columns} FROM usage_log WHERE datetime(created_at) >= datetime('now', ?) ORDER BY id DESC LIMIT ?`).all(`-${sinceHours} hours`, limit)
      : this.db.prepare(`SELECT ${columns} FROM usage_log ORDER BY id DESC LIMIT ?`).all(limit)) as Row[];
    return rows.map((row) => {
      let headers: Record<string, string> | undefined;
      if (row.request_headers) {
        try {
          const parsed = sanitizeUsageHeaders(JSON.parse(row.request_headers));
          if (Object.keys(parsed).length) headers = parsed;
        } catch { /* a corrupt stored value is shown as no headers, never guessed */ }
      }
      const outcome = (['success', 'fail', 'reject', 'cancel'].includes(row.outcome ?? '') ? row.outcome : row.http_status !== null && row.http_status !== undefined ? (row.http_status >= 400 ? 'fail' : 'success') : 'success') as ModelUsageOutcome;
      return {
        id: row.id,
        createdAt: row.created_at,
        agent: row.agent,
        provider: row.provider,
        model: row.model,
        inputTokens: row.input_tokens,
        outputTokens: row.output_tokens,
        costUsd: row.cost_usd,
        ...(row.cost_unknown ? { costUnknown: true } : {}),
        ...(row.cost_uncertain ? { costUncertain: true } : {}),
        outcome,
        httpStatus: row.http_status ?? null,
        durationMs: row.duration_ms ?? null,
        ttftMs: row.ttft_ms ?? null,
        reasoningTokens: row.reasoning_tokens ?? null,
        cacheReadTokens: row.cached_tokens ?? 0,
        cacheWriteTokens: row.cache_write_tokens ?? 0,
        requestId: row.trace_id ?? null,
        stopReason: row.stop_reason ?? null,
        endpoint: row.endpoint ?? null,
        method: row.method ?? null,
        streaming: row.streaming === null || row.streaming === undefined ? null : row.streaming === 1,
        protocol: row.protocol ?? null,
        product: row.product ?? null,
        sessionId: row.session_id ?? null,
        userAgent: row.user_agent ?? headers?.['user-agent'] ?? null,
        location: row.location ?? null,
        ...(headers ? { headers } : {}),
      };
    });
  }

  /** One row per tool call, so the Overseer can see what is used and what fails. */
  logToolCall(call: ToolCallRecord): void {
    this.db
      .prepare(
        `INSERT INTO tool_calls (trace_id, agent, tool, risk, ok, duration_ms, error, input)
         VALUES (?, ?, ?, ?, ?, ?, ?, ?)`,
      )
      .run(call.traceId, call.agent, call.tool, call.risk, call.ok ? 1 : 0, Math.round(call.durationMs), call.error?.slice(0, 500) ?? null, call.input?.slice(0, 300) ?? null);
  }

  /** Tokens (in + out), their split and estimated cost of every model call one agent made; `unknownCalls` had no known price. */
  totalsOf(agent: string): { tokens: number; costUsd: number; unknownCalls: number; inputTokens: number; outputTokens: number; cachedTokens: number } {
    const row = this.db
      .prepare(
        `SELECT COALESCE(SUM(input_tokens + output_tokens), 0) AS tokens,
                COALESCE(SUM(cost_usd), 0) AS cost,
                COALESCE(SUM(CASE WHEN cost_unknown = 1 THEN 1 ELSE 0 END), 0) AS unknownCalls,
                COALESCE(SUM(input_tokens), 0) AS inputTokens,
                COALESCE(SUM(output_tokens), 0) AS outputTokens,
                COALESCE(SUM(cached_tokens), 0) AS cachedTokens
           FROM usage_log WHERE agent = ?`,
      )
      .get(agent) as { tokens: number; cost: number; unknownCalls: number; inputTokens: number; outputTokens: number; cachedTokens: number };
    return { tokens: row.tokens, costUsd: row.cost, unknownCalls: row.unknownCalls, inputTokens: row.inputTokens, outputTokens: row.outputTokens, cachedTokens: row.cachedTokens };
  }

  /**
   * The newest conversation calls of one agent (up to `limit`), oldest first: the steps of a usage graph.
   * Helper calls (web, speech...) logged under the same agent and budget refusals are left out: they are
   * not part of the conversation, and their prompt is not its context.
   */
  callsOf(agent: string, limit = 300): Array<{ at: string; contextTokens: number; outputTokens: number; costUsd: number }> {
    const rows = this.db
      .prepare(
        `SELECT created_at, input_tokens, output_tokens, cost_usd FROM (
           SELECT id, created_at, input_tokens, output_tokens, cost_usd
             FROM usage_log
            WHERE agent = ? AND capability = 'chat' AND COALESCE(outcome, '') <> 'reject'
            ORDER BY id DESC LIMIT ?
         ) ORDER BY id ASC`,
      )
      .all(agent, Math.max(1, Math.min(1000, Math.floor(limit)))) as Array<{ created_at: string; input_tokens: number; output_tokens: number; cost_usd: number }>;
    return rows.map((row) => ({ at: row.created_at, contextTokens: row.input_tokens, outputTokens: row.output_tokens, costUsd: row.cost_usd }));
  }

  /**
   * The newest turn of one agent: everything logged at or after the newest user message of `thread`.
   * Counted in SQL over the whole tables, not from the capped activity list. Timestamps are ISO-8601
   * UTC text in both tables, so comparing them as text is comparing them in time.
   */
  turnOf(agent: string, thread: string): { startedAt: string; tokens: number; edits: number; errors: number; costUsd: number; unknownCalls: number } | undefined {
    const message = this.db
      .prepare(`SELECT created_at FROM messages WHERE thread = ? AND role = 'user' AND hidden_at IS NULL ORDER BY id DESC LIMIT 1`)
      .get(thread) as { created_at: string } | undefined;
    if (!message) return undefined;
    const startedAt = message.created_at;
    const usage = this.db
      .prepare(
        `SELECT COALESCE(SUM(input_tokens + output_tokens), 0) AS tokens,
                COALESCE(SUM(cost_usd), 0) AS costUsd,
                COALESCE(SUM(CASE WHEN cost_unknown = 1 THEN 1 ELSE 0 END), 0) AS unknownCalls
           FROM usage_log WHERE agent = ? AND created_at >= ?`,
      )
      .get(agent, startedAt) as { tokens: number; costUsd: number; unknownCalls: number };
    const tools = this.db
      .prepare(
        `SELECT COALESCE(SUM(CASE WHEN ok = 1 AND tool IN ('write_file', 'edit_file', 'apply_patch') THEN 1 ELSE 0 END), 0) AS edits,
                COALESCE(SUM(CASE WHEN ok = 0 THEN 1 ELSE 0 END), 0) AS errors
           FROM tool_calls WHERE agent = ? AND created_at >= ?`,
      )
      .get(agent, startedAt) as { edits: number; errors: number };
    return { startedAt, tokens: usage.tokens, edits: tools.edits, errors: tools.errors, costUsd: usage.costUsd, unknownCalls: usage.unknownCalls };
  }

  /** The newest tool calls of one agent, newest first. */
  toolCallsOf(agent: string, limit = 200): Array<{ at: string; tool: string; risk: string; ok: boolean; durationMs: number; error?: string; input?: string }> {
    const rows = this.db
      .prepare(`SELECT created_at, tool, risk, ok, duration_ms, error, input FROM tool_calls WHERE agent = ? ORDER BY id DESC LIMIT ?`)
      .all(agent, Math.max(1, Math.min(500, Math.floor(limit)))) as Array<{ created_at: string; tool: string; risk: string | null; ok: number; duration_ms: number; error: string | null; input: string | null }>;
    return rows.map((row) => ({
      at: row.created_at,
      tool: row.tool,
      risk: row.risk ?? '',
      ok: row.ok === 1,
      durationMs: row.duration_ms,
      ...(row.error ? { error: row.error } : {}),
      ...(row.input ? { input: row.input } : {}),
    }));
  }

  /** Tool use and failure counts since `days` ago, busiest first. */
  toolStats(days = 7): ToolStat[] {
    const rows = this.db
      .prepare(
        `SELECT tool,
                COUNT(*) AS calls,
                SUM(CASE WHEN ok = 0 THEN 1 ELSE 0 END) AS errors,
                AVG(duration_ms) AS avgMs
           FROM tool_calls
          WHERE datetime(created_at) >= datetime('now', ?)
          GROUP BY tool
          ORDER BY calls DESC, tool`,
      )
      .all(`-${Math.max(1, Math.floor(days))} days`) as Array<{ tool: string; calls: number; errors: number; avgMs: number }>;
    return rows.map((row) => {
      const last = this.db
        .prepare(`SELECT error FROM tool_calls WHERE tool = ? AND ok = 0 AND error IS NOT NULL ORDER BY id DESC LIMIT 1`)
        .get(row.tool) as { error: string } | undefined;
      return {
        tool: row.tool,
        calls: Number(row.calls),
        errors: Number(row.errors),
        errorRate: row.calls > 0 ? Number(row.errors) / Number(row.calls) : 0,
        avgMs: Math.round(Number(row.avgMs) || 0),
        ...(last?.error ? { lastError: last.error } : {}),
      };
    });
  }

  finishRun(runId: number, end: RunEnd): void {
    this.db
      .prepare(
        `UPDATE agent_runs
            SET status = ?, rounds = ?, input_tokens = ?, output_tokens = ?, cached_tokens = ?,
                cost_usd = ?, duration_ms = ?, error = ?
          WHERE id = ?`,
      )
      .run(
        end.status,
        end.rounds,
        end.usage.inputTokens,
        end.usage.outputTokens,
        end.usage.cachedTokens,
        end.usage.costUsd,
        end.durationMs,
        end.error ?? null,
        runId,
      );
  }
}
