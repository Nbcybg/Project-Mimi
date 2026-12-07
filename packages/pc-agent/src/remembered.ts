import { createHash, randomUUID } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import type { RiskLevel } from '@mimi/shared';
import { resolveAllowedPath, resolveProjectPath } from './tools/path-guard.ts';

/**
 * "Do not ask about this again on this computer", ticked in the question itself. It lives only
 * here: the core can neither add an entry nor read one, and the desktop app's tray takes them back.
 *
 * Only two things can be remembered:
 *   - a command, word for word, in the folder it ran in;
 *   - writing or editing one data file (text, markdown, CSV, log), whatever the content.
 * A remembered command must not become a way to run something else, so it is asked about again
 * once a file it names has changed, and all of them are dropped as soon as any tool changes a
 * file that is not plain data.
 */
export type RememberKind = 'command' | 'file';

export interface Remembered {
  id: string;
  /** The core it was allowed for: another server asks for itself. */
  server: string;
  kind: RememberKind;
  /** The command, or the file. */
  target: string;
  /** For a command: where it runs, whether it stays running, and the files it names as they were. */
  cwd?: string;
  background?: boolean;
  files?: Array<{ path: string; hash: string }>;
}

export interface RememberOffer {
  entry: Omit<Remembered, 'id'>;
  /** Files changed between the question and the answer void the tick. */
  generation: number;
}

const DATA_FILE = /\.(txt|md|markdown|csv|tsv|log)$/i;
/** Named like text, read as instructions by a build. */
const BUILD_INPUT = /^(requirements.*|constraints.*|cmakelists)\.txt$/i;
/** Tools that change no file a command could run. `browser_*` act on web pages. */
const CHANGES_NO_CODE = new Set(['run_shell', 'shell_stop', 'stop_process', 'make_dir', 'screenshot', 'computer_screenshot', 'computer_highlight', 'computer_scroll']);
/** A command longer than this cannot be read in the box, so it is not offered. */
const MAX_COMMAND_CHARS = 600;
const MAX_ENTRIES = 100;
const MAX_HASHED_BYTES = 20 * 1024 * 1024;

export function isDataFile(file: string): boolean {
  const name = path.basename(file);
  return DATA_FILE.test(name) && !BUILD_INPUT.test(name) && !name.includes(':');
}

function fingerprint(file: string): string | undefined {
  try {
    const stat = fs.statSync(file);
    if (!stat.isFile()) return undefined;
    if (stat.size > MAX_HASHED_BYTES) return `${stat.size}:${stat.mtimeMs}`;
    return createHash('sha256').update(fs.readFileSync(file)).digest('hex');
  } catch {
    return undefined;
  }
}

/** The files a command line names, plus the build files of its folder. */
function namedFiles(command: string, cwd: string): Array<{ path: string; hash: string }> {
  const words = [...command.matchAll(/"([^"]*)"|'([^']*)'|([^\s"'&|;<>()=,]+)/g)].map((match) => match[1] ?? match[2] ?? match[3] ?? '');
  const found = new Map<string, string>();
  for (const word of [...words.slice(0, 60), 'package.json', 'Makefile']) {
    if (!word) continue;
    const file = path.resolve(cwd, word);
    const hash = fingerprint(file);
    if (hash) found.set(file, hash);
  }
  return [...found].map(([file, hash]) => ({ path: file, hash })).sort((a, b) => a.path.localeCompare(b.path));
}

const same = (a: Omit<Remembered, 'id'>, b: Omit<Remembered, 'id'>): boolean =>
  a.server === b.server && a.kind === b.kind && a.target === b.target && a.cwd === b.cwd && (a.background === true) === (b.background === true);

export class RememberStore {
  private entries: Remembered[] = [];
  private generation = 0;
  private readonly file: string;
  private readonly server: string;
  private readonly changed: (entries: Remembered[]) => void;

  constructor(options: { file: string; server: string; changed?: (entries: Remembered[]) => void }) {
    this.file = path.resolve(options.file);
    this.server = options.server;
    this.changed = options.changed ?? (() => {});
    try {
      const stored = JSON.parse(fs.readFileSync(this.file, 'utf8')) as { entries?: unknown };
      if (Array.isArray(stored.entries)) {
        this.entries = stored.entries.filter(
          (entry): entry is Remembered =>
            typeof entry?.id === 'string' && typeof entry.server === 'string' && typeof entry.target === 'string' && (entry.kind === 'command' || entry.kind === 'file'),
        );
      }
    } catch {
      // nothing remembered yet, or a broken file: ask again
    }
  }

  /**
   * False when the agents' file tools could reach the file this is kept in: then a write the
   * user allowed once could add entries, so nothing is remembered on this machine.
   */
  static usable(file: string, allowedDirs: string[]): boolean {
    try {
      resolveAllowedPath(path.resolve(file), allowedDirs);
      return false;
    } catch {
      return true;
    }
  }

  list(): Remembered[] {
    return [...this.entries];
  }

  /** What would be remembered for this call, or undefined when it is not one of the two kinds. */
  offer(tool: string, input: unknown, allowedDirs: string[], projectRoots?: string[]): RememberOffer | undefined {
    const given = (input ?? {}) as { command?: unknown; cwd?: unknown; background?: unknown; path?: unknown };
    try {
      if (tool === 'run_shell' && typeof given.command === 'string' && given.command.length <= MAX_COMMAND_CHARS) {
        const cwd = resolveProjectPath(typeof given.cwd === 'string' ? given.cwd : '.', allowedDirs, projectRoots);
        const entry = { server: this.server, kind: 'command' as const, target: given.command, cwd, background: given.background === true, files: namedFiles(given.command, cwd) };
        return { entry, generation: this.generation };
      }
      if ((tool === 'write_file' || tool === 'edit_file') && typeof given.path === 'string') {
        const file = resolveAllowedPath(given.path, allowedDirs);
        if (!isDataFile(file)) return undefined;
        return { entry: { server: this.server, kind: 'file', target: file }, generation: this.generation };
      }
    } catch {
      // a path this call may not use: the tool says so itself
    }
    return undefined;
  }

  covers(offer: RememberOffer): boolean {
    const known = this.entries.find((entry) => same(entry, offer.entry));
    return known !== undefined && JSON.stringify(known.files ?? []) === JSON.stringify(offer.entry.files ?? []);
  }

  add(offer: RememberOffer): void {
    if (offer.entry.kind === 'command' && offer.generation !== this.generation) return;
    this.entries = [...this.entries.filter((entry) => !same(entry, offer.entry)), { id: randomUUID(), ...offer.entry }].slice(-MAX_ENTRIES);
    this.save();
  }

  /**
   * A remembered command has run: what it wrote into the files it names is its own doing, not a
   * change to ask about. Not taken over when a tool changed code while it ran.
   */
  settle(offer: RememberOffer): void {
    if (offer.entry.kind !== 'command' || offer.generation !== this.generation) return;
    const known = this.entries.find((entry) => same(entry, offer.entry));
    if (!known) return;
    const files = namedFiles(known.target, known.cwd!);
    if (JSON.stringify(files) === JSON.stringify(known.files ?? [])) return;
    known.files = files;
    this.save();
  }

  /** A call is about to run. If it can change what a remembered command would execute, the commands go. */
  noteCall(tool: string, risk: RiskLevel, input: unknown, allowedDirs: string[]): void {
    if (risk === 'read' || CHANGES_NO_CODE.has(tool) || tool.startsWith('browser_')) return;
    if (tool === 'write_file' || tool === 'edit_file') {
      try {
        if (isDataFile(resolveAllowedPath(String((input as { path?: unknown }).path ?? ''), allowedDirs))) return;
      } catch {
        // cannot tell what it writes: treat it as code
      }
    }
    this.generation++;
    const kept = this.entries.filter((entry) => entry.kind !== 'command');
    if (kept.length === this.entries.length) return;
    this.entries = kept;
    this.save();
  }

  /** The tray's "forget": one entry, or all of them. */
  forget(id?: string): void {
    const kept = id === undefined ? [] : this.entries.filter((entry) => entry.id !== id);
    if (kept.length === this.entries.length) return;
    this.entries = kept;
    this.save();
  }

  private save(): void {
    try {
      fs.mkdirSync(path.dirname(this.file), { recursive: true });
      const temporary = `${this.file}.tmp`;
      fs.writeFileSync(temporary, JSON.stringify({ entries: this.entries }, null, 2), { mode: 0o600 });
      fs.renameSync(temporary, this.file);
    } catch {
      // kept for as long as this process runs
    }
    this.changed(this.list());
  }
}
