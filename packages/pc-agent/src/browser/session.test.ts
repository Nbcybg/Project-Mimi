import assert from 'node:assert/strict';
import { test } from 'node:test';
import { BrowserSession, browserIdleMs, DEFAULT_BROWSER_IDLE_MS, type BrowserDeps } from './session.ts';
import type { CdpClient } from './cdp.ts';

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

function fakeCdp() {
  const sent: string[] = [];
  const listeners: Array<() => void> = [];
  const client = {
    sent,
    async send(method: string): Promise<unknown> {
      sent.push(method);
      if (method === 'Browser.close') for (const listener of listeners) listener();
      if (method === 'Target.getTargets') return { targetInfos: [{ targetId: 't1', type: 'page', title: 'Example', url: 'https://example.com/' }] };
      if (method === 'Target.attachToTarget') return { sessionId: 's1' };
      return {};
    },
    onClose(listener: () => void) {
      listeners.push(listener);
    },
    close() {},
  };
  return client as unknown as CdpClient & { sent: string[] };
}

function rig(idleMs: number) {
  const cdp = fakeCdp();
  const deps: BrowserDeps = {
    connect: async () => cdp,
    start: async () => 'ws://127.0.0.1:1/devtools',
    existing: () => undefined,
    idleMs,
  };
  return { cdp, session: new BrowserSession(deps) };
}

test('the idle budget defaults to env, then 120 s', () => {
  const before = process.env.MIMI_AGENT_BROWSER_IDLE_MS;
  try {
    delete process.env.MIMI_AGENT_BROWSER_IDLE_MS;
    assert.equal(browserIdleMs(undefined), DEFAULT_BROWSER_IDLE_MS);
    assert.equal(DEFAULT_BROWSER_IDLE_MS, 120_000);
    process.env.MIMI_AGENT_BROWSER_IDLE_MS = '45000';
    assert.equal(browserIdleMs(undefined), 45_000);
    assert.equal(browserIdleMs(7), 7); // an explicit dep wins over the env
    process.env.MIMI_AGENT_BROWSER_IDLE_MS = 'nonsense';
    assert.equal(browserIdleMs(undefined), DEFAULT_BROWSER_IDLE_MS);
  } finally {
    if (before === undefined) delete process.env.MIMI_AGENT_BROWSER_IDLE_MS;
    else process.env.MIMI_AGENT_BROWSER_IDLE_MS = before;
  }
});

test('an idle browser closes itself after the budget', async () => {
  const { cdp, session } = rig(25);
  await session.run(() => session.tabs());
  assert.ok(!cdp.sent.includes('Browser.close'));
  await sleep(150);
  assert.ok(cdp.sent.includes('Browser.close'), `expected idle close, got: ${cdp.sent.join(', ')}`);
});

test('an idle budget of 0 disables the self-close', async () => {
  const { cdp, session } = rig(0);
  await session.run(() => session.tabs());
  await sleep(120);
  assert.ok(!cdp.sent.includes('Browser.close'));
  await session.close();
});

test('a running job is never closed mid-flight by the idle timer', async () => {
  const { cdp, session } = rig(25);
  let closedDuringJob = false;
  await session.run(async () => {
    await session.tabs();
    await sleep(80); // the 25 ms budget lapses while this job still runs
    closedDuringJob = cdp.sent.includes('Browser.close');
  });
  assert.equal(closedDuringJob, false);
  await session.close();
});
