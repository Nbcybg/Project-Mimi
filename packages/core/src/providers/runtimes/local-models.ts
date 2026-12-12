import type { ModelDef } from '../settings.ts';

/**
 * Model servers on this machine (Ollama, LM Studio, vLLM): asked on their usual addresses, with a
 * short timeout. "This machine" is the one the core runs on, so a hosted core finds nothing.
 */

export interface LocalModel {
  id: string;
  /** The window Mimi plans prompts for (see `usableContext`). */
  contextLimit?: number;
  /** The most the model itself can take, when the server says. */
  maxContext?: number;
  tools?: boolean;
  vision?: boolean;
}

export interface LocalServer {
  id: 'ollama' | 'lmstudio' | 'vllm';
  name: string;
  /** The OpenAI-compatible base URL, ending in `/v1`. */
  baseURL: string;
  running: boolean;
  models: LocalModel[];
}

export interface DetectOptions {
  env?: NodeJS.ProcessEnv;
  fetchFn?: typeof fetch;
  timeoutMs?: number;
}

const DEFAULT_TIMEOUT_MS = 1500;
/** Details are asked per model; a machine with hundreds of them still answers quickly. */
const MAX_DETAILED = 40;
/**
 * A local server often loads a model with a far smaller window than the model allows, and
 * silently drops the start of a longer prompt. Without a figure from the server, plan for this.
 */
export const LOCAL_CONTEXT_CAP = 32_768;

export function usableContext(max: number | undefined, configured: number | undefined): number | undefined {
  if (configured && configured > 0) return max ? Math.min(configured, max) : configured;
  return max ? Math.min(max, LOCAL_CONTEXT_CAP) : undefined;
}

/** `OLLAMA_HOST` may be `host`, `host:port` or a URL; a listen-everywhere address is reached on loopback. */
export function ollamaRoot(env: NodeJS.ProcessEnv): string {
  const raw = env.OLLAMA_HOST?.trim();
  if (!raw) return 'http://127.0.0.1:11434';
  const hasScheme = /^https?:\/\//i.test(raw);
  try {
    const url = new URL(hasScheme ? raw : `http://${raw.startsWith(':') ? `127.0.0.1${raw}` : raw}`);
    if (url.hostname === '0.0.0.0' || url.hostname === '[::]') url.hostname = '127.0.0.1';
    if (!url.port && !hasScheme) url.port = '11434';
    return url.origin;
  } catch {
    return 'http://127.0.0.1:11434';
  }
}

export function lmStudioRoot(env: NodeJS.ProcessEnv): string {
  const raw = env.MIMI_LMSTUDIO_URL?.trim().replace(/\/+$/, '').replace(/\/v1$/, '');
  return raw && /^https?:\/\//i.test(raw) ? raw : 'http://127.0.0.1:1234';
}

/**
 * The vLLM OpenAI-compatible base URL. `MIMI_VLLM_URL` may name the server root or the
 * `/v1` base itself; either way the result ends in `/v1`, its default port included.
 */
export function vllmRoot(env: NodeJS.ProcessEnv): string {
  const raw = env.MIMI_VLLM_URL?.trim().replace(/\/+$/, '');
  if (!raw || !/^https?:\/\//i.test(raw)) return 'http://127.0.0.1:8000/v1';
  return raw.endsWith('/v1') ? raw : `${raw}/v1`;
}

async function getJson(options: DetectOptions, url: string, body?: unknown): Promise<unknown> {
  try {
    const response = await (options.fetchFn ?? fetch)(url, {
      ...(body === undefined ? {} : { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) }),
      redirect: 'error',
      signal: AbortSignal.timeout(options.timeoutMs ?? DEFAULT_TIMEOUT_MS),
    });
    return response.ok ? await response.json() : null;
  } catch {
    return null;
  }
}

interface OllamaShow {
  capabilities?: string[];
  model_info?: Record<string, unknown>;
  parameters?: string;
}

async function detectOllama(options: DetectOptions): Promise<LocalServer> {
  const env = options.env ?? process.env;
  const root = ollamaRoot(env);
  const server: LocalServer = { id: 'ollama', name: 'Ollama', baseURL: `${root}/v1`, running: false, models: [] };
  const tags = (await getJson(options, `${root}/api/tags`)) as { models?: Array<{ name?: string; model?: string }> } | null;
  if (!tags || !Array.isArray(tags.models)) return server;
  server.running = true;
  const ids = tags.models.map((entry) => entry.name ?? entry.model ?? '').filter(Boolean);
  const serverContext = Number(env.OLLAMA_CONTEXT_LENGTH) || undefined;
  const described = await Promise.all(
    ids.map(async (id, index): Promise<LocalModel | null> => {
      const show = index < MAX_DETAILED ? ((await getJson(options, `${root}/api/show`, { model: id })) as OllamaShow | null) : null;
      const capabilities = show?.capabilities;
      // An embedding model cannot chat. Servers that report no capabilities keep every model.
      if (capabilities?.length && !capabilities.includes('completion')) return null;
      const max = Object.entries(show?.model_info ?? {}).find(([key]) => key.endsWith('.context_length'))?.[1];
      const maxContext = typeof max === 'number' ? max : undefined;
      const own = Number(/^\s*num_ctx\s+(\d+)/m.exec(show?.parameters ?? '')?.[1]) || undefined;
      const contextLimit = usableContext(maxContext, own ?? serverContext);
      return {
        id,
        ...(contextLimit ? { contextLimit } : {}),
        ...(maxContext ? { maxContext } : {}),
        ...(capabilities?.length ? { tools: capabilities.includes('tools'), vision: capabilities.includes('vision') } : {}),
      };
    }),
  );
  server.models = described.filter((model): model is LocalModel => model !== null).sort((a, b) => a.id.localeCompare(b.id));
  return server;
}

interface LmStudioModel {
  id?: string;
  type?: string;
  max_context_length?: number;
  loaded_context_length?: number;
}

async function detectLmStudio(options: DetectOptions): Promise<LocalServer> {
  const root = lmStudioRoot(options.env ?? process.env);
  const server: LocalServer = { id: 'lmstudio', name: 'LM Studio', baseURL: `${root}/v1`, running: false, models: [] };
  // LM Studio's own list says what each model is; the OpenAI-style one only names them.
  const native = (await getJson(options, `${root}/api/v0/models`)) as { data?: LmStudioModel[] } | null;
  const listed = native && Array.isArray(native.data) ? native : ((await getJson(options, `${root}/v1/models`)) as { data?: LmStudioModel[] } | null);
  if (!listed || !Array.isArray(listed.data)) return server;
  server.running = true;
  server.models = listed.data
    .filter((model) => model.id && model.type !== 'embeddings' && !(model.type === undefined && /embed/i.test(model.id)))
    .map((model) => {
      const contextLimit = usableContext(model.max_context_length, model.loaded_context_length);
      return {
        id: model.id!,
        ...(contextLimit ? { contextLimit } : {}),
        ...(model.max_context_length ? { maxContext: model.max_context_length } : {}),
        ...(model.type ? { vision: model.type === 'vlm' } : {}),
      };
    })
    .sort((a, b) => a.id.localeCompare(b.id));
  return server;
}

interface VllmModel {
  id?: string;
}

async function detectVLLM(options: DetectOptions): Promise<LocalServer> {
  const baseURL = vllmRoot(options.env ?? process.env);
  const server: LocalServer = { id: 'vllm', name: 'vLLM', baseURL, running: false, models: [] };
  const root = baseURL.replace(/\/v1$/, '');
  // `/health` answers a bare 200 with no JSON body, so it is checked by status, not parsed.
  let healthy = false;
  try {
    const response = await (options.fetchFn ?? fetch)(`${root}/health`, {
      redirect: 'error',
      signal: AbortSignal.timeout(options.timeoutMs ?? DEFAULT_TIMEOUT_MS),
    });
    healthy = response.ok;
  } catch {
    return server;
  }
  if (!healthy) return server;
  const listed = (await getJson(options, `${baseURL}/models`)) as { data?: VllmModel[] } | null;
  if (!listed || !Array.isArray(listed.data)) return server;
  server.running = true;
  // vLLM's list carries no capability or window information, so its models start with
  // tools disabled (the safe assumption) and no planned window beyond the default cap.
  server.models = listed.data
    .filter((model) => model.id && !/embed/i.test(model.id))
    .map((model) => ({ id: model.id!, tools: false }))
    .sort((a, b) => a.id.localeCompare(b.id));
  return server;
}

/** Where this server is looked for. */
export function localBaseURL(id: LocalServer['id'], env: NodeJS.ProcessEnv): string {
  if (id === 'vllm') return vllmRoot(env);
  return `${id === 'ollama' ? ollamaRoot(env) : lmStudioRoot(env)}/v1`;
}

export function detectLocalServers(options: DetectOptions = {}): Promise<LocalServer[]> {
  return Promise.all([detectOllama(options), detectLmStudio(options), detectVLLM(options)]);
}

/** The provider file entry for a detected server's models. */
export function localModelDefs(models: LocalModel[]): Record<string, ModelDef> {
  return Object.fromEntries(
    models.map((model) => [
      model.id,
      {
        ...(model.contextLimit ? { limit: { context: model.contextLimit } } : {}),
        ...(model.tools === undefined ? {} : { tool_call: model.tools }),
        ...(model.vision === undefined ? {} : { modalities: { input: model.vision ? ['text', 'image'] : ['text'], output: ['text'] } }),
      },
    ]),
  );
}
