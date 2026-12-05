import dns from 'node:dns/promises';
import http from 'node:http';
import https from 'node:https';
import net from 'node:net';
import { Readable } from 'node:stream';

/**
 * Keeps workflow HTTP calls on the public internet unless a node opts in: a flow that
 * someone else edits (or an imported one) must not reach the router, the NAS, other
 * services on this machine, or a cloud metadata address.
 *
 * Checking the addresses a name resolves to is only half the job: the connection must
 * also go to the address that was checked. Otherwise a host whose DNS the attacker
 * controls passes the check with a public address and then answers the connection with
 * `127.0.0.1` or a metadata address (DNS rebinding). When this module owns the
 * transport (no injected fetch), `safeFetch` pins the connection to the checked
 * addresses instead of letting the stack resolve the name again.
 */

export type Lookup = (hostname: string) => Promise<string[]>;

const defaultLookup: Lookup = async (hostname) => (await dns.lookup(hostname, { all: true, verbatim: true })).map((entry) => entry.address);

function ipv4Private(address: string): boolean {
  const [a, b] = address.split('.').map(Number) as [number, number];
  return (
    a === 0 ||
    a === 10 ||
    a === 127 ||
    (a === 100 && b >= 64 && b <= 127) || // carrier-grade NAT (also Tailscale)
    (a === 169 && b === 254) || // link-local, cloud metadata
    (a === 172 && b >= 16 && b <= 31) ||
    (a === 192 && b === 168) ||
    (a === 198 && (b === 18 || b === 19)) ||
    a >= 224 // multicast and reserved
  );
}

/** True for loopback, private, link-local and similar addresses. */
export function isPrivateAddress(address: string): boolean {
  if (net.isIPv4(address)) return ipv4Private(address);
  const lower = address.toLowerCase();
  const mapped = /^::ffff:(\d+\.\d+\.\d+\.\d+)$/.exec(lower);
  if (mapped) return ipv4Private(mapped[1]!);
  return lower === '::' || lower === '::1' || /^f[cd]/.test(lower) || /^fe[89ab]/.test(lower) || /^ff/.test(lower);
}

/** The addresses a URL's host resolves to — after checking they are all public. */
export async function resolvePublicUrl(url: string, lookup: Lookup = defaultLookup): Promise<string[]> {
  let parsed: URL;
  try {
    parsed = new URL(url);
  } catch {
    throw new Error(`"${url}" is not a URL`);
  }
  if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') throw new Error(`only http(s) URLs are allowed, not ${parsed.protocol}`);
  const host = parsed.hostname.replace(/^\[|\]$/g, '');
  if (host === 'localhost' || host.endsWith('.localhost')) throw blocked(host);
  const addresses = net.isIP(host) ? [host] : await lookup(host).catch(() => {
    throw new Error(`cannot resolve ${host}`);
  });
  if (addresses.length === 0 || addresses.some(isPrivateAddress)) throw blocked(host);
  return addresses;
}

/** Throws unless the URL is http(s) and every address its host resolves to is public. */
export async function assertPublicUrl(url: string, lookup: Lookup = defaultLookup): Promise<void> {
  await resolvePublicUrl(url, lookup);
}

const blocked = (host: string) =>
  new Error(`${host} is on the local network; tick "อนุญาตเรียกเครือข่ายภายใน" on this node if that is intended`);

const REDIRECT_STATUS = new Set([301, 302, 303, 307, 308]);
/** Credentials must not follow a redirect to another origin. */
const SENSITIVE_HEADER = /^(authorization|proxy-authorization|cookie|cookie2)$/i;
const SENSITIVE_HEADER_PART = /(^|[-_])(auth|token|secret|key|password|passwd|credential)([-_]|$)/i;

/** Matches undici's headers timeout, so a server that never answers cannot hang a call. */
const HEADERS_TIMEOUT_MS = 300_000;

/** The transport a pinned request runs on; a test seam so the pinning itself is testable. */
export type PinnedTransport = (target: URL, options: http.RequestOptions & { lookup?: net.LookupFunction }) => http.ClientRequest;

const defaultTransport: PinnedTransport = (target, options) =>
  (target.protocol === 'https:' ? https : http).request(target, options);

function toResponse(incoming: http.IncomingMessage, method: string): Response {
  const status = incoming.statusCode ?? 200;
  const headers = new Headers();
  for (let index = 0; index + 1 < incoming.rawHeaders.length; index += 2) headers.append(incoming.rawHeaders[index]!, incoming.rawHeaders[index + 1]!);
  const bodyless = status === 204 || status === 304 || method === 'HEAD';
  return new Response(bodyless ? null : (Readable.toWeb(incoming) as unknown as ReadableStream<Uint8Array>), { status, headers });
}

/**
 * One request on the built-in http(s) stack that connects only to the given (already
 * checked) addresses. The URL keeps its name, so the Host header, TLS SNI and the
 * certificate check stay about the site the caller named — but DNS is never asked again,
 * so a name cannot be rebinded to a private address between the check and the connection.
 */
async function pinnedRequest(target: URL, init: RequestInit, addresses: string[], transport: PinnedTransport): Promise<Response> {
  const body = init.body;
  if (body !== undefined && body !== null && typeof body !== 'string' && !(body instanceof Uint8Array)) {
    // A shape this client does not speak (a stream, a blob) falls back to the platform
    // fetch: still guarded (the URL was checked), but not pinned.
    return fetch(target, { ...init, redirect: 'manual' });
  }
  const headers = new Headers(init.headers);
  // The transport owns these; a caller's copy could break or spoof them.
  for (const name of ['content-length', 'transfer-encoding', 'connection', 'host']) headers.delete(name);
  const method = (init.method ?? 'GET').toUpperCase();
  const options: http.RequestOptions & { lookup?: net.LookupFunction } = {
    method,
    headers: Object.fromEntries([...headers] as [string, string][]),
    signal: init.signal ?? AbortSignal.timeout(HEADERS_TIMEOUT_MS),
    lookup: ((_hostname: string, _options: unknown, callback: (error: Error | null, addresses: { address: string; family: number }[]) => void) => {
      // Pin: the name is resolved once (above) and every connection attempt uses that answer.
      callback(null, addresses.map((address) => ({ address, family: net.isIPv6(address) ? 6 : 4 })));
    }) as net.LookupFunction,
  };
  const request = transport(target, options);
  return new Promise<Response>((resolve, reject) => {
    request.on('response', (incoming) => resolve(toResponse(incoming, method)));
    request.on('error', reject);
    if (body !== undefined && body !== null) request.end(body);
    else request.end();
  });
}

export interface SafeFetchOptions {
  /** Tests and connector runtimes inject their own fetch; production uses the global one. */
  fetchFn?: typeof fetch;
  lookup?: Lookup;
  /** The caller explicitly opted in to local/private destinations. */
  allowLocal?: boolean;
  /** Redirects followed before giving up; defaults to 5. */
  maxRedirects?: number;
  /** Test seam for the pinned transport; production uses http/https.request. */
  transport?: PinnedTransport;
  /** Called with every URL a request is about to go to; the last call is where redirects ended. */
  onTarget?: (url: URL) => void;
}

/**
 * Fetches a URL while re-checking every redirect target. `assertPublicUrl` alone is not
 * enough: a public URL can redirect to the router or a cloud metadata address — and a
 * check alone is not enough either, because the connection must go to the address that
 * was checked. When this module owns the transport, the connection is pinned to it.
 *
 * Note: an injected `fetchFn` without a `lookup` turns the guard off (tests rely on
 * this); a production caller that injects a real fetch without a lookup therefore
 * disables the private-network check.
 */
export async function safeFetch(url: string, init: RequestInit = {}, options: SafeFetchOptions = {}): Promise<Response> {
  const call = options.fetchFn ?? fetch;
  const maxRedirects = options.maxRedirects ?? 5;
  const guard = !options.allowLocal && !(options.fetchFn && !options.lookup);
  // With no injected fetch the request runs on this module's own transport, which pins
  // the connection to the addresses the guard resolved.
  const pin = guard && !options.fetchFn;
  let target: URL;
  try {
    target = new URL(url);
  } catch {
    throw new Error(`"${url}" is not a URL`);
  }
  let request = init;
  for (let hop = 0; ; hop++) {
    let addresses: string[] | undefined;
    if (guard) {
      if (pin) addresses = await resolvePublicUrl(target.toString(), options.lookup);
      else await assertPublicUrl(target.toString(), options.lookup);
    }
    options.onTarget?.(target);
    const response = pin
      ? await pinnedRequest(target, request, addresses!, options.transport ?? defaultTransport)
      : await call(target, { ...request, redirect: 'manual' });
    const location = response.headers.get('location');
    if (!REDIRECT_STATUS.has(response.status) || !location) return response;
    if (hop >= maxRedirects) {
      await response.body?.cancel().catch(() => {});
      throw new Error(`too many redirects for ${url}`);
    }
    await response.body?.cancel().catch(() => {});
    let next: URL;
    try {
      next = new URL(location, target);
    } catch {
      return response;
    }
    const headers = new Headers(request.headers);
    if (next.origin !== target.origin) {
      for (const name of [...headers.keys()]) {
        if (SENSITIVE_HEADER.test(name) || SENSITIVE_HEADER_PART.test(name)) headers.delete(name);
      }
    }
    request = { ...request, headers };
    const method = String(request.method ?? 'GET').toUpperCase();
    if (response.status === 303 || ((response.status === 301 || response.status === 302) && method === 'POST')) {
      headers.delete('content-type');
      headers.delete('content-length');
      request = { ...request, method: 'GET', body: undefined };
    }
    target = next;
  }
}
