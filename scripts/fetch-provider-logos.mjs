import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

// Downloads the provider and search service logos (devicons.io and lobe-icons, both MIT — see THIRD-PARTY-NOTICES.md) into the
// repo so the settings screens render offline: packages/ui/assets/providers/<id>.svg.
// Run once (and again when the curated list in packages/core/src/providers/curated.ts
// changes a slug):  node scripts/fetch-provider-logos.mjs
// Ids with no devicons slug keep no file; the UIs draw a monogram for them instead.

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const OUT = path.join(ROOT, 'packages', 'ui', 'assets', 'providers');
const BASE = 'https://devicons.io/devicons/icons';

/** Curated id → devicons slug (verified against the devicons search index). */
const SLUGS = {
  anthropic: 'anthropic-icon',
  openai: 'openai-icon',
  google: 'google-gemini',
  azure: 'microsoft-azure',
  'amazon-bedrock': 'aws-bedrock-icon',
  xai: 'xai',
  meta: 'meta-icon',
  zai: 'zai',
  deepseek: 'deepseek',
  nvidia: 'nvidia',
  minimax: 'minimax-icon',
  moonshotai: 'moonshot-icon',
  alibaba: 'alibaba-cloud-icon',
  cohere: 'cohere-icon',
  cerebras: 'cerebras-icon',
  digitalocean: 'digital-ocean',
  'fireworks-ai': 'fireworks',
  groq: 'groq',
  huggingface: 'hugging-face-icon',
  mistral: 'mistral-ai-icon',
  'ollama-cloud': 'ollama-icon',
  openrouter: 'openrouter-icon',
  vultr: 'vultr-icon',
  venice: 'venice-icon',
  vercel: 'vercel',
  opencode: 'opencode-icon',
  togetherai: 'together',
  'github-copilot': 'github-copilot',
  chatgpt: 'openai-icon',
  'claude-agent': 'claude-icon',
  'opencode-go': 'opencode-icon',
  lmstudio: 'lm-studio-icon',
  vllm: 'vllm-icon',
  'google-ultra': 'google-gemini',
  ollama: 'ollama-icon',
  // The square Google "G" (devicons `google-original`) for small tiles: the `google-gemini`
  // wordmark (viewBox 600x135) is unreadable at 9-18px. devicons.io's CDN does not serve
  // `google-original` (verified 404), so this one comes from the devicons GitHub mirror.
  'google-g': 'google-original',
  // Search services (Hub -> Search services).
  brave: 'brave',
  duckduckgo: 'duckduckgo',
  bing: 'bing',
  exa: 'exa-color',
  tavily: 'tavily-color',
  searchapi: 'searchapi',
};

/** Marks devicons has not: lobe-icons (https://github.com/lobehub/lobe-icons), MIT licensed. */
const LOBE = 'https://unpkg.com/@lobehub/icons-static-svg@1.107.0/icons';

/** Full URLs for slugs the devicons.io CDN does not serve (verified reachable before use). */
const URL_OVERRIDES = {
  'google-g': 'https://cdn.jsdelivr.net/gh/devicons/devicon@latest/icons/google/google-original.svg',
  exa: `${LOBE}/exa-color.svg`,
  tavily: `${LOBE}/tavily-color.svg`,
  searchapi: `${LOBE}/searchapi.svg`,
};
// No mark in either set: chutes, orcarouter, siliconflow, xiaomi, and the search services
// serper, serpapi, dataforseo, brightdata (monogram fallback).

fs.mkdirSync(OUT, { recursive: true });
const only = process.argv[2];
let ok = 0;
let failed = [];
for (const [id, slug] of Object.entries(SLUGS)) {
  if (only && only !== id) continue;
  const url = URL_OVERRIDES[id] || `${BASE}/${slug}.svg`;
  try {
    const response = await fetch(url, { headers: { 'user-agent': 'mimi-provider-logos' } });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    const svg = await response.text();
    if (!svg.includes('<svg')) throw new Error('not an SVG');
    fs.writeFileSync(path.join(OUT, `${id}.svg`), svg.endsWith('\n') ? svg : `${svg}\n`);
    ok++;
    console.log(`ok      ${id}.svg (${slug})`);
  } catch (error) {
    failed.push(`${id} (${slug}): ${error.message}`);
    console.log(`FAILED  ${id}.svg (${slug}): ${error.message}`);
  }
}
console.log(`\nlogos: ${ok} written to packages/ui/assets/providers, ${failed.length} failed`);
if (failed.length > 0) process.exitCode = 1;
