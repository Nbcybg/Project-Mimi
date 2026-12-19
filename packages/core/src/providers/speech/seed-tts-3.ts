import { randomUUID } from 'node:crypto';
import type { SharedV4Warning, SpeechModelV4 } from '@ai-sdk/provider';
import {
  asRecord,
  callSignal,
  clamp,
  joinBytes,
  networkError,
  requestHeaders,
  SEED_BASE_URL,
  splitText,
  type SpeechFetch,
  unsupported,
} from './shared.ts';
import { defaultVoice } from './voices.ts';

/** The vendor caps one request at this many characters; longer text is sent in pieces. */
const MAX_TEXT = 10_000;

export interface SeedTtsSettings {
  apiKey: string;
  baseURL?: string;
  fetch?: SpeechFetch;
}

interface SeedTtsConfig {
  apiKey: string;
  baseURL: string;
  fetch?: SpeechFetch;
}

/** A vendor error, from a non-200 body or from an `error` event mid-stream. */
function seedError(error: unknown, status?: number): Error {
  const record = asRecord(error);
  const type = typeof record?.type === 'string' ? record.type : undefined;
  const code = typeof record?.code === 'string' ? record.code : undefined;
  const message = typeof record?.message === 'string' ? record.message : undefined;
  const param = typeof record?.param === 'string' && record.param ? record.param : undefined;
  const requestId = typeof record?.request_id === 'string' && record.request_id ? record.request_id : undefined;
  const label = [type, code].filter((part): part is string => !!part).join('/');
  const described = [label, message, param ? `param: ${param}` : undefined, requestId ? `request_id: ${requestId}` : undefined].filter(
    (part): part is string => !!part,
  );
  return new Error(
    `BytePlus Seed Speech request failed${status === undefined ? '' : ` (HTTP ${status})`}${described.length > 0 ? `: ${described.join(' · ')}` : ''}`,
  );
}

async function seedHttpError(response: Response): Promise<Error> {
  let payload: unknown;
  try {
    payload = JSON.parse(await response.text());
  } catch {
    payload = undefined;
  }
  return seedError(asRecord(payload)?.error, response.status);
}

class SeedTtsSpeechModel implements SpeechModelV4 {
  readonly specificationVersion = 'v4' as const;
  readonly provider = 'byteplus-speech.speech';
  readonly modelId: string;
  private readonly config: SeedTtsConfig;

  constructor(modelId: string, config: SeedTtsConfig) {
    this.modelId = modelId;
    this.config = config;
  }

  async doGenerate(options: Parameters<SpeechModelV4['doGenerate']>[0]): Promise<Awaited<ReturnType<SpeechModelV4['doGenerate']>>> {
    const warnings: SharedV4Warning[] = [];
    if (options.outputFormat && !/^mp3/i.test(options.outputFormat)) {
      warnings.push(unsupported('outputFormat', `BytePlus Seed Speech is requested as mp3; "${options.outputFormat}" was ignored.`));
    }

    const voiceSettings: Record<string, unknown> = {};
    if (options.speed !== undefined) voiceSettings.speed = clamp(options.speed, 0.5, 2);
    const extra = asRecord(options.providerOptions?.['byteplus-speech']);
    if (typeof extra?.volume === 'number') voiceSettings.volume = clamp(extra.volume, 0.5, 2);
    if (typeof extra?.pitch === 'number') voiceSettings.pitch = clamp(extra.pitch, -12, 12);
    if (options.instructions) voiceSettings.instructions = [options.instructions];

    const voice = options.voice?.trim() || defaultVoice('byteplus-speech', this.modelId) || '';
    if (!voice) throw new Error('BytePlus Seed Speech needs a voice id.');
    const audio: Uint8Array[] = [];
    for (const text of splitText(options.text, MAX_TEXT)) {
      // Each piece gets its own 60 s limit: a long text is not cut short by the pieces before it.
      const signal = callSignal(options.abortSignal);
      const body = {
        text,
        model_id: this.modelId,
        language_code: options.language?.trim() || 'auto',
        output_format: { format: 'mp3', sample_rate: 24_000, bit_rate: 64_000 },
        ...(Object.keys(voiceSettings).length > 0 ? { voice_settings: voiceSettings } : {}),
      };
      audio.push(await this.stream(voice, body, options.headers, signal));
    }
    return {
      audio: joinBytes(audio),
      warnings,
      response: { timestamp: new Date(), modelId: this.modelId },
    };
  }

  /** One streaming call: JSONL events, the audio base64 in `audio` events. */
  private async stream(
    voice: string,
    body: unknown,
    extraHeaders: Record<string, string | undefined> | undefined,
    signal: AbortSignal,
  ): Promise<Uint8Array> {
    const url = `${this.config.baseURL}/api/v3/text-to-speech/${encodeURIComponent(voice)}/streaming`;
    const response = await this.call(url, {
      method: 'POST',
      headers: {
        'X-Api-Key': this.config.apiKey,
        'content-type': 'application/json',
        'X-Request-Id': randomUUID(),
        ...requestHeaders(extraHeaders),
      },
      body: JSON.stringify(body),
      signal,
    });
    if (!response.body) throw new Error('BytePlus Seed Speech answered without a body.');

    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    const audio: Uint8Array[] = [];
    let buffer = '';
    let final = false;
    // Returns true once the final event arrived.
    const handle = (line: string): boolean => {
      if (!line.trim()) return false;
      let event: Record<string, unknown>;
      try {
        event = asRecord(JSON.parse(line)) ?? {};
      } catch {
        throw new Error('BytePlus Seed Speech sent a malformed stream line.');
      }
      if (event.event === 'audio') {
        // Each event is its own base64 string: decode it alone, then join the bytes in order.
        if (typeof event.audio === 'string' && event.audio) audio.push(new Uint8Array(Buffer.from(event.audio, 'base64')));
        return false;
      }
      if (event.event === 'final') {
        final = true;
        return true;
      }
      if (event.event === 'error') throw seedError(event.error);
      return false; // `ready` and anything unknown
    };

    try {
      while (!final) {
        const { done, value } = await reader.read();
        if (done) break;
        // stream: true keeps a UTF-8 character split across chunks in the decoder.
        buffer += decoder.decode(value, { stream: true });
        let newline = buffer.indexOf('\n');
        while (newline >= 0) {
          const line = buffer.slice(0, newline).replace(/\r$/, '');
          buffer = buffer.slice(newline + 1);
          if (handle(line)) {
            await reader.cancel();
            return joinBytes(audio);
          }
          newline = buffer.indexOf('\n');
        }
      }
      buffer += decoder.decode();
      if (!final && buffer.trim() && handle(buffer)) return joinBytes(audio);
      if (!final) throw new Error('BytePlus Seed Speech ended the stream before a final event.');
      return joinBytes(audio);
    } catch (error) {
      await reader.cancel().catch(() => undefined);
      throw error;
    }
  }

  private async call(url: string, init: RequestInit): Promise<Response> {
    let response: Response;
    try {
      response = await (this.config.fetch ?? fetch)(url, init);
    } catch (error) {
      throw networkError('BytePlus Seed Speech', error);
    }
    if (!response.ok) throw await seedHttpError(response);
    return response;
  }
}

/** BytePlus Seed TTS 3.0, as an AI SDK provider (speech models only). */
export function createSeedTts(settings: SeedTtsSettings) {
  const baseURL = (settings.baseURL?.trim() || SEED_BASE_URL).replace(/\/+$/, '');
  const config: SeedTtsConfig = {
    apiKey: settings.apiKey,
    baseURL,
    ...(settings.fetch ? { fetch: settings.fetch } : {}),
  };
  return {
    specificationVersion: 'v4' as const,
    speechModel: (modelId: string): SpeechModelV4 => new SeedTtsSpeechModel(modelId, config),
  };
}
