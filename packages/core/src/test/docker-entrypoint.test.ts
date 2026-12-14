import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('../../../../scripts/docker-entrypoint.sh', import.meta.url));
const probe = spawnSync('sh', ['-c', 'id -u'], { encoding: 'utf8' });
/** As root the script changes folder owners and needs setpriv: that half is Docker's to prove. */
const skip = probe.status !== 0 ? 'no sh here' : probe.stdout.trim() === '0' ? 'running as root' : false;

test('the entrypoint writes the seeded config once, and never over a file that is there', { skip }, (t) => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-entry-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const config = path.join(dir, 'user', 'mimi-personal.json').replaceAll('\\', '/');
  const run = (env: Record<string, string>) =>
    spawnSync('sh', [script.replaceAll('\\', '/'), 'sh', '-c', 'echo started'], { encoding: 'utf8', env: { ...process.env, MIMI_CONFIG: '', MIMI_CONFIG_SEED: '', ...env } });

  const bare = run({ MIMI_CONFIG: config });
  assert.equal(bare.status, 0, bare.stderr);
  assert.ok(!fs.existsSync(config), 'no seed, no file');

  const seed = '{ "model": "lab/one", "note": "$HOME `id` \\"quoted\\"" }';
  const first = run({ MIMI_CONFIG: config, MIMI_CONFIG_SEED: seed });
  assert.equal(first.status, 0, first.stderr);
  assert.match(first.stdout, /wrote .*mimi-personal\.json[\s\S]*started/);
  assert.equal(fs.readFileSync(config, 'utf8'), `${seed}\n`, 'the text is written as it is, not run');

  const second = run({ MIMI_CONFIG: config, MIMI_CONFIG_SEED: '{ "model": "lab/two" }' });
  assert.equal(second.status, 0, second.stderr);
  assert.equal(second.stdout.trim(), 'started');
  assert.equal(fs.readFileSync(config, 'utf8'), `${seed}\n`);
});
