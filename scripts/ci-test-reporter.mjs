// A node:test reporter for GitHub Actions. Job logs need a sign-in, annotations do not, so it
// repeats as annotations what a person needs from a red run: each failed test, and the test
// files still running long after a normal run has ended (a file that hangs prints nothing).
import { execFileSync } from 'node:child_process';
import path from 'node:path';

// A normal run of `npm test` takes three to ten minutes on the runners.
const HANG_AFTER_MS = Number(process.env.MIMI_CI_HANG_MS ?? 12 * 60_000);
// GitHub keeps ten error annotations of a step; one stays free for the exit code and one for a hang.
const MAX_FAILURES = 8;

const relative = (file) => path.relative(process.cwd(), file).replaceAll('\\', '/');
const escape = (text) => text.replaceAll('%', '%25').replaceAll('\r', '%0D').replaceAll('\n', '%0A');
const annotate = (properties, message) => `\n::error ${properties}::${escape(message.slice(0, 3000))}\n`;

/** What is left running under this test run, for the report of a hang. */
function processList() {
  if (process.platform === 'win32') return '';
  try {
    return execFileSync('ps', ['-ax', '-o', 'pid,ppid,etime,command'], { encoding: 'utf8', timeout: 10_000 })
      .split('\n')
      .filter((line) => /\bnode\b|sleep|sh -c|Chrome|firefox|osascript|screencapture/i.test(line))
      .map((line) => line.slice(0, 200))
      .join('\n');
  } catch (error) {
    return `ps failed: ${error.message}`;
  }
}

export default async function* ciReporter(source) {
  /** Test files that started and have not ended, each with the tests open inside it. */
  const running = new Map();
  const failures = [];

  const watchdog = setTimeout(() => {
    const files = [...running].map(([file, open]) => `${relative(file)} — ${[...open].join(' | ') || 'every test ended, the process did not exit'}`);
    process.stdout.write(annotate('title=Tests still running', `${files.join('\n') || 'no file is open'}\n\n${processList()}`));
  }, HANG_AFTER_MS);
  watchdog.unref();

  for await (const { type, data } of source) {
    if (type !== 'test:dequeue' && type !== 'test:complete') continue;
    if (!data.file) continue;
    // A file has its own entry, named after its path.
    const isFile = data.nesting === 0 && path.resolve(data.name) === path.resolve(data.file);
    if (type === 'test:dequeue') {
      if (isFile) running.set(data.file, new Set());
      else running.get(data.file)?.add(data.name);
      continue;
    }
    if (isFile) running.delete(data.file);
    else running.get(data.file)?.delete(data.name);
    const error = data.details.error;
    // A file or suite that fails only because a test in it failed adds nothing.
    if (data.details.passed || data.todo !== undefined || data.skip !== undefined || error?.failureType === 'subtestsFailed') continue;
    const cause = error?.cause;
    const failure = { file: relative(data.file), line: data.line ?? 1, name: data.name, message: String(cause?.stack ?? cause?.message ?? cause ?? error?.message ?? 'failed') };
    failures.push(failure);
    if (failures.length < MAX_FAILURES) yield annotate(`file=${failure.file},line=${failure.line}`, `${failure.name}\n${failure.message}`);
  }

  clearTimeout(watchdog);
  if (failures.length >= MAX_FAILURES) {
    yield annotate('title=More failed tests', failures.slice(MAX_FAILURES - 1).map((failure) => `${failure.file}:${failure.line} ${failure.name}`).join('\n'));
  }
}
