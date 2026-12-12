import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { streamText } from 'ai';
import { MockLanguageModelV4 } from 'ai/test';
import { createAnthropic } from '@ai-sdk/anthropic';
import { createDeepSeek } from '@ai-sdk/deepseek';
import { createGoogleGenerativeAI } from '@ai-sdk/google';
import { createOpenAI } from '@ai-sdk/openai';
import { createOpenAICompatible } from '@ai-sdk/openai-compatible';
import { runShellTool } from '@mimi/pc-agent';
import { runAgent } from '../loop/agent-loop.ts';
import { PcHub } from '../server/pc-hub.ts';
import { ToolRegistry } from '../tools/registry.ts';
import { AppSettings } from '../app/app-settings.ts';
import { createCore } from '../core.ts';
import { ModelFailover } from '../providers/failover.ts';
import { parseModelRef } from '../providers/registry.ts';
import { testCoreParts } from './core-helpers.ts';
import { FakeBroker, fakeModels, makeAgent, makeHarness, scriptedModel, textStep, toolStep } from './helpers.ts';

// WP2d: abort must close the upstream (HTTP response / CLI stream) within 1 s and stop the
// tool that is running, not only stop reading its output.

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

/** A model that keeps producing chunks and records when its stream is cancelled. */
function slowModel(counter: { chunks: number; cancelledAt?: number }) {
  return new MockLanguageModelV4({
    doStream: async (options) => {
      const signal = options.abortSignal;
      return {
        stream: new ReadableStream({
          start(controller) {
            controller.enqueue({ type: 'text-start' as const, id: 't1' });
            const timer = setInterval(() => {
              counter.chunks++;
              controller.enqueue({ type: 'text-delta' as const, id: 't1', delta: 'ก' });
            }, 40);
            timer.unref?.();
            const stop = () => {
              clearInterval(timer);
              counter.cancelledAt ??= Date.now();
              try {
                controller.close();
              } catch {
                // already closed
              }
            };
            // Both ways count: the provider may see the abort itself, or the reader cancels it.
            signal?.addEventListener('abort', stop, { once: true });
          },
          cancel() {
            counter.cancelledAt ??= Date.now();
          },
        }),
      };
    },
  });
}

test('abort stops a slow model stream within 1 s (mock provider)', async () => {
  const counter: { chunks: number; cancelledAt?: number } = { chunks: 0 };
  const harness = makeHarness(slowModel(counter));
  const controller = new AbortController();
  let abortedAt = 0;
  const events = [];
  for await (const event of runAgent(harness.deps, { agent: makeAgent(), userText: 'slow', signal: controller.signal })) {
    events.push(event);
    if (event.type === 'text-delta' && !abortedAt) {
      abortedAt = Date.now();
      controller.abort();
    }
  }
  const finish = events.find((event) => event.type === 'run-finish') as Extract<(typeof events)[number], { type: 'run-finish' }>;
  assert.equal(finish.reason, 'aborted');
  assert.ok(counter.cancelledAt !== undefined, 'the provider stream was cancelled');
  assert.ok(counter.cancelledAt - abortedAt < 1000, `cancel took ${counter.cancelledAt - abortedAt} ms`);
  const atEnd = counter.chunks;
  await sleep(300);
  assert.equal(counter.chunks, atEnd, 'the provider stopped producing chunks');
});

/** A provider HTTP server that takes the request and never answers. */
async function heldServer() {
  const closed: number[] = [];
  const reached: number[] = [];
  const server = http.createServer((request, response) => {
    reached.push(Date.now());
    request.on('error', () => {});
    response.on('close', () => closed.push(Date.now()));
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  return {
    port: (server.address() as AddressInfo).port,
    reached,
    closed,
    async close() {
      await new Promise<void>((resolve) => server.close(() => resolve()));
    },
  };
}

test('abort closes the HTTP request of every bundled provider within 1 s', async () => {
  const origin = await heldServer();
  const baseURL = `http://127.0.0.1:${origin.port}/v1`;
  const factories = [
    ['openai-compatible', createOpenAICompatible],
    ['openai', createOpenAI],
    ['anthropic', createAnthropic],
    ['google', createGoogleGenerativeAI],
    ['deepseek', createDeepSeek],
  ] as const;
  try {
    for (const [name, factory] of factories) {
      const provider = factory({ name, apiKey: 'test', baseURL } as never) as unknown as { languageModel: (id: string) => never };
      const controller = new AbortController();
      const reachedBefore = origin.reached.length;
      const closedBefore = origin.closed.length;
      const result = streamText({
        model: provider.languageModel('m'),
        prompt: 'hi',
        abortSignal: controller.signal,
        maxRetries: 0,
        onError: () => {},
      });
      const drained = (async () => {
        try {
          for await (const _ of result.textStream) {
            // hold the stream open; the server never sends anything anyway
          }
        } catch {
          // aborted
        }
      })();
      const deadline = Date.now() + 3000;
      while (origin.reached.length === reachedBefore && Date.now() < deadline) await sleep(20);
      assert.equal(origin.reached.length, reachedBefore + 1, `${name}: the request reached the server`);
      const abortedAt = Date.now();
      controller.abort();
      await drained;
      while (origin.closed.length === closedBefore && Date.now() - abortedAt < 2000) await sleep(20);
      assert.equal(origin.closed.length, closedBefore + 1, `${name}: the connection was closed`);
      assert.ok(origin.closed[closedBefore]! - abortedAt < 1000, `${name}: closed after ${origin.closed[closedBefore]! - abortedAt} ms`);
    }
  } finally {
    await origin.close();
  }
});

test('a real streaming provider closes its response body within 1 s of abort, and no delta comes after', async () => {
  let closedAt = 0;
  let deltasSent = 0;
  const server = http.createServer((request, response) => {
    if (!request.url?.endsWith('/chat/completions')) return response.writeHead(404).end();
    response.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-cache', connection: 'keep-alive' });
    const chunk = (text: string) =>
      `data: ${JSON.stringify({ id: '1', object: 'chat.completion.chunk', created: 0, model: 'flash', choices: [{ index: 0, delta: { content: text }, finish_reason: null }] })}\n\n`;
    response.write(chunk('first'));
    deltasSent++;
    const timer = setInterval(() => {
      response.write(chunk('more'));
      deltasSent++;
    }, 60);
    timer.unref?.();
    response.on('close', () => {
      clearInterval(timer);
      closedAt = Date.now();
    });
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const port = (server.address() as AddressInfo).port;
  try {
    const provider = createOpenAICompatible({ name: 'lab', apiKey: 'test', baseURL: `http://127.0.0.1:${port}/v1` });
    const controller = new AbortController();
    const result = streamText({ model: provider.languageModel('flash'), prompt: 'hi', abortSignal: controller.signal, maxRetries: 0, onError: () => {} });
    let abortedAt = 0;
    let receivedAfterAbort = 0;
    try {
      for await (const delta of result.textStream) {
        if (abortedAt) receivedAfterAbort++;
        else if (delta) {
          abortedAt = Date.now();
          controller.abort();
        }
      }
    } catch {
      // aborted
    }
    const deadline = Date.now() + 2000;
    while (!closedAt && Date.now() < deadline) await sleep(20);
    assert.ok(closedAt > 0, 'the origin response was closed');
    assert.ok(closedAt - abortedAt < 1000, `closed after ${closedAt - abortedAt} ms`);
    const sent = deltasSent;
    await sleep(200);
    assert.equal(deltasSent, sent, 'the origin stopped writing');
    assert.ok(receivedAfterAbort <= 1, `${receivedAfterAbort} deltas arrived after the abort`);
  } finally {
    await new Promise<void>((resolve) => server.close(() => resolve()));
  }
});

test('abort kills a running run_shell, not only its output', { timeout: 30_000 }, async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-abort-shell-'));
  const marker = path.join(dir, 'marker.txt');
  const quoted = marker.replace(/'/g, "''");
  const command =
    process.platform === 'win32'
      ? `Start-Sleep -Milliseconds 2500; Set-Content -LiteralPath '${quoted}' -Value alive`
      : `sleep 2.5; echo alive > '${marker.replace(/'/g, `'\\''`)}'`;
  try {
    const harness = makeHarness(scriptedModel([toolStep('run_shell', { command }, 'call-1'), textStep('done')]));
    harness.deps.allowedDirs = [dir];
    harness.deps.tools = new ToolRegistry().register(runShellTool);
    const controller = new AbortController();
    const events = [];
    for await (const event of runAgent(harness.deps, { agent: makeAgent({ tools: ['run_shell'] }), userText: 'run it', signal: controller.signal })) {
      events.push(event);
      if (event.type === 'tool-call') setTimeout(() => controller.abort(), 200);
    }
    assert.equal((events.find((event) => event.type === 'run-finish') as { reason: string }).reason, 'aborted');
    await sleep(3000);
    assert.equal(fs.existsSync(marker), false, 'the shell process kept running after the abort');
  } finally {
    fs.rmSync(dir, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 });
  }
});

test('abort releases a PC tool call within 1 s and tells the PC to cancel it', async () => {
  const sent: Array<Record<string, unknown>> = [];
  const socket = { send: (data: string) => sent.push(JSON.parse(data) as Record<string, unknown>), close: () => {} };
  const hub = new PcHub();
  hub.attach(socket, { type: 'hello', role: 'pc', token: 't', allowedDirs: [], tools: ['run_shell'], jobs: true });
  const controller = new AbortController();
  const call = hub.execute('run_shell', { command: 'sleep 60' }, { traceId: 't', thread: 't', agent: 'mimi', allowedDirs: [], signal: controller.signal });
  assert.equal(sent.length, 1);
  assert.equal(sent[0]!.type, 'tool-exec');
  const abortedAt = Date.now();
  controller.abort();
  await assert.rejects(call, /cancelled/);
  assert.ok(Date.now() - abortedAt < 1000);
  assert.deepEqual(sent[1], { type: 'tool-cancel', id: sent[0]!.id }, 'the PC is told which call to stop');
});

test('a provider that throws a network-looking error on abort does not switch to the backup model', async () => {
  // Some fetch stacks report an aborted request as "fetch failed" (cause: AbortError), which
  // reads as E-NETWORK. A stop by the user must end the turn, not rest the model and call the
  // backup (a second paid call, and the next turns would run on the backup).
  const parts = testCoreParts();
  let primaryCalls = 0;
  let backupCalls = 0;
  const primary = new MockLanguageModelV4({
    doStream: async (options) => {
      primaryCalls++;
      return {
        stream: new ReadableStream({
          start(controller) {
            controller.enqueue({ type: 'stream-start' as const, warnings: [] });
            controller.enqueue({ type: 'text-start' as const, id: 't1' });
            controller.enqueue({ type: 'text-delta' as const, id: 't1', delta: 'กำลังคิด' });
            options.abortSignal?.addEventListener(
              'abort',
              () => controller.error(Object.assign(new TypeError('fetch failed'), { cause: new DOMException('This operation was aborted', 'AbortError') })),
              { once: true },
            );
          },
        }),
      };
    },
  });
  const backup = new MockLanguageModelV4({
    doStream: async () => {
      backupCalls++;
      return scriptedModel([textStep('จากโมเดลสำรอง')]).doStream({} as never);
    },
  });
  const models = fakeModels({ chat: primary, byModel: { backup } });
  models.failover = new ModelFailover(parseModelRef);
  const app = AppSettings.load(path.join(parts.root, 'app-settings.json'));
  app.setFallback({ models: ['test/backup'], cooldownSeconds: 60 });
  const core = await createCore(parts.config, new FakeBroker(true), { ...parts.coreOptions, models, app });
  try {
    const controller = new AbortController();
    const events = [];
    for await (const event of core.runTurn({ agent: core.agents.get('mimi'), userText: 'หยุด', signal: controller.signal })) {
      events.push(event);
      if (event.type === 'text-delta') controller.abort();
    }
    const finish = events.find((event) => event.type === 'run-finish') as Extract<(typeof events)[number], { type: 'run-finish' }>;
    assert.equal(finish.reason, 'aborted', JSON.stringify([finish.reason, finish.error, finish.errorCode]));
    assert.equal(events.filter((event) => event.type === 'model-switch').length, 0, 'no switch to the backup');
    assert.equal(primaryCalls, 1);
    assert.equal(backupCalls, 0, 'the backup model was not called');
  } finally {
    await core.close();
    fs.rmSync(parts.root, { recursive: true, force: true });
  }
});
