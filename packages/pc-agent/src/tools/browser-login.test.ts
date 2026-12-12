import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import type { ToolContext } from '@mimi/shared';
import { BrowserSession, type BrowserDeps } from '../browser/session.ts';
import type { CdpClient } from '../browser/cdp.ts';
import { browserLoginWait, browserRequestLoginTool, browserTools, loginWaitMs, setBrowserSession, type AnyBrowserSession } from './browser.ts';

after(() => {
  setBrowserSession(null);
});

const context = (browserProfile?: string): ToolContext => ({
  traceId: 'trace-login',
  thread: 'thread-login',
  agent: 'mimi',
  allowedDirs: [],
  ...(browserProfile === undefined ? {} : { browserProfile }),
});

/** A scripted stand-in for one profile's browser: records every method the tools touched. */
function fakeSession() {
  const calls: string[] = [];
  const session = {
    calls,
    async run<T>(job: () => Promise<T>): Promise<T> {
      return job();
    },
    async showWindow(): Promise<void> {
      calls.push('showWindow');
    },
    async open(url: string) {
      calls.push(`open:${url}`);
      return { url, title: 'Sign in' };
    },
    async snapshot() {
      calls.push('snapshot');
      return {
        url: 'https://site.test/login',
        title: 'Sign in',
        text: 'Please sign in',
        truncated: false,
        items: [{ ref: 'e1', tag: 'input', type: 'password', name: 'Password', sensitive: true }],
        scroll: { y: 0, height: 800, view: 800 },
      };
    },
    async screenshot() {
      calls.push('screenshot');
      throw new Error('the screenshot must not be reached');
    },
    async close() {
      calls.push('close');
    },
  };
  return session as unknown as AnyBrowserSession & { calls: string[] };
}

const tool = (name: string) => {
  const found = browserTools.find((entry) => entry.name === name);
  assert.ok(found, `${name} is one of the browser tools`);
  return found!;
};

/** Lets the open job of a just-started wait run to the point where the page is up. */
const settle = () => new Promise<void>((resolve) => setTimeout(resolve, 20));

test('the wait budget defaults to 5 minutes and follows MIMI_LOGIN_TIMEOUT_MS', () => {
  const before = process.env.MIMI_LOGIN_TIMEOUT_MS;
  try {
    delete process.env.MIMI_LOGIN_TIMEOUT_MS;
    assert.equal(loginWaitMs(), 5 * 60_000);
    process.env.MIMI_LOGIN_TIMEOUT_MS = '2000';
    assert.equal(loginWaitMs(), 2_000);
    process.env.MIMI_LOGIN_TIMEOUT_MS = 'nonsense';
    assert.equal(loginWaitMs(), 5 * 60_000);
  } finally {
    if (before === undefined) delete process.env.MIMI_LOGIN_TIMEOUT_MS;
    else process.env.MIMI_LOGIN_TIMEOUT_MS = before;
  }
});

test('browser_request_login opens the page in the calling agent\'s own profile and waits for the card', async () => {
  const shared = fakeSession();
  const own = fakeSession();
  setBrowserSession(shared);
  setBrowserSession(own, 'p-aaaaaaaaaaaaaaaa');
  try {
    const waiting = browserRequestLoginTool.execute(
      { action: 'open', url: 'https://site.test/login', reason: 'อ่านหน้าบัญชี', login_id: 'login-aaaa-1', timeout_ms: 60_000 },
      context('p-aaaaaaaaaaaaaaaa'),
    );
    await settle();
    // The lock is up before the browser is even touched, and only on that profile.
    assert.equal(browserLoginWait('p-aaaaaaaaaaaaaaaa')?.url, 'https://site.test/login');
    assert.equal(browserLoginWait('p-aaaaaaaaaaaaaaaa')?.profile, 'p-aaaaaaaaaaaaaaaa');
    assert.equal(browserLoginWait(undefined), undefined, 'the shared browser is not locked');
    assert.ok(own.calls.includes('showWindow'), `the window is made visible first, got: ${own.calls.join(', ')}`);
    assert.ok(own.calls.includes('open:https://site.test/login'), `the page is opened, got: ${own.calls.join(', ')}`);
    assert.equal(shared.calls.length, 0, 'the shared browser is untouched');

    assert.equal(
      await browserRequestLoginTool.execute({ action: 'answer', login_id: 'login-aaaa-1', outcome: 'done' }, context()),
      'answered',
    );
    assert.equal(await waiting, 'done', 'the only thing the tool ever returns is the outcome');
    assert.equal(browserLoginWait('p-aaaaaaaaaaaaaaaa'), undefined, 'the profile is unlocked again');
  } finally {
    setBrowserSession(null);
  }
});

test('while the user signs in, snapshot and screenshot answer with a wait note and never touch the page', async () => {
  const own = fakeSession();
  setBrowserSession(own, 'p-bbbbbbbbbbbbbbbb');
  try {
    const waiting = browserRequestLoginTool.execute(
      { action: 'open', url: 'https://site.test/login', reason: 'อ่านหน้าบัญชี', login_id: 'login-bbbb-1', timeout_ms: 60_000 },
      context('p-bbbbbbbbbbbbbbbb'),
    );
    await settle();
    const before = own.calls.length;
    const inputs: Record<string, unknown> = {
      browser_snapshot: {},
      browser_screenshot: {},
      browser_open: { url: 'https://site.test/other' },
      browser_tabs: {},
      browser_close: {},
    };
    for (const name of Object.keys(inputs)) {
      const answer = await tool(name).execute(inputs[name] as never, context('p-bbbbbbbbbbbbbbbb'));
      assert.match(answer, /user is signing in at https:\/\/site\.test\/login/, name);
      assert.match(answer, /locked/i, `${name} says the profile is locked, not an error`);
    }
    assert.equal(own.calls.length, before, 'no browser call was made while the user types');

    // The other profile is not locked: its tools work as usual.
    const other = fakeSession();
    setBrowserSession(other, 'p-cccccccccccccccc');
    const answer = await tool('browser_snapshot').execute({} as never, context('p-cccccccccccccccc'));
    assert.match(answer, /Elements you can use/);
    assert.ok(other.calls.includes('snapshot'));

    await browserRequestLoginTool.execute({ action: 'answer', login_id: 'login-bbbb-1', outcome: 'cancel' }, context());
    assert.equal(await waiting, 'cancel');
    assert.ok(own.calls.includes('snapshot') === false, 'the locked profile was never read');
  } finally {
    setBrowserSession(null);
  }
});

test('a late or unknown answer ends nothing, and a second sign-in on the same profile is refused', async () => {
  const own = fakeSession();
  setBrowserSession(own, 'p-dddddddddddddddd');
  try {
    assert.equal(
      await browserRequestLoginTool.execute({ action: 'answer', login_id: 'login-nope-1', outcome: 'done' }, context()),
      'no-wait',
    );
    const waiting = browserRequestLoginTool.execute(
      { action: 'open', url: 'https://site.test/login', reason: 'อ่านหน้าบัญชี', login_id: 'login-dddd-1', timeout_ms: 60_000 },
      context('p-dddddddddddddddd'),
    );
    await assert.rejects(
      browserRequestLoginTool.execute(
        { action: 'open', url: 'https://other.test/login', reason: 'อีกหน้า', login_id: 'login-dddd-2', timeout_ms: 60_000 },
        context('p-dddddddddddddddd'),
      ),
      /already waiting for the user on this browser profile; only one at a time/,
    );
    // A duplicate answer changes nothing; the wait still ends properly.
    await browserRequestLoginTool.execute({ action: 'answer', login_id: 'login-dddd-1', outcome: 'done' }, context());
    assert.equal(
      await browserRequestLoginTool.execute({ action: 'answer', login_id: 'login-dddd-1', outcome: 'cancel' }, context()),
      'no-wait',
    );
    assert.equal(await waiting, 'done');
  } finally {
    setBrowserSession(null);
  }
});

test('nobody finishing in time answers timeout, and the profile is unlocked afterwards', async () => {
  const own = fakeSession();
  setBrowserSession(own, 'p-eeeeeeeeeeeeeeee');
  try {
    const answer = await browserRequestLoginTool.execute(
      { action: 'open', url: 'https://site.test/login', reason: 'อ่านหน้าบัญชี', login_id: 'login-eeee-1', timeout_ms: 1_000 },
      context('p-eeeeeeeeeeeeeeee'),
    );
    assert.equal(answer, 'timeout');
    assert.equal(browserLoginWait('p-eeeeeeeeeeeeeeee'), undefined, 'an expired lock is not in the way');
    const snapshot = await tool('browser_snapshot').execute({} as never, context('p-eeeeeeeeeeeeeeee'));
    assert.match(snapshot, /Elements you can use/, 'the browser works again after the wait');
  } finally {
    setBrowserSession(null);
  }
});

test('showWindow starts a hidden-run browser again as a window (WP5 5e)', async () => {
  const before = process.env.MIMI_BROWSER_HEADLESS;
  const listeners: Array<() => void> = [];
  let startedVisible = 0;
  let startedHidden = 0;
  const cdp = {
    async send(method: string): Promise<unknown> {
      if (method === 'Target.getTargets') return { targetInfos: [{ targetId: 't1', type: 'page', title: 'Example', url: 'https://example.com/' }] };
      if (method === 'Target.attachToTarget') return { sessionId: 's1' };
      if (method === 'Browser.close') for (const listener of listeners) listener();
      return {};
    },
    onClose(listener: () => void) {
      listeners.push(listener);
    },
    close() {},
  } as unknown as CdpClient;
  const deps: BrowserDeps = {
    connect: async () => cdp,
    start: async () => {
      startedHidden++;
      return 'ws://127.0.0.1:1/hidden';
    },
    startVisible: async () => {
      startedVisible++;
      return 'ws://127.0.0.1:1/visible';
    },
    existing: () => undefined,
    idleMs: 0,
  };
  try {
    process.env.MIMI_BROWSER_HEADLESS = '1';
    const session = new BrowserSession(deps);
    // Without a browser running, the sign-in start is the visible one.
    await session.showWindow();
    await session.run(() => session.tabs());
    assert.equal(startedVisible, 1);
    assert.equal(startedHidden, 0);
    // A browser already running hidden is closed and started again as a window.
    const running = new BrowserSession(deps);
    await running.run(() => running.tabs());
    assert.equal(startedHidden, 1, 'the plain start is the hidden one');
    await running.showWindow();
    await running.run(() => running.tabs());
    assert.equal(startedVisible, 2, 'the restart after showWindow is the visible one');
    assert.equal(startedHidden, 1, 'no further hidden start');
  } finally {
    if (before === undefined) delete process.env.MIMI_BROWSER_HEADLESS;
    else process.env.MIMI_BROWSER_HEADLESS = before;
  }
});

test('without the hidden setting, showWindow leaves the browser alone', async () => {
  const before = process.env.MIMI_BROWSER_HEADLESS;
  let started = 0;
  const cdp = {
    async send(method: string): Promise<unknown> {
      if (method === 'Target.getTargets') return { targetInfos: [{ targetId: 't1', type: 'page', title: 'Example', url: 'https://example.com/' }] };
      if (method === 'Target.attachToTarget') return { sessionId: 's1' };
      return {};
    },
    onClose() {},
    close() {},
  } as unknown as CdpClient;
  const session = new BrowserSession({
    connect: async () => cdp,
    start: async () => {
      started++;
      return 'ws://127.0.0.1:1/plain';
    },
    startVisible: async () => {
      throw new Error('the visible start must not be used when the browser is not hidden');
    },
    existing: () => undefined,
    idleMs: 0,
  });
  try {
    delete process.env.MIMI_BROWSER_HEADLESS;
    await session.run(() => session.tabs());
    await session.showWindow();
    await session.run(() => session.tabs());
    assert.equal(started, 1, 'the one plain start is all there is');
  } finally {
    if (before === undefined) delete process.env.MIMI_BROWSER_HEADLESS;
    else process.env.MIMI_BROWSER_HEADLESS = before;
  }
});
