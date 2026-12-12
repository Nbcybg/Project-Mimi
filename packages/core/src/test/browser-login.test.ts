import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import { browserRequestLoginTool, browserTools, setBrowserSession, type AnyBrowserSession } from '@mimi/pc-agent';
import type { PcLoginView } from '@mimi/shared';
import { PC_OFFLINE } from '../tools/executor.ts';
import {
  createBrowserLoginTool,
  loginTimeoutMs,
  pendingBrowserLogins,
  resolveBrowserLogin,
  wireBrowserLogin,
  type BrowserLoginRelay,
} from '../tools/browser-login-tools.ts';
import type { ToolContext } from '../tools/registry.ts';

after(() => {
  setBrowserSession(null);
  wireBrowserLogin(undefined);
});

const context = (browserProfile?: string): ToolContext => ({
  traceId: 'trace-login',
  thread: 'thread-login',
  agent: 'mimi',
  allowedDirs: [],
  ...(browserProfile === undefined ? {} : { browserProfile }),
});

/** A scripted stand-in for the PC's browser: the user is "typing" a secret it never gives out. */
function fakeSession() {
  const calls: string[] = [];
  const session = {
    calls,
    /** What the user typed into the window; nothing below ever hands it to anyone. */
    typed: '',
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
    async close() {
      calls.push('close');
    },
  };
  return session as unknown as AnyBrowserSession & { calls: string[]; typed: string };
}

/** A relay that records everything the card would see; the PC runs in-process on the fake session. */
function fakeRelay(): {
  relay: BrowserLoginRelay;
  announced: PcLoginView[];
  ended: Array<{ id: string; outcome: string }>;
} {
  const announced: PcLoginView[] = [];
  const ended: Array<{ id: string; outcome: string }> = [];
  const relay: BrowserLoginRelay = {
    // "Offline, and the core is not the PC" is the honest shape of a cloud core without an agent.
    pc: {
      get online() {
        return false;
      },
      get allowedDirs() {
        return [];
      },
      execute: () => Promise.reject(new Error('not used in this relay')),
    },
    localPcTools: true,
    pcName: () => 'test-pc',
    sessionOf: () => undefined,
    agentName: (agent) => agent,
    announce: (view) => announced.push(view),
    ended: (id, outcome) => ended.push({ id, outcome }),
  };
  return { relay, announced, ended };
}

test('the wait budget defaults to 5 minutes and follows MIMI_LOGIN_TIMEOUT_MS', () => {
  const before = process.env.MIMI_LOGIN_TIMEOUT_MS;
  try {
    delete process.env.MIMI_LOGIN_TIMEOUT_MS;
    assert.equal(loginTimeoutMs(), 5 * 60_000);
    process.env.MIMI_LOGIN_TIMEOUT_MS = '2000';
    assert.equal(loginTimeoutMs(), 2_000);
    process.env.MIMI_LOGIN_TIMEOUT_MS = 'nonsense';
    assert.equal(loginTimeoutMs(), 5 * 60_000);
  } finally {
    if (before === undefined) delete process.env.MIMI_LOGIN_TIMEOUT_MS;
    else process.env.MIMI_LOGIN_TIMEOUT_MS = before;
  }
});

test('without a PC agent (and no local browser), the tool answers PC offline like every other PC tool', async () => {
  const tool = createBrowserLoginTool();
  await assert.rejects(tool.execute({ url: 'https://site.test/login', reason: 'อ่านหน้าบัญชี' }, context()), (error: Error) => {
    assert.equal(error.message, PC_OFFLINE);
    return true;
  });
});

test('the card shows url, reason, agent and the PC; the answer of its buttons ends the wait', async () => {
  const browser = fakeSession();
  setBrowserSession(browser, 'p-aaaaaaaaaaaaaaaa');
  const { relay, announced, ended } = fakeRelay();
  wireBrowserLogin(relay);
  const tool = createBrowserLoginTool();
  assert.deepEqual({ risk: tool.risk, target: tool.target }, { risk: 'network', target: 'core' });

  const waiting = tool.execute({ url: 'https://site.test/login', reason: 'อ่านหน้าบัญชี' }, context('p-aaaaaaaaaaaaaaaa'));
  // The card is up as soon as the wait starts; a client that connects now is replayed it.
  await new Promise((resolve) => setTimeout(resolve, 20));
  assert.equal(announced.length, 1);
  const view = announced[0]!;
  assert.deepEqual(
    { url: view.url, reason: view.reason, agent: view.agent, pcName: view.pcName },
    { url: 'https://site.test/login', reason: 'อ่านหน้าบัญชี', agent: 'mimi', pcName: 'test-pc' },
  );
  assert.deepEqual(pendingBrowserLogins().map((pending) => pending.id), [view.id]);
  assert.ok(browser.calls.includes('open:https://site.test/login'), 'the page went up in the fake window');
  // The user "types" their password in the window; nothing of it is ever asked for.
  browser.typed = 'dummy-password-do-not-leak';
  assert.equal(resolveBrowserLogin(view.id, 'done'), true);

  const answer = await waiting;
  assert.match(answer, /user has signed in at https:\/\/site\.test\/login/);
  assert.match(answer, /browser_open or browser_snapshot/);
  // No page content ever travelled: not the title, not the text, not the field.
  assert.doesNotMatch(answer, /Sign in|Please sign in|Password|dummy-password/);
  assert.deepEqual(ended, [{ id: view.id, outcome: 'done' }]);
  assert.deepEqual(pendingBrowserLogins(), []);
  // A press after the wait is over (or for an id that never was) finds nothing to end.
  assert.equal(resolveBrowserLogin(view.id, 'done'), false);
  assert.equal(resolveBrowserLogin('never-was-a-wait', 'cancel'), false);
});

test('cancel and the PC\'s own timeout end the wait as their own outcomes', async () => {
  const before = process.env.MIMI_LOGIN_TIMEOUT_MS;
  try {
    process.env.MIMI_LOGIN_TIMEOUT_MS = '1000';
    const browser = fakeSession();
    setBrowserSession(browser);
    const { relay, announced, ended } = fakeRelay();
    wireBrowserLogin(relay);
    const tool = createBrowserLoginTool();

    const cancelled = await Promise.all([
      tool.execute({ url: 'https://site.test/login', reason: 'ทดสอบ' }, context()),
      (async () => {
        await new Promise((resolve) => setTimeout(resolve, 20));
        assert.equal(resolveBrowserLogin(announced[0]!.id, 'cancel'), true);
        // resolveBrowserLogin only ends the wait; the tool call comes back on its own.
      })(),
    ]).then(([answer]) => answer);
    assert.match(cancelled, /user cancelled signing in at https:\/\/site\.test\/login/);
    assert.deepEqual(ended.map((entry) => entry.outcome), ['cancel']);

    const timedOut = await tool.execute({ url: 'https://site.test/login', reason: 'ทดสอบ' }, context());
    assert.match(timedOut, /Nobody finished signing in at https:\/\/site\.test\/login/);
    assert.deepEqual(ended.map((entry) => entry.outcome), ['cancel', 'timeout']);
  } finally {
    if (before === undefined) delete process.env.MIMI_LOGIN_TIMEOUT_MS;
    else process.env.MIMI_LOGIN_TIMEOUT_MS = before;
  }
});

test('a PC failure takes the card down and tells the agent what went wrong', async () => {
  const browser = fakeSession();
  browser.open = async () => {
    throw new Error('No Edge or Chrome was found.');
  };
  setBrowserSession(browser);
  const { relay, announced, ended } = fakeRelay();
  wireBrowserLogin(relay);
  const tool = createBrowserLoginTool();

  await assert.rejects(tool.execute({ url: 'https://site.test/login', reason: 'ทดสอบ' }, context()), /No Edge or Chrome/);
  assert.equal(announced.length, 1, 'the card went up first');
  assert.deepEqual(ended.map((entry) => entry.outcome), ['gone']);
  assert.deepEqual(pendingBrowserLogins(), []);
});

test('the PC agent side (browser_request_login) is offered to the core but never selectable by an agent', () => {
  assert.ok(browserRequestLoginTool.name === 'browser_request_login');
  // It travels in the internal list, not the one agents pick from.
  assert.ok(!browserTools.some((entry) => entry.name === 'browser_request_login'));
  assert.equal(browserRequestLoginTool.risk, 'read', 'the card is the ask: the PC itself never adds a second question');
});
