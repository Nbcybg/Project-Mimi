#!/usr/bin/env node
/**
 * For someone who publishes a pack catalog (MIMI_PACK_CATALOG_URL).
 *
 *   node scripts/pack-catalog.mjs keygen <folder>          a new Ed25519 key pair
 *   node scripts/pack-catalog.mjs sign <catalog.json> <private-key.pem>
 *                                                          writes <catalog.json>.sig
 *   node scripts/pack-catalog.mjs verify <catalog.json> <public key: file or base64>
 *
 * The signature is over the exact bytes of the file: serve the two files as they are.
 * A signed catalog needs a whole number "serial" that grows with every release.
 * Keep the private key out of every repository.
 */
import { createPrivateKey, createPublicKey, generateKeyPairSync, sign, verify } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';

const fail = (message) => {
  console.error(message);
  process.exit(1);
};
const [command, first, second] = process.argv.slice(2);

const rawPublic = (key) => Buffer.from(key.export({ format: 'jwk' }).x, 'base64url').toString('base64');

function readCatalog(file) {
  const bytes = fs.readFileSync(file);
  let index;
  try {
    index = JSON.parse(bytes.toString('utf8'));
  } catch (error) {
    fail(`${file} is not JSON: ${error.message}`);
  }
  if (!Array.isArray(index?.packs)) fail(`${file}: expected {"serial": 1, "packs": [...]}`);
  if (!Number.isSafeInteger(index.serial) || index.serial < 0) fail(`${file}: "serial" must be a whole number, larger in every release`);
  return { bytes, index };
}

if (command === 'keygen' && first) {
  const privateFile = path.join(first, 'pack-catalog-private.pem');
  const publicFile = path.join(first, 'pack-catalog-public.pem');
  if (fs.existsSync(privateFile) || fs.existsSync(publicFile)) fail(`${first} already has a key; it is not replaced`);
  fs.mkdirSync(first, { recursive: true });
  const { privateKey, publicKey } = generateKeyPairSync('ed25519');
  fs.writeFileSync(privateFile, privateKey.export({ type: 'pkcs8', format: 'pem' }), { mode: 0o600 });
  fs.writeFileSync(publicFile, publicKey.export({ type: 'spki', format: 'pem' }));
  console.log(`private key: ${privateFile}  (keep it secret)`);
  console.log(`public key:  ${publicFile}`);
  console.log(`give users:  MIMI_PACK_CATALOG_KEY=${rawPublic(publicKey)}`);
} else if (command === 'sign' && first && second) {
  const { bytes, index } = readCatalog(first);
  const key = createPrivateKey(fs.readFileSync(second));
  if (key.asymmetricKeyType !== 'ed25519') fail('the private key must be Ed25519');
  fs.writeFileSync(`${first}.sig`, `${sign(null, bytes, key).toString('base64')}\n`);
  console.log(`signed serial ${index.serial} with ${index.packs.length} packs -> ${first}.sig`);
  console.log(`MIMI_PACK_CATALOG_KEY=${rawPublic(createPublicKey(key))}`);
} else if (command === 'verify' && first && second) {
  const { bytes, index } = readCatalog(first);
  const text = fs.existsSync(second) ? fs.readFileSync(second, 'utf8') : second;
  const key = text.includes('BEGIN')
    ? createPublicKey(text)
    : createPublicKey({ key: { kty: 'OKP', crv: 'Ed25519', x: Buffer.from(text.trim(), 'base64').toString('base64url') }, format: 'jwk' });
  const signature = Buffer.from(fs.readFileSync(`${first}.sig`, 'utf8').trim(), 'base64');
  if (!verify(null, bytes, key, signature)) fail('the signature does NOT match');
  console.log(`ok: serial ${index.serial}, ${index.packs.length} packs`);
} else {
  fail('use: keygen <folder> | sign <catalog.json> <private-key.pem> | verify <catalog.json> <public key>');
}
