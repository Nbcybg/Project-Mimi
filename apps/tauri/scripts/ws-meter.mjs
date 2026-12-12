#!/usr/bin/env node
// A TCP forwarder that counts what a WebSocket client really receives, per connection.
// Used to measure the Android NotifyService (hello name "tauri-android") separately from
// the page's own socket ("web"): raw bytes, HTTP handshake, WebSocket frames by message type,
// welcome size, close code, and connection lifetime. Writes JSONL events and a summary line.
//
//   node apps/tauri/scripts/ws-meter.mjs --listen 0.0.0.0:8787 --target 127.0.0.1:8789 \
//     --log apps/tauri/out/an1-meter.jsonl --tick 30
import net from 'node:net';
import fs from 'node:fs';

const KIB = 1024;

function parseHostPort(value, fallbackHost = '127.0.0.1') {
  const text = String(value).trim();
  const at = text.lastIndexOf(':');
  if (at < 0) return { host: fallbackHost, port: Number(text) };
  return { host: text.slice(0, at) || fallbackHost, port: Number(text.slice(at + 1)) };
}

function parseArgs(argv) {
  const options = { listenHost: '0.0.0.0', listenPort: 8787, targetHost: '127.0.0.1', targetPort: 8789, log: '', tick: 30, label: '' };
  for (let index = 0; index < argv.length; index += 1) {
    const arg = argv[index];
    const [flag, inline] = arg.includes('=') ? [arg.slice(0, arg.indexOf('=')), arg.slice(arg.indexOf('=') + 1)] : [arg, undefined];
    const value = inline ?? argv[index + 1];
    const takes = ['--listen', '--target', '--log', '--tick', '--label'];
    if (takes.includes(flag)) {
      if (inline === undefined) index += 1;
      if (flag === '--listen') Object.assign(options, prefix(parseHostPort(value, '0.0.0.0'), 'listen'));
      else if (flag === '--target') Object.assign(options, prefix(parseHostPort(value), 'target'));
      else if (flag === '--log') options.log = value;
      else if (flag === '--tick') options.tick = Number(value);
      else if (flag === '--label') options.label = value;
    } else if (flag === '--help' || flag === '-h') {
      console.log('ws-meter --listen host:port --target host:port [--log file] [--tick seconds] [--label text]');
      process.exit(0);
    } else {
      throw new Error(`unknown option: ${arg}`);
    }
  }
  return options;
}

function prefix(parsed, name) {
  return { [`${name}Host`]: parsed.host, [`${name}Port`]: parsed.port };
}

function iso() {
  return new Date().toISOString();
}

/** Counts one direction of one connection: HTTP handshake then WebSocket frames. */
class Side {
  constructor(name) {
    this.name = name; // 'up' (client -> server) or 'down' (server -> client)
    this.total = 0; // every TCP payload byte, handshake included
    this.handshake = 0;
    this.head = Buffer.alloc(0);
    this.upgraded = false;
    this.websocket = null; // set by the request side
    this.rest = Buffer.alloc(0);
    this.fragments = null;
    this.frames = 0;
    this.control = { ping: 0, pong: 0, close: 0 };
    this.byType = new Map(); // message type -> { count, bytes }
    this.hello = null;
    this.welcome = null;
    this.close = null;
  }

  record(type, bytes) {
    const entry = this.byType.get(type) ?? { count: 0, bytes: 0 };
    entry.count += 1;
    entry.bytes += bytes;
    this.byType.set(type, entry);
  }

  feed(chunk) {
    this.total += chunk.length;
    if (!this.upgraded) {
      this.head = Buffer.concat([this.head, chunk]);
      const end = this.head.indexOf('\r\n\r\n');
      if (end < 0) return;
      this.handshake = end + 4;
      const rest = this.head.subarray(end + 4);
      this.upgraded = true;
      this.onHead(this.head.subarray(0, end).toString('latin1'));
      this.push(rest);
    } else {
      this.push(chunk);
    }
    if (this.upgraded && this.websocket) this.parseFrames();
  }

  push(chunk) {
    if (chunk.length) this.rest = this.rest.length ? Buffer.concat([this.rest, chunk]) : Buffer.from(chunk);
  }

  onHead(head) {
    if (this.name === 'up') {
      const requestLine = head.split('\r\n', 1)[0] ?? '';
      this.websocket = /upgrade:\s*websocket/i.test(head);
      this.record(`http-request ${requestLine.split(' ')[1] ?? ''}`, this.handshake);
    } else {
      const status = head.split('\r\n', 1)[0] ?? '';
      this.record(`http-response ${status}`, this.handshake);
    }
  }

  parseFrames() {
    for (;;) {
      const buffer = this.rest;
      if (buffer.length < 2) return;
      const first = buffer[0];
      const second = buffer[1];
      const fin = (first & 0x80) !== 0;
      const opcode = first & 0x0f;
      const masked = (second & 0x80) !== 0;
      let length = second & 0x7f;
      let offset = 2;
      if (length === 126) {
        if (buffer.length < 4) return;
        length = buffer.readUInt16BE(2);
        offset = 4;
      } else if (length === 127) {
        if (buffer.length < 10) return;
        length = Number(buffer.readBigUInt64BE(2));
        offset = 10;
      }
      let mask = null;
      if (masked) {
        if (buffer.length < offset + 4) return;
        mask = buffer.subarray(offset, offset + 4);
        offset += 4;
      }
      if (buffer.length < offset + length) return;
      let payload = buffer.subarray(offset, offset + length);
      if (mask) {
        const copy = Buffer.from(payload);
        for (let index = 0; index < copy.length; index += 1) copy[index] ^= mask[index & 3];
        payload = copy;
      }
      this.rest = buffer.subarray(offset + length);
      this.frames += 1;
      if (opcode === 8) {
        this.control.close += 1;
        const code = payload.length >= 2 ? payload.readUInt16BE(0) : null;
        const reason = payload.length > 2 ? payload.subarray(2).toString('utf8') : '';
        this.close = { code, reason, by: this.name };
        this.record('close', length);
        continue;
      }
      if (opcode === 9) {
        this.control.ping += 1;
        this.record('ping', length);
        continue;
      }
      if (opcode === 10) {
        this.control.pong += 1;
        this.record('pong', length);
        continue;
      }
      if (opcode === 0) {
        if (!this.fragments) continue;
        this.fragments.chunks.push(payload);
        if (fin) {
          const whole = Buffer.concat(this.fragments.chunks);
          this.onMessage(this.fragments.opcode, whole);
          this.fragments = null;
        }
        continue;
      }
      if (!fin) {
        this.fragments = { opcode, chunks: [payload] };
        continue;
      }
      this.onMessage(opcode, payload);
    }
  }

  onMessage(opcode, payload) {
    if (opcode !== 1) {
      this.record(opcode === 2 ? 'binary' : `opcode-${opcode}`, payload.length);
      return;
    }
    let type = 'text';
    try {
      const json = JSON.parse(payload.toString('utf8'));
      type = typeof json.type === 'string' ? json.type : 'json-without-type';
      if (type === 'hello') this.hello = { name: json.name ?? '', role: json.role ?? '' };
      if (type === 'welcome') this.welcome = { bytes: payload.length, agents: Array.isArray(json.agents) ? json.agents.length : 0, version: json.version ?? '' };
    } catch {
      type = 'invalid-json';
    }
    this.record(type, payload.length);
  }

  snapshot() {
    return {
      total: this.total,
      handshake: this.handshake,
      frames: this.frames,
      control: this.control,
      hello: this.hello,
      welcome: this.welcome,
      close: this.close,
      byType: Object.fromEntries([...this.byType.entries()].map(([type, entry]) => [type, { ...entry }])),
    };
  }
}

const options = parseArgs(process.argv.slice(2));
const logStream = options.log ? fs.createWriteStream(options.log, { flags: 'a' }) : null;
const writeEvent = (event) => {
  const line = JSON.stringify({ at: iso(), ...event });
  if (logStream) logStream.write(`${line}\n`);
  return line;
};

let nextId = 0;
const live = new Map();
const server = net.createServer((client) => {
  const id = ++nextId;
  const connection = {
    id,
    start: Date.now(),
    up: new Side('up'),
    down: new Side('down'),
    name: '',
  };
  live.set(id, connection);
  writeEvent({ event: 'open', conn: id, peer: `${client.remoteAddress}:${client.remotePort}`, label: options.label || undefined });
  const upstream = net.connect(options.targetPort, options.targetHost);
  client.setNoDelay(true);
  upstream.setNoDelay(true);
  client.on('error', () => upstream.destroy());
  upstream.on('error', () => client.destroy());
  client.on('data', (chunk) => {
    connection.up.feed(chunk);
    // The response side only knows it is a WebSocket once the request said so.
    if (connection.up.websocket) connection.down.websocket = true;
    if (!upstream.destroyed) upstream.write(chunk);
    if (connection.up.hello && !connection.name) {
      connection.name = connection.up.hello.name;
      writeEvent({ event: 'hello', conn: id, name: connection.up.hello.name, role: connection.up.hello.role });
    }
    if (connection.up.welcome && !connection.welcomeLogged) {
      connection.welcomeLogged = true;
      writeEvent({ event: 'welcome', conn: id, name: connection.name, ...connection.up.welcome });
    }
  });
  upstream.on('data', (chunk) => {
    connection.down.feed(chunk);
    if (!client.destroyed) client.write(chunk);
  });
  const finish = (why) => {
    if (!live.has(id)) return;
    live.delete(id);
    const durationMs = Date.now() - connection.start;
    const event = {
      event: 'close',
      conn: id,
      name: connection.name || 'unknown',
      why,
      durationMs,
      up: connection.up.snapshot(),
      down: connection.down.snapshot(),
    };
    writeEvent(event);
    const downTypes = Object.entries(event.down.byType)
      .map(([type, entry]) => `${type}=${entry.count}/${entry.bytes}B`)
      .slice(0, 8)
      .join(' ');
    console.log(
      `[${iso()}] conn ${id} ${event.name} closed (${why}) after ${(durationMs / 1000).toFixed(1)}s ` +
        `down ${event.down.total}B up ${event.up.total}B welcome ${event.down.welcome?.bytes ?? event.up.welcome?.bytes ?? '-'}B ` +
        `close ${event.down.close?.code ?? event.up.close?.code ?? '-'} | ${downTypes}`,
    );
    client.destroy();
    upstream.destroy();
  };
  client.on('close', () => finish('client-closed'));
  upstream.on('close', () => finish('upstream-closed'));
});
server.on('error', (error) => {
  console.error(`ws-meter: ${error.message}`);
  process.exit(1);
});

const ticker = options.tick > 0
  ? setInterval(() => {
      for (const connection of live.values()) {
        writeEvent({
          event: 'tick',
          conn: connection.id,
          name: connection.name || 'unknown',
          uptimeMs: Date.now() - connection.start,
          up: connection.up.snapshot(),
          down: connection.down.snapshot(),
        });
      }
    }, options.tick * 1000)
  : null;
ticker?.unref();

server.listen(options.listenPort, options.listenHost, () => {
  const address = server.address();
  console.log(`ws-meter listening on ${address.address}:${address.port} -> ${options.targetHost}:${options.targetPort}`);
  writeEvent({ event: 'listen', at: undefined, address: `${address.address}:${address.port}`, target: `${options.targetHost}:${options.targetPort}` });
});

const stop = () => {
  if (ticker) clearInterval(ticker);
  writeEvent({ event: 'stop' });
  logStream?.end();
  server.close(() => process.exit(0));
  setTimeout(() => process.exit(0), 500).unref();
};
process.on('SIGINT', stop);
process.on('SIGTERM', stop);
