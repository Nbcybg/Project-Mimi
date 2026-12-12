import { randomUUID } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

/**
 * Chunked uploads that survive a dropped link: a client starts one with a name, a type
 * and (when it knows) the total size, then sends the file in pieces, asking how much
 * arrived after every reconnect. The finished bytes go through the normal attachment
 * store, so quota, type sniffing and text extraction stay in one place.
 *
 * One instance belongs to one running server; chunks live in a temp file until the
 * upload finishes, is cancelled, or expires. Files whose owner died with its core
 * are swept by age (at open and periodically), so a restart leaves nothing behind.
 */

export interface UploadSession {
  id: string;
  name: string;
  mime: string;
  caption: string;
  /** The total size when the client knew it at begin (the last chunk finishes the upload). */
  size: number | null;
  /** Bytes stored so far; the next PUT must start here. */
  offset: number;
  file: string;
  createdAt: number;
  /** Last begin, chunk or question: an upload that is still moving never expires. */
  touchedAt: number;
  /**
   * What the finished upload became (the attachment). Kept until the session expires, so a
   * client whose last response was lost can ask again instead of sending the file twice.
   */
  result?: unknown;
}

/** The PUT does not start where the file ends. `offset` is what the server has. */
export class UploadConflict extends Error {
  readonly offset: number;
  constructor(offset: number) {
    super(`The upload is at offset ${offset}.`);
    this.offset = offset;
  }
}

/** More bytes than one attachment may have. */
export class UploadTooLarge extends Error {}

export interface UploadSessionsOptions {
  maxBytes: number;
  /** Unfinished uploads are removed after this long. */
  ttlMs?: number;
  /** Where the partial files live (tests pass their own folder). */
  dir?: string;
  /** Most uploads kept at once (the oldest is dropped). */
  maxSessions?: number;
}

export class UploadSessions {
  private readonly sessions = new Map<string, UploadSession>();
  private readonly maxBytes: number;
  private readonly ttlMs: number;
  private readonly dir: string;
  private readonly maxSessions: number;
  private timer: NodeJS.Timeout | null = null;

  constructor(options: UploadSessionsOptions) {
    this.maxBytes = options.maxBytes;
    this.ttlMs = options.ttlMs ?? 30 * 60_000;
    this.dir = options.dir ?? path.join(os.tmpdir(), 'mimi-uploads');
    this.maxSessions = options.maxSessions ?? 100;
    // A previous core may have died mid-upload: its .part files have no session
    // here and would never be swept by a request this process may never get.
    this.sweepOrphanParts();
    const every = Math.max(250, Math.min(60_000, Math.floor(this.ttlMs / 2)));
    this.timer = setInterval(() => {
      try {
        this.sweep();
        this.sweepOrphanParts();
      } catch {
        // sweeping must never take the server down
      }
    }, every);
    this.timer.unref?.();
  }

  /** Stops the periodic sweep (the timer is unref'd, so this is for tidy shutdowns in tests). */
  close(): void {
    if (this.timer) clearInterval(this.timer);
    this.timer = null;
  }

  begin(input: { name?: string; mime?: string; caption?: string; size?: number | null }): UploadSession {
    this.sweep();
    while (this.sessions.size >= this.maxSessions) {
      const oldest = this.sessions.keys().next().value as string | undefined;
      if (oldest === undefined) break;
      this.cancel(oldest);
    }
    const size = typeof input.size === 'number' && Number.isFinite(input.size) && input.size > 0 ? Math.floor(input.size) : null;
    if (size !== null && size > this.maxBytes) throw new UploadTooLarge(`The file is larger than ${Math.round(this.maxBytes / 1024 / 1024)} MB.`);
    fs.mkdirSync(this.dir, { recursive: true });
    const id = randomUUID();
    const file = path.join(this.dir, `${id}.part`);
    fs.writeFileSync(file, Buffer.alloc(0));
    const session: UploadSession = {
      id,
      name: (input.name ?? 'file').slice(0, 200),
      mime: (input.mime ?? 'application/octet-stream').slice(0, 120),
      caption: (input.caption ?? '').slice(0, 500),
      size,
      offset: 0,
      file,
      createdAt: Date.now(),
      touchedAt: Date.now(),
    };
    this.sessions.set(id, session);
    return session;
  }

  get(id: string): UploadSession | undefined {
    this.sweep();
    const session = this.sessions.get(id);
    if (session) session.touchedAt = Date.now();
    return session;
  }

  /**
   * Appends one chunk. A chunk that is entirely before the end is a retry of one already
   * stored (the client was not sure it arrived) and is accepted unchanged; anything that
   * starts after the end, or overlaps it, is refused with the real offset.
   */
  append(id: string, offset: number, chunk: Buffer): UploadSession {
    this.sweep();
    const session = this.sessions.get(id);
    if (!session) throw new UploadConflict(0);
    session.touchedAt = Date.now();
    if (offset < session.offset) {
      if (offset + chunk.length <= session.offset) return session;
      throw new UploadConflict(session.offset);
    }
    // A finished upload takes nothing more; its offset is the whole file.
    if (offset > session.offset || session.result !== undefined) throw new UploadConflict(session.offset);
    if (session.offset + chunk.length > this.maxBytes) {
      this.cancel(id);
      throw new UploadTooLarge(`The file is larger than ${Math.round(this.maxBytes / 1024 / 1024)} MB.`);
    }
    if (session.size !== null && session.offset + chunk.length > session.size) {
      this.cancel(id);
      throw new UploadTooLarge('More bytes arrived than the size the upload was started with.');
    }
    fs.appendFileSync(session.file, chunk);
    session.offset += chunk.length;
    return session;
  }

  /**
   * Marks the upload finished with what it became: the partial file goes, the answer stays
   * (until the session expires) for a client that has to ask again.
   */
  complete(id: string, result: unknown): void {
    const session = this.sessions.get(id);
    if (!session) return;
    session.result = result;
    session.touchedAt = Date.now();
    try {
      fs.rmSync(session.file, { force: true });
    } catch {
      // already gone
    }
  }

  /** The whole file, for handing to the attachment store. The session stays until `cancel`. */
  read(id: string): { session: UploadSession; data: Buffer } {
    const session = this.get(id);
    if (!session) throw new UploadConflict(0);
    return { session, data: fs.readFileSync(session.file) };
  }

  cancel(id: string): boolean {
    const session = this.sessions.get(id);
    if (!session) return false;
    this.sessions.delete(id);
    try {
      fs.rmSync(session.file, { force: true });
    } catch {
      // already gone
    }
    return true;
  }

  /** Drops uploads nobody touched for the TTL (a slow upload that keeps moving stays). */
  private sweep(now = Date.now()): void {
    for (const [id, session] of this.sessions) {
      if (now - session.touchedAt < this.ttlMs) continue;
      this.cancel(id);
    }
  }

  /**
   * Drops .part files no live session here owns once they are older than the TTL
   * (left behind when a core closed mid-upload). A file within the TTL may belong
   * to another core sharing the folder that is still uploading, so it stays.
   */
  private sweepOrphanParts(now = Date.now()): void {
    let names: string[];
    try {
      names = fs.readdirSync(this.dir);
    } catch {
      return;
    }
    const live = new Set([...this.sessions.values()].map((session) => path.resolve(session.file)));
    for (const name of names) {
      if (!name.endsWith('.part')) continue;
      const file = path.join(this.dir, name);
      if (live.has(path.resolve(file))) continue;
      try {
        const stat = fs.statSync(file);
        if (!stat.isFile() || now - stat.mtimeMs < this.ttlMs) continue;
        fs.rmSync(file, { force: true });
      } catch {
        // raced away, or unreadable: the next sweep looks again
      }
    }
  }
}
