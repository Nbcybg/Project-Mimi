/**
 * Where the undo keeps things, under the app's own folder and outside every folder the agents may use: file
 * contents by their SHA-256 (compressed), one record per turn, and what was already hashed. It is not the
 * project's git: nothing here runs a filter or a hook, and bytes come back exactly as they were.
 */
import { createHash, randomUUID } from 'node:crypto';
import fs from 'node:fs/promises';
import path from 'node:path';
import { deflate, inflate } from 'node:zlib';
import { promisify } from 'node:util';

const compress = promisify(deflate);
const expand = promisify(inflate);

export const sha256 = (bytes: Buffer): string => createHash('sha256').update(bytes).digest('hex');

/** Writes next to the target and renames over it: a crash leaves the old file or the new one, never half. */
/** `still` is asked right before the file is replaced; false leaves it as it is and returns false. */
export async function writeAtomic(file: string, data: Buffer | string, mode?: number, still?: () => Promise<boolean>): Promise<boolean> {
  const temp = path.join(path.dirname(file), `.mimi-undo-${randomUUID().slice(0, 12)}.tmp`);
  try {
    await fs.writeFile(temp, data, { flag: 'wx', ...(mode === undefined ? {} : { mode }) });
    if (still && !(await still())) {
      await fs.rm(temp, { force: true });
      return false;
    }
    await fs.rename(temp, file);
    return true;
  } catch (error) {
    await fs.rm(temp, { force: true }).catch(() => {});
    throw error;
  }
}

export async function readJson<T>(file: string): Promise<T | undefined> {
  try {
    return JSON.parse(await fs.readFile(file, 'utf8')) as T;
  } catch {
    return undefined;
  }
}

export class Store {
  readonly dir: string;

  constructor(dir: string) {
    this.dir = path.resolve(dir);
  }

  folder(name: 'blobs' | 'turns' | 'cache' | 'backups' | 'tmp'): string {
    return path.join(this.dir, name);
  }

  private blobFile(hash: string): string {
    return path.join(this.folder('blobs'), hash.slice(0, 2), hash);
  }

  async has(hash: string): Promise<boolean> {
    try {
      await fs.access(this.blobFile(hash));
      return true;
    } catch {
      return false;
    }
  }

  async put(bytes: Buffer): Promise<string> {
    const hash = sha256(bytes);
    const file = this.blobFile(hash);
    if (await this.has(hash)) return hash;
    await fs.mkdir(path.dirname(file), { recursive: true });
    await writeAtomic(file, await compress(bytes, { level: 3 }));
    return hash;
  }

  /** The content, only when it still is what its name says. */
  async get(hash: string): Promise<Buffer> {
    if (!/^[0-9a-f]{64}$/.test(hash)) throw new Error('bad blob name');
    const bytes = (await expand(await fs.readFile(this.blobFile(hash)))) as Buffer;
    if (sha256(bytes) !== hash) throw new Error(`stored copy ${hash.slice(0, 12)} is damaged`);
    return bytes;
  }

  /** Free bytes on the disk the store is on. */
  async free(): Promise<number> {
    await fs.mkdir(this.dir, { recursive: true });
    const stat = await fs.statfs(this.dir);
    return stat.bavail * stat.bsize;
  }

  /** Every stored blob with its size on disk. */
  async blobs(): Promise<Array<{ hash: string; file: string; size: number; mtimeMs: number }>> {
    const found: Array<{ hash: string; file: string; size: number; mtimeMs: number }> = [];
    const root = this.folder('blobs');
    for (const shard of await fs.readdir(root).catch(() => [] as string[])) {
      for (const name of await fs.readdir(path.join(root, shard)).catch(() => [] as string[])) {
        const file = path.join(root, shard, name);
        const stat = await fs.stat(file).catch(() => undefined);
        if (stat) found.push({ hash: name, file, size: stat.size, mtimeMs: stat.mtimeMs });
      }
    }
    return found;
  }
}
