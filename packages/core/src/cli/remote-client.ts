import type {
  AgentEvent,
  ClientMessage,
  JsonValue,
  PermissionRequest,
  ServerMessage,
} from '@mimi/shared';
import { API_VERSION } from '@mimi/shared';
import { modelSwitchText } from './format.ts';

/** Result of one `ask`: the answer the core stored, plus what it used to get there. */
export interface RemoteAnswer {
  chatId: number;
  agent: string;
  model: string;
  text: string;
  reason: string;
  rounds: number;
  usage?: { inputTokens: number; outputTokens: number; cachedTokens: number; costUsd: number };
  error?: string;
  errorCode?: string;
  /** True when this client denied a permission question because it was not interactive. */
  deniedPermission?: string;
}

export interface RemoteOptions {
  /** http(s) origin, ws(s) URL, or a bare host. Never starts a core of its own. */
  server: string;
  token: string;
  agent?: string;
  timeoutMs?: number;
  onEvent?: (event: AgentEvent) => void;
  /** Return true to allow a tool call. Without a handler the request is denied. */
  onPermission?: (request: PermissionRequest) => Promise<boolean>;
  connect?: (url: string) => WebSocket;
  now?: () => number;
}

type Welcome = Extract<ServerMessage, { type: 'welcome' }>;

/** The origin of a server, as a WebSocket URL (ws for localhost, wss everywhere else). */
export function socketUrl(raw: string): string {
  let text = (raw ?? '').trim();
  if (!text) throw new Error('No server address. Use --server https://host or MIMI_SERVER.');
  if (!text.includes('://')) {
    // A bare local address is the common case for the app's own core, which speaks http.
    const local = /^(?:localhost|127\.0\.0\.1|\[::1\]|::1)(?::|\/|$)/i.test(text);
    text = `${local ? 'http' : 'https'}://${text}`;
  }
  const url = new URL(text);
  if (url.protocol === 'ws:' || url.protocol === 'wss:') return url.toString();
  if (url.protocol !== 'http:' && url.protocol !== 'https:') throw new Error(`Unsupported server address "${text}".`);
  const local = ['localhost', '127.0.0.1', '::1', '[::1]'].includes(url.hostname) || url.hostname.endsWith('.localhost');
  if (url.protocol === 'http:' && !local) throw new Error('Use https for a remote server (http is only for a computer).');
  if (url.username || url.password) throw new Error('The server address must not contain a user name or password.');
  url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
  url.pathname = `${url.pathname.replace(/\/+$/, '')}/ws`;
  url.search = '';
  url.hash = '';
  return url.toString();
}

function permissionIn(event: AgentEvent): PermissionRequest | undefined {
  if (event.type === 'permission-request') return event.request;
  if (event.type === 'agent-activity') return permissionIn(event.event);
  return undefined;
}

interface Pending {
  type: string;
  match: (message: ServerMessage) => boolean;
  resolve: (message: ServerMessage) => void;
  reject: (error: Error) => void;
  timer: ReturnType<typeof setTimeout>;
}

/**
 * A terminal client of a core that is already running, on this computer, a Raspberry Pi or a
 * server. It only speaks the WebSocket protocol: no core, database, scheduler or model is
 * started here, so a second process can never double-fire a reminder or a workflow.
 */
export class RemoteClient {
  private readonly url: string;
  private readonly options: RemoteOptions;
  private socket: WebSocket | null = null;
  private readonly pending = new Set<Pending>();
  private welcome: Welcome | null = null;
  private ping: ReturnType<typeof setInterval> | null = null;
  private readonly permissions = new Set<string>();

  constructor(options: RemoteOptions) {
    this.options = options;
    this.url = socketUrl(options.server);
  }

  get greeting(): Welcome | null {
    return this.welcome;
  }

  connect(): Promise<Welcome> {
    if (this.socket) return Promise.reject(new Error('Already connected.'));
    const url = this.url;
    const socket = (this.options.connect ?? ((value: string) => new WebSocket(value)))(url);
    this.socket = socket;
    return new Promise<Welcome>((resolve, reject) => {
      const timeout = setTimeout(() => reject(new Error('The core did not answer hello in time.')), this.options.timeoutMs ?? 15_000);
      const onOpen = () => {
        this.send({
          type: 'hello',
          role: 'client',
          token: this.options.token,
          client: { platform: 'other', version: 'cli', api: API_VERSION },
        });
      };
      const onMessage = (event: MessageEvent) => {
        let message: ServerMessage;
        try {
          message = JSON.parse(String(event.data)) as ServerMessage;
        } catch {
          return;
        }
        if (message.type === 'error' && message.message === 'invalid token') {
          clearTimeout(timeout);
          reject(new Error('The core refused the token. Pass --token or set MIMI_TOKEN.'));
          return;
        }
        if (message.type === 'welcome') {
          this.welcome = message;
          clearTimeout(timeout);
          socket.removeEventListener('close', onClose);
          this.afterHello();
          resolve(message);
        }
        this.deliver(message);
      };
      const onClose = () => {
        clearTimeout(timeout);
        reject(new Error(`Connection to ${url} closed before hello.`));
      };
      socket.addEventListener('open', onOpen, { once: true });
      socket.addEventListener('message', onMessage);
      socket.addEventListener('close', onClose, { once: true });
      socket.addEventListener('error', () => {
        clearTimeout(timeout);
        reject(new Error(`Could not connect to ${url}.`));
      }, { once: true });
    });
  }

  private afterHello(): void {
    this.socket?.addEventListener('message', (event: MessageEvent) => {
      try {
        this.deliver(JSON.parse(String(event.data)) as ServerMessage);
      } catch {
        // A broken frame is not a reason to kill the terminal.
      }
    });
    this.ping = setInterval(() => {
      if (this.socket?.readyState === WebSocket.OPEN) this.send({ type: 'ping' });
    }, 20_000);
  }

  private deliver(message: ServerMessage): void {
    if (message.type === 'event' && this.options.onEvent) this.options.onEvent(message.event);
    // Permission questions arrive as agent events, possibly inside agent-activity from a helper.
    const nested = message.type === 'event' ? permissionIn(message.event) : undefined;
    if (nested && !this.permissions.has(nested.id)) {
      this.permissions.add(nested.id);
      const request = nested;
      void Promise.resolve(this.options.onPermission?.(request) ?? false)
        .then((allow) => {
          this.send({ type: 'permission-response', requestId: request.id, allow, ...(allow ? { scope: 'once' } : {}) });
        })
        .catch(() => this.send({ type: 'permission-response', requestId: request.id, allow: false }));
    }
    for (const entry of [...this.pending]) {
      if (!entry.match(message)) continue;
      this.pending.delete(entry);
      clearTimeout(entry.timer);
      entry.resolve(message);
    }
    if (message.type === 'error') {
      for (const entry of [...this.pending]) {
        if (message.requestType && message.requestType === entry.type) {
          this.pending.delete(entry);
          clearTimeout(entry.timer);
          entry.reject(new Error(message.message));
        }
      }
    }
  }

  send(message: ClientMessage): void {
    if (this.socket?.readyState !== WebSocket.OPEN) throw new Error('Not connected to the core.');
    this.socket.send(JSON.stringify(message));
  }

  /** Sends one frame and waits for the first later answer that matches. */
  ask<T extends ServerMessage['type']>(
    message: ClientMessage,
    type: T,
    match: (reply: Extract<ServerMessage, { type: T }>) => boolean = () => true,
    timeoutMs = this.options.timeoutMs ?? 60_000,
  ): Promise<Extract<ServerMessage, { type: T }>> {
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(entry);
        reject(new Error(`Timed out waiting for "${type}" from the core.`));
      }, timeoutMs);
      const entry: Pending = {
        type,
        match: (reply) => reply.type === type && match(reply as Extract<ServerMessage, { type: T }>),
        resolve: (reply) => resolve(reply as Extract<ServerMessage, { type: T }>),
        reject,
        timer,
      };
      this.pending.add(entry);
      try {
        this.send(message);
      } catch (error) {
        clearTimeout(timer);
        this.pending.delete(entry);
        reject(error as Error);
      }
    });
  }

  async status(): Promise<{
    server: string;
    version: string | null;
    api: number;
    agents: string[];
    defaultAgent: string | null;
    busyChats: number[];
    chats: number;
    triggers: number;
    defaultModel: string;
  }> {
    const [agents, settings, chats, triggers] = await Promise.all([
      this.ask({ type: 'agents-list' }, 'agents'),
      this.ask({ type: 'settings-get' }, 'settings'),
      this.ask({ type: 'chats-list' }, 'chats'),
      this.ask({ type: 'triggers-list' }, 'triggers'),
    ]);
    return {
      server: this.url,
      version: this.welcome?.version ?? null,
      api: this.welcome?.api ?? 0,
      agents: agents.agents.map((agent) => agent.name),
      defaultAgent: agents.defaultAgent,
      busyChats: this.welcome?.busyChats ?? [],
      chats: chats.chats.length,
      triggers: triggers.triggers.length,
      defaultModel: settings.settings.defaults.model ?? '',
    };
  }

  private async directChat(agent: string): Promise<number> {
    const listed = await this.ask({ type: 'chats-list' }, 'chats');
    const existing = listed.chats.find((chat) => chat.kind === 'direct' && chat.agents.length === 1 && chat.agents[0] === agent);
    if (existing) return existing.id;
    const opened = await this.ask({ type: 'chat-create', kind: 'direct', agents: [agent] }, 'chat-history');
    return opened.chat.id;
  }

  /** Sends a message and waits for that turn's finish, streaming events as they arrive. */
  async askTurn(text: string, agent = this.options.agent): Promise<RemoteAnswer> {
    if (!agent) throw new Error('No agent. Pass --agent or connect to a core with a default agent.');
    const chatId = await this.directChat(agent);
    const clientId = `cli-${Date.now().toString(36)}-${Math.floor(Math.random() * 1e6).toString(36)}`;
    let finish: Extract<ServerMessage, { type: 'chat-event' }>['event'] | null = null;
    let model = '';
    let denied: string | undefined;
    const events: AgentEvent[] = [];
    const record = (event: AgentEvent) => {
      events.push(event);
      this.options.onEvent?.(event);
    };

    let turnTimer: ReturnType<typeof setTimeout> | undefined;
    const eventsPromise = new Promise<void>((resolve) => {
      const listener = (message: ServerMessage) => {
        const question = message.type === 'event' ? permissionIn(message.event) : undefined;
        if (question && question.tool) denied = `pending:${question.tool}`;
        if (message.type === 'chat-event' && message.chatId === chatId) {
          record(message.event);
          if (message.event.type === 'run-start') model = message.event.model;
          if (message.event.type === 'run-finish') finish = message.event;
        }
        if (message.type === 'error' && message.chatId === chatId) denied = message.message;
        if (finish) {
          clearTimeout(turnTimer);
          this.socket?.removeEventListener('message', handler);
          resolve();
        }
      };
      const handler = (event: MessageEvent) => {
        try {
          listener(JSON.parse(String(event.data)) as ServerMessage);
        } catch {
          // ignore broken frames
        }
      };
      this.socket?.addEventListener('message', handler);
      turnTimer = setTimeout(() => {
        this.socket?.removeEventListener('message', handler);
        resolve();
      }, this.options.timeoutMs ?? 300_000);
    });

    this.send({ type: 'chat-send', chatId, text, clientId });
    await eventsPromise;
    const done = finish as Extract<AgentEvent, { type: 'run-finish' }> | null;
    const error = done?.error ?? (denied?.startsWith('pending:') ? 'Permission was denied.' : denied);
    return {
      chatId,
      agent,
      model,
      text: done?.text ?? '',
      reason: done?.reason ?? 'timeout',
      rounds: done?.rounds ?? 0,
      ...(done ? { usage: done.usage } : {}),
      ...(error ? { error } : {}),
      ...(done?.errorCode ? { errorCode: done.errorCode } : {}),
      ...(denied && !done?.error ? { deniedPermission: error } : {}),
    };
  }

  async runWorkflow(agent: string, name: string, input: Record<string, JsonValue> = {}): Promise<unknown> {
    const reply = await this.ask({ type: 'workflow-run', agent, name, input }, 'workflow-result');
    return reply.result;
  }

  async listTriggers(): Promise<unknown[]> {
    const reply = await this.ask({ type: 'triggers-list' }, 'triggers');
    return reply.triggers;
  }

  close(): void {
    if (this.ping) clearInterval(this.ping);
    this.ping = null;
    for (const entry of [...this.pending]) {
      clearTimeout(entry.timer);
      entry.reject(new Error('Disconnected from the core.'));
    }
    this.pending.clear();
    this.socket?.close();
    this.socket = null;
  }
}

/** Convenience for one-shot commands: connect, ask one question, always close. */
export async function askRemote(options: RemoteOptions, text: string, agent?: string): Promise<RemoteAnswer> {
  const client = new RemoteClient(options);
  try {
    await client.connect();
    return await client.askTurn(text, agent);
  } finally {
    client.close();
  }
}

/** Only used by the chat page; kept here so interactive and one-shot share one renderer. */
export function renderEvent(event: AgentEvent, agent: string): string | null {
  switch (event.type) {
    case 'text-delta':
      return event.text;
    case 'tool-call':
      return `\n  [tool] ${event.call.name}`;
    case 'tool-result':
      return event.result.ok ? null : `\n  [failed] ${event.result.output.slice(0, 200)}`;
    case 'permission-decision':
      return event.decision.allow ? null : `\n  [permission ${event.decision.reason}]`;
    case 'run-finish':
      return event.reason === 'error'
        ? `\n  [error ${event.errorCode ?? 'E-INTERNAL'}] ${event.error ?? ''}\n`
        : `\n  (${event.reason}, $${event.usage.costUsd.toFixed(5)})\n`;
    case 'model-switch':
      return `\n  [model ${modelSwitchText(event)}]\n`;
    default:
      return null;
  }
}

