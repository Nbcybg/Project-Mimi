import { randomUUID } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';

/** How long made audio is kept: the same text asked again within a day costs nothing. */
export const SPEECH_CACHE_TTL_MS = 24 * 60 * 60 * 1000;
/** How much made audio the cache may hold; the oldest files go first. */
export const SPEECH_CACHE_MAX_BYTES = 100 * 1024 * 1024;

export interface SpeechCacheOptions {
  ttlMs?: number;
  maxBytes?: number;
  /** Clock for expiry (tests move it); defaults to the real one. */
  now?: () => number;
}

interface PendingCall {
  promise: Promise<Uint8Array>;
  controller: AbortController;
  subscribers: number;
}

function abortError(): Error {
  return Object.assign(new Error('This operation was aborted'), { name: 'AbortError' });
}

/**
 * Audio the speech engines already made, one file per request hash under the core's data
 * folder. Only the audio is written: the text lives in the hash and nowhere else.
 * Identical requests arriving together share one vendor call, and a call is aborted only
 * when every request waiting for it is gone.
 */
export class SpeechCache {
  private readonly dir: string;
  private readonly ttlMs: number;
  private readonly maxBytes: number;
  private readonly now: () => number;
  private readonly pending = new Map<string, PendingCall>();

  constructor(dir: string, options: SpeechCacheOptions = {}) {
    this.dir = dir;
    this.ttlMs = options.ttlMs ?? SPEECH_CACHE_TTL_MS;
    this.maxBytes = options.maxBytes ?? SPEECH_CACHE_MAX_BYTES;
    this.now = options.now ?? Date.now;
  }

  private file(key: string): string {
    return path.join(this.dir, `${key}.mp3`);
  }

  /** The stored audio, or undefined when it is missing or older than a day (it is removed then). */
  read(key: string): Uint8Array | undefined {
    const file = this.file(key);
    try {
      const stat = fs.statSync(file);
      if (this.now() - stat.mtimeMs > this.ttlMs) {
        fs.rmSync(file, { force: true });
        return undefined;
      }
      return new Uint8Array(fs.readFileSync(file));
    } catch {
      return undefined;
    }
  }

  /** Writes through a temp file and a rename, so a half-written file is never read as audio. */
  write(key: string, audio: Uint8Array): void {
    fs.mkdirSync(this.dir, { recursive: true });
    const target = this.file(key);
    const temp = path.join(this.dir, `.${key}.${process.pid}.${randomUUID()}.tmp`);
    try {
      fs.writeFileSync(temp, audio);
      fs.renameSync(temp, target);
    } finally {
      fs.rmSync(temp, { force: true });
    }
    this.prune();
  }

  /** Drops expired files, then the oldest until the folder fits the size limit. */
  prune(): void {
    let names: string[];
    try {
      names = fs.readdirSync(this.dir);
    } catch {
      return;
    }
    const now = this.now();
    const kept: Array<{ file: string; mtimeMs: number; size: number }> = [];
    for (const name of names) {
      const file = path.join(this.dir, name);
      if (name.endsWith('.tmp')) {
        // A temp file from a crash is not audio worth keeping.
        fs.rmSync(file, { force: true });
        continue;
      }
      if (!name.endsWith('.mp3')) continue;
      let stat: ReturnType<typeof fs.statSync>;
      try {
        stat = fs.statSync(file);
      } catch {
        continue;
      }
      if (now - stat.mtimeMs > this.ttlMs) {
        fs.rmSync(file, { force: true });
        continue;
      }
      kept.push({ file, mtimeMs: stat.mtimeMs, size: stat.size });
    }
    kept.sort((a, b) => a.mtimeMs - b.mtimeMs);
    let total = kept.reduce((sum, entry) => sum + entry.size, 0);
    for (const entry of kept) {
      if (total <= this.maxBytes) break;
      fs.rmSync(entry.file, { force: true });
      total -= entry.size;
    }
  }

  /**
   * The audio for `key`: from disk when it is there, else one shared call to `make`.
   * `signal` is this caller's own (an HTTP client going away): it aborts the vendor call
   * only once no other caller is waiting for the same audio.
   */
  async share(
    key: string,
    make: (signal: AbortSignal) => Promise<Uint8Array>,
    signal?: AbortSignal,
  ): Promise<{ audio: Uint8Array; cached: boolean }> {
    const hit = this.read(key);
    if (hit) return { audio: hit, cached: true };

    let entry = this.pending.get(key);
    if (!entry) {
      const controller = new AbortController();
      const call: PendingCall = { controller, subscribers: 0, promise: Promise.resolve(new Uint8Array()) };
      call.promise = (async () => {
        try {
          const audio = await make(controller.signal);
          // Best effort: a full disk or a read-only folder must not lose audio already paid for.
          try {
            this.write(key, audio);
          } catch {
            // The next request simply asks the vendor again.
          }
          return audio;
        } finally {
          if (this.pending.get(key) === call) this.pending.delete(key);
        }
      })();
      this.pending.set(key, call);
      entry = call;
    }

    entry.subscribers += 1;
    const joined = entry;
    const leave = () => {
      joined.subscribers -= 1;
      if (joined.subscribers > 0) return;
      if (this.pending.get(key) === joined) this.pending.delete(key);
      joined.controller.abort();
    };
    if (signal?.aborted) {
      leave();
      throw abortError();
    }
    const onAbort = () => leave();
    signal?.addEventListener('abort', onAbort, { once: true });
    try {
      const audio = await joined.promise;
      return { audio, cached: false };
    } finally {
      signal?.removeEventListener('abort', onAbort);
    }
  }
}
