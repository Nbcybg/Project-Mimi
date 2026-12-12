import '@mimi/shared'; // turns off the current-folder lookup of programs on Windows (reg.exe)
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { HOST_NAME } from './relay.ts';

/** The extension keeps one public key in all three manifests, so its id is stable. */
export const CHROME_EXTENSION_ID = 'mppademhcmlkdecgfkaalkemggcoblnd';
export const FIREFOX_EXTENSION_ID = 'browser-lending@mimi.app';

const BROWSERS = [
  { name: 'chrome', registry: 'HKCU\\Software\\Google\\Chrome\\NativeMessagingHosts' },
  { name: 'edge', registry: 'HKCU\\Software\\Microsoft\\Edge\\NativeMessagingHosts' },
  { name: 'firefox', registry: 'HKCU\\Software\\Mozilla\\NativeMessagingHosts' },
] as const;

/** The native host has no arguments of its own; Chrome passes its origin as the first one. */
export function hostManifests(nodePath: string, scriptPath: string, wrapperPath: string): Array<{ browser: string; manifest: string; body: unknown }> {
  const shared = {
    name: HOST_NAME,
    description: 'Mimi browser lending (the user lends their signed-in browser for one session)',
    path: wrapperPath,
    type: 'stdio',
  };
  return BROWSERS.map(({ name }) => ({
    browser: name,
    manifest: path.join(os.homedir(), '.mimi', 'browser-lending', `${HOST_NAME}.${name}.json`),
    body: name === 'firefox' ? { ...shared, allowed_extensions: [FIREFOX_EXTENSION_ID] } : { ...shared, allowed_origins: [`chrome-extension://${CHROME_EXTENSION_ID}/`] },
  }));
}

export interface InstallResult {
  directory: string;
  manifests: string[];
  registry: string[];
}

/** Registers app.mimi.browser for Chrome, Edge and Firefox on this Windows account. */
export function installBrowserLending(): InstallResult {
  const directory = path.join(os.homedir(), '.mimi', 'browser-lending');
  fs.mkdirSync(directory, { recursive: true });
  const nodePath = process.execPath;
  const scriptPath = path.join(import.meta.dirname, 'native-host.ts');
  const wrapperPath = path.join(directory, `${HOST_NAME}.cmd`);
  // In the installed app process.execPath is Mimi.exe (Electron); like the PC agent itself,
  // it runs Node scripts when ELECTRON_RUN_AS_NODE is set. In development it is plain node.
  const electron = !/(^|[\\/])node(\.exe)?$/i.test(nodePath);
  fs.writeFileSync(wrapperPath, `@echo off\r\n${electron ? '@set ELECTRON_RUN_AS_NODE=1\r\n' : ''}"${nodePath}" "${scriptPath}" %*\r\n`);

  const installed: string[] = [];
  const registry: string[] = [];
  for (const { browser, manifest, body } of hostManifests(nodePath, scriptPath, wrapperPath)) {
    fs.writeFileSync(manifest, `${JSON.stringify(body, null, 2)}\n`);
    installed.push(manifest);
    if (process.platform === 'win32') {
      const key = `${BROWSERS.find((entry) => entry.name === browser)!.registry}\\${HOST_NAME}`;
      execFileSync('reg.exe', ['add', key, '/ve', '/t', 'REG_SZ', '/d', manifest, '/f'], { stdio: 'ignore' });
      registry.push(key);
    }
  }
  return { directory, manifests: installed, registry };
}

export function uninstallBrowserLending(): void {
  for (const { name } of BROWSERS) {
    if (process.platform === 'win32') {
      const key = `${BROWSERS.find((entry) => entry.name === name)!.registry}\\${HOST_NAME}`;
      try {
        execFileSync('reg.exe', ['delete', key, '/f'], { stdio: 'ignore' });
      } catch {
        // Not installed for this browser.
      }
    }
  }
  fs.rmSync(path.join(os.homedir(), '.mimi', 'browser-lending'), { recursive: true, force: true });
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  if (process.argv.includes('--uninstall')) {
    uninstallBrowserLending();
    console.log('Mimi browser lending host removed.');
  } else {
    const result = installBrowserLending();
    console.log(`Mimi browser lending host installed: ${result.manifests.join(', ')}`);
    if (result.registry.length === 0) console.log('Not Windows: registry keys were skipped; load the manifests manually.');
  }
}
