import { execFile } from 'node:child_process';
import fs from 'node:fs';
import '@mimi/shared'; // turns off the lookup of programs in the current folder (Windows)

/**
 * Unix mode 0600 does nothing on Windows, so a secret file created outside the user
 * profile would carry whatever the folder hands out. `icacls` removes the inherited
 * access and leaves only the owner — run once when the file is created, not on every
 * save. A failed lockdown is not fatal: the file keeps working, and the user profile
 * still keeps other accounts out by default. (The PC agent keeps its own copy of this
 * helper: it does not depend on the core package.)
 */
export function restrictFileToOwner(file: string, platform: NodeJS.Platform = process.platform): void {
  if (platform !== 'win32' || !process.env.USERNAME) return;
  if (!fs.existsSync(file)) return;
  const user = process.env.USERDOMAIN ? `${process.env.USERDOMAIN}\\${process.env.USERNAME}` : process.env.USERNAME;
  execFile('icacls', [file, '/inheritance:r', '/grant:r', `${user}:(F)`]).on('error', () => {
    // Windows ignores Unix permissions; if icacls cannot lock the file down either, the
    // user profile's own rules are what stands between the file and other accounts.
  });
}
