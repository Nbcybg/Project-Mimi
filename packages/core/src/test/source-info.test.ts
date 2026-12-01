import assert from 'node:assert/strict';
import fs from 'node:fs';
import { test } from 'node:test';
import { LICENSE_ID, sourceInfo } from '../server/source-info.ts';

const root = new URL('../../../../', import.meta.url);

test('source: the main repository unless the host or the operator names the running source', () => {
  assert.deepEqual(sourceInfo({}), { license: 'AGPL-3.0-only', source: 'https://github.com/Nbcybg/Project-Mimi' });
  const railway = { RAILWAY_GIT_COMMIT_SHA: 'a'.repeat(40), RAILWAY_GIT_REPO_OWNER: 'someone', RAILWAY_GIT_REPO_NAME: 'fork' };
  assert.equal(sourceInfo(railway).source, `https://github.com/someone/fork/tree/${'a'.repeat(40)}`);
  // Half of it is not enough to name a commit.
  assert.equal(sourceInfo({ RAILWAY_GIT_COMMIT_SHA: 'a'.repeat(40) }).source, 'https://github.com/Nbcybg/Project-Mimi');
  assert.equal(sourceInfo({ ...railway, MIMI_SOURCE_URL: ' https://git.example.test/mine ' }).source, 'https://git.example.test/mine');
});

test('source: a MIMI_SOURCE_URL that is not a web address is an error, never the upstream repository', () => {
  for (const value of ['git.example.test/mine', 'file:///c:/source', 'javascript:alert(1)']) {
    assert.throws(() => sourceInfo({ MIMI_SOURCE_URL: value }), /MIMI_SOURCE_URL/, value);
  }
});

test('license: every package says the same, and the packaged apps carry the license files', () => {
  for (const file of ['package.json', 'packages/core/package.json', 'packages/desktop/package.json', 'packages/pc-agent/package.json', 'packages/shared/package.json', 'apps/tauri/package.json']) {
    assert.equal((JSON.parse(fs.readFileSync(new URL(file, root), 'utf8')) as { license?: string }).license, LICENSE_ID, file);
  }
  assert.match(fs.readFileSync(new URL('LICENSE', root), 'utf8'), /^\s*GNU AFFERO GENERAL PUBLIC LICENSE\s+Version 3, 19 November 2007/);
  for (const file of ['scripts/pack-core.mjs', 'scripts/build-win-native.mjs', 'scripts/build-win.mjs', 'scripts/build-mac.mjs', 'Dockerfile']) {
    const text = fs.readFileSync(new URL(file, root), 'utf8');
    assert.match(text, /THIRD-PARTY-NOTICES\.md|copyLicenseFiles/, file);
  }
});
