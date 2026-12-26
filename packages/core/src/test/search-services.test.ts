import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import path from 'node:path';
import { test, type TestContext } from 'node:test';
import type { ClientMessage, SearchServiceDef, ServerMessage } from '@mimi/shared';
import { AppSettings } from '../app/app-settings.ts';
import { startServer } from '../server/server.ts';
import {
  BUILT_IN_SEARCH,
  cleanSearchService,
  type OwnSearchService,
  ownSearchUrl,
  sameServer,
  SearchError,
  searchOrder,
  searchText,
  searchView,
  searchWith,
} from '../tools/search-services.ts';
import { createWebTools } from '../tools/web-tools.ts';
import { makeTestRoot, testCoreParts } from './core-helpers.ts';

const CTX = { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] };
const REGION = { country: 'th', language: 'th' };
const KEY = 'own secret/key+1';

interface Asked {
  url: URL;
  headers: http.IncomingHttpHeaders;
}

/** A search service on this computer, as a self-hosted SearXNG is. */
async function fakeSearch(t: TestContext, answer: (asked: Asked) => { status?: number; body: unknown; headers?: Record<string, string> }) {
  const asked: Asked[] = [];
  const server = http.createServer((request, response) => {
    const call = { url: new URL(request.url ?? '/', 'http://local'), headers: request.headers };
    asked.push(call);
    const { status = 200, body, headers = {} } = answer(call);
    response.writeHead(status, { 'content-type': 'application/json', ...headers });
    response.end(typeof body === 'string' ? body : JSON.stringify(body));
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  t.after(() => new Promise((resolve) => server.close(resolve)));
  return { base: `http://127.0.0.1:${(server.address() as AddressInfo).port}`, asked };
}

const SEARXNG = { query: 'q', results: [{ title: 'แมว <b>ไทย</b>', url: 'https://example.com/cat', content: 'ราคา\n500 บาท' }, { title: 'Bad', url: 'javascript:alert(1)', content: 'x' }] };
const options = (keys: Record<string, string> = {}, fetchFn: typeof fetch = fetch) => ({ key: (name: string) => keys[name], region: REGION, fetchFn });
const own = (def: Partial<SearchServiceDef>, key?: string): OwnSearchService => ({ def: cleanSearchService({ name: 'My search', ...def }, []), ...(key ? { key } : {}) });
const failure = async (run: Promise<unknown>): Promise<SearchError> => {
  try {
    await run;
  } catch (error) {
    assert.ok(error instanceof SearchError, String(error));
    return error;
  }
  throw new Error('expected a failure');
};

test('own service: an address alone is asked as SearXNG and its answer is read without more settings', async (t) => {
  const service = await fakeSearch(t, () => ({ body: SEARXNG }));
  const mine = own({ url: service.base });
  assert.equal(mine.def.url, `${service.base}/search?q={query}&format=json`);
  const answer = await searchWith(mine, 'แมว & หมา', 5, options());
  assert.equal(service.asked[0]!.url.pathname, '/search');
  assert.equal(service.asked[0]!.url.searchParams.get('q'), 'แมว & หมา');
  assert.equal(service.asked[0]!.url.searchParams.get('format'), 'json');
  // Tags are dropped, and a result that is no web address does not come through.
  assert.equal(searchText(answer), '1. แมว ไทย\n   https://example.com/cat\n   ราคา 500 บาท');
});

test('own service: the key goes where it was set, and the named fields are read', async (t) => {
  const service = await fakeSearch(t, () => ({ body: { web: { hits: [{ meta: { heading: 'T' }, address: 'https://example.com/a', parts: ['one', 'two'] }] } } }));
  const fields = { resultsPath: 'web.hits', titleField: 'meta.heading', linkField: 'address', snippetField: 'parts' };
  const url = `${service.base}/find?text={query}&n={count}`;
  const answer = await searchWith(own({ url, keyIn: 'bearer', ...fields }, KEY), 'q', 3, options());
  assert.deepEqual(answer.results, [{ title: 'T', link: 'https://example.com/a', snippet: 'one … two' }]);
  assert.equal(service.asked[0]!.headers.authorization, `Bearer ${KEY}`);
  assert.equal(service.asked[0]!.url.searchParams.get('n'), '3');
  await searchWith(own({ url, keyIn: 'header', keyName: 'X-Token', ...fields }, KEY), 'q', 3, options());
  assert.equal(service.asked[1]!.headers['x-token'], KEY);
  await searchWith(own({ url, keyIn: 'query', keyName: 'apikey', ...fields }, KEY), 'q', 3, options());
  assert.equal(service.asked[2]!.url.searchParams.get('apikey'), KEY);
  assert.equal(service.asked[2]!.headers.authorization, undefined);
});

test('own service: every failure has a reason and never shows the key', async (t) => {
  let next: { status?: number; body: unknown; headers?: Record<string, string> } = { body: '' };
  const service = await fakeSearch(t, ({ url, headers }) => ({ ...next, body: next.body === 'echo' ? `no: ${url.search} ${headers.authorization ?? ''}` : next.body }));
  const elsewhere = await fakeSearch(t, () => ({ body: SEARXNG }));
  const mine = own({ url: service.base, keyIn: 'query' }, KEY);
  const reasonFor = async (answer: typeof next) => {
    next = answer;
    const error = await failure(searchWith(mine, 'q', 3, options()));
    assert.ok(!error.message.includes(KEY) && !error.message.includes(encodeURIComponent(KEY)), error.message);
    return error.reason;
  };
  assert.equal(await reasonFor({ status: 401, body: 'echo' }), 'key');
  assert.equal(await reasonFor({ status: 403, body: 'echo' }), 'refused', 'SearXNG without its JSON format');
  assert.equal(await reasonFor({ status: 429, body: 'echo' }), 'quota');
  assert.equal(await reasonFor({ status: 500, body: 'echo' }), 'service');
  assert.equal(await reasonFor({ body: '<html>' }), 'shape');
  assert.equal(await reasonFor({ body: { nothing: true } }), 'shape');
  assert.equal(await reasonFor({ body: { results: [{ title: 'no address' }] } }), 'shape');
  assert.equal(await reasonFor({ body: { results: 'x'.repeat(3 * 1024 * 1024) } }), 'shape', 'an endless answer is cut off');
  assert.equal(await reasonFor({ status: 302, body: '', headers: { location: `${elsewhere.base}/search` } }), 'redirect');
  assert.equal(elsewhere.asked.length, 0, 'a redirect is never followed');
  const gone = own({ url: 'http://127.0.0.1:9', keyIn: 'query' }, KEY);
  assert.equal((await failure(searchWith(gone, 'q', 3, options()))).reason, 'network');
  const slow = (async (_url: string, init?: RequestInit) => new Promise((_resolve, reject) => init!.signal!.addEventListener('abort', () => reject(init!.signal!.reason)))) as unknown as typeof fetch;
  assert.equal((await failure(searchWith(mine, 'q', 3, { ...options({}, slow), timeoutMs: 20 }))).reason, 'timeout');
});

test('own service: what cannot work is refused before it is stored', () => {
  const refuse = (value: Partial<Record<keyof SearchServiceDef, unknown>>, why: RegExp) =>
    assert.throws(() => cleanSearchService({ name: 'S', url: 'https://search.example', ...value }, []), why);
  refuse({ name: ' ' }, /needs a name/);
  refuse({ url: '' }, /address/);
  refuse({ url: 'file:///etc/passwd' }, /http/);
  refuse({ url: 'https://me:pw@search.example' }, /key field/);
  refuse({ url: 'http://169.254.169.254/latest' }, /cannot be used/);
  refuse({ url: 'https://{query}.example/' }, /name of the server|not a web address/);
  refuse({ keyIn: 'cookie' }, /how the key/);
  refuse({ keyIn: 'header', keyName: 'Host' }, /cannot carry/);
  refuse({ keyIn: 'header', keyName: 'X\r\nY' }, /cannot carry/);
  refuse({ resultsPath: 'a b' }, /not a place/);
  const clean = (url: string) => cleanSearchService({ name: 'S', url }, []).url;
  assert.equal(clean('192.168.1.5:8080'), 'http://192.168.1.5:8080/search?q={query}&format=json');
  assert.equal(clean('localhost:8888/'), 'http://localhost:8888/search?q={query}&format=json');
  assert.equal(clean('nas.local'), 'http://nas.local/search?q={query}&format=json');
  assert.equal(clean('search.example'), 'https://search.example/search?q={query}&format=json');
  assert.equal(clean('https://api.example/v1?lang=th'), 'https://api.example/v1?lang=th&q={query}');
  assert.equal(clean('https://api.example/v1/{query}'), 'https://api.example/v1/{query}');
  assert.equal(ownSearchUrl(own({ url: 'https://api.example/v1/{query}' }).def, 'a/b?c', 5), 'https://api.example/v1/a%2Fb%3Fc');
  // Ids come from the core: a Thai name works, the same name twice does too, a made-up id does not.
  assert.equal(cleanSearchService({ name: 'ค้นของฉัน', url: 'a.example' }, []).id, 'own-search');
  assert.equal(cleanSearchService({ name: 'S', url: 'a.example' }, ['own-s']).id, 'own-s-2');
  assert.equal(cleanSearchService({ id: 'serper', name: 'S', url: 'a.example' }, []).id, 'own-s');
  assert.throws(() => cleanSearchService({ name: 'S', url: 'a.example' }, Array.from({ length: 20 }, (_, n) => `own-${n}`)), /Up to 20/);
  assert.equal(sameServer('https://a.example/x?q={query}', 'https://a.example/y'), true);
  assert.equal(sameServer('https://a.example/x', 'http://a.example/x'), false);
});

test('order: the chosen service first, the usable others after it, DuckDuckGo last or alone', () => {
  const mine = own({ url: 'https://a.example' });
  const locked = own({ name: 'Locked', url: 'https://b.example', keyIn: 'bearer' });
  const keys: Record<string, string> = { SERPER_API_KEY: 's', TAVILY_API_KEY: 't' };
  const order = (first: string) => searchOrder(first, (name) => keys[name], [mine, locked]).map((service) => (typeof service === 'string' ? service : service.def.id));
  assert.deepEqual(order('auto'), ['serper', 'tavily', 'own-my-search', 'duckduckgo']);
  assert.deepEqual(order('own-my-search'), ['own-my-search', 'serper', 'tavily', 'duckduckgo']);
  assert.deepEqual(order('brave'), ['serper', 'tavily', 'own-my-search', 'duckduckgo'], 'chosen without a key: skipped');
  assert.deepEqual(order('duckduckgo'), ['duckduckgo']);
  const view = searchView('own-locked', (name) => keys[name], [mine, { ...locked, key: KEY }]);
  assert.equal(view.first, 'own-locked');
  assert.deepEqual(view.services.map((service) => [service.id, service.keySet, service.place]), [
    ['serper', true, 2], ['brave', false, undefined], ['exa', false, undefined], ['tavily', true, 3],
    ['serpapi', false, undefined], ['searchapi', false, undefined], ['brightdata', false, undefined], ['dataforseo', false, undefined],
    ['own-my-search', false, 4], ['own-locked', true, 1], ['duckduckgo', false, 5],
  ]);
  assert.ok(!JSON.stringify(view).includes(KEY));
  assert.equal(searchView('own-removed', () => undefined, []).first, 'auto');
});

test('web_search uses the own service, falls through when it fails, and points at the page when nothing works', async (t) => {
  let up = true;
  const service = await fakeSearch(t, () => (up ? { body: SEARXNG } : { status: 500, body: '' }));
  const outside: string[] = [];
  const fetchFn = (async (input: string | URL, init?: RequestInit) => {
    if (String(input).startsWith(service.base)) return fetch(input, init);
    outside.push(new URL(String(input)).hostname);
    return new Response('<div class="anomaly-modal__box">bots</div>', { status: 202 });
  }) as typeof fetch;
  const services = [own({ url: service.base })];
  const search = () => createWebTools({ key: () => undefined, fetchFn, searchServices: () => services }).find((tool) => tool.name === 'web_search')!;
  assert.match(await search().execute({ query: 'q' }, CTX), /https:\/\/example\.com\/cat/);
  assert.deepEqual(outside, []);
  up = false;
  await assert.rejects(search().execute({ query: 'q' }, CTX), /own-my-search: My search error 500.*robot check.*Hub → Search services/s);
  assert.deepEqual(outside, ['html.duckduckgo.com']);
});

test('tavily: the documented request, with the key as a bearer', async () => {
  let sent: { url: string; init: RequestInit } | undefined;
  const fetchFn = (async (url: string, init: RequestInit) => {
    sent = { url, init };
    return Response.json({ results: [{ title: 'T', url: 'https://example.com/t', content: 'text', score: 1 }] });
  }) as unknown as typeof fetch;
  const answer = await searchWith('tavily', 'q', 4, options({ TAVILY_API_KEY: 'tv' }, fetchFn));
  assert.deepEqual(answer.results, [{ title: 'T', link: 'https://example.com/t', snippet: 'text' }]);
  assert.equal(sent!.url, 'https://api.tavily.com/search');
  assert.equal(new Headers(sent!.init.headers).get('authorization'), 'Bearer tv');
  assert.deepEqual(JSON.parse(String(sent!.init.body)), { query: 'q', max_results: 4, search_depth: 'basic' });
  const out = (async () => Response.json({ detail: { error: 'limit' } }, { status: 432 })) as unknown as typeof fetch;
  assert.equal((await failure(searchWith('tavily', 'q', 4, options({ TAVILY_API_KEY: 'tv' }, out)))).reason, 'quota');
});

/** A vendor that answers with `body` and remembers what it was asked. */
function vendor(body: unknown, status = 200) {
  const asked: Array<{ url: URL; headers: Headers; body: any }> = [];
  const fetchFn = (async (url: string, init: RequestInit = {}) => {
    asked.push({ url: new URL(url), headers: new Headers(init.headers), body: init.body ? JSON.parse(String(init.body)) : undefined });
    return Response.json(body, { status });
  }) as unknown as typeof fetch;
  return { asked, fetchFn };
}
const params = (url: URL) => Object.fromEntries(url.searchParams);

test('serpapi and searchapi: Google by default, Bing when chosen, "nothing found" is no failure', async () => {
  const page = { organic_results: [{ title: 'T', link: 'https://example.com/a', snippet: 'S', date: '2 days ago' }, { title: 'G', link: 'https://www.google.com/url?q=https%3A%2F%2Fexample.com%2Fb&sa=U', snippet: '' }] };
  const { asked, fetchFn } = vendor(page);
  const keys: Record<string, string> = { SERPAPI_API_KEY: 'sp', SEARCHAPI_API_KEY: 'sa' };
  const answer = await searchWith('serpapi', 'แมว', 5, options(keys, fetchFn));
  assert.deepEqual(answer.results, [{ title: 'T', link: 'https://example.com/a', snippet: 'S', date: '2 days ago' }, { title: 'G', link: 'https://example.com/b', snippet: '' }]);
  await searchWith('serpapi', 'q', 5, options({ ...keys, SERPAPI_ENGINE: 'bing' }, fetchFn));
  await searchWith('searchapi', 'q', 5, options(keys, fetchFn));
  await searchWith('searchapi', 'q', 5, options({ ...keys, SEARCHAPI_ENGINE: 'bing' }, fetchFn));
  assert.deepEqual(asked.map(({ url }) => params(url)), [
    { engine: 'google', q: 'แมว', gl: 'th', hl: 'th', api_key: 'sp' },
    { engine: 'bing', q: 'q', mkt: 'th-TH', api_key: 'sp' },
    { engine: 'google', q: 'q', gl: 'th', hl: 'th' },
    { engine: 'bing', q: 'q', market_code: 'th-TH' },
  ]);
  assert.equal(asked[2]!.headers.get('authorization'), 'Bearer sa');
  const none = vendor({ error: "Google hasn't returned any results for this query." });
  assert.deepEqual((await searchWith('serpapi', 'q', 5, options(keys, none.fetchFn))).results, []);
  const broken = await failure(searchWith('serpapi', 'q', 5, options(keys, vendor({ error: 'Unsupported value sp' }).fetchFn)));
  assert.deepEqual([broken.reason, broken.message], ['service', 'SerpApi: Unsupported value [key]']);
  assert.equal((await failure(searchWith('serpapi', 'q', 5, options(keys, vendor({ error: 'out of searches' }, 429).fetchFn)))).reason, 'quota');
});

test('bright data: the page to read goes through the zone', async () => {
  const { asked, fetchFn } = vendor({ general: {}, organic: [{ title: 'T', link: 'https://example.com/a', description: 'S' }] });
  const keys: Record<string, string> = { BRIGHTDATA_API_KEY: 'bd', BRIGHTDATA_ZONE: 'serp_api1' };
  assert.deepEqual((await searchWith('brightdata', 'a b', 5, options(keys, fetchFn))).results, [{ title: 'T', link: 'https://example.com/a', snippet: 'S' }]);
  await searchWith('brightdata', 'a b', 5, options({ ...keys, BRIGHTDATA_ENGINE: 'bing' }, fetchFn));
  assert.equal(asked[0]!.headers.get('authorization'), 'Bearer bd');
  assert.deepEqual([asked[0]!.body.zone, asked[0]!.body.format], ['serp_api1', 'raw']);
  assert.deepEqual(params(new URL(asked[0]!.body.url)), { q: 'a b', gl: 'th', hl: 'th', brd_json: '1' });
  assert.equal(new URL(asked[1]!.body.url).hostname, 'www.bing.com');
  const missing = await failure(searchWith('brightdata', 'q', 5, options({ BRIGHTDATA_API_KEY: 'bd' }, fetchFn)));
  assert.deepEqual([missing.reason, missing.message], ['key', 'Bright Data has no zone']);
});

test('dataforseo: login and password, only organic results, failures told in the answer', async () => {
  const task = (status_code: number, items: unknown[] | null) => ({ status_code: 20000, tasks: [{ status_code, status_message: 'said', result: items ? [{ items }] : null }] });
  const keys: Record<string, string> = { DATAFORSEO_LOGIN: 'me@example.com', DATAFORSEO_PASSWORD: 'secret-pw', DATAFORSEO_ENGINE: 'bing' };
  const { asked, fetchFn } = vendor(task(20000, [{ type: 'paid', title: 'Ad', url: 'https://ads.example' }, { type: 'organic', title: 'T', url: 'https://example.com/a', description: 'S' }]));
  assert.deepEqual((await searchWith('dataforseo', 'q', 5, options(keys, fetchFn))).results, [{ title: 'T', link: 'https://example.com/a', snippet: 'S' }]);
  assert.equal(asked[0]!.url.pathname, '/v3/serp/bing/organic/live/regular');
  assert.equal(asked[0]!.headers.get('authorization'), `Basic ${Buffer.from('me@example.com:secret-pw').toString('base64')}`);
  assert.deepEqual(asked[0]!.body, [{ keyword: 'q', location_name: 'Thailand', language_code: 'th', depth: 10 }]);
  const said = async (body: unknown, status = 200) => (await failure(searchWith('dataforseo', 'q', 5, options(keys, vendor(body, status).fetchFn)))).reason;
  assert.equal(await said(task(40200, null)), 'quota');
  assert.equal(await said({ status_code: 40100, status_message: 'no', tasks: null }), 'key');
  assert.equal(await said({ status_code: 40100 }, 401), 'key');
  assert.equal(await said(task(50000, null)), 'service');
  assert.deepEqual((await searchWith('dataforseo', 'q', 5, options(keys, vendor(task(40102, null)).fetchFn))).results, [], 'nothing found');
});

test('a service with several fields is used only when all are filled in, and shows which are', () => {
  const keys: Record<string, string> = { DATAFORSEO_LOGIN: 'me@example.com', SERPAPI_API_KEY: 'sp', SERPAPI_ENGINE: 'bing' };
  const view = searchView('auto', (name) => keys[name], []);
  const of = (id: string) => view.services.find((service) => service.id === id)!;
  assert.deepEqual([of('dataforseo').keySet, of('dataforseo').place], [false, undefined]);
  assert.deepEqual(of('dataforseo').fields, [{ env: 'DATAFORSEO_LOGIN', kind: 'login', set: true }, { env: 'DATAFORSEO_PASSWORD', kind: 'password', set: false }]);
  assert.deepEqual([of('serpapi').engine, of('serpapi').engineEnv, of('serper').engines, of('brave').engines], ['bing', 'SERPAPI_ENGINE', ['google'], undefined]);
  assert.ok(!JSON.stringify(view).includes('me@example.com'));
});

test('every setting a built-in service names can be stored, and its secrets are covered in logs', () => {
  const file = path.join(makeTestRoot(), 'app-settings.json');
  const settings = AppSettings.load(file);
  const names = BUILT_IN_SEARCH.flatMap((service) => [...service.fields.map((field) => field.env), ...(service.engineEnv ? [service.engineEnv] : [])]);
  settings.setKeys(Object.fromEntries(names.map((name) => [name, `value of ${name}`])), {});
  const secrets = settings.toolKeyValues();
  for (const field of BUILT_IN_SEARCH.flatMap((service) => service.fields)) assert.equal(secrets.includes(`value of ${field.env}`), field.kind !== 'zone', field.env);
  assert.ok(!secrets.some((value) => value.endsWith('_ENGINE')), 'a word like "google" is not blacked out everywhere');
});

test('settings file: own services survive a restart, a broken one is dropped, old choices still work', () => {
  const file = path.join(makeTestRoot(), 'app-settings.json');
  // What a file from before this page holds.
  fs.writeFileSync(file, JSON.stringify({ token: 'x', keys: { BRAVE_API_KEY: 'old-brave', MIMI_SEARCH_BACKEND: 'brave' } }));
  const env: NodeJS.ProcessEnv = {};
  const settings = AppSettings.load(file);
  settings.applyToEnv(env);
  assert.equal(searchView(env.MIMI_SEARCH_BACKEND, (name) => env[name], settings.searchServices).first, 'brave');
  const mine = own({ url: 'https://a.example', keyIn: 'bearer' }, KEY);
  settings.saveSearchService(mine);
  settings.setKeys({ MIMI_SEARCH_BACKEND: mine.def.id }, env);
  assert.deepEqual(AppSettings.load(file).searchServices, [mine]);
  assert.ok(settings.toolKeyValues().includes(KEY) && settings.toolKeyValues().includes('old-brave'));
  const stored = JSON.parse(fs.readFileSync(file, 'utf8')) as { search: { services: unknown[] } };
  stored.search.services.push({ id: 'own-bad', name: 'Bad', url: 'file:///x' }, null);
  fs.writeFileSync(file, JSON.stringify(stored));
  const again = AppSettings.load(file);
  assert.deepEqual(again.searchServices, [mine]);
  again.removeSearchService(mine.def.id, env);
  assert.equal(env.MIMI_SEARCH_BACKEND, undefined, 'the choice goes with the service');
  assert.ok(!fs.readFileSync(file, 'utf8').includes(KEY));
});

test('over the socket: test, save, keep the key to its server, remove; the key never comes back', async (t) => {
  let body: unknown = SEARXNG;
  const service = await fakeSearch(t, () => ({ body }));
  const other = await fakeSearch(t, () => ({ body: SEARXNG }));
  const parts = testCoreParts({ models: {} });
  const stored = () => AppSettings.load(parts.config.appSettingsPath).searchServices;
  const server = await startServer({ ...parts.config, token: 'app-token', host: '127.0.0.1', port: 0 }, parts.coreOptions);
  const socket = new WebSocket(`ws://127.0.0.1:${server.port}/ws`);
  const received: string[] = [];
  const waiting: Array<(message: ServerMessage) => void> = [];
  socket.addEventListener('message', (event) => {
    received.push(String(event.data));
    const message = JSON.parse(String(event.data)) as ServerMessage;
    for (const heard of [...waiting]) heard(message);
  });
  t.after(async () => {
    socket.close();
    await server.close();
    delete process.env.MIMI_SEARCH_BACKEND;
    await fs.promises.rm(parts.root, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });
  await new Promise((resolve) => socket.addEventListener('open', resolve));
  const ask = <T extends ServerMessage['type']>(message: ClientMessage, type: T) =>
    new Promise<Extract<ServerMessage, { type: T }>>((resolve, reject) => {
      const heard = (answer: ServerMessage) => {
        if (answer.type !== type && answer.type !== 'error') return;
        waiting.splice(waiting.indexOf(heard), 1);
        if (answer.type === type) resolve(answer as Extract<ServerMessage, { type: T }>);
        else reject(new Error(JSON.stringify(answer)));
      };
      waiting.push(heard);
      socket.send(JSON.stringify(message));
    });
  await ask({ type: 'hello', role: 'client', token: 'app-token', name: 'test' }, 'welcome');

  const draft = { name: 'Home search', url: service.base, keyIn: 'bearer' as const };
  const tested = await ask({ type: 'search-service-test', service: draft, key: KEY }, 'search-service-tested');
  assert.deepEqual([tested.ok, tested.results?.length], [true, 1]);
  assert.deepEqual(stored(), [], 'a test stores nothing');
  const noKey = await ask({ type: 'search-service-save', service: draft }, 'error');
  assert.equal(noKey.reason, 'key');

  // It is tried before it is stored.
  body = { results: [] };
  const empty = await ask({ type: 'search-service-save', service: draft, key: KEY }, 'error');
  assert.deepEqual([empty.reason, empty.requestType, stored().length], ['empty', 'search-service-save', 0]);
  body = SEARXNG;
  const saved = await ask({ type: 'search-service-save', service: draft, key: KEY }, 'settings');
  const view = saved.settings.search!.services.find((entry) => entry.own)!;
  assert.deepEqual([view.id, view.keySet, view.place, view.url], ['own-home-search', true, 1, `${service.base}/search?q={query}&format=json`]);

  // Another name keeps the key; another server does not get it.
  await ask({ type: 'search-service-save', service: { ...draft, id: view.id, name: 'Renamed' } }, 'settings');
  assert.equal(stored()[0]?.key, KEY);
  const moved = await ask({ type: 'search-service-save', service: { ...draft, id: view.id, url: other.base }, untested: true }, 'error');
  assert.match(moved.message, /type the key again/);
  const movedTest = await ask({ type: 'search-service-test', service: { ...draft, id: view.id, url: other.base } }, 'error');
  assert.match(movedTest.message, /type the key again/);
  assert.equal(other.asked.length, 0);

  const byId = await ask({ type: 'search-service-test', id: view.id, query: 'ร้านกาแฟ' }, 'search-service-tested');
  assert.equal(byId.ok, true);
  assert.equal(service.asked.at(-1)!.url.searchParams.get('q'), 'ร้านกาแฟ');
  const first = await ask({ type: 'settings-save', keys: { MIMI_SEARCH_BACKEND: view.id } }, 'settings');
  assert.equal(first.settings.search!.first, view.id);
  // The agents' own web_search asks it too, and logs cover the key.
  const search = server.core.tools.get('web_search')!;
  assert.match(String(await search.execute({ query: 'q' }, CTX as never)), /example\.com\/cat/);
  assert.equal(server.core.redact(`x ${KEY} y`), 'x [redacted] y');

  const removed = await ask({ type: 'search-service-remove', id: view.id }, 'settings');
  assert.deepEqual([removed.settings.search!.first, removed.settings.search!.services.some((entry) => entry.own)], ['auto', false]);
  assert.ok(!received.some((text) => text.includes(KEY)), 'no message to a client holds the key');
});
