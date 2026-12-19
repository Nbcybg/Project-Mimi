import type { Capability } from '@mimi/shared';
import type { ImageModel, LanguageModel, SpeechModel } from 'ai';
import {
  type ModelInfo,
  type ModelRef,
  parseModelRef,
  type ProviderRegistry,
  type SamplingParams,
} from './registry.ts';
import { adapterByProvider } from './runtimes/adapters.ts';
import type { Settings } from './settings.ts';
import { ModelFailover } from './failover.ts';

/** The opencode-style model keys, usable globally (settings file) and per agent (frontmatter). */
export interface ModelSelection {
  model?: string;
  small_model?: string;
  vision_model?: string;
  transcript_model?: string;
  web_model?: string;
  image_model?: string;
  speech_model?: string;
  /** The speech engine's voice id for `speech_model`; a voice belongs to one engine, so it is not a model. */
  speech_voice?: string;
  video_model?: string;
}

/** Which rung of the web-model fallback (§7.3) a selection resolves to: the dedicated web
 *  model (saving), the configured small model (also saving), or the main chat model (no saving). */
export type WebModelSource = 'web_model' | 'small_model' | 'model';

/** The fallback status the settings screens show: `agent.web_model` → `defaults.web_model`
 *  → `small_model` (agent, then defaults) → `model`. */
export function webModelSource(agent: ModelSelection, defaults: ModelSelection): WebModelSource {
  if (agent.web_model || defaults.web_model) return 'web_model';
  if (agent.small_model || defaults.small_model) return 'small_model';
  return 'model';
}

/** Models that make media instead of text. */
export type MediaKind = 'image' | 'speech' | 'video';

/** What the rest of the core needs from the provider layer. */
export interface ModelService {
  /** Picks the model for a capability: agent override first, then the settings file. */
  resolve(capability: Capability, agent?: ModelSelection): ModelRef;
  /** The user's ordered backups when the chosen model is rate-limited or fails. */
  failover?: ModelFailover;
  info(ref: ModelRef): ModelInfo;
  languageModel(ref: ModelRef): Promise<LanguageModel>;
  /** A model that makes pictures, spoken audio or video; absent where no provider can. */
  mediaModel?(kind: MediaKind, ref: ModelRef): Promise<ImageModel | SpeechModel | VideoModel>;
}

/** The SDK's (experimental) video model type, as `experimental_generateVideo` takes it. */
export type VideoModel = Parameters<typeof import('ai').experimental_generateVideo>[0]['model'];

/** A named entry of the model pool: a model plus how to sample from it. */
export interface ModelPreset extends SamplingParams {
  model: string;
  /** Sent as `min_tokens` / `repetition_penalty`; only OpenAI-compatible servers (vLLM, OpenRouter…) read them. */
  minTokens?: number;
  repetitionPenalty?: number;
}

/** Turns a model string into a reference: a preset name is looked up, anything else is `provider/model`. */
export function resolveModelName(name: string, presets: Record<string, ModelPreset>): ModelRef {
  if (name.includes('/')) return parseModelRef(name);
  const preset = presets[name];
  if (!preset) {
    throw new Error(`Unknown model preset "${name}". Add it to the model pool, or use "<provider>/<model>".`);
  }
  const { model, minTokens, repetitionPenalty, ...params } = preset;
  const defined = Object.fromEntries(Object.entries(params).filter(([, value]) => value !== undefined));
  const extra = Object.fromEntries(
    Object.entries({ min_tokens: minTokens, repetition_penalty: repetitionPenalty }).filter(([, value]) => value !== undefined),
  );
  return {
    ...parseModelRef(model),
    ...(Object.keys(defined).length > 0 ? { params: defined } : {}),
    ...(Object.keys(extra).length > 0 ? { extra } : {}),
  };
}

export class ModelRouter implements ModelService {
  private readonly defaults: () => ModelSelection & { model: string };
  private readonly registry: ProviderRegistry;
  private readonly presets: () => Record<string, ModelPreset>;
  readonly failover: ModelFailover;

  /** `defaults` and `presets` may be functions, so changes made in the app apply without a restart. */
  constructor(
    defaults: Pick<Settings, keyof ModelSelection> | (() => ModelSelection & { model: string }),
    registry: ProviderRegistry,
    presets: () => Record<string, ModelPreset> = () => ({}),
  ) {
    this.defaults = typeof defaults === 'function' ? defaults : () => defaults;
    this.registry = registry;
    this.presets = presets;
    this.failover = new ModelFailover((name) => resolveModelName(name, presets()));
  }

  /**
   * chat -> `model`; summarize -> `small_model`; vision -> `vision_model`;
   * transcript -> `transcript_model`; web -> `web_model`, then `small_model`, then `model`
   * (§7.3: the small model is the cheap one the user already picked, so page reading saves
   * money even before a web model is set; only the last rung costs chat-model prices).
   * Anything unset falls back to the chat model, except
   * image / speech / video (`image_model`, `speech_model`, `video_model`): a chat model
   * cannot make those, so an unset one is an error that says where to set it.
   */
  resolve(capability: Capability, agent: ModelSelection = {}): ModelRef {
    const defaults = this.defaults();
    const chat = agent.model ?? defaults.model;
    const pick = (key: keyof ModelSelection) => agent[key] ?? defaults[key] ?? chat;
    const parse = (name: string) => resolveModelName(name, this.presets());
    switch (capability) {
      case 'chat':
        return parse(chat);
      case 'summarize': {
        // A CLI agent is slow to start and cannot use the memory writer's tools: when it is only
        // the chat model, summaries go to the app's default model if that is an API model.
        const chosen = parse(pick('small_model'));
        if (!(agent.small_model ?? defaults.small_model) && this.isRuntime(chosen)) {
          const fallback = parse(defaults.model);
          if (!this.isRuntime(fallback)) return fallback;
        }
        return chosen;
      }
      case 'vision':
        return parse(pick('vision_model'));
      case 'web': {
        const web = agent.web_model ?? defaults.web_model;
        if (web) return parse(web);
        const small = agent.small_model ?? defaults.small_model;
        if (small) return parse(small);
        return parse(chat);
      }
      case 'transcript': {
        // No transcript model chosen: prefer any connected model that can take audio
        // over the chat model, which usually cannot.
        const configured = agent.transcript_model ?? defaults.transcript_model;
        if (!configured) {
          const ears = this.registry
            .available()
            .flatMap((provider) => provider.models)
            .find(
              (model) =>
                model.inputs?.includes('audio') &&
                model.textOutput &&
                (model.type === undefined || model.type === 'chat' || model.type === 'transcription'),
            );
          if (ears) return ears.ref;
        }
        return parse(pick('transcript_model'));
      }
      case 'image':
      case 'speech':
      case 'video': {
        const key = `${capability}_model` as const;
        const name = agent[key] ?? defaults[key];
        if (!name) {
          const what = { image: 'pictures', speech: 'spoken audio', video: 'videos' }[capability];
          throw new Error(`No model makes ${what} yet: pick one under "${key}" in the agent's models or the app's default models.`);
        }
        return parse(name);
      }
    }
  }

  private isRuntime(ref: ModelRef): boolean {
    return adapterByProvider(ref.provider) !== undefined;
  }

  info(ref: ModelRef): ModelInfo {
    return this.registry.info(ref);
  }

  languageModel(ref: ModelRef): Promise<LanguageModel> {
    return this.registry.languageModel(ref);
  }

  mediaModel(kind: MediaKind, ref: ModelRef): Promise<ImageModel | SpeechModel | VideoModel> {
    return this.registry.mediaModel<ImageModel | SpeechModel | VideoModel>(kind, ref);
  }
}
