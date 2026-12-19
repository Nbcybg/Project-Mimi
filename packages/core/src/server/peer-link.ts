import type { AgentEvent, ClientCapability, ServerMessage } from '@mimi/shared';
import { WebSocket } from 'ws';

/**
 * What one UI connection can do, and how much of it is still queued. Owns the
 * per-connection part of a slow link:
 *
 * - liveness by progress (a client that is still reading a big frame is not dead),
 * - merging of consecutive `text-delta` (and `reasoning-delta`) events for clients that can take it,
 * - chat subscription (only the chat this connection last opened),
 * - keeping only the newest snapshot frame while the outgoing queue is full,
 * - notify-only connections (a background notification service).
 *
 * The server keeps one of these per socket; a client that declares nothing gets
 * the old behaviour (every frame, every chat, every delta as its own frame).
 */

/** Frames that are a whole snapshot: a newer one replaces an older one with nothing lost. */
const SNAPSHOT_TYPES = new Set<ServerMessage['type']>([
  'chats',
  'status',
  'settings',
  'queue',
  'notifications',
  'ui',
  'pc-status',
  'agents',
  'tools',
  'workflows',
  'triggers',
  'runtimes',
  'oauth-accounts',
  'connector-connections',
  'packs',
  'hooks',
  'channels',
  'push-devices',
  'calendar-sync',
  'backgrounds',
  'wardrobe',
  'knowledge',
  'profile',
  'secrets',
  'overseer',
  'team-board',
  'code-sessions',
  'code-jobs',
  'code-queue',
]);

/**
 * What a parked snapshot replaces: most types are one whole list, but `status` is one
 * agent's and `code-queue` one session's, so those keep one per agent / session.
 */
function snapshotKey(message: ServerMessage): string {
  if (message.type === 'status') return `status:${message.agent}`;
  if (message.type === 'code-queue') return `code-queue:${message.id}`;
  return message.type;
}

/**
 * A snapshot that also answers something (`saved`, `error`, a test or check result) is
 * the confirmation a client may be waiting for: it is never parked or replaced.
 */
function answersSomething(message: ServerMessage): boolean {
  const fields = message as unknown as Record<string, unknown>;
  return ['saved', 'error', 'tested', 'checked', 'broken'].some((field) => fields[field] !== undefined);
}

/** Above this much queued data a connection is "busy": pings and snapshots wait. */
const BACKLOG_LIMIT = 64 * 1024;

/** The base delay before flushing merged text; longer when the link is backed up. */
const DELTA_MS = 180;
const DELTA_MAX_MS = 1500;

/** The two streaming events that are merged for a `chat-delta` client (kept apart: text is the answer, reasoning is thinking). */
type DeltaKind = 'text-delta' | 'reasoning-delta';
type DeltaEvent = Extract<ServerMessage, { type: 'chat-event' }> & { event: { type: DeltaKind; text: string } };

function sentBytes(socket: WebSocket): number {
  // ws writes through the net/tls socket. Its counter grows for every byte
  // handed to the transport — including bytes still queued in the transport
  // buffer — so on a dead peer (kernel buffer full, client not reading) it
  // grows by exactly the new frame while nothing leaves the machine. It must
  // be paired with queuedBytes below: the difference is what actually left.
  const transport = (socket as unknown as { _socket?: { bytesWritten?: number } })._socket;
  return typeof transport?.bytesWritten === 'number' ? transport.bytesWritten : 0;
}

/** Bytes written to the transport but not yet accepted by the kernel (or the TLS layer below it). */
function queuedBytes(socket: WebSocket): number {
  const transport = (socket as unknown as { _socket?: { writableLength?: number } })._socket;
  return typeof transport?.writableLength === 'number' ? transport.writableLength : socket.bufferedAmount;
}

function transportOf(socket: WebSocket): { once?: (event: string, listener: () => void) => unknown } | undefined {
  return (socket as unknown as { _socket?: { once?: (event: string, listener: () => void) => unknown } })._socket;
}

export interface PeerOptions {
  caps?: Iterable<ClientCapability>;
  notifyOnly?: boolean;
  /** For tests: the clock. */
  now?: () => number;
}

export class PeerLink {
  readonly socket: WebSocket;
  readonly caps = new Set<ClientCapability>();
  notifyOnly = false;
  /** The chat this connection last opened, showed or sent to (null = none). */
  chatId: number | null = null;

  private readonly now: () => number;
  private lastSeen: number;
  private lastProgress: number;
  private buffered = 0;
  /** Bytes that left the transport buffer (sentBytes - still queued) at the last sample. */
  private delivered = 0;
  private readonly deltas = new Map<string, { chatId: number; sessionId: number; agent: string; kind: DeltaKind; text: string }>();
  private deltaTimer: NodeJS.Timeout | null = null;
  private deltaDue = 0;
  /** When the oldest text still waiting was queued. */
  private deltaSince = 0;
  private readonly snapshots = new Map<string, ServerMessage>();
  private drainBound = false;

  constructor(socket: WebSocket, options: PeerOptions = {}) {
    this.socket = socket;
    this.now = options.now ?? Date.now;
    this.lastSeen = this.now();
    this.lastProgress = this.lastSeen;
    this.configure(options);
  }

  configure(options: PeerOptions): void {
    if (options.caps) {
      this.caps.clear();
      for (const cap of options.caps) this.caps.add(cap);
    }
    if (options.notifyOnly !== undefined) this.notifyOnly = options.notifyOnly;
  }

  /** Any frame or pong from the client proves it is there. */
  touch(): void {
    this.lastSeen = this.now();
  }

  /**
   * Samples the outgoing queue. Bytes that actually left the transport buffer
   * (bytesWritten minus what is still queued in it) count as progress; call
   * once per heartbeat. A dead peer the server keeps writing to grows
   * bytesWritten and the queued amount together, so the difference stays flat
   * and the socket goes stale — while a slow peer that is still reading lets
   * the difference grow at its reading rate.
   */
  progress(): boolean {
    const buffered = this.socket.bufferedAmount;
    const delivered = sentBytes(this.socket) - queuedBytes(this.socket);
    // Only a queue that was already there can show progress: a ping written to an idle
    // socket must not keep a dead connection "alive" forever.
    const moved = this.buffered > 0 && delivered > this.delivered;
    if (moved) this.lastProgress = this.now();
    this.buffered = buffered;
    this.delivered = delivered;
    return moved;
  }

  /** No pong, no message and no outgoing progress for `deadMs`: the connection is dead. */
  stale(deadMs: number): boolean {
    const now = this.now();
    return now - this.lastSeen >= deadMs && now - this.lastProgress >= deadMs;
  }

  /** True when a WebSocket ping would not have to wait behind a big backlog. */
  pingable(): boolean {
    return this.socket.bufferedAmount < BACKLOG_LIMIT;
  }

  /** What a notify-only connection may receive at all. */
  accepts(message: ServerMessage): boolean {
    if (!this.notifyOnly) return true;
    // A failed turn's error is broadcast with its chat; that belongs to the chat screens.
    return message.type === 'notification' || (message.type === 'error' && message.chatId === undefined && message.codeId === undefined);
  }

  /** True when this connection wants the chat's events (every chat without `chat-subscribe`). */
  subscribed(chatId: number): boolean {
    if (!this.caps.has('chat-subscribe')) return true;
    return this.chatId !== null && this.chatId === chatId;
  }

  /**
   * True when this connection may see this agent event at all: the model's thinking and a tool call
   * starting go only to a client that declared `thinking` (a sub-agent's event counts the same).
   */
  acceptsEvent(event: AgentEvent): boolean {
    let inner = event;
    while (inner.type === 'agent-activity') inner = inner.event;
    return (inner.type !== 'reasoning-delta' && inner.type !== 'tool-input-start') || this.caps.has('thinking');
  }

  /** Sends one frame now, after the text buffered before it (order is kept). */
  send(message: ServerMessage): void {
    this.flush();
    this.raw(this.supersede(message));
  }

  /** Sends without flushing: for a pong, which must not wait behind queued text. */
  raw(message: ServerMessage): void {
    if (this.socket.readyState === WebSocket.OPEN) this.socket.send(JSON.stringify(message));
  }

  /**
   * A chat event: text (and, for a `thinking` client, reasoning) deltas are merged and sent a
   * little later for clients that declared `chat-delta`; everything else goes at once. A client
   * that did not declare `thinking` never sees the model's reasoning or a tool call starting.
   */
  chatEvent(message: Extract<ServerMessage, { type: 'chat-event' }>): void {
    const event = message.event;
    if (!this.acceptsEvent(event)) return;
    const kind: DeltaKind | null = event.type === 'text-delta' || event.type === 'reasoning-delta' ? event.type : null;
    if (event.type === 'tool-input-start') {
      this.send(message);
      return;
    }
    if (kind === null || !this.caps.has('chat-delta')) {
      this.send(message);
      return;
    }
    const delta = message as DeltaEvent;
    const key = `${delta.chatId}:${delta.sessionId}:${delta.agent}`;
    // Text and thinking of one turn are never merged together, and their order is kept:
    // what waited goes out before a delta of the other kind starts a new run.
    const waiting = this.deltas.get(key);
    if (waiting && waiting.kind !== kind) this.flush();
    const pending = this.deltas.get(key);
    if (pending) pending.text += delta.event.text;
    else this.deltas.set(key, { chatId: delta.chatId, sessionId: delta.sessionId, agent: delta.agent, kind, text: delta.event.text });
    const backlog = this.socket.bufferedAmount;
    const delay = backlog > 1_000_000 ? DELTA_MAX_MS : backlog > 256 * 1024 ? 1000 : backlog > BACKLOG_LIMIT ? 500 : DELTA_MS;
    const now = this.now();
    if (!this.deltaTimer) this.deltaSince = now;
    // Counted from the first text still waiting, not from this delta: a steady stream of
    // deltas must still go out every `delay`, not only once the model pauses. A queue that
    // grew meanwhile may push the send later (never earlier) so one frame carries more.
    const due = this.deltaSince + delay;
    if (this.deltaTimer && due <= this.deltaDue) return;
    if (this.deltaTimer) clearTimeout(this.deltaTimer);
    this.deltaDue = due;
    this.deltaTimer = setTimeout(() => {
      this.deltaTimer = null;
      this.flush();
    }, Math.max(0, due - now));
    this.deltaTimer.unref?.();
  }

  /** Sends every merged text now, in the order the turns were first seen. */
  flush(): void {
    if (this.deltaTimer) {
      clearTimeout(this.deltaTimer);
      this.deltaTimer = null;
    }
    this.deltaDue = 0;
    if (this.deltas.size === 0) return;
    const pending = [...this.deltas.values()];
    this.deltas.clear();
    for (const entry of pending) {
      this.raw({
        type: 'chat-event',
        chatId: entry.chatId,
        sessionId: entry.sessionId,
        agent: entry.agent,
        event: entry.kind === 'reasoning-delta' ? { type: 'reasoning-delta', text: entry.text } : { type: 'text-delta', text: entry.text },
      });
    }
  }

  /**
   * Decides whether a broadcast can go now. A replaceable snapshot when the queue
   * is full is kept (newest per type) and sent by `pump`; everything else is true.
   */
  canSend(message: ServerMessage): boolean {
    if (!SNAPSHOT_TYPES.has(message.type) || answersSomething(message)) return true;
    if (this.socket.bufferedAmount <= BACKLOG_LIMIT) return true;
    const key = snapshotKey(message);
    const parked = this.snapshots.get(key);
    // `ui` carries only the keys that changed: keep every change, the newest value winning.
    if (message.type === 'ui' && parked?.type === 'ui') {
      this.snapshots.set(key, { type: 'ui', values: { ...parked.values, ...message.values } });
    } else {
      // Map order is first-parked order; a replacement keeps its place.
      this.snapshots.set(key, message);
    }
    this.bindDrain();
    return false;
  }

  /** Sends parked snapshots once the link has room again. */
  pump(): void {
    if (this.snapshots.size === 0 || this.socket.bufferedAmount > BACKLOG_LIMIT) return;
    const parked = [...this.snapshots.values()];
    this.snapshots.clear();
    for (const message of parked) this.send(message);
  }

  /**
   * A snapshot going out now makes a parked older one of the same kind stale: sending
   * the parked one later would roll the client back. `ui` merges instead (partial values).
   */
  private supersede(message: ServerMessage): ServerMessage {
    if (this.snapshots.size === 0 || !SNAPSHOT_TYPES.has(message.type)) return message;
    const key = snapshotKey(message);
    const parked = this.snapshots.get(key);
    if (!parked) return message;
    this.snapshots.delete(key);
    if (message.type === 'ui' && parked.type === 'ui') return { type: 'ui', values: { ...parked.values, ...message.values } };
    return message;
  }

  /** Stops timers and drops what was waiting (the socket is gone). */
  close(): void {
    if (this.deltaTimer) clearTimeout(this.deltaTimer);
    this.deltaTimer = null;
    this.deltaDue = 0;
    this.deltas.clear();
    this.snapshots.clear();
  }

  private bindDrain(): void {
    if (this.drainBound) return;
    const transport = transportOf(this.socket);
    if (!transport?.once) return;
    this.drainBound = true;
    transport.once('drain', () => {
      this.drainBound = false;
      this.pump();
    });
  }
}
