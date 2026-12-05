import assert from 'node:assert/strict';
import path from 'node:path';
import { test } from 'node:test';
import { MockLanguageModelV4 } from 'ai/test';
import { parseModelRef } from '../providers/registry.ts';
import { canFailOver, ModelFailover, retryAfterOf } from '../providers/failover.ts';
import { collect, eventsOf, FakeBroker, fakeModels, scriptedModel, textStep } from './helpers.ts';
import { AppSettings } from '../app/app-settings.ts';
import { createCore } from '../core.ts';
import { testCoreParts } from './core-helpers.ts';

const ref = (name: string) => parseModelRef(name);

test('only limits, quota, provider and transport failures move work to a backup model', () => {
  assert.equal(canFailOver('E-RATE-429'), true);
  assert.equal(canFailOver('E-PROVIDER-503'), true);
  assert.equal(canFailOver('E-NETWORK'), true);
  assert.equal(canFailOver('E-TIMEOUT'), true);
  assert.equal(canFailOver('E-AUTH-401'), false, 'a bad key must be fixed, not hidden');
  assert.equal(canFailOver('E-CONFIG'), false);
});

test('a provider Retry-After sets the rest time instead of the fixed cooldown', () => {
  assert.equal(retryAfterOf(Object.assign(new Error('quota exhausted'), { status: 429, responseHeaders: { 'Retry-After': '120' } })), 120_000);
  assert.equal(retryAfterOf(Object.assign(new Error('slow down'), { headers: new Headers({ 'retry-after': '5' }) })), 5_000);
  assert.equal(retryAfterOf(Object.assign(new Error('retry'), { retryAfterMs: 7_500 })), 7_500);
  assert.equal(retryAfterOf(Object.assign(new Error('wrapped'), { cause: { responseHeaders: { 'retry-after': '30' } } })), 30_000);
  assert.equal(retryAfterOf(new Error('no headers')), undefined);
  // An HTTP-date header is read as the time left, and nothing may rest a model for over a day.
  const until = new Date(Date.now() + 20_000).toUTCString();
  const fromDate = retryAfterOf(Object.assign(new Error('later'), { responseHeaders: { 'retry-after': until } }));
  assert.ok(fromDate !== undefined && fromDate > 15_000 && fromDate <= 20_000, String(fromDate));
  assert.equal(retryAfterOf(Object.assign(new Error('very long'), { responseHeaders: { 'retry-after': String(48 * 60 * 60) } })), 24 * 60 * 60 * 1000);

  let clock = 1_000;
  const failover = new ModelFailover(ref, () => clock);
  failover.configure(['test/backup'], 60_000);
  failover.start(ref('test/chat'));
  const failed = Object.assign(new Error('quota exhausted'), { status: 429, responseHeaders: { 'retry-after': '120' } });
  const switched = failover.fail(failed, retryAfterOf(failed));
  assert.equal(switched?.resetAt, 1_000 + 120_000, 'the header value, not the 60 s cooldown');

  // Without a header the configured cooldown is used, as before.
  clock = 200_000;
  failover.start(ref('test/chat'));
  const plain = failover.fail(Object.assign(new Error('quota exhausted'), { status: 429 }));
  assert.equal(plain?.resetAt, clock + 60_000);
});

test('a failed model rests, the next configured one is used, and the first comes back after its cooldown', () => {
  let clock = 1_000;
  const failover = new ModelFailover(ref, () => clock);
  failover.configure(['test/backup', 'test/third'], 1_000);
  failover.start(ref('test/chat'));

  const switched = failover.fail(Object.assign(new Error('quota exhausted'), { status: 429 }));
  assert.equal(switched?.from, 'test/chat');
  assert.equal(switched?.to, 'test/backup');
  assert.equal(switched?.code, 'E-RATE-429');
  assert.equal(switched?.resetAt, 2_000);
  assert.equal(failover.currentRef().model, 'backup');

  // The backup also fails: the third one is tried, and after all are resting nothing is picked.
  assert.equal(failover.fail(Object.assign(new Error('service unavailable'), { status: 503 }))?.to, 'test/third');
  assert.equal(failover.fail(new Error('too many requests')), null);
  assert.equal(failover.recover(), null, 'the primary is still resting');

  clock = 2_000;
  assert.equal(failover.recover()?.to, 'test/chat');
  assert.equal(failover.currentRef().model, 'chat');
});

test('a new turn does not retry a model that is still resting', () => {
  let clock = 1_000;
  const failover = new ModelFailover(ref, () => clock);
  failover.configure(['test/backup'], 1_000);
  failover.start(ref('test/chat'));
  failover.fail(Object.assign(new Error('quota exhausted'), { status: 429 }));

  const next = failover.start(ref('test/chat'));
  assert.equal(next?.to, 'test/backup');
  assert.equal(failover.currentRef().model, 'backup');
  assert.equal(next?.resetAt, 2_000);
});

test('a rate-limited turn retries on the backup and reports the switch', async () => {
  const parts = testCoreParts();
  let calls = 0;
  const failing = new MockLanguageModelV4({
    doStream: async () => {
      calls++;
      throw Object.assign(new Error('Rate limit reached'), { status: 429 });
    },
  });
  const backup = scriptedModel([textStep('คำตอบจากโมเดลสำรอง')]);
  const models = fakeModels({ chat: failing, byModel: { backup } });
  models.failover = new ModelFailover(ref);
  const app = AppSettings.load(path.join(parts.root, 'app-settings.json'));
  app.setFallback({ models: ['test/backup'], cooldownSeconds: 60 });

  const core = await createCore(parts.config, new FakeBroker(true), { ...parts.coreOptions, models, app });
  const events = await collect(core.runTurn({ agent: core.agents.get('mimi'), userText: 'สวัสดี' }));

  assert.equal(calls, 1, 'the failed model was called once');
  const switches = events.filter((event) => event.type === 'model-switch');
  assert.equal(switches.length, 1, JSON.stringify(eventsOf(events, 'run-finish').map((event) => [event.reason, event.error, event.errorCode])));
  assert.deepEqual(
    switches.map((event) => [event.from, event.to, event.code]),
    [['test/mimi', 'test/backup', 'E-RATE-429']],
  );
  assert.equal(eventsOf(events, 'run-finish')[0]!.text, 'คำตอบจากโมเดลสำรอง');
  // The run row is opened on the model the turn started with; the per-call audit below
  // is what shows the backup actually answered.
  const run = core.db.prepare(`SELECT provider, model FROM agent_runs ORDER BY id DESC LIMIT 1`).get() as { provider: string; model: string };
  assert.deepEqual(run, { provider: 'test', model: 'mimi' });
  const call = core.db.prepare(`SELECT provider, model FROM usage_log ORDER BY id DESC LIMIT 1`).get() as { provider: string; model: string };
  assert.deepEqual(call, { provider: 'test', model: 'backup' });
  await core.close();
});

test('a start-time switch to a backup without images does not attach the user\'s pictures', async () => {
  const parts = testCoreParts();
  const primary = new MockLanguageModelV4({ doStream: async () => { throw new Error('must not be called'); } });
  const backup = scriptedModel([textStep('backup answered')]);
  const models = fakeModels({ chat: primary, byModel: { backup } });
  const baseInfo = models.info;
  models.info = (ref) => ({
    ...baseInfo(ref),
    imageInput: ref.model === 'mimi',
    inputs: ref.model === 'mimi' ? ['text', 'image'] : ['text'],
  });
  // The primary is already resting from an earlier failure, so this turn starts on the backup.
  const failover = new ModelFailover(ref);
  failover.configure(['test/backup'], 60_000);
  failover.start(ref('test/mimi'));
  failover.fail(Object.assign(new Error('Rate limit reached'), { status: 429 }));
  models.failover = failover;
  const app = AppSettings.load(path.join(parts.root, 'app-settings.json'));
  app.setFallback({ models: ['test/backup'], cooldownSeconds: 60 });

  const core = await createCore(parts.config, new FakeBroker(true), { ...parts.coreOptions, models, app });
  const cat = core.attachments.save({ name: 'cat.png', mime: 'image/png', data: Buffer.from([0x89, 0x50, 0x4e, 0x47, 1, 2, 3]) });
  const events = await collect(core.runTurn({ agent: core.agents.get('mimi'), userText: 'ดูรูปนี้', attachments: [cat.id] }));

  assert.equal(primary.doStreamCalls.length, 0, 'the resting model was not tried again');
  assert.equal(backup.doStreamCalls.length, 1);
  assert.doesNotMatch(JSON.stringify(backup.doStreamCalls[0]!.prompt), /"type":"file"/, 'the backup cannot read images');
  assert.equal(eventsOf(events, 'run-finish')[0]!.text, 'backup answered');
  const run = core.db.prepare(`SELECT provider, model FROM agent_runs ORDER BY id DESC LIMIT 1`).get() as { provider: string; model: string };
  assert.deepEqual(run, { provider: 'test', model: 'backup' }, 'a start-time switch is what the run row records');
  await core.close();
});

test('when every configured model is resting, start says so instead of retrying one silently', () => {
  let clock = 1_000;
  const failover = new ModelFailover(ref, () => clock);
  failover.configure(['test/backup'], 1_000);
  failover.start(ref('test/chat'));
  failover.fail(Object.assign(new Error('quota exhausted'), { status: 429 }));
  failover.fail(Object.assign(new Error('quota exhausted'), { status: 429 }));

  assert.throws(() => failover.start(ref('test/chat')), /E-RATE: no backup model is available/);
  clock = 2_000;
  assert.equal(failover.start(ref('test/chat')), null, 'the cooldown passed: the original is usable again');
  assert.equal(failover.currentRef().model, 'chat');
});
