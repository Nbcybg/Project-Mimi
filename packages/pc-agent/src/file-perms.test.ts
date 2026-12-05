import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { restrictFileToOwner } from './file-perms.ts';
import { dialogEnv } from './local-consent.ts';
import { sanitizedEnv } from './process.ts';

test('a consent dialog runs on the stripped environment, never on the agent token', () => {
  const saved = process.env.MIMI_TOKEN;
  process.env.MIMI_TOKEN = 'tok-should-not-reach-the-dialog';
  try {
    for (const platform of ['win32', 'darwin', 'linux'] as const) {
      const env = dialogEnv(platform, 'คำถาม', 'หัวข้อ');
      assert.equal(env.MIMI_TOKEN, undefined, platform);
      assert.equal(env.MIMI_CONSENT_TEXT, 'คำถาม', platform);
      assert.equal(env.MIMI_CONSENT_TITLE, 'หัวข้อ', platform);
      // The dialog can still be found and run.
      assert.ok(env.PATH !== undefined || env.Path !== undefined, platform);
    }
    assert.equal(sanitizedEnv().MIMI_TOKEN, undefined);
  } finally {
    if (saved === undefined) delete process.env.MIMI_TOKEN;
    else process.env.MIMI_TOKEN = saved;
  }
});

test('locking a file down to its owner never breaks the file itself', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-file-perms-'));
  const file = path.join(dir, 'secrets.json');
  fs.writeFileSync(file, '{"k":"v"}');
  // A no-op on POSIX, an icacls call on Windows; either way the file stays readable.
  restrictFileToOwner(file);
  restrictFileToOwner(path.join(dir, 'not-there.json'));
  assert.equal(fs.readFileSync(file, 'utf8'), '{"k":"v"}');
  fs.rmSync(dir, { recursive: true, force: true });
});
