import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { runProcess, sanitizedEnv } from '../process.ts';
import { isInsideGitFolder } from './isolation.ts';
import { resolveAllowedPath } from './path-guard.ts';

/**
 * Reading a repository for an agent with its own folder. "Reading" git still starts programs
 * named in its settings (fsmonitor, filters, hooks, diff drivers), and the agent can write the
 * files around the repository. So here:
 *
 * - only the repository that IS the working folder, named outright: git never goes looking,
 *   so a folder the agent lays out like a repository is never read as one;
 * - git is started by its full path, never one found in a folder the agent can write (Windows
 *   looks in the current folder first for a bare name, so a planted git.exe would run);
 * - settings that start programs are switched off for the call;
 * - a repository whose settings come from a file the agent can write is refused.
 *
 * `.git` itself is not writable by such an agent (see gitWriteRefusal).
 */

const MAX_OUTPUT = 2 * 1024 * 1024;
const GIT_ENV = {
  GIT_TERMINAL_PROMPT: '0',
  /** `git status` then leaves the index alone. */
  GIT_OPTIONAL_LOCKS: '0',
  /** A partial clone does not fetch (which can start ssh or a remote helper). */
  GIT_NO_LAZY_FETCH: '1',
  GIT_ALLOW_PROTOCOL: '',
};

export interface ConfinedGitContext {
  /** The folders the agent can write. */
  allowedDirs: string[];
  workingFolder?: string;
  signal?: AbortSignal;
}

export interface ConfinedRepo {
  root: string;
  run(args: string[]): Promise<{ output: string; code: number | null }>;
  /** Said under a result when the repository asks for content filters, which are off here. */
  note: string;
}

/** True when the agent could change this file: it is in a folder it writes, outside any `.git`. */
function writable(file: string, folders: string[]): boolean {
  try {
    return !isInsideGitFolder(resolveAllowedPath(file, folders));
  } catch {
    return false;
  }
}

/** The git program, by full path, from a PATH entry the agent cannot write. */
export function gitProgram(folders: string[]): string {
  const name = process.platform === 'win32' ? 'git.exe' : 'git';
  for (const entry of (process.env.PATH ?? '').split(path.delimiter)) {
    if (!path.isAbsolute(entry)) continue;
    const candidate = path.join(entry, name);
    if (!fs.existsSync(candidate) || writable(candidate, folders)) continue;
    return candidate;
  }
  throw new Error('Git is not available on this computer.');
}

/** `git config --list --show-origin -z` as entries. */
function parseConfig(listed: string): Array<{ origin: string; key: string; value: string }> {
  const parts = listed.split('\0');
  const entries: Array<{ origin: string; key: string; value: string }> = [];
  for (let index = 0; index + 1 < parts.length; index += 2) {
    const [key = '', ...value] = parts[index + 1]!.split('\n');
    entries.push({ origin: parts[index]!, key, value: value.join('\n') });
  }
  return entries;
}

export async function confinedRepo(requested: string | undefined, context: ConfinedGitContext): Promise<ConfinedRepo> {
  if (!context.workingFolder) throw new Error('Git works only on the repository that is this agent’s working folder, and none is set.');
  const root = resolveAllowedPath(context.workingFolder, context.allowedDirs);
  const marker = path.join(root, '.git');
  if (!fs.existsSync(marker)) throw new Error(`The working folder "${root}" is not a git repository (it has no .git).`);
  if (requested) {
    const asked = resolveAllowedPath(requested, context.allowedDirs, root);
    const relative = path.relative(root, asked);
    if (relative === '..' || relative.startsWith(`..${path.sep}`) || path.isAbsolute(relative)) {
      throw new Error(`Git works only on the repository of the working folder ("${root}"), not "${requested}".`);
    }
  }

  const program = gitProgram(context.allowedDirs);
  const settings = [
    'core.fsmonitor=false',
    // Inside .git, which the agent cannot write, and never created.
    `core.hooksPath=${path.join(marker, 'mimi-no-hooks')}`,
    'log.showSignature=false',
    'status.submoduleSummary=false',
    'diff.submodule=short',
    'protocol.allow=never',
    'safe.bareRepository=explicit',
  ];
  const start = async (args: string[]) => {
    const result = await runProcess(program, ['--no-pager', `--git-dir=${marker}`, `--work-tree=${root}`, ...settings.flatMap((entry) => ['-c', entry]), ...args], {
      cwd: root,
      env: sanitizedEnv(GIT_ENV),
      timeoutMs: 60_000,
      maxOutput: MAX_OUTPUT,
      ...(context.signal ? { signal: context.signal } : {}),
    });
    return { output: result.output, code: result.exitCode };
  };

  // Listing the settings starts nothing; it shows what has to be refused or switched off.
  const listed = await start(['config', '--list', '--show-origin', '--includes', '-z']);
  if (listed.code !== 0) throw new Error(listed.output.trim() || `git config exited with ${listed.code}`);
  const filters = new Set<string>();
  const hooks = new Set<string>();
  for (const { origin, key, value } of parseConfig(listed.output)) {
    const file = origin.startsWith('file:') ? path.resolve(root, origin.slice('file:'.length)) : undefined;
    const included =
      /^include(if\..*)?\.path$/i.test(key) && value
        ? path.resolve(file ? path.dirname(file) : root, value.replace(/^~(?=$|[\\/])/, os.homedir()))
        : undefined;
    for (const source of [file, included]) {
      if (source && writable(source, context.allowedDirs)) {
        throw new Error(
          `Git is not run here: the repository takes settings from "${source}", a file this agent can write, and git settings can start programs. Move that file out of the agent's folders, or remove the include.`,
        );
      }
    }
    const filter = /^filter\.(.+)\.(clean|smudge|process|required)$/i.exec(key);
    if (filter) filters.add(filter[1]!);
    const hook = /^hook\.(.+)\.(command|event|enabled)$/i.exec(key);
    if (hook) hooks.add(hook[1]!);
  }
  for (const name of [...filters, ...hooks]) {
    if (name.includes('=')) throw new Error(`Git is not run here: the setting named "${name}" cannot be switched off.`);
  }
  for (const name of filters) settings.push(`filter.${name}.clean=`, `filter.${name}.smudge=`, `filter.${name}.process=`, `filter.${name}.required=false`);
  for (const name of hooks) settings.push(`hook.${name}.enabled=false`);

  const asksForFilters = [path.join(root, '.gitattributes'), path.join(marker, 'info', 'attributes')].some((file) => {
    try {
      return /(^|\s)filter=/m.test(fs.readFileSync(file, 'utf8'));
    } catch {
      return false;
    }
  });
  return {
    root,
    run: async (args) => {
      const result = await start(args);
      return { output: result.output.trimEnd(), code: result.code };
    },
    note: asksForFilters ? '\n[Content filters (for example Git LFS) are off here, so files that use one may show as changed.]' : '',
  };
}
