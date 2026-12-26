import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { copyLicenseFiles } from './license-files.mjs';

// The core for a native app's "เซิร์ฟเวอร์ในเครื่องนี้" (apps/windows Desktop/LocalCore.cs → native-host.ts):
//   <stage>/core/package.json, mimi.example.json, packages/{core,shared,pc-agent}, node_modules (production only)
// Run with the node.exe the build puts beside the app. No Electron, no user data, no tests.
//   import { packCore } from './pack-core.mjs'; packCore(ROOT, STAGE, { platform: 'win32-x64' });

const PACKAGES = ['core', 'shared', 'pc-agent'];
const SKIP = new Set(['node_modules', 'test', 'tests', '__tests__', 'fixtures', 'e2e']);

export function packCore(root, stage, { platform = `${process.platform}-${process.arch}`, log = (line) => console.log(`[build] ${line}`) } = {}) {
  const target = path.join(stage, 'core');
  fs.rmSync(target, { recursive: true, force: true });
  fs.mkdirSync(path.join(target, 'packages'), { recursive: true });

  // Only the workspaces the core needs: the desktop (Electron) workspace stays out.
  const manifest = JSON.parse(fs.readFileSync(path.join(root, 'package.json'), 'utf8'));
  manifest.workspaces = PACKAGES.map((name) => `packages/${name}`);
  delete manifest.devDependencies;
  fs.writeFileSync(path.join(target, 'package.json'), `${JSON.stringify(manifest, null, 2)}\n`);
  for (const file of ['package-lock.json', 'mimi.example.json', '.npmrc']) {
    if (fs.existsSync(path.join(root, file))) fs.copyFileSync(path.join(root, file), path.join(target, file));
  }
  for (const name of PACKAGES) {
    fs.cpSync(path.join(root, 'packages', name), path.join(target, 'packages', name), {
      recursive: true,
      filter: (source) => {
        const base = path.basename(source);
        return !SKIP.has(base) && !base.startsWith('._') && !/\.(test|spec)\.[cm]?[jt]s$/.test(base);
      },
    });
  }
  copyLicenseFiles(root, target);
  log('core sources copied');

  // Production dependencies; scripts stay off (better-sqlite3 ships its binaries in prebuilds/).
  const npmArgs = ['install', '--omit=dev', '--ignore-scripts', '--no-audit', '--no-fund', '--loglevel=error'];
  if (process.platform === 'win32') execFileSync('cmd.exe', ['/d', '/s', '/c', `npm ${npmArgs.join(' ')}`], { cwd: target, stdio: 'inherit' });
  else execFileSync('npm', npmArgs, { cwd: target, stdio: 'inherit' });
  if (!fs.existsSync(path.join(target, 'node_modules', 'better-sqlite3'))) throw new Error('the core\'s dependencies did not install (better-sqlite3 missing)');
  // better-sqlite3 carries a binary for every system: only this build's stays (e.g. win32-x64).
  const prebuilds = path.join(target, 'node_modules', 'better-sqlite3', 'prebuilds');
  if (fs.existsSync(path.join(prebuilds, `${platform}.node`))) {
    for (const file of fs.readdirSync(prebuilds)) if (file !== `${platform}.node`) fs.rmSync(path.join(prebuilds, file), { force: true });
  }
  unlinkWorkspaces(target);
  log('core dependencies installed');
  return target;
}

// npm links node_modules/@mimi/* to packages/*. A zip and the installer turn such a link into a copied
// folder, and Node runs no .ts file under node_modules, so the packed core did not start on anyone's
// computer while it did in the build folder. Each link becomes a small real package that points at packages/*.
export function unlinkWorkspaces(target) {
  const scope = path.join(target, 'node_modules', '@mimi');
  fs.rmSync(scope, { recursive: true, force: true });
  for (const name of PACKAGES) {
    const { exports } = JSON.parse(fs.readFileSync(path.join(target, 'packages', name, 'package.json'), 'utf8'));
    if (!exports) continue; // the core itself: nothing imports it
    const entries = Object.keys(exports);
    if (entries.length !== 1 || entries[0] !== '.') throw new Error(`@mimi/${name} exports more than ".": unlinkWorkspaces needs to learn it`);
    const dir = path.join(scope, name);
    fs.mkdirSync(dir, { recursive: true });
    fs.writeFileSync(path.join(dir, 'package.json'), `${JSON.stringify({ name: `@mimi/${name}`, private: true, type: 'module', exports: { '.': './index.js' } }, null, 2)}\n`);
    fs.writeFileSync(path.join(dir, 'index.js'), `export * from '${path.posix.join('../../../packages', name, exports['.'])}';\n`);
  }
  const link = fs.readdirSync(target, { recursive: true, withFileTypes: true }).find((entry) => entry.isSymbolicLink());
  if (link) throw new Error(`a link in the packed core will not survive the zip: ${path.join(link.parentPath, link.name)}`);
}
