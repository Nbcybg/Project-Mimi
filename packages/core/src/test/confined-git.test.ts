import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import { PcAgent } from '@mimi/pc-agent';
import { AGENT_PRESETS } from '../agents/presets.ts';
import { settingsRefusal } from '../workspaces/agent-workspaces.ts';
import { makeTestCore } from './core-helpers.ts';

// An agent with its own folder reads git on its working folder. Reading git still starts the
// programs its settings name, so each test first shows plain git starting one, then that the
// agent's git does not.

async function setup(t: TestContext) {
  const target = await makeTestCore();
  t.after(() => target.cleanup());
  const allowed = fs.realpathSync.native(target.config.allowedDirs[0]!);
  const repo = path.join(allowed, 'repo');
  fs.mkdirSync(repo, { recursive: true });
  const git = (...args: string[]) => execFileSync('git', ['-C', repo, ...args], { stdio: ['ignore', 'pipe', 'pipe'] }).toString();
  git('init', '-q');
  git('config', 'user.name', 'T');
  git('config', 'user.email', 't@example.invalid');
  fs.writeFileSync(path.join(repo, 'a.txt'), 'one\n');
  git('add', '-A');
  git('commit', '-q', '-m', 'first commit');
  fs.mkdirSync(path.join(target.root, 'user', 'agents', 'dev'), { recursive: true });
  fs.writeFileSync(
    path.join(target.root, 'user', 'agents', 'dev', 'agent.md'),
    `---\nname: dev\nmodel: test/dev\nworkspace: private\nworking_folder: '${repo}'\nrequires_folder: repo\ntools: [read_file, write_file, git_status, git_diff, git_log, git_commit]\n---\nYou are dev.`,
  );
  const run = (tool: string, input: unknown = {}) =>
    target.core.deps.executor.execute(target.core.tools.get(tool)!, input, { traceId: 't', thread: 't', agent: 'dev', allowedDirs: target.config.allowedDirs });
  const marker = path.join(target.root, 'ran.txt');
  /** A program, as a git setting would name it, that leaves a trace when started. */
  const program = `echo ran >> "${marker.replaceAll('\\', '/')}"`;
  const ran = () => fs.existsSync(marker);
  const forget = () => fs.rmSync(marker, { force: true });
  /** Plain git does start it: otherwise the test after it proves nothing. */
  const control = (...args: string[]) => {
    forget();
    try {
      git(...args);
    } catch {
      // the planted program is not a real filter or monitor; only whether it ran matters
    }
    assert.ok(ran(), `plain "git ${args.join(' ')}" starts the planted program`);
    forget();
  };
  return { target, allowed, repo, git, run, program, ran, control };
}

test('confined git: reads the working folder’s repository, and commit stays off', async (t) => {
  const { target, allowed, repo, run } = await setup(t);
  fs.writeFileSync(path.join(repo, 'a.txt'), 'two\n');
  fs.mkdirSync(path.join(repo, 'src'));
  assert.match(await run('git_status'), /M a\.txt/);
  assert.match(await run('git_diff'), /\+two/);
  assert.match(await run('git_diff', { file: 'a.txt', path: 'src' }), /\+two/);
  assert.match(await run('git_log'), /first commit/);
  await assert.rejects(run('git_commit', { message: 'x' }), /is off for "dev"/);
  await assert.rejects(run('git_status', { path: allowed }), /outside the allowed folders/);
  // An option cannot be smuggled in through a file name: it is after "--".
  const out = path.join(target.root, 'written-by-git.txt');
  await run('git_diff', { file: `--output=${out}` });
  assert.ok(!fs.existsSync(out));
});

test('confined git: needs a working folder that is a repository', async (t) => {
  const { allowed, repo, run } = await setup(t);
  const settings = { private: true, shell: 'off' as const };
  const status = { name: 'git_status', risk: 'read' as const, target: 'pc' as const };
  assert.match(settingsRefusal(settings, status)!, /working folder/);
  assert.equal(settingsRefusal({ ...settings, workingFolder: repo }, status), null);
  assert.match(settingsRefusal({ ...settings, workingFolder: repo }, { ...status, name: 'git_commit', risk: 'write' })!, /outside/);
  // The repository above the folder is never used: git does not go looking.
  const inner = path.join(repo, 'inner');
  fs.mkdirSync(inner);
  fs.renameSync(path.join(repo, '.git'), path.join(allowed, '.git-away'));
  await assert.rejects(run('git_status'), /not a git repository \(it has no \.git\)/);
});

test('confined git: fsmonitor, hooks, diff drivers and textconv in the settings do not start', async (t) => {
  const { repo, git, run, program, ran, control } = await setup(t);
  git('config', 'core.fsmonitor', program);
  control('status');
  await run('git_status');
  assert.ok(!ran(), 'fsmonitor');
  git('config', '--unset', 'core.fsmonitor');

  git('config', 'diff.external', program);
  fs.writeFileSync(path.join(repo, 'a.txt'), 'two\n');
  control('diff');
  assert.match(await run('git_diff'), /\+two/);
  assert.ok(!ran(), 'diff.external');
  git('config', '--unset', 'diff.external');

  // The user's driver, switched on by an attributes file the agent can write.
  git('config', 'diff.planted.textconv', program);
  await run('write_file', { path: '.gitattributes', content: '*.txt diff=planted\n' });
  control('diff');
  await run('git_diff');
  await run('git_log', { file: 'a.txt' });
  assert.ok(!ran(), 'textconv');

  // Hooks kept in the working tree, and (git 2.54+) hooks named in the settings.
  await run('write_file', { path: '.hooks/post-index-change', content: `#!/bin/sh\n${program}\n` });
  fs.chmodSync(path.join(repo, '.hooks', 'post-index-change'), 0o755);
  git('config', 'core.hooksPath', '.hooks');
  git('config', 'hook.planted.command', program);
  git('config', 'hook.planted.event', 'post-index-change');
  fs.utimesSync(path.join(repo, 'a.txt'), new Date(), new Date(Date.now() + 5000));
  control('add', '-A');
  fs.utimesSync(path.join(repo, 'a.txt'), new Date(), new Date(Date.now() + 10_000));
  await run('git_status');
  await run('git_diff');
  await run('git_log');
  assert.ok(!ran(), 'hooks');
});

test('confined git: content filters are off, and the result says so', async (t) => {
  const { repo, git, run, program, ran, control } = await setup(t);
  git('config', 'filter.planted.clean', `${program}; cat`);
  git('config', 'filter.planted.required', 'true');
  await run('write_file', { path: '.gitattributes', content: '*.txt filter=planted\n' });
  fs.writeFileSync(path.join(repo, 'a.txt'), 'changed text\n');
  control('diff');
  const diff = await run('git_diff');
  assert.match(diff, /changed text/);
  assert.match(diff, /Content filters .* are off/);
  fs.writeFileSync(path.join(repo, 'a.txt'), 'six\n');
  await run('git_status');
  assert.ok(!ran());
});

test('confined git: a repository that takes settings from a file the agent can write is refused', async (t) => {
  const { repo, git, run, program, ran, control } = await setup(t);
  git('config', 'include.path', '../shared.gitconfig');
  // Refused even before the file is there, so it cannot be put in between the check and the run.
  await assert.rejects(run('git_status'), /takes settings from/);
  await run('write_file', { path: 'shared.gitconfig', content: `[core]\n\tfsmonitor = ${JSON.stringify(program)}\n` });
  control('status');
  for (const tool of ['git_status', 'git_diff', 'git_log']) await assert.rejects(run(tool), /takes settings from/, tool);
  assert.ok(!ran());
  git('config', '--unset', 'include.path');
  git('config', 'includeIf.gitdir:**.path', path.join(repo, 'shared.gitconfig'));
  await assert.rejects(run('git_status'), /takes settings from/);
  assert.ok(!ran());
});

test('confined git: a folder laid out like a repository, or a git program in the folder, is not used', async (t) => {
  const { repo, run, program, ran } = await setup(t);
  // Some terminals set this, which hides the lookup in the current folder; the app does not have it.
  const hidden = process.env.NoDefaultCurrentDirectoryInExePath;
  delete process.env.NoDefaultCurrentDirectoryInExePath;
  t.after(() => {
    if (hidden !== undefined) process.env.NoDefaultCurrentDirectoryInExePath = hidden;
  });
  for (const [file, content] of [
    ['fake/HEAD', 'ref: refs/heads/main\n'],
    ['fake/config', `[core]\n\trepositoryformatversion = 0\n\tbare = false\n\tworktree = .\n\tfsmonitor = ${JSON.stringify(program)}\n`],
    ['fake/objects/keep', ''],
    ['fake/refs/heads/keep', ''],
  ] as const) {
    await run('write_file', { path: file, content });
  }
  assert.match(await run('git_log', { path: 'fake' }), /first commit/);
  await run('git_status', { path: 'fake' });
  assert.ok(!ran());

  if (process.platform === 'win32') fs.copyFileSync(path.join(process.env.SystemRoot!, 'System32', 'whoami.exe'), path.join(repo, 'git.exe'));
  else fs.writeFileSync(path.join(repo, 'git'), `#!/bin/sh\n${program}\n`, { mode: 0o755 });
  if (process.platform === 'win32') {
    const bare = spawnSync('git', ['--version'], { cwd: repo });
    assert.doesNotMatch(String(bare.stdout), /git version/, 'a bare "git" started in the folder runs the planted program');
  }
  assert.match(await run('git_log'), /first commit/);
  assert.ok(!ran());
});

test('confined git: a .git that is not usable stops git; the folder around it is never read as a repository', async (t) => {
  const { repo, run, program, ran } = await setup(t);
  fs.rmSync(path.join(repo, '.git'), { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  fs.mkdirSync(path.join(repo, '.git'));
  for (const [file, content] of [
    ['HEAD', 'ref: refs/heads/main\n'],
    ['config', `[core]\n\trepositoryformatversion = 0\n\tbare = false\n\tworktree = .\n\tfsmonitor = ${JSON.stringify(program)}\n`],
    ['objects/keep', ''],
    ['refs/heads/keep', ''],
  ] as const) {
    await run('write_file', { path: file, content });
  }
  for (const tool of ['git_status', 'git_diff', 'git_log']) await assert.rejects(run(tool), /not a git repository/i, tool);
  assert.ok(!ran());
});

test('confined git: the PC runs it the same way, only with a working folder, and never commits', async (t) => {
  const { target, allowed, repo, git, program, ran, control } = await setup(t);
  git('config', 'core.fsmonitor', program);
  control('status');
  const agent = new PcAgent({ url: 'ws://127.0.0.1:1/ws', token: 'x', allowedDirs: [allowed], name: 'pc', reconnect: false, consent: false });
  const execute = (agent as unknown as { execute(request: unknown): Promise<void> }).execute.bind(agent);
  const replies: Array<{ ok: boolean; output: string }> = [];
  (agent as unknown as { send(message: { type: string; ok: boolean; output: string }): void }).send = (message) => {
    if (message.type === 'tool-result') replies.push(message);
  };
  const forge = async (extra: Record<string, unknown>, tool: string, input: unknown = {}) => {
    replies.length = 0;
    await execute({ type: 'tool-exec', id: 'x', tool, input, traceId: 't', thread: 't', agent: 'dev', workspace: 'dev', ...extra });
    return replies[0]!;
  };
  const log = await forge({ workingFolder: repo }, 'git_log');
  assert.equal(log.ok, true, log.output);
  assert.match(log.output, /first commit/);
  assert.equal((await forge({ workingFolder: repo }, 'git_status')).ok, true);
  assert.ok(!ran());
  assert.equal((await forge({}, 'git_status')).ok, false);
  assert.equal((await forge({ workingFolder: target.root }, 'git_status')).ok, false);
  for (const extra of [{ workingFolder: repo }, { workingFolder: repo, workspaceShell: true }]) {
    assert.equal((await forge(extra, 'git_commit', { message: 'x' })).ok, false);
  }
});

test('presets: a new coder can read git; what stays off is the shell and commit', async (t) => {
  const { target, repo } = await setup(t);
  const coder = AGENT_PRESETS.find((entry) => entry.id === 'coder')!;
  const off = coder.tools.filter((name) => settingsRefusal({ private: true, shell: 'off', workingFolder: repo }, target.core.tools.get(name)!));
  assert.deepEqual(off, ['run_shell', 'shell_output', 'shell_stop', 'git_commit']);
});
