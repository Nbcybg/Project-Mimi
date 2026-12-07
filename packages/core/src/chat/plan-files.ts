import fs from 'node:fs';
import path from 'node:path';

/** The most a plan file may hold: a hand-off document, not a log. */
export const MAX_PLAN_BYTES = 256 * 1024;
export const MAX_PLAN_TITLE = 120;
/** The longest a folder name or title may be in the file name, in characters. */
const MAX_PART = 40;
/** Names Windows will not let a file have, however it is spelled after the dot. */
const RESERVED = /^(con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³])$/i;
const INDEX_FILE = '.index.json';
/** How many files of one name a day may have before the next one is refused. */
const MAX_SAME_NAME = 99;

export class PlanFileError extends Error {}

export interface PlanFile {
  /** The file's name inside the plan folder. */
  file: string;
  path: string;
  title: string;
  thread: string;
  createdAt: string;
  updatedAt: string;
  /** True when this write made the file; false when it replaced the session's own earlier version. */
  created: boolean;
}

interface Entry {
  thread: string;
  title: string;
  createdAt: string;
  updatedAt: string;
}

/**
 * Turns text into one piece of a file name: letters and digits of any language (Thai stays Thai), single
 * dashes between them, nothing that a file system treats specially. Never empty, never a reserved name.
 */
export function slugPart(text: string, fallback: string, max = MAX_PART): string {
  const words = text
    .normalize('NFC')
    .toLowerCase()
    .replace(/[^\p{L}\p{N}\p{M}]+/gu, '-')
    // A combining mark with nothing to combine with (the start, or after a dash) is dropped.
    .replace(/(^|-)\p{M}+/gu, '$1')
    .replace(/^-+|-+$/g, '');
  const cut = [...words].slice(0, max).join('').replace(/-+$/, '');
  return cut === '' || RESERVED.test(cut) ? fallback : cut;
}

const localDate = (date: Date): string => `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;

/**
 * The plan files of Code sessions. They are hand-off documents for people and other agents, so they live in a
 * folder of their own, outside the project folders and the user's data. The model never gives a path: the name
 * is made here from the project and the title, and a file is only ever replaced by the session that made it.
 * Who made each file is kept in `.index.json` beside them; a file the index does not know is never touched.
 */
export class PlanFiles {
  private readonly dir: string;
  private readonly now: () => Date;

  constructor(dir: string, now: () => Date = () => new Date()) {
    this.dir = path.resolve(dir);
    this.now = now;
  }

  get folder(): string {
    return this.dir;
  }

  private ensure(): string {
    fs.mkdirSync(this.dir, { recursive: true });
    return fs.realpathSync(this.dir);
  }

  private readIndex(): Record<string, Entry> {
    try {
      const parsed = JSON.parse(fs.readFileSync(path.join(this.dir, INDEX_FILE), 'utf8')) as unknown;
      if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) return {};
      const out: Record<string, Entry> = {};
      for (const [file, value] of Object.entries(parsed)) {
        const entry = value as Partial<Entry> | null;
        // A name that is not one plain file name of ours cannot be an entry (a hand-edited index must not reach outside).
        if (!/^[^/\\]+\.md$/.test(file) || file.startsWith('.') || typeof entry?.thread !== 'string') continue;
        out[file] = { thread: entry.thread, title: String(entry.title ?? ''), createdAt: String(entry.createdAt ?? ''), updatedAt: String(entry.updatedAt ?? '') };
      }
      return out;
    } catch {
      return {};
    }
  }

  private writeIndex(index: Record<string, Entry>): void {
    const target = path.join(this.dir, INDEX_FILE);
    const temp = `${target}.${process.pid}.tmp`;
    fs.writeFileSync(temp, `${JSON.stringify(index, null, 2)}\n`, { flag: 'w' });
    fs.renameSync(temp, target);
  }

  private view(file: string, entry: Entry, created = false): PlanFile {
    return { file, path: path.join(this.dir, file), title: entry.title, thread: entry.thread, createdAt: entry.createdAt, updatedAt: entry.updatedAt, created };
  }

  /** What is at `target` on disk: nothing, a plain file, or something else (a link, a folder) that must not be written through. */
  private kind(target: string): 'none' | 'file' | 'other' {
    try {
      return fs.lstatSync(target).isFile() ? 'file' : 'other';
    } catch {
      return 'none';
    }
  }

  /** Saves a plan of the session `thread`: a new file, or the session's own earlier file of the same title and day. */
  write(input: { thread: string; project: string; title: string; markdown: string }): PlanFile {
    const title = input.title.trim();
    if (!input.thread) throw new PlanFileError('A plan belongs to a session');
    if (!title) throw new PlanFileError('A plan needs a title');
    if (title.length > MAX_PLAN_TITLE) throw new PlanFileError(`The title is longer than ${MAX_PLAN_TITLE} characters`);
    if (!input.markdown.trim()) throw new PlanFileError('The plan is empty');
    if (input.markdown.includes('\0')) throw new PlanFileError('The plan contains a NUL character');
    const bytes = Buffer.byteLength(input.markdown, 'utf8');
    if (bytes > MAX_PLAN_BYTES) throw new PlanFileError(`The plan is ${Math.ceil(bytes / 1024)} KB; the limit is ${MAX_PLAN_BYTES / 1024} KB`);

    const real = this.ensure();
    const index = this.readIndex();
    const stamp = this.now();
    const base = `${slugPart(input.project, 'project')}-${slugPart(title, 'plan')}-${localDate(stamp)}`;
    for (let n = 1; n <= MAX_SAME_NAME; n++) {
      const file = `${n === 1 ? base : `${base}-${n}`}.md`;
      const target = path.join(real, file);
      // Whatever the name came from, the file must land directly inside the plan folder.
      if (path.basename(file) !== file || path.dirname(target) !== real) throw new PlanFileError('The plan file name is not safe');
      const known = index[file];
      const onDisk = this.kind(target);
      const ownReplace = known !== undefined && known.thread === input.thread && known.title === title && onDisk === 'file';
      if (!ownReplace && (known !== undefined || onDisk !== 'none')) continue;

      const temp = `${target}.${process.pid}.tmp`;
      fs.writeFileSync(temp, input.markdown, { flag: 'wx' });
      try {
        fs.renameSync(temp, target);
      } catch (error) {
        fs.rmSync(temp, { force: true });
        throw error;
      }
      const entry: Entry = { thread: input.thread, title, createdAt: ownReplace ? known!.createdAt : stamp.toISOString(), updatedAt: stamp.toISOString() };
      index[file] = entry;
      this.writeIndex(index);
      return this.view(file, entry, !ownReplace);
    }
    throw new PlanFileError('Too many plans with this name today; give it another title');
  }

  /** The plans a session wrote, newest first. A file that was deleted by hand is not listed. */
  list(thread: string): PlanFile[] {
    const index = this.readIndex();
    return Object.entries(index)
      .filter(([file, entry]) => entry.thread === thread && this.kind(path.join(this.dir, file)) === 'file')
      .map(([file, entry]) => this.view(file, entry))
      .sort((a, b) => b.updatedAt.localeCompare(a.updatedAt) || b.file.localeCompare(a.file));
  }

  /** The text of one of the session's plans; only a file the session made can be read. */
  read(thread: string, file: string): string {
    const entry = this.readIndex()[file];
    if (!entry || entry.thread !== thread || this.kind(path.join(this.dir, file)) !== 'file') throw new PlanFileError('No such plan in this session');
    return fs.readFileSync(path.join(this.dir, file), 'utf8');
  }

  /** Deletes one of the session's plans (the user's choice; deleting the session never does). */
  remove(thread: string, file: string): boolean {
    const index = this.readIndex();
    const entry = index[file];
    if (!entry || entry.thread !== thread) return false;
    if (this.kind(path.join(this.dir, file)) === 'file') fs.rmSync(path.join(this.dir, file), { force: true });
    delete index[file];
    this.writeIndex(index);
    return true;
  }
}
