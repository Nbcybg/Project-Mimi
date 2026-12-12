import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test, type TestContext } from 'node:test';
import type { ClientMessage, ServerMessage } from '@mimi/shared';
import { ModelCatalog } from '../providers/catalog.ts';
import { runAgent } from '../loop/agent-loop.ts';
import { CLAUDE_MISSING, claudeInstall, claudeLoginCommand, claudeSignInError } from '../providers/claude-component.ts';
import { checkClaudeLogin } from '../providers/claude-subscription.ts';
import { CLAUDE_PLAN_COMPONENT } from '../providers/runtimes/adapters.ts';
import type { NpmRunner } from '../providers/runtimes/managed.ts';
import { RuntimeService } from '../providers/runtimes/service.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';
import { collect, eventsOf, fakeModels, makeAgent, makeHarness, scriptedModel, textStep } from './helpers.ts';

// The Claude plan runs on Anthropic's proprietary SDK, which Mimi does not ship: the user installs
// it. npm is a fake here, so nothing is downloaded.

const root = new URL('../../../../', import.meta.url);
const VERSION = CLAUDE_PLAN_COMPONENT.managed!.version;
const programFile = process.platform === 'win32' ? 'claude.exe' : 'claude';

/** What npm would leave behind: the package, and the platform's `claude` program unless left out. */
function lay(dir: string, options: { program?: boolean } = {}): void {
  const pkg = path.join(dir, 'node_modules/ai-sdk-provider-claude-code');
  fs.mkdirSync(path.join(pkg, 'dist'), { recursive: true });
  fs.writeFileSync(path.join(pkg, 'package.json'), JSON.stringify({ type: 'module', exports: { '.': { types: './dist/index.d.ts', default: './dist/index.js' } } }));
  fs.writeFileSync(path.join(pkg, 'dist/index.js'), 'export const createClaudeCode = () => () => "model";\nexport const createAiSdkMcpServer = () => ({});\nexport const installed = true;\n');
  if (options.program === false) return;
  const platform = path.join(dir, 'node_modules/@anthropic-ai', `claude-agent-sdk-${process.platform}-${process.arch}`);
  fs.mkdirSync(platform, { recursive: true });
  // A program that runs and is not signed in: it answers "auth status" with an error.
  const target = path.join(platform, programFile);
  if (process.platform === 'win32') fs.copyFileSync(path.join(process.env.SystemRoot!, 'System32', 'whoami.exe'), target);
  else fs.writeFileSync(target, '#!/bin/sh\nexit 1\n', { mode: 0o755 });
}

function folder(t: TestContext): string {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-claude-'));
  t.after(() => fs.promises.rm(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 }));
  return dir;
}

const service = (dir: string, npm: NpmRunner, env: NodeJS.ProcessEnv = {}) => new RuntimeService({ dir, cwd: () => dir, npm, env, claudeByHand: () => null });

test('the proprietary Claude packages are not part of Mimi', () => {
  const lock = JSON.parse(fs.readFileSync(new URL('package-lock.json', root), 'utf8')) as { packages: Record<string, unknown> };
  const shipped = Object.keys(lock.packages).filter((key) => /claude-agent-sdk|ai-sdk-provider-claude-code/.test(key));
  assert.deepEqual(shipped, [], 'builds and the Docker image install what the lockfile names');
  const core = JSON.parse(fs.readFileSync(new URL('packages/core/package.json', root), 'utf8')) as Record<string, Record<string, string> | undefined>;
  for (const kind of ['dependencies', 'devDependencies', 'optionalDependencies', 'peerDependencies']) {
    assert.equal(core[kind]?.['ai-sdk-provider-claude-code'], undefined, kind);
  }
});

test('an install counts only with both the module and the claude program of this system', (t) => {
  const dir = folder(t);
  assert.equal(claudeInstall(dir), null);
  lay(dir, { program: false });
  assert.equal(claudeInstall(dir), null);
  lay(dir);
  assert.equal(path.basename(claudeInstall(dir)!.program), programFile);
  assert.equal(claudeInstall(dir, 'linux', 'no-such-arch'), null);
});

test('without the component the user is told how to get it; once installed it is loaded from there', async (t) => {
  const dir = folder(t);
  let asked: string[] = [];
  let leaveOut = true;
  const runtimes = service(dir, async (args, cwd) => {
    asked = args;
    lay(cwd, { program: !leaveOut });
  });
  await assert.rejects(runtimes.claudeProvider(), { message: CLAUDE_MISSING });
  await assert.rejects(runtimes.connect('claude-plan'), { message: CLAUDE_MISSING });
  assert.equal(runtimes.views(() => false)[0]!.installed, false);
  // npm ending well without the program is not an install.
  await assert.rejects(runtimes.managed.install(CLAUDE_PLAN_COMPONENT), /without its "claude" program/);
  assert.equal(runtimes.claudeComponent(), null);
  leaveOut = false;
  await runtimes.managed.install(CLAUDE_PLAN_COMPONENT);
  assert.equal(asked[1], `ai-sdk-provider-claude-code@${VERSION}`);
  assert.equal(((await runtimes.claudeProvider()) as unknown as { installed: boolean }).installed, true);
  const view = runtimes.views(() => false)[0]!;
  assert.deepEqual([view.id, view.installed, view.source, view.managedVersion, view.canInstall], ['claude-plan', true, 'managed', VERSION, true]);
  assert.ok(view.loginHint.includes(view.path!), 'the sign-in command names the program that was installed');
});

test('not signed in: the message carries the command that signs in with the installed program', async (t) => {
  const dir = folder(t);
  lay(dir);
  const { program } = claudeInstall(dir)!;
  await assert.rejects(checkClaudeLogin({ ...process.env, CLAUDE_CODE_OAUTH_TOKEN: '' }, program), (error: Error) => error.message.includes(claudeLoginCommand(program)));
  assert.equal(claudeLoginCommand('C:\\Mimi data\\claude.exe', 'win32'), '& "C:\\Mimi data\\claude.exe" auth login');
  assert.equal(claudeLoginCommand("/srv/it's/claude", 'linux'), "'/srv/it'\\''s/claude' auth login");
  assert.equal(claudeLoginCommand(undefined), 'claude auth login');
});

test('a reply that fails for want of a sign-in says what to run, not the CLI\'s own "/login"', async (t) => {
  const dir = folder(t);
  const runtimes = service(dir, async (_args, cwd) => {
    lay(cwd);
    // The real package fails like this when nobody is signed in (seen with 4.4.1).
    fs.writeFileSync(
      path.join(cwd, 'node_modules/ai-sdk-provider-claude-code/dist/index.js'),
      `const fail = async () => { const error = new Error('Not logged in · Please run /login'); error.name = 'AI_LoadAPIKeyError'; throw error; };
       export const createClaudeCode = () => (modelId) => ({ specificationVersion: 'v4', provider: 'claude-code', modelId, supportedUrls: {}, doGenerate: fail, doStream: fail });
       export const createAiSdkMcpServer = () => ({});`,
    );
  });
  await runtimes.managed.install(CLAUDE_PLAN_COMPONENT);
  const harness = makeHarness(scriptedModel([]), { npm: 'ai-sdk-provider-claude-code' });
  const events = await collect(runAgent({ ...harness.deps, runtimes }, { agent: makeAgent(), userText: 'hi' }));
  // The loop does not throw: the turn ends with an error the apps show.
  const finish = eventsOf(events, 'run-finish')[0]!;
  assert.deepEqual([finish.reason, finish.errorCode], ['error', 'E-AUTH']);
  assert.ok(finish.error!.includes(claudeLoginCommand(runtimes.claudeComponent()!.program)), finish.error);
  assert.doesNotMatch(finish.error!, /\/login/);
  // Anything else is passed on untouched.
  const other = new Error('rate limit');
  assert.equal(claudeSignInError(other, undefined), other);
});

test('server: one click installs the component and connects, and downloads nothing the second time', async (t) => {
  const parts = testCoreParts();
  const installs: string[] = [];
  const env: NodeJS.ProcessEnv = { ...process.env, CLAUDE_CODE_OAUTH_TOKEN: '' };
  const runtimes = new RuntimeService({
    dir: path.join(parts.root, 'user/data/runtimes'),
    cwd: () => path.join(parts.root, 'user/workspace'),
    env,
    claudeByHand: () => null,
    fetchFn: (async () => {
      throw new Error('refused');
    }) as unknown as typeof fetch,
    npm: async (args, cwd) => {
      installs.push(args[1]!);
      lay(cwd);
    },
  });
  const server = await startServer(
    { ...parts.config, token: 'claude-token', host: '127.0.0.1', port: 0 },
    { settings: parts.settings, catalog: new ModelCatalog(), runtimes, models: fakeModels({ chat: scriptedModel([textStep('ok')]) }) },
  );
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  t.after(async () => {
    socket.close();
    await server.close();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  const inbox: ServerMessage[] = [];
  socket.addEventListener('message', (event) => inbox.push(JSON.parse(String(event.data)) as ServerMessage));
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  socket.send(JSON.stringify({ type: 'hello', role: 'client', token: 'claude-token' }));
  const ask = async <T extends ServerMessage['type']>(message: ClientMessage, type: T, match: (reply: Extract<ServerMessage, { type: T }>) => boolean = () => true) => {
    const from = inbox.length;
    socket.send(JSON.stringify(message));
    const deadline = Date.now() + 25_000;
    while (Date.now() < deadline) {
      const found = inbox.slice(from).find((reply): reply is Extract<ServerMessage, { type: T }> => reply.type === type && match(reply as never));
      if (found) return found;
      await new Promise((resolve) => setTimeout(resolve, 25));
    }
    throw new Error(`no "${type}" reply; got ${inbox.slice(from).map((reply) => (reply.type === 'error' ? `error: ${reply.message}` : reply.type)).join(', ')}`);
  };

  // The old button's message, before anything is installed: says what to do, downloads nothing.
  const early = await ask({ type: 'provider-connect', id: 'claude-subscription' }, 'error');
  assert.match(early.message, /ยังไม่ได้ติดตั้งส่วนประกอบ Claude/);
  assert.equal(installs.length, 0);

  // Not signed in yet: the component stays installed and the answer is how to sign in.
  const notSignedIn = await ask({ type: 'runtime-install', id: 'claude-plan', connect: true }, 'error');
  assert.match(notSignedIn.message, /not logged in.*auth login/s);
  assert.deepEqual(installs, [`ai-sdk-provider-claude-code@${VERSION}`]);

  env.CLAUDE_CODE_OAUTH_TOKEN = 'signed-in';
  const settings = await ask({ type: 'runtime-install', id: 'claude-plan', connect: true }, 'settings', (reply) => reply.saved === true);
  assert.ok(settings.settings.models.some((model) => model.ref === 'claude-subscription/haiku'));
  assert.equal(installs.length, 1, 'already installed: nothing is downloaded again');
  const listed = await ask({ type: 'runtimes-list' }, 'runtimes');
  const claude = listed.runtimes.find((entry) => entry.id === 'claude-plan')!;
  assert.deepEqual([claude.installed, claude.connected], [true, true]);

  // The provider's own "fetch models again" goes the same way.
  await ask({ type: 'provider-connect', id: 'claude-subscription' }, 'settings', (reply) => reply.saved === true);
});
