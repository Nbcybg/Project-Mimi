import assert from 'node:assert/strict';
import { test } from 'node:test';
import { CHROME_EXTENSION_ID, FIREFOX_EXTENSION_ID, hostManifests } from './install.ts';
import { HOST_NAME } from './relay.ts';

test('one native host manifest per browser, with the right allowlist field', () => {
  const manifests = hostManifests('C:\\node.exe', 'C:\\native-host.ts', 'C:\\app.mimi.browser.cmd');
  assert.deepEqual(manifests.map((entry) => entry.browser), ['chrome', 'edge', 'firefox']);
  const chrome = manifests[0]!.body as { name: string; type: string; path: string; allowed_origins: string[] };
  const firefox = manifests[2]!.body as { name: string; allowed_extensions: string[]; allowed_origins?: string[] };
  assert.equal(chrome.name, HOST_NAME);
  assert.equal(chrome.type, 'stdio');
  assert.equal(chrome.path, 'C:\\app.mimi.browser.cmd');
  assert.deepEqual(chrome.allowed_origins, [`chrome-extension://${CHROME_EXTENSION_ID}/`]);
  assert.deepEqual(firefox.allowed_extensions, [FIREFOX_EXTENSION_ID]);
  assert.equal(firefox.allowed_origins, undefined);
  assert.equal(CHROME_EXTENSION_ID.length, 32);
});
