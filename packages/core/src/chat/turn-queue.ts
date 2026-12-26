import type { QueuedTurnStatus, QueuedTurnView } from '@mimi/shared';
import type { Db } from '../db/db.ts';

/** What a `chat-send` asked for. */
export interface TurnPayload {
  text: string;
  attachments: string[];
  replyTo?: number;
  clientId?: string;
  forward?: { from: string; chat: string };
  /** The chat channel the message came in on; its answer goes back there. */
  channel?: number;
  /** The sending client can show `ask_user` questions. */
  canAsk?: boolean;
  /** Send into this exact session (a side or older one); absent = the chat's current main session when the turn runs. */
  sessionId?: number;
  /** The sending client can open side sessions: the agent is offered the side-session tools. */
  canSide?: boolean;
  /** Runs before the messages already waiting (Ctrl+Enter). Kept in the row, so a resume keeps the order. */
  first?: boolean;
}

export interface QueuedTurn {
  id: number;
  chatId: number;
  status: QueuedTurnStatus;
  payload: TurnPayload;
  messageId?: number;
  createdAt: string;
}

interface Row {
  id: number;
  chat_id: number;
  status: QueuedTurnStatus;
  payload: string;
  message_id: number | null;
  created_at: string;
}

const PREVIEW = 200;
/** What `resume` may start again. */
const STOPPED = "('paused', 'held', 'interrupted')";

/** Messages sent to go first, then the rest; each group in the order it was sent. */
const RUN_ORDER = "ORDER BY json_extract(payload, '$.first') IS NULL, id";

const toTurn = (row: Row): QueuedTurn => ({
  id: row.id,
  chatId: row.chat_id,
  status: row.status,
  payload: JSON.parse(row.payload) as TurnPayload,
  ...(row.message_id === null ? {} : { messageId: row.message_id }),
  createdAt: row.created_at,
});

export const queuedView = (turn: QueuedTurn): QueuedTurnView => ({
  id: turn.id,
  chatId: turn.chatId,
  status: turn.status,
  text: turn.payload.text.length > PREVIEW ? `${turn.payload.text.slice(0, PREVIEW)}…` : turn.payload.text,
  attachments: turn.payload.attachments.length,
  /** True when the message already shows in the chat: running it again adds it a second time. */
  sent: turn.messageId !== undefined,
  ...(turn.payload.clientId ? { clientId: turn.payload.clientId } : {}),
  ...(turn.payload.sessionId !== undefined ? { sessionId: turn.payload.sessionId } : {}),
  createdAt: turn.createdAt,
});

/**
 * The queue of chat turns: first in first out within a chat, after those sent to go first. The core's
 * own promise chain only decides when a chat may take its next row; which row that is, this table says.
 */
export class TurnQueueStore {
  private readonly db: Db;
  private readonly now: () => Date;

  constructor(db: Db, now: () => Date = () => new Date()) {
    this.db = db;
    this.now = now;
  }

  /**
   * Called once at start. Nothing left over runs by itself: it may be days old, and a turn
   * that was cut off may already have run tools. Held rows do not block new messages.
   */
  recover(): { held: number; interrupted: number } {
    const interrupted = this.db.prepare("UPDATE turn_queue SET status = 'interrupted' WHERE status = 'running'").run().changes;
    const held = this.db.prepare("UPDATE turn_queue SET status = 'held' WHERE status = 'waiting'").run().changes;
    return { held, interrupted };
  }

  /**
   * A message joins a queue the user paused, so it does not overtake what is waiting there;
   * one sent to go first runs, and the paused ones stay paused.
   */
  add(chatId: number, payload: TurnPayload): QueuedTurn {
    const paused = !payload.first && this.db.prepare("SELECT 1 FROM turn_queue WHERE chat_id = ? AND status = 'paused' LIMIT 1").get(chatId) !== undefined;
    const result = this.db
      .prepare('INSERT INTO turn_queue (chat_id, status, payload, client_id, created_at) VALUES (?, ?, ?, ?, ?)')
      .run(chatId, paused ? 'paused' : 'waiting', JSON.stringify(payload), payload.clientId ?? null, this.now().toISOString());
    return this.get(Number(result.lastInsertRowid))!;
  }

  get(id: number): QueuedTurn | undefined {
    const row = this.db.prepare('SELECT * FROM turn_queue WHERE id = ?').get(id) as Row | undefined;
    return row && toTurn(row);
  }

  list(chatId?: number): QueuedTurn[] {
    const rows = chatId === undefined
      ? this.db.prepare(`SELECT * FROM turn_queue ${RUN_ORDER}`).all()
      : this.db.prepare(`SELECT * FROM turn_queue WHERE chat_id = ? ${RUN_ORDER}`).all(chatId);
    return (rows as Row[]).map(toTurn);
  }

  hasClient(clientId: string): boolean {
    return this.db.prepare('SELECT 1 FROM turn_queue WHERE client_id = ? LIMIT 1').get(clientId) !== undefined;
  }

  hasWaiting(chatId: number): boolean {
    return this.db.prepare("SELECT 1 FROM turn_queue WHERE chat_id = ? AND status = 'waiting' LIMIT 1").get(chatId) !== undefined;
  }

  /** The waiting row of the chat whose turn it is, now marked as running. */
  claimNext(chatId: number): QueuedTurn | undefined {
    return this.db.transaction(() => {
      const row = this.db.prepare(`SELECT * FROM turn_queue WHERE chat_id = ? AND status = 'waiting' ${RUN_ORDER} LIMIT 1`).get(chatId) as Row | undefined;
      if (!row) return undefined;
      this.db.prepare("UPDATE turn_queue SET status = 'running' WHERE id = ?").run(row.id);
      return toTurn({ ...row, status: 'running' });
    })();
  }

  setMessage(id: number, messageId: number): void {
    this.db.prepare('UPDATE turn_queue SET message_id = ? WHERE id = ?').run(messageId, id);
  }

  /** Holds everything of the chat that has not started; the running turn goes on. */
  pause(chatId: number): number {
    return this.db.prepare("UPDATE turn_queue SET status = 'paused' WHERE chat_id = ? AND status = 'waiting'").run(chatId).changes;
  }

  /** Sets stopped rows (all of the chat's, or one) back to waiting; returns how many. */
  resume(chatId: number, id?: number): number {
    const statement = this.db.prepare(
      `UPDATE turn_queue SET status = 'waiting', message_id = NULL WHERE chat_id = ? AND status IN ${STOPPED}${id === undefined ? '' : ' AND id = ?'}`,
    );
    return (id === undefined ? statement.run(chatId) : statement.run(chatId, id)).changes;
  }

  remove(id: number): void {
    this.db.prepare('DELETE FROM turn_queue WHERE id = ?').run(id);
  }

  removeChat(chatId: number): number {
    return this.db.prepare('DELETE FROM turn_queue WHERE chat_id = ?').run(chatId).changes;
  }
}
