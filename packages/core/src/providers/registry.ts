import { randomUUID } from 'node:crypto';
import { createAmazonBedrock } from '@ai-sdk/amazon-bedrock';
import { createAnthropic } from '@ai-sdk/anthropic';
import { createAzure } from '@ai-sdk/azure';
import { createDeepSeek } from '@ai-sdk/deepseek';
import { createElevenLabs } from '@ai-sdk/elevenlabs';
import { createGateway } from '@ai-sdk/gateway';
import { createGoogleGenerativeAI } from '@ai-sdk/google';
import { createOpenAI } from '@ai-sdk/openai';
import { createOpenAICompatible } from '@ai-sdk/openai-compatible';
import { createTogetherAI } from '@ai-sdk/togetherai';
import type { ReasoningEffort } from '@mimi/shared';
import type { EmbeddingModel, LanguageModel, SystemModelMessage } from 'ai';
import type { AuthStore } from './auth-store.ts';
import { bedrockProfileCredentials } from './bedrock-credentials.ts';
import { type ChatGptPlan, CHATGPT_PLAN_API, CHATGPT_PLAN_ID } from './chatgpt-plan.ts';
import { type CopilotPlan, COPILOT_PLAN_API, COPILOT_PLAN_ID } from './copilot-plan.ts';
import { type ClaudeModule, loadClaudeModule } from './claude-component.ts';
import { isClaudeSubscription } from './claude-subscription.ts';
import type { ModelCatalog } from './catalog.ts';
import { isAcpRuntime } from './runtimes/adapters.ts';
import type { ModelDef, ProviderDef, Settings } from './settings.ts';
import { createSeedTts } from './speech/seed-tts-3.ts';
import { SPEECH_PROVIDERS, withSpeechProvider } from './speech/providers.ts';
import { createTypecast } from './speech/typecast.ts';

type SharedProviderOptions = NonNullable<SystemModelMessage['providerOptions']>;

/** Sampling settings of a model preset; anything left out uses the provider's default. */
export interface SamplingParams {
  temperature?: number;
  topP?: number;
  topK?: number;
  maxOutputTokens?: number;
  /** -2..2: penalises words already used at all / by how often they were used. */
  presencePenalty?: number;
  frequencyPenalty?: number;
  /** Reasoning effort ("none" … "max"); passed to the AI SDK, which maps it per provider. */
  reasoning?: ReasoningEffort;
}

export interface ModelRef {
  provider: string;
  model: string;
  /** Set when the reference came from a preset of the model pool. */
  params?: SamplingParams;
  /**
   * Request-body fields outside the AI SDK's call settings (`repetition_penalty`, `min_tokens`).
   * They travel as provider options, which OpenAI-compatible servers put into the request body.
   */
  extra?: Record<string, unknown>;
}

/** One conditional price rule from a provider (`cost.multipliers[]`), kept as sent. */
export interface CostMultiplier {
  when: unknown;
  factor: unknown;
}

/** USD per 1M tokens. */
export interface ModelCost {
  input: number;
  output: number;
  cacheRead: number;
  cacheWrite: number;
  /** Rates that apply when the prompt is larger than 200k tokens. */
  over200k?: Omit<ModelCost, 'over200k'>;
  /** Conditional price rules (peak hours, batch…); `pricing.ts` reads them with a whitelist. */
  multipliers?: CostMultiplier[];
}

/** Where a model's price came from, highest priority first: what the user typed, the provider's API, the catalog. */
export type CostSource = 'user' | 'provider' | 'catalog';

/** A price the user entered for one model (USD per 1M tokens); missing cache rates bill at the input rate. */
export interface UserModelPrice {
  input: number;
  output: number;
  cacheRead?: number;
  cacheWrite?: number;
}

/** UI-settings key prefix holding a user-entered price: `mimi.modelPrice.<provider>/<model>`. */
export const MODEL_PRICE_UI_PREFIX = 'mimi.modelPrice.';

export function modelPriceUiKey(ref: string): string {
  return `${MODEL_PRICE_UI_PREFIX}${ref}`;
}

function priceNumber(value: unknown): number | undefined {
  return typeof value === 'number' && Number.isFinite(value) && value >= 0 ? value : undefined;
}

/** User-entered prices out of the shared `ui` settings; anything malformed is ignored, never guessed. */
export function userPricesFromUi(ui: Record<string, string>): Record<string, UserModelPrice> {
  const out: Record<string, UserModelPrice> = {};
  for (const [key, raw] of Object.entries(ui)) {
    if (!key.startsWith(MODEL_PRICE_UI_PREFIX)) continue;
    const ref = key.slice(MODEL_PRICE_UI_PREFIX.length);
    if (!ref.includes('/')) continue;
    let parsed: unknown;
    try {
      parsed = JSON.parse(raw);
    } catch {
      continue;
    }
    const price = parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? (parsed as Record<string, unknown>) : undefined;
    if (!price) continue;
    const input = priceNumber(price.input);
    const output = priceNumber(price.output);
    if (input === undefined || output === undefined) continue;
    const cacheRead = priceNumber(price.cacheRead);
    const cacheWrite = priceNumber(price.cacheWrite);
    out[ref] = {
      input,
      output,
      ...(cacheRead === undefined ? {} : { cacheRead }),
      ...(cacheWrite === undefined ? {} : { cacheWrite }),
    };
  }
  return out;
}

/** A model's price and limits as its provider's API reported them (the cached copy). */
export interface ProviderApiPricing {
  cost?: ModelDef['cost'];
  limit?: { context?: number; output?: number };
}

export interface ModelInfo {
  ref: ModelRef;
  name: string;
  /** What the model is for (models.dev `type`): chat, image, speech, video, transcription, embedding… */
  type?: string;
  /** SDK package that speaks this model's API dialect. */
  npm: string;
  baseURL: string | undefined;
  contextLimit: number;
  outputLimit: number | undefined;
  /** null when no price is known anywhere; such calls are logged as unknown cost, never as a free $0. */
  cost: ModelCost | null;
  /** Which source the price came from; absent when the price is unknown. */
  costSource?: CostSource;
  imageInput: boolean;
  toolCall: boolean;
  /** Whether the model has a reasoning mode; undefined when the catalog does not say. */
  reasoning?: boolean;
  /** False for models that do not produce text (image, speech, embeddings). */
  textOutput: boolean;
  /**
   * What the model can take and make, from models.dev (`text`, `image`, `audio`, `video`,
   * `pdf`). Undefined when the catalog has no entry: then its abilities are unknown, not
   * empty, so the model is still offered everywhere.
   */
  inputs?: string[];
  outputs?: string[];
  /** Per-model provider options from the settings file. */
  options: Record<string, unknown>;
  /**
   * Headers Mimi itself hands the provider SDK for this model (gateway user-agent/session
   * and any configured provider headers). The usage log keeps only its allowlist of these;
   * SDK-internal headers (accept, content-type) are not claimed.
   */
  requestHeaders?: Record<string, string>;
}

/** A provider after catalog, settings file and in-app changes are merged. */
export interface ResolvedProvider {
  id: string;
  name: string;
  npm: string;
  api: string | undefined;
  env: string[];
  options: Record<string, unknown>;
  models: Record<string, ModelDef>;
  /** Catalog id of the card this instance was connected from (multi-key), when it is an instance. */
  canonical?: string;
}

/** Where credentials and user-added providers come from, besides the settings file. */
export interface RegistrySources {
  /** Credentials created by connecting a provider (user/data/auth.json). */
  auth?: AuthStore;
  /** Providers added or changed inside the app; layered over the settings file. */
  extra?: () => Record<string, ProviderDef>;
  /** Model ids a provider reported when it was connected; when present, only these are offered. */
  listed?: () => Record<string, string[]>;
  /** The signed-in ChatGPT plan, for the `chatgpt-plan` provider. */
  chatgptPlan?: ChatGptPlan;
  /** The signed-in GitHub Copilot plan, for the `github-copilot` provider. */
  copilotPlan?: CopilotPlan;
  /** A CLI agent as a plain text model (summaries and the like): no tools, every request refused. */
  runtimeModel?: (providerId: string, modelId: string) => LanguageModel;
  /** The Claude plan component the user installed (providers/claude-component.ts). */
  claudeProvider?: () => Promise<ClaudeModule>;
  /**
   * Prices the user typed in themselves, by `provider/model`, from the shared `ui`
   * settings (`mimi.modelPrice.*`). They outrank every other source.
   */
  userPrices?: () => Record<string, UserModelPrice>;
  /**
   * Prices and limits providers reported over their own APIs, cached in the user's data
   * folder (`providers/price-cache.ts`). They outrank the public catalog.
   */
  providerPricing?: () => Record<string, Record<string, ProviderApiPricing>>;
}

interface ProviderSdk {
  languageModel(modelId: string): LanguageModel;
  embeddingModel?(modelId: string): EmbeddingModel;
  textEmbeddingModel?(modelId: string): EmbeddingModel;
  imageModel?(modelId: string): unknown;
  speechModel?(modelId: string): unknown;
  videoModel?(modelId: string): unknown;
}
type ProviderFactory = (options: Record<string, unknown>) => ProviderSdk;

/** Provider packages shipped with the core; anything else is imported by name on demand. */
export const BUNDLED: Record<string, ProviderFactory> = {
  '@ai-sdk/deepseek': createDeepSeek,
  '@ai-sdk/google': createGoogleGenerativeAI,
  '@ai-sdk/anthropic': createAnthropic,
  '@ai-sdk/openai-compatible': createOpenAICompatible as unknown as ProviderFactory,
  '@ai-sdk/azure': createAzure as unknown as ProviderFactory,
  '@ai-sdk/amazon-bedrock': createAmazonBedrock as unknown as ProviderFactory,
  '@ai-sdk/gateway': createGateway as unknown as ProviderFactory,
  '@ai-sdk/togetherai': createTogetherAI as unknown as ProviderFactory,
  '@ai-sdk/elevenlabs': createElevenLabs as unknown as ProviderFactory,
  'mimi:typecast': createTypecast as unknown as ProviderFactory,
  'mimi:seed-tts-3': createSeedTts as unknown as ProviderFactory,
};

/**
 * Use the dedicated SDK package where the catalog only lists the generic OpenAI-compatible one;
 * conversely, vendors whose dedicated package is not shipped but whose API is OpenAI-compatible
 * (and has a base URL) go through `@ai-sdk/openai-compatible` instead — discovery is plain HTTP,
 * so the card connected fine before, but the first call then failed to import a missing package.
 */
export const PREFERRED_NPM: Record<string, string> = {
  deepseek: '@ai-sdk/deepseek',
  xai: '@ai-sdk/openai-compatible',
  groq: '@ai-sdk/openai-compatible',
  cerebras: '@ai-sdk/openai-compatible',
  mistral: '@ai-sdk/openai-compatible',
  openrouter: '@ai-sdk/openai-compatible',
  venice: '@ai-sdk/openai-compatible',
};

/** Fixed base URLs for the vendors switched to the generic client above (their catalogs carry none). */
const PREFERRED_BASE_URL: Record<string, string> = {
  xai: 'https://api.x.ai/v1',
  groq: 'https://api.groq.com/openai/v1',
  cerebras: 'https://api.cerebras.ai/v1',
  mistral: 'https://api.mistral.ai/v1',
  openrouter: 'https://openrouter.ai/api/v1',
  venice: 'https://api.venice.ai/api/v1',
};

/** Dedicated packages that are not shipped, by the catalog package name (per-model overrides too). */
const UNBUNDLED_OPENAI_COMPATIBLE: Record<string, string> = {
  '@ai-sdk/xai': PREFERRED_BASE_URL.xai!,
  '@ai-sdk/groq': PREFERRED_BASE_URL.groq!,
  '@ai-sdk/cerebras': PREFERRED_BASE_URL.cerebras!,
  '@ai-sdk/mistral': PREFERRED_BASE_URL.mistral!,
  '@openrouter/ai-sdk-provider': PREFERRED_BASE_URL.openrouter!,
  'venice-ai-sdk-provider': PREFERRED_BASE_URL.venice!,
};

/** The package for a provider the user adds by URL, as in opencode. */
export const CUSTOM_PROVIDER_NPM = '@ai-sdk/openai-compatible';

const DEFAULT_CONTEXT_LIMIT = 128_000;

/** How this app names itself to provider gateways. */
const CLIENT_USER_AGENT = 'mimi/0.4.0';

/**
 * opencode's gateways ask clients to identify themselves with their own user agent and a
 * stable session id; Go refuses calls without `x-opencode-session`. The id is stable per
 * provider client, which is what routing and prompt caching need.
 */
function gatewayHeaders(baseURL: string | undefined, providerId: string | undefined, sessionId: string): Record<string, string> {
  // OpenCode Go is served from the same gateways; say so by provider id as well as host,
  // so a Go instance keeps the headers whatever address it was connected with.
  if (providerId !== 'opencode-go' && providerId !== 'opencode' && !providerId?.startsWith('opencode-go')) {
    if (!baseURL) return {};
    let hostname: string;
    try {
      hostname = new URL(baseURL).hostname;
    } catch {
      return {};
    }
    if (hostname !== 'opencode.ai' && !hostname.endsWith('.opencode.ai')) return {};
  }
  return { 'user-agent': CLIENT_USER_AGENT, 'x-opencode-session': sessionId };
}

/** Per-model options from the settings file, in the shape the AI SDK expects on a call. */
export function providerOptionsFor(info: ModelInfo): SharedProviderOptions | undefined {
  if (Object.keys(info.options).length === 0) return undefined;
  return { [info.ref.provider]: info.options } as SharedProviderOptions;
}

export function parseModelRef(ref: string): ModelRef {
  const slash = ref.indexOf('/');
  if (slash <= 0 || slash === ref.length - 1) {
    throw new Error(`Invalid model reference "${ref}". Expected "<provider>/<model>"`);
  }
  return { provider: ref.slice(0, slash), model: ref.slice(slash + 1) };
}

export function formatModelRef(ref: ModelRef): string {
  return `${ref.provider}/${ref.model}`;
}

function toCost(cost: ModelDef['cost']): ModelCost | null {
  if (cost?.input === undefined || cost.output === undefined) return null;
  const rates = (part: { input: number; output: number; cache_read?: number; cache_write?: number }) => ({
    input: part.input,
    output: part.output,
    cacheRead: part.cache_read ?? part.input,
    cacheWrite: part.cache_write ?? part.input,
  });
  return {
    ...rates({ ...cost, input: cost.input, output: cost.output }),
    over200k: cost.context_over_200k ? rates(cost.context_over_200k) : undefined,
    ...(cost.multipliers?.length ? { multipliers: cost.multipliers } : {}),
  };
}

function mergeModel(base: ModelDef | undefined, override: ModelDef | undefined): ModelDef {
  return {
    ...base,
    ...override,
    name: override?.name ?? base?.name,
    limit: { ...base?.limit, ...override?.limit },
    cost: base?.cost || override?.cost ? { ...base?.cost, ...override?.cost } : undefined,
    options: { ...base?.options, ...override?.options },
    provider: base?.provider || override?.provider ? { ...base?.provider, ...override?.provider } : undefined,
  };
}

/**
 * Resolves `provider/model` the way opencode does. Providers come from three layers:
 * the models.dev catalog, the `provider` block of the settings file, and providers the
 * user connected in the app (any OpenAI-compatible URL). A provider becomes usable
 * once it has a credential.
 */
export class ProviderRegistry {
  private readonly catalog: ModelCatalog;
  private readonly overrides: Settings['provider'];
  private readonly env: NodeJS.ProcessEnv;
  private readonly sources: RegistrySources;
  private readonly sdks = new Map<string, Promise<ProviderSdk>>();
  /** Stable gateway session per provider+URL, shared by the SDK client and the usage log so they record the same header. */
  private readonly gatewaySessions = new Map<string, string>();

  constructor(
    catalog: ModelCatalog,
    overrides: Settings['provider'],
    env: NodeJS.ProcessEnv = process.env,
    sources: RegistrySources = {},
  ) {
    this.catalog = catalog;
    this.overrides = overrides;
    this.env = env;
    this.sources = sources;
  }

  /** The merged definition of a provider; throws when nothing defines it. */
  describe(id: string): ResolvedProvider {
    const layers = [this.overrides[id], this.sources.extra?.()[id]].filter(
      (layer): layer is ProviderDef => layer !== undefined,
    );
    // A multi-key instance (`openai-2`) is defined by its canonical catalog id: that
    // entry supplies the models, limits and costs; the instance's own layer supplies
    // its name, URL, options and listed models.
    const canonical = layers.findLast((layer) => layer.canonical !== undefined)?.canonical;
    const catalogId = canonical && canonical !== id ? canonical : id;
    // Speech cards have built-in metadata, merged under the catalog so it and the user's
    // own settings still win.
    const base = withSpeechProvider(catalogId, this.catalog.provider(catalogId));
    if (!base && layers.length === 0) {
      throw new Error(
        `Unknown provider "${id}". Connect it in the app's settings (id, URL, API key), or define it under "provider" in the settings file.`,
      );
    }
    const last = <K extends keyof ProviderDef>(key: K) => layers.findLast((layer) => layer[key] !== undefined)?.[key];

    const npm = last('npm') ?? PREFERRED_NPM[catalogId] ?? base?.npm ?? CUSTOM_PROVIDER_NPM;
    const apiOverride = last('api');
    const models: Record<string, ModelDef> = { ...base?.models };
    for (const layer of layers) {
      for (const [modelId, def] of Object.entries(layer.models ?? {})) {
        models[modelId] = mergeModel(models[modelId], def);
      }
    }
    // Ids the provider listed (or the user typed in) are real models even without metadata.
    for (const modelId of this.sources.listed?.()[id] ?? []) models[modelId] ??= {} as ModelDef;
    // A base URL chosen in the settings file (or the app) is the user's intent: it replaces
    // per-model endpoints the catalog pinned, unless a layer pinned that model explicitly.
    if (apiOverride) {
      for (const [modelId, def] of Object.entries(models)) {
        if (!def.provider?.api) continue;
        const pinnedInLayer = layers.some((layer) => layer.models?.[modelId]?.provider?.api !== undefined);
        if (!pinnedInLayer) models[modelId] = { ...def, provider: { ...def.provider, api: apiOverride } };
      }
    }
    return {
      id,
      name: last('name') ?? base?.name ?? id,
      npm,
      // The catalog's base URL belongs to the catalog's package; a swapped-in SDK has its own
      // default — except the OpenAI-compatible swaps above, which need the vendor's fixed URL.
      api:
        apiOverride ??
        (npm === base?.npm ? base.api : npm === PREFERRED_NPM[catalogId] ? (PREFERRED_BASE_URL[catalogId] ?? base?.api) : undefined),
      env: last('env') ?? base?.env ?? [],
      options: Object.assign({}, base?.options, ...layers.map((layer) => layer.options)),
      models,
      ...(canonical && canonical !== id ? { canonical } : {}),
    };
  }

  /** Every provider of the models.dev catalog, for the "add provider" picker. */
  catalogProviders(): Array<{ id: string; name: string; baseURL: string | null }> {
    return this.catalog
      .providerIds()
      .flatMap((id) => {
        const provider = this.catalog.provider(id);
        return provider ? [{ id, name: provider.name ?? id, baseURL: provider.api ?? null }] : [];
      })
      .sort((a, b) => a.id.localeCompare(b.id));
  }

  /** Credential lookup order: settings file, stored credential, environment variable. */
  private apiKey(provider: ResolvedProvider): string | undefined {
    const configured = provider.options.apiKey;
    if (typeof configured === 'string' && configured) return configured;
    const stored = this.sources.auth?.get(provider.id);
    if (stored) return stored;
    for (const name of provider.env) {
      // Not keys, whatever order the catalog lists them in: Azure's resource name travels
      // as an option (the SDK also reads the env itself), and Bedrock's chain credentials
      // are for SigV4 — only its bearer token is an apiKey. The chain handles the rest.
      if (name === 'AZURE_RESOURCE_NAME') continue;
      if (
        provider.npm === '@ai-sdk/amazon-bedrock' &&
        ['AWS_ACCESS_KEY_ID', 'AWS_SECRET_ACCESS_KEY', 'AWS_REGION', 'AWS_SESSION_TOKEN'].includes(name)
      ) {
        continue;
      }
      if (this.env[name]) return this.env[name];
    }
    return undefined;
  }

  private toInfo(provider: ResolvedProvider, modelId: string, def: ModelDef | undefined): ModelInfo {
    // Price and limits, by source priority: what the user typed in the app wins, then what
    // the provider itself reported (cached in the user's data), then the public catalog
    // (merged with the settings file above). Unknown stays unknown — never a silent $0.
    const api = this.sources.providerPricing?.()[provider.id]?.[modelId];
    const user = this.sources.userPrices?.()[`${provider.id}/${modelId}`];
    const apiCost = !user && api?.cost ? toCost(api.cost) : null;
    const mergedCost = user || apiCost ? null : toCost(def?.cost);
    const cost: ModelCost | null = user
      ? {
          input: user.input,
          output: user.output,
          cacheRead: user.cacheRead ?? user.input,
          cacheWrite: user.cacheWrite ?? user.input,
        }
      : (apiCost ?? mergedCost);
    const costSource: CostSource | undefined = user ? 'user' : apiCost ? 'provider' : mergedCost ? 'catalog' : undefined;
    // A per-model override naming the vendor's own dedicated package that is not shipped
    // goes through the generic client at the vendor's fixed URL too. Another gateway's
    // model that pins that package keeps its dialect (and its URL) untouched.
    const modelNpm = def?.provider?.npm;
    const baseId = provider.canonical ?? provider.id.replace(/-\d+$/, '');
    const swappedNpm =
      modelNpm && PREFERRED_BASE_URL[baseId] !== undefined && UNBUNDLED_OPENAI_COMPATIBLE[modelNpm] === PREFERRED_BASE_URL[baseId]
        ? '@ai-sdk/openai-compatible'
        : undefined;
    const resolvedBaseURL = def?.provider?.api ?? provider.api ?? (swappedNpm ? UNBUNDLED_OPENAI_COMPATIBLE[modelNpm!] : undefined);
    const configuredHeaders: Record<string, string> =
      provider.options.headers && typeof provider.options.headers === 'object' && !Array.isArray(provider.options.headers)
        ? (Object.fromEntries(Object.entries(provider.options.headers as Record<string, unknown>).filter(([, value]) => typeof value === 'string')) as Record<string, string>)
        : {};
    const requestHeaders = { ...this.gatewayHeadersFor(resolvedBaseURL, provider.id), ...configuredHeaders };
    return {
      ref: { provider: provider.id, model: modelId },
      name: def?.name ?? modelId,
      type: def?.type,
      npm: swappedNpm ?? modelNpm ?? provider.npm,
      baseURL: resolvedBaseURL,
      // The provider's own limit replaces a catalog/hand-typed one, so compaction stops
      // triggering far earlier than the real window; `compaction.context_cap` still caps it.
      // A reported 0 means "no limit known" (image/video/speech models on models.dev),
      // so it falls through to the default instead of capping compaction at nothing.
      contextLimit: [api?.limit?.context, def?.limit?.context].find((value) => typeof value === 'number' && value > 0) ?? DEFAULT_CONTEXT_LIMIT,
      outputLimit: [api?.limit?.output, def?.limit?.output].find((value) => typeof value === 'number' && value > 0),
      cost,
      ...(costSource ? { costSource } : {}),
      imageInput: def?.modalities?.input.includes('image') ?? def?.attachment ?? false,
      toolCall: def?.tool_call ?? true,
      ...(def?.reasoning === undefined ? {} : { reasoning: def.reasoning }),
      textOutput: def?.modalities?.output.includes('text') ?? true,
      inputs: def?.modalities?.input,
      outputs: def?.modalities?.output,
      options: def?.options ?? {},
      ...(Object.keys(requestHeaders).length > 0 ? { requestHeaders } : {}),
    };
  }

  /** Metadata for a model; throws with suggestions when the id is not known. */
  info(ref: ModelRef): ModelInfo {
    const provider = this.describe(ref.provider);
    const def = provider.models[ref.model];
    if (!def && !this.catalog.isEmpty) {
      const known = Object.entries(provider.models)
        .filter(([, model]) => model.status !== 'deprecated')
        .map(([id]) => id);
      throw new Error(
        `Unknown model "${formatModelRef(ref)}". Known ${ref.provider} models: ${known.join(', ') || 'none'}. ` +
          `Refresh the provider's model list in the app's settings, or add the model under provider.${ref.provider}.models in the settings file.`,
      );
    }
    const info = this.toInfo(provider, ref.model, def);
    return ref.extra ? { ...info, options: { ...info.options, ...ref.extra } } : info;
  }

  /** True when the provider can be called: it has a credential, or needs none. */
  hasCredentials(providerId: string): boolean {
    const provider = this.describe(providerId);
    if (provider.npm === '@ai-sdk/amazon-bedrock') {
      // The AWS credential chain (environment, shared files, a named profile) counts.
      return (
        this.apiKey(provider) !== undefined ||
        typeof provider.options.profile === 'string' ||
        (typeof this.env.AWS_PROFILE === 'string' && this.env.AWS_PROFILE.trim() !== '') ||
        providerId in this.overrides ||
        providerId in (this.sources.extra?.() ?? {})
      );
    }
    return this.apiKey(provider) !== undefined || provider.env.length === 0;
  }

  /** The credential the provider would be called with, e.g. to re-list its models. */
  credentialFor(providerId: string): string | undefined {
    return this.apiKey(this.describe(providerId));
  }

  /**
   * Headers a model listing sends for this provider: the gateway identity the SDK client
   * sends (user-agent + the stable `x-opencode-session`), plus any configured provider
   * headers. Gateways that refuse calls without the session refuse the listing too, so
   * discovery must not go out bare. A provider instance that cannot be described yet
   * (a first connect, named by its catalog id in the request) still gets the gateway
   * headers by id/URL, with the catalog entry's configured headers.
   */
  discoveryHeaders(providerId: string, baseURL: string | undefined): Record<string, string> {
    let configured: Record<string, string> = {};
    for (const candidate of [providerId, providerId.replace(/-\d+$/, '')]) {
      try {
        const headers = this.describe(candidate).options.headers;
        if (headers && typeof headers === 'object' && !Array.isArray(headers)) {
          configured = Object.fromEntries(
            Object.entries(headers as Record<string, unknown>).filter(([, value]) => typeof value === 'string'),
          ) as Record<string, string>;
        }
        break;
      } catch {
        // Not described (yet): fall through to the stripped id, then to no configured headers.
      }
    }
    return { ...this.gatewayHeadersFor(baseURL, providerId), ...configured };
  }

  /** Gateway headers with this provider's stable session id (the same one the SDK client sends). */
  private gatewayHeadersFor(baseURL: string | undefined, providerId: string): Record<string, string> {
    const key = `${providerId}\n${baseURL ?? ''}`;
    let session = this.gatewaySessions.get(key);
    if (!session) {
      session = randomUUID();
      this.gatewaySessions.set(key, session);
    }
    return gatewayHeaders(baseURL, providerId, session);
  }

  private async loadSdk(provider: ResolvedProvider, npm: string, baseURL: string | undefined): Promise<ProviderSdk> {
    if (isAcpRuntime(npm)) {
      const make = this.sources.runtimeModel;
      if (!make) throw new Error(`"${provider.id}" runs a command-line agent, which this setup cannot start.`);
      return { languageModel: (modelId) => make(provider.id, modelId) };
    }
    if (provider.id === CHATGPT_PLAN_ID && this.sources.chatgptPlan) {
      // The plan's token is fetched per call (it expires), so the SDK gets a signing fetch, not a key.
      return createOpenAI({
        name: provider.id,
        apiKey: 'chatgpt-plan',
        baseURL: CHATGPT_PLAN_API,
        fetch: this.sources.chatgptPlan.authFetch,
      }) as unknown as ProviderSdk;
    }
    // The plan branch only when actually signed in AND no explicit key was given: a
    // COPILOT_GITHUB_TOKEN in the environment (or a key stored for this provider) is a
    // credential in its own right and must stay usable while the plan is not signed in.
    if (
      provider.id === COPILOT_PLAN_ID &&
      this.sources.copilotPlan?.connected &&
      this.apiKey(provider) === undefined
    ) {
      // Same shape: the Copilot session token is fetched per call, never stored as a key.
      // The model's own SDK package still decides the dialect when one ships with Mimi.
      const factory = (BUNDLED[npm] ?? createOpenAICompatible) as unknown as ProviderFactory;
      return factory({
        name: provider.id,
        apiKey: 'github-copilot',
        baseURL: baseURL ?? COPILOT_PLAN_API,
        fetch: this.sources.copilotPlan.authFetch,
      }) as unknown as ProviderSdk;
    }
    const isBedrock = npm === '@ai-sdk/amazon-bedrock';
    const apiKey = this.apiKey(provider);
    // Bedrock authenticates through the AWS credential chain (or a bearer token), so it
    // needs no API key of ours; every other provider with env vars does.
    if (!apiKey && provider.env.length > 0 && !isBedrock) {
      throw new Error(
        `No API key for ${provider.name}. Connect "${provider.id}" in the app's settings, or set ${provider.env.join(' or ')} in .env`,
      );
    }
    if (npm === CUSTOM_PROVIDER_NPM && !baseURL) {
      throw new Error(`Provider "${provider.id}" has no base URL. Set it in the app's settings.`);
    }

    let factory = BUNDLED[npm];
    if (!factory && isClaudeSubscription(npm)) {
      // Not part of Mimi: the user installs it (providers/claude-component.ts).
      const load = this.sources.claudeProvider ?? (() => loadClaudeModule(null));
      factory = (await load()).createClaudeCode as unknown as ProviderFactory;
    }
    if (!factory) {
      let module: Record<string, unknown>;
      try {
        module = (await import(npm)) as Record<string, unknown>;
      } catch {
        throw new Error(
          `Provider package "${npm}" (for ${provider.id}) is not installed. Run: npm install -w @mimi/core ${npm}`,
        );
      }
      const exportName = Object.keys(module).find((key) => key.startsWith('create'));
      if (!exportName) throw new Error(`"${npm}" does not export a provider factory`);
      factory = module[exportName] as ProviderFactory;
    }

    const configured = provider.options.headers;
    const headers = {
      ...this.gatewayHeadersFor(baseURL, provider.id),
      ...(configured && typeof configured === 'object' ? (configured as Record<string, string>) : {}),
    };
    const options: Record<string, unknown> = { ...provider.options };
    if (isBedrock) {
      // The SDK takes a credentialProvider function, not a profile name: resolve the
      // named profile from the shared AWS files here (a bearer apiKey still wins).
      // A profile/region the user did not set on the provider falls back to the AWS
      // environment (AWS_PROFILE / AWS_REGION), matching the SDK's own chain.
      const profile =
        (typeof options.profile === 'string' && options.profile.trim() ? options.profile : undefined) ??
        (this.env.AWS_PROFILE?.trim() || undefined);
      delete options.profile;
      if (profile && !apiKey) {
        options.credentialProvider = () => Promise.resolve(bedrockProfileCredentials(profile, this.env));
      }
      if (typeof options.region !== 'string' || !options.region) {
        const envRegion = this.env.AWS_REGION?.trim() || this.env.AWS_DEFAULT_REGION?.trim();
        if (envRegion) options.region = envRegion;
      }
    }

    return factory({
      name: provider.id,
      ...(baseURL ? { baseURL } : {}),
      ...options,
      ...(Object.keys(headers).length > 0 ? { headers } : {}),
      ...(apiKey ? { apiKey } : {}),
    });
  }

  /** Drops cached provider clients, so credentials changed at runtime are picked up. */
  reset(): void {
    this.sdks.clear();
    this.gatewaySessions.clear();
  }

  async languageModel(ref: ModelRef): Promise<LanguageModel> {
    const info = this.info(ref); // validates the model id
    return (await this.sdkFor(ref.provider, info)).languageModel(ref.model);
  }

  /**
   * An embedding model (knowledge bases). The catalog does not list embedding models,
   * so the id is not checked here; the provider answers if it is wrong.
   */
  async embeddingModel(ref: ModelRef): Promise<EmbeddingModel> {
    const provider = this.describe(ref.provider);
    const sdk = await this.sdkFor(ref.provider, this.toInfo(provider, ref.model, provider.models[ref.model]));
    const make = sdk.embeddingModel ?? sdk.textEmbeddingModel;
    if (!make) throw new Error(`Provider "${ref.provider}" has no embedding models; use e.g. google/gemini-embedding-001.`);
    return make.call(sdk, ref.model);
  }

  /**
   * A model that makes pictures, speech or video. The catalog lists few of them, so the id
   * is not checked here; the provider answers if it is wrong.
   */
  async mediaModel<T>(kind: 'image' | 'speech' | 'video', ref: ModelRef): Promise<T> {
    const provider = this.describe(ref.provider);
    const sdk = await this.sdkFor(ref.provider, this.toInfo(provider, ref.model, provider.models[ref.model]));
    const make = { image: sdk.imageModel, speech: sdk.speechModel, video: sdk.videoModel }[kind];
    if (!make) {
      const what = { image: 'pictures', speech: 'speech', video: 'videos' }[kind];
      throw new Error(`Provider "${ref.provider}" cannot make ${what}; pick a model of a provider that can (e.g. google).`);
    }
    return make.call(sdk, ref.model) as T;
  }

  /** One client per provider and API dialect: a gateway may serve models in several. */
  private sdkFor(providerId: string, info: ModelInfo): Promise<ProviderSdk> {
    const key = `${providerId}\n${info.npm}\n${info.baseURL ?? ''}`;
    let sdk = this.sdks.get(key);
    if (!sdk) {
      sdk = this.loadSdk(this.describe(providerId), info.npm, info.baseURL);
      this.sdks.set(key, sdk);
      sdk.catch(() => this.sdks.delete(key));
    }
    return sdk;
  }

  /** Providers that can be called, with the models to offer for each. */
  available(): Array<{ id: string; name: string; models: ModelInfo[] }> {
    const extra = this.sources.extra?.() ?? {};
    const listed = this.sources.listed?.() ?? {};
    const ids = new Set([
      ...this.catalog.providerIds(),
      ...Object.keys(SPEECH_PROVIDERS),
      ...Object.keys(this.overrides),
      ...Object.keys(extra),
    ]);
    const result: Array<{ id: string; name: string; models: ModelInfo[] }> = [];
    for (const id of ids) {
      let provider: ResolvedProvider;
      try {
        provider = this.describe(id);
      } catch {
        continue;
      }
      // Providers without any key requirement (local servers) only count when configured.
      const configured = id in this.overrides || id in extra;
      const bedrockReady = configured && provider.npm === '@ai-sdk/amazon-bedrock';
      if (!this.apiKey(provider) && !(configured && provider.env.length === 0) && !bedrockReady) continue;
      const offered = listed[id];
      const models = Object.entries(provider.models)
        .filter(([modelId, def]) => (offered ? offered.includes(modelId) : def.status !== 'deprecated'))
        .map(([modelId, def]) => this.toInfo(provider, modelId, def));
      result.push({ id, name: provider.name, models });
    }
    return result.sort((a, b) => a.id.localeCompare(b.id));
  }
}
