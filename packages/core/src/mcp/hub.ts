import fs from 'node:fs';
import path from 'node:path';
import { type McpServerSpec, type McpServerView, type McpToolView, RISK_LEVELS, type RiskLevel } from '@mimi/shared';
import { z } from 'zod';
import { listServerSkills, type McpSkillEntry, SKILLS_EXTENSION } from '../skills/mcp-skills.ts';
import { renderTemplate, truncateOutput } from '../tools/custom-tools.ts';
import { PC_OFFLINE, type PcRunner } from '../tools/executor.ts';
import type { ToolContext, ToolDefinition } from '../tools/registry.ts';
import { callResultText, HttpLink, McpClient, type McpCallResult, type McpLink, type McpTool, SseLink, StdioLink } from './client.ts';
import { replaceFile } from '../app/replace-file.ts';

export const MCP_SERVER_NAME = /^[a-z0-9][a-z0-9-]{0,23}$/;

const serverSchema = z.strictObject({
  name: z.string().regex(MCP_SERVER_NAME, 'lowercase letters, digits and "-" (no "_"), up to 24'),
  title: z.string().optional(),
  enabled: z.boolean().default(true),
  transport: z.enum(['stdio', 'http', 'sse']),
  command: z.string().optional(),
  args: z.array(z.string()).optional(),
  cwd: z.string().optional(),
  env: z.record(z.string(), z.string()).optional(),
  url: z.string().optional(),
  headers: z.record(z.string(), z.string()).optional(),
  risk: z.enum(RISK_LEVELS).optional(),
  untrusted: z.boolean().optional(),
  trial: z.boolean().optional(),
  runsOn: z.enum(['core', 'pc']).optional(),
});

interface CachedServer {
  tools: McpTool[];
  checkedAt?: string;
  latencyMs?: number;
  error?: string;
  /** The server's skill list (names, descriptions, file digests; never file contents). */
  skills?: McpSkillEntry[];
  /** The server offers skills and the list could not be read. */
  skillsError?: string;
}

/** Environment a stdio server starts with: enough to find programs, none of Mimi's keys. */
const BASE_ENV = ['PATH', 'Path', 'PATHEXT', 'SystemRoot', 'SYSTEMROOT', 'ComSpec', 'HOME', 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'TEMP', 'TMP', 'LANG', 'ProgramFiles', 'ProgramData'];

/** How a dropped MCP transport is retried: at once, then with an exponential backoff. */
export interface McpReconnectOptions {
  /** First backoff step in milliseconds; each failed attempt doubles it. Default 1000. */
  baseMs?: number;
  /** Longest wait between attempts. Default 60_000. */
  maxMs?: number;
  /** Attempts after a drop before giving up. Default 5; 0 turns reconnecting off. */
  maxAttempts?: number;
}

/** The part of a cached entry that survives a failed health check. */
const skillsOf = (cached: CachedServer | undefined): Pick<CachedServer, 'skills'> => (cached?.skills ? { skills: cached.skills } : {});

export interface McpHubOptions {
  /** `tools/mcp/servers.json`: the servers (synced with the user folder). */
  configPath: string;
  /** Machine-local cache of each server's tool list. */
  cachePath: string;
  /** Values for {{secret.NAME}} in env and headers. */
  secret(name: string): string | undefined;
  /** Where servers marked `runsOn: "pc"` run; without it they run here. */
  pc?: PcRunner;
  /** Automatic reconnect after a dropped session; on by default. */
  reconnect?: boolean | McpReconnectOptions;
  /** Tests swap the transport. */
  link?(spec: McpServerSpec, render: (text: string) => string): McpLink;
  /** A server's skill list is not what it was. */
  skillsChanged?(): void;
}

/** What the hub needs from a connection: a real MCP client, or a stand-in that works through the PC agent. */
export interface McpSession {
  listTools(): Promise<McpTool[]>;
  callTool(name: string, args: unknown, signal?: AbortSignal, context?: ToolContext): Promise<McpCallResult>;
  close(): Promise<void>;
  onClose?: (error: Error) => void;
  /** What the server declared; absent for a stand-in that cannot tell. */
  readonly capabilities?: { extensions?: Record<string, unknown> };
  request?(method: string, params?: unknown, options?: { signal?: AbortSignal; timeoutMs?: number }): Promise<unknown>;
}

/** An MCP server that runs on the user's PC: every call is a message to the PC agent, which keeps the server alive. */
class PcMcpSession implements McpSession {
  private readonly runner: PcRunner;
  private readonly spec: Record<string, unknown>;

  constructor(runner: PcRunner, spec: Record<string, unknown>) {
    this.runner = runner;
    this.spec = spec;
  }

  private run(input: Record<string, unknown>, context?: ToolContext): Promise<string> {
    const fallback: ToolContext = { traceId: 'mcp', thread: 'mcp', agent: 'mcp', allowedDirs: [] };
    return this.runner.execute('mcp_session', { ...input, spec: this.spec }, context ?? fallback);
  }

  async listTools(): Promise<McpTool[]> {
    return JSON.parse(await this.run({ action: 'list' })) as McpTool[];
  }

  async callTool(name: string, args: unknown, signal?: AbortSignal, context?: ToolContext): Promise<McpCallResult> {
    const base: ToolContext = context ?? { traceId: 'mcp', thread: 'mcp', agent: 'mcp', allowedDirs: [] };
    return JSON.parse(await this.run({ action: 'call', tool: name, arguments: args ?? {} }, { ...base, signal: signal ?? base.signal })) as McpCallResult;
  }

  async close(): Promise<void> {
    await this.run({ action: 'close' }).catch(() => {});
  }

  capabilities?: { extensions?: Record<string, unknown> };

  /** A PC agent from before this does not know the action; the server then shows no skills. */
  async readCapabilities(): Promise<void> {
    this.capabilities = JSON.parse(await this.run({ action: 'capabilities' })) as { extensions?: Record<string, unknown> };
  }

  async request(method: string, params?: unknown, options: { signal?: AbortSignal } = {}): Promise<unknown> {
    const base: ToolContext = { traceId: 'mcp', thread: 'mcp', agent: 'mcp', allowedDirs: [], ...(options.signal ? { signal: options.signal } : {}) };
    return JSON.parse(await this.run({ action: 'request', method, params: params ?? {} }, base)) as unknown;
  }
}

/** Tool names of MCP servers: `mcp_<server>_<tool>`, in the characters models accept. */
export function mcpToolName(server: string, tool: string): string {
  const clean = tool
    .replace(/([a-z0-9])([A-Z])/g, '$1_$2')
    .toLowerCase()
    .replace(/[^a-z0-9_-]+/g, '_')
    .replace(/^_+|_+$/g, '');
  return `mcp_${server}_${clean || 'tool'}`.slice(0, 64);
}

/** The model sees the server's JSON schema; anything zod cannot read becomes "any object". */
function inputSchemaOf(schema: Record<string, unknown> | undefined): z.ZodType<Record<string, unknown>> {
  const loose = z.record(z.string(), z.unknown());
  if (!schema || schema.type !== 'object') return loose;
  try {
    return z.fromJSONSchema(schema as Parameters<typeof z.fromJSONSchema>[0]) as z.ZodType<Record<string, unknown>>;
  } catch {
    return loose;
  }
}

/**
 * The MCP servers the user added and the tools they offer. Connections open on the
 * first call and stay up; the tool list is read when a server is saved or refreshed
 * and kept on disk, so agents can list MCP tools before any connection is made.
 */
export class McpHub {
  private readonly options: McpHubOptions;
  private readonly live = new Map<string, Promise<McpSession>>();
  private readonly reconnecting = new Map<string, ReturnType<typeof setTimeout>>();
  private disposed = false;

  constructor(options: McpHubOptions) {
    this.options = options;
  }

  servers(): McpServerSpec[] {
    if (!fs.existsSync(this.options.configPath)) return [];
    const raw = JSON.parse(fs.readFileSync(this.options.configPath, 'utf8')) as { servers?: unknown[] };
    const out: McpServerSpec[] = [];
    for (const entry of raw.servers ?? []) {
      const parsed = serverSchema.safeParse(entry);
      if (parsed.success) out.push(parsed.data);
      else console.error(`mcp: skipped a server in ${this.options.configPath}: ${parsed.error.issues[0]?.message}`);
    }
    return out;
  }

  server(name: string): McpServerSpec | undefined {
    return this.servers().find((spec) => spec.name === name);
  }

  views(): McpServerView[] {
    const cache = this.cache();
    return this.servers().map((spec) => {
      const cached = cache[spec.name];
      return {
        ...spec,
        tools: (cached?.tools ?? []).map((tool) => this.toolView(spec, tool)),
        ...(cached?.checkedAt ? { checkedAt: cached.checkedAt } : {}),
        ...(cached?.latencyMs !== undefined ? { latencyMs: cached.latencyMs } : {}),
        ...(cached?.error ? { error: cached.error } : {}),
        ...(cached?.skills ? { skillCount: cached.skills.length } : {}),
        ...(cached?.skillsError ? { skillsError: cached.skillsError } : {}),
      };
    });
  }

  save(input: McpServerSpec, renameFrom?: string): McpServerSpec {
    const spec = serverSchema.parse(input);
    if (spec.transport === 'stdio' && !spec.command?.trim()) throw new Error('Fill in the command that starts the MCP server.');
    if (spec.transport === 'http' || spec.transport === 'sse') {
      try {
        const url = new URL(spec.url ?? '');
        if (url.protocol !== 'http:' && url.protocol !== 'https:') throw new Error('http');
      } catch {
        throw new Error('Fill in the MCP server URL (http:// or https://).');
      }
    }
    const servers = this.servers();
    const from = renameFrom ?? spec.name;
    // A screen that does not know "trial" (it sends none) must not end it by switching the server off and on.
    const before = servers.find((entry) => entry.name === from);
    if (spec.trial === undefined && before?.trial && before.command === spec.command && before.url === spec.url) spec.trial = true;
    if (spec.name !== from && servers.some((entry) => entry.name === spec.name)) throw new Error(`There is already an MCP server "${spec.name}".`);
    const next = servers.filter((entry) => entry.name !== from && entry.name !== spec.name);
    next.push(spec);
    next.sort((a, b) => a.name.localeCompare(b.name));
    this.write(next);
    void this.disconnect(from);
    if (from !== spec.name) {
      void this.disconnect(spec.name);
      this.setCache(from, undefined);
    }
    return spec;
  }

  remove(name: string): boolean {
    const servers = this.servers();
    const next = servers.filter((entry) => entry.name !== name);
    if (next.length === servers.length) return false;
    this.write(next);
    void this.disconnect(name);
    this.setCache(name, undefined);
    return true;
  }

  /** Connects (again) and reads the tool list; the error, if any, is kept for the screen. */
  async refresh(name: string): Promise<McpServerView> {
    const spec = this.server(name);
    if (!spec) throw new Error(`Unknown MCP server "${name}".`);
    await this.disconnect(name);
    const started = Date.now();
    try {
      const client = await this.client(name);
      const tools = await client.listTools();
      // `listTools` proves the server is alive; the round-trip time is its health figure.
      this.cancelReconnect(name);
      const latencyMs = Date.now() - started;
      this.setCache(name, { tools, checkedAt: new Date().toISOString(), latencyMs, ...(await this.readSkillList(client, name)) });
    } catch (error) {
      const previous = this.cache()[name];
      this.setCache(name, { tools: previous?.tools ?? [], checkedAt: new Date().toISOString(), error: (error as Error).message.slice(0, 500), ...skillsOf(previous) });
      await this.disconnect(name);
      this.scheduleReconnect(name);
    }
    return this.views().find((view) => view.name === name)!;
  }

  /** The skills a server listed last time; undefined when it offers none. Never connects. */
  listedSkills(name: string): McpSkillEntry[] | undefined {
    return this.cache()[name]?.skills;
  }

  /** One request over a server's connection (used to read the files of an approved skill). */
  async request(name: string, method: string, params: unknown, signal?: AbortSignal): Promise<unknown> {
    const client = await this.client(name);
    if (!client.request) throw new Error(`MCP server "${name}" cannot be asked for "${method}".`);
    return client.request(method, params, { signal, timeoutMs: 60_000 });
  }

  /**
   * The skill list, when the server declares the skills extension. Its failure does not
   * take the server's tools down: the reason is kept for the screen and the old list stays.
   */
  private async readSkillList(client: McpSession, name: string): Promise<Pick<CachedServer, 'skills' | 'skillsError'>> {
    try {
      if (client instanceof PcMcpSession) await client.readCapabilities();
      if (!client.capabilities?.extensions?.[SKILLS_EXTENSION] || !client.request) return {};
      return { skills: await listServerSkills((method, params) => client.request!(method, params, { timeoutMs: 60_000 })) };
    } catch (error) {
      // An older PC agent does not know these requests: that is not a fault of the server.
      if (client instanceof PcMcpSession && !client.capabilities) return {};
      return { ...skillsOf(this.cache()[name]), skillsError: (error as Error).message.slice(0, 500) };
    }
  }

  /** Tool names agents may list (enabled servers only). */
  names(): string[] {
    return this.entries().map((entry) => entry.name);
  }

  /** `mcp_<server>` in an agent file stands for every tool of that server. */
  expand(name: string): string[] | undefined {
    const match = /^mcp_([a-z0-9-]+)$/.exec(name);
    if (!match) return undefined;
    const spec = this.server(match[1]!);
    if (!spec?.enabled) return undefined;
    return this.entries().filter((entry) => entry.server.name === spec.name).map((entry) => entry.name);
  }

  get(name: string): ToolDefinition | undefined {
    const entry = this.entries().find((candidate) => candidate.name === name);
    return entry ? this.definition(entry.server, entry.tool, entry.name) : undefined;
  }

  toolViews(): Array<McpToolView & { server: McpServerSpec }> {
    return this.entries().map((entry) => ({ ...this.toolView(entry.server, entry.tool), server: entry.server }));
  }

  /**
   * Checks every enabled server over its existing connection (or opens one) and updates
   * the cached tool list, latency and error. Used by the core's periodic health timer.
   */
  async healthCheck(): Promise<void> {
    for (const spec of this.servers()) {
      if (!spec.enabled) continue;
      const previous = this.cache()[spec.name];
      const started = Date.now();
      try {
        const client = await this.client(spec.name);
        const tools = await client.listTools();
        this.cancelReconnect(spec.name);
        const latencyMs = Date.now() - started;
        this.setCache(spec.name, { tools, checkedAt: new Date().toISOString(), latencyMs, ...(await this.readSkillList(client, spec.name)) });
      } catch (error) {
        this.setCache(spec.name, {
          ...skillsOf(previous),
          tools: previous?.tools ?? [],
          checkedAt: new Date().toISOString(),
          ...(previous?.latencyMs !== undefined ? { latencyMs: previous.latencyMs } : {}),
          error: (error as Error).message.slice(0, 500),
        });
        await this.disconnect(spec.name);
        this.scheduleReconnect(spec.name);
      }
    }
  }

  async close(): Promise<void> {
    this.disposed = true;
    for (const name of [...this.reconnecting.keys()]) this.cancelReconnect(name);
    await Promise.all([...this.live.keys()].map((name) => this.disconnect(name)));
  }

  private entries(): Array<{ name: string; server: McpServerSpec; tool: McpTool }> {
    const cache = this.cache();
    const out: Array<{ name: string; server: McpServerSpec; tool: McpTool }> = [];
    const seen = new Set<string>();
    for (const server of this.servers()) {
      if (!server.enabled) continue;
      for (const tool of cache[server.name]?.tools ?? []) {
        const name = mcpToolName(server.name, tool.name);
        if (seen.has(name)) continue;
        seen.add(name);
        out.push({ name, server, tool });
      }
    }
    return out;
  }

  private riskOf(server: McpServerSpec, tool: McpTool): RiskLevel {
    if (tool.annotations?.readOnlyHint === true) return 'read';
    if (tool.annotations?.destructiveHint === true) return 'delete';
    return server.risk ?? 'write';
  }

  private toolView(server: McpServerSpec, tool: McpTool): McpToolView {
    return { name: mcpToolName(server.name, tool.name), tool: tool.name, description: tool.description ?? '', risk: this.riskOf(server, tool) };
  }

  private definition(server: McpServerSpec, tool: McpTool, name: string): ToolDefinition {
    return {
      name,
      description: `${(tool.description ?? tool.annotations?.title ?? tool.name).slice(0, 900)} [MCP: ${server.title || server.name}]`,
      risk: this.riskOf(server, tool),
      target: 'core',
      untrustedInput: server.untrusted !== false,
      ...(server.trial ? { trial: true } : {}),
      inputSchema: inputSchemaOf(tool.inputSchema) as z.ZodType<unknown>,
      summarize: (input) => `${server.name} › ${tool.name} ${truncateOutput(JSON.stringify(input ?? {}), 120)}`,
      execute: async (input, context) => {
        const client = await this.client(server.name);
        return truncateOutput(callResultText(await client.callTool(tool.name, input, context.signal, context)));
      },
    };
  }

  private client(name: string): Promise<McpSession> {
    const existing = this.live.get(name);
    if (existing) return existing;
    // A call arriving before the backoff timer is a good moment to connect now.
    this.cancelReconnect(name);
    const spec = this.server(name);
    if (!spec) return Promise.reject(new Error(`Unknown MCP server "${name}".`));
    if (!spec.enabled) return Promise.reject(new Error(`MCP server "${name}" is turned off.`));
    const render = (text: string) => renderTemplate(text, { input: {}, settings: {}, secret: this.options.secret });
    if (spec.runsOn === 'pc' && this.options.pc) {
      const mode = this.options.pc.mode();
      if (mode === 'offline') return Promise.reject(new Error(PC_OFFLINE));
      if (mode === 'remote') {
        // The PC agent runs it; secrets are filled in here and travel over the agent's own socket.
        const session = new PcMcpSession(this.options.pc, this.remoteSpec(spec, render));
        const ready = Promise.resolve<McpSession>(session);
        this.live.set(name, ready);
        return ready;
      }
    }
    const connecting = McpClient.connect((this.options.link ?? this.makeLink)(spec, render)).then((client) => {
      client.onClose = (error) => {
        if (this.live.get(name) !== connecting) return;
        this.live.delete(name);
        if (this.disposed) return;
        // Show the drop on the Tools screen; a successful reconnect clears it.
        const previous = this.cache()[name];
        this.setCache(name, {
          ...skillsOf(previous),
          tools: previous?.tools ?? [],
          checkedAt: new Date().toISOString(),
          ...(previous?.latencyMs !== undefined ? { latencyMs: previous.latencyMs } : {}),
          error: error.message.slice(0, 500),
        });
        this.scheduleReconnect(name);
      };
      return client;
    });
    connecting.catch(() => {
      if (this.live.get(name) === connecting) this.live.delete(name);
    });
    this.live.set(name, connecting);
    return connecting;
  }

  private remoteSpec(spec: McpServerSpec, render: (text: string) => string): Record<string, unknown> {
    if (spec.transport === 'http' || spec.transport === 'sse') {
      const headers: Record<string, string> = {};
      for (const [key, value] of Object.entries(spec.headers ?? {})) headers[key] = render(value);
      return { transport: spec.transport, url: render(spec.url ?? ''), headers };
    }
    const env: Record<string, string> = {};
    for (const [key, value] of Object.entries(spec.env ?? {})) env[key] = render(value);
    return { transport: 'stdio', command: render(spec.command ?? ''), args: (spec.args ?? []).map(render), ...(spec.cwd ? { cwd: render(spec.cwd) } : {}), env };
  }

  private readonly makeLink = (spec: McpServerSpec, render: (text: string) => string): McpLink => {
    if (spec.transport === 'http' || spec.transport === 'sse') {
      const headers: Record<string, string> = {};
      for (const [key, value] of Object.entries(spec.headers ?? {})) headers[key] = render(value);
      const url = render(spec.url ?? '');
      return spec.transport === 'sse' ? new SseLink(url, headers) : new HttpLink(url, headers);
    }
    const env: NodeJS.ProcessEnv = {};
    for (const key of BASE_ENV) if (process.env[key] !== undefined) env[key] = process.env[key];
    for (const [key, value] of Object.entries(spec.env ?? {})) env[key] = render(value);
    return new StdioLink(render(spec.command ?? ''), (spec.args ?? []).map(render), { cwd: spec.cwd || undefined, env });
  };

  /** The backoff in force: `attempt` is 0 for the immediate retry after a drop. */
  private reconnectSetting(): Required<McpReconnectOptions> | undefined {
    const setting = this.options.reconnect;
    if (setting === false) return undefined;
    const options = setting === true || setting === undefined ? {} : setting;
    const maxAttempts = Math.max(0, Math.floor(options.maxAttempts ?? 5));
    if (maxAttempts === 0) return undefined;
    return {
      baseMs: Math.max(0, Math.floor(options.baseMs ?? 1000)),
      maxMs: Math.max(0, Math.floor(options.maxMs ?? 60_000)),
      maxAttempts,
    };
  }

  /** Tries at once, then 1x, 2x, 4x ... baseMs apart, up to maxAttempts. */
  private scheduleReconnect(name: string, attempt = 0): void {
    const settings = this.reconnectSetting();
    if (!settings || this.disposed || attempt >= settings.maxAttempts) return;
    if (this.reconnecting.has(name) || this.live.has(name)) return;
    if (!this.server(name)?.enabled) return;
    const delay = attempt === 0 ? 0 : Math.min(settings.maxMs, settings.baseMs * 2 ** (attempt - 1));
    const timer = setTimeout(() => {
      this.reconnecting.delete(name);
      void this.reconnect(name, attempt);
    }, delay);
    timer.unref?.();
    this.reconnecting.set(name, timer);
  }

  private cancelReconnect(name: string): void {
    const timer = this.reconnecting.get(name);
    if (!timer) return;
    clearTimeout(timer);
    this.reconnecting.delete(name);
  }

  private async reconnect(name: string, attempt: number): Promise<void> {
    const settings = this.reconnectSetting();
    const spec = this.server(name);
    if (!settings || this.disposed || !spec?.enabled) return;
    const started = Date.now();
    try {
      const client = await this.client(name);
      const tools = await client.listTools();
      const latencyMs = Date.now() - started;
      this.setCache(name, { tools, checkedAt: new Date().toISOString(), latencyMs, ...(await this.readSkillList(client, name)) });
    } catch (error) {
      const previous = this.cache()[name];
      this.setCache(name, {
        ...skillsOf(previous),
        tools: previous?.tools ?? [],
        checkedAt: new Date().toISOString(),
        ...(previous?.latencyMs !== undefined ? { latencyMs: previous.latencyMs } : {}),
        error: (error as Error).message.slice(0, 500),
      });
      await this.disconnect(name);
      this.scheduleReconnect(name, attempt + 1);
    }
  }

  private async disconnect(name: string): Promise<void> {
    this.cancelReconnect(name);
    const connecting = this.live.get(name);
    if (!connecting) return;
    this.live.delete(name);
    try {
      await (await connecting).close();
    } catch {
      // it never connected
    }
  }

  private cache(): Record<string, CachedServer> {
    try {
      return JSON.parse(fs.readFileSync(this.options.cachePath, 'utf8')) as Record<string, CachedServer>;
    } catch {
      return {};
    }
  }

  private setCache(name: string, value: CachedServer | undefined): void {
    const cache = this.cache();
    const before = JSON.stringify(cache[name]?.skills ?? null);
    if (value) cache[name] = value;
    else delete cache[name];
    fs.mkdirSync(path.dirname(this.options.cachePath), { recursive: true });
    fs.writeFileSync(this.options.cachePath, `${JSON.stringify(cache, null, 2)}\n`);
    if (before !== JSON.stringify(value?.skills ?? null)) this.options.skillsChanged?.();
  }

  private write(servers: McpServerSpec[]): void {
    fs.mkdirSync(path.dirname(this.options.configPath), { recursive: true });
    const tmp = `${this.options.configPath}.tmp`;
    fs.writeFileSync(tmp, `${JSON.stringify({ servers }, null, 2)}\n`);
    replaceFile(tmp, this.options.configPath);
  }
}
