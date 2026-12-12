import { randomUUID } from 'node:crypto';
import { REASONING_EFFORTS } from '@mimi/shared';
import type { Db } from '../db/db.ts';

/** The five ways a Code session may act, strictest first. Validated here, not by the table. */
export const CODE_SESSION_MODES = ['plan', 'manual', 'auto', 'build', 'bypass'] as const;
export type CodeSessionMode = (typeof CODE_SESSION_MODES)[number];
/** What a new session starts in: it is never `bypass`. */
export const DEFAULT_CODE_SESSION_MODE: CodeSessionMode = 'build';

export interface CodeSession {
  id: number;
  /** The message thread that holds this session's conversation. */
  thread: string;
  title: string;
  /** The project folder the session works in. */
  folder: string;
  /** Folders it works in besides that one (full paths). */
  extraFolders: string[];
  mode: CodeSessionMode;
  /** `provider/model`; '' = the default model. */
  model: string;
  /** '' = the model's own default. */
  effort: string;
  pinned: boolean;
  archived: boolean;
  /** The user's own section of the list; '' = none. */
  section: string;
  /** Parent session when nested or forked; null at the top level. */
  parentId: number | null;
  /** When the user first opened it; null until then. */
  readAt: string | null;
  createdAt: string;
  lastMessageAt: string;
  /** The chat it was started from, when an agent started it there; reports go back to it. */
  origin?: CodeOrigin;
}

export interface CodeOrigin {
  chatId: number;
  sessionId: number;
  agent: string;
}

interface Row {
  id: number;
  thread: string;
  title: string;
  folder: string;
  mode: string;
  model: string;
  effort: string;
  pinned: number;
  archived: number;
  parent_id: number | null;
  section: string;
  read_at: string | null;
  created_at: string;
  last_message_at: string;
  origin_chat_id: number | null;
  origin_session_id: number | null;
  origin_agent: string;
  extra_folders: string;
}

const folderList = (json: string): string[] => {
  try {
    const list: unknown = JSON.parse(json);
    return Array.isArray(list) ? list.filter((entry): entry is string => typeof entry === 'string' && entry !== '') : [];
  } catch {
    return [];
  }
};

const toSession = (row: Row): CodeSession => ({
  id: row.id,
  thread: row.thread,
  title: row.title,
  folder: row.folder,
  extraFolders: folderList(row.extra_folders),
  // A mode the code does not know (a newer version wrote it) reads as the cautious one.
  mode: (CODE_SESSION_MODES as readonly string[]).includes(row.mode) ? (row.mode as CodeSessionMode) : 'manual',
  model: row.model,
  effort: row.effort,
  pinned: row.pinned === 1,
  archived: row.archived === 1,
  parentId: row.parent_id,
  section: row.section,
  readAt: row.read_at,
  createdAt: row.created_at,
  lastMessageAt: row.last_message_at,
  ...(row.origin_chat_id != null && row.origin_session_id != null ? { origin: { chatId: row.origin_chat_id, sessionId: row.origin_session_id, agent: row.origin_agent } } : {}),
});

export class CodeSessionError extends Error {}

export interface NewCodeSession {
  folder: string;
  title?: string;
  mode?: CodeSessionMode;
  model?: string;
  effort?: string;
  parentId?: number | null;
  /** Left out, a nested session takes its parent's. */
  section?: string;
  extraFolders?: string[];
}

export interface CodeSessionSettings {
  title?: string;
  mode?: CodeSessionMode;
  model?: string;
  effort?: string;
  extraFolders?: string[];
}

function checkMode(mode: string): CodeSessionMode {
  if (!(CODE_SESSION_MODES as readonly string[]).includes(mode)) throw new CodeSessionError(`Unknown mode "${mode}"`);
  return mode as CodeSessionMode;
}

function checkEffort(effort: string): string {
  if (effort !== '' && !(REASONING_EFFORTS as readonly string[]).includes(effort)) throw new CodeSessionError(`Unknown effort "${effort}"`);
  return effort;
}

/**
 * Code sessions: the coding conversations of the Workspace window. A session is its own thing, not a
 * chat and not a row of `sessions`, so the main chat list never sees one. Its messages live in the
 * normal messages table under `thread`.
 */
export type CodeEventKind = 'permission' | 'mode';

export interface CodeEvent {
  at: string;
  kind: CodeEventKind;
  summary: string;
  detail?: string;
}

const SECTION_LENGTH = 60;
const cleanSection = (section: string): string => [...section.replace(/\s+/g, ' ').trim()].slice(0, SECTION_LENGTH).join('');

export class CodeSessionStore {
  private readonly db: Db;
  private readonly now: () => Date;
  /** Called after every change; whoever shows the list listens here. */
  onChange?: () => void;

  constructor(db: Db, now: () => Date = () => new Date()) {
    this.db = db;
    this.now = now;
  }

  private changed(): void {
    this.onChange?.();
  }

  create(input: NewCodeSession): CodeSession {
    const folder = input.folder.trim();
    if (!folder) throw new CodeSessionError('A session needs a folder');
    const mode = checkMode(input.mode ?? DEFAULT_CODE_SESSION_MODE);
    const effort = checkEffort(input.effort ?? '');
    const parentId = input.parentId ?? null;
    const parent = parentId === null ? undefined : this.get(parentId);
    if (parentId !== null && !parent) throw new CodeSessionError(`No session ${parentId} to nest under`);
    const section = cleanSection(input.section ?? parent?.section ?? '');
    const stamp = this.now().toISOString();
    const id = Number(
      this.db
        .prepare(
          `INSERT INTO code_sessions (thread, title, folder, mode, model, effort, parent_id, section, created_at, last_message_at, extra_folders)
           VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
        )
        .run(`code-${randomUUID()}`, input.title?.trim() ?? '', folder, mode, input.model?.trim() ?? '', effort, parentId, section, stamp, stamp, JSON.stringify(input.extraFolders ?? []))
        .lastInsertRowid,
    );
    this.changed();
    return this.get(id)!;
  }

  get(id: number): CodeSession | undefined {
    const row = this.db.prepare(`SELECT * FROM code_sessions WHERE id = ?`).get(id) as Row | undefined;
    return row && toSession(row);
  }

  byThread(thread: string): CodeSession | undefined {
    const row = this.db.prepare(`SELECT * FROM code_sessions WHERE thread = ?`).get(thread) as Row | undefined;
    return row && toSession(row);
  }

  /** Newest first. Archived sessions are left out unless asked for. */
  list(options: { includeArchived?: boolean; folder?: string; limit?: number } = {}): CodeSession[] {
    const where: string[] = [];
    const args: Array<string | number> = [];
    if (!options.includeArchived) where.push('archived = 0');
    if (options.folder !== undefined) {
      where.push('folder = ?');
      args.push(options.folder);
    }
    args.push(Math.max(1, Math.min(options.limit ?? 500, 5000)));
    const rows = this.db
      .prepare(`SELECT * FROM code_sessions ${where.length ? `WHERE ${where.join(' AND ')}` : ''} ORDER BY last_message_at DESC, id DESC LIMIT ?`)
      .all(...args) as Row[];
    return rows.map(toSession);
  }

  /** Rename and the settings of the composer. Whatever is left out stays as it was. */
  update(id: number, change: CodeSessionSettings): CodeSession {
    const session = this.get(id);
    if (!session) throw new CodeSessionError(`No session ${id}`);
    this.db
      .prepare(`UPDATE code_sessions SET title = ?, mode = ?, model = ?, effort = ?, extra_folders = ? WHERE id = ?`)
      .run(
        change.title === undefined ? session.title : change.title.trim(),
        change.mode === undefined ? session.mode : checkMode(change.mode),
        change.model === undefined ? session.model : change.model.trim(),
        change.effort === undefined ? session.effort : checkEffort(change.effort),
        JSON.stringify(change.extraFolders ?? session.extraFolders),
        id,
      );
    this.changed();
    return this.get(id)!;
  }

  /** Pin, archive and nest are flags of the session, like the menu of the main chat's sessions. */
  organize(id: number, change: { pinned?: boolean; archived?: boolean; parentId?: number | null; section?: string }): CodeSession {
    const session = this.get(id);
    if (!session) throw new CodeSessionError(`No session ${id}`);
    const parentId = change.parentId === undefined ? session.parentId : change.parentId;
    if (parentId !== null) {
      if (parentId === id) throw new CodeSessionError('A session cannot be nested under itself');
      if (!this.get(parentId)) throw new CodeSessionError(`No session ${parentId} to nest under`);
      // Nesting under one of its own descendants would close a loop.
      for (let at: number | null = parentId; at !== null; at = this.get(at)?.parentId ?? null) {
        if (at === id) throw new CodeSessionError('A session cannot be nested under one of its own children');
      }
    }
    this.db
      .prepare(`UPDATE code_sessions SET pinned = ?, archived = ?, parent_id = ? WHERE id = ?`)
      .run(
        change.pinned === undefined ? (session.pinned ? 1 : 0) : change.pinned ? 1 : 0,
        change.archived === undefined ? (session.archived ? 1 : 0) : change.archived ? 1 : 0,
        parentId,
        id,
      );
    // What is nested stays together: nesting takes the new parent's section, and a move takes the children along.
    const section = change.section !== undefined ? cleanSection(change.section) : change.parentId != null ? this.get(change.parentId)!.section : undefined;
    if (section !== undefined) {
      this.db
        .prepare(
          `WITH RECURSIVE below(id) AS (SELECT ? UNION SELECT c.id FROM code_sessions c JOIN below b ON c.parent_id = b.id)
           UPDATE code_sessions SET section = ? WHERE id IN (SELECT id FROM below)`,
        )
        .run(id, section);
    }
    this.changed();
    return this.get(id)!;
  }

  /** The chat the session was last given work from. */
  setOrigin(id: number, origin: CodeOrigin): void {
    this.db.prepare(`UPDATE code_sessions SET origin_chat_id = ?, origin_session_id = ?, origin_agent = ? WHERE id = ?`).run(origin.chatId, origin.sessionId, origin.agent, id);
  }

  /** A message was added: the session moves to the top of the list. */
  touch(id: number): void {
    this.db.prepare(`UPDATE code_sessions SET last_message_at = ? WHERE id = ?`).run(this.now().toISOString(), id);
    this.changed();
  }

  /** Writes one line in the session's activity: a question asked, how it was answered, a mode change. Does not count as a change of the list. */
  addEvent(id: number, kind: CodeEventKind, summary: string, detail = ''): void {
    this.db.prepare(`INSERT INTO code_events (session_id, kind, summary, detail) VALUES (?, ?, ?, ?)`).run(id, kind, summary.slice(0, 300), detail.slice(0, 300));
  }

  /** The newest activity lines of a session, newest first. */
  events(id: number, limit = 100): CodeEvent[] {
    const rows = this.db
      .prepare(`SELECT created_at, kind, summary, detail FROM code_events WHERE session_id = ? ORDER BY id DESC LIMIT ?`)
      .all(id, Math.max(1, Math.min(300, Math.floor(limit)))) as Array<{ created_at: string; kind: string; summary: string; detail: string }>;
    return rows.map((row) => ({ at: row.created_at, kind: row.kind as CodeEventKind, summary: row.summary, ...(row.detail ? { detail: row.detail } : {}) }));
  }

  /** The user opened it: everything up to now counts as read. */
  markRead(id: number): void {
    this.db.prepare(`UPDATE code_sessions SET read_at = ? WHERE id = ?`).run(this.now().toISOString(), id);
    this.changed();
  }

  /** The user wants it to stay unread until they open it again. */
  markUnread(id: number): void {
    this.db.prepare(`UPDATE code_sessions SET read_at = NULL WHERE id = ?`).run(id);
    this.changed();
  }

  /** True when the session has messages its reader has not opened yet (same rule as `sessions`). */
  unread(session: CodeSession): boolean {
    if (!session.readAt) return session.lastMessageAt > session.createdAt;
    return session.lastMessageAt > session.readAt;
  }

  /**
   * Removes the session. Its messages are hidden, not erased: the log of a thread is never deleted
   * (rewinding hides too), and attachments and summaries point at those rows. Sessions nested under it
   * move up to the top level. The plan files it wrote are a hand-off for people and other agents,
   * so they are never touched here.
   */
  delete(id: number): boolean {
    const session = this.get(id);
    if (!session) return false;
    this.db.transaction(() => {
      this.db.prepare(`UPDATE messages SET hidden_at = ? WHERE thread = ? AND hidden_at IS NULL`).run(this.now().toISOString(), session.thread);
      this.db.prepare(`DELETE FROM code_sessions WHERE id = ?`).run(id);
    })();
    this.changed();
    return true;
  }
}
