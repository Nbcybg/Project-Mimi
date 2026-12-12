import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { generateKeyPairSync, sign } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import '@mimi/shared';
import type { ClientMessage, PackUpdateView, ServerMessage, WorkflowView } from '@mimi/shared';
import { loadRemoteCatalog, signatureUrl } from '../packs/remote-catalog.ts';
import { compareVersions } from '../packs/versions.ts';
import { startServer } from '../server/server.ts';
import { testCoreParts } from './core-helpers.ts';

test('pack versions order as semantic versions do', () => {
  const ordered = ['1.0.0-alpha', '1.0.0-alpha.2', '1.0.0-beta', '1.0.0', '1.0.1', '1.9.0', '1.10.0', '2.0'];
  for (let index = 1; index < ordered.length; index += 1) {
    assert.ok(compareVersions(ordered[index]!, ordered[index - 1]!) > 0, `${ordered[index]} > ${ordered[index - 1]}`);
    assert.ok(compareVersions(ordered[index - 1]!, ordered[index]!) < 0);
  }
  assert.equal(compareVersions('v1.2.0+build5', '1.2'), 0);
});

const catalogPack = (id: string) => ({ format: 1, id, name: id, description: 'd', version: '1.0.0' });

/** A publisher serving an index and its signature from memory. */
function publisher() {
  const { privateKey, publicKey } = generateKeyPairSync('ed25519');
  const raw = Buffer.from(publicKey.export({ format: 'jwk' }).x!, 'base64url').toString('base64');
  const files = new Map<string, Buffer>();
  const url = 'https://packs.example/index.json';
  const publish = (index: unknown, key = privateKey) => {
    const bytes = Buffer.from(JSON.stringify(index));
    files.set(url, bytes);
    files.set(signatureUrl(new URL(url)).href, Buffer.from(sign(null, bytes, key).toString('base64')));
  };
  const fetch = (async (input: URL) => {
    const data = files.get(String(input));
    return data ? new Response(new Uint8Array(data)) : new Response('no', { status: 404 });
  }) as unknown as typeof globalThis.fetch;
  return { url, raw, pem: publicKey.export({ type: 'spki', format: 'pem' }) as string, files, publish, fetch };
}

test('a signed catalog is used only when the signature, and its age, check out', async (t) => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-catalog-'));
  t.after(() => fs.promises.rm(dir, { recursive: true, force: true }));
  const source = publisher();
  const load = (key: string | undefined = source.raw) =>
    loadRemoteCatalog({ MIMI_PACK_CATALOG_URL: source.url, ...(key ? { MIMI_PACK_CATALOG_KEY: key } : {}) }, { stateFile: path.join(dir, 'state.json'), fetch: source.fetch });

  source.publish({ serial: 5, packs: [catalogPack('alpha')] });
  const good = await load();
  assert.deepEqual([good.status.signed, good.status.serial, good.status.error, good.packs.map((pack) => pack.id)], [true, 5, undefined, ['alpha']]);
  assert.equal((await load(source.pem)).status.signed, true, 'a PEM key works too');

  // One byte of the index changed after signing.
  source.files.set(source.url, Buffer.from(source.files.get(source.url)!.toString().replace('alpha', 'omega')));
  const tampered = await load();
  assert.deepEqual([tampered.packs.length, tampered.status.signed], [0, false]);
  assert.match(tampered.status.error!, /signature does not match/);

  source.publish({ serial: 5, packs: [catalogPack('alpha')] }, generateKeyPairSync('ed25519').privateKey);
  assert.match((await load()).status.error!, /signature does not match/);

  source.publish({ serial: 4, packs: [catalogPack('alpha')] });
  assert.match((await load()).status.error!, /older than one already seen \(serial 5\)/);
  source.publish({ packs: [catalogPack('alpha')] });
  assert.match((await load()).status.error!, /needs a whole number "serial"/);
  source.publish({ serial: 6, packs: [catalogPack('alpha')] });
  source.files.delete(signatureUrl(new URL(source.url)).href);
  assert.match((await load()).status.error!, /HTTP 404/);
  assert.match((await load('not a key')).status.error!, /MIMI_PACK_CATALOG_KEY/);

  // Without a key it works as before, and says it is not signed.
  source.publish([catalogPack('alpha')]);
  const unsigned = await load('');
  assert.deepEqual([unsigned.packs.length, unsigned.status.signed, unsigned.status.error], [1, false, undefined]);
  const plain = await loadRemoteCatalog({ MIMI_PACK_CATALOG_URL: 'http://packs.example/i.json' }, { stateFile: path.join(dir, 'state.json'), fetch: source.fetch });
  assert.match(plain.status.error!, /https/);
});

test('the publisher script signs what the app accepts', async (t) => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-sign-'));
  t.after(() => fs.promises.rm(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 }));
  const script = path.join(path.dirname(fileURLToPath(import.meta.url)), '../../../../scripts/pack-catalog.mjs');
  const run = (...args: string[]) => execFileSync(process.execPath, [script, ...args], { encoding: 'utf8', stdio: 'pipe' });
  const output = run('keygen', path.join(dir, 'keys'));
  const key = /MIMI_PACK_CATALOG_KEY=(\S+)/.exec(output)![1]!;
  assert.throws(() => run('keygen', path.join(dir, 'keys')), /already has a key/);
  const file = path.join(dir, 'index.json');
  fs.writeFileSync(file, JSON.stringify({ serial: 1, packs: [catalogPack('alpha')] }));
  run('sign', file, path.join(dir, 'keys', 'pack-catalog-private.pem'));
  assert.match(run('verify', file, key), /ok: serial 1/);
  const served: Record<string, Buffer> = { '/index.json': fs.readFileSync(file), '/index.json.sig': fs.readFileSync(`${file}.sig`) };
  const loaded = await loadRemoteCatalog(
    { MIMI_PACK_CATALOG_URL: 'https://packs.example/index.json', MIMI_PACK_CATALOG_KEY: key },
    { stateFile: path.join(dir, 'state.json'), fetch: (async (url: URL) => new Response(new Uint8Array(served[url.pathname]!))) as unknown as typeof fetch },
  );
  assert.equal(loaded.status.signed, true);
});

const flow = (name: string, title: string) => ({
  name,
  agent: 'helper',
  title,
  description: '',
  trigger: { pool: 'schedule', config: { cron: '0 7 * * *' } },
  nodes: [{ id: 'notify', type: 'notify', title: 'n', config: { title }, links: { main: [] } }],
});
const release = (version: string, patch: object = {}) =>
  JSON.stringify({
    format: 1,
    id: 'team-kit',
    name: 'Team kit',
    description: 'A kit',
    version,
    agents: [{ name: 'helper', displayName: 'Helper', description: 'Helps', systemPrompt: 'Help.', tools: ['read_memory'] }],
    workflows: [flow('keep-same', 'Same'), flow('will-change', 'Old'), flow('user-edited', 'Original'), flow('will-go', 'Gone'), flow('go-but-edited', 'Gone too')],
    examples: [{ agent: 'helper', prompt: 'สรุปงานวันนี้' }],
    ...patch,
  });
const NEXT = release('1.1.0', {
  agents: [{ name: 'helper', displayName: 'Helper', description: 'Helps more', systemPrompt: 'Help well.', tools: ['read_memory', 'write_file'] }],
  workflows: [flow('keep-same', 'Same'), flow('will-change', 'New'), flow('user-edited', 'Their new text'), flow('brand-new', 'Fresh')],
  changelog: [{ version: '1.1.0', notes: 'New workflow' }, { version: '1.0.0', notes: 'First' }],
});

async function boot(t: TestContext) {
  const parts = testCoreParts({});
  const server = await startServer({ ...parts.config, token: 'test-token', host: '127.0.0.1', port: 0, localPcTools: false }, parts.coreOptions);
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  const received: ServerMessage[] = [];
  const waiters: Array<() => void> = [];
  socket.addEventListener('message', (event) => {
    received.push(JSON.parse(String(event.data)) as ServerMessage);
    waiters.splice(0).forEach((wake) => wake());
  });
  t.after(async () => {
    socket.close();
    await server.close();
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  await new Promise<void>((resolve) => socket.addEventListener('open', () => resolve()));
  /** Sends, and answers with the first message of `type` that arrives after. */
  const ask = async <T extends ServerMessage['type']>(message: ClientMessage, type: T): Promise<Extract<ServerMessage, { type: T }>> => {
    const from = received.length;
    socket.send(JSON.stringify(message));
    const deadline = Date.now() + 8000;
    for (;;) {
      const found = received.slice(from).find((entry): entry is Extract<ServerMessage, { type: T }> => entry.type === type);
      if (found) return found;
      if (Date.now() > deadline) throw new Error(`no ${type}; got ${received.slice(from).map((entry) => (entry.type === 'error' ? `error(${entry.message})` : entry.type)).join(', ')}`);
      await new Promise<void>((resolve) => {
        const timer = setTimeout(resolve, 100);
        waiters.push(() => {
          clearTimeout(timer);
          resolve();
        });
      });
    }
  };
  await ask({ type: 'hello', role: 'client', token: 'test-token', name: 'test' }, 'welcome');
  const workflows = async () => (await ask({ type: 'workflows-list' }, 'workflows')).workflows;
  const edit = async (name: string, patch: Partial<WorkflowView>) => {
    const current = (await workflows()).find((entry) => entry.name === name)!;
    await ask({ type: 'workflow-save', workflow: { ...current, ...patch } }, 'workflows');
  };
  return { ask, workflows, edit, root: parts.root };
}

const actions = (report: PackUpdateView) => Object.fromEntries(report.items.map((item) => [`${item.kind} ${item.name}`, item.action]));

test('updating a pack changes what the pack still owns and leaves what the user changed', async (t) => {
  const { ask, workflows, edit, root } = await boot(t);
  const installed = await ask({ type: 'pack-install', source: release('1.0.0') }, 'pack-report');
  assert.deepEqual(installed.errors, []);
  await edit('user-edited', { title: 'My own title' });
  await edit('go-but-edited', { description: 'mine' });
  // Switching one on is not editing it.
  await edit('will-change', { enabled: true });

  const same = await ask({ type: 'pack-update-preview', source: release('1.0.0') }, 'pack-update-report');
  assert.match(same.errors[0]!, /not newer than the installed 1\.0\.0/);

  const preview = await ask({ type: 'pack-update-preview', source: NEXT }, 'pack-update-report');
  assert.deepEqual(preview.errors, []);
  const report = preview.report!;
  assert.deepEqual([report.from, report.to, report.changelog.map((entry) => entry.version)], ['1.0.0', '1.1.0', ['1.1.0']]);
  assert.deepEqual(actions(report), {
    'agent helper': 'replace',
    'workflow helper/will-change': 'replace',
    'workflow helper/user-edited': 'keep',
    'workflow helper/brand-new': 'add',
    'workflow helper/will-go': 'remove',
    'workflow helper/go-but-edited': 'keep',
  });
  assert.match(report.items.find((item) => item.name === 'helper')!.detail!, /new tools: write_file/);
  assert.equal((await workflows()).find((entry) => entry.name === 'will-change')!.title, 'Old', 'a preview changes nothing');

  const unseen = await ask({ type: 'pack-update', source: NEXT.replace('Fresh', 'Different'), digest: report.digest }, 'pack-update-report');
  assert.match(unseen.errors[0]!, /preview it again/);

  // What the user keeps for the agent (here: skills) survives the replacement.
  const agentFile = path.join(root, 'user/agents/helper/agent.md');
  fs.writeFileSync(agentFile, fs.readFileSync(agentFile, 'utf8').replace(/^---\n/, '---\nskills: [night-quiz]\n'));

  const done = await ask({ type: 'pack-update', source: NEXT, digest: report.digest }, 'pack-update-report');
  assert.deepEqual(done.errors, []);
  const after = new Map((await workflows()).filter((entry) => entry.agent === 'helper').map((entry) => [entry.name, entry]));
  assert.deepEqual([...after.keys()].sort(), ['brand-new', 'go-but-edited', 'keep-same', 'user-edited', 'will-change']);
  assert.deepEqual([after.get('will-change')!.title, after.get('will-change')!.enabled], ['New', false]);
  assert.equal(after.get('user-edited')!.title, 'My own title');
  assert.equal(after.get('brand-new')!.enabled, false);
  const saved = fs.readFileSync(agentFile, 'utf8');
  assert.match(saved, /Help well\./);
  assert.match(saved, /write_file/);
  assert.match(saved, /night-quiz/);

  const listed = await ask({ type: 'packs-list' }, 'packs');
  assert.equal(listed.installed.find((pack) => pack.id === 'team-kit')!.version, '1.1.0');

  // The agent, edited now, is the user's from here on.
  fs.writeFileSync(agentFile, saved.replace('Help well.', 'Help my way.'));
  const third = release('1.2.0', {
    agents: [{ name: 'helper', displayName: 'Helper', description: 'Helps', systemPrompt: 'Version three.', tools: ['read_memory'] }],
    workflows: [flow('keep-same', 'Same'), flow('will-change', 'Newer'), flow('brand-new', 'Fresh')],
  });
  const later = await ask({ type: 'pack-update-preview', source: third }, 'pack-update-report');
  assert.equal(actions(later.report!)['agent helper'], 'keep');
  assert.equal(actions(later.report!)['workflow helper/will-change'], 'replace', 'untouched since the last update');

  // Removing still takes only what the pack created.
  const gone = await ask({ type: 'pack-remove-preview', id: 'team-kit' }, 'pack-remove-report');
  assert.ok(gone.report!.remove.workflows.some((entry) => entry.name === 'brand-new'));
});

test('an update that would break the rules is refused whole, and comes only from where the pack came from', async (t) => {
  const { ask, workflows } = await boot(t);
  await ask({ type: 'pack-install', source: release('1.0.0') }, 'pack-report');
  const risky = release('2.0.0', {
    agents: [{ name: 'helper', description: 'x', systemPrompt: 'x', tools: ['web_search', 'run_shell'] }],
    workflows: [flow('will-change', 'New')],
  });
  const refused = await ask({ type: 'pack-update-preview', source: risky }, 'pack-update-report');
  assert.match(refused.errors.join(), /cannot share an agent with shell tools/);
  const applied = await ask({ type: 'pack-update', source: risky, digest: refused.report!.digest }, 'pack-update-report');
  assert.equal(applied.ok, false);
  assert.equal((await workflows()).find((entry) => entry.name === 'will-change')!.title, 'Old', 'nothing was applied');

  // A built-in pack is updated by the app only: a file with its id cannot take it over.
  await ask({ type: 'pack-install', id: 'fx-watch' }, 'pack-report');
  const hijack = JSON.stringify({ format: 1, id: 'fx-watch', name: 'x', description: 'x', version: '9.0.0' });
  const other = await ask({ type: 'pack-update-preview', source: hijack }, 'pack-update-report');
  assert.match(other.errors[0]!, /installed from the app; it is not updated from a file or link/);
});

test('an installed pack can be tried: its example waits in the message box', async (t) => {
  const { ask } = await boot(t);
  await ask({ type: 'pack-install', source: release('1.0.0') }, 'pack-report');
  const ready = await ask({ type: 'pack-try', id: 'team-kit' }, 'pack-try');
  assert.deepEqual([ready.agent, ready.text], ['helper', 'สรุปงานวันนี้']);
  assert.match((await ask({ type: 'pack-try', id: 'team-kit', example: 5 }, 'error')).message, /examples 1 to 1/);
  assert.match((await ask({ type: 'pack-try', id: 'morning-brief' }, 'error')).message, /Install the pack first/);
});
