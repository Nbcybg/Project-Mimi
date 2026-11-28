import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { test } from 'node:test';
import { PACK_CATALOG } from '../packs/catalog.ts';
import { fetchPackText, parsePack, parsePackList } from '../packs/packs.ts';

test('packs: the catalog parses as packs and every OpenAPI connector is https', () => {
  assert.ok(PACK_CATALOG.length >= 3);
  for (const pack of PACK_CATALOG) {
    const parsed = parsePack(JSON.stringify(pack));
    assert.equal(parsed.id, pack.id);
    assert.equal(parsed.workflows?.length, pack.workflows?.length);
    for (const connector of pack.connectors ?? []) {
      assert.match(String((connector.openapi.servers as Array<{ url: string }>)[0]!.url), /^https:\/\//);
    }
  }
  assert.equal(new Set(PACK_CATALOG.map((pack) => pack.id)).size, PACK_CATALOG.length);
});

test('packs: malformed pack files are refused with a reason', () => {
  const base = { format: 1, id: 'demo', name: 'Demo', description: 'Demo pack' };
  assert.throws(() => parsePack('{ nope'), /not valid JSON/);
  assert.throws(() => parsePack('[]'), /JSON object/);
  assert.throws(() => parsePack(JSON.stringify({ ...base, format: 2 })), /unknown pack format/);
  assert.throws(() => parsePack(JSON.stringify({ ...base, id: 'Bad Id' })), /"id"/);
  assert.throws(() => parsePack(JSON.stringify({ ...base, description: '' })), /required/);
  assert.throws(() => parsePack(JSON.stringify({ ...base, agents: [{ name: 'overseer' }] })), /agents\[0\]: invalid name/);
  assert.throws(() => parsePack(JSON.stringify({ ...base, agents: Array.from({ length: 9 }, (_, index) => ({ name: `a${index}` })) })), /at most 8 agents/);
  assert.throws(() => parsePack(JSON.stringify({ ...base, connectors: [{ key: 'x' }] })), /"openapi"/);
  assert.throws(() => parsePack(JSON.stringify({ ...base, workflows: [{ name: 'w', agent: 'mimi', nodes: [] }] })), /trigger/);
  // Credential links other than plain https are dropped, the item stays.
  const parsed = parsePack(JSON.stringify({ ...base, credentials: [{ kind: 'secret', key: 'K', label: 'Key', url: 'javascript:alert(1)' }, { kind: 'nope', key: 'x', label: 'x' }] }));
  assert.deepEqual(parsed.credentials, [{ kind: 'secret', key: 'K', label: 'Key' }]);
});

test('packs: a remote catalog is an array or { packs }, with duplicate and broken entries reported', () => {
  const pack = { format: 1, id: 'remote-one', name: 'Remote', description: 'From a catalog' };
  const wrapped = parsePackList({ packs: [pack] }, ['builtin']);
  assert.deepEqual(wrapped.packs.map((entry) => entry.id), ['remote-one']);
  assert.deepEqual(wrapped.errors, []);

  const duplicate = parsePackList([pack, pack], []);
  assert.deepEqual(duplicate.packs.map((entry) => entry.id), ['remote-one']);
  assert.match(duplicate.errors.join('\n'), /already in the catalog/);

  const reserved = parsePackList([pack], ['remote-one']);
  assert.deepEqual(reserved.packs, []);
  assert.match(reserved.errors.join('\n'), /already in the catalog/);

  assert.match(parsePackList({ nope: true }).errors.join('\n'), /JSON array/);
  assert.match(parsePackList([{ format: 1, id: 'bad id' }]).errors.join('\n'), /packs\[0\]/);
});

test('packs: a pack URL is downloaded, checked against sha256 and refused when not https', async () => {
  const body = JSON.stringify({ format: 1, id: 'from-url', name: 'From URL', description: 'A pack from a link' });
  const sha256 = createHash('sha256').update(body, 'utf8').digest('hex');
  const fakeFetch = (async () => new Response(body, { status: 200 })) as unknown as typeof fetch;
  assert.equal(await fetchPackText('https://example.com/pack.json', undefined, fakeFetch), body);
  assert.equal(await fetchPackText('https://example.com/pack.json', sha256, fakeFetch), body, 'the hash of the exact bytes');
  await assert.rejects(fetchPackText('https://example.com/pack.json', 'deadbeef', fakeFetch), /sha256 mismatch: the URL serves a pack that hashes to/);
  await assert.rejects(fetchPackText('http://example.com/pack.json', undefined, fakeFetch), /must use https/);
  await assert.rejects(fetchPackText('not a url', undefined, fakeFetch), /is not a URL/);
  const large = (async () => new Response('x'.repeat(5 * 1024 * 1024), { status: 200 })) as unknown as typeof fetch;
  await assert.rejects(fetchPackText('https://example.com/big.json', undefined, large), /larger than 4 MB/);
  const broken = (async () => new Response('missing', { status: 404 })) as unknown as typeof fetch;
  await assert.rejects(fetchPackText('https://example.com/gone.json', undefined, broken), /HTTP 404/);
});
