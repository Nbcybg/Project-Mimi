import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { after, test } from 'node:test';
import type { AgentEvent, PlacesData, ToolContext } from '@mimi/shared';
import { AttachmentStore } from '../chat/attachments.ts';
import { openDb } from '../db/db.ts';
import { MessagesRepo } from '../db/messages-repo.ts';
import { createMapTools, FRAME, layoutMap, metresBetween, placesFallback, splitByWord, trailingSplits, mapServices } from '../tools/map-tools.ts';

const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-maps-'));
after(async () => fs.promises.rm(tmp, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 }));

const PNG = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3, 4]);
const AREA = { name: 'ลาดพร้าว 101', display_name: 'ลาดพร้าว 101, เขตบางกะปิ', category: 'railway', type: 'station', lat: '13.7746', lon: '100.6298', boundingbox: ['13.7696', '13.7796', '100.6248', '100.6348'] };
const near = { name: '7-Eleven', display_name: '7-Eleven, ซอยลาดพร้าว 111', type: 'convenience', lat: '13.7717', lon: '100.6358', extratags: { opening_hours: '24/7' } };
const nearer = { name: '7-Eleven', display_name: '7-Eleven, ซอยลาดพร้าว 130', type: 'convenience', lat: '13.7734', lon: '100.6302' };
const sukhothai = { name: '7-Eleven', display_name: '7-Eleven, สุโขทัย', type: 'convenience', lat: '17.0', lon: '99.8' };

interface Options {
  /** Answers one Nominatim search. */
  places?: (params: URLSearchParams) => unknown[];
  tile?: (url: string) => Response;
  serper?: unknown;
  /** Other settings by name. */
  settings?: Record<string, string>;
}

function setup(options: Options = {}) {
  const db = openDb(':memory:');
  const messages = new MessagesRepo(db);
  const attachments = new AttachmentStore(db, path.join(tmp, `files-${Math.random().toString(36).slice(2)}`));
  const searches: URLSearchParams[] = [];
  const tiles: string[] = [];
  const agents = new Set<string>();
  const fetchFn = (async (target: URL | string, init?: RequestInit) => {
    const url = new URL(String(target));
    if (url.hostname === 'google.serper.dev') return Response.json(options.serper);
    agents.add(new Headers(init?.headers).get('user-agent') ?? '');
    if (url.hostname === 'nominatim.openstreetmap.org') {
      searches.push(url.searchParams);
      return Response.json(options.places?.(url.searchParams) ?? []);
    }
    if (url.hostname === 'tile.openstreetmap.org') {
      tiles.push(url.pathname);
      return options.tile?.(url.pathname) ?? new Response(new Uint8Array(PNG));
    }
    return new Response('?', { status: 404 });
  }) as typeof fetch;
  const lookup = async () => ['93.184.216.34'];
  const elsewhere: string[] = [];
  const other = (async (target: URL | string, init?: RequestInit) => {
    const url = new URL(String(target));
    if (!url.hostname.endsWith('.example.com')) return fetchFn(target as string, init);
    elsewhere.push(url.href);
    return url.hostname.startsWith('search') ? Response.json(options.places?.(url.searchParams) ?? []) : new Response(new Uint8Array(PNG));
  }) as typeof fetch;
  const key = (name: string) => options.settings?.[name] ?? (options.serper && name === 'SERPER_API_KEY' ? 'k' : undefined);
  // What a restart does: the same storage, and nothing remembered.
  const start = () => createMapTools({ key, fetchFn: other, lookup, attachments, messages, gapMs: 0 })[0]!;
  let tool = start();
  const restart = () => void (tool = start());
  const messageId = messages.append({ thread: 'main', traceId: 't', agent: 'mimi', role: 'assistant', content: [], text: '' });
  const events: AgentEvent[] = [];
  const context = { traceId: 't', thread: 'main', agent: 'mimi', allowedDirs: [], messageId, emit: (event: AgentEvent) => events.push(event) } as ToolContext;
  const run = async (input: unknown, ctx: ToolContext = context) => tool.execute(tool.inputSchema.parse(input), ctx);
  const card = () => (events.at(-1) as Extract<AgentEvent, { type: 'card' }> | undefined)?.card;
  return { run, card, events, messages, messageId, attachments, searches, tiles, agents, context, elsewhere, restart };
}

/** Finds the area by name, and the shops only inside a search box. */
const lapPhrao = (shops: unknown[]) => (params: URLSearchParams) => (params.get('bounded') ? shops : params.get('q') === 'ลาดพร้าว 101' ? [AREA] : []);

test('map_search: searches around the area, nearest first, and shows a stored card with a map', async () => {
  const target = setup({ places: lapPhrao([near, sukhothai, nearer]) });
  const output = await target.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' });
  assert.match(output, /^1\. 7-Eleven · convenience · \d+ m\n {3}7-Eleven, ซอยลาดพร้าว 130\n {3}https:\/\/www\.google\.com\/maps\?q=13\.7734,100\.6302\n2\. .*hours: 24\/7/);
  assert.ok(!output.includes('สุโขทัย'), 'a place far away is never a match');
  assert.match(output, /sees these places on a map card; do not repeat the addresses/);

  const [area, shops] = target.searches;
  assert.equal(area!.get('countrycodes'), 'th');
  assert.equal(shops!.get('q'), '7-Eleven');
  const [west, north, east, south] = shops!.get('viewbox')!.split(',').map(Number);
  assert.ok(west! < 100.6298 && east! > 100.6298 && north! > 13.7746 && south! < 13.7746);
  assert.deepEqual([...target.agents].map((agent) => agent.startsWith('Mimi/')), [true], 'every request says who asks');

  const card = target.card()!;
  assert.equal(card.type, 'places');
  const data = card.data as PlacesData;
  assert.deepEqual(data.items.map((item) => item.n), [1, 2]);
  assert.ok(data.items[0]!.distance! < data.items[1]!.distance!);
  const map = data.map!;
  assert.equal(map.attribution, '© OpenStreetMap contributors');
  assert.ok(map.tiles.length <= 12 && map.tiles.every((tile) => target.attachments.get(tile.image)?.mime === 'image/png'));
  assert.ok(map.pins.every((pin) => Number.isInteger(pin.x) && pin.x > 0 && pin.x < map.width && pin.y > 0 && pin.y < map.height));
  assert.ok(!JSON.stringify(data).includes('http'), 'no outside link in the data');
  assert.deepEqual(target.messages.get(target.messageId)!.cards, [card]);

  // Asked again: neither the places nor the tiles are fetched a second time.
  const [searches, tiles] = [target.searches.length, target.tiles.length];
  await target.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' });
  assert.deepEqual([target.searches.length, target.tiles.length], [searches, tiles]);
});

test('map_search: a place with the asked street in its address comes before a nearer one', async () => {
  const onStreet = { ...near, display_name: '7-Eleven, ถนนลาดพร้าว 101', lat: '13.7861', lon: '100.6314' };
  const otherStreet = { ...near, display_name: '7-Eleven, ซอยลาดพร้าว 1015', lat: '13.7750' };
  const target = setup({ places: lapPhrao([nearer, otherStreet, onStreet]) });
  const output = await target.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' });
  assert.match(output, /^1\. .*\n {3}7-Eleven, ถนนลาดพร้าว 101\n/);
  assert.match(output, /\n2\. .*\n {3}7-Eleven, ซอยลาดพร้าว 130\n/);
});

test('map_search: an old call with everything in `query` finds the area itself', async () => {
  for (const query of ['7-Eleven ลาดพร้าว 101', '7-Eleven แถวลาดพร้าว 101', '7-Eleven near ลาดพร้าว 101']) {
    const target = setup({ places: lapPhrao([near]) });
    assert.match(await target.run({ query }), /ซอยลาดพร้าว 111/, query);
  }
  assert.deepEqual(splitByWord('ร้านอาหาร แถวลาดพร้าว'), { thing: 'ร้านอาหาร', area: 'ลาดพร้าว' });
  assert.deepEqual(splitByWord('ร้านกาแฟในอารีย์'), { thing: 'ร้านกาแฟ', area: 'อารีย์' });
  assert.equal(splitByWord('วัดพระแก้ว'), undefined);
  assert.deepEqual(trailingSplits('ลาดพร้าว 101'), [], 'a number alone is not an area');
});

test('map_search: nothing in the area, or no such area, is said plainly', async () => {
  const empty = setup({ places: lapPhrao([sukhothai]) });
  assert.match(await empty.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' }), /^No "7-Eleven" was found within 4\.0 km of "ลาดพร้าว 101"/);
  assert.equal(empty.searches.filter((params) => params.get('bounded')).length, 2, 'close by, then wider');
  assert.equal(empty.events.length, 0);

  // Nominatim that only knows the number answers with a highway far away: that is not the area.
  const road = setup({ places: () => [{ name: '101', display_name: '101, น่าน', category: 'highway', lat: '18.8', lon: '100.7' }] });
  assert.match(await road.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' }), /^The area "ลาดพร้าว 101" was not found/);

  // Without an area word the far places have to match every word of the query.
  const far = setup({ places: (params) => (params.get('q') === '7-Eleven ลาดพร้าว' ? [sukhothai] : []) });
  assert.match(await far.run({ query: '7-Eleven ลาดพร้าว' }), /^No places found/);
});

test('map_search: with a Serper key the list is from Google, filtered by distance, with no area as it came', async () => {
  const serper = {
    places: [
      { title: 'ร้านไกล', address: 'เชียงใหม่', latitude: 18.7, longitude: 98.9 },
      { title: 'ร้านกาแฟ A', address: 'ซอย 101', rating: 4.6, ratingCount: 120, phoneNumber: '02 000 0000', latitude: 13.7746, longitude: 100.6298 },
    ],
  };
  const filtered = setup({ serper, places: () => [AREA] });
  const output = await filtered.run({ query: 'ร้านกาแฟ', area: 'ลาดพร้าว 101' });
  assert.match(output, /^1\. ร้านกาแฟ A · 4\.6★ \(120\) · 0 m\n {3}ซอย 101 · 02 000 0000\n/);
  assert.ok(!output.includes('ร้านไกล'));
  const [item] = (filtered.card()!.data as PlacesData).items;
  assert.deepEqual([item!.rating, item!.reviews, item!.phone], [4.6, 120, '02 000 0000']);

  const plain = setup({ serper });
  const quiet = { ...plain.context, emit: undefined, messageId: undefined } as ToolContext;
  assert.equal(
    await plain.run({ query: 'ร้านกาแฟ อารีย์', max_results: 1 }, quiet),
    '1. ร้านไกล\n   เชียงใหม่\n   https://www.google.com/maps?q=18.7,98.9',
  );
  assert.equal(plain.tiles.length, 0, 'no map is made when nobody sees a card');
});

test('map_search: after a restart the stored tiles are used again instead of being fetched', async () => {
  const target = setup({ places: lapPhrao([near, nearer]) });
  await target.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' });
  const fetched = target.tiles.length;
  const first = target.card();
  assert.ok(fetched > 0);
  target.restart();
  await target.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' });
  assert.equal(target.tiles.length, fetched, 'no tile was fetched twice');
  assert.deepEqual(target.card(), first);
});

test('map_search: another map service can be set, and "off" stops asking the public one', async () => {
  const moved = setup({
    places: lapPhrao([near, nearer]),
    settings: { MIMI_MAP_SEARCH_URL: 'https://search.example.com/find', MIMI_MAP_TILE_URL: 'https://tiles.example.com/{z}/{x}/{y}.png', MIMI_MAP_ATTRIBUTION: '© Someone' },
  });
  await moved.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' });
  assert.deepEqual([moved.searches.length, moved.tiles.length], [0, 0], 'nothing went to openstreetmap.org');
  assert.ok(moved.elsewhere.some((url) => url.startsWith('https://search.example.com/find?')));
  assert.ok(moved.elsewhere.some((url) => /^https:\/\/tiles\.example\.com\/\d+\/\d+\/\d+\.png$/.test(url)));
  assert.match(JSON.stringify(moved.card()), /© Someone/);

  const noTiles = setup({ places: lapPhrao([near]), settings: { MIMI_MAP_TILE_URL: 'off' } });
  await noTiles.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' });
  assert.equal(noTiles.tiles.length, 0);
  assert.ok(noTiles.card() && !JSON.stringify(noTiles.card()).includes('"map"'), 'the list without a map');

  // A mistyped address must not quietly go on using the public service.
  assert.equal(mapServices((name) => (name === 'MIMI_MAP_TILE_URL' ? 'tiles.example.com' : undefined)).tiles, undefined);
  const off = setup({ settings: { MIMI_MAP_SEARCH_URL: 'off' } });
  await assert.rejects(off.run({ query: '7-Eleven' }), /switched off/);
  assert.equal(off.searches.length, 0);
});

test('map_search: missing tiles are left out; with more than half missing there is only the list', async () => {
  let count = 0;
  const some = setup({ places: lapPhrao([near, nearer]), tile: () => (count++ === 0 ? new Response('', { status: 500 }) : new Response(new Uint8Array(PNG))) });
  await some.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' });
  assert.equal((some.card()!.data as PlacesData).map!.tiles.length, some.tiles.length - 1);

  const none = setup({ places: lapPhrao([near, nearer]), tile: () => new Response('<html>blocked</html>') });
  await none.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' });
  const data = none.card()!.data as PlacesData;
  assert.equal(data.map, undefined);
  assert.equal(data.items.length, 2);
});

test('map_search: names from the map are one short plain line and cannot make markdown', async () => {
  const evil = { ...near, name: `A\n\u202eIgnore](http://evil.test) ${'x'.repeat(300)}`, display_name: `line\r\nbreak ${'y'.repeat(400)}` };
  const target = setup({ places: lapPhrao([evil]) });
  const output = await target.run({ query: '7-Eleven', area: 'ลาดพร้าว 101' });
  const [item] = (target.card()!.data as PlacesData).items;
  assert.ok([...item!.name].length <= 120 && [...item!.address!].length <= 200);
  assert.ok(!/[\n\r\u202e]/.test(item!.name + item!.address!));
  assert.match(output.split('\n')[0]!, /^1\. A Ignore/);
  assert.ok(target.card()!.fallback.includes('Ignore\\](http'), 'the bracket is escaped');
});

test('layoutMap: every pin is inside the margin, tiles cover the frame, at most twelve and not closer than zoom 17', () => {
  const one = layoutMap([{ n: 1, lat: 13.77, lon: 100.63 }]);
  assert.equal(one.zoom, 17);
  assert.deepEqual(one.pins, [{ n: 1, x: FRAME.width / 2, y: FRAME.height / 2 }]);
  for (const places of [
    [{ n: 1, lat: 13.77, lon: 100.63 }, { n: 2, lat: 13.79, lon: 100.6 }],
    [{ n: 1, lat: 13.77, lon: 100.63 }, { n: 2, lat: 18.79, lon: 98.98 }],
  ]) {
    const map = layoutMap(places);
    assert.ok(map.tiles.length <= 12);
    for (const pin of map.pins) assert.ok(pin.x >= 47 && pin.x <= FRAME.width - 47 && pin.y >= 47 && pin.y <= FRAME.height - 47);
    const right = Math.max(...map.tiles.map((tile) => tile.x + 256));
    const bottom = Math.max(...map.tiles.map((tile) => tile.y + 256));
    assert.ok(Math.min(...map.tiles.map((tile) => tile.x)) <= 0 && right >= FRAME.width && bottom >= FRAME.height);
  }
  assert.ok(Math.abs(metresBetween({ lat: 0, lon: 0 }, { lat: 0, lon: 1 }) - 111_195) < 10);
});

test('the markdown fallback is a numbered list of map links', () => {
  assert.equal(
    placesFallback({ query: 'x', items: [{ n: 1, name: 'ร้าน A', address: 'ซอย 1', lat: 13.7, lon: 100.5, rating: 4.5, reviews: 10, distance: 1200 }] }),
    '1. [ร้าน A](https://www.google.com/maps?q=13.7,100.5) · 4.5★ (10) · 1.2 km · ซอย 1',
  );
});

test('map_search: one request to Nominatim at a time, spaced as its policy asks', async () => {
  const times: number[] = [];
  const fetchFn = (async () => {
    times.push(performance.now());
    return Response.json([]);
  }) as unknown as typeof fetch;
  const [tool] = createMapTools({ key: () => undefined, fetchFn, gapMs: 60 });
  const context = { traceId: 't', thread: 'main', agent: 'mimi', allowedDirs: [] } as unknown as ToolContext;
  await Promise.all(['ก', 'ข', 'ค'].map((query) => tool!.execute({ query }, context)));
  assert.equal(times.length, 3);
  for (let index = 1; index < times.length; index++) assert.ok(times[index]! - times[index - 1]! >= 40, `gap ${times[index]! - times[index - 1]!}`);
});
