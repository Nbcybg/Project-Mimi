import type { CalendarSyncView } from './calendar.ts';
import type { CardView } from './cards.ts';
import type { AgentEvent, QuestionAnswer, QuestionRequest, UsageSnapshot } from './events.ts';
import type { MessageRole } from './messages.ts';
import type { ConnectorConnectionInput, ConnectorConnectionView, OAuthAccountInput, OAuthAccountView } from './oauth.ts';
import type { ConnectorImportReportView, ConnectorView } from './connectors.ts';
import type { AgentPermissionMode, PermissionDecision, PermissionRequest, PermissionScope } from './permissions.ts';
import type { SpeechStyle } from './speech.ts';
import type { TeamTaskView } from './team.ts';
import type { CustomToolSpec, McpServerSpec, McpServerView, ToolPreset, ToolSettingField } from './tools.ts';

/**
 * WebSocket protocol between the core and everything that connects to it. Every
 * frame is one JSON object. A connection must send `hello` first.
 */

/**
 * Version of the client API (this file, the HTTP routes and their JSON). Raised only when
 * a change would break a client built for the previous number; additions keep it.
 * See docs/native/api-versioning.md.
 */
export const API_VERSION = 3;
/** The oldest client API this core still serves; an older client is told to update. */
export const MIN_CLIENT_API = 1;
/** Close code for a client whose `hello.client.api` is below MIN_CLIENT_API. */
export const CLOSE_CLIENT_TOO_OLD = 4426;

/**
 * Extra protocol features a client can do beyond the original frame set. A client
 * declares them in `hello.client.caps` (API 3 and newer); a client that declares none
 * gets exactly the old behaviour, and an unknown capability is ignored.
 *
 * - `chat-delta`: the core may merge consecutive `text-delta` events of one turn into one
 *   `chat-event` whose `text` is their concatenation. Any other event is sent only after
 *   the text before it, so appending the text in order is still correct.
 * - `chat-subscribe`: the core sends `chat-event` only for the chat this connection last
 *   opened (`chat-open`), showed (`presence`) or sent to (`chat-send`). Small frames such
 *   as `busy` and `chats` still arrive for every chat.
 * - `welcome-lite`: `welcome.agents` carries only names and display names (no description),
 *   and `welcome.lite` is true. Ask for the rest when a screen needs it (`agents-list`).
 * - `upload-resume`: the client can use `POST /api/upload/begin` and the chunked upload
 *   endpoints instead of one big `POST /api/upload`.
 * - `image-width`: the client may add `?w=<pixels>` to image GETs; the core may answer a
 *   smaller picture (the original is always a valid answer).
 * - `notify-only`: the connection is a background notification service: it gets a short
 *   `welcome`, `notification`, `error` (not a chat's failed turn), `pong`, answers to what it
 *   asks itself, and close frames; nothing else is pushed to it.
 * - `thinking`: the connection can show the model at work: it may get `reasoning-delta` (the
 *   model's thinking text, merged like `text-delta` when it also declared `chat-delta`) and
 *   `tool-input-start` (a tool call began; only its name, never its arguments) as chat events.
 *   A client without it gets neither, exactly as before.
 * - `send-first`: `chat-send` may carry `first` and `stops`. The core does this for every
 *   client; seeing it in `welcome.caps` is how a client knows it need not send its own stop.
 *
 * Not a capability, but API 3 as well: `/ws?deflate=0` withdraws a client's
 * permessage-deflate offer for that connection (for a proxy that breaks compression).
 */
export const CLIENT_CAPABILITIES = [
  'chat-delta',
  'chat-subscribe',
  'welcome-lite',
  'upload-resume',
  'image-width',
  'notify-only',
  'thinking',
  'send-first',
] as const;
export type ClientCapability = (typeof CLIENT_CAPABILITIES)[number];

/** What a client says about itself in `hello` (native apps; the web client sends none). */
export interface ClientInfo {
  platform: 'web' | 'android' | 'ios' | 'macos' | 'windows' | 'desktop' | 'other';
  /** The app's own release, e.g. "1.2.0". */
  version?: string;
  /** The API_VERSION the app was built against. */
  api?: number;
  /** Extra features this client can do, from CLIENT_CAPABILITIES; honoured only when `api >= 3`. */
  caps?: ClientCapability[];
}

export interface TriggerInfo {
  id: number;
  kind: 'reminder' | 'agent_task';
  title: string;
  /** The reminder text, or the instruction an agent task runs with. */
  text: string;
  /** One-shot time (UTC ISO-8601), or */
  fireAt: string | null;
  /** recurring cron pattern, evaluated in the core's time zone. */
  cron: string | null;
  /** Set for webhook triggers: the path to POST to, e.g. "/api/webhook/<key>". */
  webhook: string | null;
  agent: string | null;
  repeat: boolean;
  status: 'active' | 'fired' | 'cancelled';
  /** Next time it will fire (UTC ISO-8601); null once it is done. */
  nextFireAt: string | null;
  lastFiredAt: string | null;
  /** Outcome of the last firing: the agent's answer, or an error. */
  lastResult: string | null;
  /** Set when this schedule belongs to a workflow; managed from the Workflow screen. */
  workflow?: string | null;
}

/** What the trigger editor sends to create one. One of fireAt, cron or webhook. */
export interface TriggerInput {
  kind: 'reminder' | 'agent_task';
  title: string;
  text: string;
  agent?: string | null;
  repeat?: boolean;
  /** Local date-time ("2026-10-13T09:00:00") or one with an offset. */
  fireAt?: string;
  /** Recurring cron pattern, evaluated in the core's time zone. */
  cron?: string;
  /** True to fire on a webhook call instead of a schedule. */
  webhook?: boolean;
}

export interface TriggerPatchView {
  title?: string;
  text?: string;
  agent?: string | null;
  repeat?: boolean;
  fireAt?: string;
  cron?: string;
}

export interface HistoryMessage {
  id: number;
  role: MessageRole;
  agent: string;
  text: string;
  createdAt: string;
}

/** A file the user sent. The bytes are fetched from `/api/files/<id>`. */
export interface AttachmentView {
  id: string;
  kind: 'image' | 'audio' | 'video' | 'file';
  name: string;
  mime: string;
  size: number;
  /** What the models were given: image description, voice transcript, document text. */
  text: string;
  /** The user's own note about this file, when they wrote one. */
  caption: string;
  /** Set when the bytes were removed by media retention; the chat still shows the file. */
  deletedAt: string | null;
}

/**
 * One chunked upload, as `POST /api/upload/begin`, `GET /api/upload/<id>` and
 * `PUT /api/upload/<id>?offset=` answer it. Declare `upload-resume` in `hello.client.caps`
 * to use it; the old one-shot `POST /api/upload` stays for older apps.
 */
export interface UploadSessionView {
  id: string;
  /** Bytes the core has stored so far; the next PUT must start here. */
  offset: number;
  /** Recommended chunk size (bytes); a PUT may be smaller or larger, up to `maxChunk`. */
  chunkSize: number;
  maxChunk: number;
  maxBytes: number;
  /** What the client said at begin. */
  name?: string;
  mime?: string;
  /** Total size when the client knew it: the last chunk finishes the upload. */
  size?: number | null;
  /** True once the upload was turned into an attachment. */
  done?: boolean;
  attachment?: AttachmentView;
}

/** One entry of a chat as a client shows it. */
export interface ChatMessageView {
  id: number;
  /** Code sessions only: the turn this message belongs to. */
  traceId?: string;
  role: MessageRole;
  agent: string;
  text: string;
  /** How this reply should sound when it is read aloud. */
  speech?: SpeechStyle;
  createdAt: string;
  attachments: AttachmentView[];
  /**
   * Tools the agent called in this step. A Code session also fills in the call's `id` and `input` (long strings
   * cut) and, once there is a result, `ok` and `output`.
   */
  tools: Array<{ name: string; summary: string; id?: string; input?: unknown; ok?: boolean; output?: string }>;
  /** The message this one answers, as a small quote. */
  replyTo?: { id: number; role: MessageRole; agent: string; text: string } | null;
  /** The client's provisional id, so a placeholder is replaced by exactly this message. */
  clientId?: string;
  /** Set when this message was forwarded from elsewhere. */
  forwardedFrom?: { from: string; chat: string } | null;
  /** Set when a workflow asks the user to approve something with this message. */
  approval?: ApprovalView | null;
  /** Set while the user has this message pinned. */
  pinned?: boolean;
  /** Emoji the user reacted with, in the order they were added. */
  reactions?: string[];
  /** Components the agent showed with this message; a client that does not know a card's `type` draws its `fallback`. */
  cards?: CardView[];
}

/** A pinned message, as the pin bar lists it. */
export interface PinView {
  id: number;
  sessionId: number;
  role: MessageRole;
  agent: string;
  text: string;
  createdAt: string;
}

export interface ApprovalView {
  id: number;
  status: 'pending' | 'approved' | 'rejected' | 'timeout' | 'expired';
  /** `<agent>/<name>` of the workflow that asked. */
  workflow: string;
  expiresAt: string;
  note?: string;
}

/**
 * A turn still streaming, so a client that opens (or returns to) its chat mid-turn can
 * rebuild the bubbles and cards shown so far instead of losing the answer. Sent with
 * `chat-history`; the events that follow continue the stream.
 */
export interface LiveTurnView {
  sessionId: number;
  agent: string;
  model: string;
  /** Everything the agent has typed so far. */
  text: string;
  /** How the answer should sound, once the voice direction line was known. */
  speech?: SpeechStyle;
  rounds: number;
  usage: UsageSnapshot;
  /** Tool calls of this turn, in order; `ok` is null while the tool is still running. */
  tools: Array<{ id: string; name: string; arg: string; risk: string | null; ok: boolean | null; output: string }>;
  /** Files the agent sent so far. */
  attachments: AttachmentView[];
  /** Cards the agent showed so far. */
  cards?: CardView[];
  /** Permission questions that are still waiting for an answer. */
  pendingPermissions: PermissionRequest[];
  /** Questions of `ask_user` still waiting; left out when there are none. */
  pendingQuestions?: QuestionRequest[];
  /**
   * The model is thinking right now (a reasoning stretch): a client shows a running counter from
   * `thinkingSince`. False or absent on an older core, and when it is writing an answer instead.
   */
  thinking?: boolean;
  /** When that thinking started (UTC ISO-8601), so a client that joins late shows the same seconds. */
  thinkingSince?: string;
  /** The tool whose arguments the model is writing right now; only the name travels, never the arguments. */
  writingTool?: string;
}

/** One stretch of a chat; a new one starts by itself after a long silence. */
export interface SessionView {
  id: number;
  chatId: number;
  title: string;
  summary: string;
  auto: boolean;
  createdAt: string;
  lastMessageAt: string;
  /** When the user last opened this session; null = never opened. */
  readAt: string | null;
  /** True when messages arrived after `readAt` (a "ใหม่" badge in the list). */
  unread: boolean;
  pinned?: boolean;
  archived?: boolean;
  /** A session the user marked as a chapter of the chat. */
  isChapter?: boolean;
  /** Parent session when nested under one. */
  parentId?: number | null;
  /** True when this is a side session: a room nested in a direct chat, opened for one activity. */
  side?: boolean;
  /** How many times a side session was finished and reported back (absent/0 = never). */
  finishRound?: number;
}

/** A coding session of the Workspace window. Not a chat: the main chat list never holds one. */
/** One plan file a coding session saved. */
export interface CodePlanView {
  file: string;
  title: string;
  createdAt: string;
  updatedAt: string;
}

/** A command the agent of a coding session started in the background (a dev server, a watcher, a long test). */
export interface CodeTaskView {
  pid: number;
  running: boolean;
  /** Set once it ended; null when it never started properly. */
  exitCode?: number | null;
  startedAt: string;
  cwd: string;
  command: string;
}

/** What a coding session's model calls have used so far (tokens in + out, estimated cost). */
export interface CodeUsageView {
  tokens: number;
  costUsd: number;
  /** Input / output / cached tokens behind `tokens`, for the cache share (older cores send none). */
  inputTokens?: number;
  outputTokens?: number;
  cachedTokens?: number;
  /** The prompt size of the last call (the context now) and the model's window; 0 = unknown. */
  contextTokens?: number;
  windowTokens?: number;
  /** The size the user chose to compact at (0 = automatic). */
  compactAtTokens?: number;
  /** Tokens of the whole session tree: this session and the sessions forked from it. */
  treeTokens?: number;
  /** The tree's estimated cost, and how many of the tree's calls nobody could price. */
  treeCostUsd?: number;
  treeUnknownCalls?: number;
  /** Calls of this session nobody could price: their cost is unknown, never a quiet $0. */
  unknownCalls?: number;
  /** The newest turn only: everything logged since the newest user message. Absent before one. */
  turn?: { startedAt: string; tokens: number; edits: number; errors: number; costUsd: number; unknownCalls: number };
  /** One entry per conversation call, oldest first: the graph draws these. */
  steps?: CodeUsageStepView[];
  /** What fills the context now (zones, parts and the named pieces), for the breakdown cards. Estimates. */
  context?: CodeContextView;
}

/** What fills a coding session's context, as the Usage tab breaks it down. Estimates (loop/tokens.ts). */
export interface CodeContextView {
  messageCount: number;
  zones: Array<{ key: string; tokens: number }>;
  parts: Array<{ key: string; tokens: number }>;
  mcp: Array<{ name: string; tools: number; tokens: number; calls: number }>;
  skills: Array<{ name: string; tokens: number; calls: number }>;
  memory: string[];
}

/** One model call of a coding session, for the usage graph. */
export interface CodeUsageStepView {
  at: string;
  contextTokens: number;
  outputTokens: number;
  costUsd: number;
}

/** One tool call of a coding session's agent. */
export interface CodeActivityView {
  at: string;
  tool: string;
  risk: string;
  ok: boolean;
  durationMs: number;
  error?: string;
  /** What the call was asked to do, in one line. */
  input?: string;
}

/** A line of a coding session's activity that is not a tool call: a question for the user and its answer, or a change of mode. */
export interface CodeEventView {
  at: string;
  kind: 'permission' | 'mode';
  /** A question: `tool · what it wanted to do`; a mode change: `old → new`. */
  summary: string;
  /** A question: asked | allowed-user | allowed-mode | denied | timeout | error. */
  detail?: string;
}

/** An unattended coding job: code, check, review, fix, until the checks pass. */
export interface CodeJobView {
  id: string;
  title: string;
  folder: string;
  /** `waiting` is for the question on the PC's own screen. */
  state: 'waiting' | 'running' | 'paused' | 'done' | 'stopped';
  phase: 'code' | 'check' | 'review';
  /** Why it paused: budget, three-failures, same-error, pc-offline, restart, permission-gone, expired, denied, no-answer, session-stopped, session-gone, busy, error. '' otherwise. */
  reason: string;
  round: number;
  tokens: number;
  maxTokens: number;
  costUsd: number;
  /** 0 = no money cap. */
  maxUsd: number;
  /** The coding session to open. */
  codeId: number;
  createdAt: string;
  updatedAt: string;
}

export interface CodeSessionView {
  id: number;
  title: string;
  /** The project folder it works in (a full path, inside the folders the core may use). */
  folder: string;
  /** Folders it works in besides that one (full paths, checked like `folder`). */
  extraFolders?: string[];
  mode: 'plan' | 'manual' | 'auto' | 'build' | 'bypass';
  /** `provider/model`; '' = the default model. */
  model: string;
  /** '' = the model's own default. */
  effort: string;
  pinned: boolean;
  archived: boolean;
  parentId: number | null;
  /** The user's own section of the list; '' or left out = none. */
  section?: string;
  /** The file its messages are mirrored to, on the computer the core runs on (there once it has a message). */
  logFile?: string;
  /** True when messages arrived after the user last opened it. */
  unread: boolean;
  /** True while a turn of the session is running. */
  running: boolean;
  /** True while the session's agent waits for the user to answer a permission question. */
  waiting?: boolean;
  createdAt: string;
  lastMessageAt: string;
}

/** How full a session is: what the header meter and the "Context ของ session" panel show. */
export interface SessionContextView {
  /** Tokens the model was sent last time (real, from the provider) or an estimate of the next prompt. */
  usedTokens: number;
  /** The context window the percentage is measured against (the model's, after any cap). */
  windowTokens: number;
  /** Cache share of the input tokens over the whole session, 0..100; null before any call. */
  cacheHitPct: number | null;
  costUsd: number;
  /** Tokens said in the session so far, against maxTokens after which a new session starts. */
  conversationTokens: number;
  maxTokens: number;
  /** Only when the request asked for `detail`. */
  detail?: SessionContextDetail;
}

/** What fills a session's context. Token numbers per part are estimates. */
export interface SessionContextDetail {
  /** Input tokens of the whole session, and how many of them the provider served from its cache. */
  inputTokens: number;
  cachedTokens: number;
  parts: Array<{ key: 'messages' | 'system' | 'tools' | 'mcp' | 'skills' | 'memory' | 'summaries'; tokens: number }>;
  /** The same context by what it holds, for a zone graph: files, thinking, shell, tools, skills, the rest. */
  zones?: Array<{ key: 'file' | 'thinking' | 'shell' | 'tool' | 'skill' | 'other'; tokens: number }>;
  messageCount: number;
  /** MCP servers offering the agent tools (or called in this session). */
  mcp: Array<{ name: string; tools: number; tokens: number; calls: number }>;
  /** The agent's skills and any other the session loaded. */
  skills: Array<{ name: string; tokens: number; calls: number }>;
  memory: Array<{ path: string; description: string }>;
  /** Connected accounts and installed plugins an agent can be given. */
  connectors: string[];
  plugins: string[];
}

/** One piece of what a model was given, in the order it was given. */
export interface RawContextBlock {
  kind: 'system' | 'tool' | 'user' | 'assistant' | 'thinking' | 'tool-call' | 'tool-result' | 'file';
  /** The tool or the file. */
  name?: string;
  /** Secrets are replaced by `[redacted]`. */
  text: string;
  /** An estimate. */
  tokens: number;
  /** Characters left out because the block is very long. */
  cutChars?: number;
}

/** The text of a session's context: `sent` = the newest model call as it went out; `rebuilt` = put together from what is stored (no call since the core started). */
export interface RawContextView {
  source: 'sent' | 'rebuilt';
  at: string | null;
  model: string;
  blocks: RawContextBlock[];
}

/** A conversation: one agent, or a group of them. */
export interface ChatView {
  id: number;
  kind: 'direct' | 'group';
  title: string;
  /** Member agents; the first one answers when nobody is addressed. */
  agents: string[];
  lastMessageAt: string | null;
  /** Start of the latest message. */
  preview: string;
  /** True when the newest session has replies the user has not opened yet. */
  unread: boolean;
}

export type StatusKeyName = 'location' | 'outfit' | 'current_task' | 'mood' | 'situation';
/** What an agent says about itself right now. */
export type AgentStatusView = Partial<Record<StatusKeyName, string>>;

/** A skill of the skill hub. */
export interface SkillView {
  name: string;
  description: string;
  /** Model or preset the skill runs on; empty means the agent follows the instructions itself. */
  model: string;
  /** Tools the skill may use when it runs on its own model. */
  tools: string[];
  /**
   * Files bundled with the skill, relative to its folder with `/` separators
   * (`references/forms.md`). Older servers do not send this.
   */
  files?: string[];
  /** The instructions. */
  body: string;
  /** Ships with the app; editing it creates a user copy. */
  builtin?: boolean;
  /** Example requests, offered by "try this skill". Frontmatter `examples`. */
  examples?: string[];
  /** The version the skill's own header states (`version` or `metadata.version`), if any. */
  version?: string;
  /** The newest kept revision of the folder; a skill never changed in Mimi has none. */
  revision?: number;
  /** The skill comes from an MCP server; it is read from there and cannot be edited here. */
  mcpServer?: string;
  /** Your copy of a built-in skill, and the app now ships a different built-in text. */
  builtinUpdate?: boolean;
}

/** One kept revision of a skill folder. */
export interface SkillRevisionView {
  number: number;
  at: string;
  files: number;
  current: boolean;
  /** The instructions of that revision. */
  body: string;
}

/** A skill an MCP server offers (`io.modelcontextprotocol/skills`). */
export interface McpSkillView {
  /** `<server> <uri>`: unique across servers. */
  id: string;
  server: string;
  serverTitle: string;
  uri: string;
  name: string;
  description: string;
  /**
   * `available`: listed, not approved. `approved`: in use. `changed`: approved once, different
   * now, off until approved again. `blocked`: cannot be approved. `unavailable`: approved, and
   * the server cannot offer it now.
   */
  state: 'available' | 'approved' | 'changed' | 'blocked' | 'unavailable';
  problem?: string;
  changes?: { added: string[]; removed: string[]; modified: string[] };
  files: Array<{ path: string; size: number }>;
  fileCount: number;
  totalBytes: number;
  /** Sent back with the approval, so only what was shown is approved. */
  manifest: string;
  /** What the skill's header asks for. Mimi grants none of it. */
  requestedTools: string[];
  /** The server's text counts as third-party content: its skills stay away from the shell. */
  untrusted: boolean;
}

/** An entry of the model pool: a model plus sampling settings, referred to by name. */
/** How hard a model thinks before it answers (AI SDK's standard setting; each provider maps it). */
export const REASONING_EFFORTS = ['none', 'minimal', 'low', 'medium', 'high', 'xhigh', 'max'] as const;
export type ReasoningEffort = (typeof REASONING_EFFORTS)[number];

export interface PresetView {
  name: string;
  model: string;
  temperature?: number;
  topP?: number;
  topK?: number;
  maxOutputTokens?: number;
  minTokens?: number;
  presencePenalty?: number;
  frequencyPenalty?: number;
  repetitionPenalty?: number;
  /** Reasoning effort; left out = the provider's default. */
  reasoning?: ReasoningEffort;
}

export interface SearchHit {
  messageId: number;
  chatId: number;
  sessionId: number;
  chatTitle: string;
  sessionTitle: string;
  role: MessageRole;
  agent: string;
  snippet: string;
  createdAt: string;
}

export interface Notification {
  /** `message`: an agent wrote in a chat the user was not looking at, or called notify_user. */
  kind: 'reminder' | 'task-result' | 'info' | 'approval' | 'message';
  title: string;
  body: string;
  triggerId?: number;
  /** The chat the message was posted in, when there is one. */
  chatId?: number;
  /** The agent that caused it, so per-agent notification choices apply. */
  agent?: string;
  /** Row in the notification inbox, once stored. */
  id?: number;
}

/** Spending limit and notification choices, set on the settings page. */
export interface PreferencesView {
  /** Stop model calls once today's estimated cost reaches this (USD); unset = no limit. */
  dailyBudgetUsd?: number;
  /** Quiet hours ("22:00" to "07:00"): notifications go to the inbox but no push. */
  quietFrom?: string;
  quietTo?: string;
  /** Which kinds are pushed to devices; unset = reminders, task results and approvals. */
  pushKinds?: Array<Notification['kind']>;
  /** Approvals still push during quiet hours. */
  urgentApprovals?: boolean;
  /** Agents whose notifications stay in the inbox but are not pushed or shown live. */
  mutedAgents?: string[];
}

/** A stored notification, as the inbox shows it. */
export interface NotificationItem extends Notification {
  id: number;
  createdAt: string;
  read: boolean;
}

/** A browser (Web Push) or a native app (FCM / APNs) that receives push messages. */
export interface PushDeviceView {
  /** Web Push endpoint, or `native:<platform>:<id>` for an app; `push-unsubscribe` takes either. */
  endpoint: string;
  /** Absent for Web Push. */
  platform?: NativePushPlatform;
  /** The push service's host (fcm.googleapis.com, web.push.apple.com…). */
  service: string;
  label: string;
  createdAt: string;
  lastOkAt: string | null;
}

/** Push services of native apps: Firebase Cloud Messaging (Android), Apple Push (iOS / macOS), Windows Push (WNS). */
export type NativePushPlatform = 'fcm' | 'apns' | 'wns';

/** What a native app registers to get push messages (WS `native-push-register` or `POST /api/push/register`). */
export interface NativePushRegistration {
  platform: NativePushPlatform;
  /** The FCM registration token, the APNs device token (hex), or the WNS channel URI (https://….notify.windows.com/…). */
  token: string;
  /** Shown in the device list, e.g. "Pixel 8". */
  label?: string;
  appVersion?: string;
  /** APNs only: the app's bundle id (the push topic); defaults to MIMI_APNS_TOPIC. */
  bundleId?: string;
  /** APNs only: a development build, pushed through the sandbox service. */
  sandbox?: boolean;
}

/**
 * One model per capability, as `provider/model`. An agent may use a different model for
 * each: `model` talks, `vision_model` looks at images, `transcript_model` turns speech
 * into text, `small_model` does cheap background work (summaries, memory), `web_model`
 * extracts answers from fetched pages (falls back to `small_model`, then `model`).
 * `image_model`, `speech_model` and `video_model` make pictures, spoken audio and videos
 * (no fallback: a chat model cannot make them).
 */
export interface ModelChoice {
  model?: string;
  small_model?: string;
  vision_model?: string;
  transcript_model?: string;
  web_model?: string;
  image_model?: string;
  speech_model?: string;
  /**
   * The speech engine's voice id, saved next to `speech_model`. It is not a model:
   * no capability check, no preset, no model picker reads it.
   */
  speech_voice?: string;
  video_model?: string;
}

/** The built-in helper that sets up agents, tools, skills and workflows for the user. */
export interface OverseerView {
  name: string;
  displayName: string;
  /** True once a chat model was chosen and its provider is connected. */
  configured: boolean;
  /** The model string in `agent.md` (empty until chosen). */
  model: string;
  /** The provider of that model is connected on this machine. */
  providerConnected: boolean;
}

/** An agent as the agent editor shows and saves it. */
/** The one-click Cloudflare quick tunnel of a core on a computer. */
export interface TunnelView {
  state: 'off' | 'starting' | 'on' | 'error' | 'missing';
  /** Quick tunnels get a new address every start; a named tunnel keeps its hostname. */
  mode?: 'quick' | 'named';
  /** The Cloudflare tunnel name when `mode` is `named`. */
  name?: string;
  /** The public https address while `on`. */
  url?: string;
  since?: string;
  error?: string;
  /** How to install cloudflared, when it is `missing`. */
  hint?: string;
  /** Why a tunnel cannot be used here (a hosted core already has a public address). */
  unavailable?: string;
}

/** One thing a pack needs before it can work, and whether it is in place now. */
export interface PackCredentialView {
  kind: 'provider' | 'connector' | 'google' | 'microsoft' | 'secret';
  /** Connector key, secret name, or "model" for the provider. */
  key: string;
  label: string;
  why?: string;
  /** Where to get it (the provider's page); only https links are kept. */
  url?: string;
  ok: boolean;
}

/** A pack in the catalog or installed: starter agents, OpenAPI connectors and workflows that go together. */
export interface PackSummaryView {
  id: string;
  name: string;
  description: string;
  version: string;
  author?: string;
  tags: string[];
  agents: string[];
  connectors: string[];
  workflows: string[];
  builtin: boolean;
  /** Fetched from MIMI_PACK_CATALOG_URL rather than shipped with this app. */
  remote?: boolean;
  installedAt?: string;
  /** Installed packs only: what is still missing. */
  credentials?: PackCredentialView[];
  /** What each release changed, newest first. */
  changelog?: Array<{ version: string; notes: string }>;
  /** Requests to try the pack with. */
  examples?: Array<{ agent: string; prompt: string }>;
  /** Installed packs only: the catalog has this newer release from the same place. */
  updateVersion?: string;
}

/** What moving an installed pack to a newer release does. `keep` items are left as they are. */
export interface PackUpdateView {
  id: string;
  name: string;
  from: string;
  to: string;
  changelog: Array<{ version: string; notes: string }>;
  items: Array<{ kind: 'agent' | 'connector' | 'workflow'; name: string; action: 'add' | 'replace' | 'remove' | 'keep'; detail?: string; systemPrompt?: string; usesAllFolders?: boolean }>;
  /** Sent back to apply: only the release that was previewed is applied. */
  digest: string;
}

/** The remote pack catalog as it was last read. */
export interface PackCatalogStatus {
  configured: boolean;
  /** The index carried a valid signature of `MIMI_PACK_CATALOG_KEY`. */
  signed: boolean;
  host?: string;
  serial?: number;
  checkedAt?: string;
  /** Why the catalog, or some of its packs, is not used. */
  error?: string;
}

/** What installing a pack does (preview) or did (install). */
export interface PackReportView {
  id: string;
  name: string;
  /** `usesAllFolders`: the pack declares this agent works in all allowed folders, not a folder of its own. */
  agents: Array<{ name: string; displayName: string; action: 'create' | 'reuse'; tools: string[]; risky: string[]; systemPrompt: string; usesAllFolders?: boolean }>;
  connectors: Array<{ key: string; label: string; action: 'import' | 'reuse' | 'native'; operations: number }>;
  /** Workflows are saved switched off; `name` is the final name (renamed when taken). */
  workflows: Array<{ name: string; agent: string; title: string; trigger: string }>;
  credentials: PackCredentialView[];
  warnings: string[];
}

export type ChannelKind = 'telegram' | 'slack' | 'teams';

/** An outside messenger joined to a chat. */
export interface ChannelLinkView {
  id: number;
  kind: ChannelKind;
  chatId: number;
  chatTitle: string;
  /** Vault name of the bot token. */
  tokenSecret: string;
  /** Slack: vault name of the app-level token. */
  appSecret?: string;
  /** `pairing`: the code is open. `expired`: it ran out or was used up. `linked`: in use. */
  state: 'pairing' | 'expired' | 'linked' | 'off';
  /** Who claimed it. */
  externalLabel?: string;
  /** Why the bot cannot be read right now. */
  error?: string;
}

/** What removing a pack would remove or did remove. Only items the pack created are touched. */
export interface PackRemoveView {
  id: string;
  name: string;
  /** Created items that still exist and would be (or were) removed. */
  remove: {
    agents: string[];
    connectors: string[];
    workflows: Array<{ agent: string; name: string }>;
  };
  /** Created items left alone because something else still uses them. */
  kept: Array<{ kind: 'agent' | 'connector' | 'workflow'; name: string; reason: string }>;
  /** The installed record predates ownership tracking: only the record can be removed. */
  legacy?: boolean;
}

/** A starter agent the first-run wizard offers; saved as an ordinary agent. */
export interface AgentPresetView {
  /** The agent works on files the user names: a git repository, or a folder to manage, chosen at creation. */
  requiresFolder?: 'repo' | 'folder';
  id: string;
  /** Suggested agent id (lower case); the wizard may change it. */
  name: string;
  displayName: string;
  /** Short Thai label for the picker. */
  label: string;
  description: string;
  /** What the agent can and cannot do, for the picker. */
  summary: string;
  systemPrompt: string;
  tools: string[];
}

export interface AgentView {
  name: string;
  /** Name shown in chats; empty means the id is shown. */
  displayName?: string;
  description: string;
  /** Card the other agents see. */
  intro?: string;
  systemPrompt: string;
  models: ModelChoice;
  tools: string[];
  /** Load tools on demand with tool_search instead of sending every schema up front. */
  lazyTools?: boolean;
  /** Per-agent permission policy: tool name -> allow / ask / deny. */
  permissions?: Record<string, 'allow' | 'ask' | 'deny'>;
  /** What this agent does with a tool that would need approval: ask (default), allow, deny, or plan (say first, then ask). */
  permissionMode?: AgentPermissionMode;
  /** The AI Overseer's own powers (authoring + machine tools, any agent's workflows). Off unless chosen. */
  overseerPowers?: boolean;
  /**
   * The agent's file tools work only in its own folder and what it is given below. Saving: left
   * out = unchanged; a NEW agent is private unless this says `false` (it never uses all allowed
   * folders on the server's own guess). An existing shared agent is switched on only with
   * `workspace-migrate`, after its preview.
   */
  privateWorkspace?: boolean;
  /** `own`: a browser profile of this agent's alone. `shared`: the one other agents use too. Left out on save: as it is (a new agent gets its own). */
  browserProfile?: 'own' | 'shared';
  /** With a private folder: may read the shared folder. Left out = unchanged. */
  sharedFolderRead?: boolean;
  /** With a private folder: project folders it was given. Left out = unchanged. */
  folders?: FolderGrant[];
  /**
   * The folder this agent works in: relative paths start there and it may read and write it
   * (private or not). Left out = unchanged, "" = none.
   */
  workingFolder?: string;
  /** What it was made to work on: it cannot be saved or run without a working folder of this kind. */
  requiresFolder?: 'repo' | 'folder';
  /** Sent by the server only: tools in the list that the folder or shell settings turn off. */
  offTools?: Array<{ name: string; reason: string }>;
  /** Commands: `default` = not chosen (off with a private folder, else normal). Left out = unchanged. */
  shellPolicy?: 'default' | 'off' | 'ask' | 'normal';
  /** Agents this one may message. */
  canMessage: string[];
  budgets: { maxRounds: number; maxTokens: number };
  /** Skills from the skill hub this agent may use. */
  skills?: string[];
  /** Read-only: the current status, and a version stamp per picture that exists. */
  status?: AgentStatusView;
  avatar?: string | null;
  portrait?: string | null;
  /** Expression pictures by emoji key (see SPRITE_KEY), each with a version. */
  sprites?: Record<string, string>;
  /** How the agent is shown: a static picture (sprite) or a 3D VRM model. */
  character?: 'sprite' | 'vrm';
  /** The motion that loops by default while the VRM stands idle (a Mixamo clip name). */
  idleMotion?: string | null;
  /** Read-only: version stamp of the VRM model, null when there is none. */
  model?: string | null;
  /** Read-only: the uploaded motion clips (Mixamo FBX files). */
  motions?: MotionView[];
}

/** A motion clip of an agent's VRM, as the editor lists it. */
export interface MotionView {
  name: string;
  version: string;
}

/**
 * One agent as a short list shows it: the name, its status words and how it is drawn.
 * Asked for with `agents-list {summary: true}` so a phone does not download every
 * agent's prompt and tool list just to draw the chat header.
 */
export interface AgentSummaryView {
  name: string;
  displayName?: string;
  /** Mood / outfit / current task, when the agent has any. */
  status?: AgentStatusView;
  character?: 'sprite' | 'vrm';
}

export interface ToolView {
  name: string;
  description: string;
  risk: string;
  target: 'core' | 'pc';
  /** False for tools the user added to the pool. */
  builtin: boolean;
  /** Settings the tool accepts; empty means it cannot be made into a preset. */
  settings: ToolSettingField[];
  /** The presets that instantiate this tool. */
  presets?: string[];
  /** The MCP server the tool comes from. */
  mcp?: string;
  /** For connector tools: the service key (`slack`). */
  connector?: string;
  /** For connector tools: the operation key (`send_message`). */
  operation?: string;
  /** Grouping label for Quick Work, e.g. "Slack". */
  familyLabel?: string;
  /** Connector category for Quick Work filtering, e.g. "communication". */
  connectorCategory?: string;
}

/** What the tools screen shows: the whole pool, the presets and the custom definitions. */
export interface ToolPoolView {
  tools: ToolView[];
  presets: ToolPreset[];
  custom: CustomToolSpec[];
  /** Per preset: which `secret`-type setting has a value stored in this machine's vault. */
  secretKeys: Record<string, string[]>;
  /** MCP servers and the tools each one offers. */
  mcp?: McpServerView[];
  /** Native connector specs and their credential state, for the service node and hub. */
  connectors?: ConnectorView[];
  /** Stored connector credentials (never their values). */
  connections?: ConnectorConnectionView[];
}

import type { FolderGrant } from './tool-definition.ts';
import type { KnowledgeCollectionView, KnowledgeDocumentView, KnowledgeHit, UserProfileView, WardrobeOutfitView, BackgroundView, BackgroundSettingsView, GalleryItemView } from './knowledge.ts';

/** The importer's account of a migration (n8n, Make or Zapier). */
export interface ImportReportView {
  source: string | string[];
  workflows: Array<{ name: string; title: string; trigger: string; nodes: number }>;
  warnings: string[];
  unsupported: Array<{ node?: string; module?: string; step?: string; type?: string; api?: string; action?: string; reason: string }>;
  redacted: Array<{ node?: string; module?: string; step?: string; field: string }>;
  mapped?: Array<{
    node?: string;
    module?: string;
    step?: string;
    connector: string;
    operation: string;
    fields: string[];
    confidence: 'high' | 'medium';
  }>;
  connections?: Array<{
    node?: string;
    module?: string;
    step?: string;
    connector: string;
    credentialType?: string;
    credentialName?: string;
    connectionId?: string;
    authenticationId?: string;
  }>;
  models?: Array<{ node: string; model: string }>;
  prompts?: Array<{ node: string; text: string }>;
}

/** Kept for compatibility: the n8n report is a migration report. */
export type N8nImportReportView = ImportReportView;

/** Workflow types live in ./workflows.ts; re-exported so clients import them from here. */
import type {
  FlowItem,
  JsonValue,
  NodeTypeView,
  TriggerPoolView,
  WorkflowNode,
  WorkflowNodeTestResult,
  WorkflowRunRecord,
  WorkflowRunResult,
  WorkflowRunSummary,
  WorkflowView,
} from './workflows.ts';
export type {
  FlowItem,
  JsonValue,
  NodeTypeName,
  NodeTypeView,
  TriggerPoolView,
  WorkflowNode,
  WorkflowNodeTestResult,
  WorkflowRunNodeView,
  WorkflowRunRecord,
  WorkflowRunResult,
  WorkflowRunSummary,
  WorkflowView,
} from './workflows.ts';
export { BUILTIN_TRIGGERS, NODE_TYPES, OPERATORS } from './workflows.ts';

/** How much disk the user's own space is using, and what they allow for each part. */
export interface StorageView {
  /** Files and pictures sent in chats (bytes still on disk); removed after `retentionDays`. */
  media: { usedBytes: number; quotaBytes: number; files: number };
  /** The user's own pictures and models (agent images, backdrops, outfits, gallery); kept until the user deletes them. */
  userMedia: { usedBytes: number; quotaBytes: number };
  /** Chat text and attachment text kept in the database; never deleted by retention. */
  chat: { usedBytes: number; quotaBytes: number; messages: number };
  /** Chat media older than this many days is removed automatically (user media is not). */
  retentionDays: number;
}

/** One curated provider card (see `packages/core/src/providers/curated.ts`): API key, plan or local. */
export interface CuratedProviderView {
  id: string;
  name: string;
  category: 'apikey' | 'plan' | 'local';
  /** devicons slug of the card's logo; null/absent = draw a monogram. The logo file ships with the app. */
  logoSlug?: string | null;
  keyUrl?: string;
  /** Extra connect behaviour: `azure-resource-name`, `bedrock-profile-region`, `copilot-plan`, … */
  special?: string;
  /** Provider id the card's models are saved under, when it differs from the card id. */
  providerId?: string;
  runtimeId?: string;
  baseURL: string | null;
  /** Connected provider ids belonging to this card (multi-key instances included). */
  instances: Array<{
    id: string;
    name: string;
    connected: boolean;
    modelCount: number;
    /** Catalog id of the card this instance was connected from, for `openai-2`-style ids. */
    canonical?: string;
  }>;
}

/** What the settings screen shows. Secrets never travel in this direction: only "is it set". */
export interface SettingsView {
  /** Providers that are connected (have a credential) or were added in the app. */
  providers: Array<{
    id: string;
    name: string;
    baseURL: string | null;
    /** True when a credential exists, so the provider can be called. */
    connected: boolean;
    /** Not in the models.dev catalog: added by hand with its own URL. */
    custom: boolean;
    models: number;
    /** The model ids it offers, for the edit form. */
    modelIds: string[];
    /** Catalog id this instance was connected from (`openai-2` → `openai`); absent for a first/own provider. */
    canonical?: string;
    /** Curated card category this provider belongs to, when it has one. */
    category?: 'apikey' | 'plan' | 'local';
    /** Curated card whose logo identifies this provider (instances share their card's). */
    logoId?: string;
    /** Azure resource name stored for this provider (never a secret). */
    azureResourceName?: string;
    /** AWS profile / region stored for a Bedrock provider (never secrets). */
    awsProfile?: string;
    awsRegion?: string;
  }>;
  /** Every provider of the models.dev catalog, to pick from when adding one. */
  catalog: Array<{ id: string; name: string; baseURL: string | null }>;
  /** The curated provider cards, in display order. Absent on an older core. */
  curated?: CuratedProviderView[];
  /**
   * Models of the connected providers, with what each can take and make (`text`, `image`,
   * `audio`, `video`, `pdf`). `input` / `output` are absent when the catalog does not say:
   * unknown abilities, so a picker still offers the model.
   */
  models: Array<{
    ref: string;
    label: string;
    type?: string;
    input?: string[];
    output?: string[];
    outputLimit?: number;
    reasoning?: boolean;
    /** Effective price (USD per 1M tokens); absent with `costUnknown` when no source knows one. */
    cost?: { input: number; output: number; cacheRead: number; cacheWrite: number };
    costUnknown?: boolean;
    /** Where the effective price came from: the user's own entry, the provider's API, or the catalog. */
    costSource?: 'user' | 'provider' | 'catalog';
    /** The price the user typed in for this model, when they did. */
    userPrice?: { input: number; output: number; cacheRead?: number; cacheWrite?: number };
    contextLimit?: number;
  }>;
  /** Default model per capability, used by agents that leave that capability empty. */
  defaults: ModelChoice;
  /** The model pool. A preset name can be used wherever a model is chosen. */
  presets: PresetView[];
  /** How many agents exist. */
  agents: number;
  allowedDirs: string[];
  /** Narrower roots that shell commands may run in; empty means any allowed folder. */
  projectRoots: string[];
  google: { hasClient: boolean; connected: boolean };
  /** Outlook mail, calendar and To Do: `hasClient` once the Azure app's client ID is saved. */
  microsoft: { hasClient: boolean; connected: boolean; hasSecret?: boolean };
  /**
   * On a server: the address OAuth providers send the browser back to, which has to be
   * registered with the Google / Azure app. Absent on a computer (temporary local port).
   */
  oauthRedirectUri?: string;
  /** Every OAuth account (Google / Microsoft) with its own client and token. */
  accounts: OAuthAccountView[];
  /** IMAP / POP3 / SMTP accounts, without any password. */
  mailAccounts: MailAccountView[];
  /** Google / Outlook calendar push subscriptions and the poll fallback. */
  calendar?: CalendarSyncView;
  /** Spending limit and notification choices, plus what was spent today. */
  preferences: PreferencesView;
  spentTodayUsd: number;
  /** Some of today's calls had no known price, so `spentTodayUsd` is incomplete (not merely $0). */
  spentTodayIncomplete?: boolean;
  /** Tool families allowed forever with the permission card's "Always" button (old global list). */
  permissionGrants: string[];
  /** Forever grants per agent (`*` is the old, global list). */
  permissionAgentGrants: Record<string, string[]>;
  /** Disk use and the user's quotas for chat media and chat text. */
  storage: StorageView;
  /**
   * Which API keys of the web tools are set (never the keys themselves), plus the configured
   * `web_search` backend (`searchBackend`: auto|serper|brave|exa|duckduckgo, 'auto' when unset).
   */
  toolKeys: { serper: boolean; brave: boolean; exa: boolean; openweather: boolean; searchBackend?: string };
  /** The search services and their order; absent on a core from before the Search services page. */
  search?: SearchView;
  /** The IANA zone agents use for the current time, reminders and quiet hours. */
  timezone: string;
  /** A chat that stays silent this long starts a new session with its next message. */
  sessionIdleMinutes: number;
  /** A session this long (tokens of conversation) is followed by a new one; 0 = no limit. */
  sessionMaxTokens: number;
  /**
   * Prompt size at which older messages are summarized, as chosen by the user (never more than 85% of the model's
   * window); 0 = by share of the window (`compactAt`). While it is set, `sessionMaxTokens` starts no new session.
   */
  sessionCompactAtTokens: number;
  /** Most agent turns one message may set off in a group chat. */
  groupMaxTurns: number;
  /** Ordered models tried after the chosen one hits a limit or fails (never silently added to). */
  fallbackModels: string[];
  /** How long a failed model rests before it is tried again, in seconds. */
  fallbackCooldownSeconds: number;
  /** Share of the context window at which older messages are summarized automatically (0..1). */
  compactAt: number;
  /** How a chat may hand out coding work, and the models the owner likes for it. */
  coding: CodingSettings;
  /** False until an agent exists and its chat model's provider is connected. */
  ready: boolean;
  /** The Cloudflare quick tunnel (computer only). */
  tunnel?: TunnelView;
}

/** A model the owner likes for coding work, with what it is good for in their own words. */
export interface FavouriteModel {
  /** `provider/model` or a preset name. */
  model: string;
  /** '' = the model's own default. */
  effort: string;
  /** The owner's description ("cheap worker for long code", "careful planner and reviewer"). */
  note: string;
}

export interface CodingSettings {
  /** The default chat agent may offer to start coding sessions and jobs (each one still confirmed). */
  chat: boolean;
  /** The loosest mode a session started from a chat may have; never `bypass`. */
  maxMode: 'plan' | 'manual' | 'auto' | 'build';
  models: FavouriteModel[];
}

/** What giving an existing agent its own folder would change, before it is done. */
export interface WorkspacePreviewView {
  agent: string;
  alreadyPrivate: boolean;
  /** The shell policy the preview was worked out for. */
  shell: 'off' | 'ask' | 'normal';
  /** True when the files are on the connected PC. */
  onPc: boolean;
  workingFolderNow: string;
  workingFolderAfter: string;
  sharedFolder: string;
  /** Folders its file tools can reach now and will not. */
  lostFolders: string[];
  lostTools: Array<{ name: string; reason: string }>;
  /** Reasons it cannot be switched at all. */
  blockers: string[];
  /** The access the preview was worked out with. */
  sharedFolderRead: boolean;
  folders: FolderGrant[];
  /** Files it used, in the old working folder: the ones that can be copied across. */
  files: string[];
  /** Paths it used outside the old working folder: it will not reach them. */
  outside: string[];
  /**
   * File paths in its workflows. `moves`: will point into the new folder; `works`: inside a
   * folder it is given; `breaks`: unreachable; `check`: made at run time.
   */
  workflows: Array<{ workflow: string; node: string; path: string; effect: 'moves' | 'works' | 'breaks' | 'check' }>;
}

export interface WorkspaceMigrationResult {
  agent: string;
  /** False when a copy failed: the agent is then left as it was. */
  switched: boolean;
  copied: string[];
  /** Already in the new folder, left as they were. */
  kept: string[];
  failed: Array<{ path: string; error: string }>;
}

/** `held` and `interrupted` were left over when the core stopped; they wait for the user. */
export type QueuedTurnStatus = 'waiting' | 'running' | 'paused' | 'held' | 'interrupted';

/** A chat message that has not finished its turn. */
export interface QueuedTurnView {
  id: number;
  chatId: number;
  status: QueuedTurnStatus;
  text: string;
  attachments: number;
  /** The message already shows in the chat: resuming sends it a second time. */
  sent: boolean;
  clientId?: string;
  /** The exact session the turn belongs to (a side or older session); absent = the chat's main session. */
  sessionId?: number;
  createdAt: string;
}

/** An agent CLI that can run models for Mimi (Agent Client Protocol), as the settings screen sees it. */
export interface RuntimeView {
  id: string;
  /** The provider id its models are referred to by (`<providerId>/<model>`). */
  providerId: string;
  name: string;
  installed: boolean;
  /** `override` = a MIMI_*_PATH, `managed` = installed by Mimi, `system` = found on PATH. */
  source?: 'override' | 'managed' | 'system';
  path?: string;
  managedVersion?: string;
  /** The version Mimi installs. */
  pinnedVersion?: string;
  canInstall: boolean;
  updateAvailable: boolean;
  /** An install or removal is running. */
  busy: boolean;
  /** Saved as a provider, so agents can pick its models. */
  connected: boolean;
  pathEnv: string;
  loginHint: string;
  installHint: string;
  problem?: string;
}

/** A model server on the core's machine (Ollama, LM Studio, vLLM). */
export interface LocalServerView {
  id: string;
  name: string;
  baseURL: string;
  running: boolean;
  models: string[];
  connected: boolean;
  /** Connected, and the server now has a different set of models. */
  changed: boolean;
}

/**
 * Connects a provider the way opencode's `/connect` does: pick one from the catalog or
 * name your own and give its URL, hand over the API key, and the core lists the
 * provider's models and stores the credential.
 */
export interface ProviderConnect {
  /** Catalog id (e.g. "opencode", "deepseek") or a new id for a custom provider. */
  id: string;
  /**
   * Catalog id this instance was connected from, when `id` is a new instance of it
   * (`openai-2` with `catalogId: "openai"`): the catalog entry of that id supplies the
   * SDK, models, limits and costs, and the instance is stored with `canonical` set.
   */
  catalogId?: string;
  /** Display name for a custom provider. */
  name?: string;
  /** API base URL. Required for a custom provider; overrides the catalog's URL otherwise. */
  baseURL?: string;
  /** Omit to keep the stored credential (when only refreshing the model list). */
  apiKey?: string;
  /** Model ids typed by hand, for endpoints that cannot list their models. */
  models?: string[];
  /** Azure only: the resource name (`https://<name>.openai.azure.com`); falls back to `AZURE_RESOURCE_NAME`. */
  azureResourceName?: string;
  /** Amazon Bedrock only: the AWS profile whose shared credentials to use (empty clears it). */
  awsProfile?: string;
  /** Amazon Bedrock only: AWS region; defaults to `us-east-1`. */
  awsRegion?: string;
}

/** How a search service the user added is asked and read (Hub → Search services). GET, JSON answer. */
export interface SearchServiceDef {
  /** `own-…`; the core makes it from the name. */
  id: string;
  name: string;
  /** Address with `{query}` (and `{count}` if the service takes it). */
  url: string;
  /** How the key goes along: `none`, `bearer` (Authorization), or in a `header` / `query` part called `keyName`. */
  keyIn: 'none' | 'bearer' | 'header' | 'query';
  keyName?: string;
  /** Where the list of results and its parts are in the answer (`web.results`, `title`); left out = the usual names. */
  resultsPath?: string;
  titleField?: string;
  linkField?: string;
  snippetField?: string;
}

export type SearchEngine = 'google' | 'bing';

/** A value a built-in search service needs. Values are never sent back; a `zone` is a name, the others are secrets. */
export interface SearchFieldView {
  env: string;
  kind: 'key' | 'login' | 'password' | 'zone';
  set: boolean;
}

/** One search service on the page. A key itself is never sent, only whether one is set. */
export interface SearchServiceView extends Partial<Omit<SearchServiceDef, 'id' | 'name'>> {
  id: string;
  name: string;
  /** Added by the user: can be edited and removed. */
  own: boolean;
  keySet: boolean;
  /** Built-in services: what the person fills in, each a setting stored with `settings-save` keys, and where to get them. `keySet` = all are there. */
  fields?: SearchFieldView[];
  keyUrl?: string;
  /** Whose results the service hands on, the one asked now, and the setting that chooses (left out = no choice). */
  engines?: SearchEngine[];
  engine?: SearchEngine;
  engineEnv?: string;
  /** Its turn in a search, from 1; left out = not used (no key, or DuckDuckGo alone was chosen). */
  place?: number;
}

export interface SearchView {
  /** The service tried first, or `auto`. Changed with `settings-save` keys `MIMI_SEARCH_BACKEND`. */
  first: string;
  services: SearchServiceView[];
}

/** Why a search failed: `key` refused or missing, `quota` used up, `refused` (403 of an own service),
 *  `blocked` by a robot check, `timeout`, `network`, `redirect`, `shape` of the answer not understood,
 *  `empty` (nothing found), `service` (anything else). */
export type SearchFailure = 'key' | 'quota' | 'refused' | 'blocked' | 'timeout' | 'network' | 'redirect' | 'shape' | 'empty' | 'service';

export interface SettingsChange {
  /** Left-out parts stay as they are; `models` replaces the whole list. */
  coding?: Partial<CodingSettings>;
  /** Account and tool keys (environment variable name -> value); an empty value removes one. */
  keys?: Record<string, string>;
  /** Default model per capability; an empty string clears one. */
  defaults?: ModelChoice;
  allowedDirs?: string[];
  /** Approved project roots for shell commands; must lie inside `allowedDirs`. */
  projectRoots?: string[];
  /** Quotas in megabytes; 0 restores the default. */
  storage?: { mediaQuotaMb?: number; userMediaQuotaMb?: number; chatQuotaMb?: number };
  /** Session rollover: minutes of silence, and tokens of conversation (0 = no limit). */
  /** `compactAtTokens` below 10000 (or 0) clears the choice; a client's dropdown may send it as a string. */
  session?: { idleMinutes?: number; maxTokens?: number; compactAtTokens?: number | string };
  /** IANA time zone for agent times and schedules; an empty value restores MIMI_TIMEZONE. */
  timezone?: string;
  /** Ordered fallback models. Only these are used; an empty list turns switching off. */
  fallback?: { models?: string[]; cooldownSeconds?: number };
}

/** How one model call ended. `reject` never reached the provider (httpStatus null); `cancel` was stopped by the user. */
export type ModelUsageOutcome = 'success' | 'fail' | 'reject' | 'cancel';

/** One model call from the usage log, for the "which model actually answered" audit. */
export interface ModelUsageView {
  id: number;
  createdAt: string;
  agent: string;
  provider: string;
  model: string;
  inputTokens: number;
  outputTokens: number;
  costUsd: number;
  /** No known price for this call; the cost is unknown, not $0. */
  costUnknown?: boolean;
  costUncertain?: boolean;
  /** Outcome of this call; absent on rows recorded before outcome tracking (treat as success when tokens were billed). */
  outcome?: ModelUsageOutcome;
  /** HTTP status from the provider; null = never fired (reject) or stopped (cancel), or unknown for old rows. */
  httpStatus?: number | null;
  /** Wall-clock duration of this call in ms; null when not recorded. */
  durationMs?: number | null;
  /** Milliseconds to first streamed token; null for embedding/non-streaming/old rows. UI shows "—". */
  ttftMs?: number | null;
  reasoningTokens?: number | null;
  /** Cache-read tokens (also counted in inputTokens by most providers; shown separately in the detail). */
  cacheReadTokens?: number | null;
  cacheWriteTokens?: number | null;
  /** Trace id of the run this call belonged to. */
  requestId?: string | null;
  stopReason?: string | null;
  endpoint?: string | null;
  method?: string | null;
  streaming?: boolean | null;
  /** Wire protocol / product name as the provider runtime reports it (e.g. "OpenAI-compatible"). */
  protocol?: string | null;
  product?: string | null;
  sessionId?: string | null;
  userAgent?: string | null;
  /** Machine / time-zone the core knows, e.g. "DESKTOP-X · Asia/Bangkok"; null when unknown. */
  location?: string | null;
  /** Request headers kept under a strict allowlist (accept, content-type, user-agent, x-opencode-session) — never Authorization. */
  headers?: Record<string, string>;
}

export interface MemoryView {
  path: string;
  layer: 1 | 2;
  description: string;
  content: string;
  updatedAt: string;
}

/** One lifecycle hook of `user/hooks.json` (docs/plugins.md 9). */
export interface HookDefinitionView {
  name?: string;
  event: 'PreToolUse' | 'PostToolUse' | 'SessionStart' | 'TurnEnd';
  /** Regular expression matched against the tool name (Pre/PostToolUse). */
  matcher?: string;
  type: 'shell' | 'http' | 'mcp';
  command?: string;
  url?: string;
  method?: string;
  headers?: Record<string, string>;
  body?: string;
  tool?: string;
  input?: Record<string, unknown>;
  timeoutMs?: number;
  enabled?: boolean;
}

/** Sent by UI clients. */
export type ClientMessage =
  | { type: 'hello'; role: 'client'; token: string; name?: string; client?: ClientInfo; /**
   * A background notification service (Android NotifyService): after the short welcome it
   * gets only `notification`, `error`, `pong` and close frames. Honoured when
   * `client.api >= 3`; the `notify-only` capability says the same thing.
   */ notifyOnly?: boolean }
  | { type: 'send'; text: string; agent?: string }
  /** Stops the turn of this chat; without a chat id, stops every running turn. */
  | { type: 'abort'; chatId?: number }
  /**
   * Stops one message, named by the clientId it was sent with, in any state: not arrived yet,
   * waiting in the queue, or already running. The answer is `chat-cancelled`.
   */
  | { type: 'cancel-send'; chatId: number; clientId: string }
  /** Keepalive, answered with `pong`; the client reconnects when no answer comes. */
  | { type: 'ping' }
  | { type: 'permission-response'; requestId: string; allow: boolean; scope?: PermissionScope }
  /**
   * The sign-in card's answer: the user finished in the window the PC opened, or gave up. Nothing was
   * read from the page; the card has no input field for a reason.
   */
  | { type: 'pc-login-done'; id: string; outcome: 'done' | 'cancel' }
  /** Answers `ask_user`, one entry per question; `answers: null` closes the card without answering. */
  | { type: 'question-response'; requestId: string; answers: QuestionAnswer[] | null }
  /** Forgets a forever "always allow" grant for a tool family (of one agent, or all of them). */
  | { type: 'permission-revoke'; tool: string; agent?: string }
  /** Stops a running task, or resumes one paused between steps. */
  | { type: 'task-control'; taskId: string; action: 'pause' | 'resume' | 'cancel' }
  /** Asks for the whole persistent team board (one frame follows). */
  | { type: 'team-board' }
  /** The user's decision on a team task: stop it, continue it, or give it to another agent. */
  | { type: 'team-action'; taskId: number; action: 'pause' | 'resume' | 'cancel' | 'reassign'; assignee?: string }
  /** Restores the files a finished task moved, from its journal. */
  | { type: 'task-undo'; taskId: string }
  /** The global kill switch: stop every running task. */
  | { type: 'task-kill' }
  | { type: 'history'; beforeId?: number; limit?: number }
  /** Asks for the active triggers so the device can set its own alarms. */
  | { type: 'triggers-sync' }
  /** Asks for the recent model calls, to see which model actually answered. Filtered server-side by `sinceHours` when given. */
  | { type: 'model-usage'; limit?: number; sinceHours?: number }
  | { type: 'settings-get' }
  | ({ type: 'settings-save' } & SettingsChange)
  | ({ type: 'provider-connect' } & ProviderConnect)
  /** Edits a provider without touching its credential: name, base URL, model list, Azure/Bedrock fields. */
  | { type: 'provider-update'; id: string; name?: string; catalogId?: string; baseURL?: string; models?: string[]; azureResourceName?: string; awsProfile?: string; awsRegion?: string }
  /** Forgets the credential and, for a provider added in the app, the provider itself. */
  | { type: 'provider-remove'; id: string }
  /**
   * Runs one real search. A saved service by `id`, or (`service`) one being filled in; `key` is one typed
   * for it but not saved yet, `keys` the same for a built-in service (setting name -> value). Answered with `search-service-tested`.
   */
  | { type: 'search-service-test'; id?: string; service?: Partial<SearchServiceDef>; key?: string; keys?: Record<string, string>; query?: string }
  /**
   * Adds or changes an own service. It is tested first and not stored when the test fails (the `error` then has
   * `reason`), unless `untested`. `key` left out keeps the stored one while the server stays the same.
   */
  | { type: 'search-service-save'; service: Partial<SearchServiceDef>; key?: string; untested?: boolean }
  | { type: 'search-service-remove'; id: string }
  /** Starts the ChatGPT plan sign-in; the core answers with `provider-auth-url`. */
  | { type: 'chatgpt-plan-connect' }
  /** Starts the GitHub Copilot sign-in (device flow); the core answers with `provider-auth-url` carrying the device code. */
  | { type: 'copilot-plan-connect' }
  /** Starts the Google sign-in; the core answers with the link to open. */
  | { type: 'google-connect' }
  /** Starts the Microsoft sign-in; the core answers with the link to open. */
  | { type: 'microsoft-connect' }
  /** The OAuth account hub: list, add/edit, remove, choose default, connect one. */
  | { type: 'oauth-accounts' }
  | { type: 'oauth-account-save'; account: OAuthAccountInput; id?: string }
  | { type: 'oauth-account-remove'; id: string }
  | { type: 'oauth-account-default'; id: string }
  | { type: 'oauth-account-connect'; id: string }
  /** Native connector connections (API key, bot token, PAT, OAuth2). */
  | { type: 'connector-connections' }
  | { type: 'connector-connection-save'; connection: ConnectorConnectionInput; id?: string }
  | { type: 'connector-connection-remove'; id: string }
  | { type: 'connector-connection-default'; id: string }
  | { type: 'connector-connection-test'; connector: string; operation: string; input: Record<string, unknown>; account?: string }
  /** Starts the generic OAuth2 authorization-code flow for a connection. */
  | { type: 'connector-connection-connect'; id: string }
  /** Loads choices for a select field (`optionsFrom`) by running a read operation. */
  | { type: 'connector-operation-options'; reqId: number; connector: string; operation: string; labelField: string; valueField: string; input?: Record<string, unknown>; account?: string }
  /**
   * Imports an OpenAPI 3.x document (JSON text) as a connector. Preview only parses and checks it;
   * save also stores it under `user/connectors/imported` and adds its tools. `replace` overwrites a
   * connector imported earlier under the same key. The answer is `connector-import-report`.
   */
  | { type: 'connector-import-preview' | 'connector-import-save'; reqId?: number; source: string; key?: string; label?: string; replace?: boolean }
  /** Removes an imported connector and its tools (native connectors cannot be removed). */
  | { type: 'connector-import-delete'; key: string; reqId?: number }
  | { type: 'agents-list'; /** API 3: a short list (name, status, character) instead of the full editor view. */ summary?: boolean; /** Paging for the summary; the full list is never paged. */ offset?: number; limit?: number; /** API 3: false leaves the whole tool pool out of the answer (the tools screen asks for it separately). */ tools?: boolean }
  /** Starts or stops the Cloudflare quick tunnel; the state comes back in `settings`. */
  | { type: 'tunnel-start' }
  | { type: 'tunnel-stop' }
  /** The pack catalog and the installed packs; answered with `packs`. */
  | { type: 'packs-list' }
  /** The lifecycle hooks in `user/hooks.json`; answered with `hooks`. */
  | { type: 'hooks-list' }
  /** Replaces the whole hooks file; answered with `hooks` (errors when a hook is wrong). */
  | { type: 'hooks-save'; hooks: HookDefinitionView[] }
  /** What giving this agent its own folder would change; answered with `workspace-preview`. */
  | { type: 'workspace-preview'; name: string; shell?: 'off' | 'ask' | 'normal'; sharedFolderRead?: boolean; folders?: FolderGrant[] }
  /** Copies the chosen files (from the preview's list) and switches the agent; answered with `workspace-migrated`. */
  | { type: 'workspace-migrate'; name: string; copy: string[]; shell?: 'off' | 'ask' | 'normal'; sharedFolderRead?: boolean; folders?: FolderGrant[] }
  /** Chat turns not finished yet, in every chat; answered with `queue`. */
  | { type: 'queue-list' }
  /** Holds the chat's waiting messages (the running turn goes on). */
  | { type: 'queue-pause'; chatId: number }
  /** Starts stopped messages again in the order they were sent: one (`id`) or all of the chat's. */
  | { type: 'queue-resume'; chatId: number; id?: number }
  /** Drops a message from the queue; a running one is stopped. */
  | { type: 'queue-cancel'; id: number }
  /** Agent CLIs and local model servers on the core's machine; answered with `runtimes`. */
  | { type: 'runtimes-list' }
  /** Installs (or updates to) the pinned version of a CLI. It downloads and runs third-party code. */
  /** `connect`: install only if needed, then connect (one click). */
  | { type: 'runtime-install'; id: string; connect?: boolean }
  | { type: 'runtime-uninstall'; id: string }
  /** Starts the CLI once and, when it answers, saves it as a provider (`provider-remove` disconnects). */
  | { type: 'runtime-connect'; id: string }
  /** Saves a running Ollama, LM Studio or vLLM as a provider with the models it has now. */
  | { type: 'local-connect'; id: string }
  /** Checks (preview) or installs a catalog pack (`id`) or a pack file (`source`, JSON); answered with `pack-report`. */
  | { type: 'pack-preview' | 'pack-install'; reqId?: number; id?: string; source?: string; url?: string; sha256?: string }
  /** Lists what removing an installed pack would delete, or removes it; answered with `pack-remove-report`. */
  | { type: 'pack-remove-preview' | 'pack-remove'; reqId?: number; id: string }
  /** Moves an installed pack to a newer release: from the catalog (`id` only), a file (`source`) or a link (`url`). `digest` from the preview is required to apply. Answered with `pack-update-report`. */
  | { type: 'pack-update-preview' | 'pack-update'; reqId?: number; id?: string; source?: string; url?: string; sha256?: string; digest?: string }
  /** Reads the remote catalog again. Answered with `packs`. */
  | { type: 'pack-catalog-refresh' }
  /** The chat channels; answered with `channels`. */
  | { type: 'channels-list' }
  /** Joins Telegram or Slack to a chat (`chatId`, or the direct chat of `agent`); answered with `channel-pairing`. */
  | { type: 'channel-create'; kind: ChannelKind; chatId?: number; agent?: string; tokenSecret?: string; appSecret?: string }
  /** A new code; whoever was linked is not any more. Answered with `channel-pairing`. */
  | { type: 'channel-code'; id: number }
  | { type: 'channel-update'; id: number; enabled: boolean }
  | { type: 'channel-delete'; id: number }
  /** Opens the chat of an example's agent with the request ready to send; answered with `pack-try`. */
  | { type: 'pack-try'; id: string; example?: number }
  /** Starter agents for the first-run wizard; answered with `agent-presets`. */
  | { type: 'agent-presets' }
  /** The built-in AI Overseer; created on first use. */
  | { type: 'overseer-get' }
  /** Chooses the model the Overseer runs on (its provider must be connected first). */
  | { type: 'overseer-save'; model: string }
  /** Creates or replaces an agent. `renameFrom` is the old name when the name changed. */
  | { type: 'agent-save'; agent: AgentView; renameFrom?: string }
  | { type: 'agent-delete'; name: string }
  | { type: 'memory-list' }
  | { type: 'memory-save'; path: string; description?: string; content: string }
  | { type: 'memory-delete'; path: string }
  | { type: 'chats-list' }
  | { type: 'chat-create'; kind: 'direct' | 'group'; agents: string[]; title?: string }
  | { type: 'chat-update'; chatId: number; title?: string; agents?: string[] }
  | { type: 'chat-delete'; chatId: number }
  /**
   * Asks for a session of a chat (the latest one by default) and its messages. `afterId` asks
   * only for the messages newer than that one (catching up after a reconnect).
   */
  | { type: 'chat-open'; chatId: number; sessionId?: number; beforeId?: number; afterId?: number }
  /** Sends a message to a chat. `attachments` are ids returned by `POST /api/upload`. */
  | { type: 'chat-send'; chatId: number; text: string; attachments?: string[]; replyTo?: number; clientId?: string; forward?: { from: string; chat: string }; /** This client can show `ask_user` questions: only then is the agent offered the tool. */ canAsk?: boolean; /** Send into this exact session (a side or older one) instead of the chat's current main session. Sent only when the core advertised `chat-history.defaultSessionId`; an older core would ignore it and the message would land in the wrong room. */ sessionId?: number; /** This client can open side sessions (and show their cards): only then is the agent offered the side-session tools. */ canSide?: boolean; /** Goes ahead of the messages already waiting in this chat's queue (also of a queue the user paused). */ first?: boolean; /** The clientId of the running message this one replaces: its turn is stopped once this message is in the queue, so nothing else starts between. Answered with `chat-cancelled` for that id, as `cancel-send` is. */ stops?: string }
  /** Starts a new session by hand; the next message goes there. */
  | { type: 'session-new'; chatId: number }
  /** Finishes a side session now: summarise what happened in it since the last finish and report back to the main room. Answered by the report message/card plus `chat-sessions`/`chats`; when there is nothing new to report the core answers with an `error`. */
  | { type: 'session-finish'; sessionId: number }
  /**
   * Organises a session: rename / pin / archive / chapter / nest / mark unread, or `fork` it
   * (copying its messages into a new session, optionally up to `messageId`).
   */
  | {
      type: 'session-update';
      sessionId: number;
      title?: string;
      pinned?: boolean;
      archived?: boolean;
      isChapter?: boolean;
      parentId?: number | null;
      unread?: boolean;
      fork?: boolean;
      messageId?: number;
    }
  /** Asks for the coding sessions of the Workspace window; answered with `code-sessions`. */
  | { type: 'code-sessions-list' }
  /** Starts a coding session in `folder` (a full path inside the folders the core may use); answered with `code-session`, and every client gets `code-sessions`. */
  | { type: 'code-session-create'; folder: string; title?: string; mode?: CodeSessionView['mode']; model?: string; effort?: string; parentId?: number | null; confirm?: boolean; extraFolders?: string[] }
  /** Copies a coding session with its conversation, nested under it; answered with `code-session` (the copy), and every client gets `code-sessions`. */
  /** With `text`, the copy is sent that message at once. A turn the source is running is left out of the copy. */
  | { type: 'code-session-fork'; id: number; text?: string; clientId?: string; style?: 'concise' | 'detailed' | 'learning'; off?: string[]; canAsk?: boolean }
  /** Renames a coding session, changes its mode / model / effort, or pins / archives / nests / marks it unread. Left-out fields stay as they were. */
  | {
      type: 'code-session-update';
      id: number;
      title?: string;
      mode?: CodeSessionView['mode'];
      model?: string;
      effort?: string;
      /** Replaces the added folders; [] removes them all. */
      extraFolders?: string[];
      pinned?: boolean;
      archived?: boolean;
      parentId?: number | null;
      /** Moves it (and what is nested under it) into this section; '' takes it out. */
      section?: string;
      unread?: boolean;
      /** True when the user opened it: it counts as read. */
      read?: boolean;
      /** Required to switch a session into `bypass`: the client sends it only after the user confirmed. */
      confirm?: boolean;
    }
  /** Removes a coding session; its messages are hidden, never erased. A turn that is running is stopped first. */
  | { type: 'code-session-delete'; id: number }
  /** Opens a coding session: its newest messages (older ones with `beforeId`); answered with `code-history`, and it counts as read. */
  | { type: 'code-open'; id: number; beforeId?: number }
  /** Sends a message to a coding session. While it is working the message is refused, or with `queue` kept until the turn is over (see `code-queue`); `clientId` comes back on the stored message. */
  | { type: 'code-send'; id: number; text: string; clientId?: string; /** How the reply should be written; a value the core does not know is ignored. */ style?: 'concise' | 'detailed' | 'learning'; /** Extensions switched off for this message, as "mcp:<server>" or "skill:<name>". It only takes away from what the session has; anything else is ignored. */ off?: string[]; /** This client can show `ask_user` questions. */ canAsk?: boolean; queue?: boolean }
  /** Stops the running turn of a coding session; what waits in its queue is held. */
  | { type: 'code-abort'; id: number }
  /** Takes one waiting message out of a session's queue. */
  | { type: 'code-queue-cancel'; id: number; queueId: number }
  /** Lets a held queue go on. */
  | { type: 'code-queue-resume'; id: number }
  /** Asks for the plan files a coding session saved with `plan_write`; answered with `code-plans`. */
  | { type: 'code-plans'; id: number }
  /** Asks for the text of one of the session's plan files; answered with `code-plan`. */
  | { type: 'code-plan-read'; id: number; file: string }
  /** Deletes one of the session's plan files (the person's choice); answered with `code-plans`. */
  | { type: 'code-plan-delete'; id: number; file: string }
  /** Asks for what the session's agent did with tools (newest first); answered with `code-activity`. */
  | { type: 'code-activity'; id: number }
  /** Asks for the text the session's model was given (`RawContextView`); answered with `code-context`. */
  | { type: 'code-context'; id: number }
  /** The background commands that run in the session's folder; answered with `code-tasks`. */
  | { type: 'code-tasks'; id: number }
  /** Asks for the unattended coding jobs; answered with `code-jobs`, which every client also gets whenever one changes. */
  | { type: 'code-jobs-list' }
  /** The owner's stop. The job's permission on the PC is taken away too. */
  | { type: 'code-job-stop'; id: string }
  /** The owner says go on with a paused job, with more budget if wanted. The PC asks again when its grant is gone. */
  | { type: 'code-job-resume'; id: string; addTokens?: number; addUsd?: number }
  /** The tail of one background command's output; answered with `code-task-output`. */
  | { type: 'code-task-output'; id: number; pid: number }
  /** Stops one background command of the session (and what it started); answered with `code-tasks`. */
  | { type: 'code-task-stop'; id: number; pid: number }
  /** Asks for the size, cache hit and cost of a session (the latest by default). */
  | { type: 'session-context'; chatId: number; sessionId?: number; detail?: boolean }
  /** Pins a message (or removes the pin). */
  | { type: 'message-pin'; messageId: number; pinned: boolean }
  /** Adds the emoji as a reaction to a message, or takes it away when it is already there. */
  | { type: 'message-react'; messageId: number; emoji: string }
  /** Takes the conversation back to just before a message of the user; that message and everything after it is hidden. */
  | { type: 'rewind'; sessionId: number; messageId: number }
  /** Searches every session of every chat. */
  | { type: 'search'; query: string }
  | { type: 'skills-list' }
  | { type: 'skill-save'; skill: SkillView; renameFrom?: string }
  | { type: 'skill-delete'; name: string }
  | { type: 'skill-history'; name: string }
  | { type: 'skill-restore'; name: string; revision: number }
  /** Replaces your copy of a built-in skill with the one the app ships now (`keep`: stay on yours). */
  | { type: 'skill-builtin-update'; name: string; keep?: boolean }
  /** Opens the agent's chat with an example request ready to send; adds the skill to the agent when it lacks it. */
  | { type: 'skill-try'; name: string; agent: string; example?: string }
  | { type: 'mcp-skills-list' }
  | { type: 'mcp-skill-approve'; server: string; uri: string; manifest: string }
  | { type: 'mcp-skill-revoke'; server: string; uri: string }
  | { type: 'tools-list' }
  /** Adds or replaces a custom tool in the pool. `renameFrom` is the old name when it changed. */
  | { type: 'tool-save'; tool: CustomToolSpec; renameFrom?: string }
  | { type: 'tool-delete'; name: string }
  /** Adds or replaces a tool preset (a configured instance of a pool tool). */
  | { type: 'tool-preset-save'; preset: ToolPreset; secrets?: Record<string, string>; renameFrom?: string }
  | { type: 'tool-preset-delete'; name: string }
  | { type: 'mcp-save'; server: McpServerSpec; renameFrom?: string }
  | { type: 'mcp-delete'; name: string }
  | { type: 'mcp-refresh'; name: string }
  /** The vault of API keys: names only, never values. */
  | { type: 'secrets-list' }
  /** Stores or (with an empty value) removes secrets by name. */
  | { type: 'secrets-save'; values: Record<string, string> }
  | { type: 'workflows-list'; agent?: string }
  /** Creates or replaces a workflow file under workflows/<agent>/; its schedule stays in step. */
  | { type: 'workflow-save'; workflow: WorkflowView; renameFrom?: string }
  | { type: 'workflow-delete'; agent: string; name: string }
  /** Runs a workflow by hand with optional input JSON; the answer comes back as `workflow-result`. */
  | { type: 'workflow-run'; agent: string; name: string; input?: Record<string, JsonValue>; pins?: boolean }
  /** Runs again from one node with what it got in an earlier run (the nodes before it are not run). */
  | { type: 'workflow-run-from'; agent: string; name: string; nodeId: string; runId: number }
  /** What an expression gives for sample data (the editor's preview line). */
  | {
      type: 'workflow-expr-preview';
      reqId: number;
      text: string;
      json: Record<string, JsonValue>;
      nodes?: Record<string, { json: Record<string, JsonValue>; items: Array<Record<string, JsonValue>> }>;
      vars?: Record<string, JsonValue>;
    }
  /** Runs one node alone with sample items, to see what it produces (draft config is fine). */
  | { type: 'workflow-test-node'; workflow: WorkflowView; node: WorkflowNode; input: FlowItem[] }
  /** Converts an n8n, Make or Zapier export (JSON text); `save` writes the result as disabled workflows of `agent`. */
  | {
      type: 'workflow-import-n8n' | 'workflow-import-make' | 'workflow-import-zapier';
      agent: string;
      json: string;
      save: boolean;
      reqId?: number;
    }
  /** The notification inbox; `notifications-read` without ids marks everything read. */
  | { type: 'notifications-list' }
  | { type: 'notifications-read'; ids?: number[] }
  /** Which chat this client shows, and whether its window is on screen (decides "message" notifications). */
  | { type: 'presence'; chatId: number | null; visible: boolean }
  /** Push messages to this browser: the server key, (un)subscribe, list, test. */
  | { type: 'push-key' }
  | { type: 'push-subscribe'; subscription: { endpoint: string; keys: { p256dh: string; auth: string } }; label: string }
  | { type: 'push-unsubscribe'; endpoint: string }
  | { type: 'push-devices' }
  | { type: 'push-test' }
  /** A native app's FCM / APNs token; answered with `push-devices`. */
  | ({ type: 'native-push-register' } & NativePushRegistration)
  | { type: 'native-push-unregister'; token: string }
  | { type: 'preferences-save'; preferences: PreferencesView }
  /** Screen settings shared by all the user's devices (null removes one). */
  | { type: 'ui-set'; values: Record<string, string | null> }
  /** Backups of the user folder: list, make one now (download with GET /api/backups/<name>). */
  | { type: 'backups-list' }
  | { type: 'backup-create'; includeSecrets: boolean }
  /** The user's profile (key/value facts and who may see them). */
  | { type: 'profile-get' }
  | { type: 'profile-save'; profile: UserProfileView }
  /** Knowledge bases: list, create / edit, delete. */
  | { type: 'knowledge-list' }
  | { type: 'gallery-list'; agent: string; query?: string; offset?: number; limit?: number }
  | { type: 'gallery-update'; agent: string; id: string; title?: string; tags?: string[]; description?: string }
  | { type: 'gallery-delete'; agent: string; id: string }
  | { type: 'backgrounds-list' }
  | { type: 'background-save'; background: { id: string; name?: string; keywords?: string[] }; renameFrom?: string }
  | { type: 'background-delete'; id: string }
  /** Chooses the backdrop: for one agent, or (no agent) for the whole app. */
  | { type: 'background-select'; agent?: string; choice: string }
  | { type: 'wardrobe-list' }
  /** Saves an outfit; `renameFrom` moves an existing one to a new id. */
  | { type: 'wardrobe-save'; outfit: { id: string; name?: string; description?: string }; renameFrom?: string }
  | { type: 'wardrobe-delete'; id: string }
  | { type: 'knowledge-save'; collection: { name: string; title?: string; description?: string; embeddingModel?: string | null; agents?: string[] } }
  | { type: 'knowledge-delete'; name: string }
  | { type: 'knowledge-documents'; collection: string }
  /** Adds one source: typed text, a file in the allowed folders, a URL, or an uploaded attachment. */
  | { type: 'knowledge-add'; collection: string; title?: string; text?: string; path?: string; url?: string; attachmentId?: string }
  | { type: 'knowledge-remove-document'; collection: string; id: number }
  | { type: 'knowledge-search'; query: string; collection?: string }
  /** Makes the missing vectors of a collection (after choosing or changing its embedding model). */
  | { type: 'knowledge-embed'; collection: string }
  /** Answers a workflow's approval request (the buttons under its chat message). */
  | { type: 'approval-decide'; id: number; approved: boolean; note?: string }
  /** The run history of one workflow (newest first); answered with `workflow-runs`. */
  | { type: 'workflow-runs'; agent: string; name: string }
  /** One stored run with its node input/output; answered with `workflow-run-record`. */
  | { type: 'workflow-run-get'; id: number }
  /** Adds or edits a trigger type in the pool (kinds: poll follow url/method/headers). */
  | { type: 'trigger-pool-save'; entry: TriggerPoolView }
  | { type: 'trigger-pool-delete'; name: string }
  | { type: 'preset-save'; preset: PresetView; renameFrom?: string }
  | { type: 'preset-delete'; name: string }
  | { type: 'status-set'; agent: string; key: StatusKeyName; value: string }
  | { type: 'triggers-list' }
  | { type: 'trigger-create'; trigger: TriggerInput }
  | { type: 'trigger-update'; id: number; patch: TriggerPatchView }
  | { type: 'trigger-delete'; id: number }
  /** Fires a trigger right now (also used to test a webhook by hand). */
  | { type: 'trigger-run'; id: number }
  | { type: 'trigger-cancel'; id: number }
  /** The push-mail watcher: list, save (with an optional new password), remove, check now. */
  | { type: 'mail-watch' }
  | { type: 'mail-watch-save'; account: MailWatchAccount; password?: string; smtpPassword?: string }
  | { type: 'mail-watch-delete'; id: string }
  | { type: 'mail-watch-check' }
  | { type: 'mail-account-test'; id: string }
  /** Calendar push subscriptions and delta state; check now runs one sync pass. */
  | { type: 'calendar-sync' }
  | { type: 'calendar-sync-now' }
  /** Google only: lists the account's calendars or switches the one being watched. */
  | { type: 'calendar-calendars'; account: string }
  | { type: 'calendar-set'; account: string; calendarId: string };

/** How a question on the PC's own screen ended. "gone" = the PC agent disconnected before anyone answered. */
export type PcConsentOutcome = 'allowed' | 'denied' | 'timeout' | 'gone';

/** A question the PC agent is waiting on, as clients show it (in every chat, not only the one it came from). */
export interface PcConsentView {
  id: string;
  tool: string;
  risk: string;
  summary: string;
  agent: string;
  /** The chat and session the agent was working in, when the core could tell. */
  chatId?: number;
  sessionId?: number;
  /** How this PC shows up in Mimi. */
  pcName?: string;
  askedAt: string;
  /** When the PC gives up and refuses. */
  expiresAt: string;
}

/**
 * How a sign-in the agent asked for ended. "done" = the user finished in the window; "cancel" = they pressed
 * cancel (or the turn was stopped); "timeout" = nobody finished in time; "gone" = the wait was dropped
 * (the PC agent left, or the window could not be opened). Nothing but this outcome ever reaches the agent.
 */
export type PcLoginOutcome = 'done' | 'cancel' | 'timeout' | 'gone';

/**
 * A sign-in the PC agent opened a visible browser window for and the user must finish themselves (shown in
 * every chat, like a PC consent). The password is typed in that window only — never in the chat, never in a
 * tool — so the card has no input field: just "finished" and "cancel", and on the web/Android only a note
 * that this has to be done at the PC.
 */
export interface PcLoginView {
  id: string;
  /** The page the window opened (the card names it; nothing from the page is ever read). */
  url: string;
  /** Why the agent asked for this sign-in, shown on the card. */
  reason: string;
  agent: string;
  /** The chat and session the agent was working in, when the core could tell. */
  chatId?: number;
  sessionId?: number;
  /** How this PC shows up in Mimi. */
  pcName?: string;
  askedAt: string;
  /** When the wait is given up on its own. */
  expiresAt: string;
}

/** Sent by the PC agent. */
export type PcMessage =
  | {
      type: 'hello';
      role: 'pc';
      token: string;
      name?: string;
      allowedDirs: string[];
      tools: string[];
      /** True when this machine asks locally before every non-read PC action. */
      consent?: boolean;
      /** True when this machine confines a private agent to its own folders. Older agents do not. */
      workspaces?: boolean;
      /** The agent can give an agent a browser profile of its own. */
      browserProfiles?: boolean;
      /** This machine can let a coding job work unattended after one question on its own screen (`job_open`). */
      jobs?: boolean;
    }
  | { type: 'tool-result'; id: string; ok: boolean; output: string }
  /** The permission of an unattended job ended here: stopped by the user, out of time, or closed by the job. */
  | { type: 'job-ended'; jobId: string; reason: 'stopped' | 'expired' | 'closed' }
  /**
   * The PC agent put a question on this computer's own screen and is waiting for someone to
   * answer it there. The core tells every client, so a phone does not wonder why the PC is quiet.
   */
  | {
      type: 'consent-pending';
      /** The id of the tool call the question is about. */
      id: string;
      tool: string;
      risk: string;
      summary: string;
      agent: string;
      thread: string;
      taskId?: string;
      /** How long the PC waits before it says no on its own. */
      timeoutMs: number;
    }
  | { type: 'consent-resolved'; id: string; outcome: PcConsentOutcome };

/** Sent by the core to UI clients. */
export type ServerMessage =
  | {
      type: 'welcome';
      /** The agents, newest server: full entries. With `welcome-lite`: name and display name only. */
      agents: Array<{ name: string; displayName?: string; description?: string }>;
      /** Empty when no agent exists yet. */
      defaultAgent: string;
      pcOnline: boolean;
      /** Questions the PC agent is still waiting on at its own screen. */
      pcConsents?: PcConsentView[];
      /** Sign-in windows still waiting for the user on the PC (WP5 5e). */
      pcLogins?: PcLoginView[];
      busy: boolean;
      /** The chat a turn is running in right now, if any. */
      busyChat?: number | null;
      /** Every chat with a turn running right now (turns in different chats run in parallel). */
      busyChats?: number[];
      pendingPermissions: PermissionRequest[];
      /** Questions of `ask_user` still waiting; left out when there are none. */
      pendingQuestions?: QuestionRequest[];
      /** Screen settings shared by all the user's devices (character position, sounds, …). */
      ui?: Record<string, string>;
      /** This core answers a chat with the model in `ui['mimi.chat.<id>.model']`, so a client may offer the choice. */
      chatModel?: boolean;
      /** The core's release (same as `/health`). */
      version?: string;
      /** API_VERSION of this core, and the oldest client API it serves. */
      api?: number;
      minClientApi?: number;
      /** True when the agent list above is the short one (the client declared `welcome-lite`). */
      lite?: boolean;
      /** True for a notification-only connection (see `hello.notifyOnly`). */
      notifyOnly?: boolean;
      /** The capabilities this connection actually got (unknown or old ones are left out). */
      caps?: ClientCapability[];
    }
  /** Shared screen settings that changed on another device (null: removed). */
  | { type: 'ui'; values: Record<string, string | null> }
  /** One node of the team board changed; clients keep the last view of each id. */
  | { type: 'team-task'; task: TeamTaskView }
  /** The answer to `team-board`: every node, oldest first. */
  | { type: 'team-board'; tasks: TeamTaskView[] }
  | { type: 'event'; event: AgentEvent }
  /** A turn started by one client, echoed so every client shows it. */
  | { type: 'user-message'; text: string; agent: string }
  | { type: 'history'; messages: HistoryMessage[] }
  | { type: 'permission-resolved'; requestId: string; decision: PermissionDecision }
  /** A question of `ask_user` no longer waits (answered, closed, timed out or its turn stopped). */
  | { type: 'question-resolved'; requestId: string }
  | { type: 'notification'; notification: Notification }
  | { type: 'triggers'; triggers: TriggerInfo[] }
  /** The answer to `model-usage`, newest call first. */
  | { type: 'model-usage'; rows: ModelUsageView[] }
  | { type: 'pc-status'; online: boolean; name?: string }
  /** The PC agent is waiting for an answer on the computer itself; shown in every chat. */
  | { type: 'pc-consent'; request: PcConsentView }
  | { type: 'pc-consent-done'; id: string; outcome: PcConsentOutcome }
  /** A sign-in window is open on the PC and the user is asked to finish it there; shown in every chat. */
  | { type: 'pc-login-request'; request: PcLoginView }
  /** That sign-in wait ended (done, cancel, timeout or gone): the card goes away on every device. */
  | { type: 'pc-login-done'; id: string; outcome: PcLoginOutcome }
  | { type: 'settings'; settings: SettingsView; saved?: boolean }
  | { type: 'runtimes'; runtimes: RuntimeView[]; local: LocalServerView[]; saved?: boolean }
  /** Sent whenever the queue changes, and to a client that connects while something is stopped in it. */
  | { type: 'queue'; items: QueuedTurnView[] }
  | { type: 'workspace-preview'; preview: WorkspacePreviewView }
  | { type: 'workspace-migrated'; result: WorkspaceMigrationResult }
  | { type: 'google-auth-url'; url: string }
  | { type: 'microsoft-auth-url'; url: string }
  /** The OAuth account hub list. */
  | { type: 'oauth-accounts'; accounts: OAuthAccountView[]; saved?: boolean }
  /** Sign-in link for one account; `accountId` tells the hub where to show it. */
  | { type: 'oauth-auth-url'; accountId: string; service: 'google' | 'microsoft'; url: string }
  /** Sign-in link for a model provider that signs in with an account (the ChatGPT plan). */
  | {
      type: 'search-service-tested';
      id: string;
      ok: boolean;
      /** The first results, as text written by strangers. */
      results?: Array<{ title: string; link: string; snippet: string }>;
      reason?: SearchFailure;
      /** What the service said, for somebody who wants to look into it. */
      detail?: string;
    }
  | { type: 'provider-auth-url'; id: string; url: string; /** Device-flow code to type at `url` (GitHub Copilot). */ deviceCode?: string }
  /** Connector connections plus the specs they belong to. */
  | { type: 'connector-connections'; connections: ConnectorConnectionView[]; connectors: ConnectorView[]; saved?: boolean }
  /** The provider page for a generic OAuth2 connection; the callback stores the tokens. */
  | { type: 'connector-auth-url'; connectionId: string; url: string }
  /** Result of testing one operation with stored credentials; never includes the credential. */
  | { type: 'connector-test-result'; ok: boolean; message: string }
  | { type: 'agent-presets'; presets: AgentPresetView[] }
  | { type: 'packs'; catalog: PackSummaryView[]; installed: PackSummaryView[]; remote?: PackCatalogStatus }
  /** The hooks in `user/hooks.json`; `broken` says why the file could not be read (the list is then the last good one). */
  | { type: 'hooks'; hooks: HookDefinitionView[]; broken?: string; saved?: boolean }
  | { type: 'pack-update-report'; reqId?: number; action: 'preview' | 'update'; ok: boolean; report?: PackUpdateView; errors: string[] }
  | { type: 'pack-try'; id: string; agent: string; chatId: number; text: string }
  | { type: 'channels'; links: ChannelLinkView[] }
  /** The one-time code, shown once: it is stored only as a hash. */
  | { type: 'channel-pairing'; id: number; kind: ChannelKind; code: string; command: string; expiresAt: string }
  /** `errors` says why a pack was refused (preview) or which parts failed (install). */
  | { type: 'pack-report'; reqId?: number; action: 'preview' | 'install'; ok: boolean; report?: PackReportView; errors: string[] }
  /** What removing an installed pack would remove (preview) or did remove. */
  | { type: 'pack-remove-report'; reqId?: number; action: 'preview' | 'remove'; ok: boolean; report?: PackRemoveView; errors: string[] }
  /** What an OpenAPI import found or stored; `errors` lists why it was refused (then nothing was saved). */
  | {
      type: 'connector-import-report';
      reqId?: number;
      action: 'preview' | 'save' | 'delete';
      saved: boolean;
      key?: string;
      report?: ConnectorImportReportView;
      errors: string[];
    }
  /** Options for a connector select field; values are opaque ids from the provider. */
  | { type: 'connector-options'; reqId: number; ok: boolean; options: Array<{ value: string; label: string }>; error?: string }
  /** The agents, plus what the editor offers: tools and the effective default models. */
  | { type: 'agents'; agents: AgentView[]; tools: ToolView[]; defaultAgent: string | null; saved?: string }
  /**
   * The answer to `agents-list {summary: true}`: the short list, one page at a time.
   * `hasMore` says to ask again with `offset: agents.length + offset`.
   */
  | { type: 'agents-summary'; agents: AgentSummaryView[]; defaultAgent: string | null; offset: number; hasMore: boolean }
  /** The AI Overseer setup; `saved` after choosing its model. */
  | { type: 'overseer'; overseer: OverseerView; saved?: boolean }
  | { type: 'memory'; entries: MemoryView[] }
  | { type: 'chats'; chats: ChatView[] }
  | {
      type: 'chat-history';
      chat: ChatView;
      /** Null while the chat has no session yet. */
      session: SessionView | null;
      sessions: SessionView[];
      messages: ChatMessageView[];
      /** True when the list continues before the first message returned. */
      hasMore: boolean;
      /** Set when this answers a request for older messages. */
      beforeId?: number;
      /** Set when this answers `afterId`: only the messages after it (oldest first). */
      afterId?: number;
      /**
       * The chat's current main (non-side) session: the one a plain `chat-send` lands in.
       * Older cores omit it, and then `sessions[0]` is the latest instead. Clients only
       * send `chat-send.sessionId` for a non-main room when this field arrived.
       */
      defaultSessionId?: number;
      /** Every pinned message of the chat, newest pin first. */
      pins?: PinView[];
      /** A turn still streaming in this chat, to rebuild while it continues. */
      live?: LiveTurnView | null;
    }
  /** A message was pinned or unpinned, or its reactions changed. */
  | { type: 'message-marks'; chatId: number; sessionId: number; messageId: number; pinned: boolean; reactions: string[]; pins: PinView[] }
  /** A turn landed in this session; `started` when the session was opened for it. */
  | { type: 'chat-session'; chatId: number; session: SessionView; started: boolean }
  /**
   * A chat's session list changed outside the main room (a side session was opened or
   * finished, or a non-main session changed). Clients update the list and the flags of
   * the room on screen; unlike `chat-session` this never switches the screen.
   */
  | { type: 'chat-sessions'; chatId: number; sessions: SessionView[]; defaultSessionId?: number }
  | { type: 'session-context'; chatId: number; sessionId: number; context: SessionContextView }
  /** Every coding session, archived ones too, pinned first then newest first; sent to everyone whenever one changes. */
  | { type: 'code-sessions'; sessions: CodeSessionView[] }
  /** The reply to `code-session-create`: the session that was made. */
  | { type: 'code-session'; session: CodeSessionView }
  /** The reply to `code-open`: the session and a page of its messages, oldest first. */
  | { type: 'code-history'; id: number; session: CodeSessionView; messages: ChatMessageView[]; hasMore: boolean; beforeId?: number; /** On the newest page: what this session still waits on, so a client that was showing another one draws the cards. */ pendingPermissions?: PermissionRequest[]; pendingQuestions?: QuestionRequest[] }
  /** A message of a coding session was stored (the user's own, as soon as the turn starts). */
  | { type: 'code-message'; id: number; message: ChatMessageView }
  /** What the agent of a coding session is doing: text, tool calls, permission questions, the end of the turn. */
  | { type: 'code-event'; id: number; agent: string; event: AgentEvent }
  /** The turn is over: the replies as stored, with their ids, to replace what was streamed. */
  | { type: 'code-turn-messages'; id: number; afterId: number; messages: ChatMessageView[] }
  /** The messages waiting for a coding session's turn to end, oldest first (on `code-open`, and whenever it changes). `paused` ones wait for `code-queue-resume`. */
  | { type: 'code-queue'; id: number; items: Array<{ id: number; text: string; paused: boolean; clientId?: string }> }
  /** The plan files of a coding session, newest first (sent on request, and whenever the agent saves one). `folder` is where they are. */
  | { type: 'code-plans'; id: number; folder: string; plans: CodePlanView[] }
  /** The reply to `code-plan-read`. */
  | { type: 'code-plan'; id: number; file: string; markdown: string }
  /** The tool calls of a coding session's agent, newest first (sent on request and when a turn ends). */
  | { type: 'code-activity'; id: number; items: CodeActivityView[]; events: CodeEventView[]; usage: CodeUsageView }
  /** The reply to `code-context`. */
  | { type: 'code-context'; id: number; context: RawContextView }
  | { type: 'code-tasks'; id: number; items: CodeTaskView[] }
  | { type: 'code-task-output'; id: number; pid: number; text: string }
  | { type: 'code-jobs'; jobs: CodeJobView[] }
  | { type: 'chat-message'; chatId: number; sessionId: number; message: ChatMessageView }
  /** The core received a `chat-send` (by its clientId). `duplicate` = it had already received this one, so nothing new was stored. */
  | { type: 'chat-ack'; chatId: number; clientId: string; duplicate?: boolean }
  /**
   * Answer to `cancel-send`: `dropped` = the message never started (its queue row was removed,
   * or it had not arrived and a later `chat-send` with this id is ignored), `aborted` = its
   * running turn was stopped, `unknown` = nothing was found for that clientId.
   */
  | { type: 'chat-cancelled'; chatId: number; clientId: string; state: 'dropped' | 'aborted' | 'unknown' }
  /** One agent event of a turn. With the `chat-delta` capability, consecutive `text-delta` events may arrive merged (their text joined). */
  | { type: 'chat-event'; chatId: number; sessionId: number; agent: string; event: AgentEvent }
  /**
   * A turn ended: the messages it stored after the user's message (replies, tool steps), with
   * their ids, so a client can replace what it streamed without opening the chat again.
   */
  | { type: 'chat-turn-messages'; chatId: number; sessionId: number; afterId: number; messages: ChatMessageView[] }
  /** Recordings in this chat are being transcribed (`on`) or that finished. */
  | { type: 'chat-transcribing'; chatId: number; on: boolean }
  /** The agent is looking at pictures in this chat (`on`) or that finished. */
  | { type: 'chat-viewing'; chatId: number; on: boolean }
  /** A turn started (`done` unset) or finished (`done: true`) in this chat; turns in different chats run in parallel. */
  | { type: 'busy'; chatId: number | null; done?: boolean }
  /** Answer to a client `ping`. */
  | { type: 'pong' }
  /** Messages of a session were hidden or added outside a turn; clients showing it reload it. */
  | { type: 'chat-changed'; chatId: number; sessionId: number }
  /** Answer to `rewind`: the text of the message that was taken back, to edit and resend. */
  | { type: 'rewound'; chatId: number; sessionId: number; text: string; restored?: string[]; skipped?: string[] }
  | { type: 'search-results'; query: string; hits: SearchHit[] }
  | { type: 'skills'; skills: SkillView[]; saved?: string }
  | { type: 'skill-history'; name: string; revisions: SkillRevisionView[] }
  /** Answer to `skill-try`: `text` belongs in the message box of chat `chatId`; the user sends it. */
  | { type: 'skill-try'; name: string; agent: string; chatId: number; text: string; added: boolean }
  | { type: 'mcp-skills'; skills: McpSkillView[] }
  /** The tool pool, its presets and the custom tool definitions. */
  | ({ type: 'tools' } & ToolPoolView & { saved?: string })
  | { type: 'workflow-expr-preview'; reqId: number; ok: boolean; value?: string; error?: string }
  /** Secret names stored in this machine's vault (values are never sent). */
  | { type: 'secrets'; names: string[] }
  | {
      type: 'workflows';
      workflows: WorkflowView[];
      pool: TriggerPoolView[];
      nodeTypes: NodeTypeView[];
      /** Names of the custom nodes under user/nodes (the "plugin" node). */
      customNodes?: string[];
      saved?: string;
    }
  /** Answer to a manual `workflow-run`, with every node's input and output. */
  | { type: 'workflow-result'; result: WorkflowRunResult }
  /** Answer to `workflow-test-node`: the tested node's input and per-output items. */
  | { type: 'workflow-node-result'; result: WorkflowNodeTestResult }
  | { type: 'workflow-runs'; workflow: string; runs: WorkflowRunSummary[] }
  | { type: 'knowledge'; collections: KnowledgeCollectionView[]; saved?: string }
  | { type: 'wardrobe'; outfits: WardrobeOutfitView[]; saved?: string }
  | { type: 'gallery'; agent: string; query: string; offset: number; total: number; items: GalleryItemView[]; unlocked?: number }
  /** A picture was added, changed or removed (the manager asks for the list again). */
  | { type: 'gallery-changed'; agent: string }
  | { type: 'backgrounds'; items: BackgroundView[]; settings: BackgroundSettingsView; saved?: string }
  | { type: 'profile'; profile: UserProfileView; saved?: boolean }
  | { type: 'notifications'; items: NotificationItem[]; unread: number }
  | { type: 'backups'; backups: Array<{ name: string; bytes: number; createdAt: string }>; dir: string; created?: string }
  | { type: 'push-key'; publicKey: string }
  | { type: 'push-devices'; devices: PushDeviceView[]; tested?: number }
  /** What a migration import produced (a preview, or what was saved and what failed). */
  | {
      type: 'workflow-import';
      agent: string;
      source: 'n8n' | 'make' | 'zapier';
      reqId?: number;
      saved: boolean;
      workflows: WorkflowView[];
      report: ImportReportView;
      errors: string[];
    }
  | { type: 'knowledge-documents'; collection: string; documents: KnowledgeDocumentView[] }
  | { type: 'knowledge-added'; collection: string; documentId: number; chunks: number; warning?: string }
  | { type: 'knowledge-results'; query: string; hits: KnowledgeHit[] }
  | { type: 'knowledge-embedded'; collection: string; count: number }
  | { type: 'workflow-run-record'; run: WorkflowRunRecord }
  | { type: 'status'; agent: string; status: AgentStatusView }
  | {
      type: 'error';
      message: string;
      /** Stable code such as E-AUTH-401, shown in the chat. */
      code?: string;
      chatId?: number;
      /** The coding session the error belongs to, when a turn of one failed. */
      codeId?: number;
      clientId?: string;
      /** The `type` of the client message that failed, when the error answers one. */
      requestType?: string;
      /** Why a search service was not saved, for a client that says it in its own words. */
      reason?: SearchFailure;
    }
  /** The push-mail watcher: watched accounts and when they were last checked. */
  | {
      type: 'mail-watch';
      accounts: MailAccountView[];
      lastCheckedAt: string | null;
      /** Set when this answers a manual `mail-watch-check`. */
      checked?: { found: number; at: string };
      /** Set when this answers a connection test. */
      test?: { id: string; ok: boolean; error?: string; message?: string };
    }
  /** Calendar push subscriptions, delta state and the poll fallback. */
  | { type: 'calendar-sync'; calendar: CalendarSyncView; saved?: boolean; error?: string; checked?: { found: number; at: string } }
  /** Google calendars of one account, for the picker. */
  | { type: 'calendar-calendars'; account: string; calendars: Array<{ id: string; summary: string; primary: boolean }>; errors: string[] }
  /** Sent by the accounts gateway to the other open devices when a new session signs in. */
  | { type: 'security-alert'; kind: 'new-signin'; at: string };

/** How a mail client opens its connection: implicit TLS, STARTTLS, or plain (never for passwords). */
export type MailSecurityMode = 'tls' | 'starttls' | 'none';

/** Receiving side of an IMAP / POP3 mailbox. Passwords live in the vault, never here. */
export interface MailIncomingSettings {
  protocol: 'imap' | 'pop3';
  host: string;
  /** 993/143 for IMAP, 995/110 for POP3; 0 picks the right one from security and protocol. */
  port: number;
  security: MailSecurityMode;
  /** Reject a certificate that does not match the host; keep true unless the server is trusted on a LAN. */
  rejectUnauthorized: boolean;
  /** Login name; usually the full address. */
  user: string;
  /** IMAP only; defaults to INBOX. */
  folder?: string;
  /** Provider search text: IMAP criteria or a simple word search. Empty = newest messages. */
  query?: string;
  /** Only messages without the Seen flag. */
  unseenOnly?: boolean;
  /** Look back this many days; 0 = no limit. */
  sinceDays?: number;
  /** Maximum messages one search returns (1-100). */
  maxMessages?: number;
  /** Mark a message seen when it is read by an agent or handled by a mail trigger. */
  markRead?: boolean;
  /** POP3: delete messages after they have been handled. */
  deleteAfterFetch?: boolean;
  /** How often the push-mail watcher checks this mailbox; 0 = use the global interval. */
  pollMinutes?: number;
  /** Socket inactivity limit in milliseconds. */
  timeoutMs?: number;
}

/** Sending side (SMTP) of an IMAP / POP3 mail account. */
export interface MailOutgoingSettings {
  host: string;
  /** 465/587/25; 0 picks the right one from security. */
  port: number;
  security: MailSecurityMode;
  rejectUnauthorized: boolean;
  /** SMTP login; empty means the incoming user. */
  user?: string;
  /** Use the receiving password for SMTP too (the usual case). */
  useIncomingPassword?: boolean;
  fromEmail: string;
  fromName?: string;
  replyTo?: string;
  timeoutMs?: number;
}

/** One mail account the hub and the core tools can use. Secrets are never part of this object. */
export type MailWatchAccount =
  | { id: string; kind: 'google'; name?: string; email?: string; query: string }
  | { id: string; kind: 'microsoft'; name?: string; email?: string; query: string }
  | {
      id: string;
      kind: 'imap' | 'pop3';
      name: string;
      email?: string;
      incoming: MailIncomingSettings;
      outgoing?: MailOutgoingSettings;
      default?: boolean;
    };

/** A mail account as the hub shows it: the settings plus which secrets are already stored. */
export type MailAccountView = MailWatchAccount & {
  /** An incoming password (or OAuth token) is stored in this machine's vault. */
  hasPassword?: boolean;
  /** An SMTP password is stored separately when it differs from the incoming one. */
  hasOutgoingPassword?: boolean;
  /** Everything needed to receive and (when configured) send is present. */
  connected?: boolean;
  createdAt?: string;
  lastCheckedAt?: string | null;
};

/** Sent by the core to the PC agent. */
export type PcRequest = {
  type: 'tool-exec';
  id: string;
  tool: string;
  input: unknown;
  traceId: string;
  thread: string;
  agent: string;
  /** Set when the call belongs to a task, so local consent can last for that task. */
  taskId?: string;
  /**
   * The call belongs to this unattended job. The PC looks up the permission its own user gave on its
   * own screen: with a live one it confines the call to the job's folder and does not ask; without one
   * it refuses anything that changes something. The id alone gives nothing.
   */
  job?: string;
  /**
   * Project roots the core approved for shell commands. The PC agent intersects them
   * with its own folder allowlist, so a request can narrow but never widen what runs.
   */
  projectRoots?: string[];
  /** Confine this call to this agent's own folder and the shared one (the PC works out the paths). */
  workspace?: string;
  /** With `workspace`: the agent's shell policy allows commands. */
  workspaceShell?: boolean;
  /** Browser tools: the agent's own browser profile; left out, the shared one. */
  browserProfile?: string;
  /** With `workspace`: the agent may read the shared folder. */
  workspaceSharedRead?: boolean;
  /**
   * With `workspace`: project folders granted to the agent. The PC checks each is inside its own
   * ALLOWED_DIRS and refuses the call when one is not: a request never widens what it allows.
   */
  workspaceFolders?: FolderGrant[];
  /**
   * The folder relative paths start from, with or without `workspace`. The PC checks it is
   * inside its own ALLOWED_DIRS and refuses the call when it is not.
   */
  workingFolder?: string;
};

/**
 * Sent by the core to the PC agent: the call with this id was aborted (the user stopped the
 * turn), so stop the work it started. A PC agent that does not know this message ignores it.
 */
export interface PcCancelRequest {
  type: 'tool-cancel';
  /** The id of the `tool-exec` request to stop. */
  id: string;
}
