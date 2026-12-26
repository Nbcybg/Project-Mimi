import { type CodingSettings, type PreferencesView, REASONING_EFFORTS, type SearchServiceDef, toolFamily } from '@mimi/shared';
import { randomBytes } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import type { ModelPreset } from '../providers/routing.ts';
import { modelRefString, type ProviderDef } from '../providers/settings.ts';
import { cleanTimeZone } from '../timezone.ts';
import { cleanSearchService, type OwnSearchService } from '../tools/search-services.ts';

/** Environment variables the settings screen may write. Nothing else is accepted from a client. */
export const SETTABLE_KEYS = [
  'GOOGLE_OAUTH_CLIENT_ID',
  'GOOGLE_OAUTH_CLIENT_SECRET',
  'MICROSOFT_CLIENT_ID',
  'MICROSOFT_CLIENT_SECRET',
  'MICROSOFT_TENANT',
  'SERPER_API_KEY',
  // Search services with a key (tools/search-services.ts); the one tried first is stored the same
  // way and read back through the environment by the web tools.
  'BRAVE_API_KEY',
  'EXA_API_KEY',
  'TAVILY_API_KEY',
  'SERPAPI_API_KEY',
  'SERPAPI_ENGINE',
  'SEARCHAPI_API_KEY',
  'SEARCHAPI_ENGINE',
  'BRIGHTDATA_API_KEY',
  'BRIGHTDATA_ZONE',
  'BRIGHTDATA_ENGINE',
  'DATAFORSEO_LOGIN',
  'DATAFORSEO_PASSWORD',
  'DATAFORSEO_ENGINE',
  'MIMI_SEARCH_BACKEND',
  'OPENWEATHER_API_KEY',
] as const;

/** The model keys of the settings file and of agent files: one per capability. */
export const MODEL_KEYS = ['model', 'small_model', 'vision_model', 'transcript_model', 'web_model', 'image_model', 'speech_model', 'video_model'] as const;
export type ModelKey = (typeof MODEL_KEYS)[number];
export type ModelDefaults = Partial<Record<ModelKey, string>>;
/** The voice id saved beside the speech model; it is not a model (no preset, no picker, no capability check). */
export const SPEECH_VOICE_KEY = 'speech_voice' as const;
/** What the settings screen stores under `defaults`. */
export type SavedDefaults = ModelDefaults & { speech_voice?: string };

/** A provider connected in the app: its definition and the model ids it reported. */
export interface ConnectedProvider {
  def: ProviderDef;
  models: string[];
}

interface StoredSettings {
  /** Shared secret of the local server; created on first start so the user never types one. */
  token: string;
  keys: Record<string, string>;
  providers: Record<string, ConnectedProvider>;
  /** Default model per capability, for agents that do not choose their own. */
  defaults: SavedDefaults;
  /** The model pool: named presets (model + sampling settings) that agents and skills refer to by name. */
  presets: Record<string, ModelPreset>;
  allowedDirs: string[];
  /** Approved project roots for shell commands; always inside allowedDirs. */
  projectRoots: string[];
  /**
   * How much disk the user allows, in bytes: chat media (expires), the user's own media
   * (pictures and models kept until deleted) and chat text.
   */
  storage: StorageQuotas;
  /** Session rollover set in the app; unset keeps what mimi.json says. */
  session: SessionPolicy;
  /** IANA zone chosen in the app; unset keeps MIMI_TIMEZONE / Asia/Bangkok. */
  timezone: string;
  /** User-ordered backup models for a chat model that hits a limit or fails. */
  fallback: ModelFallback;
  preferences: PreferencesView;
  /** Screen settings every device of the user shares (character position, sounds, …), key → value. */
  ui: Record<string, string>;
  /**
   * Tool families the user chose "always allow" for, per agent; machine-local like the
   * approvals themselves. `*` holds old, pre-agent grants that cover every agent.
   */
  permissionGrants: Record<string, string[]>;
  coding: CodingSettings;
  /** Search services the user added, and their keys (by service id; never sent to a client). */
  search: { services: SearchServiceDef[]; keys: Record<string, string> };
}

const CHAT_MODES = ['plan', 'manual', 'auto', 'build'] as const;
const MAX_FAVOURITES = 20;
const MAX_NOTE = 500;

/** Only sane values survive; a chat can never be allowed `bypass`. */
function readCoding(value: unknown): CodingSettings {
  const raw = (value && typeof value === 'object' ? value : {}) as Record<string, unknown>;
  const models: CodingSettings['models'] = [];
  for (const item of Array.isArray(raw.models) ? raw.models : []) {
    const entry = (item && typeof item === 'object' ? item : {}) as Record<string, unknown>;
    const model = String(entry.model ?? '').trim().slice(0, 200);
    const effort = String(entry.effort ?? '');
    if (!model || models.some((existing) => existing.model === model && existing.effort === effort)) continue;
    models.push({
      model,
      effort: (REASONING_EFFORTS as readonly string[]).includes(effort) ? effort : '',
      note: String(entry.note ?? '').trim().slice(0, MAX_NOTE),
    });
    if (models.length >= MAX_FAVOURITES) break;
  }
  return {
    chat: raw.chat !== false,
    maxMode: (CHAT_MODES as readonly string[]).includes(String(raw.maxMode)) ? (raw.maxMode as CodingSettings['maxMode']) : 'build',
    models,
  };
}

/** Old settings stored one flat list; keep those as `*` (every agent). */
function readPermissionGrants(value: unknown): Record<string, string[]> {
  const out: Record<string, string[]> = {};
  const add = (agent: unknown, families: unknown) => {
    if (!Array.isArray(families)) return;
    const key = String(agent || '*');
    const clean = [...new Set(families.map((family) => toolFamily(String(family))).filter(Boolean))].sort();
    if (clean.length > 0) out[key] = clean;
  };
  if (Array.isArray(value)) add('*', value);
  else if (value && typeof value === 'object') for (const [agent, families] of Object.entries(value)) add(agent, families);
  return out;
}

/** Own search services as stored; one that no longer passes the checks is dropped, not fatal. */
function readSearch(value: unknown): StoredSettings['search'] {
  const raw = (value && typeof value === 'object' ? value : {}) as { services?: unknown; keys?: unknown };
  const services: SearchServiceDef[] = [];
  for (const item of Array.isArray(raw.services) ? raw.services : []) {
    try {
      const id = String((item as { id?: unknown } | null)?.id ?? '');
      if (/^own-[a-z0-9-]{1,40}$/.test(id) && !services.some((service) => service.id === id)) services.push(cleanSearchService(item, [id]));
    } catch {
      // edited by hand into something unusable
    }
  }
  const stored = (raw.keys && typeof raw.keys === 'object' ? raw.keys : {}) as Record<string, unknown>;
  const keys: Record<string, string> = {};
  for (const { id } of services) if (typeof stored[id] === 'string' && stored[id]) keys[id] = stored[id];
  return { services, keys };
}

export interface ModelFallback {
  /** `provider/model` or preset names, in the order they are tried; at most eight. */
  models: string[];
  /** How long a failed model rests before it can be used again. */
  cooldownSeconds: number;
}

export interface SessionPolicy {
  /** Minutes of silence after which the next message opens a new session. */
  idleMinutes?: number;
  /** Tokens a session's conversation may reach before the next message opens a new one; 0 = never. */
  maxTokens?: number;
  /** Prompt size at which older messages are summarized; 0 or left out = by share of the model's window. */
  compactAtTokens?: number;
}

export interface StorageQuotas {
  mediaQuotaBytes: number;
  userMediaQuotaBytes: number;
  chatQuotaBytes: number;
}

/** Keys of `ui`: "mimi." and up to 200 characters; values up to 4000; at most 1000 keys. */
const UI_KEY = /^mimi\.[^\s]{1,195}$/u;
const UI_MAX_VALUE = 4000;
const UI_MAX_KEYS = 1000;

/** A quota in megabytes, kept positive and sane; 0 means "use the default". */
function quotaBytes(value: unknown, fallbackMb: number): number {
  const mb = Number(value);
  if (!Number.isFinite(mb) || mb <= 0) return fallbackMb * 1024 * 1024;
  return Math.round(Math.min(mb, 100_000) * 1024 * 1024);
}

/** A quota already stored in bytes, or the default when the file has none yet. */
function savedQuotaBytes(value: unknown, fallbackMb: number): number {
  const bytes = Number(value);
  if (!Number.isFinite(bytes) || bytes <= 0) return fallbackMb * 1024 * 1024;
  return Math.round(Math.min(bytes, 100_000 * 1024 * 1024));
}

/** Only known model refs survive; the order is the user's, and nothing is added silently. */
function readFallback(value: unknown): ModelFallback {
  const raw = value && typeof value === 'object' ? (value as Record<string, unknown>) : {};
  const models = Array.isArray(raw.models)
    ? [...new Set(raw.models.map((item) => String(item).trim()).filter((name) => modelRefString.safeParse(name).success))].slice(0, 8)
    : [];
  const seconds = Number(raw.cooldownSeconds);
  const cooldownSeconds = Number.isFinite(seconds) && seconds >= 5 && seconds <= 86_400 ? Math.round(seconds) : 60;
  return { models, cooldownSeconds };
}

/** Only sane numbers survive; anything else means "use the mimi.json value". */
function sessionPolicy(value: unknown): SessionPolicy {
  const raw = (value && typeof value === 'object' ? value : {}) as Record<string, unknown>;
  const out: SessionPolicy = {};
  const idle = Number(raw.idleMinutes);
  if (raw.idleMinutes !== undefined && Number.isFinite(idle) && idle >= 1) out.idleMinutes = Math.min(Math.round(idle), 60 * 24 * 365);
  const max = Number(raw.maxTokens);
  if (raw.maxTokens !== undefined && Number.isFinite(max) && max >= 0) out.maxTokens = Math.min(Math.round(max), 100_000_000);
  const compact = Number(raw.compactAtTokens);
  if (Number.isFinite(compact) && compact >= 10_000) out.compactAtTokens = Math.min(Math.round(compact), 10_000_000);
  return out;
}

const DEFAULT_MEDIA_QUOTA_MB = 2_048;
const DEFAULT_USER_MEDIA_QUOTA_MB = 2_048;
const DEFAULT_CHAT_QUOTA_MB = 1_024;

/**
 * What the user sets inside the app instead of editing files: connected providers,
 * the default model per capability, the allowed folders, the Google OAuth client. Stored in
 * `user/data/app-settings.json` (git-ignored). Provider API keys live in `user/data/auth.json`.
 */
export class AppSettings {
  private readonly file: string;
  private data: StoredSettings;

  private constructor(file: string, data: StoredSettings) {
    this.file = file;
    this.data = data;
  }

  static load(file: string): AppSettings {
    let stored: Partial<StoredSettings> = {};
    try {
      stored = JSON.parse(fs.readFileSync(file, 'utf8')) as Partial<StoredSettings>;
    } catch {
      // first start, or an unreadable file: begin with defaults
    }
    const settings = new AppSettings(file, {
      token: typeof stored.token === 'string' && stored.token ? stored.token : randomBytes(24).toString('base64url'),
      keys: { ...stored.keys },
      providers: { ...stored.providers },
      defaults: { ...stored.defaults },
      presets: { ...stored.presets },
      allowedDirs: Array.isArray(stored.allowedDirs) ? stored.allowedDirs.map(String) : [],
      projectRoots: Array.isArray(stored.projectRoots) ? stored.projectRoots.map(String) : [],
      storage: {
        mediaQuotaBytes: savedQuotaBytes(stored.storage?.mediaQuotaBytes, DEFAULT_MEDIA_QUOTA_MB),
        userMediaQuotaBytes: savedQuotaBytes(stored.storage?.userMediaQuotaBytes, DEFAULT_USER_MEDIA_QUOTA_MB),
        chatQuotaBytes: savedQuotaBytes(stored.storage?.chatQuotaBytes, DEFAULT_CHAT_QUOTA_MB),
      },
      session: sessionPolicy(stored.session),
      timezone: cleanTimeZone(stored.timezone),
      fallback: readFallback(stored.fallback),
      preferences: { ...stored.preferences },
      ui: stored.ui && typeof stored.ui === 'object' ? { ...stored.ui } : {},
      permissionGrants: readPermissionGrants(stored.permissionGrants),
      coding: readCoding(stored.coding),
      search: readSearch(stored.search),
    });
    if (stored.token !== settings.data.token) settings.save();
    return settings;
  }

  private save(): void {
    fs.mkdirSync(path.dirname(this.file), { recursive: true });
    fs.writeFileSync(this.file, JSON.stringify(this.data, null, 2), { mode: 0o600 });
  }

  get token(): string {
    return this.data.token;
  }

  get defaults(): SavedDefaults {
    return this.data.defaults;
  }

  get allowedDirs(): string[] {
    return this.data.allowedDirs;
  }

  get projectRoots(): string[] {
    return this.data.projectRoots;
  }

  get session(): SessionPolicy {
    return this.data.session;
  }

  /** Values as typed on the settings screen; a bad one goes back to the mimi.json default. */
  get coding(): CodingSettings {
    return this.data.coding;
  }

  /** The search services the user added, with their keys: for the core only. */
  get searchServices(): OwnSearchService[] {
    const { services, keys } = this.data.search;
    return services.map((def) => ({ def, ...(keys[def.id] ? { key: keys[def.id]! } : {}) }));
  }

  /** Stores a checked service; without a key it keeps none. */
  saveSearchService({ def, key }: OwnSearchService): void {
    const { services, keys } = this.data.search;
    const index = services.findIndex((service) => service.id === def.id);
    if (index < 0) services.push(def);
    else services[index] = def;
    if (key) keys[def.id] = key;
    else delete keys[def.id];
    this.save();
  }

  /** Removes an own service with its key; the choice of the first one falls back to automatic. */
  removeSearchService(id: string, env: NodeJS.ProcessEnv): void {
    const { search } = this.data;
    search.services = search.services.filter((service) => service.id !== id);
    delete search.keys[id];
    if ((env.MIMI_SEARCH_BACKEND ?? '') === id) this.setKeys({ MIMI_SEARCH_BACKEND: '' }, env);
    else this.save();
  }

  /** Every stored key of a tool, so a log or a shown text never holds one. */
  toolKeyValues(): string[] {
    return [...SETTABLE_KEYS.filter((name) => /_(KEY|SECRET|LOGIN|PASSWORD)$/.test(name)).map((name) => this.data.keys[name] ?? ''), ...Object.values(this.data.search.keys)].filter(Boolean);
  }

  setCoding(change: Partial<CodingSettings>): void {
    this.data.coding = readCoding({ ...this.data.coding, ...change });
    this.save();
  }

  setSession(change: { idleMinutes?: number; maxTokens?: number; compactAtTokens?: number | string }): void {
    this.data.session = sessionPolicy({ ...this.data.session, ...change });
    this.save();
  }

  get timezone(): string {
    return this.data.timezone;
  }

  get fallback(): ModelFallback {
    return this.data.fallback;
  }

  /** Saves the ordered backup models exactly as given, after dropping anything that is not a model ref. */
  setFallback(change: { models?: string[]; cooldownSeconds?: number }): ModelFallback {
    this.data.fallback = readFallback({
      models: change.models ?? this.data.fallback.models,
      cooldownSeconds: change.cooldownSeconds ?? this.data.fallback.cooldownSeconds,
    });
    this.save();
    return this.data.fallback;
  }

  /** Sets the zone agents use for times and reminders; throws on an unknown name. */
  setTimezone(value: string): string {
    const zone = cleanTimeZone(value);
    if (!zone) throw new Error(`Unknown time zone "${value}". Use an IANA name such as Asia/Bangkok.`);
    this.data.timezone = zone;
    this.save();
    return zone;
  }

  /** Forgets the app's choice, so MIMI_TIMEZONE (or the default) applies again. */
  clearTimezone(): void {
    this.data.timezone = '';
    this.save();
  }

  get storage(): StorageQuotas {
    return this.data.storage;
  }

  /** Quotas arrive as megabytes from the settings screen; 0 or a bad value resets to default. */
  setStorage(change: { mediaQuotaMb?: number; userMediaQuotaMb?: number; chatQuotaMb?: number }): void {
    if (change.mediaQuotaMb !== undefined) this.data.storage.mediaQuotaBytes = quotaBytes(change.mediaQuotaMb, DEFAULT_MEDIA_QUOTA_MB);
    if (change.userMediaQuotaMb !== undefined) this.data.storage.userMediaQuotaBytes = quotaBytes(change.userMediaQuotaMb, DEFAULT_USER_MEDIA_QUOTA_MB);
    if (change.chatQuotaMb !== undefined) this.data.storage.chatQuotaBytes = quotaBytes(change.chatQuotaMb, DEFAULT_CHAT_QUOTA_MB);
    this.save();
  }

  get providers(): Record<string, ConnectedProvider> {
    return this.data.providers;
  }

  /** Forever-allowed tool families per agent, used by the permission gate when it starts. */
  get permissionGrants(): Record<string, string[]> {
    return Object.fromEntries(Object.entries(this.data.permissionGrants).map(([agent, families]) => [agent, [...families]]));
  }

  setPermissionGrants(grants: Record<string, string[]>): void {
    this.data.permissionGrants = readPermissionGrants(grants);
    this.save();
  }

  get preferences(): PreferencesView {
    return this.data.preferences;
  }

  setPreferences(preferences: PreferencesView): void {
    this.data.preferences = preferences;
    this.save();
  }

  get ui(): Record<string, string> {
    return this.data.ui;
  }

  /** Sets (or with null removes) shared screen settings; returns the keys that changed. */
  setUi(changes: Record<string, string | null>): string[] {
    const changed: string[] = [];
    for (const [key, value] of Object.entries(changes)) {
      if (!UI_KEY.test(key)) continue;
      if (value === null) {
        if (key in this.data.ui) {
          delete this.data.ui[key];
          changed.push(key);
        }
        continue;
      }
      if (typeof value !== 'string' || value.length > UI_MAX_VALUE || this.data.ui[key] === value) continue;
      if (!(key in this.data.ui) && Object.keys(this.data.ui).length >= UI_MAX_KEYS) continue;
      this.data.ui[key] = value;
      changed.push(key);
    }
    if (changed.length > 0) this.save();
    return changed;
  }

  get presets(): Record<string, ModelPreset> {
    return this.data.presets;
  }

  setPreset(name: string, preset: ModelPreset): void {
    this.data.presets[name] = preset;
    this.save();
  }

  /** Removes a preset; defaults that used it are cleared. */
  removePreset(name: string): void {
    delete this.data.presets[name];
    for (const key of MODEL_KEYS) {
      if (this.data.defaults[key] === name) delete this.data.defaults[key];
    }
    this.save();
  }

  /** Provider definitions for the registry's top layer. */
  providerDefs(): Record<string, ProviderDef> {
    return Object.fromEntries(Object.entries(this.data.providers).map(([id, provider]) => [id, provider.def]));
  }

  /** Model ids each connected provider reported; these are the ones offered to the user. */
  listedModels(): Record<string, string[]> {
    return Object.fromEntries(Object.entries(this.data.providers).map(([id, provider]) => [id, provider.models]));
  }

  setProvider(id: string, provider: ConnectedProvider): void {
    this.data.providers[id] = provider;
    this.save();
  }

  removeProvider(id: string): void {
    delete this.data.providers[id];
    // Defaults pointing at the removed provider are cleared.
    for (const key of MODEL_KEYS) {
      if (this.data.defaults[key]?.startsWith(`${id}/`)) delete this.data.defaults[key];
    }
    this.save();
  }

  /**
   * Copies the stored values into the environment the core reads. A value saved in
   * the app wins over `.env`, so what the settings screen shows is what is used.
   */
  applyToEnv(env: NodeJS.ProcessEnv): void {
    for (const name of SETTABLE_KEYS) {
      const value = this.data.keys[name];
      if (value) env[name] = value;
    }
    if (this.data.allowedDirs.length > 0) env.ALLOWED_DIRS = this.data.allowedDirs.join(';');
    if (this.data.projectRoots.length > 0) env.MIMI_PROJECT_ROOTS = this.data.projectRoots.join(';');
  }

  /** Stores keys; an empty value removes one. Unknown names are ignored. */
  setKeys(keys: Record<string, string>, env: NodeJS.ProcessEnv): void {
    for (const name of SETTABLE_KEYS) {
      const value = keys[name];
      if (typeof value !== 'string') continue;
      if (value.trim()) {
        this.data.keys[name] = value.trim();
        env[name] = value.trim();
      } else {
        delete this.data.keys[name];
        delete env[name];
      }
    }
    this.save();
  }

  /** Sets default models; an empty value clears one. The voice id is saved beside them, not as a model. */
  setDefaults(defaults: SavedDefaults): void {
    for (const key of [...MODEL_KEYS, SPEECH_VOICE_KEY]) {
      const value = defaults[key];
      if (typeof value !== 'string') continue;
      if (value.trim()) this.data.defaults[key] = value.trim();
      else delete this.data.defaults[key];
    }
    this.save();
  }

  setAllowedDirs(dirs: string[]): void {
    this.data.allowedDirs = dirs.map((dir) => String(dir).trim()).filter(Boolean);
    this.save();
  }

  setProjectRoots(dirs: string[]): void {
    this.data.projectRoots = dirs.map((dir) => String(dir).trim()).filter(Boolean);
    this.save();
  }
}
