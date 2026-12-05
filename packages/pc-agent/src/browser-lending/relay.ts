import { randomBytes, timingSafeEqual } from 'node:crypto';
import fs from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { restrictFileToOwner } from '../file-perms.ts';

/** The native messaging host name both the registry keys and the extension use. */
export const HOST_NAME = 'app.mimi.browser';
/** Where the running PC agent publishes the relay address for the native host to read. */
export const STATE_FILE = path.join(os.homedir(), '.mimi', 'browser-lending.json');

export interface BorrowState {
  port: number;
  token: string;
  at: string;
}

export interface BorrowCommand {
  name: 'snapshot' | 'open' | 'click' | 'type' | 'press' | 'scroll' | 'tabs' | 'check';
  args?: Record<string, unknown>;
}

export interface BorrowResult {
  ok: boolean;
  data?: unknown;
  error?: string;
}

interface Pending {
  resolve: (result: BorrowResult) => void;
  reject: (error: Error) => void;
  timer: NodeJS.Timeout;
}

/**
 * A localhost relay between the PC agent's `browser_borrow_*` tools and the extension's
 * native messaging host. Only one host (one borrowed browser) is current; a host must
 * authenticate with the token in the state file, which is only readable by this user.
 */
export class BorrowRelay {
  private readonly token = randomBytes(24).toString('hex');
  private readonly stateFile: string;
  private server: net.Server | undefined;
  private listeningPort: number | undefined;
  private host: net.Socket | undefined;
  private borrowed = false;
  private browser: string | undefined;
  private nextId = 1;
  private readonly pending = new Map<number, Pending>();

  constructor(stateFile: string = STATE_FILE) {
    this.stateFile = stateFile;
  }

  async start(): Promise<number> {
    if (this.server) throw new Error('The browser lending relay is already running.');
    const server = net.createServer((socket) => this.accept(socket));
    await new Promise<void>((resolve, reject) => {
      server.once('error', reject);
      server.listen(0, '127.0.0.1', () => resolve());
    });
    this.server = server;
    const port = (server.address() as net.AddressInfo).port;
    this.listeningPort = port;
    fs.mkdirSync(path.dirname(this.stateFile), { recursive: true });
    fs.writeFileSync(this.stateFile, `${JSON.stringify({ port, token: this.token, at: new Date().toISOString() } satisfies BorrowState)}\n`, { mode: 0o600 });
    try {
      fs.chmodSync(this.stateFile, 0o600);
    } catch {
      // Windows ignores Unix permissions; the user profile still keeps other users out.
    }
    restrictFileToOwner(this.stateFile);
    return port;
  }

  async stop(): Promise<void> {
    const server = this.server;
    this.server = undefined;
    this.dropHost();
    if (server) {
      await new Promise<void>((resolve) => server.close(() => resolve()));
    }
    this.deleteState();
  }

  /** What the extension last registered, for diagnostics. */
  port(): number | undefined {
    return this.listeningPort;
  }

  info(): { browser?: string; borrowed: boolean; connected: boolean } {
    return { browser: this.browser, borrowed: this.borrowed, connected: Boolean(this.host) };
  }

  /** Sends one command to the borrowed browser and waits for the extension's answer. */
  command(command: BorrowCommand, timeoutMs = 20_000): Promise<BorrowResult> {
    if (!this.host || !this.borrowed) throw new Error('E-BORROW: no borrowed browser. Open the Mimi extension in your browser and press "Lend".');
    const id = this.nextId++;
    return new Promise<BorrowResult>((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(id);
        reject(new Error('E-BORROW: the browser did not answer in time. Check that the extension is still open and lending.'));
      }, timeoutMs);
      this.pending.set(id, { resolve, reject, timer });
      this.send(this.host!, { t: 'command', id, command });
    });
  }

  private accept(socket: net.Socket): void {
    socket.setEncoding('utf8');
    let authed = false;
    let buffer = '';
    const timer = setTimeout(() => {
      if (!authed) socket.destroy();
    }, 10_000);
    socket.on('data', (chunk: string) => {
      buffer += chunk;
      let end = buffer.indexOf('\n');
      while (end >= 0) {
        const line = buffer.slice(0, end).trim();
        buffer = buffer.slice(end + 1);
        if (!authed) {
          let hello: unknown;
          try {
            hello = JSON.parse(line);
          } catch {
            socket.destroy();
            return;
          }
          const message = hello as { t?: string; token?: string };
          // A loopback socket with a 24-byte token in a 10-second window — still compared
          // in constant time, the way every other token in this project is.
          const presented = Buffer.from(String(message.token ?? ''));
          if (message.t !== 'auth' || presented.length !== this.token.length || !timingSafeEqual(presented, Buffer.from(this.token))) {
            socket.destroy();
            return;
          }
          authed = true;
          clearTimeout(timer);
          this.send(socket, { t: 'auth-ok', ok: true });
          if (this.host && this.host !== socket) this.dropHost();
          this.host = socket;
          socket.on('close', () => {
            if (this.host === socket) this.dropHost();
          });
        } else {
          this.handleHost(JSON.parse(line));
        }
        end = buffer.indexOf('\n');
      }
    });
    socket.on('error', () => socket.destroy());
    socket.once('close', () => clearTimeout(timer));
  }

  private handleHost(message: unknown): void {
    const value = message as { t?: string; id?: number; ok?: boolean; data?: unknown; error?: string; browser?: string; active?: boolean };
    if (value.t === 'register') {
      this.browser = typeof value.browser === 'string' ? value.browser.slice(0, 40) : undefined;
      this.borrowed = false; // a new browser connection must lend again
    } else if (value.t === 'borrow') {
      this.borrowed = value.active === true;
    } else if (value.t === 'result' && typeof value.id === 'number') {
      const pending = this.pending.get(value.id);
      if (!pending) return;
      this.pending.delete(value.id);
      clearTimeout(pending.timer);
      if (value.ok) pending.resolve({ ok: true, data: value.data });
      else pending.reject(new Error(`E-BORROW: ${value.error ?? 'the browser refused the command.'}`));
    }
  }

  private send(socket: net.Socket, message: unknown): void {
    socket.write(`${JSON.stringify(message)}\n`);
  }

  private dropHost(): void {
    this.host?.destroy();
    this.host = undefined;
    this.borrowed = false;
    for (const pending of this.pending.values()) {
      clearTimeout(pending.timer);
      pending.reject(new Error('E-BORROW: the browser lending connection was closed.'));
    }
    this.pending.clear();
  }

  private deleteState(): void {
    try {
      const saved = JSON.parse(fs.readFileSync(this.stateFile, 'utf8')) as BorrowState;
      if (saved.token === this.token) fs.rmSync(this.stateFile, { force: true });
    } catch {
      // Nothing to clean up, or a newer relay owns the file now.
    }
  }
}

let current: BorrowRelay | undefined;
export function startBorrowRelay(): Promise<number> {
  if (current) return Promise.resolve(current.port()!);
  current = new BorrowRelay();
  return current.start().catch((error: unknown) => {
    current = undefined;
    throw error;
  });
}
export async function stopBorrowRelay(): Promise<void> {
  const relay = current;
  current = undefined;
  await relay?.stop();
}
export function borrowRelay(): BorrowRelay {
  if (!current) throw new Error('E-BORROW: the browser lending relay is not running.');
  return current;
}
