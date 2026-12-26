// Starts the core of an unpacked or installed Windows app with its own node.exe and an empty data folder,
// and checks that it answers. The build folder is not enough: a zip and the installer change what is in it.
//   node scripts/smoke-win-app.mjs <folder with Mimi.exe>
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const app = path.resolve(process.argv[2] ?? '');
const expected = JSON.parse(fs.readFileSync(path.join(import.meta.dirname, '..', 'package.json'), 'utf8')).version;
if (!fs.existsSync(path.join(app, 'Mimi.exe'))) throw new Error(`no Mimi.exe in ${app}`);
const home = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-smoke-'));
fs.copyFileSync(path.join(app, 'core', 'mimi.example.json'), path.join(home, 'mimi.json'));
const port = 18787;
const env = { ...process.env, MIMI_ROOT: home, MIMI_USER: 'user', MIMI_TOKEN: 'smoke-test-only-0123456789abcdefghij', MIMI_HOST: '127.0.0.1', PORT: String(port), MIMI_MODELS_OFFLINE: '1', MIMI_CALENDAR_SYNC: '0' };
delete env.MIMI_CONFIG;
const child = spawn(path.join(app, 'node', 'node.exe'), ['packages/core/src/server/main.ts'], { cwd: path.join(app, 'core'), env });
let output = '';
child.stdout.on('data', (data) => (output += data));
child.stderr.on('data', (data) => (output += data));
let problem = 'no answer in 40 seconds';
const until = Date.now() + 40_000;
while (Date.now() < until) {
  if (child.exitCode !== null) {
    problem = `it stopped with code ${child.exitCode}`;
    break;
  }
  try {
    const health = await (await fetch(`http://127.0.0.1:${port}/health`, { signal: AbortSignal.timeout(2000) })).json();
    problem = health.ok === true && health.version === expected ? '' : `wrong answer: ${JSON.stringify(health)}`;
    break;
  } catch {
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
}
if (child.exitCode === null) {
  const gone = new Promise((resolve) => child.once('exit', resolve));
  child.kill();
  await gone;
}
fs.rmSync(home, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
if (problem) {
  console.error(output);
  throw new Error(`the packed core did not start: ${problem}`);
}
console.log(`[smoke] the core ${expected} in ${app} starts`);
