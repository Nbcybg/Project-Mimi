import fs from 'node:fs';
import { allowedOrigins } from './server/cors.ts';
import os from 'node:os';
import path from 'node:path';
import { nativePushConfig } from './notify/native-push.ts';

export interface CoreConfig {
  rootDir: string;
  /**
   * Everything the user owns and could publish: `user/agents`, `user/tools`,
   * `user/skills`, `user/workflows`, plus the private folders `user/sessions`,
   * `user/memory`, `user/history` and `user/data`.
   */
  userDir: string;
  /** Machine-local state: database, secrets, caches, attachments, the app window profile. */
  dataDir: string;
  dbPath: string;
  /** One folder per agent: `agents/<name>/agent.md` (and its pictures). */
  agentsDir: string;
  /**
   * opencode-style settings file: models, providers, compaction, memory.
   * `MIMI_CONFIG` may point it at the owner's own file outside the repository; without
   * it, `mimi.json` is used, falling back to the neutral `mimi.example.json` beside it
   * when no `mimi.json` exists (a fresh install, which then walks the setup wizard).
   */
  settingsPath: string;
  /** Local copy of the models.dev catalog. */
  catalogCachePath: string;
  /** Prices/limits providers reported over their APIs, cached in the user's data (never shipped). */
  providerPricingPath: string;
  /** Never download the catalog; use the cached copy only. */
  catalogOffline: boolean;
  catalogUrl: string | undefined;
  /** One file per skill: `skills/<name>.md`. */
  skillsDir: string;
  /** One folder per outfit: `wardrobe/<id>/` (outfit.json + picture). */
  wardrobeDir: string;
  /** One folder per backdrop (`backgrounds/<id>/`) plus `settings.json` with the choices. */
  backgroundsDir: string;
  /** One file per tool (`tools/<name>.json`) and tool presets (`tools/presets/<name>.json`). */
  toolsDir: string;
  /** Custom workflow nodes made by the user / the AI Overseer (`nodes/<name>.json`). */
  nodesDir: string;
  /** Trigger definitions mirrored as `triggers/<id>.json` for syncing. */
  triggersDir: string;
  /** Lifecycle hooks (`user/hooks.json`): the user's own code at fixed moments of an agent's life. */
  hooksPath: string;
  /** Always-on persona file, injected into every agent's prompt. */
  personaPath: string;
  /** Refresh token saved by `npm run google-auth`. */
  googleTokenPath: string;
  /** Refresh token saved by signing in to Microsoft in the app. */
  microsoftTokenPath: string;
  /** One OAuth account per file: `oauth/accounts.json` plus `oauth/<service>-<id>.json` refresh tokens. */
  oauthDir: string;
  /** Keys, models and folders chosen inside the app (instead of editing .env). */
  appSettingsPath: string;
  /** Provider definitions as syncable files: `providers/<id>.json` (no secrets). */
  providersDir: string;
  /** Agent CLIs Mimi installed (`<dir>/<adapter>/<version>`). */
  runtimesDir: string;
  /** API keys entered in the app; machine-local, never synced. */
  secretsPath: string;
  /** The user's own profile fields (`user/profile.json`). */
  userProfilePath: string;
  /** Values of profile fields marked "this machine only". */
  userProfileLocalPath: string;
  /** Where backups go (outside the user folder, so a backup never contains older backups). */
  backupsDir: string;
  /** This server's Web Push (VAPID) key pair; machine-local. */
  pushKeysPath: string;
  /**
   * A read-only token that turns the core into an MCP server (`/mcp`) for other MCP clients
   * (opencode, Claude Code…): they may use Mimi's read-risk tools and nothing else. Empty = off.
   */
  mcpToken: string | undefined;
  /** VAPID contact sent to push services (`mailto:` or `https:`). */
  pushContact: string;
  /** Workflows (`workflows/<agent>/<name>.json`) and the state of their mail triggers. */
  workflowsDir: string;
  workflowStatePath: string;
  /** Google / Outlook push subscriptions, delta tokens and recent calendar changes. */
  calendarStatePath: string;
  /** Public HTTPS base for calendar push (`MIMI_CALENDAR_PUBLIC_URL`, else MIMI_PUBLIC_URL). */
  calendarPublicUrl: string | undefined;
  /** False turns the calendar watcher off entirely (`MIMI_CALENDAR_SYNC=0`). */
  calendarSyncEnabled: boolean;
  /** Safety-net delta poll, in minutes (`MIMI_CALENDAR_SYNC_MINUTES`, default 15). */
  calendarSyncMinutes: number;
  /** Provider credentials created by connecting a provider, in opencode's auth.json shape. */
  authPath: string;
  /** Files the user sent in chats. */
  filesDir: string;
  /**
   * Where the plan files of Code sessions go (`plan_write`): hand-off documents for people and other agents, so
   * outside the user's data and the project folders. `MIMI_PLAN_DIR` picks any folder; otherwise `~/.mimi/plan`
   * (`<root>/plan` when `MIMI_ROOT` keeps a whole install in one folder, as a server or a test does).
   */
  planDir: string;
  /** Readable mirrors of the database, kept for sync and backup. */
  sessionsDir: string;
  memoryDir: string;
  historyDir: string;
  /** Folder allowlist for file/shell tools. */
  allowedDirs: string[];
  /**
   * Narrower roots that shell commands may run in. Must lie inside `allowedDirs`; empty
   * means any allowed folder (the old behaviour).
   */
  projectRoots: string[];
  /**
   * Run file/shell tools inside the core process when no PC agent is connected.
   * Right for a core running on the user's own machine, wrong for one in the cloud.
   */
  localPcTools: boolean;
  /** WebSocket/HTTP server. */
  host: string;
  port: number;
  /** Shared secret every client and the PC agent must present. */
  token: string | undefined;
  /**
   * Request header in which a reverse proxy passes the caller's address (Railway: x-real-ip),
   * so wrong tokens are counted per caller rather than per proxy. Set it only behind a proxy
   * that overwrites the header, or a caller could pick its own address.
   */
  clientIpHeader?: string;
  /**
   * Origins (besides the built-in app shells) whose pages may call this core from a browser
   * engine: MIMI_ALLOWED_ORIGINS, comma separated. The core never serves a page itself.
   */
  allowedOrigins?: string[];
  /** Native push (FCM / APNs) credentials and how much of a message a push may carry. */
  nativePush?: import('./notify/native-push.ts').NativePushConfig;
  timezone: string;
  permissionTimeoutMs: number;
}

const REPO_ROOT = path.resolve(import.meta.dirname, '../../..');

function positiveInt(value: string | undefined, fallback: number): number {
  const parsed = Number(value);
  return Number.isInteger(parsed) && parsed > 0 ? parsed : fallback;
}

/** The user's Documents folder (falls back to the home folder where there is none). */
export function documentsDir(env: NodeJS.ProcessEnv = process.env): string {
  const home = env.USERPROFILE || env.HOME || os.homedir();
  const documents = path.join(home, 'Documents');
  return fs.existsSync(documents) ? documents : home;
}

/**
 * Where the user's own data lives. MIMI_USER picks any folder; MIMI_ROOT (a server, a
 * test) keeps everything in "<root>/user". Otherwise it is "Documents/Mimi", outside the
 * app, so updating or deleting the app never touches it. An install from before the move
 * keeps using its old "<app>/user" until the desktop app moves it (launcher).
 */
export function resolveUserDir(rootDir: string, env: NodeJS.ProcessEnv = process.env): { userDir: string; legacy: boolean } {
  if (env.MIMI_USER) return { userDir: path.resolve(rootDir, env.MIMI_USER), legacy: false };
  const legacy = path.join(rootDir, 'user');
  if (env.MIMI_ROOT) return { userDir: legacy, legacy: true };
  const home = path.join(documentsDir(env), 'Mimi');
  if (!fs.existsSync(home) && fs.existsSync(path.join(legacy, 'data'))) return { userDir: legacy, legacy: true };
  return { userDir: home, legacy: false };
}

export function loadConfig(env: NodeJS.ProcessEnv = process.env): CoreConfig {
  const rootDir = env.MIMI_ROOT ? path.resolve(env.MIMI_ROOT) : REPO_ROOT;
  // The user workspace: what a person can carry to another machine or publish.
  const { userDir, legacy } = resolveUserDir(rootDir, env);
  // Machine-local state lives inside it, so one folder is the whole install.
  const dataDir = path.join(userDir, 'data');
  const allowedDirs = (env.ALLOWED_DIRS ?? '')
    .split(';')
    .map((dir) => dir.trim())
    .filter(Boolean)
    .map((dir) => path.resolve(rootDir, dir));
  const projectRoots = (env.MIMI_PROJECT_ROOTS ?? '')
    .split(';')
    .map((dir) => dir.trim())
    .filter(Boolean)
    .map((dir) => path.resolve(rootDir, dir));

  return {
    rootDir,
    userDir,
    dataDir,
    dbPath: env.MIMI_DB === ':memory:' ? ':memory:' : path.resolve(rootDir, env.MIMI_DB ?? path.join(userDir, 'data/mimi.db')),
    agentsDir: path.join(userDir, 'agents'),
    // A personal config (`MIMI_CONFIG`) always wins. Otherwise the shipped neutral
    // example is the fallback, so a fresh install starts with no provider or model
    // chosen and the setup wizard makes the first choice — no file editing needed.
    settingsPath: (() => {
      if (env.MIMI_CONFIG) return path.resolve(rootDir, env.MIMI_CONFIG);
      const shipped = path.join(rootDir, 'mimi.json');
      if (fs.existsSync(shipped)) return shipped;
      const example = path.join(rootDir, 'mimi.example.json');
      return fs.existsSync(example) ? example : shipped;
    })(),
    catalogCachePath: path.join(dataDir, 'models-dev.json'),
    providerPricingPath: path.join(dataDir, 'provider-pricing.json'),
    catalogOffline: env.MIMI_MODELS_OFFLINE === '1' || env.MIMI_MODELS_OFFLINE === 'true',
    catalogUrl: env.MIMI_MODELS_URL || undefined,
    skillsDir: path.join(userDir, 'skills'),
    wardrobeDir: path.join(userDir, 'wardrobe'),
    backgroundsDir: path.join(userDir, 'backgrounds'),
    toolsDir: path.join(userDir, 'tools'),
    nodesDir: path.join(userDir, 'nodes'),
    triggersDir: path.join(userDir, 'triggers'),
    hooksPath: path.join(userDir, 'hooks.json'),
    personaPath: path.join(userDir, 'persona.md'),
    googleTokenPath: path.join(dataDir, 'google-token.json'),
    microsoftTokenPath: path.join(dataDir, 'microsoft-token.json'),
    oauthDir: path.join(dataDir, 'oauth'),
    appSettingsPath: path.join(dataDir, 'app-settings.json'),
    providersDir: path.join(userDir, 'providers'),
    runtimesDir: path.join(dataDir, 'runtimes'),
    secretsPath: path.join(dataDir, 'secrets.json'),
    userProfilePath: path.join(userDir, 'profile.json'),
    userProfileLocalPath: path.join(dataDir, 'profile-local.json'),
    pushKeysPath: path.join(dataDir, 'push-vapid.json'),
    // Short tokens are refused outright: this endpoint is reachable from wherever the core
    // is, and unlike the app token there is no other layer in front of it.
    mcpToken: (() => {
      const token = env.MIMI_MCP_TOKEN?.trim() || undefined;
      if (token !== undefined && token.length < 16) {
        throw new Error('MIMI_MCP_TOKEN สั้นเกินไป: ใช้ค่าสุ่มยาวอย่างน้อย 16 ตัวอักษร (หรือไม่ตั้งค่าเพื่อปิด POST /mcp)');
      }
      return token;
    })(),
    // Backups sit next to the data they save (the backup itself skips "backups/").
    backupsDir: env.MIMI_BACKUP_DIR
      ? path.resolve(rootDir, env.MIMI_BACKUP_DIR)
      : legacy
        ? path.join(rootDir, 'backups')
        : path.join(userDir, 'backups'),
    pushContact: env.MIMI_PUSH_CONTACT ?? 'mailto:mimi@localhost',
    workflowsDir: path.join(userDir, 'workflows'),
    workflowStatePath: path.join(dataDir, 'workflow-state.json'),
    calendarStatePath: path.join(dataDir, 'calendar-sync.json'),
    calendarPublicUrl: env.MIMI_CALENDAR_PUBLIC_URL?.trim() || undefined,
    calendarSyncEnabled: env.MIMI_CALENDAR_SYNC !== '0' && env.MIMI_CALENDAR_SYNC !== 'false',
    calendarSyncMinutes: positiveInt(env.MIMI_CALENDAR_SYNC_MINUTES, 15),
    authPath: path.join(dataDir, 'auth.json'),
    filesDir: path.join(dataDir, 'files'),
    planDir: env.MIMI_PLAN_DIR ? path.resolve(rootDir, env.MIMI_PLAN_DIR) : env.MIMI_ROOT ? path.join(rootDir, 'plan') : path.join(env.USERPROFILE || env.HOME || os.homedir(), '.mimi', 'plan'),
    sessionsDir: path.join(userDir, 'sessions'),
    memoryDir: path.join(userDir, 'memory'),
    historyDir: path.join(userDir, 'history'),
    allowedDirs: allowedDirs.length > 0 ? allowedDirs : [path.join(userDir, 'workspace')],
    projectRoots,
    localPcTools: env.MIMI_LOCAL_PC_TOOLS !== '0' && env.MIMI_LOCAL_PC_TOOLS !== 'false',
    host: env.MIMI_HOST ?? '127.0.0.1',
    port: positiveInt(env.PORT ?? env.MIMI_PORT, 8787),
    token: env.MIMI_TOKEN || undefined,
    clientIpHeader: env.MIMI_CLIENT_IP_HEADER?.trim().toLowerCase() || undefined,
    allowedOrigins: allowedOrigins(env),
    nativePush: nativePushConfig(env),
    timezone: env.MIMI_TIMEZONE ?? 'Asia/Bangkok',
    permissionTimeoutMs: positiveInt(env.PERMISSION_TIMEOUT_MS, 900_000),
  };
}
