#!/usr/bin/env node
import net from 'node:net';
import { pathToFileURL } from 'node:url';

// A deliberately slow TCP proxy for testing Mimi on a bad network. Put it between a client
// (Windows app, browser, Android in the same LAN) and the core:
//
//   node scripts/slow-link.mjs --listen 0.0.0.0:8788 --target 127.0.0.1:8787 \
//     --down 5kb --up 3kb --latency 300ms
//
// then point the client at ws://<this machine>:8788 instead of the core's port. Rates are per
// connection and per direction: --down is server -> client, --up is client -> server.
// Sizes accept b/kb/mb (1 kb = 1024 bytes); times accept ms/s. A plain number means bytes/s
// (and, for --outage-after/--outage-for, seconds).
//
// It imitates a bad link, not a broken one: --loss holds a slice back and sends it again
// (nothing is ever dropped), and an outage goes silent without closing the socket.

const KIB = 1024;
const HELP = `slow-link - throttle a TCP connection to imitate a bad network

Usage: node scripts/slow-link.mjs [options]

  --listen <host:port>   where clients connect        (default 0.0.0.0:8788)
  --target <host:port>   the real core               (default 127.0.0.1:8787)
  --down <rate>         server -> client rate        (default unlimited)
  --up <rate>           client -> server rate        (default unlimited)
  --latency <time>      one-way delay per chunk      (default 0)
  --jitter <time>       random extra delay, 0..jitter (default 0)
  --loss <percent>      hold that % of 1 KB slices back and send them again after a
                        retransmit wait (200 ms at first, doubling while they keep
                        failing); every byte still arrives      (default 0)
  --outage-after <time> go silent after this long: no bytes either way, socket stays
                        open (bare numbers are seconds)         (default 0 = off)
  --outage-for <time>   how long the outage lasts, then traffic carries on
                                                              (default 0 = off)
  --drop-after <bytes>  cut the link after this many downstream bytes
  --quiet               no periodic statistics
  --help                this text

It prints "LISTEN <host>:<port>" on stdout once ready, so a test can pass --listen 127.0.0.1:0
and read the real port. Binding 0.0.0.0 (the default) lets a phone in the same Wi-Fi connect;
anyone on that LAN can reach the proxy while it runs, so stop it when done.`;

export function parseSize(value) {
  const match = /^(\d+(?:\.\d+)?)\s*(b|k|kb|kib|m|mb|mib|g|gb|gib)?(?:\/s)?$/i.exec(String(value).trim());
  if (!match) throw new Error(`not a size or rate: ${value}`);
  const amount = Number(match[1]);
  const unit = (match[2] ?? 'b').toLowerCase();
  const factor = unit.startsWith('g') ? KIB ** 3 : unit.startsWith('m') ? KIB ** 2 : unit.startsWith('k') ? KIB : 1;
  return amount * factor;
}

export function parseDuration(value) {
  const match = /^(\d+(?:\.\d+)?)\s*(ms|s)?$/i.exec(String(value).trim());
  if (!match) throw new Error(`not a duration: ${value}`);
  return Number(match[1]) * ((match[2] ?? 'ms').toLowerCase() === 's' ? 1000 : 1);
}

/** A bare number is seconds here (the outage options read naturally as "after 60, for 30"). */
export function parseSeconds(value) {
  const text = String(value).trim();
  if (/^\d+(?:\.\d+)?$/.test(text)) return Number(text) * 1000;
  return parseDuration(text);
}

export function parseHostPort(value, fallbackHost = '127.0.0.1') {
  const text = String(value).trim();
  const at = text.lastIndexOf(':');
  if (at < 0) return { host: fallbackHost, port: Number(text) };
  return { host: text.slice(0, at) || fallbackHost, port: Number(text.slice(at + 1)) };
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

/** Token bucket: at most `rate` bytes/s, with a small burst so tiny frames are not split. */
function createLimiter(bytesPerSecond) {
  if (!bytesPerSecond || !Number.isFinite(bytesPerSecond) || bytesPerSecond <= 0) return { take: async () => {} };
  const rate = bytesPerSecond;
  const burst = Math.min(64 * KIB, Math.max(rate, 4 * KIB));
  let tokens = burst;
  let at = performance.now();
  return {
    async take(bytes) {
      for (;;) {
        const now = performance.now();
        tokens = Math.min(burst, tokens + ((now - at) / 1000) * rate);
        at = now;
        if (tokens >= bytes) {
          tokens -= bytes;
          return;
        }
        await sleep(Math.max(5, ((bytes - tokens) / rate) * 1000));
      }
    },
  };
}

/**
 * Writes `chunk` to `target` and waits when the socket asks us to. Resolves true when the
 * chunk went out, false when the socket closed or failed first - it never throws or rejects,
 * so a reset of one connection cannot become an unhandled rejection of the whole process.
 */
function write(target, chunk) {
  if (target.destroyed || target.writableEnded) return Promise.resolve(false);
  return new Promise((resolve) => {
    let settled = false;
    const finish = (ok) => {
      if (settled) return;
      settled = true;
      target.off('drain', onDrain);
      target.off('close', onClose);
      target.off('error', onError);
      resolve(ok);
    };
    const onDrain = () => finish(true);
    const onClose = () => finish(false);
    const onError = () => finish(false);
    target.once('drain', onDrain);
    target.once('close', onClose);
    target.once('error', onError);
    let ok;
    try {
      ok = target.write(chunk);
    } catch {
      finish(false);
      return;
    }
    if (ok) finish(true);
  });
}

/** A silent pause shared by both directions (an outage keeps the sockets open). */
function createGate() {
  let until = 0;
  return {
    hold(ms) {
      until = Math.max(until, Date.now() + ms);
    },
    async wait() {
      while (Date.now() < until) await sleep(Math.min(until - Date.now(), 200));
    },
  };
}

/**
 * Loss the way TCP shows it: the slice waits for a retransmit and is sent again. The wait
 * starts at 200 ms and doubles while the same slice keeps failing, so no byte is dropped.
 */
function createLoss(percent) {
  const chance = Math.min(Math.max(percent, 0), 99);
  let streak = 0;
  return async () => {
    while (chance > 0 && Math.random() * 100 < chance) {
      streak += 1;
      await sleep(Math.min(200 * 2 ** (streak - 1), 10_000));
    }
    streak = 0;
  };
}

/**
 * Moves bytes from `source` to `target` at `rate`, with latency, loss and outages.
 * When the source ends, everything already read is still sent before the returned
 * `done` resolves, so the caller can half-close the other side instead of destroying it.
 * `onBytes` runs after each delivered slice; returning true stops the pump.
 */
function pump(source, target, options) {
  const { rate, latency, jitter, loss, gate, onBytes } = options;
  const limiter = createLimiter(rate);
  const lose = createLoss(loss);
  let stopped = false;
  let settled = false;
  let resolveDone;
  const done = new Promise((resolve) => (resolveDone = resolve));
  const finish = () => {
    if (settled) return;
    settled = true;
    resolveDone();
  };
  let chain = Promise.resolve();
  // An error of one socket is handled by write()/the close below; never let it escape.
  source.on('error', () => {});
  target.on('error', () => {});
  source.on('end', () => {
    chain = chain.then(finish, finish);
  });
  source.on('close', () => {
    // No more data will come (end or reset): flush what was queued, then let the other side end.
    chain = chain.then(finish, finish);
  });
  source.on('data', (chunk) => {
    if (stopped) return;
    source.pause();
    chain = chain
      .then(() => forward(chunk))
      .catch(() => {})
      .finally(() => {
        if (!stopped && !source.destroyed) source.resume();
      });
  });
  async function forward(chunk) {
    const wait = latency + Math.random() * jitter;
    if (wait > 0) await sleep(wait);
    for (let offset = 0; offset < chunk.length && !stopped; ) {
      const size = Math.min(1024, chunk.length - offset);
      await gate.wait();
      await limiter.take(size);
      await lose();
      await gate.wait();
      const slice = chunk.subarray(offset, offset + size);
      if (!(await write(target, slice))) {
        stopped = true;
        finish();
        return;
      }
      offset += size;
      if (onBytes?.(size)) {
        stopped = true;
        finish();
        return;
      }
    }
  }
  return {
    done,
    stop() {
      stopped = true;
      finish();
    },
  };
}

/**
 * Starts the proxy. Returns { host, port, close } once it is listening.
 * Options: listenHost, listenPort, targetHost, targetPort, down, up, latency, jitter,
 * loss, outageAfter, outageFor, dropAfter, quiet. Rates in bytes/s, times in ms.
 */
export async function startSlowLink(options = {}) {
  const opts = {
    listenHost: '0.0.0.0',
    listenPort: 8788,
    targetHost: '127.0.0.1',
    targetPort: 8787,
    down: 0,
    up: 0,
    latency: 0,
    jitter: 0,
    loss: 0,
    outageAfter: 0,
    outageFor: 0,
    dropAfter: 0,
    quiet: false,
    ...options,
  };
  const stats = { up: 0, down: 0, connections: 0 };
  const sockets = new Set();
  const gate = createGate();
  if (opts.outageAfter > 0 && opts.outageFor > 0) {
    setTimeout(() => gate.hold(opts.outageFor), opts.outageAfter).unref();
  }
  const server = net.createServer((client) => {
    stats.connections += 1;
    sockets.add(client);
    const upstream = net.connect(opts.targetPort, opts.targetHost);
    sockets.add(upstream);
    client.setNoDelay(true);
    upstream.setNoDelay(true);
    client.on('error', () => {});
    upstream.on('error', () => {});
    let downstream = 0;
    const toServer = pump(client, upstream, {
      rate: opts.up,
      latency: opts.latency,
      jitter: opts.jitter,
      loss: opts.loss,
      gate,
      onBytes: (bytes) => {
        stats.up += bytes;
      },
    });
    const toClient = pump(upstream, client, {
      rate: opts.down,
      latency: opts.latency,
      jitter: opts.jitter,
      loss: opts.loss,
      gate,
      onBytes: (bytes) => {
        stats.down += bytes;
        downstream += bytes;
        if (opts.dropAfter > 0 && downstream >= opts.dropAfter) {
          if (!opts.quiet) console.error(`slow-link: dropping the link after ${downstream} downstream bytes`);
          client.destroy();
          upstream.destroy();
          return true;
        }
        return false;
      },
    });
    client.on('close', () => {
      stats.connections -= 1;
      sockets.delete(client);
    });
    upstream.on('close', () => sockets.delete(upstream));
    // Half-close: each direction ends the other side only once its own queued bytes are sent.
    void toServer.done.then(() => {
      if (!upstream.destroyed && !upstream.writableEnded) upstream.end();
    });
    void toClient.done.then(() => {
      if (!client.destroyed && !client.writableEnded) client.end();
    });
    void Promise.allSettled([toServer.done, toClient.done]).then(() => {
      // Both ways are finished; give the last bytes a moment to leave, then let the pair go.
      setTimeout(() => {
        client.destroy();
        upstream.destroy();
      }, 1000).unref();
    });
  });
  const ticker = opts.quiet
    ? null
    : setInterval(() => {
        console.error(`slow-link: ${stats.connections} connection(s), up ${stats.up} B, down ${stats.down} B`);
      }, 1000);
  ticker?.unref();
  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(opts.listenPort, opts.listenHost, resolve);
  });
  const address = server.address();
  const host = typeof address === 'object' && address ? address.address : opts.listenHost;
  const port = typeof address === 'object' && address ? address.port : opts.listenPort;
  return {
    host,
    port,
    stats,
    close: async () => {
      if (ticker) clearInterval(ticker);
      for (const socket of sockets) socket.destroy();
      await new Promise((resolve) => server.close(resolve));
    },
  };
}

function parseArgs(argv) {
  const options = {};
  const keys = {
    '--listen': (value, into) => Object.assign(into, prefix(parseHostPort(value, '0.0.0.0'), 'listen')),
    '--target': (value, into) => Object.assign(into, prefix(parseHostPort(value), 'target')),
    '--down': (value, into) => (into.down = parseSize(value)),
    '--up': (value, into) => (into.up = parseSize(value)),
    '--latency': (value, into) => (into.latency = parseDuration(value)),
    '--jitter': (value, into) => (into.jitter = parseDuration(value)),
    '--loss': (value, into) => (into.loss = Number(value)),
    '--outage-after': (value, into) => (into.outageAfter = parseSeconds(value)),
    '--outage-for': (value, into) => (into.outageFor = parseSeconds(value)),
    '--drop-after': (value, into) => (into.dropAfter = parseSize(value)),
    '--quiet': (_value, into) => (into.quiet = true),
  };
  for (let index = 0; index < argv.length; index += 1) {
    const arg = argv[index];
    if (arg === '--help' || arg === '-h') return { help: true };
    const [flag, inline] = arg.includes('=') ? [arg.slice(0, arg.indexOf('=')), arg.slice(arg.indexOf('=') + 1)] : [arg, undefined];
    const apply = keys[flag];
    if (!apply) throw new Error(`unknown option: ${arg}`);
    const takesValue = flag !== '--quiet';
    const value = inline ?? (takesValue ? argv[++index] : undefined);
    if (takesValue && value === undefined) throw new Error(`${flag} needs a value`);
    apply(value, options);
  }
  return { options };
}

function prefix(parsed, name) {
  return { [`${name}Host`]: parsed.host, [`${name}Port`]: parsed.port };
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  const parsed = parseArgs(process.argv.slice(2));
  if (parsed.help) {
    console.log(HELP);
  } else {
    const link = await startSlowLink(parsed.options);
    console.log(`LISTEN ${link.host}:${link.port}`);
    if (!parsed.options.quiet) {
      console.error(
        `slow-link: ${link.host}:${link.port} -> ${parsed.options.targetHost ?? '127.0.0.1'}:${parsed.options.targetPort ?? 8787}` +
          ` down=${parsed.options.down ?? 0}B/s up=${parsed.options.up ?? 0}B/s latency=${parsed.options.latency ?? 0}ms` +
          ` loss=${parsed.options.loss ?? 0}%`,
      );
    }
    for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => void link.close().then(() => process.exit(0)));
  }
}
