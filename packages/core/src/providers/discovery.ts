/**
 * A model's price as a provider's `/models` described it, in the settings-file shape
 * (USD per 1M tokens) plus any conditional multipliers, verbatim. Which dialect a price
 * came from is decided by the fields that are actually there, never by the provider's name.
 */
export interface DiscoveredCost {
  input: number;
  output: number;
  cache_read?: number;
  cache_write?: number;
  /** Providers' conditional price rules (`cost.multipliers[]`), kept as sent; `pricing.ts` interprets them. */
  multipliers?: Array<{ when: unknown; factor: unknown }>;
}

export interface DiscoveredModel {
  id: string;
  name?: string;
  contextLimit?: number;
  outputLimit?: number;
  /** Token limits from the same `/models` entry, when it carried them. */
  limit?: { context?: number; output?: number };
  /** Price from the same `/models` entry; absent means "unknown", never zero. */
  cost?: DiscoveredCost;
}

export interface DiscoveryRequest {
  /** SDK package of the provider; decides which "list models" dialect is spoken. */
  npm: string;
  /** Base URL of the provider's API. Optional for the vendors whose address is fixed. */
  baseURL: string | undefined;
  apiKey: string | undefined;
  fetchFn?: typeof fetch;
  /** Extra headers merged over the dialect's (e.g. a gateway user agent). */
  headers?: Record<string, string>;
}

/**
 * The fixed address of each vendor SDK that carries one (the catalog entry has no `api`
 * for these: OpenAI, xAI, Groq…), so connecting one needs only its key. Azure (per-resource)
 * and Bedrock (no such list) are handled by their callers instead.
 */
const DEFAULT_BASE_URL: Record<string, string> = {
  '@ai-sdk/deepseek': 'https://api.deepseek.com',
  '@ai-sdk/anthropic': 'https://api.anthropic.com/v1',
  '@ai-sdk/google': 'https://generativelanguage.googleapis.com/v1beta',
  '@ai-sdk/openai': 'https://api.openai.com/v1',
  '@ai-sdk/xai': 'https://api.x.ai/v1',
  '@ai-sdk/cohere': 'https://api.cohere.ai/compatibility/v1',
  '@ai-sdk/cerebras': 'https://api.cerebras.ai/v1',
  '@ai-sdk/groq': 'https://api.groq.com/openai/v1',
  '@ai-sdk/mistral': 'https://api.mistral.ai/v1',
  '@ai-sdk/togetherai': 'https://api.together.xyz/v1',
  '@ai-sdk/gateway': 'https://ai-gateway.vercel.sh/v1',
  '@openrouter/ai-sdk-provider': 'https://openrouter.ai/api/v1',
  'venice-ai-sdk-provider': 'https://api.venice.ai/api/v1',
};
const TIMEOUT_MS = 15_000;

/** A failed model listing; the message says what the user should check. */
export class DiscoveryError extends Error {
  /** HTTP status the provider answered with, when it answered at all (401/403 = the key was refused). */
  readonly status?: number;
  constructor(message: string, status?: number) {
    super(message);
    this.name = 'DiscoveryError';
    this.status = status;
  }
}

function asRecord(value: unknown): Record<string, unknown> | undefined {
  return value && typeof value === 'object' && !Array.isArray(value) ? (value as Record<string, unknown>) : undefined;
}

/** A finite, non-negative number (a provider's "-1 = variable" price is not one). */
function priceNumber(value: unknown): number | undefined {
  const number = typeof value === 'string' || typeof value === 'number' ? Number(value) : NaN;
  return Number.isFinite(number) && number >= 0 ? number : undefined;
}

function positiveInt(value: unknown): number | undefined {
  return typeof value === 'number' && Number.isFinite(value) && value > 0 ? Math.floor(value) : undefined;
}

/**
 * The price in one `/models` entry, whichever dialect sent it:
 * - `pricing.prompt`/`pricing.completion` — USD per token (OpenRouter style), scaled to per-1M;
 * - `cost.text.input.price` … — USD per 1M tokens, conditional multipliers included (OpenCode style);
 * - `cost.input`/`cost.output` — USD per 1M tokens (models.dev style).
 * Anything missing or malformed is "unknown" (no cost), never a guessed zero.
 */
function discoveredCost(item: Record<string, unknown>): DiscoveredCost | undefined {
  const multipliers = (multiplierList: unknown): DiscoveredCost['multipliers'] =>
    Array.isArray(multiplierList)
      ? multiplierList.flatMap((entry) => {
          const rule = asRecord(entry);
          return rule && 'when' in rule && 'factor' in rule ? [rule as { when: unknown; factor: unknown }] : [];
        })
      : undefined;

  const pricing = asRecord(item.pricing);
  if (pricing && 'prompt' in pricing) {
    const prompt = priceNumber(pricing.prompt);
    const completion = priceNumber(pricing.completion);
    if (prompt === undefined || completion === undefined) return undefined;
    const cacheRead = priceNumber(pricing.input_cache_read);
    const cacheWrite = priceNumber(pricing.input_cache_write);
    // Per-token strings scaled up; round off binary-float noise (0.00000089 -> 0.89, not 0.88999…).
    const perMillion = (perToken: number) => Math.round(perToken * 1_000_000 * 1e10) / 1e10;
    return {
      input: perMillion(prompt),
      output: perMillion(completion),
      ...(cacheRead === undefined ? {} : { cache_read: perMillion(cacheRead) }),
      ...(cacheWrite === undefined ? {} : { cache_write: perMillion(cacheWrite) }),
    };
  }

  const cost = asRecord(item.cost);
  if (!cost) return undefined;
  const text = asRecord(cost.text);
  const textInput = asRecord(text?.input);
  const textOutput = asRecord(text?.output);
  if (textInput && 'price' in textInput) {
    const input = priceNumber(textInput.price);
    const output = priceNumber(textOutput?.price);
    if (input === undefined || output === undefined) return undefined;
    const cache = asRecord(textInput.cache);
    const cacheRead = priceNumber(cache?.read);
    const cacheWrite = priceNumber(cache?.write);
    const rules = multipliers(cost.multipliers);
    return {
      input,
      output,
      ...(cacheRead === undefined ? {} : { cache_read: cacheRead }),
      ...(cacheWrite === undefined ? {} : { cache_write: cacheWrite }),
      ...(rules?.length ? { multipliers: rules } : {}),
    };
  }

  if ('input' in cost) {
    const input = priceNumber(cost.input);
    const output = priceNumber(cost.output);
    if (input === undefined || output === undefined) return undefined;
    const cacheRead = priceNumber(cost.cache_read);
    const cacheWrite = priceNumber(cost.cache_write);
    const rules = multipliers(cost.multipliers);
    return {
      input,
      output,
      ...(cacheRead === undefined ? {} : { cache_read: cacheRead }),
      ...(cacheWrite === undefined ? {} : { cache_write: cacheWrite }),
      ...(rules?.length ? { multipliers: rules } : {}),
    };
  }
  return undefined;
}

/** Context/output limits in one `/models` entry, whichever field names it used. */
function discoveredLimit(item: Record<string, unknown>): { context?: number; output?: number } {
  const limit = asRecord(item.limit);
  const topProvider = asRecord(item.top_provider);
  const context =
    positiveInt(limit?.context) ??
    positiveInt(item.context_length) ??
    positiveInt(item.context_window) ??
    positiveInt(item.inputTokenLimit) ??
    positiveInt(topProvider?.context_length);
  const output =
    positiveInt(limit?.output) ??
    positiveInt(item.max_completion_tokens) ??
    positiveInt(topProvider?.max_completion_tokens);
  return { ...(context === undefined ? {} : { context }), ...(output === undefined ? {} : { output }) };
}

/**
 * Asks a provider which models it serves, the way opencode does after a provider is
 * connected. This doubles as the check that the URL and the API key actually work.
 * Prices and token limits in the listing are returned too, so the caller can cache them
 * in the user's own data instead of anyone's config file.
 */
export async function discoverModels(request: DiscoveryRequest): Promise<DiscoveredModel[]> {
  const base = (request.baseURL ?? DEFAULT_BASE_URL[request.npm] ?? '').replace(/\/+$/, '');
  if (!base) throw new DiscoveryError('This provider needs a base URL, e.g. https://example.com/v1');
  const key = request.apiKey ?? '';
  // Azure OpenAI: the models list lives under the versioned path and takes the key as
  // `api-key`, not a bearer token. The ids it returns are deployment names.
  const isAzure = request.npm === '@ai-sdk/azure';
  const url = isAzure ? (base.endsWith('/v1') ? `${base}/models` : `${base}/models?api-version=2024-10-21`) : `${base}/models`;

  // Three dialects of the same question: OpenAI-style (nearly everyone), Anthropic, Google.
  const headers: Record<string, string> = {
    ...(request.npm === '@ai-sdk/anthropic'
      ? { 'x-api-key': key, 'anthropic-version': '2023-06-01' }
      : request.npm === '@ai-sdk/google'
        ? { 'x-goog-api-key': key }
        : isAzure
          ? { 'api-key': key }
          : key
            ? { authorization: `Bearer ${key}` }
            : {}),
    ...(request.headers ?? {}),
  };

  let response: Response;
  try {
    response = await (request.fetchFn ?? fetch)(url, { headers, signal: AbortSignal.timeout(TIMEOUT_MS) });
  } catch (error) {
    throw new DiscoveryError(`Could not reach ${url}: ${(error as Error).message}`);
  }
  if (response.status === 401 || response.status === 403) {
    throw new DiscoveryError(`${url} rejected the API key (HTTP ${response.status}).`, response.status);
  }
  if (!response.ok) {
    throw new DiscoveryError(`${url} answered HTTP ${response.status}. Check the base URL, or list the model ids by hand.`, response.status);
  }

  let body: unknown;
  try {
    body = await response.json();
  } catch {
    throw new DiscoveryError(`${url} did not return JSON. Check the base URL.`);
  }
  const record = (body ?? {}) as { data?: unknown; models?: unknown };
  const items = Array.isArray(record.data) ? record.data : Array.isArray(record.models) ? record.models : Array.isArray(body) ? body : null;
  if (!items) throw new DiscoveryError(`${url} did not return a model list.`);

  const models: DiscoveredModel[] = [];
  for (const item of items as Array<Record<string, unknown>>) {
    const rawId = typeof item?.id === 'string' ? item.id : typeof item?.name === 'string' ? item.name : null;
    if (!rawId) continue;
    // Google lists generation methods; skip models that cannot chat (embeddings and the like).
    const methods = item.supportedGenerationMethods;
    if (Array.isArray(methods) && !methods.includes('generateContent')) continue;
    const name = [item.display_name, item.displayName].find((value) => typeof value === 'string') as string | undefined;
    const limit = discoveredLimit(item);
    const cost = discoveredCost(item);
    models.push({
      id: rawId.replace(/^models\//, ''),
      name,
      contextLimit: limit.context,
      outputLimit: limit.output,
      ...(Object.keys(limit).length > 0 ? { limit } : {}),
      ...(cost ? { cost } : {}),
    });
  }
  if (models.length === 0) throw new DiscoveryError(`${url} returned no models.`);
  return models.sort((a, b) => a.id.localeCompare(b.id));
}
