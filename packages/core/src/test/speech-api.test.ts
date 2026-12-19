import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { MockSpeechModelV4 } from 'ai/test';
import { loadAgent, saveAgent } from '../agents/loader.ts';
import { AppSettings, MODEL_KEYS } from '../app/app-settings.ts';
import { parseModelRef } from '../providers/registry.ts';
import type { ModelService } from '../providers/routing.ts';
import { createTypecast } from '../providers/speech/typecast.ts';
import { clearVoiceCache } from '../providers/speech/voices.ts';
import { startServer } from '../server/server.ts';
import { SpeechCache } from '../speech/speech-cache.ts';
import { audioMediaType, speak, type SpeakDeps } from '../speech/speak.ts';
import type { UsageLogger } from '../usage/logger.ts';
import { makeTestCore, testCoreParts } from './core-helpers.ts';
import { scriptedModel, textStep, toolStep } from './helpers.ts';

const TOKEN = 'test-token';
const response = { timestamp: new Date(0), modelId: 'mock', headers: {} };

interface SpeechCall {
  text: string;
  voice?: string;
  instructions?: string;
  speed?: number;
  outputFormat?: string;
}

/** A speech model that records every call, and may fail or take its time. */
function speechMock(answer?: (call: SpeechCall) => { audio?: Uint8Array; error?: Error; delayMs?: number }) {
  const calls: SpeechCall[] = [];
  const model = new MockSpeechModelV4({
    doGenerate: async (options) => {
      const call: SpeechCall = {
        text: options.text,
        voice: options.voice,
        instructions: options.instructions,
        speed: options.speed,
        outputFormat: options.outputFormat,
      };
      calls.push(call);
      const result = answer?.(call) ?? {};
      if (result.delayMs) await new Promise((resolve) => setTimeout(resolve, result.delayMs));
      if (result.error) throw result.error;
      return { audio: result.audio ?? new Uint8Array([1, 2, 3]), warnings: [], response };
    },
  });
  return { model, calls };
}

/** The shared speech pipeline called directly, with a mock model and a fake model service. */
function directSpeech(options: { model?: MockSpeechModelV4; vendorTimeoutMs?: number } = {}) {
  const speech = speechMock();
  const model = options.model ?? speech.model;
  const ref = { provider: 'test', model: 'voice-a' };
  const deps: SpeakDeps = {
    models: {
      resolve: () => ref,
      info: (modelRef) => ({
        ref: modelRef,
        name: modelRef.model,
        npm: '',
        baseURL: undefined,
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
      mediaModel: async () => model as never,
    },
    modelsOf: () => ({}),
    usage: { logCall: () => undefined } as unknown as UsageLogger,
    ...(options.vendorTimeoutMs === undefined ? {} : { vendorTimeoutMs: options.vendorTimeoutMs }),
  };
  return { deps, speech };
}

interface BootOptions {
  settings?: Record<string, unknown>;
  /** Written to app-settings.json before the server starts. */
  app?: Record<string, unknown>;
  agentModels?: Record<string, string>;
  speech?: ReturnType<typeof speechMock>;
}

async function boot(options: BootOptions = {}) {
  const speech = options.speech ?? speechMock();
  const parts = testCoreParts({ settings: options.settings, media: { speech: speech.model }, npm: 'mimi:seed-tts-3' });
  if (options.app) {
    fs.mkdirSync(path.dirname(parts.config.appSettingsPath), { recursive: true });
    fs.writeFileSync(parts.config.appSettingsPath, JSON.stringify(options.app));
  }
  if (options.agentModels) {
    const agent = loadAgent(parts.config.agentsDir, 'mimi');
    saveAgent(parts.config.agentsDir, { ...agent, models: { ...agent.models, ...options.agentModels } });
  }
  // The fake service always resolves; make it follow the real rule that a media
  // capability with nothing chosen is an error, and keep the chosen ref.
  const base = parts.coreOptions.models as ModelService;
  const appDefaults = ((options.app?.defaults ?? {}) as Record<string, string | undefined>);
  parts.coreOptions.models = {
    ...base,
    resolve: (capability, agent) => {
      if (capability !== 'speech') return base.resolve(capability, agent);
      const chosen = agent?.speech_model ?? parts.settings.speech_model ?? appDefaults.speech_model;
      if (!chosen) {
        throw new Error('No model makes spoken audio yet: pick one under "speech_model" in the agent\'s models or the app\'s default models.');
      }
      return parseModelRef(chosen);
    },
  };
  const server = await startServer({ ...parts.config, token: TOKEN, host: '127.0.0.1', port: 0 }, parts.coreOptions);
  const baseUrl = `http://127.0.0.1:${server.port}`;
  return {
    server,
    parts,
    speech,
    base: baseUrl,
    async close() {
      await server.close();
      fs.rmSync(parts.root, { recursive: true, force: true });
    },
  };
}

type Booted = Awaited<ReturnType<typeof boot>>;

function post(app: Booted, body: Record<string, unknown>, token: string | null = TOKEN): Promise<Response> {
  return fetch(`${app.base}/api/speech`, {
    method: 'POST',
    headers: { 'content-type': 'application/json', ...(token ? { authorization: `Bearer ${token}` } : {}) },
    body: JSON.stringify(body),
  });
}

const speechRows = (app: Booted): number =>
  (app.server.core.db.prepare(`SELECT COUNT(*) AS n FROM usage_log WHERE capability = 'speech'`).get() as { n: number }).n;

test('speech API: no token is 401; no speech model is 409 no_speech_model', async () => {
  const app = await boot();
  try {
    assert.equal((await post(app, { text: 'hi' }, null)).status, 401);

    const missing = await post(app, { text: 'hi' });
    assert.equal(missing.status, 409);
    assert.deepEqual(await missing.json(), {
      error: 'No model makes spoken audio yet: pick one under "speech_model" in the agent\'s models or the app\'s default models.',
      code: 'no_speech_model',
    });
  } finally {
    await app.close();
  }
});

test('speech API: audio comes back with its type and the speaking model', async () => {
  const speech = speechMock();
  const app = await boot({ settings: { speech_model: 'test/voice-a' }, speech });
  try {
    const answer = await post(app, { text: 'สวัสดีค่ะ', agent: 'mimi', style: { emotion: 'happy', tone: 'soft', speed: 1.2 } });
    assert.equal(answer.status, 200);
    assert.equal(answer.headers.get('content-type'), 'audio/mpeg');
    assert.equal(answer.headers.get('x-mimi-speech-model'), 'test/voice-a');
    assert.deepEqual([...new Uint8Array(await answer.arrayBuffer())], [1, 2, 3]);

    assert.equal(speech.calls.length, 1);
    const call = speech.calls[0]!;
    assert.equal(call.outputFormat, 'mp3');
    assert.equal(call.voice, 'multi_female_tess_v3_uranus_bigtts', 'the engine default when nothing is saved');
    assert.equal(call.instructions, 'happy, soft');
    assert.equal(call.speed, 1.2);
    assert.equal(speechRows(app), 1, 'one vendor call is logged once');
  } finally {
    await app.close();
  }
});

test('speech API: style.voice is a direction word, never a voice id', async () => {
  const speech = speechMock();
  const app = await boot({ settings: { speech_model: 'test/voice-a' }, speech });
  try {
    assert.equal((await post(app, { text: 'hi', style: { voice: 'soft' } })).status, 200);
    const call = speech.calls[0]!;
    assert.equal(call.voice, 'multi_female_tess_v3_uranus_bigtts');
    assert.match(call.instructions ?? '', /soft/);
  } finally {
    await app.close();
  }
});

test('speech API: the same request again comes from the cache, with no vendor call and no usage', async () => {
  const speech = speechMock();
  const app = await boot({ settings: { speech_model: 'test/voice-a' }, speech });
  try {
    const first = await post(app, { text: 'ข้อความเดิม', voice: 'v1' });
    assert.equal(first.status, 200);
    const firstBytes = [...new Uint8Array(await first.arrayBuffer())];
    const second = await post(app, { text: 'ข้อความเดิม', voice: 'v1' });
    assert.equal(second.status, 200);
    assert.deepEqual([...new Uint8Array(await second.arrayBuffer())], firstBytes);
    assert.equal(speech.calls.length, 1, 'the vendor was asked once');
    assert.equal(speechRows(app), 1, 'the cached answer is not logged as a new call');

    const cacheDir = path.join(app.parts.config.dataDir, 'speech-cache');
    const files = fs.readdirSync(cacheDir);
    assert.equal(files.length, 1);
    assert.match(files[0]!, /\.mp3$/);
    assert.deepEqual([...fs.readFileSync(path.join(cacheDir, files[0]!))], firstBytes, 'only the audio is stored');
    assert.ok(!files.some((name) => name.includes('ข้อความเดิม')), 'the text never becomes a file name');
  } finally {
    await app.close();
  }
});

test('speech API: two equal requests at once make one vendor call', async () => {
  const speech = speechMock(() => ({ delayMs: 30 }));
  const app = await boot({ settings: { speech_model: 'test/voice-a' }, speech });
  try {
    const [first, second] = await Promise.all([post(app, { text: 'พร้อมกัน', voice: 'v1' }), post(app, { text: 'พร้อมกัน', voice: 'v1' })]);
    assert.deepEqual([first.status, second.status], [200, 200]);
    assert.deepEqual([...new Uint8Array(await first.arrayBuffer())], [...new Uint8Array(await second.arrayBuffer())]);
    assert.equal(speech.calls.length, 1, 'the second request waited for the first call');
    assert.equal(speechRows(app), 1);
  } finally {
    await app.close();
  }
});

test('speech API: text over 5000 characters is 413 text_too_long', async () => {
  const app = await boot({ settings: { speech_model: 'test/voice-a' } });
  try {
    const answer = await post(app, { text: 'ก'.repeat(5001) });
    assert.equal(answer.status, 413);
    const body = (await answer.json()) as { error: string; code: string };
    assert.equal(body.code, 'text_too_long');
    assert.match(body.error, /5000/);
    assert.equal(app.speech.calls.length, 0);
  } finally {
    await app.close();
  }
});

test('speech API: a vendor failure is 502 speech_failed with the status and message, never the key', async () => {
  const speech = speechMock(() => ({ error: new Error('ElevenLabs speech request failed (HTTP 401): invalid_api_key') }));
  const app = await boot({ settings: { speech_model: 'test/voice-a' }, speech });
  try {
    const answer = await post(app, { text: 'hi', voice: 'v1' });
    assert.equal(answer.status, 502);
    const body = (await answer.json()) as { error: string; code: string };
    assert.equal(body.code, 'speech_failed');
    assert.match(body.error, /HTTP 401/);
    assert.match(body.error, /invalid_api_key/);
    assert.doesNotMatch(body.error, /sk-|api key: |authorization/i);
    assert.equal(speechRows(app), 0, 'a failed call bills nothing');
  } finally {
    await app.close();
  }
});

test('speech API: over the daily budget is 409 over_budget with the tool\'s message', async () => {
  const app = await boot({ settings: { speech_model: 'test/voice-a' }, app: { preferences: { dailyBudgetUsd: 1 } } });
  try {
    // A priced call of 2 USD today, over the 1 USD limit.
    app.server.core.usage.logCall({
      runId: null,
      traceId: 'spent',
      agent: 'mimi',
      kind: 'chat',
      model: app.server.core.models.info({ provider: 'test', model: 'chat' }),
      inputTokens: 2_000_000,
      outputTokens: 0,
      cachedTokens: 0,
      durationMs: 1,
    });
    const answer = await post(app, { text: 'hi' });
    assert.equal(answer.status, 409);
    const body = (await answer.json()) as { error: string; code: string };
    assert.equal(body.code, 'over_budget');
    assert.match(body.error, /Today's spending limit is reached .*Raise it in Settings, or wait until tomorrow/);
    assert.equal(app.speech.calls.length, 0);
  } finally {
    await app.close();
  }
});

test('speech API: the voice order is explicit, agent, app, engine default', async () => {
  const spokenVoice = async (options: BootOptions, body: Record<string, unknown> = {}) => {
    const app = await boot(options);
    try {
      const answer = await post(app, { text: 'สวัสดี', ...body });
      assert.equal(answer.status, 200);
      return app.speech.calls.at(-1)?.voice;
    } finally {
      await app.close();
    }
  };
  const sameModel = { speech_model: 'test/voice-a' };

  assert.equal(
    await spokenVoice({ settings: sameModel, app: { defaults: { speech_model: 'test/voice-a', speech_voice: 'app-voice' } }, agentModels: { speech_voice: 'agent-voice' } }, { voice: 'explicit' }),
    'explicit',
  );
  assert.equal(
    await spokenVoice({ settings: sameModel, app: { defaults: { speech_model: 'test/voice-a', speech_voice: 'app-voice' } }, agentModels: { speech_voice: 'agent-voice' } }),
    'agent-voice',
  );
  assert.equal(
    await spokenVoice({ app: { defaults: { speech_model: 'test/voice-a', speech_voice: 'app-voice' } } }),
    'app-voice',
    'the app voice applies when the agent uses the app speech model',
  );
  assert.equal(
    await spokenVoice({ settings: sameModel, app: { defaults: { speech_model: 'test/other', speech_voice: 'app-voice' } } }),
    'multi_female_tess_v3_uranus_bigtts',
    'a voice belongs to one engine: the app voice is not used with another model',
  );
  assert.equal(await spokenVoice({ settings: sameModel }), 'multi_female_tess_v3_uranus_bigtts');
  assert.equal(
    await spokenVoice(
      {
        settings: {
          ...sameModel,
          provider: {
            test: { name: 'Test', npm: 'mimi:seed-tts-3', models: { 'voice-a': { type: 'speech', modalities: { input: ['text'], output: ['audio'] } } } },
          },
        },
        app: { defaults: { speech_model: 'test/voice-a', speech_voice: 'app-voice' } },
        agentModels: { speech_voice: 'agent-voice' },
      },
      { model: 'test/voice-a' },
    ),
    'multi_female_tess_v3_uranus_bigtts',
    'a model tried in settings uses its own default voice, not voices saved for another model',
  );
});

test('speech API: a connected chat model is 400 invalid_request, not speech_failed', async () => {
  const app = await boot({
    settings: {
      speech_model: 'test/voice-a',
      provider: {
        chatty: { name: 'Chatty', npm: '@ai-sdk/openai-compatible', api: 'http://127.0.0.1:1/v1', models: { plain: {} } },
      },
    },
  });
  try {
    // The chat provider's SDK cannot make speech, as the real registry would find.
    const speechMedia = app.server.core.models.mediaModel!;
    app.server.core.models.mediaModel = async (kind, ref) => {
      if (ref.provider === 'chatty') throw new Error(`Provider "chatty" cannot make speech.`);
      return speechMedia(kind, ref);
    };
    const answer = await post(app, { text: 'hi', model: 'chatty/plain' });
    assert.equal(answer.status, 400);
    const body = (await answer.json()) as { error: string; code: string };
    assert.equal(body.code, 'invalid_request');
    assert.match(body.error, /not a speech model/);
    assert.equal(app.speech.calls.length, 0, 'no vendor call was made');
  } finally {
    await app.close();
  }
});

test('speech API: a voice the engine refuses is retried once with the default voice', async () => {
  const speech = speechMock((call) =>
    call.voice === 'gone-voice' ? { error: new Error('voice "gone-voice" not found') } : {},
  );
  const app = await boot({ settings: { speech_model: 'test/voice-a' }, speech });
  try {
    const answer = await post(app, { text: 'hi', voice: 'gone-voice' });
    assert.equal(answer.status, 200);
    assert.deepEqual(speech.calls.map((call) => call.voice), ['gone-voice', 'multi_female_tess_v3_uranus_bigtts']);
  } finally {
    await app.close();
  }
});

test('speech API: the voices route lists the engine\'s voices, Thai first', async () => {
  const app = await boot({ settings: { speech_model: 'test/voice-a', provider: { test: { name: 'Test', npm: 'mimi:seed-tts-3' } } } });
  try {
    const answer = await fetch(`${app.base}/api/speech/voices?model=test/voice-a`, { headers: { authorization: `Bearer ${TOKEN}` } });
    assert.equal(answer.status, 200);
    const body = (await answer.json()) as { model: string; voices: Array<{ id: string; name: string; languages?: string[] }> };
    assert.equal(body.model, 'test/voice-a');
    assert.equal(body.voices.length, 16);
    assert.deepEqual(body.voices[0]!.languages, ['th']);
    assert.equal(body.voices[0]!.id, 'multi_female_tess_v3_uranus_bigtts');

    const unauthenticated = await fetch(`${app.base}/api/speech/voices?model=test/voice-a`);
    assert.equal(unauthenticated.status, 401);
  } finally {
    await app.close();
  }
});

test('speech cache: a day old files go, and the oldest go first over the size limit', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-speech-cache-'));
  try {
    let now = Date.now();
    const cache = new SpeechCache(dir, { ttlMs: 1000, maxBytes: 10, now: () => now });
    cache.write('a', new Uint8Array(6));
    fs.utimesSync(path.join(dir, 'a.mp3'), new Date(now - 500), new Date(now - 500));
    cache.write('b', new Uint8Array(6));
    // 12 bytes for a 10 byte limit: the older file went.
    assert.equal(cache.read('a'), undefined);
    assert.equal(cache.read('b')?.length, 6);

    now += 2000;
    assert.equal(cache.read('b'), undefined, 'older than a day');
    assert.deepEqual(fs.readdirSync(dir), []);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('speech cache: a failed write still returns the audio that was made', async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-speech-cache-'));
  // A file where the cache folder should be: every write fails, like a full disk or a read-only folder.
  const blocker = path.join(dir, 'not-a-folder');
  fs.writeFileSync(blocker, 'x');
  try {
    const cache = new SpeechCache(blocker);
    const audio = new Uint8Array([1, 2, 3]);
    const result = await cache.share('key', async () => audio);
    assert.deepEqual([...result.audio], [1, 2, 3]);
    assert.equal(result.cached, false);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('speech: the first request already knows the engine default, so the same text is paid once', async () => {
  clearVoiceCache();
  const sentVoices: string[] = [];
  const fetchFn = (async (input: string | URL | Request, init?: RequestInit) => {
    const url = String(input);
    if (url.includes('/v3/voices')) {
      return Response.json([
        { voice_id: 'clone-1', voice_name: { eng: 'Clone' }, voice_type: 'custom' },
        { voice_id: 'tc-original', voice_name: { eng: 'Original' }, voice_type: 'original' },
      ]);
    }
    sentVoices.push((JSON.parse(String(init?.body)) as { voice_id: string }).voice_id);
    return new Response(new Uint8Array([1, 2, 3]), { status: 200, headers: { 'content-type': 'audio/mpeg' } });
  }) as typeof fetch;
  const typecast = createTypecast({ apiKey: 'tc-key', baseURL: 'https://tts.test', fetch: fetchFn });
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-speech-default-'));
  try {
    const { deps } = directSpeech();
    const withCache: SpeakDeps = {
      ...deps,
      models: {
        ...deps.models,
        resolve: () => ({ provider: 'typecast', model: 'ssfm-v31' }),
        info: (ref) => ({ ...deps.models.info(ref), npm: 'mimi:typecast' }),
        mediaModel: async () => typecast.speechModel('ssfm-v31') as never,
      },
      cache: new SpeechCache(dir),
    };
    const first = await speak(withCache, { agent: 'mimi', text: 'สวัสดี' });
    const second = await speak(withCache, { agent: 'mimi', text: 'สวัสดี' });
    assert.deepEqual([...second.audio], [...first.audio]);
    assert.equal(second.cached, true, 'the second request is the same cache key');
    assert.deepEqual(sentVoices, ['tc-original'], 'one voice list and one paid call');
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
    clearVoiceCache();
  }
});

test('speech: the tool instructions are part of the cache key', async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-speech-key-'));
  try {
    const { deps, speech } = directSpeech();
    const withCache = { ...deps, cache: new SpeechCache(dir) };
    const first = await speak(withCache, { agent: 'mimi', text: 'สวัสดี', instructions: 'whisper' });
    const second = await speak(withCache, { agent: 'mimi', text: 'สวัสดี', instructions: 'shout' });
    assert.equal(speech.calls.length, 2, 'the same text with another instruction is another request');
    assert.equal(second.cached, false);
    assert.deepEqual(speech.calls.map((call) => call.instructions), ['whisper', 'shout']);
    const again = await speak(withCache, { agent: 'mimi', text: 'สวัสดี', instructions: 'whisper' });
    assert.equal(again.cached, true);
    assert.equal(speech.calls.length, 2);
    assert.deepEqual([...again.audio], [...first.audio]);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('speech type: the first bytes decide, then the SDK type, then mp3', () => {
  const bytes = (...values: number[]) => new Uint8Array(values);
  assert.equal(audioMediaType(bytes(0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x41, 0x56, 0x45)), 'audio/wav');
  assert.equal(audioMediaType(bytes(0x52, 0x49, 0x46, 0x46)), 'audio/mpeg', 'a short RIFF is not a WAV header');
  assert.equal(audioMediaType(bytes(0x4f, 0x67, 0x67, 0x53)), 'audio/ogg');
  assert.equal(audioMediaType(bytes(0x66, 0x4c, 0x61, 0x43)), 'audio/flac');
  assert.equal(audioMediaType(bytes(0x49, 0x44, 0x33)), 'audio/mpeg');
  assert.equal(audioMediaType(bytes(0xff, 0xfb)), 'audio/mpeg');
  assert.equal(audioMediaType(bytes(1, 2, 3), 'audio/wav'), 'audio/wav', 'unknown bytes keep the SDK type');
  assert.equal(audioMediaType(bytes(1, 2, 3), 'audio/mp3'), 'audio/mpeg', 'the SDK\'s mp3 alias is the standard type');
  assert.equal(audioMediaType(bytes(1, 2, 3)), 'audio/mpeg');
});

test('speech API: a WAV answer keeps its type, also from the cache', async () => {
  const wav = new Uint8Array([0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x41, 0x56, 0x45, 1, 2, 3]);
  const speech = speechMock(() => ({ audio: wav }));
  const app = await boot({ settings: { speech_model: 'test/voice-a' }, speech });
  try {
    const first = await post(app, { text: 'wave', voice: 'v1' });
    assert.equal(first.status, 200);
    assert.equal(first.headers.get('content-type'), 'audio/wav');
    assert.deepEqual([...new Uint8Array(await first.arrayBuffer())], [...wav]);
    const second = await post(app, { text: 'wave', voice: 'v1' });
    assert.equal(second.headers.get('content-type'), 'audio/wav', 'a cached answer is sniffed too');
    assert.equal(speech.calls.length, 1);
  } finally {
    await app.close();
  }
});

test('text_to_speech names a WAV answer with a .wav extension', async () => {
  const wav = new Uint8Array([0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x41, 0x56, 0x45, 1, 2, 3]);
  const speech = new MockSpeechModelV4({
    doGenerate: async () => ({ audio: wav, warnings: [], response }),
  });
  const mimi = scriptedModel([toolStep('text_to_speech', { text: 'สวัสดี' }), textStep('ok')]);
  const target = await makeTestCore({ models: { mimi }, media: { speech } });
  fs.mkdirSync(path.join(target.root, 'user', 'agents', 'mimi'), { recursive: true });
  fs.writeFileSync(
    path.join(target.root, 'user', 'agents', 'mimi', 'agent.md'),
    '---\nname: mimi\nmodel: test/mimi\ntools: [text_to_speech]\n---\nYou are Mimi.',
  );
  try {
    const chat = target.core.chats.directChat('mimi');
    const sent: Array<{ name: string; mime: string }> = [];
    for await (const item of target.core.engine.runTurn({ chatId: chat.id, text: 'พูด' })) {
      if (item.type === 'agent-event' && item.event.type === 'attachment') {
        sent.push({ name: item.event.attachment.name, mime: item.event.attachment.mime });
      }
    }
    assert.equal(sent.length, 1);
    assert.equal(sent[0]!.mime, 'audio/wav');
    assert.match(sent[0]!.name, /\.wav$/);
  } finally {
    await target.cleanup();
  }
});

test('speak: a vendor call is stopped at the time limit with a clear error', async () => {
  const hanging = new MockSpeechModelV4({
    doGenerate: async (options) =>
      new Promise<never>((_resolve, reject) => {
        const signal = options.abortSignal;
        if (!signal) return;
        if (signal.aborted) reject(signal.reason);
        else signal.addEventListener('abort', () => reject(signal.reason), { once: true });
      }),
  });
  const { deps } = directSpeech({ model: hanging, vendorTimeoutMs: 10 });
  await assert.rejects(
    speak(deps, { agent: 'mimi', text: 'hi', signal: AbortSignal.timeout(1000) }),
    /The speech vendor did not answer within/,
  );
});

test('agent files: speech_voice survives read and write, and is not a model', async () => {
  const target = await makeTestCore();
  try {
    const agent = target.core.agents.get('mimi');
    saveAgent(target.config.agentsDir, {
      ...agent,
      models: { ...agent.models, speech_model: 'test/voice-a', speech_voice: 'voice-1' },
    });
    const loaded = target.core.agents.get('mimi');
    assert.equal(loaded.models.speech_model, 'test/voice-a');
    assert.equal(loaded.models.speech_voice, 'voice-1');
    const source = fs.readFileSync(path.join(target.config.agentsDir, 'mimi', 'agent.md'), 'utf8');
    assert.match(source, /speech_voice: voice-1/);

    // The app settings store it beside the models, and MODEL_KEYS never names it.
    const file = path.join(target.root, 'app-settings.json');
    const app = AppSettings.load(file);
    app.setDefaults({ speech_model: 'test/voice-a', speech_voice: 'voice-2' });
    assert.deepEqual(AppSettings.load(file).defaults, { speech_model: 'test/voice-a', speech_voice: 'voice-2' });
    assert.equal((MODEL_KEYS as readonly string[]).includes('speech_voice'), false);
  } finally {
    await target.cleanup();
  }
});
