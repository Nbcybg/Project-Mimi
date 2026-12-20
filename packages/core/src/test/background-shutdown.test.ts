import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { pbkdf2 } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import { shellStopTool, startBackground } from '@mimi/pc-agent';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';

/**
 * A command started in the background (a dev server, a watcher) outlives the shell that
 * started it. Once Mimi closes, nothing can list or stop it, so closing has to.
 */

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));
const ROOT = path.resolve(import.meta.dirname, '../../../..');
/** Says its own id, then stays until something stops it. */
const COMMAND = `node -e "console.log('pid', process.pid); setInterval(() => {}, 1000)"`;

const alive = (pid: number) => {
  try {
    process.kill(pid, 0);
    return true;
  } catch {
    return false;
  }
};

async function until<T>(read: () => T | undefined, what: string, timeoutMs = 20_000): Promise<T> {
  const deadline = Date.now() + timeoutMs;
  for (;;) {
    const value = read();
    if (value !== undefined) return value;
    if (Date.now() > deadline) throw new Error(`still no ${what}`);
    await sleep(50);
  }
}

const printedPid = (file: string) => () => {
  const found = fs.existsSync(file) ? /pid (\d+)/.exec(fs.readFileSync(file, 'utf8')) : null;
  return found ? Number(found[1]) : undefined;
};

/** A failing test must not leave the program behind: it would keep the whole run open. */
const reap = (t: TestContext, pid: number) => t.after(() => void (alive(pid) && process.kill(pid)));

test('closing the core stops the commands it started in the background', async (t) => {
  const parts = testCoreParts({});
  const server = await startServer({ ...parts.config, token: 'test-token', host: '127.0.0.1', port: 0, localPcTools: true }, parts.coreOptions);
  const job = await startBackground(COMMAND, { cwd: parts.root });
  const pid = await until(printedPid(job.logFile), 'program');
  reap(t, pid);
  await server.close();
  await until(() => (alive(pid) ? undefined : true), 'end of the program', 2_000);
  fs.rmSync(parts.root, { recursive: true, force: true });
});

test('a PC agent the app closes stops the commands it started in the background', async (t) => {
  const parts = testCoreParts({});
  const token = 'stdin-token';
  const server = await startServer({ ...parts.config, token, host: '127.0.0.1', port: 0, localPcTools: false }, parts.coreOptions);
  t.after(async () => {
    await server.close();
    fs.rmSync(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  const pcDir = fs.realpathSync.native(fs.mkdtempSync(path.join(parts.root, 'pc-')));
  // The way the desktop app starts it: the token on stdin, and closing stdin to quit.
  const agent = spawn(process.execPath, [path.join(ROOT, 'packages/pc-agent/src/main.ts')], {
    env: {
      ...process.env,
      MIMI_TOKEN_STDIN: '1',
      MIMI_CONSENT_STDIO: '1',
      MIMI_CORE_URL: `ws://127.0.0.1:${server.port}/ws`,
      ALLOWED_DIRS: pcDir,
      MIMI_PC_NAME: 'stdin-pc',
      MIMI_LOCAL_CONSENT: '0',
    },
    stdio: ['pipe', 'ignore', 'ignore'],
    windowsHide: true,
  });
  t.after(() => void (agent.exitCode === null && agent.kill()));
  agent.stdin.write(`${token}\n`);
  await until(() => (server.pc.online ? true : undefined), 'PC agent');
  const started = await server.pc.execute('run_shell', { command: COMMAND, background: true }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [pcDir] });
  const logFile = /(\S+\.log)/.exec(started)?.[1];
  assert.ok(logFile, started);
  const pid = await until(printedPid(logFile), 'program');
  reap(t, pid);
  const exited = new Promise((resolve) => agent.once('exit', resolve));
  agent.stdin.end();
  await exited;
  await until(() => (alive(pid) ? undefined : true), 'end of the program', 2_000);
});

test('a command that ends while its log is still being written does not take the process down', async () => {
  const cwd = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-bg-'));
  const job = await startBackground(`node -e "setTimeout(() => console.log('done'), 1500)"`, { cwd });
  // A busy machine, made certain: file writes wait behind these on Node's few threads.
  const busy = Array.from({ length: 8 }, () => new Promise((resolve) => pbkdf2('a', 'b', 3_000_000, 64, 'sha512', resolve)));
  await new Promise((resolve) => job.child.once('close', resolve));
  await Promise.all(busy);
  await until(() => (/done[\s\S]*process exited with 0/.test(fs.readFileSync(job.logFile, 'utf8')) ? true : undefined), 'finished log', 5_000);
  fs.rmSync(cwd, { recursive: true, force: true });
  fs.rmSync(job.logFile, { force: true });
});

test('the log of a background command says how it ended', async () => {
  const cwd = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-bg-'));
  const job = await startBackground(`node -e "console.log('done'); process.exit(3)"`, { cwd });
  await new Promise((resolve) => job.child.once('close', resolve));
  await until(() => (/process exited with/.test(fs.readFileSync(job.logFile, 'utf8')) ? true : undefined), 'exit line', 2_000);
  assert.match(fs.readFileSync(job.logFile, 'utf8'), /done[\s\S]*\[process exited with \d+\]/);
  fs.rmSync(cwd, { recursive: true, force: true });
  fs.rmSync(job.logFile, { force: true });
});

test(
  'a command stopped while its program is starting leaves nothing behind',
  { skip: process.platform !== 'win32' ? 'the orphan sweep is Windows-only' : false },
  async (t) => {
    const cwd = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-bg-'));
    const jobs = await Promise.all(Array.from({ length: 6 }, () => startBackground(COMMAND, { cwd })));
    t.after(() => {
      for (const job of jobs) fs.rmSync(job.logFile, { force: true });
      fs.rmSync(cwd, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
    });
    // 'close' may come before anyone waits for it: listen from the start.
    const closed = jobs.map((job) => new Promise<void>((resolve) => job.child.once('close', () => resolve())));
    const waits = [150, 200, 250, 300, 350, 400];
    await Promise.all(
      jobs.map(async (job, index) => {
        await sleep(waits[index]!);
        await shellStopTool.execute({ pid: job.pid }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [cwd] });
      }),
    );
    // A program PowerShell starts just as taskkill lists the tree holds the pipe:
    // without the sweep, 'close' would never come.
    await Promise.all(
      closed.map(
        (done, index) =>
          new Promise<void>((resolve, reject) => {
            const timer = setTimeout(() => reject(new Error(`no close of ${jobs[index]!.pid} within 15 s`)), 15_000);
            done.then(() => {
              clearTimeout(timer);
              resolve();
            });
          }),
      ),
    );
    for (const job of jobs) {
      await until(() => (/process exited/.test(fs.readFileSync(job.logFile, 'utf8')) ? true : undefined), 'exit line', 5_000);
      const pid = printedPid(job.logFile)();
      if (pid === undefined) continue;
      reap(t, pid);
      assert.equal(alive(pid), false, `the program ${pid} of ${job.pid} is gone`);
    }
  },
);
