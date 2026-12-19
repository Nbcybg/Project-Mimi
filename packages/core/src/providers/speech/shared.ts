import type { SharedV4Warning } from '@ai-sdk/provider';

/** The fetch the speech connectors use; tests inject their own. */
export type SpeechFetch = typeof fetch;

/** The connectors' own limit for one call, on top of the caller's abort signal. */
export const SPEECH_TIMEOUT_MS = 60_000;

/** Where each vendor answers by default. */
export const ELEVENLABS_API_URL = 'https://api.elevenlabs.io';
export const TYPECAST_BASE_URL = 'https://api.typecast.ai';
export const SEED_BASE_URL = 'https://voice.ap-southeast-1.bytepluses.com';

/** The voice used when a call names none. */
export const ELEVENLABS_DEFAULT_VOICE = '21m00Tcm4TlvDq8ikWAM';
export const SEED_DEFAULT_VOICE = 'multi_female_tess_v3_uranus_bigtts';

/** The models each speech card offers, the first being its default. */
export const ELEVENLABS_MODELS = [
  'eleven_v4',
  'eleven_v4_turbo',
  'eleven_v3',
  'eleven_multilingual_v2',
  'eleven_flash_v2_5',
] as const;
export const TYPECAST_MODELS = ['ssfm-v31', 'ssfm-v30', 'ssfm-v21'] as const;
export const SEED_MODELS = ['dola-seed-tts-3.0'] as const;

export function asRecord(value: unknown): Record<string, unknown> | undefined {
  return value && typeof value === 'object' && !Array.isArray(value) ? (value as Record<string, unknown>) : undefined;
}

export function unsupported(feature: string, details: string): SharedV4Warning {
  return { type: 'unsupported', feature, details };
}

export function clamp(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, value));
}

/** The caller's abort signal and the connector's own 60 s limit, whichever ends first. */
export function callSignal(abortSignal?: AbortSignal): AbortSignal {
  const timeout = AbortSignal.timeout(SPEECH_TIMEOUT_MS);
  return abortSignal ? AbortSignal.any([abortSignal, timeout]) : timeout;
}

/** Joins audio pieces in order (mp3 frames concatenate into a valid stream). */
export function joinBytes(parts: Uint8Array[]): Uint8Array {
  if (parts.length === 1) return parts[0]!;
  const total = parts.reduce((sum, part) => sum + part.byteLength, 0);
  const joined = new Uint8Array(total);
  let offset = 0;
  for (const part of parts) {
    joined.set(part, offset);
    offset += part.byteLength;
  }
  return joined;
}

/** The index just past the last sentence end in `window`, or -1. */
function lastSentenceEnd(window: string): number {
  const re = /[.!?…。！？]+/g;
  let last = -1;
  let match: RegExpExecArray | null;
  while ((match = re.exec(window))) last = match.index + match[0].length;
  return last;
}

/**
 * Cuts text into pieces of at most `max` characters, preferring the end of a sentence,
 * then a newline, then a space (Thai writes without spaces or full stops, so all three
 * matter), and only then a hard cut. Callers send the pieces in order and join the audio.
 */
export function splitText(text: string, max: number): string[] {
  const pieces: string[] = [];
  let rest = text;
  while (rest.length > max) {
    const window = rest.slice(0, max);
    // Preference order: a sentence end, then a newline, then a space, then a hard cut.
    let cut = lastSentenceEnd(window);
    if (cut <= 0) cut = window.lastIndexOf('\n') + 1;
    if (cut <= 0) cut = window.lastIndexOf(' ') + 1;
    if (cut <= 0) cut = max;
    // Never cut a surrogate pair in half.
    const code = rest.charCodeAt(cut - 1);
    if (code >= 0xd800 && code <= 0xdbff) cut -= 1;
    const piece = rest.slice(0, cut);
    if (piece.trim()) pieces.push(piece);
    rest = rest.slice(cut);
  }
  if (rest.trim()) pieces.push(rest);
  return pieces;
}

/** ISO 639-1 → ISO 639-3 for the languages the vendors accept; already-3-letter codes pass through. */
const ISO_639_3: Record<string, string> = {
  ar: 'ara', bg: 'bul', bn: 'ben', ca: 'cat', cs: 'ces', da: 'dan', de: 'deu', el: 'ell',
  en: 'eng', es: 'spa', et: 'est', fa: 'fas', fi: 'fin', fil: 'fil', fr: 'fra', gu: 'guj',
  he: 'heb', hi: 'hin', hr: 'hrv', hu: 'hun', id: 'ind', it: 'ita', ja: 'jpn', kn: 'kan',
  ko: 'kor', lt: 'lit', lv: 'lav', ml: 'mal', mr: 'mar', ms: 'msa', nl: 'nld', no: 'nor',
  pa: 'pan', pl: 'pol', pt: 'por', ro: 'ron', ru: 'rus', sk: 'slk', sl: 'slv', sv: 'swe',
  sw: 'swa', ta: 'tam', te: 'tel', th: 'tha', tr: 'tur', uk: 'ukr', ur: 'urd', vi: 'vie',
  zh: 'zho',
};

export function iso639v3(language: string): string | undefined {
  const code = language.trim().toLowerCase();
  if (/^[a-z]{3}$/.test(code)) return code;
  return ISO_639_3[code];
}

/** Headers a call added, keeping only real strings. */
export function requestHeaders(extra?: Record<string, string | undefined>): Record<string, string> {
  return Object.fromEntries(
    Object.entries(extra ?? {}).filter((entry): entry is [string, string] => typeof entry[1] === 'string' && entry[1] !== ''),
  );
}

/** A failed fetch, told apart from a caller's abort and from our own timeout. */
export function networkError(vendor: string, error: unknown): Error {
  const name = (error as { name?: string } | undefined)?.name;
  if (name === 'AbortError') return error as Error;
  if (name === 'TimeoutError') return new Error(`${vendor} did not answer within ${SPEECH_TIMEOUT_MS / 1000} s.`);
  return new Error(`Could not reach ${vendor}: ${(error as Error).message}`);
}
