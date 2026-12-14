import fs from 'node:fs';

/** What Windows answers to a rename over a file that something has open. */
const BUSY = new Set(['EPERM', 'EACCES', 'EBUSY']);
/** The waits between tries, in milliseconds: 1.27 s in all. */
const WAITS_MS = [10, 20, 40, 80, 160, 320, 640];

/**
 * Moves a freshly written temporary file over `target`. On Windows the rename is refused
 * while anything holds the target open: a virus scanner, the search indexer, or the
 * `icacls` that `restrictFileToOwner` started after the save before. Those let go within
 * moments, so it tries again. When it still cannot, the temporary copy (which may hold a
 * token) is removed and the error goes to the caller.
 */
export function replaceFile(temp: string, target: string): void {
  for (let attempt = 0; ; attempt++) {
    try {
      fs.renameSync(temp, target);
      return;
    } catch (error) {
      const wait = BUSY.has((error as NodeJS.ErrnoException).code ?? '') ? WAITS_MS[attempt] : undefined;
      if (wait === undefined) {
        fs.rmSync(temp, { force: true });
        throw error;
      }
      // The callers are synchronous, so this blocks: at most the 1.27 s above.
      Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, wait);
    }
  }
}
