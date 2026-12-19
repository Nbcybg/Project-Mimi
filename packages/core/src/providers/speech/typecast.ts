import type { SharedV4Warning, SpeechModelV4 } from '@ai-sdk/provider';
import {
  asRecord,
  callSignal,
  clamp,
  iso639v3,
  joinBytes,
  networkError,
  requestHeaders,
  splitText,
  type SpeechFetch,
  TYPECAST_BASE_URL,
  unsupported,
} from './shared.ts';
import { defaultVoice, listVoices } from './voices.ts';

/** The vendor caps one request at this many characters; longer text is sent in pieces. */
const MAX_TEXT = 2000;

export interface TypecastSettings {
  apiKey: string;
  baseURL?: string;
  fetch?: SpeechFetch;
}

interface TypecastConfig {
  apiKey: string;
  baseURL: string;
  fetch?: SpeechFetch;
}

/** Emotion words the vendor's preset names understand, English and Thai. */
const PRESET_WORDS: Array<{ preset: string; words: string[] }> = [
  { preset: 'happy', words: ['happy', 'ดีใจ'] },
  { preset: 'sad', words: ['sad', 'เศร้า'] },
  { preset: 'angry', words: ['angry', 'โกรธ'] },
  { preset: 'whisper', words: ['whisper', 'กระซิบ'] },
];

function containsWord(text: string, word: string): boolean {
  if (!/^[a-z]+$/i.test(word)) return text.includes(word);
  return new RegExp(`\\b${word}\\b`, 'i').test(text);
}

function emotionPreset(instructions: string): string | undefined {
  return PRESET_WORDS.find((entry) => entry.words.some((word) => containsWord(instructions, word)))?.preset;
}

function emotionIntensity(value: unknown): number | undefined {
  return typeof value === 'number' && Number.isFinite(value) ? clamp(value, 0, 2) : undefined;
}

function typecastPrompt(
  model: string,
  instructions: string | undefined,
  providerOptions: Record<string, unknown> | undefined,
  warnings: SharedV4Warning[],
): Record<string, unknown> | undefined {
  if (!instructions?.trim()) return undefined;
  const preset = emotionPreset(instructions);
  // v21 knows four presets only; v30/v31 also know whisper and use `emotion_type`.
  const older = /v21/i.test(model);
  if (!preset || (older && preset === 'whisper')) {
    warnings.push(
      unsupported(
        'instructions',
        !preset
          ? 'Typecast could not map the instructions to an emotion preset; they were ignored.'
          : `Typecast ${model} has no "whisper" emotion; the instructions were ignored.`,
      ),
    );
    return undefined;
  }
  const intensity = emotionIntensity(providerOptions?.emotionIntensity ?? providerOptions?.emotion_intensity);
  return older
    ? { emotion_preset: preset, ...(intensity === undefined ? {} : { emotion_intensity: intensity }) }
    : { emotion_type: 'preset', emotion_preset: preset, ...(intensity === undefined ? {} : { emotion_intensity: intensity }) };
}

async function typecastHttpError(response: Response): Promise<Error> {
  let data: Record<string, unknown> | undefined;
  try {
    data = asRecord(JSON.parse(await response.text()));
  } catch {
    // Not JSON: the status is still the answer.
  }
  const code = typeof data?.error_code === 'string' ? data.error_code : undefined;
  const message = typeof data?.message === 'string' ? data.message : undefined;
  const detail = typeof data?.detail === 'string' ? data.detail : undefined;
  const errors = Array.isArray(data?.errors)
    ? data.errors.flatMap((entry) => {
        if (typeof entry === 'string') return [entry];
        const text = asRecord(entry)?.message;
        return typeof text === 'string' ? [text] : [];
      })
    : [];
  const described = [code, message, detail, ...errors].filter((part): part is string => !!part);
  return new Error(`Typecast speech request failed (HTTP ${response.status})${described.length > 0 ? `: ${described.join(' · ')}` : ''}`);
}

/** The voice list with this connector's own key, address and fetch (cached for a day by `voices.ts`). */
function listTypecastVoices(config: TypecastConfig, model: string) {
  return listVoices({
    provider: 'typecast',
    model,
    apiKey: config.apiKey,
    baseURL: config.baseURL,
    ...(config.fetch ? { fetch: config.fetch } : {}),
  });
}

/** The voice for a call: the given one, the cached default, or the vendor's built-in default. */
async function typecastVoice(config: TypecastConfig, model: string): Promise<string> {
  const known = defaultVoice('typecast', model);
  if (known) return known;
  const voices = await listTypecastVoices(config, model);
  // The list keeps the vendor's order, so its first entry may be the account's cloned
  // voice; the default is the first built-in one, exactly as the list's cache records it.
  const chosen = defaultVoice('typecast', model) ?? voices[0]?.id;
  if (!chosen) throw new Error('Typecast returned no voices: give a voice id with the call.');
  return chosen;
}

class TypecastSpeechModel implements SpeechModelV4 {
  readonly specificationVersion = 'v4' as const;
  readonly provider = 'typecast.speech';
  readonly modelId: string;
  private readonly config: TypecastConfig;

  constructor(modelId: string, config: TypecastConfig) {
    this.modelId = modelId;
    this.config = config;
  }

  /**
   * The voice a call without one uses: the first built-in voice of the list. It reads
   * (and caches) the list once, so a caller can know it before hashing a cache key.
   */
  async resolveDefaultVoice(): Promise<string | undefined> {
    const known = defaultVoice('typecast', this.modelId);
    if (known) return known;
    const voices = await listTypecastVoices(this.config, this.modelId);
    return defaultVoice('typecast', this.modelId) ?? voices[0]?.id;
  }

  async doGenerate(options: Parameters<SpeechModelV4['doGenerate']>[0]): Promise<Awaited<ReturnType<SpeechModelV4['doGenerate']>>> {
    const warnings: SharedV4Warning[] = [];
    if (options.outputFormat && !/^mp3/i.test(options.outputFormat)) {
      warnings.push(unsupported('outputFormat', `Typecast speech is requested as mp3; "${options.outputFormat}" was ignored.`));
    }
    const language = (() => {
      const wanted = options.language?.trim();
      if (!wanted || wanted.toLowerCase() === 'auto') return undefined;
      const code = iso639v3(wanted);
      if (!code) warnings.push(unsupported('language', `Typecast does not know the language code "${wanted}"; it will detect the language.`));
      return code;
    })();
    const prompt = typecastPrompt(this.modelId, options.instructions, options.providerOptions?.typecast, warnings);
    const output: Record<string, unknown> = { audio_format: 'mp3' };
    if (options.speed !== undefined) output.audio_tempo = clamp(options.speed, 0.5, 2);

    const voice = options.voice?.trim() || (await typecastVoice(this.config, this.modelId));
    const headers = {
      'X-API-KEY': this.config.apiKey,
      'content-type': 'application/json',
      ...requestHeaders(options.headers),
    };
    const audio: Uint8Array[] = [];
    for (const text of splitText(options.text, MAX_TEXT)) {
      // Each piece gets its own 60 s limit: a long text is not cut short by the pieces before it.
      const signal = callSignal(options.abortSignal);
      const body = {
        voice_id: voice,
        text,
        model: this.modelId,
        ...(language ? { language } : {}),
        ...(prompt ? { prompt } : {}),
        output,
      };
      const response = await this.call(`${this.config.baseURL}/v1/text-to-speech`, {
        method: 'POST',
        headers,
        body: JSON.stringify(body),
        signal,
      });
      audio.push(new Uint8Array(await response.arrayBuffer()));
    }
    return {
      audio: joinBytes(audio),
      warnings,
      response: { timestamp: new Date(), modelId: this.modelId },
    };
  }

  private async call(url: string, init: RequestInit): Promise<Response> {
    let response: Response;
    try {
      response = await (this.config.fetch ?? fetch)(url, init);
    } catch (error) {
      throw networkError('Typecast', error);
    }
    if (!response.ok) throw await typecastHttpError(response);
    return response;
  }
}

/** Typecast text-to-speech, as an AI SDK provider (speech models only). */
export function createTypecast(settings: TypecastSettings) {
  const baseURL = (settings.baseURL?.trim() || TYPECAST_BASE_URL).replace(/\/+$/, '');
  const config: TypecastConfig = {
    apiKey: settings.apiKey,
    baseURL,
    ...(settings.fetch ? { fetch: settings.fetch } : {}),
  };
  return {
    specificationVersion: 'v4' as const,
    speechModel: (modelId: string): SpeechModelV4 => new TypecastSpeechModel(modelId, config),
  };
}
