import type { AgentCatalog, AgentDefinition } from '../agents/loader.ts';
import type { MessagesRepo } from '../db/messages-repo.ts';
import type { ChatStore, Session } from './chat-store.ts';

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

/**
 * Side sessions (ห้องลูก): a side room nested under a main session of a direct chat, for one
 * activity, with context of its own. WP-B fills in `open`/`context`/`finish`; WP0 wires the
 * shapes (and the `session-finish` frame) so WP-A and WP-B never edit the same files.
 * Until then the stub offers nothing and refuses politely: `context` adds no lines and
 * `open`/`finish` throw, so behaviour is exactly as before side sessions existed.
 */
export class SideSessions {
  readonly deps: SideSessionsDeps;

  constructor(deps: SideSessionsDeps) {
    this.deps = deps;
  }

  async open(_input: OpenSideSessionInput): Promise<Session> {
    throw new Error('Side sessions are not open yet.');
  }

  /** Extra lines for the first user message of a side session (its brief and opening words). */
  context(_session: Session): string {
    return '';
  }

  /** Finishes a side session: summarises it since the last finish and reports to the main room. Returns the finish round. */
  async finish(_sessionId: number, _signal?: AbortSignal): Promise<number> {
    throw new Error('Side sessions cannot be finished yet.');
  }
}
