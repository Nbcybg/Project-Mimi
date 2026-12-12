import fs from 'node:fs';
import path from 'node:path';
import type { DiscoveredModel } from './discovery.ts';
import type { ProviderApiPricing } from './registry.ts';

/**
 * Prices and token limits providers reported over their own APIs, cached in the user's
 * data folder (`data/provider-pricing.json`) — never in the repository, so a shipped
 * install carries no one's providers, models or prices. A refresh that fails keeps
 * serving the last good copy.
 */
export interface CachedModelPricing extends ProviderApiPricing {
  /** ISO timestamp of the listing this came from. */
  fetchedAt: string;
}

export type ProviderPricingMap = Record<string, Record<string, CachedModelPricing>>;

/** Re-list a provider at most this often (the plan allows 6–24 hours). */
export const PROVIDER_PRICING_TTL_MS = 12 * 60 * 60 * 1000;

function isFinitePrice(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value) && value >= 0;
}

function validCost(cost: unknown): ProviderApiPricing['cost'] {
  if (!cost || typeof cost !== 'object') return undefined;
  const raw = cost as Record<string, unknown>;
  if (!isFinitePrice(raw.input) || !isFinitePrice(raw.output)) return undefined;
  const multipliers = Array.isArray(raw.multipliers)
    ? raw.multipliers.filter(
        (rule): rule is { when: unknown; factor: unknown } =>
          !!rule && typeof rule === 'object' && 'when' in rule && 'factor' in rule,
      )
    : undefined;
  return {
    input: raw.input,
    output: raw.output,
    ...(isFinitePrice(raw.cache_read) ? { cache_read: raw.cache_read } : {}),
    ...(isFinitePrice(raw.cache_write) ? { cache_write: raw.cache_write } : {}),
    ...(multipliers?.length ? { multipliers } : {}),
    ...(raw.context_over_200k && typeof raw.context_over_200k === 'object' ? { context_over_200k: raw.context_over_200k as ProviderApiPricing['cost'] & { input: number; output: number } } : {}),
  };
}

function validLimit(limit: unknown): ProviderApiPricing['limit'] {
  if (!limit || typeof limit !== 'object') return undefined;
  const raw = limit as Record<string, unknown>;
  const context = typeof raw.context === 'number' && raw.context > 0 ? Math.floor(raw.context) : undefined;
  const output = typeof raw.output === 'number' && raw.output > 0 ? Math.floor(raw.output) : undefined;
  return context || output ? { ...(context ? { context } : {}), ...(output ? { output } : {}) } : undefined;
}

/** Reads the cache file tolerantly: a broken file is an empty cache, not an error. */
export function parseProviderPricing(raw: unknown): ProviderPricingMap {
  const out: ProviderPricingMap = {};
  if (!raw || typeof raw !== 'object') return out;
  for (const [providerId, models] of Object.entries(raw as Record<string, unknown>)) {
    if (!models || typeof models !== 'object') continue;
    for (const [modelId, entry] of Object.entries(models as Record<string, unknown>)) {
      if (!entry || typeof entry !== 'object') continue;
      const record = entry as Record<string, unknown>;
      const cost = validCost(record.cost);
      const limit = validLimit(record.limit);
      if (!cost && !limit) continue;
      (out[providerId] ??= {})[modelId] = {
        ...(cost ? { cost } : {}),
        ...(limit ? { limit } : {}),
        fetchedAt: typeof record.fetchedAt === 'string' ? record.fetchedAt : '',
      };
    }
  }
  return out;
}

export interface ProviderPriceCacheOptions {
  ttlMs?: number;
  now?: () => number;
}

/** The on-disk provider price cache; re-reads the file when it changed on disk. */
export class ProviderPriceCache {
  private readonly file: string;
  private readonly ttlMs: number;
  private readonly now: () => number;
  private loaded: ProviderPricingMap | null = null;
  private loadedMtimeMs = -1;

  constructor(file: string, options: ProviderPriceCacheOptions = {}) {
    this.file = file;
    this.ttlMs = options.ttlMs ?? PROVIDER_PRICING_TTL_MS;
    this.now = options.now ?? Date.now;
  }

  /** Every cached provider/model price, newest file on disk wins. */
  all(): ProviderPricingMap {
    let mtimeMs = -1;
    try {
      mtimeMs = fs.statSync(this.file).mtimeMs;
    } catch {
      this.loaded = {};
      this.loadedMtimeMs = -1;
      return this.loaded;
    }
    if (this.loaded && mtimeMs === this.loadedMtimeMs) return this.loaded;
    try {
      this.loaded = parseProviderPricing(JSON.parse(fs.readFileSync(this.file, 'utf8')) as unknown);
    } catch {
      this.loaded = {};
    }
    this.loadedMtimeMs = mtimeMs;
    return this.loaded;
  }

  /** One model's cached price/limits, or undefined when the provider never reported one. */
  get(providerId: string, modelId: string): CachedModelPricing | undefined {
    return this.all()[providerId]?.[modelId];
  }

  /** True when this provider has no cached listing, or its newest entry is past the TTL. */
  isStale(providerId: string, at = this.now()): boolean {
    const models = this.all()[providerId];
    if (!models || Object.keys(models).length === 0) return true;
    const newest = Math.max(...Object.values(models).map((entry) => Date.parse(entry.fetchedAt) || 0));
    return at - newest > this.ttlMs;
  }

  /** Stores one provider listing (from `discoverModels`) with the time it was fetched. */
  record(providerId: string, discovered: readonly DiscoveredModel[], at = this.now()): void {
    const fetchedAt = new Date(at).toISOString();
    const models = { ...(this.all()[providerId] ?? {}) };
    for (const model of discovered) {
      const cost = validCost(model.cost);
      const limit = validLimit(model.limit ?? { context: model.contextLimit, output: model.outputLimit });
      if (!cost && !limit) continue;
      models[model.id] = { ...(cost ? { cost } : {}), ...(limit ? { limit } : {}), fetchedAt };
    }
    const data = { ...this.all(), [providerId]: models };
    fs.mkdirSync(path.dirname(this.file), { recursive: true });
    fs.writeFileSync(this.file, `${JSON.stringify(data, null, 2)}\n`, 'utf8');
    this.loaded = data;
    try {
      this.loadedMtimeMs = fs.statSync(this.file).mtimeMs;
    } catch {
      this.loadedMtimeMs = -1;
    }
  }

  /**
   * Re-lists one provider through `fetchDiscovered`. On any failure the cached copy is
   * kept and reported (`ok: false` with `stale` telling whether what remains is old).
   */
  async refresh(
    providerId: string,
    fetchDiscovered: () => Promise<readonly DiscoveredModel[]>,
  ): Promise<{ ok: boolean; error?: string; stale: boolean }> {
    try {
      const discovered = await fetchDiscovered();
      this.record(providerId, discovered);
      return { ok: true, stale: false };
    } catch (error) {
      return { ok: false, error: (error as Error).message, stale: this.isStale(providerId) };
    }
  }
}
