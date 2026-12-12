import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import type { PermissionRequest } from '@mimi/shared';
import { generateText } from 'ai';
import { z } from 'zod';
import { runAgent } from '../loop/agent-loop.ts';
import { runtimeToolRisk } from '../loop/runtime-permissions.ts';
import { MemoryWriter } from '../memory/writer.ts';
import { ModelCatalog } from '../providers/catalog.ts';
import { ProviderRegistry } from '../providers/registry.ts';
import { ModelRouter } from '../providers/routing.ts';
import { isBridgedCall, permissionOption, renderPrompt } from '../providers/runtimes/acp-model.ts';
import { adapterById, ACP_RUNTIME_NPM, RUNTIME_ADAPTERS, runtimeEnv } from '../providers/runtimes/adapters.ts';
import { detectLocalServers, localModelDefs, ollamaRoot, vllmRoot } from '../providers/runtimes/local-models.ts';
import { findOnPath, launchFor, locateRuntime, shimTarget } from '../providers/runtimes/locate.ts';
import { ManagedRuntimes, npmCli, type NpmRunner } from '../providers/runtimes/managed.ts';
import { RuntimeService } from '../providers/runtimes/service.ts';
import { PermissionGate } from '../permissions/gate.ts';
import { defineTool } from '../tools/registry.ts';
import { collect, eventsOf, fakeModels, makeAgent, makeHarness, replyingModel, scriptedModel, textStep } from './helpers.ts';

const FAKE = fileURLToPath(new URL('./fixtures/fake-acp-agent.mjs', import.meta.url));
const gemini = adapterById('gemini')!;

function tempDir(t: TestContext): string {
  const dir = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-rt-')));
  // A CLI that is still closing holds its working folder for a moment on Windows.
  t.after(() => fs.promises.rm(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 }));
  return dir;
}

/** A runtime service whose "gemini" is the fake agent. */
function service(t: TestContext, env: NodeJS.ProcessEnv = {}) {
  const dir = tempDir(t);
  return new RuntimeService({ dir: path.join(dir, 'runtimes'), cwd: () => path.join(dir, 'cwd'), env: { ...process.env, MIMI_GEMINI_PATH: FAKE, ...env } });
}

// ---------- finding a CLI ----------

test('runtimes: every adapter has its own provider id and override variable', () => {
  const unique = (values: string[]) => assert.equal(new Set(values).size, values.length);
  unique(RUNTIME_ADAPTERS.map((adapter) => adapter.id));
  unique(RUNTIME_ADAPTERS.map((adapter) => adapter.providerId));
  unique(RUNTIME_ADAPTERS.map((adapter) => adapter.pathEnv));
  for (const adapter of RUNTIME_ADAPTERS) assert.match(adapter.pathEnv, /^MIMI_[A-Z_]+_PATH$/);
});

test('runtimes: the override wins and must exist; relative PATH entries are not searched', (t) => {
  const dir = tempDir(t);
  const launch = locateRuntime(gemini, { env: { MIMI_GEMINI_PATH: FAKE } })!;
  assert.deepEqual([launch.source, launch.command, launch.args], ['override', process.execPath, [FAKE, '--acp']]);
  assert.throws(() => locateRuntime(gemini, { env: { MIMI_GEMINI_PATH: path.join(dir, 'nope') } }), /MIMI_GEMINI_PATH/);
  assert.throws(() => locateRuntime(gemini, { env: { MIMI_GEMINI_PATH: 'gemini' } }), /full path/);

  const bin = path.join(dir, 'bin');
  fs.mkdirSync(bin);
  const name = process.platform === 'win32' ? 'gemini.exe' : 'gemini';
  fs.writeFileSync(path.join(bin, name), 'binary');
  assert.equal(findOnPath('gemini', { env: { PATH: ['relative/dir', '.', bin].join(path.delimiter) } }), path.join(bin, name));
  assert.equal(findOnPath('gemini', { env: { PATH: '.' } }), null);
  assert.equal(locateRuntime(gemini, { env: { PATH: '' } }), null);
});

test('runtimes: an npm .cmd shim is read and its script started with node, without a shell', (t) => {
  const dir = tempDir(t);
  const script = path.join(dir, 'node_modules', 'pkg', 'cli.js');
  fs.mkdirSync(path.dirname(script), { recursive: true });
  fs.writeFileSync(script, '#!/usr/bin/env node\n');
  const shim = path.join(dir, 'gemini.cmd');
  fs.writeFileSync(shim, '@ECHO off\r\nIF EXIST "%dp0%\\node.exe" (\r\n  SET "_prog=%dp0%\\node.exe"\r\n)\r\n"%_prog%"  "%dp0%\\node_modules\\pkg\\cli.js" %*\r\n');
  assert.equal(shimTarget(shim), script);
  assert.deepEqual(launchFor(shim, ['--acp'], { platform: 'win32', nodePath: 'NODE' }), { command: 'NODE', args: [script, '--acp'] });
  const unreadable = path.join(dir, 'other.cmd');
  fs.writeFileSync(unreadable, '@echo off\r\nstart something\r\n');
  assert.equal(launchFor(unreadable, [], { platform: 'win32' }), null);
});

test('runtimes: npm is found beside node, or through the machine’s npm command when node ships alone', (t) => {
  const dir = tempDir(t);
  const bundled = path.join(dir, 'app', 'node', 'node.exe');
  const system = path.join(dir, 'nodejs');
  const cli = path.join(system, 'node_modules', 'npm', 'bin', 'npm-cli.js');
  fs.mkdirSync(path.dirname(cli), { recursive: true });
  fs.writeFileSync(cli, '');
  fs.writeFileSync(path.join(system, process.platform === 'win32' ? 'npm.cmd' : 'npm'), '');
  assert.equal(npmCli(path.join(system, 'node.exe'), { PATH: '' }), cli);
  assert.equal(npmCli(bundled, { PATH: system }), cli);
  assert.equal(npmCli(bundled, { PATH: '' }), null);
});

test('runtimes: managed install pins the version, keeps the old one when an update fails, and uninstalls', async (t) => {
  const dir = tempDir(t);
  const asked: string[] = [];
  let broken = false;
  const npm: NpmRunner = async (args, cwd) => {
    asked.push(args[1]!);
    if (broken) throw new Error('registry is down');
    const root = path.join(cwd, 'node_modules', '@google', 'gemini-cli');
    fs.mkdirSync(path.join(root, 'bundle'), { recursive: true });
    fs.writeFileSync(path.join(root, 'package.json'), JSON.stringify({ bin: { gemini: 'bundle/gemini.js' } }));
    fs.writeFileSync(path.join(root, 'bundle', 'gemini.js'), '');
  };
  const managed = new ManagedRuntimes(dir, npm);
  assert.equal(managed.installedVersion(gemini), null);
  assert.equal(await managed.install(gemini), gemini.managed!.version);
  assert.deepEqual(asked, [`@google/gemini-cli@${gemini.managed!.version}`]);
  const found = locateRuntime(gemini, { env: { PATH: '' }, managedDir: dir })!;
  assert.deepEqual([found.source, found.version], ['managed', gemini.managed!.version]);

  const newer = { ...gemini, managed: { ...gemini.managed!, version: '999.0.0' } };
  broken = true;
  await assert.rejects(managed.install(newer), /registry is down/);
  assert.equal(managed.installedVersion(gemini), gemini.managed!.version, 'the working version stays');

  broken = false;
  await managed.install(newer);
  assert.equal(managed.installedVersion(gemini), '999.0.0');
  assert.deepEqual(fs.readdirSync(path.join(dir, 'gemini')).sort(), ['999.0.0', 'current.json']);
  await managed.uninstall(gemini);
  assert.equal(managed.installedVersion(gemini), null);
  await assert.rejects(managed.install(adapterById('goose')!), /cannot be installed by Mimi/);
});

test('runtimes: a CLI gets its own keys and none of Mimi’s or anyone else’s', () => {
  const env = runtimeEnv(gemini, {
    PATH: '/bin', HOME: '/h', GEMINI_API_KEY: 'mine', DEEPSEEK_API_KEY: 'other', MIMI_TOKEN: 'core-password', MIMI_GEMINI_PATH: '/x',
    TELEGRAM_BOT_TOKEN: 't', GOOGLE_OAUTH_CLIENT_SECRET: 's', DB_PASSWORD: 'p', TOKENIZERS_PARALLELISM: 'false',
  });
  assert.deepEqual(Object.keys(env).sort(), ['GEMINI_API_KEY', 'HOME', 'PATH', 'TOKENIZERS_PARALLELISM']);
});

// ---------- Ollama, LM Studio and vLLM ----------

const json = (body: unknown) => new Response(JSON.stringify(body), { headers: { 'content-type': 'application/json' } });

test('local models: Ollama, LM Studio and vLLM are found, embeddings left out, windows planned safely', async () => {
  const fetchFn = (async (input: string | URL, init?: RequestInit) => {
    const url = String(input);
    if (url === 'http://127.0.0.1:11434/api/tags') return json({ models: [{ name: 'llama:8b' }, { name: 'nomic-embed' }, { name: 'tiny' }] });
    if (url.endsWith('/api/show')) {
      const model = JSON.parse(String(init!.body)).model as string;
      if (model === 'nomic-embed') return json({ capabilities: ['embedding'] });
      if (model === 'tiny') return json({ capabilities: ['completion'], parameters: 'stop "x"\nnum_ctx 4096', model_info: { 'qwen.context_length': 32000 } });
      return json({ capabilities: ['completion', 'tools', 'vision'], model_info: { 'llama.context_length': 131072 } });
    }
    if (url === 'http://127.0.0.1:1234/api/v0/models') return new Response('no', { status: 404 });
    if (url === 'http://127.0.0.1:1234/v1/models') return json({ data: [{ id: 'gemma' }, { id: 'text-embedding-3' }] });
    if (url === 'http://127.0.0.1:8000/health') return new Response('', { status: 200 });
    if (url === 'http://127.0.0.1:8000/v1/models') return json({ data: [{ id: 'meta-llama/Llama-3.1-8B-Instruct' }] });
    throw new Error(`unexpected ${url}`);
  }) as typeof fetch;
  const [ollama, lmstudio, vllm] = await detectLocalServers({ env: {}, fetchFn });
  assert.deepEqual(ollama!.models, [
    { id: 'llama:8b', contextLimit: 32768, maxContext: 131072, tools: true, vision: true },
    { id: 'tiny', contextLimit: 4096, maxContext: 32000, tools: false, vision: false },
  ]);
  assert.equal(ollama!.baseURL, 'http://127.0.0.1:11434/v1');
  assert.deepEqual([lmstudio!.running, lmstudio!.models], [true, [{ id: 'gemma' }]]);
  // vLLM's list says nothing about capabilities, so tools start disabled.
  assert.deepEqual([vllm!.running, vllm!.baseURL, vllm!.models], [true, 'http://127.0.0.1:8000/v1', [{ id: 'meta-llama/Llama-3.1-8B-Instruct', tools: false }]]);
  assert.deepEqual(localModelDefs(vllm!.models)['meta-llama/Llama-3.1-8B-Instruct'], { tool_call: false });
  assert.deepEqual(localModelDefs(ollama!.models)['llama:8b'], { limit: { context: 32768 }, tool_call: true, modalities: { input: ['text', 'image'], output: ['text'] } });

  const down = await detectLocalServers({ env: {}, fetchFn: (async () => { throw new Error('refused'); }) as typeof fetch });
  assert.deepEqual(down.map((server) => server.running), [false, false, false]);
  assert.equal(vllmRoot({}), 'http://127.0.0.1:8000/v1');
  assert.equal(vllmRoot({ MIMI_VLLM_URL: 'http://gpu-box:9000' }), 'http://gpu-box:9000/v1');
  assert.equal(vllmRoot({ MIMI_VLLM_URL: 'http://gpu-box:9000/v1/' }), 'http://gpu-box:9000/v1');
});

test('local models: OLLAMA_HOST in all its forms', () => {
  assert.equal(ollamaRoot({}), 'http://127.0.0.1:11434');
  assert.equal(ollamaRoot({ OLLAMA_HOST: '0.0.0.0' }), 'http://127.0.0.1:11434');
  assert.equal(ollamaRoot({ OLLAMA_HOST: '0.0.0.0:8000' }), 'http://127.0.0.1:8000');
  assert.equal(ollamaRoot({ OLLAMA_HOST: ':8000' }), 'http://127.0.0.1:8000');
  assert.equal(ollamaRoot({ OLLAMA_HOST: 'http://gpu-box:11434/' }), 'http://gpu-box:11434');
});

test('local models: a connected server becomes a provider that needs no key', async (t) => {
  const dir = tempDir(t);
  const runtimes = new RuntimeService({
    dir, cwd: () => dir, env: {},
    fetchFn: (async (input: string | URL) => {
      const url = String(input);
      if (url.endsWith('/api/tags')) return json({ models: [{ name: 'llama:8b' }] });
      if (url.endsWith('/api/show')) return json({});
      throw new Error('refused');
    }) as typeof fetch,
  });
  const provider = await runtimes.localProvider('ollama');
  // The catalog may know the id and ask for a key; the saved definition says none is needed.
  const catalog = new ModelCatalog({ ollama: { name: 'Ollama', npm: '@ai-sdk/openai-compatible', env: ['OLLAMA_API_KEY'], models: { cloud: {} } } });
  const registry = new ProviderRegistry(catalog, {}, {}, { extra: () => ({ [provider.id]: provider.def }), listed: () => ({ [provider.id]: provider.models }) });
  assert.deepEqual(registry.available().map((entry) => [entry.id, entry.models.map((model) => model.ref.model)]), [['ollama', ['llama:8b']]]);
  assert.equal(registry.info({ provider: 'ollama', model: 'llama:8b' }).baseURL, 'http://127.0.0.1:11434/v1');
  await assert.rejects(runtimes.localProvider('lmstudio'), /not answering/);
  await assert.rejects(runtimes.localProvider('vllm'), /vLLM is not answering/);
});

// ---------- permissions ----------

test('runtimes: what a CLI asks for is rated by its kind, and reading outside the folders asks', () => {
  const root = path.resolve('/work');
  const rate = (kind: string, files: string[] = []) => runtimeToolRisk({ toolCallId: '1', kind, locations: files.map((file) => ({ path: file })) }, [root]);
  assert.deepEqual(rate('read', [path.join(root, 'a.txt')]), { name: 'cli_read', risk: 'read' });
  for (const files of [[], [path.resolve('/etc/passwd')], [path.join(root, 'a'), path.join(root, '..', 'x')], ['relative.txt'], [`${root}-other${path.sep}f`]]) {
    assert.deepEqual(rate('read', files), { name: 'cli_read_outside', risk: 'network' }, files.join(','));
  }
  assert.equal(rate('execute').risk, 'shell');
  assert.equal(rate('edit').risk, 'write');
  assert.equal(rate('delete').risk, 'delete');
  assert.equal(rate('switch_mode').risk, 'shell');
  assert.deepEqual(rate('something-new'), { name: 'cli_other', risk: 'shell' });
});

test('runtimes: only an exact Mimi tool name skips the CLI’s question, and "always" is never chosen', () => {
  const tools = ['danger'];
  assert.ok(isBridgedCall({ toolCallId: '1', title: 'mcp__mimi__danger', kind: 'other' }, tools));
  assert.ok(isBridgedCall({ toolCallId: '1', title: 'danger (mimi MCP Server)' }, tools));
  assert.ok(!isBridgedCall({ toolCallId: '1', title: 'mcp__mimi__danger', kind: 'execute' }, tools));
  assert.ok(!isBridgedCall({ toolCallId: '1', title: 'mcp__mimi__danger && rm -rf /' }, tools));
  assert.ok(!isBridgedCall({ toolCallId: '1', title: 'mcp__mimi__danger', rawInput: { command: 'rm' } }, tools));
  assert.ok(!isBridgedCall({ toolCallId: '1', title: 'danger' }, tools));
  assert.ok(!isBridgedCall({ toolCallId: '1', title: 'mcp__other__danger' }, tools));

  const options = [{ optionId: 'A', kind: 'allow_always' }, { optionId: 'N', kind: 'reject_always' }];
  assert.equal(permissionOption(options, true), null);
  assert.equal(permissionOption(options, false), 'N');
});

test('runtimes: the stored conversation is written into one prompt', () => {
  const [block] = renderPrompt(
    [
      { role: 'system', content: 'You are Mimi.' },
      { role: 'user', content: [{ type: 'text', text: 'first' }] },
      { role: 'assistant', content: [{ type: 'text', text: 'second' }] },
      { role: 'user', content: [{ type: 'text', text: 'third' }] },
    ],
    false,
  );
  assert.equal(block!.text, '<instructions>\nYou are Mimi.\n</instructions>\n\n<conversation-so-far>\nUser: first\n\nYou: second\n</conversation-so-far>\n\n<message-to-answer>\nthird\n</message-to-answer>');
});

// ---------- the protocol, against a real process ----------

test('acp: connecting lists the CLI’s models; a signed-out CLI says how to sign in', async (t) => {
  const provider = await service(t).connect('gemini');
  assert.deepEqual([provider.id, provider.def.npm, provider.models], ['gemini-cli', ACP_RUNTIME_NPM, ['default', 'fast', 'smart']]);
  await assert.rejects(service(t, { FAKE_ACP_SIGNED_OUT: '1' }).connect('gemini-cli'), /E-AUTH: Gemini CLI is not signed in\..*GEMINI_API_KEY/);
  await assert.rejects(service(t, { FAKE_ACP_VERSION: '2' }).connect('gemini'), /speaks ACP version 2/);
});

test('acp: a runtime answers as a model, with the chosen model and no secrets in its environment', async (t) => {
  const runtimes = service(t, { MIMI_TOKEN: 'core-password', DEEPSEEK_API_KEY: 'k', GEMINI_API_KEY: 'g' });
  const plain = await generateText({ model: runtimes.model('gemini-cli', 'default'), prompt: 'hi' });
  assert.equal(plain.text, 'hello from fake, model=fast');
  assert.equal(plain.usage.inputTokens, 4321);
  const chosen = await generateText({ model: runtimes.model('gemini-cli', 'smart'), prompt: 'hi' });
  assert.equal(chosen.text, 'hello from fake, model=smart');
  await assert.rejects(generateText({ model: runtimes.model('gemini-cli', 'imaginary'), prompt: 'hi', maxRetries: 0 }), /does not offer the model "imaginary"/);
  const env = await generateText({ model: runtimes.model('gemini-cli', 'default'), prompt: 'SHOW-ENV' });
  assert.equal(env.text, 'token=unset other=unset own=g');
  // Without a turn (a summary), everything the CLI asks to do is refused.
  const refused = await generateText({ model: runtimes.model('gemini-cli', 'default'), prompt: 'RUN-execute' });
  assert.match(refused.text, /chose=no$/);
});

function runtimeHarness(t: TestContext, options: { approve?: boolean; permissionMs?: number } = {}) {
  const harness = makeHarness(scriptedModel([textStep('unused')]), { npm: ACP_RUNTIME_NPM });
  const asked: PermissionRequest[] = [];
  const gate = new PermissionGate(
    {
      request: async (request) => {
        asked.push(request);
        if (options.permissionMs) await new Promise((resolve) => setTimeout(resolve, options.permissionMs));
        return options.approve ?? true;
      },
    },
    { timeoutMs: 30_000 },
  );
  const models = fakeModels({ chat: scriptedModel([textStep('unused')]), npm: ACP_RUNTIME_NPM });
  harness.deps.models = { ...models, resolve: () => ({ provider: 'gemini-cli', model: 'default' }) };
  harness.deps.runtimes = service(t);
  harness.deps.gate = gate;
  harness.deps.allowedDirs = [tempDir(t)];
  return { ...harness, asked };
}

test('acp loop: Mimi’s tools reach the CLI over MCP and still pass Mimi’s permission gate, once', async (t) => {
  const { deps, executed, asked } = runtimeHarness(t);
  const events = await collect(runAgent(deps, { agent: makeAgent(), userText: 'USE-TOOL' }));
  assert.deepEqual(executed, [{ tool: 'danger', input: { target: 'the thing' } }]);
  assert.deepEqual(asked.map((request) => request.tool), ['danger'], 'asked by Mimi’s gate only, not twice');
  assert.deepEqual(eventsOf(events, 'tool-call').map((event) => event.call.name), ['danger']);
  const finish = eventsOf(events, 'run-finish')[0]!;
  assert.equal(finish.reason, 'stop');
  assert.match(finish.text, /cli-permission=a tools=echo,danger result=changed the thing$/);
});

test('acp loop: a denied tool does not run, even through the CLI', async (t) => {
  const { deps, executed } = runtimeHarness(t, { approve: false });
  const events = await collect(runAgent(deps, { agent: makeAgent(), userText: 'USE-TOOL' }));
  assert.deepEqual(executed, []);
  assert.match(eventsOf(events, 'run-finish')[0]!.text, /result=The user denied this tool call/);
});

test('acp loop: the CLI’s own commands ask the user and show as tool rows', async (t) => {
  for (const approve of [true, false]) {
    const { deps, asked } = runtimeHarness(t, { approve });
    const events = await collect(runAgent(deps, { agent: makeAgent(), userText: 'RUN-execute' }));
    assert.deepEqual(asked.map((request) => [request.tool, request.risk, request.summary]), [['cli_execute', 'shell', 'Gemini CLI: rm -rf build']]);
    assert.deepEqual(eventsOf(events, 'tool-call').map((event) => [event.call.name, event.risk]), [['cli_execute', 'shell']]);
    assert.deepEqual(eventsOf(events, 'tool-result').map((event) => [event.result.ok, event.result.output]), [[approve, approve ? 'done' : 'refused']]);
    assert.equal(eventsOf(events, 'permission-decision').length, 1);
    assert.equal(eventsOf(events, 'run-finish')[0]!.text, `I will try.\n\nchose=${approve ? 'yes' : 'no'}`);
  }
});

test('acp loop: a mode switch is asked every time, whatever the agent’s mode or grants', async (t) => {
  const { deps, asked } = runtimeHarness(t);
  deps.agentPermissionMode = () => 'allow';
  deps.gate.grant('trace-x', 'cli_switch_mode', { scope: 'always', agent: 'mimi' });
  await collect(runAgent(deps, { agent: makeAgent(), userText: 'RUN-switch_mode', traceId: 'trace-x' }));
  assert.deepEqual(asked.map((request) => [request.tool, request.noGrant]), [['cli_switch_mode', true]]);
});

test('acp loop: an agent that reads third-party content gets no shell from its CLI either', async (t) => {
  const { deps, asked } = runtimeHarness(t);
  const feed = defineTool({ name: 'feed', description: 'reads the web', risk: 'read', target: 'core', untrustedInput: true, inputSchema: z.object({}), summarize: () => 'feed', execute: async () => '' });
  const base = deps.tools;
  deps.tools = { get: (name) => (name === 'feed' ? feed : base.get(name)), select: (names) => names.map((name) => (name === 'feed' ? feed : base.get(name)!)) };
  const events = await collect(runAgent(deps, { agent: makeAgent({ tools: ['feed'] }), userText: 'RUN-execute' }));
  assert.deepEqual(asked, []);
  assert.match(eventsOf(events, 'run-finish')[0]!.text, /chose=no$/);
});

test('acp loop: waiting for the user is not a silent model', async (t) => {
  const before = process.env.MIMI_MODEL_STALL_SECONDS;
  process.env.MIMI_MODEL_STALL_SECONDS = '1';
  t.after(() => {
    if (before === undefined) delete process.env.MIMI_MODEL_STALL_SECONDS;
    else process.env.MIMI_MODEL_STALL_SECONDS = before;
  });
  const { deps } = runtimeHarness(t, { permissionMs: 2500 });
  const events = await collect(runAgent(deps, { agent: makeAgent(), userText: 'RUN-edit' }));
  const finish = eventsOf(events, 'run-finish')[0]!;
  assert.deepEqual([finish.reason, finish.error], ['stop', undefined]);
});

test('acp loop: stop cancels the CLI’s turn', async (t) => {
  const { deps } = runtimeHarness(t);
  const stop = new AbortController();
  const started = Date.now();
  const events = [];
  for await (const event of runAgent(deps, { agent: makeAgent(), userText: 'SLOW', signal: stop.signal })) {
    events.push(event);
    if (event.type === 'text-delta') stop.abort();
  }
  assert.equal(eventsOf(events, 'run-finish')[0]!.reason, 'aborted');
  assert.ok(Date.now() - started < 10_000);
});

test('acp loop: a CLI that ignores cancel is stopped within 1 s', async (t) => {
  // The grace after session/cancel must be short: the user pressed stop, and the process is
  // killed when it ends anyway (acp-model closes the connection).
  const { deps } = runtimeHarness(t);
  const stop = new AbortController();
  let abortedAt = 0;
  const events = [];
  for await (const event of runAgent(deps, { agent: makeAgent(), userText: 'SLOW IGNORE-CANCEL', signal: stop.signal })) {
    events.push(event);
    if (event.type === 'text-delta' && !abortedAt) {
      abortedAt = Date.now();
      stop.abort();
    }
  }
  assert.equal(eventsOf(events, 'run-finish')[0]!.reason, 'aborted');
  const took = Date.now() - abortedAt;
  assert.ok(took < 1000, `the stream ended ${took} ms after the abort`);
});

test('memory: the writer does not start a CLI it could get nothing from', async (t) => {
  const { deps } = runtimeHarness(t);
  let asked = 0;
  const models = { ...deps.models, languageModel: async () => { asked++; throw new Error('must not be called'); } };
  deps.messages.append({ thread: 'main', traceId: 'm-1', agent: 'mimi', role: 'user', content: 'remember tea', text: 'remember tea' });
  const writer = new MemoryWriter({ messages: deps.messages, memory: deps.memory, models, usage: deps.usage, profileMaxChars: 4000, timezone: () => 'Asia/Bangkok' });
  assert.deepEqual(await writer.processTrace('m-1', makeAgent()), { saved: [], rejected: [] });
  assert.equal(asked, 0);
});

test('routing: summaries leave a CLI chat model for the default API model', () => {
  const registry = new ProviderRegistry(new ModelCatalog(), {}, {});
  const router = new ModelRouter({ model: 'deepseek/chat' }, registry);
  assert.deepEqual(router.resolve('summarize', { model: 'gemini-cli/default' }), { provider: 'deepseek', model: 'chat' });
  assert.deepEqual(router.resolve('summarize', { model: 'gemini-cli/default', small_model: 'codex-acp/default' }), { provider: 'codex-acp', model: 'default' });
  assert.deepEqual(router.resolve('summarize', { model: 'other/big' }), { provider: 'other', model: 'big' });
  assert.deepEqual(new ModelRouter({ model: 'qwen-cli/default' }, registry).resolve('summarize'), { provider: 'qwen-cli', model: 'default' });
});
