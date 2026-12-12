import { type ChildProcess, execFile, spawn } from 'node:child_process';
import { userCommandEnv } from '@mimi/shared';

/**
 * A client of the Agent Client Protocol, version 1: JSON-RPC 2.0, one message per line over
 * the agent's stdin and stdout. Only what Mimi uses is here. Mimi offers the agent no file
 * system and no terminal of its own; the agent uses its own tools and asks before it does.
 */

export const ACP_PROTOCOL_VERSION = 1;

/** One line longer than this is not a message anyone meant to send. */
const MAX_LINE = 20 * 1024 * 1024;
const STDERR_TAIL = 4000;
const AUTH_REQUIRED = -32000;

export interface AcpContentBlock {
  type: string;
  text?: string;
  data?: string;
  mimeType?: string;
}

export interface AcpToolCall {
  toolCallId: string;
  title?: string;
  kind?: string;
  status?: string;
  content?: unknown[];
  locations?: Array<{ path?: string; line?: number }>;
  rawInput?: unknown;
  rawOutput?: unknown;
}

export interface AcpUpdate extends Omit<AcpToolCall, 'content' | 'toolCallId'> {
  sessionUpdate: string;
  toolCallId?: string;
  content?: AcpContentBlock | unknown[];
  used?: number;
  size?: number;
}

export interface AcpPermissionOption {
  optionId: string;
  name?: string;
  kind?: string;
}

export interface AcpConfigOption {
  id: string;
  name?: string;
  category?: string;
  type?: string;
  currentValue?: unknown;
  /** Flat, or grouped as `{group, name, options}`. */
  options?: Array<{ value?: string; name?: string; options?: Array<{ value?: string; name?: string }> }>;
}

export type AcpMcpServer = { name: string; command: string; args: string[]; env: Array<{ name: string; value: string }> };

export interface AcpHandlers {
  update(update: AcpUpdate): void;
  /** Answers with the option the user's decision picks, or null to answer "cancelled". */
  permission(toolCall: AcpToolCall, options: AcpPermissionOption[]): Promise<string | null>;
}

export class AcpError extends Error {
  readonly code: number | undefined;
  constructor(message: string, code?: number) {
    super(message);
    this.name = 'AcpError';
    this.code = code;
  }

  get authRequired(): boolean {
    return this.code === AUTH_REQUIRED;
  }
}

/** The models a session offers, from the config option of category `model`. */
export function modelChoices(options: AcpConfigOption[] | undefined): { configId: string; current?: string; choices: Array<{ value: string; name: string }> } | null {
  const option = options?.find((entry) => entry.category === 'model' && (entry.type ?? 'select') === 'select');
  if (!option) return null;
  const choices = (option.options ?? [])
    .flatMap((entry) => entry.options ?? [entry as { value?: string; name?: string }])
    .filter((entry): entry is { value: string; name?: string } => typeof entry.value === 'string' && entry.value !== '')
    .map((entry) => ({ value: entry.value, name: entry.name ?? entry.value }));
  return { configId: option.id, ...(typeof option.currentValue === 'string' ? { current: option.currentValue } : {}), choices };
}

export interface AcpLaunch {
  command: string;
  args: string[];
  env: NodeJS.ProcessEnv;
  cwd: string;
}

interface Pending {
  resolve(value: unknown): void;
  reject(error: Error): void;
  timer?: NodeJS.Timeout;
}

export class AcpConnection {
  private readonly child: ChildProcess;
  private readonly handlers: AcpHandlers;
  private readonly pending = new Map<number, Pending>();
  private nextId = 1;
  private buffer = '';
  private stderr = '';
  private closed: Error | null = null;
  /** Once a turn is cancelled, every question the agent still asks is answered "cancelled". */
  private cancelled = false;

  constructor(launch: AcpLaunch, handlers: AcpHandlers) {
    this.handlers = handlers;
    this.child = spawn(launch.command, launch.args, {
      cwd: launch.cwd,
      // A coding CLI runs commands of its own: they behave as they would in a terminal.
      env: { ...userCommandEnv(launch.env), ...(process.versions.electron ? { ELECTRON_RUN_AS_NODE: '1' } : {}) },
      stdio: ['pipe', 'pipe', 'pipe'],
      windowsHide: true,
      // Its own process group on Unix, so stopping it also stops what it started.
      detached: process.platform !== 'win32',
    });
    this.child.stdout!.setEncoding('utf8');
    this.child.stdout!.on('data', (chunk: string) => this.read(chunk));
    this.child.stderr!.setEncoding('utf8');
    this.child.stderr!.on('data', (chunk: string) => {
      this.stderr = (this.stderr + chunk).slice(-STDERR_TAIL);
    });
    this.child.stdin!.on('error', () => {});
    this.child.on('error', (error) => this.fail(new AcpError(`Could not start the CLI: ${error.message}`)));
    this.child.on('close', (code) => {
      const detail = this.stderr.trim().split('\n').slice(-6).join('\n');
      this.fail(new AcpError(`The CLI stopped (exit ${code ?? 'by signal'}).${detail ? `\n${detail}` : ''}`));
    });
  }

  private fail(error: Error): void {
    if (this.closed) return;
    this.closed = error;
    for (const entry of this.pending.values()) {
      clearTimeout(entry.timer);
      entry.reject(error);
    }
    this.pending.clear();
  }

  private read(chunk: string): void {
    this.buffer += chunk;
    let newline = this.buffer.indexOf('\n');
    while (newline >= 0) {
      const line = this.buffer.slice(0, newline).trim();
      this.buffer = this.buffer.slice(newline + 1);
      if (line) this.receive(line);
      newline = this.buffer.indexOf('\n');
    }
    if (this.buffer.length > MAX_LINE) {
      this.fail(new AcpError('The CLI sent a message too large to read.'));
      this.close();
    }
  }

  private receive(line: string): void {
    let message: { id?: number | string | null; method?: string; params?: any; result?: unknown; error?: { code?: number; message?: string; data?: unknown } };
    try {
      message = JSON.parse(line);
    } catch {
      return; // a stray log line on stdout
    }
    if (typeof message !== 'object' || message === null) return;
    if (typeof message.method === 'string') {
      if (message.id === undefined || message.id === null) {
        if (message.method === 'session/update' && message.params?.update) this.handlers.update(message.params.update as AcpUpdate);
        return;
      }
      void this.answer(message.id, message.method, message.params);
      return;
    }
    const entry = typeof message.id === 'number' ? this.pending.get(message.id) : undefined;
    if (!entry) return;
    this.pending.delete(message.id as number);
    clearTimeout(entry.timer);
    if (message.error) {
      const data = typeof message.error.data === 'string' ? ` (${message.error.data})` : '';
      entry.reject(new AcpError(`${message.error.message ?? 'The CLI reported an error.'}${data}`, message.error.code));
    } else {
      entry.resolve(message.result);
    }
  }

  private async answer(id: number | string, method: string, params: any): Promise<void> {
    if (method !== 'session/request_permission') {
      this.write({ jsonrpc: '2.0', id, error: { code: -32601, message: `Mimi does not offer "${method}".` } });
      return;
    }
    let optionId: string | null = null;
    if (!this.cancelled) {
      try {
        optionId = await this.handlers.permission(params?.toolCall ?? { toolCallId: '' }, Array.isArray(params?.options) ? params.options : []);
      } catch {
        optionId = null; // a question that cannot be asked is not a yes
      }
    }
    const outcome = optionId === null || this.cancelled ? { outcome: 'cancelled' } : { outcome: 'selected', optionId };
    this.write({ jsonrpc: '2.0', id, result: { outcome } });
  }

  private write(message: unknown): void {
    if (this.closed || !this.child.stdin!.writable) return;
    this.child.stdin!.write(`${JSON.stringify(message)}\n`);
  }

  /** `timeoutMs` 0 waits as long as the process lives (a prompt turn). */
  request<T>(method: string, params: unknown, timeoutMs = 0): Promise<T> {
    if (this.closed) return Promise.reject(this.closed);
    const id = this.nextId++;
    return new Promise<T>((resolve, reject) => {
      const entry: Pending = { resolve: resolve as (value: unknown) => void, reject };
      if (timeoutMs > 0) {
        entry.timer = setTimeout(() => {
          this.pending.delete(id);
          reject(new AcpError(`The CLI did not answer "${method}" within ${Math.round(timeoutMs / 1000)} s.`));
        }, timeoutMs);
      }
      this.pending.set(id, entry);
      this.write({ jsonrpc: '2.0', id, method, params });
    });
  }

  cancel(sessionId: string): void {
    this.cancelled = true;
    this.write({ jsonrpc: '2.0', method: 'session/cancel', params: { sessionId } });
  }

  /** Ends the agent and everything it started. */
  close(): void {
    this.fail(new AcpError('The connection was closed.'));
    const child = this.child;
    if (child.exitCode !== null || child.signalCode !== null || child.pid === undefined) return;
    child.stdin?.end();
    if (process.platform === 'win32') {
      execFile('taskkill', ['/pid', String(child.pid), '/T', '/F'], { windowsHide: true }, (error) => {
        if (error) child.kill();
      });
    } else {
      try {
        process.kill(-child.pid, 'SIGTERM');
      } catch {
        child.kill('SIGTERM');
      }
    }
  }
}
