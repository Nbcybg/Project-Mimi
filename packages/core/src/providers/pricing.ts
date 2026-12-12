import type { ModelCost } from './registry.ts';

export interface TokenUsage {
  /** Total input tokens, cached ones included. */
  inputTokens: number;
  outputTokens: number;
  /** Input tokens read from the provider's prompt cache. */
  cachedTokens: number;
  /** Input tokens written to the prompt cache (billed at a premium by some providers). */
  cacheWriteTokens?: number;
  /** Reasoning/thinking tokens the provider reported inside the output, when it separates them. */
  reasoningTokens?: number;
  /** When the call happened (the provider bills by this clock); defaults to now. */
  at?: Date | number | string;
  /** A batch/background call, which some providers bill at a discount. */
  batch?: boolean;
}

/** A detailed cost estimate: `costUsd` is null when the price is unknown (never reported as a free $0). */
export interface CostEstimate {
  costUsd: number | null;
  /** No price is known for this model at all. */
  unknown: boolean;
  /**
   * A conditional price rule could not be read with certainty (an unknown condition or a
   * malformed factor), so the base price was used and may be off. See `multipliers` in
   * `registry.ts`.
   */
  uncertain: boolean;
  /** The combined factor the matching rules applied (1 when none matched). */
  multiplier: number;
}

const TIER_THRESHOLD = 200_000;

const DAY_NAMES = ['sun', 'mon', 'tue', 'wed', 'thu', 'fri', 'sat'];

function asRecord(value: unknown): Record<string, unknown> | undefined {
  return value && typeof value === 'object' && !Array.isArray(value) ? (value as Record<string, unknown>) : undefined;
}

function minutesOfDay(value: unknown): number | undefined {
  if (typeof value !== 'string') return undefined;
  const match = /^(\d{1,2}):(\d{2})$/.exec(value.trim());
  if (!match) return undefined;
  const hours = Number(match[1]);
  const minutes = Number(match[2]);
  return hours >= 0 && hours <= 23 && minutes >= 0 && minutes <= 59 ? hours * 60 + minutes : undefined;
}

interface WhenResult {
  match: boolean;
  uncertain: boolean;
}

/**
 * Whether a provider's price condition holds at `at` (all comparisons in UTC).
 * Only a whitelist of condition keys is understood (`utc_days`, `utc_hours`, `date`,
 * `batch`, plus the `any`/`all` grouping the providers send). Anything else — a
 * `service_tier`, a shape nobody recognises — does not apply the rule and marks the
 * estimate uncertain instead of guessing.
 */
function whenMatches(when: unknown, date: Date, batch: boolean): WhenResult {
  const rule = asRecord(when);
  if (!rule) return { match: false, uncertain: true };
  let match = true;
  let uncertain = false;
  for (const [key, value] of Object.entries(rule)) {
    if (key === 'any' || key === 'all') {
      if (!Array.isArray(value) || value.length === 0) {
        return { match: false, uncertain: true };
      }
      const parts = value.map((part) => whenMatches(part, date, batch));
      if (parts.some((part) => part.uncertain)) uncertain = true;
      const group = key === 'any' ? parts.some((part) => part.match) : parts.every((part) => part.match);
      match &&= group;
      continue;
    }
    const condition = asRecord(value);
    switch (key) {
      case 'utc_days': {
        if (!condition) return { match: false, uncertain: true };
        const day = DAY_NAMES[date.getUTCDay()]!;
        if (Array.isArray(condition.in)) {
          match &&= condition.in.map(String).includes(day);
        } else if (typeof condition.equals === 'string') {
          match &&= condition.equals === day;
        } else {
          return { match: false, uncertain: true };
        }
        break;
      }
      case 'utc_hours': {
        if (!condition) return { match: false, uncertain: true };
        const nowMinutes = date.getUTCHours() * 60 + date.getUTCMinutes();
        let seen = false;
        for (const op of ['gte', 'gt', 'lt', 'lte', 'equals'] as const) {
          if (!(op in condition)) continue;
          seen = true;
          const bound = minutesOfDay(condition[op]);
          if (bound === undefined) return { match: false, uncertain: true };
          if (op === 'gte') match &&= nowMinutes >= bound;
          else if (op === 'gt') match &&= nowMinutes > bound;
          else if (op === 'lt') match &&= nowMinutes < bound;
          else if (op === 'lte') match &&= nowMinutes <= bound;
          else match &&= nowMinutes === bound;
        }
        if (!seen) return { match: false, uncertain: true };
        break;
      }
      case 'date': {
        if (!condition) return { match: false, uncertain: true };
        const today = date.toISOString().slice(0, 10);
        let seen = false;
        for (const op of ['gte', 'gt', 'lt', 'lte', 'equals'] as const) {
          if (!(op in condition)) continue;
          seen = true;
          const bound = condition[op];
          if (typeof bound !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(bound)) return { match: false, uncertain: true };
          if (op === 'gte') match &&= today >= bound;
          else if (op === 'gt') match &&= today > bound;
          else if (op === 'lt') match &&= today < bound;
          else if (op === 'lte') match &&= today <= bound;
          else match &&= today === bound;
        }
        if (!seen) return { match: false, uncertain: true };
        break;
      }
      case 'batch': {
        if (!condition || typeof condition.equals !== 'boolean') return { match: false, uncertain: true };
        match &&= batch === condition.equals;
        break;
      }
      default:
        // A condition outside the whitelist (e.g. a service tier): never guess.
        uncertain = true;
    }
  }
  return { match, uncertain };
}

interface RateFactors {
  input: number;
  output: number;
  cacheRead: number;
  cacheWrite: number;
}

/**
 * The per-rate factors of one matching rule, in the shapes providers send:
 * a plain number (peak ×2), `{text: 0.5}` (batch), or the detailed
 * `{text: {input: {price, cache: {read}}, output}}`. Anything else is uncertain.
 */
function factorFor(factor: unknown): RateFactors | undefined {
  const all = (value: number): RateFactors => ({ input: value, output: value, cacheRead: value, cacheWrite: value });
  if (typeof factor === 'number') return Number.isFinite(factor) && factor >= 0 ? all(factor) : undefined;
  const rule = asRecord(factor);
  const text = rule?.text;
  if (typeof text === 'number') return Number.isFinite(text) && text >= 0 ? all(text) : undefined;
  const textRule = asRecord(text);
  if (!textRule) return undefined;
  const inputRule = asRecord(textRule.input);
  const inputPrice = typeof textRule.input === 'number' ? textRule.input : inputRule ? priceFactor(inputRule.price) : undefined;
  const cacheRule = asRecord(inputRule?.cache);
  const outputPrice = typeof textRule.output === 'number' ? textRule.output : priceFactor(asRecord(textRule.output)?.price);
  const factors: RateFactors = {
    input: inputPrice ?? 1,
    output: outputPrice ?? 1,
    cacheRead: cacheRule ? (priceFactor(cacheRule.read) ?? 1) : (inputPrice ?? 1),
    cacheWrite: inputPrice ?? 1,
  };
  // A rule naming none of the text rates cannot be read as a text discount.
  if (inputPrice === undefined && outputPrice === undefined && !cacheRule) return undefined;
  if (Object.values(factors).some((value) => !Number.isFinite(value) || value < 0)) return undefined;
  return factors;
}

function priceFactor(value: unknown): number | undefined {
  return typeof value === 'number' && Number.isFinite(value) && value >= 0 ? value : undefined;
}

/** Cost estimate in USD, or null when no price is known: unknown is not $0. */
export function estimateCost(cost: ModelCost | null, usage: TokenUsage): number | null {
  return estimateCostDetailed(cost, usage).costUsd;
}

/**
 * Estimates one call's cost, applying the model's conditional multipliers that match the
 * call's time (UTC) and batch flag. A rule whose condition is outside the whitelist, or
 * whose factor cannot be read, leaves the base price in place and flags the estimate
 * `uncertain` rather than guessing.
 */
export function estimateCostDetailed(cost: ModelCost | null, usage: TokenUsage): CostEstimate {
  if (!cost) return { costUsd: null, unknown: true, uncertain: false, multiplier: 1 };
  const at = usage.at === undefined ? new Date() : new Date(usage.at);
  const batch = usage.batch ?? false;
  const factors: RateFactors = { input: 1, output: 1, cacheRead: 1, cacheWrite: 1 };
  let uncertain = false;
  if (!Number.isNaN(at.getTime())) {
    for (const rule of cost.multipliers ?? []) {
      const when = whenMatches(rule.when, at, batch);
      if (when.uncertain) {
        uncertain = true;
        continue;
      }
      if (!when.match) continue;
      const factor = factorFor(rule.factor);
      if (!factor) {
        uncertain = true;
        continue;
      }
      factors.input *= factor.input;
      factors.output *= factor.output;
      factors.cacheRead *= factor.cacheRead;
      factors.cacheWrite *= factor.cacheWrite;
    }
  } else {
    uncertain = (cost.multipliers?.length ?? 0) > 0;
  }
  const rates = cost.over200k && usage.inputTokens > TIER_THRESHOLD ? cost.over200k : cost;
  const cacheRead = Math.min(usage.cachedTokens, usage.inputTokens);
  const cacheWrite = Math.min(usage.cacheWriteTokens ?? 0, usage.inputTokens - cacheRead);
  const uncached = usage.inputTokens - cacheRead - cacheWrite;
  const costUsd =
    (uncached * rates.input * factors.input +
      cacheRead * rates.cacheRead * factors.cacheRead +
      cacheWrite * rates.cacheWrite * factors.cacheWrite +
      usage.outputTokens * rates.output * factors.output) /
    1_000_000;
  return { costUsd, unknown: false, uncertain, multiplier: factors.input };
}
