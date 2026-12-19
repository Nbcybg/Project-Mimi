import { createHash, randomUUID } from 'node:crypto';
import { generateSpeech, type SpeechModel } from 'ai';
import type { SpeechStyle } from '@mimi/shared';
import { type ModelInfo, type ModelRef, parseModelRef, type ProviderRegistry } from '../providers/registry.ts';
import { isSpeechModelInfo, speechBaseURL, speechKindOf } from '../providers/speech/providers.ts';
import { defaultVoice, listVoices, type SpeechVoice } from '../providers/speech/voices.ts';
import type { ModelSelection, ModelService } from '../providers/routing.ts';
import type { UsageLogger } from '../usage/logger.ts';
import type { SpeechCache } from './speech-cache.ts';

/** One vendor call gets this long in total before it is given up (combined with the caller's signal). */
export const VENDOR_SPEECH_TIMEOUT_MS = 180_000;

/** No speech model was chosen (or the chosen one cannot be resolved). */
export class SpeechModelMissingError extends Error {}
/** Today's spending limit is reached. */
export class SpeechBudgetError extends Error {}
/** Every vendor place is taken and none came free in time. */
export class SpeechBusyError extends Error {}
/** The request itself is wrong (an unknown agent, a model that is not a speech model). */
export class SpeechRequestError extends Error {}

export interface SpeakRequest {
  text: string;
  /** Who speaks; the app's default agent when left out. */
  agent?: string;
  /** A speech model to use instead of the agent's/app's choice (trying a voice in settings). */
  model?: string;
  /** The engine's voice id; overrides every saved choice. */
  voice?: string;
  style?: SpeechStyle;
  /** Free-form direction from the tool, added to the style words. */
  instructions?: string;
  signal?: AbortSignal;
  traceId?: string;
  /** Runs one vendor call inside the server's limit; the tool leaves it out. */
  limit?: <T>(run: () => Promise<T>) => Promise<T>;
}

export interface SpeakResult {
  audio: Uint8Array;
  mediaType: string;
  /** `provider/model` that spoke, for the `x-mimi-speech-model` header. */
  model: string;
  /** The voice actually sent (after the default fallback), when one was. */
  voice?: string;
  /** True when the audio came from the disk cache: no vendor call, no usage. */
  cached: boolean;
}

export interface SpeakDeps {
  models: ModelService;
  modelsOf(agent: string): ModelSelection;
  usage: UsageLogger;
  budgetCheck?: () => string | null;
  /** The app's default choices (settings file plus app settings). */
  appSelection?: () => ModelSelection;
  /** The agent that speaks when a request names none. */
  defaultAgent?: () => string | null;
  cache?: SpeechCache;
  /** How long one vendor call may take; the 180 s default is shortened in tests. */
  vendorTimeoutMs?: number;
}

/** The disk key: the model, voice, style, instructions and text, hashed. The text itself is never stored. */
export function speechCacheKey(input: { model: string; voice?: string; style?: SpeechStyle; instructions?: string; text: string }): string {
  const style = input.style
    ? JSON.stringify({
        emotion: input.style.emotion ?? '',
        tone: input.style.tone ?? '',
        voice: input.style.voice ?? '',
        speed: input.style.speed ?? '',
      })
    : '';
  return createHash('sha256')
    .update([input.model, input.voice ?? '', style, input.instructions ?? '', input.text].join('\n'))
    .digest('hex');
}

/** Bytes at `offset` are `expected` (a short header, not the whole file). */
function startsWith(audio: Uint8Array, expected: number[], offset = 0): boolean {
  return audio.length >= offset + expected.length && expected.every((byte, index) => audio[offset + index] === byte);
}

/**
 * The type of made audio from its first bytes, because vendors answer with what they
 * have (Gemini speaks WAV whatever was asked): RIFF/WAVE, Ogg, FLAC, or ID3 / an MPEG
 * frame sync. Unknown bytes keep what the SDK said, then mp3 as the requested format.
 */
export function audioMediaType(audio: Uint8Array, given?: string): string {
  if (startsWith(audio, [0x52, 0x49, 0x46, 0x46]) && startsWith(audio, [0x57, 0x41, 0x56, 0x45], 8)) return 'audio/wav';
  if (startsWith(audio, [0x4f, 0x67, 0x67, 0x53])) return 'audio/ogg';
  if (startsWith(audio, [0x66, 0x4c, 0x61, 0x43])) return 'audio/flac';
  if (startsWith(audio, [0x49, 0x44, 0x33])) return 'audio/mpeg';
  if (audio.length >= 2 && audio[0] === 0xff && ((audio[1] as number) & 0xe0) === 0xe0) return 'audio/mpeg';
  const fallback = given?.trim().toLowerCase();
  // The SDK names mp3 "audio/mp3" when it has no header to read; the API says audio/mpeg.
  if (fallback === 'audio/mp3' || fallback === 'audio/x-mp3' || fallback === 'audio/x-mpeg') return 'audio/mpeg';
  return fallback || 'audio/mpeg';
}

/** A vendor error that means "this voice does not exist", so the default voice may be tried. */
export function isMissingVoiceError(error: unknown): boolean {
  const name = (error as { name?: string } | undefined)?.name;
  if (name === 'AbortError' || name === 'TimeoutError') return false;
  const message = String((error as Error | undefined)?.message ?? '');
  if (!/voice/i.test(message)) return false;
  return /(not found|does not exist|doesn't exist|not exist|invalid|unknown|no such|missing|unrecognized|unsupported)/i.test(message);
}

/** At most `max` calls at once; the rest wait up to `waitMs` for a place, then are told it is busy. */
export class SpeechSlots {
  private active = 0;
  private queue: Array<{ grant(): void; timer: NodeJS.Timeout; signal?: AbortSignal; onAbort?: () => void }> = [];
  readonly max: number;
  readonly waitMs: number;

  constructor(max = 4, waitMs = 10_000) {
    this.max = max;
    this.waitMs = waitMs;
  }

  async run<T>(fn: () => Promise<T>, signal?: AbortSignal): Promise<T> {
    const release = await this.acquire(signal);
    try {
      return await fn();
    } finally {
      release();
    }
  }

  private acquire(signal?: AbortSignal): Promise<() => void> {
    const place = (): (() => void) => {
      this.active++;
      let released = false;
      return () => {
        if (released) return;
        released = true;
        this.active--;
        this.queue.shift()?.grant();
      };
    };
    if (this.active < this.max && this.queue.length === 0) return Promise.resolve(place());
    return new Promise((resolve, reject) => {
      const entry: { grant(): void; timer: NodeJS.Timeout; signal?: AbortSignal; onAbort?: () => void } = {
        grant: () => {
          cleanup();
          resolve(place());
        },
        timer: undefined as unknown as NodeJS.Timeout,
        ...(signal ? { signal } : {}),
      };
      const cleanup = () => {
        clearTimeout(entry.timer);
        if (entry.onAbort) signal?.removeEventListener('abort', entry.onAbort);
        this.queue = this.queue.filter((item) => item !== entry);
      };
      const onAbort = () => {
        cleanup();
        reject(Object.assign(new Error('This operation was aborted'), { name: 'AbortError' }));
      };
      entry.onAbort = onAbort;
      entry.timer = setTimeout(() => {
        cleanup();
        reject(new SpeechBusyError('The speech service is busy right now; try again in a moment.'));
      }, this.waitMs);
      if (signal?.aborted) {
        onAbort();
        return;
      }
      signal?.addEventListener('abort', onAbort, { once: true });
      this.queue.push(entry);
    });
  }
}

/** Model metadata for the usage log; a model the catalog does not list is logged without a price. */
function infoOf(models: ModelService, ref: ModelRef): ModelInfo {
  try {
    return models.info(ref);
  } catch {
    return {
      ref,
      name: ref.model,
      npm: '',
      baseURL: undefined,
      contextLimit: 0,
      outputLimit: undefined,
      cost: null,
      imageInput: false,
      toolCall: false,
      textOutput: false,
      options: {},
    };
  }
}

/**
 * Speaks text with the agent's speech model (or the app's), through the shared voice
 * choice, budget check and disk cache. Used by both the `text_to_speech` tool and
 * `POST /api/speech`, so the two can never drift apart.
 */
export async function speak(deps: SpeakDeps, request: SpeakRequest): Promise<SpeakResult> {
  const overBudget = deps.budgetCheck?.();
  if (overBudget) throw new SpeechBudgetError(overBudget);

  const agentName = request.agent?.trim() || deps.defaultAgent?.() || '';
  if (!agentName) throw new SpeechRequestError('No agent is available to speak.');
  let agentSelection: ModelSelection;
  try {
    agentSelection = deps.modelsOf(agentName);
  } catch (error) {
    throw new SpeechRequestError((error as Error).message);
  }
  const appSelection = deps.appSelection?.() ?? {};

  let ref: ModelRef;
  if (request.model?.trim()) {
    try {
      ref = parseModelRef(request.model.trim());
    } catch (error) {
      throw new SpeechRequestError((error as Error).message);
    }
  } else {
    try {
      ref = deps.models.resolve('speech', agentSelection);
    } catch (error) {
      throw new SpeechModelMissingError((error as Error).message);
    }
  }
  const info = deps.models.info(ref);
  if (request.model && !isSpeechModelInfo(info)) {
    throw new SpeechRequestError(`"${request.model}" is not a speech model.`);
  }
  const kind = speechKindOf(info.npm);
  let engineDefault = kind ? defaultVoice(kind, ref.model) : undefined;

  // A voice belongs to one engine, so a saved one counts only when its model is the one
  // speaking: an explicit model (trying a voice in settings) takes only its own default,
  // and the agent's voice needs the agent's resolved speech model to be this one.
  const tryingModel = !!request.model?.trim();
  const sameRef = (other: ModelRef | undefined) => other !== undefined && other.provider === ref.provider && other.model === ref.model;
  const agentRef = (() => {
    try {
      return deps.models.resolve('speech', agentSelection);
    } catch {
      return undefined;
    }
  })();
  const appRef = (() => {
    try {
      return deps.models.resolve('speech', appSelection);
    } catch {
      return undefined;
    }
  })();
  const savedVoice =
    request.voice?.trim() ||
    (!tryingModel && sameRef(agentRef) ? agentSelection.speech_voice?.trim() : undefined) ||
    (!tryingModel && sameRef(appRef) ? appSelection.speech_voice?.trim() : undefined);
  // An engine whose default comes from its voice list (Typecast) must know it before the
  // cache key is hashed: the same request a moment later would otherwise miss the cache
  // and be paid for twice. One list, cached for a day; if it cannot be read, carry on.
  if (!savedVoice && !engineDefault && deps.models.mediaModel) {
    try {
      const model = (await deps.models.mediaModel('speech', ref)) as { resolveDefaultVoice?: () => Promise<string | undefined> };
      engineDefault = await model.resolveDefaultVoice?.();
    } catch {
      // No default known: the call asks the vendor itself, as before.
    }
  }
  const voice = savedVoice || engineDefault;

  const style = request.style ?? {};
  const instructions =
    [style.emotion, style.tone, style.voice, request.instructions]
      .map((part) => part?.trim())
      .filter((part): part is string => !!part)
      .join(', ') || undefined;
  const speed = typeof style.speed === 'number' && Number.isFinite(style.speed) ? style.speed : undefined;

  const modelId = `${ref.provider}/${ref.model}`;
  const startedAt = Date.now();
  const vendorTimeoutMs = deps.vendorTimeoutMs ?? VENDOR_SPEECH_TIMEOUT_MS;
  let spokenVoice: string | undefined = voice;
  let sdkMediaType: string | undefined;
  const produce = async (signal: AbortSignal): Promise<Uint8Array> => {
    if (!deps.models.mediaModel) throw new Error('Making media is not available here.');
    const model = (await deps.models.mediaModel('speech', ref)) as SpeechModel;
    const call = async (withVoice: string | undefined, vendorSignal: AbortSignal): Promise<Uint8Array> => {
      const result = await generateSpeech({
        model,
        text: request.text,
        outputFormat: 'mp3',
        ...(withVoice ? { voice: withVoice } : {}),
        ...(instructions ? { instructions } : {}),
        ...(speed !== undefined ? { speed } : {}),
        abortSignal: vendorSignal,
      });
      sdkMediaType = result.audio.mediaType;
      return result.audio.uint8Array;
    };
    // The vendor SDK has no limit of its own: each call gets 180 s, or the caller's signal, whichever ends first.
    const callWithinLimit = async (withVoice: string | undefined): Promise<Uint8Array> => {
      const timeout = AbortSignal.timeout(vendorTimeoutMs);
      const vendorSignal = AbortSignal.any([signal, timeout]);
      try {
        return await call(withVoice, vendorSignal);
      } catch (error) {
        const name = (error as { name?: string } | undefined)?.name;
        if (timeout.aborted && !signal.aborted && (name === 'AbortError' || name === 'TimeoutError')) {
          throw new Error(`The speech vendor did not answer within ${vendorTimeoutMs / 1000} s.`);
        }
        throw error;
      }
    };
    const limited = <T>(run: () => Promise<T>) => (request.limit ? request.limit(run) : run());
    let audio: Uint8Array;
    let usedVoice = voice;
    try {
      audio = await limited(() => callWithinLimit(usedVoice));
    } catch (error) {
      // A stale saved voice must not silence the agent: ask once more with the engine's default.
      if (!voice || !engineDefault || voice === engineDefault || !isMissingVoiceError(error)) throw error;
      usedVoice = engineDefault;
      audio = await limited(() => callWithinLimit(usedVoice));
    }
    spokenVoice = usedVoice;
    // One vendor call, one usage row, even when several requests shared it.
    deps.usage.logCall({
      runId: null,
      traceId: request.traceId ?? randomUUID(),
      agent: agentName,
      kind: 'speech',
      model: infoOf(deps.models, ref),
      inputTokens: 0,
      outputTokens: 0,
      cachedTokens: 0,
      durationMs: Date.now() - startedAt,
    });
    return audio;
  };

  const outcome = deps.cache
    ? await deps.cache.share(speechCacheKey({ model: modelId, voice, style, instructions, text: request.text }), produce, request.signal)
    : { audio: await produce(request.signal ?? new AbortController().signal), cached: false };

  return {
    audio: outcome.audio,
    // Read from the bytes, so a cached answer keeps its type too; the SDK's own type is the fallback.
    mediaType: audioMediaType(outcome.audio, sdkMediaType),
    model: modelId,
    ...(spokenVoice ? { voice: spokenVoice } : {}),
    cached: outcome.cached,
  };
}

/** The voices of one speech model, Thai first, for the voice picker. */
export async function listSpeechVoices(
  deps: {
    models: ModelService;
    registry: ProviderRegistry;
    modelsOf?: (agent: string) => ModelSelection;
    defaultAgent?: () => string | null;
  },
  request: { agent?: string; model?: string } = {},
): Promise<{ model: string; voices: SpeechVoice[] }> {
  let ref: ModelRef;
  if (request.model?.trim()) ref = parseModelRef(request.model.trim());
  else {
    const agentName = request.agent?.trim() || deps.defaultAgent?.() || '';
    const selection = (() => {
      try {
        return agentName && deps.modelsOf ? deps.modelsOf(agentName) : undefined;
      } catch {
        return undefined;
      }
    })();
    try {
      ref = deps.models.resolve('speech', selection ?? {});
    } catch (error) {
      throw new SpeechModelMissingError((error as Error).message);
    }
  }
  const info = deps.models.info(ref);
  const kind = speechKindOf(info.npm);
  if (!kind) throw new SpeechRequestError(`"${ref.provider}/${ref.model}" is not a speech engine with a voice list.`);
  const voices = await listVoices({
    provider: kind,
    model: ref.model,
    apiKey: deps.registry.credentialFor(ref.provider),
    // The settings file's options.baseURL is where speaking goes too; the catalog's
    // address is only the fallback when nothing is configured.
    baseURL: speechBaseURL(deps.registry.describe(ref.provider), info.baseURL),
  });
  return { model: `${ref.provider}/${ref.model}`, voices };
}
