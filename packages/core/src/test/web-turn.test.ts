import assert from 'node:assert/strict';
import { test } from 'node:test';
import { MockLanguageModelV4 } from 'ai/test';
import { z } from 'zod';
import { runAgent } from '../loop/agent-loop.ts';
import { defineTool, type ToolDefinition } from '../tools/registry.ts';
import { collect, eventsOf, makeAgent, makeHarness, scriptedModel, textStep, toolStep } from './helpers.ts';

/** Everything the model was sent on call `index`, for prompt assertions. */
function promptOf(model: MockLanguageModelV4, index: number): string {
  return JSON.stringify(model.doStreamCalls[index]!.prompt);
}

/**
 * The fake web tools of these tests: core-side, recording like `echo` does. They stand in for the
 * real web_search/web_fetch (WP5 5a's completion test needs no network and no PC agent at all).
 */
function fakeWebTools(executed: Array<{ tool: string; input: unknown }>): ToolDefinition<any>[] {
  return [
    defineTool({
      name: 'web_search',
      description: 'Search the web',
      risk: 'read',
      target: 'core',
      untrustedInput: true,
      inputSchema: z.object({ query: z.string() }),
      summarize: (input) => `Search ${input.query}`,
      async execute(input) {
        executed.push({ tool: 'web_search', input });
        return '1. ข่าวทดสอบ — https://example.com/news';
      },
    }),
    defineTool({
      name: 'web_fetch',
      description: 'Read one web page',
      risk: 'read',
      target: 'core',
      untrustedInput: true,
      inputSchema: z.object({ url: z.string() }),
      summarize: (input) => `Read ${input.url}`,
      async execute(input) {
        executed.push({ tool: 'web_fetch', input });
        return 'หน้าทดสอบ: รายละเอียดข่าว';
      },
    }),
  ];
}

test('WP5 5a: a preset-style agent answers "today\'s news" with web_search alone — no PC tool is touched', async () => {
  const executed: Array<{ tool: string; input: unknown }> = [];
  // A PC tool that must never run: if the agent reached for the browser, this would record it.
  const browserSpy = defineTool({
    name: 'browser_open',
    description: 'Open a page in the PC browser',
    risk: 'network',
    target: 'pc',
    inputSchema: z.object({ url: z.string() }),
    summarize: (input) => `Open ${input.url}`,
    async execute(input) {
      executed.push({ tool: 'browser_open', input });
      return 'the browser must never be reached in this test';
    },
  });
  const model = scriptedModel([
    toolStep('web_search', { query: 'ข่าววันนี้' }),
    textStep('ข่าวสำคัญวันนี้: ข่าวทดสอบจากตัวอย่างผลค้น'),
  ]);
  const harness = makeHarness(model, { extraTools: [...fakeWebTools(executed), browserSpy] });
  const agent = makeAgent({ tools: ['web_search', 'web_fetch'] });

  const events = await collect(runAgent(harness.deps, { agent, userText: 'ข่าววันนี้มีอะไรบ้าง' }));

  assert.deepEqual(executed.map((row) => row.tool), ['web_search'], 'the web tool ran on the core, nothing reached the PC');
  assert.equal(eventsOf(events, 'tool-result').length, 1);
  assert.equal(eventsOf(events, 'tool-result')[0]!.result.ok, true);
  assert.equal(eventsOf(events, 'run-finish')[0]!.reason, 'stop');
});

test('WP5 5a: reading a page the user linked also stays on the core', async () => {
  const executed: Array<{ tool: string; input: unknown }> = [];
  const model = scriptedModel([
    toolStep('web_fetch', { url: 'https://example.com/story' }),
    textStep('สรุปหน้านั้น: รายละเอียดข่าว'),
  ]);
  const harness = makeHarness(model, { extraTools: fakeWebTools(executed) });
  const agent = makeAgent({ tools: ['web_search', 'web_fetch'] });

  const events = await collect(runAgent(harness.deps, { agent, userText: 'สรุปหน้า https://example.com/story ให้หน่อย' }));

  assert.deepEqual(executed.map((row) => row.tool), ['web_fetch']);
  assert.equal(eventsOf(events, 'tool-result')[0]!.result.ok, true);
  assert.equal(eventsOf(events, 'run-finish')[0]!.reason, 'stop');
});

test('WP5 5a: an agent without web tools is told to say so, not to send the user to a PC agent', async () => {
  const model = scriptedModel([textStep('ok')]);
  const harness = makeHarness(model);

  await collect(runAgent(harness.deps, { agent: makeAgent(), userText: 'hi' }));

  const prompt = promptOf(model, 0);
  assert.match(prompt, /## Web tools/, 'the note is in the prompt');
  assert.match(prompt, /has not had its web tools enabled/);
  assert.match(prompt, /never need the PC agent/);
});

test('WP5 5a: an agent with web tools gets no apology note', async () => {
  const executed: Array<{ tool: string; input: unknown }> = [];
  const model = scriptedModel([textStep('ok')]);
  const harness = makeHarness(model, { extraTools: fakeWebTools(executed) });

  await collect(runAgent(harness.deps, { agent: makeAgent({ tools: ['echo', 'web_search', 'web_fetch'] }), userText: 'hi' }));

  assert.doesNotMatch(promptOf(model, 0), /## Web tools/);
});
