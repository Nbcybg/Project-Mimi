import { createHash } from 'node:crypto';
import {
  asRecord,
  ELEVENLABS_API_URL,
  ELEVENLABS_DEFAULT_VOICE,
  SEED_DEFAULT_VOICE,
  type SpeechFetch,
  TYPECAST_BASE_URL,
} from './shared.ts';

/** One voice as the speech pickers show it. */
export interface SpeechVoice {
  id: string;
  name: string;
  languages?: string[];
  gender?: string;
  description?: string;
  previewUrl?: string;
}

export interface ListVoicesOptions {
  provider: string;
  model: string;
  apiKey?: string;
  baseURL?: string;
  fetch?: SpeechFetch;
  /** How long one voices request may take; defaults to 15 s (tests inject a short one). */
  timeoutMs?: number;
  /** Clock for the 24 h cache (tests move it); defaults to the real one. */
  now?: () => number;
}

const CACHE_MS = 24 * 60 * 60 * 1000;
const MAX_PAGES = 5;
/** One voices request gets this long before it is given up. */
export const VOICES_TIMEOUT_MS = 15_000;

interface CacheEntry {
  expiresAt: number;
  voices: SpeechVoice[];
}

const cache = new Map<string, CacheEntry>();
/** First voice per provider+model, the default where the vendor names none. */
const firstVoices = new Map<string, string>();

/** Forgets every cached voice list (tests, and a key that should be asked again). */
export function clearVoiceCache(): void {
  cache.clear();
  firstVoices.clear();
}

/** The cache key: the raw API key is never kept, only a hash of it. */
function cacheKey(provider: string, model: string, apiKey: string | undefined): string {
  const digest = createHash('sha256').update(apiKey ?? '').digest('hex');
  return `${provider}\n${model}\n${digest}`;
}

/** The voice a call uses when it names none. */
export function defaultVoice(provider: string, model: string): string | undefined {
  if (provider === 'elevenlabs') return ELEVENLABS_DEFAULT_VOICE;
  if (provider === 'byteplus-speech') return SEED_DEFAULT_VOICE;
  // Typecast's docs name no default: the first built-in voice listed is it (once a list was seen).
  return firstVoices.get(`${provider}\n${model}`);
}

/** The seconds a timeout is described as, exact enough for a short injected one in tests. */
function seconds(ms: number): string {
  return ms >= 1000 ? `${Math.round(ms / 100) / 10} s` : `${Math.round(ms)} ms`;
}

/** One voices request with a time limit, so a hung vendor never holds the settings screen. */
async function voiceRequest(
  fetchImpl: SpeechFetch,
  url: string,
  init: RequestInit,
  vendor: string,
  timeoutMs: number,
): Promise<Response> {
  try {
    return await fetchImpl(url, { ...init, signal: AbortSignal.timeout(timeoutMs) });
  } catch (error) {
    if ((error as { name?: string } | undefined)?.name === 'TimeoutError') {
      throw new Error(`${vendor} voices request did not answer within ${seconds(timeoutMs)}; try again later.`);
    }
    throw error;
  }
}

function isThai(voice: SpeechVoice): boolean {
  return voice.languages?.some((language) => language.toLowerCase().startsWith('th')) ?? false;
}

/** Thai voices first, everything else in the vendor's order. */
function thaiFirst(voices: SpeechVoice[]): SpeechVoice[] {
  return voices
    .map((voice, index) => ({ voice, index }))
    .sort((a, b) => Number(isThai(b.voice)) - Number(isThai(a.voice)) || a.index - b.index)
    .map((entry) => entry.voice);
}

async function elevenlabsVoices(options: ListVoicesOptions): Promise<SpeechVoice[]> {
  const base = (options.baseURL?.trim() || ELEVENLABS_API_URL).replace(/\/+$/, '');
  const fetchImpl = options.fetch ?? fetch;
  const timeoutMs = options.timeoutMs ?? VOICES_TIMEOUT_MS;
  const voices: SpeechVoice[] = [];
  let pageToken: string | undefined;
  for (let page = 0; page < MAX_PAGES; page++) {
    const url = new URL(`${base}/v2/voices`);
    url.searchParams.set('page_size', '100');
    if (pageToken) url.searchParams.set('next_page_token', pageToken);
    const response = await voiceRequest(fetchImpl, url.toString(), { headers: { 'xi-api-key': options.apiKey ?? '' } }, 'ElevenLabs', timeoutMs);
    if (!response.ok) throw new Error(`ElevenLabs voices request failed (HTTP ${response.status}).`);
    const body = asRecord(await response.json());
    for (const raw of Array.isArray(body?.voices) ? body.voices : []) {
      const voice = asRecord(raw);
      const id = typeof voice?.voice_id === 'string' ? voice.voice_id : undefined;
      if (!voice || !id) continue;
      const labels = asRecord(voice.labels);
      const languages = Array.isArray(voice.verified_languages)
        ? voice.verified_languages.flatMap((entry) => {
            const language = asRecord(entry)?.language;
            return typeof language === 'string' && language ? [language] : [];
          })
        : [];
      voices.push({
        id,
        name: typeof voice.name === 'string' && voice.name ? voice.name : id,
        ...(languages.length > 0 ? { languages: [...new Set(languages)] } : {}),
        ...(typeof labels?.gender === 'string' ? { gender: labels.gender } : {}),
        ...(typeof voice.description === 'string' && voice.description ? { description: voice.description } : {}),
        ...(typeof voice.preview_url === 'string' && voice.preview_url ? { previewUrl: voice.preview_url } : {}),
      });
    }
    if (body?.has_more !== true || typeof body.next_page_token !== 'string' || !body.next_page_token) break;
    pageToken = body.next_page_token;
  }
  return thaiFirst(voices);
}

/** The account's own (cloned) voices may come first in the list; the default must still be a built-in one. */
function isTypecastBuiltin(voice: Record<string, unknown>, id: string): boolean {
  return voice.voice_type === 'original' || id.startsWith('tc_');
}

async function typecastVoices(options: ListVoicesOptions): Promise<{ voices: SpeechVoice[]; defaultId?: string }> {
  const base = (options.baseURL?.trim() || TYPECAST_BASE_URL).replace(/\/+$/, '');
  const url = `${base}/v3/voices?model=${encodeURIComponent(options.model)}`;
  const timeoutMs = options.timeoutMs ?? VOICES_TIMEOUT_MS;
  const response = await voiceRequest(options.fetch ?? fetch, url, { headers: { 'X-API-KEY': options.apiKey ?? '' } }, 'Typecast', timeoutMs);
  if (!response.ok) throw new Error(`Typecast voices request failed (HTTP ${response.status}).`);
  const body: unknown = await response.json();
  const items = Array.isArray(body) ? body : Array.isArray(asRecord(body)?.voices) ? (asRecord(body)!.voices as unknown[]) : [];
  let firstBuiltin: string | undefined;
  const voices = items.flatMap((raw) => {
    const voice = asRecord(raw);
    const id = typeof voice?.voice_id === 'string' ? voice.voice_id : undefined;
    if (!voice || !id) return [];
    if (!firstBuiltin && isTypecastBuiltin(voice, id)) firstBuiltin = id;
    const names = asRecord(voice.voice_name);
    const name =
      (typeof names?.eng === 'string' && names.eng) ||
      (typeof names?.kor === 'string' && names.kor) ||
      id;
    const useCases = Array.isArray(voice.use_cases)
      ? voice.use_cases.filter((entry): entry is string => typeof entry === 'string')
      : [];
    const description = [typeof voice.age === 'string' && voice.age ? voice.age : undefined, useCases.length > 0 ? useCases.join(', ') : undefined]
      .filter((part): part is string => !!part)
      .join(' · ');
    return [
      {
        id,
        name,
        // No per-voice language is listed: leave `languages` out rather than guess.
        ...(typeof voice.gender === 'string' ? { gender: voice.gender } : {}),
        ...(description ? { description } : {}),
        ...(typeof voice.preview_url === 'string' && voice.preview_url ? { previewUrl: voice.preview_url } : {}),
      },
    ];
  });
  // A custom (cloned) voice is the default only when the account has no built-in one.
  return { voices, defaultId: firstBuiltin ?? voices[0]?.id };
}

/** BytePlus has no voice list endpoint: these are the voices the vendor documents, Thai first. */
const SEED_VOICES: SpeechVoice[] = [
  ...[
    ['female_tess', 'Tess'],
    ['female_misa', 'Misa'],
    ['female_assistantchannap', 'Pim'],
    ['female_audiobookchannap', 'Kanya'],
    ['female_elle', 'Elle'],
    ['female_audiobookpraew', 'Duang'],
    ['female_csbusaba', 'Csbusaba'],
    ['female_cake', 'Cake'],
    ['male_thanakorn', 'Chatri'],
    ['male_paran', 'Paran'],
    ['male_nopparat', 'Nopparat'],
    ['male_natcha', 'Natcha'],
    ['male_angpao', 'Angpao'],
  ].map(([part, name]) => ({ id: `multi_${part}_v3_uranus_bigtts`, name: name!, languages: ['th'] })),
  ...[
    ['male_mpho', 'Owen'],
    ['male_livesteve', 'Mason'],
    ['male_yangguangjieshuonan', 'Dylan'],
  ].map(([part, name]) => ({ id: `multi_${part}_v3_uranus_bigtts`, name: name!, languages: ['en'] })),
];

/**
 * The voices of one speech provider, cached for a day per provider, model and key hash.
 * ElevenLabs and Typecast ask their API; BytePlus answers from the documented list.
 */
export async function listVoices(options: ListVoicesOptions): Promise<SpeechVoice[]> {
  const now = options.now?.() ?? Date.now();
  const key = cacheKey(options.provider, options.model, options.apiKey);
  const cached = cache.get(key);
  if (cached && cached.expiresAt > now) return cached.voices;

  let voices: SpeechVoice[];
  let preferred: string | undefined;
  if (options.provider === 'elevenlabs') {
    voices = await elevenlabsVoices(options);
  } else if (options.provider === 'typecast') {
    const listed = await typecastVoices(options);
    voices = listed.voices;
    preferred = listed.defaultId;
  } else if (options.provider === 'byteplus-speech') {
    voices = SEED_VOICES;
  } else {
    throw new Error(`No voice list for provider "${options.provider}".`);
  }

  cache.set(key, { expiresAt: now + CACHE_MS, voices });
  const first = preferred ?? voices[0]?.id;
  if (first) firstVoices.set(`${options.provider}\n${options.model}`, first);
  return voices;
}
