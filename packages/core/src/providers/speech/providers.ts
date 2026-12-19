import type { ModelDef, ProviderDef } from '../settings.ts';
import {
  ELEVENLABS_MODELS,
  SEED_BASE_URL,
  SEED_MODELS,
  type SpeechFetch,
  TYPECAST_BASE_URL,
  TYPECAST_MODELS,
} from './shared.ts';
import { listVoices } from './voices.ts';

const speechModel = (): ModelDef => ({ type: 'speech', modalities: { input: ['text'], output: ['audio'] } });
const models = (ids: readonly string[]): Record<string, ModelDef> => Object.fromEntries(ids.map((id) => [id, speechModel()]));

/**
 * Metadata for the speech cards, known even when models.dev does not list them.
 * A model is speech only: text in, audio out, so it can never be picked as a chat model.
 */
export const SPEECH_PROVIDERS: Record<string, ProviderDef> = {
  elevenlabs: {
    name: 'ElevenLabs',
    npm: '@ai-sdk/elevenlabs',
    env: ['ELEVENLABS_API_KEY'],
    models: models(ELEVENLABS_MODELS),
  },
  typecast: {
    name: 'Typecast',
    npm: 'mimi:typecast',
    api: TYPECAST_BASE_URL,
    env: ['TYPECAST_API_KEY'],
    models: models(TYPECAST_MODELS),
  },
  'byteplus-speech': {
    name: 'BytePlus Seed Speech',
    npm: 'mimi:seed-tts-3',
    api: SEED_BASE_URL,
    env: ['BYTEPLUS_VOICE_API_KEY'],
    models: models(SEED_MODELS),
  },
};

/**
 * The built-in definition under the catalog's (models merged, catalog fields winning),
 * so catalog data and then the user's own settings still win over it.
 */
export function withSpeechProvider(id: string, catalog: ProviderDef | undefined): ProviderDef | undefined {
  const builtin = SPEECH_PROVIDERS[id];
  if (!builtin) return catalog;
  if (!catalog) return builtin;
  return {
    name: catalog.name ?? builtin.name,
    npm: catalog.npm ?? builtin.npm,
    api: catalog.api ?? builtin.api,
    env: catalog.env ?? builtin.env,
    options: { ...builtin.options, ...catalog.options },
    models: { ...builtin.models, ...catalog.models },
  };
}

/** Which speech connector an SDK package belongs to. */
export function speechKindOf(npm: string): 'elevenlabs' | 'typecast' | 'byteplus-speech' | undefined {
  if (npm === '@ai-sdk/elevenlabs') return 'elevenlabs';
  if (npm === 'mimi:typecast') return 'typecast';
  if (npm === 'mimi:seed-tts-3') return 'byteplus-speech';
  return undefined;
}

/**
 * Whether a model can make speech: the catalog says so (its type, or that it outputs
 * audio), or its provider is one of the speech connectors.
 */
export function isSpeechModelInfo(info: { type?: string; npm: string; outputs?: string[] }): boolean {
  if (info.type === 'speech') return true;
  if (info.outputs?.includes('audio')) return true;
  return speechKindOf(info.npm) !== undefined;
}

/**
 * The address a speech provider is really called at: `options.baseURL` from the settings
 * file wins over the catalog's, the way the registry's SDK setup spreads options last.
 */
export function speechBaseURL(
  provider: { api?: string; options?: Record<string, unknown> },
  fallback?: string,
): string | undefined {
  const configured = provider.options?.baseURL;
  if (typeof configured === 'string' && configured.trim()) return configured.trim();
  return fallback ?? provider.api;
}

/**
 * Checks a speech key the way connecting does: through the voices endpoint where the
 * vendor has one, and not at all for BytePlus (it has no list endpoint to ask).
 */
export async function checkSpeechKey(options: {
  provider: 'elevenlabs' | 'typecast' | 'byteplus-speech';
  model: string;
  apiKey?: string;
  baseURL?: string;
  fetch?: SpeechFetch;
}): Promise<void> {
  if (options.provider === 'byteplus-speech') return;
  await listVoices(options);
}
