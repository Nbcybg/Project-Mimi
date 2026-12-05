import { createHash, createPublicKey, type KeyObject, verify } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import type { PackCatalogStatus } from '@mimi/shared';
import { assertPublicUrl } from '../workflows/net-guard.ts';
import { type MimiPack, parsePackList } from './packs.ts';

/**
 * The remote pack catalog (`MIMI_PACK_CATALOG_URL`). With `MIMI_PACK_CATALOG_KEY` set,
 * the publisher signs the exact bytes of the index (Ed25519, base64, at `<url>.sig`) and
 * numbers each release with `serial`; an index that is unsigned, wrongly signed or older
 * than one already seen is not used. Without a key the index is taken over https as before,
 * and the screens say it is not signed.
 */

const MAX_CATALOG_BYTES = 4 * 1024 * 1024;
const MAX_SIGNATURE_BYTES = 1024;
const TIMEOUT_MS = 5000;

/** An Ed25519 public key: PEM, or the 32 raw bytes in base64. */
export function catalogKey(value: string): KeyObject {
  const text = value.trim().replace(/\\n/g, '\n');
  let key: KeyObject;
  if (text.startsWith('-----BEGIN')) key = createPublicKey(text);
  else {
    const raw = Buffer.from(text, 'base64');
    if (raw.length !== 32) throw new Error('MIMI_PACK_CATALOG_KEY must be an Ed25519 public key: PEM, or its 32 bytes in base64');
    key = createPublicKey({ key: { kty: 'OKP', crv: 'Ed25519', x: raw.toString('base64url') }, format: 'jwk' });
  }
  if (key.asymmetricKeyType !== 'ed25519') throw new Error('MIMI_PACK_CATALOG_KEY must be an Ed25519 key');
  return key;
}

export function signatureUrl(url: URL): URL {
  const out = new URL(url);
  out.pathname = `${out.pathname}.sig`;
  return out;
}

async function download(url: URL, limit: number, fetchFn: typeof fetch): Promise<Buffer> {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), TIMEOUT_MS);
  try {
    const response = await fetchFn(url, { signal: controller.signal, headers: { accept: 'application/json' } });
    if (!response.ok) throw new Error(`${url.pathname} answered HTTP ${response.status}`);
    const data = Buffer.from(await response.arrayBuffer());
    if (data.length > limit) throw new Error(`${url.pathname} is too large`);
    return data;
  } finally {
    clearTimeout(timer);
  }
}

/** The newest `serial` accepted per publisher key and address, so an old index cannot be replayed. */
function readSeen(file: string): Record<string, number> {
  try {
    return JSON.parse(fs.readFileSync(file, 'utf8')) as Record<string, number>;
  } catch {
    return {};
  }
}

export interface LoadedCatalog {
  packs: MimiPack[];
  status: PackCatalogStatus;
}

export async function loadRemoteCatalog(
  env: NodeJS.ProcessEnv,
  options: { stateFile: string; reserved?: Iterable<string>; fetch?: typeof fetch },
): Promise<LoadedCatalog> {
  const address = env.MIMI_PACK_CATALOG_URL?.trim();
  if (!address) return { packs: [], status: { configured: false, signed: false } };
  const keyText = env.MIMI_PACK_CATALOG_KEY?.trim();
  const fetchFn = options.fetch ?? fetch;
  const status: PackCatalogStatus = { configured: true, signed: false, checkedAt: new Date().toISOString() };
  try {
    const url = new URL(address);
    if (url.protocol !== 'https:') throw new Error('MIMI_PACK_CATALOG_URL must use https');
    // The catalog is fetched on the real transport: its address must be public, like a pack URL.
    if (!options.fetch) {
      try {
        await assertPublicUrl(url.toString());
      } catch {
        throw new Error('MIMI_PACK_CATALOG_URL must be on the public internet, not this machine\'s network');
      }
    }
    status.host = url.host;
    const key = keyText ? catalogKey(keyText) : undefined;
    const bytes = await download(url, MAX_CATALOG_BYTES, fetchFn);
    if (key) {
      const signature = Buffer.from((await download(signatureUrl(url), MAX_SIGNATURE_BYTES, fetchFn)).toString('utf8').trim(), 'base64');
      if (signature.length !== 64 || !verify(null, bytes, key, signature)) throw new Error('the signature does not match MIMI_PACK_CATALOG_KEY');
    }
    const index = JSON.parse(bytes.toString('utf8')) as unknown;
    let commit: (() => void) | undefined;
    if (key) {
      const serial = (index as { serial?: unknown })?.serial;
      if (!Number.isSafeInteger(serial) || (serial as number) < 0) throw new Error('a signed catalog needs a whole number "serial" that grows with each release');
      const id = createHash('sha256').update(`${key.export({ type: 'spki', format: 'pem' })}\n${url.href}`).digest('hex');
      const seen = readSeen(options.stateFile);
      if (seen[id] !== undefined && (serial as number) < seen[id]!) {
        throw new Error(`this catalog (serial ${String(serial)}) is older than one already seen (serial ${seen[id]})`);
      }
      commit = () => {
        fs.mkdirSync(path.dirname(options.stateFile), { recursive: true });
        fs.writeFileSync(options.stateFile, `${JSON.stringify({ ...seen, [id]: serial }, null, 2)}\n`);
      };
      status.signed = true;
      status.serial = serial as number;
    }
    const result = parsePackList(index, options.reserved);
    commit?.();
    if (result.errors.length > 0) status.error = result.errors.slice(0, 5).join('; ');
    return { packs: result.packs, status };
  } catch (error) {
    status.signed = false;
    status.error = (error as Error).message.slice(0, 500);
    return { packs: [], status };
  }
}
