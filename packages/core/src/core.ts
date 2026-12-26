import { randomUUID } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { embedMany, generateText } from 'ai';
import type { AgentEvent, CalendarChangeView, CodeJobView, ConnectorRuntime, HistoryMessage, Notification, TeamTaskView, ToolContext, WorkflowRunResult } from '@mimi/shared';
import { type AgentDefinition, AgentCatalog, saveAgent, shellPolicyOf } from './agents/loader.ts';
import type { AppSettings } from './app/app-settings.ts';
import { SecretStore } from './app/secrets.ts';
import { createAskUserTool, UserQuestions } from './chat/user-questions.ts';
import {
  type AttachmentKind,
  AttachmentStore,
  audioInstructions,
  audioPrompt,
  ingestAttachments,
  MAX_ATTACHMENT_BYTES,
  modelAnswer,
  PROMPTS,
} from './chat/attachments.ts';
import { ToolFileExecutor } from './chat/tool-files.ts';
import { codeExtensionNames, codeExtensionTools } from './chat/code-extensions.ts';
import { ChatStore, type Session } from './chat/chat-store.ts';
import { CodeSessionStore } from './chat/code-session-store.ts';
import { WorkFolders } from './chat/work-folders.ts';
import { CodeReports } from './chat/code-reports.ts';
import { CodeOrchestrator } from './chat/code-orchestrator.ts';
import { createCodeChatTools } from './chat/code-chat-tools.ts';
import { CodeJobs } from './chat/code-jobs.ts';
import { type CodeJob, CodeJobStore } from './chat/code-job-store.ts';
import { codeAgentName } from './chat/code-session-agent.ts';
import { resolveModelName } from './providers/routing.ts';
import { PlanFiles } from './chat/plan-files.ts';
import { ChatEngine } from './chat/engine.ts';
import { SentPrompts } from './chat/raw-context.ts';
import { redactText } from './workflows/redact.ts';
import { createSideTools } from './chat/side-tools.ts';
import { SideSessions } from './chat/side-sessions.ts';
import { ConnectorRegistry } from './connectors/registry.ts';
import { ConnectorRuntimeImpl } from './connectors/runtime.ts';
import { connectorSpecs } from './connectors/services/index.ts';
import { ImportedConnectors } from './connectors/imported.ts';
import { connectorTools, connectorToolsFor } from './connectors/tool-adapter.ts';
import type { ConnectorAuthResolver } from './connectors/types.ts';
import { FileSnapshots, SnapshotExecutor } from './chat/file-snapshots.ts';
import { HistoryFiles } from './chat/history-files.ts';
import { SessionFiles } from './chat/session-files.ts';
import { MemoStore, StatusStore } from './chat/state-store.ts';
import type { CoreConfig } from './config.ts';
import { type Db, openDb } from './db/db.ts';
import { MessagesRepo } from './db/messages-repo.ts';
import { ThreadRepo } from './db/thread-repo.ts';
import { GoogleAuth } from './google/auth.ts';
import { gmailListUnread, gmailMarkRead } from './google/tools.ts';
import { OAuthAccounts } from './oauth/accounts.ts';
import type { ReceiverFactory } from './oauth/callback.ts';
import { publicBaseUrl } from './oauth/callback.ts';
import { ConnectorConnections } from './oauth/connections.ts';
import { type AgentLoopDeps, runAgent, type RunInput } from './loop/agent-loop.ts';
import { ProjectRules } from './loop/project-rules.ts';
import { buildPromptVars } from './loop/prompt-vars.ts';
import { WardrobeStore } from './wardrobe/wardrobe-store.ts';
import { GalleryStore } from './gallery/gallery-store.ts';
import { BackgroundStore } from './backgrounds/background-store.ts';
import { Compactor } from './memory/compactor.ts';
import { MemoryFiles } from './memory/files.ts';
import { describeCompaction, PostTurnJobs } from './memory/post-turn.ts';
import { MemoryStore } from './memory/store.ts';
import { MemoryWriter } from './memory/writer.ts';
import { TeamBoard } from './mesh/board.ts';
import { MeshRouter } from './mesh/router.ts';
import { MicrosoftAuth } from './microsoft/auth.ts';
import { outlookListUnread, outlookMarkRead } from './microsoft/tools.ts';
import { type PermissionBroker, PermissionGate } from './permissions/gate.ts';
import { TaskRepo } from './tasks/repo.ts';
import { createDefaultRecipes } from './tasks/recipes.ts';
import { type TaskAgentStepInput, TaskRunner } from './tasks/runner.ts';
import { createTaskTools } from './tasks/tools.ts';
import { AuthStore } from './providers/auth-store.ts';
import { ChatGptPlan } from './providers/chatgpt-plan.ts';
import { CopilotPlan } from './providers/copilot-plan.ts';
import { loadCatalog, type ModelCatalog } from './providers/catalog.ts';
import { ProviderStore } from './providers/provider-store.ts';
import { RuntimeService } from './providers/runtimes/service.ts';
import { browserProfileForgetTool, WORKSPACES_DIR } from '@mimi/pc-agent';
import { AgentWorkspaces, ConfinedExecutor } from './workspaces/agent-workspaces.ts';
import { createShareTools, FileTransferStore, SHARE_TOOL_NAMES } from './workspaces/file-transfers.ts';
import { ProviderPriceCache } from './providers/price-cache.ts';
import { type ModelInfo, parseModelRef, ProviderRegistry, providerOptionsFor, userPricesFromUi } from './providers/registry.ts';
import { ModelRouter, type ModelSelection, type ModelService } from './providers/routing.ts';
import { loadSettings, type Settings } from './providers/settings.ts';
import type { SpeechVoice } from './providers/speech/voices.ts';
import { listSpeechVoices, speak, type SpeakDeps, type SpeakRequest, type SpeakResult } from './speech/speak.ts';
import { SpeechCache } from './speech/speech-cache.ts';
import { Scheduler } from './scheduler/scheduler.ts';
import { TriggerFiles } from './scheduler/trigger-files.ts';
import { type Trigger, TriggerStore } from './scheduler/triggers.ts';
import { CalendarSync } from './calendar/sync.ts';
import {
  createSkillFileTool,
  createUseSkillTool,
  skillInstructions,
  loadPersona,
  loadSkills,
  renderSkillIndex,
  type Skill,
  type SkillRunner,
} from './skills/skills.ts';
import type { ToolDefinition } from './tools/registry.ts';
import { McpSkillStore, remoteSkill } from './skills/mcp-skills.ts';
import { HookEngine } from './hooks/hooks.ts';
import { BrowserProfileExecutor, makePcRunner, type PcLink, RoutingExecutor } from './tools/executor.ts';
import { CARD_TOOL_NAMES, createToolRegistry } from './tools/index.ts';
import { createExportTools } from './tools/export-tools.ts';
import { createBrowserSecretTools } from './tools/browser-secret-tools.ts';
import { MailWatch } from './notify/mail-watch.ts';
import { ToolPool } from './tools/pool.ts';
import { McpHub } from './mcp/hub.ts';
import { createExtensionTools } from './mcp/registry-tools.ts';
import { ToolStore } from './tools/tool-store.ts';
import { UsageLogger } from './usage/logger.ts';
import { resumeWorkflow, type ResumeOutcome, type RunOptions, runWorkflow as runWorkflowNodes, runWorkflowNode, triggerItems, WorkflowState, type WorkflowRunnerDeps } from './workflows/runner.ts';
import { KnowledgeStore } from './knowledge/store.ts';
import { UserProfileStore } from './profile/user-profile.ts';
import { NotificationCenter } from './notify/notifications.ts';
import { corePushTransport, type PushInfo } from './notify/push-relay.ts';
import { loadOrCreateVapid, type VapidKeys } from './notify/web-push.ts';
import { OVERSEER_NAME } from './overseer/overseer.ts';
import { createOverseerTools } from './overseer/tools.ts';
import { VersionStore } from './overseer/versions.ts';
import { Approvals } from './workflows/approvals.ts';
import { ParkedRuns } from './workflows/parked-runs.ts';
import { allowedPath, documentText, htmlToText, kindOfFile } from './workflows/file-nodes.ts';
import { createWorkflowAuthorTools } from './workflows/author-tools.ts';
import { createWorkflowTool, workflowToolCallers } from './workflows/workflow-tools.ts';
import { WorkflowRunStore } from './workflows/run-history.ts';
import { DEFAULT_TOKEN_SECRET, TelegramHub, type TelegramListener } from './workflows/telegram.ts';
import { matchText } from './workflows/text-match.ts';
import { TriggerPool } from './workflows/trigger-pool.ts';
import {
  connectorPollResumeKey,
  connectorTriggerId,
  parseConnectorTriggerPool,
  pollConnectorTrigger,
} from './workflows/connector-triggers.ts';
import { type StoredWorkflow, WorkflowStore } from './workflows/workflow-store.ts';
import { CustomNodeStore } from './workflows/custom-nodes.ts';
import { IdempotencyStore, webhookIdempotencyKey } from './workflows/idempotency.ts';
import { RunQueue } from './workflows/run-queue.ts';
import type { FlowItem, JsonValue, WorkflowNode, WorkflowNodeTestResult, WorkflowView } from '@mimi/shared';

type RunFinish = Extract<AgentEvent, { type: 'run-finish' }>;

function envNumber(name: string, fallback: number): number {
  const value = Math.floor(Number(process.env[name]));
  return Number.isFinite(value) && value > 0 ? value : fallback;
}

export interface CoreListeners {
  /** Reminders and results of unattended work, for whoever can show them to the user. */
  notification?: (notification: Notification) => void;
  /** Events of runs nobody started interactively (scheduled agent tasks). */
  backgroundEvent?: (event: AgentEvent) => void;
  /** Something was posted into a chat outside a turn (workflow message, approval request). */
  chatChanged?: (chatId: number) => void;
  /** An agent message landed in a chat outside a turn and nobody notified the user about it yet. */
  agentPosted?: (chatId: number, agent: string, text: string) => void;
  /** An agent created, changed or deleted one of its workflows. */
  workflowChanged?: (id?: string) => void;
  /** An agent file was created or changed (by the Overseer or another tool). */
  agentsChanged?: (name?: string) => void;
  /** A custom tool or preset was added, changed or removed. */
  toolsChanged?: () => void;
  /** A custom workflow node was added, changed or removed. */
  nodesChanged?: () => void;
  /** A skill file was added, changed or removed. */
  skillsChanged?: () => void;
  /** The chat channels that read a Telegram bot. */
  telegramChannels?: () => TelegramListener[];
  /** An OAuth sign-in finished (the account now has a fresh token). */
  oauthChanged?: () => void;
  /** Calendar subscription or delta state changed (broadcast to open screens). */
  calendarChanged?: () => void;
  /** One node of the team board changed (broadcast to open screens). */
  teamTask?: (task: TeamTaskView) => void;
}

export interface CoreOptions {
  /** Connection to the PC agent; without one, `pc` tools run locally or fail as "PC offline". */
  pc?: PcLink;
  /** What the user set inside the app: connected providers, default models. */
  app?: AppSettings;
  /** Test seams. */
  settings?: Settings;
  catalog?: ModelCatalog;
  models?: ModelService;
  runtimes?: RuntimeService;
  /** Tests point connector calls at a fake fetch instead of the net-guard transport. */
  connectorFetch?: typeof fetch;
  /** Tests point the messengers somewhere else. */
  telegram?: { apiBase?: string; pollSeconds?: number; retryMs?: number };
  slack?: { apiBase?: string; retryMs?: number };
}

export interface Core {
  db: Db;
  settings: Settings;
  registry: ProviderRegistry;
  auth: AuthStore;
  /** The user's ChatGPT plan, when signed in (the `chatgpt-plan` provider). */
  chatgptPlan: ChatGptPlan;
  /** The user's GitHub Copilot plan, when signed in (the `github-copilot` provider). */
  copilotPlan: CopilotPlan;
  /** Connected providers as syncable files under `providers/`. */
  providers: ProviderStore;
  /** Prices/limits providers reported over their APIs, cached in the user's data folder. */
  providerPricing: ProviderPriceCache;
  /** Agent CLIs and local model servers on this machine. */
  runtimes: RuntimeService;
  /** Per-agent folders (`workspace: private`). */
  workspaces: AgentWorkspaces;
  /** The manifest of files agents handed each other. */
  fileTransfers: FileTransferStore;
  agents: AgentCatalog;
  /** Name of the agent used when none is given; null while no agent exists. */
  defaultAgentName(): string | null;
  models: ModelService;
  /** The shared speech pipeline: the text_to_speech tool and POST /api/speech both use it. */
  speech: {
    speak(request: SpeakRequest): Promise<SpeakResult>;
    voices(request: { agent?: string; model?: string }): Promise<{ model: string; voices: SpeechVoice[] }>;
  };
  memory: MemoryStore;
  chats: ChatStore;
  /** The coding sessions of the Workspace window (not chats). */
  codeSessions: CodeSessionStore;
  /** The folders of coding work, on whichever computer the code tools run. */
  workFolders: WorkFolders;
  /** Coding work a chat hands out, and its reports. */
  code: CodeOrchestrator;
  /** Unattended coding jobs. */
  codeJobs: CodeJobs;
  jobView: (job: CodeJob) => CodeJobView;
  /** The plan files of Code sessions. */
  planFiles: PlanFiles;
  /** Runs a message sent to a chat: session, attachments, who answers whom. */
  engine: ChatEngine;
  /** Side sessions (ห้องลูก): rooms nested under a main session, opened and finished from a direct chat. */
  sideSessions: SideSessions;
  status: StatusStore;
  memos: MemoStore;
  /** The outfit pool; `{{id}}` in a prompt expands to the outfit. */
  wardrobe: WardrobeStore;
  /** Backdrops for the chat stage and which one each agent uses. */
  backgrounds: BackgroundStore;
  /** The situation gallery of each agent. */
  gallery: GalleryStore;
  attachments: AttachmentStore;
  /** The skill hub as it is on disk right now, with the approved skills of MCP servers. */
  skills(): Skill[];
  /** The same without the MCP ones: the names that are the user's own (or ship with the app). */
  localSkills(): Skill[];
  /** The MCP servers, custom tools, plugins and skills a coding session may use now. */
  codeExtensions(): { extensions: string[]; skills: string[] };
  /** Skills MCP servers offer, and the user's approvals of them. */
  mcpSkills: McpSkillStore;
  /** Lifecycle hooks (`user/hooks.json`): the management screen reads and replaces the whole list. */
  hooks: HookEngine;
  /** Starts or stops reading bots after the Telegram listeners changed. */
  syncTelegram(): void;
  /** Deletes an agent's own browser profile (logins, cookies) from the computer that has it. */
  forgetBrowserProfile(profile: string): Promise<void>;
  /** Text without the vault's values and without what looks like a key or a token. */
  redact(text: string): string;
  /** The card tools this agent gets at run time without having them in its list (none once the person chose). */
  addedCardTools(agent: AgentDefinition): string[];
  /** The tool pool: built-in tools, custom tools and their presets. */
  tools: ToolPool;
  /** Native connector specs and calls (Slack in Phase 0). */
  connectors: ConnectorRuntime;
  /** Connectors imported from OpenAPI documents (`user/connectors/imported`). */
  importedConnectors: ImportedConnectors;
  /** API keys entered in the app; machine-local. */
  secrets: SecretStore;
  /** Workflows and their schedules. */
  workflows: WorkflowStore;
  /** Custom workflow nodes made by the user or the AI Overseer (`user/nodes`). */
  customNodes: CustomNodeStore;
  /** Trigger types a workflow can pick from; user-defined ones live under triggers/pool. */
  triggerPool: TriggerPool;
  /** Past runs of every workflow, with node input/output. */
  workflowRuns: WorkflowRunStore;
  /** FIFO workflow runs with per-agent and per-workflow limits. */
  workflowQueue: RunQueue;
  /** Bounded webhook dedupe that survives a restart. */
  idempotency: IdempotencyStore;
  /** Workflow runs paused at an approval or a long wait. */
  parkedRuns: ParkedRuns;
  /** Finishes a paused run now (tests; normally the answer or the timer does it). */
  resumeParked(runId: number, outcome: ResumeOutcome): Promise<WorkflowRunResult | undefined>;
  /** Files as they were before agents wrote them (restored on rewind). */
  fileSnapshots: FileSnapshots;
  /** First-class tasks and their receipts. */
  tasks: TaskRepo;
  /** Runs deterministic recipes (Sprint 1: file-organizer). */
  taskRunner: TaskRunner;
  /** Estimated model spending since midnight (configured zone). */
  spentToday(): number;
  /** True when some of today's calls had no known price, so `spentToday` is incomplete. */
  spentTodayIncomplete(): boolean;
  /** Stored notifications and the browsers they are pushed to. */
  notifications: NotificationCenter;
  /** Which native push services work from here (own keys or the gateway's relay) and the WNS remote id. */
  pushInfo(): Promise<PushInfo>;
  /** Stores a notification in the inbox, pushes it and hands it to the live clients. */
  notify(notification: Notification): void;
  /** Watches Gmail / Outlook / IMAP / POP3 for new mail and raises a notification per message. */
  mailWatch: MailWatch;
  /** Google / Outlook calendar push subscriptions with a 15-minute delta poll. */
  calendarSync: CalendarSync;
  /** The quick tunnel's address came or went; calendar push follows it unless an address is configured. */
  setTunnelUrl(url: string | null): void;
  /** The user's profile fields; each agent sees the ones shared with it. */
  profile: UserProfileStore;
  /** Knowledge bases searched by agents (knowledge_search) and workflows. */
  knowledge: KnowledgeStore;
  /** Adds a document to a knowledge base from typed text, a file in the allowed folders, a URL or an uploaded attachment. */
  addKnowledge(
    collection: string,
    input: { title?: string; text?: string; path?: string; url?: string; attachmentId?: string },
  ): Promise<import('@mimi/shared').KnowledgeAddResult>;
  /** Approval requests workflows are waiting on. */
  approvals: Approvals;
  /** Questions agents are waiting for the user to answer (`ask_user`). */
  userQuestions: UserQuestions;
  /** Bots polled for Telegram-triggered workflows. */
  telegram: TelegramHub;
  /**
   * Workflows whose chat trigger matches a message the user sent in a direct chat.
   * `consumed` means the agent should not answer it; `run` starts the workflows.
   */
  /** Workflows a chat message (and its files) starts; `consumed` = the agent stays quiet. */
  chatTriggers(chatId: number, text: string, attachmentIds?: string[]): { consumed: boolean; run(): void };
  /** Stores a user message in a chat without an agent turn (a chat trigger took it); `sessionId` posts into that exact session instead of the current main one. */
  postUserMessage(chatId: number, text: string, attachmentIds?: string[], sessionId?: number): { sessionId: number; id: number; createdAt: string };
  /** Copies a session's messages into a new one (optionally up to `messageId`), nested under the original. */
  forkSession(sessionId: number, messageId?: number): Session;
  /** The file a thread's messages are mirrored to (`history/<thread>.jsonl`). */
  historyFile(thread: string): string;
  /** Runs a workflow by hand with optional input; returns every node's input and output. */
  runWorkflow(agent: string, name: string, input?: JsonValue, options?: { pins?: boolean; eventId?: string }): Promise<WorkflowRunResult>;
  /** Runs again from one node with the input it got in a stored run; earlier nodes keep that run's outputs. */
  runWorkflowFrom(agent: string, name: string, nodeId: string, runId: number): Promise<WorkflowRunResult>;
  /** Runs one node alone with sample items (the editor's per-node test). */
  testWorkflowNode(workflow: WorkflowView, node: WorkflowNode, input: FlowItem[]): Promise<WorkflowNodeTestResult>;
  /** Keeps the workflow's schedule in step with its trigger settings. */
  syncWorkflowSchedule(workflow: StoredWorkflow): void;
  clearWorkflowSchedule(id: string): void;
  google: GoogleAuth;
  microsoft: MicrosoftAuth;
  /** Every OAuth account: list, add, connect, remove, choose the default. */
  oauth: OAuthAccounts;
  /** The server's hosted OAuth callback receiver, set after start; absent on a computer. */
  setOAuthReceiver(receiver?: ReceiverFactory): void;
  /** Starts one account's sign-in and returns the URL the user has to open. */
  startOAuth(accountId: string): Promise<{ url: string }>;
  /** Native connector credentials (API key, bot token, PAT and OAuth2 refresh). */
  connections: ConnectorConnections;
  compactor: Compactor;
  jobs: PostTurnJobs;
  mesh: MeshRouter;
  /** The durable team work board (plan 2026-12-01, item 1). */
  teamBoard: TeamBoard;
  triggers: TriggerStore;
  scheduler: Scheduler;
  deps: AgentLoopDeps;
  /** Recent model calls, for the "which model answered" audit in clients. */
  usage: UsageLogger;
  listeners: CoreListeners;
  /** One user turn: compaction check, the agent run (and any handoffs), then the background jobs. */
  runTurn(input: RunInput): AsyncGenerator<AgentEvent>;
  /** Fires a trigger now (the "run" button, or a webhook call). */
  fire(id: number, payload?: string): Promise<string>;
  /** The spoken messages of the user's thread, for chat clients. */
  history(beforeId?: number, limit?: number): HistoryMessage[];
  /** Waits for background jobs, stops the scheduler and closes the database. */
  close(): Promise<void>;
}

const USER_THREAD = 'main';

/** The tools the nested developer agent may use; no deletion, no untrusted content. */
const DEVELOPER_TASK_TOOLS = [
  'workspace_info',
  'workspace_create',
  'workspace_run',
  'workspace_checkpoint',
  'workspace_diff',
  'list_dir',
  'file_info',
  'find_files',
  'grep',
  'read_file',
  'write_file',
  'edit_file',
  'apply_patch',
  'git_status',
  'git_diff',
  'git_log',
];

/** Wires the core services together. Each front end (CLI, WebSocket server) brings its own broker. */
/**
 * Whether a message's files suit a chat trigger: `any`, `none` (text only), `some`
 * (at least one file) or one kind (at least one image / audio / video / other file).
 */
export function filesMatch(rule: string, kinds: AttachmentKind[]): boolean {
  switch (rule) {
    case 'none':
      return kinds.length === 0;
    case 'some':
      return kinds.length > 0;
    case 'image':
    case 'audio':
    case 'video':
    case 'file':
      return kinds.includes(rule);
    default:
      return true;
  }
}

export async function createCore(
  config: CoreConfig,
  broker: PermissionBroker,
  options: CoreOptions = {},
): Promise<Core> {
  const settings = options.settings ?? loadSettings(config.settingsPath);
  const catalog =
    options.catalog ??
    (await loadCatalog({
      cachePath: config.catalogCachePath,
      offline: config.catalogOffline,
      url: config.catalogUrl,
    }));
  const auth = new AuthStore(config.authPath);
  const providerStore = new ProviderStore(config.providersDir);
  const providerPricing = new ProviderPriceCache(config.providerPricingPath);
  const chatgptPlan = new ChatGptPlan(path.join(path.dirname(config.authPath), 'chatgpt-plan.json'));
  const copilotPlan = new CopilotPlan(path.join(path.dirname(config.authPath), 'copilot-plan.json'));
  const runtimes = options.runtimes ?? new RuntimeService({ dir: config.runtimesDir, cwd: () => config.allowedDirs[0]! });
  const registry = new ProviderRegistry(catalog, settings.provider, process.env, {
    auth,
    chatgptPlan,
    copilotPlan,
    runtimeModel: (providerId, modelId) => runtimes.model(providerId, modelId),
    claudeProvider: () => runtimes.claudeProvider(),
    // Provider files win over the legacy app-settings store.
    extra: () => ({ ...(options.app?.providerDefs() ?? {}), ...providerStore.defs() }),
    listed: () => ({ ...(options.app?.listedModels() ?? {}), ...providerStore.listed() }),
    // Prices, by priority: what the user typed (shared `ui` settings) > what the provider's
    // own API reported (cached in the user's data) > the public models.dev catalog.
    userPrices: () => userPricesFromUi(options.app?.ui ?? {}),
    providerPricing: () => providerPricing.all(),
  });
  // Defaults chosen in the app sit on top of the settings file.
  const modelDefaults = (): ModelSelection & { model: string } => ({
    model: settings.model,
    small_model: settings.small_model,
    vision_model: settings.vision_model,
    transcript_model: settings.transcript_model,
    web_model: settings.web_model,
    image_model: settings.image_model,
    speech_model: settings.speech_model,
    // A voice id, not a model: it rides beside the speech model everywhere the choice is sent.
    speech_voice: settings.speech_voice,
    video_model: settings.video_model,
    ...options.app?.defaults,
  });
  const models =
    options.models ??
    new ModelRouter(modelDefaults, registry, () => options.app?.presets ?? {});
  models.failover?.configure(options.app?.fallback.models ?? [], (options.app?.fallback.cooldownSeconds ?? 60) * 1000);

  const db = openDb(config.dbPath);
  const messages = new MessagesRepo(db);
  const threads = new ThreadRepo(db);
  const usage = new UsageLogger(db);
  const memory = new MemoryStore(db, { profileMaxChars: settings.memory.profile_max_chars });
  const agents = new AgentCatalog(config.agentsDir);
  const chats = new ChatStore(db);
  const codeSessions = new CodeSessionStore(db);
  const workFolders = new WorkFolders({ ...(options.pc ? { pc: options.pc } : {}), localPcTools: config.localPcTools, allowedDirs: config.allowedDirs, projectRoots: config.projectRoots });
  const planFiles = new PlanFiles(config.planDir);
  const status = new StatusStore(db);
  const memos = new MemoStore(db);
  const wardrobe = new WardrobeStore(config.wardrobeDir, () => agents.allNames());
  const backgrounds = new BackgroundStore(config.backgroundsDir);
  const gallery = new GalleryStore(config.agentsDir);
  const workspaces = new AgentWorkspaces({
    base: () => config.allowedDirs[0]!,
    declared: (name) => {
      const agent = agents.get(name);
      return {
        private: agent.workspace === 'private',
        shell: shellPolicyOf(agent),
        sharedRead: agent.sharedFolder === 'read',
        folders: agent.folders ?? [],
        ...(agent.workingFolder ? { workingFolder: agent.workingFolder } : {}),
        ...(agent.requiresFolder ? { requiresFolder: agent.requiresFolder } : {}),
      };
    },
    allowedDirs: () => config.allowedDirs,
    pcOnline: () => options.pc?.online === true,
    agentsDir: config.agentsDir,
    protectedDirs: [config.agentsDir, config.dataDir, config.skillsDir, config.workflowsDir, config.toolsDir, config.nodesDir, config.providersDir, config.triggersDir],
  });
  const attachments = new AttachmentStore(db, config.filesDir, {
    // A cloud user's disk is bounded: the settings screen owns this number. It counts chat
    // media only (which expires); pictures and models the user keeps have their own quota.
    quotaBytes: () => options.app?.storage.mediaQuotaBytes ?? 0,
  });

  // The database stays the source of truth; the mirrors under `user/sessions`,
  // `user/memory` and `user/history` keep it readable, syncable and easy to back up.
  // A failed mirror write must never stop the app, so every one is best-effort.
  const memoryFiles = new MemoryFiles(config.memoryDir);
  const sessionFiles = new SessionFiles(config.sessionsDir);
  const historyFiles = new HistoryFiles(config.historyDir);
  const mirror = (job: () => void) => {
    try {
      job();
    } catch {
      // keep going on the database alone
    }
  };
  memory.onChange = (entry) => mirror(() => memoryFiles.write(entry));
  memory.onDelete = (path) => mirror(() => memoryFiles.remove(path));
  chats.onChange = () => mirror(() => sessionFiles.sync(chats));
  messages.onAppend = (message) => mirror(() => historyFiles.append(message));
  // Files dropped into `user/memory` by hand are imported once, then kept in step.
  const knownMemory = new Set(memory.list().map((entry) => entry.path));
  let memoryImported = 0;
  for (const path of memoryFiles.paths()) {
    if (knownMemory.has(path)) continue;
    const imported = memoryFiles.read(path);
    if (!imported?.content) continue;
    try {
      memory.write({ path, description: imported.description, content: imported.content });
      memoryImported++;
    } catch {
      // an invalid path or oversized content: leave the file as it is
    }
  }
  mirror(() => memoryFiles.sync(memory.list()));
  mirror(() => sessionFiles.sync(chats));
  mirror(() => historyFiles.sync(messages));
  // The app's settings screen may override mimi.json, and the change applies to the next message.
  const sessionIdleMs = () => (options.app?.session.idleMinutes ?? settings.session.idle_minutes) * 60_000;
  const compactAtTokens = () => options.app?.session.compactAtTokens ?? 0;
  // With a size to compact at, a long session is summarized in place instead of moving to a new one.
  const sessionMaxTokens = () => (compactAtTokens() > 0 ? 0 : (options.app?.session.maxTokens ?? settings.session.max_tokens));
  /** The agent that answers when a client names none: the configured one, else the first normal agent. */
  const defaultAgentName = (): string | null => {
    const names = agents.names();
    const normal = names.filter((name) => name !== OVERSEER_NAME);
    if (settings.default_agent !== OVERSEER_NAME && names.includes(settings.default_agent)) return settings.default_agent;
    return normal[0] ?? (names.includes(OVERSEER_NAME) ? OVERSEER_NAME : null);
  };
  const secrets = new SecretStore(config.secretsPath);
  /** Vault values and the keys of the tools, so a run history or debug line never stores one in clear text. */
  const secretValues = (): string[] =>
    [...secrets.names().map((name) => secrets.get(name)), ...(options.app?.toolKeyValues() ?? [])]
      .filter((value): value is string => typeof value === 'string' && value.length >= 4);
  // Every OAuth account keeps its own client and refresh token; the old single-account
  // credentials in the environment become an account once, on first start.
  const oauth = new OAuthAccounts({
    dir: config.oauthDir,
    secrets,
    env: process.env,
    legacyTokenFiles: { google: config.googleTokenPath, microsoft: config.microsoftTokenPath },
  });
  const googleFor = (account?: string) => oauth.google(account);
  const microsoftFor = (account?: string) => oauth.microsoft(account);
  const triggers = new TriggerStore(db, () => config.timezone);
  // The database schedules; the files under `triggers/` mirror it so a synced folder
  // carries reminders and webhooks to another machine.
  const triggerFiles = new TriggerFiles(config.triggersDir);
  triggers.onChange = (trigger) => triggerFiles.write(trigger);
  triggers.onDelete = (id) => triggerFiles.remove(id);
  const triggerSync = triggerFiles.reconcile(triggers);
  const listeners: CoreListeners = {};
  const teamBoard = new TeamBoard(db, (task) => listeners.teamTask?.(task));
  const pausedTeamTasks = teamBoard.reconcile();
  if (pausedTeamTasks > 0) console.error(`team: paused ${pausedTeamTasks} task(s) left running by the last shutdown; resume or cancel them.`);
  const mesh = new MeshRouter({ db, agents, messages, settings: settings.mesh, compactAtTokens });
  mesh.attachBoard(teamBoard);
  // Filled by the server when it runs on a public address; a computer uses a loopback port.
  let oauthReceiver: ReceiverFactory | undefined;

  async function startOAuthAccount(accountId: string): Promise<{ url: string }> {
    const flow = await oauth.startConnect(accountId, oauthReceiver);
    // The user finishes in a browser; keep the receiver alive and refresh the screens after.
    flow.done.then(
      () => {
        oauth.reset(accountId);
        listeners.oauthChanged?.();
        // A newly connected calendar account gets its subscription and baseline now,
        // not at the next 15-minute tick.
        void calendarSync.tick().catch((error: Error) => console.error(`calendar sync after connect: ${error.message}`));
      },
      (error: Error) => console.error(`oauth ${accountId} failed: ${error.message}`),
    );
    return { url: flow.url };
  }

  // The persona is read once per start. Skills are read on demand, so one added in the app
  // works right away; a file broken by hand must not stop every agent, so the last good
  // list is kept. The index only changes when a skill does, which keeps the prefix cacheable.
  let knownSkills = loadSkills(config.skillsDir);
  /** Skills in the user's folder and the ones that ship with the app. */
  const localSkills = (): Skill[] => {
    try {
      knownSkills = loadSkills(config.skillsDir);
    } catch {
      // keep the last list that loaded
    }
    return knownSkills;
  };
  /** Set once the MCP hub exists, further down. */
  let mcpSkills: McpSkillStore | undefined;
  /** Those, plus the approved skills of MCP servers; a name of the user's own always wins. */
  const currentSkills = (): Skill[] => {
    const local = localSkills();
    if (!mcpSkills) return local;
    const remote = mcpSkills.usable(new Set(local.map((skill) => skill.name)));
    if (remote.length === 0) return local;
    return [...local, ...remote.map((entry) => remoteSkill(mcpSkills!, entry))].sort((a, b) => a.name.localeCompare(b.name));
  };
  const skillsOf = (agent: { skills: string[] }) =>
    currentSkills().filter((skill) => agent.skills.includes(skill.name));
  const persona = loadPersona(config.personaPath);
  /** AGENTS.md / CLAUDE.md / .mimi/rules.md of the folders an agent may work in, into every prompt. */
  const projectRules = new ProjectRules();
  const profile = new UserProfileStore(config.userProfilePath, config.userProfileLocalPath);

  /** Start of today in the configured zone, as a UTC timestamp (for "spent today"). */
  const startOfToday = (): string => {
    const now = new Date();
    const parts = new Intl.DateTimeFormat('en-CA', { timeZone: config.timezone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' }).formatToParts(now);
    const get = (type: string) => Number(parts.find((part) => part.type === type)?.value ?? 0);
    const elapsed = ((get('hour') * 60 + get('minute')) * 60 + get('second')) * 1000 + now.getMilliseconds();
    return new Date(now.getTime() - elapsed).toISOString();
  };
  const spentToday = () => usage.spentSince(startOfToday());
  const spentTodayIncomplete = () => usage.spentSinceDetailed(startOfToday()).incomplete;
  let budgetNoticeDay = '';
  let incompleteNoticeDay = '';
  /** A message when today's spending reached the limit set in Settings. */
  const budgetCheck = (): string | null => {
    const limit = options.app?.preferences.dailyBudgetUsd;
    if (!limit || limit <= 0) return null;
    const detailed = usage.spentSinceDetailed(startOfToday());
    const spent = detailed.total;
    const incompleteNote = detailed.incomplete
      ? ` Some of today's calls have no known price (ไม่ทราบราคา — ค่าใช้จ่ายไม่ครบ, ${detailed.unknownCalls} call(s)), so this total is incomplete.`
      : '';
    if (spent < limit) {
      // Not over the limit — but never silently pretend the incomplete total is the whole spend.
      const day = startOfToday();
      if (detailed.incomplete && incompleteNoticeDay !== day) {
        incompleteNoticeDay = day;
        notify({
          kind: 'info',
          title: 'ค่าใช้จ่ายวันนี้ยังนับไม่ครบ',
          body: `ใช้ไป ${spent.toFixed(2)} จากงบ ${limit.toFixed(2)} — แต่บางการเรียกไม่ทราบราคา (${detailed.unknownCalls} ครั้ง) จึงอาจเลยงบแล้วโดยไม่รู้ตัว ใส่ราคาของโมเดลที่หน้า Hub → โมเดลได้`,
        });
      }
      return null;
    }
    const day = startOfToday();
    if (budgetNoticeDay !== day) {
      budgetNoticeDay = day;
      notify({ kind: 'info', title: 'ถึงงบรายวันแล้ว', body: `ใช้ไป ${spent.toFixed(2)} จากงบ ${limit.toFixed(2)} — หยุดเรียก model จนถึงพรุ่งนี้ (ปรับได้ที่ ตั้งค่า)${incompleteNote}` });
    }
    return `Today's spending limit is reached (${spent.toFixed(2)} of ${limit.toFixed(2)}).${incompleteNote} Raise it in Settings, or wait until tomorrow.`;
  };

  // Made speech audio, under the machine-local data folder: a repeated request is free
  // for a day and never logged as usage.
  const speechCache = new SpeechCache(path.join(config.dataDir, 'speech-cache'));
  const speakDeps: SpeakDeps = {
    models,
    modelsOf: (agent) => agents.get(agent).models,
    usage,
    budgetCheck: () => budgetCheck(),
    appSelection: modelDefaults,
    defaultAgent: defaultAgentName,
    cache: speechCache,
  };
  const speech = {
    speak: (request: SpeakRequest) => speak(speakDeps, request),
    voices: (request: { agent?: string; model?: string }) =>
      listSpeechVoices(
        { models, registry, modelsOf: (agent) => agents.get(agent).models, defaultAgent: defaultAgentName },
        request,
      ),
  };

  const knowledge = new KnowledgeStore(db, async (model, texts, signal) => {
    const overBudget = budgetCheck();
    if (overBudget) throw new Error(overBudget);
    const ref = parseModelRef(model);
    const startedAt = Date.now();
    const { embeddings, usage: used } = await embedMany({
      model: await registry.embeddingModel(ref),
      values: texts,
      maxParallelCalls: 2,
      abortSignal: signal,
    });
    // The catalog rarely prices embedding models: log the tokens, cost when known.
    let info: ModelInfo;
    try {
      info = registry.info(ref);
    } catch {
      info = { ref, name: ref.model, npm: '', baseURL: undefined, contextLimit: 0, outputLimit: undefined, cost: null, imageInput: false, toolCall: false, textOutput: false, options: {} };
    }
    usage.logCall({ runId: null, traceId: randomUUID(), agent: 'knowledge', kind: 'embedding', model: info, inputTokens: used?.tokens ?? 0, outputTokens: 0, cachedTokens: 0, cacheWriteTokens: 0, durationMs: Date.now() - startedAt });
    return embeddings;
  });

  /** A broken profile file must not stop the agents: it is left out of the prompt and logged. */
  const profileBlock = (agentName: string): string => {
    try {
      return profile.render(agentName);
    } catch (error) {
      console.error(`profile: ${(error as Error).message}`);
      return '';
    }
  };

  const connectorRegistry = new ConnectorRegistry(connectorSpecs);
  // OpenAPI imports join the 50 native connectors; a broken file is skipped, never fatal.
  const importedConnectors = new ImportedConnectors({
    dir: path.join(config.userDir, 'connectors', 'imported'),
    registry: connectorRegistry,
    nativeKeys: connectorSpecs.map((spec) => spec.key),
  });
  for (const error of importedConnectors.load()) console.error(`imported connector skipped: ${error}`);
  const connections = new ConnectorConnections({
    dir: config.oauthDir,
    registry: connectorRegistry,
    secrets,
    ...(options.connectorFetch ? { fetchFn: options.connectorFetch } : {}),
  });
  // Google connectors reuse the OAuth accounts (and their refresh tokens); every other
  // service reads a connector connection, with the old vault/env names as a fallback.
  const connectorAuth: ConnectorAuthResolver = {
    async resolve(connector, account) {
      const spec = connectorRegistry.get(connector);
      if (!spec) return undefined;
      if (spec.auth.kind === 'oauth2' && spec.auth.extra?.provider === 'google') {
        return { accessToken: await oauth.google(account).accessToken() };
      }
      return connections.resolve(connector, account);
    },
  };
  const connectors = new ConnectorRuntimeImpl({
    registry: connectorRegistry,
    auth: connectorAuth,
    retries: 1,
    ...(options.connectorFetch ? { fetchFn: options.connectorFetch } : {}),
  });

  // Assigned just below; tool calls only happen after this core is built.
  let mailWatch: MailWatch;

  /** Posts into an agent's chat and raises one inbox notification; shared by tools and workflows. */
  const notifyUser = (agent: string, message: string, title?: string): { chatId?: number } => {
    const { chatId } = postAs(agent, message, `notify:${randomUUID()}`);
    const name = agents.names().includes(agent) ? agents.get(agent).displayName || agent : agent;
    notify({ kind: 'message', title: title ?? name, body: message, agent, ...(chatId !== undefined ? { chatId } : {}) });
    if (chatId !== undefined) listeners.chatChanged?.(chatId);
    return { chatId };
  };

  /** Filled in once `deps` exists below; `ask_web`'s sub-turn reads it at call time. */
  let agentLoopDeps: AgentLoopDeps | undefined;
  const tools = createToolRegistry({
    planWrite: { files: planFiles, sessions: codeSessions },
    pcOnline: () => options.pc?.online === true,
    searchServices: () => options.app?.searchServices ?? [],
    mail: () => mailWatch,
    notifyUser,
    gallery,
    knowledge,
    profile,
    media: {
      attachments,
      models,
      usage,
      modelsOf: (agent) => agents.get(agent).models,
      budgetCheck: () => budgetCheck(),
      speech: speakDeps,
    },
    // The web digest model (WP5 5c) shares the media wiring, plus the trace budget: every
    // web-model call charges the trace it ran in, like a chat round (E-BUDGET counts both).
    web: {
      models,
      usage,
      modelsOf: (agent) => agents.get(agent).models,
      budgetCheck: () => budgetCheck(),
      chargeTrace: (traceId, tokens) => mesh.budgetFor(traceId).charge(tokens),
    },
    // ask_web (WP5 5d) runs its hand-less sub-turn on these loop deps and charges the
    // caller's trace budget, so web and chat spending share one cap.
    askWeb: {
      baseDeps: () => {
        if (!agentLoopDeps) throw new Error('ask_web is not ready yet: the agent loop is still starting.');
        return agentLoopDeps;
      },
      budgetFor: (traceId) => mesh.budgetFor(traceId),
    },
    // Agents read PDFs / images / Excel / text in the allowed folders (e.g. saved mail attachments).
    readDocument: async (requested, agentName, allowedDirs) => {
      const file = allowedPath(requested, allowedDirs);
      return documentText(file, (data, mime, name) => workflowRunner.readMedia!({ agent: agentName, data, mime, name, instruction: '' }));
    },
    memory,
    messages,
    triggers,
    agents,
    google: googleFor(),
    microsoft: microsoftFor(),
    googleFor,
    microsoftFor,
    skills: currentSkills,
    skillAuthor: {
      skills: currentSkills,
      skillsDir: config.skillsDir,
      attach: (agent, skill) => {
        const current = agents.get(agent);
        if (current.skills.includes(skill)) return;
        saveAgent(config.agentsDir, { ...current, skills: [...current.skills, skill] });
        listeners.agentsChanged?.(agent);
      },
      changed: () => listeners.skillsChanged?.(),
    },
    chats,
    status,
    memos,
    timezone: () => config.timezone,
  }).register(
    // Imported connectors add their own tools below (`attach`), so one that clashes is dropped alone.
    ...connectorTools(connectorRegistry, connectors).filter((tool) => !importedConnectors.has(tool.connector)),
    // Word / PDF export of the agent's answers, into the working folder.
    ...createExportTools({ workDir: config.allowedDirs[0] ?? path.join(config.rootDir, 'workspace') }),
    // Passwords and card data come from the vault and need the user's approval every time.
    ...createBrowserSecretTools({
      secret: (name) => secrets.get(name),
      ...(options.pc ? { pc: options.pc } : {}),
      localPcTools: config.localPcTools,
    }),
  );
  for (const error of importedConnectors.attach({
    toolTaken: (name) => tools.get(name) !== undefined,
    addTools: (spec) => {
      const added = connectorToolsFor(spec, connectors);
      const clash = added.find((tool) => tools.get(tool.name));
      if (clash) throw new Error(`tool "${clash.name}" already exists`);
      tools.register(...added);
    },
    removeTools: (spec) => {
      tools.unregister(...spec.operations.map((operation) => `${spec.key}_${operation.key}`));
    },
  })) {
    console.error(`imported connector skipped: ${error}`);
  }
  const toolStore = new ToolStore(config.toolsDir);
  const pcRunner = makePcRunner(options.pc, config.localPcTools);
  const mcp = new McpHub({
    pc: pcRunner,
    configPath: path.join(config.toolsDir, 'mcp', 'servers.json'),
    cachePath: path.join(config.dataDir, 'mcp-tools.json'),
    secret: (name) => secrets.get(name) ?? process.env[name],
    // A new skill list can end an approval or offer a new skill: the screens read it again.
    skillsChanged: () => listeners.skillsChanged?.(),
  });
  mcpSkills = new McpSkillStore(path.join(config.toolsDir, 'mcp', 'skills.json'), mcp);
  const toolPool = new ToolPool(tools, toolStore, secrets, mcp, pcRunner);
  // A quiet health check keeps an unreachable MCP server from looking alive forever.
  const mcpHealthTimer = setInterval(() => void mcp.healthCheck(), 15 * 60_000);
  mcpHealthTimer.unref?.();
  const workflows = new WorkflowStore(config.workflowsDir);
  const customNodes = new CustomNodeStore(config.nodesDir);
  /** Old prompts and custom tools, so the Overseer can undo its own writes. */
  const overseerVersions = new VersionStore(path.join(config.userDir, 'snapshots'));
  const triggerPool = new TriggerPool(path.join(config.triggersDir, 'pool'), () => connectorRegistry.list());
  const workflowState = new WorkflowState(config.workflowStatePath);
  const workflowRuns = new WorkflowRunStore(db);
  const workflowQueue = new RunQueue({
    globalConcurrency: envNumber('MIMI_WORKFLOW_CONCURRENCY', 8),
    perAgent: envNumber('MIMI_WORKFLOW_AGENT_CONCURRENCY', 4),
    perWorkflow: envNumber('MIMI_WORKFLOW_RUN_CONCURRENCY', 1),
  });
  const idempotency = new IdempotencyStore({
    file: path.join(path.dirname(config.workflowStatePath), 'workflow-idempotency.json'),
  });
  const workflowNodeTimeoutMs = envNumber('MIMI_WORKFLOW_NODE_TIMEOUT_MS', 0) || undefined;
  const workflowRunTimeoutMs = envNumber('MIMI_WORKFLOW_RUN_TIMEOUT_MS', 0) || undefined;
  let vapid: VapidKeys | undefined;
  const pushTransport = corePushTransport(config.nativePush, config.token);
  const notifications = new NotificationCenter(db, {
    vapid: () => (vapid ??= loadOrCreateVapid(config.pushKeysPath)),
    subject: config.pushContact,
    preferences: () => options.app?.preferences ?? {},
    timezone: () => config.timezone,
    log: (message) => console.error(message),
    native: pushTransport,
  });
  /** Every notification is kept (inbox) and pushed, then handed to whoever shows it live. */
  const notify = (notification: Notification) => {
    const item = notifications.add(notification);
    // A muted agent still lands in the inbox, but no live toast, chime or push.
    if (!notifications.muted(notification.agent)) listeners.notification?.({ ...notification, id: item.id });
  };
  const codeReports: CodeReports = new CodeReports({
    chats,
    messages,
    busy: (chatId): boolean => code.host?.chatBusy(chatId) ?? false,
    changed: (chatId) => listeners.chatChanged?.(chatId),
    notify: (chatId, agent, title, body) => notify({ kind: 'message', title, body, agent, ...(chatId !== undefined ? { chatId } : {}) }),
  });
  const code: CodeOrchestrator = new CodeOrchestrator(codeSessions, codeReports);
  const codeJobStore: CodeJobStore = new CodeJobStore(db);
  const codeJobs: CodeJobs = new CodeJobs({
    store: codeJobStore,
    sessions: codeSessions,
    reports: codeReports,
    pc: options.pc,
    allowedDirs: config.allowedDirs,
    usageOf: (agent) => usage.totalsOf(agent),
    host: () => code.host,
  });
  const jobView = (job: CodeJob): CodeJobView => {
    const spent = codeJobs.spent(job);
    return {
      id: job.id,
      title: job.title,
      folder: job.folder,
      state: job.state,
      phase: job.phase,
      reason: job.reason,
      round: job.progress.round,
      tokens: spent.tokens,
      maxTokens: job.spec.maxTokens,
      costUsd: spent.costUsd,
      maxUsd: job.spec.maxUsd,
      codeId: job.progress.coderId,
      createdAt: job.createdAt,
      updatedAt: job.updatedAt,
    };
  };
  // A broken agent file is skipped, so the person has to be told which one and why.
  agents.reportTo(({ name, message }) => {
    console.warn(`agent "${name}" skipped: ${message}`);
    notify({ kind: 'info', title: `ไฟล์ของ agent "${name}" เสีย — ข้าม agent นี้จนกว่าจะแก้`, body: message });
  });
  /** New mail in the watched accounts arrives as inbox notifications (push mail). */
  mailWatch = new MailWatch({
    dir: config.dataDir,
    // `mail-watch.<id>` is the name earlier versions used; it stays readable.
    password: (accountId) => secrets.get(`mail.${accountId}.password`) ?? secrets.get(`mail-watch.${accountId}`),
    setPassword: (accountId, value) => {
      if (value) secrets.set(`mail.${accountId}.password`, value);
      else {
        secrets.remove(`mail.${accountId}.password`);
        secrets.remove(`mail-watch.${accountId}`);
      }
    },
    smtpPassword: (accountId) => secrets.get(`mail.${accountId}.smtp_password`),
    setSmtpPassword: (accountId, value) => {
      if (value) secrets.set(`mail.${accountId}.smtp_password`, value);
      else secrets.remove(`mail.${accountId}.smtp_password`);
    },
    google: () => oauth.google(),
    microsoft: () => oauth.microsoft(),
    notify: (_kind, title, body) => notify({ kind: 'message', title, body }),
    timezone: () => config.timezone,
  });
  /**
   * Realtime calendar sync. A public HTTPS base makes Graph / Google push work;
   * without one the watcher still runs its 15-minute delta pass (the safety net).
   */
  const calendarPublic = (() => {
    const explicit = config.calendarPublicUrl;
    if (explicit) {
      try {
        const url = new URL(explicit);
        if (url.protocol !== 'https:' && url.hostname !== 'localhost' && url.hostname !== '127.0.0.1') {
          console.error('MIMI_CALENDAR_PUBLIC_URL must be https:// (providers do not call plain http on the internet)');
          return undefined;
        }
        return `${url.origin}${url.pathname.replace(/\/+$/, '')}`;
      } catch {
        console.error(`MIMI_CALENDAR_PUBLIC_URL "${explicit}" is not a URL`);
        return undefined;
      }
    }
    try {
      return publicBaseUrl(process.env);
    } catch {
      return undefined;
    }
  })();
  /** The calendar's own public address wins over a quick tunnel. */
  const calendarFixed = calendarPublic !== undefined;
  const calendarSync = new CalendarSync({
    dir: config.dataDir,
    accounts: oauth,
    publicUrl: calendarPublic,
    enabled: config.calendarSyncEnabled,
    notify: (title, body) => notify({ kind: 'info', title, body }),
    onChanges: (changes) => fireCalendarWorkflows(changes),
    onChanged: () => listeners.calendarChanged?.(),
  });
  const parkedRuns = new ParkedRuns(db);
  const userQuestions = new UserQuestions();
  const askUserTool = createAskUserTool(userQuestions);
  const approvals = new Approvals(db, {
    post: (agent, text) => postAs(agent, text, `approval:${randomUUID()}`),
    changed: (chatId) => {
      if (chatId !== undefined) listeners.chatChanged?.(chatId);
    },
    onParked: (runId, decision, note) => void resumeParked(runId, { kind: 'approval', decision, ...(note ? { note } : {}) }),
  });

  const compactor = new Compactor({
    messages,
    threads,
    memory,
    models,
    usage,
    settings: settings.compaction,
    workingDir: config.allowedDirs[0],
    atTokens: compactAtTokens,
  });
  const writer = new MemoryWriter({
    messages,
    memory,
    models,
    usage,
    profileMaxChars: settings.memory.profile_max_chars,
    timezone: () => config.timezone,
  });
  const jobs = new PostTurnJobs(writer, compactor, settings.memory.auto_write);
  // Mirrors that carried state the database did not know (a synced folder on a fresh
  // install, or a database deleted by hand) are imported on start; say so, so nobody
  // mistakes restored state for something newly created.
  if (triggerSync.imported > 0) {
    jobs.note(`triggers: restored ${triggerSync.imported} reminder(s) from the ${config.triggersDir} mirror`);
  }
  if (memoryImported > 0) {
    jobs.note(`memory: restored ${memoryImported} file(s) from the ${config.memoryDir} mirror`);
  }

  const fileSnapshots = new FileSnapshots(db);
  // Outermost, so every call of a private agent is confined before anything else sees it.
  const executor = new ConfinedExecutor(
    new BrowserProfileExecutor(
      new ToolFileExecutor(
        new SnapshotExecutor(new RoutingExecutor({ pc: options.pc, localPcTools: config.localPcTools }), fileSnapshots, { pc: options.pc, localPcTools: config.localPcTools }),
        attachments,
      ),
      // An agent that cannot be read does not fall back to the shared logins: the call fails.
      (name) => (name !== OVERSEER_NAME && agents.has(name) ? agents.get(name).browserProfile : undefined),
    ),
    workspaces,
  );
  /** Deletes an agent's own browser profile where the browser runs; says so when it cannot. */
  /**
   * Places and product comparisons as cards. An agent file written before these tools existed does not list
   * them; with neither in its list, an agent that searches the web gets both. One of the two in the list means
   * somebody chose, so nothing is added; one the person unticked (`tools_off`) or denied stays away. Never next
   * to a shell: map_search brings third-party text. The default agent also gets `export_document`, by the same rules.
   */
  function addedCardTools(agent: AgentDefinition): string[] {
    if (agent.name === OVERSEER_NAME || agent.extensions || !agent.tools.includes('web_search')) return [];
    // Overseer powers include a shell (a private folder switches the powers off).
    if (agent.overseerPowers === true && agent.workspace !== 'private' && !workspaces.isPrivate(agent.name)) return [];
    const cards = CARD_TOOL_NAMES.some((name) => agent.tools.includes(name)) ? [] : CARD_TOOL_NAMES;
    // The assistant everybody starts with could not hand over a file at all. Writing one still asks first.
    const files = agent.name === defaultAgentName() && !agent.tools.some((name) => name === 'export_document' || name === 'write_file') ? ['export_document'] : [];
    const known = [...cards, ...files].filter((name) => toolPool.get(name) !== undefined);
    if (known.length === 0) return [];
    try {
      // The registry's own rule, which also looks inside a connector ("mcp_<server>").
      toolPool.select([...agent.tools, ...known]);
    } catch {
      return [];
    }
    return known.filter((name) => agent.permissions?.[name] !== 'deny' && !agent.toolsOff?.includes(name));
  }

  async function forgetBrowserProfile(profile: string): Promise<void> {
    const context = { traceId: randomUUID(), thread: 'agents', agent: 'mimi', allowedDirs: config.allowedDirs };
    try {
      if (options.pc?.online) await options.pc.execute('browser_profile_forget', { profile }, context);
      else if (config.localPcTools) await browserProfileForgetTool.execute({ profile }, context);
      else throw new Error('the computer with the browser is not connected');
    } catch (error) {
      // The id is never used again, so no other agent can reach what is left behind.
      console.warn(`browser profile ${profile} was not deleted: ${(error as Error).message}`);
      notify({ kind: 'info', title: 'ลบข้อมูลเบราว์เซอร์ของ agent ไม่ได้', body: `โฟลเดอร์ ${profile} (การล็อกอินและคุกกี้) ยังอยู่บนเครื่องที่เปิดเบราว์เซอร์ ใน browser-profile-agents ข้าง ๆ โปรไฟล์ของ Mimi ลบเองได้` });
    }
  }

  const fileTransfers = new FileTransferStore(db);
  tools.register(
    ...createShareTools({
      store: fileTransfers,
      run: (tool, input, context) => executor.execute(tool, input, context),
      location: () => (options.pc?.online ? 'pc' : 'core'),
      agentNames: () => agents.names(),
    }),
  );
  const permissionGate = new PermissionGate(broker, {
    timeoutMs: config.permissionTimeoutMs,
    overrides: settings.permission,
    alwaysLoad: () => options.app?.permissionGrants ?? {},
    alwaysSave: (grants) => options.app?.setPermissionGrants(grants),
    // A peer's objection is a hard stop, not model advice: even an "always allow" grant fails.
    blocked: (traceId) => teamBoard.pendingCount(traceId) > 0,
    // Only the threads of Code sessions are looked up (their names start with "code-").
    sessionMode: (thread) => (thread.startsWith('code-') ? codeSessions.byThread(thread)?.mode : undefined),
  });
  // Lifecycle hooks (`user/hooks.json`): the user's own code at the fixed moments of an agent's
  // life. mcp hooks call a tool of a connected MCP server; failures are noted, never fatal.
  const hooks = new HookEngine({
    file: config.hooksPath,
    callMcp: async (tool, input, timeoutMs) => {
      const definition = mcp.get(tool);
      if (!definition) throw new Error(`unknown MCP tool "${tool}"`);
      return definition.execute(input, {
        traceId: `hook-${Date.now().toString(36)}`,
        thread: 'hooks',
        agent: 'hooks',
        allowedDirs: config.allowedDirs,
        ...(config.projectRoots.length ? { projectRoots: config.projectRoots } : {}),
        signal: AbortSignal.timeout(timeoutMs),
      });
    },
    note: (text) => jobs.note(text),
  });
  const tasks = new TaskRepo(db);
  const interruptedTasks = tasks.markInterrupted();
  if (interruptedTasks > 0) console.error(`tasks: marked ${interruptedTasks} interrupted task(s) paused; resume or cancel them.`);
  /** Assigned once `deps` exists; a developer step calls back into the agent loop. */
  let taskAgentStep: ((input: TaskAgentStepInput) => Promise<string>) | undefined;
  const taskRunner = new TaskRunner({
    repo: tasks,
    recipes: createDefaultRecipes(),
    gate: permissionGate,
    agentPermissions: (name) => {
      try {
        return agents.get(name).permissions;
      } catch {
        return undefined;
      }
    },
    agentPermissionMode: (name) => {
      try {
        return agents.get(name).permissionMode;
      } catch {
        return undefined;
      }
    },
    execute: async (toolName, input, context) => {
      const definition = toolPool.get(toolName);
      if (!definition) throw new Error(`Unknown PC tool "${toolName}".`);
      return executor.execute(definition, input, {
        traceId: context.traceId,
        thread: context.thread,
        agent: context.agent,
        taskId: context.taskId,
        ...(context.signal ? { signal: context.signal } : {}),
        allowedDirs: config.allowedDirs,
        ...(config.projectRoots.length ? { projectRoots: config.projectRoots } : {}),
      });
    },
    runAgentStep: async (input) => {
      if (!taskAgentStep) throw new Error('The agent loop is not ready for this task.');
      return taskAgentStep(input);
    },
    notify: (task) =>
      notify({
        kind: 'task-result',
        title: `Task ${task.recipe}`,
        body: task.receipt?.summary ?? task.error ?? `Task ${task.status}`,
        ...(task.chatId !== undefined ? { chatId: task.chatId } : {}),
        agent: task.agent,
      }),
  });
  const deps: AgentLoopDeps = {
    sentPrompts: new SentPrompts(),
    budgetCheck: () => budgetCheck(),
    messages,
    threads,
    memory,
    usage,
    models,
    runtimes,
    tools: toolPool,
    executor,
    gate: permissionGate,
    hooks,
    agentPermissions: (name) => {
      try {
        return agents.get(name).permissions;
      } catch {
        return undefined;
      }
    },
    agentPermissionMode: (name) => {
      try {
        return agents.get(name).permissionMode;
      } catch {
        return undefined;
      }
    },
    allowedDirs: config.allowedDirs,
    projectRoots: config.projectRoots,
    timezone: () => config.timezone,
    mesh,
    workspaces,
    // What a private agent is told its folders are: on the machine its file tools run on.
    workspacePaths: (name) => {
      const base = options.pc?.online ? options.pc.allowedDirs[0] : undefined;
      if (base === undefined) {
        const [own, shared] = workspaces.folders(name).allowedDirs;
        return { own: own!, shared: shared! };
      }
      const slash = base.includes('\\') ? '\\' : '/';
      const root = [base.replace(/[\\/]+$/, ''), WORKSPACES_DIR].join(slash);
      return { own: [root, 'Agents', name].join(slash), shared: [root, 'Shared'].join(slash) };
    },
    workingDir: () => (options.pc?.online ? options.pc.allowedDirs[0] : config.allowedDirs[0]),
    promptExtras: (agent) => {
      const own = skillsOf(agent);
      const index =
        own.length > 0
          ? renderSkillIndex(own, 'use_skill')
          : agent.tools.includes('load_skill')
            ? renderSkillIndex(localSkills())
            : '';
      // Repo rules (AGENTS.md / CLAUDE.md / .mimi/rules.md) of the folders the agent may
      // work in: project roots when set, else every allowed folder's top level.
      // A private agent reads the rules of its own folder only (the shared one is written by every agent).
      // Granted project folders bring their rules too.
      const folders = workspaces.isPrivate(agent.name) ? workspaces.folders(agent.name) : undefined;
      const rules = projectRules.render(
        folders
          ? [...folders.allowedDirs, ...folders.readOnlyDirs.filter((folder) => folder !== folders.sharedDir)]
          : [...(agent.workingFolder ? [agent.workingFolder] : []), ...(config.projectRoots.length > 0 ? config.projectRoots : config.allowedDirs)],
      );
      // Built-in web manual (§7 ข้อ 1): appended at run time from code, never written to
      // the user's agent files, so installs whose overseer prompt predates ask_web still
      // learn it. Only for the Overseer and agents with overseer powers — the agents that
      // may not hold untrusted web tools beside their shell.
      const confinedForPowers = agent.workspace === 'private' || workspaces.isPrivate(agent.name);
      const powersForManual = agent.name === OVERSEER_NAME || (agent.overseerPowers === true && !confinedForPowers);
      const askWebManual =
        powersForManual && toolPool.get('ask_web') !== undefined
          ? '## Reading the web with ask_web (built-in manual)\n' +
            '- You have ask_web for web lookups. Use ask_web first: ask_web {question, urls?} returns a short summary ' +
            'labelled as untrusted external content, with the source URLs, and no raw page text. It is safe beside ' +
            'run_shell because a hand-less sub-agent reads the web and you never see raw pages or commands from them.\n' +
            '- Never add web_search/web_fetch (untrusted external content) to yourself or to an agent with shell or ' +
            'overseer powers.\n' +
            '- Use browser_open/browser_snapshot only for pages that need a login or JavaScript rendering, when the ' +
            'PC agent is connected. For ordinary searches and public pages ask_web needs no PC agent.'
          : '';
      return [persona, profileBlock(agent.name), index, agent.tools.includes('status_set') ? wardrobe.renderIndex() : '', askWebManual, rules]
        .filter(Boolean)
        .join('\n\n');
    },
    promptVars: (agent) => {
      let userName = '';
      try {
        userName = profile.displayName(agent.name);
      } catch {
        // a broken profile file only costs the name
      }
      return buildPromptVars({
        userName: userName || 'the user',
        self: agent,
        agents: agents.list(),
        extra: wardrobe.promptEntries(),
      });
    },
    contextExtras: (agent) =>
      status.render(agent.name, (key, value) => {
        if (key === 'outfit') return wardrobe.promptEntries()[value];
        const item = key === 'situation' ? gallery.get(agent.name, value) : undefined;
        return item && `${item.title}${item.description ? ` (${item.description.slice(0, 120)})` : ''}`;
      }),
    media: attachments,
    compactAtTokens,
    extraTools: (agent, runInput) => {
      const own = skillsOf(agent);
      // The Overseer's powers: the reserved agent has them by construction; any other agent
      // only when its file says `overseer_powers: true`.
      // The powers can rewrite agent files, this agent's own included: never with a private folder.
      const confined = agent.workspace === 'private' || workspaces.isPrivate(agent.name);
      const powers = agent.name === OVERSEER_NAME || (agent.overseerPowers === true && !confined);
      if (powers && agent.name !== OVERSEER_NAME) {
        // The powers carry run_shell, so the untrusted/shell rule has to hold here too —
        // a shell in the injected capabilities would otherwise slip past the tool selection.
        for (const name of agent.tools) {
          const definition = toolPool.get(name);
          if (definition?.untrustedInput && !definition.allowWithShell) {
            throw new Error(
              `Agent "${agent.name}" has overseer powers, which include run_shell, so "${name}" (third-party content) cannot be added to it. Use browser_open for web pages.`,
            );
          }
        }
      }
      const overseer =
        powers
          ? createOverseerTools({
              agentsDir: config.agentsDir,
              skillsDir: config.skillsDir,
              agents,
              tools: toolPool,
              skills: currentSkills,
              workflows,
              nodes: customNodes,
              models,
              secrets,
              triggers,
              triggerPool,
              workflowRuns,
              versions: overseerVersions,
              chats,
              messages,
              toolStats: (days) => usage.toolStats(days),
              logTool: (record) => usage.logToolCall(record),
              oauthAccounts: () => oauth.views(),
              startOAuth: (accountId) => startOAuthAccount(accountId),
              timezone: config.timezone,
              allowedDirs: config.allowedDirs,
              projectRoots: config.projectRoots,
              runAgentTest: async (agentName, text, maxRounds) => {
                const target = agents.get(agentName);
                const traceId = randomUUID();
                const controller = new AbortController();
                const timer = setTimeout(() => controller.abort(new Error('agent test timed out after 120s')), 120_000);
                let finish: RunFinish | undefined;
                try {
                  for await (const event of runAgent(deps, {
                    agent: {
                      ...target,
                      budgets: {
                        maxRounds: Math.min(target.budgets.maxRounds, maxRounds),
                        maxTokens: Math.min(target.budgets.maxTokens, 100_000),
                      },
                    },
                    userText: text,
                    thread: `overseer-test/${target.name}/${Date.now().toString(36)}`,
                    traceId,
                    budget: mesh.budgetFor(traceId),
                    signal: controller.signal,
                  })) {
                    if (event.type === 'run-finish') finish = event;
                  }
                } finally {
                  clearTimeout(timer);
                  mesh.endTrace(traceId);
                }
                return {
                  text: finish?.text ?? '',
                  reason: finish?.reason ?? 'error',
                  error: finish?.error,
                  errorCode: finish?.errorCode,
                  rounds: finish?.rounds ?? 0,
                };
              },
              runTool: async (name, input, signal) => {
                const tool = toolPool.get(name);
                if (!tool) throw new Error(`Unknown tool or preset "${name}".`);
                return deps.executor.execute(tool, input, {
                  traceId: `overseer-tool-test-${Date.now().toString(36)}`,
                  thread: 'overseer-test',
                  agent: OVERSEER_NAME,
                  allowedDirs: config.allowedDirs,
                  ...(config.projectRoots.length ? { projectRoots: config.projectRoots } : {}),
                  signal,
                });
              },
              defaultModel: () => options.app?.defaults.model ?? settings.model,
              changed: {
                agent: (name) => listeners.agentsChanged?.(name),
                tools: () => listeners.toolsChanged?.(),
                skills: () => listeners.skillsChanged?.(),
                nodes: () => listeners.nodesChanged?.(),
                workflow: (id) => workflowChanged(id),
              },
            })
          : [];
      // Workflows with an "agent tool" trigger this agent may call (its own, or ones that list it).
      const flows = workflowsOfKind('tool')
        // Another agent's workflow runs with that agent's folders: a private agent only calls its own.
        .filter((workflow) => workflowToolCallers(workflow).includes(agent.name) && (!confined || workflow.agent === agent.name))
        .map((workflow) => createWorkflowTool(workflow, (items) => runWorkflowWithHandler(workflow, items, 'tool')));
      const runOwnedWorkflow = async (owner: string, name: string, input?: JsonValue) => {
        const workflow = workflows.get(owner, name);
        if (!workflow) throw new Error(`No workflow "${name}" for agent "${owner}".`);
        const items = await triggerItems(workflow, triggerPool, workflowRunner, { input });
        return runWorkflowWithHandler(workflow, items, triggerPool.get(workflow.trigger.pool)?.kind ?? 'manual');
      };
      const workflowChanged = (id?: string) => {
        const [who, name] = id?.split('/') ?? [];
        const saved = who && name ? workflows.get(who, name) : undefined;
        if (id && saved) syncWorkflowSchedule(saved);
        else if (id) clearWorkflowSchedule(id);
        listeners.workflowChanged?.(id);
      };
      const authoring = createWorkflowAuthorTools({
        agent: agent.name,
        ...(powers ? { allowTarget: true, runFor: runOwnedWorkflow, versions: overseerVersions } : {}),
        workflows,
        triggerPool,
        hasAgent: (name) => agents.names().includes(name),
        hasTool: (name) => toolPool.get(name) !== undefined,
        customNodes: () => customNodes.names(),
        agentNames: () => agents.names(),
        tools: () =>
          toolPool.names().map((name) => {
            const tool = toolPool.get(name);
            return { name, description: tool?.description ?? '', risk: tool?.risk ?? 'read' };
          }),
        run: (name, input) => runOwnedWorkflow(agent.name, name, input),
        changed: workflowChanged,
      });
      // The setup helper works on the machine itself: read files, run commands, look at the
      // web, take a screenshot, notify and schedule itself. Browser tools and ask_web are
      // the shell-safe exceptions, so the Overseer can use them next to run_shell (ask_web
      // returns only a filtered summary; the hand-less sub-turn sees the raw pages).
      const overseerCapabilities = powers
        ? [
              'read_file',
              'run_shell',
              'shell_output',
              'shell_stop',
              'browser_open',
              'browser_snapshot',
              'browser_check',
              'browser_screenshot',
              'browser_wait',
              'browser_close',
              'browser_fill_secret',
              'ask_web',
              'computer_screenshot',
              'notify_user',
              'gmail_send',
              'outlook_send',
              'smtp_send',
              'install_app',
              'statement_read',
              'create_trigger',
              'list_triggers',
              'cancel_trigger',
              'update_trigger',
            ]
              .map((name) => toolPool.get(name))
              .filter((tool): tool is NonNullable<typeof tool> => tool !== undefined)
          : [];
      const taskTools = runInput.noTaskTools
        ? []
        : createTaskTools({
            runner: taskRunner,
            repo: tasks,
            chatIdForThread: (thread) => chats.sessionByThread(thread)?.chatId,
          });
      // Long work gets a visible checklist and an approvable plan without editing the agent. skill_create comes
      // the same way: every agent may write a skill (the user approves each save), not only the Overseer, and an
      // agent that was never given the tool would otherwise try use_skill("skill_create") and fail.
      const workTools = ['plan_set', 'plan_read', 'todo_write', 'todo_read', 'skill_create']
        .filter((name) => !agent.tools.includes(name))
        .map((name) => toolPool.get(name))
        .filter((tool): tool is NonNullable<typeof tool> => tool !== undefined);
      const cardTools = addedCardTools(agent)
        .map((name) => toolPool.get(name))
        .filter((tool): tool is NonNullable<typeof tool> => tool !== undefined);
      // A private agent needs these to hand files over, and so do the agents that can message one.
      const shares =
        confined || agent.canMessage.some((peer) => workspaces.isPrivate(peer))
          ? SHARE_TOOL_NAMES.filter((name) => !agent.tools.includes(name))
              .map((name) => toolPool.get(name))
              .filter((tool): tool is NonNullable<typeof tool> => tool !== undefined)
          : [];
      // Coding work is handed out by the default agent, in a chat with the user, where it can report back.
      const codeChat =
        !confined && agent.name === defaultAgentName() && (options.app?.coding.chat ?? true) && chats.sessionByThread(runInput.thread ?? '') !== undefined
          ? createCodeChatTools({
              sessions: codeSessions,
              chats,
              messages,
              folders: workFolders,
              orchestrator: code,
              plans: planFiles,
              usageOf: (session) => usage.totalsOf(codeAgentName(session.id)),
              checkModel: (model) => void registry.info(resolveModelName(model, options.app?.presets ?? {})),
              maxMode: () => options.app?.coding.maxMode ?? 'build',
              favourites: () => options.app?.coding.models ?? [],
              jobs: codeJobs,
              priceKnown: (model) => {
                try {
                  return registry.info(resolveModelName(model || (options.app?.defaults.model ?? settings.model), options.app?.presets ?? {})).cost !== null;
                } catch {
                  return false;
                }
              },
            })
          : [];
      return [
        ...(runInput.canAsk ? [askUserTool] : []),
        ...(runInput.canSide ? createSideTools(sideSessions, runInput.thread ?? '') : []),
        ...codeChat,
        ...shares,
        ...taskTools,
        ...overseer,
        ...overseerCapabilities,
        ...workTools,
        ...cardTools,
        ...(own.length > 0 ? ownSkillTools(agent, own, powers) : []),
        // A coding session (the only agent with this list): the user's extensions, and search and install when they typed the message.
        ...(agent.extensions ? codeExtensionTools({ tools: toolPool, nodes: customNodes }, agent.extensions) : []),
        ...(agent.extensions && runInput.userWords !== undefined
          ? createExtensionTools({
              hub: mcp,
              userWords: runInput.userWords,
              changed: () => {
                listeners.toolsChanged?.();
                listeners.skillsChanged?.();
              },
              ...(options.connectorFetch ? { fetchFn: options.connectorFetch } : {}),
            })
          : []),
        ...flows,
        ...authoring,
      ];
    },
  };
  agentLoopDeps = deps;
  taskAgentStep = async (input: TaskAgentStepInput) => {
    const base = agents.get(input.agent);
    const developer: AgentDefinition = {
      ...base,
      tools: input.tools ?? DEVELOPER_TASK_TOOLS,
      budgets: {
        maxRounds: Math.min(input.maxRounds ?? 20, base.budgets.maxRounds),
        maxTokens: Math.min(base.budgets.maxTokens, 120_000),
      },
    };
    let finish: RunFinish | undefined;
    for await (const event of runAgent(deps, {
      agent: developer,
      userText: input.prompt,
      thread: `task-${input.taskId}`,
      traceId: input.traceId,
      budget: mesh.budgetFor(input.traceId),
      noTaskTools: true,
      noExtraTools: true,
      noMeshTools: true,
      ...(input.signal ? { signal: input.signal } : {}),
    })) {
      input.emit({ type: 'agent-activity', agent: `developer:${base.name}`, messageId: 0, event });
      if (event.type === 'run-finish') finish = event;
    }
    if (!finish || finish.reason === 'error' || finish.reason === 'aborted') {
      throw new Error(`The developer agent failed: [${finish?.errorCode ?? 'E-INTERNAL'}] ${finish?.error ?? finish?.reason ?? 'no result'}`);
    }
    return finish.text.trim() || '(the developer agent returned no text)';
  };
  mesh.attach((input) => runAgent(deps, input));
  // Delegated work lands in the receiver's own one-to-one chat, like a person messaging a colleague.
  mesh.attachChats({
    directThread: (agent) => {
      if (!agents.names().includes(agent)) return undefined;
      const chat = chats.directChat(agent);
      const { session } = chats.currentSession(chat.id, sessionIdleMs(), sessionMaxTokens());
      chats.touch(session.id);
      return { thread: session.thread, chatId: chat.id };
    },
    changed: (chatId) => listeners.chatChanged?.(chatId),
  });

  /** Runs one workflow step with a configured agent; only the final text comes back. */
  const runWorkflowAgent = async (agentName: string, prompt: string, thread: string, signal?: AbortSignal): Promise<string> => {
    const agent = agents.get(agentName);
    const traceId = randomUUID();
    let finish: RunFinish | undefined;
    try {
      for await (const event of runAgent(deps, {
        agent,
        userText: prompt,
        thread,
        traceId,
        budget: mesh.budgetFor(traceId),
        signal,
      })) {
        if (event.type === 'run-finish') finish = event;
        listeners.backgroundEvent?.({ type: 'agent-activity', agent: agent.name, messageId: 0, event });
      }
    } finally {
      mesh.endTrace(traceId);
    }
    const done = finish as RunFinish | undefined;
    if (!done || done.reason === 'error' || done.reason === 'aborted') {
      throw new Error(`agent "${agentName}" failed: [${done?.errorCode ?? 'E-INTERNAL'}] ${done?.error ?? done?.reason ?? 'no result'}`);
    }
    return done.text.trim() || '(the agent returned no text)';
  };

  /** Posts as an agent for a workflow; `folders` is where file paths may point. */
  function speakWith(agentName: string | null, text: string, files: string[], folders?: string[]): void {
    const speaker = agentName ?? defaultAgentName() ?? 'system';
    // Resolved first: a missing file fails the node before anything is posted.
    const ids = chatFiles(files, speaker, folders ?? (workspaces.isPrivate(speaker) ? workspaces.folders(speaker).allowedDirs : config.allowedDirs));
    const posted = postAs(speaker, text, randomUUID());
    if (ids.length > 0) attachments.link(ids, posted.messageId);
    if (posted.chatId !== undefined) {
      listeners.chatChanged?.(posted.chatId);
      listeners.agentPosted?.(posted.chatId, speaker, text);
    }
  }

  /** A tool as a workflow node runs it: confined when the workflow's owner or the acting agent is. */
  function fencedTool(name: string, owner?: string) {
    const tool = toolPool.get(name);
    if (!tool) return undefined;
    return {
      ...tool,
      execute: async (input: never, context: ToolContext, settings?: never) => {
        const who = owner ?? context.agent;
        const why = workspaces.refusal(who, tool, true);
        if (why) throw new Error(`"${name}" is off for "${who}": ${why}.`);
        const writing = workspaces.writeRefusal(who, tool, input);
        if (writing) throw new Error(writing);
        return workspaces.explaining(who, tool, () => tool.execute(input, workspaces.context(context, who, tool), settings as never));
      },
    };
  }

  const workflowRunner: WorkflowRunnerDeps = {
    runAgent: runWorkflowAgent,
    // A tool node calls the tool itself, past the executor: the same rule is applied here, for
    // the agent the node acts as.
    tool: (name) => fencedTool(name),
    scoped: (owner) => {
      const settings = workspaces.settings(owner);
      if (!settings.private && !settings.workingFolder && !settings.requiresFolder) return workflowRunner;
      // The folders a file node works with, for an agent confined to its own or started in one.
      const folders = workspaces.context({ traceId: 'workflow', thread: 'workflow', agent: owner, allowedDirs: config.allowedDirs }, owner).allowedDirs;
      return {
        ...workflowRunner,
        allowedDirs: folders,
        projectRoots: [],
        tool: (name) => fencedTool(name, owner),
        explainFailure: (message) => workspaces.explainFailure(owner, message),
        speak: (agentName, text, files = []) => speakWith(agentName, text, files, folders),
      };
    },
    connector: connectors,
    notify: notifyUser,
    speak: (agentName, text, files = []) => speakWith(agentName, text, files),
    requestApproval: async (request) => {
      const decision = approvals.request(request);
      const chatId = agents.has(request.agent) ? chats.directChat(request.agent).id : undefined;
      notify({ kind: 'approval', title: 'รออนุมัติ', body: request.text, agent: request.agent, ...(chatId !== undefined ? { chatId } : {}) });
      return decision;
    },
    secret: (name) => secrets.get(name),
    secretNames: () => secrets.names(),
    log: (message) => console.log(message),
    logTool: (record) => usage.logToolCall(record),
    // Approvals and long waits store the run; it finishes later, also after a restart.
    park: (parked) => {
      const id = parkedRuns.add(parked);
      if (parked.wait.kind === 'approval' || parked.wait.kind === 'email') {
        const { chatId } = approvals.requestParked({ workflow: `${parked.workflow.agent}/${parked.workflow.name}`, agent: parked.wait.agent, text: parked.wait.text, timeoutMs: parked.wait.timeoutMs, runId: id });
        notify({ kind: 'approval', title: 'รออนุมัติ', body: parked.wait.text, agent: parked.wait.agent, ...(chatId !== undefined ? { chatId } : {}) });
      }
      return id;
    },
    permissions: settings.permission,
    permissionsFor: (name) => {
      try {
        return agents.get(name).permissions;
      } catch {
        return undefined;
      }
    },
    knowledge,
    attachmentFile: (id) => {
      const file = attachments.get(id);
      const data = file && attachments.read(id);
      return file && data ? { data, mime: file.mime, name: file.name } : undefined;
    },
    readMedia: async ({ agent: agentName, data, mime, name, instruction, signal }) => {
      const overBudget = budgetCheck();
      if (overBudget) throw new Error(overBudget);
      const agent = agents.get(agentName);
      const audio = mime.startsWith('audio/');
      const capability = audio ? 'transcript' : 'vision';
      const ref = models.resolve(capability, agent.models);
      const info = models.info(ref);
      const language = audio ? options.app?.ui['mimi.lang'] : undefined;
      const prompt = instruction
        ? `${instruction}\n\nOutput only the result.`
        : audio
          ? audioPrompt(language)
          : PROMPTS[mime.startsWith('video/') ? 'video' : mime === 'application/pdf' ? 'pdf' : 'image'];
      // A user-written instruction (an extract_file node) may ask for another language; only
      // the built-in reading pins the language of the app.
      const instructions = audio && !instruction ? audioInstructions(language) : undefined;
      const startedAt = Date.now();
      const result = await generateText({
        model: await models.languageModel(ref),
        ...(instructions ? { instructions } : {}),
        messages: [{ role: 'user', content: [{ type: 'text', text: prompt }, { type: 'file', mediaType: mime, data, filename: name }] }],
        providerOptions: providerOptionsFor(info),
        ...ref.params,
        abortSignal: signal,
      });
      usage.logCall({
        runId: null,
        traceId: randomUUID(),
        agent: agentName,
        kind: capability,
        model: info,
        inputTokens: result.usage.inputTokens ?? 0,
        outputTokens: result.usage.outputTokens ?? 0,
        cachedTokens: result.usage.inputTokenDetails.cacheReadTokens ?? 0,
        cacheWriteTokens: result.usage.inputTokenDetails.cacheWriteTokens ?? 0,
        durationMs: Date.now() - startedAt,
      });
      const text = modelAnswer(result, audio);
      if (!text) throw new Error(`the model returned nothing for "${name}"`);
      return text;
    },
    mail: {
      list: async (source, query, max, account, options) => {
        if (source === 'google') return gmailListUnread(googleFor(account), query, max);
        if (source === 'microsoft') return outlookListUnread(microsoftFor(account), query, max);
        const found = await mailWatch.search(account, {
          ...(query ? { query } : {}),
          max,
          ...(options?.folder ? { folder: options.folder } : {}),
          ...(options?.unseenOnly ? { unseenOnly: true } : {}),
          ...(options?.sinceDays ? { sinceDays: options.sinceDays } : {}),
        }, source);
        const items = [];
        for (const message of found.messages) {
          const full = await mailWatch.read(account, message.id, source).catch(() => undefined);
          items.push({
            id: message.id,
            from: message.from,
            to: message.to,
            date: message.date,
            subject: message.subject,
            content: full?.message.text || message.preview,
            ...(full?.message.cc ? { cc: full.message.cc } : {}),
            ...(message.folder ? { folder: message.folder } : {}),
            seen: message.seen,
          });
        }
        return items;
      },
      markRead: async (source, ids, account, folder) => {
        if (source === 'google') return gmailMarkRead(googleFor(account), ids);
        if (source === 'microsoft') return outlookMarkRead(microsoftFor(account), ids);
        return mailWatch.markRead(account, ids, source, folder);
      },
    },
    calendar: { pending: (source, account) => calendarSync.pending(source, account) },
    customNode: (name) => customNodes.get(name),
    state: workflowState,
    allowedDirs: config.allowedDirs,
    projectRoots: config.projectRoots,
    timezone: () => config.timezone,
    ...(workflowNodeTimeoutMs ? { nodeTimeoutMs: workflowNodeTimeoutMs } : {}),
    ...(workflowRunTimeoutMs ? { runTimeoutMs: workflowRunTimeoutMs } : {}),
    runSubWorkflow: async (agent, name, subItems, depth) => {
      const sub = workflows.get(agent, name);
      if (!sub) throw new Error(`workflow node: no workflow "${name}" for agent "${agent}"`);
      const outcome = await runWorkflowNodes(sub, subItems, workflowRunner, undefined, triggerPool.get(sub.trigger.pool)?.kind ?? 'manual', depth);
      if (!outcome.ok) throw new Error(`sub-workflow "${name}" failed: ${outcome.result}`);
      const last = outcome.nodes.findLast((view) => view.status === 'ok' && view.output.length > 0);
      return last?.output ?? [];
    },
    complete: async ({ agent: agentName, model, system, prompt, signal }) => {
      const overBudget = budgetCheck();
      if (overBudget) throw new Error(overBudget);
      const agent = agents.get(agentName);
      const ref =
        model === '@small'
          ? models.resolve('summarize', agent.models)
          : models.resolve('chat', model ? { model } : agent.models);
      const info = models.info(ref);
      const startedAt = Date.now();
      const response = await generateText({
        model: await models.languageModel(ref),
        ...(system ? { instructions: system } : {}),
        prompt,
        providerOptions: providerOptionsFor(info),
        ...ref.params,
        abortSignal: signal,
      });
      usage.logCall({
        runId: null,
        traceId: randomUUID(),
        agent: agentName,
        kind: model === '@small' ? 'summarize' : 'chat',
        model: info,
        inputTokens: response.usage.inputTokens ?? 0,
        outputTokens: response.usage.outputTokens ?? 0,
        cachedTokens: response.usage.inputTokenDetails.cacheReadTokens ?? 0,
        cacheWriteTokens: response.usage.inputTokenDetails.cacheWriteTokens ?? 0,
        durationMs: Date.now() - startedAt,
      });
      return response.text;
    },
  };

  /**
   * Runs a workflow; when it fails and names an error workflow, that one runs once with
   * the failure info. The handler's own failure never masks the original one.
   */
  async function runWorkflowWithHandler(workflow: StoredWorkflow, items: FlowItem[], mode: string, options: RunOptions = {}): Promise<WorkflowRunResult> {
    const queued = workflowQueue.enqueue({
      agent: workflow.agent,
      workflow: workflow.name,
      task: (signal) => runWorkflowNow(workflow, items, mode, options, signal),
    });
    return queued.promise;
  }

  async function runWorkflowNow(workflow: StoredWorkflow, items: FlowItem[], mode: string, options: RunOptions, signal: AbortSignal): Promise<WorkflowRunResult> {
    const startedAt = new Date();
    const outcome = await runWorkflowNodes(workflow, items, workflowRunner, signal, mode, 0, options);
    // Every top-level run lands in the history, whatever started it.
    outcome.runId = workflowRuns.record(`${workflow.agent}/${workflow.name}`, mode, startedAt, outcome, secretValues());
    if (!outcome.ok) await runErrorWorkflow(workflow, outcome);
    return outcome;
  }

  /** Runs the workflow's error workflow once with what failed; its own failure never masks the first. */
  async function runErrorWorkflow(workflow: StoredWorkflow, outcome: WorkflowRunResult): Promise<void> {
    if (workflow.errorWorkflow && workflow.errorWorkflow !== workflow.name) {
      const handler = workflows.get(workflow.agent, workflow.errorWorkflow);
      if (handler) {
        const failed = outcome.nodes.find((view) => view.status === 'error');
        const errorItems: FlowItem[] = [
          { json: { workflow: `${workflow.agent}/${workflow.name}`, title: workflow.title, node: failed?.id ?? '', error: failed?.error ?? outcome.result } },
        ];
        try {
          await runWorkflowNodes(handler, errorItems, workflowRunner, undefined, triggerPool.get(handler.trigger.pool)?.kind ?? 'manual');
        } catch {
          // the handler's failure must not mask the original error
        }
      }
    }
  }

  /** Enabled workflows whose trigger is of this kind. */
  const workflowsOfKind = (kind: string, agent?: string) =>
    workflows.list(agent).filter((workflow) => workflow.enabled && triggerPool.get(workflow.trigger.pool)?.kind === kind);

  const telegram = new TelegramHub({
    secret: (name) => secrets.get(name),
    ...options.telegram,
    // Telegram lets one program read a bot: chat channels share the loop of the workflows.
    listeners: (): TelegramListener[] => [...(listeners.telegramChannels?.() ?? []), ...workflowsOfKind('telegram').map((workflow): TelegramListener => {
        const config = workflow.trigger.config as Record<string, unknown>;
        return {
          id: `${workflow.agent}/${workflow.name}`,
          tokenSecret: String(config.tokenSecret ?? '').trim() || DEFAULT_TOKEN_SECRET,
          chatIds: String(config.chatIds ?? '').split(/[\s,]+/).filter(Boolean),
          match: String(config.match ?? 'any'),
          pattern: String(config.pattern ?? ''),
          run: (item) => runWorkflowWithHandler(workflow, [item], 'telegram'),
        };
      })],
    cursor: { get: (key) => workflowState.cursor(key), set: (key, value) => workflowState.setCursor(key, value) },
    report: (message) => notify({ kind: 'info', title: 'Telegram', body: message }),
  });

  function chatTriggers(chatId: number, text: string, attachmentIds: string[] = []): { consumed: boolean; run(): void } {
    const chat = chats.getChat(chatId);
    if (!chat || chat.kind !== 'direct' || !chat.agents[0]) return { consumed: false, run: () => {} };
    const agent = chat.agents[0];
    const sent = attachmentIds.map((id) => attachments.get(id)).filter((file) => file !== undefined);
    const matched: Array<{ workflow: StoredWorkflow; rest: string; read: boolean }> = [];
    let consumed = false;
    for (const workflow of workflowsOfKind('chat', agent)) {
      const config = workflow.trigger.config as Record<string, unknown>;
      if (!filesMatch(String(config.files ?? 'any'), sent.map((file) => file.kind))) continue;
      const result = matchText(String(config.match ?? 'starts_with'), String(config.pattern ?? ''), text);
      if (!result.ok) continue;
      matched.push({ workflow, rest: result.rest, read: String(config.read_files ?? 'yes') !== 'no' });
      if (String(config.reply ?? 'workflow_only') !== 'agent_also') consumed = true;
    }
    return {
      consumed,
      run: () => {
        if (matched.length === 0) return;
        void (async () => {
          // Files are read once (description / transcript / text), only when a workflow asks.
          let files = sent;
          if (sent.length > 0 && matched.some((entry) => entry.read)) {
            files = await ingestAttachments(
              { store: attachments, models, usage },
              { ids: sent.map((file) => file.id), agent: agents.get(agent), traceId: randomUUID() },
            ).catch(() => sent);
          }
          for (const { workflow, rest, read } of matched) {
            const list = files.map(({ id, kind, name, mime, size, text: content }) => ({ id, kind, name, mime, size, text: read ? content : '' }));
            void runWorkflowWithHandler(workflow, [{ json: { text: text.trim(), rest, chatId, agent, files: list } }], 'chat').catch(() => {});
          }
        })();
      },
    };
  }

  /** The text of a source for the knowledge base: typed, a file, a web page or an upload. */
  async function addKnowledge(
    collection: string,
    input: { title?: string; text?: string; path?: string; url?: string; attachmentId?: string },
  ) {
    const agent = defaultAgentName();
    const media = async (data: Buffer, mime: string, name: string) => {
      if (!agent) throw new Error('Create an agent first: its vision / transcript model reads PDFs, images and audio.');
      return workflowRunner.readMedia!({ agent, data, mime, name, instruction: '' });
    };
    let text = input.text ?? '';
    let source = '';
    let title = input.title?.trim() ?? '';
    if (input.path?.trim()) {
      const file = allowedPath(input.path, config.allowedDirs);
      text = await documentText(file, media);
      source = file;
      title ||= path.basename(file);
    } else if (input.url?.trim()) {
      const url = new URL(input.url.trim());
      if (url.protocol !== 'https:' && url.protocol !== 'http:') throw new Error('Only http(s) links can be added.');
      const response = await fetch(url, { signal: AbortSignal.timeout(30_000) });
      if (!response.ok) throw new Error(`${url.host} answered HTTP ${response.status}`);
      const body = await response.text();
      text = /html/i.test(response.headers.get('content-type') ?? '') ? htmlToText(body) : body;
      source = url.toString();
      title ||= (/<title[^>]*>([^<]*)<\/title>/i.exec(body)?.[1] ?? url.host).trim();
    } else if (input.attachmentId) {
      const file = attachments.get(input.attachmentId);
      const data = attachments.read(input.attachmentId);
      if (!file || !data) throw new Error('The uploaded file is gone; upload it again.');
      const { kind } = kindOfFile(file.name);
      text =
        file.kind === 'image' || file.kind === 'audio' || file.kind === 'video' || kind === 'pdf'
          ? await media(data, kind === 'pdf' ? 'application/pdf' : file.mime, file.name)
          : kind === 'html'
            ? htmlToText(data.toString('utf8'))
            : data.toString('utf8');
      source = `upload:${file.name}`;
      title ||= file.name;
    }
    if (!text.trim()) throw new Error('There is no text to add.');
    return knowledge.add(collection, { title, text, source });
  }

  function postUserMessage(chatId: number, text: string, attachmentIds: string[] = [], sessionId?: number): { sessionId: number; id: number; createdAt: string } {
    const chat = chats.getChat(chatId);
    if (!chat) throw new Error(`Chat #${chatId} does not exist.`);
    // An explicit session is used exactly (and must belong to the chat); without one
    // the message lands in the current main session, rolling over as usual. Callers
    // outside a chat client (channels, triggers) pass none, so they always land main.
    let session: Session;
    if (sessionId !== undefined) {
      const target = chats.getSession(sessionId);
      if (!target) throw new Error(`Session #${sessionId} does not exist.`);
      if (target.chatId !== chat.id) throw new Error(`Session #${sessionId} does not belong to chat #${chat.id}.`);
      session = target;
    } else {
      ({ session } = chats.currentSession(chat.id, sessionIdleMs(), sessionMaxTokens()));
    }
    const id = messages.append({ thread: session.thread, traceId: randomUUID(), agent: chat.agents[0] ?? '', role: 'user', content: text, text });
    if (attachmentIds.length > 0) attachments.link(attachmentIds, id);
    chats.touch(session.id);
    return { sessionId: session.id, id, createdAt: messages.get(id)?.createdAt ?? new Date().toISOString() };
  }

  function forkSession(sessionId: number, messageId?: number): Session {
    const source = chats.getSession(sessionId);
    if (!source) throw new Error(`Session #${sessionId} does not exist.`);
    if (messageId !== undefined && !messages.get(messageId)) throw new Error(`Message #${messageId} does not exist.`);
    const title = `${source.title || `Session #${source.id}`} (fork)`;
    // A fork of a side room stays a side room of the same main room (one level deep,
    // brief included); a fork of a main room nests under the original, as before.
    let fork: Session;
    if (source.side) {
      const parent = source.parentId !== null ? chats.getSession(source.parentId) : undefined;
      const parentId = parent && !parent.side ? parent.id : (chats.defaultSession(source.chatId)?.id ?? source.id);
      fork = chats.newSideSession({ chatId: source.chatId, parentId, title, brief: source.brief });
    } else {
      fork = chats.newSession(source.chatId, false);
      chats.describe(fork.id, { title });
      chats.organize(fork.id, { parentId: source.id });
    }
    // Only what is still in the conversation: a rewound message must not come back in the copy.
    for (const row of messages.after(source.thread, 0)) {
      if (messageId !== undefined && row.id > messageId) break;
      const id = messages.append({
        thread: fork.thread,
        traceId: row.traceId,
        agent: row.agent,
        role: row.role,
        content: row.content,
        text: row.text,
        speech: row.speech,
        context: row.context,
      });
      if (row.replyTo || row.forwardFrom || row.forwardChat) {
        messages.setMeta(id, {
          ...(row.replyTo ? { replyTo: row.replyTo } : {}),
          ...(row.forwardFrom ? { forwardFrom: row.forwardFrom, forwardChat: row.forwardChat } : {}),
        });
      }
      // Files must be cloned: the original message keeps its own copies.
      const copies = (attachments.forMessages([row.id]).get(row.id) ?? [])
        .map((file) => (file.deletedAt ? undefined : attachments.clone(file.id)))
        .filter((copy): copy is string => copy !== undefined);
      if (copies.length > 0) attachments.link(copies, id);
    }
    chats.touch(fork.id);
    return chats.getSession(fork.id)!;
  }

  /** Finishes a stored run: its waiting node ends with `outcome`, the rest runs, history records it. */
  async function resumeParked(runId: number, outcome: ResumeOutcome): Promise<WorkflowRunResult | undefined> {
    const parked = parkedRuns.take(runId);
    if (!parked) return undefined;
    const workflow = workflows.get(parked.workflow.agent, parked.workflow.name);
    if (!workflow) return undefined;
    const startedAt = new Date();
    try {
      const queued = workflowQueue.enqueue({
        agent: parked.workflow.agent,
        workflow: parked.workflow.name,
        task: (signal) => resumeWorkflow(workflow, parked, outcome, workflowRunner, signal),
      });
      const outcomeRun = await queued.promise;
      outcomeRun.runId = workflowRuns.record(`${workflow.agent}/${workflow.name}`, `${parked.state.execution.mode} (ต่อ)`, startedAt, outcomeRun, secretValues());
      if (!outcomeRun.ok) await runErrorWorkflow(workflow, outcomeRun);
      return outcomeRun;
    } catch (error) {
      console.error(`resuming ${workflow.agent}/${workflow.name} failed: ${(error as Error).message}`);
      return undefined;
    }
  }

  /** Wakes stored runs whose wait is over, and times out stored approvals nobody answered. */
  let closed = false;
  async function wakeParked(): Promise<void> {
    if (closed) return;
    try {
      for (const id of parkedRuns.due()) await resumeParked(id, { kind: 'wait' });
      for (const runId of approvals.expireParked()) await resumeParked(runId, { kind: 'approval', decision: 'timeout' });
    } catch (error) {
      if (!closed) console.error(`waking paused runs failed: ${(error as Error).message}`);
    }
  }
  const wakeTimer = setInterval(() => void wakeParked(), 30_000);
  wakeTimer.unref();
  const firstWake = setTimeout(() => void wakeParked(), 2000);
  firstWake.unref();

  /** Keeps the workflow's schedule row in the triggers table in step with its settings. */
  function syncWorkflowSchedule(workflow: StoredWorkflow): void {
    telegram.sync();
    const id = `${workflow.agent}/${workflow.name}`;
    const existing = triggers.byWorkflow(id);
    const entry = triggerPool.get(workflow.trigger.pool);
    const kind = entry?.kind;
    const scheduled = workflow.enabled && (kind === 'schedule' || kind === 'mail' || kind === 'calendar' || kind === 'poll');
    if (!scheduled) {
      if (existing) triggers.delete(existing.id);
      return;
    }
    const everyMinutes = Math.min(1440, Math.max(5, Number(workflow.trigger.config.everyMinutes) || 15));
    const cron =
      kind === 'schedule' ? String(workflow.trigger.config.cron ?? '').trim() : `*/${everyMinutes} * * * *`;
    if (!cron) throw new Error('The workflow needs a cron pattern, e.g. "0 8 * * *".');
    const title = `workflow: ${workflow.title}`;
    const text = `Workflow "${workflow.title}" (${workflow.trigger.pool})`;
    if (existing && existing.status === 'active') triggers.update(existing.id, { title, text, cron, repeat: true });
    else {
      if (existing) triggers.delete(existing.id);
      triggers.create({ kind: 'agent_task', title, text, cron, repeat: true, workflow: id, agent: null });
    }
  }

  function clearWorkflowSchedule(id: string): void {
    telegram.sync();
    const existing = triggers.byWorkflow(id);
    if (existing) triggers.delete(existing.id);
  }

  /**
   * `use_skill` and `read_skill_file` for the skills an agent was given. A skill of an MCP
   * server is third-party text, under the same rule as a tool that reads it: not next to a
   * shell, the agent's own or the one a command-line runtime brings.
   */
  function ownSkillTools(agent: AgentDefinition, own: Skill[], powers: boolean): ToolDefinition[] {
    // A coding session has a shell, and the user decided the skills they added or approved may be used there.
    const reviewed = agent.extensions !== undefined;
    const hasShell = powers || agent.tools.flatMap((name) => mcp.expand(name) ?? [name]).some((name) => toolPool.get(name)?.risk === 'shell');
    const remote = {
      refuse: (skill: Skill): string | undefined =>
        skill.remote?.untrusted && hasShell && !reviewed
          ? `E-PERMISSION: skill "${skill.name}" comes from MCP server "${skill.remote.server}" (third-party content), and "${agent.name}" has a shell. Give the skill to an agent without a shell, or mark the server as not carrying third-party content if you run it yourself.`
          : undefined,
    };
    const use = createUseSkillTool(own, (skill, input, context) => runSkill(skill, input, context, agent), remote);
    const thirdParty = own.some((skill) => skill.remote?.untrusted) && !hasShell && !reviewed;
    return [
      thirdParty ? { ...(use as ToolDefinition), untrustedInput: true } : (use as ToolDefinition),
      createSkillFileTool(own, remote) as ToolDefinition,
    ];
  }

  /**
   * A skill with its own model runs as a separate job: the skill's instructions are the
   * system prompt, the model and tools are the skill's, and only the result comes back.
   */
  const runSkill = async (skill: Skill, input: string, context: Parameters<SkillRunner>[2], caller?: AgentDefinition): Promise<string> => {
    // A coding session's agent is not on disk, so it comes with the call.
    const owner = caller ?? agents.get(context.agent);
    const worker = {
      ...owner,
      extensions: undefined,
      systemPrompt: await skillInstructions(skill, context.signal),
      models: { ...owner.models, model: skill.model },
      // A skill that runs as its own job reads its own bundled files through the registry's
      // read_skill_file; no other tool is added to the skill's list.
      tools: [...skill.tools, ...((skill.files ?? []).length > 0 ? ['read_skill_file'] : [])],
      skills: [],
      canMessage: [],
    };
    let finish: RunFinish | undefined;
    for await (const event of runAgent(deps, {
      agent: worker,
      userText: input,
      thread: `skill:${randomUUID()}`,
      traceId: context.traceId,
      budget: mesh.budgetFor(context.traceId),
      signal: context.signal,
    })) {
      if (event.type === 'run-finish') finish = event;
      context.emit?.({ type: 'agent-activity', agent: `${owner.name}:${skill.name}`, messageId: 0, event });
    }
    const done = finish as RunFinish | undefined;
    if (!done || done.reason === 'error' || done.reason === 'aborted') {
      throw new Error(`Skill "${skill.name}" failed: ${done?.error ?? done?.reason ?? 'no result'}`);
    }
    return done.text.trim() || `(skill "${skill.name}" finished without text: ${done.reason})`;
  };

  /** Runs an agent and every agent it hands the turn to; returns the first run's finish. */
  async function* runWithHandoffs(input: RunInput, userThread: string): AsyncGenerator<AgentEvent, RunFinish | undefined> {
    let first: RunFinish | undefined;
    let last: RunFinish | undefined;
    for await (const event of runAgent(deps, input)) {
      if (event.type === 'run-finish') first = last = event;
      yield event;
    }
    // Each handoff is one hop; send_to refuses to create one past the hop limit.
    while (last?.handoff) {
      const { messageId } = last.handoff;
      last = undefined;
      for await (const event of mesh.runHandoff(messageId, userThread, input.signal)) {
        if (event.type === 'run-finish') last = event;
        yield event;
      }
    }
    return first;
  }

  async function* runTurn(input: RunInput): AsyncGenerator<AgentEvent> {
    const thread = input.thread ?? USER_THREAD;
    // Safety net for prompts that outgrew the window without a turn finishing (first run
    // on an old database, a smaller model). Normally compaction happens after the turn.
    try {
      const compacted = await compactor.maybeCompact(thread, input.agent);
      if (compacted) jobs.note(describeCompaction(compacted));
    } catch (error) {
      jobs.note(`compaction failed: ${(error as Error).message}`);
    }

    const traceId = input.traceId ?? randomUUID();
    try {
      const finish = yield* runWithHandoffs(
        { ...input, thread, traceId, budget: mesh.budgetFor(traceId) },
        thread,
      );
      if (finish) {
        jobs.schedule({
          thread,
          traceId,
          agent: input.agent,
          contextTokens: finish.contextTokens,
          completed: finish.reason !== 'error' && finish.reason !== 'aborted',
        });
      }
    } finally {
      mesh.endTrace(traceId);
    }
  }

  /**
   * Attachment ids for files a workflow posts: ids found in the text (a file that already
   * belongs to a message is copied, so it stays there too) or paths in the allowed folders.
   */
  function chatFiles(entries: string[], speaker: string, folders: string[]): string[] {
    const ids: string[] = [];
    for (const entry of entries) {
      const found = entry.match(/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi);
      if (found) {
        for (const id of found) {
          const file = attachments.get(id.toLowerCase());
          if (!file) throw new Error(`chat node: no chat file "${id}"`);
          ids.push(file.messageId === null ? file.id : attachments.clone(file.id)!);
        }
        continue;
      }
      const file = allowedPath(entry, folders);
      if (!fs.existsSync(file) || !fs.statSync(file).isFile()) throw new Error(`chat node: "${entry}" is not a file`);
      if (fs.statSync(file).size > MAX_ATTACHMENT_BYTES) throw new Error(`chat node: "${entry}" is larger than 25 MB`);
      const saved = attachments.save({ name: path.basename(file), mime: kindOfFile(file).mime, data: fs.readFileSync(file) });
      attachments.setText(saved.id, `(sent by ${speaker}'s workflow)`);
      ids.push(saved.id);
    }
    return ids;
  }

  /** Posts a message into an agent's one-to-one chat with the user; returns the chat id. */
  const speakAs = (speaker: string, text: string, traceId: string): number | undefined => postAs(speaker, text, traceId).chatId;

  /** Posts as an agent into its direct chat (or the main thread); says where it landed. */
  function postAs(speaker: string, text: string, traceId: string): { chatId?: number; messageId: number } {
    let chatId: number | undefined;
    let thread = USER_THREAD;
    if (agents.has(speaker)) {
      const chat = chats.directChat(speaker);
      const { session } = chats.currentSession(chat.id, sessionIdleMs(), sessionMaxTokens());
      chats.touch(session.id);
      chatId = chat.id;
      thread = session.thread;
    }
    const messageId = messages.append({ thread, traceId, agent: speaker, role: 'assistant', content: text, text });
    return { chatId, messageId };
  }

  /**
   * True when this event is a notify_user that went through: a call that failed told the user nothing,
   * so the trigger's own result still has to.
   */
  function notifiedUser(event: AgentEvent): boolean {
    if (event.type === 'tool-result') return event.result.name === 'notify_user' && event.result.ok;
    if (event.type === 'agent-activity') return notifiedUser(event.event);
    return false;
  }

  /** What the scheduler does when a trigger comes due; `payload` is the body of a webhook call. */
  async function fireTrigger(trigger: Trigger, payload?: string): Promise<string> {
    // A schedule that belongs to a workflow runs the workflow instead of an agent turn.
    if (trigger.workflow) {
      const [agent, name] = trigger.workflow.split('/');
      const workflow = agent && name ? workflows.get(agent, name) : undefined;
      if (!workflow || !workflow.enabled) {
        const reason = `workflow "${trigger.workflow}" is missing or disabled`;
        notify({ kind: 'task-result', title: trigger.title, body: reason, triggerId: trigger.id });
        return reason;
      }
      const outcome = await fireWorkflow(workflow);
      // A poll that found nothing new (or a run waiting for the person's approval) is not news;
      // a run that did something, or failed, is.
      if (outcome !== 'already running' && !outcome.startsWith('no new ') && !outcome.startsWith('⏸')) {
        notify({ kind: 'task-result', title: trigger.title, body: outcome, triggerId: trigger.id });
      }
      return outcome;
    }
    const speaker = trigger.agent ?? defaultAgentName() ?? 'system';

    if (trigger.kind === 'reminder') {
      const extra = payload ? `\n${payload}` : '';
      const text = `⏰ ${trigger.title}: ${trigger.text}${extra}`;
      const chatId = speakAs(speaker, text, `trigger:${trigger.id}`);
      notify({ kind: 'reminder', title: trigger.title, body: `${trigger.text}${extra}`, triggerId: trigger.id, chatId, ...(trigger.agent ? { agent: trigger.agent } : {}) });
      return 'notified';
    }

    // Unattended agent run in its own thread; only the result joins the user's thread.
    const agent = agents.get(speaker);
    const traceId = randomUUID();
    const task = [
      `<scheduled_task id="${trigger.id}" title="${trigger.title}">`,
      trigger.text,
      '</scheduled_task>',
      ...(payload ? [`<webhook_payload>\n${payload}\n</webhook_payload>`] : []),
      'This task was scheduled earlier and runs unattended: nobody is reading along. Do it and finish with a short report for the user.',
    ].join('\n');
    let finish: RunFinish | undefined;
    /** The agent already told the user itself (a notify_user that went through); a second notice would be noise. */
    let notifiedItself = false;
    try {
      for await (const event of runAgent(deps, {
        agent,
        userText: task,
        thread: `task:${trigger.id}`,
        traceId,
        budget: mesh.budgetFor(traceId),
      })) {
        if (event.type === 'run-finish') finish = event;
        if (notifiedUser(event)) notifiedItself = true;
        listeners.backgroundEvent?.({ type: 'agent-activity', agent: agent.name, messageId: 0, event });
      }
    } finally {
      mesh.endTrace(traceId);
    }
    const done = finish as RunFinish | undefined;
    const result = done?.text.trim() || `(no report; the run ended with: [${done?.errorCode ?? 'E-INTERNAL'}] ${done?.error ?? done?.reason ?? 'no result'})`;
    const chatId = speakAs(speaker, `[Scheduled task "${trigger.title}"]\n${result}`, traceId);
    if (notifiedItself) {
      if (chatId !== undefined) listeners.chatChanged?.(chatId);
    } else {
      notify({ kind: 'task-result', title: trigger.title, body: result, triggerId: trigger.id, chatId, ...(trigger.agent ? { agent: trigger.agent } : {}) });
    }
    return result;
  }

  /** One running calendar-triggered run per workflow (push and the poll can overlap). */
  const calendarWorkflowLocks = new Set<string>();

  /** Starts every enabled workflow whose calendar trigger matches one of the new changes. */
  function fireCalendarWorkflows(changes: CalendarChangeView[]): void {
    for (const workflow of workflows.list()) {
      if (!workflow.enabled) continue;
      if (triggerPool.get(workflow.trigger.pool)?.kind !== 'calendar') continue;
      const source = workflow.trigger.config.source === 'microsoft' ? 'microsoft' : 'google';
      const account = typeof workflow.trigger.config.account === 'string' ? workflow.trigger.config.account.trim() : '';
      if (!changes.some((change) => change.source === source && (!account || change.account === account))) continue;
      void fireWorkflow(workflow).catch((error) =>
        console.error(`calendar workflow ${workflow.agent}/${workflow.name}: ${(error as Error).message}`),
      );
    }
  }

  /** Runs a workflow from its trigger: mail polls run once per new message, others once. */
  async function fireWorkflow(workflow: StoredWorkflow): Promise<string> {
    const entry = triggerPool.get(workflow.trigger.pool);
    const id = `${workflow.agent}/${workflow.name}`;
    if (workflow.trigger.pool.startsWith('connector:') && entry?.kind === 'poll') {
      const found = parseConnectorTriggerPool(workflow.trigger.pool);
      if (!found) return 'invalid connector trigger';
      const spec = connectorRegistry.get(found.connector);
      const trigger = spec?.triggers?.find((item) => item.key === found.trigger);
      if (!spec || !trigger) return 'connector trigger is missing';
      const resumeKey = connectorPollResumeKey(id);
      const result = await pollConnectorTrigger(
        connectors,
        spec,
        trigger,
        workflow.trigger.config,
        workflowState.cursor(resumeKey),
      );
      const seen = workflowState.seen(id);
      const fresh = result.items.filter((item) => !seen.has(connectorTriggerId(trigger, item)));
      if (result.cursor) workflowState.setCursor(resumeKey, result.cursor);
      if (fresh.length === 0) return 'no new connector items';
      let last = '';
      for (const item of fresh) {
        const outcome = await runWorkflowWithHandler(workflow, [item], 'poll');
        last = outcome.result;
        workflowState.mark(id, [connectorTriggerId(trigger, item)]);
      }
      return `${fresh.length} connector items: ${last.slice(0, 200)}`;
    }
    if (entry?.kind === 'mail') {
      const items = await triggerItems(workflow, triggerPool, workflowRunner);
      const seen = workflowState.seen(id);
      const fresh = items.filter((item) => !seen.has(String(item.json.Id ?? '')));
      if (fresh.length === 0) return 'no new mail';
      let last = '';
      for (const item of fresh) {
        const outcome = await runWorkflowWithHandler(workflow, [item], entry?.kind ?? 'manual');
        last = outcome.result;
        workflowState.mark(id, [String(item.json.Id ?? '')]);
      }
      if (asBoolean(workflow.trigger.config.markRead, true)) {
        try {
          const rawSource = String(workflow.trigger.config.source ?? '');
          const source = rawSource === 'microsoft' || rawSource === 'imap' || rawSource === 'pop3' ? rawSource : 'google';
          const account = String(workflow.trigger.config.account ?? '').trim() || undefined;
          const folder = String(workflow.trigger.config.folder ?? '').trim() || undefined;
          await workflowRunner.mail.markRead(source, fresh.map((item) => String(item.json.Id ?? '')), account, folder);
        } catch {
          // leaving them unread is fine: seen() keeps them from being handled twice
        }
      }
      return `${fresh.length} mail: ${last.slice(0, 200)}`;
    }
    if (entry?.kind === 'calendar') {
      // Push and the safety-net schedule can both see the same new change; only one
      // run at a time, and the seen keys keep the second from handling it again.
      if (calendarWorkflowLocks.has(id)) return 'already running';
      calendarWorkflowLocks.add(id);
      try {
        const items = await triggerItems(workflow, triggerPool, workflowRunner);
        const seen = workflowState.seen(id);
        const fresh = items.filter((item) => {
          const key = String(item.json.Key ?? `${item.json.Id ?? ''}:${item.json.UpdatedAt ?? ''}`);
          return key !== ':' && !seen.has(key);
        });
        if (fresh.length === 0) return 'no new calendar changes';
        let last = '';
        for (const item of fresh) {
          const outcome = await runWorkflowWithHandler(workflow, [item], 'calendar');
          last = outcome.result;
          workflowState.mark(id, [String(item.json.Key ?? `${item.json.Id ?? ''}:${item.json.UpdatedAt ?? ''}`)]);
        }
        return `${fresh.length} calendar changes: ${last.slice(0, 200)}`;
      } finally {
        calendarWorkflowLocks.delete(id);
      }
    }
    const items: FlowItem[] = await triggerItems(workflow, triggerPool, workflowRunner);
    const outcome = await runWorkflowWithHandler(workflow, items, entry?.kind ?? 'manual');
    return outcome.result;
  }

  const asBoolean = (value: unknown, fallback: boolean): boolean => (typeof value === 'boolean' ? value : fallback);

  // The side-session service is built below (it summarises through the engine), so
  // the engine reaches it through this holder, filled in right after its creation.
  const sideSessionsHolder: { current?: SideSessions } = {};
  const engine = new ChatEngine({
    chats,
    agents,
    messages,
    attachments,
    models,
    usage,
    sideContext: (session) => sideSessionsHolder.current?.context(session) ?? '',
    // The chat's slash commands run one of the answering agent's skills (the use_skill domain).
    skills: (agent) => skillsOf(agent),
    hooks,
    language: () => options.app?.ui['mimi.lang'],
    modelFor: (chatId) => options.app?.ui[`mimi.chat.${chatId}.model`],
    get idleMs() {
      return sessionIdleMs();
    },
    get maxSessionTokens() {
      return sessionMaxTokens();
    },
    maxGroupTurns: settings.mesh.max_hops,
    run: runWithHandoffs,
    beforeRun: async (thread, agent) => {
      try {
        const compacted = await compactor.maybeCompact(thread, agent);
        if (compacted) jobs.note(describeCompaction(compacted));
      } catch (error) {
        jobs.note(`compaction failed: ${(error as Error).message}`);
      }
    },
    afterTurn: ({ thread, traceId, agent, finish }) => {
      if (!finish) return;
      jobs.schedule({
        thread,
        traceId,
        agent,
        contextTokens: finish.contextTokens,
        completed: finish.reason !== 'error' && finish.reason !== 'aborted',
      });
    },
    budgetFor: (traceId) => mesh.budgetFor(traceId),
    endTrace: (traceId) => mesh.endTrace(traceId),
  });

  const sideSessions = new SideSessions({
    chats,
    messages,
    agents,
    summarize: (session, agent, traceId, signal, since) => engine.summarize(session, agent, traceId, signal, since),
    host: {
      busy: (chatId): boolean => code.host?.chatBusy(chatId) ?? false,
      changed: (chatId) => listeners.chatChanged?.(chatId),
    },
  });
  sideSessionsHolder.current = sideSessions;

  const scheduler = new Scheduler({
    store: triggers,
    fire: fireTrigger,
    onError: (trigger, error) =>
      notify({
        // Not "info": the native clients keep info notes in the inbox, so a failed trigger was silent.
        kind: 'task-result',
        title: `Trigger "${trigger.title}" failed`,
        body: error.message,
        triggerId: trigger.id,
      }),
  });

  telegram.sync();

  return {
    db,
    settings,
    registry,
    auth,
    chatgptPlan,
    copilotPlan,
    providers: providerStore,
    providerPricing,
    runtimes,
    workspaces,
    fileTransfers,
    agents,
    defaultAgentName,
    models,
    speech,
    memory,
    chats,
    codeSessions,
    workFolders,
    codeJobs,
    jobView,
    code,
    planFiles,
    engine,
    sideSessions,
    status,
    memos,
    wardrobe,
    backgrounds,
    gallery,
    attachments,
    skills: currentSkills,
    localSkills,
    codeExtensions: () => ({
      extensions: codeExtensionNames({ tools: toolPool, nodes: customNodes }),
      // A skill that runs as its own job with tools would act outside the session's mode: not given.
      skills: currentSkills().filter((skill) => !(skill.model && skill.tools.length > 0)).map((skill) => skill.name),
    }),
    mcpSkills: mcpSkills!,
    hooks,
    forgetBrowserProfile,
    redact: (text) => redactText(text, secretValues()),
    addedCardTools,
    syncTelegram: () => telegram.sync(),
    tools: toolPool,
    connectors,
    importedConnectors,
    secrets,
    workflows,
    customNodes,
    triggerPool,
    workflowRuns,
    workflowQueue,
    idempotency,
    knowledge,
    addKnowledge,
    profile,
    notifications,
    pushInfo: () => pushTransport?.info() ?? Promise.resolve({ platforms: [] }),
    notify,
    spentToday,
    spentTodayIncomplete,
    fileSnapshots,
    tasks,
    taskRunner,
    parkedRuns,
    resumeParked,
    approvals,
    telegram,
    chatTriggers,
    postUserMessage,
    forkSession,
    userQuestions,
    historyFile: (thread) => historyFiles.file(thread),
    async runWorkflow(agent: string, name: string, input?: JsonValue, options?: { pins?: boolean; eventId?: string }): Promise<WorkflowRunResult> {
      const workflow = workflows.get(agent, name);
      if (!workflow) throw new Error(`No workflow "${name}" for agent "${agent}".`);
      const eventKey = options?.eventId ? webhookIdempotencyKey(`${agent}/${name}`, options.eventId) : undefined;
      if (eventKey && !idempotency.claim(eventKey)) {
        return { name: workflow.name, ok: true, result: 'duplicate webhook event (skipped)', nodes: [] };
      }
      try {
        const items = await triggerItems(workflow, triggerPool, workflowRunner, { input });
        return await runWorkflowWithHandler(workflow, items, triggerPool.get(workflow.trigger.pool)?.kind ?? 'manual', options?.pins ? { usePins: true } : {});
      } catch (error) {
        if (eventKey) idempotency.release(eventKey);
        throw error;
      }
    },
    async runWorkflowFrom(agent: string, name: string, nodeId: string, runId: number): Promise<WorkflowRunResult> {
      const workflow = workflows.get(agent, name);
      if (!workflow) throw new Error(`No workflow "${name}" for agent "${agent}".`);
      const run = workflowRuns.get(runId);
      if (!run || run.workflow !== `${agent}/${name}`) throw new Error(`No stored run #${runId} of this workflow.`);
      const view = run.nodes.find((entry) => entry.id === nodeId);
      if (!view || view.input.length === 0) throw new Error('That node got no input in this run; run the whole workflow first.');
      // Nodes before it keep what they gave in that run, so $node["…"] still works.
      const outputs: Record<string, { json: Record<string, JsonValue>; items: Array<Record<string, JsonValue>> }> = {};
      for (const entry of run.nodes) {
        if (entry.output.length === 0) continue;
        const record = { json: entry.output[0]!.json, items: entry.output.map((item) => item.json) };
        outputs[entry.title] = record;
        outputs[entry.id] = record;
      }
      return runWorkflowWithHandler(workflow, view.input, 'จากกลางทาง', { usePins: true, startAt: { nodeId, input: view.input, outputs } });
    },
    testWorkflowNode: (workflow, node, input) => runWorkflowNode(workflow, node, input, workflowRunner),
    syncWorkflowSchedule,
    clearWorkflowSchedule,
    get google() {
      return oauth.google();
    },
    get microsoft() {
      return oauth.microsoft();
    },
    oauth,
    setOAuthReceiver: (receiver) => {
      oauthReceiver = receiver;
    },
    startOAuth: startOAuthAccount,
    connections,
    compactor,
    jobs,
    mesh,
    teamBoard,
    triggers,
    scheduler,
    mailWatch,
    calendarSync,
    setTunnelUrl: (url) => {
      if (!calendarFixed) calendarSync.setPublicUrl(url);
    },
    deps,
    usage,
    listeners,
    runTurn,
    async fire(id: number, payload?: string): Promise<string> {
      const trigger = triggers.get(id);
      if (!trigger) throw new Error(`No trigger #${id}.`);
      if (trigger.status === 'cancelled') throw new Error(`Trigger #${id} is cancelled.`);
      // A manual run leaves the schedule alone; only the time and result are recorded.
      triggers.markFired(id);
      const result = await fireTrigger(trigger, payload);
      triggers.setResult(id, result);
      return result;
    },
    history: (beforeId, limit = 50) =>
      messages.page(USER_THREAD, beforeId, limit).map((message) => ({
        id: message.id,
        role: message.role,
        agent: message.agent,
        text: message.text,
        createdAt: message.createdAt,
      })),
    async close() {
      scheduler.stop();
      mailWatch.stop();
      calendarSync.stop();
      await calendarSync.idle();
      workflowQueue.close();
      codeJobs.shutdown();
      codeReports.close();
      clearInterval(mcpHealthTimer);
      await mcp.close();
      closed = true;
      clearInterval(wakeTimer);
      clearTimeout(firstWake);
      approvals.close();
      await telegram.close();
      await jobs.idle();
      db.close();
    },
  };
}
