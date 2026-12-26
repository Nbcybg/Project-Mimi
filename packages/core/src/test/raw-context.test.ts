import assert from 'node:assert/strict';
import { test } from 'node:test';
import { rawContext, SentPrompts } from '../chat/raw-context.ts';
import { buildCodeSessionAgent } from '../chat/code-session-agent.ts';
import { redactText } from '../workflows/redact.ts';
import { makeTestCore } from './core-helpers.ts';
import { collect, makeAgent, makeHarness, scriptedModel, textStep, toolStep } from './helpers.ts';
import { runAgent } from '../loop/agent-loop.ts';

test('raw context: the newest call as it went out, tools and results included, secrets out', async () => {
  const model = scriptedModel([toolStep('echo', { text: 'sk-abcdefghijklmnopqrstuv' }), textStep('done')]);
  const harness = makeHarness(model);
  const sentPrompts = new SentPrompts();
  const deps = { ...harness.deps, sentPrompts };
  const agent = makeAgent({ systemPrompt: 'You are a test agent. The door code is hunter22.' });
  await collect(runAgent(deps, { agent, userText: 'say it', thread: 'raw/1' }));

  const view = rawContext(deps, 'raw/1', agent, (text) => redactText(text, ['hunter22']));
  assert.equal(view.source, 'sent');
  assert.ok(view.at && view.model);
  const all = view.blocks.map((block) => block.text).join('\n');
  assert.doesNotMatch(all, /hunter22|sk-abcdef/);
  assert.match(view.blocks[0]!.text, /The door code is \[redacted\]/);
  assert.ok(view.blocks.some((block) => block.kind === 'tool' && block.name === 'echo' && block.text.includes('"text"')), 'the tool with its schema');
  const order = view.blocks.map((block) => block.kind).filter((kind) => kind !== 'tool' && kind !== 'system');
  assert.deepEqual(order, ['user', 'user', 'tool-call', 'tool-result'], 'the second call: the words, the clock beside them, the tool — not the answer it gave');
  assert.ok(view.blocks.every((block) => block.tokens > 0));
});

test('raw context: a session with no call since the start is put together again, and long text is counted out', async (t) => {
  const harness = await makeTestCore();
  t.after(() => harness.cleanup());
  const { core, config } = harness;
  const folder = config.allowedDirs[0]!;
  const session = core.codeSessions.create({ folder, model: 'test/mimi' });
  core.deps.messages.append({ thread: session.thread, traceId: 't', agent: 'x', role: 'user', content: 'ก'.repeat(70_000), text: 'ก'.repeat(70_000) });
  const view = rawContext(core.deps, session.thread, buildCodeSessionAgent(session), core.redact);
  assert.equal(view.source, 'rebuilt');
  assert.equal(view.at, null);
  assert.equal(view.blocks[0]!.kind, 'system');
  const said = view.blocks.at(-1)!;
  assert.equal(said.kind, 'user');
  assert.equal(said.text.length, 60_000);
  assert.ok(said.cutChars! >= 10_000);
});
