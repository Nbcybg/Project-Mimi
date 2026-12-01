import { spawn } from 'node:child_process';
import { userCommandEnv } from '@mimi/shared';
import fs from 'node:fs';
import path from 'node:path';
import type { RuntimeAdapter } from './adapters.ts';
import { findOnPath, installEntry, managedInstall } from './locate.ts';

const INSTALL_TIMEOUT_MS = 10 * 60_000;
const LOG_TAIL = 2000;

/** Runs npm; a test puts a fake here so nothing is downloaded. */
export type NpmRunner = (args: string[], cwd: string) => Promise<void>;

/** Where npm's script sits relative to a folder that holds `node` or `npm`. */
const npmCliUnder = (dir: string) => [
  path.join(dir, 'node_modules', 'npm', 'bin', 'npm-cli.js'),
  path.join(dir, '..', 'lib', 'node_modules', 'npm', 'bin', 'npm-cli.js'),
];

/**
 * npm's script: the one beside the Node running the core, else the one the machine's own `npm`
 * command belongs to (the Windows app ships `node.exe` without npm).
 */
export function npmCli(nodePath: string = process.execPath, env: NodeJS.ProcessEnv = process.env): string | null {
  const beside = npmCliUnder(path.dirname(nodePath)).find((file) => fs.existsSync(file));
  if (beside) return beside;
  const command = findOnPath('npm', { env });
  if (!command) return null;
  let real = command;
  try {
    real = fs.realpathSync(command); // on Unix `npm` is a link to npm-cli.js itself
  } catch {
    // keep the path as found
  }
  if (path.basename(real) === 'npm-cli.js') return real;
  return npmCliUnder(path.dirname(real)).find((file) => fs.existsSync(file)) ?? null;
}

export const runNpm: NpmRunner = (args, cwd) =>
  new Promise((resolve, reject) => {
    const cli = npmCli();
    if (!cli) {
      reject(new Error('npm was not found beside Node on this machine. Install Node.js, then try again.'));
      return;
    }
    // npm and the package's install scripts need the machine's environment, not Mimi's secrets.
    const env = Object.fromEntries(Object.entries(process.env).filter(([name]) => !/^MIMI_|(_|^)(TOKEN|SECRET|PASSWORD|API_KEY)(_|$)/i.test(name)));
    // Install scripts call `node`; the Node the Windows app ships is not on PATH.
    const pathName = Object.keys(env).find((name) => name.toUpperCase() === 'PATH') ?? 'PATH';
    env[pathName] = [env[pathName], path.dirname(process.execPath)].filter(Boolean).join(path.delimiter);
    const child = spawn(process.execPath, [cli, ...args], {
      cwd,
      // The packages' install scripts are a third party's command lines.
      env: { ...userCommandEnv(env), ...(process.versions.electron ? { ELECTRON_RUN_AS_NODE: '1' } : {}) },
      stdio: ['ignore', 'pipe', 'pipe'],
      windowsHide: true,
      timeout: INSTALL_TIMEOUT_MS,
    });
    let tail = '';
    const keep = (chunk: Buffer) => {
      tail = (tail + chunk.toString('utf8')).slice(-LOG_TAIL);
    };
    child.stdout.on('data', keep);
    child.stderr.on('data', keep);
    child.on('error', reject);
    child.on('close', (code) => (code === 0 ? resolve() : reject(new Error(`npm failed (${code ?? 'timed out'}): ${tail.trim()}`))));
  });

/**
 * Runtimes Mimi installs for the user, at the version the adapter pins. Nothing is downloaded
 * unless the user asks: installing runs a third party's package on this machine.
 * Layout: `<dir>/<adapter>/<version>/node_modules/…` and `<dir>/<adapter>/current.json`.
 */
export class ManagedRuntimes {
  readonly dir: string;
  private readonly npm: NpmRunner;
  private readonly busy = new Map<string, Promise<unknown>>();

  constructor(dir: string, npm: NpmRunner = runNpm) {
    this.dir = dir;
    this.npm = npm;
  }

  installedVersion(adapter: RuntimeAdapter): string | null {
    return managedInstall(adapter, this.dir)?.version ?? null;
  }

  isBusy(adapter: RuntimeAdapter): boolean {
    return this.busy.has(adapter.id);
  }

  private exclusive<T>(adapter: RuntimeAdapter, work: () => Promise<T>): Promise<T> {
    if (this.busy.has(adapter.id)) return Promise.reject(new Error(`${adapter.name} is already being installed or removed.`));
    const run = work().finally(() => this.busy.delete(adapter.id));
    this.busy.set(adapter.id, run);
    return run;
  }

  /**
   * Installs the pinned version (also how an update happens). The new version is built beside
   * the old one and switched to only once it is complete, so a failed update changes nothing.
   */
  install(adapter: RuntimeAdapter): Promise<string> {
    const managed = adapter.managed;
    if (!managed) return Promise.reject(new Error(`${adapter.name} cannot be installed by Mimi. ${adapter.installHint}`));
    return this.exclusive(adapter, async () => {
      const home = path.join(this.dir, adapter.id);
      const target = path.join(home, managed.version);
      if (installEntry(adapter, target) === null) {
        const staging = path.join(home, `.staging-${managed.version}`);
        fs.rmSync(staging, { recursive: true, force: true });
        fs.mkdirSync(staging, { recursive: true });
        fs.writeFileSync(path.join(staging, 'package.json'), `${JSON.stringify({ name: `mimi-runtime-${adapter.id}`, private: true })}\n`);
        try {
          await this.npm(['install', `${managed.pkg}@${managed.version}`, '--save-exact', '--no-audit', '--no-fund', '--loglevel=error'], staging);
          if (!installEntry(adapter, staging)) {
            const lacking = adapter.library ? `its "claude" program for ${process.platform}-${process.arch}` : `a "${adapter.bin}" command`;
            throw new Error(`${managed.pkg}@${managed.version} installed without ${lacking}.`);
          }
          fs.rmSync(target, { recursive: true, force: true });
          fs.renameSync(staging, target);
        } finally {
          fs.rmSync(staging, { recursive: true, force: true });
        }
      }
      fs.writeFileSync(path.join(home, 'current.json'), `${JSON.stringify({ version: managed.version })}\n`);
      // Older versions go; one that is still running keeps its files until the next update.
      for (const entry of fs.readdirSync(home, { withFileTypes: true })) {
        if (!entry.isDirectory() || entry.name === managed.version) continue;
        try {
          fs.rmSync(path.join(home, entry.name), { recursive: true, force: true });
        } catch {
          // in use (Windows): left behind
        }
      }
      return managed.version;
    });
  }

  /** Removes what Mimi installed; a copy the user installed themselves is not touched. */
  uninstall(adapter: RuntimeAdapter): Promise<void> {
    return this.exclusive(adapter, async () => {
      fs.rmSync(path.join(this.dir, adapter.id), { recursive: true, force: true, maxRetries: 3 });
    });
  }
}
