/**
 * What each turn of a coding session changed, and taking it back (design: founder/undo-design.md).
 *
 * The PC agent calls {@link TurnUndo.before} ahead of a tool that changes things and `after` when it is
 * done. Only the desktop app asks for {@link TurnUndo.undo}, over the agent's stdin: no tool and no
 * message from the core reaches it. The rule throughout: when in doubt about a file, leave it alone.
 */
import { randomBytes } from 'node:crypto';
import fs from 'node:fs/promises';
import path from 'node:path';
import { resolveAllowedPath } from '../tools/path-guard.ts';
import { countLines, diffText, findGit, type LineCounts } from './git.ts';
import {
  ABSENT,
  cacheFile,
  DEFAULT_LIMITS,
  fileKey,
  type FileState,
  type FolderSnapshot,
  isIgnored,
  isInside,
  isOffLimits,
  LASTING,
  type Limits,
  readState,
  Refused,
  sameState,
  snapshotFolder,
  throughLink,
} from './snapshot.ts';
import { readJson, Store, writeAtomic } from './store.ts';

/** Tools that say which files they write, so only those are kept. */
const FILE_TOOLS = new Set(['write_file', 'edit_file', 'apply_patch']);
/** Changing tools that touch no file's content. */
const NO_FILE_TOOLS = new Set(['shell_stop', 'make_dir']);
const TURN_ID = /^[A-Za-z0-9_-]{1,80}$/;
const MAX_DIFF_CHARS = 200_000;
const CLOCK_SLACK_MS = 100;
const CLEAN_EVERY_MS = 10 * 60_000;
const REFUSED_FOR_MS = 5 * 60_000;

export interface Retention {
  maxTurns: number;
  maxStoreBytes: number;
  maxBackups: number;
  /** The newest backup is kept whatever its size. */
  maxBackupBytes: number;
}

const DEFAULT_RETENTION: Retention = { maxTurns: 30, maxStoreBytes: 300 * 1024 * 1024, maxBackups: 20, maxBackupBytes: 300 * 1024 * 1024 };

type Flag = 'outside' | 'overlap';

interface Entry {
  path: string;
  before: FileState;
  after: FileState;
  flags?: Flag[];
  /** Written ahead of a tool that had not finished: what it left is not known. */
  pending?: boolean;
}

interface Undone {
  at: string;
  backupDir: string;
  status: 'undoing' | 'done' | 'redoing';
  /** `was` is what stood there before the undo, `now` what the undo put there. */
  files: Record<string, { path: string; was: FileState; now: FileState }>;
}

interface TurnRecord {
  v: 1;
  turn: string;
  thread: string;
  root: string;
  startedAt: string;
  updatedAt: string;
  files: Record<string, Entry>;
  notes: string[];
  noteDetail?: string;
  /** Commands started and not yet read back: still above zero after a crash, when the list is not complete. */
  open?: number;
  undone?: Undone;
}

export interface StepRequest {
  turn: string;
  thread: string;
  tool: string;
  input: unknown;
  /** The folder the session works in. */
  root: string;
  /** What the tool itself may reach; relative paths start at the first. */
  allowedDirs: string[];
  /** True once the person pressed Stop: nothing more is worth reading. */
  stopped?: () => boolean;
}

export interface Step {
  after(): Promise<void>;
}

export interface TurnFile {
  path: string;
  name: string;
  kind: 'added' | 'modified' | 'deleted' | 'renamed';
  from: string | null;
  added: number | null;
  removed: number | null;
  binary: boolean;
  state: 'ready' | 'changed' | 'done' | 'blocked';
  why: string | null;
}

export interface TurnView {
  turn: string;
  thread: string;
  root: string;
  startedAt: string;
  files: TurnFile[];
  notes: string[];
  noteDetail: string | null;
  undone: { at: string; backupDir: string; interrupted: boolean } | null;
  canUndo: boolean;
  canRedo: boolean;
}

export interface RestoreResult {
  ok: boolean;
  error?: 'gone' | 'busy' | 'disk' | 'locked' | 'damaged' | 'failed';
  done: string[];
  skipped: Array<{ name: string; why: 'changed' | 'blocked' }>;
  locked: string[];
  backupDir: string | null;
}

interface Running {
  turn: string;
  root: string;
  overlapped: boolean;
}

interface Planned {
  key: string;
  path: string;
  name: string;
  from: FileState;
  to: FileState;
}

const overlaps = (a: string, b: string): boolean => isInside(a, b) || isInside(b, a);

const nameOf = (root: string, file: string): string => (isInside(file, root) ? path.relative(root, file) : file).replaceAll('\\', '/');

const listed = (entry: Entry): boolean => entry.pending === true || (entry.flags?.length ?? 0) > 0 || !sameState(entry.before, entry.after);

export class TurnUndo {
  private readonly store: Store;
  private readonly limits: Limits;
  private readonly retention: Retention;
  private readonly git: string | undefined;
  private readonly changed: (turn: string) => void;
  private readonly log: (line: string) => void;
  /** For tests: called after each file a restore has put back. */
  private readonly applied: ((count: number) => void | Promise<void>) | undefined;
  private readonly running = new Set<Running>();
  private readonly counts = new Map<string, LineCounts | null>();
  private queue: Promise<unknown> = Promise.resolve();
  private restoring: Promise<unknown> | undefined;
  private cleanedAt = 0;

  constructor(options: {
    dir: string;
    limits?: Partial<Limits>;
    retention?: Partial<Retention>;
    git?: string | null;
    changed?: (turn: string) => void;
    log?: (line: string) => void;
    applied?: (count: number) => void | Promise<void>;
  }) {
    this.store = new Store(options.dir);
    this.limits = { ...DEFAULT_LIMITS, ...options.limits };
    this.retention = { ...DEFAULT_RETENTION, ...options.retention };
    this.git = options.git === null ? undefined : (options.git ?? findGit());
    this.changed = options.changed ?? (() => {});
    this.log = options.log ?? (() => {});
    this.applied = options.applied;
  }

  /** False when the agents' file tools could reach the store: then they could change what an undo writes. */
  static usable(dir: string, allowedDirs: string[]): boolean {
    const store = path.resolve(dir);
    if (allowedDirs.some((allowed) => overlaps(store, path.resolve(allowed)))) return false;
    try {
      resolveAllowedPath(store, allowedDirs);
      return false;
    } catch {
      return true;
    }
  }

  private readonly refused = new Map<string, { code: Refused['code']; until: number }>();

  /** Deletes everything kept: records, contents and backups. False while a step or a restore is under way. */
  clear(): Promise<boolean> {
    return this.serial(async () => {
      if (this.running.size > 0 || this.restoring) return false;
      for (const name of ['turns', 'blobs', 'cache', 'backups', 'tmp'] as const) await fs.rm(this.store.folder(name), { recursive: true, force: true });
      return true;
    });
  }

  private serial<T>(work: () => Promise<T>): Promise<T> {
    const next = this.queue.then(work);
    this.queue = next.catch(() => {});
    return next;
  }

  private recordFile(turn: string): string {
    return path.join(this.store.folder('turns'), `${turn}.json`);
  }

  private async load(turn: string): Promise<TurnRecord | undefined> {
    if (!TURN_ID.test(turn)) return undefined;
    const record = await readJson<TurnRecord>(this.recordFile(turn));
    return record?.v === 1 && record.turn === turn && typeof record.root === 'string' && record.files ? record : undefined;
  }

  private async save(record: TurnRecord): Promise<void> {
    record.updatedAt = new Date().toISOString();
    await fs.mkdir(this.store.folder('turns'), { recursive: true });
    await writeAtomic(this.recordFile(record.turn), JSON.stringify(record));
  }

  private async records(): Promise<TurnRecord[]> {
    const names = await fs.readdir(this.store.folder('turns')).catch(() => [] as string[]);
    const found: TurnRecord[] = [];
    for (const name of names) {
      const record = name.endsWith('.json') ? await this.load(name.slice(0, -5)) : undefined;
      if (record) found.push(record);
    }
    return found.sort((a, b) => a.updatedAt.localeCompare(b.updatedAt));
  }

  // ---------- keeping ----------

  private paths(request: StepRequest): string[] {
    const input = (request.input ?? {}) as { path?: unknown; patches?: unknown; dry_run?: unknown };
    if (input.dry_run === true) return [];
    const asked =
      request.tool === 'apply_patch' && Array.isArray(input.patches)
        ? input.patches.map((patch) => (patch as { path?: unknown })?.path)
        : [input.path];
    const files = new Map<string, string>();
    for (const value of asked) {
      if (typeof value !== 'string') continue;
      try {
        const file = resolveAllowedPath(value, request.allowedDirs);
        if (!isOffLimits(isInside(file, request.root) ? path.relative(request.root, file) : file)) files.set(fileKey(file), file);
      } catch {
        // outside the allowed folders: the tool refuses it itself
      }
    }
    return [...files.values()];
  }

  /** Keeps what the tool may change. Never throws: a step that cannot be kept is noted and the tool runs anyway. */
  async before(request: StepRequest): Promise<Step | undefined> {
    if (!TURN_ID.test(request.turn) || NO_FILE_TOOLS.has(request.tool)) return undefined;
    while (this.restoring) await this.restoring.catch(() => {});

    const running: Running = { turn: request.turn, root: request.root, overlapped: false };
    let together = false;
    for (const other of this.running) {
      if (!overlaps(other.root, running.root)) continue;
      if (other.turn === running.turn) together = true;
      else other.overlapped = running.overlapped = true;
    }
    this.running.add(running);

    const notes: string[] = [];
    const input = (request.input ?? {}) as { background?: unknown; cwd?: unknown };
    if (request.tool === 'run_shell') {
      if (input.background === true) notes.push('background');
      if (typeof input.cwd === 'string' && !isInside(path.resolve(request.root, input.cwd), request.root)) notes.push('outside-folder');
    }
    if (request.tool === 'git_commit') notes.push('commit');

    try {
      const step = FILE_TOOLS.has(request.tool) ? await this.serial(() => this.beforeFiles(request, together)) : await this.serial(() => this.beforeFolder(request, together));
      return {
        after: async () => {
          try {
            await this.serial(() => step(running, notes));
          } catch (error) {
            await this.serial(async () => {
              await this.note(request, ['not-covered', ...notes], codeOf(error));
              if (FILE_TOOLS.has(request.tool)) return;
              const record = await this.open(request);
              this.closed(record);
              await this.save(record);
            }).catch(() => {});
          } finally {
            this.running.delete(running);
          }
          this.changed(request.turn);
          await this.clean().catch((error: Error) => this.log(`undo cleanup: ${error.message}`));
        },
      };
    } catch (error) {
      this.log(`undo: ${request.tool} is not covered: ${(error as Error).message}`);
      await this.serial(() => this.note(request, ['not-covered', ...notes], codeOf(error))).catch(() => {});
      // The tool still runs, and still counts as running: an undo must not start under it.
      return {
        after: async () => {
          this.running.delete(running);
          this.changed(request.turn);
        },
      };
    }
  }

  private async open(request: StepRequest): Promise<TurnRecord> {
    const now = new Date().toISOString();
    return (
      (await this.load(request.turn)) ?? {
        v: 1,
        turn: request.turn,
        thread: request.thread,
        root: path.resolve(request.root),
        startedAt: now,
        updatedAt: now,
        files: {},
        notes: [],
      }
    );
  }

  private async note(request: StepRequest, notes: string[], detail?: string): Promise<void> {
    const record = await this.open(request);
    record.notes = [...new Set([...record.notes, ...notes])];
    if (detail) record.noteDetail = detail;
    await this.save(record);
  }

  /** Adds what one tool changed to the turn. */
  private merge(record: TurnRecord, key: string, file: string, before: FileState, after: FileState, running: Running, edited: boolean): void {
    const entry = record.files[key];
    // Nothing this tool did: whatever differs from the last step is left to be seen at undo time.
    if (sameState(before, after)) {
      if (entry) delete entry.pending;
      return;
    }
    const flags = new Set<Flag>(entry?.flags ?? []);
    if (edited) flags.add('outside');
    if (running.overlapped) flags.add('overlap');
    record.files[key] = { path: entry?.path ?? file, before: entry?.before ?? before, after, ...(flags.size ? { flags: [...flags] } : {}) };
  }

  private async beforeFiles(request: StepRequest, together: boolean): Promise<(running: Running, notes: string[]) => Promise<void>> {
    if ((await this.store.free()) < this.limits.minFreeBytes) throw new Refused('disk');
    const record = await this.open(request);
    const kept: Array<{ key: string; path: string; state: FileState; edited: boolean }> = [];
    for (const file of this.paths(request)) {
      const key = fileKey(file);
      const { state } = await readState(file, { limits: this.limits, store: this.store });
      const entry = record.files[key];
      kept.push({ key, path: file, state, edited: !together && entry !== undefined && !entry.pending && !sameState(entry.after, state) });
      // On disk before the tool runs, so a crash in the middle still leaves the way back.
      if (!entry) record.files[key] = { path: file, before: state, after: state, pending: true };
    }
    await this.save(record);
    return async (running, notes) => {
      const now = await this.open(request);
      for (const one of kept) {
        const { state } = await readState(one.path, { limits: this.limits, store: this.store });
        const entry = now.files[one.key];
        // The entry written ahead stands for "nothing happened yet".
        if (entry?.pending) delete now.files[one.key];
        this.merge(now, one.key, one.path, entry?.pending ? entry.before : one.state, state, running, one.edited);
      }
      now.notes = [...new Set([...now.notes, ...notes])];
      await this.keep(now);
    };
  }

  /** Saves a record, or drops one that says nothing: it would push a real turn out of the history. */
  private async keep(record: TurnRecord): Promise<void> {
    if (Object.keys(record.files).length === 0 && record.notes.length === 0 && !record.noteDetail && !record.undone && !record.open) {
      await fs.rm(this.recordFile(record.turn), { force: true });
    } else {
      await this.save(record);
    }
  }

  /** A command is over, read back or not. */
  private closed(record: TurnRecord): void {
    if (record.open && record.open > 1) record.open -= 1;
    else delete record.open;
  }

  private async beforeFolder(request: StepRequest, together: boolean): Promise<(running: Running, notes: string[]) => Promise<void>> {
    const root = path.resolve(request.root);
    const record = await this.open(request);
    const known = Object.values(record.files).map((entry) => entry.path);
    const rootKey = fileKey(root);
    const refused = this.refused.get(rootKey);
    if (refused && refused.until > Date.now()) throw new Refused(refused.code);
    let before: FolderSnapshot;
    try {
      before = await snapshotFolder(this.store, this.git, root, known, { ...this.limits, maxMs: this.limits.beforeMs }, request.stopped);
    } catch (error) {
      if (error instanceof Refused && LASTING.has(error.code) && !request.stopped?.()) this.refused.set(rootKey, { code: error.code, until: Date.now() + REFUSED_FOR_MS });
      throw error;
    }
    const edited = new Set<string>();
    if (!together) {
      for (const [key, entry] of Object.entries(record.files)) {
        const seen = before.files.get(key);
        if (seen && !entry.pending && !sameState(entry.after, seen.state)) edited.add(key);
      }
    }
    // Said before the command runs: if the agent dies under it, the list must not look complete.
    record.open = (record.open ?? 0) + 1;
    await this.save(record);
    return async (running, notes) => {
      const after = await snapshotFolder(
        this.store,
        this.git,
        root,
        [...before.files.values()].map((seen) => seen.path),
        this.limits,
      );
      const now = await this.open(request);
      await this.compare(now, before, after, running, edited);
      // Said beside a list, so that the list is not taken for everything.
      const nested = (before.nested || after.nested) && Object.keys(now.files).length > 0 ? ['nested'] : [];
      now.notes = [...new Set([...now.notes, ...notes, ...nested])];
      this.closed(now);
      await this.keep(now);
    };
  }

  private async compare(record: TurnRecord, before: FolderSnapshot, after: FolderSnapshot, running: Running, edited: Set<string>): Promise<void> {
    // Contents that left a path in this step: a new path holding one of them is a move.
    const gone = new Set<string>();
    for (const [key, seen] of before.files) {
      const now = after.files.get(key)?.state ?? ABSENT;
      if (seen.state.kind === 'file' && now.kind === 'absent') gone.add(seen.state.hash);
    }
    const keys = new Set([...before.files.keys(), ...after.files.keys()]);
    for (const key of keys) {
      const old = before.files.get(key);
      const next = after.files.get(key);
      const file = next?.path ?? old!.path;
      // Not in the list after the step: the disk says whether it is still there.
      const state = next?.state ?? (await readState(file, { limits: this.limits, store: this.store })).state;
      let was: FileState = old?.state ?? ABSENT;
      if (!old && next && next.state.kind !== 'absent') {
        const moved = next.state.kind === 'file' && gone.has(next.state.hash);
        if (!moved) {
          // New to the list is not new on disk: an ignore rule may have changed, or it came from elsewhere.
          const hidden = isIgnored(before, key);
          if (hidden && next.mtimeMs < before.startedAt - CLOCK_SLACK_MS) continue;
          if (hidden || (next.birthtimeMs > 0 && next.birthtimeMs < before.startedAt - CLOCK_SLACK_MS)) {
            was = { kind: 'blocked', why: 'existed', size: 0, mtimeMs: 0 };
          }
        }
      }
      this.merge(record, key, file, was, state, running, edited.has(key));
    }
  }

  // ---------- showing ----------

  private async current(file: string): Promise<FileState> {
    return (await readState(file, { limits: this.limits })).state;
  }

  private async blobPath(state: FileState): Promise<string> {
    const tmp = this.store.folder('tmp');
    await fs.mkdir(tmp, { recursive: true });
    const file = path.join(tmp, state.kind === 'file' ? state.hash : 'empty');
    await writeAtomic(file, state.kind === 'file' ? await this.store.get(state.hash) : Buffer.alloc(0));
    return file;
  }

  private async lineCounts(before: FileState, after: FileState): Promise<{ added: number | null; removed: number | null; binary: boolean }> {
    const unknown = { added: null, removed: null, binary: false };
    if (!this.git || before.kind === 'blocked' || after.kind === 'blocked') return unknown;
    const key = `${before.kind === 'file' ? before.hash : ''}:${after.kind === 'file' ? after.hash : ''}`;
    let counted = this.counts.get(key);
    if (counted === undefined) {
      try {
        counted = await countLines(this.git, this.store.folder('tmp'), await this.blobPath(before), await this.blobPath(after));
      } catch {
        return unknown;
      }
      this.counts.set(key, counted);
    }
    return counted ? { ...counted, binary: false } : { added: null, removed: null, binary: true };
  }

  private stateOf(entry: Entry, current: FileState): { state: TurnFile['state']; why: string | null } {
    const blocked = entry.before.kind === 'blocked' ? entry.before : entry.after.kind === 'blocked' ? entry.after : undefined;
    if (blocked) return { state: 'blocked', why: blocked.why };
    if (sameState(current, entry.before)) return { state: 'done', why: null };
    if (sameState(current, entry.after) && !entry.pending && !entry.flags?.length) return { state: 'ready', why: null };
    return { state: 'changed', why: entry.flags?.[0] ?? null };
  }

  private async view(record: TurnRecord): Promise<TurnView> {
    const entries = Object.values(record.files).filter(listed);
    // A file that left one path and turned up unchanged at another is one rename.
    const left = new Map<string, Entry>();
    for (const entry of entries) if (entry.before.kind === 'file' && entry.after.kind === 'absent') left.set(entry.before.hash, entry);
    const moved = new Map<Entry, Entry>();
    for (const entry of entries) {
      if (entry.before.kind !== 'absent' || entry.after.kind !== 'file') continue;
      const from = left.get(entry.after.hash);
      if (!from) continue;
      moved.set(entry, from);
      left.delete(entry.after.hash);
    }
    const sources = new Set(moved.values());
    const rank = { blocked: 3, changed: 2, ready: 1, done: 0 } as const;
    const files: TurnFile[] = [];
    for (const entry of entries) {
      if (sources.has(entry)) continue;
      const from = moved.get(entry);
      let { state, why } = this.stateOf(entry, await this.current(entry.path));
      if (from) {
        const other = this.stateOf(from, await this.current(from.path));
        if (rank[other.state] > rank[state]) ({ state, why } = other);
      }
      const kind = from ? 'renamed' : entry.before.kind === 'absent' ? 'added' : entry.after.kind === 'absent' ? 'deleted' : 'modified';
      const counts = from ? { added: 0, removed: 0, binary: false } : await this.lineCounts(entry.before, entry.after);
      files.push({ path: entry.path, name: nameOf(record.root, entry.path), kind, from: from ? nameOf(record.root, from.path) : null, ...counts, state, why });
    }
    files.sort((a, b) => a.name.localeCompare(b.name));
    const interrupted = record.undone !== undefined && record.undone.status !== 'done';
    const busy = [...this.running].some((run) => overlaps(run.root, record.root));
    return {
      turn: record.turn,
      thread: record.thread,
      root: record.root,
      startedAt: record.startedAt,
      files,
      notes: record.open && ![...this.running].some((run) => run.turn === record.turn) ? [...record.notes, 'unfinished'] : record.notes,
      noteDetail: record.noteDetail ?? null,
      undone: record.undone ? { at: record.undone.at, backupDir: record.undone.backupDir, interrupted } : null,
      canUndo: !busy && (interrupted || files.some((file) => file.state === 'ready' || file.state === 'changed')),
      canRedo: !busy && record.undone !== undefined,
    };
  }

  /** The turns asked for by id, or the latest ones of a thread. */
  async list(query: { turns?: string[]; thread?: string }): Promise<TurnView[]> {
    return this.serial(async () => {
      const found: TurnRecord[] = [];
      if (query.turns) {
        for (const turn of query.turns.slice(0, 50)) {
          const record = await this.load(turn);
          if (record) found.push(record);
        }
      } else if (query.thread) {
        found.push(...(await this.records()).filter((record) => record.thread === query.thread).slice(-20));
      }
      const views: TurnView[] = [];
      for (const record of found) views.push(await this.view(record));
      return views;
    });
  }

  async view1(turn: string): Promise<TurnView | undefined> {
    return (await this.list({ turns: [turn] }))[0];
  }

  /** The change of one file (by its path in the view) as git prints it. */
  async diff(turn: string, file: string): Promise<{ diff: string; truncated: boolean } | undefined> {
    return this.serial(async () => {
      const entry = (await this.load(turn))?.files[fileKey(file)];
      if (!entry || !this.git || entry.before.kind === 'blocked' || entry.after.kind === 'blocked') return undefined;
      const text = await diffText(this.git, this.store.folder('tmp'), await this.blobPath(entry.before), await this.blobPath(entry.after));
      return { diff: text.slice(0, MAX_DIFF_CHARS), truncated: text.length > MAX_DIFF_CHARS };
    });
  }

  // ---------- taking back ----------

  /** Puts the turn's files back as they were before it. `force` names files to overwrite although they changed since. */
  undo(turn: string, options: { allowedDirs: string[]; force?: string[] }): Promise<RestoreResult> {
    return this.restore('undo', turn, options);
  }

  /** Takes an undo back. */
  redo(turn: string, options: { allowedDirs: string[]; force?: string[] }): Promise<RestoreResult> {
    return this.restore('redo', turn, options);
  }

  private restore(kind: 'undo' | 'redo', turn: string, options: { allowedDirs: string[]; force?: string[] }): Promise<RestoreResult> {
    const work = this.serial(async () => {
      try {
        return await this.restoreNow(kind, turn, options);
      } finally {
        await this.trimBackups().catch((error: Error) => this.log(`undo cleanup: ${error.message}`));
      }
    }).catch((error: Error): RestoreResult => {
      this.log(`undo: ${error.message}`);
      return failed((error as NodeJS.ErrnoException).code === 'ENOSPC' ? 'disk' : 'failed');
    });
    // Tools that change things wait until this is over.
    this.restoring = work;
    void work.finally(() => {
      if (this.restoring === work) this.restoring = undefined;
    });
    return work;
  }

  /** Whether a path kept in a record may be written now. */
  private async mayWrite(record: TurnRecord, file: string, allowedDirs: string[]): Promise<boolean> {
    if (!path.isAbsolute(file) || isOffLimits(isInside(file, record.root) ? path.relative(record.root, file) : file)) return false;
    if (isInside(file, this.store.dir) || (await throughLink(file))) return false;
    try {
      return fileKey(resolveAllowedPath(file, allowedDirs)) === fileKey(path.resolve(file));
    } catch {
      return false;
    }
  }

  private async restoreNow(kind: 'undo' | 'redo', turn: string, options: { allowedDirs: string[]; force?: string[] }): Promise<RestoreResult> {
    const record = await this.load(turn);
    if (!record || (kind === 'redo' && !record.undone)) return failed('gone');
    if ([...this.running].some((run) => overlaps(run.root, record.root))) return failed('busy');
    if ((await this.store.free()) < this.limits.minFreeBytes) return failed('disk');

    const force = new Set((options.force ?? []).map(fileKey));
    const earlier = record.undone;
    const interrupted = earlier !== undefined && earlier.status !== 'done';
    const candidates =
      kind === 'undo'
        ? Object.entries(record.files)
            .filter(([, entry]) => listed(entry))
            .map(([key, entry]) => ({ key, path: entry.path, to: entry.before, expected: entry.after, unsure: entry.pending === true || (entry.flags?.length ?? 0) > 0, blocked: entry.before.kind === 'blocked' || entry.after.kind === 'blocked' }))
        : Object.entries(earlier!.files).map(([key, file]) => ({ key, path: file.path, to: file.was, expected: file.now, unsure: false, blocked: file.was.kind === 'blocked' }));

    const plan: Planned[] = [];
    const skipped: RestoreResult['skipped'] = [];
    for (const one of candidates) {
      const name = nameOf(record.root, one.path);
      if (one.blocked || !(await this.mayWrite(record, one.path, options.allowedDirs))) {
        skipped.push({ name, why: 'blocked' });
        continue;
      }
      const current = await this.current(one.path);
      if (sameState(current, one.to)) continue;
      if (current.kind === 'blocked') {
        if (current.why === 'unreadable') return failed('locked', [name]);
        skipped.push({ name, why: 'blocked' });
        continue;
      }
      // Where an interrupted restore has not got to yet, the file still is what that restore found.
      const half = interrupted && kind === 'undo' ? earlier!.files[one.key]?.was : undefined;
      const asExpected = half ? sameState(current, half) : sameState(current, one.expected) && !one.unsure;
      if (!asExpected && !force.has(one.key)) {
        skipped.push({ name, why: 'changed' });
        continue;
      }
      plan.push({ key: one.key, path: one.path, name, from: current, to: one.to });
    }
    const result: RestoreResult = { ok: true, done: [], skipped, locked: [], backupDir: null };
    if (plan.length === 0) {
      if (interrupted) {
        // Every file is where the interrupted restore was taking it: close the journal.
        if (kind === 'redo') delete record.undone;
        else earlier!.status = 'done';
        await this.save(record);
        this.changed(turn);
      }
      return result;
    }

    // Everything is checked before anything is touched.
    const locked: string[] = [];
    for (const one of plan) {
      if (one.from.kind !== 'file') continue;
      try {
        await (await fs.open(one.path, 'r+')).close();
      } catch {
        locked.push(one.name);
      }
    }
    if (locked.length > 0) return failed('locked', locked);
    try {
      for (const one of plan) if (one.to.kind === 'file') await this.store.get(one.to.hash);
    } catch {
      return failed('damaged');
    }

    const backupDir = path.join(this.store.folder('backups'), `${new Date().toISOString().replace(/[:.]/g, '-')}-${randomBytes(2).toString('hex')}`);
    for (const one of plan) {
      if (one.from.kind !== 'file') continue;
      const bytes = await fs.readFile(one.path);
      if ((await this.store.put(bytes)) !== one.from.hash) return failed('locked', [one.name]);
      const copy = path.join(backupDir, isInside(one.path, record.root) ? path.relative(record.root, one.path) : path.join('_outside', one.path.replace(/^[\\/]+/, '').replaceAll(':', '')));
      await fs.mkdir(path.dirname(copy), { recursive: true });
      await fs.writeFile(copy, bytes);
    }
    await fs.mkdir(backupDir, { recursive: true });

    const previous = earlier ? structuredClone(earlier) : undefined;
    const files = earlier ? { ...earlier.files } : {};
    if (kind === 'undo') {
      for (const one of plan) {
        const kept = interrupted ? files[one.key] : undefined;
        files[one.key] = { path: one.path, was: kept?.was ?? one.from, now: one.to };
      }
      record.undone = { at: new Date().toISOString(), backupDir, status: 'undoing', files };
    } else {
      record.undone = { ...earlier!, backupDir, status: 'redoing' };
    }
    await this.save(record);

    const done: Planned[] = [];
    // Removals first: a folder may have to make way for a file.
    const order = [...plan].sort((a, b) => Number(a.to.kind !== 'absent') - Number(b.to.kind !== 'absent'));
    try {
      for (const one of order) {
        if (!(await this.put(one.path, one.to, one.from))) {
          // Saved by someone since it was checked: it stays, and the journal must not claim it.
          skipped.push({ name: one.name, why: 'changed' });
          if (kind === 'undo') {
            const kept = interrupted ? previous?.files[one.key] : undefined;
            if (kept) files[one.key] = kept;
            else delete files[one.key];
          }
          continue;
        }
        done.push(one);
        await this.applied?.(done.length);
      }
    } catch (error) {
      this.log(`undo: ${(error as Error).message}`);
      const failedAt = order.find((one) => !done.includes(one) && !skipped.some((left) => left.name === one.name))?.name ?? '';
      const stuck: string[] = [];
      for (const one of [...done].reverse()) {
        try {
          // False means something newer stands there than what was just written: it stays.
          await this.put(one.path, one.from, one.to);
        } catch (again) {
          this.log(`undo: ${one.name} could not be put back: ${(again as Error).message}`);
          stuck.push(one.name);
        }
      }
      if (stuck.length > 0) {
        // Some files are changed: the journal stays as interrupted, so the app says so and can finish or go back.
        await this.save(record);
        this.changed(turn);
        return { ...failed('failed', stuck), backupDir };
      }
      if (previous) record.undone = previous;
      else delete record.undone;
      await this.save(record);
      return { ...failed((error as NodeJS.ErrnoException).code === 'ENOSPC' ? 'disk' : 'locked', [failedAt]), backupDir };
    }

    if (kind === 'undo') {
      record.undone!.status = 'done';
      if (Object.keys(files).length === 0) delete record.undone;
    } else {
      const back = new Set(done.map((one) => one.key));
      const rest = Object.fromEntries(Object.entries(earlier!.files).filter(([key, file]) => !back.has(key) && skipped.some((one) => one.name === nameOf(record.root, file.path))));
      if (Object.keys(rest).length > 0) record.undone = { ...record.undone!, status: 'done', files: rest };
      else delete record.undone;
    }
    await this.save(record);
    this.changed(turn);
    const written = new Set(done);
    return { ...result, done: plan.filter((one) => written.has(one)).map((one) => one.name), backupDir };
  }

  /** Writes `state` only while the file still is `expected`; false when it is not, and nothing was touched. */
  private async put(file: string, state: FileState, expected: FileState): Promise<boolean> {
    const still = async () => sameState(await this.current(file), expected);
    if (state.kind === 'absent') {
      if (!(await still())) return false;
      await fs.rm(file, { force: true });
      return true;
    }
    if (state.kind !== 'file') return false;
    const bytes = await this.store.get(state.hash);
    await fs.mkdir(path.dirname(file), { recursive: true });
    const stat = await fs.lstat(file).catch(() => undefined);
    // An empty folder left where the file belongs; one with anything in it stops the restore.
    if (stat?.isDirectory()) await removeEmpty(file);
    return writeAtomic(file, bytes, stat?.isFile() ? stat.mode : undefined, still);
  }

  // ---------- keeping the store small ----------

  private async clean(): Promise<void> {
    if (this.running.size > 0 || Date.now() - this.cleanedAt < CLEAN_EVERY_MS) return;
    this.cleanedAt = Date.now();
    await this.cleanNow();
  }

  /** Drops the oldest turns and backups over the limits, and contents nothing refers to. */
  async cleanNow(graceMs = CLEAN_EVERY_MS): Promise<void> {
    await this.serial(async () => {
      // A step under way has contents no record names yet. It is counted before it queues, so this sees it.
      if (this.running.size > 0) return;
      let records = await this.records();
      const droppable = () => records.slice(0, -1).find((record) => record.undone === undefined || record.undone.status === 'done');
      const drop = async (record: TurnRecord) => {
        await fs.rm(this.recordFile(record.turn), { force: true });
        records = records.filter((one) => one !== record);
      };
      while (records.length > this.retention.maxTurns && droppable()) await drop(droppable()!);

      const cacheDir = this.store.folder('cache');
      const caches: Array<{ file: string; mtimeMs: number; hashes: string[] }> = [];
      for (const name of await fs.readdir(cacheDir).catch(() => [] as string[])) {
        const file = path.join(cacheDir, name);
        const entries = await readJson<Record<string, { hash: string }>>(file);
        caches.push({ file, mtimeMs: (await fs.stat(file)).mtimeMs, hashes: Object.values(entries ?? {}).map((entry) => entry.hash) });
      }
      caches.sort((a, b) => a.mtimeMs - b.mtimeMs);

      const blobs = await this.store.blobs();
      const referenced = (): Set<string> => {
        const hashes = new Set<string>(caches.flatMap((cache) => cache.hashes));
        const add = (state: FileState) => state.kind === 'file' && hashes.add(state.hash);
        for (const record of records) {
          for (const entry of Object.values(record.files)) {
            add(entry.before);
            add(entry.after);
          }
          for (const file of Object.values(record.undone?.files ?? {})) {
            add(file.was);
            add(file.now);
          }
        }
        return hashes;
      };
      const size = (hashes: Set<string>) => blobs.reduce((sum, blob) => sum + (hashes.has(blob.hash) ? blob.size : 0), 0);
      while (size(referenced()) > this.retention.maxStoreBytes) {
        // What only saves time goes first, then the oldest turns.
        const cache = caches.shift();
        if (cache) await fs.rm(cache.file, { force: true });
        else if (droppable()) await drop(droppable()!);
        else break;
      }
      const keep = referenced();
      for (const blob of blobs) if (!keep.has(blob.hash) && Date.now() - blob.mtimeMs >= graceMs) await fs.rm(blob.file, { force: true });
      await fs.rm(this.store.folder('tmp'), { recursive: true, force: true });

      await this.trimBackups();
    });
  }

  /** Oldest first out, over the count or the total size; the newest always stays. */
  private async trimBackups(): Promise<void> {
    const dir = this.store.folder('backups');
    const names = (await fs.readdir(dir).catch(() => [] as string[])).sort().reverse();
    let total = 0;
    for (const [index, name] of names.entries()) {
      const folder = path.join(dir, name);
      for (const entry of await fs.readdir(folder, { recursive: true, withFileTypes: true }).catch(() => [])) {
        if (entry.isFile()) total += (await fs.stat(path.join(entry.parentPath, entry.name)).catch(() => undefined))?.size ?? 0;
      }
      if (index > 0 && (index >= this.retention.maxBackups || total > this.retention.maxBackupBytes)) await fs.rm(folder, { recursive: true, force: true });
    }
  }

  /** Forgets what was hashed for a folder (tests). */
  async forgetCache(root: string): Promise<void> {
    await fs.rm(cacheFile(this.store, path.resolve(root)), { force: true });
  }
}

const codeOf = (error: unknown): string => (error instanceof Refused ? error.code : 'failed');

const failed = (error: NonNullable<RestoreResult['error']>, locked: string[] = []): RestoreResult => ({ ok: false, error, done: [], skipped: [], locked, backupDir: null });

async function removeEmpty(dir: string): Promise<void> {
  for (const name of await fs.readdir(dir)) await removeEmpty(path.join(dir, name));
  await fs.rmdir(dir);
}
