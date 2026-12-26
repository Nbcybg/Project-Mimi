import type { SearchEngine, SearchFailure, SearchServiceDef, SearchServiceView, SearchView } from '@mimi/shared';
import { safeFetch } from '../workflows/net-guard.ts';

/**
 * The web search services behind `web_search`: the built-in ones and those the user added
 * (Hub → Search services). What a service answers was written by strangers: it is read as
 * plain data here and handed on as untrusted text.
 */

/** One thing the person fills in for a service. A zone is a name, the others are secrets. */
export interface SearchField {
  env: string;
  kind: 'key' | 'login' | 'password' | 'zone';
}

export interface BuiltInService {
  id: string;
  name: string;
  /** Where a signed-in person finds what the fields ask for. */
  keyUrl: string;
  fields: SearchField[];
  /** Whose results it hands on. Google and Bing take no new customers themselves (Bing's API ended
   *  2025-08-11, Google's Custom Search JSON API is closed to new ones), so they are reached through these. */
  engines?: SearchEngine[];
  /** The setting that holds the chosen engine, when there is a choice. */
  engineEnv?: string;
}

/** Services Mimi knows, in the order they are tried. DuckDuckGo needs no key and is always the last resort. */
export const BUILT_IN_SEARCH: readonly BuiltInService[] = [
  { id: 'serper', name: 'Serper', keyUrl: 'https://serper.dev/api-keys', fields: [{ env: 'SERPER_API_KEY', kind: 'key' }], engines: ['google'] },
  { id: 'brave', name: 'Brave Search', keyUrl: 'https://api-dashboard.search.brave.com/app/keys', fields: [{ env: 'BRAVE_API_KEY', kind: 'key' }] },
  { id: 'exa', name: 'Exa', keyUrl: 'https://dashboard.exa.ai/api-keys', fields: [{ env: 'EXA_API_KEY', kind: 'key' }] },
  { id: 'tavily', name: 'Tavily', keyUrl: 'https://app.tavily.com/home', fields: [{ env: 'TAVILY_API_KEY', kind: 'key' }] },
  { id: 'serpapi', name: 'SerpApi', keyUrl: 'https://serpapi.com/manage-api-key', fields: [{ env: 'SERPAPI_API_KEY', kind: 'key' }], engines: ['google', 'bing'], engineEnv: 'SERPAPI_ENGINE' },
  { id: 'searchapi', name: 'SearchApi', keyUrl: 'https://www.searchapi.io/users/sign_in', fields: [{ env: 'SEARCHAPI_API_KEY', kind: 'key' }], engines: ['google', 'bing'], engineEnv: 'SEARCHAPI_ENGINE' },
  {
    id: 'brightdata',
    name: 'Bright Data',
    keyUrl: 'https://brightdata.com/cp/zones',
    fields: [
      { env: 'BRIGHTDATA_API_KEY', kind: 'key' },
      { env: 'BRIGHTDATA_ZONE', kind: 'zone' },
    ],
    engines: ['google', 'bing'],
    engineEnv: 'BRIGHTDATA_ENGINE',
  },
  {
    id: 'dataforseo',
    name: 'DataForSEO',
    keyUrl: 'https://app.dataforseo.com/api-access',
    fields: [
      { env: 'DATAFORSEO_LOGIN', kind: 'login' },
      { env: 'DATAFORSEO_PASSWORD', kind: 'password' },
    ],
    engines: ['google', 'bing'],
    engineEnv: 'DATAFORSEO_ENGINE',
  },
];
export const DUCKDUCKGO = { id: 'duckduckgo', name: 'DuckDuckGo' } as const;

const SEARCH_TIMEOUT_MS = 15_000;
/** A test before saving answers before a client stops waiting for the save (15 s). */
export const SEARCH_TEST_TIMEOUT_MS = 12_000;
/** An own service's answer is read up to here; a search page is far smaller. */
const MAX_ANSWER_BYTES = 2 * 1024 * 1024;
/** How much text one result keeps: prices are often only in there. */
const SNIPPET_CHARS = 900;
const MAX_OWN_SERVICES = 20;
/** What a test searches for when the person typed nothing. */
export const SEARCH_TEST_QUERY = 'Bangkok weather';

/** Country codes the Brave Web Search API accepts for `country` (its API reference, checked
 *  2026-12-12). Thailand is not among them, so a Thai region sends `search_lang` only. */
const BRAVE_COUNTRIES = new Set([
  'AR', 'AU', 'AT', 'BE', 'BR', 'CA', 'CL', 'DK', 'FI', 'FR', 'DE', 'GR', 'HK', 'IN', 'ID', 'IT', 'JP', 'KR',
  'MY', 'MX', 'NL', 'NZ', 'NO', 'CN', 'PL', 'PT', 'PH', 'RU', 'SA', 'ZA', 'ES', 'SE', 'CH', 'TW', 'TR', 'GB', 'US',
]);

export interface SearchResult {
  title: string;
  link: string;
  snippet: string;
  date?: string;
}

export interface SearchAnswer {
  /** Lines before the results: a direct answer, a knowledge box. */
  lead: string[];
  results: SearchResult[];
}

/** Why a search failed, with a reason a client can put into words. */
export class SearchError extends Error {
  readonly reason: SearchFailure;
  constructor(reason: SearchFailure, message: string) {
    super(message);
    this.reason = reason;
  }
}

/** A service the user added, with its key when one is stored. */
export interface OwnSearchService {
  def: SearchServiceDef;
  key?: string;
}

export interface SearchOptions {
  key: (name: string) => string | undefined;
  region: { country: string; language: string };
  fetchFn: typeof fetch;
  timeoutMs?: number;
}

/** Text of an HTML fragment: tags dropped, the common entities decoded, spaces folded. */
export function htmlText(fragment: string): string {
  return fragment
    .replace(/<[^>]+>/g, '')
    .replace(/&quot;/g, '"')
    .replace(/&#x27;|&#39;/g, "'")
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&nbsp;/g, ' ')
    .replace(/&amp;/g, '&')
    .replace(/\s+/g, ' ')
    .trim();
}

/** Results of DuckDuckGo's HTML page (no key needed): title, real link, snippet. */
export function parseDuckDuckGo(html: string): Array<{ title: string; link: string; snippet: string }> {
  const results: Array<{ title: string; link: string; snippet: string }> = [];
  const blocks = html.split(/<div class="result results_links/).slice(1);
  for (const block of blocks) {
    const anchor = /<a[^>]*class="result__a"[^>]*href="([^"]*)"[^>]*>([\s\S]*?)<\/a>/.exec(block);
    if (!anchor) continue;
    let link = anchor[1]!.replace(/&amp;/g, '&');
    const target = /[?&]uddg=([^&]+)/.exec(link);
    if (target) link = decodeURIComponent(target[1]!);
    else if (link.startsWith('//')) link = `https:${link}`;
    if (/duckduckgo\.com\/y\.js/.test(link)) continue; // ads
    const snippet = /class="result__snippet"[^>]*>([\s\S]*?)<\/a>/.exec(block);
    results.push({ title: htmlText(anchor[2]!), link, snippet: snippet ? htmlText(snippet[1]!) : '' });
  }
  return results;
}

/** Takes keys out of a text, as typed and as they look inside an address. */
function withoutKeys(text: string, keys: string[]): string {
  return keys.filter(Boolean).reduce((left, key) => left.split(key).join('[key]').split(encodeURIComponent(key)).join('[key]'), text);
}

function reasonOf(status: number, own: boolean): SearchFailure {
  if (status === 402 || status === 429 || status === 432 || status === 433) return 'quota';
  if (status === 401 || (status === 403 && !own)) return 'key';
  if (status === 403) return 'refused';
  return 'service';
}

/** Every failure as a SearchError, with the keys taken out of its words. */
async function guarded<T>(service: string, keys: string[], run: () => Promise<T>): Promise<T> {
  try {
    return await run();
  } catch (error) {
    if (error instanceof SearchError) throw new SearchError(error.reason, withoutKeys(error.message, keys));
    const { name, message } = error as Error;
    if (name === 'TimeoutError' || name === 'AbortError') throw new SearchError('timeout', `${service} did not answer in time`);
    throw new SearchError('network', `${service} could not be reached: ${withoutKeys(message, keys)}`);
  }
}

async function readJson<T>(response: Response, service: string, own = false): Promise<T> {
  if (!response.ok) {
    const text = await limitedText(response).catch(() => '');
    // Brave says a bad key with 422, beside its own code.
    const reason = response.status === 422 && /token|subscription/i.test(text) ? 'key' : reasonOf(response.status, own);
    throw new SearchError(reason, `${service} error ${response.status}: ${text.slice(0, 200)}`);
  }
  const text = await limitedText(response);
  try {
    return JSON.parse(text) as T;
  } catch {
    throw new SearchError('shape', `${service} did not answer with JSON`);
  }
}

async function limitedText(response: Response): Promise<string> {
  const reader = response.body?.getReader();
  if (!reader) return '';
  const parts: Uint8Array[] = [];
  let size = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    size += value.byteLength;
    if (size > MAX_ANSWER_BYTES) {
      await reader.cancel().catch(() => {});
      throw new SearchError('shape', 'the answer is too large');
    }
    parts.push(value);
  }
  return Buffer.concat(parts).toString('utf8');
}

// ---------- services that answer with JSON ----------

const own = (value: unknown, key: string): unknown =>
  value !== null && typeof value === 'object' && Object.hasOwn(value, key) ? (value as Record<string, unknown>)[key] : undefined;
const at = (value: unknown, path: string): unknown => path.split('.').reduce<unknown>(own, value);
const textAt = (value: unknown, paths: string[]): string => {
  for (const path of paths) {
    const found = at(value, path);
    if (typeof found === 'string' && found.trim()) return found;
    // Exa-like services give a list of passages.
    if (Array.isArray(found) && found.length > 0 && found.every((part) => typeof part === 'string')) return found.join(' … ');
  }
  return '';
};

/** How one service is asked and where the parts are in its answer: the same for Mimi's own list and the user's services. */
interface SearchRequest {
  url: string;
  init?: RequestInit;
  /** Places to look, in order; `tasks.0.items` reaches into lists. */
  results: string[];
  title: string[];
  link: string[];
  snippet: string[];
  date?: string[];
  /** Titles and texts carry HTML. */
  html?: boolean;
  /** Entries that count (a service that mixes ads in with the results). */
  only?: (entry: unknown) => boolean;
  /** Lines before the results. */
  lead?: (body: unknown) => string[];
  /** A failure told inside a "successful" answer. */
  refuse?: (body: unknown) => SearchError | undefined;
}

interface SearchAsk {
  query: string;
  count: number;
  region: { country: string; language: string };
  /** The value of a field, by its setting's name. */
  value: (env: string) => string;
  engine: SearchEngine;
}

const posted = (body: unknown, headers: Record<string, string>): RequestInit => ({
  method: 'POST',
  headers: { ...headers, 'content-type': 'application/json' },
  body: JSON.stringify(body),
});
const market = ({ country, language }: SearchAsk['region']) => `${language}-${country.toUpperCase()}`;
const basic = (login: string, password: string) => Buffer.from(`${login}:${password}`).toString('base64');
/** The usual names of the services that hand on a search engine's page. */
const PAGE = { title: ['title'], link: ['link'], snippet: ['snippet', 'description'], date: ['date'] };
/** SerpApi and SearchApi say "nothing found" as an error in a successful answer. */
const saidError = (service: string) => (body: unknown) => {
  const error = at(body, 'error');
  if (typeof error !== 'string' || !error || /any results|no results/i.test(error)) return undefined;
  return new SearchError('service', `${service}: ${error.slice(0, 200)}`);
};

const ASK: Record<string, (ask: SearchAsk) => SearchRequest> = {
  serper: ({ query, count, region, value }) => ({
    url: 'https://google.serper.dev/search',
    init: posted({ q: query, gl: region.country, hl: region.language, num: count }, { 'X-API-KEY': value('SERPER_API_KEY') }),
    results: ['organic'],
    ...PAGE,
    lead: (body) => {
      const lead: string[] = [];
      const answer = textAt(body, ['answerBox.answer', 'answerBox.snippet']);
      if (answer) lead.push(`Answer: ${answer}`);
      const [title, type, description] = ['title', 'type', 'description'].map((part) => textAt(body, [`knowledgeGraph.${part}`]));
      if (title) lead.push(`${title}${type ? ` (${type})` : ''}${description ? `: ${description}` : ''}`);
      return lead;
    },
  }),

  /** Brave Web Search API: plain snippets with `text_decorations=false` (else they arrive wrapped in <strong> tags). */
  brave: ({ query, count, region, value }) => {
    const params = new URLSearchParams({ q: query, count: String(count), search_lang: region.language, text_decorations: 'false' });
    const country = region.country.toUpperCase();
    if (BRAVE_COUNTRIES.has(country)) params.set('country', country);
    return {
      url: `https://api.search.brave.com/res/v1/web/search?${params.toString()}`,
      init: { headers: { 'X-Subscription-Token': value('BRAVE_API_KEY'), Accept: 'application/json' } },
      results: ['web.results'],
      title: ['title'],
      link: ['url'],
      snippet: ['description'],
      date: ['age', 'page_age'],
      html: true,
    };
  },

  /** Exa's search API, with the person's own key (https://docs.exa.ai/reference/search). Its keyless
   *  endpoint is meant for trying Exa out, so Mimi does not use it. */
  exa: ({ query, count, region, value }) => ({
    url: 'https://api.exa.ai/search',
    init: posted(
      { query, numResults: count, userLocation: region.country.toUpperCase(), contents: { highlights: { maxCharacters: SNIPPET_CHARS } } },
      { 'x-api-key': value('EXA_API_KEY') },
    ),
    results: ['results'],
    title: ['title'],
    link: ['url'],
    snippet: ['highlights'],
    date: ['publishedDate'],
  }),

  /** https://docs.tavily.com/documentation/api-reference/endpoint/search */
  tavily: ({ query, count, value }) => ({
    url: 'https://api.tavily.com/search',
    init: posted({ query, max_results: count, search_depth: 'basic' }, { authorization: `Bearer ${value('TAVILY_API_KEY')}` }),
    results: ['results'],
    title: ['title'],
    link: ['url'],
    snippet: ['content'],
  }),

  /** https://serpapi.com/search-api and /bing-search-api. The key goes in the address: the one way its docs give. */
  serpapi: ({ query, region, value, engine }) => ({
    url: `https://serpapi.com/search?${new URLSearchParams({
      engine,
      q: query,
      ...(engine === 'bing' ? { mkt: market(region) } : { gl: region.country, hl: region.language }),
      api_key: value('SERPAPI_API_KEY'),
    }).toString()}`,
    results: ['organic_results'],
    ...PAGE,
    refuse: saidError('SerpApi'),
  }),

  /** https://www.searchapi.io/docs/google and /docs/bing */
  searchapi: ({ query, region, value, engine }) => ({
    url: `https://www.searchapi.io/api/v1/search?${new URLSearchParams({
      engine,
      q: query,
      ...(engine === 'bing' ? { market_code: market(region) } : { gl: region.country, hl: region.language }),
    }).toString()}`,
    init: { headers: { authorization: `Bearer ${value('SEARCHAPI_API_KEY')}` } },
    results: ['organic_results'],
    ...PAGE,
    refuse: saidError('SearchApi'),
  }),

  /** Bright Data's SERP API: the search page's address goes through the person's zone; `brd_json=1`
   *  returns it as data. Its docs give the fields for Google; Bing's are taken to be the same. */
  brightdata: ({ query, region, value, engine }) => {
    const page =
      engine === 'bing'
        ? `https://www.bing.com/search?${new URLSearchParams({ q: query, cc: region.country, setLang: market(region), brd_json: '1' }).toString()}`
        : `https://www.google.com/search?${new URLSearchParams({ q: query, gl: region.country, hl: region.language, brd_json: '1' }).toString()}`;
    return {
      url: 'https://api.brightdata.com/request',
      init: posted({ zone: value('BRIGHTDATA_ZONE'), url: page, format: 'raw' }, { authorization: `Bearer ${value('BRIGHTDATA_API_KEY')}` }),
      results: ['organic', 'results'],
      title: ['title'],
      link: ['link', 'url'],
      snippet: ['description', 'snippet'],
    };
  },

  /** https://docs.dataforseo.com/v3/serp/google/organic/live/regular/ (and /bing/). One task per call; what
   *  went wrong is told by a code in the answer, mostly beside HTTP 200. */
  dataforseo: ({ query, count, region, value, engine }) => ({
    url: `https://api.dataforseo.com/v3/serp/${engine}/organic/live/regular`,
    init: posted(
      [{ keyword: query, location_name: new Intl.DisplayNames(['en'], { type: 'region' }).of(region.country.toUpperCase()), language_code: region.language, depth: Math.max(10, count) }],
      { authorization: `Basic ${basic(value('DATAFORSEO_LOGIN'), value('DATAFORSEO_PASSWORD'))}` },
    ),
    results: ['tasks.0.result.0.items'],
    title: ['title'],
    link: ['url'],
    snippet: ['description'],
    only: (entry) => at(entry, 'type') === 'organic',
    refuse: (body) => {
      const from = Number(at(body, 'status_code')) === 20000 && at(body, 'tasks.0') ? at(body, 'tasks.0') : body;
      const code = Number(at(from, 'status_code'));
      if (code === 20000 || code === 40102) return undefined; // done; done with nothing found
      const reason = code >= 40100 && code < 40200 ? 'key' : code >= 40200 && code < 40300 ? 'quota' : 'service';
      return new SearchError(reason, `DataForSEO error ${code}: ${textAt(from, ['status_message']).slice(0, 200)}`);
    },
  }),
};

/** A result behind Google's own forwarding address, as the address it forwards to. */
function realLink(link: string): string {
  if (!/^https?:\/\/(www\.)?google\.[a-z.]+\/(url|goto)\?/i.test(link)) return link;
  const params = new URL(link).searchParams;
  const target = params.get('url') ?? params.get('q') ?? '';
  return /^https?:\/\//i.test(target) ? target : link;
}

/** Picks the results out of an answer. `strict`: the shape is a guess or the person's own words, so a miss is told. */
function readResults(body: unknown, request: SearchRequest, service: string, strict: boolean): SearchAnswer {
  const refused = request.refuse?.(body);
  if (refused) throw refused;
  const list = (strict && Array.isArray(body) ? [body] : request.results.map((path) => at(body, path))).find(Array.isArray) as unknown[] | undefined;
  if (!list && strict) throw new SearchError('shape', `${service}: no list of results in the answer`);
  const words = (entry: unknown, paths: string[]) => (request.html ? htmlText(textAt(entry, paths)) : textAt(entry, paths));
  const found = (list ?? []).filter((entry) => request.only?.(entry) ?? true);
  const results = found
    .map((entry) => {
      const date = textAt(entry, request.date ?? []).replace(/^(\d{4}-\d\d-\d\d)T.*/, '$1');
      return { title: words(entry, request.title), link: realLink(textAt(entry, request.link).trim()), snippet: words(entry, request.snippet), ...(date ? { date } : {}) };
    })
    .filter((result) => /^https?:\/\//i.test(result.link));
  if (found.length > 0 && results.length === 0) throw new SearchError('shape', `${service}: the results have no web address`);
  return { lead: request.lead?.(body) ?? [], results };
}

/** DuckDuckGo's HTML results: the one service that needs no key, and often refuses. */
async function duckDuckGo(query: string, options: SearchOptions, signal: AbortSignal): Promise<SearchAnswer> {
  const { region, fetchFn } = options;
  const response = await fetchFn(`https://html.duckduckgo.com/html/?q=${encodeURIComponent(query)}&kl=${region.country}-${region.language}`, {
    headers: { 'user-agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36' },
    signal,
  });
  if (!response.ok) throw new SearchError(reasonOf(response.status, true), `Search error ${response.status} (DuckDuckGo)`);
  const page = await limitedText(response);
  const results = parseDuckDuckGo(page);
  // A caller it takes for a robot gets a CAPTCHA page with a "successful" status. Reported
  // as "No results" the agent would tell the user there is nothing to find.
  if (results.length === 0 && (response.status === 202 || page.includes('anomaly-modal'))) {
    throw new SearchError('blocked', 'DuckDuckGo blocked this search with a robot check. Searching without a key is not reliable');
  }
  return { lead: [], results };
}

// ---------- services the user added ----------

/** Where the parts usually are, for a field the person left empty. SearXNG's own shape comes first. */
const GUESS = {
  results: ['results', 'web.results', 'organic', 'organic_results', 'items', 'data', 'webPages.value'],
  title: ['title', 'name'],
  link: ['url', 'link', 'href'],
  snippet: ['content', 'snippet', 'description', 'text', 'highlights'],
};

/** The address one search goes to: `{query}` and `{count}` filled in. */
export function ownSearchUrl(def: SearchServiceDef, query: string, count: number, key?: string): string {
  const url = new URL(def.url.replaceAll('{query}', encodeURIComponent(query)).replaceAll('{count}', String(count)));
  if (key && def.keyIn === 'query') url.searchParams.set(def.keyName || 'api_key', key);
  return url.toString();
}

async function searchOwn(service: OwnSearchService, query: string, count: number, options: SearchOptions, signal: AbortSignal): Promise<SearchAnswer> {
  const { def, key } = service;
  const headers: Record<string, string> = { accept: 'application/json' };
  if (key && def.keyIn === 'bearer') headers.authorization = `Bearer ${key}`;
  if (key && def.keyIn === 'header') headers[def.keyName || 'X-API-Key'] = key;
  // The person typed this address, so it may be on their own network. Where it points on to is
  // the answer's choice, not theirs: a redirect is not followed.
  let redirected = false;
  const response = await safeFetch(ownSearchUrl(def, query, count, key), { headers, signal }, { fetchFn: options.fetchFn, allowLocal: true, maxRedirects: 0 }).catch((error: Error) => {
    redirected = /too many redirects/.test(error.message);
    if (redirected) throw new SearchError('redirect', `${def.name} sends the search on to another address`);
    throw error;
  });
  const places = (path: string | undefined, usual: string[]) => (path ? [path] : usual);
  return readResults(
    await readJson<unknown>(response, def.name, true),
    {
      url: def.url,
      results: places(def.resultsPath, GUESS.results),
      title: places(def.titleField, GUESS.title),
      link: places(def.linkField, GUESS.link),
      snippet: places(def.snippetField, GUESS.snippet),
      html: true,
    },
    def.name,
    true,
  );
}

// ---------- one search ----------

type ReadKey = (name: string) => string | undefined;
/** Everything the service asks for is filled in. */
const isSet = (service: BuiltInService, key: ReadKey): boolean => service.fields.every((field) => key(field.env)?.trim());
/** The search engine a service is asked for: the chosen one, else its first. */
function engineOf(service: BuiltInService, key: ReadKey): SearchEngine {
  const chosen = service.engineEnv ? key(service.engineEnv)?.trim().toLowerCase() : undefined;
  return service.engines?.find((engine) => engine === chosen) ?? service.engines?.[0] ?? 'google';
}

/** Runs one search on one service; throws a SearchError with a reason. */
export async function searchWith(service: string | OwnSearchService, query: string, count: number, options: SearchOptions): Promise<SearchAnswer> {
  const signal = AbortSignal.timeout(options.timeoutMs ?? SEARCH_TIMEOUT_MS);
  let answer: SearchAnswer;
  if (typeof service !== 'string') {
    answer = await guarded(service.def.name, [service.key ?? ''], () => searchOwn(service, query, count, options, signal));
  } else if (service === DUCKDUCKGO.id) {
    answer = await guarded(DUCKDUCKGO.name, [], () => duckDuckGo(query, options, signal));
  } else {
    const known = BUILT_IN_SEARCH.find((entry) => entry.id === service);
    if (!known) throw new SearchError('service', `Unknown search service "${service}"`);
    const value = (env: string) => options.key(env)?.trim() ?? '';
    const missing = known.fields.find((field) => !value(field.env));
    if (missing) throw new SearchError('key', missing.kind === 'key' ? `${known.name} has no API key` : `${known.name} has no ${missing.kind}`);
    const secrets = known.fields.filter((field) => field.kind !== 'zone').map((field) => value(field.env));
    answer = await guarded(known.name, secrets.length > 1 ? [...secrets, basic(secrets[0]!, secrets[1]!)] : secrets, async () => {
      const request = ASK[known.id]!({ query, count, region: options.region, value, engine: engineOf(known, options.key) });
      const response = await options.fetchFn(request.url, { ...request.init, signal });
      return readResults(await readJson<unknown>(response, known.name), request, known.name, false);
    });
  }
  return {
    lead: answer.lead,
    results: answer.results.slice(0, count).map((result) => ({ ...result, snippet: result.snippet.replace(/\s+/g, ' ').trim().slice(0, SNIPPET_CHARS) })),
  };
}

/** The answer as the text an agent reads. */
export function searchText(answer: SearchAnswer): string {
  const lines = [...answer.lead, ...answer.results.map((result, index) => `${index + 1}. ${result.title}${result.date ? ` (${result.date})` : ''}\n   ${result.link}\n   ${result.snippet}`)];
  return lines.length > 0 ? lines.join('\n') : 'No results.';
}

/**
 * The services one search tries, in order: the chosen one, then the others that can be used,
 * DuckDuckGo last. Choosing DuckDuckGo itself means it alone, so no key is spent.
 */
export function searchOrder(first: string, key: (name: string) => string | undefined, services: OwnSearchService[]): Array<string | OwnSearchService> {
  if (first === DUCKDUCKGO.id) return [DUCKDUCKGO.id];
  const usable: Array<string | OwnSearchService> = [
    ...BUILT_IN_SEARCH.filter((entry) => isSet(entry, key)).map((entry) => entry.id),
    ...services.filter((service) => service.def.keyIn === 'none' || service.key),
  ];
  const idOf = (service: string | OwnSearchService) => (typeof service === 'string' ? service : service.def.id);
  return [...usable.filter((service) => idOf(service) === first), ...usable.filter((service) => idOf(service) !== first), DUCKDUCKGO.id];
}

/** The chosen first service, or `auto` when nothing (or something unknown) is chosen. */
export function firstService(value: string | undefined, services: OwnSearchService[]): string {
  const wanted = (value ?? '').trim().toLowerCase();
  const known = [...BUILT_IN_SEARCH.map((entry) => entry.id as string), DUCKDUCKGO.id, ...services.map((service) => service.def.id)];
  return known.includes(wanted) ? wanted : 'auto';
}

/** What the Search services page shows. Keys never leave the core: only whether one is set. */
export function searchView(value: string | undefined, key: (name: string) => string | undefined, services: OwnSearchService[]): SearchView {
  const first = firstService(value, services);
  const order = searchOrder(first, key, services).map((service) => (typeof service === 'string' ? service : service.def.id));
  const place = (id: string) => (order.includes(id) ? { place: order.indexOf(id) + 1 } : {});
  const views: SearchServiceView[] = [
    ...BUILT_IN_SEARCH.map((entry) => ({
      id: entry.id,
      name: entry.name,
      own: false,
      keySet: isSet(entry, key),
      keyUrl: entry.keyUrl,
      fields: entry.fields.map((field) => ({ ...field, set: Boolean(key(field.env)?.trim()) })),
      ...(entry.engines ? { engines: entry.engines, engine: engineOf(entry, key) } : {}),
      ...(entry.engineEnv ? { engineEnv: entry.engineEnv } : {}),
      ...place(entry.id),
    })),
    ...services.map((service) => ({ ...service.def, own: true, keySet: Boolean(service.key), ...place(service.def.id) })),
    { id: DUCKDUCKGO.id, name: DUCKDUCKGO.name, own: false, keySet: false, ...place(DUCKDUCKGO.id) },
  ];
  return { first, services: views };
}

// ---------- saving an own service ----------

const FIELD = /^[\w-]+(\.[\w-]+)*$/;
const KEY_NAME = /^[A-Za-z][A-Za-z0-9_-]{0,63}$/;
/** Headers the connection owns; a key does not belong in them. */
const NOT_FOR_KEYS = /^(host|cookie|content-length|content-type|transfer-encoding|connection|accept)$/i;

/** The address as one with `{query}` in it. A bare one gets SearXNG's, the usual self-hosted search. */
function addressOf(value: unknown): string {
  const typed = String(value ?? '').trim();
  const full = /^[a-z][a-z0-9+.-]*:\/\//i.test(typed) ? typed : `http${/^(localhost|[\d.]+|\[[\da-f:]+\]|[^./:]+|[^/:]+\.(local|lan|home|internal))([:/]|$)/i.test(typed) ? '' : 's'}://${typed}`;
  let url: URL;
  try {
    url = new URL(full);
  } catch {
    throw new Error('The address of the search service is not a web address.');
  }
  if (!typed || typed.length > 1000 || (url.protocol !== 'http:' && url.protocol !== 'https:')) throw new Error('The address of the search service must start with http:// or https://.');
  if (url.username || url.password) throw new Error('Put the key in the key field, not in the address.');
  // Never a search service, and what a cloud machine keeps there is its own credentials.
  if (/^169\.254\.|^\[fe80:|^metadata\./i.test(url.hostname)) throw new Error('This address cannot be used for a search service.');
  if (full.split(/[?#/]/)[2]!.includes('{')) throw new Error('{query} cannot stand in the name of the server.');
  if (full.includes('{query}')) return full;
  if (url.pathname === '/' && !url.search) return `${url.origin}/search?q={query}&format=json`;
  return `${full}${url.search ? '&' : '?'}q={query}`;
}

/** Checks what the page sent and fills in what it left out; throws with the reason. */
export function cleanSearchService(value: unknown, taken: string[]): SearchServiceDef {
  const raw = (value && typeof value === 'object' ? value : {}) as Record<string, unknown>;
  const text = (key: string) => (typeof raw[key] === 'string' ? (raw[key] as string).trim() : '');
  const name = text('name').replace(/\s+/g, ' ');
  if (!name || name.length > 60) throw new Error('The search service needs a name of up to 60 characters.');
  const keyIn = text('keyIn') || 'none';
  if (!['none', 'bearer', 'header', 'query'].includes(keyIn)) throw new Error('Choose how the key is sent.');
  const keyName = keyIn === 'header' || keyIn === 'query' ? text('keyName') : '';
  if (keyName && (!KEY_NAME.test(keyName) || NOT_FOR_KEYS.test(keyName))) throw new Error(`"${keyName}" cannot carry the key.`);
  const field = (key: string) => {
    const path = text(key);
    if (path && (path.length > 100 || !FIELD.test(path))) throw new Error(`"${path}" is not a place in the answer. Write it like web.results.`);
    return path ? { [key]: path } : {};
  };
  let id = text('id');
  // An id names a service that is there already; anything else is a new one.
  if (!taken.includes(id)) {
    if (taken.length >= MAX_OWN_SERVICES) throw new Error(`Up to ${MAX_OWN_SERVICES} search services can be added.`);
    const slug = name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 30) || 'search';
    id = `own-${slug}`;
    for (let n = 2; taken.includes(id); n += 1) id = `own-${slug}-${n}`;
  }
  return {
    id,
    name,
    url: addressOf(raw.url),
    keyIn: keyIn as SearchServiceDef['keyIn'],
    ...(keyName ? { keyName } : {}),
    ...field('resultsPath'),
    ...field('titleField'),
    ...field('linkField'),
    ...field('snippetField'),
  };
}

/** A stored key goes only to the server it was typed for; another address needs it typed again. */
export function sameServer(a: string, b: string): boolean {
  try {
    return new URL(a.replaceAll('{query}', 'q')).origin === new URL(b.replaceAll('{query}', 'q')).origin;
  } catch {
    return false;
  }
}
