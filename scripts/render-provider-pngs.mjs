import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

// Renders each web logo (packages/ui/assets/providers/<id>.svg, from
// scripts/fetch-provider-logos.mjs) to a 64px PNG for the Windows app
// (apps/windows/src/Mimi.App/Assets/Providers/<id>.png), which cannot draw SVG.
// It also writes a baked white-silhouette copy under Assets/Providers/Brand/<id>.png:
// the model dropdown / Hub tiles draw the glyph in white on the brand colour (the web
// does the same with `filter: brightness(0) invert(1)`), and WinUI cannot recolour a
// PNG, so the white is baked in here. OpenCode Go is the one exception — its nested
// squares vanish when whitened, so its Brand copy keeps the original colours (and the
// UI puts it on a white tile).
// Needs @resvg/resvg-js, deliberately not a shipped dependency — install it once
// without saving, render, and commit the PNGs:
//   npm install --no-save @resvg/resvg-js
//   node scripts/render-provider-pngs.mjs [id …]

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const SRC = path.join(ROOT, 'packages', 'ui', 'assets', 'providers');
const OUT = path.join(ROOT, 'apps', 'windows', 'src', 'Mimi.App', 'Assets', 'Providers');

let resvg;
try {
  resvg = await import('@resvg/resvg-js');
} catch {
  console.error('Install @resvg/resvg-js first: npm install --no-save @resvg/resvg-js');
  process.exit(1);
}
const { Resvg } = resvg;

/** The same glyph in solid white (`fill="none"` shapes stay transparent). */
function whiten(svg) {
  return svg.replace(/fill="(?!none")[^"]*"/g, 'fill="#ffffff"');
}

fs.mkdirSync(OUT, { recursive: true });
const BRAND = path.join(OUT, 'Brand');
fs.mkdirSync(BRAND, { recursive: true });
let written = 0;
/** Ids to render; none = all of them. */
const only = process.argv.slice(2);
for (const file of fs.readdirSync(SRC).filter((name) => name.endsWith('.svg')).sort()) {
  if (only.length > 0 && !only.includes(file.replace(/\.svg$/, ''))) continue;
  const svg = fs.readFileSync(path.join(SRC, file));
  const png = new Resvg(svg, { fitTo: { mode: 'width', value: 64 } }).render().asPng();
  fs.writeFileSync(path.join(OUT, file.replace(/\.svg$/, '.png')), png);
  const brandSvg = file === 'opencode-go.svg' ? svg : whiten(svg.toString());
  const brandPng = new Resvg(brandSvg, { fitTo: { mode: 'width', value: 64 } }).render().asPng();
  fs.writeFileSync(path.join(BRAND, file.replace(/\.svg$/, '.png')), brandPng);
  written++;
  console.log(`ok      ${file.replace(/\.svg$/, '.png')} (+ Brand/)`);
}
console.log(`\nprovider PNGs: ${written} written to apps/windows/src/Mimi.App/Assets/Providers (each also in Brand/)`);
