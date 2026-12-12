import assert from 'node:assert/strict';
import { test } from 'node:test';
import { GeckoDriver, GeckoError, ELEMENT_KEY } from './geckodriver.ts';
import { FirefoxSession } from './firefox-session.ts';
import type { PageSnapshot } from './session.ts';

const snapshot: PageSnapshot = {
  url: 'https://example.com/a',
  title: 'A page',
  text: 'Welcome',
  truncated: false,
  items: [{ ref: 'e1', tag: 'input', type: 'password', name: '', sensitive: true }],
  scroll: { y: 0, height: 1000, view: 800 },
  handoff: { kind: 'login', detail: 'The page asks for a password.' },
};

function fakeDriver(found: Record<string, unknown> = { tag: 'input', type: 'text', name: 'q', sensitive: false }) {
  const calls: Array<{ method: string; path: string; body?: unknown }> = [];
  const handles = ['w1', 'w2'];
  let active = 'w1';
  const driver = {
    calls,
    url: async () => snapshot.url,
    title: async () => snapshot.title,
    navigate: async (url: string) => void calls.push({ method: 'POST', path: '/url', body: { url } }),
    back: async () => {},
    forward: async () => {},
    refresh: async () => {},
    execute: async (script: string, args: unknown[] = []) => {
      calls.push({ method: 'POST', path: '/execute/sync', body: { script: script.slice(0, 30), args } });
      if (script.includes('MAX_ITEMS')) return JSON.stringify(snapshot);
      if (script.includes('readyState')) return true;
      if (script.includes('data-mimi-ref')) return { ...found, x: 10, y: 20, element: { [ELEMENT_KEY]: 'el1' } };
      return null;
    },
    screenshot: async () => 'UE5HREFUQEE=',
    windowHandles: async () => handles,
    windowHandle: async () => active,
    switchWindow: async (handle: string) => {
      active = handle;
    },
    closeWindow: async () => {},
    actions: async (actions: unknown) => void calls.push({ method: 'POST', path: '/actions', body: actions }),
    elementValue: async (element: Record<string, string>, text: string) => void calls.push({ method: 'POST', path: '/element/el1/value', body: { element, text } }),
    deleteSession: async () => {},
  };
  return driver as unknown as GeckoDriver & { calls: typeof calls };
}

const session = (driver: GeckoDriver) =>
  new FirefoxSession({ connect: async () => driver, start: async () => { throw new Error('should not start'); }, sleep: async () => {} });

test('geckodriver maps W3C commands and surfaces WebDriver errors', async () => {
  const seen: string[] = [];
  const fetchFn = (async (url: string | URL | Request, init?: RequestInit) => {
    seen.push(`${init?.method ?? 'GET'} ${String(url)}`);
    if (String(url).endsWith('/session/s1/url') && init?.method === 'GET') return new Response(JSON.stringify({ value: 'https://example.com' }), { status: 200 });
    if (String(url).endsWith('/session/s1/execute/sync')) {
      assert.equal(JSON.parse(String(init?.body)).script, 'return 1');
      return new Response(JSON.stringify({ value: 1 }), { status: 200 });
    }
    return new Response(JSON.stringify({ value: { error: 'no such element', message: 'gone' } }), { status: 404 });
  }) as typeof fetch;
  const driver = new GeckoDriver('http://127.0.0.1:4444', 's1', fetchFn);
  assert.equal(await driver.url(), 'https://example.com');
  assert.equal(await driver.execute('return 1'), 1);
  await assert.rejects(() => driver.title(), (error: Error) => error instanceof GeckoError && /gone/.test(error.message));
  assert.deepEqual(seen[0], 'GET http://127.0.0.1:4444/session/s1/url');
});

test('FirefoxSession reads a snapshot and its handoff', async () => {
  const one = session(fakeDriver());
  const read = await one.run(() => one.snapshot());
  assert.deepEqual(read, snapshot);
  assert.equal(read.items[0]!.sensitive, true);
});

test('typing refuses password fields and secret fill refuses ordinary fields', async () => {
  const password = session(fakeDriver({ tag: 'input', type: 'password', name: '', sensitive: true }));
  await assert.rejects(() => password.run(() => password.type('e1', 'x')), /passwords themselves/);
  const ordinary = session(fakeDriver({ tag: 'input', type: 'text', name: 'q', sensitive: false }));
  await assert.rejects(() => ordinary.run(() => ordinary.typeSecret('e1', 'secret')), /only fills secret fields/);
});

test('FirefoxSession lists tabs and remembers which one is active', async () => {
  const one = session(fakeDriver());
  const tabs = await one.run(() => one.tabs());
  assert.deepEqual(tabs.map((tab) => [tab.index, tab.active]), [[1, true], [2, false]]);
  await one.run(() => one.switchTab(2));
  assert.equal((await one.run(() => one.tabs()))[1]!.active, true);
});

test('browser addresses stay on the public internet', async () => {
  const one = session(fakeDriver());
  await assert.rejects(() => one.run(() => one.open('http://127.0.0.1/secret')), /local/);
});

test('secret fill sends the value through WebDriver element send keys', async () => {
  const driver = fakeDriver({ tag: 'input', type: 'text', name: 'otp', sensitive: true });
  const one = session(driver);
  await one.run(() => one.typeSecret('e1', '123456'));
  assert.ok(driver.calls.some((call) => call.path === '/element/el1/value' && JSON.stringify(call.body).includes('123456')));
});
