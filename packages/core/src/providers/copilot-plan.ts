import fs from 'node:fs';
import path from 'node:path';
import { restrictFileToOwner } from '../app/file-perms.ts';
import { replaceFile } from '../app/replace-file.ts';
import { discoverModels } from './discovery.ts';

/**
 * Uses the user's GitHub Copilot plan: GitHub's device flow (the client id the coding
 * agents use), then the Copilot session token exchanged from the GitHub token. The
 * session token expires; `accessToken()` trades the stored GitHub token for a fresh
 * one. Tokens live only in `user/data/copilot-plan.json`, never in provider files.
 * Like the ChatGPT plan, a Mimi served from a public address refuses this sign-in.
 */
export const COPILOT_PLAN_ID = 'github-copilot';
export const COPILOT_PLAN_API = 'https://api.githubcopilot.com';
export const COPILOT_PLAN_NPM = '@ai-sdk/openai-compatible';

const CLIENT_ID = 'Iv1.b507a08c87ecfe98';
const SCOPES = 'read:user';
const DEVICE_CODE_URL = 'https://github.com/login/device/code';
const ACCESS_TOKEN_URL = 'https://github.com/login/oauth/access_token';
const COPILOT_TOKEN_URL = 'https://api.github.com/copilot_internal/v2/token';
const FLOW_TIMEOUT_MS = 15 * 60 * 1000;
const REFRESH_MARGIN_MS = 60_000;
/** Fallback session lifetime when the exchange answer carries no expiry. */
const DEFAULT_SESSION_MS = 30 * 60 * 1000;

interface Stored {
  githubToken?: string;
  copilotToken?: string;
  /** Epoch milliseconds. */
  expiresAt?: number;
  savedAt?: number;
}

export interface CopilotPlanOptions {
  fetchFn?: typeof fetch;
  now?: () => number;
  timeoutMs?: number;
  /** How long to wait between polls; tests make it instant. */
  sleep?: (ms: number) => Promise<void>;
}

interface DeviceCodeResponse {
  device_code?: string;
  user_code?: string;
  verification_uri?: string;
  verification_url?: string;
  expires_in?: number;
  interval?: number;
  error?: string;
  error_description?: string;
}

interface TokenResponse {
  access_token?: string;
  token?: string;
  expires_at?: number;
  refresh_in?: number;
  error?: string;
  error_description?: string;
}

export class CopilotPlan {
  private readonly file: string;
  private readonly fetchFn: typeof fetch;
  private readonly now: () => number;
  private readonly timeoutMs: number;
  private readonly sleep: (ms: number) => Promise<void>;
  private stored: Stored;
  private refreshing: Promise<string> | undefined;
  /** Bumped whenever the stored GitHub token is replaced or forgotten, so a slow exchange can tell its result is stale. */
  private generation = 0;

  constructor(file: string, options: CopilotPlanOptions = {}) {
    this.file = file;
    this.fetchFn = options.fetchFn ?? ((input, init) => globalThis.fetch(input, init));
    this.now = options.now ?? Date.now;
    this.timeoutMs = options.timeoutMs ?? FLOW_TIMEOUT_MS;
    this.sleep = options.sleep ?? ((ms) => new Promise((resolve) => setTimeout(resolve, ms)));
    this.stored = this.load();
  }

  private load(): Stored {
    try {
      const raw = JSON.parse(fs.readFileSync(this.file, 'utf8')) as Partial<Stored>;
      if (typeof raw.githubToken === 'string' && raw.githubToken) {
        return {
          githubToken: raw.githubToken,
          ...(typeof raw.copilotToken === 'string' && raw.copilotToken ? { copilotToken: raw.copilotToken } : {}),
          ...(typeof raw.expiresAt === 'number' ? { expiresAt: raw.expiresAt } : {}),
          ...(typeof raw.savedAt === 'number' ? { savedAt: raw.savedAt } : {}),
        };
      }
    } catch {
      // first use
    }
    return {};
  }

  private save(): void {
    fs.mkdirSync(path.dirname(this.file), { recursive: true });
    const temp = `${this.file}.${process.pid}.tmp`;
    fs.writeFileSync(temp, JSON.stringify(this.stored, null, 2), { mode: 0o600 });
    replaceFile(temp, this.file);
    restrictFileToOwner(this.file);
  }

  get connected(): boolean {
    return this.stored.githubToken !== undefined;
  }

  private async postForm(url: string, fields: Record<string, string>): Promise<Record<string, unknown>> {
    const response = await this.fetchFn(url, {
      method: 'POST',
      headers: { 'content-type': 'application/x-www-form-urlencoded', accept: 'application/json' },
      body: new URLSearchParams(fields),
    });
    const body = (await response.json().catch(() => ({}))) as Record<string, unknown>;
    return { ...body, __status: response.status };
  }

  /**
   * Starts the device flow: the user opens `url` and types `deviceCode`; `done`
   * resolves once the GitHub token is exchanged for a Copilot session token and saved.
   */
  async start(): Promise<{ url: string; deviceCode: string; done: Promise<void> }> {
    const device = (await this.postForm(DEVICE_CODE_URL, {
      client_id: CLIENT_ID,
      scope: SCOPES,
    })) as DeviceCodeResponse;
    if (!device.device_code || !device.user_code) {
      const reason = device.error_description ?? device.error ?? 'GitHub did not start the sign-in';
      throw new Error(`GitHub Copilot sign-in could not start: ${reason}`);
    }
    const url = device.verification_uri ?? device.verification_url ?? 'https://github.com/login/device';
    const deviceCode = device.user_code;
    const intervalMs = Math.max(1000, (device.interval ?? 5) * 1000);
    const lifetimeMs = Math.min(this.timeoutMs, (device.expires_in ?? this.timeoutMs / 1000) * 1000);
    const deadline = this.now() + lifetimeMs;

    const done = (async () => {
      let waitMs = intervalMs;
      for (;;) {
        if (this.now() > deadline) throw new Error('GitHub Copilot sign-in timed out. Start it again in the app\'s settings.');
        await this.sleep(waitMs);
        const token = (await this.postForm(ACCESS_TOKEN_URL, {
          client_id: CLIENT_ID,
          device_code: device.device_code!,
          grant_type: 'urn:ietf:params:oauth:grant-type:device_code',
        })) as TokenResponse;
        if (token.access_token) {
          this.stored = { githubToken: token.access_token, savedAt: this.now() };
          this.generation++;
          this.save();
          await this.exchange();
          return;
        }
        if (token.error === 'authorization_pending') continue;
        if (token.error === 'slow_down') {
          waitMs += 5000;
          continue;
        }
        if (token.error === 'expired_token') throw new Error('The GitHub device code expired before it was approved. Start the sign-in again.');
        if (token.error === 'access_denied') throw new Error('GitHub Copilot sign-in was denied.');
        const reason = token.error_description ?? token.error ?? 'the token request failed';
        throw new Error(`GitHub Copilot sign-in failed: ${reason}`);
      }
    })();
    done.catch(() => {});
    return { url, deviceCode, done };
  }

  /** Trades the GitHub token for a Copilot session token and stores it with its expiry. */
  private async exchange(): Promise<string> {
    const githubToken = this.stored.githubToken;
    const generation = this.generation;
    if (!githubToken) throw new Error('GitHub Copilot is not connected. Connect it in the app\'s settings.');
    const response = await this.fetchFn(COPILOT_TOKEN_URL, {
      headers: {
        authorization: `Bearer ${githubToken}`,
        accept: 'application/json',
        'editor-version': 'vscode/1.96.2',
        'editor-plugin-version': 'copilot-chat/0.26.7',
        'user-agent': 'GitHubCopilotChat/0.26.7',
        'x-github-api-version': '2025-04-01',
        'x-requested-with': 'GitHubCopilotChat',
      },
    });
    const token = (await response.json().catch(() => ({}))) as TokenResponse;
    // The GitHub token was replaced (or forgotten) while this exchange was in flight:
    // its result belongs to the old sign-in, so discard it instead of storing it.
    if (generation !== this.generation || this.stored.githubToken !== githubToken) {
      throw new Error('GitHub Copilot sign-in changed while the session token was being exchanged; try again.');
    }
    if (!response.ok || !token.token) {
      const reason = token.error_description ?? token.error ?? `HTTP ${response.status}`;
      throw new Error(
        `GitHub did not issue a Copilot token (${reason}). ` +
          'The account needs an active GitHub Copilot subscription (or a Copilot seat through its organisation).',
      );
    }
    const expiresAt =
      typeof token.expires_at === 'number'
        ? token.expires_at * 1000
        : typeof token.refresh_in === 'number'
          ? this.now() + token.refresh_in * 1000
          : this.now() + DEFAULT_SESSION_MS;
    this.stored = { ...this.stored, copilotToken: token.token, expiresAt, savedAt: this.now() };
    this.save();
    return token.token;
  }

  /** A Copilot session token valid now; re-exchanges (once, shared) when it is about to expire. */
  accessToken(): Promise<string> {
    if (!this.stored.githubToken) return Promise.reject(new Error('GitHub Copilot is not connected. Connect it in the app\'s settings.'));
    if (this.stored.copilotToken && this.stored.expiresAt !== undefined && this.stored.expiresAt - REFRESH_MARGIN_MS > this.now()) {
      return Promise.resolve(this.stored.copilotToken);
    }
    this.refreshing ??= this.exchange().finally(() => {
      this.refreshing = undefined;
    });
    return this.refreshing;
  }

  /** `fetch` for the Copilot SDK: signs each call with a fresh session token. */
  readonly authFetch: typeof fetch = async (input, init) => {
    const headers = new Headers(init?.headers);
    headers.set('authorization', `Bearer ${await this.accessToken()}`);
    return globalThis.fetch(input, { ...init, headers });
  };

  /** The models this account may use, asked with the signed fetch. */
  async listModels() {
    return discoverModels({
      npm: COPILOT_PLAN_NPM,
      baseURL: COPILOT_PLAN_API,
      apiKey: undefined,
      fetchFn: this.authFetch,
    });
  }

  /** Forgets both tokens. */
  disconnect(): void {
    this.stored = {};
    this.generation++;
    this.refreshing = undefined;
    this.save();
  }
}
