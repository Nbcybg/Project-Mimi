import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test, type TestContext } from 'node:test';
import { fileURLToPath, pathToFileURL } from 'node:url';

// Windows looks in the current folder before PATH for a program named without a path, so a file an
// agent (or a repository) put there would run instead of the real one.
//
// Some terminals set NoDefaultCurrentDirectoryInExePath, which hides this, and the app does not
// have it. Importing the code under test sets it, so everything here runs in a fresh Node started
// WITHOUT the variable; each check has a control showing the planted program does run without Mimi.

const VARIABLE = 'NoDefaultCurrentDirectoryInExePath';
const windows = { skip: process.platform !== 'win32' && 'the lookup in the current folder is Windows behaviour' };

const packages = fileURLToPath(new URL('../../', import.meta.url));
const url = (file: string) => JSON.stringify(pathToFileURL(path.join(packages, file)).href);

/**
 * The planted programs are copies of cmd.exe, which prints this when it starts (a copy outside
 * System32 has no message file for the line before it). The real programs never print it here.
 */
const PLANTED = /\(c\) Microsoft Corporation/;

function cleanEnv(extra: Record<string, string> = {}): NodeJS.ProcessEnv {
  const env: NodeJS.ProcessEnv = { ...process.env };
  for (const key of Object.keys(env)) if (key.toLowerCase() === VARIABLE.toLowerCase()) delete env[key];
  return { ...env, ...extra };
}

/** Runs `script` (an ES module) in a Node that does not have the variable; returns the JSON it printed. */
function fresh<T>(script: string, options: { cwd: string; env?: Record<string, string> }): T {
  const result = spawnSync(process.execPath, ['--input-type=module', '-e', script], {
    cwd: options.cwd,
    env: cleanEnv(options.env),
    encoding: 'utf8',
    timeout: 45_000,
  });
  const line = result.stdout?.split('\n').find((entry) => entry.startsWith('@@'));
  assert.ok(line, `the check did not finish (exit ${result.status}):\n${result.stdout}\n${result.stderr}`);
  return JSON.parse(line.slice(2)) as T;
}

const report = (value: string) => `process.stdout.write('@@' + JSON.stringify(${value}) + '\\n'); process.exit(0);`;

function folder(t: TestContext): string {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-exe-'));
  t.after(() => fs.promises.rm(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 }));
  return dir;
}

/** A folder holding programs that only look like the real ones. */
function planted(t: TestContext, ...names: string[]): string {
  const dir = folder(t);
  for (const name of names) fs.copyFileSync(path.join(process.env.SystemRoot!, 'System32', 'cmd.exe'), path.join(dir, name));
  return dir;
}

test('control: without Mimi, a bare name started in a folder runs the program planted there', windows, (t) => {
  const dir = planted(t, 'powershell.exe', 'git.exe');
  const output = fresh<{ shell: string; git: string }>(
    `import { spawnSync } from 'node:child_process';
     const run = (file) => String(spawnSync(file, ['--version'], { cwd: ${JSON.stringify(dir)}, stdio: ['ignore', 'pipe', 'pipe'] }).stdout);
     ${report(`{ shell: run('powershell.exe'), git: run('git') }`)}`,
    { cwd: os.tmpdir() },
  );
  assert.match(output.shell, PLANTED);
  assert.match(output.git, PLANTED);
});

test('the PC agent as a library: importing process.ts alone is enough for the real shell and git', windows, (t) => {
  const dir = planted(t, 'powershell.exe', 'git.exe');
  const output = fresh<{ shell: string; git: string }>(
    `const { runCommand, runProcess, sanitizedEnv } = await import(${url('pc-agent/src/process.ts')});
     const cwd = ${JSON.stringify(dir)};
     const shell = await runCommand("Write-Output 'MIMI_REAL_SHELL'", { cwd, env: sanitizedEnv() });
     const git = await runProcess('git', ['--version'], { cwd });
     ${report('{ shell: shell.output, git: git.output }')}`,
    { cwd: os.tmpdir() },
  );
  assert.match(output.shell, /MIMI_REAL_SHELL/);
  assert.doesNotMatch(output.shell, PLANTED);
  assert.match(output.git, /git version/);
});

test('a background command starts the real shell', windows, (t) => {
  const dir = planted(t, 'powershell.exe');
  const output = fresh<string>(
    `import fs from 'node:fs';
     const { startBackground } = await import(${url('pc-agent/src/tools/background.ts')});
     const job = await startBackground("Write-Output 'MIMI_REAL_SHELL'", { cwd: ${JSON.stringify(dir)} });
     await new Promise((resolve) => job.child.on('close', resolve));
     await new Promise((resolve) => setTimeout(resolve, 200));
     const log = fs.readFileSync(job.logFile, 'utf8');
     fs.rmSync(job.logFile, { force: true });
     ${report('log')}`,
    { cwd: os.tmpdir() },
  );
  assert.match(output, /MIMI_REAL_SHELL/);
  assert.doesNotMatch(output, PLANTED);
});

test('stopping a command uses the real taskkill when the process itself stands in a planted folder', windows, (t) => {
  const dir = planted(t, 'taskkill.exe');
  const stopped = fresh<boolean>(
    `const { runProcess } = await import(${url('pc-agent/src/process.ts')});
     const run = runProcess(process.execPath, ['-e', 'setTimeout(() => {}, 20000)'], { cwd: process.cwd(), timeoutMs: 500 });
     const stopped = await Promise.race([run.then(() => true), new Promise((resolve) => setTimeout(() => resolve(false), 10000))]);
     ${report('stopped')}`,
    // The planted folder is the process's own: taskkill is started without a folder of its own.
    { cwd: dir },
  );
  assert.ok(stopped, 'the command was still running: the planted taskkill ran instead');
});

test('an MCP server started through cmd.exe is looked up on PATH, not in its folder', windows, (t) => {
  const dir = folder(t);
  const bin = folder(t);
  fs.writeFileSync(path.join(dir, 'mimi-probe-server.cmd'), '@echo PLANTED 1>&2\r\n@exit /b 1\r\n');
  fs.writeFileSync(path.join(bin, 'mimi-probe-server.cmd'), '@echo REAL 1>&2\r\n@exit /b 1\r\n');
  const env = { PATH: bin, PATHEXT: '.COM;.EXE;.BAT;.CMD', SystemRoot: process.env.SystemRoot!, ComSpec: process.env.ComSpec! };
  const output = fresh<{ control: string; link: string }>(
    `import { spawnSync } from 'node:child_process';
     const cwd = ${JSON.stringify(dir)};
     const env = ${JSON.stringify(env)};
     const control = String(spawnSync(env.ComSpec, ['/d', '/s', '/c', '"mimi-probe-server"'], { cwd, env, windowsVerbatimArguments: true }).stderr);
     const { StdioLink } = await import(${url('pc-agent/src/mcp/client.ts')});
     const server = new StdioLink('mimi-probe-server', [], { cwd, env });
     const link = await new Promise((resolve) => { server.onClose = (error) => resolve(String(error?.message)); });
     ${report('{ control, link }')}`,
    { cwd: os.tmpdir() },
  );
  assert.match(output.control, /PLANTED/);
  assert.match(output.link, /REAL/);
  assert.doesNotMatch(output.link, /PLANTED/);
});

test("a command the person or agent wrote gets the same environment as before: Mimi's setting is not passed down", windows, (t) => {
  const dir = folder(t);
  const script = `
    const { runCommand } = await import(${url('pc-agent/src/process.ts')});
    const result = await runCommand('Write-Output "[$env:${VARIABLE}]"', { cwd: ${JSON.stringify(dir)} });
    ${report('{ child: result.output.trim(), own: process.env.' + VARIABLE + ' ?? null }')}`;
  assert.deepEqual(fresh(script, { cwd: os.tmpdir() }), { child: '[]', own: '1' });
  // Someone who set it themselves keeps it.
  assert.deepEqual(fresh(script, { cwd: os.tmpdir(), env: { [VARIABLE]: '1' } }), { child: '[1]', own: '1' });
});

/** Every source file of the core and the PC agent that can start a program. */
function spawners(): string[] {
  const found: string[] = [];
  const walk = (dir: string) => {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      const file = path.join(dir, entry.name);
      if (entry.isDirectory()) {
        if (entry.name !== 'test' && entry.name !== 'node_modules') walk(file);
      } else if (entry.name.endsWith('.ts') && !entry.name.endsWith('.test.ts')) {
        if (/from 'node:child_process'|require\('node:child_process'\)/.test(fs.readFileSync(file, 'utf8'))) {
          found.push(path.relative(packages, file).replaceAll('\\', '/'));
        }
      }
    }
  };
  walk(path.join(packages, 'core', 'src'));
  walk(path.join(packages, 'pc-agent', 'src'));
  return found.sort();
}

/** Scripts that do their work when imported: only their text can be checked. */
const SCRIPTS = new Set(['core/src/app/install-shortcut.ts', 'core/src/app/launcher.ts', 'core/src/cli/memory.ts']);

test('every source file that can start a program turns the lookup off just by being imported', windows, (t) => {
  const files = spawners();
  assert.ok(files.includes('pc-agent/src/process.ts') && files.includes('core/src/providers/claude-subscription.ts'), files.join(', '));
  for (const file of files) {
    if (SCRIPTS.has(file)) {
      assert.match(fs.readFileSync(path.join(packages, file), 'utf8'), /from '@mimi\/shared';|^import '@mimi\/shared';/m, file);
      continue;
    }
    const value = fresh<string | null>(`await import(${url(file)}); ${report(`process.env.${VARIABLE} ?? null`)}`, { cwd: folder(t) });
    assert.equal(value, '1', `${file} starts programs but does not import the protection`);
  }
});
