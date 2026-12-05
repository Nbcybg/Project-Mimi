import { classifyError } from '../errors.ts';
import type { ModelRef } from './registry.ts';

/** A visible record of a model change, shown in chat and kept in the audit list. */
export interface ModelSwitch {
  from: string;
  to: string;
  reason: string;
  code: string;
  /** When the model that failed may be tried again, as epoch milliseconds. */
  resetAt?: number;
}

const keyOf = (ref: ModelRef): string => `${ref.provider}/${ref.model}`;

/** Never rest a model for longer than a day, whatever a provider's header says. */
const MAX_REST_MS = 24 * 60 * 60 * 1000;

/** A header from a plain object or a `Headers` instance, case-insensitively. */
function headerOf(headers: unknown, name: string): string | undefined {
  if (!headers || typeof headers !== 'object') return undefined;
  const get = (headers as { get?: (key: string) => string | null }).get;
  if (typeof get === 'function') return get.call(headers, name) ?? undefined;
  for (const [key, value] of Object.entries(headers as Record<string, unknown>)) {
    if (key.toLowerCase() === name && typeof value === 'string') return value;
  }
  return undefined;
}

/** `Retry-After` is seconds or an HTTP date; the `retryAfter` field is taken as seconds. */
function retryAfterValue(value: unknown): number | undefined {
  if (typeof value === 'number') return Number.isFinite(value) && value > 0 ? value * 1000 : undefined;
  if (typeof value !== 'string') return undefined;
  const text = value.trim();
  if (!text) return undefined;
  if (/^\d+(?:\.\d+)?$/.test(text)) return Number(text) * 1000;
  const at = Date.parse(text);
  return Number.isFinite(at) ? Math.max(0, at - Date.now()) : undefined;
}

function millisValue(value: unknown): number | undefined {
  return typeof value === 'number' && Number.isFinite(value) && value > 0 ? value : undefined;
}

/**
 * The wait a provider asked for, when its error kept the response headers (the AI SDK's
 * `APICallError.responseHeaders` does). Unset means the fixed cooldown is used instead.
 */
export function retryAfterOf(error: unknown): number | undefined {
  const seen = new Set<unknown>();
  let current: unknown = error;
  for (let depth = 0; depth < 4 && current && typeof current === 'object' && !seen.has(current); depth++) {
    seen.add(current);
    const shape = current as { responseHeaders?: unknown; headers?: unknown; retryAfterMs?: unknown; retryAfter?: unknown; cause?: unknown };
    const fromHeader = retryAfterValue(headerOf(shape.responseHeaders ?? shape.headers, 'retry-after'));
    const fromField = millisValue(shape.retryAfterMs) ?? retryAfterValue(shape.retryAfter);
    const found = fromHeader ?? fromField;
    if (found !== undefined) return Math.min(MAX_REST_MS, Math.max(1, Math.floor(found)));
    current = shape.cause;
  }
  return undefined;
}

/** Only transport / quota / provider failures move work to another model. */
export function canFailOver(code: string): boolean {
  return /^E-(?:RATE|PROVIDER|TIMEOUT|NETWORK)/.test(code);
}

/**
 * The user's ordered backup models. Nothing is added here silently: the only models ever
 * chosen are the configured ones (and the primary the agent already had). A failed model
 * rests until its cooldown ends; a recovery is announced like any other switch.
 */
export class ModelFailover {
  private primary: ModelRef | null = null;
  private current: ModelRef | null = null;
  private names: string[] = [];
  private cooldownMs = 60_000;
  private readonly resting = new Map<string, number>();

  private readonly resolveName: (name: string) => ModelRef;
  private readonly now: () => number;

  constructor(resolveName: (name: string) => ModelRef, now: () => number = Date.now) {
    this.resolveName = resolveName;
    this.now = now;
  }

  configure(names: string[], cooldownMs: number): void {
    this.names = [...new Set(names)];
    this.cooldownMs = Math.max(1, cooldownMs);
  }

  /**
   * Every run starts from the model the agent chose. If it is still resting from an earlier
   * failure, the first free backup is used instead and the switch is announced.
   */
  start(ref: ModelRef): ModelSwitch | null {
    this.primary = ref;
    const key = keyOf(ref);
    if ((this.resting.get(key) ?? 0) <= this.now()) {
      this.current = ref;
      return null;
    }
    const next = this.nextAvailable(key);
    if (!next) {
      // Every configured model is resting. Trying the primary again in silence would only
      // spend the user's quota on another guaranteed 429: say so before any model call.
      const until = new Date(this.resting.get(key) ?? this.now()).toISOString();
      throw new Error(`E-RATE: no backup model is available; ${key} is still resting after a failure until ${until}.`);
    }
    this.current = next;
    return {
      from: key,
      to: keyOf(next),
      reason: 'The original model is still resting after a failure',
      code: 'E-RATE',
      resetAt: this.resting.get(key),
    };
  }

  private nextAvailable(exclude: string): ModelRef | undefined {
    for (const name of this.names) {
      let ref: ModelRef;
      try {
        ref = this.resolveName(name);
      } catch {
        continue; // a stale name in the list must not stop the others
      }
      const key = keyOf(ref);
      if (key === exclude || (this.resting.get(key) ?? 0) > this.now()) continue;
      return ref;
    }
    return undefined;
  }

  currentRef(): ModelRef {
    return this.current ?? this.primary!;
  }

  /** Returns to the primary once its cooldown has passed, or null if it is still resting. */
  recover(): ModelSwitch | null {
    if (!this.primary || !this.current || keyOf(this.current) === keyOf(this.primary)) return null;
    const until = this.resting.get(keyOf(this.primary)) ?? 0;
    if (this.now() < until) return null;
    const from = this.current;
    this.current = this.primary;
    this.resting.delete(keyOf(this.primary));
    return {
      from: keyOf(from),
      to: keyOf(this.primary),
      reason: 'The original model is available again after its cooldown',
      code: 'E-RECOVER',
    };
  }

  /**
   * Puts the failed model to rest and picks the next configured model, or null if none is free.
   * `retryAfterMs` (from the provider's Retry-After, see `retryAfterOf`) wins over the fixed cooldown.
   */
  fail(error: unknown, retryAfterMs?: number): ModelSwitch | null {
    if (!this.current) return null;
    const { code, message } = classifyError(error);
    if (!canFailOver(code)) return null;
    const from = this.current;
    const restMs = Math.min(MAX_REST_MS, Math.max(1, Math.floor(retryAfterMs ?? this.cooldownMs)));
    this.resting.set(keyOf(from), this.now() + restMs);
    const next = this.nextAvailable(keyOf(from));
    if (!next) return null;
    this.current = next;
    return {
      from: keyOf(from),
      to: keyOf(next),
      reason: message.length > 0 ? message.slice(0, 300) : code,
      code,
      resetAt: this.resting.get(keyOf(from)),
    };
  }
}
