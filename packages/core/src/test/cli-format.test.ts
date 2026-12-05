import assert from 'node:assert/strict';
import { test } from 'node:test';
import { modelSwitchText, workflowSummary } from '../cli/format.ts';

test('CLI model-switch line names both models, the code and the reason', () => {
  const line = modelSwitchText({ from: 'test/chat', to: 'test/backup', code: 'E-RATE-429', reason: 'Rate limit reached' });
  assert.equal(line, 'test/chat → test/backup: E-RATE-429 Rate limit reached');
});

test('CLI workflow summary is readable, and keeps the JSON form untouched elsewhere', () => {
  const result = { name: 'remote-flow', ok: true, result: 'set\nfinished', nodes: [] };
  assert.equal(workflowSummary('mimi', 'remote-flow', result), 'remote-flow (mimi) — ok\nset finished');
  assert.equal(workflowSummary('mimi', 'named', { name: 'saved-name', ok: false, result: 'boom' }), 'saved-name (mimi) — failed\nboom');
  assert.match(workflowSummary('mimi', 'x', { ok: true, result: 'x'.repeat(400) }), /\.\.\.$/);
  assert.equal(JSON.stringify(result), '{"name":"remote-flow","ok":true,"result":"set\\nfinished","nodes":[]}', '--json still prints the raw result');
});
