/**
 * The two things the undo asks git for: which files of a folder count (the ignore rules), and how git
 * counts the lines of a change. Git never stores or writes a user file here. It is started by its full
 * path from a folder of our own, so a `git.exe` lying in a project is not the one that runs, and with the
 * project's hooks and file-system monitor switched off.
 */
import { execFile } from 'node:child_process';
import fs from 'node:fs';
import fsp from 'node:fs/promises';
import path from 'node:path';
// Importing it turns off Windows' lookup of a program in the current folder.
import '@mimi/shared';

const MAX_OUTPUT = 32 * 1024 * 1024;
/** Not os.devNull: Git for Windows cannot open the device path that gives. */
const NOWHERE = process.platform === 'win32' ? 'NUL' : '/dev/null';

/** git from PATH's absolute entries only. */
export function findGit(env: NodeJS.ProcessEnv = process.env): string | undefined {
  const name = process.platform === 'win32' ? 'git.exe' : 'git';
  for (const entry of (env.PATH ?? env.Path ?? '').split(path.delimiter)) {
    const dir = entry.replace(/^"|"$/g, '');
    if (!dir || !path.isAbsolute(dir)) continue;
    const file = path.join(dir, name);
    if (fs.existsSync(file)) return file;
  }
  return undefined;
}

export interface GitOut {
  code: number;
  out: string;
}

export function runGit(git: string, home: string, args: string[], timeoutMs: number): Promise<GitOut> {
  const env: NodeJS.ProcessEnv = {};
  for (const [name, value] of Object.entries(process.env)) if (!/^git_/i.test(name)) env[name] = value;
  Object.assign(env, {
    GIT_CONFIG_NOSYSTEM: '1',
    GIT_CONFIG_GLOBAL: NOWHERE,
    GIT_OPTIONAL_LOCKS: '0',
    GIT_TERMINAL_PROMPT: '0',
    GIT_CEILING_DIRECTORIES: path.dirname(home),
  });
  const safe = ['--no-pager', '-c', 'core.fsmonitor=false', '-c', `core.hooksPath=${NOWHERE}`, '-c', 'core.untrackedCache=false', '-c', 'core.quotePath=false'];
  return new Promise((resolve, reject) => {
    execFile(git, [...safe, ...args], { cwd: home, env, timeout: Math.max(1, timeoutMs), maxBuffer: MAX_OUTPUT, windowsHide: true }, (error, stdout) => {
      if (!error) return resolve({ code: 0, out: stdout });
      if (typeof error.code === 'number') return resolve({ code: error.code, out: stdout });
      reject(error);
    });
  });
}

/** Folders left out of a folder that has no git of its own: what a build or a package manager makes again. */
const HEAVY = ['node_modules', 'bin', 'obj', '.venv', 'venv', '__pycache__', 'target', '.next', '.gradle', '.vs'];

export interface Listing {
  /** Paths relative to the folder, "/" separated. */
  files: string[];
  /** What the ignore rules leave out; an entry ending in "/" is a whole folder. */
  ignored: string[];
}

const zero = (text: string): string[] => text.split('\0').filter(Boolean);

/** A repository of our own that only serves to apply the ignore rules to a folder without one. */
async function listingRepo(git: string, store: string): Promise<string> {
  const dir = path.join(store, 'list.git');
  if (!fs.existsSync(path.join(dir, 'HEAD'))) {
    const made = await runGit(git, store, ['init', '-q', '--bare', dir], 20_000);
    if (made.code !== 0) throw new Error('git init failed');
    await fsp.mkdir(path.join(dir, 'info'), { recursive: true });
    await fsp.writeFile(path.join(dir, 'info', 'exclude'), HEAVY.map((name) => `${name}/`).join('\n') + '\n', 'utf8');
  }
  return dir;
}

/**
 * The folders the person told git to trust (safe.directory), the one thing of their own settings given to git
 * here: without it a repository made by another Windows user or install cannot be read.
 */
export function trustedFolders(git: string, home: string, env: NodeJS.ProcessEnv = process.env): Promise<string[]> {
  const own: NodeJS.ProcessEnv = {};
  for (const [name, value] of Object.entries(env)) if (!/^git_/i.test(name)) own[name] = value;
  return new Promise((resolve) => {
    execFile(git, ['config', '--global', '--null', '--get-all', 'safe.directory'], { cwd: home, env: own, timeout: 5_000, windowsHide: true }, (error, stdout) =>
      resolve(error ? [] : zero(stdout)),
    );
  });
}

/** The files of a folder that count, and what is ignored. Throws when git cannot say. */
export async function listFolder(git: string, store: string, root: string, timeoutMs: number): Promise<Listing> {
  await fsp.mkdir(store, { recursive: true });
  const until = Date.now() + timeoutMs;
  const left = () => Math.max(1, until - Date.now());
  let trust: string[] = [];
  let top = await runGit(git, store, ['-C', root, 'rev-parse', '--show-toplevel'], left());
  if (top.code !== 0 && fs.existsSync(path.join(root, '.git'))) {
    trust = (await trustedFolders(git, store)).flatMap((entry) => ['-c', `safe.directory=${entry}`]);
    if (trust.length > 0) top = await runGit(git, store, [...trust, '-C', root, 'rev-parse', '--show-toplevel'], left());
  }
  let where = [...trust, '-C', root];
  // A folder an outer repository ignores as a whole would list nothing: treat it as a folder without git.
  const own = top.code === 0 && (await runGit(git, store, [...trust, '-C', root, 'check-ignore', '-q', '.'], left())).code !== 0;
  if (!own) {
    // Git refuses a repository owned by somebody else; a ".git" here that it will not read is not listed around.
    if (top.code !== 0 && fs.existsSync(path.join(root, '.git'))) throw new Error('git cannot read this repository');
    where = ['-C', root, `--git-dir=${await listingRepo(git, store)}`, `--work-tree=${root}`];
  }
  const files = await runGit(git, store, [...where, 'ls-files', '-z', '--cached', '--others', '--exclude-standard'], left());
  const ignored = await runGit(git, store, [...where, 'ls-files', '-z', '--others', '--ignored', '--exclude-standard', '--directory'], left());
  if (files.code !== 0 || ignored.code !== 0) throw new Error('git ls-files failed');
  return { files: zero(files.out), ignored: zero(ignored.out) };
}

export interface LineCounts {
  added: number;
  removed: number;
}

/** Git's own "+ -" between two contents, or null for a binary file. */
export async function countLines(git: string, work: string, before: string, after: string): Promise<LineCounts | null> {
  const result = await runGit(git, work, ['diff', '--no-index', '--no-ext-diff', '--no-textconv', '--numstat', '--', before, after], 20_000);
  if (result.code > 1) throw new Error('git diff failed');
  if (!result.out.trim()) return { added: 0, removed: 0 };
  const [added, removed] = result.out.split('\t');
  return added === '-' ? null : { added: Number(added), removed: Number(removed) };
}

/** The hunks of a change (without the header that would name our temporary files). */
export async function diffText(git: string, work: string, before: string, after: string): Promise<string> {
  const result = await runGit(git, work, ['diff', '--no-index', '--no-ext-diff', '--no-textconv', '--no-color', '--', before, after], 20_000);
  if (result.code > 1) throw new Error('git diff failed');
  const at = result.out.indexOf('\n@@');
  return at < 0 ? (result.out.includes('Binary files') ? '' : result.out) : result.out.slice(at + 1);
}
