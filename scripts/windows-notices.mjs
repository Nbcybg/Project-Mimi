import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

// Writes licenses/windows-packages.txt: the NuGet packages and the .NET runtime inside the Windows app, with the
// license and notice files copied word for word from the package cache.
//   node scripts/windows-notices.mjs      (after building apps/windows; needed again when a package changes)

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const assets = JSON.parse(fs.readFileSync(path.join(ROOT, 'apps/windows/src/Mimi.App/obj/project.assets.json'), 'utf8'));
const cache = Object.keys(assets.packageFolders)[0];
const NOTICE_FILE = /^(licen[sc]e|copying|notice|third-?party-?notices)([-._].*)?$/i;
// Build tools and analyzers: they leave nothing in the app.
const BUILD_ONLY = /^(Microsoft\.Windows\.SDK\.(BuildTools|NET\.Ref)|Microsoft\.NET\.ILLink)/i;

/** For a package that names the MIT license but carries no file of it. */
const mit = (copyright) => `MIT License\n\n${copyright}\n\nPermission is hereby granted, free of charge, to any person obtaining a copy of this software and associated\ndocumentation files (the "Software"), to deal in the Software without restriction, including without limitation the\nrights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to\npermit persons to whom the Software is furnished to do so, subject to the following conditions:\n\nThe above copyright notice and this permission notice shall be included in all copies or substantial portions of the\nSoftware.\n\nTHE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE\nWARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR\nCOPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR\nOTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.`;

const found = new Map();
const add = (id, version) => {
  const dir = path.join(cache, id.toLowerCase(), version);
  if (BUILD_ONLY.test(id) || !fs.existsSync(dir)) return false;
  const spec = fs.readdirSync(dir).find((file) => file.endsWith('.nuspec'));
  const xml = spec ? fs.readFileSync(path.join(dir, spec), 'utf8') : '';
  const field = (name) => new RegExp(`<${name}[^>]*>([^<]+)</${name}>`).exec(xml)?.[1].trim();
  const texts = fs
    .readdirSync(dir, { withFileTypes: true })
    .filter((file) => file.isFile() && NOTICE_FILE.test(file.name))
    .map((file) => fs.readFileSync(path.join(dir, file.name), 'utf8').replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n').trim());
  found.set(`${id} ${version}`, { license: field('license') ?? field('licenseUrl') ?? 'not stated', copyright: field('copyright'), home: field('projectUrl'), texts });
  return true;
};
for (const [key, entry] of Object.entries(assets.libraries)) {
  if (entry.type === 'package') add(...key.split('/'));
}
// The app carries its own .NET.
for (const framework of Object.values(assets.project.frameworks)) {
  for (const { name, version } of framework.downloadDependencies ?? []) {
    if (/Runtime\.win-x64$/i.test(name)) add(name, /^\[([^,\]]+)/.exec(version)[1]);
  }
}

const sorted = [...found].sort(([a], [b]) => a.localeCompare(b, 'en'));
const out = [
  'Packages inside the Mimi app for Windows',
  '========================================',
  '',
  'Written by scripts/windows-notices.mjs; do not edit by hand. These packages belong to their authors and keep their',
  'own licenses; the license of Mimi does not replace them.',
  '',
  ...sorted.flatMap(([id, { license, copyright, home }]) => [`- ${id}: ${license}${copyright ? `; ${copyright}` : ''}${home ? `; ${home}` : ''}`]),
  '',
];
// The same text under several packages is written once.
const byText = new Map();
for (const [id, { license, copyright, texts }] of sorted) for (const text of texts.length === 0 && license === 'MIT' ? [mit(copyright)] : texts) byText.set(text, [...(byText.get(text) ?? []), id]);
for (const [text, ids] of byText) out.push('-'.repeat(100), ids.join(', '), '-'.repeat(100), '', text, '');
fs.writeFileSync(path.join(ROOT, 'licenses/windows-packages.txt'), out.join('\n'));
const bare = sorted.filter(([, { license, texts }]) => texts.length === 0 && license !== 'MIT').map(([id]) => id);
console.log(`licenses/windows-packages.txt: ${found.size} packages; no license file inside: ${bare.join(', ') || 'none'}`);
