import assert from 'node:assert/strict';
import fs from 'node:fs';
import { test } from 'node:test';
import { createElevenLabs } from '@ai-sdk/elevenlabs';
import type { ClientMessage, ServerMessage, SettingsView } from '@mimi/shared';
import { ModelCatalog } from '../providers/catalog.ts';
import { CURATED_PROVIDERS } from '../providers/curated.ts';
import { checkModelNeeds } from '../providers/model-requirements.ts';
import { ProviderRegistry } from '../providers/registry.ts';
import type { ModelService } from '../providers/routing.ts';
import { createSeedTts } from '../providers/speech/seed-tts-3.ts';
import { SPEECH_PROVIDERS } from '../providers/speech/providers.ts';
import { createTypecast } from '../providers/speech/typecast.ts';
import { clearVoiceCache, defaultVoice, listVoices } from '../providers/speech/voices.ts';
import { startServer } from '../server/server.ts';
import { listSpeechVoices } from '../speech/speak.ts';
import { testCoreParts } from './core-helpers.ts';

const encoder = new TextEncoder();

interface Seen {
  url: string;
  init: RequestInit | undefined;
}

/** A fetch that records what was asked and answers through `respond`. */
function recorder(respond: (url: string, init: RequestInit | undefined) => Response | Promise<Response>): {
  fetch: typeof fetch;
  seen: Seen[];
} {
  const seen: Seen[] = [];
  const fetchFn = (async (input: string | URL | Request, init?: RequestInit) => {
    const url = String(input);
    seen.push({ url, init });
    return respond(url, init);
  }) as typeof fetch;
  return { fetch: fetchFn, seen };
}

function bodyOf(init: RequestInit | undefined): Record<string, any> {
  return JSON.parse(String(init?.body)) as Record<string, any>;
}

function headersOf(init: RequestInit | undefined): Headers {
  return new Headers(init?.headers);
}

/** A body sent in pieces, as a real HTTP stream arrives. */
function chunked(chunks: Uint8Array[], init: ResponseInit = {}): Response {
  return new Response(
    new ReadableStream<Uint8Array>({
      start(controller) {
        for (const chunk of chunks) controller.enqueue(chunk);
        controller.close();
      },
    }),
    { status: 200, headers: { 'content-type': 'text/plain' }, ...init },
  );
}

const jsonlLine = (event: Record<string, unknown>) => `${JSON.stringify(event)}\n`;

function audioBytes(audio: string | Uint8Array): number[] {
  if (!(audio instanceof Uint8Array)) throw new Error('expected binary audio');
  return [...audio];
}

test('speech cards: built-in metadata knows each provider, with speech-only models', () => {
  const elevenlabs = SPEECH_PROVIDERS.elevenlabs!;
  assert.equal(elevenlabs.name, 'ElevenLabs');
  assert.equal(elevenlabs.npm, '@ai-sdk/elevenlabs');
  assert.deepEqual(elevenlabs.env, ['ELEVENLABS_API_KEY']);
  assert.equal(elevenlabs.api, undefined, "ElevenLabs uses the SDK's own address");
  assert.deepEqual(Object.keys(elevenlabs.models!), [
    'eleven_v4',
    'eleven_v4_turbo',
    'eleven_v3',
    'eleven_multilingual_v2',
    'eleven_flash_v2_5',
  ]);

  const typecast = SPEECH_PROVIDERS.typecast!;
  assert.deepEqual([typecast.npm, typecast.env, typecast.api], ['mimi:typecast', ['TYPECAST_API_KEY'], 'https://api.typecast.ai']);
  assert.deepEqual(Object.keys(typecast.models!), ['ssfm-v31', 'ssfm-v30', 'ssfm-v21']);

  const seed = SPEECH_PROVIDERS['byteplus-speech']!;
  assert.equal(seed.name, 'BytePlus Seed Speech');
  assert.deepEqual(
    [seed.npm, seed.env, seed.api, Object.keys(seed.models!)],
    ['mimi:seed-tts-3', ['BYTEPLUS_VOICE_API_KEY'], 'https://voice.ap-southeast-1.bytepluses.com', ['dola-seed-tts-3.0']],
  );

  for (const provider of Object.values(SPEECH_PROVIDERS)) {
    for (const model of Object.values(provider.models!)) {
      assert.equal(model.type, 'speech');
      assert.deepEqual(model.modalities, { input: ['text'], output: ['audio'] });
    }
  }

  const card = (id: string) => CURATED_PROVIDERS.find((entry) => entry.id === id)!;
  assert.equal(card('elevenlabs').keyUrl, 'https://elevenlabs.io/app/settings/api-keys');
  assert.equal(card('typecast').keyUrl, 'https://typecast.ai/developers/api/api-key');
  assert.equal(card('byteplus-speech').keyUrl, 'https://console.byteplus.com');
  assert.equal(card('byteplus-speech').name, 'BytePlus Seed Speech');
});

test('elevenlabs: the vendor SDK speaks its request shape with the documented default voice', async () => {
  const mock = recorder(() => new Response(new Uint8Array([7]), { status: 200, headers: { 'content-type': 'audio/mpeg' } }));
  const voice = defaultVoice('elevenlabs', 'eleven_v4');
  assert.equal(voice, '21m00Tcm4TlvDq8ikWAM');
  const model = createElevenLabs({ apiKey: 'el-key', fetch: mock.fetch }).speech('eleven_v4');
  const result = await model.doGenerate({ text: 'hi', voice });

  assert.deepEqual(audioBytes(result.audio), [7]);
  const request = mock.seen[0]!;
  assert.ok(request.url.startsWith(`https://api.elevenlabs.io/v1/text-to-speech/${voice}`), request.url);
  assert.equal(headersOf(request.init).get('xi-api-key'), 'el-key');
  assert.deepEqual(bodyOf(request.init), { text: 'hi', model_id: 'eleven_v4' });
});

test('seed tts: request shape and headers, audio events decoded one by one across split chunks', async () => {
  const first = Buffer.from([1, 2, 3]);
  const second = Buffer.from([4, 5]);
  const jsonl = [
    jsonlLine({ event: 'ready', message: 'พร้อม' }),
    jsonlLine({ event: 'audio', audio: first.toString('base64') }),
    jsonlLine({ event: 'audio', audio: second.toString('base64') }),
    jsonlLine({ event: 'final', is_final: true, reason: 'stop' }),
  ].join('');
  const full = encoder.encode(jsonl);
  // A cut inside a Thai character (3 bytes in UTF-8) and another one mid-line.
  const thaiAt = jsonl.indexOf('พ');
  const insideChar = encoder.encode(jsonl.slice(0, thaiAt)).length + 1;
  const midLine = insideChar + 17;
  const mock = recorder(() => chunked([full.slice(0, insideChar), full.slice(insideChar, midLine), full.slice(midLine)]));

  const model = createSeedTts({ apiKey: 'seed-key', baseURL: 'https://voice.test', fetch: mock.fetch }).speechModel('dola-seed-tts-3.0');
  const result = await model.doGenerate({ text: 'สวัสดี', voice: 'v1', language: 'th', speed: 3, instructions: 'speak softly' });

  assert.deepEqual(audioBytes(result.audio), [1, 2, 3, 4, 5], 'each base64 event decoded alone, joined in order');
  const request = mock.seen[0]!;
  assert.equal(request.url, 'https://voice.test/api/v3/text-to-speech/v1/streaming');
  const headers = headersOf(request.init);
  assert.equal(headers.get('x-api-key'), 'seed-key');
  assert.match(headers.get('content-type') ?? '', /application\/json/);
  assert.match(headers.get('x-request-id') ?? '', /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/);
  const body = bodyOf(request.init);
  assert.equal(body.model_id, 'dola-seed-tts-3.0');
  assert.equal(body.language_code, 'th');
  assert.deepEqual(body.output_format, { format: 'mp3', sample_rate: 24_000, bit_rate: 64_000 });
  assert.deepEqual(body.voice_settings, { speed: 2, instructions: ['speak softly'] });
});

test('seed tts: a stream without final fails, an error event fails with its code', async () => {
  const noFinal = recorder(() =>
    chunked([encoder.encode(jsonlLine({ event: 'ready' }) + jsonlLine({ event: 'audio', audio: 'AA==' }))]),
  );
  const model = createSeedTts({ apiKey: 'k', baseURL: 'https://voice.test', fetch: noFinal.fetch }).speechModel('dola-seed-tts-3.0');
  await assert.rejects(Promise.resolve(model.doGenerate({ text: 'hi' })), /final event/);

  const inStream = recorder(() =>
    chunked([
      encoder.encode(
        jsonlLine({ event: 'ready' }) +
          jsonlLine({ event: 'error', error: { type: 'server_error', code: 'busy', message: 'try again', request_id: 'req_2' } }),
      ),
    ]),
  );
  const failing = createSeedTts({ apiKey: 'k', baseURL: 'https://voice.test', fetch: inStream.fetch }).speechModel('dola-seed-tts-3.0');
  await assert.rejects(Promise.resolve(failing.doGenerate({ text: 'hi' })), (error: Error) => /busy/.test(error.message) && /req_2/.test(error.message));
});

test('seed tts: an HTTP error keeps the status and vendor code, and never the key', async () => {
  const key = 'super-secret-seed-key';
  const mock = recorder(() =>
    Response.json(
      { error: { type: 'invalid_request_error', code: 'invalid_api_key', message: 'The API key is invalid', param: 'api_key', request_id: 'req_1' } },
      { status: 401 },
    ),
  );
  const model = createSeedTts({ apiKey: key, baseURL: 'https://voice.test', fetch: mock.fetch }).speechModel('dola-seed-tts-3.0');
  await assert.rejects(
    Promise.resolve(model.doGenerate({ text: 'hi' })),
    (error: Error) =>
      /HTTP 401/.test(error.message) && /invalid_api_key/.test(error.message) && /req_1/.test(error.message) && !error.message.includes(key),
  );
});

test('typecast: request shape, Thai language code, clamped speed and a v31 emotion preset', async () => {
  const mock = recorder(() => new Response(new Uint8Array([9, 8]), { status: 200, headers: { 'content-type': 'audio/mpeg' } }));
  const model = createTypecast({ apiKey: 'tc-key', baseURL: 'https://tts.test', fetch: mock.fetch }).speechModel('ssfm-v31');
  const result = await model.doGenerate({ text: 'hello', voice: 'v1', language: 'th', speed: 3, instructions: 'very happy' });

  assert.deepEqual(audioBytes(result.audio), [9, 8]);
  const request = mock.seen[0]!;
  assert.equal(request.url, 'https://tts.test/v1/text-to-speech');
  assert.equal(headersOf(request.init).get('x-api-key'), 'tc-key');
  const body = bodyOf(request.init);
  assert.deepEqual(
    [body.voice_id, body.text, body.model, body.language],
    ['v1', 'hello', 'ssfm-v31', 'tha'],
  );
  assert.deepEqual(body.prompt, { emotion_type: 'preset', emotion_preset: 'happy' });
  assert.deepEqual(body.output, { audio_format: 'mp3', audio_tempo: 2 });
});

test('typecast: v21 uses the old prompt shape and text over 2000 chars is split at sentence ends', async () => {
  let index = 0;
  const mock = recorder(() => new Response(new Uint8Array([index++]), { status: 200, headers: { 'content-type': 'audio/mpeg' } }));

  const v21 = createTypecast({ apiKey: 'k', baseURL: 'https://tts.test', fetch: mock.fetch }).speechModel('ssfm-v21');
  await v21.doGenerate({ text: 'x', voice: 'v', instructions: 'เศร้า' });
  const prompt = bodyOf(mock.seen[0]!.init).prompt;
  assert.deepEqual(prompt, { emotion_preset: 'sad' });
  assert.equal('emotion_type' in prompt, false, 'v21 has no emotion_type');

  const long = `${'ก'.repeat(1500)} ${'ข'.repeat(1500)}`;
  const result = await v21.doGenerate({ text: long, voice: 'v' });
  assert.equal(mock.seen.length, 3, 'one more request per piece');
  const texts = mock.seen.slice(1).map((request) => String(bodyOf(request.init).text));
  assert.equal(texts.length, 2);
  assert.ok(texts.every((text) => text.length <= 2000));
  assert.equal(texts.join('').replace(/\s/g, ''), long.replace(/\s/g, ''), 'no text is lost');
  assert.notEqual(mock.seen[1]!.init?.signal, mock.seen[2]!.init?.signal, 'each piece gets its own 60 s limit');
  assert.deepEqual(audioBytes(result.audio), [1, 2], 'the mp3 pieces are joined in order');
});

test('seed tts: long text is split, and each piece gets its own time limit', async () => {
  const mock = recorder(() =>
    chunked([
      encoder.encode(
        jsonlLine({ event: 'ready' }) +
          jsonlLine({ event: 'audio', audio: 'AA==' }) +
          jsonlLine({ event: 'final', is_final: true }),
      ),
    ]),
  );
  const model = createSeedTts({ apiKey: 'k', baseURL: 'https://voice.test', fetch: mock.fetch }).speechModel('dola-seed-tts-3.0');
  const long = `${'ก'.repeat(6000)} ${'ข'.repeat(6000)}`;
  await model.doGenerate({ text: long, voice: 'v1' });

  assert.equal(mock.seen.length, 2, 'the text went in two pieces');
  assert.ok(mock.seen.every((request) => String(bodyOf(request.init).text).length <= 10_000));
  assert.notEqual(mock.seen[0]!.init?.signal, mock.seen[1]!.init?.signal, 'each piece gets its own 60 s limit');
});

test('typecast: the first call without a voice sends the built-in default, not the account clone', async () => {
  clearVoiceCache();
  const mock = recorder((url) => {
    if (String(url).includes('/v3/voices')) {
      return Response.json([
        { voice_id: 'clone-1', voice_name: { eng: 'My clone' }, voice_type: 'custom' },
        { voice_id: 'tc-original', voice_name: { eng: 'Original' }, voice_type: 'original' },
      ]);
    }
    return new Response(new Uint8Array([1]), { status: 200, headers: { 'content-type': 'audio/mpeg' } });
  });
  const model = createTypecast({ apiKey: 'tc-key', baseURL: 'https://tts.test', fetch: mock.fetch }).speechModel('ssfm-v31');
  await model.doGenerate({ text: 'hi' });

  const tts = mock.seen.find((request) => request.url.endsWith('/v1/text-to-speech'));
  assert.ok(tts, 'the speech call was made');
  assert.equal(bodyOf(tts.init).voice_id, 'tc-original', 'a cloned voice listed first is still not the default');
});

test('typecast: an HTTP error keeps the status and vendor code, and never the key', async () => {
  const key = 'tc-secret-key';
  const mock = recorder(() => Response.json({ message: 'Insufficient credits', error_code: 'insufficient_credits' }, { status: 402 }));
  const model = createTypecast({ apiKey: key, baseURL: 'https://tts.test', fetch: mock.fetch }).speechModel('ssfm-v31');
  await assert.rejects(
    Promise.resolve(model.doGenerate({ text: 'x', voice: 'v' })),
    (error: Error) =>
      /HTTP 402/.test(error.message) && /insufficient_credits/.test(error.message) && /Insufficient credits/.test(error.message) && !error.message.includes(key),
  );
});

test('voices: ElevenLabs follows pages, lists Thai first, and caches a day per key hash', async () => {
  clearVoiceCache();
  const asked: string[] = [];
  const fetchFn = (async (input: string | URL | Request) => {
    const url = new URL(String(input));
    asked.push(url.toString());
    assert.equal(url.searchParams.get('page_token'), null, 'the vendor pages with next_page_token');
    if (!url.searchParams.get('next_page_token')) {
      return Response.json({
        voices: [{ voice_id: 'v-en', name: 'English', verified_languages: [{ language: 'en' }] }],
        has_more: true,
        next_page_token: 'p2',
      });
    }
    assert.equal(url.searchParams.get('next_page_token'), 'p2');
    return Response.json({
      voices: [
        {
          voice_id: 'v-th',
          name: 'Thai',
          verified_languages: [{ language: 'th-TH' }],
          labels: { gender: 'female' },
          description: 'warm',
          preview_url: 'https://cdn.test/v-th.mp3',
        },
      ],
      has_more: false,
    });
  }) as typeof fetch;
  const list = (apiKey = 'el-key', now?: () => number) =>
    listVoices({ provider: 'elevenlabs', model: 'eleven_v4', apiKey, fetch: fetchFn, ...(now ? { now } : {}) });

  const voices = await list();
  assert.equal(asked.length, 2, 'both pages were read');
  assert.equal(new URL(asked[0]!).searchParams.get('page_size'), '100');
  assert.deepEqual(voices.map((voice) => voice.id), ['v-th', 'v-en'], 'Thai first');
  assert.deepEqual(voices[0]!.languages, ['th-TH']);
  assert.deepEqual([voices[0]!.gender, voices[0]!.description, voices[0]!.previewUrl], ['female', 'warm', 'https://cdn.test/v-th.mp3']);
  assert.equal(defaultVoice('elevenlabs', 'eleven_v4'), '21m00Tcm4TlvDq8ikWAM');

  await list();
  assert.equal(asked.length, 2, 'a second call within the day is served from memory');
  await list('other-key');
  assert.equal(asked.length, 4, 'another key is another cache entry');
  await list('el-key', () => Date.now() + 25 * 60 * 60 * 1000);
  assert.equal(asked.length, 6, 'the cache expires after a day');
});

test('voices: a request that hangs is given up at the time limit, with a clear error', async () => {
  clearVoiceCache();
  // The mock never answers; it only rejects when the request's own signal aborts.
  const hanging = (async (_input: string | URL | Request, init?: RequestInit) =>
    new Promise<Response>((_resolve, reject) => {
      init?.signal?.addEventListener('abort', () => reject(init.signal!.reason), { once: true });
    })) as typeof fetch;
  await assert.rejects(
    listVoices({ provider: 'elevenlabs', model: 'eleven_v4', apiKey: 'k', fetch: hanging, timeoutMs: 20 }),
    /ElevenLabs voices request did not answer within .*; try again later/,
  );
  await assert.rejects(
    listVoices({ provider: 'typecast', model: 'ssfm-v31', apiKey: 'k', fetch: hanging, timeoutMs: 20 }),
    /Typecast voices request did not answer within .*; try again later/,
  );
});

test('voices: Typecast keeps the vendor order but defaults to the first built-in voice', async () => {
  clearVoiceCache();
  const fetchFn = (async () =>
    Response.json([
      { voice_id: 'clone-1', voice_name: { eng: 'My clone' }, voice_type: 'custom' },
      { voice_id: 'tc-original', voice_name: { eng: 'Original' }, voice_type: 'original' },
      { voice_id: 'tc-second', voice_name: { eng: 'Second' } },
    ])) as typeof fetch;

  const voices = await listVoices({ provider: 'typecast', model: 'ssfm-v31', apiKey: 'tc-key', fetch: fetchFn });
  assert.deepEqual(voices.map((voice) => voice.id), ['clone-1', 'tc-original', 'tc-second'], 'the list keeps the vendor order');
  assert.equal(defaultVoice('typecast', 'ssfm-v31'), 'tc-original', 'a custom voice is never the default while a built-in one exists');

  clearVoiceCache();
  const customsOnly = (async () => Response.json([{ voice_id: 'clone-1', voice_type: 'custom' }])) as typeof fetch;
  await listVoices({ provider: 'typecast', model: 'ssfm-v31', apiKey: 'tc-key', fetch: customsOnly });
  assert.equal(defaultVoice('typecast', 'ssfm-v31'), 'clone-1', 'a custom voice is the default only when there is nothing else');
});

test('voices: Typecast lists its voices, invents no language, and caches the first as default', async () => {
  clearVoiceCache();
  const fetchFn = (async (input: string | URL | Request) => {
    const url = new URL(String(input));
    assert.equal(url.pathname, '/v3/voices');
    assert.equal(url.searchParams.get('model'), 'ssfm-v31');
    return Response.json([
      {
        voice_id: 'tc-a',
        voice_name: { eng: 'Ada', kor: '에이다' },
        gender: 'female',
        age: 'young',
        use_cases: ['narration'],
        preview_url: 'https://cdn.test/a.mp3',
        models: ['ssfm-v31'],
      },
      { voice_id: 'tc-b', voice_name: { kor: '밥' } },
    ]);
  }) as typeof fetch;

  assert.equal(defaultVoice('typecast', 'ssfm-v31'), undefined, 'nothing listed yet');
  const voices = await listVoices({ provider: 'typecast', model: 'ssfm-v31', apiKey: 'tc-key', baseURL: 'https://api.typecast.ai', fetch: fetchFn });
  assert.deepEqual(voices.map((voice) => [voice.id, voice.name]), [['tc-a', 'Ada'], ['tc-b', '밥']]);
  assert.equal(voices[0]!.languages, undefined, 'no per-voice language is invented');
  assert.equal(voices[0]!.gender, 'female');
  assert.match(voices[0]!.description ?? '', /narration/);
  assert.equal(defaultVoice('typecast', 'ssfm-v31'), 'tc-a', 'the first listed is the default');
});

test('voices: the voice list uses the configured baseURL, like speaking does', async () => {
  clearVoiceCache();
  const asked: Array<{ url: string; key: string | null }> = [];
  const original = globalThis.fetch;
  globalThis.fetch = (async (input: string | URL | Request, init?: RequestInit) => {
    asked.push({ url: String(input), key: new Headers(init?.headers).get('x-api-key') });
    return Response.json([{ voice_id: 'tc-1', voice_name: { eng: 'One' }, voice_type: 'original' }]);
  }) as typeof fetch;
  try {
    const registry = new ProviderRegistry(
      new ModelCatalog(),
      { typecast: { name: 'Typecast', npm: 'mimi:typecast', options: { baseURL: 'https://tts.internal' }, models: {} } },
      { TYPECAST_API_KEY: 'tc-key' },
    );
    const models = {
      resolve: () => ({ provider: 'typecast', model: 'ssfm-v31' }),
      info: (ref: { provider: string; model: string }) => ({
        ref,
        name: ref.model,
        npm: 'mimi:typecast',
        baseURL: 'https://api.typecast.ai',
        contextLimit: 0,
        outputLimit: undefined,
        cost: null,
        imageInput: false,
        toolCall: false,
        textOutput: false,
        options: {},
      }),
      languageModel: async () => {
        throw new Error('not used');
      },
    } as unknown as ModelService;
    const listed = await listSpeechVoices({ models, registry }, { model: 'typecast/ssfm-v31' });
    assert.equal(listed.model, 'typecast/ssfm-v31');
    assert.deepEqual(listed.voices.map((voice) => voice.id), ['tc-1']);
    assert.equal(asked[0]?.url, 'https://tts.internal/v3/voices?model=ssfm-v31', 'the settings file address, not the catalog one');
    assert.equal(asked[0]?.key, 'tc-key', 'the key still rides the same request');
  } finally {
    globalThis.fetch = original;
  }
});

test('voices: BytePlus is the documented list, Thai first, with Tess as default', async () => {
  clearVoiceCache();
  const voices = await listVoices({ provider: 'byteplus-speech', model: 'dola-seed-tts-3.0' });
  assert.equal(voices.length, 16);
  assert.deepEqual(voices.map((voice) => voice.languages), [...Array(13).fill(['th']), ['en'], ['en'], ['en']]);
  assert.deepEqual(voices.slice(0, 2).map((voice) => [voice.id, voice.name]), [
    ['multi_female_tess_v3_uranus_bigtts', 'Tess'],
    ['multi_female_misa_v3_uranus_bigtts', 'Misa'],
  ]);
  assert.equal(defaultVoice('byteplus-speech', 'dola-seed-tts-3.0'), 'multi_female_tess_v3_uranus_bigtts');
});

test('registry: the speech cards resolve through mediaModel and never as chat models', async () => {
  const registry = new ProviderRegistry(new ModelCatalog(), {}, {
    ELEVENLABS_API_KEY: 'eleven-key',
    TYPECAST_API_KEY: 'typecast-key',
    BYTEPLUS_VOICE_API_KEY: 'byteplus-key',
  });
  const refs = [
    { provider: 'typecast', model: 'ssfm-v31' },
    { provider: 'byteplus-speech', model: 'dola-seed-tts-3.0' },
    { provider: 'elevenlabs', model: 'eleven_v4' },
  ];
  for (const ref of refs) {
    const model = await registry.mediaModel<{ specificationVersion: string; modelId: string }>('speech', ref);
    assert.equal(model.specificationVersion, 'v4');
    assert.equal(model.modelId, ref.model);
    const info = registry.info(ref);
    assert.equal(info.type, 'speech');
    assert.equal(info.textOutput, false);
    assert.deepEqual(info.outputs, ['audio']);
    assert.throws(() => checkModelNeeds('model', `${ref.provider}/${ref.model}`, info), /not usable/);
    checkModelNeeds('speech_model', `${ref.provider}/${ref.model}`, info);
  }
  const offered = registry.available().filter((entry) => ['typecast', 'byteplus-speech', 'elevenlabs'].includes(entry.id));
  assert.equal(offered.length, 3);
  assert.ok(offered.every((entry) => entry.models.every((model) => model.type === 'speech' && model.textOutput === false)));
});

/** Boots a server, sends one message over its websocket, and returns the first settings/error reply. */
async function sendToServer(catalog: ModelCatalog, message: ClientMessage): Promise<ServerMessage> {
  const parts = testCoreParts();
  const server = await startServer({ ...parts.config, token: 'app-token', host: '127.0.0.1', port: 0 }, { settings: parts.settings, catalog });
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  try {
    await new Promise<void>((resolve, reject) => {
      socket.addEventListener('open', () => resolve(), { once: true });
      socket.addEventListener('error', () => reject(new Error('websocket failed')), { once: true });
    });
    const inbox: ServerMessage[] = [];
    socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
    socket.send(JSON.stringify({ type: 'hello', role: 'client', token: 'app-token' }));
    const from = inbox.length;
    socket.send(JSON.stringify(message));
    const deadline = Date.now() + 10_000;
    while (Date.now() < deadline) {
      const reply = inbox.slice(from).find((entry) => entry.type === 'settings' || entry.type === 'error');
      if (reply) return reply;
      await new Promise((resolve) => setTimeout(resolve, 20));
    }
    throw new Error(`no reply; got ${inbox.map((entry) => entry.type).join(', ')}`);
  } finally {
    socket.close();
    await server.close();
    fs.rmSync(parts.root, { recursive: true, force: true });
  }
}

function settingsOf(reply: ServerMessage): SettingsView {
  assert.equal(reply.type, 'settings');
  return (reply as Extract<ServerMessage, { type: 'settings' }>).settings;
}

test('connecting a speech card returns its built-in models and asks no OpenAI-style /models', async () => {
  clearVoiceCache();
  const calls: string[] = [];
  const original = globalThis.fetch;
  globalThis.fetch = (async (input: string | URL | Request) => {
    const url = String(input);
    calls.push(url);
    if (url.startsWith('https://api.typecast.ai/v3/voices')) {
      return Response.json([{ voice_id: 'tc-1', voice_name: { eng: 'First' } }]);
    }
    throw new Error(`unexpected ${url}`);
  }) as typeof fetch;
  try {
    const seed = settingsOf(await sendToServer(new ModelCatalog(), { type: 'provider-connect', id: 'byteplus-speech', apiKey: 'seed-key' }));
    assert.deepEqual(seed.providers.find((entry) => entry.id === 'byteplus-speech')?.modelIds, ['dola-seed-tts-3.0']);
    assert.equal(calls.length, 0, 'BytePlus accepts the key without listing anything');

    const typecast = settingsOf(await sendToServer(new ModelCatalog(), { type: 'provider-connect', id: 'typecast', apiKey: 'tc-key' }));
    assert.deepEqual(typecast.providers.find((entry) => entry.id === 'typecast')?.modelIds, ['ssfm-v31', 'ssfm-v30', 'ssfm-v21']);
    assert.ok(calls.some((url) => url.startsWith('https://api.typecast.ai/v3/voices')), 'the key was checked through the voices endpoint');
    assert.equal(calls.some((url) => url.endsWith('/models')), false, 'no OpenAI-style model list was called');
  } finally {
    globalThis.fetch = original;
  }
});
