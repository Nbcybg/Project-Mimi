import { timingSafeEqual } from 'node:crypto';
import fs from 'node:fs';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import path from 'node:path';
import type {
  AgentEvent,
  AgentView,
  PackUpdateView,
  AttachmentView,
  CardView,
  ClientCapability,
  ClientInfo,
  LiveTurnView,
  ModelChoice,
  ClientMessage,
  JsonValue,
  MemoryView,
  OverseerView,
  PcMessage,
  QuestionRequest,
  PermissionRequest,
  ProviderConnect,
  ServerMessage,
  SettingsChange,
  SettingsView,
  SpeechStyle,
  UsageSnapshot,
  WorkflowNode,
  WorkflowView,
} from '@mimi/shared';
import { API_VERSION, CLIENT_CAPABILITIES, CLOSE_CLIENT_TOO_OLD, MAX_CARDS_PER_MESSAGE, MIN_CLIENT_API, NODE_TYPES, AGENT_PERMISSION_MODES, type AgentPermissionMode, type PcConsentOutcome, type PcConsentView, type PermissionScope } from '@mimi/shared';
import { WebSocket, WebSocketServer } from 'ws';
import { type AgentDefinition, deleteAgent, newBrowserProfileId, saveAgent, type ShellPolicy, shellPolicyOf, withoutRetiredTools } from '../agents/loader.ts';
import { checkGrant, copyPathTool, fileInfoTool, stopAllBackground } from '@mimi/pc-agent';
import type { FolderGrant } from '@mimi/shared';
import { type Access, applyMigration, CHOOSE_SHARED, type MigrationDeps, previewMigration, privateBlock } from '../workspaces/migration.ts';
import { settingsRefusal } from '../workspaces/agent-workspaces.ts';
import { classifyError } from '../errors.ts';
import { ensureOverseer, OVERSEER_NAME, overseerView as toOverseerView } from '../overseer/overseer.ts';
import { readSkillArchive, saveSkillArchive, skillArchive } from '../skills/skill-archive.ts';
import { addSkillFile, parseSkill, readSkillBody, removeSkillFile, saveSkill } from '../skills/skills.ts';
import { checkModelNeeds } from '../providers/model-requirements.ts';
import { importN8n } from '../workflows/n8n-import.ts';
import { importMake } from '../workflows/make-import.ts';
import { importZapier } from '../workflows/zapier-import.ts';
import { parseConnectorTriggerPool } from '../connectors/trigger-adapter.ts';
import { verifyConnectorWebhook } from '../workflows/connector-triggers.ts';
import { webhookEventId, webhookIdempotencyKey } from '../workflows/idempotency.ts';
import { contextFor, resolveString } from '../workflows/expressions.ts';
import { validateWorkflowNode, validateWorkflowView, type WorkflowValidationContext } from '../workflows/validate.ts';
import { AuthLimiter, clientAddress } from './auth-limiter.ts';
import { allowedOrigins, applyCors, originAllowed } from './cors.ts';
import { APP_VERSION, servePublicAssets } from './public-assets.ts';
import { sourceInfo } from './source-info.ts';
import { createBackup, listBackups } from '../backup/backup.ts';
import { pendingBrowserLogins, resolveBrowserLogin, wireBrowserLogin } from '../tools/browser-login-tools.ts';
import { cleanSearchService, type OwnSearchService, SEARCH_TEST_QUERY, SEARCH_TEST_TIMEOUT_MS, SearchError, sameServer, searchView, searchWith } from '../tools/search-services.ts';
import { AppSettings, MODEL_KEYS } from '../app/app-settings.ts';
import { presetSecretKey } from '../app/secrets.ts';
import { normalizeMailAccount } from '../notify/mail-watch.ts';
import { AgentImages } from '../chat/agent-images.ts';
import { AgentAssets } from '../chat/agent-assets.ts';
import { MEDIA_RETENTION_DAYS, MAX_ATTACHMENT_BYTES } from '../chat/attachments.ts';
import { assetBytes } from '../chat/media-usage.ts';
import { chatCsv } from '../chat/chat-export.ts';
import type { CoreConfig } from '../config.ts';
import { type Core, type CoreOptions, createCore } from '../core.ts';
import { startGoogleOAuth } from '../google/oauth-flow.ts';
import { HostedCallbacks, publicBaseUrl } from '../oauth/callback.ts';
import { serveCalendarPush } from '../calendar/push.ts';
import { serveAssetLinks } from './assetlinks.ts';
import { CHATGPT_PLAN_ID, CHATGPT_PLAN_NPM } from '../providers/chatgpt-plan.ts';
import { CLAUDE_SUBSCRIPTION_ID } from '../providers/claude-subscription.ts';
import { COPILOT_PLAN_API, COPILOT_PLAN_ID, COPILOT_PLAN_NPM } from '../providers/copilot-plan.ts';
import { buildCuratedView, curatedForProvider } from '../providers/curated.ts';
import { type DiscoveredModel, DiscoveryError, discoverModels } from '../providers/discovery.ts';
import { adapterByProvider } from '../providers/runtimes/adapters.ts';
import { checkSpeechKey, isSpeechModelInfo, speechKindOf } from '../providers/speech/providers.ts';
import { SpeechRequestError, SpeechSlots } from '../speech/speak.ts';
import { queuedView, TurnQueueStore } from '../chat/turn-queue.ts';
import { PLACEHOLDER_MODEL, type ProviderDef } from '../providers/settings.ts';
import {
  CUSTOM_PROVIDER_NPM,
  formatModelRef,
  type ModelRef,
  parseModelRef,
  type ResolvedProvider,
  userPricesFromUi,
} from '../providers/registry.ts';
import { resolveModelName } from '../providers/routing.ts';
import { resolveAllowedPath } from '@mimi/pc-agent';
import { toTriggerInfo } from '../scheduler/triggers.ts';
import { createChatApi } from './chat-api.ts';
import { handleHttpApi, readJson, type WebhookReply } from './http-api.ts';
import { PeerLink } from './peer-link.ts';
import { UploadSessions } from './upload-sessions.ts';
import { type PendingConsent, PcHub } from './pc-hub.ts';
import { WsBroker } from './ws-broker.ts';
import { agentPresets, presetOf } from '../agents/presets.ts';
import { QuickTunnel } from '../app/tunnel.ts';
import { PACK_CATALOG } from '../packs/catalog.ts';
import { type MimiPack, fetchPackText, PackInstaller, type PackOrigin, parsePack } from '../packs/packs.ts';
import { ChannelBridge } from '../channels/bridge.ts';
import { sendSlack, SlackHub } from '../channels/slack-socket.ts';
import { DEFAULT_TOKEN_SECRET, sendTelegram } from '../workflows/telegram.ts';
import { loadRemoteCatalog } from '../packs/remote-catalog.ts';
import { handleMcpMessage } from '../mcp/server.ts';

export interface MimiServer {
  core: Core;
  pc: PcHub;
  /** The port actually bound (useful when the configured port is 0). */
  port: number;
  /** True while some client shows the app in a window that is on screen. */
  someoneLooking(): boolean;
  /** Set by the desktop launcher: `POST /app/<action>` (with the token) asks it to show a window. */
  onAppAction?: (action: string) => void;
  close(): Promise<void>;
}

export { APP_VERSION, servePublicAssets };

/** A positive number of seconds from an env var, or `fallback` when it is unset or not a number. */
function envSeconds(name: string, fallback: number): number {
  const value = Number(process.env[name]);
  return Number.isFinite(value) && value > 0 ? value : fallback;
}
export function sameToken(given: unknown, expected: string): boolean {
  if (typeof given !== 'string') return false;
  const a = Buffer.from(given);
  const b = Buffer.from(expected);
  return a.length === b.length && timingSafeEqual(a, b);
}

function parse(data: unknown): Record<string, unknown> | null {
  try {
    const value: unknown = JSON.parse(String(data));
    return value && typeof value === 'object' ? (value as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

/** Finds permission decisions anywhere in an event, including inside sub-agent activity. */
function decisionsIn(event: AgentEvent): Array<Extract<AgentEvent, { type: 'permission-decision' }>> {
  if (event.type === 'permission-decision') return [event];
  return event.type === 'agent-activity' ? decisionsIn(event.event) : [];
}

/** The same for the questions themselves. */
function requestsIn(event: AgentEvent): PermissionRequest[] {
  if (event.type === 'permission-request') return [event.request];
  return event.type === 'agent-activity' ? requestsIn(event.event) : [];
}

/** A shell policy sent by a client; anything else means "as the agent has it". */
const shellChoice = (value: unknown): ShellPolicy | undefined => (value === 'off' || value === 'ask' || value === 'normal' ? value : undefined);

/** Folder grants sent by a client: read only unless it says write. */
const folderChoice = (value: unknown): FolderGrant[] =>
  (Array.isArray(value) ? value : []).flatMap((entry) => {
    const grant = entry as { path?: unknown; access?: unknown };
    const named = String(grant?.path ?? '').trim();
    return named ? [{ path: named, access: grant.access === 'write' ? ('write' as const) : ('read' as const) }] : [];
  });

/** The access chosen on a preview; a field left out means "as the agent has it". */
const accessChoice = (message: { shell?: unknown; sharedFolderRead?: unknown; folders?: unknown }): Access => ({
  ...(shellChoice(message.shell) ? { shell: shellChoice(message.shell) } : {}),
  ...(typeof message.sharedFolderRead === 'boolean' ? { sharedRead: message.sharedFolderRead } : {}),
  ...(message.folders === undefined ? {} : { folders: folderChoice(message.folders) }),
});

/**
 * HTTP + WebSocket front end of the core. UI clients and the PC agent connect to
 * `/ws` and authenticate with the shared token in their first frame; the built-in
 * web client is served at `/`.
 */
export async function startServer(
  config: CoreConfig & { token: string },
  coreOptions: CoreOptions = {},
): Promise<MimiServer> {
  // Read first: a wrong MIMI_SOURCE_URL stops the start before anything is open.
  const runningSource = sourceInfo();
  // A slow TLS/WS setup on a 38 kbps line must still get its hello in.
  const helloTimeoutMs = envSeconds('MIMI_HELLO_TIMEOUT_SECONDS', 30) * 1000;
  // A connection is dead only when nothing came in and nothing went out for this long.
  const wsDeadMs = envSeconds('MIMI_WS_DEAD_SECONDS', 90) * 1000;
  // Three checks per dead window, so one stalled sample never kills a live link.
  const heartbeatMs = Math.max(250, Math.min(30_000, Math.floor(wsDeadMs / 3)));
  const clients = new Set<WebSocket>();
  /** One peer per client socket: its capabilities, queue and liveness. */
  const peers = new Map<WebSocket, PeerLink>();
  const broadcast = (message: ServerMessage) => {
    for (const socket of clients) {
      const peer = peers.get(socket);
      if (!peer || socket.readyState !== WebSocket.OPEN) continue;
      if (!peer.accepts(message)) continue;
      if (message.type === 'chat-event') {
        if (!peer.subscribed(message.chatId)) continue;
        peer.chatEvent(message);
        continue;
      }
      // The same rule for the other frames that carry agent events: thinking only where it was asked for.
      if ((message.type === 'code-event' || message.type === 'event') && !peer.acceptsEvent(message.event)) continue;
      // A snapshot the peer parked because its queue was full is sent later.
      if (!peer.canSend(message)) continue;
      // Anything that is not a text delta goes out only after the text before it.
      peer.send(message);
    }
  };

  const broker = new WsBroker();
  const pc = new PcHub((online, name) => {
    broadcast({ type: 'pc-status', online, name });
    // A job pauses the moment its PC is gone, and carries on when it is back with the grant.
    jobsPcStatus(online);
  });
  let jobsPcStatus: (online: boolean) => void = () => {};
  const appSettings = AppSettings.load(config.appSettingsPath);
  // The zone chosen in the app wins over MIMI_TIMEZONE; every part of the core reads it
  // through config, so changing it in Settings needs no restart.
  const baseTimezone = config.timezone;
  if (appSettings.timezone) config.timezone = appSettings.timezone;
  if (appSettings.timezone) process.env.MIMI_TIMEZONE = appSettings.timezone;
  const core = await createCore(config, broker, {
    app: appSettings,
    ...coreOptions,
    pc,
  });
  // "Allow for this task / session / always" chosen in the chat also covers the PC agent's own question.
  // Calls of an unattended job carry its id; whether that is worth anything is for the PC to decide.
  pc.jobFor = (context) => core.codeJobs.jobFor(context.thread);
  pc.onJobEnded = (jobId, reason) => core.codeJobs.pcEnded(jobId, reason);
  jobsPcStatus = (online) => core.codeJobs.pcStatus(online);
  /** Node types as the editor sees them: the plugin node names the user's custom nodes. */
  const nodeTypesView = () => {
    const nodes = core.customNodes.list();
    const names = nodes.map((node) => node.name);
    const builtins = NODE_TYPES.map((spec) =>
      spec.type === 'plugin'
        ? { ...spec, fields: spec.fields.map((field) => (field.key === 'plugin' ? { ...field, options: names } : field)) }
        : spec,
    );
    // Custom nodes are real node types too: `custom:<name>` carries one config field.
    const custom = nodes.map((node) => ({
      type: `custom:${node.name}` as const,
      label: node.label,
      description: node.description,
      fields: [
        { key: 'config', label: 'config (JSON + expression)', type: 'json' as const, placeholder: '{"key": "{{ $json.Subject }}"}' },
        ...(node.fields ?? []),
      ],
      outputs: (node.outputs && node.outputs.length > 0 ? node.outputs : ['main']).map((key) => ({ key, label: key })),
    }));
    return [...builtins, ...custom];
  };
  // Providers used to live in user/data/app-settings.json; copy them into syncable files once.
  core.providers.migrate(
    Object.fromEntries(Object.entries(appSettings.providers).map(([id, entry]) => [id, { def: entry.def, models: entry.models }])),
  );
  // Provider prices cached from an earlier listing go stale after 6–24 hours; refresh them
  // in the background at startup. A failed refresh keeps serving the cached copy.
  const refreshStalePricing = async () => {
    // Every connected provider, not only the ones already cached: a provider connected
    // before this cache existed (or whose cache was cleared) must still get the prices
    // its own API reports. Without this an empty cache stays empty forever.
    const ids = new Set([...Object.keys(core.providerPricing.all()), ...core.providers.ids()]);
    for (const id of ids) {
      if (!core.providerPricing.isStale(id)) continue;
      let resolved: ResolvedProvider;
      try {
        resolved = core.registry.describe(id);
      } catch {
        continue;
      }
      const result = await core.providerPricing.refresh(id, () =>
        discoverModels({
          npm: resolved.npm,
          baseURL: resolved.api,
          apiKey: core.registry.credentialFor(id),
          headers: core.registry.discoveryHeaders(id, resolved.api),
        }),
      );
      if (!result.ok) console.warn(`provider-pricing: refresh of "${id}" failed (${result.error}); keeping cached prices`);
      else core.registry.reset();
    }
  };
  void refreshStalePricing();
  const images = new AgentImages(config.agentsDir);
  const assets = new AgentAssets(config.agentsDir);
  core.status.onChange = (agent, status) => {
    broadcast({ type: 'status', agent, status });
    // The gallery game: whoever lays a picture over the chat (the agent's gallery_show, or the
    // user's "แสดงในแชต") unlocks it on its first show. Say so once so open gallery pages refresh.
    const shown = status.situation;
    if (shown && core.gallery.get(agent, shown) && core.gallery.markShown(agent, shown)) {
      broadcast({ type: 'gallery-changed', agent });
    }
  };

  const hasKey = (provider: string) => {
    try {
      return core.registry.hasCredentials(provider);
    } catch {
      return false;
    }
  };
  /** True when the model is known and its provider can be called. */
  const usable = (ref: ModelRef) => {
    try {
      core.registry.info(ref);
      return hasKey(ref.provider);
    } catch {
      return false;
    }
  };
  /** Default model per capability: what the app saved, else the settings file. */
  const effectiveDefaults = (): ModelChoice => ({
    model: appSettings.defaults.model ?? core.settings.model,
    small_model: appSettings.defaults.small_model ?? core.settings.small_model,
    vision_model: appSettings.defaults.vision_model ?? core.settings.vision_model,
    transcript_model: appSettings.defaults.transcript_model ?? core.settings.transcript_model,
    web_model: appSettings.defaults.web_model ?? core.settings.web_model,
    image_model: appSettings.defaults.image_model ?? core.settings.image_model,
    speech_model: appSettings.defaults.speech_model ?? core.settings.speech_model,
    speech_voice: appSettings.defaults.speech_voice ?? core.settings.speech_voice,
    video_model: appSettings.defaults.video_model ?? core.settings.video_model,
  });
  /** What the screens get: the placeholder is "none chosen", or the setup wizard lets a new user past its model step. */
  const shownDefaults = (): ModelChoice => {
    const defaults = effectiveDefaults();
    return defaults.model === PLACEHOLDER_MODEL ? { ...defaults, model: '' } : defaults;
  };
  /** A model string is `provider/model` or the name of a preset from the model pool. */
  const modelRef = (name: string) => resolveModelName(name, appSettings.presets);
  /** Rejects a model choice that is unknown, or that the catalog says cannot do the job. */
  const checkModels = (choice: ModelChoice) => {
    for (const key of MODEL_KEYS) {
      const value = choice[key];
      if (!value) continue;
      checkModelNeeds(key, value, core.registry.info(modelRef(value)));
    }
  };

  const backgroundsMessage = (saved?: string): ServerMessage => ({
    type: 'backgrounds',
    items: core.backgrounds.list(),
    settings: core.backgrounds.settings(),
    ...(saved ? { saved } : {}),
  });

  /** Tools in an agent's list that its folder or shell settings turn off. */
  const offTools = (name: string): Array<{ name: string; reason: string }> => {
    const agent = core.agents.get(name);
    const settings = { private: agent.workspace === 'private', shell: shellPolicyOf(agent), ...(agent.workingFolder ? { workingFolder: agent.workingFolder } : {}) };
    const listed = [...new Set(agent.tools.flatMap((entry) => core.tools.mcp?.expand(entry) ?? [entry]))];
    return listed.flatMap((entry) => {
      const tool = core.tools.get(entry);
      const reason = tool && settingsRefusal(settings, tool);
      return reason ? [{ name: entry, reason }] : [];
    });
  };

  const agentsMessage = (saved?: string): ServerMessage => ({
    type: 'agents',
    agents: core.agents.names().map((name) => {
      const { displayName, description, intro, systemPrompt, models, tools, lazyTools, permissions, permissionMode, overseerPowers, workspace, browserProfile, shellPolicy, workingFolder, requiresFolder, sharedFolder, folders, skills, canMessage, budgets, character, idleMotion } =
        core.agents.get(name);
      return {
        name,
        displayName,
        description,
        intro,
        systemPrompt,
        models,
        // With the cards an older file gets at run time: the editor shows them ticked, so they can be unticked.
        tools: [...tools, ...core.addedCardTools(core.agents.get(name))],
        ...(lazyTools ? { lazyTools: true } : {}),
        permissions,
        permissionMode: permissionMode ?? 'ask',
        // Always said, so a switch in an editor shows what is really on (and can turn it off).
        overseerPowers: Boolean(overseerPowers),
        privateWorkspace: workspace === 'private',
        browserProfile: browserProfile ? ('own' as const) : ('shared' as const),
        shellPolicy: shellPolicy ?? 'default',
        sharedFolderRead: sharedFolder === 'read',
        folders: folders ?? [],
        workingFolder: workingFolder ?? '',
        ...(requiresFolder ? { requiresFolder } : {}),
        // Said, not silent: what is in the list and will not run, so it can be put right.
        offTools: offTools(name),
        skills,
        canMessage,
        budgets,
        status: core.status.get(name),
        avatar: images.version(name, 'avatar'),
        portrait: images.version(name, 'portrait'),
        sprites: images.sprites(name)?.list() ?? {},
        character: character ?? 'sprite',
        idleMotion: idleMotion ?? null,
        model: assets.modelVersion(name),
        motions: assets.motions(name),
      };
    }),
    tools: core.tools.views(),
    defaultAgent: core.defaultAgentName(),
    saved,
  });

  /** The Overseer setup screen: its model and whether that provider can be called. */
  const overseerState = (): OverseerView => {
    const agent = ensureOverseer(config.agentsDir);
    const model = agent.models.model?.trim() ?? '';
    let providerConnected = false;
    if (model) {
      try {
        providerConnected = hasKey(modelRef(model).provider);
      } catch {
        providerConnected = false;
      }
    }
    return toOverseerView(agent, providerConnected);
  };
  const overseerMessage = (saved?: boolean): ServerMessage => ({
    type: 'overseer',
    overseer: overseerState(),
    ...(saved ? { saved } : {}),
  });

  /** The tool pool for the tools screen: definitions, presets and what agents cannot see. */
  const toolsMessage = (saved?: string): ServerMessage => ({
    type: 'tools',
    tools: core.tools.views(),
    presets: core.tools.presetViews(),
    custom: core.tools.customSpecs(),
    secretKeys: core.tools.secretKeys(),
    mcp: core.tools.mcp?.views() ?? [],
    connectors: core.connectors.list(),
    connections: core.connections.views(),
    saved,
  });

  const connectionsMessage = (saved?: boolean): ServerMessage => ({
    type: 'connector-connections',
    connections: core.connections.views(),
    connectors: core.connectors.list(),
    ...(saved ? { saved } : {}),
  });

  const triggersMessage = (): ServerMessage => ({ type: 'triggers', triggers: core.triggers.list().map(toTriggerInfo) });

  const impactDeps = {
    tool: (name: string) => core.tools.get(name),
    expand: (name: string) => core.tools.mcp?.expand(name),
    models: core.models,
  };
  /** What the preview of a move to a private folder reads and does. */
  const migrationDeps: MigrationDeps = {
    ...impactDeps,
    agent: (name) => {
      if (name === OVERSEER_NAME || !core.agents.names().includes(name)) throw new Error(`Agent "${name}" does not exist.`);
      return core.agents.get(name);
    },
    save: (agent) => void saveAgent(config.agentsDir, agent),
    history: (agent, limit) =>
      (core.db.prepare("SELECT content FROM messages WHERE role = 'assistant' AND agent = ? ORDER BY id DESC LIMIT ?").all(agent, limit) as Array<{ content: string }>).map((row) => row.content),
    workflows: (agent) => core.workflows.list().filter((workflow) => workflow.agent === agent),
    now: () => {
      const folders = pc.online ? pc.allowedDirs : config.allowedDirs;
      return { base: folders[0] ?? config.allowedDirs[0]!, folders: [...folders], onPc: pc.online };
    },
    probe: async (agent, relative) => {
      try {
        const about = await core.deps.executor.execute(fileInfoTool, { path: relative }, { traceId: 'workspace-preview', thread: 'workspace', agent, allowedDirs: config.allowedDirs });
        return /^type: folder$/m.test(about) ? 'folder' : 'file';
      } catch {
        return 'missing';
      }
    },
    copy: async (agent, from, to) => {
      await core.deps.executor.execute(copyPathTool, { from, to }, { traceId: `workspace-migrate-${agent}`, thread: 'workspace', agent, allowedDirs: config.allowedDirs });
    },
    prepare: (agent) => void core.workspaces.folders(agent),
    grantProblems: (grants) => grantProblems(grants),
  };

  /**
   * Why folders cannot be granted, found while they are being chosen. On this machine each is
   * checked for real; a connected PC checks its own again at every call, so here only the shape
   * is checked against the folders it reports.
   */
  function grantProblems(grants: FolderGrant[]): string[] {
    if (grants.length === 0) return [];
    if (pc.online) {
      return grants.flatMap((grant) => {
        const paths = grant.path.includes('\\') ? path.win32 : path.posix;
        const within = pc.allowedDirs.some((dir) => {
          const relative = paths.relative(dir, grant.path);
          return paths.isAbsolute(grant.path) && relative !== '..' && !relative.startsWith(`..${paths.sep}`) && !paths.isAbsolute(relative);
        });
        return within ? [] : [`"${grant.path}": it is not inside the folders the connected PC allows`];
      });
    }
    const base = config.allowedDirs[0]!;
    fs.mkdirSync(base, { recursive: true });
    const guarded = [config.agentsDir, config.dataDir, config.skillsDir, config.workflowsDir, config.toolsDir, config.nodesDir, config.providersDir, config.triggersDir];
    return grants.flatMap((grant) => {
      const checked = checkGrant(base, grant, config.allowedDirs);
      if ('problem' in checked) return [checked.problem];
      const holds = guarded.some((entry) => [path.relative(checked.folder, entry), path.relative(entry, checked.folder)].some((relative) => !relative.startsWith('..') && !path.isAbsolute(relative)));
      return holds ? [`"${grant.path}": it holds Mimi's own files`] : [];
    });
  }

  /** The folder a definition needs, and the one it names. A new agent copied from a preset gets the preset's rule. */
  const folderNeed = (view: AgentView, current: AgentDefinition | undefined): { requiresFolder?: 'repo' | 'folder'; workingFolder?: string } => {
    const asked = view.requiresFolder === 'repo' || view.requiresFolder === 'folder' ? view.requiresFolder : undefined;
    const requiresFolder = current ? (current.requiresFolder ?? asked) : (presetOf(String(view.systemPrompt ?? ''))?.requiresFolder ?? asked);
    const workingFolder = view.workingFolder === undefined ? current?.workingFolder : String(view.workingFolder).trim() || undefined;
    return { ...(requiresFolder ? { requiresFolder } : {}), ...(workingFolder ? { workingFolder } : {}) };
  };
  const notARepo = (folder: string) => `"${folder}" ไม่ใช่ git repo (ไม่มี .git) — เลือกโฟลเดอร์รากของ repo`;
  /** With a PC connected the repository is on it: the PC is asked, inside its own allowed folders. */
  /** null: nothing to ask, so the save runs at once and messages keep their order. */
  const checkRepoOnPc = (view: AgentView, renameFrom?: string): Promise<void> | null => {
    if (!pc.online) return null;
    const existing = renameFrom ?? String(view.name ?? '').trim().toLowerCase();
    const current = core.agents.names().includes(existing) ? core.agents.get(existing) : undefined;
    const { requiresFolder, workingFolder } = folderNeed(view, current);
    // A folder already saved was checked when it was chosen.
    if (requiresFolder !== 'repo' || !workingFolder || workingFolder === current?.workingFolder) return null;
    // A folder that cannot be given at all is refused by the save, with that reason.
    if (grantProblems([{ path: workingFolder, access: 'write' }]).length > 0) return null;
    const slash = workingFolder.includes('\\') ? '\\' : '/';
    const marker = `${workingFolder.replace(/[\\/]+$/, '')}${slash}.git`;
    const context = { traceId: 'workspace-check', thread: 'workspace', agent: 'workspace-check', allowedDirs: config.allowedDirs };
    return Promise.resolve(core.deps.executor.execute(fileInfoTool, { path: marker }, context)).then(
      () => undefined,
      (error: Error) => {
        throw new Error(`${notARepo(workingFolder)} (${error.message})`);
      },
    );
  };

  /** Creates or replaces an agent file from the editor. Everything is validated before it is written. */
  /** `chosen`: the person saved it from the editor, so a card tool that is not in the list was left out on purpose. */
  const saveAgentView = (view: AgentView, renameFrom?: string, chosen = false) => {
    const name = String(view.name ?? '').trim().toLowerCase();
    if (name === OVERSEER_NAME || renameFrom === OVERSEER_NAME) {
      throw new Error('"overseer" is reserved for AI Overseer; change its model on the Overseer screen.');
    }
    const models: ModelChoice = {};
    for (const key of MODEL_KEYS) {
      const value = view.models?.[key]?.trim();
      if (value) models[key] = value;
    }
    // The voice rides with the models but is not one: no capability check, no preset.
    const speechVoice = view.models?.speech_voice?.trim().slice(0, 200);
    if (speechVoice) models.speech_voice = speechVoice;
    checkModels(models);
    const tools = withoutRetiredTools((view.tools ?? []).map(String));
    core.tools.select(tools); // unknown tools, or untrusted-content + shell together
    const skills = [...new Set((view.skills ?? []).map(String))];
    const hub = core.skills().map((skill) => skill.name);
    for (const skill of skills) {
      if (!hub.includes(skill)) throw new Error(`Skill "${skill}" does not exist.`);
    }
    const canMessage = (view.canMessage ?? []).map(String).filter((peer) => peer !== name);
    const known = core.agents.names();
    for (const peer of canMessage) {
      if (!core.agents.has(peer)) throw new Error(`Agent "${peer}" does not exist.`);
    }
    if (renameFrom !== name && known.includes(name)) throw new Error(`An agent named "${name}" already exists.`);
    // A file that cannot be loaded says why here; renaming from it would only leave a copy behind.
    if (renameFrom && !known.includes(renameFrom) && core.agents.has(renameFrom)) core.agents.get(renameFrom);
    if (core.wardrobe.has(name)) throw new Error(`"${name}" is already the id of an outfit; {{${name}}} cannot mean both.`);

    const character = view.character === 'vrm' ? 'vrm' : 'sprite';
    const idleMotion = view.idleMotion?.trim() || undefined;
    if (idleMotion !== undefined) {
      if (character !== 'vrm') throw new Error('An idle motion needs the character to be "vrm".');
      if (!/^[a-z0-9][a-z0-9_-]*$/.test(idleMotion)) throw new Error('Invalid idle motion name.');
      // During a rename the motions still live in the old folder; they move after the agent file is written.
      const motionOwner = renameFrom && renameFrom !== name ? renameFrom : name;
      if (!assets.motions(motionOwner).some((motion) => motion.name === idleMotion)) {
        throw new Error(`Idle motion "${idleMotion}" has not been uploaded.`);
      }
    }

    const existing = renameFrom ?? name;
    const current = known.includes(existing) ? core.agents.get(existing) : undefined;
    const permissions: Record<string, 'allow' | 'ask' | 'deny'> = view.permissions === undefined ? { ...(current?.permissions ?? {}) } : {};
    if (view.permissions !== undefined) {
      for (const [tool, mode] of Object.entries(view.permissions)) {
        if (mode === 'allow' || mode === 'ask' || mode === 'deny') permissions[tool] = mode;
      }
    }
    const lazyTools = view.lazyTools === undefined ? Boolean(current?.lazyTools) : view.lazyTools === true;
    const permissionMode: AgentPermissionMode = AGENT_PERMISSION_MODES.includes(view.permissionMode as AgentPermissionMode)
      ? (view.permissionMode as AgentPermissionMode)
      : (current?.permissionMode ?? 'ask');
    const overseerPowers = view.overseerPowers === undefined ? Boolean(current?.overseerPowers) : view.overseerPowers === true;
    if (overseerPowers) {
      // The same rule the Overseer lives by: the powers include run_shell, and third-party
      // content next to shell is how a prompt-injected page would reach the machine.
      const untrusted = core.tools.select(tools).find((tool) => tool.untrustedInput && !tool.allowWithShell);
      if (untrusted) {
        throw new Error(`Overseer powers include run_shell, so "${untrusted.name}" (third-party content) cannot be added to this agent. Use browser_open for web pages.`);
      }
    }
    const shellPolicy: ShellPolicy | undefined =
      view.shellPolicy === undefined ? current?.shellPolicy : view.shellPolicy === 'off' || view.shellPolicy === 'ask' || view.shellPolicy === 'normal' ? view.shellPolicy : undefined;
    if (current && current.workspace !== 'private' && view.privateWorkspace === true) {
      throw new Error('An agent that already works in the shared folders moves only through the preview (its relative paths change): use "workspace-preview", then "workspace-migrate".');
    }
    const { requiresFolder, workingFolder } = folderNeed(view, current);
    if (requiresFolder && !workingFolder) {
      throw new Error(
        `"${name}" ต้องเลือก${requiresFolder === 'repo' ? ' git repo ที่จะทำงาน' : 'โฟลเดอร์ที่จะให้จัดการ'}ตอนสร้าง (workingFolder) — Mimi ไม่สร้างเป็นโฟลเดอร์ว่าง และไม่ใช้โฟลเดอร์ที่อนุญาตแรกหรือโฟลเดอร์รวมแทนให้`,
      );
    }
    if (workingFolder) {
      const problems = grantProblems([{ path: workingFolder, access: 'write' }]);
      if (problems.length > 0) throw new Error(`The working folder of "${name}" cannot be used: ${problems.join('; ')}`);
      // With a PC connected, the repository is there: it is asked before this runs (see 'agent-save').
      if (requiresFolder === 'repo' && !pc.online && !fs.existsSync(path.join(workingFolder, '.git'))) throw new Error(notARepo(workingFolder));
    }
    const definition: AgentDefinition = {
      name,
      displayName: String(view.displayName ?? '').trim(),
      description: String(view.description ?? '').trim(),
      intro: String(view.intro ?? '').trim(),
      systemPrompt: String(view.systemPrompt ?? ''),
      models,
      tools,
      ...(lazyTools ? { lazyTools: true } : {}),
      permissions,
      ...(permissionMode !== 'ask' ? { permissionMode } : {}),
      ...(overseerPowers ? { overseerPowers: true } : {}),
      ...(shellPolicy ? { shellPolicy } : {}),
      ...(workingFolder ? { workingFolder } : {}),
      ...(requiresFolder ? { requiresFolder } : {}),
      ...((view.sharedFolderRead ?? current?.sharedFolder === 'read') ? { sharedFolder: 'read' as const } : {}),
      folders: view.folders === undefined ? current?.folders : folderChoice(view.folders),
      skills,
      canMessage,
      character,
      idleMotion,
      budgets: {
        maxRounds: Number(view.budgets?.maxRounds) || 12,
        maxTokens: Number(view.budgets?.maxTokens) || 200_000,
      },
    };
    // A new agent gets a folder of its own unless it was said otherwise. Nothing here decides
    // on the user's behalf that it should use all allowed folders: when it cannot be private,
    // creating it fails and says why. An existing one keeps what it has.
    const privateWorkspace = current ? (view.privateWorkspace === undefined ? current.workspace === 'private' : view.privateWorkspace === true) : view.privateWorkspace !== false;
    if (privateWorkspace) {
      const blocked = privateBlock(definition, impactDeps);
      if (blocked) throw new Error(`${blocked}. ${CHOOSE_SHARED}`);
      const problems = grantProblems(definition.folders ?? []);
      if (problems.length > 0) throw new Error(`These folders cannot be given to "${name}": ${problems.join('; ')}`);
    }
    // The same rule for the browser: a new agent gets its own, an existing one keeps what it has
    // (its logins are there) until it is switched here.
    const wanted = view.browserProfile ?? (current ? (current.browserProfile ? 'own' : 'shared') : 'own');
    const browserProfile = wanted === 'own' ? (current?.browserProfile ?? newBrowserProfileId()) : undefined;
    const toolsOff = [...new Set([...(current?.toolsOff ?? []), ...(chosen ? core.addedCardTools({ ...definition, ...(privateWorkspace ? { workspace: 'private' as const } : {}) }) : [])])].filter((tool) => !tools.includes(tool));
    saveAgent(config.agentsDir, { ...definition, ...(toolsOff.length > 0 ? { toolsOff } : {}), ...(privateWorkspace ? { workspace: 'private' as const } : {}), ...(browserProfile ? { browserProfile } : {}) });
    if (current?.browserProfile && current.browserProfile !== browserProfile) void core.forgetBrowserProfile(current.browserProfile);
    if (renameFrom && renameFrom !== name && known.includes(renameFrom)) {
      // Peers that could message the old name keep that right under the new one.
      for (const other of known) {
        if (other === renameFrom) continue;
        const peer = core.agents.get(other);
        if (peer.canMessage.includes(renameFrom)) {
          saveAgent(config.agentsDir, {
            ...peer,
            canMessage: peer.canMessage.map((entry) => (entry === renameFrom ? name : entry)),
          });
        }
      }
      // The pictures and the 3D model live in the agent's folder, so they move before it is removed.
      images.rename(renameFrom, name);
      assets.rename(renameFrom, name);
      deleteAgent(config.agentsDir, renameFrom);
      // Chats, status and notes follow the agent to its new name.
      core.chats.renameAgent(renameFrom, name);
      core.profile.renameAgent(renameFrom, name);
      core.backgrounds.renameAgent(renameFrom, name);
      core.status.rename(renameFrom, name);
      core.memos.rename(renameFrom, name);
      // Forever and session approvals follow the agent, so a rename never loses them.
      core.deps.gate.renameAgent(renameFrom, name);
      // Its own folder (on this machine) and the record of what it shared.
      core.workspaces.rename(renameFrom, name);
      core.fileTransfers.renameAgent(renameFrom, name);
    }
    // Created with tools its settings turn off: told at once, not discovered later.
    const off = current ? [] : offTools(name);
    if (off.length > 0) {
      core.notify({
        kind: 'info',
        title: `${definition.displayName || name}: บางเครื่องมือปิดอยู่`,
        body: `ปิดเพราะการตั้งค่าโฟลเดอร์/shell: ${off.map((tool) => tool.name).join(', ')} — เพิ่มโฟลเดอร์ หรือเปลี่ยนการตั้งค่าได้ที่หน้า agent`,
        agent: name,
      });
    }
    // Made now, so the folder is there to be seen and to be filled.
    if (privateWorkspace) {
      try {
        core.workspaces.folders(name);
      } catch (error) {
        console.warn(`workspace of ${name}: ${(error as Error).message}`);
      }
    }
    return name;
  };

  /** What the shared validators may ask the running app. */
  const workflowRules: WorkflowValidationContext = {
    hasAgent: (name) => core.agents.names().includes(name),
    hasTool: (name) => core.tools.get(name) !== undefined,
    hasTrigger: (pool) => core.triggerPool.get(pool) !== undefined,
    workflowNames: (agent) => core.workflows.names(agent),
    hasCustomNode: (name) => core.customNodes.get(name) !== undefined,
  };
  const validateNode = (node: WorkflowNode, agent: string) => validateWorkflowNode(node, agent, workflowRules);
  const validateWorkflow = (view: WorkflowView) => validateWorkflowView(view, workflowRules);

  /** Packs: catalog and installed records (user/packs), installed through the same checks as the editors. */
  const readCatalog = async () => {
    const loaded = await loadRemoteCatalog(process.env, { stateFile: path.join(config.dataDir, 'pack-catalog.json'), reserved: PACK_CATALOG.map((pack) => pack.id) });
    if (loaded.status.error) console.warn(`remote pack catalog: ${loaded.status.error}`);
    return loaded;
  };
  let remoteCatalog = await readCatalog();
  const packs = new PackInstaller(
    {
      dir: path.join(config.userDir, 'packs'),
      imported: core.importedConnectors,
      connector: (key) => core.connectors.get(key),
      tool: (name) => core.tools.get(name),
      agentNames: () => core.agents.names(),
      saveAgent: (view) => {
        saveAgentView(view);
      },
      deleteAgent: (name) => {
        const ownBrowser = core.agents.names().includes(name) ? core.agents.get(name).browserProfile : undefined;
        if (!deleteAgent(config.agentsDir, name)) return false;
        if (ownBrowser) void core.forgetBrowserProfile(ownBrowser);
        core.chats.forgetAgent(name);
        core.status.forget(name);
        core.memos.forget(name);
        core.profile.forgetAgent(name);
        core.backgrounds.forgetAgent(name);
        core.deps.gate.forgetAgent(name);
        images.forget(name);
        assets.forget(name);
        for (const workflow of core.workflows.forgetAgent(name)) {
          core.clearWorkflowSchedule(`${name}/${workflow}`);
          core.workflowRuns.forget(`${name}/${workflow}`);
          core.parkedRuns.forget(`${name}/${workflow}`);
        }
        return true;
      },
      hasTrigger: (pool) => core.triggerPool.get(pool) !== undefined,
      workflowNames: (agent) => core.workflows.names(agent),
      saveWorkflow: (view) => {
        validateWorkflow(view);
        core.syncWorkflowSchedule(core.workflows.save(view));
      },
      workflow: (agent, name) => core.workflows.list(agent).find((entry) => entry.name === name),
      agentFields: (name) => {
        if (!core.agents.names().includes(name)) return undefined;
        const agent = core.agents.get(name);
        return { displayName: agent.displayName ?? agent.name, description: agent.description, systemPrompt: agent.systemPrompt, tools: agent.tools };
      },
      updateAgent: (name, fields) => {
        // The same check as the editor; models, skills, budgets and folders stay as they are.
        core.deps.tools.select(fields.tools);
        saveAgent(config.agentsDir, { ...core.agents.get(name), ...fields });
      },
      deleteWorkflow: (agent, name) => {
        const id = `${agent}/${name}`;
        if (!core.workflows.delete(agent, name)) return false;
        core.clearWorkflowSchedule(id);
        core.workflowRuns.forget(id);
        core.parkedRuns.forget(id);
        return true;
      },
      deleteConnector: (key) => core.importedConnectors.remove(key),
      connectorInUse: (key, ignore) => {
        const prefix = `${key}_`;
        const skippedWorkflows = new Set(ignore.workflows ?? []);
        for (const workflow of core.workflows.list()) {
          if (skippedWorkflows.has(`${workflow.agent}/${workflow.name}`)) continue;
          for (const node of workflow.nodes) {
            if (node.type === 'connector' && node.config?.connector === key) return true;
            if (node.type === 'tool' && typeof node.config?.tool === 'string' && node.config.tool.startsWith(prefix)) return true;
          }
        }
        const skippedAgents = new Set(ignore.agents ?? []);
        for (const agent of core.agents.names()) {
          if (skippedAgents.has(agent)) continue;
          if (core.agents.get(agent).tools.some((tool) => tool.startsWith(prefix))) return true;
        }
        return false;
      },
      credentialOk: (kind, key) => {
        if (kind === 'provider') return core.registry.available().length > 0;
        if (kind === 'connector') return core.connections.views().some((entry) => entry.connector === key && entry.connected);
        if (kind === 'google' || kind === 'microsoft') return core.oauth.views().some((account) => account.service === kind && account.connected);
        return Boolean(core.secrets.get(key) ?? process.env[key]);
      },
    },
    PACK_CATALOG,
    remoteCatalog.packs,
  );
  const packsMessage = (): ServerMessage => ({ type: 'packs', catalog: packs.catalogViews(), installed: packs.installed(), remote: remoteCatalog.status });
  // ชีวิตของ hook (`user/hooks.json`) สำหรับหน้าจัดการ: ไฟล์เสียยังคืนรายการดีล่าสุด + เหตุผล
  const hooksMessage = (saved?: boolean): ServerMessage => {
    const view = core.hooks.view();
    return { type: 'hooks', hooks: view.hooks, ...(view.broken ? { broken: view.broken } : {}), ...(saved ? { saved: true } : {}) };
  };

  // On a server (MIMI_PUBLIC_URL or Railway's domain) OAuth providers send the browser back to
  // this core's own /oauth/callback; on a computer the sign-in uses a temporary local port.
  const publicUrl = publicBaseUrl(process.env);
  const hostedCallbacks = publicUrl ? new HostedCallbacks(publicUrl) : undefined;
  const oauthReceiver = hostedCallbacks?.receiver;
  core.setOAuthReceiver(oauthReceiver);

  // One-click public address for a core on a computer (webhooks, calendar push). A hosted
  // core already has one; a short password would be the only thing between it and the internet.
  let listenPort = config.port;
  const tunnelUnavailable = publicUrl
    ? 'Mimi นี้มีที่อยู่สาธารณะอยู่แล้ว (MIMI_PUBLIC_URL / โฮสต์) ไม่ต้องใช้ tunnel'
    : config.token.length < 16
      ? 'รหัสผ่านของ Mimi (MIMI_TOKEN) สั้นเกินไปสำหรับเปิดให้เข้าจากอินเทอร์เน็ต: ตั้งให้ยาวอย่างน้อย 16 ตัวก่อน'
      : undefined;
  const namedTunnel = (() => {
    const name = process.env.MIMI_CLOUDFLARED_TUNNEL?.trim();
    if (!name) return undefined;
    const config = process.env.MIMI_CLOUDFLARED_CONFIG?.trim();
    const url = process.env.MIMI_CLOUDFLARED_URL?.trim();
    return { name, ...(config ? { config } : {}), ...(url ? { url } : {}) };
  })();
  const tunnel = new QuickTunnel({
    port: () => listenPort,
    ...(namedTunnel ? { named: namedTunnel } : {}),
    onChange: (view) => {
      core.setTunnelUrl(view.state === 'on' ? (view.url ?? null) : null);
      broadcast({ type: 'settings', settings: settingsView() });
    },
  });

  /** What the settings screen shows. Keys themselves are never sent back to a client. */
  const settingsView = (): SettingsView => {    const defaultAgent = core.defaultAgentName();
    const available = core.registry.available();
    const catalog = core.registry.catalogProviders();
    const inCatalog = new Set(catalog.map((provider) => provider.id));
    const stored = core.providers.list();
    const mediaUsage = core.attachments.usage();
    const mediaAssets = assetBytes([config.agentsDir, config.backgroundsDir, config.wardrobeDir]);
    const chatUsage = core.db
      .prepare(`SELECT COUNT(*) AS messages, COALESCE(SUM(length(CAST(text AS BLOB)) + length(CAST(content AS BLOB))), 0) AS bytes FROM messages WHERE role IN ('user', 'assistant')`)
      .get() as { messages: number; bytes: number };
    const attachmentUsage = core.db
      .prepare(`SELECT COALESCE(SUM(length(CAST(text AS BLOB)) + length(CAST(caption AS BLOB))), 0) AS bytes FROM attachments`)
      .get() as { bytes: number };
    // Connected providers, plus ones added in the app that lost their credential.
    const shown = new Set([
      ...available.map((provider) => provider.id),
      ...Object.keys(stored),
      ...Object.keys(appSettings.providers),
    ]);
    const optionString = (id: string, key: string): string | undefined => {
      const options = stored[id]?.def.options ?? appSettings.providers[id]?.def.options ?? core.settings.provider[id]?.options;
      const value = options?.[key];
      return typeof value === 'string' && value ? value : undefined;
    };
    const providerViews = [...shown].sort().map((id) => {
      const provider = core.registry.describe(id);
      const modelIds = stored[id]?.models ?? appSettings.providers[id]?.models ?? [];
      const card = curatedForProvider(id, provider.canonical);
      const azureResourceName = optionString(id, 'resourceName');
      const awsProfile = optionString(id, 'profile');
      const awsRegion = optionString(id, 'region');
      return {
        id,
        name: provider.name,
        baseURL: provider.api ?? null,
        connected: hasKey(id),
        custom: provider.canonical ? false : !inCatalog.has(id),
        models: available.find((entry) => entry.id === id)?.models.length ?? modelIds.length,
        modelIds,
        ...(provider.canonical ? { canonical: provider.canonical } : {}),
        ...(card ? { category: card.category, logoId: card.id } : {}),
        ...(azureResourceName ? { azureResourceName } : {}),
        ...(awsProfile ? { awsProfile } : {}),
        ...(awsRegion ? { awsRegion } : {}),
      };
    });
    return {
      providers: providerViews,
      catalog,
      curated: buildCuratedView(providerViews, (catalogId) => catalog.find((entry) => entry.id === catalogId)?.baseURL ?? null),
      models: available.flatMap((provider) =>
        provider.models.map((model) => {
          const badges = model.inputs
            ? model.inputs.filter((kind) => kind !== 'text').map((kind) => ` [${kind}]`).join('')
            : model.imageInput
              ? ' [image]'
              : '';
          const ref = formatModelRef(model.ref);
          const userPrice = userPricesFromUi(appSettings.ui)[ref];
          return {
            ref,
            label: `${provider.name} · ${model.name}${badges}${model.cost ? ` ($${model.cost.input}/$${model.cost.output})` : ' (ไม่ทราบราคา — ค่าใช้จ่ายไม่ครบ)'}`,
            ...(model.type ? { type: model.type } : {}),
            ...(model.inputs ? { input: model.inputs } : {}),
            ...(model.outputs ? { output: model.outputs } : {}),
            ...(model.outputLimit ? { outputLimit: model.outputLimit } : {}),
            ...(model.reasoning === undefined ? {} : { reasoning: model.reasoning }),
            ...(model.cost
              ? { cost: { input: model.cost.input, output: model.cost.output, cacheRead: model.cost.cacheRead, cacheWrite: model.cost.cacheWrite } }
              : { costUnknown: true }),
            ...(model.costSource ? { costSource: model.costSource } : {}),
            ...(userPrice ? { userPrice } : {}),
            contextLimit: model.contextLimit,
          };
        }),
      ),
      defaults: shownDefaults(),
      presets: chatApi.presetViews(),
      agents: core.agents.names().filter((name) => name !== OVERSEER_NAME).length,
      allowedDirs: [...config.allowedDirs],
      projectRoots: [...config.projectRoots],
      google: { hasClient: core.google.hasClient, connected: core.google.isConfigured },
      microsoft: {
        hasClient: core.microsoft.hasClient,
        connected: core.microsoft.isConfigured,
        hasSecret: core.oauth.views().some((account) => account.service === 'microsoft' && account.default && account.hasSecret) || Boolean(process.env.MICROSOFT_CLIENT_SECRET),
      },
      accounts: core.oauth.views(),
      mailAccounts: core.mailWatch.views(),
      calendar: core.calendarSync.view(),
      ...(hostedCallbacks ? { oauthRedirectUri: hostedCallbacks.redirectUri } : {}),
      preferences: appSettings.preferences,
      spentTodayUsd: core.spentToday(),
      spentTodayIncomplete: core.spentTodayIncomplete(),
      permissionGrants: core.deps.gate.alwaysAllowed(),
      permissionAgentGrants: core.deps.gate.alwaysGrantsByAgent(),
      storage: {
        media: { usedBytes: mediaUsage.bytes, quotaBytes: appSettings.storage.mediaQuotaBytes, files: mediaUsage.files },
        userMedia: { usedBytes: mediaAssets, quotaBytes: appSettings.storage.userMediaQuotaBytes },
        chat: {
          usedBytes: Number(chatUsage.bytes) + Number(attachmentUsage.bytes),
          quotaBytes: appSettings.storage.chatQuotaBytes,
          messages: Number(chatUsage.messages),
        },
        retentionDays: MEDIA_RETENTION_DAYS,
      },
      toolKeys: {
        serper: Boolean(process.env.SERPER_API_KEY),
        brave: Boolean(process.env.BRAVE_API_KEY),
        exa: Boolean(process.env.EXA_API_KEY),
        openweather: Boolean(process.env.OPENWEATHER_API_KEY),
        searchBackend: process.env.MIMI_SEARCH_BACKEND || 'auto',
      },
      search: searchView(process.env.MIMI_SEARCH_BACKEND, (name) => process.env[name], appSettings.searchServices),
      timezone: config.timezone,
      sessionIdleMinutes: appSettings.session.idleMinutes ?? core.settings.session.idle_minutes,
      sessionMaxTokens: appSettings.session.maxTokens ?? core.settings.session.max_tokens,
      sessionCompactAtTokens: appSettings.session.compactAtTokens ?? 0,
      groupMaxTurns: core.settings.mesh.max_hops,
      compactAt: core.settings.compaction.threshold,
      fallbackModels: appSettings.fallback.models,
      fallbackCooldownSeconds: appSettings.fallback.cooldownSeconds,
      coding: appSettings.coding,
      tunnel: tunnelUnavailable ? { state: 'off', unavailable: tunnelUnavailable } : tunnel.status(),
      ready: (() => {
        try {
          return defaultAgent !== null && usable(core.models.resolve('chat', core.agents.get(defaultAgent).models));
        } catch {
          return false; // e.g. the agent names a preset that no longer exists
        }
      })(),
    };
  };

  /**
   * Media is kept for a week. The sweep removes expired bytes from the disk, keeps the
   * attachment row (and its caption) so the chat still makes sense, and tells open
   * screens that the usage numbers changed.
   */
  const sweepMedia = () => {
    try {
      const gone = core.attachments.expireOlderThan(MEDIA_RETENTION_DAYS);
      if (gone.files > 0) broadcast({ type: 'settings', settings: settingsView() });
    } catch (error) {
      console.warn(`media retention: ${(error as Error).message}`);
    }
  };
  sweepMedia();
  const mediaSweepTimer = setInterval(sweepMedia, 6 * 60 * 60 * 1000);
  mediaSweepTimer.unref?.();

  /**
   * opencode-style connect: resolve the provider (catalog entry or the user's own URL),
   * ask it for its models with the given key, and only then store the credential.
   */
  const connectProvider = async (request: ProviderConnect) => {
    const id = String(request.id ?? '').trim().toLowerCase();
    if (!/^[a-z0-9][a-z0-9._-]*$/.test(id)) {
      throw new Error('Provider id: use lowercase letters, digits, "-", "_" or ".", e.g. "opencode" or "my-server".');
    }
    if (id === CHATGPT_PLAN_ID) {
      // "Fetch models again" for the signed-in plan; signing in goes through chatgpt-plan-connect.
      if (!core.chatgptPlan.connected) throw new Error('Sign in with ChatGPT first.');
      await connectChatGptPlan();
      return;
    }
    if (id === COPILOT_PLAN_ID && !request.apiKey?.trim()) {
      // "Fetch models again" for the signed-in plan; signing in goes through copilot-plan-connect.
      // An explicit API key instead connects as a plain provider (below), signed-in plan or not.
      if (!core.copilotPlan.connected) throw new Error('Sign in with GitHub Copilot first.');
      await connectCopilotPlan();
      return;
    }
    if (adapterByProvider(id)) {
      // "Fetch models again" for an agent CLI: it is asked, not an HTTP endpoint.
      await connectRuntime(id);
      return;
    }
    // Ollama / LM Studio / vLLM without an address or a key: use the one found on this machine. One the
    // user pointed at another address keeps it (that goes the ordinary way below).
    if ((id === 'ollama' || id === 'lmstudio' || id === 'vllm') && !request.catalogId?.trim() && !request.baseURL?.trim() && !request.apiKey?.trim() && !(request.models ?? []).length) {
      const address = core.providers.get(id)?.def.api ?? appSettings.providers[id]?.def.api ?? core.settings.provider[id]?.api;
      if (!address || address === core.runtimes.localBaseURL(id)) {
        await connectLocalServer(id);
        return;
      }
    }
    if (id === CLAUDE_SUBSCRIPTION_ID) {
      await connectRuntime(id);
      return;
    }
    const previous = core.providers.get(id)?.def ?? appSettings.providers[id]?.def ?? core.settings.provider[id];
    const catalogIdRaw = request.catalogId?.trim().toLowerCase() || undefined;
    if (catalogIdRaw && !/^[a-z0-9][a-z0-9._-]*$/.test(catalogIdRaw)) {
      throw new Error('Catalog id: use lowercase letters, digits, "-", "_" or ".", e.g. "openai".');
    }
    let knownSelf: ResolvedProvider | null = null;
    try {
      knownSelf = core.registry.describe(id);
    } catch {
      // a provider of the user's own, or a new instance whose canonical is only in the request
    }
    let known: ResolvedProvider | null = null;
    if (catalogIdRaw) {
      try {
        known = core.registry.describe(catalogIdRaw);
      } catch {
        known = null;
      }
    }
    known ??= knownSelf;
    const effectiveCatalogId =
      catalogIdRaw ?? previous?.canonical ?? knownSelf?.canonical ?? (core.registry.catalogProviders().some((entry) => entry.id === id) ? id : undefined);
    const isAzure = effectiveCatalogId === 'azure';
    const isBedrock = effectiveCatalogId === 'amazon-bedrock';
    const canonicalToStore = effectiveCatalogId && effectiveCatalogId !== id ? effectiveCatalogId : undefined;
    const previousOptions = previous?.options ?? {};
    const azureResourceName = isAzure
      ? request.azureResourceName?.trim() ||
        (typeof previousOptions.resourceName === 'string' && previousOptions.resourceName ? previousOptions.resourceName : undefined) ||
        process.env.AZURE_RESOURCE_NAME?.trim() ||
        undefined
      : undefined;
    // Bedrock: what the user did not set clearly falls back to the AWS environment
    // (AWS_PROFILE / AWS_REGION), never to a hardcoded region written over it.
    const awsProfile = isBedrock
      ? request.awsProfile?.trim() ||
        (typeof previousOptions.profile === 'string' && previousOptions.profile ? previousOptions.profile : undefined) ||
        process.env.AWS_PROFILE?.trim() ||
        undefined
      : undefined;
    const awsRegion = isBedrock
      ? request.awsRegion?.trim() ||
        (typeof previousOptions.region === 'string' && previousOptions.region ? previousOptions.region : undefined) ||
        process.env.AWS_REGION?.trim() ||
        process.env.AWS_DEFAULT_REGION?.trim() ||
        undefined
      : undefined;
    let baseURL = request.baseURL?.trim().replace(/\/+$/, '') || undefined;
    // Azure: a form prefilled with the stored def.api (or no URL at all) must follow a
    // changed resource name — @ai-sdk/azure lets baseURL win over resourceName, so the
    // old URL would silently keep pointing at the old resource. A different URL the
    // user typed on purpose is respected.
    const baseURLFromStored = !baseURL || baseURL === previous?.api;
    baseURL ||= known?.api;
    if (isAzure && azureResourceName && baseURLFromStored) {
      baseURL = `https://${azureResourceName}.openai.azure.com/openai/v1`;
    }
    if (!known && !baseURL) {
      throw new Error(
        catalogIdRaw
          ? `"${catalogIdRaw}" is not in the catalog: connect a catalog provider, or give this provider's API base URL, e.g. https://example.com/v1`
          : `"${id}" is not in the catalog: give its API base URL, e.g. https://example.com/v1`,
      );
    }
    if (isAzure && !azureResourceName && !request.baseURL?.trim()) {
      throw new Error('Azure needs the resource name (the <name> in https://<name>.openai.azure.com), or AZURE_RESOURCE_NAME in .env.');
    }
    if (baseURL && !/^https?:\/\//i.test(baseURL)) throw new Error('The base URL must start with http:// or https://');

    const npm = known?.npm ?? CUSTOM_PROVIDER_NPM;
    const speechKind = speechKindOf(npm);
    const existingKey = (() => {
      try {
        return core.registry.credentialFor(id);
      } catch {
        return undefined;
      }
    })();
    const apiKey = request.apiKey?.trim() || existingKey;
    if (known && known.env.length > 0 && !apiKey && !isBedrock) throw new Error(`${known.name} needs an API key.`);
    const manual = (request.models ?? []).map((model) => String(model).trim()).filter(Boolean);
    const catalogModels = (): DiscoveredModel[] =>
      Object.entries(known?.models ?? {})
        .filter(([, def]) => def.status !== 'deprecated')
        .map(([modelId, def]) => ({ id: modelId, ...(def.name ? { name: def.name } : {}) }));
    let discovered: DiscoveredModel[];
    if (manual.length > 0) {
      discovered = manual.map((model) => ({ id: model }));
    } else if (isBedrock) {
      // Bedrock has no OpenAI-style model list to ask: the catalog's models are the offer,
      // and the AWS credential chain is only exercised by a real call.
      discovered = catalogModels();
      if (discovered.length === 0) throw new Error('The provider catalog has no Amazon Bedrock models. List the model ids by hand.');
    } else if (speechKind) {
      // Speech engines have no OpenAI-style /models: the built-in model list is the offer,
      // and the key is checked through the voices endpoint where the vendor has one.
      discovered = catalogModels();
      if (discovered.length === 0) throw new Error(`No models are known for ${known?.name ?? id}. List the model ids by hand.`);
      await checkSpeechKey({ provider: speechKind, model: discovered[0]!.id, apiKey, baseURL });
    } else {
      try {
        discovered = await discoverModels({ npm, baseURL, apiKey, headers: core.registry.discoveryHeaders(id, baseURL) });
      } catch (error) {
        // A refused key (401/403) is an answer, not a listing problem: never fall back
        // around it, and never store the key that was just refused.
        const authRefused =
          error instanceof DiscoveryError && (error.status === 401 || error.status === 403)
            ? true
            : /rejected the API key \(HTTP (401|403)\)/.test((error as Error).message);
        // Azure serves deployments, not catalog models: when its list cannot be read
        // (or the resource has no deployments listed that way), the catalog's models
        // are the fallback the user can rename deployments to.
        if (isAzure && !authRefused && catalogModels().length > 0) {
          console.warn(`azure: listing deployments for "${id}" failed (${(error as Error).message}); using the catalog models`);
          discovered = catalogModels();
        } else {
          // A failed re-list keeps serving the prices/limits cached from the last good one —
          // but only when the user sent no new key. With a new key, silently keeping the old
          // prices while reporting "saved" would lose the key they just typed.
          const cached = core.providerPricing.all()[id];
          if (!request.apiKey?.trim() && cached && Object.keys(cached).length > 0 && (core.providers.get(id) || appSettings.providers[id])) {
            console.warn(`provider-pricing: refresh of "${id}" failed (${(error as Error).message}); keeping the cached prices`);
            return;
          }
          throw error;
        }
      }
    }

    // Everything checked out: create the credential and remember the provider.
    if (request.apiKey?.trim()) core.auth.set(id, request.apiKey.trim());
    const optionsToStore: Record<string, unknown> = { ...previousOptions };
    if (isAzure && azureResourceName) optionsToStore.resourceName = azureResourceName;
    if (isBedrock) {
      // No region was set anywhere (form, stored, environment): store none, so the AWS
      // SDK's own default applies at call time instead of a hardcoded us-east-1 snapshot.
      if (awsRegion) optionsToStore.region = awsRegion;
      else delete optionsToStore.region;
      if (awsProfile) optionsToStore.profile = awsProfile;
      else delete optionsToStore.profile;
    }
    // The prices/limits the provider itself reported go to the user's own cache file
    // (data/provider-pricing.json), never into any shipped config.
    if (manual.length === 0) core.providerPricing.record(id, discovered);
    core.providers.save(id, {
      def: {
        ...previous,
        name: request.name?.trim() || previous?.name || known?.name || id,
        ...(known && !previous?.npm ? {} : { npm }),
        ...(canonicalToStore ? { canonical: canonicalToStore } : {}),
        ...(isBedrock ? { env: [] } : {}),
        ...(Object.keys(optionsToStore).length > 0 ? { options: optionsToStore } : {}),
        ...(baseURL && baseURL !== core.registry.catalogProviders().find((entry) => entry.id === (effectiveCatalogId ?? id))?.baseURL ? { api: baseURL } : {}),
        models: Object.fromEntries(
          discovered.map((model) => [
            model.id,
            {
              ...(model.name ? { name: model.name } : {}),
              ...(model.contextLimit || model.outputLimit
                ? { limit: { ...(model.contextLimit ? { context: model.contextLimit } : {}), ...(model.outputLimit ? { output: model.outputLimit } : {}) } }
                : {}),
            },
          ]),
        ),
      },
      models: discovered.map((model) => model.id),
    });
    appSettings.removeProvider(id);
    core.registry.reset();
  };

  /** Agent CLIs and local model servers, as the settings screen shows them. */
  const runtimesMessage = async (saved = false): Promise<ServerMessage> => {
    // detectLocal first: a message started before a connect must not be broadcast
    // after it with the state read before its await finished.
    const local = await core.runtimes.detectLocal();
    const stored = core.providers.list();
    return {
      type: 'runtimes',
      runtimes: core.runtimes.views((id) => stored[id] !== undefined),
      local: core.runtimes.localViews(local, (id) => stored[id]?.models),
      ...(saved ? { saved: true } : {}),
    };
  };
  const announceRuntimes = (saved = false) =>
    runtimesMessage(saved).then(broadcast, (error: Error) => console.warn(`runtimes: ${error.message}`));

  const saveRuntimeProvider = (provider: { id: string; def: ProviderDef; models: string[] }) => {
    core.providers.save(provider.id, { def: provider.def, models: provider.models });
    appSettings.removeProvider(provider.id);
    core.registry.reset();
  };
  const connectRuntime = async (id: string) => saveRuntimeProvider(await core.runtimes.connect(id));
  const connectLocalServer = async (id: string) => saveRuntimeProvider(await core.runtimes.localProvider(id));

  /** After a ChatGPT sign-in: remember the provider with the models the account may use. */
  const connectChatGptPlan = async () => {
    const listed = await core.chatgptPlan.listModels();
    if (listed.length === 0) throw new Error('This ChatGPT account has no models available for plan usage.');
    core.providers.save(CHATGPT_PLAN_ID, {
      def: {
        name: 'ChatGPT (plan)',
        npm: CHATGPT_PLAN_NPM,
        models: Object.fromEntries(listed.map((model) => [model.id, { name: model.name }])),
      },
      models: listed.map((model) => model.id),
    });
    core.registry.reset();
  };

  /** After a GitHub Copilot sign-in: remember the provider with the models the account may use. */
  const connectCopilotPlan = async () => {
    const listed = await core.copilotPlan.listModels();
    if (listed.length === 0) throw new Error('This GitHub account has no GitHub Copilot models available.');
    core.providerPricing.record(COPILOT_PLAN_ID, listed);
    core.providers.save(COPILOT_PLAN_ID, {
      def: {
        name: 'GitHub Copilot',
        npm: COPILOT_PLAN_NPM,
        api: COPILOT_PLAN_API,
        env: [],
        models: Object.fromEntries(
          listed.map((model) => [
            model.id,
            {
              ...(model.name ? { name: model.name } : {}),
              ...(model.contextLimit || model.outputLimit
                ? { limit: { ...(model.contextLimit ? { context: model.contextLimit } : {}), ...(model.outputLimit ? { output: model.outputLimit } : {}) } }
                : {}),
            },
          ]),
        ),
      },
      models: listed.map((model) => model.id),
    });
    core.registry.reset();
  };

  /** Edits a provider without touching its credential: display name, base URL, model list, Azure/Bedrock fields. */
  const updateProvider = (request: { id: string; name?: string; catalogId?: string; baseURL?: string; models?: string[]; azureResourceName?: string; awsProfile?: string; awsRegion?: string }) => {
    const id = String(request.id ?? '').trim().toLowerCase();
    const existing = core.providers.get(id);
    const legacy = appSettings.providers[id];
    if (!existing && !legacy) throw new Error(`No provider "${id}".`);
    const def: Record<string, unknown> = { ...(existing?.def ?? legacy?.def ?? {}) };
    if (request.name !== undefined && String(request.name).trim()) def.name = String(request.name).trim();
    if (request.catalogId !== undefined && String(request.catalogId).trim()) {
      const catalogId = String(request.catalogId).trim().toLowerCase();
      if (!/^[a-z0-9][a-z0-9._-]*$/.test(catalogId)) throw new Error('Catalog id: use lowercase letters, digits, "-", "_" or ".", e.g. "openai".');
      // Re-pointing an instance at another catalog entry (or back at itself, which clears
      // the stored canonical) is what the field promises; the registry resolves models,
      // limits and costs through it from the next describe().
      if (catalogId === id) delete def.canonical;
      else def.canonical = catalogId;
    }
    if (request.baseURL !== undefined) {
      const base = String(request.baseURL).trim().replace(/\/+$/, '');
      if (base && !/^https?:\/\//i.test(base)) throw new Error('The base URL must start with http:// or https://');
      if (base) def.api = base;
      else delete def.api;
    }
    if (request.azureResourceName !== undefined || request.awsProfile !== undefined || request.awsRegion !== undefined) {
      const options: Record<string, unknown> = { ...((def.options as Record<string, unknown> | undefined) ?? {}) };
      if (request.azureResourceName !== undefined) {
        const resourceName = String(request.azureResourceName).trim();
        if (resourceName) {
          options.resourceName = resourceName;
          // The stored endpoint must follow: @ai-sdk/azure lets baseURL win over the
          // resource name, so an api still pointing at the old resource would silently
          // keep using it. A custom (non-Azure) endpoint the user set is left alone.
          const currentApi = typeof def.api === 'string' ? def.api : undefined;
          if (!currentApi || /^https:\/\/[^/]+\.openai\.azure\.com(\/|$)/i.test(currentApi)) {
            def.api = `https://${resourceName}.openai.azure.com/openai/v1`;
          }
        } else delete options.resourceName;
      }
      if (request.awsProfile !== undefined) {
        if (String(request.awsProfile).trim()) options.profile = String(request.awsProfile).trim();
        else delete options.profile;
      }
      if (request.awsRegion !== undefined) {
        if (String(request.awsRegion).trim()) options.region = String(request.awsRegion).trim();
        else delete options.region;
      }
      if (Object.keys(options).length > 0) def.options = options;
      else delete def.options;
    }
    let models = existing?.models ?? legacy?.models ?? [];
    if (request.models) {
      models = [...new Set(request.models.map((model) => String(model).trim()).filter(Boolean))];
      // Keep the metadata of models that stay; drop the rest.
      const known = (def.models as Record<string, unknown> | undefined) ?? {};
      def.models = Object.fromEntries(models.filter((model) => known[model] !== undefined).map((model) => [model, known[model]]));
    }
    core.providers.save(id, { def, models } as Parameters<typeof core.providers.save>[1]);
    appSettings.removeProvider(id);
    core.registry.reset();
  };

  const removeProvider = (rawId: string) => {
    const id = String(rawId).trim().toLowerCase();
    if (id === CHATGPT_PLAN_ID) void core.chatgptPlan.disconnect();
    if (id === COPILOT_PLAN_ID) core.copilotPlan.disconnect();
    core.auth.remove(id);
    core.providers.remove(id);
    appSettings.removeProvider(id);
    core.registry.reset();
  };

  // ---------- web search services ----------

  /** The service on the page as it would be stored: checked, with the key it would use. */
  const searchDraft = (value: unknown, typed: unknown): OwnSearchService => {
    const saved = appSettings.searchServices;
    const def = cleanSearchService(value, saved.map((service) => service.def.id));
    if (def.keyIn === 'none') return { def };
    const before = saved.find((service) => service.def.id === def.id);
    const key = String(typed ?? '').trim() || (before?.key && sameServer(before.def.url, def.url) ? before.key : '');
    if (!key) throw new SearchError('key', before?.key ? 'The address is on another server now: type the key again.' : `${def.name} needs its key.`);
    return { def, key };
  };

  /** One real search, as a reply for the page: never throws. */
  const testSearch = async (service: string | OwnSearchService, query?: unknown, typedKeys?: unknown): Promise<Extract<ServerMessage, { type: 'search-service-tested' }>> => {
    const id = typeof service === 'string' ? service : service.def.id;
    const typed = (typedKeys && typeof typedKeys === 'object' ? typedKeys : {}) as Record<string, unknown>;
    const words = String(query ?? '').trim().slice(0, 200) || SEARCH_TEST_QUERY;
    try {
      const answer = await searchWith(service, words, 3, {
        key: (name) => (Object.hasOwn(typed, name) ? String(typed[name] ?? '').trim() : '') || process.env[name],
        region: { country: 'th', language: 'th' },
        fetchFn: fetch,
        timeoutMs: SEARCH_TEST_TIMEOUT_MS,
      });
      if (answer.results.length === 0) return { type: 'search-service-tested', id, ok: false, reason: 'empty' };
      return { type: 'search-service-tested', id, ok: true, results: answer.results.map(({ title, link, snippet }) => ({ title, link, snippet: snippet.slice(0, 200) })) };
    } catch (error) {
      return { type: 'search-service-tested', id, ok: false, reason: error instanceof SearchError ? error.reason : 'service', detail: (error as Error).message };
    }
  };

  const saveSettings = (change: SettingsChange) => {
    if (change.defaults) {
      checkModels(change.defaults);
      appSettings.setDefaults(change.defaults);
    }
    if (change.keys) {
      appSettings.setKeys(change.keys, process.env);
      core.registry.reset();
      // Accounts made from the old env keys follow an edit there; accounts added in
      // the hub keep their own client and are not touched.
      core.oauth.syncLegacyEnv(process.env);
      core.oauth.reset();
    }
    if (change.storage) {
      appSettings.setStorage(change.storage);
    }
    if (change.session) {
      appSettings.setSession(change.session);
    }
    if (change.coding) {
      // A favourite that names no model here would only mislead whoever picks from the list.
      for (const item of change.coding.models ?? []) core.registry.info(modelRef(String(item.model)));
      appSettings.setCoding(change.coding);
    }
    if (change.fallback) {
      const models = change.fallback.models?.map((name) => String(name).trim()).filter(Boolean) ?? appSettings.fallback.models;
      for (const name of models) checkModels({ model: name });
      appSettings.setFallback({
        models,
        ...(change.fallback.cooldownSeconds !== undefined ? { cooldownSeconds: change.fallback.cooldownSeconds } : {}),
      });
      core.models.failover?.configure(appSettings.fallback.models, appSettings.fallback.cooldownSeconds * 1000);
    }
    if (change.timezone !== undefined) {
      const zone = String(change.timezone ?? '').trim();
      if (zone) config.timezone = appSettings.setTimezone(zone);
      else {
        appSettings.clearTimezone();
        config.timezone = baseTimezone;
      }
      process.env.MIMI_TIMEZONE = config.timezone;
    }
    if (change.allowedDirs) {
      const dirs = change.allowedDirs
        .map((dir) => String(dir).trim())
        .filter(Boolean)
        .map((dir) => path.resolve(config.rootDir, dir));
      for (const dir of dirs) fs.mkdirSync(dir, { recursive: true });
      appSettings.setAllowedDirs(dirs);
      // Same array the tools use, so the new list applies to the next tool call.
      config.allowedDirs.splice(0, config.allowedDirs.length, ...(dirs.length > 0 ? dirs : [path.join(config.rootDir, 'workspace')]));
      // A project root that is no longer covered by the allowlist is dropped, not left
      // behind to fail every shell call.
      const kept = config.projectRoots.filter((root) => {
        try {
          resolveAllowedPath(root, config.allowedDirs);
          return true;
        } catch {
          return false;
        }
      });
      if (kept.length !== config.projectRoots.length) {
        config.projectRoots.splice(0, config.projectRoots.length, ...kept);
        appSettings.setProjectRoots(kept);
      }
    }
    if (change.projectRoots) {
      const roots: string[] = [];
      for (const line of change.projectRoots) {
        const requested = String(line).trim();
        if (!requested) continue;
        const resolved = path.resolve(config.rootDir, requested);
        let allowed: string;
        try {
          allowed = resolveAllowedPath(resolved, config.allowedDirs);
        } catch {
          throw new Error(`Project folder "${resolved}" must be inside one of the allowed folders.`);
        }
        if (!roots.includes(allowed)) roots.push(allowed);
      }
      appSettings.setProjectRoots(roots);
      // Same array the tools and the PC hub use, so the new list applies to the next call.
      config.projectRoots.splice(0, config.projectRoots.length, ...roots);
    }
  };

  const memoryView = (): MemoryView[] =>
    core.memory.list().map(({ path: file, layer, description, content, updatedAt }) => ({
      path: file,
      layer,
      description,
      content,
      updatedAt,
    }));

  const forward = (event: AgentEvent) => {
    broadcast({ type: 'event', event });
    for (const decided of decisionsIn(event)) {
      broadcast({ type: 'permission-resolved', requestId: decided.requestId, decision: decided.decision });
    }
  };
  core.listeners.notification = (notification) => broadcast({ type: 'notification', notification });

  /** What each connected client shows: its open chat and whether its window is on screen. */
  const presence = new Map<WebSocket, { chatId: number | null; visible: boolean }>();
  /** True when some client has this chat open in a window the user can see. */
  const watching = (chatId: number) => [...presence.values()].some((seen) => seen.visible && seen.chatId === chatId);
  /**
   * Stops a turn nobody can read after the device that asked for it went away. Off by default:
   * the owner has not approved it, and another device may still want the answer.
   * MIMI_ABORT_ON_DISCONNECT=1 turns it on; the grace is MIMI_ABORT_ON_DISCONNECT_SECONDS (180).
   */
  const abortOnDisconnect = /^(1|true|yes)$/i.test(process.env.MIMI_ABORT_ON_DISCONNECT ?? '');
  const abortOnDisconnectMs = Math.max(1, Number(process.env.MIMI_ABORT_ON_DISCONNECT_SECONDS) || 180) * 1000;
  /** Chats whose running turn already showed text: its answer exists, so a gone client must not stop it. */
  const showedOutput = new Set<number>();
  const goneTimers = new Map<number, NodeJS.Timeout>();
  /** clientId of a chat-send -> the socket it came on: only that device leaving can stop its turn. */
  const sentBy = new Map<string, WebSocket>();
  /** When a client (not a notify-only service) last finished its hello: a device that came back. */
  let lastClientHello = 0;
  const clearGone = (chatId: number) => {
    const timer = goneTimers.get(chatId);
    if (timer) clearTimeout(timer);
    goneTimers.delete(chatId);
  };
  /** An agent spoke in a chat the user is not looking at: tell them (inbox, toast, push). */
  const agentSpoke = (chatId: number, agent: string, text: string) => {
    const body = text.trim();
    if (!body || watching(chatId)) return;
    const name = core.agents.names().includes(agent) ? core.agents.get(agent).displayName || agent : agent;
    const chat = core.chats.getChat(chatId);
    const title = chat && chat.kind === 'group' ? `${name} · ${chat.title}` : name;
    core.notify({ kind: 'message', title, body: body.length > 300 ? `${body.slice(0, 300)}…` : body, chatId, agent });
  };
  core.listeners.agentPosted = agentSpoke;
  core.listeners.backgroundEvent = forward;

  // Turns in different chats run in parallel; within one chat they queue in arrival order.
  // A small cap keeps many chats at once from flooding the model providers.
  const MAX_CONCURRENT_TURNS = 4;
  const queues = new Map<number, Promise<void>>();
  /** The turn running in each chat: what stops it, and the client message it belongs to (cancel-send). */
  const activeByChat = new Map<number, { controller: AbortController; clientId?: string; owner?: WebSocket }>();
  let running = 0;
  const waiters: Array<() => void> = [];

  const busy = () => activeByChat.size > 0;
  const busyChatIds = () => [...activeByChat.keys()].filter((chatId) => chatId >= 0);

  /** Set when the server is closing: nothing new starts, and the queue's rows are left as they are. */
  let closing = false;

  const queueTurn = (chatId: number, job: (signal: AbortSignal) => Promise<void>, tellClients = true, idle: () => boolean = () => false) => {
    const tail = queues.get(chatId) ?? Promise.resolve();
    const next = tail.then(async () => {
      // A queue job whose message was paused or dropped meanwhile does nothing, quietly.
      if (closing || idle()) return;
      await new Promise<void>((resolve) => {
        if (running < MAX_CONCURRENT_TURNS) {
          running++;
          resolve();
        } else {
          waiters.push(() => {
            running++;
            resolve();
          });
        }
      });
      // The message may have been cancelled while this job waited for a slot: then there is
      // nothing to start, and no busy flash for a chat that has no waiting row left.
      if (closing || idle()) {
        running--;
        waiters.shift()?.();
        return;
      }
      const controller = new AbortController();
      activeByChat.set(chatId, { controller });
      if (tellClients) broadcast({ type: 'busy', chatId });
      try {
        await job(controller.signal);
      } catch (error) {
        const classified = classifyError(error);
        broadcast({ type: 'error', message: classified.message, code: classified.code, ...(tellClients ? { chatId } : {}) });
      } finally {
        activeByChat.delete(chatId);
        clearGone(chatId);
        showedOutput.delete(chatId);
        running--;
        waiters.shift()?.();
        if (tellClients) {
          broadcast({ type: 'busy', chatId, done: true });
          // Older clients only know "nothing busy"; say so once every turn has finished.
          if (!busy()) broadcast({ type: 'busy', chatId: null });
        }
        reportJobs();
      }
    });
    const settled = next.catch(() => {});
    queues.set(chatId, settled);
    settled.finally(() => {
      if (queues.get(chatId) === settled) queues.delete(chatId);
    });
  };

  /** The state of each streaming turn, so a client that opens its chat mid-turn can rebuild it. */
  const liveTurns = new Map<
    number,
    {
      sessionId: number;
      agent: string;
      model: string;
      text: string;
      speech?: SpeechStyle;
      rounds: number;
      usage: UsageSnapshot;
      tools: Map<string, LiveTurnView['tools'][number]>;
      attachments: AttachmentView[];
      cards: CardView[];
      perms: Map<string, PermissionRequest>;
      /** When the current thinking stretch began (epoch ms); null = not thinking. */
      thinkingSince: number | null;
      /** The tool whose arguments the model is writing now, if any. */
      writingTool: string | null;
    }
  >();
  const argPreview = (input: unknown) => {
    const text = (typeof input === 'string' ? input : JSON.stringify(input) || '').replace(/\s+/g, ' ').trim();
    return text.length > 220 ? `${text.slice(0, 220)}…` : text;
  };
  /**
   * A tool is waiting for the user's answer. The card is in the chat, but the phone may be in
   * another chat or in the background: keep it in the notification inbox and push it, like an
   * approval that comes from a workflow.
   */
  const APPROVAL_REMINDER_MS = 20_000;
  /** Which chat each open question belongs to, so a client that connects later can badge that chat. */
  const requestChats = new Map<string, number>();
  const permissionAsked = (chatId: number, request: PermissionRequest) => {
    requestChats.set(request.id, chatId);
    const tell = () => {
      const name = core.agents.names().includes(request.agent) ? core.agents.get(request.agent).displayName || request.agent : request.agent;
      const chat = core.chats.getChat(chatId);
      const title = chat && chat.kind === 'group' ? `${name} · ${chat.title}` : name;
      const body = request.summary || `ขออนุญาตใช้ ${request.tool}`;
      core.notify({ kind: 'approval', title: `ขออนุญาต: ${title}`, body: body.length > 300 ? `${body.slice(0, 300)}…` : body, agent: request.agent, chatId });
    };
    if (!watching(chatId)) return tell();
    // Someone "is watching" — but a phone whose screen went off or whose app moved to the
    // background freezes its page and never says it left, so this chat still counts as watched.
    // If nobody has answered after a while, tell them anyway.
    const timer = setTimeout(() => {
      if (broker.pending().some((entry) => entry.id === request.id)) tell();
    }, APPROVAL_REMINDER_MS);
    timer.unref?.();
  };
  /**
   * The PC agent put a question on the computer's own screen and waits for someone to answer it there.
   * A phone that started the job would otherwise see nothing: every client shows it (in every chat,
   * with the agent and session named) and the phone is pushed, like any other approval.
   */
  const agentName = (agent: string) => (core.agents.names().includes(agent) ? core.agents.get(agent).displayName || agent : agent);
  const consentView = (entry: PendingConsent): PcConsentView => {
    const session = entry.thread ? core.chats.sessionByThread(entry.thread) : undefined;
    return {
      id: entry.id,
      tool: entry.tool,
      risk: entry.risk,
      summary: entry.summary,
      agent: entry.agent,
      ...(session ? { chatId: session.chatId, sessionId: session.id } : {}),
      ...(pc.name ? { pcName: pc.name } : {}),
      askedAt: new Date(entry.askedAt).toISOString(),
      expiresAt: new Date(entry.expiresAt).toISOString(),
    };
  };
  const consentLine = (view: PcConsentView) => {
    const chat = view.chatId === undefined ? undefined : core.chats.getChat(view.chatId);
    const where = chat ? (chat.kind === 'group' ? `${agentName(view.agent)} · ${chat.title}` : agentName(view.agent)) : agentName(view.agent) || 'Mimi';
    return { where, chat };
  };
  pc.onConsent = (event) => {
    const view = consentView(event.request);
    if (event.kind === 'done') {
      broadcast({ type: 'pc-consent-done', id: view.id, outcome: event.outcome });
      if (event.outcome === 'timeout') {
        const { where } = consentLine(view);
        core.notify({
          kind: 'info',
          title: `หมดเวลารออนุญาตบนเครื่อง PC: ${where}`,
          body: `ไม่มีใครตอบที่หน้าจอ PC จึงไม่ได้ทำ: ${view.summary || view.tool}`,
          agent: view.agent,
          ...(view.chatId !== undefined ? { chatId: view.chatId } : {}),
        });
      }
      return;
    }
    broadcast({ type: 'pc-consent', request: view });
    // A coding session a chat started: that chat hears it is stopped at the PC's own screen.
    core.code.asking(event.request.thread, 'pc', view.summary || view.tool);
    core.codeJobs.asking(event.request.thread, 'pc', view.summary || view.tool);
    const tell = () => {
      const { where } = consentLine(view);
      const minutes = Math.max(1, Math.round((event.request.expiresAt - event.request.askedAt) / 60_000));
      const body = `${view.summary || `ขอใช้ ${view.tool}`} — กดอนุญาตที่หน้าจอ ${view.pcName || 'PC'} (รอได้ ${minutes} นาที แล้วจะถือว่าไม่อนุญาต)`;
      core.notify({
        kind: 'approval',
        title: `รออนุญาตบนเครื่อง PC: ${where}`,
        body: body.length > 300 ? `${body.slice(0, 300)}…` : body,
        agent: view.agent,
        ...(view.chatId !== undefined ? { chatId: view.chatId } : {}),
      });
    };
    // Same rule as a chat approval: someone looking at that very chat sees the banner; if they do not
    // answer in a while (a phone with the screen off still counts as watching), tell them anyway.
    if (view.chatId === undefined || !watching(view.chatId)) return tell();
    const timer = setTimeout(() => {
      if (pc.pendingConsents().some((entry) => entry.id === view.id)) tell();
    }, APPROVAL_REMINDER_MS);
    timer.unref?.();
  };
  /**
   * A sign-in the agent asked for (WP5 5e): the tool puts the card up through this relay, the clients'
   * "finished" / "cancel" buttons come back as `pc-login-done`, and the wait itself is held by the PC
   * agent. The password is typed in the window on the PC — nothing of it ever travels this socket.
   */
  wireBrowserLogin({
    pc,
    localPcTools: config.localPcTools,
    pcName: () => pc.name,
    sessionOf: (thread) => {
      const session = core.chats.sessionByThread(thread);
      return session ? { chatId: session.chatId, sessionId: session.id } : undefined;
    },
    agentName,
    announce: (view) => {
      broadcast({ type: 'pc-login-request', request: view });
      // A phone that started the job would otherwise wonder why the PC is quiet.
      core.notify({
        kind: 'approval',
        title: `รอล็อกอินบนเครื่อง PC: ${view.agent}`,
        body: `ล็อกอินที่ ${view.url} เองในหน้าต่างที่เปิดให้ (เหตุผล: ${view.reason}) — พิมพ์รหัสเองในหน้าต่างนั้น แล้วกด "เสร็จแล้ว" บนการ์ด ไม่มีช่องกรอกที่อื่น`,
        agent: view.agent,
        ...(view.chatId !== undefined ? { chatId: view.chatId } : {}),
      });
    },
    ended: (id, outcome) => broadcast({ type: 'pc-login-done', id, outcome }),
  });
  /** Permission requests also arrive inside a sub-agent's activity. */
  const permissionsIn = (chatId: number, event: AgentEvent) => {
    if (event.type === 'permission-request') permissionAsked(chatId, event.request);
    else if (event.type === 'agent-activity') permissionsIn(chatId, event.event);
  };
  const liveEvent = (chatId: number, sessionId: number, agent: string, event: AgentEvent) => {
    const live = liveTurns.get(chatId);
    switch (event.type) {
      case 'run-start':
        showedOutput.delete(chatId);
        clearGone(chatId);
        liveTurns.set(chatId, {
          sessionId,
          agent,
          model: event.model,
          text: '',
          rounds: 0,
          usage: { inputTokens: 0, outputTokens: 0, cachedTokens: 0, costUsd: 0 },
          tools: new Map(),
          attachments: [],
          cards: [],
          perms: new Map(),
          thinkingSince: null,
          writingTool: null,
        });
        break;
      case 'text-delta':
        // Something reached the screen: from here on the turn is not "silent work" any more.
        showedOutput.add(chatId);
        clearGone(chatId);
        if (live) {
          live.text += event.text;
          // The answer began: the thinking stretch (if any) is over.
          live.thinkingSince = null;
        }
        break;
      case 'reasoning-delta':
        // Thinking is output too: the person can read it, so the turn is not silent.
        showedOutput.add(chatId);
        clearGone(chatId);
        if (live) {
          live.thinkingSince ??= Date.now();
          live.writingTool = null;
        }
        break;
      case 'tool-input-start':
        // Still no answer text: the thinking counter keeps running while the arguments are written.
        if (live) live.writingTool = event.name;
        break;
      case 'tool-call':
        if (live) {
          // The arguments are complete: neither writing nor thinking is going on.
          live.writingTool = null;
          live.thinkingSince = null;
          live.tools.set(event.call.id, { id: event.call.id, name: event.call.name, arg: argPreview(event.call.input), risk: event.risk, ok: null, output: '' });
        }
        break;
      case 'tool-result':
        if (live) {
          const tool = live.tools.get(event.result.callId);
          if (tool) {
            tool.ok = event.result.ok;
            tool.output = String(event.result.output ?? '').slice(0, 4000);
          }
        }
        break;
      case 'attachment':
        if (live) live.attachments.push(event.attachment);
        break;
      case 'card':
        if (live && live.cards.length < MAX_CARDS_PER_MESSAGE) live.cards.push(event.card);
        break;
      case 'usage':
        if (live) {
          live.rounds = event.round;
          live.usage = event.usage;
        }
        break;
      case 'permission-request':
        if (live) live.perms.set(event.request.id, event.request);
        permissionsIn(chatId, event);
        break;

      case 'question-request': {
        requestChats.set(event.request.id, chatId);
        // Someone not looking at this chat would never know the agent is waiting for them.
        if (!watching(chatId)) {
          const name = core.agents.names().includes(event.request.agent) ? core.agents.get(event.request.agent).displayName || event.request.agent : event.request.agent;
          const body = event.request.questions[0]?.question ?? '';
          core.notify({ kind: 'approval', title: `มีคำถามจาก ${name}`, body: body.length > 300 ? `${body.slice(0, 300)}…` : body, agent: event.request.agent, chatId });
        }
        break;
      }
      case 'permission-decision':
        requestChats.delete(event.requestId);
        if (live) live.perms.delete(event.requestId);
        break;
      case 'run-finish':
        liveTurns.delete(chatId);
        showedOutput.delete(chatId);
        clearGone(chatId);
        break;
      case 'agent-activity':
        permissionsIn(chatId, event);
        // A sub-agent's question is part of the turn too: opening the chat again must draw its card.
        if (live) for (const request of requestsIn(event)) live.perms.set(request.id, request);
        for (const decided of decisionsIn(event)) {
          requestChats.delete(decided.requestId);
          live?.perms.delete(decided.requestId);
        }
        break;
    }
  };
  /** The questions still open, each with the chat or Code session it belongs to. */
  const openQuestions = (): QuestionRequest[] =>
    core.userQuestions.pending().map((request) => {
      const chatId = requestChats.get(request.id);
      const code = chatId === undefined ? core.codeSessions.byThread(request.thread) : undefined;
      return { ...request, ...(chatId === undefined ? {} : { chatId }), ...(code ? { codeId: code.id } : {}) };
    });
  const liveView = (chatId: number): LiveTurnView | undefined => {
    const live = liveTurns.get(chatId);
    if (!live) return undefined;
    return {
      sessionId: live.sessionId,
      agent: live.agent,
      model: live.model,
      text: live.text,
      ...(live.speech ? { speech: live.speech } : {}),
      rounds: live.rounds,
      usage: live.usage,
      tools: [...live.tools.values()],
      attachments: live.attachments,
      ...(live.cards.length > 0 ? { cards: live.cards } : {}),
      pendingPermissions: [...live.perms.values()].map((request) => ({ ...request, chatId })),
      ...(openQuestions().some((request) => request.chatId === chatId) ? { pendingQuestions: openQuestions().filter((request) => request.chatId === chatId) } : {}),
      // What the model is doing right now, so a client that joins mid-answer shows the same state.
      thinking: live.thinkingSince !== null,
      ...(live.thinkingSince !== null ? { thinkingSince: new Date(live.thinkingSince).toISOString() } : {}),
      ...(live.writingTool !== null ? { writingTool: live.writingTool } : {}),
    };
  };

  // Chat messages wait in the database, so a restart keeps them. What was left over does not
  // start by itself: the user resumes or drops it.
  const turnQueue = new TurnQueueStore(core.db);
  const leftOver = turnQueue.recover();
  const queueMessage = (): ServerMessage => ({ type: 'queue', items: turnQueue.list().map(queuedView) });
  const announceQueue = () => broadcast(queueMessage());
  /** One job takes the chat's next waiting message, whichever that is by the time it starts. */
  const drainChat = (chatId: number) =>
    queueTurn(
      chatId,
      async (signal) => {
        const item = closing ? undefined : turnQueue.claimNext(chatId);
        if (!item) return;
        // What this running turn belongs to: cancel-send may stop only its own message.
        const active = activeByChat.get(chatId);
        const clientId = item.payload.clientId;
        if (active && clientId) {
          active.clientId = clientId;
          active.owner = sentBy.get(clientId);
        }
        announceQueue();
        try {
          await chatApi.runQueued(item, signal, (messageId) => {
            turnQueue.setMessage(item.id, messageId);
            announceQueue();
          });
        } finally {
          // Cut off by the shutdown: the row stays "running" and the next start calls it interrupted.
          if (!closing) {
            turnQueue.remove(item.id);
            announceQueue();
          }
          if (clientId) sentBy.delete(clientId);
        }
      },
      true,
      () => !turnQueue.hasWaiting(chatId),
    );

  const chatApi = createChatApi({
    core,
    config,
    appSettings,
    images,
    broadcast,
    agentSpoke,
    modelRef,
    busy,
    liveEvent,
    liveView,
    resolved: (event) => {
      for (const decided of decisionsIn(event)) {
        broadcast({ type: 'permission-resolved', requestId: decided.requestId, decision: decided.decision });
      }
    },
    pendingPermissions: () => broker.pending(),
    waitingThreads: () =>
      new Set([...broker.pending().flatMap((request) => (request.thread ? [request.thread] : [])), ...core.userQuestions.pending().map((request) => request.thread)]),
    chatBusy: (chatId) => busyChatIds().includes(chatId),
    settingsChanged: () => broadcast({ type: 'settings', settings: settingsView(), saved: true }),
    agentsChanged: () => broadcast(agentsMessage()),
    submitTurn: (chatId, turn) => {
      turnQueue.add(chatId, turn);
      announceQueue();
      drainChat(chatId);
    },
    isQueued: (clientId) => turnQueue.hasClient(clientId),
    channelWaiting: (link, tool) => channels.waitingForPermission(link, tool),
    channelFinished: (link, replies, error) => channels.turnFinished(link, replies, error),
    dropQueue: (chatId) => {
      const had = turnQueue.removeChat(chatId);
      activeByChat.get(chatId)?.controller.abort();
      if (had > 0) announceQueue();
    },
    // Only a turn that runs: a message still waiting is never dropped by the one that goes before it.
    stopTurn: (chatId, clientId) => {
      const active = activeByChat.get(chatId);
      const running = active?.clientId === clientId || turnQueue.list(chatId).some((item) => item.status === 'running' && item.payload.clientId === clientId);
      if (running) active?.controller.abort();
      return running;
    },
    cancelTurn: (chatId, clientId) => {
      const active = activeByChat.get(chatId);
      if (active?.clientId === clientId) {
        active.controller.abort();
        return 'aborted';
      }
      const row = turnQueue.list(chatId).find((item) => item.payload.clientId === clientId);
      if (!row) return 'unknown';
      if (row.status === 'running') {
        // The running row is this message even if the binding above was missed.
        activeByChat.get(chatId)?.controller.abort();
        return 'aborted';
      }
      turnQueue.remove(row.id);
      announceQueue();
      return 'dropped';
    },
  });
  core.userQuestions.onResolved = (request) => {
    requestChats.delete(request.id);
    broadcast({ type: 'question-resolved', requestId: request.id });
    // A Code session's row stops saying "waiting".
    if (core.codeSessions.byThread(request.thread)) setImmediate(() => broadcast(chatApi.codeSessionsMessage()));
  };
  // Telegram and Slack as places to talk to a chat.
  const channelsMessage = (): ServerMessage => ({ type: 'channels', links: channels.views() });
  const channels: ChannelBridge = new ChannelBridge({
    db: core.db,
    chatExists: (chatId) => Boolean(core.chats.getChat(chatId)),
    chatTitle: (chatId) => {
      const chat = core.chats.getChat(chatId);
      if (!chat) return `#${chatId}`;
      return chat.title || chat.agents.map((name) => (core.agents.names().includes(name) ? core.agents.get(name).displayName || name : name)).join(', ');
    },
    submit: (chatId, text, link) => {
      // As a message typed in the app: a workflow with a chat trigger may take it.
      const triggered = core.chatTriggers(chatId, text, []);
      if (triggered.consumed) {
        core.postUserMessage(chatId, text, []);
        core.listeners.chatChanged?.(chatId);
        triggered.run();
        channels.turnFinished(link, [{ agent: 'workflow', text: 'workflow รับข้อความนี้แล้ว' }]);
        return;
      }
      turnQueue.add(chatId, { text, attachments: [], channel: link });
      announceQueue();
      drainChat(chatId);
    },
    send: async (link, externalChat, text) => {
      const token = core.secrets.get(link.tokenSecret);
      if (!token) throw new Error(`there is no secret "${link.tokenSecret}"`);
      if (link.kind === 'telegram') await sendTelegram(token, externalChat, text, { apiBase: coreOptions.telegram?.apiBase });
      else if (link.kind === 'teams') throw new Error('Teams chat transport is not enabled yet (hosted/billing decision pending).');
      else await sendSlack({ apiBase: coreOptions.slack?.apiBase }, token, externalChat, text);
    },
    changed: () => {
      core.syncTelegram();
      slack.sync(channels.listening('slack'));
      broadcast(channelsMessage());
    },
    report: (message) => broadcast({ type: 'notification', notification: { kind: 'info', title: 'ช่องแชต', body: message } }),
  });
  const slack: SlackHub = new SlackHub({
    ...coreOptions.slack,
    secret: (name) => core.secrets.get(name),
    receive: (message) => {
      void channels.receive(message).catch((error: Error) => console.error(`slack message: ${error.message}`));
    },
    status: (secret, error) => {
      channels.setError(secret, error);
      broadcast(channelsMessage());
    },
  });
  core.listeners.telegramChannels = () =>
    channels.listening('telegram').map(({ tokenSecret }) => ({
      id: `channel/${tokenSecret}`,
      tokenSecret,
      chatIds: [],
      match: 'any',
      pattern: '',
      run: async () => {},
      raw: (message) => {
        void channels
          .receive({
            kind: 'telegram',
            tokenSecret,
            externalChat: String(message.chat.id),
            externalUser: String(message.from?.id ?? ''),
            direct: message.chat.type === 'private',
            text: message.text ?? message.caption ?? '',
            hasFile: [message.photo, message.document, message.voice, message.audio, message.video, message.video_note, message.sticker].some(Boolean),
            userLabel: message.from?.username ? `@${message.from.username}` : (message.from?.first_name ?? ''),
            sentAt: new Date(message.date * 1000),
          })
          .catch((error: Error) => console.error(`telegram message: ${error.message}`));
      },
    }));
  core.syncTelegram();
  slack.sync(channels.listening('slack'));

  // Workflow messages and approval requests land in a chat outside a turn: clients reload it.
  core.listeners.chatChanged = (chatId) => {
    const session = core.chats.defaultSession(chatId);
    if (session) broadcast({ type: 'chat-changed', chatId, sessionId: session.id });
    // The list itself may have changed (a side room opened or finished): announce it
    // without switching anyone's screen.
    broadcast(chatApi.sessionsMessage(chatId));
    broadcast(chatApi.chatsMessage());
  };
  // Workflows written by an agent show up in every open editor at once.
  core.listeners.workflowChanged = () => {
    broadcast({ type: 'workflows', workflows: core.workflows.list(), pool: core.triggerPool.list(), nodeTypes: nodeTypesView(), customNodes: core.customNodes.names() });
    broadcast(triggersMessage());
  };
  // The Overseer can change the setup while the user watches: refresh every open screen.
  core.listeners.agentsChanged = (name) => {
    broadcast(agentsMessage(name));
    broadcast(chatApi.chatsMessage());
    broadcast({ type: 'settings', settings: settingsView() });
  };
  core.listeners.toolsChanged = () => {
    broadcast(toolsMessage());
    broadcast(agentsMessage());
  };
  core.listeners.nodesChanged = () => {
    broadcast({ type: 'workflows', workflows: core.workflows.list(), pool: core.triggerPool.list(), nodeTypes: nodeTypesView(), customNodes: core.customNodes.names() });
  };
  core.listeners.oauthChanged = () => {
    broadcast({ type: 'oauth-accounts', accounts: core.oauth.views() });
    broadcast({ type: 'settings', settings: settingsView() });
  };
  core.listeners.calendarChanged = () => {
    broadcast({ type: 'calendar-sync', calendar: core.calendarSync.view() });
  };
  core.listeners.skillsChanged = () => {
    broadcast(chatApi.skillsMessage());
    broadcast(chatApi.mcpSkillsMessage());
    broadcast(agentsMessage());
  };
  // The team board is shared state: every client sees a peer's objection and the user's decision.
  core.listeners.teamTask = (task) => broadcast({ type: 'team-task', task });

  /** Memory writer and compaction report back once they are done; nobody waits for them. */
  const reportJobs = () => {
    void core.jobs.idle().then(() => {
      for (const notice of core.jobs.drainNotices()) {
        broadcast({ type: 'notification', notification: { kind: 'info', title: 'Mimi', body: notice } });
      }
    });
  };

  const runTurn = async (text: string, agentName: string, signal: AbortSignal) => {
    try {
      const agent = core.agents.get(agentName);
      broadcast({ type: 'user-message', text, agent: agent.name });
      for await (const event of core.runTurn({ agent, userText: text, signal })) forward(event);
    } catch (error) {
      const classified = classifyError(error);
      broadcast({ type: 'error', message: classified.message, code: classified.code });
    }
    reportJobs();
  };

  /** A permission answer from the chat card or a notification button; false once it stopped waiting. */
  const answerPermission = (requestId: string, allow: boolean, scope?: PermissionScope): boolean => {
    // once = this call only; task = the trace; session = the chat; always = this machine.
    if (allow && scope && scope !== 'once') {
      const request = broker.pending().find((entry) => entry.id === requestId);
      if (request) {
        core.deps.gate.grant(request.traceId, request.tool, {
          scope,
          agent: request.agent,
          ...(request.thread ? { thread: request.thread } : {}),
        });
      }
    }
    const answered = broker.respond(requestId, allow);
    // The coding list stops showing "waiting" for the session whose question this was.
    if (answered) broadcast(chatApi.codeSessionsMessage());
    return answered;
  };

  const handleClient = (socket: WebSocket, message: ClientMessage) => {
    const reply = (response: ServerMessage) => {
      let out = response;
      if (response.type === 'error' && !response.code) {
        const classified = classifyError(new Error(response.message));
        out = { ...response, message: classified.message, code: classified.code };
      }
      const peer = peers.get(socket);
      if (peer) peer.send(out);
      else socket.send(JSON.stringify(out));
    };
    /** Starts the sign-in of one OAuth account and tells the client where to go. */
    const beginOAuthConnect = (id: string) => {
      void core.oauth.startConnect(id, oauthReceiver).then(
        (flow) => {
          const account = core.oauth.find(id);
          reply({ type: 'oauth-auth-url', accountId: id, service: account?.service ?? 'google', url: flow.url });
          flow.done.then(
            () => {
              core.oauth.reset(id);
              broadcast({ type: 'oauth-accounts', accounts: core.oauth.views(), saved: true });
              broadcast({ type: 'settings', settings: settingsView(), saved: true });
            },
            (error: Error) => reply({ type: 'error', message: error.message }),
          );
        },
        (error: Error) => reply({ type: 'error', message: error.message }),
      );
    };
    if (message.type === 'chat-send' && typeof message.clientId === 'string') {
      // Who asked, for abortOnDisconnect. Bounded: rows that never run (cancelled, taken by a workflow) age out.
      sentBy.delete(message.clientId);
      sentBy.set(message.clientId, socket);
      if (sentBy.size > 500) sentBy.delete(sentBy.keys().next().value as string);
    }
    if (chatApi.handle(message, reply)) return;
    switch (message.type) {
      case 'ping':
        // Answered at once: a pong must not wait behind queued text or a parked snapshot.
        peers.get(socket)?.raw({ type: 'pong' });
        break;
      case 'presence': {
        const seen = {
          chatId: typeof message.chatId === 'number' && Number.isInteger(message.chatId) ? message.chatId : null,
          visible: message.visible === true,
        };
        presence.set(socket, seen);
        // Someone is looking again: a turn left for a gone client stays.
        if (seen.visible && seen.chatId !== null) clearGone(seen.chatId);
        // Reading a chat reads its notifications too, or the bell keeps counting replies already seen.
        if (seen.visible && seen.chatId !== null && core.notifications.markChatRead(seen.chatId) > 0) {
          broadcast({ type: 'notifications', ...core.notifications.list() });
        }
        break;
      }
      case 'send': {
        const text = typeof message.text === 'string' ? message.text.trim() : '';
        if (!text) return;
        const agentName = message.agent || core.defaultAgentName();
        if (!agentName) throw new Error('There is no agent yet. Create one on the Agent screen first.');
        queueTurn(-1, (signal) => runTurn(text, agentName, signal), false);
        break;
      }
      case 'abort':
        if (typeof message.chatId === 'number') {
          const active = activeByChat.get(message.chatId);
          if (active) active.controller.abort();
          // Nothing is answering: the user meant the messages still waiting for it.
          else {
            const waiting = turnQueue.list(message.chatId).filter((item) => item.status === 'waiting');
            for (const item of waiting) turnQueue.remove(item.id);
            if (waiting.length > 0) announceQueue();
          }
        } else {
          for (const active of activeByChat.values()) active.controller.abort();
        }
        break;
      case 'permission-response':
        answerPermission(message.requestId, message.allow === true, message.scope);
        break;
      case 'pc-login-done':
        // The sign-in card's buttons: the user finished in the window the PC opened, or gave up.
        if (message.outcome === 'done' || message.outcome === 'cancel') resolveBrowserLogin(String(message.id), message.outcome);
        break;
      case 'question-response':
        // Already gone (answered elsewhere, or timed out): the card of every client still goes away.
        if (!core.userQuestions.respond(String(message.requestId), message.answers)) broadcast({ type: 'question-resolved', requestId: String(message.requestId) });
        break;
      case 'permission-revoke': {
        // No agent (an older screen) means the old global list, never every agent: one × must
        // not wipe the same tool family from agents the user did not touch.
        const agent = typeof message.agent === 'string' && message.agent ? message.agent : '*';
        core.deps.gate.revokeAlways(String(message.tool), agent);
        broadcast({ type: 'settings', settings: settingsView(), saved: true });
        break;
      }
      case 'task-control':
        if (message.action === 'pause' || message.action === 'resume' || message.action === 'cancel') {
          core.taskRunner.control(message.taskId, message.action);
        }
        break;
      case 'team-board':
        reply({ type: 'team-board', tasks: core.teamBoard.list() });
        break;
      case 'team-action': {
        // Only the user changes a stopped node. An agent's objection never resolves itself.
        if (message.action === 'reassign') {
          const assignee = message.assignee?.trim();
          if (!assignee) {
            reply({ type: 'error', message: 'Choose a new assignee for this task.' });
          } else {
            try {
              core.mesh.reassign(message.taskId, assignee);
            } catch (error) {
              reply({ type: 'error', message: (error as Error).message });
            }
          }
          break;
        }
        if (message.action === 'resume') {
          // Waking the assignee is a whole agent run; the board update is announced at once
          // and the run reports through the usual team-task broadcasts.
          core.teamBoard.update(message.taskId, { status: 'todo' });
          void core.mesh.resumeTask(message.taskId).catch((error: Error) => {
            const classified = classifyError(error);
            broadcast({ type: 'error', message: classified.message, code: classified.code });
          });
          break;
        }
        const status = message.action === 'pause' ? 'paused' : 'cancelled';
        core.teamBoard.update(message.taskId, { status });
        break;
      }
      case 'task-kill':
        core.taskRunner.cancelAll();
        break;
      case 'task-undo': {
        const task = core.tasks.get(message.taskId);
        if (!task) throw new Error(`No task "${message.taskId}".`);
        const session = core.chats.sessionByThread(task.thread);
        const chatId = task.chatId ?? session?.chatId;
        void (async () => {
          try {
            for await (const event of core.taskRunner.undo(task)) {
              if (chatId !== undefined && session) {
                broadcast({ type: 'chat-event', chatId, sessionId: session.id, agent: task.agent, event });
              } else {
                forward(event);
              }
            }
          } catch (error) {
            const classified = classifyError(error);
            broadcast({ type: 'error', message: classified.message, code: classified.code });
          }
        })();
        break;
      }
      case 'history':
        reply({ type: 'history', messages: core.history(message.beforeId, Math.min(message.limit ?? 50, 200)) });
        break;
      case 'model-usage':
        reply({ type: 'model-usage', rows: core.usage.recentModels({ limit: message.limit, sinceHours: message.sinceHours }) });
        break;
      case 'triggers-sync': {
        const triggers = core.triggers.list('active');
        core.triggers.markSynced(triggers.map((trigger) => trigger.id));
        reply({ type: 'triggers', triggers: triggers.map(toTriggerInfo) });
        break;
      }
      case 'trigger-create': {
        const agent = message.trigger.agent ? String(message.trigger.agent) : null;
        if (agent && !core.agents.names().includes(agent)) throw new Error(`Agent "${agent}" does not exist.`);
        if (message.trigger.kind !== 'reminder' && message.trigger.kind !== 'agent_task') {
          throw new Error('A trigger is either a reminder or an agent_task.');
        }
        core.triggers.create({
          kind: message.trigger.kind,
          title: String(message.trigger.title ?? ''),
          text: String(message.trigger.text ?? ''),
          agent,
          repeat: message.trigger.repeat,
          fireAt: message.trigger.fireAt || undefined,
          cron: message.trigger.cron || undefined,
          webhook: message.trigger.webhook === true,
        });
        broadcast(triggersMessage());
        break;
      }
      case 'trigger-update': {
        const agent = message.patch.agent ? String(message.patch.agent) : message.patch.agent === null ? null : undefined;
        if (typeof agent === 'string' && !core.agents.names().includes(agent)) throw new Error(`Agent "${agent}" does not exist.`);
        core.triggers.update(Number(message.id), {
          title: message.patch.title,
          text: message.patch.text,
          agent,
          repeat: message.patch.repeat,
          fireAt: message.patch.fireAt || undefined,
          cron: message.patch.cron || undefined,
        });
        broadcast(triggersMessage());
        break;
      }
      case 'trigger-delete':
        core.triggers.delete(Number(message.id));
        broadcast(triggersMessage());
        break;
      case 'trigger-run':
        void core.fire(Number(message.id)).then(
          () => broadcast(triggersMessage()),
          (error: Error) => reply({ type: 'error', message: error.message }),
        );
        break;
      case 'settings-get':
        reply({ type: 'settings', settings: settingsView() });
        break;
      case 'settings-save':
        saveSettings(message);
        reply({ type: 'settings', settings: settingsView(), saved: true });
        break;
      case 'tunnel-start':
        if (tunnelUnavailable) throw new Error(tunnelUnavailable);
        tunnel.start();
        break;
      case 'tunnel-stop':
        tunnel.stop();
        break;
      case 'chatgpt-plan-connect':
        // OpenAI's program covers apps run locally, not a Mimi served from a public address.
        if (publicUrl || tunnel.url()) {
          reply({
            type: 'error',
            message: publicUrl
              ? 'ChatGPT plan sign-in works only when Mimi runs on your own computer, not on a hosted server.'
              : 'ChatGPT plan sign-in works only while Mimi is not open to the internet: stop the tunnel first.',
          });
          break;
        }
        core.chatgptPlan.start().then(
          (flow) => {
            reply({ type: 'provider-auth-url', id: CHATGPT_PLAN_ID, url: flow.url });
            flow.done
              .then(() => connectChatGptPlan())
              .then(
                () => broadcast({ type: 'settings', settings: settingsView(), saved: true }),
                (error: Error) => reply({ type: 'error', message: error.message }),
              );
          },
          (error: Error) => reply({ type: 'error', message: error.message }),
        );
        break;
      case 'copilot-plan-connect':
        // The Copilot session is tied to this machine's sign-in; a public deployment must not start it for someone else.
        if (publicUrl || tunnel.url()) {
          reply({
            type: 'error',
            message: publicUrl
              ? 'GitHub Copilot plan sign-in works only when Mimi runs on your own computer, not on a hosted server.'
              : 'GitHub Copilot plan sign-in works only while Mimi is not open to the internet: stop the tunnel first.',
          });
          break;
        }
        core.copilotPlan.start().then(
          (flow) => {
            reply({ type: 'provider-auth-url', id: COPILOT_PLAN_ID, url: flow.url, deviceCode: flow.deviceCode });
            flow.done
              .then(() => connectCopilotPlan())
              .then(
                () => broadcast({ type: 'settings', settings: settingsView(), saved: true }),
                (error: Error) => reply({ type: 'error', message: error.message }),
              );
          },
          (error: Error) => reply({ type: 'error', message: error.message }),
        );
        break;
      case 'search-service-test': {
        const saved = appSettings.searchServices.find((service) => service.def.id === message.id);
        const service = message.service ? searchDraft(message.service, message.key) : (saved ?? String(message.id ?? ''));
        void testSearch(service, message.query, message.keys).then(reply);
        break;
      }
      case 'search-service-save': {
        const service = searchDraft(message.service, message.key);
        const store = () => {
          appSettings.saveSearchService(service);
          broadcast({ type: 'settings', settings: settingsView(), saved: true });
        };
        if (message.untested === true) {
          store();
          break;
        }
        void testSearch(service)
          .then((tested) => {
            if (tested.ok) store();
            else reply({ type: 'error', message: tested.detail ?? 'The search service answered with no results.', requestType: message.type, reason: tested.reason ?? 'service' });
          })
          .catch((error: Error) => reply({ type: 'error', message: error.message, requestType: message.type }));
        break;
      }
      case 'search-service-remove':
        appSettings.removeSearchService(String(message.id), process.env);
        broadcast({ type: 'settings', settings: settingsView(), saved: true });
        break;
      case 'provider-connect':
        connectProvider(message).then(
          () => broadcast({ type: 'settings', settings: settingsView(), saved: true }),
          (error: Error) => reply({ type: 'error', message: error.message }),
        );
        break;
      case 'provider-update':
        updateProvider(message);
        broadcast({ type: 'settings', settings: settingsView(), saved: true });
        break;
      case 'provider-remove':
        removeProvider(message.id);
        broadcast({ type: 'settings', settings: settingsView(), saved: true });
        break;
      case 'google-connect': {
        const account = core.oauth.defaultAccount('google');
        if (account) {
          beginOAuthConnect(account.id);
          break;
        }
        const clientId = process.env.GOOGLE_OAUTH_CLIENT_ID;
        const clientSecret = process.env.GOOGLE_OAUTH_CLIENT_SECRET;
        if (!clientId || !clientSecret) throw new Error('Save the Google OAuth client ID and secret first.');
        void startGoogleOAuth({ clientId, clientSecret, tokenFile: config.googleTokenPath, receiver: oauthReceiver }).then((flow) => {
          reply({ type: 'google-auth-url', url: flow.url });
          flow.done.then(
            () => {
              core.oauth.reset();
              broadcast({ type: 'settings', settings: settingsView(), saved: true });
            },
            (error: Error) => reply({ type: 'error', message: error.message }),
          );
        });
        break;
      }
      case 'microsoft-connect': {
        const account = core.oauth.defaultAccount('microsoft');
        if (account) {
          beginOAuthConnect(account.id);
          break;
        }
        void core.microsoft.startSignIn(oauthReceiver).then(
          (flow) => {
            reply({ type: 'microsoft-auth-url', url: flow.url });
            flow.done.then(
              () => broadcast({ type: 'settings', settings: settingsView(), saved: true }),
              (error: Error) => reply({ type: 'error', message: error.message }),
            );
          },
          (error: Error) => reply({ type: 'error', message: error.message }),
        );
        break;
      }
      case 'oauth-accounts':
        reply({ type: 'oauth-accounts', accounts: core.oauth.views() });
        break;
      case 'oauth-account-save': {
        core.oauth.save(message.account, message.id);
        broadcast({ type: 'oauth-accounts', accounts: core.oauth.views(), saved: true });
        broadcast({ type: 'settings', settings: settingsView() });
        break;
      }
      case 'oauth-account-remove': {
        core.oauth.remove(message.id);
        broadcast({ type: 'oauth-accounts', accounts: core.oauth.views(), saved: true });
        broadcast({ type: 'settings', settings: settingsView() });
        break;
      }
      case 'oauth-account-default': {
        core.oauth.setDefault(message.id);
        broadcast({ type: 'oauth-accounts', accounts: core.oauth.views(), saved: true });
        break;
      }
      case 'oauth-account-connect':
        beginOAuthConnect(message.id);
        break;
      case 'connector-connections':
        reply(connectionsMessage());
        break;
      case 'connector-connection-save':
        core.connections.save(message.connection, message.id);
        broadcast(connectionsMessage(true));
        broadcast(toolsMessage());
        break;
      case 'connector-connection-remove':
        core.connections.remove(message.id);
        broadcast(connectionsMessage(true));
        broadcast(toolsMessage());
        break;
      case 'connector-connection-default':
        core.connections.setDefault(message.id);
        broadcast(connectionsMessage(true));
        break;
      case 'connector-import-preview':
      case 'connector-import-save': {
        // The source is JSON text only; YAML, http and local servers are refused by the store.
        const save = message.type === 'connector-import-save';
        const options = {
          ...(typeof message.key === 'string' ? { key: message.key.slice(0, 64) } : {}),
          ...(typeof message.label === 'string' ? { label: message.label.slice(0, 80) } : {}),
          replace: message.replace === true,
        };
        const source = typeof message.source === 'string' ? message.source : '';
        const plan = save ? core.importedConnectors.save(source, options) : core.importedConnectors.plan(source, options);
        const saved = save && plan.errors.length === 0;
        reply({
          type: 'connector-import-report',
          reqId: Number(message.reqId) || 0,
          action: save ? 'save' : 'preview',
          saved,
          ...(plan.spec ? { key: plan.spec.key } : {}),
          ...(plan.report ? { report: plan.report } : {}),
          errors: plan.errors,
        });
        if (saved) {
          broadcast(toolsMessage(`imported ${plan.spec!.key}`));
          broadcast(connectionsMessage());
        }
        break;
      }
      case 'connector-import-delete': {
        const key = String(message.key ?? '');
        let errors: string[] = [];
        try {
          core.importedConnectors.remove(key);
        } catch (error) {
          errors = [(error as Error).message];
        }
        reply({ type: 'connector-import-report', reqId: Number(message.reqId) || 0, action: 'delete', saved: false, key, errors });
        if (errors.length === 0) {
          broadcast(toolsMessage(`removed ${key}`));
          broadcast(connectionsMessage());
        }
        break;
      }
      case 'connector-connection-connect': {
        const connectionId = message.id;
        void core.connections.startConnect(connectionId, oauthReceiver).then(
          (flow) => {
            reply({ type: 'connector-auth-url', connectionId, url: flow.url });
            void flow.done.then(
              () => {
                broadcast(connectionsMessage(true));
                broadcast(toolsMessage());
              },
              (error: Error) => reply({ type: 'error', message: error.message }),
            );
          },
          (error: Error) => reply({ type: 'error', message: error.message }),
        );
        break;
      }
      case 'connector-connection-test': {
        void core.connectors
          .test(message.connector, message.operation, message.input ?? {}, message.account)
          .then(
            (result) => reply({ type: 'connector-test-result', ok: true, message: result.text ?? `${result.items.length} items` }),
            (error: Error) => reply({ type: 'connector-test-result', ok: false, message: error.message }),
          );
        break;
      }
      case 'connector-operation-options': {
        const reqId = Number(message.reqId);
        void core.connectors
          .execute({
            connector: message.connector,
            operation: message.operation,
            input: message.input ?? {},
            account: message.account,
            agent: 'ui',
          })
          .then(
            (result) => {
              const options = result.items
                .map((item) => {
                  const value = item.json[message.valueField];
                  const label = item.json[message.labelField];
                  return {
                    value: value === undefined || value === null ? '' : String(value),
                    label: label === undefined || label === null ? String(value ?? '') : String(label),
                  };
                })
                .filter((entry) => entry.value !== '');
              reply({ type: 'connector-options', reqId, ok: true, options });
            },
            (error: Error) => reply({ type: 'connector-options', reqId, ok: false, options: [], error: error.message }),
          );
        break;
      }
      case 'overseer-get':
        reply(overseerMessage());
        break;
      case 'overseer-save': {
        const model = String(message.model ?? '').trim();
        if (!model) throw new Error('Choose a model for the AI Overseer.');
        const agent = ensureOverseer(config.agentsDir);
        const ref = core.models.resolve('chat', { model });
        if (!hasKey(ref.provider)) throw new Error(`Provider "${ref.provider}" is not connected yet. Connect it first.`);
        checkModels({ model });
        saveAgent(config.agentsDir, { ...agent, models: { ...agent.models, model } });
        broadcast(overseerMessage(true));
        broadcast(agentsMessage());
        broadcast({ type: 'settings', settings: settingsView() });
        break;
      }
      case 'agents-list': {
        // API 3: a phone can ask for the short list (one page) instead of every prompt and tool.
        if (message.summary === true) {
          const names = core.agents.names();
          const offset = Math.max(0, Math.min(names.length, Math.floor(Number(message.offset) || 0)));
          const limit = Math.max(1, Math.min(200, Math.floor(Number(message.limit) || 50)));
          const page = names.slice(offset, offset + limit).map((name) => {
            const agent = core.agents.get(name);
            return {
              name,
              ...(agent.displayName ? { displayName: agent.displayName } : {}),
              status: core.status.get(name),
              character: agent.character ?? ('sprite' as const),
            };
          });
          reply({ type: 'agents-summary', agents: page, defaultAgent: core.defaultAgentName(), offset, hasMore: offset + page.length < names.length });
          break;
        }
        const full = agentsMessage();
        // API 3: the tool pool can be left out (the tools screen asks for it separately).
        if (message.tools === false && full.type === 'agents') reply({ ...full, tools: [] });
        else reply(full);
        break;
      }
      case 'tools-list':
        reply(toolsMessage());
        break;
      case 'tool-save': {
        const saved = core.tools.saveCustom(message.tool, message.renameFrom);
        broadcast(toolsMessage(saved.name));
        broadcast(agentsMessage());
        break;
      }
      case 'tool-delete': {
        const orphans = core.tools.deleteCustom(String(message.name));
        broadcast(toolsMessage());
        if (orphans.length > 0) {
          broadcast({ type: 'notification', notification: { kind: 'info', title: 'Mimi', body: `Removed presets: ${orphans.join(', ')}` } });
        }
        broadcast(agentsMessage());
        break;
      }
      case 'tool-preset-save': {
        // Secret settings go to the machine-local vault, never into the synced preset file.
        if (message.secrets) {
          const values: Record<string, string> = {};
          for (const [key, value] of Object.entries(message.secrets)) {
            values[presetSecretKey(message.preset.name, key)] = String(value);
          }
          core.secrets.save(values);
        }
        const saved = core.tools.savePreset(message.preset, message.renameFrom);
        broadcast(toolsMessage(saved.name));
        broadcast(agentsMessage());
        break;
      }
      case 'mcp-save': {
        const hub = core.tools.mcp;
        if (!hub) throw new Error('MCP is not available.');
        const saved = hub.save(message.server, message.renameFrom);
        broadcast(toolsMessage());
        // Reads the tool list right away so agents can pick them.
        if (saved.enabled) {
          void hub.refresh(saved.name).then(
            () => {
              broadcast(toolsMessage());
              broadcast(agentsMessage());
            },
            (error: Error) => reply({ type: 'error', message: error.message }),
          );
        } else broadcast(agentsMessage());
        // Turning a server off or pointing it elsewhere changes which of its skills work.
        core.listeners.skillsChanged?.();
        break;
      }
      case 'mcp-refresh': {
        const hub = core.tools.mcp;
        if (!hub) throw new Error('MCP is not available.');
        void hub.refresh(String(message.name)).then(
          () => {
            broadcast(toolsMessage());
            broadcast(agentsMessage());
          },
          (error: Error) => reply({ type: 'error', message: error.message }),
        );
        break;
      }
      case 'mcp-delete': {
        core.tools.mcp?.remove(String(message.name));
        broadcast(toolsMessage());
        core.listeners.skillsChanged?.();
        break;
      }
      case 'tool-preset-delete': {
        core.tools.deletePreset(String(message.name));
        broadcast(toolsMessage());
        broadcast(agentsMessage());
        break;
      }
      case 'secrets-list':
        reply({ type: 'secrets', names: core.secrets.names() });
        break;
      case 'secrets-save':
        core.secrets.save(message.values);
        broadcast({ type: 'secrets', names: core.secrets.names() });
        break;
      case 'workflows-list':
        reply({ type: 'workflows', workflows: core.workflows.list(message.agent), pool: core.triggerPool.list(), nodeTypes: nodeTypesView(), customNodes: core.customNodes.names() });
        break;
      case 'workflow-save': {
        validateWorkflow(message.workflow);
        const saved = core.workflows.save(message.workflow, message.renameFrom);
        if (message.renameFrom && message.renameFrom !== saved.name) {
          core.clearWorkflowSchedule(`${saved.agent}/${message.renameFrom}`);
        }
        core.syncWorkflowSchedule(saved);
        broadcast({
          type: 'workflows',
          workflows: core.workflows.list(),
          pool: core.triggerPool.list(),
          nodeTypes: nodeTypesView(), customNodes: core.customNodes.names(),
          saved: `${saved.agent}/${saved.name}`,
        });
        broadcast(triggersMessage());
        break;
      }
      case 'workflow-delete': {
        const id = `${message.agent}/${message.name}`;
        core.workflows.delete(String(message.agent), String(message.name));
        core.clearWorkflowSchedule(id);
        core.workflowRuns.forget(id);
        core.parkedRuns.forget(id);
        broadcast({ type: 'workflows', workflows: core.workflows.list(), pool: core.triggerPool.list(), nodeTypes: nodeTypesView(), customNodes: core.customNodes.names() });
        broadcast(triggersMessage());
        break;
      }
      case 'workflow-run':
        void core
          .runWorkflow(String(message.agent), String(message.name), message.input as Record<string, JsonValue> | undefined, { pins: message.pins === true })
          .then(
            (result) => {
              reply({ type: 'workflow-result', result });
              const id = `${message.agent}/${message.name}`;
              broadcast({ type: 'workflow-runs', workflow: id, runs: core.workflowRuns.list(id) });
            },
            (error: Error) => reply({ type: 'error', message: error.message }),
          );
        break;
      case 'workflow-run-from':
        void core.runWorkflowFrom(String(message.agent), String(message.name), String(message.nodeId), Number(message.runId)).then(
          (result) => {
            reply({ type: 'workflow-result', result });
            const id = `${message.agent}/${message.name}`;
            broadcast({ type: 'workflow-runs', workflow: id, runs: core.workflowRuns.list(id) });
          },
          (error: Error) => reply({ type: 'error', message: error.message }),
        );
        break;
      case 'workflow-expr-preview': {
        const json = message.json && typeof message.json === 'object' ? message.json : {};
        const reqId = Number(message.reqId);
        // Evaluated in the sandbox process; the answer comes back when it is ready.
        resolveString(String(message.text ?? '').slice(0, 5000), contextFor({ json }, 0, [{ json }], {
          $vars: message.vars ?? {},
          $node: message.nodes ?? {},
          $execution: { id: 'preview', mode: 'manual' },
          $trigger: { json, items: [json] },
        })).then(
          (value) => {
            const text = typeof value === 'string' ? value : JSON.stringify(value);
            reply({ type: 'workflow-expr-preview', reqId, ok: true, value: (text ?? '').slice(0, 500) });
          },
          (error: Error) => reply({ type: 'workflow-expr-preview', reqId, ok: false, error: error.message.slice(0, 300) }),
        );
        break;
      }
      case 'workflow-import-n8n':
      case 'workflow-import-make':
      case 'workflow-import-zapier': {
        const agent = String(message.agent);
        if (!core.agents.names().includes(agent)) throw new Error(`Agent "${agent}" does not exist.`);
        let raw: unknown;
        try {
          raw = JSON.parse(String(message.json ?? ''));
        } catch {
          throw new Error('The file is not valid JSON.');
        }
        const source = message.type === 'workflow-import-n8n' ? 'n8n' : message.type === 'workflow-import-make' ? 'make' : 'zapier';
        const options = {
          agent,
          existingNames: core.workflows.names(agent),
          hasTool: (name: string) => Boolean(core.tools.get(name)),
        };
        const { workflows, report } =
          source === 'n8n' ? importN8n(raw, options) : source === 'make' ? importMake(raw, options) : importZapier(raw, options);
        const errors: string[] = [];
        if (message.save) {
          for (const workflow of workflows) {
            try {
              validateWorkflow(workflow);
              core.syncWorkflowSchedule(core.workflows.save(workflow));
            } catch (error) {
              errors.push(`${workflow.name}: ${(error as Error).message}`);
            }
          }
          broadcast({ type: 'workflows', workflows: core.workflows.list(), pool: core.triggerPool.list(), nodeTypes: nodeTypesView(), customNodes: core.customNodes.names() });
        }
        reply({ type: 'workflow-import', agent, source, reqId: Number(message.reqId) || 0, saved: Boolean(message.save), workflows, report, errors });
        break;
      }
      case 'preferences-save': {
        const input = message.preferences ?? {};
        const time = (value: unknown) => (typeof value === 'string' && /^\d{1,2}:\d{2}$/.test(value) ? value : undefined);
        const budget = Number(input.dailyBudgetUsd);
        const kinds = Array.isArray(input.pushKinds) ? input.pushKinds.filter((kind) => ['reminder', 'task-result', 'approval', 'info', 'message'].includes(kind)) : undefined;
        const known = new Set(core.agents.allNames());
        const mutedAgents = Array.isArray(input.mutedAgents)
          ? [...new Set(input.mutedAgents.map(String).filter((name) => known.has(name)))]
          : undefined;
        appSettings.setPreferences({
          ...(Number.isFinite(budget) && budget > 0 ? { dailyBudgetUsd: Math.round(budget * 100) / 100 } : {}),
          ...(time(input.quietFrom) && time(input.quietTo) ? { quietFrom: time(input.quietFrom), quietTo: time(input.quietTo) } : {}),
          ...(kinds ? { pushKinds: kinds } : {}),
          ...(mutedAgents ? { mutedAgents } : {}),
          urgentApprovals: input.urgentApprovals !== false,
        });
        broadcast({ type: 'settings', settings: settingsView(), saved: true });
        break;
      }
      case 'ui-set': {
        const values = message.values && typeof message.values === 'object' ? message.values : {};
        const changed = appSettings.setUi(values);
        if (changed.length > 0) {
          const update: ServerMessage = { type: 'ui', values: Object.fromEntries(changed.map((key) => [key, appSettings.ui[key] ?? null])) };
          // The device that changed it already shows it.
          // A notify-only service does not show it, and a backed-up link keeps the merged newest.
          for (const other of clients) {
            if (other === socket || other.readyState !== WebSocket.OPEN) continue;
            const peer = peers.get(other);
            if (peer?.accepts(update) && peer.canSend(update)) peer.send(update);
          }
        }
        break;
      }
      case 'backups-list':
        reply({ type: 'backups', backups: listBackups(config.backupsDir), dir: config.backupsDir });
        break;
      case 'backup-create':
        void createBackup({ userDir: config.userDir, db: core.db, outDir: config.backupsDir, includeSecrets: message.includeSecrets !== false }).then(
          (made) => reply({ type: 'backups', backups: listBackups(config.backupsDir), dir: config.backupsDir, created: made.name }),
          (error: Error) => reply({ type: 'error', message: `Backup failed: ${error.message}` }),
        );
        break;
      case 'notifications-list':
        reply({ type: 'notifications', ...core.notifications.list() });
        break;
      case 'notifications-read':
        core.notifications.markRead(Array.isArray(message.ids) ? message.ids.map(Number) : undefined);
        broadcast({ type: 'notifications', ...core.notifications.list() });
        break;
      case 'push-key':
        reply({ type: 'push-key', publicKey: core.notifications.publicKey() });
        break;
      case 'push-subscribe':
        core.notifications.subscribe(
          { endpoint: String(message.subscription?.endpoint ?? ''), p256dh: String(message.subscription?.keys?.p256dh ?? ''), auth: String(message.subscription?.keys?.auth ?? '') },
          String(message.label ?? ''),
        );
        broadcast({ type: 'push-devices', devices: core.notifications.devices() });
        break;
      case 'push-unsubscribe':
        core.notifications.unsubscribe(String(message.endpoint));
        broadcast({ type: 'push-devices', devices: core.notifications.devices() });
        break;
      case 'push-devices':
        reply({ type: 'push-devices', devices: core.notifications.devices() });
        break;
      case 'native-push-register':
        core.notifications.registerNative(message);
        broadcast({ type: 'push-devices', devices: core.notifications.devices() });
        break;
      case 'native-push-unregister':
        core.notifications.unregisterNative(String(message.token ?? ''));
        broadcast({ type: 'push-devices', devices: core.notifications.devices() });
        break;
      case 'push-test':
        void core.notifications
          .push({ id: 0, kind: 'reminder', title: 'ทดสอบแจ้งเตือน', body: 'ถ้าเห็นข้อความนี้ แปลว่าแจ้งเตือนเข้าเครื่องได้แล้ว ✓' })
          .then((tested) => reply({ type: 'push-devices', devices: core.notifications.devices(), tested }));
        break;
      case 'profile-get':
        reply({ type: 'profile', profile: core.profile.get() });
        break;
      case 'profile-save':
        broadcast({ type: 'profile', profile: core.profile.save(message.profile, core.agents.allNames()), saved: true });
        break;
      case 'gallery-list': {
        const agent = String(message.agent);
        if (!core.agents.names().includes(agent)) throw new Error(`No agent "${agent}".`);
        const query = String(message.query ?? '');
        const offset = Math.max(0, Number(message.offset) || 0);
        const { total, items } = core.gallery.list(agent, { query, offset, limit: Number(message.limit) || 60 });
        // The collection game's progress: how many pictures the player has unlocked so far.
        reply({ type: 'gallery', agent, query, offset, total, items, unlocked: core.gallery.unlockedCount(agent) });
        break;
      }
      case 'gallery-update':
        core.gallery.update(String(message.agent), String(message.id), { title: message.title, tags: message.tags, description: message.description });
        broadcast({ type: 'gallery-changed', agent: String(message.agent) });
        break;
      case 'gallery-delete':
        core.gallery.remove(String(message.agent), String(message.id));
        // A picture that is on show goes with it.
        if (core.status.get(String(message.agent)).situation === String(message.id)) core.status.set(String(message.agent), 'situation', '');
        broadcast({ type: 'gallery-changed', agent: String(message.agent) });
        break;
      case 'backgrounds-list':
        reply(backgroundsMessage());
        break;
      case 'background-save': {
        const background = message.background;
        const from = message.renameFrom ? String(message.renameFrom) : '';
        if (from && from !== background.id) core.backgrounds.rename(from, String(background.id));
        const saved = core.backgrounds.save(background);
        broadcast(backgroundsMessage(saved.id));
        break;
      }
      case 'background-delete':
        core.backgrounds.remove(String(message.id));
        broadcast(backgroundsMessage());
        break;
      case 'background-select':
        core.backgrounds.select(message.agent === undefined ? undefined : String(message.agent), String(message.choice ?? ''));
        broadcast(backgroundsMessage());
        break;
      case 'wardrobe-list':
        reply({ type: 'wardrobe', outfits: core.wardrobe.list() });
        break;
      case 'wardrobe-save': {
        const outfit = message.outfit;
        const from = message.renameFrom ? String(message.renameFrom) : '';
        if (from && from !== outfit.id) core.wardrobe.rename(from, String(outfit.id));
        const saved = core.wardrobe.save(outfit);
        broadcast({ type: 'wardrobe', outfits: core.wardrobe.list(), saved: saved.id });
        break;
      }
      case 'wardrobe-delete':
        core.wardrobe.remove(String(message.id));
        broadcast({ type: 'wardrobe', outfits: core.wardrobe.list() });
        break;
      case 'knowledge-list':
        reply({ type: 'knowledge', collections: core.knowledge.collections() });
        break;
      case 'knowledge-save': {
        const saved = core.knowledge.saveCollection(message.collection);
        broadcast({ type: 'knowledge', collections: core.knowledge.collections(), saved: saved.name });
        break;
      }
      case 'knowledge-delete':
        core.knowledge.deleteCollection(String(message.name));
        broadcast({ type: 'knowledge', collections: core.knowledge.collections() });
        break;
      case 'knowledge-documents':
        reply({ type: 'knowledge-documents', collection: String(message.collection), documents: core.knowledge.documents(String(message.collection)) });
        break;
      case 'knowledge-add': {
        const collection = String(message.collection);
        void core
          .addKnowledge(collection, {
            title: typeof message.title === 'string' ? message.title : undefined,
            text: typeof message.text === 'string' ? message.text : undefined,
            path: typeof message.path === 'string' ? message.path : undefined,
            url: typeof message.url === 'string' ? message.url : undefined,
            attachmentId: typeof message.attachmentId === 'string' ? message.attachmentId : undefined,
          })
          .then(
            (result) => {
              reply({ type: 'knowledge-added', collection, documentId: result.document.id, chunks: result.document.chunks, ...(result.warning ? { warning: result.warning } : {}) });
              reply({ type: 'knowledge-documents', collection, documents: core.knowledge.documents(collection) });
              broadcast({ type: 'knowledge', collections: core.knowledge.collections() });
            },
            (error: Error) => reply({ type: 'error', message: error.message }),
          );
        break;
      }
      case 'knowledge-remove-document': {
        const collection = String(message.collection);
        core.knowledge.deleteDocument(Number(message.id));
        reply({ type: 'knowledge-documents', collection, documents: core.knowledge.documents(collection) });
        broadcast({ type: 'knowledge', collections: core.knowledge.collections() });
        break;
      }
      case 'knowledge-search': {
        const query = String(message.query ?? '');
        void core.knowledge.search(query, { collection: message.collection || undefined, limit: 8 }).then(
          (hits) => reply({ type: 'knowledge-results', query, hits }),
          (error: Error) => reply({ type: 'error', message: error.message }),
        );
        break;
      }
      case 'knowledge-embed': {
        const collection = String(message.collection);
        void core.knowledge.embedMissing(collection).then(
          (count) => {
            reply({ type: 'knowledge-embedded', collection, count });
            broadcast({ type: 'knowledge', collections: core.knowledge.collections() });
          },
          (error: Error) => reply({ type: 'error', message: `Embedding failed: ${error.message}` }),
        );
        break;
      }
      case 'approval-decide':
        if (!core.approvals.decide(Number(message.id), message.approved === true, typeof message.note === 'string' ? message.note : undefined)) {
          throw new Error('This request is no longer waiting (answered, timed out, or the app restarted).');
        }
        break;
      case 'workflow-runs': {
        const id = `${message.agent}/${message.name}`;
        reply({ type: 'workflow-runs', workflow: id, runs: core.workflowRuns.list(id) });
        break;
      }
      case 'workflow-run-get': {
        const run = core.workflowRuns.get(Number(message.id));
        if (!run) throw new Error(`No stored run #${String(message.id)}.`);
        reply({ type: 'workflow-run-record', run });
        break;
      }
      case 'workflow-test-node': {
        if (!core.agents.names().includes(message.workflow.agent)) {
          throw new Error(`Agent "${message.workflow.agent}" does not exist.`);
        }
        validateNode(message.node, message.workflow.agent);
        void core.testWorkflowNode(message.workflow, message.node, message.input ?? []).then(
          (result) => reply({ type: 'workflow-node-result', result }),
          (error: Error) => reply({ type: 'error', message: error.message }),
        );
        break;
      }
      case 'trigger-pool-save': {
        core.triggerPool.save(message.entry);
        broadcast({ type: 'workflows', workflows: core.workflows.list(), pool: core.triggerPool.list(), nodeTypes: nodeTypesView(), customNodes: core.customNodes.names(), saved: message.entry.name });
        break;
      }
      case 'trigger-pool-delete': {
        core.triggerPool.remove(String(message.name));
        broadcast({ type: 'workflows', workflows: core.workflows.list(), pool: core.triggerPool.list(), nodeTypes: nodeTypesView(), customNodes: core.customNodes.names() });
        break;
      }
      case 'workspace-preview':
        previewMigration(migrationDeps, String(message.name), accessChoice(message)).then(
          (preview) => reply({ type: 'workspace-preview', preview }),
          (error: Error) => reply({ type: 'error', message: error.message, requestType: message.type }),
        );
        break;
      case 'workspace-migrate':
        applyMigration(migrationDeps, String(message.name), (Array.isArray(message.copy) ? message.copy : []).map(String), accessChoice(message)).then(
          (result) => {
            reply({ type: 'workspace-migrated', result });
            if (result.switched) broadcast(agentsMessage(result.agent));
          },
          (error: Error) => reply({ type: 'error', message: error.message, requestType: message.type }),
        );
        break;
      case 'queue-list':
        reply(queueMessage());
        break;
      case 'queue-pause':
        if (turnQueue.pause(Number(message.chatId)) > 0) announceQueue();
        break;
      case 'queue-resume': {
        const chatId = Number(message.chatId);
        const resumed = turnQueue.resume(chatId, message.id === undefined ? undefined : Number(message.id));
        if (resumed === 0) {
          reply(queueMessage()); // someone else got there first: show how it is now
          break;
        }
        announceQueue();
        for (let index = 0; index < resumed; index++) drainChat(chatId);
        break;
      }
      case 'queue-cancel': {
        const item = turnQueue.get(Number(message.id));
        if (item?.status === 'running') {
          activeByChat.get(item.chatId)?.controller.abort(); // the job removes its row as it ends
        } else if (item) {
          turnQueue.remove(item.id);
          announceQueue();
        } else {
          reply(queueMessage());
        }
        break;
      }
      case 'runtimes-list':
        runtimesMessage().then(reply, (error: Error) => reply({ type: 'error', message: error.message, requestType: message.type }));
        break;
      case 'runtime-install':
      case 'runtime-uninstall': {
        const adapter = core.runtimes.adapter(String(message.id));
        // "Install and connect" in one click: nothing is downloaded when it is already here.
        const connect = message.type === 'runtime-install' && message.connect === true;
        const work =
          message.type !== 'runtime-install'
            ? core.runtimes.managed.uninstall(adapter)
            : connect && core.runtimes.ready(adapter)
              ? Promise.resolve()
              : core.runtimes.managed.install(adapter);
        // The list goes out at once (it shows "busy") and again when npm is done.
        void announceRuntimes();
        (connect
          ? work.then(async () => {
              await connectRuntime(adapter.id);
              broadcast({ type: 'settings', settings: settingsView(), saved: true });
            })
          : work
        ).then(
          () => void announceRuntimes(true),
          (error: Error) => {
            reply({ type: 'error', message: `${adapter.name}: ${error.message}`, requestType: message.type });
            void announceRuntimes();
          },
        );
        break;
      }
      case 'runtime-connect':
      case 'local-connect':
        (message.type === 'local-connect' ? connectLocalServer(String(message.id)) : connectRuntime(String(message.id))).then(
          () => {
            broadcast({ type: 'settings', settings: settingsView(), saved: true });
            void announceRuntimes(true);
          },
          (error: Error) => reply({ type: 'error', message: error.message, requestType: message.type }),
        );
        break;
      case 'hooks-list':
        reply(hooksMessage());
        break;
      case 'hooks-save': {
        const hooks = core.hooks.save(Array.isArray(message.hooks) ? message.hooks : []);
        broadcast({ type: 'hooks', hooks, saved: true });
        break;
      }
      case 'packs-list':
        reply(packsMessage());
        break;
      case 'pack-preview':
      case 'pack-install': {
        const install = message.type === 'pack-install';
        const reqId = Number(message.reqId) || 0;
        const fail = (error: Error) =>
          reply({ type: 'pack-report', reqId, action: install ? 'install' : 'preview', ok: false, errors: [error.message] });
        // A URL is downloaded first (it may take a moment; the handler itself stays sync),
        // then the pack text goes through exactly the same resolve/plan/install as a file.
        void (async () => {
          let resolved: ReturnType<PackInstaller['resolve']>;
          try {
            const downloaded =
              typeof message.url === 'string'
                ? await fetchPackText(message.url, typeof message.sha256 === 'string' ? message.sha256 : undefined)
                : undefined;
            resolved = packs.resolve({
              ...(typeof message.id === 'string' ? { id: message.id } : {}),
              ...(typeof message.source === 'string' || downloaded !== undefined
                ? { source: typeof message.source === 'string' ? message.source : downloaded! }
                : {}),
            });
          } catch (error) {
            fail(error as Error);
            return;
          }
          const result = install ? packs.install(resolved.pack, resolved.builtin) : packs.plan(resolved.pack);
          reply({
            type: 'pack-report',
            reqId,
            action: install ? 'install' : 'preview',
            ok: result.errors.length === 0,
            ...(result.report ? { report: result.report } : {}),
            errors: result.errors,
          });
          // A refused plan changed nothing; an install (even a partial one) did.
          if (result.installed) {
            broadcast(agentsMessage());
            broadcast({ type: 'settings', settings: settingsView() });
            broadcast(toolsMessage());
            broadcast(connectionsMessage());
            broadcast({ type: 'workflows', workflows: core.workflows.list(), pool: core.triggerPool.list(), nodeTypes: nodeTypesView(), customNodes: core.customNodes.names() });
            broadcast(packsMessage());
          }
        })();
        break;
      }
      case 'channels-list':
        reply(channelsMessage());
        break;
      case 'channel-create':
      case 'channel-code': {
        let created: { id: number; code: string; expiresAt: string };
        if (message.type === 'channel-code') created = channels.newCode(Number(message.id));
        else {
          const kind = message.kind;
          const agent = message.agent ? String(message.agent) : '';
          if (agent && !core.agents.names().includes(agent)) throw new Error(`Unknown agent "${agent}".`);
          const chatId = agent ? core.chats.directChat(agent).id : Number(message.chatId);
          created = channels.create({
            kind,
            chatId,
            tokenSecret: String(message.tokenSecret || (kind === 'slack' ? 'SLACK_BOT_TOKEN' : DEFAULT_TOKEN_SECRET)),
            ...(kind === 'slack' ? { appSecret: String(message.appSecret || 'SLACK_APP_TOKEN') } : {}),
          });
          broadcast(chatApi.chatsMessage());
        }
        const kind = channels.views().find((view) => view.id === created.id)!.kind;
        reply({ type: 'channel-pairing', ...created, kind, command: `${kind === 'slack' ? 'pair' : '/pair'} ${created.code}` });
        break;
      }
      case 'channel-update':
        channels.setEnabled(Number(message.id), message.enabled === true);
        break;
      case 'channel-delete':
        channels.remove(Number(message.id));
        break;
      case 'pack-catalog-refresh':
        void readCatalog().then(
          (loaded) => {
            remoteCatalog = loaded;
            packs.setRemote(loaded.packs);
            broadcast(packsMessage());
          },
          (error: Error) => reply({ type: 'error', message: error.message, requestType: message.type }),
        );
        break;
      case 'pack-update-preview':
      case 'pack-update': {
        const apply = message.type === 'pack-update';
        const reqId = Number(message.reqId) || 0;
        const answer = (ok: boolean, errors: string[], report?: PackUpdateView) =>
          reply({ type: 'pack-update-report', reqId, action: apply ? 'update' : 'preview', ok, ...(report ? { report } : {}), errors });
        void (async () => {
          const downloaded =
            typeof message.url === 'string'
              ? await fetchPackText(message.url, typeof message.sha256 === 'string' ? message.sha256 : undefined)
              : undefined;
          const source = typeof message.source === 'string' ? message.source : downloaded;
          const id = String(message.id ?? '');
          const origin = source === undefined ? packs.originOf(id) : 'file';
          if (!origin) throw new Error(`the catalog has no pack "${id}"; give the new release as a file or a link`);
          const next = source === undefined ? packs.resolve({ id }).pack : parsePack(source);
          const result = packs.update(next, origin, apply ? { expect: String(message.digest ?? '') } : undefined);
          answer(result.errors.length === 0, result.errors, result.report);
          if (result.updated) {
            broadcast(agentsMessage());
            broadcast({ type: 'settings', settings: settingsView() });
            broadcast(toolsMessage());
            broadcast(connectionsMessage());
            broadcast({ type: 'workflows', workflows: core.workflows.list(), pool: core.triggerPool.list(), nodeTypes: nodeTypesView(), customNodes: core.customNodes.names() });
            broadcast(packsMessage());
          }
        })().catch((error: Error) => answer(false, [error.message]));
        break;
      }
      case 'pack-try': {
        const id = String(message.id ?? '');
        const pack = packs.installed().find((entry) => entry.id === id);
        if (!pack) throw new Error('Install the pack first, then try it.');
        const example = pack.examples?.[Number(message.example || 1) - 1];
        if (!example) throw new Error(pack.examples?.length ? `This pack has examples 1 to ${pack.examples.length}.` : 'This pack has no example.');
        if (!core.agents.names().includes(example.agent)) throw new Error(`The example is for agent "${example.agent}", which does not exist here.`);
        const chat = core.chats.directChat(example.agent);
        broadcast(chatApi.chatsMessage());
        reply({ type: 'pack-try', id, agent: example.agent, chatId: chat.id, text: example.prompt });
        break;
      }
      case 'pack-remove-preview':
      case 'pack-remove': {
        const apply = message.type === 'pack-remove';
        const reqId = Number(message.reqId) || 0;
        const result = packs.remove(String(message.id ?? ''), apply);
        reply({
          type: 'pack-remove-report',
          reqId,
          action: apply ? 'remove' : 'preview',
          ok: result.errors.length === 0,
          ...(result.report ? { report: result.report } : {}),
          errors: result.errors,
        });
        if (result.removed) {
          broadcast(agentsMessage());
          broadcast({ type: 'settings', settings: settingsView() });
          broadcast(toolsMessage());
          broadcast(connectionsMessage());
          broadcast({ type: 'workflows', workflows: core.workflows.list(), pool: core.triggerPool.list(), nodeTypes: nodeTypesView(), customNodes: core.customNodes.names() });
          broadcast(packsMessage());
        }
        break;
      }
      case 'agent-presets':
        reply({ type: 'agent-presets', presets: agentPresets((name) => Boolean(core.tools.get(name))) });
        break;
      case 'agent-save': {
        const save = () => {
          const saved = saveAgentView(message.agent, message.renameFrom, true);
          broadcast(agentsMessage(saved));
          broadcast({ type: 'settings', settings: settingsView() });
        };
        const checking = checkRepoOnPc(message.agent, message.renameFrom);
        if (checking) checking.then(save).catch((error: Error) => reply({ type: 'error', message: error.message, requestType: message.type }));
        else save();
        break;
      }
      case 'agent-delete': {
        if (String(message.name) === OVERSEER_NAME) throw new Error('AI Overseer cannot be deleted.');
        const ownBrowser = core.agents.names().includes(String(message.name)) ? core.agents.get(String(message.name)).browserProfile : undefined;
        if (deleteAgent(config.agentsDir, String(message.name))) {
          const gone = String(message.name);
          if (ownBrowser) void core.forgetBrowserProfile(ownBrowser);
          core.chats.forgetAgent(gone);
          core.status.forget(gone);
          core.memos.forget(gone);
          core.profile.forgetAgent(gone);
          core.backgrounds.forgetAgent(gone);
          // Approvals belong to the agent; they must not pass to a future agent with the same name.
          core.deps.gate.forgetAgent(gone);
          images.forget(gone);
          assets.forget(gone);
          // An agent's workflows go with it, and so do their schedules.
          for (const name of core.workflows.forgetAgent(gone)) {
            core.clearWorkflowSchedule(`${gone}/${name}`);
            core.workflowRuns.forget(`${gone}/${name}`);
            core.parkedRuns.forget(`${gone}/${name}`);
          }
          broadcast(chatApi.chatsMessage());
        }
        broadcast(agentsMessage());
        broadcast({ type: 'settings', settings: settingsView() });
        break;
      }
      case 'memory-list':
        reply({ type: 'memory', entries: memoryView() });
        break;
      case 'memory-save':
        core.memory.write({ path: message.path, description: message.description, content: message.content });
        reply({ type: 'memory', entries: memoryView() });
        break;
      case 'memory-delete':
        core.memory.delete(String(message.path));
        reply({ type: 'memory', entries: memoryView() });
        break;
      case 'mail-watch': {
        const view = core.mailWatch.list();
        reply({ type: 'mail-watch', accounts: core.mailWatch.views(), lastCheckedAt: view.lastCheckedAt });
        break;
      }
      case 'mail-watch-save': {
        const raw = message.account;
        if (!raw || !String(raw.id ?? '').trim()) throw new Error('Mail: an account needs an id.');
        const account = normalizeMailAccount(raw);
        if (!account) throw new Error('Mail: ต้องมี id, kind, โฮสต์ และผู้ใช้ (id ใช้ a-z 0-9 _ - อย่างน้อย 3 ตัว)');
        core.mailWatch.saveAccount(account, message.password, message.smtpPassword);
        const view = core.mailWatch.list();
        reply({ type: 'mail-watch', accounts: core.mailWatch.views(), lastCheckedAt: view.lastCheckedAt });
        break;
      }
      case 'mail-watch-delete':
        core.mailWatch.removeAccount(String(message.id));
        reply({ type: 'mail-watch', accounts: core.mailWatch.views(), lastCheckedAt: core.mailWatch.list().lastCheckedAt });
        break;
      case 'mail-watch-check': {
        void core.mailWatch.tick().then(
          (found) => reply({ type: 'mail-watch', accounts: core.mailWatch.views(), lastCheckedAt: core.mailWatch.list().lastCheckedAt, checked: { found, at: new Date().toISOString() } }),
          (error: Error) => reply({ type: 'error', message: (error as Error).message }),
        );
        break;
      }
      case 'mail-account-test': {
        void core.mailWatch.test(String(message.id)).then(
          (result) => reply({ type: 'mail-watch', accounts: core.mailWatch.views(), lastCheckedAt: core.mailWatch.list().lastCheckedAt, test: { id: String(message.id), ok: true, message: result } }),
          (error: Error) => reply({ type: 'mail-watch', accounts: core.mailWatch.views(), lastCheckedAt: core.mailWatch.list().lastCheckedAt, test: { id: String(message.id), ok: false, error: error.message } }),
        );
        break;
      }
      case 'calendar-sync':
        reply({ type: 'calendar-sync', calendar: core.calendarSync.view() });
        break;
      case 'calendar-sync-now':
        void core.calendarSync.tick().then(
          (found) => reply({ type: 'calendar-sync', calendar: core.calendarSync.view(), checked: { found, at: new Date().toISOString() } }),
          (error: Error) => reply({ type: 'error', message: (error as Error).message }),
        );
        break;
      case 'calendar-calendars': {
        const account = String(message.account ?? '');
        void core.calendarSync.calendars(account).then(
          (calendars) => reply({ type: 'calendar-calendars', account, calendars, errors: [] }),
          (error: Error) => reply({ type: 'calendar-calendars', account, calendars: [], errors: [(error as Error).message] }),
        );
        break;
      }
      case 'calendar-set': {
        const result = core.calendarSync.setCalendar(String(message.account ?? ''), String(message.calendarId ?? ''));
        reply({
          type: 'calendar-sync',
          calendar: core.calendarSync.view(),
          saved: result.ok,
          ...(result.error ? { error: result.error } : {}),
        });
        break;
      }
      default:
        // A newer client speaking to an older core: say which message this core does not know.
        reply({ type: 'error', message: 'Unknown message type', code: 'E-PROTOCOL', requestType: String((message as { type?: unknown }).type ?? '') });
    }
  };

  // Wrong tokens from one address are counted; too many and it is refused for a while.
  const limiter = new AuthLimiter();
  // Through the quick tunnel every caller arrives from cloudflared on this machine, so the
  // limiter would treat the whole internet (and the user here) as one address. Cloudflare's
  // header names the real caller; it is trusted only on loopback while the tunnel runs.
  const addressOf = (request: http.IncomingMessage) => {
    const cloudflare = request.headers['cf-connecting-ip'];
    const loopback = /^(127\.|::1$|::ffff:127\.)/.test(request.socket.remoteAddress ?? '');
    if (!config.clientIpHeader && tunnel.url() && loopback && typeof cloudflare === 'string' && cloudflare.trim()) {
      return `tunnel:${cloudflare.trim().slice(0, 64)}`;
    }
    return clientAddress(request, config.clientIpHeader);
  };
  /** At most four speech vendor calls at once; the rest wait up to 10 s for a place, then are told "busy". */
  const speechSlots = new SpeechSlots(4, 10_000);
  const httpApi = {
    attachments: core.attachments,
    images,
    assets,
    wardrobe: core.wardrobe,
    backgrounds: core.backgrounds,
    gallery: core.gallery,
    uploads: new UploadSessions({ maxBytes: MAX_ATTACHMENT_BYTES }),
    speech: {
      speak: async (request: { text: string; agent?: string; model?: string; voice?: string; style?: SpeechStyle; signal?: AbortSignal }) => {
        if (request.model) {
          // Trying a voice in settings: only a connected provider's speech model is worth calling.
          try {
            const ref = modelRef(request.model);
            const info = core.registry.info(ref);
            // A model with no type metadata (a listed chat model) is not speech just
            // because nothing says it is: the contract answers 400, not a vendor 502.
            if (!isSpeechModelInfo(info)) throw new Error(`"${request.model}" is not a speech model.`);
            if (!usable(ref)) throw new Error(`The provider of "${request.model}" is not connected.`);
          } catch (error) {
            throw error instanceof SpeechRequestError ? error : new SpeechRequestError((error as Error).message);
          }
        }
        const result = await core.speech.speak({ ...request, limit: (run) => speechSlots.run(run, request.signal) });
        return { audio: result.audio, mediaType: result.mediaType, model: result.model };
      },
      voices: (request: { agent?: string; model?: string }) => core.speech.voices(request),
    },
    galleryChanged: (agent: string) => broadcast({ type: 'gallery-changed', agent }),
    backgroundsChanged: () => broadcast(backgroundsMessage()),
    wardrobeChanged: () => broadcast({ type: 'wardrobe', outfits: core.wardrobe.list() }),
    authorized: (request: http.IncomingMessage) => {
      const address = addressOf(request);
      if (limiter.blocked(address)) return false;
      const ok = sameToken(/^Bearer (.+)$/.exec(request.headers.authorization ?? '')?.[1], config.token);
      if (ok) limiter.succeed(address);
      else limiter.fail(address);
      return ok;
    },
    agentExists: (name: string) => core.agents.names().includes(name),
    imagesChanged: () => broadcast(agentsMessage()),
    backupsDir: config.backupsDir,
    // The skill hub's folder skills: one skill and its bundled files as a .zip, both ways.
    skillArchive: {
      build: (name: string) => skillArchive(core.skills().find((skill) => skill.name === name) ?? null),
      file: (name: string, relative: string, data: Buffer | null) => {
        const skill = core.skills().find((each) => each.name === name);
        if (!skill || skill.builtin || skill.remote) throw new Error(`"${name}" is not a skill of yours. Save a copy of it first.`);
        if (data) addSkillFile(config.skillsDir, skill, relative, data);
        else removeSkillFile(config.skillsDir, skill, relative);
        broadcast(chatApi.skillsMessage(name));
        return { files: core.skills().find((each) => each.name === name)?.files ?? [] };
      },
      import: (data: Buffer) => {
        const saved = saveSkillArchive(config.skillsDir, readSkillArchive(data));
        // A zip is the one import that does not go through the hub's save, which is where a
        // model and a tool list are checked. A skill written for another system (Claude's
        // allowed-tools) keeps only what this server can actually run, instead of importing
        // as something whose tools silently vanish at call time.
        const dir = path.join(config.skillsDir, saved.name);
        const skill = parseSkill(fs.readFileSync(path.join(dir, 'SKILL.md'), 'utf8'), path.join(dir, 'SKILL.md'), dir);
        const droppedTools = skill.tools.filter((tool) => {
          try {
            core.deps.tools.select([tool]);
            return false;
          } catch {
            return true;
          }
        });
        let droppedModel = false;
        if (skill.model) {
          try {
            core.registry.info(modelRef(skill.model));
          } catch {
            droppedModel = true;
          }
        }
        if (droppedTools.length > 0 || droppedModel) {
          saveSkill(config.skillsDir, {
            name: skill.name,
            description: skill.description,
            ...(droppedModel ? {} : { model: skill.model }),
            tools: skill.tools.filter((tool) => !droppedTools.includes(tool)),
            body: readSkillBody(skill),
            ...(skill.extra ? { extra: skill.extra } : {}),
          });
        }
        // What a skill-save over the socket does: every open skill hub and agent page refreshes.
        broadcast(chatApi.skillsMessage(saved.name));
        broadcast(agentsMessage());
        return {
          name: saved.name,
          files: saved.files ?? [],
          ...(droppedTools.length > 0 ? { droppedTools } : {}),
          ...(droppedModel ? { droppedModel: skill.model } : {}),
        };
      },
    },
    chatCsv: (chatId?: number) => chatCsv(core.db, chatId),
    userMedia: {
      usedBytes: () => assetBytes([config.agentsDir, config.backgroundsDir, config.wardrobeDir]),
      quotaBytes: () => appSettings.storage.userMediaQuotaBytes,
    },
    widgetChats: (_since: string | null) => {
      const name = (agent: string) => {
        try {
          return core.agents.get(agent).displayName || agent;
        } catch {
          return agent;
        }
      };
      const chats = core.chats
        .listChats()
        .map((chat) => ({ chat, view: chatApi.chatView(chat) }))
        .filter(({ view }) => view.lastMessageAt)
        .sort((a, b) => String(b.view.lastMessageAt).localeCompare(String(a.view.lastMessageAt)))
        .slice(0, 6)
        .map(({ chat, view }) => {
          const latest = core.chats.defaultSession(chat.id);
          const recent = latest ? core.deps.messages.page(latest.thread, undefined, 60) : [];
          // Read state is per session on the server, so the widget agrees with the chat list.
          const readAt = latest?.readAt ?? null;
          const unread = latest
            ? recent.filter(
                (message) =>
                  message.role === 'assistant' &&
                  (readAt === null ? message.createdAt > latest.createdAt : message.createdAt > readAt),
              ).length
            : 0;
          const agent = chat.agents[0] ?? '';
          return {
            id: chat.id,
            title: chat.kind === 'direct' ? name(agent) : chat.title || chat.agents.map(name).join(', '),
            agent,
            avatar: agent && images.version(agent, 'avatar') ? `/api/agent-image/${encodeURIComponent(agent)}/avatar?v=${images.version(agent, 'avatar')}` : null,
            preview: view.preview,
            lastMessageAt: view.lastMessageAt,
            unread,
          };
        });
      return { chats, busyChat: busyChatIds()[0] ?? null };
    },
    notificationsAfter: (afterId: number) =>
      core.notifications.after(afterId).map((item) => ({
        id: item.id,
        kind: item.kind,
        title: item.title,
        body: item.body,
        chatId: item.chatId ?? null,
        createdAt: item.createdAt,
        read: item.read,
      })),
    nativePush: {
      register: (registration: Parameters<typeof core.notifications.registerNative>[0]) => {
        const result = core.notifications.registerNative(registration);
        broadcast({ type: 'push-devices', devices: core.notifications.devices() });
        return result;
      },
      unregister: (token: string) => {
        const removed = core.notifications.unregisterNative(token);
        if (removed) broadcast({ type: 'push-devices', devices: core.notifications.devices() });
        return removed;
      },
      info: () => core.pushInfo(),
    },
    answerPermission,
    decideApproval: (id: number, approved: boolean, note?: string) => core.approvals.decide(id, approved, note),
    notificationsSync: (since: string | null) => {
      const { items } = core.notifications.list(100);
      const start = since ? Date.parse(since) : 0;
      return items
        .filter((item) => !item.read && (!Number.isFinite(start) || Date.parse(item.createdAt) > start))
        .slice(0, 30)
        .map((item) => ({ id: item.id, kind: item.kind, title: item.title, body: item.body, chatId: item.chatId ?? null, createdAt: item.createdAt }));
    },
    webhook: async (
      key: string,
      payload: string,
      secret?: string,
      headers: Record<string, string | string[] | undefined> = {},
    ): Promise<WebhookReply | null> => {
      const eventId = webhookEventId(headers, payload);
      const trigger = core.triggers.byWebhookKey(key);
      if (trigger && trigger.status === 'active') {
        const idempotencyKey = eventId ? webhookIdempotencyKey(`trigger:${trigger.id}`, eventId) : undefined;
        if (idempotencyKey && !core.idempotency.claim(idempotencyKey)) {
          return { status: 200, body: { ok: true, duplicate: true } };
        }
        try {
          const result = await core.fire(trigger.id, payload.slice(0, 8000));
          broadcast(triggersMessage());
          return { status: 200, body: { ok: true, result: result.slice(0, 500) } };
        } catch (error) {
          if (idempotencyKey) core.idempotency.release(idempotencyKey);
          throw error;
        }
      }
      const workflow = core.workflows.byWebhookKey(key);
      if (!workflow || !workflow.enabled) return null;
      if (core.triggerPool.get(workflow.trigger.pool)?.kind !== 'webhook') return null;
      const connectorRef = parseConnectorTriggerPool(workflow.trigger.pool);
      if (connectorRef) {
        const spec = core.connectors.get(connectorRef.connector);
        const connectorTrigger = spec?.triggers?.find((entry) => entry.key === connectorRef.trigger);
        if (!connectorTrigger) return { status: 404, body: { ok: false, error: 'trigger is missing' } };
        const verdict = verifyConnectorWebhook(
          connectorTrigger,
          workflow.trigger.config,
          headers,
          payload,
          (name) => core.secrets.get(name),
        );
        if (!verdict.ok) return { status: 401, body: { ok: false, error: verdict.error } };
      }
      // An optional shared secret on top of the unguessable URL.
      const expected = String(workflow.trigger.config.secret ?? '').trim();
      if (expected && !sameToken(secret, expected)) return { status: 401, body: { ok: false, error: 'wrong or missing x-mimi-secret' } };
      let body: JsonValue = payload.slice(0, 8000) as JsonValue;
      try {
        body = JSON.parse(payload) as JsonValue;
      } catch {
        // not JSON: the text becomes { value }
      }
      const result = await core.runWorkflow(workflow.agent, workflow.name, body, eventId ? { eventId } : {});
      if (result.response) {
        return { status: result.response.status ?? 200, headers: result.response.headers, body: result.response.body };
      }
      return { status: 200, body: { ok: true, result: result.result.slice(0, 500) } };
    },
  };
  // One automatic backup a day (the newest 7 are kept), checked at start and hourly.
  const autoBackup = async () => {
    const newest = listBackups(config.backupsDir).find((backup) => backup.name.includes('-auto'));
    if (newest && Date.now() - Date.parse(newest.createdAt) < 23 * 3600_000) return;
    try {
      const made = await createBackup({ userDir: config.userDir, db: core.db, outDir: config.backupsDir, includeSecrets: true });
      const auto = made.name.replace('.tar.gz', '-auto.tar.gz');
      fs.renameSync(path.join(config.backupsDir, made.name), path.join(config.backupsDir, auto));
      const autos = listBackups(config.backupsDir).filter((backup) => backup.name.includes('-auto'));
      for (const old of autos.slice(7)) fs.rmSync(path.join(config.backupsDir, old.name), { force: true });
    } catch (error) {
      console.error(`automatic backup failed: ${(error as Error).message}`);
    }
  };
  const backupTimer = setInterval(() => void autoBackup(), 3600_000);
  backupTimer.unref();
  const firstBackup = setTimeout(() => void autoBackup(), 60_000);
  firstBackup.unref();
  const corsOrigins = config.allowedOrigins ?? allowedOrigins();
  const server = http.createServer(async (request, response) => {
    const url = new URL(request.url ?? '/', 'http://localhost');
    // Every answer says which client API this core speaks, so an app can tell before it parses anything.
    response.setHeader('x-mimi-api', String(API_VERSION));
    if (applyCors(request, response, corsOrigins)) {
      // a preflight from an app's page (the UI is bundled in the app, not served from here)
    } else if (request.method === 'GET' && servePublicAssets(url.pathname, response)) {
      // backdrops and the icon
    } else if (await serveCalendarPush(core.calendarSync, request, response)) {
      // a calendar provider notification or the Graph validation handshake
    } else if (await handleHttpApi(httpApi, request, response)) {
      // answered by the file API
    } else if (request.method === 'POST' && url.pathname === '/mcp' && config.mcpToken) {
      // Mimi as an MCP server: other MCP clients (opencode, Claude Code…) use Mimi's read-only
      // tools with this token. Not a browser endpoint: the token comes in Authorization.
      // Wrong tokens count against the same address limiter as the rest of the server, so a
      // short or leaked token cannot be tried without end.
      const mcpAddress = addressOf(request);
      if (limiter.blocked(mcpAddress)) {
        response.writeHead(429, { 'content-type': 'application/json', 'retry-after': '600' }).end(JSON.stringify({ error: 'too many wrong tokens; try again later' }));
      } else if (!sameToken(/^Bearer (.+)$/.exec(request.headers.authorization ?? '')?.[1], config.mcpToken)) {
        limiter.fail(mcpAddress);
        response.writeHead(401, { 'content-type': 'application/json' }).end(JSON.stringify({ error: 'this endpoint needs MIMI_MCP_TOKEN as a bearer token' }));
      } else {
        limiter.succeed(mcpAddress);
        const answer = await handleMcpMessage(await readJson(request), {
          tools: () =>
            core.tools
              .names()
              .map((name) => core.tools.get(name))
              .filter((tool): tool is NonNullable<typeof tool> => tool !== undefined && tool.risk === 'read'),
          executor: core.deps.executor,
          usage: core.deps.usage,
          allowedDirs: config.allowedDirs,
          version: APP_VERSION,
        }).catch((error: Error) => ({ jsonrpc: '2.0' as const, id: null, error: { code: -32603, message: error.message } }));
        if (answer === null) response.writeHead(202).end();
        else response.writeHead(200, { 'content-type': 'application/json', 'cache-control': 'no-store' }).end(JSON.stringify(answer));
      }
    } else if (request.method === 'POST' && /^\/app\/[a-z-]+$/.test(url.pathname)) {
      // The launcher's endpoint; the token is the same one every client uses, so its
      // guesses are counted too.
      const appAddress = addressOf(request);
      const authorized = !limiter.blocked(appAddress) && sameToken(/^Bearer (.+)$/.exec(request.headers.authorization ?? '')?.[1], config.token);
      if (!authorized) {
        limiter.fail(appAddress);
        response.writeHead(401).end();
      } else if (!mimi.onAppAction) {
        limiter.succeed(appAddress);
        response.writeHead(404).end();
      } else {
        limiter.succeed(appAddress);
        mimi.onAppAction(url.pathname.slice('/app/'.length));
        response.writeHead(204).end();
      }
    } else if (hostedCallbacks?.handle(request.method, url, response)) {
      // an OAuth provider sent the browser back with a sign-in code
    } else if (serveAssetLinks(request.method, url.pathname, response)) {
      // Chrome checking that the Android app belongs to this site
    } else if (request.method === 'GET' && url.pathname === '/health') {
      // Open to anyone (launcher, Docker/Railway health checks): nothing about use or the PC.
      response.writeHead(200, { 'content-type': 'application/json', 'cache-control': 'no-store' });
      response.end(JSON.stringify({ ok: true, version: APP_VERSION, api: API_VERSION, minClientApi: MIN_CLIENT_API, ...runningSource }));
    } else {
      response.writeHead(404).end();
    }
  });

  const wss = new WebSocketServer({
    server,
    path: '/ws',
    maxPayload: 4 * 1024 * 1024,
    // JSON with Thai text compresses 5-10x. A client (or proxy) that does not ask for the
    // extension simply gets uncompressed frames; MIMI_WS_DEFLATE=0 turns it off entirely.
    ...(process.env.MIMI_WS_DEFLATE === '0'
      ? {}
      : {
          perMessageDeflate: {
            threshold: 256,
            zlibDeflateOptions: { level: 6 },
            // Each connection compresses a few frames at a time; a low limit bounds memory.
            concurrencyLimit: 4,
            // Keeping the window between messages saves the most on a chatty connection.
            serverNoContextTakeover: false,
            clientNoContextTakeover: false,
          },
        }),
    // Browsers send an Origin header and allow cross-site WebSocket connections, so only the
    // app shells (and MIMI_ALLOWED_ORIGINS) may connect. Non-browser clients send no Origin.
    verifyClient: ({ origin, req }: { origin?: string; req: http.IncomingMessage }) => {
      if (!origin) return true;
      if (originAllowed(origin, corsOrigins)) return true;
      try {
        return new URL(origin).host === req.headers.host;
      } catch {
        return false;
      }
    },
  });

  // Per-connection fallback: a proxy that forwards the client's deflate offer but drops the
  // server's answer leaves the client reading compressed frames it never agreed to (close
  // 1002). A browser cannot stop offering deflate, so `/ws?deflate=0` withdraws the offer
  // here, before ws negotiates (ws reads the header before verifyClient runs).
  server.prependListener('upgrade', (request: http.IncomingMessage) => {
    const raw = request.url ?? '';
    const query = raw.indexOf('?');
    if (query < 0) return;
    if (new URLSearchParams(raw.slice(query + 1)).get('deflate') === '0') delete request.headers['sec-websocket-extensions'];
  });

  wss.on('connection', (socket, request) => {
    const address = addressOf(request);
    let role: 'client' | 'pc' | null = null;
    const peer = new PeerLink(socket);
    peers.set(socket, peer);
    socket.on('pong', () => peer.touch());
    const helloTimer = setTimeout(() => socket.close(4001, 'hello timeout'), helloTimeoutMs);

    socket.on('message', (data) => {
      // Any frame from the client (even one that does not parse) proves the link is alive.
      peer.touch();
      const message = parse(data);
      if (!message) return;

      if (role === null) {
        if (limiter.blocked(address)) {
          socket.close(4029, 'too many wrong tokens; try again later');
          return;
        }
        if (message.type !== 'hello' || !sameToken(message.token, config.token)) {
          limiter.fail(address);
          socket.close(4003, 'invalid token');
          return;
        }
        limiter.succeed(address);
        clearTimeout(helloTimer);
        const clientInfo = (message.client ?? undefined) as ClientInfo | undefined;
        const clientApi = typeof clientInfo?.api === 'number' ? clientInfo.api : 0;
        // An app built for an API this core no longer serves is told to update, not left to misread frames.
        if (message.role !== 'pc' && typeof clientInfo?.api === 'number' && clientInfo.api < MIN_CLIENT_API) {
          socket.close(CLOSE_CLIENT_TOO_OLD, `update the app: this server needs client API ${MIN_CLIENT_API} or newer`);
          return;
        }
        if (message.role === 'pc') {
          role = 'pc';
          const hello = message as Extract<PcMessage, { type: 'hello' }>;
          pc.attach(socket, {
            ...hello,
            allowedDirs: Array.isArray(hello.allowedDirs) ? hello.allowedDirs.map(String) : [],
            tools: Array.isArray(hello.tools) ? hello.tools.map(String) : [],
          });
        } else {
          role = 'client';
          clients.add(socket);
          // Capabilities are a promise the client makes about itself: only an API 3 client's count.
          // An older app (or the web client, which sends no client info) keeps the old behaviour.
          const caps = new Set<ClientCapability>();
          if (clientApi >= 3 && Array.isArray(clientInfo?.caps)) {
            for (const cap of clientInfo.caps) if ((CLIENT_CAPABILITIES as readonly string[]).includes(cap)) caps.add(cap as ClientCapability);
          }
          const notifyOnly = clientApi >= 3 && (message.notifyOnly === true || caps.has('notify-only'));
          if (notifyOnly) caps.add('notify-only');
          peer.configure({ caps, notifyOnly });
          if (!notifyOnly) lastClientHello = Date.now();
          // Nothing above this handler catches: a throw here would end the whole server.
          try {
            const lite = caps.has('welcome-lite') || notifyOnly;
            const welcome: ServerMessage = {
              type: 'welcome',
              // The short list is names only; a client asks for more when a screen needs it.
              agents: lite
                ? core.agents.names().map((name) => {
                    const agent = core.agents.get(name);
                    return { name, ...(agent.displayName ? { displayName: agent.displayName } : {}) };
                  })
                : core.agents.list(),
              defaultAgent: core.defaultAgentName() ?? '',
              pcOnline: pc.online,
              ...(notifyOnly ? {} : { pcConsents: pc.pendingConsents().map(consentView) }),
              ...(notifyOnly ? {} : { pcLogins: pendingBrowserLogins() }),
              busy: notifyOnly ? false : busy(),
              ...(notifyOnly
                ? {}
                : {
                    busyChat: busyChatIds()[0] ?? null,
                    busyChats: busyChatIds(),
                  }),
              pendingPermissions: notifyOnly
                ? []
                : broker.pending().map((request) => {
                    const chatId = requestChats.get(request.id);
                    const codeId = chatApi.codeIdOf(request.id);
                    return { ...request, ...(chatId === undefined ? {} : { chatId }), ...(codeId === undefined ? {} : { codeId }) };
                  }),
              ...(notifyOnly
                ? {}
                : {
                    ...(core.userQuestions.pending().length > 0 ? { pendingQuestions: openQuestions() } : {}),
                    ui: appSettings.ui,
                    chatModel: true,
                  }),
              version: APP_VERSION,
              api: API_VERSION,
              minClientApi: MIN_CLIENT_API,
              ...(lite ? { lite: true } : {}),
              ...(notifyOnly ? { notifyOnly: true } : {}),
              ...(caps.size > 0 ? { caps: [...caps] } : {}),
            };
            peer.send(welcome);
            if (!notifyOnly && turnQueue.list().some((item) => item.status !== 'waiting' && item.status !== 'running')) peer.send(queueMessage());
          } catch (error) {
            console.error(`welcome: ${(error as Error).message}`);
            socket.close(1011, 'the server could not answer; see its log');
          }
        }
        return;
      }

      if (role === 'pc') {
        if (message.type === 'tool-result') pc.handleResult(message as Extract<PcMessage, { type: 'tool-result' }>);
        else if (message.type === 'job-ended') {
          const ended = message as Extract<PcMessage, { type: 'job-ended' }>;
          pc.onJobEnded(String(ended.jobId), ended.reason === 'expired' || ended.reason === 'closed' ? ended.reason : 'stopped');
        }
        else if (message.type === 'consent-pending') pc.consentPending(message as Extract<PcMessage, { type: 'consent-pending' }>);
        else if (message.type === 'consent-resolved') {
          const done = message as Extract<PcMessage, { type: 'consent-resolved' }>;
          const outcome: PcConsentOutcome = done.outcome === 'allowed' || done.outcome === 'timeout' ? done.outcome : 'denied';
          pc.consentEnded(String(done.id), outcome);
        }
        return;
      }
      // Which chat this connection is on: it gets that chat's events (chat-subscribe).
      if (message.type === 'chat-open' || message.type === 'chat-send') peer.chatId = Number(message.chatId);
      else if (message.type === 'presence') peer.chatId = typeof message.chatId === 'number' ? message.chatId : null;
      try {
        handleClient(socket, message as ClientMessage);
      } catch (error) {
        // A rejected setting or memory write is the client's to show, not a reason to drop it.
        const clientId = message.type === 'chat-send' && typeof message.clientId === 'string' ? message.clientId : undefined;
        const classified = classifyError(error);
        peer.send({
          type: 'error',
          message: classified.message,
          code: classified.code,
          ...(clientId ? { clientId } : {}),
          ...(typeof message.type === 'string' ? { requestType: message.type } : {}),
          ...(error instanceof SearchError ? { reason: error.reason } : {}),
        });
      }
    });

    socket.on('close', () => {
      clearTimeout(helloTimer);
      peers.get(socket)?.close();
      peers.delete(socket);
      clients.delete(socket);
      presence.delete(socket);
      // Opt-in: the device that asked is gone, nobody visible is watching, and nothing was shown
      // yet. Give it the grace the plan asks for before stopping the turn. Only the socket the
      // message came on counts: a PC agent, a notify-only service or another device going away
      // says nothing about whether the asker still wants the answer.
      if (abortOnDisconnect && role === 'client') {
        const goneAt = Date.now();
        for (const [chatId, active] of activeByChat) {
          if (active.owner !== socket) continue;
          // The turn may be replaced before the timer fires (a queued message starting); only
          // the one that was silent when the device left is the one this stops.
          if (showedOutput.has(chatId) || watching(chatId) || goneTimers.has(chatId)) continue;
          const timer = setTimeout(() => {
            goneTimers.delete(chatId);
            if (activeByChat.get(chatId) !== active) return;
            // A client said hello after the asker left: most likely the same device on a new
            // socket (there is no device id), so it is back and may still want the answer.
            if (lastClientHello > goneAt) return;
            if (!showedOutput.has(chatId) && !watching(chatId)) active.controller.abort();
          }, abortOnDisconnectMs);
          timer.unref?.();
          goneTimers.set(chatId, timer);
        }
      }
      if (role === 'pc') pc.detach(socket);
    });
    socket.on('error', () => socket.terminate());
  });

  // A connection is dead only when nothing came in (pong or any frame) and nothing went
  // out (the queue shrank or the socket took more bytes) for the whole window. A client
  // still reading a big frame at 5 KB/s keeps its socket (cause A of the slow-link plan).
  const heartbeat = setInterval(() => {
    for (const socket of wss.clients) {
      const peer = peers.get(socket);
      if (!peer) continue;
      peer.progress();
      if (peer.stale(wsDeadMs)) {
        socket.terminate();
        continue;
      }
      peer.pump();
      // A ping behind 150 KB of queued data would only arrive late; progress covers liveness then.
      if (peer.pingable()) socket.ping();
    }
  }, heartbeatMs);

  await new Promise<void>((resolve, reject) => {
    server.once('error', reject);
    server.listen(config.port, config.host, resolve);
  });
  listenPort = (server.address() as AddressInfo).port;
  if (namedTunnel && !tunnelUnavailable && process.env.MIMI_CLOUDFLARED_AUTOSTART !== '0') tunnel.start();
  core.scheduler.start();
  // Push mail: Gmail / Outlook / IMAP / POP3 watched for new unread messages.
  core.mailWatch.start(Math.max(5, Number(process.env.MIMI_MAIL_WATCH_MINUTES ?? 10)) * 60_000);
  // Calendar push subscriptions plus the 15-minute delta poll that covers dropped pushes.
  core.calendarSync.start(Math.max(5, config.calendarSyncMinutes) * 60_000);

  const stopped = leftOver.held + leftOver.interrupted;
  if (stopped > 0) {
    core.notify({
      kind: 'info',
      title: 'มีข้อความค้างในคิว',
      body: `${stopped} ข้อความค้างจากก่อนเซิร์ฟเวอร์ปิด${leftOver.interrupted > 0 ? ` (${leftOver.interrupted} ถูกขัดจังหวะกลางคัน)` : ''} — เปิดแชตเพื่อกดทำต่อหรือยกเลิก`,
    });
  }

  const mimi: MimiServer = {
    core,
    pc,
    port: (server.address() as AddressInfo).port,
    someoneLooking: () => [...presence.values()].some((seen) => seen.visible),
    async close() {
      closing = true;
      tunnel.stop();
      clearInterval(heartbeat);
      clearInterval(backupTimer);
      clearTimeout(firstBackup);
      for (const active of activeByChat.values()) active.controller.abort();
      // Before the sockets go: closing down is not the PC going away.
      core.codeJobs.shutdown();
      for (const socket of wss.clients) socket.terminate();
      await new Promise<void>((resolve) => wss.close(() => resolve()));
      await new Promise<void>((resolve) => server.close(() => resolve()));
      await slack.close();
      await Promise.allSettled([...queues.values()]);
      // Commands run by this machine's own tools would outlive the core, out of its reach.
      await stopAllBackground();
      await core.close();
    },
  };
  return mimi;
}
