import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createWebTools, pageText, WEB_CACHE_TTL_MS, type SearchBackend } from '../tools/web-tools.ts';

const fetchFn = (async (url: URL | Request) => {
  const target = String(url);
  if (target.includes('/page')) {
    return new Response(
      '<html><head><style>.x{}</style><script>alert(1)</script><title>Hi</title></head>' +
        '<body><h1>Morning</h1><p>first &amp; last</p><br><p>second line</p><!-- note --></body></html>',
      { status: 200, headers: { 'content-type': 'text/html; charset=utf-8' } },
    );
  }
  if (target.includes('/empty')) {
    // Everything the reader can see is a script: pageText() comes back empty.
    return new Response('<html><body><script>boot()</script></body></html>', {
      status: 200,
      headers: { 'content-type': 'text/html; charset=utf-8' },
    });
  }
  if (target.includes('/api.json')) return new Response('{"ok":true}', { status: 200, headers: { 'content-type': 'application/json' } });
  if (target.includes('/gone')) return new Response('nope', { status: 404, headers: { 'content-type': 'text/plain' } });
  if (target.includes('/pic')) return new Response('binary', { status: 200, headers: { 'content-type': 'image/png' } });
  return new Response('', { status: 200 });
}) as unknown as typeof fetch;

// The net guard stays on in these tests: local names resolve to a private address.
const lookup = async (hostname: string) =>
  hostname === 'localhost' || hostname === '127.0.0.1' || hostname === '192.168.1.1' ? ['127.0.0.1'] : ['93.184.216.34'];

const tools = createWebTools({ key: () => undefined, fetchFn, lookup });
const offlineTools = createWebTools({ key: () => undefined, fetchFn, lookup, pcOnline: () => false });
const onlineTools = createWebTools({ key: () => undefined, fetchFn, lookup, pcOnline: () => true });

const fetchTool = tools.find((tool) => tool.name === 'web_fetch')!;
const offlineFetch = offlineTools.find((tool) => tool.name === 'web_fetch')!;
const onlineFetch = onlineTools.find((tool) => tool.name === 'web_fetch')!;

test('web_fetch: a page becomes its text — scripts, styles and comments gone, entities decoded', async () => {
  assert.equal(
    pageText('<p>a</p><script>evil()</script><style>.s{}</style><p>b&nbsp;&amp; c</p>'),
    'a\nb & c',
  );
  const text = await fetchTool.execute({ url: 'https://example.com/page' }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] });
  assert.match(text, /Morning/);
  assert.match(text, /first & last/);
  assert.match(text, /second line/);
  assert.doesNotMatch(text, /alert|evil|note|\.x\{\}/);
});

test('web_fetch: JSON passes through, errors and binaries say what to use instead', async () => {
  assert.equal(await fetchTool.execute({ url: 'https://example.com/api.json' }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] }), '{"ok":true}');
  await assert.rejects(fetchTool.execute({ url: 'https://example.com/gone' }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] }), /HTTP 404/);
  await assert.rejects(fetchTool.execute({ url: 'https://example.com/pic' }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] }), /image\/png.*browser tools/s);
});

test('web_fetch: stays on the public internet — the local network is refused', async () => {
  for (const url of ['https://localhost/secret', 'https://127.0.0.1:8787/mimi.db', 'https://192.168.1.1/admin']) {
    await assert.rejects(fetchTool.execute({ url }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] }), /local network/i);
  }
});

test('web_fetch: with no PC agent the errors never point at the browser tools (WP5 5a)', async () => {
  const context = { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] };
  // Offline: the page still needs JavaScript, but the message says what is actually missing.
  await assert.rejects(offlineFetch.execute({ url: 'https://example.com/empty' }, context), /connected PC agent — there is none right now/);
  await assert.rejects(offlineFetch.execute({ url: 'https://example.com/pic' }, context), /none right now/);
  // A connected PC (or no accessor at all): the browser tools are the way, as before.
  await assert.rejects(onlineFetch.execute({ url: 'https://example.com/empty' }, context), /use the browser tools to see it rendered/);
  await assert.rejects(fetchTool.execute({ url: 'https://example.com/empty' }, context), /use the browser tools to see it rendered/);
});

// ---------- WP5 5b: search backends (Serper → Brave → DuckDuckGo) and the short caches ----------

const CTX = { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] };
type BackendMood = 'ok' | 'fail-http' | 'throw' | 'captcha' | 'empty';

function searchHarness(options: {
  keys?: Record<string, string>;
  moods?: Partial<Record<'serper' | 'brave' | 'duckduckgo', BackendMood>>;
  searchBackend?: SearchBackend;
  now?: () => number;
}) {
  const calls: Array<{ backend: string; url: string; headers: Headers }> = [];
  const fetchFn = (async (input: string | URL | Request, init?: RequestInit) => {
    const url = String((input as { url?: unknown } | undefined)?.url ?? input);
    const backend = url.includes('serper.dev')
      ? 'serper'
      : url.includes('api.search.brave.com')
        ? 'brave'
        : url.includes('duckduckgo')
          ? 'duckduckgo'
          : 'other';
    calls.push({ backend, url, headers: new Headers(init?.headers) });
    const mood = options.moods?.[backend as 'serper' | 'brave' | 'duckduckgo'] ?? 'ok';
    if (mood === 'throw') {
      const error = new Error('timed out');
      error.name = 'TimeoutError';
      throw error;
    }
    if (mood === 'fail-http') return new Response('bad key', { status: backend === 'brave' ? 422 : 401 });
    if (backend === 'serper') {
      return Response.json({ organic: [{ title: 'Serper result', link: 'https://example.com/serper', snippet: 'from serper' }] });
    }
    if (backend === 'brave') {
      return Response.json({ web: { results: [{ title: 'Brave result', url: 'https://example.com/brave', description: 'from brave' }] } });
    }
    // What DuckDuckGo really answers when it takes a caller for a robot: 202, a page with no results.
    if (mood === 'captcha') return new Response('<div class="anomaly-modal__box">Unfortunately, bots use DuckDuckGo too.</div>', { status: 202 });
    if (mood === 'empty') return new Response('<div class="no-results">No results.</div>');
    if (backend === 'duckduckgo') {
      return new Response(
        '<div class="result results_links results_links_deep web-result "><a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.com%2Fddg&amp;rut=x">DDG result</a>' +
          '<a class="result__snippet" href="x">from ddg</a></div>',
      );
    }
    return new Response('', { status: 200 });
  }) as unknown as typeof fetch;
  const keys = options.keys ?? {};
  const tools = createWebTools({
    key: (name) => keys[name],
    fetchFn,
    ...(options.searchBackend !== undefined ? { searchBackend: options.searchBackend } : {}),
    ...(options.now ? { now: options.now } : {}),
  });
  return {
    webSearch: tools.find((tool) => tool.name === 'web_search')!,
    calls,
    count: (backend: string) => calls.filter((call) => call.backend === backend).length,
  };
}

const BOTH_KEYS = { SERPER_API_KEY: 'serper-key', BRAVE_API_KEY: 'brave-key' };

test('web_search backends: auto uses Serper first when its key is set, and Brave is not called', async () => {
  const harness = searchHarness({ keys: BOTH_KEYS });
  const out = await harness.webSearch.execute({ query: 'ข่าววันนี้' }, CTX);
  assert.match(out, /1\. Serper result\n {3}https:\/\/example\.com\/serper\n {3}from serper/);
  assert.deepEqual([harness.count('serper'), harness.count('brave'), harness.count('duckduckgo')], [1, 0, 0]);
  assert.equal(harness.calls[0]!.headers.get('x-api-key'), 'serper-key');
});

test('web_search backends: auto with only a Brave key uses Brave (documented request shape)', async () => {
  const harness = searchHarness({ keys: { BRAVE_API_KEY: 'brave-key' } });
  const out = await harness.webSearch.execute({ query: 'ข่าววันนี้', max_results: 3 }, CTX);
  assert.match(out, /1\. Brave result\n {3}https:\/\/example\.com\/brave\n {3}from brave/);
  assert.deepEqual([harness.count('serper'), harness.count('brave'), harness.count('duckduckgo')], [0, 1, 0]);
  const call = harness.calls.find((entry) => entry.backend === 'brave')!;
  assert.equal(call.headers.get('x-subscription-token'), 'brave-key');
  assert.equal(call.headers.get('accept'), 'application/json');
  const params = new URL(call.url).searchParams;
  assert.equal(params.get('q'), 'ข่าววันนี้');
  assert.equal(params.get('count'), '3');
  assert.equal(params.get('search_lang'), 'th');
  assert.equal(params.get('text_decorations'), 'false');
  assert.equal(params.get('country'), null, 'TH is not a Brave country code, so no country is sent');
});

test('web_search backends: an explicit backend is tried first even when the other key exists', async () => {
  const brave = searchHarness({ keys: BOTH_KEYS, searchBackend: 'brave' });
  assert.match(await brave.webSearch.execute({ query: 'q' }, CTX), /Brave result/);
  assert.deepEqual([brave.count('serper'), brave.count('brave'), brave.count('duckduckgo')], [0, 1, 0]);

  // The same choice arriving through the MIMI_SEARCH_BACKEND app setting.
  const serper = searchHarness({ keys: { ...BOTH_KEYS, MIMI_SEARCH_BACKEND: 'serper' } });
  assert.match(await serper.webSearch.execute({ query: 'q' }, CTX), /Serper result/);
  assert.deepEqual([serper.count('serper'), serper.count('brave'), serper.count('duckduckgo')], [1, 0, 0]);

  // An unknown setting value reads as auto (keyed backends in order).
  const bogus = searchHarness({ keys: { ...BOTH_KEYS, MIMI_SEARCH_BACKEND: 'bogus' } });
  assert.match(await bogus.webSearch.execute({ query: 'q' }, CTX), /Serper result/);
  assert.deepEqual([bogus.count('serper'), bogus.count('brave')], [1, 0]);
});

test('web_search backends: a rejected Serper key falls through to Brave without failing the tool', async () => {
  const harness = searchHarness({ keys: BOTH_KEYS, moods: { serper: 'fail-http' } });
  const out = await harness.webSearch.execute({ query: 'q' }, CTX);
  assert.match(out, /Brave result/);
  assert.deepEqual([harness.count('serper'), harness.count('brave'), harness.count('duckduckgo')], [1, 1, 0]);
});

test('web_search backends: timeout then HTTP failure falls through to DuckDuckGo, with the key note', async () => {
  const harness = searchHarness({ keys: BOTH_KEYS, moods: { serper: 'throw', brave: 'fail-http' } });
  const out = await harness.webSearch.execute({ query: 'q' }, CTX);
  assert.match(out, /1\. DDG result/);
  assert.match(out, /Add a Serper or Brave API key under "Tool keys" in the app settings for steadier results/);
  assert.deepEqual([harness.count('serper'), harness.count('brave'), harness.count('duckduckgo')], [1, 1, 1]);

  // No keys at all: DuckDuckGo straight away (and the same note).
  const keyless = searchHarness({});
  assert.match(await keyless.webSearch.execute({ query: 'q' }, CTX), /DDG result/);
  assert.deepEqual([keyless.count('serper'), keyless.count('brave'), keyless.count('duckduckgo')], [0, 0, 1]);
});

test('web_search backends: explicit DuckDuckGo uses no keyed backend and carries no fallback note', async () => {
  const harness = searchHarness({ keys: BOTH_KEYS, searchBackend: 'duckduckgo' });
  const out = await harness.webSearch.execute({ query: 'q' }, CTX);
  assert.match(out, /DDG result/);
  assert.doesNotMatch(out, /DuckDuckGo fallback/);
  assert.deepEqual([harness.count('serper'), harness.count('brave'), harness.count('duckduckgo')], [0, 0, 1]);
});

test('web_search backends: every backend failing throws an error naming the keys to add', async () => {
  const harness = searchHarness({ keys: BOTH_KEYS, moods: { serper: 'throw', brave: 'throw', duckduckgo: 'fail-http' } });
  await assert.rejects(
    harness.webSearch.execute({ query: 'q' }, CTX),
    /Serper:.*Brave:.*DuckDuckGo:.*add a Serper \(SERPER_API_KEY\) or Brave \(BRAVE_API_KEY\) API key under "Tool keys"/s,
  );
  assert.deepEqual([harness.count('serper'), harness.count('brave'), harness.count('duckduckgo')], [1, 1, 1]);
});

test('web_search backends: a DuckDuckGo robot check is an error that says so, never "No results"', async () => {
  const blocked = searchHarness({ moods: { duckduckgo: 'captcha' } });
  await assert.rejects(blocked.webSearch.execute({ query: 'q' }, CTX), /blocked.*robot check.*Serper \(SERPER_API_KEY\)/s);
  // A search that really found nothing still says so, and a blocked one is not cached.
  const empty = searchHarness({ moods: { duckduckgo: 'empty' } });
  assert.match(await empty.webSearch.execute({ query: 'q' }, CTX), /^No results\./);
  await assert.rejects(blocked.webSearch.execute({ query: 'q' }, CTX), /robot check/);
  assert.equal(blocked.count('duckduckgo'), 2);
});

test('web_search cache: a repeated query hits the cache (no second HTTP call) until the TTL passes', async () => {
  let now = 1_000_000;
  const harness = searchHarness({ keys: BOTH_KEYS, now: () => now });
  const first = await harness.webSearch.execute({ query: 'cache me' }, CTX);
  assert.equal(await harness.webSearch.execute({ query: 'cache me' }, CTX), first);
  assert.equal(harness.count('serper'), 1, 'the repeat did not call Serper again');
  // A different result count is a different cache entry.
  await harness.webSearch.execute({ query: 'cache me', max_results: 2 }, CTX);
  assert.equal(harness.count('serper'), 2);
  now += WEB_CACHE_TTL_MS + 1;
  await harness.webSearch.execute({ query: 'cache me' }, CTX);
  assert.equal(harness.count('serper'), 3, 'after the TTL the query is fetched again');
});

test('web_search cache: entries are bounded, the oldest untouched query is evicted', async () => {
  const harness = searchHarness({ keys: { SERPER_API_KEY: 'serper-key' } });
  for (let index = 0; index <= 100; index++) await harness.webSearch.execute({ query: `q${index}` }, CTX);
  assert.equal(harness.count('serper'), 101);
  await harness.webSearch.execute({ query: 'q0' }, CTX);
  assert.equal(harness.count('serper'), 102, 'q0 was evicted by the 101st entry');
  await harness.webSearch.execute({ query: 'q100' }, CTX);
  assert.equal(harness.count('serper'), 102, 'q100 is still cached');
});

test('web_fetch cache: a repeated URL is served from memory (sliced per call) until the TTL passes', async () => {
  let now = 5_000_000;
  let httpCalls = 0;
  const fetchFn = (async () => {
    httpCalls++;
    return new Response('<html><body><p>cached page text here</p></body></html>', {
      status: 200,
      headers: { 'content-type': 'text/html; charset=utf-8' },
    });
  }) as unknown as typeof fetch;
  const tools = createWebTools({ key: () => undefined, fetchFn, now: () => now });
  const fetchTool = tools.find((tool) => tool.name === 'web_fetch')!;
  const url = 'https://example.com/cached';
  const first = await fetchTool.execute({ url }, CTX);
  assert.equal(await fetchTool.execute({ url }, CTX), first);
  assert.equal(httpCalls, 1, 'the repeat did not fetch again');
  assert.equal(await fetchTool.execute({ url, max_chars: 6 }, CTX), first.slice(0, 6));
  assert.equal(httpCalls, 1, 'a shorter slice still comes from the cache');
  await fetchTool.execute({ url: 'https://example.com/other' }, CTX);
  assert.equal(httpCalls, 2, 'a different URL is fetched');
  now += WEB_CACHE_TTL_MS + 1;
  await fetchTool.execute({ url }, CTX);
  assert.equal(httpCalls, 3, 'after the TTL the page is fetched again');
});
