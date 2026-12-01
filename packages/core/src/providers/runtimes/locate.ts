import fs from 'node:fs';
import path from 'node:path';
import { claudeInstall } from '../claude-component.ts';
import type { RuntimeAdapter } from './adapters.ts';

/** Where a runtime's executable was found. */
export type RuntimeSource = 'override' | 'managed' | 'system';

/** How to start a runtime. `command` is always run without a shell. */
export interface RuntimeLaunch {
  command: string;
  args: string[];
  source: RuntimeSource;
  /** The file that was found (what the settings screen shows). */
  path: string;
  /** Known only for managed installs. */
  version?: string;
}

export interface LocateOptions {
  env?: NodeJS.ProcessEnv;
  /** Folder of managed installs (`<dir>/<adapter>/<version>/node_modules/…`). */
  managedDir?: string;
  platform?: NodeJS.Platform;
  /** The Node that runs JavaScript entry points. */
  nodePath?: string;
}

const SCRIPT = /\.(c|m)?js$/i;

function isFile(file: string): boolean {
  try {
    return fs.statSync(file).isFile();
  } catch {
    return false;
  }
}

function readsAsNodeScript(file: string): boolean {
  if (SCRIPT.test(file)) return true;
  try {
    const handle = fs.openSync(file, 'r');
    try {
      const head = Buffer.alloc(128);
      const read = fs.readSync(handle, head, 0, head.length, 0);
      const first = head.subarray(0, read).toString('utf8').split('\n')[0] ?? '';
      return first.startsWith('#!') && /\bnode\b/.test(first);
    } finally {
      fs.closeSync(handle);
    }
  } catch {
    return false;
  }
}

/**
 * The script an npm `.cmd` shim runs. Node refuses to start batch files without a shell, and a
 * shell would re-read the arguments, so the shim is read and its target started directly.
 */
export function shimTarget(shim: string): string | null {
  let text: string;
  try {
    text = fs.readFileSync(shim, 'utf8');
  } catch {
    return null;
  }
  const dir = path.dirname(shim);
  const matches = [...text.matchAll(/"%~?dp0%?\\?([^"%*]+)"/gi)];
  for (const match of matches.reverse()) {
    const target = path.resolve(dir, match[1]!.replace(/\\/g, path.sep));
    if (path.basename(target).toLowerCase() === 'node.exe') continue;
    if (isFile(target)) return target;
  }
  return null;
}

/** Turns a found file into a command that can be spawned without a shell; null when it cannot. */
export function launchFor(file: string, args: string[], options: LocateOptions = {}): { command: string; args: string[] } | null {
  const platform = options.platform ?? process.platform;
  const node = options.nodePath ?? process.execPath;
  if (platform === 'win32' && /\.(cmd|bat)$/i.test(file)) {
    const target = shimTarget(file);
    if (!target) return null;
    return readsAsNodeScript(target) ? { command: node, args: [target, ...args] } : { command: target, args };
  }
  return readsAsNodeScript(file) ? { command: node, args: [file, ...args] } : { command: file, args };
}

/** The first match of `bin` on PATH. Relative PATH entries are skipped: they mean "wherever we happen to be". */
export function findOnPath(bin: string, options: LocateOptions = {}): string | null {
  const env = options.env ?? process.env;
  const platform = options.platform ?? process.platform;
  const dirs = (env.PATH ?? env.Path ?? '').split(platform === 'win32' ? ';' : ':');
  const extensions = platform === 'win32' ? ['.exe', '.cmd', '.bat'] : [''];
  for (const dir of dirs) {
    const clean = dir.replace(/^"|"$/g, '');
    if (!clean || !path.isAbsolute(clean)) continue;
    for (const extension of extensions) {
      const candidate = path.join(clean, `${bin}${extension}`);
      if (isFile(candidate)) return candidate;
    }
  }
  return null;
}

/** The entry point of a package inside a managed install. */
export function packageEntry(installDir: string, pkg: string, bin: string): string | null {
  const root = path.join(installDir, 'node_modules', ...pkg.split('/'));
  try {
    const manifest = JSON.parse(fs.readFileSync(path.join(root, 'package.json'), 'utf8')) as { bin?: string | Record<string, string> };
    const entry = typeof manifest.bin === 'string' ? manifest.bin : (manifest.bin?.[bin] ?? Object.values(manifest.bin ?? {})[0]);
    if (!entry) return null;
    const file = path.resolve(root, entry);
    return file.startsWith(path.resolve(root) + path.sep) && isFile(file) ? file : null;
  } catch {
    return null;
  }
}

/** What a finished install of an adapter is used through, or null when it is not complete. */
export function installEntry(adapter: RuntimeAdapter, installDir: string): string | null {
  if (!adapter.managed) return null;
  return adapter.library ? (claudeInstall(installDir)?.module ?? null) : packageEntry(installDir, adapter.managed.pkg, adapter.bin);
}

/** The managed install Mimi points at for an adapter, if it is complete. */
export function managedInstall(adapter: RuntimeAdapter, managedDir: string | undefined): { version: string; entry: string } | null {
  if (!managedDir || !adapter.managed) return null;
  try {
    const { version } = JSON.parse(fs.readFileSync(path.join(managedDir, adapter.id, 'current.json'), 'utf8')) as { version?: string };
    if (!version || !/^[0-9A-Za-z.+-]+$/.test(version)) return null;
    const entry = installEntry(adapter, path.join(managedDir, adapter.id, version));
    return entry ? { version, entry } : null;
  } catch {
    return null;
  }
}

/**
 * Finds a runtime: the `MIMI_*_PATH` override first, then the version Mimi installed, then PATH.
 * An override that points nowhere is an error, not a reason to quietly use something else.
 */
export function locateRuntime(adapter: RuntimeAdapter, options: LocateOptions = {}): RuntimeLaunch | null {
  const env = options.env ?? process.env;
  const override = env[adapter.pathEnv]?.trim();
  if (override) {
    if (!path.isAbsolute(override) || !isFile(override)) {
      throw new Error(`${adapter.pathEnv} must be the full path of an existing file (it is "${override}").`);
    }
    const launch = launchFor(override, adapter.args, options);
    if (!launch) throw new Error(`${adapter.pathEnv} points at a batch file Mimi cannot read: name the .exe or .js file it starts.`);
    return { ...launch, source: 'override', path: override };
  }
  const managed = managedInstall(adapter, options.managedDir);
  if (managed) {
    const launch = launchFor(managed.entry, adapter.args, options);
    if (launch) return { ...launch, source: 'managed', path: managed.entry, version: managed.version };
  }
  const found = findOnPath(adapter.bin, options);
  if (found) {
    const launch = launchFor(found, adapter.args, options);
    if (launch) return { ...launch, source: 'system', path: found };
  }
  return null;
}
