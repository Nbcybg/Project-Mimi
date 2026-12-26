import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { pathToFileURL } from 'node:url';

const script = pathToFileURL(path.resolve(import.meta.dirname, '../../../../scripts/pack-core.mjs')).href;

test('the packed core finds @mimi/* after a zip or the installer copied it', async (t) => {
  const { unlinkWorkspaces } = (await import(script)) as { unlinkWorkspaces: (target: string) => void };
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-pack-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const target = path.join(root, 'core');
  for (const name of ['core', 'shared', 'pc-agent']) {
    fs.mkdirSync(path.join(target, 'packages', name, 'src'), { recursive: true });
    const exports = name === 'core' ? undefined : { '.': './src/index.ts' };
    fs.writeFileSync(path.join(target, 'packages', name, 'package.json'), JSON.stringify({ name: `@mimi/${name}`, type: 'module', exports }));
    fs.writeFileSync(path.join(target, 'packages', name, 'src', 'index.ts'), `export const who: string = '${name}';\n`);
    fs.mkdirSync(path.join(target, 'node_modules', '@mimi'), { recursive: true });
    // What npm leaves behind on Windows.
    fs.symlinkSync(path.join(target, 'packages', name), path.join(target, 'node_modules', '@mimi', name), 'junction');
  }
  fs.writeFileSync(
    path.join(target, 'packages', 'core', 'src', 'main.ts'),
    "import * as shared from '@mimi/shared';\nimport * as agent from '@mimi/pc-agent';\nconst out: string = `${shared.who} ${agent.who}`;\nconsole.log(out);\n",
  );

  unlinkWorkspaces(target);

  // A zip keeps files only: a link that is left would come out as a copied folder here.
  const installed = path.join(root, 'installed');
  fs.cpSync(target, installed, { recursive: true, dereference: true });
  fs.rmSync(target, { recursive: true, force: true });
  const out = execFileSync(process.execPath, [path.join(installed, 'packages', 'core', 'src', 'main.ts')], { encoding: 'utf8' });
  assert.equal(out.trim(), 'shared pc-agent');
});
