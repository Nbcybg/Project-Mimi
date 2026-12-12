#!/usr/bin/env node
// Sparse package ของ Mimi (Windows App SDK): เขียน Package.appxmanifest จากแม่แบบ แล้ว (ถ้า --pack)
// แพ็กด้วย MakeAppx + เซ็นด้วย SignTool — ให้แอป unpackaged มี package identity สำหรับ WNS
// ยังไม่ถูกเรียกจาก build-win-native.mjs (scaffold ตามแผน 2026-12-05 Phase 3B)
//
//   node scripts/windows-sparse-package.mjs --arch x64
//   MIMI_PFX=... MIMI_PFX_PASSWORD=... node scripts/windows-sparse-package.mjs --arch x64 --pack
//
// env: MIMI_PFN, MIMI_PUBLISHER, MIMI_PUBLISHER_DISPLAY_NAME (ไม่บังคับ), MIMI_PFX, MIMI_PFX_PASSWORD

import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = path.resolve(import.meta.dirname, '..');
const TEMPLATE = path.join(ROOT, 'apps', 'windows', 'package', 'Package.appxmanifest.template');
const ICON = path.join(ROOT, 'apps', 'windows', 'src', 'Mimi.App', 'Assets', 'Mimi.png');
const PACKAGE = JSON.parse(fs.readFileSync(path.join(ROOT, 'package.json'), 'utf8'));
const VERSION = String(PACKAGE.version).split('-')[0].split('.').concat('0', '0', '0').slice(0, 4).join('.');

const argAt = process.argv.indexOf('--arch');
const ARCH = argAt > 0 ? process.argv[argAt + 1] : 'x64';
const PACK = process.argv.includes('--pack');
const OUT = process.env.MIMI_WIN_SPARSE_OUT
  ? path.resolve(process.env.MIMI_WIN_SPARSE_OUT)
  : path.join(ROOT, 'dist', 'win-sparse');

if (!['x64', 'arm64'].includes(ARCH)) {
  console.error(`--arch must be x64 or arm64, not ${ARCH}`);
  process.exit(2);
}
if (!process.env.MIMI_PFN || !process.env.MIMI_PUBLISHER) {
  console.error('Set MIMI_PFN (package name) and MIMI_PUBLISHER (certificate subject) first.');
  console.error('Example: $env:MIMI_PFN="MimiDesktop"; $env:MIMI_PUBLISHER="CN=Mimi Dev"');
  process.exit(2);
}

const values = {
  PACKAGE_NAME: process.env.MIMI_PFN,
  PUBLISHER: process.env.MIMI_PUBLISHER,
  PUBLISHER_DISPLAY_NAME: process.env.MIMI_PUBLISHER_DISPLAY_NAME || 'Mimi',
  VERSION,
  ARCH,
};

fs.rmSync(OUT, { recursive: true, force: true });
fs.mkdirSync(path.join(OUT, 'Assets'), { recursive: true });
fs.copyFileSync(ICON, path.join(OUT, 'Assets', 'Mimi.png'));
let manifest = fs.readFileSync(TEMPLATE, 'utf8');
for (const [key, value] of Object.entries(values)) manifest = manifest.replaceAll(`{{${key}}}`, value);
if (/\{\{[A-Z_]+\}\}/.test(manifest)) {
  console.error('The template still has a placeholder; fill it in the script.');
  process.exit(2);
}
const manifestPath = path.join(OUT, 'AppxManifest.xml');
fs.writeFileSync(manifestPath, manifest, 'utf8');
console.log(`[sparse] ${path.relative(ROOT, manifestPath)} (${values.PACKAGE_NAME} ${VERSION} ${ARCH})`);

if (!PACK) {
  console.log('[sparse] manifest only. Add --pack (and MIMI_PFX) to build and sign the .msix.');
  process.exit(0);
}

/** MakeAppx/SignTool อยู่ใน Windows Kits เวอร์ชันล่าสุด (หรือหาใน PATH). */
function sdkTool(name) {
  const exe = `${name}.exe`;
  const kits = ['C:\\Program Files (x86)\\Windows Kits\\10\\bin', 'C:\\Program Files\\Windows Kits\\10\\bin'];
  for (const root of kits) {
    if (!fs.existsSync(root)) continue;
    for (const version of fs.readdirSync(root).sort().reverse()) {
      const candidate = path.join(root, version, ARCH, exe);
      if (fs.existsSync(candidate)) return candidate;
    }
  }
  const onPath = String(process.env.PATH ?? '').split(path.delimiter).map((dir) => dir && path.join(dir, exe)).find((file) => file && fs.existsSync(file));
  return onPath ?? null;
}

const makeappx = sdkTool('makeappx');
const signtool = sdkTool('signtool');
if (!makeappx || !signtool) {
  console.error(`[sparse] MakeAppx/SignTool not found. Install the Windows SDK. makeappx=${makeappx ?? '?'} signtool=${signtool ?? '?'}`);
  process.exit(2);
}
if (!process.env.MIMI_PFX) {
  console.error('[sparse] Set MIMI_PFX (and MIMI_PFX_PASSWORD) to sign; a package without a trusted signature cannot install.');
  process.exit(2);
}

const msix = path.join(OUT, `Mimi-${PACKAGE.version}-win-${ARCH}-sparse.msix`);
execFileSync(makeappx, ['pack', '/d', OUT, '/p', msix, '/o', '/nv'], { stdio: 'inherit' });
const signArgs = ['sign', '/fd', 'SHA256', '/f', process.env.MIMI_PFX, ...(process.env.MIMI_PFX_PASSWORD ? ['/p', process.env.MIMI_PFX_PASSWORD] : []), msix];
execFileSync(signtool, signArgs, { stdio: 'inherit' });
console.log(`[sparse] done: ${path.relative(ROOT, msix)}`);
