/**
 * What is on disk right now: one file's state, or every counting file of a folder. Whether a file is
 * there is always read from the disk itself, never taken from a list.
 */
import type { Stats } from 'node:fs';
import fs from 'node:fs/promises';
import path from 'node:path';
import { listFolder } from './git.ts';
import { readJson, sha256, Store, writeAtomic } from './store.ts';

export type FileState =
  | { kind: 'absent' }
  | { kind: 'file'; hash: string; size: number }
  /** Never read, written or removed by the undo. */
  | { kind: 'blocked'; why: 'big' | 'link' | 'unreadable' | 'existed'; size: number; mtimeMs: number };

export interface Limits {
  maxFiles: number;
  maxTotalBytes: number;
  maxFileBytes: number;
  maxMs: number;
  /** The reading ahead of a command, which the person waits through. What it read is kept for the next one. */
  beforeMs: number;
  /** Free disk that must be left over. */
  minFreeBytes: number;
}

export const DEFAULT_LIMITS: Limits = {
  maxFiles: 20_000,
  maxTotalBytes: 200 * 1024 * 1024,
  maxFileBytes: 10 * 1024 * 1024,
  maxMs: 30_000,
  beforeMs: 8_000,
  minFreeBytes: 500 * 1024 * 1024,
};

/** Why a folder could not be kept; a code the app puts in words. */
export class Refused extends Error {
  readonly code: 'no-git' | 'git' | 'too-many' | 'too-big' | 'slow' | 'disk';
  constructor(code: Refused['code']) {
    super(code);
    this.code = code;
  }
}

export const ABSENT: FileState = { kind: 'absent' };

export function sameState(a: FileState, b: FileState): boolean {
  if (a.kind === 'absent' || b.kind === 'absent') return a.kind === b.kind;
  if (a.kind === 'file' && b.kind === 'file') return a.hash === b.hash;
  if (a.kind === 'blocked' && b.kind === 'blocked') return a.why === b.why && a.size === b.size && a.mtimeMs === b.mtimeMs;
  return false;
}

/**
 * Windows names one file whatever the case, and so does a Mac disk as it is set up from the factory. Taken as two files there,
 * an undo of case.txt -> CASE.txt removed the one and then did not write the other back.
 */
export const fileKey = (file: string): string => (process.platform === 'win32' || process.platform === 'darwin' ? file.toLowerCase() : file);

export function isInside(file: string, dir: string): boolean {
  const relative = path.relative(fileKey(dir), fileKey(file));
  return relative === '' || (relative !== '..' && !relative.startsWith(`..${path.sep}`) && !path.isAbsolute(relative));
}

/** Never kept and never written: git's own folder and Mimi's. */
export const isOffLimits = (file: string): boolean => file.split(/[\\/]/).some((part) => /^(\.git|\.mimi-.*)$/i.test(part));

/** True when a folder on the way is a link or junction, so writing here would land somewhere else. */
export async function throughLink(file: string, seen: Map<string, boolean> = new Map()): Promise<boolean> {
  const dir = path.dirname(file);
  let answer = seen.get(dir);
  if (answer === undefined) {
    answer = false;
    for (let at = dir; path.dirname(at) !== at; at = path.dirname(at)) {
      const stat = await fs.lstat(at).catch(() => undefined);
      if (stat?.isSymbolicLink()) {
        answer = true;
        break;
      }
    }
    seen.set(dir, answer);
  }
  return answer;
}

interface Cached {
  size: number;
  mtimeMs: number;
  ctimeMs: number;
  ino: number;
  seenAt: number;
  hash: string;
}

/** A file written this close to the moment it was hashed is hashed again: the clock may not have moved. */
const RACY_MS = 3_000;

export interface Seen {
  state: FileState;
  birthtimeMs: number;
  mtimeMs: number;
}

export interface ReadOptions {
  limits: Limits;
  /** Keeps a copy of the content. */
  store?: Store;
  cache?: Map<string, Cached>;
  links?: Map<string, boolean>;
}

/** One file as it is now. */
export async function readState(file: string, options: ReadOptions): Promise<Seen> {
  const none: Seen = { state: ABSENT, birthtimeMs: 0, mtimeMs: 0 };
  let stat: Stats;
  try {
    stat = await fs.lstat(file);
  } catch (error) {
    const code = (error as NodeJS.ErrnoException).code;
    if (code === 'ENOENT' || code === 'ENOTDIR') return none;
    return { state: { kind: 'blocked', why: 'unreadable', size: 0, mtimeMs: 0 }, birthtimeMs: 0, mtimeMs: 0 };
  }
  // A folder where a file would be is, for the file, not there.
  if (stat.isDirectory()) return none;
  const seen = (state: FileState): Seen => ({ state, birthtimeMs: stat.birthtimeMs, mtimeMs: stat.mtimeMs });
  const blocked = (why: 'big' | 'link' | 'unreadable'): Seen => seen({ kind: 'blocked', why, size: stat.size, mtimeMs: stat.mtimeMs });
  if (!stat.isFile() || (await throughLink(file, options.links))) return blocked('link');
  if (stat.size > options.limits.maxFileBytes) return blocked('big');

  const key = fileKey(file);
  const cached = options.cache?.get(key);
  if (
    cached &&
    cached.size === stat.size &&
    cached.mtimeMs === stat.mtimeMs &&
    cached.ctimeMs === stat.ctimeMs &&
    cached.ino === stat.ino &&
    cached.mtimeMs + RACY_MS < cached.seenAt &&
    (!options.store || (await options.store.has(cached.hash)))
  ) {
    return seen({ kind: 'file', hash: cached.hash, size: stat.size });
  }
  const readAt = Date.now();
  let bytes: Buffer;
  try {
    bytes = await fs.readFile(file);
  } catch {
    return blocked('unreadable');
  }
  const hash = options.store ? await options.store.put(bytes) : sha256(bytes);
  options.cache?.set(key, { size: stat.size, mtimeMs: stat.mtimeMs, ctimeMs: stat.ctimeMs, ino: stat.ino, seenAt: readAt, hash });
  return seen({ kind: 'file', hash, size: bytes.length });
}

export interface FolderSnapshot {
  files: Map<string, Seen & { path: string }>;
  /** Keys of ignored files, and of ignored folders ending with the separator. */
  ignored: string[];
  startedAt: number;
  /** A repository inside the folder: what is in it is not kept. */
  nested: boolean;
}

const READ_TOGETHER = 16;
/** Refusals that will be the same a moment later: not worth reading the whole folder again to find out. */
export const LASTING: ReadonlySet<Refused['code']> = new Set(['too-big', 'too-many']);

export const cacheFile = (store: Store, root: string): string => path.join(store.folder('cache'), `${sha256(Buffer.from(fileKey(root)))}.json`);

/**
 * Every counting file of `root` with its content kept. `also` are paths that must be looked at even if the
 * list no longer names them.
 */
export async function snapshotFolder(store: Store, git: string | undefined, root: string, also: Iterable<string>, limits: Limits, stopped: () => boolean = () => false): Promise<FolderSnapshot> {
  const startedAt = Date.now();
  const until = startedAt + limits.maxMs;
  if (!git) throw new Refused('no-git');
  if ((await store.free()) < limits.minFreeBytes) throw new Refused('disk');
  let listing;
  try {
    listing = await listFolder(git, store.dir, root, limits.maxMs);
  } catch {
    throw new Refused(Date.now() >= until ? 'slow' : 'git');
  }
  const wanted = new Map<string, string>();
  let nested = false;
  for (const name of listing.files) {
    // A nested repository is listed as a folder: not covered.
    if (name.endsWith('/')) {
      nested = true;
      continue;
    }
    const file = path.join(root, name);
    if (!isOffLimits(name)) wanted.set(fileKey(file), file);
  }
  if (wanted.size > limits.maxFiles) throw new Refused('too-many');
  for (const file of also) if (!wanted.has(fileKey(file))) wanted.set(fileKey(file), file);

  const stored = await readJson<Record<string, Cached>>(cacheFile(store, root));
  const cache = new Map(Object.entries(stored ?? {}));
  const links = new Map<string, boolean>();
  const files: FolderSnapshot['files'] = new Map();
  let total = 0;
  // A few at a time: one by one is slow on a disk that seeks, all at once starves the command about to run.
  const list = [...wanted];
  for (let at = 0; at < list.length; at += READ_TOGETHER) {
    if (Date.now() >= until || stopped()) {
      // What was read is remembered, so a big folder on a slow disk gets through on a later try.
      await fs.mkdir(store.folder('cache'), { recursive: true });
      await writeAtomic(cacheFile(store, root), JSON.stringify(Object.fromEntries(cache)));
      throw new Refused('slow');
    }
    const group = list.slice(at, at + READ_TOGETHER);
    const stats = await Promise.all(group.map(([, file]) => fs.lstat(file).catch(() => undefined)));
    for (const stat of stats) if (stat && !stat.isDirectory() && stat.size <= limits.maxFileBytes) total += stat.size;
    if (total > limits.maxTotalBytes) throw new Refused('too-big');
    const states = await Promise.all(
      group.map(async ([key, file], index) => {
        // A submodule is listed as its folder.
        if (stats[index]?.isDirectory()) {
          nested = true;
          return undefined;
        }
        return [key, { path: file, ...(await readState(file, { limits, store, cache, links })) }] as const;
      }),
    );
    for (const entry of states) if (entry) files.set(entry[0], entry[1]);
  }
  await fs.mkdir(store.folder('cache'), { recursive: true });
  await writeAtomic(cacheFile(store, root), JSON.stringify(Object.fromEntries([...cache].filter(([key]) => files.has(key)))));
  const ignored = listing.ignored.map((name) => fileKey(path.join(root, name)) + (name.endsWith('/') ? path.sep : ''));
  return { files, ignored: ignored.map((entry) => entry.replace(/[\\/]{2,}$/, path.sep)), startedAt, nested };
}

export const isIgnored = (snapshot: FolderSnapshot, key: string): boolean =>
  snapshot.ignored.some((entry) => (entry.endsWith(path.sep) ? key.startsWith(entry) : key === entry));
