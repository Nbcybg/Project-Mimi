import { type CardView, MAX_CARDS_PER_MESSAGE, type MessageRole, type SpeechStyle, type StoredMessage } from '@mimi/shared';
import type { Db } from './db.ts';

export interface NewMessage {
  thread: string;
  traceId: string;
  agent: string;
  role: MessageRole;
  content: unknown;
  text: string;
  /** Voice direction to store with an assistant reply. */
  speech?: SpeechStyle;
  /** Volatile prompt block sent along with a user message. */
  context?: string;
}

interface MessageRow {
  id: number;
  thread: string;
  trace_id: string;
  agent: string;
  role: MessageRole;
  content: string;
  text: string;
  speech: string | null;
  context: string | null;
  reply_to: number | null;
  forward_from: string | null;
  forward_chat: string | null;
  pinned_at: string | null;
  reactions: string | null;
  cards: string | null;
  created_at: string;
}

/** Cards as stored; a value that does not read back as a list of cards is ignored, never thrown. */
function parseCards(raw: string | null): CardView[] | undefined {
  if (!raw) return undefined;
  try {
    const list = JSON.parse(raw) as unknown;
    if (!Array.isArray(list)) return undefined;
    const cards = list.filter(
      (card): card is CardView => typeof card === 'object' && card !== null && typeof (card as CardView).type === 'string' && typeof (card as CardView).fallback === 'string',
    );
    return cards.length > 0 ? cards : undefined;
  } catch {
    return undefined;
  }
}

function toMessage(row: MessageRow): StoredMessage {
  return {
    id: row.id,
    thread: row.thread,
    traceId: row.trace_id,
    agent: row.agent,
    role: row.role,
    content: JSON.parse(row.content),
    text: row.text,
    speech: row.speech ? (JSON.parse(row.speech) as SpeechStyle) : undefined,
    context: row.context ?? undefined,
    replyTo: row.reply_to ?? undefined,
    forwardFrom: row.forward_from ?? undefined,
    forwardChat: row.forward_chat ?? undefined,
    pinnedAt: row.pinned_at ?? undefined,
    reactions: row.reactions ? (JSON.parse(row.reactions) as string[]) : undefined,
    cards: parseCards(row.cards),
    createdAt: row.created_at,
  };
}

/** Quotes a term for FTS5 so user input is never parsed as query syntax. */
function ftsTerm(term: string): string {
  return `"${term.replaceAll('"', '""')}"`;
}

/** The raw message log. Rows are only ever appended; rewinding hides rows instead of deleting them. */
export class MessagesRepo {
  private readonly db: Db;
  /** Called after a message is appended; the history mirror listens here. */
  onAppend?: (message: StoredMessage) => void;

  constructor(db: Db) {
    this.db = db;
  }

  append(message: NewMessage): number {
    const result = this.db
      .prepare(
        `INSERT INTO messages (thread, trace_id, agent, role, content, text, speech, context)
         VALUES (@thread, @traceId, @agent, @role, @content, @text, @speech, @context)`,
      )
      .run({
        ...message,
        content: JSON.stringify(message.content),
        speech: message.speech ? JSON.stringify(message.speech) : null,
        context: message.context ?? null,
      });
    const id = Number(result.lastInsertRowid);
    const stored = this.get(id);
    if (stored) this.onAppend?.(stored);
    return id;
  }

  /** Records that a stored message replies to another one, or came in as a forward. */
  setMeta(id: number, meta: { replyTo?: number; forwardFrom?: string; forwardChat?: string }): void {
    this.db
      .prepare(
        `UPDATE messages
            SET reply_to = COALESCE(@replyTo, reply_to),
                forward_from = COALESCE(@forwardFrom, forward_from),
                forward_chat = COALESCE(@forwardChat, forward_chat)
          WHERE id = @id`,
      )
      .run({
        id,
        replyTo: meta.replyTo ?? null,
        forwardFrom: meta.forwardFrom ?? null,
        forwardChat: meta.forwardChat ?? null,
      });
  }

  /** Adds a card to a stored message (the assistant step that called the tool). False when the message is gone or has too many cards. */
  addCard(id: number, card: CardView): boolean {
    const row = this.db.prepare(`SELECT cards FROM messages WHERE id = ?`).get(id) as { cards: string | null } | undefined;
    if (!row) return false;
    const current = parseCards(row.cards) ?? [];
    if (current.length >= MAX_CARDS_PER_MESSAGE) return false;
    this.db.prepare(`UPDATE messages SET cards = ? WHERE id = ?`).run(JSON.stringify([...current, card]), id);
    return true;
  }

  /** Pins a message or removes the pin. */
  setPinned(id: number, pinned: boolean): void {
    this.db
      .prepare(`UPDATE messages SET pinned_at = CASE WHEN @pinned THEN strftime('%Y-%m-%dT%H:%M:%fZ', 'now') ELSE NULL END WHERE id = @id`)
      .run({ id, pinned: pinned ? 1 : 0 });
  }

  /** Adds `emoji` to the reactions of a message, or removes it when it is there. Returns the new list. */
  toggleReaction(id: number, emoji: string): string[] {
    const row = this.db.prepare(`SELECT reactions FROM messages WHERE id = ?`).get(id) as { reactions: string | null } | undefined;
    const current: string[] = row?.reactions ? (JSON.parse(row.reactions) as string[]) : [];
    const next = current.includes(emoji) ? current.filter((entry) => entry !== emoji) : [...current, emoji];
    this.db.prepare(`UPDATE messages SET reactions = ? WHERE id = ?`).run(next.length > 0 ? JSON.stringify(next) : null, id);
    return next;
  }

  /** The pinned messages of these threads, newest pin first. */
  pinned(threads: string[]): StoredMessage[] {
    if (threads.length === 0) return [];
    const rows = this.db
      .prepare(
        `SELECT * FROM messages
          WHERE thread IN (${threads.map(() => '?').join(', ')}) AND pinned_at IS NOT NULL AND hidden_at IS NULL
          ORDER BY pinned_at DESC, id DESC`,
      )
      .all(...threads) as MessageRow[];
    return rows.map(toMessage);
  }

  /** Messages of a thread with id > `afterId`, oldest first. */
  after(thread: string, afterId: number): StoredMessage[] {
    const rows = this.db
      .prepare(`SELECT * FROM messages WHERE thread = ? AND id > ? AND hidden_at IS NULL ORDER BY id`)
      .all(thread, afterId) as MessageRow[];
    return rows.map(toMessage);
  }

  /** Every thread that has messages, including hidden ones and background threads. */
  threads(): string[] {
    const rows = this.db.prepare(`SELECT DISTINCT thread FROM messages ORDER BY thread`).all() as Array<{ thread: string }>;
    return rows.map((row) => row.thread);
  }

  /** The whole raw log of a thread with id > `afterId`, oldest first; hidden rows included. */
  full(thread: string, afterId = 0): StoredMessage[] {
    const rows = this.db
      .prepare(`SELECT * FROM messages WHERE thread = ? AND id > ? ORDER BY id`)
      .all(thread, afterId) as MessageRow[];
    return rows.map(toMessage);
  }

  /** Messages of a thread with `fromId <= id <= toId`, oldest first. */
  range(thread: string, fromId: number, toId: number, limit = 1000): StoredMessage[] {
    const rows = this.db
      .prepare(`SELECT * FROM messages WHERE thread = ? AND id BETWEEN ? AND ? AND hidden_at IS NULL ORDER BY id LIMIT ?`)
      .all(thread, fromId, toId, limit) as MessageRow[];
    return rows.map(toMessage);
  }

  /** What a chat client shows: the spoken messages before `beforeId`, oldest first. */
  page(thread: string, beforeId: number | undefined, limit: number): StoredMessage[] {
    const rows = this.db
      .prepare(
        `SELECT * FROM messages
          WHERE thread = ? AND role IN ('user', 'assistant') AND text != '' AND id < ? AND hidden_at IS NULL
          ORDER BY id DESC LIMIT ?`,
      )
      .all(thread, beforeId ?? Number.MAX_SAFE_INTEGER, limit) as MessageRow[];
    return rows.reverse().map(toMessage);
  }

  /**
   * Like `page`, but assistant steps that only called tools are included too, so a
   * client can show what the agent did between its messages.
   */
  timeline(thread: string, beforeId: number | undefined, limit: number): StoredMessage[] {
    const rows = this.db
      .prepare(
        `SELECT * FROM messages
          WHERE thread = ? AND id < ? AND hidden_at IS NULL
            AND ((role = 'user' AND text != '') OR role = 'assistant')
          ORDER BY id DESC LIMIT ?`,
      )
      .all(thread, beforeId ?? Number.MAX_SAFE_INTEGER, limit) as MessageRow[];
    return rows.reverse().map(toMessage);
  }

  /** Like `timeline`, but the messages after `afterId`, oldest first (a client catching up). */
  timelineAfter(thread: string, afterId: number, limit: number): StoredMessage[] {
    const rows = this.db
      .prepare(
        `SELECT * FROM messages
          WHERE thread = ? AND id > ? AND hidden_at IS NULL
            AND ((role = 'user' AND text != '') OR role = 'assistant')
          ORDER BY id LIMIT ?`,
      )
      .all(thread, afterId, limit) as MessageRow[];
    return rows.map(toMessage);
  }

  /** The tool results of a thread stored between two messages (`timeline` leaves them out), oldest first. */
  toolResults(thread: string, afterId: number, beforeId?: number): StoredMessage[] {
    const rows = this.db
      .prepare(`SELECT * FROM messages WHERE thread = ? AND role = 'tool' AND id > ? AND id < ? AND hidden_at IS NULL ORDER BY id`)
      .all(thread, afterId, beforeId ?? Number.MAX_SAFE_INTEGER) as MessageRow[];
    return rows.map(toMessage);
  }

  byTrace(traceId: string): StoredMessage[] {
    const rows = this.db
      .prepare(`SELECT * FROM messages WHERE trace_id = ? AND hidden_at IS NULL ORDER BY id`)
      .all(traceId) as MessageRow[];
    return rows.map(toMessage);
  }

  /**
   * Full-text search, newest first. Every whitespace-separated term must appear.
   * The index is trigram based, so terms shorter than 3 characters use a plain scan.
   * Pass several threads to search across sessions.
   */
  search(thread: string | string[], query: string, limit = 20): StoredMessage[] {
    const terms = query.split(/\s+/).filter(Boolean);
    if (terms.length === 0) return [];
    const indexed = terms.filter((term) => [...term].length >= 3);
    const scanned = terms.filter((term) => [...term].length < 3);

    const threads = Array.isArray(thread) ? thread : [thread];
    if (threads.length === 0) return [];
    const where = [`m.thread IN (${threads.map(() => '?').join(', ')})`, 'm.hidden_at IS NULL'];
    const params: unknown[] = [...threads];
    if (indexed.length > 0) {
      where.push('m.id IN (SELECT rowid FROM messages_fts WHERE messages_fts MATCH ?)');
      params.push(indexed.map(ftsTerm).join(' AND '));
    }
    for (const term of scanned) {
      where.push(`m.text LIKE ? ESCAPE '\\'`);
      params.push(`%${term.replace(/[\\%_]/g, '\\$&')}%`);
    }
    const rows = this.db
      .prepare(`SELECT m.* FROM messages m WHERE ${where.join(' AND ')} ORDER BY m.id DESC LIMIT ?`)
      .all(...params, limit) as MessageRow[];
    return rows.map(toMessage);
  }
  /** Hides a message and everything after it in its thread (rewind). Returns how many rows were hidden. */
  hideFrom(thread: string, fromId: number): number {
    return this.db
      .prepare(
        `UPDATE messages SET hidden_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
          WHERE thread = ? AND id >= ? AND hidden_at IS NULL`,
      )
      .run(thread, fromId).changes;
  }

  get(id: number): StoredMessage | undefined {
    const row = this.db.prepare(`SELECT * FROM messages WHERE id = ? AND hidden_at IS NULL`).get(id) as
      | MessageRow
      | undefined;
    return row && toMessage(row);
  }
}
