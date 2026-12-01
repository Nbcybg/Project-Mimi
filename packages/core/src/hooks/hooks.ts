import { spawn } from 'node:child_process';
import '@mimi/shared'; // turns off the lookup of programs in the current folder (Windows)
import fs from 'node:fs';
import { z } from 'zod';

/**
 * Lifecycle hooks (the parity checklist's biggest platform gap): the user's own code,
 * run by the core at fixed moments of an agent's life —
 *
 * - `PreToolUse` — before the permission gate: a hook can stop a call outright (deterministic,
 *   no model, no question asked). Exit code 2 (shell), HTTP 403 (http) or `block: …` (mcp) blocks.
 * - `PostToolUse` — after a tool ran, with its result (auto-format a file the agent edited, log).
 * - `SessionStart` — when a chat session opened itself.
 * - `TurnEnd` — when a chat turn finished, with why it finished.
 *
 * The file is `user/hooks.json`; it is re-read when it changes, so a hook applies without a
 * restart. Three kinds of target: `shell` (a command), `http` (a request) and `mcp` (a tool of a
 * connected MCP server). Hooks never see the core's environment, only a clean PATH plus the
 * payload variables below.
 */

export const HOOK_EVENTS = ['PreToolUse', 'PostToolUse', 'SessionStart', 'TurnEnd'] as const;
export type HookEvent = (typeof HOOK_EVENTS)[number];

/** What a hook process may inherit: never the core's own keys, tokens or secrets. */
const BASE_ENV = [
  'PATH', 'Path', 'PATHEXT', 'SystemRoot', 'SYSTEMROOT', 'ComSpec', 'HOME', 'USERPROFILE',
  'APPDATA', 'LOCALAPPDATA', 'TEMP', 'TMP', 'LANG', 'ProgramFiles', 'ProgramData',
];

const MAX_NOTE = 300;
const DEFAULT_TIMEOUT_MS = 10_000;

const HookSchema = z
  .object({
    /** A name for the notes the core writes when this hook fails or blocks. */
    name: z.string().min(1).max(64).optional(),
    event: z.enum(HOOK_EVENTS),
    /** A regular expression matched against the tool name (PreToolUse / PostToolUse). Default: every tool. */
    matcher: z.string().max(200).optional(),
    type: z.enum(['shell', 'http', 'mcp']),
    /** shell: the command to run. {{…}} placeholders from the payload are filled in. */
    command: z.string().min(1).optional(),
    /** http: the URL to call (https or http — a hook is the user's own machine, like a custom tool). */
    url: z.string().url().optional(),
    method: z.string().max(10).optional(),
    headers: z.record(z.string(), z.string()).optional(),
    /** http: a body template; without one the whole payload is sent as JSON. */
    body: z.string().optional(),
    /** mcp: the tool of a connected MCP server, e.g. "mcp_notify_alert". */
    tool: z.string().min(1).optional(),
    /** mcp: arguments; string values are {{…}} templates from the payload. */
    input: z.record(z.string(), z.unknown()).optional(),
    timeoutMs: z.number().int().min(100).max(120_000).optional(),
    enabled: z.boolean().optional(),
  })
  .strict();

export interface HookDefinition extends z.infer<typeof HookSchema> {}

/** What a hook is told. Shell hooks get it as JSON on stdin and as `MIMI_*` variables too. */
export interface HookPayload {
  event: HookEvent;
  tool?: string;
  risk?: string;
  /** The permission summary of the call, as the chat's approval card words it. */
  summary?: string;
  input?: unknown;
  /** PostToolUse only. */
  result?: { ok: boolean; output: string };
  agent?: string;
  chatId?: number;
  sessionId?: number;
  thread?: string;
  traceId?: string;
  /** TurnEnd only: why the turn ended. */
  reason?: string;
}

/** `{{…}}` placeholders filled from the payload; `{{input}}` and `{{result}}` are JSON. */
export function renderHookTemplate(text: string, payload: HookPayload): string {
  return text.replace(/\{\{\s*([a-zA-Z]+)\s*\}\}/g, (_, raw: string) => {
    const key = raw;
    const value = (payload as unknown as Record<string, unknown>)[key];
    if (value === undefined || value === null) return '';
    return typeof value === 'object' ? JSON.stringify(value) : String(value);
  });
}

export interface HookEngineOptions {
  /** `user/hooks.json`. */
  file: string;
  /** Runs a tool of a connected MCP server for `mcp` hooks; returns its text output. */
  callMcp?: (tool: string, input: Record<string, unknown>, timeoutMs: number) => Promise<string>;
  /** Where the user sees what a hook did (a failed hook never breaks the turn; it is noted). */
  note?: (text: string) => void;
  /** Test seams. */
  env?: NodeJS.ProcessEnv;
  spawnFn?: typeof spawn;
  fetchFn?: typeof fetch;
  now?: () => number;
}

interface RunOutcome {
  blocked: string | null;
  failed: string | null;
}

export class HookEngine {
  private readonly options: HookEngineOptions;
  private mtimeMs: number | null = null;
  private hooks: HookDefinition[] = [];
  private broken = '';

  constructor(options: HookEngineOptions) {
    this.options = options;
    this.load();
  }

  /** Re-reads the file when it changed. A broken file keeps the last good list working. */
  load(): void {
    let stat: fs.Stats;
    try {
      stat = fs.statSync(this.options.file);
    } catch {
      // No hooks file is the normal case on a fresh install: nothing to run, nothing to say.
      this.mtimeMs = null;
      this.hooks = [];
      this.broken = '';
      return;
    }
    try {
      if (stat.mtimeMs === this.mtimeMs) return;
      this.mtimeMs = stat.mtimeMs;
      const raw = JSON.parse(fs.readFileSync(this.options.file, 'utf8')) as unknown;
      const list = Array.isArray((raw as { hooks?: unknown }).hooks) ? (raw as { hooks: unknown[] }).hooks : raw;
      if (!Array.isArray(list)) throw new Error('expected a list of hooks (or {"hooks": [...]})');
      this.hooks = list.map((entry, index) => {
        const parsed = HookSchema.safeParse(entry);
        if (!parsed.success) throw new Error(`hook #${index + 1}: ${z.prettifyError(parsed.error)}`);
        const hook = parsed.data;
        if (hook.type === 'shell' && !hook.command) throw new Error(`hook #${index + 1}: a shell hook needs "command"`);
        if (hook.type === 'http' && !hook.url) throw new Error(`hook #${index + 1}: an http hook needs "url"`);
        if (hook.type === 'mcp' && !hook.tool) throw new Error(`hook #${index + 1}: an mcp hook needs "tool"`);
        if (hook.matcher !== undefined) void new RegExp(hook.matcher);
        return hook;
      });
      this.broken = '';
    } catch (error) {
      const message = `hooks: ${(error as Error).message}`;
      if (message !== this.broken) {
        this.broken = message;
        this.options.note?.(message);
      }
    }
  }

  private hooksFor(event: HookEvent, tool?: string): HookDefinition[] {
    this.load();
    return this.hooks.filter((hook) => {
      if (hook.enabled === false || hook.event !== event) return false;
      if (hook.matcher !== undefined && tool !== undefined && !new RegExp(hook.matcher).test(tool)) return false;
      return true;
    });
  }

  private label(hook: HookDefinition): string {
    return hook.name ?? `${hook.type} ${hook.command ?? hook.url ?? hook.tool ?? ''}`.trim().slice(0, 60);
  }

  /** Runs every hook of one event; never throws (a failing hook is noted and does not stop work). */
  private async run(event: HookEvent, payload: HookPayload): Promise<RunOutcome[]> {
    const tool = payload.tool;
    const outcomes: RunOutcome[] = [];
    for (const hook of this.hooksFor(event, tool)) {
      try {
        outcomes.push(await this.runOne(hook, { ...payload, event }));
      } catch (error) {
        const failed = `${error instanceof Error ? error.message : String(error)}`.slice(0, MAX_NOTE);
        outcomes.push({ blocked: null, failed });
      }
    }
    return outcomes;
  }

  private async runOne(hook: HookDefinition, payload: HookPayload): Promise<RunOutcome> {
    const timeoutMs = hook.timeoutMs ?? DEFAULT_TIMEOUT_MS;
    if (hook.type === 'shell') return this.runShell(hook, payload, timeoutMs);
    if (hook.type === 'http') return this.runHttp(hook, payload, timeoutMs);
    return this.runMcp(hook, payload, timeoutMs);
  }

  private async runShell(hook: HookDefinition, payload: HookPayload, timeoutMs: number): Promise<RunOutcome> {
    const env: Record<string, string> = {};
    for (const key of BASE_ENV) {
      const value = (this.options.env ?? process.env)[key];
      if (value !== undefined) env[key] = value;
    }
    env.MIMI_EVENT = payload.event;
    env.MIMI_TOOL = payload.tool ?? '';
    env.MIMI_AGENT = payload.agent ?? '';
    env.MIMI_SUMMARY = payload.summary ?? '';
    env.MIMI_INPUT = JSON.stringify(payload.input ?? {});
    env.MIMI_RESULT = JSON.stringify(payload.result ?? null);
    env.MIMI_REASON = payload.reason ?? '';
    env.MIMI_THREAD = payload.thread ?? '';
    env.MIMI_TRACE_ID = payload.traceId ?? '';
    env.MIMI_CHAT_ID = payload.chatId !== undefined ? String(payload.chatId) : '';
    env.MIMI_SESSION_ID = payload.sessionId !== undefined ? String(payload.sessionId) : '';
    const spawned = (this.options.spawnFn ?? spawn)(renderHookTemplate(hook.command!, payload), {
      shell: true,
      env,
      stdio: ['pipe', 'pipe', 'pipe'],
      windowsHide: true,
    });
    const timer = setTimeout(() => spawned.kill(), timeoutMs);
    let stdout = '';
    let stderr = '';
    spawned.stdout?.on('data', (chunk: Buffer) => {
      if (stdout.length < 4000) stdout += chunk.toString('utf8');
    });
    spawned.stderr?.on('data', (chunk: Buffer) => {
      if (stderr.length < 4000) stderr += chunk.toString('utf8');
    });
    const stdinError = await new Promise<Error | null>((resolve) => {
      spawned.stdin?.on('error', (error: Error) => resolve(error));
      spawned.stdin?.end(JSON.stringify(payload), () => resolve(null));
    });
    const code = await new Promise<number | null>((resolve) => {
      spawned.on('error', () => resolve(null));
      spawned.on('close', (exitCode) => resolve(exitCode));
    });
    clearTimeout(timer);
    if (stdinError) return { blocked: null, failed: stdinError.message };
    if (code === 2) {
      const reason = (stderr.trim() || stdout.trim() || 'no reason given').slice(0, MAX_NOTE);
      return { blocked: reason, failed: null };
    }
    if (code !== 0) return { blocked: null, failed: `exit code ${code}${stderr.trim() ? `: ${stderr.trim().slice(0, 200)}` : ''}` };
    return { blocked: null, failed: null };
  }

  private async runHttp(hook: HookDefinition, payload: HookPayload, timeoutMs: number): Promise<RunOutcome> {
    const fetchFn = this.options.fetchFn ?? fetch;
    const method = (hook.method ?? (hook.body !== undefined ? 'POST' : 'GET')).toUpperCase();
    const headers: Record<string, string> = { ...(hook.headers ?? {}) };
    let body: string | undefined;
    if (hook.body !== undefined) {
      body = renderHookTemplate(hook.body, payload);
      if (!Object.keys(headers).some((key) => key.toLowerCase() === 'content-type')) headers['Content-Type'] = 'text/plain';
    } else if (method !== 'GET' && method !== 'HEAD') {
      body = JSON.stringify(payload);
      if (!Object.keys(headers).some((key) => key.toLowerCase() === 'content-type')) headers['Content-Type'] = 'application/json';
    }
    const response = await fetchFn(hook.url!, {
      method,
      headers,
      ...(body !== undefined ? { body } : {}),
      signal: AbortSignal.timeout(timeoutMs),
    });
    const text = await response.text().catch(() => '');
    if (response.status === 403) {
      return { blocked: (text.trim() || `http 403 from ${hook.url}`).slice(0, MAX_NOTE), failed: null };
    }
    if (!response.ok) return { blocked: null, failed: `http ${response.status}` };
    return { blocked: null, failed: null };
  }

  private async runMcp(hook: HookDefinition, payload: HookPayload, timeoutMs: number): Promise<RunOutcome> {
    if (!this.options.callMcp) return { blocked: null, failed: 'no MCP connection in this context' };
    const input: Record<string, unknown> = {};
    for (const [key, value] of Object.entries(hook.input ?? {})) {
      input[key] = typeof value === 'string' ? renderHookTemplate(value, payload) : value;
    }
    const output = (await this.options.callMcp(hook.tool!, input, timeoutMs)).trim();
    if (/^block\b:?\s*/i.test(output)) {
      return { blocked: output.replace(/^block\b:?\s*/i, '').slice(0, MAX_NOTE) || 'no reason given', failed: null };
    }
    return { blocked: null, failed: null };
  }

  /**
   * `PreToolUse`: evaluated before the permission gate. `blocked` is the denial the model
   * sees (and the reason the user is told); a failing hook is only noted, never blocks.
   */
  async preToolUse(payload: HookPayload): Promise<{ blocked: string | null }> {
    const outcomes = await this.run('PreToolUse', payload);
    let blocked: string | null = null;
    for (const hook of this.hooksFor('PreToolUse', payload.tool)) {
      const outcome = outcomes.shift();
      if (!outcome) continue;
      if (outcome.failed) {
        this.options.note?.(`hook ${this.label(hook)}: ${outcome.failed}`);
        continue;
      }
      if (outcome.blocked) {
        blocked = `Blocked by hook "${this.label(hook)}": ${outcome.blocked}. It was not run.`;
        break;
      }
    }
    return { blocked };
  }

  /** `PostToolUse`: after the tool ran, with its result. A failure is noted, nothing more. */
  async postToolUse(payload: HookPayload): Promise<void> {
    const outcomes = await this.run('PostToolUse', payload);
    const hooks = this.hooksFor('PostToolUse', payload.tool);
    outcomes.forEach((outcome, index) => {
      if (outcome?.failed) this.options.note?.(`hook ${this.label(hooks[index]!)}: ${outcome.failed}`);
    });
  }

  /** `SessionStart`: a chat session opened itself. */
  async sessionStart(payload: HookPayload): Promise<void> {
    for (const outcome of await this.run('SessionStart', payload)) {
      if (outcome.failed) this.options.note?.(`hook (SessionStart): ${outcome.failed}`);
    }
  }

  /** `TurnEnd`: a chat turn finished. */
  async turnEnd(payload: HookPayload): Promise<void> {
    for (const outcome of await this.run('TurnEnd', payload)) {
      if (outcome.failed) this.options.note?.(`hook (TurnEnd): ${outcome.failed}`);
    }
  }
}
