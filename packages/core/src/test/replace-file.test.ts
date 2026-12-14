import { test } from 'node:test';
import assert from 'node:assert/strict';
import { once } from 'node:events';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { Worker } from 'node:worker_threads';
import { replaceFile } from '../app/replace-file.ts';
import { ChatGptPlan } from '../providers/chatgpt-plan.ts';
import { CopilotPlan } from '../providers/copilot-plan.ts';

/**
 * Windows refuses to rename over a file that anything has open: a virus scanner, the search
 * indexer, or the `icacls` that the save before this one started.
 */

/** Holds `file` open for `ms` on another thread, as the writer blocks this one while it waits. */
async function holdOpen(file: string, ms: number): Promise<Worker> {
  const worker = new Worker(
    `const fs = require('node:fs');
     const { parentPort, workerData } = require('node:worker_threads');
     const fd = fs.openSync(workerData.file, 'r');
     parentPort.postMessage('open');
     Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, workerData.ms);
     fs.closeSync(fd);`,
    { eval: true, workerData: { file, ms } },
  );
  await once(worker, 'message');
  return worker;
}

const folder = () => fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-replace-'));
const leftovers = (dir: string) => fs.readdirSync(dir).filter((name) => name.endsWith('.tmp'));

test('a plan sign-in is saved while another program has its file open for a moment', async () => {
  // Both plans rewrite their file on sign-out; ChatGPT only when an account is stored.
  const account = { accessToken: 'at', clientId: 'app' };
  const plans = [
    { name: 'copilot-plan.json', stored: { githubToken: 'gh' }, open: (file: string) => new CopilotPlan(file) },
    {
      name: 'chatgpt-plan.json',
      stored: { hostId: 'urn:uuid:test', account },
      open: (file: string) => new ChatGptPlan(file, { fetchFn: async () => new Response('{}') }),
    },
  ];
  for (const { name, stored, open } of plans) {
    const dir = folder();
    const file = path.join(dir, name);
    fs.writeFileSync(file, JSON.stringify(stored));
    const plan = open(file);
    const holder = await holdOpen(file, 200);
    const released = once(holder, 'exit');
    await plan.disconnect();
    await released;
    assert.doesNotMatch(fs.readFileSync(file, 'utf8'), /"gh"|"at"/);
    assert.deepEqual(leftovers(dir), []);
  }
});

test('a file that stays blocked fails, and the temporary copy is not left behind', () => {
  const dir = folder();
  const target = path.join(dir, 'taken');
  fs.mkdirSync(path.join(target, 'inside'), { recursive: true });
  const temp = path.join(dir, 'taken.tmp');
  fs.writeFileSync(temp, 'a secret');
  assert.throws(() => replaceFile(temp, target));
  assert.deepEqual(leftovers(dir), []);
});
