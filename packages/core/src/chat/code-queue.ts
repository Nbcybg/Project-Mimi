import type { Db } from '../db/db.ts';
import type { CodeOutputStyle } from './code-session-agent.ts';

/** What a `code-send` asked for besides its words. */
export interface CodeSendOptions {
  clientId?: string;
  style?: CodeOutputStyle;
  off: string[];
  canAsk?: boolean;
}

export interface CodeQueueItem {
  id: number;
  sessionId: number;
  status: 'waiting' | 'paused';
  text: string;
  options: CodeSendOptions;
}

interface Row {
  id: number;
  session_id: number;
  status: string;
  text: string;
  options: string;
}

/** A session holds this many messages at most. */
const LIMIT = 50;

const toItem = (row: Row): CodeQueueItem => {
  const options = JSON.parse(row.options) as Partial<CodeSendOptions>;
  return {
    id: row.id,
    sessionId: row.session_id,
    status: row.status === 'waiting' ? 'waiting' : 'paused',
    text: row.text,
    options: { ...options, off: options.off ?? [] },
  };
};

/**
 * Messages sent to a code session while it was working, first in first out. A message leaves the queue when its
 * turn starts. Nothing waiting runs after a stop, a failed turn or a restart until the user says so.
 */
export class CodeQueueStore {
  private readonly db: Db;

  constructor(db: Db) {
    this.db = db;
  }

  /** Called once at start: what was left over may be days old. */
  recover(): void {
    this.db.prepare("UPDATE code_queue SET status = 'paused'").run();
  }

  /** A message joins a paused queue as paused, so it does not overtake what is waiting there. */
  add(sessionId: number, text: string, options: CodeSendOptions): void {
    const items = this.list(sessionId);
    if (items.length >= LIMIT) throw new Error(`This session already has ${LIMIT} messages waiting.`);
    // The same message sent twice by a reconnect is one message.
    if (options.clientId && items.some((item) => item.options.clientId === options.clientId)) return;
    const status = items.some((item) => item.status === 'paused') ? 'paused' : 'waiting';
    this.db.prepare('INSERT INTO code_queue (session_id, status, text, options) VALUES (?, ?, ?, ?)').run(sessionId, status, text, JSON.stringify(options));
  }

  list(sessionId: number): CodeQueueItem[] {
    return (this.db.prepare('SELECT * FROM code_queue WHERE session_id = ? ORDER BY id').all(sessionId) as Row[]).map(toItem);
  }

  /** Takes the oldest message out, if it is waiting. */
  claimNext(sessionId: number): CodeQueueItem | undefined {
    const first = this.list(sessionId)[0];
    if (!first || first.status !== 'waiting') return undefined;
    this.db.prepare('DELETE FROM code_queue WHERE id = ?').run(first.id);
    return first;
  }

  pause(sessionId: number): number {
    return this.db.prepare("UPDATE code_queue SET status = 'paused' WHERE session_id = ? AND status = 'waiting'").run(sessionId).changes;
  }

  resume(sessionId: number): number {
    return this.db.prepare("UPDATE code_queue SET status = 'waiting' WHERE session_id = ? AND status = 'paused'").run(sessionId).changes;
  }

  remove(sessionId: number, id: number): number {
    return this.db.prepare('DELETE FROM code_queue WHERE session_id = ? AND id = ?').run(sessionId, id).changes;
  }
}
