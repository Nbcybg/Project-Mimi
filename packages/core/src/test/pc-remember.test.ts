import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { PassThrough } from 'node:stream';
import { test } from 'node:test';
import { LineReader, LocalConsent, PcAgent, RememberStore, runShellTool, StdioConsentPrompt, writeFileTool, type ConsentRequest, type Remembered } from '@mimi/pc-agent';
import type { ToolContext } from '@mimi/shared';
import { PcHub } from '../server/pc-hub.ts';
import { WebSocketServer } from 'ws';

type Answer = boolean | 'remember';

/** A core's end of the socket with a real PC agent that may remember, and a screen that answers as `answer` says. */
async function rig(options: { storeInside?: boolean } = {}) {
  const base = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'pc-remember-')));
  const allowed = path.join(base, 'allowed');
  const project = path.join(allowed, 'project');
  const other = path.join(allowed, 'other');
  for (const dir of [project, other]) fs.mkdirSync(dir, { recursive: true });
  const store = options.storeInside ? path.join(allowed, 'pc-allowed.json') : path.join(base, 'app', 'pc-allowed.json');

  const asked: ConsentRequest[] = [];
  const state = { answer: 'remember' as Answer, remembered: [] as Remembered[] };
  const hub = new PcHub();
  const server = new WebSocketServer({ port: 0, host: '127.0.0.1' });
  const ready = new Promise<void>((resolve) => {
    server.on('connection', (socket) => {
      socket.on('message', (data) => {
        const message = JSON.parse(String(data));
        if (message.type === 'hello') {
          hub.attach(socket, message);
          resolve();
        } else if (message.type === 'tool-result') hub.handleResult(message);
      });
    });
  });
  await new Promise<void>((resolve) => server.on('listening', () => resolve()));
  const url = `ws://127.0.0.1:${(server.address() as { port: number }).port}`;
  const agent = new PcAgent({
    url,
    token: 't',
    allowedDirs: [allowed],
    reconnect: false,
    rememberFile: store,
    onRemembered: (entries) => (state.remembered = entries),
    consent: new LocalConsent({
      prompt: {
        ask: async (request) => {
          asked.push(request);
          return state.answer;
        },
      },
    }),
  });
  agent.start();
  await ready;
  const context = (extra: Partial<ToolContext> = {}): ToolContext => ({ traceId: 't', thread: 'x', agent: 'mimi', allowedDirs: ['/not/used'], ...extra });
  const run = (command: string, cwd = project) => hub.execute(runShellTool.name, { command, cwd }, context());
  const write = (file: string, content = '1', extra: Partial<ToolContext> = {}) => hub.execute(writeFileTool.name, { path: file, content }, context(extra));
  return {
    agent,
    hub,
    asked,
    state,
    store,
    url,
    allowed,
    project,
    other,
    context,
    run,
    write,
    /** How many questions this call put on the screen. */
    async questions(call: () => Promise<unknown>): Promise<number> {
      const from = asked.length;
      await call();
      return asked.length - from;
    },
    async stop() {
      agent.stop();
      hub.detach((hub as unknown as { socket: never }).socket);
      for (const client of server.clients) client.terminate();
      server.close();
      fs.rmSync(base, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
    },
  };
}

test('a command ticked "do not ask again" runs without a question, only word for word and in its folder', async () => {
  const pc = await rig();
  try {
    assert.equal(await pc.questions(() => pc.run('echo hello')), 1);
    assert.deepEqual(pc.asked[0]!.remember, { kind: 'command', target: pc.project });
    assert.equal(await pc.questions(() => pc.run('echo hello')), 0);
    assert.equal(await pc.questions(() => pc.run('echo hello world')), 1, 'another command');
    assert.equal(await pc.questions(() => pc.run('echo hello', pc.other)), 1, 'another folder');
    assert.equal(pc.state.remembered.length, 3);
    // Kept on this computer for this server, and for no other.
    const again = new RememberStore({ file: pc.store, server: pc.url });
    assert.equal(again.covers(again.offer('run_shell', { command: 'echo hello', cwd: pc.project }, [pc.allowed])!), true);
    const elsewhere = new RememberStore({ file: pc.store, server: 'wss://another' });
    assert.equal(elsewhere.covers(elsewhere.offer('run_shell', { command: 'echo hello', cwd: pc.project }, [pc.allowed])!), false);
    // The tray takes them back: one, then all.
    pc.agent.forgetRemembered(pc.state.remembered.find((entry) => entry.cwd === pc.other)!.id);
    assert.equal(pc.state.remembered.length, 2);
    pc.state.answer = true;
    pc.agent.forgetRemembered();
    assert.deepEqual(pc.state.remembered, []);
    assert.equal(await pc.questions(() => pc.run('echo hello')), 1);
    assert.equal(await pc.questions(() => pc.run('echo hello')), 1, 'a plain yes remembers nothing');
  } finally {
    await pc.stop();
  }
});

test('a remembered command is asked about again once the code it could run has changed', async () => {
  const pc = await rig();
  try {
    const script = path.join(pc.project, 'job.js');
    fs.writeFileSync(script, 'console.log(1)');
    await pc.run('node job.js');
    assert.equal(await pc.questions(() => pc.run('node job.js')), 0);

    // Changed by someone at the computer: the file the command names is not the one that was allowed.
    fs.writeFileSync(script, 'console.log(2)');
    assert.equal(await pc.questions(() => pc.run('node job.js')), 1);

    // Data written by the agents leaves it alone.
    pc.state.answer = true;
    await pc.write(path.join(pc.project, 'report.csv'));
    assert.equal(await pc.questions(() => pc.run('node job.js')), 0);
    // A code file written by the agents, even one the command does not name, drops every command.
    await pc.write(path.join(pc.other, 'helper.js'));
    assert.deepEqual(pc.state.remembered, []);
    assert.equal(await pc.questions(() => pc.run('node job.js')), 1);
  } finally {
    await pc.stop();
  }
});

test('what a command writes into the files it names is its own doing', async () => {
  const pc = await rig();
  try {
    assert.equal(await pc.questions(() => pc.run('echo x >> out.txt')), 1);
    assert.equal(await pc.questions(() => pc.run('echo x >> out.txt')), 0, 'it made the file');
    assert.equal(await pc.questions(() => pc.run('echo x >> out.txt')), 0, 'and added to it');
    // Anyone else changing it is a change.
    fs.writeFileSync(path.join(pc.project, 'out.txt'), 'edited');
    assert.equal(await pc.questions(() => pc.run('echo x >> out.txt')), 1);
  } finally {
    await pc.stop();
  }
});

test('writing one data file can be remembered; code, build inputs and .git never are', async () => {
  const pc = await rig();
  try {
    const notes = path.join(pc.project, 'notes.md');
    assert.equal(await pc.questions(() => pc.write(notes, 'a')), 1);
    assert.equal(await pc.questions(() => pc.write(notes, 'b')), 0, 'same file, new content');
    assert.equal(fs.readFileSync(notes, 'utf8'), 'b');
    assert.equal(await pc.questions(() => pc.write(path.join(pc.project, 'other.md'))), 1);

    for (const name of ['run.ps1', 'package.json', 'requirements.txt', 'CMakeLists.txt', path.join('.git', 'notes.txt')]) {
      const file = path.join(pc.project, name);
      assert.equal(await pc.questions(() => pc.write(file)), 1, name);
      assert.equal(pc.asked.at(-1)!.remember, undefined, name);
      assert.equal(await pc.questions(() => pc.write(file)), 1, `${name} again, although the screen answered "remember"`);
    }
    // Nothing else is ever offered: not a deletion, not a commit.
    await pc.questions(() => pc.hub.execute('delete_path', { path: notes }, pc.context()));
    assert.equal(pc.asked.at(-1)!.tool, 'delete_path');
    assert.equal(pc.asked.at(-1)!.remember, undefined);
  } finally {
    await pc.stop();
  }
});

test('no tick is offered when the agents\' file tools could reach the file it is kept in', async () => {
  const pc = await rig({ storeInside: true });
  try {
    // A list someone planted there is ignored as well.
    fs.writeFileSync(pc.store, JSON.stringify({ entries: [{ id: 'x', server: pc.url, kind: 'command', target: 'echo planted', cwd: pc.project, files: [] }] }));
    pc.state.answer = 'remember';
    assert.equal(await pc.questions(() => pc.run('echo planted')), 1);
    assert.equal(pc.asked[0]!.remember, undefined);
    assert.equal(await pc.questions(() => pc.run('echo planted')), 1);
  } finally {
    await pc.stop();
  }
});

test('the tick travels back from the desktop app on its answer line', async () => {
  const input = new PassThrough();
  const written: string[] = [];
  const prompt = new StdioConsentPrompt(new LineReader(input), (line) => written.push(line), 5000);
  const request: ConsentRequest = { id: 'a', tool: 'run_shell', risk: 'shell', summary: 'Run: x', traceId: 't', remember: { kind: 'command', target: 'C:\\w' } };
  const answers: Array<Record<string, unknown>> = [{ allow: true, remember: true }, { allow: true }, { allow: false, remember: true }];
  const heard: Answer[] = [];
  for (const answer of answers) {
    const asking = prompt.ask(request);
    input.write(`${JSON.stringify({ type: 'consent-response', id: 'a', ...answer })}\n`);
    heard.push(await asking);
  }
  assert.deepEqual(heard, ['remember', true, false]);
  assert.match(written[0]!, /"remember":\{"kind":"command"/);
});

test('the agent the app starts lists what is remembered and forgets on the app\'s word', async () => {
  const base = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'pc-forget-')));
  const store = path.join(base, 'app', 'pc-allowed.json');
  fs.mkdirSync(path.dirname(store), { recursive: true });
  const entry = (id: string) => ({ id, server: 'ws://127.0.0.1:9/ws', kind: 'file', target: path.join(base, 'allowed', `${id}.md`) });
  fs.writeFileSync(store, JSON.stringify({ entries: [entry('one'), entry('two'), entry('three')] }));
  const child = spawn(process.execPath, [path.resolve(import.meta.dirname, '../../../pc-agent/src/main.ts')], {
    env: { ...process.env, MIMI_TOKEN_STDIN: '1', MIMI_CONSENT_STDIO: '1', MIMI_PC_ALLOWED_FILE: store, MIMI_CORE_URL: 'ws://127.0.0.1:9/ws', ALLOWED_DIRS: path.join(base, 'allowed') },
    stdio: ['pipe', 'pipe', 'ignore'],
  });
  const lists: string[][] = [];
  let buffer = '';
  child.stdout.on('data', (chunk: Buffer) => {
    buffer += chunk;
    const lines = buffer.split('\n');
    buffer = lines.pop()!;
    for (const line of lines) {
      if (line.startsWith('@@mimi-remembered@@')) lists.push((JSON.parse(line.slice('@@mimi-remembered@@'.length)) as Array<{ id: string }>).map((item) => item.id));
    }
  });
  const heard = async (count: number) => {
    for (let wait = 0; wait < 300 && lists.length < count; wait++) await new Promise((resolve) => setTimeout(resolve, 50));
    return lists[count - 1];
  };
  try {
    child.stdin.write('token\n');
    assert.deepEqual(await heard(1), ['one', 'two', 'three']);
    child.stdin.write(`${JSON.stringify({ type: 'forget-remembered', id: 'two', all: false })}\n`);
    assert.deepEqual(await heard(2), ['one', 'three']);
    child.stdin.write(`${JSON.stringify({ type: 'forget-remembered', id: null, all: true })}\n`);
    assert.deepEqual(await heard(3), []);
    assert.deepEqual((JSON.parse(fs.readFileSync(store, 'utf8')) as { entries: unknown[] }).entries, []);
  } finally {
    const gone = new Promise((resolve) => child.once('exit', resolve));
    child.stdin.end();
    await Promise.race([gone, new Promise((resolve) => setTimeout(resolve, 6000))]);
    child.kill();
    fs.rmSync(base, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
  }
});
