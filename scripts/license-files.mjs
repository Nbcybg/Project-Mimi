import fs from 'node:fs';
import path from 'node:path';

/** What every packaged copy of Mimi carries: its license and the notices of what it is built on. */
export const LICENSE_FILES = ['LICENSE', 'LICENSING.md', 'THIRD-PARTY-NOTICES.md'];

export function copyLicenseFiles(root, target) {
  fs.mkdirSync(target, { recursive: true });
  for (const file of LICENSE_FILES) fs.copyFileSync(path.join(root, file), path.join(target, file));
  // Bundled binaries: the Kanit font (OFL), Node.js, and geckodriver (MPL 2.0).
  const extras = path.join(root, 'licenses');
  if (fs.existsSync(extras)) fs.cpSync(extras, path.join(target, 'licenses'), { recursive: true });
}

/**
 * The license that goes beside a Node.js this app ships: the text of exactly that version, kept in
 * licenses/. A build with another version stops and says what to add.
 */
export function copyNodeLicense(root, version, target) {
  const file = path.join(root, 'licenses', `node-${version}-LICENSE.txt`);
  if (!fs.existsSync(file)) {
    throw new Error(
      `The license of Node.js ${version} is missing: save https://raw.githubusercontent.com/nodejs/node/${version}/LICENSE as ${path.relative(root, file)}`,
    );
  }
  fs.mkdirSync(target, { recursive: true });
  fs.copyFileSync(file, path.join(target, 'LICENSE'));
}
