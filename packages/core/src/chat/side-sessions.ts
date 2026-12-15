import type { CardView, SideSessionData } from '@mimi/shared';
import type { AgentCatalog, AgentDefinition } from '../agents/loader.ts';
import type { MessagesRepo } from '../db/messages-repo.ts';
import { stripAttachments } from './attachments.ts';
import type { ChatStore, Session } from './chat-store.ts';

/** Caps for a side room, enforced on the tool input and again in `open` for direct callers. */
export const SIDE_TITLE_MAX = 80;
export const SIDE_BRIEF_MAX = 4000;
export const SIDE_OPENING_MAX = 1000;

/** How long a finish waits for the chat to go idle before giving up (the caller may retry). */
const FINISH_MAX_WAIT_MS = 10 * 60_000;
const FINISH_RETRY_MS = 500;

/** What the server/host lends a side session: is the chat busy, and tell everyone it changed. */
export interface SideSessionHost {
  /** True while a turn of this chat runs: a report posted mid-turn would break its history. */
  busy(chatId: number): boolean;
  /** Something was posted into a chat outside a turn. */
  changed(chatId: number): void;
}

/** Summarises a finished session (the chat engine's `summarize`, which also files its title). */
export type SideSummarize = (
  session: Session,
  agent: AgentDefinition,
  traceId?: string,
  signal?: AbortSignal,
  /** Cover only the messages after this id (0: the whole session). */
  since?: number,
) => Promise<{ title: string; summary: string }>;

export interface SideSessionsDeps {
  chats: ChatStore;
  messages: MessagesRepo;
  summarize: SideSummarize;
  agents: AgentCatalog;
  host: SideSessionHost;
}

export interface OpenSideSessionInput {
  chatId: number;
  /** The main session the side session is nested under. */
  parentId: number;
  agent: string;
  title: string;
  brief: string;
  /** The opening words the agent already said in the main room, kept as its first message here. */
  opening?: string;
}

const clip = (text: string, max: number): string => ([...text].length > max ? `${[...text].slice(0, max).join('')}…` : text);

/** The `side_session` card view for a room, opened or reported back. */
export function sideSessionCard(data: SideSessionData): CardView {
  return {
    type: 'side_session',
    fallback: data.kind === 'report' ? `ห้องลูก "${data.title}" · จบรอบที่ ${data.round}` : `ห้องลูก "${data.title}"`,
    data,
  };
}

function delay(ms: number, signal?: AbortSignal): Promise<void> {
  return new Promise((resolve, reject) => {
    if (signal?.aborted) {
      reject(signal.reason ?? new Error('Aborted.'));
      return;
    }
    const onAbort = () => {
      clearTimeout(timer);
      reject(signal?.reason ?? new Error('Aborted.'));
    };
    const timer = setTimeout(() => {
      signal?.removeEventListener('abort', onAbort);
      resolve();
    }, ms);
    signal?.addEventListener('abort', onAbort, { once: true });
  });
}

/**
 * Side sessions (ห้องลูก): a side room nested under a main session of a direct chat, for one
 * activity, with context of its own. Opening and finishing are done by the tools in
 * `side-tools.ts` (and the `session-finish` frame); this class owns the rooms themselves.
 */
export class SideSessions {
  readonly deps: SideSessionsDeps;
  /** Rooms currently being finished, by session id: a double finish shares the one run. */
  private readonly finishing = new Map<number, Promise<number>>();

  constructor(deps: SideSessionsDeps) {
    this.deps = deps;
  }

  /**
   * Opens a side room under a main session of a direct chat, one level deep only. The opening
   * words, when there are any, become its first message; the room's `parentId` is the main
   * session it was opened from.
   */
  async open(input: OpenSideSessionInput): Promise<Session> {
    const { chats, messages } = this.deps;
    const chat = chats.getChat(input.chatId);
    if (!chat) throw new Error(`Chat #${input.chatId} does not exist.`);
    if (chat.kind !== 'direct') throw new Error('Side sessions can only be opened in a one-to-one chat.');
    const parent = chats.getSession(input.parentId);
    if (!parent || parent.chatId !== input.chatId) throw new Error(`Session #${input.parentId} is not in chat #${input.chatId}.`);
    if (parent.side) throw new Error('A side session sits under a main session, one level only; open the new room from the main room.');
    const title = clip(input.title.trim(), SIDE_TITLE_MAX);
    if (!title) throw new Error('A side session needs a title.');

    const made = chats.newSideSession({ chatId: input.chatId, parentId: parent.id, title, brief: clip(input.brief, SIDE_BRIEF_MAX) });
    const opening = clip((input.opening ?? '').trim(), SIDE_OPENING_MAX);
    if (opening) {
      messages.append({ thread: made.thread, traceId: `side-open:${made.id}`, agent: input.agent, role: 'assistant', content: opening, text: opening });
      chats.touch(made.id);
    }
    // The session list of this chat changed; clients refresh it without switching rooms.
    this.deps.host.changed(input.chatId);
    return chats.getSession(made.id) ?? made;
  }

  /**
   * Extra lines for the first user message of a side session. The opening words are stored as
   * an assistant message before any user message, which `sanitizeHistory` drops, so they are
   * repeated here; the brief is the room's whole purpose, as the main history is not carried in.
   */
  context(session: Session): string {
    if (!session.side) return '';
    const first = this.deps.messages.timelineAfter(session.thread, 0, 1)[0];
    const opening = first?.role === 'assistant' ? stripAttachments(first.text).trim() : '';
    const lines = [
      `This is a side session (ห้องลูก): a room of your own for one activity, nested under the main session ${session.parentId ?? '?'} of this chat. The main conversation's history is not carried in here, so do not rely on it and do not wander back to other topics: stay with this activity.`,
      session.finishRound > 0 ? `The user has come back: this room was already finished and reported to the main room ${session.finishRound} time(s).` : '',
      session.brief.trim() ? `What this room is for: ${session.brief.trim()}` : '',
      opening ? `You opened this room by saying: "${opening}"` : 'You have not said anything in this room yet.',
      'When the user says they are done with this activity, call finish_side_session to end the room and send a summary back to the main room. Do not finish it on your own guess.',
    ];
    return lines.filter(Boolean).join('\n');
  }

  /** Finishes a side session: summarises it since the last finish and reports to the main room. Returns the finish round. */
  async finish(sessionId: number, signal?: AbortSignal): Promise<number> {
    const running = this.finishing.get(sessionId);
    if (running) return running;
    const promise = this.finishOnce(sessionId, signal);
    this.finishing.set(sessionId, promise);
    try {
      return await promise;
    } finally {
      if (this.finishing.get(sessionId) === promise) this.finishing.delete(sessionId);
    }
  }

  private async finishOnce(sessionId: number, signal?: AbortSignal): Promise<number> {
    const { chats, messages } = this.deps;
    const opened = chats.getSession(sessionId);
    if (!opened) throw new Error(`No session #${sessionId}.`);
    if (!opened.side) throw new Error(`Session #${sessionId} is not a side session, so there is nothing to finish.`);

    // Like `code-reports`: a report written into a running turn would break its history, so wait
    // for the chat to go idle first (and again before posting, below). After the wait limit the
    // caller gets an error and may retry; the room itself is untouched either way.
    await this.waitForIdle(opened.chatId, signal);

    const session = chats.getSession(sessionId) ?? opened;
    const chat = chats.getChat(session.chatId);
    if (!chat) throw new Error(`Chat #${session.chatId} does not exist.`);
    const fresh = messages.after(session.thread, session.finishedUpto);
    if (!fresh.some((message) => message.role === 'user')) {
      throw new Error(`ยังไม่มีอะไรใหม่ให้สรุป — session #${session.id} has no new user message since round ${session.finishRound}.`);
    }
    const upto = fresh.at(-1)!.id;

    const agentName = chat.agents[0]!;
    const agent = this.deps.agents.get(agentName);
    // `summarize` files its own title over the room's (and the summary); the room keeps the
    // title it was opened with, so it is put back before anything is marked or posted. A failed
    // summary marks nothing: the next finish retries the same stretch.
    const result = await this.deps.summarize(session, agent, `side-finish:${session.id}:${session.finishRound + 1}`, signal, session.finishedUpto);
    const summary = result.summary.trim();
    if (!summary) throw new Error(`Summarising session #${session.id} came back empty, so it was not finished.`);
    if (result.title !== session.title) chats.describe(session.id, { title: session.title });

    // Summarising takes a model call; a new turn may have started in the chat meanwhile. Wait
    // for idle again, so the report is never written into a running turn. Everything from here
    // to the post is synchronous, and `upto` still ends where the summary was taken: messages
    // that arrived since are left for the next finish.
    await this.waitForIdle(session.chatId, signal);

    // The report lands in the current main session; when that session has no user message yet
    // (it was begun, by silence or by hand, after this room opened), it lands in the parent
    // session the room was opened from instead.
    const parent = session.parentId !== null ? chats.getSession(session.parentId) : undefined;
    const parentMain = parent && !parent.side ? parent : undefined;
    const currentMain = chats.defaultSession(session.chatId);
    const target = currentMain && chats.hasUserMessage(currentMain.thread) ? currentMain : parentMain ?? currentMain;
    if (!target) throw new Error(`Chat #${session.chatId} has no main session to report session #${session.id} to.`);

    const round = chats.markFinished(session.id, upto);
    const title = session.title;
    const text = `**${title}** · ห้องลูกจบแล้ว (รอบที่ ${round})\n\n${summary}`;
    const messageId = messages.append({
      thread: target.thread,
      traceId: `side-finish:${session.id}:${round}`,
      agent: agentName,
      role: 'assistant',
      content: text,
      text,
    });
    messages.addCard(messageId, sideSessionCard({ chatId: session.chatId, sessionId: session.id, title, kind: 'report', round }));
    chats.touch(target.id);
    this.deps.host.changed(session.chatId);
    return round;
  }

  /** Polls until the chat has no running turn; throws past the wait limit, or when aborted. */
  private async waitForIdle(chatId: number, signal?: AbortSignal): Promise<void> {
    const since = Date.now();
    while (this.deps.host.busy(chatId)) {
      signal?.throwIfAborted();
      if (Date.now() - since >= FINISH_MAX_WAIT_MS) {
        throw new Error(`Chat #${chatId} is still busy, so the side session was not finished. Try again when the chat is idle.`);
      }
      await delay(FINISH_RETRY_MS, signal);
    }
    signal?.throwIfAborted();
  }
}
