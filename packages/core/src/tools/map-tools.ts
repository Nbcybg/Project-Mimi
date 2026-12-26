import { createHash } from 'node:crypto';
import type { CardView, PlaceItem, PlacesData, PlacesMap } from '@mimi/shared';
import { z } from 'zod';
import type { AttachmentStore } from '../chat/attachments.ts';
import type { MessagesRepo } from '../db/messages-repo.ts';
import { safeFetch, type Lookup } from '../workflows/net-guard.ts';
import { PUBLIC_AGENT } from '../version.ts';
import { cleanText, pictureMime, readLimited } from './card-tools.ts';
import { defineTool, type ToolContext, type ToolDefinition } from './registry.ts';

/**
 * `map_search`: finds places and shows them on a map card. The list comes from Serper (Google) when
 * there is a key, else from OpenStreetMap's Nominatim. The map picture is always made of OpenStreetMap
 * tiles, which the core downloads and stores: a client never loads anything from outside.
 */
export interface MapToolOptions {
  /** Looks up an API key by environment variable name, at call time. */
  key: (name: string) => string | undefined;
  /** Country and language of the search. */
  region?: { country: string; language: string };
  /** Where the tiles and the card are kept; without them the tool answers in text only. */
  attachments?: AttachmentStore;
  messages?: MessagesRepo;
  fetchFn?: typeof fetch;
  /** Test seam: resolves host names for the net guard. */
  lookup?: Lookup;
  /** Least time between two Nominatim requests; its policy allows one per second. */
  gapMs?: number;
  now?: () => number;
}

/** Nominatim and the OSM tile server both refuse a caller that does not say what it is (same name as in web-tools.ts). */
const AGENT = PUBLIC_AGENT;
const NOMINATIM_GAP_MS = 1_100;
const REQUEST_TIMEOUT_MS = 10_000;
/** All the searching of one call; the map gets its own, shorter time after it. */
const SEARCH_BUDGET_MS = 25_000;
const MAP_BUDGET_MS = 10_000;
const PLACE_CACHE_MS = 24 * 60 * 60 * 1000;
const PLACE_CACHE_MAX = 300;
const MAX_ANSWER_BYTES = 2 * 1024 * 1024;

/** How far from the middle of the area a place may be: close by first, then a bit wider. */
const NEAR_M = 1_500;
const WIDE_M = 4_000;
/** A whole city or province is searched over its own size, up to this. */
const MAX_AREA_M = 25_000;

export const FRAME = { width: 640, height: 360 } as const;
const TILE = 256;
const MARGIN = 48;
const MAX_ZOOM = 17;
const MAX_TILES = 12;
const MAX_TILE_BYTES = 1024 * 1024;
const TILE_CACHE_MAX = 2_000;
/** Streets change slowly, but a core that runs for months should not show the same tile for ever. */
const TILE_CACHE_MS = 30 * 24 * 60 * 60 * 1000;
const ATTRIBUTION = '© OpenStreetMap contributors';
const TILE_TEXT = 'Map tile';
const TILE_TYPES = ['png', 'jpeg', 'webp'] as const;

/**
 * The map services. OpenStreetMap's public servers ask that an app can change to another service, or stop using
 * theirs, without a new version of the app: these settings do that. "off" switches a service off.
 */
export interface MapServices {
  /** A Nominatim search address, e.g. https://nominatim.example.com/search */
  search: string | undefined;
  /** A tile address with {z}, {x} and {y}. */
  tiles: string | undefined;
  attribution: string;
}

export function mapServices(value: (name: string) => string | undefined): MapServices {
  const given = (name: string) => value(name)?.trim() || undefined;
  const web = (name: string, fallback: string, fits: (url: string) => boolean): string | undefined => {
    const url = given(name);
    if (!url) return fallback;
    if (url.toLowerCase() === 'off') return undefined;
    // A wrong address must not fall back: the setting is there to stop using the public service.
    return /^https?:\/\//i.test(url) && fits(url) ? url : undefined;
  };
  return {
    search: web('MIMI_MAP_SEARCH_URL', 'https://nominatim.openstreetmap.org/search', () => true),
    tiles: web('MIMI_MAP_TILE_URL', 'https://tile.openstreetmap.org/{z}/{x}/{y}.png', (url) => ['{z}', '{x}', '{y}'].every((part) => url.includes(part))),
    attribution: given('MIMI_MAP_ATTRIBUTION')?.slice(0, 200) ?? ATTRIBUTION,
  };
}

interface NominatimPlace {
  name?: string;
  display_name?: string;
  category?: string;
  type?: string;
  lat?: string;
  lon?: string;
  /** south, north, west, east */
  boundingbox?: string[];
  extratags?: Record<string, string> | null;
}

interface SerperPlace {
  title?: string;
  address?: string;
  rating?: number;
  ratingCount?: number;
  category?: string;
  phoneNumber?: string;
  latitude?: number;
  longitude?: number;
}

interface Point {
  lat: number;
  lon: number;
}

interface Area extends Point {
  name: string;
  /** How far from the middle a place may be, tried in this order. */
  radii: number[];
}

/** A place before it has its number; only one with a position can be on the card. */
type Found = Omit<PlaceItem, 'n' | 'lat' | 'lon'> & Partial<Point> & { cuisine?: string };

/** Words OpenStreetMap understands better in another form than the usual Thai one. */
const PLACE_WORDS: Array<[RegExp, string]> = [
  [/ร้านอาหาร|ที่กิน|ร้านข้าว/g, 'restaurant'],
  [/ร้านกาแฟ|คาเฟ่/g, 'cafe'],
  [/โรงพยาบาล/g, 'hospital'],
  [/ร้านขายยา/g, 'pharmacy'],
  [/ปั๊มน้ำมัน/g, 'fuel'],
  [/โรงแรม/g, 'hotel'],
  [/ธนาคาร/g, 'bank'],
  [/ห้างสรรพสินค้า|ห้าง/g, 'mall'],
  [/ร้านสะดวกซื้อ/g, 'convenience'],
  [/เซเว่น\s*-?\s*(อีเลฟเว่น)?/g, '7-Eleven'],
];

function inOsmWords(text: string): string {
  let changed = text;
  for (const [pattern, word] of PLACE_WORDS) changed = changed.replace(pattern, ` ${word} `);
  return changed.replace(/\s+/g, ' ').trim();
}

/** Metres between two points. */
export function metresBetween(a: Point, b: Point): number {
  const rad = Math.PI / 180;
  const h = Math.sin(((b.lat - a.lat) * rad) / 2) ** 2 + Math.cos(a.lat * rad) * Math.cos(b.lat * rad) * Math.sin(((b.lon - a.lon) * rad) / 2) ** 2;
  return 2 * 6_371_000 * Math.asin(Math.min(1, Math.sqrt(h)));
}

/** "the thing near the area", when the query says so with a word like "แถว" or "near". */
export function splitByWord(query: string): { thing: string; area: string } | undefined {
  const match =
    /^(.+?)\s*(?:แถวๆ|แถว|ย่าน|ใกล้ๆ|ใกล้กับ|ใกล้|บริเวณ)\s*(.+)$/u.exec(query) ??
    /^(.+?)\s+(?:near|around|in|at)\s+(.+)$/iu.exec(query) ??
    // "ใน" is also part of other words, so it needs something of some length before it.
    /^(.{4,}?)\s*ใน\s*(.{2,})$/u.exec(query);
  return match ? { thing: match[1]!.trim(), area: match[2]!.trim() } : undefined;
}

/** Without such a word the area is usually what follows the thing: "7-Eleven ลาดพร้าว 101". At most three ways to cut it. */
export function trailingSplits(query: string): Array<{ thing: string; area: string }> {
  const words = query.trim().split(/\s+/);
  const splits: Array<{ thing: string; area: string }> = [];
  for (let at = 1; at < words.length && splits.length < 3; at++) {
    const area = words.slice(at).join(' ');
    // "101" alone names a road number anywhere in the country, not an area.
    if (/\p{L}/u.test(area)) splits.push({ thing: words.slice(0, at).join(' '), area });
  }
  return splits;
}

const project = (point: Point, zoom: number): { x: number; y: number } => {
  const size = TILE * 2 ** zoom;
  // The projection ends short of the poles.
  const sin = Math.sin((Math.max(-85.05, Math.min(85.05, point.lat)) * Math.PI) / 180);
  return { x: ((point.lon + 180) / 360) * size, y: (0.5 - Math.log((1 + sin) / (1 - sin)) / (4 * Math.PI)) * size };
};

export interface MapLayout {
  zoom: number;
  /** `tx`/`ty` name the tile on the server; `x`/`y` is its corner in the frame. */
  tiles: Array<{ tx: number; ty: number; x: number; y: number }>;
  pins: Array<{ n: number; x: number; y: number }>;
}

/** The closest zoom at which every pin fits in the frame with a margin, and the tiles that cover the frame. */
export function layoutMap(places: Array<Point & { n: number }>): MapLayout {
  let zoom = MAX_ZOOM;
  let points = places.map((place) => project(place, zoom));
  const span = (axis: 'x' | 'y') => Math.max(...points.map((p) => p[axis])) - Math.min(...points.map((p) => p[axis]));
  while (zoom > 0 && (span('x') > FRAME.width - 2 * MARGIN || span('y') > FRAME.height - 2 * MARGIN)) {
    zoom--;
    points = places.map((place) => project(place, zoom));
  }
  const middle = (axis: 'x' | 'y') => (Math.max(...points.map((p) => p[axis])) + Math.min(...points.map((p) => p[axis]))) / 2;
  const left = Math.round(middle('x') - FRAME.width / 2);
  const top = Math.round(middle('y') - FRAME.height / 2);
  const count = 2 ** zoom;
  const tiles: MapLayout['tiles'] = [];
  for (let ty = Math.floor(top / TILE); ty * TILE < top + FRAME.height; ty++) {
    if (ty < 0 || ty >= count) continue;
    for (let tx = Math.floor(left / TILE); tx * TILE < left + FRAME.width; tx++) {
      tiles.push({ tx: ((tx % count) + count) % count, ty, x: tx * TILE - left, y: ty * TILE - top });
    }
  }
  return {
    zoom,
    tiles: tiles.slice(0, MAX_TILES),
    pins: places.map((place, index) => ({ n: place.n, x: Math.round(points[index]!.x - left), y: Math.round(points[index]!.y - top) })),
  };
}

const mapLink = (place: Point): string => `https://www.google.com/maps?q=${place.lat},${place.lon}`;
const distanceText = (metres: number): string => (metres < 1000 ? `${metres} m` : `${(metres / 1000).toFixed(1)} km`);
/** Names come from other people: they must not become a link, a picture or a heading in the markdown. */
const markdownText = (value: string): string => value.replace(/[\\`*_[\]<>#|~!]/g, '\\$&');

/** The card as markdown, for a client that does not know the component. */
export function placesFallback(data: PlacesData): string {
  return data.items
    .map((item) => {
      const details = [
        item.rating !== undefined ? `${item.rating}★${item.reviews !== undefined ? ` (${item.reviews})` : ''}` : '',
        item.distance !== undefined ? distanceText(item.distance) : '',
        item.address ? markdownText(item.address) : '',
        item.hours ? markdownText(item.hours) : '',
        item.phone ? markdownText(item.phone) : '',
      ].filter(Boolean);
      return `${item.n}. [${markdownText(item.name)}](${mapLink(item)})${details.length > 0 ? ` · ${details.join(' · ')}` : ''}`;
    })
    .join('\n');
}

export function createMapTools(options: MapToolOptions): ToolDefinition<any>[] {
  const region = options.region ?? { country: 'th', language: 'th' };
  const clock = options.now ?? Date.now;
  const gapMs = options.gapMs ?? NOMINATIM_GAP_MS;
  // Read at every use: a change needs no new version.
  const services = () => mapServices(options.key);
  const guard = { ...(options.fetchFn ? { fetchFn: options.fetchFn } : {}), ...(options.lookup ? { lookup: options.lookup } : {}) };

  const getJson = async <T>(url: string, init: RequestInit, service: string, signal: AbortSignal): Promise<T> => {
    const response = await safeFetch(url, { ...init, signal: AbortSignal.any([signal, AbortSignal.timeout(REQUEST_TIMEOUT_MS)]) }, guard);
    const body = (await readLimited(response, MAX_ANSWER_BYTES)).toString('utf8');
    if (!response.ok) throw new Error(`${service} error ${response.status}: ${cleanText(body, 200)}`);
    return JSON.parse(body) as T;
  };

  // One request at a time and one per second, as Nominatim's usage policy asks; answers are kept for a day.
  const placeCache = new Map<string, { value: NominatimPlace[]; expires: number }>();
  let queue: Promise<unknown> = Promise.resolve();
  let lastAt = -Infinity;
  const nominatim = (params: Record<string, string>, signal: AbortSignal): Promise<NominatimPlace[]> => {
    const { search } = services();
    if (!search) return Promise.reject(new Error('Place search is switched off on this Mimi (MIMI_MAP_SEARCH_URL).'));
    const url = `${search}${search.includes('?') ? '&' : '?'}${new URLSearchParams({ format: 'jsonv2', countrycodes: region.country, extratags: '1', 'accept-language': region.language, ...params })}`;
    const turn = queue.then(async () => {
      const cached = placeCache.get(url);
      if (cached && cached.expires > clock()) return cached.value;
      signal.throwIfAborted();
      const wait = lastAt + gapMs - Date.now();
      if (wait > 0) await new Promise((resolve) => setTimeout(resolve, wait));
      lastAt = Date.now();
      const value = await getJson<NominatimPlace[]>(url, { headers: { 'user-agent': AGENT } }, 'Map search', signal);
      placeCache.delete(url);
      placeCache.set(url, { value, expires: clock() + PLACE_CACHE_MS });
      if (placeCache.size > PLACE_CACHE_MAX) placeCache.delete(placeCache.keys().next().value!);
      return value;
    });
    // A failed request must not block the ones after it.
    queue = turn.catch(() => {});
    return turn;
  };

  const pointOf = (place: NominatimPlace): Point | undefined => {
    const lat = Number(place.lat || NaN);
    const lon = Number(place.lon || NaN);
    return Number.isFinite(lat) && Number.isFinite(lon) && Math.abs(lat) <= 90 && Math.abs(lon) <= 180 ? { lat, lon } : undefined;
  };

  const findArea = async (area: string, signal: AbortSignal): Promise<Area | undefined> => {
    for (const place of await nominatim({ q: area, limit: '5' }, signal)) {
      const point = pointOf(place);
      const name = cleanText(place.name || place.display_name?.split(',')[0] || '', 120);
      // When Nominatim does not know the words it can still match the number ("ลาดพร้าว 101" -> highway 101, far away).
      if (!point || (/\p{L}/u.test(area) && !/\p{L}/u.test(name))) continue;
      let size = 0;
      // Only a district or a city is as large as its box; the box of a road or a station says nothing.
      if (place.category === 'boundary' || place.category === 'place') {
        const [south, north, west, east] = (place.boundingbox ?? []).map(Number);
        const box = [south, north, west, east];
        if (box.length === 4 && box.every((value) => Number.isFinite(value))) {
          size = Math.min(MAX_AREA_M, metresBetween({ lat: south!, lon: west! }, { lat: north!, lon: east! }) / 2);
        }
      }
      return { ...point, name, radii: size > WIDE_M ? [NEAR_M, WIDE_M, size] : [NEAR_M, WIDE_M] };
    }
    return undefined;
  };

  const toFound = (place: NominatimPlace): Found => {
    const extra = place.extratags ?? {};
    const phone = extra.phone ?? extra['contact:phone'];
    return {
      name: cleanText(place.name || place.display_name?.split(',')[0] || '?', 120) || '?',
      ...(place.display_name ? { address: cleanText(place.display_name, 200) } : {}),
      ...pointOf(place),
      ...(place.type ? { category: cleanText(place.type, 60) } : {}),
      ...(extra.cuisine ? { cuisine: cleanText(extra.cuisine, 60) } : {}),
      ...(extra.opening_hours ? { hours: cleanText(extra.opening_hours, 120) } : {}),
      ...(phone ? { phone: cleanText(phone, 40) } : {}),
    };
  };

  /** Keeps what lies within `radius` of the middle, and says how far each one is. */
  const within = (places: Found[], area: Area, radius: number): Found[] =>
    places
      .filter((place): place is Found & Point => place.lat !== undefined && place.lon !== undefined)
      .map((place) => ({ ...place, distance: Math.round(metresBetween(area, place)) }))
      .filter((place) => place.distance <= radius);

  const searchInArea = async (thing: string, area: Area, asked: string, signal: AbortSignal): Promise<Found[]> => {
    // "ลาดพร้าว 101" is a station and also a long street that starts there: a shop with that street in its
    // address is a better answer than a nearer one in another street. "ลาดพร้าว 1015" is another street.
    const inAddress = new RegExp(`${asked.trim().replace(/[.*+?^${}()|[\]\\]/g, '\\$&').replace(/\s+/g, '\\s*')}(?!\\d)`, 'iu');
    const rank = (place: Found) => (inAddress.test(place.address ?? '') ? 0 : 1);
    const wordings = [...new Set([thing, inOsmWords(thing)])];
    for (const radius of area.radii) {
      const dLat = radius / 111_320;
      const dLon = dLat / Math.max(0.05, Math.cos((area.lat * Math.PI) / 180));
      const viewbox = [area.lon - dLon, area.lat + dLat, area.lon + dLon, area.lat - dLat].map((value) => value.toFixed(5)).join(',');
      for (const q of wordings) {
        // More than asked for: Nominatim sorts by its own importance, the nearest ones may come late.
        const found = within((await nominatim({ q, limit: '40', bounded: '1', viewbox }, signal)).map(toFound), area, radius);
        if (found.length > 0) return found.sort((a, b) => rank(a) - rank(b) || a.distance! - b.distance!);
      }
    }
    return [];
  };

  interface Outcome {
    places: Found[];
    /** What the model must know about the list, or why it is empty. */
    note?: string;
  }

  const keylessPlaces = async (query: string, given: string | undefined, signal: AbortSignal): Promise<Outcome> => {
    const inArea = async (thing: string, area: string): Promise<Outcome | undefined> => {
      const middle = await findArea(area, signal);
      if (!middle) return undefined;
      const places = await searchInArea(thing, middle, area, signal);
      return places.length > 0
        ? { places }
        : { places, note: `No "${thing}" was found within ${distanceText(Math.round(middle.radii.at(-1)!))} of "${area}" on OpenStreetMap. It may still exist: say that the map does not list it; do not name a place far away instead.` };
    };
    if (given) {
      return (
        (await inArea(query, given)) ?? {
          places: [],
          note: `The area "${given}" was not found on the map. Try its district or street name, in Thai or in English, or ask the user where they mean.`,
        }
      );
    }
    let empty: Outcome | undefined;
    const said = splitByWord(query);
    for (const split of said ? [said] : trailingSplits(query)) {
      const outcome = await inArea(split.thing, split.area);
      if (outcome?.places.length) return outcome;
      empty ??= outcome;
    }
    const wordings = [...new Set([query, inOsmWords(query)])];
    for (const q of wordings) {
      const places = (await nominatim({ q, limit: '10' }, signal)).map(toFound);
      if (places.length === 0) continue;
      // One name and no area ("วัดพระแก้ว"): anywhere in the country is a fair answer, said as such.
      if (!said && !/\s/.test(query)) return { places, note: 'No area was given, so these can be anywhere in the country. For places near somewhere, call again with `area`.' };
      // Several words of which some were an area: only a place whose address has every word is a match.
      const words = q.toLowerCase().split(/\s+/);
      const matching = places.filter((place) => words.every((word) => `${place.name} ${place.address ?? ''}`.toLowerCase().includes(word)));
      if (matching.length > 0) return { places: matching };
    }
    return empty ?? { places: [], note: 'No places found. Put the thing in `query` and the district or street in `area`, e.g. query "restaurant", area "Lat Phrao".' };
  };

  const serperPlaces = async (query: string, given: string | undefined, count: number, signal: AbortSignal): Promise<Outcome> => {
    const found = await getJson<{ places?: SerperPlace[] }>(
      'https://google.serper.dev/maps',
      {
        method: 'POST',
        headers: { 'X-API-KEY': options.key('SERPER_API_KEY')!, 'content-type': 'application/json' },
        body: JSON.stringify({ q: given ? `${query} ${given}` : query, gl: region.country, hl: region.language, num: count }),
      },
      'Search',
      signal,
    );
    const places = (found.places ?? []).map((place): Found => {
      const point = pointOf({ lat: String(place.latitude ?? ''), lon: String(place.longitude ?? '') });
      return {
        name: cleanText(place.title ?? '', 120) || '?',
        ...(place.address ? { address: cleanText(place.address, 200) } : {}),
        ...point,
        ...(place.category ? { category: cleanText(place.category, 60) } : {}),
        ...(place.phoneNumber ? { phone: cleanText(place.phoneNumber, 40) } : {}),
        ...(typeof place.rating === 'number' ? { rating: place.rating } : {}),
        ...(typeof place.ratingCount === 'number' ? { reviews: place.ratingCount } : {}),
      };
    });
    const areaName = given ?? splitByWord(query)?.area;
    if (!areaName || places.length === 0) return { places };
    // The list does not depend on OpenStreetMap: when it is down, only the distance check is lost.
    const area = await findArea(areaName, signal).catch(() => undefined);
    if (!area) return { places, note: `The area "${areaName}" could not be found on the map, so the distances were not checked: compare the addresses before you recommend one.` };
    const near = within(places, area, area.radii.at(-1)!);
    return near.length > 0 ? { places: near } : { places: near, note: `Nothing was found within ${distanceText(Math.round(area.radii.at(-1)!))} of "${areaName}".` };
  };

  // Tiles already stored, by service and z/x/y: the tile policy asks callers not to fetch the same tile again. What is
  // not known here (after a restart) is looked up among the stored files.
  const tileCache = new Map<string, { id: string; expires: number }>();
  const tileInFlight = new Map<string, Promise<string | undefined>>();
  const tileImage = (store: AttachmentStore, zoom: number, tx: number, ty: number, signal: AbortSignal): Promise<string | undefined> => {
    const service = services().tiles;
    if (!service) return Promise.resolve(undefined);
    const url = service.replaceAll('{z}', String(zoom)).replaceAll('{x}', String(tx)).replaceAll('{y}', String(ty));
    const key = url;
    // Another service draws another picture of the same place, so its tiles have another name.
    const mark = service.includes('//tile.openstreetmap.org/') ? 'osm' : `map${createHash('sha256').update(service).digest('hex').slice(0, 8)}`;
    const base = `${mark}-${zoom}-${tx}-${ty}`;
    const known = tileCache.get(key);
    // The stored file can be gone (media retention), so its bytes are checked, not only the note of it.
    if (known && known.expires > clock() && store.filePath(known.id)) return Promise.resolve(known.id);
    for (const type of TILE_TYPES) {
      const stored = store.newestNamed(`${base}.${type}`, TILE_TEXT, new Date(clock() - TILE_CACHE_MS));
      if (!stored) continue;
      tileCache.set(key, { id: stored.id, expires: Date.parse(stored.createdAt) + TILE_CACHE_MS });
      return Promise.resolve(stored.id);
    }
    const running = tileInFlight.get(key);
    if (running) return running;
    const load = (async () => {
      try {
        const response = await safeFetch(url, { headers: { 'user-agent': AGENT }, signal }, { ...guard, maxRedirects: 2 });
        if (!response.ok) return undefined;
        const data = await readLimited(response, MAX_TILE_BYTES);
        const mime = pictureMime(data);
        if (!mime) return undefined;
        const saved = store.save({ name: `${base}.${mime.split('/')[1]}`, mime, data });
        store.setText(saved.id, TILE_TEXT);
        tileCache.delete(key);
        tileCache.set(key, { id: saved.id, expires: clock() + TILE_CACHE_MS });
        if (tileCache.size > TILE_CACHE_MAX) tileCache.delete(tileCache.keys().next().value!);
        return saved.id;
      } catch {
        return undefined; // offline, too slow or the media storage is full: the map does without it
      } finally {
        tileInFlight.delete(key);
      }
    })();
    tileInFlight.set(key, load);
    return load;
  };

  const drawMap = async (store: AttachmentStore, items: PlaceItem[], signal: AbortSignal | undefined): Promise<PlacesMap | undefined> => {
    const layout = layoutMap(items);
    const timeout = AbortSignal.timeout(MAP_BUDGET_MS);
    const limit = signal ? AbortSignal.any([signal, timeout]) : timeout;
    const tiles: PlacesMap['tiles'] = [];
    const waiting = [...layout.tiles];
    // Two at a time: the tile server is run by volunteers.
    const worker = async () => {
      for (let tile = waiting.shift(); tile; tile = waiting.shift()) {
        const image = await tileImage(store, layout.zoom, tile.tx, tile.ty, limit);
        if (image) tiles.push({ image, x: tile.x, y: tile.y });
      }
    };
    await Promise.all([worker(), worker()]);
    if (tiles.length === 0 || tiles.length * 2 < layout.tiles.length) return undefined;
    tiles.sort((a, b) => a.y - b.y || a.x - b.x);
    return { ...FRAME, tileSize: TILE, tiles, pins: layout.pins, attribution: services().attribution };
  };

  /** Shows the places as a card; false when nobody is there to see one (a workflow step, no media storage). */
  const showCard = async (query: string, items: PlaceItem[], context: ToolContext): Promise<boolean> => {
    const { attachments, messages } = options;
    if (!attachments || !messages || items.length === 0 || (!context.emit && context.messageId === undefined)) return false;
    const map = await drawMap(attachments, items, context.signal);
    const data: PlacesData = { query, items, ...(map ? { map } : {}) };
    const card: CardView = { type: 'places', fallback: placesFallback(data), data };
    const stored = context.messageId !== undefined && messages.addCard(context.messageId, card);
    context.emit?.({ type: 'card', card });
    return stored || context.emit !== undefined;
  };

  const mapSearch = defineTool({
    name: 'map_search',
    description:
      'Find places (restaurants, shops, branches, services, addresses) and show them to the user on a map card. Always use this, not a web search, when the user asks where something is, what is nearby, or for a shop or branch in some area. Put the thing in `query` ("7-Eleven", "ร้านกาแฟ") and the district, street or landmark in `area` ("ลาดพร้าว 101", "อารีย์"). Returns name, address, opening hours or rating when known, the distance from the middle of the area, and a map link.',
    risk: 'read',
    target: 'core',
    untrustedInput: true,
    inputSchema: z.object({
      query: z.string().trim().min(1).max(200).describe('What to look for: a kind of place, a brand or a name'),
      area: z.string().trim().max(200).nullish().describe('District, street, station or landmark to search around; leave out only when the user gave none'),
      max_results: z.number().int().positive().max(10).optional(),
    }),
    summarize: (input) => `Search places: ${input.query}${input.area ? ` (${input.area})` : ''}`,
    async execute(input, context) {
      const count = input.max_results ?? 5;
      const area = input.area || undefined;
      let query = input.query;
      // Models often repeat the area in the query; searched inside the area it would only narrow the match.
      if (area && query.length > area.length && query.toLowerCase().endsWith(area.toLowerCase())) {
        query = query.slice(0, -area.length).replace(/\s*(แถว|ย่าน|ใกล้|ใน|near|in|at)?\s*$/iu, '').trim() || query;
      }
      const budget = AbortSignal.timeout(SEARCH_BUDGET_MS);
      const signal = context.signal ? AbortSignal.any([context.signal, budget]) : budget;
      const keyed = Boolean(options.key('SERPER_API_KEY'));
      const outcome = keyed ? await serperPlaces(query, area, count, signal) : await keylessPlaces(query, area, signal);
      // Places without a position cannot be on the card; last in the list, so both count the same way.
      const places = [...outcome.places]
        .sort((a, b) => Number(a.lat === undefined) - Number(b.lat === undefined))
        .slice(0, count);
      if (places.length === 0) return outcome.note ?? 'No places found.';
      const items = places.flatMap(({ cuisine: _cuisine, lat, lon, ...place }, index): PlaceItem[] =>
        lat === undefined || lon === undefined ? [] : [{ n: index + 1, ...place, lat, lon }],
      );
      const shown = await showCard(area ? `${query} · ${area}` : query, items, context);
      const list = places.map((place, index) => {
        const details = [
          place.category,
          place.cuisine && `cuisine: ${place.cuisine}`,
          place.rating !== undefined && `${place.rating}★${place.reviews ? ` (${place.reviews})` : ''}`,
          place.hours && `hours: ${place.hours}`,
          place.distance !== undefined && distanceText(place.distance),
        ].filter(Boolean);
        const address = [place.address, place.phone].filter(Boolean).join(' · ');
        const link = place.lat !== undefined && place.lon !== undefined ? `\n   ${mapLink({ lat: place.lat, lon: place.lon })}` : '';
        return `${index + 1}. ${[place.name, ...details].join(' · ')}\n   ${address}${link}`;
      });
      return [
        ...list,
        ...(keyed ? [] : ['(Source: OpenStreetMap; ratings need a Serper key.)']),
        ...(outcome.note ? [outcome.note] : []),
        ...(shown ? ['The user sees these places on a map card; do not repeat the addresses. Say in a line or two which one suits them.'] : []),
      ].join('\n');
    },
  });

  return [mapSearch];
}
