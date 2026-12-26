import fs from 'node:fs';
import path from 'node:path';

/** The app's release number, from the root package.json (shown in Settings and by /health). */
export const APP_VERSION: string = (() => {
  try {
    return JSON.parse(fs.readFileSync(path.join(import.meta.dirname, '../../../package.json'), 'utf8')).version ?? '0.0.0';
  } catch {
    return '0.0.0';
  }
})();

/** How Mimi names itself to public services that ask callers to say what they are (OpenStreetMap, Wikipedia). */
export const PUBLIC_AGENT = `Mimi/${APP_VERSION} (personal assistant; https://github.com/Nbcybg/Project-Mimi)`;
