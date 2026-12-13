import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';

// geckodriver drives Firefox over W3C WebDriver. It is not an npm dependency: fetch the
// signed release once into the build cache, verify its hash, then ship the exe with the app.
export const VERSION = '0.37.1';
const ZIP = `geckodriver-v${VERSION}-win64.zip`;
const URL = `https://github.com/mozilla/geckodriver/releases/download/v${VERSION}/${ZIP}`;
const SHA256 = 'DFED9315ABE8D2FBC1B6161A2EE8002452E79CF05EE92FDC653A4E26BC35EDD8';

export async function fetchGeckodriver(root) {
  const cache = path.join(root, 'dist', '.cache', 'geckodriver');
  const exe = path.join(cache, 'geckodriver.exe');
  if (fs.existsSync(exe)) return exe;
  fs.mkdirSync(cache, { recursive: true });
  const zip = path.join(cache, ZIP);
  if (!fs.existsSync(zip)) {
    const response = await fetch(URL);
    if (!response.ok) throw new Error(`Cannot download geckodriver ${VERSION}: HTTP ${response.status}`);
    fs.writeFileSync(zip, Buffer.from(await response.arrayBuffer()));
  }
  const hash = createHash('sha256').update(fs.readFileSync(zip)).digest('hex').toUpperCase();
  if (hash !== SHA256) {
    fs.rmSync(zip, { force: true });
    throw new Error(`geckodriver hash mismatch: ${hash}`);
  }
  // tar.exe (bsdtar, as used for the app zip in build-win-native.mjs): Expand-Archive via
  // powershell -Command with split arguments silently did nothing on a cold CI cache
  // (2026-12-13 windows job failure), and stdio:'ignore' hid why.
  const tar = path.join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'tar.exe');
  execFileSync(tar, ['-xf', zip, '-C', cache], { stdio: 'inherit' });
  if (!fs.existsSync(exe)) throw new Error('The geckodriver archive had no geckodriver.exe.');
  return exe;
}
