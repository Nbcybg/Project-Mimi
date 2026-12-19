/**
 * The providers Mimi offers as cards, in the order the settings screen shows them:
 * pay-as-you-go API keys first, then monthly plans, then servers on this machine.
 * Ids are models.dev catalog ids (verified against the catalog); `plan` entries whose
 * provider id differs from the card id name it in `providerId`, and the local entries
 * are the local-model servers of `runtimes/local-models.ts`.
 */
export type ProviderCategory = 'apikey' | 'plan' | 'local';

/** Extra connect-form behaviour a card needs beyond a plain API key. */
export type CuratedSpecial =
  | 'azure-resource-name'
  | 'bedrock-profile-region'
  | 'claude-agent'
  | 'chatgpt-plan'
  | 'copilot-plan'
  | 'opencode-go'
  | 'antigravity'
  | 'local-server';

export interface CuratedProvider {
  /** Catalog id, or the card's own id for the plan/local entries models.dev does not list that way. */
  id: string;
  name: string;
  category: ProviderCategory;
  /** devicons slug (`scripts/fetch-provider-logos.mjs`); null = the UI draws a monogram instead. */
  logoSlug: string | null;
  /** Where the user gets a key, when known. */
  keyUrl?: string;
  special?: CuratedSpecial;
  /** The provider id its models are saved under, when it is not the card id (`chatgpt` → `chatgpt-plan`). */
  providerId?: string;
  /** The runtime id an install button drives (`claude-plan`, `antigravity-cli`). */
  runtimeId?: string;
  /** Fixed API base URL for entries the catalog does not carry one for (or when it is the useful default). */
  baseURL?: string;
}

const apiKey = (
  id: string,
  name: string,
  logoSlug: string | null,
  extra: Partial<CuratedProvider> = {},
): CuratedProvider => ({ id, name, category: 'apikey', logoSlug, ...extra });

export const CURATED_PROVIDERS: readonly CuratedProvider[] = [
  // API key (pay as you go), in display order.
  apiKey('anthropic', 'Anthropic', 'anthropic-icon', { keyUrl: 'https://console.anthropic.com/settings/keys' }),
  apiKey('openai', 'OpenAI', 'openai-icon', { keyUrl: 'https://platform.openai.com/api-keys' }),
  apiKey('google', 'Google', 'google-gemini', { keyUrl: 'https://aistudio.google.com/apikey' }),
  apiKey('azure', 'Microsoft Azure', 'microsoft-azure', { special: 'azure-resource-name' }),
  apiKey('amazon-bedrock', 'Amazon Bedrock', 'aws-bedrock-icon', { special: 'bedrock-profile-region' }),
  apiKey('xai', 'xAI', 'xai', { keyUrl: 'https://console.x.ai/team/default/api-keys' }),
  apiKey('meta', 'Meta', 'meta-icon'),
  apiKey('zai', 'Z.AI', 'zai'),
  apiKey('deepseek', 'DeepSeek', 'deepseek', { keyUrl: 'https://platform.deepseek.com/api_keys' }),
  apiKey('nvidia', 'NVIDIA', 'nvidia'),
  apiKey('minimax', 'MiniMax', 'minimax-icon'),
  apiKey('moonshotai', 'Moonshot AI', 'moonshot-icon'),
  apiKey('alibaba', 'Alibaba Cloud', 'alibaba-cloud-icon'),
  apiKey('cohere', 'Cohere', 'cohere-icon'),
  apiKey('cerebras', 'Cerebras', 'cerebras-icon'),
  apiKey('chutes', 'Chutes', null),
  apiKey('digitalocean', 'DigitalOcean', 'digital-ocean'),
  apiKey('fireworks-ai', 'Fireworks AI', 'fireworks'),
  apiKey('groq', 'Groq', 'groq', { keyUrl: 'https://console.groq.com/keys' }),
  apiKey('huggingface', 'Hugging Face', 'hugging-face-icon'),
  apiKey('mistral', 'Mistral AI', 'mistral-ai-icon'),
  apiKey('ollama-cloud', 'Ollama Cloud', 'ollama-icon'),
  apiKey('openrouter', 'OpenRouter', 'openrouter-icon', { keyUrl: 'https://openrouter.ai/settings/keys' }),
  apiKey('orcarouter', 'OrcaRouter', null),
  apiKey('siliconflow', 'SiliconFlow', null),
  apiKey('vultr', 'Vultr', 'vultr-icon'),
  apiKey('venice', 'Venice AI', 'venice-icon'),
  apiKey('vercel', 'Vercel AI Gateway', 'vercel'),
  apiKey('opencode', 'OpenCode', 'opencode-icon'),
  apiKey('xiaomi', 'Xiaomi', null),
  apiKey('togetherai', 'Together AI', 'together'),
  apiKey('elevenlabs', 'ElevenLabs', null, { keyUrl: 'https://elevenlabs.io/app/settings/api-keys' }),
  apiKey('typecast', 'Typecast', null, { keyUrl: 'https://typecast.ai/developers/api/api-key' }),
  apiKey('byteplus-speech', 'BytePlus Seed Speech', null, { keyUrl: 'https://console.byteplus.com' }),

  // Monthly plans: the user's own subscription, no per-token key.
  {
    id: 'claude-agent',
    name: 'Claude Agent',
    category: 'plan',
    logoSlug: 'claude-icon',
    special: 'claude-agent',
    providerId: 'claude-subscription',
    runtimeId: 'claude-plan',
  },
  {
    id: 'chatgpt',
    name: 'ChatGPT',
    category: 'plan',
    logoSlug: 'openai-icon',
    special: 'chatgpt-plan',
    providerId: 'chatgpt-plan',
  },
  {
    id: 'github-copilot',
    name: 'GitHub Copilot',
    category: 'plan',
    logoSlug: 'github-copilot',
    special: 'copilot-plan',
    providerId: 'github-copilot',
    baseURL: 'https://api.githubcopilot.com',
  },
  {
    id: 'opencode-go',
    name: 'OpenCode Go',
    category: 'plan',
    logoSlug: 'opencode-icon',
    keyUrl: 'https://opencode.ai/console/go',
    special: 'opencode-go',
    providerId: 'opencode-go',
    baseURL: 'https://opencode.ai/inference/go/openai/v1',
  },
  {
    id: 'google-ultra',
    name: 'Google AI Ultra (Antigravity)',
    category: 'plan',
    logoSlug: 'google-gemini',
    special: 'antigravity',
    providerId: 'antigravity',
    runtimeId: 'antigravity-cli',
  },

  // Model servers on this machine.
  { id: 'ollama', name: 'Ollama', category: 'local', logoSlug: 'ollama-icon', special: 'local-server', providerId: 'ollama' },
  { id: 'lmstudio', name: 'LM Studio', category: 'local', logoSlug: 'lm-studio-icon', special: 'local-server', providerId: 'lmstudio' },
  { id: 'vllm', name: 'vLLM', category: 'local', logoSlug: 'vllm-icon', special: 'local-server', providerId: 'vllm' },
];

const BY_ID = new Map(CURATED_PROVIDERS.map((entry) => [entry.id, entry]));
/** Provider ids that are not card ids but belong to a card (`chatgpt-plan` → the `chatgpt` card). */
const BY_PROVIDER_ID = new Map(
  CURATED_PROVIDERS.filter((entry) => entry.providerId && entry.providerId !== entry.id).map((entry) => [entry.providerId!, entry]),
);
// The Claude ACP runtime is the same subscription surface as the Claude plan component.
BY_PROVIDER_ID.set('claude-acp', BY_ID.get('claude-agent')!);

/** The curated card a provider id belongs to, if any (its stored canonical wins). */
export function curatedForProvider(providerId: string, canonical?: string): CuratedProvider | undefined {
  if (canonical) {
    const byCanonical = BY_ID.get(canonical);
    if (byCanonical) return byCanonical;
  }
  const direct = BY_ID.get(providerId) ?? BY_PROVIDER_ID.get(providerId);
  if (direct) return direct;
  // An instance id (`openai-2`) whose file predates the stored canonical still belongs to its card.
  const suffix = /-(\d+)$/.exec(providerId);
  if (suffix) {
    const base = providerId.slice(0, -suffix[0].length);
    const byBase = BY_ID.get(base);
    if (byBase) return byBase;
  }
  return undefined;
}

/** One connected instance as the curated view lists it. */
export interface CuratedInstanceInput {
  id: string;
  name: string;
  connected: boolean;
  models: number;
  canonical?: string;
}

/** A curated card plus its connected instances, ready for `SettingsView.curated`. */
export interface CuratedViewEntry extends Omit<CuratedProvider, 'baseURL'> {
  instances: Array<{ id: string; name: string; connected: boolean; modelCount: number; canonical?: string }>;
  /** Catalog base URL, when the catalog (or the entry itself) knows one. */
  baseURL: string | null;
}

export function buildCuratedView(
  instances: readonly CuratedInstanceInput[],
  catalogBaseURL: (catalogId: string) => string | null,
): CuratedViewEntry[] {
  return CURATED_PROVIDERS.map((entry) => {
    const owned = instances
      .filter((instance) => curatedForProvider(instance.id, instance.canonical)?.id === entry.id)
      .sort((a, b) => a.id.localeCompare(b.id))
      .map((instance) => ({
        id: instance.id,
        name: instance.name,
        connected: instance.connected,
        modelCount: instance.models,
        ...(instance.canonical && instance.canonical !== instance.id ? { canonical: instance.canonical } : {}),
      }));
    return {
      ...entry,
      baseURL: entry.baseURL ?? catalogBaseURL(entry.id) ?? null,
      instances: owned,
    };
  });
}
