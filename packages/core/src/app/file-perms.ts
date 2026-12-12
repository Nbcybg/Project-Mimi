import { execFile } from 'node:child_process';
import fs from 'node:fs';
import '@mimi/shared'; // turns off the lookup of programs in the current folder (Windows)

/**
 * Unix mode 0600 does nothing on Windows, so a secret file created outside the user
 * profile would carry whatever the folder hands out. `icacls` removes the inherited
 * access and leaves only the owner — run once when the file is created, not on every
 * save. A failed lockdown is not fatal: the file keeps working, and the user profile
 * still keeps other accounts out by default.
 */
export function restrictFileToOwner(file: string, platform: NodeJS.Platform = process.platform): void {
  if (platform !== 'win32' || !process.env.USERNAME) return;
  if (!fs.existsSync(file)) return;
  const user = process.env.USERDOMAIN ? `${process.env.USERDOMAIN}\\${process.env.USERNAME}` : process.env.USERNAME;
  execFile('icacls', [file, '/inheritance:r', '/grant:r', `${user}:(F)`]).on('error', () => {
    // The document says mode 600; on Windows this is the equivalent that can fail
    // quietly without taking the app down.
  });
}
