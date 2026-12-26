import assert from 'node:assert/strict';
import { test } from 'node:test';
import { AGENT_PRESETS, agentPresets } from '../agents/presets.ts';
import { makeTestCore } from './core-helpers.ts';

test('agent presets: every tool exists and none mixes untrusted content with the shell', async (t) => {
  const harness = await makeTestCore();
  t.after(() => harness.cleanup());
  const tools = harness.core.tools;
  const presets = agentPresets((name) => Boolean(tools.get(name)));
  assert.equal(presets.length, AGENT_PRESETS.length);
  for (const [index, preset] of presets.entries()) {
    assert.deepEqual(preset.tools, AGENT_PRESETS[index]!.tools, `${preset.id}: every listed tool is registered`);
    assert.doesNotThrow(() => tools.select(preset.tools), preset.id);
    assert.match(preset.name, /^[a-z][a-z0-9_-]*$/);
  }
  assert.equal(new Set(presets.map((preset) => preset.id)).size, presets.length);
  // Presets that read the web or mail never get a shell tool.
  const secretary = presets.find((preset) => preset.id === 'secretary')!;
  assert.ok(secretary.tools.includes('web_search'));
  assert.ok(!secretary.tools.some((name) => tools.get(name)?.risk === 'shell'));
});

test('agent presets: unknown tools are left out instead of failing the save', () => {
  const presets = agentPresets((name) => name !== 'web_search');
  assert.ok(presets.every((preset) => !preset.tools.includes('web_search')));
});

test('agent presets: shell presets carry ask_web beside run_shell (WP5 5d)', () => {
  for (const id of ['pc-helper', 'coder']) {
    const preset = AGENT_PRESETS.find((entry) => entry.id === id)!;
    assert.ok(preset.tools.includes('run_shell') && preset.tools.includes('ask_web'), `${id}: ask_web next to the shell`);
    assert.ok(!preset.tools.some((name) => name === 'web_search' || name === 'web_fetch'), `${id}: still no raw web readers`);
  }
});

test('agent presets: the web pair rides together, and never next to a shell (WP5 5a)', () => {
  for (const id of ['secretary', 'researcher']) {
    const preset = AGENT_PRESETS.find((entry) => entry.id === id)!;
    assert.ok(preset.tools.includes('web_search') && preset.tools.includes('web_fetch'), `${id}: searches and reads the web`);
  }
  for (const preset of AGENT_PRESETS.filter((entry) => entry.tools.includes('run_shell'))) {
    assert.ok(
      !preset.tools.some((name) => name === 'web_search' || name === 'web_fetch'),
      `${preset.id}: no web tools next to a shell`,
    );
  }
});

test('agent presets: the secretary shows places and comparisons as cards', () => {
  const secretary = AGENT_PRESETS.find((entry) => entry.id === 'secretary')!;
  assert.ok(secretary.tools.includes('map_search') && secretary.tools.includes('show_comparison'));
});

test('an agent file from before the card tools gets them at run time; a choice made in the file stands', async (t) => {
  const harness = await makeTestCore();
  t.after(() => harness.cleanup());
  const { core } = harness;
  const base = { ...core.agents.get(core.agents.names()[0]!), name: 'someone', overseerPowers: false };
  const added = (change: object) => {
    const agent = { ...base, ...change } as typeof base;
    return core.deps.extraTools!(agent, { agent, userText: '' }).map((tool) => tool.name).filter((name) => name === 'map_search' || name === 'show_comparison');
  };
  assert.deepEqual(added({ tools: ['web_search'] }), ['map_search', 'show_comparison']);
  assert.deepEqual(added({ tools: ['read_memory'] }), [], 'only for an agent that already searches the web');
  assert.deepEqual(added({ tools: ['web_search', 'show_comparison'] }), [], 'one of them listed: the other was left out on purpose');
  assert.deepEqual(added({ tools: ['web_search'], permissions: { map_search: 'deny' } }), ['show_comparison']);
  assert.deepEqual(added({ tools: ['web_search'], toolsOff: ['map_search', 'show_comparison'] }), [], 'unticked by the person');
  assert.deepEqual(added({ tools: ['web_search', 'run_shell'] }), [], 'never next to a shell');
  assert.deepEqual(added({ tools: ['ask_web', 'run_shell'] }), []);

  // Handing over a file: only the assistant everybody starts with, and only when it has no way to do it.
  const files = (change: object) => {
    const agent = { ...base, name: core.agents.names()[0]!, ...change } as typeof base;
    return core.deps.extraTools!(agent, { agent, userText: '' }).filter((tool) => tool.name === 'export_document').length;
  };
  assert.equal(files({ tools: ['web_search'] }), 1);
  assert.equal(files({ tools: ['web_search', 'map_search', 'show_comparison'] }), 1, 'having the cards does not stop it');
  assert.equal(files({ tools: ['web_search'], name: 'someone' }), 0);
  assert.equal(files({ tools: ['web_search', 'write_file'] }), 0);
  assert.equal(files({ tools: ['web_search'], toolsOff: ['export_document'] }), 0);
  assert.equal(files({ tools: ['web_search', 'run_shell'] }), 0);
});
