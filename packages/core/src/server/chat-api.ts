import { contextDetail } from '../chat/context-detail.ts';
import { rawContext } from '../chat/raw-context.ts';
import type {
  AgentEvent,
  ChatMessageView,
  ChatView,
  ClientMessage,
  CodeSessionView,
  CodeTaskView,
  CodeUsageView,
  LiveTurnView,
  MessageRole,
  PermissionRequest,
  PinView,
  PresetView,
  SearchHit,
  ServerMessage,
  SessionView,
  SkillView,
  StoredMessage,
} from '@mimi/shared';
import { REASONING_EFFORTS, type ReasoningEffort } from '@mimi/shared';
import fs from 'node:fs';
import path from 'node:path';
import { shellOutputTool, shellStopTool } from '@mimi/pc-agent';
import { saveAgent } from '../agents/loader.ts';
import type { AppSettings } from '../app/app-settings.ts';
import type { AgentImages } from '../chat/agent-images.ts';
import { MAX_CHAT_ATTACHMENTS, stripAttachments } from '../chat/attachments.ts';
import type { QueuedTurn, TurnPayload } from '../chat/turn-queue.ts';
import type { Chat, Session } from '../chat/chat-store.ts';
import { insideFolder } from '../chat/work-folders.ts';
import { buildCodeSessionAgent, codeAgentName, type CodeOutputStyle, isCodeOutputStyle } from '../chat/code-session-agent.ts';
import { sessionTreeIds } from '../chat/code-session-tree.ts';
import { type CodeTurnDeps, runCodeTurn } from '../chat/code-turn.ts';
import { CodeQueueStore, type CodeSendOptions } from '../chat/code-queue.ts';
import type { CodeTurnOptions, CodeTurnOutcome } from '../chat/code-host.ts';
import { withToolDetail } from '../chat/code-tool-detail.ts';
import { runAgent } from '../loop/agent-loop.ts';
import type { CodeSession } from '../chat/code-session-store.ts';
import { STATUS_KEYS } from '../chat/state-store.ts';
import type { CoreConfig } from '../config.ts';
import type { Core } from '../core.ts';
import { classifyError } from '../errors.ts';
import { type ModelRef, parseModelRef } from '../providers/registry.ts';
import { latestRevision, recordRevision, restoreRevision, revisionFiles, setBuiltinBase, skillRevisions } from '../skills/skill-history.ts';
import { BUILTIN_SKILLS, builtinDigest, builtinHasUpdate, deleteSkill, readSkillBody, saveSkill, skillExamples, skillVersion, SKILL_NAME, type Skill } from '../skills/skills.ts';
import { toTriggerInfo } from '../scheduler/triggers.ts';
import { toAttachmentView } from './http-api.ts';
import { snippet } from './snippet.ts';

export interface ChatApiContext {
  core: Core;
  config: CoreConfig;
  appSettings: AppSettings;
  images: AgentImages;
  broadcast(message: ServerMessage): void;
  /** An agent finished a reply in a chat; notifies the user when nobody is looking at that chat. */
  agentSpoke?(chatId: number, agent: string, text: string): void;
  /** Resolves a model string (preset name or `provider/model`); throws when it is unknown. */
  modelRef(name: string): ModelRef;
  /** Queues a turn; turns of the same chat run one after another, turns of different chats in parallel. The job is given the signal that `abort` fires. */
  /** Stores a message in the chat's queue; its turn starts when those before it are done. */
  submitTurn(chatId: number, turn: TurnPayload): void;
  /** True while a queued message with this client id has not finished. */
  isQueued(clientId: string): boolean;
  /**
   * Stops the message with this client id in this chat, wherever it is: a waiting queue row is
   * removed (`dropped`), a running turn is aborted only when it belongs to that message
   * (`aborted`), and nothing found is `unknown`.
   */
  cancelTurn?(chatId: number, clientId: string): 'dropped' | 'aborted' | 'unknown';
  /** Stops the running turn of this chat when it belongs to that message; false when it does not. */
  stopTurn?(chatId: number, clientId: string): boolean;
  /** Drops a deleted chat's queue and stops its running turn. */
  dropQueue(chatId: number): void;
  /** A turn of a chat channel stopped at a permission question. */
  channelWaiting?(link: number, tool: string): void;
  /** A turn of a chat channel is over: what the agents said, and what went wrong. */
  channelFinished?(link: number, replies: Array<{ agent: string; text: string }>, error?: string): void;
  /** True while any turn runs. */
  busy(): boolean;
  /** Follows the stream of one turn, so `liveView` can rebuild it for a client. */
  liveEvent?(chatId: number, sessionId: number, agent: string, event: AgentEvent): void;
  /** The turn still streaming in this chat, if any. */
  liveView?(chatId: number): LiveTurnView | undefined;
  /** Forwards permission decisions found in an event to every client. */
  resolved(event: AgentEvent): void;
  /** The threads that have a permission question open right now. */
  waitingThreads?(): ReadonlySet<string>;
  /** The permission questions still waiting for an answer. */
  pendingPermissions?(): PermissionRequest[];
  /** True while a turn of this chat runs. */
  chatBusy?(chatId: number): boolean;
  /** Tells every client that settings or agents changed. */
  settingsChanged(): void;
  agentsChanged(): void;
}

type Reply = (message: ServerMessage) => void;

/** Opening a chat draws only the newest messages (a phone is slow at drawing a long log); "older" fetches more. */
const FIRST_PAGE = 40;
const OLDER_PAGE = 60;
/** Most messages one `chat-open {afterId}` returns; `hasMore` says to ask again from the last. */
const NEWER_PAGE = 200;
const PREVIEW_LENGTH = 90;
const PRESET_NAME = /^[a-z0-9][a-z0-9_-]*$/;
/** The shape of a client-chosen message id (`chat-send` and `cancel-send` alike). */
const CLIENT_ID = /^[\w.:-]{1,120}$/;

/**
 * Everything the chat-based client asks for over the socket: chats and their sessions,
 * sending, going back, search, and the hubs (skills, model pool, triggers).
 */
export function createChatApi(context: ChatApiContext) {
  const { core, config, appSettings, broadcast } = context;
  const { chats } = core;
  const messages = core.deps.messages;
  /** clientId -> until when a repeat of the same `chat-send` is ignored (`cancelled`: the user gave up on it). */
  const seenSends = new Map<string, { until: number; cancelled?: boolean }>();
  const SEEN_SEND_TTL_MS = 15 * 60_000;

  const sessionView = (session: Session): SessionView => ({
    id: session.id,
    chatId: session.chatId,
    title: session.title,
    summary: session.summary,
    auto: session.auto,
    createdAt: session.createdAt,
    lastMessageAt: session.lastMessageAt,
    readAt: session.readAt,
    unread: chats.unread(session),
    pinned: session.pinned,
    archived: session.archived,
    isChapter: session.isChapter,
    parentId: session.parentId,
    side: session.side,
    finishRound: session.finishRound,
  });

  /** A chat's sessions with the current main room first, the rest newest first, plus that main room. */
  const orderedSessions = (chatId: number): { main: Session | undefined; sessions: Session[] } => {
    const main = chats.defaultSession(chatId);
    const listed = chats.sessions(chatId, 200);
    return { main, sessions: main ? [main, ...listed.filter((entry) => entry.id !== main.id)] : listed };
  };
  /** The session list of a chat, for the `chat-sessions` frame: it never switches a client's screen. */
  const sessionsMessage = (chatId: number): ServerMessage => {
    const { main, sessions } = orderedSessions(chatId);
    return {
      type: 'chat-sessions',
      chatId,
      sessions: sessions.map(sessionView),
      ...(main ? { defaultSessionId: main.id } : {}),
    };
  };
  /**
   * Announces a session change. `chat-session` goes out only for the chat's current
   * main room (an older client would switch its screen to any other room it names);
   * every other room is announced with `chat-sessions` instead.
   */
  const broadcastSession = (chatId: number, session: Session, started: boolean): void => {
    if (chats.defaultSession(chatId)?.id === session.id) {
      broadcast({ type: 'chat-session', chatId, session: sessionView(session), started });
    } else {
      broadcast(sessionsMessage(chatId));
    }
  };

  /** The running turn of each coding session, by session id: what stops it, and what says it is busy. */
  const codeRuns = new Map<number, AbortController>();
  /** The first message of each running turn: a fork taken meanwhile stops short of it. */
  const codeTurnStarts = new Map<number, number>();
  const codeQueue = new CodeQueueStore(core.db);
  codeQueue.recover();
  const codeQueueMessage = (id: number): Extract<ServerMessage, { type: 'code-queue' }> => ({
    type: 'code-queue',
    id,
    items: codeQueue.list(id).map((item) => ({ id: item.id, text: item.text.length > 200 ? `${item.text.slice(0, 200)}…` : item.text, paused: item.status === 'paused', ...(item.options.clientId ? { clientId: item.options.clientId } : {}) })),
  });
  /** What a `code-send` (or a fork with words) asked for. */
  const sendOptions = (message: { clientId?: unknown; style?: unknown; off?: unknown; canAsk?: unknown }): CodeSendOptions => ({
    ...(typeof message.clientId === 'string' && /^[\w.:-]{1,120}$/.test(message.clientId) ? { clientId: message.clientId } : {}),
    ...(isCodeOutputStyle(message.style) ? { style: message.style } : {}),
    // Off by the extensions menu, for this message only; a client that sends none leaves everything as it is.
    off: Array.isArray(message.off) ? message.off.filter((key): key is string => typeof key === 'string').slice(0, 400) : [],
    ...(message.canAsk === true ? { canAsk: true } : {}),
  });
  /** The folders added to a session, checked like its project folder; that one and repeats are dropped. */
  const checkedFolders = async (value: unknown, main: string): Promise<string[]> => {
    if (!Array.isArray(value)) return [];
    const asked = value.filter((entry): entry is string => typeof entry === 'string' && entry.trim() !== '');
    if (asked.length > 8) throw new Error('A session takes at most 8 added folders.');
    const folders: string[] = [];
    for (const entry of asked) {
      const folder = await core.workFolders.existing(entry);
      const same = (other: string) => insideFolder(folder, other) && insideFolder(other, folder);
      if (!same(main) && !folders.some(same)) folders.push(folder);
    }
    return folders;
  };
  /** Which coding session asked each open permission question (a sub-agent's has a thread of its own). */
  const codeRequests = new Map<string, number>();
  const trackRequests = (id: number, event: AgentEvent): void => {
    if (event.type === 'permission-request') codeRequests.set(event.request.id, id);
    else if (event.type === 'permission-decision') codeRequests.delete(event.requestId);
    else if (event.type === 'agent-activity') trackRequests(id, event.event);
  };
  const codeView = (session: CodeSession): CodeSessionView => ({
    id: session.id,
    title: session.title,
    folder: session.folder,
    extraFolders: session.extraFolders,
    mode: session.mode,
    model: session.model,
    effort: session.effort,
    pinned: session.pinned,
    archived: session.archived,
    parentId: session.parentId,
    section: session.section,
    logFile: core.historyFile(session.thread),
    unread: core.codeSessions.unread(session),
    running: codeRuns.has(session.id),
    waiting: context.waitingThreads?.().has(session.thread) ?? false,
    createdAt: session.createdAt,
    lastMessageAt: session.lastMessageAt,
  });
  /** The plan files a session saved, newest first, and the folder they are in. */
  const codePlansMessage = (session: CodeSession): Extract<ServerMessage, { type: 'code-plans' }> => ({
    type: 'code-plans',
    id: session.id,
    folder: core.planFiles.folder,
    plans: core.planFiles.list(session.thread).map((plan) => ({ file: plan.file, title: plan.title, createdAt: plan.createdAt, updatedAt: plan.updatedAt })),
  });
  /** What the session's model calls used: totals, context against the window, cache share and the steps of the graph. */
  const codeUsageMessage = (session: CodeSession): CodeUsageView => {
    const agent = codeAgentName(session.id);
    const steps = core.usage.callsOf(agent);
    // The context now is the last call that recorded a prompt: a call of unknown usage is not a 0 context.
    const last = [...steps].reverse().find((step) => step.contextTokens > 0);
    let windowTokens = 0;
    try {
      windowTokens = core.compactor.contextWindow(buildCodeSessionAgent(session));
    } catch {
      windowTokens = 0; // no model picked yet: the meter shows nothing rather than a guess
    }
    // The whole tree, not only this session: a fork is nested under the one it came from.
    // One totals read per session serves the tree numbers and this session's own.
    const treeTotals = [...sessionTreeIds(core.codeSessions.list({ includeArchived: true }), session.id)].map((id) => ({
      id,
      totals: core.usage.totalsOf(codeAgentName(id)),
    }));
    const totals = treeTotals.find((entry) => entry.id === session.id)!.totals;
    const treeTokens = treeTotals.reduce((sum, entry) => sum + entry.totals.tokens, 0);
    const treeCostUsd = treeTotals.reduce((sum, entry) => sum + entry.totals.costUsd, 0);
    const treeUnknownCalls = treeTotals.reduce((sum, entry) => sum + entry.totals.unknownCalls, 0);
    const turn = core.usage.turnOf(agent, session.thread);
    // What fills the context now: the same detail the chat's context page gets, for the breakdown cards.
    let context: CodeUsageView['context'];
    try {
      const detail = contextDetail(
        {
          deps: core.deps,
          skills: core.skills(),
          mcpServers: core.tools.mcp?.views().map((server) => server.name) ?? [],
          connectors: core.connections.views().filter((connection) => connection.connected).map((connection) => `${connection.connector}: ${connection.name}`),
          plugins: core.customNodes.names(),
        },
        session.thread,
        buildCodeSessionAgent(session),
        { inputTokens: totals.inputTokens, cachedTokens: totals.cachedTokens },
      );
      context = {
        messageCount: detail.messageCount,
        zones: detail.zones ?? [],
        parts: detail.parts,
        mcp: detail.mcp,
        skills: detail.skills,
        memory: detail.memory.map((entry) => entry.path),
      };
    } catch {
      context = undefined; // a session whose prompt cannot be built still shows its totals
    }
    return {
      tokens: totals.tokens,
      costUsd: totals.costUsd,
      unknownCalls: totals.unknownCalls,
      inputTokens: totals.inputTokens,
      outputTokens: totals.outputTokens,
      cachedTokens: totals.cachedTokens,
      contextTokens: last ? last.contextTokens : 0,
      windowTokens,
      compactAtTokens: appSettings.session.compactAtTokens ?? 0,
      treeTokens,
      treeCostUsd,
      treeUnknownCalls,
      ...(turn ? { turn } : {}),
      steps,
      ...(context ? { context } : {}),
    };
  };
  /** What a session's agent did with tools, newest first. */
  const codeActivityMessage = (session: CodeSession): Extract<ServerMessage, { type: 'code-activity' }> => ({
    type: 'code-activity',
    id: session.id,
    items: core.usage.toolCallsOf(codeAgentName(session.id)),
    events: core.codeSessions.events(session.id),
    usage: codeUsageMessage(session),
  });
  /** Every session, archived ones too (the client hides them); pinned first, then the newest. */
  const codeSessionsMessage = (): ServerMessage => ({
    type: 'code-sessions',
    sessions: core.codeSessions
      .list({ includeArchived: true })
      .sort((a, b) => Number(b.pinned) - Number(a.pinned))
      .map(codeView),
  });
  const taskContext = (session: CodeSession) => ({
    traceId: `code-tasks-${session.id}`,
    thread: session.thread,
    agent: codeAgentName(session.id),
    allowedDirs: config.allowedDirs,
    ...(config.projectRoots?.length ? { projectRoots: config.projectRoots } : {}),
  });
  /** The background commands (run_shell with background: true) that run inside the session's folder. */
  const codeTasks = async (session: CodeSession): Promise<CodeTaskView[]> => {
    try {
      const raw = await core.deps.executor.execute(shellOutputTool, { json: true }, taskContext(session));
      const parsed: unknown = JSON.parse(raw);
      if (!Array.isArray(parsed)) return [];
      return (parsed as CodeTaskView[]).filter((task) => typeof task.cwd === 'string' && [session.folder, ...session.extraFolders].some((folder) => insideFolder(task.cwd!, folder)));
    } catch {
      // The PC is offline, or an older PC agent answered in words: there is nothing to list.
      return [];
    }
  };
  /** Runs an answer that has to wait for the PC; a failure goes to the asker as an error, like a thrown one. */
  const answerLater = (reply: Reply, job: () => Promise<void>, requestType?: string): void => {
    job().catch((error) => {
      const classified = classifyError(error);
      reply({ type: 'error', message: classified.message, code: classified.code, ...(requestType ? { requestType } : {}) });
    });
  };
  const codeTasksMessage = async (session: CodeSession): Promise<ServerMessage> => ({ type: 'code-tasks', id: session.id, items: await codeTasks(session) });
  /** `bypass` skips every question, so it is never set by a client that did not ask the user first. */
  const checkBypass = (mode: unknown, already: boolean, confirm: unknown): void => {
    if (mode === 'bypass' && !already && confirm !== true) throw new Error('Bypass mode skips every permission question. Confirm it with the user first.');
  };
  /** The model of a coding session must be one the core knows; '' is the default. */
  const checkCodeModel = (model: string | undefined): void => {
    if (model) core.registry.info(context.modelRef(model));
  };

  const chatView = (chat: Chat): ChatView => {
    // The chat list follows the main room: a newer side room must not take its preview.
    const latest = chats.defaultSession(chat.id);
    const [last] = latest ? messages.page(latest.thread, undefined, 1) : [];
    return {
      id: chat.id,
      kind: chat.kind,
      title: chat.title,
      agents: chat.agents,
      lastMessageAt: last ? last.createdAt : null,
      preview: last ? stripAttachments(last.text).replace(/\s+/g, ' ').slice(0, PREVIEW_LENGTH) : '',
      unread: latest ? chats.unread(latest) : false,
    };
  };
  const chatsMessage = (): ServerMessage => ({ type: 'chats', chats: chats.listChats().map(chatView) });

  const toolsOf = (message: StoredMessage): ChatMessageView['tools'] => {
    if (message.role !== 'assistant' || !Array.isArray(message.content)) return [];
    const calls = (message.content as Array<{ type?: string; toolName?: unknown; input?: unknown }>).filter(
      (part) => part?.type === 'tool-call',
    );
    return calls.map((call) => {
      const name = String(call.toolName);
      let summary = '';
      try {
        const tool = core.deps.tools.get(name);
        const parsed = tool?.inputSchema.safeParse(call.input);
        summary = tool && parsed?.success ? tool.summarize(parsed.data) : JSON.stringify(call.input ?? {});
      } catch {
        summary = '';
      }
      return { name, summary: summary.slice(0, 200) };
    });
  };

  /** `toolRows` are the page's `tool` rows (a timeline leaves them out): they give each command its result. */
  const messageViews = (rows: StoredMessage[], toolRows: StoredMessage[] = []): ChatMessageView[] => {
    // The user's files, and the files agents sent (under the message whose tool sent them).
    const files = core.attachments.forMessages(rows.filter((row) => row.role !== 'tool').map((row) => row.id));
    const quoted = new Map<number, { id: number; role: MessageRole; agent: string; text: string }>();
    for (const row of rows) {
      if (row.replyTo === undefined || quoted.has(row.replyTo)) continue;
      const original = messages.get(row.replyTo);
      if (original) {
        quoted.set(row.replyTo, {
          id: original.id,
          role: original.role,
          agent: original.agent,
          text: stripAttachments(original.text).replace(/\s+/g, ' ').slice(0, 160),
        });
      }
    }
    const views: ChatMessageView[] = [];
    const approvals = core.approvals.byMessages(rows.map((row) => row.id));
    for (const row of rows) {
      const tools = toolsOf(row);
      const text = row.role === 'user' ? stripAttachments(row.text) : row.text;
      const attachments = (files.get(row.id) ?? []).map(toAttachmentView);
      const replyTo = row.replyTo !== undefined ? (quoted.get(row.replyTo) ?? null) : null;
      const forwardedFrom = row.forwardFrom ? { from: row.forwardFrom, chat: row.forwardChat ?? '' } : null;
      if (!text && tools.length === 0 && attachments.length === 0 && !row.cards) continue;
      const approval = approvals.get(row.id) ?? null;
      views.push({ id: row.id, role: row.role, agent: row.agent, text, speech: row.speech, createdAt: row.createdAt, attachments, tools, replyTo, forwardedFrom, approval, pinned: row.pinnedAt !== undefined, reactions: row.reactions ?? [], ...(row.cards ? { cards: row.cards } : {}) });
    }
    // Each command keeps its id and input, and its ok / output when the matching tool row is on the page.
    return withToolDetail(views, rows, toolRows);
  };

  const pinsOf = (chat: Chat): PinView[] => {
    const sessions = chats.sessions(chat.id, 200);
    const byThread = new Map(sessions.map((session) => [session.thread, session.id]));
    return messages.pinned([...byThread.keys()]).map((row) => ({
      id: row.id,
      sessionId: byThread.get(row.thread) ?? 0,
      role: row.role,
      agent: row.agent,
      text: (row.role === 'user' ? stripAttachments(row.text) : row.text).replace(/\s+/g, ' ').slice(0, 160),
      createdAt: row.createdAt,
    }));
  };

  const historyMessage = (chatId: number, sessionId?: number, beforeId?: number, afterId?: number): ServerMessage => {
    const chat = chats.getChat(chatId);
    if (!chat) throw new Error(`Chat #${chatId} does not exist.`);
    // The main room leads the list, the rest newest first; `defaultSessionId` names it, so a
    // client can tell a newer side room from the session a plain chat-send lands in.
    const { main, sessions } = orderedSessions(chat.id);
    const session = sessionId === undefined ? (main ?? sessions[0]) : sessions.find((entry) => entry.id === sessionId);
    if (sessionId !== undefined && !session) throw new Error(`Session #${sessionId} does not exist.`);
    const pageSize = afterId !== undefined ? NEWER_PAGE : beforeId === undefined ? FIRST_PAGE : OLDER_PAGE;
    const rows = !session
      ? []
      : afterId !== undefined
        ? messages.timelineAfter(session.thread, afterId, pageSize + 1)
        : messages.timeline(session.thread, beforeId, pageSize + 1);
    // Older pages count from the end; a catch-up page counts from its start.
    const hasMore = rows.length > pageSize;
    const page = !hasMore ? rows : afterId !== undefined ? rows.slice(0, pageSize) : rows.slice(1);
    // Tool results are not part of a page: read only the ones inside it (the same bound the page used).
    const toolRows = page.length > 0
      ? messages.toolResults(page[0]!.thread, page[0]!.id, beforeId ?? (hasMore && afterId !== undefined ? rows[pageSize]!.id : undefined))
      : [];
    // Opening (not just fetching older pages) means the user is reading this session now.
    if (beforeId === undefined && session) {
      chats.markRead(session.id);
      // Every device should drop the "new" badge, not only the one that opened the chat.
      broadcast(chatsMessage());
    }
    // A turn still streaming into this very session: include it so the client can rebuild it.
    const live = beforeId === undefined ? context.liveView?.(chatId) : undefined;
    const liveHere = live && (!session || live.sessionId === session.id) ? live : null;
    return {
      type: 'chat-history',
      chat: chatView(chat),
      session: session ? sessionView(session) : null,
      sessions: sessions.map(sessionView),
      ...(main ? { defaultSessionId: main.id } : {}),
      messages: messageViews(page, toolRows),
      hasMore,
      beforeId,
      ...(afterId !== undefined ? { afterId } : {}),
      pins: pinsOf(chat),
      live: liveHere,
    };
  };

  /** A Code session's page, with the result of each command (its tool rows are read beside the page). */
  // Each carries its turn's id: the app asks the PC agent what that turn changed.
  const codeViews = (thread: string, rows: StoredMessage[], beforeId?: number): ChatMessageView[] => {
    const turns = new Map(rows.map((row) => [row.id, row.traceId]));
    return messageViews(rows, rows.length > 0 ? messages.toolResults(thread, rows[0]!.id, beforeId) : []).map((view) => {
      const traceId = turns.get(view.id);
      return traceId ? { ...view, traceId } : view;
    });
  };

  const checkMembers = (names: string[]): string[] => {
    const known = core.agents.names();
    const members = [...new Set(names.map(String))];
    for (const name of members) if (!known.includes(name)) throw new Error(`Agent "${name}" does not exist.`);
    return members;
  };

  const runTurn = async (
    chatId: number,
    turn: TurnPayload,
    signal: AbortSignal,
    /** Runs once the user's message is stored (or the turn ends without storing it). */
    afterStored?: () => void,
    /** Told the id the user's message was stored under. */
    storedAs?: (messageId: number) => void,
  ) => {
    let sessionId = 0;
    let userMessageId = 0;
    let stored = false;
    let failure: string | undefined;
    const markStored = () => {
      if (stored) return;
      stored = true;
      afterStored?.();
    };
    try {
      for await (const item of core.engine.runTurn({ chatId, ...turn, signal })) {
        if (item.type === 'session') {
          sessionId = item.session.id;
          // Sending a message is reading the session up to now: only replies after it are new.
          chats.markRead(sessionId);
          const current = chats.getSession(sessionId) ?? item.session;
          broadcastSession(chatId, current, item.started);
        } else if (item.type === 'user-message') {
          broadcast({
            type: 'chat-message',
            chatId,
            sessionId,
            message: {
              id: item.id,
              role: 'user',
              agent: '',
              text: item.text,
              createdAt: item.createdAt,
              attachments: item.attachments.map(toAttachmentView),
              tools: [],
              replyTo: item.replyTo ?? null,
              forwardedFrom: item.forwardedFrom ?? null,
              ...(item.clientId ? { clientId: item.clientId } : {}),
            },
          });
          userMessageId = item.id;
          storedAs?.(item.id);
          markStored();
        } else if (item.type === 'transcribing') {
          broadcast({ type: 'chat-transcribing', chatId, on: item.on });
        } else if (item.type === 'viewing') {
          broadcast({ type: 'chat-viewing', chatId, on: item.on });
        } else {
          broadcast({ type: 'chat-event', chatId, sessionId, agent: item.agent, event: item.event });
          context.liveEvent?.(chatId, sessionId, item.agent, item.event);
          context.resolved(item.event);
          if (turn.channel !== undefined) {
            const asked = permissionIn(item.event);
            if (asked) context.channelWaiting?.(turn.channel, asked);
            if (item.event.type === 'run-finish' && item.event.reason === 'error') failure = item.event.error ?? 'error';
            if (item.event.type === 'run-finish' && item.event.reason === 'aborted') failure = 'ถูกหยุดในแอป Mimi';
          }
          if (item.event.type === 'run-finish' && item.event.reason !== 'aborted' && item.event.text) {
            context.agentSpoke?.(chatId, item.agent, item.event.text);
          }
        }
      }
    } catch (error) {
      const classified = classifyError(error);
      failure = classified.message;
      broadcast({ type: 'error', message: classified.message, code: classified.code, chatId, ...(turn.clientId ? { clientId: turn.clientId } : {}) });
    }
    broadcast({ type: 'chat-transcribing', chatId, on: false });
    markStored();
    // The session may have been given its title during the turn.
    const session = chats.getSession(sessionId);
    // What the turn stored, with ids: a client replaces its streamed bubbles without reopening the chat.
    if (session && userMessageId > 0) {
      const replies = messages.timelineAfter(session.thread, userMessageId, NEWER_PAGE).filter((row) => row.role === 'assistant');
      // With the turn's tool results, or its finished tool rows would still look running until the chat is reopened.
      broadcast({ type: 'chat-turn-messages', chatId, sessionId, afterId: userMessageId, messages: messageViews(replies, messages.toolResults(session.thread, userMessageId)) });
    }
    if (turn.channel !== undefined) {
      const said = session && userMessageId > 0 ? messageViews(messages.timelineAfter(session.thread, userMessageId, NEWER_PAGE).filter((row) => row.role === 'assistant')) : [];
      const names = (agent: string) => (core.agents.names().includes(agent) ? core.agents.get(agent).displayName || agent : agent);
      context.channelFinished?.(turn.channel, said.map((message) => ({ agent: names(message.agent), text: message.text })), failure);
    }
    if (session) broadcastSession(chatId, session, false);
    broadcast(chatsMessage());
  };

  /** The tool a permission question is about, also from inside a sub-agent's activity. */
  const permissionIn = (event: AgentEvent): string | undefined =>
    event.type === 'permission-request' ? event.request.tool : event.type === 'agent-activity' ? permissionIn(event.event) : undefined;

  const search = (query: string): SearchHit[] => {
    const text = query.trim();
    if (!text) return [];
    const sessions = new Map(chats.allSessions().map((session) => [session.thread, session]));
    const titles = new Map(chats.listChats().map((chat) => [chat.id, chat]));
    const firstTerm = text.split(/\s+/)[0]!;
    const hits: SearchHit[] = [];
    for (const message of messages.search([...sessions.keys()], text, 80)) {
      const session = sessions.get(message.thread);
      const chat = session && titles.get(session.chatId);
      if (!session || !chat || message.role === 'tool' || !message.text) continue;
      hits.push({
        messageId: message.id,
        chatId: chat.id,
        sessionId: session.id,
        chatTitle: chat.title,
        sessionTitle: session.title,
        role: message.role,
        agent: message.role === 'user' ? '' : message.agent,
        // What a file said is part of the message; show it under the file's name.
        snippet: snippet(
          message.text.replace(/<attachment [^>]*name="([^"]*)">/g, '[$1] ').replaceAll('</attachment>', ''),
          firstTerm,
        ),
        createdAt: message.createdAt,
      });
      if (hits.length >= 40) break;
    }
    return hits;
  };

  const skillViews = (): SkillView[] =>
    core.skills().map((skill) => ({
      name: skill.name,
      description: skill.description,
      model: skill.model ?? '',
      tools: skill.tools,
      /** Files bundled with the skill (`references/forms.md`), for the hub and exports. */
      files: skill.files ?? [],
      body: readSkillBody(skill),
      ...(skill.builtin ? { builtin: true } : {}),
      ...skillDetails(skill),
    }));
  const skillDetails = (skill: Skill): Partial<SkillView> => {
    const version = skillVersion(skill);
    const revision = skill.remote ? undefined : latestRevision(config.skillsDir, skill.name);
    return {
      ...(skillExamples(skill).length > 0 ? { examples: skillExamples(skill) } : {}),
      ...(version ? { version } : {}),
      ...(revision ? { revision } : {}),
      ...(skill.remote ? { mcpServer: skill.remote.server } : {}),
      ...(builtinHasUpdate(config.skillsDir, skill) ? { builtinUpdate: true } : {}),
    };
  };
  const mcpSkillViews = () => core.mcpSkills.views(new Set(core.localSkills().map((skill) => skill.name)));
  const mcpSkillsMessage = (): ServerMessage => ({ type: 'mcp-skills', skills: mcpSkillViews() });

  /** The kept revisions of a skill with the instructions each one had, newest first. */
  const historyMessageOfSkill = (name: string): ServerMessage => ({
    type: 'skill-history',
    name,
    revisions: skillRevisions(config.skillsDir, name).map((revision) => {
      const source = revisionFiles(config.skillsDir, name, revision.number).find(([file]) => file === 'SKILL.md')?.[1].toString('utf8') ?? '';
      return {
        number: revision.number,
        at: revision.at,
        files: revision.files,
        current: revision.current,
        body: source.replace(/^﻿?---\r?\n[\s\S]*?\r?\n---[ \t]*(?:\r?\n|$)/, '').trim(),
      };
    }),
  });

  const skillName = (value: unknown): string => {
    const name = String(value ?? '');
    if (!SKILL_NAME.test(name)) throw new Error(`"${name}" is not a skill name.`);
    return name;
  };

  /** Takes an MCP skill away: from the approvals, and from the agents unless a skill of the user's own has the name. */
  const revokeMcpSkill = (server: string, uri: string) => {
    const approval = core.mcpSkills.views(new Set()).find((view) => view.server === server && view.uri === uri);
    if (!core.mcpSkills.revoke(server, uri)) throw new Error('That skill was not approved.');
    const name = approval?.name;
    if (name && !core.localSkills().some((skill) => skill.name === name)) updateAgentSkills((skills) => skills.filter((skill) => skill !== name));
  };

  /** "Try this skill": gives it to the agent when needed and says what to put in the message box. */
  const trySkill = (rawName: string, rawAgent: string, rawExample: unknown, reply: Reply) => {
    const skill = core.skills().find((entry) => entry.name === String(rawName));
    if (!skill) throw new Error(`Unknown skill "${String(rawName)}".`);
    const agentName = String(rawAgent);
    if (!core.agents.names().includes(agentName)) throw new Error(`Unknown agent "${agentName}".`);
    const agent = core.agents.get(agentName);
    if (skill.remote?.untrusted) {
      const shell = agent.tools.flatMap((name) => core.tools.mcp?.expand(name) ?? [name]).find((name) => core.tools.get(name)?.risk === 'shell');
      if (shell || agent.overseerPowers === true || agent.name === 'overseer') {
        throw new Error(`"${skill.name}" comes from an MCP server (third-party content), and "${agentName}" has a shell. Try it with an agent that has no shell.`);
      }
    }
    const added = !agent.skills.includes(skill.name);
    if (added) {
      if (agent.name === 'overseer') throw new Error('Give the skill to the Overseer on its own page first, or try it with another agent.');
      saveAgent(config.agentsDir, { ...agent, skills: [...agent.skills, skill.name] });
    }
    const chat = chats.directChat(agentName);
    const example = (typeof rawExample === 'string' ? rawExample : (skillExamples(skill)[0] ?? '')).trim().slice(0, 2000);
    if (added) context.agentsChanged();
    broadcast(chatsMessage());
    reply({ type: 'skill-try', name: skill.name, agent: agentName, chatId: chat.id, text: example ? `/${skill.name} ${example}` : `/${skill.name} `, added });
  };
  const skillsMessage = (saved?: string): ServerMessage => ({ type: 'skills', skills: skillViews(), saved });

  /** Rewrites every agent file whose skill list changes under `change`. */
  const updateAgentSkills = (change: (skills: string[]) => string[]) => {
    for (const name of core.agents.names()) {
      const agent = core.agents.get(name);
      const next = change(agent.skills);
      if (next.join('\n') !== agent.skills.join('\n')) saveAgent(config.agentsDir, { ...agent, skills: next });
    }
  };

  /** The header with the hub's examples in it; left as written when they did not change. */
  const withExamples = (extra: Record<string, unknown> | undefined, examples: unknown): Record<string, unknown> | undefined => {
    if (!Array.isArray(examples)) return extra;
    const next = skillExamples({ extra: { examples } });
    if (JSON.stringify(next) === JSON.stringify(skillExamples({ extra }))) return extra;
    const { examples: _old, ...rest } = extra ?? {};
    const metadata = rest.metadata as Record<string, unknown> | undefined;
    if (metadata && typeof metadata === 'object' && 'examples' in metadata) {
      const { examples: _nested, ...kept } = metadata;
      rest.metadata = kept;
    }
    const out = { ...rest, ...(next.length > 0 ? { examples: next } : {}) };
    return Object.keys(out).length > 0 ? out : undefined;
  };

  const saveSkillView = (view: SkillView, renameFrom?: string): string => {
    const name = String(view.name ?? '').trim().toLowerCase();
    const model = String(view.model ?? '').trim();
    if (model) core.registry.info(context.modelRef(model));
    const tools = (view.tools ?? []).map(String);
    core.deps.tools.select(tools); // unknown tools, or untrusted content next to a shell
    if (renameFrom !== name && core.skills().some((skill) => skill.name === name)) {
      throw new Error(`A skill named "${name}" already exists.`);
    }
    // Keys the hub does not edit (Claude's `metadata`, `license`…) stay on an edit or a rename.
    const existing = core.skills().find((skill) => skill.name === (renameFrom ?? name));
    if (existing?.remote) throw new Error(`"${existing.name}" comes from MCP server "${existing.remote.server}" and cannot be edited here.`);
    const extra = withExamples(existing?.extra, view.examples);
    saveSkill(
      config.skillsDir,
      {
        name,
        description: String(view.description ?? ''),
        model: model || undefined,
        tools,
        body: String(view.body ?? ''),
        ...(extra ? { extra } : {}),
      },
      // A rename is a move: the skill's bundled files follow the new name.
      renameFrom,
    );
    if (renameFrom && renameFrom !== name) {
      updateAgentSkills((skills) => skills.map((skill) => (skill === renameFrom ? name : skill)));
    }
    return name;
  };

  const presetViews = (): PresetView[] =>
    Object.entries(appSettings.presets)
      .sort(([a], [b]) => a.localeCompare(b))
      .map(([name, preset]) => ({ name, ...preset }));

  const savePreset = (view: PresetView) => {
    const name = String(view.name ?? '').trim().toLowerCase();
    if (!PRESET_NAME.test(name)) throw new Error('Preset name: lowercase letters, digits, "-" or "_", e.g. "creative".');
    const model = String(view.model ?? '').trim();
    if (!model.includes('/')) throw new Error('A preset points at a model of a connected provider.');
    core.registry.info(parseModelRef(model));
    const number = (value: unknown, min: number, max: number, label: string, whole = false) => {
      if (value === undefined || value === null || value === '') return undefined;
      const parsed = Number(value);
      if (!Number.isFinite(parsed) || parsed < min || parsed > max || (whole && !Number.isInteger(parsed))) {
        throw new Error(`${label} must be ${whole ? 'a whole number ' : ''}between ${min} and ${max}.`);
      }
      return parsed;
    };
    appSettings.setPreset(name, {
      model,
      temperature: number(view.temperature, 0, 2, 'Temperature'),
      topP: number(view.topP, 0, 1, 'Top P'),
      topK: number(view.topK, 1, 1000, 'Top K', true),
      maxOutputTokens: number(view.maxOutputTokens, 1, 1_000_000, 'Max tokens', true),
      minTokens: number(view.minTokens, 0, 1_000_000, 'Min tokens', true),
      presencePenalty: number(view.presencePenalty, -2, 2, 'Presence penalty'),
      frequencyPenalty: number(view.frequencyPenalty, -2, 2, 'Frequency penalty'),
      repetitionPenalty: number(view.repetitionPenalty, 0, 10, 'Repetition penalty'),
      reasoning: reasoningOf(view.reasoning),
    });
  };

  /** An effort the AI SDK knows, or nothing (the provider's default). */
  const reasoningOf = (value: unknown): ReasoningEffort | undefined => {
    if (value === undefined || value === null || value === '' || value === 'provider-default') return undefined;
    if (!(REASONING_EFFORTS as readonly string[]).includes(String(value))) {
      throw new Error(`Reasoning effort must be one of: ${REASONING_EFFORTS.join(', ')}.`);
    }
    return value as ReasoningEffort;
  };

  const removePreset = (rawName: string) => {
    const name = String(rawName);
    const users = [
      ...core.agents
        .names()
        .filter((agent) => Object.values(core.agents.get(agent).models).includes(name))
        .map((agent) => `agent ${agent}`),
      ...core
        .skills()
        .filter((skill) => skill.model === name)
        .map((skill) => `skill ${skill.name}`),
    ];
    if (users.length > 0) throw new Error(`Preset "${name}" is still used by: ${users.join(', ')}.`);
    appSettings.removePreset(name);
  };

  /** Handles one client message. Returns false when the message is not part of this API. */
  const handle = (message: ClientMessage, reply: Reply): boolean => {
    switch (message.type) {
      case 'chats-list':
        reply(chatsMessage());
        return true;
      case 'chat-create': {
        const members = checkMembers(message.agents ?? []);
        const chat =
          message.kind === 'group'
            ? chats.createChat({ kind: 'group', agents: members, title: message.title })
            : chats.directChat(members[0] ?? '');
        broadcast(chatsMessage());
        reply(historyMessage(chat.id));
        return true;
      }
      case 'chat-update': {
        const change = {
          title: typeof message.title === 'string' ? message.title : undefined,
          agents: message.agents ? checkMembers(message.agents) : undefined,
        };
        chats.updateChat(Number(message.chatId), change);
        broadcast(chatsMessage());
        return true;
      }
      case 'chat-delete':
        context.dropQueue(Number(message.chatId));
        chats.deleteChat(Number(message.chatId));
        broadcast(chatsMessage());
        return true;
      case 'chat-open': {
        const afterId = message.afterId === undefined ? undefined : Number(message.afterId);
        if (afterId !== undefined && (!Number.isInteger(afterId) || afterId < 0)) throw new Error('afterId must be a message id.');
        reply(historyMessage(Number(message.chatId), message.sessionId, message.beforeId, afterId));
        return true;
      }
      case 'chat-send': {
        const chatId = Number(message.chatId);
        const text = typeof message.text === 'string' ? message.text.trim() : '';
        const attachments = (message.attachments ?? []).map(String);
        if (attachments.length > MAX_CHAT_ATTACHMENTS) throw new Error(`A message may carry at most ${MAX_CHAT_ATTACHMENTS} files.`);
        if (!text && attachments.length === 0) return true;
        if (!chats.getChat(chatId)) throw new Error(`Chat #${chatId} does not exist.`);
        const replyTo = message.replyTo === undefined ? undefined : Number(message.replyTo);
        const clientId = typeof message.clientId === 'string' && CLIENT_ID.test(message.clientId) ? message.clientId : undefined;
        const forward = message.forward ? { from: String(message.forward.from), chat: String(message.forward.chat) } : undefined;
        // A forward never carries a sessionId: it lands in the chat's current main room.
        const sessionId = !forward && message.sessionId !== undefined ? Number(message.sessionId) : undefined;
        const target = sessionId === undefined ? undefined : chats.getSession(sessionId);
        if (sessionId !== undefined && (!Number.isInteger(sessionId) || !target)) {
          throw new Error(`Session #${message.sessionId} does not exist.`);
        }
        if (target && target.chatId !== chatId) {
          throw new Error(`Session #${message.sessionId} does not belong to chat #${chatId}.`);
        }
        if (clientId) {
          // A phone on a bad network sends again when it is not sure the first one arrived. The same
          // clientId is the same message: say it arrived and show the stored chat instead of storing it twice.
          const now = Date.now();
          for (const [known, entry] of seenSends) if (entry.until < now) seenSends.delete(known);
          const known = seenSends.get(clientId);
          if (known?.cancelled) {
            // A cancel-send overtook this frame on a slow link: the user already gave up on it.
            reply({ type: 'chat-cancelled', chatId, clientId, state: 'dropped' });
            return true;
          }
          if (known || context.isQueued(clientId)) {
            reply({ type: 'chat-ack', chatId, clientId, duplicate: true });
            // The room it was sent to, so the client is not pulled back to the main room.
            reply(historyMessage(chatId, sessionId));
            return true;
          }
          seenSends.set(clientId, { until: now + SEEN_SEND_TTL_MS });
          reply({ type: 'chat-ack', chatId, clientId });
        }
        // "Stop that answer and take this one": done here, after this message is in the queue, so the
        // next waiting message cannot start between the two (as it could with a separate cancel-send).
        const stops = typeof message.stops === 'string' && CLIENT_ID.test(message.stops) && message.stops !== clientId ? message.stops : undefined;
        const stopReplaced = () => {
          if (stops) reply({ type: 'chat-cancelled', chatId, clientId: stops, state: context.stopTurn?.(chatId, stops) ? 'aborted' : 'unknown' });
        };
        // A workflow with a chat trigger may take the message; then the agent stays quiet.
        // Chat triggers never take a message sent into a side room.
        const triggered = !forward && target?.side !== true ? core.chatTriggers(chatId, text, attachments) : null;
        if (triggered?.consumed) {
          const posted = core.postUserMessage(chatId, text, attachments, sessionId);
          const sent = attachments.map((id) => core.attachments.get(id)).filter((file) => file !== undefined);
          const session = chats.getSession(posted.sessionId);
          if (session) {
            chats.markRead(posted.sessionId);
            broadcastSession(chatId, session, false);
          }
          broadcast({
            type: 'chat-message',
            chatId,
            sessionId: posted.sessionId,
            message: { id: posted.id, role: 'user', agent: '', text, createdAt: posted.createdAt, attachments: sent.map(toAttachmentView), tools: [], replyTo: null, forwardedFrom: null, ...(clientId ? { clientId } : {}) },
          });
          broadcast(chatsMessage());
          triggered.run();
          stopReplaced();
          return true;
        }
        // Workflows that let the agent answer too start after the message is stored, so their replies come after it.
        context.submitTurn(chatId, { text, attachments, ...(replyTo === undefined ? {} : { replyTo }), ...(clientId ? { clientId } : {}), ...(forward ? { forward } : {}), ...(message.canAsk === true ? { canAsk: true } : {}), ...(sessionId === undefined ? {} : { sessionId }), ...(message.canSide === true ? { canSide: true } : {}), ...(message.first === true ? { first: true } : {}) });
        stopReplaced();
        return true;
      }
      case 'cancel-send': {
        // The user gave up on a message that may still be on its way, waiting in the queue, or
        // already running. The tombstone makes a chat-send that arrives later (the link can
        // reorder) a no-op instead of a new turn.
        const chatId = Number(message.chatId);
        // Not a plausible message id (the same rule chat-send applies): skip it
        // silently instead of keeping an arbitrary-length tombstone for 15 minutes.
        const clientId = typeof message.clientId === 'string' && CLIENT_ID.test(message.clientId) ? message.clientId : '';
        if (!clientId) return true;
        const now = Date.now();
        for (const [known, entry] of seenSends) if (entry.until < now) seenSends.delete(known);
        const known = seenSends.get(clientId);
        const found = context.cancelTurn?.(chatId, clientId) ?? 'unknown';
        // The core never saw this message, so it is still on its way: the tombstone is what
        // makes it a no-op, and as far as the user is concerned it was dropped.
        const state = found === 'unknown' && !known ? 'dropped' : found;
        seenSends.set(clientId, { until: now + SEEN_SEND_TTL_MS, cancelled: true });
        reply({ type: 'chat-cancelled', chatId, clientId, state });
        return true;
      }
      case 'session-new': {
        const chat = chats.getChat(Number(message.chatId));
        if (!chat) throw new Error(`Chat #${message.chatId} does not exist.`);
        const session = chats.newSession(chat.id, false);
        broadcastSession(chat.id, session, true);
        reply(historyMessage(chat.id, session.id));
        return true;
      }
      case 'session-finish': {
        // Finishing waits for the chat to go idle and summarises (WP-B), so it answers later;
        // a failure (nothing new to report, a failed summary) goes back as an `error` frame.
        answerLater(reply, async () => {
          await core.sideSessions.finish(Number(message.sessionId));
        }, message.type);
        return true;
      }
      case 'session-update': {
        const sessionId = Number(message.sessionId);
        const session = chats.getSession(sessionId);
        if (!session) throw new Error(`Session #${sessionId} does not exist.`);
        if (message.fork) {
          const fork = core.forkSession(sessionId, message.messageId === undefined ? undefined : Number(message.messageId));
          broadcast(chatsMessage());
          broadcastSession(fork.chatId, fork, true);
          reply(historyMessage(fork.chatId, fork.id));
          return true;
        }
        if (typeof message.title === 'string') chats.describe(sessionId, { title: message.title.trim().slice(0, 120) });
        if (message.unread === true) chats.markUnread(sessionId);
        chats.organize(sessionId, {
          ...(typeof message.pinned === 'boolean' ? { pinned: message.pinned } : {}),
          ...(typeof message.archived === 'boolean' ? { archived: message.archived } : {}),
          ...(typeof message.isChapter === 'boolean' ? { isChapter: message.isChapter } : {}),
          // A side room always stays nested under its main room: its parent cannot move.
          ...(message.parentId !== undefined && !session.side ? { parentId: message.parentId === null ? null : Number(message.parentId) } : {}),
        });
        const updated = chats.getSession(sessionId)!;
        broadcast(chatsMessage());
        broadcastSession(updated.chatId, updated, false);
        return true;
      }
      case 'code-sessions-list':
        reply(codeSessionsMessage());
        return true;
      case 'code-jobs-list':
        reply(codeJobsMessage());
        return true;
      case 'code-job-stop':
        core.codeJobs.stop(String(message.id));
        return true;
      case 'code-job-resume': {
        const amount = (value: unknown) => (typeof value === 'number' && Number.isFinite(value) && value > 0 ? value : 0);
        core.codeJobs.resume(String(message.id), { tokens: Math.floor(amount(message.addTokens)), usd: amount(message.addUsd) });
        return true;
      }
      case 'code-session-create': {
        checkCodeModel(message.model);
        checkBypass(message.mode, false, message.confirm);
        const parentId = message.parentId === undefined || message.parentId === null ? null : Number(message.parentId);
        // The folder is on the computer the code tools run on, which may not be this one: asked there.
        answerLater(reply, async () => {
          const folder = await core.workFolders.existing(String(message.folder ?? ''));
          const extraFolders = await checkedFolders(message.extraFolders, folder);
          const created = core.codeSessions.create({
            folder,
            extraFolders,
            ...(typeof message.title === 'string' ? { title: message.title.slice(0, 120) } : {}),
            ...(typeof message.mode === 'string' ? { mode: message.mode } : {}),
            ...(typeof message.model === 'string' ? { model: message.model } : {}),
            ...(typeof message.effort === 'string' ? { effort: message.effort } : {}),
            parentId,
          });
          broadcast(codeSessionsMessage());
          reply({ type: 'code-session', session: codeView(created) });
        }, message.type);
        return true;
      }
      case 'code-session-fork': {
        const source = core.codeSessions.get(Number(message.id));
        if (!source) throw new Error(`Code session ${message.id} does not exist.`);
        // A copy of the conversation as it stands, nested under the original. Bypass is not inherited: it needs the user's own yes.
        const fork = core.codeSessions.create({
          folder: source.folder,
          extraFolders: source.extraFolders,
          title: source.title ? `${source.title} (fork)`.slice(0, 120) : '',
          mode: source.mode === 'bypass' ? 'build' : source.mode,
          model: source.model,
          effort: source.effort,
          parentId: source.id,
        });
        // A turn that is still running is half a conversation (tool calls without results): the copy ends before it.
        const runningFrom = codeRuns.has(source.id) ? codeTurnStarts.get(source.id) : undefined;
        for (const row of messages.full(source.thread)) {
          if (runningFrom !== undefined && row.id >= runningFrom) break;
          messages.append({ thread: fork.thread, traceId: row.traceId, agent: row.agent, role: row.role, content: row.content, text: row.text, speech: row.speech, context: row.context });
        }
        broadcast(codeSessionsMessage());
        reply({ type: 'code-session', session: codeView(core.codeSessions.get(fork.id)!) });
        const words = typeof message.text === 'string' ? message.text.trim() : '';
        if (words) startCode(fork.id, words, sendOptions(message));
        return true;
      }
      case 'code-session-update': {
        const id = Number(message.id);
        checkCodeModel(message.model);
        const before = core.codeSessions.get(id);
        checkBypass(message.mode, before?.mode === 'bypass', message.confirm);
        core.codeSessions.update(id, {
          ...(typeof message.title === 'string' ? { title: message.title.slice(0, 120) } : {}),
          ...(typeof message.mode === 'string' ? { mode: message.mode } : {}),
          ...(typeof message.model === 'string' ? { model: message.model } : {}),
          ...(typeof message.effort === 'string' ? { effort: message.effort } : {}),
        });
        core.codeSessions.organize(id, {
          ...(typeof message.pinned === 'boolean' ? { pinned: message.pinned } : {}),
          ...(typeof message.archived === 'boolean' ? { archived: message.archived } : {}),
          ...(message.parentId !== undefined ? { parentId: message.parentId === null ? null : Number(message.parentId) } : {}),
          ...(typeof message.section === 'string' ? { section: message.section } : {}),
        });
        if (message.read === true) core.codeSessions.markRead(id);
        if (message.unread === true) core.codeSessions.markUnread(id);
        if (before && typeof message.mode === 'string' && message.mode !== before.mode) {
          core.codeSessions.addEvent(id, 'mode', `${before.mode} → ${message.mode}`);
          const now = core.codeSessions.get(id);
          if (now) broadcast(codeActivityMessage(now));
        }
        broadcast(codeSessionsMessage());
        // The folders are asked about on the computer the code tools run on, so they land a moment later.
        if (Array.isArray(message.extraFolders)) {
          answerLater(reply, async () => {
            const session = core.codeSessions.get(id);
            if (!session) return;
            core.codeSessions.update(id, { extraFolders: await checkedFolders(message.extraFolders, session.folder) });
            broadcast(codeSessionsMessage());
          }, message.type);
        }
        return true;
      }
      case 'code-session-delete': {
        const id = Number(message.id);
        codeRuns.get(id)?.abort();
        if (!core.codeSessions.delete(id)) throw new Error(`Code session ${message.id} does not exist.`);
        broadcast(codeSessionsMessage());
        return true;
      }
      case 'code-open': {
        const session = core.codeSessions.get(Number(message.id));
        if (!session) throw new Error(`Code session ${message.id} does not exist.`);
        const beforeId = message.beforeId === undefined ? undefined : Number(message.beforeId);
        if (beforeId !== undefined && (!Number.isInteger(beforeId) || beforeId < 0)) throw new Error('beforeId must be a message id.');
        const pageSize = beforeId === undefined ? FIRST_PAGE : OLDER_PAGE;
        const rows = messages.timeline(session.thread, beforeId, pageSize + 1);
        const hasMore = rows.length > pageSize;
        // Opening (not fetching older pages) is reading it, on every device.
        if (beforeId === undefined) {
          core.codeSessions.markRead(session.id);
          broadcast(codeSessionsMessage());
        }
        reply({ type: 'code-history', id: session.id, session: codeView(core.codeSessions.get(session.id)!), messages: codeViews(session.thread, hasMore ? rows.slice(1) : rows, beforeId), hasMore, ...(beforeId !== undefined ? { beforeId } : {
          pendingPermissions: (context.pendingPermissions?.() ?? []).filter((request) => codeRequests.get(request.id) === session.id).map((request) => ({ ...request, codeId: session.id })),
          pendingQuestions: core.userQuestions.pending().filter((request) => request.thread === session.thread).map((request) => ({ ...request, codeId: session.id })),
        }) });
        if (beforeId === undefined) reply(codeQueueMessage(session.id));
        return true;
      }
      case 'code-plans': {
        const session = core.codeSessions.get(Number(message.id));
        if (!session) throw new Error(`Code session ${message.id} does not exist.`);
        reply(codePlansMessage(session));
        return true;
      }
      case 'code-plan-read': {
        const session = core.codeSessions.get(Number(message.id));
        if (!session) throw new Error(`Code session ${message.id} does not exist.`);
        const file = String(message.file ?? '');
        reply({ type: 'code-plan', id: session.id, file, markdown: core.planFiles.read(session.thread, file) });
        return true;
      }
      case 'code-plan-delete': {
        const session = core.codeSessions.get(Number(message.id));
        if (!session) throw new Error(`Code session ${message.id} does not exist.`);
        core.planFiles.remove(session.thread, String(message.file ?? ''));
        broadcast(codePlansMessage(session));
        return true;
      }
      case 'code-activity': {
        const session = core.codeSessions.get(Number(message.id));
        if (!session) throw new Error(`Code session ${message.id} does not exist.`);
        reply(codeActivityMessage(session));
        return true;
      }
      case 'code-context': {
        const session = core.codeSessions.get(Number(message.id));
        if (!session) throw new Error(`Code session ${message.id} does not exist.`);
        reply({ type: 'code-context', id: session.id, context: rawContext(core.deps, session.thread, buildCodeSessionAgent(session, (name) => core.tools.get(name) !== undefined), core.redact) });
        return true;
      }
      case 'code-tasks': {
        const session = core.codeSessions.get(Number(message.id));
        if (!session) throw new Error(`Code session ${message.id} does not exist.`);
        answerLater(reply, async () => reply(await codeTasksMessage(session)));
        return true;
      }
      case 'code-task-output': {
        const session = core.codeSessions.get(Number(message.id));
        if (!session) throw new Error(`Code session ${message.id} does not exist.`);
        const pid = Number(message.pid);
        answerLater(reply, async () => {
          if (!(await codeTasks(session)).some((task) => task.pid === pid)) throw new Error(`No background command ${pid} in this session's folder.`);
          const out = await core.deps.executor.execute(shellOutputTool, { pid, tail_chars: 20_000 }, taskContext(session));
          reply({ type: 'code-task-output', id: session.id, pid, text: out });
        });
        return true;
      }
      case 'code-task-stop': {
        const session = core.codeSessions.get(Number(message.id));
        if (!session) throw new Error(`Code session ${message.id} does not exist.`);
        const pid = Number(message.pid);
        answerLater(reply, async () => {
          // Only a command of this session's folder: the user's click is the answer to "may it stop", so no question is asked.
          if (!(await codeTasks(session)).some((task) => task.pid === pid)) throw new Error(`No background command ${pid} in this session's folder.`);
          await core.deps.executor.execute(shellStopTool, { pid }, taskContext(session));
          // The process takes a moment to end; the list is read again after that.
          await new Promise((resolve) => setTimeout(resolve, 400));
          reply(await codeTasksMessage(session));
        });
        return true;
      }
      case 'code-abort': {
        const id = Number(message.id);
        if (codeQueue.pause(id) > 0) broadcast(codeQueueMessage(id));
        codeRuns.get(id)?.abort();
        return true;
      }
      case 'code-queue-cancel': {
        const id = Number(message.id);
        if (codeQueue.remove(id, Number(message.queueId)) > 0) broadcast(codeQueueMessage(id));
        return true;
      }
      case 'code-queue-resume': {
        const id = Number(message.id);
        if (codeQueue.resume(id) === 0) return true;
        if (!codeRuns.has(id)) startNextQueued(id);
        else broadcast(codeQueueMessage(id));
        return true;
      }
      case 'code-send': {
        const id = Number(message.id);
        const text = typeof message.text === 'string' ? message.text.trim() : '';
        const session = core.codeSessions.get(id);
        if (!session) throw new Error(`Code session ${message.id} does not exist.`);
        if (!text) return true;
        if (codeRuns.has(id)) {
          if (message.queue !== true) throw new Error('This session is still working. Wait for it to finish, or stop it.');
          codeQueue.add(id, text, sendOptions(message));
          broadcast(codeQueueMessage(id));
          return true;
        }
        startCode(id, text, sendOptions(message));
        return true;
      }
      case 'session-context': {
        const chat = chats.getChat(Number(message.chatId));
        if (!chat) throw new Error(`Chat #${message.chatId} does not exist.`);
        const session = message.sessionId !== undefined ? chats.getSession(Number(message.sessionId)) : chats.defaultSession(chat.id);
        if (!session || session.chatId !== chat.id) return true;
        const known = chat.agents.filter((name) => core.agents.names().includes(name));
        if (known.length === 0) return true;
        const own = core.agents.get(known[0]!);
        // The meter measures against the model that answers here; one that is gone leaves the agent's own.
        const picked = appSettings.ui[`mimi.chat.${chat.id}.model`]?.trim();
        let agent = picked ? { ...own, models: { ...own.models, model: picked } } : own;
        let windowTokens: number;
        try {
          windowTokens = core.compactor.contextWindow(agent);
        } catch {
          agent = own;
          windowTokens = core.compactor.contextWindow(agent);
        }
        const usage = chats.sessionUsage(session.thread);
        const detail =
          message.detail === true
            ? contextDetail(
                {
                  deps: core.deps,
                  skills: core.skills(),
                  mcpServers: core.tools.mcp?.views().map((server) => server.name) ?? [],
                  connectors: core.connections.views().filter((connection) => connection.connected).map((connection) => `${connection.connector}: ${connection.name}`),
                  plugins: core.customNodes.names(),
                },
                session.thread,
                agent,
                usage,
              )
            : undefined;
        reply({
          type: 'session-context',
          chatId: chat.id,
          sessionId: session.id,
          context: {
            usedTokens: usage.lastPromptTokens > 0 ? usage.lastPromptTokens : core.compactor.estimatePromptTokens(session.thread, agent),
            windowTokens,
            cacheHitPct: usage.inputTokens > 0 ? Math.round((usage.cachedTokens / usage.inputTokens) * 100) : null,
            costUsd: usage.costUsd,
            conversationTokens: chats.sessionTokens(session.thread),
            // 0 = no new session by size: a chosen compaction size takes its place.
            maxTokens: appSettings.session.compactAtTokens ? 0 : (appSettings.session.maxTokens ?? core.settings.session.max_tokens),
            ...(detail ? { detail } : {}),
          },
        });
        return true;
      }
      case 'rewind': {
        if (context.busy()) throw new Error('Wait for the running turn to finish, or stop it, before going back.');
        const session = chats.getSession(Number(message.sessionId));
        const target = messages.get(Number(message.messageId));
        if (!session || !target || target.thread !== session.thread || target.role !== 'user') {
          throw new Error('Pick one of your own messages in this session.');
        }
        const state = core.deps.threads.ensureState(session.thread, () => core.memory.renderSnapshot());
        if (target.id <= state.summarizedThrough) {
          throw new Error('That part of the conversation was already summarized. Start a new session instead.');
        }
        messages.hideFrom(session.thread, target.id);
        // Files the agents wrote since that message go back to how they were.
        const files = core.fileSnapshots.restoreSince(session.thread, target.createdAt);
        reply({ type: 'rewound', chatId: session.chatId, sessionId: session.id, text: stripAttachments(target.text), restored: files.restored, skipped: files.skipped });
        broadcast({ type: 'chat-changed', chatId: session.chatId, sessionId: session.id });
        broadcast(chatsMessage());
        return true;
      }
      case 'message-pin':
      case 'message-react': {
        const target = messages.get(Number(message.messageId));
        const session = target && chats.allSessions().find((entry) => entry.thread === target.thread);
        const chat = session && chats.getChat(session.chatId);
        if (!target || !session || !chat || target.role === 'tool') throw new Error('Pick a message of a chat.');
        if (message.type === 'message-pin') messages.setPinned(target.id, Boolean(message.pinned));
        else {
          const emoji = String(message.emoji ?? '').trim();
          if (!emoji || emoji.length > 16) throw new Error('A reaction is one emoji.');
          messages.toggleReaction(target.id, emoji);
        }
        const after = messages.get(target.id);
        broadcast({
          type: 'message-marks',
          chatId: chat.id,
          sessionId: session.id,
          messageId: target.id,
          pinned: after?.pinnedAt !== undefined,
          reactions: after?.reactions ?? [],
          pins: pinsOf(chat),
        });
        return true;
      }
      case 'search':
        reply({ type: 'search-results', query: String(message.query ?? ''), hits: search(String(message.query ?? '')) });
        return true;
      case 'skills-list':
        reply(skillsMessage());
        return true;
      case 'skill-save': {
        const saved = saveSkillView(message.skill, message.renameFrom);
        broadcast(skillsMessage(saved));
        context.agentsChanged();
        return true;
      }
      case 'skill-history':
        reply(historyMessageOfSkill(skillName(message.name)));
        return true;
      case 'skill-restore': {
        const name = skillName(message.name);
        if (core.skills().some((skill) => skill.name === name && skill.remote)) throw new Error(`"${name}" comes from an MCP server and has no revisions here.`);
        restoreRevision(config.skillsDir, name, Number(message.revision));
        broadcast(skillsMessage(name));
        reply(historyMessageOfSkill(name));
        context.agentsChanged();
        return true;
      }
      case 'skill-builtin-update': {
        const name = skillName(message.name);
        const builtin = BUILTIN_SKILLS.find((skill) => skill.name === name);
        const mine = core.localSkills().find((skill) => skill.name === name && !skill.builtin);
        if (!builtin || !mine) throw new Error(`"${name}" is not your copy of a built-in skill.`);
        if (message.keep) setBuiltinBase(config.skillsDir, name, builtinDigest(builtin));
        else {
          // The copy stays as a revision, then the folder goes and the shipped one shows again.
          recordRevision(config.skillsDir, name);
          setBuiltinBase(config.skillsDir, name, undefined);
          fs.rmSync(path.join(config.skillsDir, name), { recursive: true, force: true });
          fs.rmSync(path.join(config.skillsDir, `${name}.md`), { force: true });
        }
        broadcast(skillsMessage(name));
        context.agentsChanged();
        return true;
      }
      case 'skill-try':
        trySkill(message.name, message.agent, message.example, reply);
        return true;
      case 'mcp-skills-list':
        reply(mcpSkillsMessage());
        return true;
      case 'mcp-skill-approve': {
        const approval = core.mcpSkills.approve(String(message.server), String(message.uri), String(message.manifest), new Set(core.localSkills().map((skill) => skill.name)));
        broadcast(mcpSkillsMessage());
        broadcast(skillsMessage(approval.name));
        context.agentsChanged();
        return true;
      }
      case 'mcp-skill-revoke':
        revokeMcpSkill(String(message.server), String(message.uri));
        broadcast(mcpSkillsMessage());
        broadcast(skillsMessage());
        context.agentsChanged();
        return true;
      case 'skill-delete': {
        const name = String(message.name);
        const remote = core.skills().find((skill) => skill.name === name && skill.remote);
        if (remote) {
          const view = mcpSkillViews().find((entry) => entry.name === name && entry.state === 'approved');
          if (!view) throw new Error(`Skill "${name}" could not be found on its MCP server.`);
          revokeMcpSkill(view.server, view.uri);
          broadcast(mcpSkillsMessage());
          broadcast(skillsMessage());
          context.agentsChanged();
          return true;
        }
        const builtin = core.skills().some((skill) => skill.name === name && skill.builtin);
        if (!deleteSkill(config.skillsDir, name) || builtin) throw new Error(`Skill "${name}" is built in and cannot be deleted.`);
        updateAgentSkills((skills) => skills.filter((skill) => skill !== name));
        broadcast(skillsMessage());
        context.agentsChanged();
        return true;
      }
      case 'preset-save':
        savePreset(message.preset);
        context.settingsChanged();
        return true;
      case 'preset-delete':
        removePreset(message.name);
        context.settingsChanged();
        return true;
      case 'status-set': {
        const key = STATUS_KEYS.find((candidate) => candidate === message.key);
        if (!key || !core.agents.names().includes(String(message.agent))) throw new Error('Unknown agent or status key.');
        core.status.set(String(message.agent), key, String(message.value ?? ''));
        return true;
      }
      case 'triggers-list':
        reply({ type: 'triggers', triggers: core.triggers.list().map(toTriggerInfo) });
        return true;
      case 'trigger-cancel':
        core.triggers.cancel(Number(message.id));
        reply({ type: 'triggers', triggers: core.triggers.list().map(toTriggerInfo) });
        return true;
      default:
        return false;
    }
  };

  /** One turn of a coding session, from the message to the stored replies; everything it does is told to every client. */
  const runCode = async (id: number, text: string, clientId: string | undefined, style?: CodeOutputStyle, limits: CodeTurnOptions = {}, typed?: { off: string[]; canAsk?: boolean }): Promise<CodeTurnOutcome> => {
    const session = core.codeSessions.get(id);
    const outcome: CodeTurnOutcome = { reason: 'error', text: '', error: 'The session does not exist.' };
    if (!session) return outcome;
    delete outcome.error;
    const controller = new AbortController();
    codeRuns.set(id, controller);
    broadcast(codeSessionsMessage());
    let userMessageId = 0;
    /** The questions of this turn that wait for an answer, by request id, so the answer can say what it was about. */
    const asked = new Map<string, string>();
    try {
      const turn = runCodeTurn(
        {
          sessions: core.codeSessions,
          messages,
          run: (input) => runAgent(core.deps, input) as ReturnType<CodeTurnDeps['run']>,
          compact: async (thread, agent) => void (await core.compactor.maybeCompact(thread, agent)),
          budgetFor: (traceId) => core.mesh.budgetFor(traceId),
          endTrace: (traceId) => core.mesh.endTrace(traceId),
          hasTool: (name) => core.deps.tools.get(name) !== undefined,
          extensions: () => core.codeExtensions(),
        },
        {
          session,
          text,
          ...(clientId ? { clientId } : {}),
          ...(style ? { style } : {}),
          // Only a message the person sent carries these: what Mimi or a job writes is not the user's word.
          ...(typed ? { off: typed.off, userWords: text, ...(typed.canAsk ? { canAsk: true } : {}) } : {}),
          ...(limits.readOnly ? { readOnly: true } : {}),
          ...(limits.tokenCap === undefined ? {} : { tokenCap: limits.tokenCap }),
          signal: controller.signal,
        },
      );
      for await (const item of turn) {
        if (item.type === 'user-message') {
          userMessageId = item.id;
          codeTurnStarts.set(id, item.id);
          const stored = messages.get(item.id);
          if (stored) broadcast({ type: 'code-message', id, message: { ...messageViews([stored])[0]!, ...(item.clientId ? { clientId: item.clientId } : {}) } });
          // The turn named the session from these words and counted them as read: the list shows it now, not at the end.
          broadcast(codeSessionsMessage());
        } else {
          if (item.event.type === 'run-finish') {
            outcome.reason = item.event.reason;
            outcome.text = item.event.text;
            if (item.event.error) outcome.error = item.event.error;
            if (item.event.errorCode) outcome.errorCode = item.event.errorCode;
          }
          trackRequests(id, item.event);
          broadcast({ type: 'code-event', id, agent: item.agent, event: item.event });
          context.resolved(item.event);
          // A job's money cap is checked as the turn goes, not only between turns.
          if (item.event.type === 'tool-result' && limits.guard?.()) controller.abort();
          // A question opens or an answer closes it: the list shows "waiting" for exactly that long.
          if (item.event.type === 'permission-request') {
            const line = `${item.event.request.tool} · ${item.event.request.summary || item.event.request.tool}`;
            asked.set(item.event.request.id, line);
            core.codeSessions.addEvent(id, 'permission', line, 'asked');
            setImmediate(() => broadcast(codeSessionsMessage()));
            core.code.asking(session.thread, 'app', line);
            core.codeJobs.asking(session.thread, 'app', line);
          } else if (item.event.type === 'permission-decision') {
            const decision = item.event.decision;
            // A code for the client to put in words: asked | allowed-user | allowed-mode | denied | timeout | failed.
            const answer = decision.allow ? (decision.via === 'user' ? 'allowed-user' : 'allowed-mode') : decision.reason;
            core.codeSessions.addEvent(id, 'permission', asked.get(item.event.requestId) ?? item.event.requestId, answer);
            broadcast(codeSessionsMessage());
          }
          // The list shows "waiting" while the agent's own question is open too.
          if (item.event.type === 'question-request') setImmediate(() => broadcast(codeSessionsMessage()));
          // A plan the agent just saved shows in the plan tab at once.
          if (item.event.type === 'tool-result' && item.event.result.name === 'plan_write' && item.event.result.ok) {
            const now = core.codeSessions.get(id);
            if (now) broadcast(codePlansMessage(now));
          }
        }
      }
    } catch (error) {
      const classified = classifyError(error);
      outcome.reason = 'error';
      outcome.error = classified.message;
      outcome.errorCode = classified.code;
      broadcast({ type: 'error', message: classified.message, code: classified.code, codeId: id, ...(clientId ? { clientId } : {}) });
    } finally {
      codeRuns.delete(id);
      codeTurnStarts.delete(id);
      for (const [requestId, owner] of codeRequests) if (owner === id) codeRequests.delete(requestId);
    }
    if (controller.signal.aborted) outcome.reason = 'aborted';
    const current = core.codeSessions.get(id);
    if (current && userMessageId > 0) {
      const replies = messages.timelineAfter(current.thread, userMessageId, NEWER_PAGE).filter((row) => row.role === 'assistant');
      broadcast({ type: 'code-turn-messages', id, afterId: userMessageId, messages: codeViews(current.thread, replies) });
    }
    broadcast(codeSessionsMessage());
    if (current) broadcast(codeActivityMessage(current));
    // The next waiting message goes on only after a turn that ended well; anything else holds the queue.
    if (current && !codeRuns.has(id)) {
      if (outcome.reason === 'stop' || outcome.reason === 'handoff') startNextQueued(id);
      else if (codeQueue.pause(id) > 0) broadcast(codeQueueMessage(id));
    }
    return outcome;
  };

  /** A turn for words the person typed. */
  const startCode = (id: number, text: string, options: CodeSendOptions): void =>
    void runCode(id, text, options.clientId, options.style, {}, { off: options.off, ...(options.canAsk ? { canAsk: true } : {}) });

  const startNextQueued = (id: number): void => {
    const next = codeQueue.claimNext(id);
    if (!next) return;
    broadcast(codeQueueMessage(id));
    startCode(id, next.text, next.options);
  };

  const codeJobsMessage = (): ServerMessage => ({ type: 'code-jobs', jobs: core.codeJobs.list().map((job) => core.jobView(job)) });
  core.codeJobs.watch(() => broadcast(codeJobsMessage()));

  // What the chat tools and the job controller start looks on screen like any other turn.
  core.code.host = {
    send: (id, text, limits) => {
      if (codeRuns.has(id)) return Promise.reject(new Error('This session is still working.'));
      return runCode(id, text, undefined, undefined, limits);
    },
    running: (id) => codeRuns.has(id),
    abort: (id) => codeRuns.get(id)?.abort(),
    waiting: (thread) => context.waitingThreads?.().has(thread) ?? false,
    chatBusy: (chatId) => context.chatBusy?.(chatId) ?? false,
  };
  core.codeJobs.boot();

  /** Runs a row of the queue. Chat-trigger workflows are matched now, so this works after a restart too. */
  const runQueued = (item: QueuedTurn, signal: AbortSignal, storedAs: (messageId: number) => void) => {
    const { text, attachments, forward } = item.payload;
    // Chat triggers never take a message addressed to a side room (matched again here,
    // on the row's own session, so a turn resumed after a restart behaves the same).
    const target = item.payload.sessionId !== undefined ? chats.getSession(item.payload.sessionId) : undefined;
    const skipTriggers = item.payload.sessionId !== undefined && (target === undefined || target.side);
    const triggered = !forward && !skipTriggers ? core.chatTriggers(item.chatId, text, attachments) : null;
    return runTurn(item.chatId, item.payload, signal, triggered && !triggered.consumed ? triggered.run : undefined, storedAs);
  };

  const codeIdOf = (requestId: string): number | undefined => codeRequests.get(requestId);
  return { handle, chatsMessage, chatView, sessionsMessage, presetViews, skillsMessage, mcpSkillsMessage, runQueued, codeSessionsMessage, codeIdOf };
}
