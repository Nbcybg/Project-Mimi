import '@mimi/shared'; // no current-folder lookup of programs on Windows (geckodriver, reg.exe)
import { spawn, type ChildProcess } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

/** The W3C element key Firefox/geckodriver returns from ExecuteScript. */
export const ELEMENT_KEY = 'element-6066-11e4-a52e-4f735466cecf';
export const DEFAULT_PORT = 4444;

export class GeckoError extends Error {
  readonly geckoCode: string | undefined;

  constructor(message: string, geckoCode?: string) {
    super(message);
    this.geckoCode = geckoCode;
  }
}

type FetchFn = typeof fetch;

/** A small W3C WebDriver client: only the commands the agent's Firefox browser needs. */
export class GeckoDriver {
  readonly baseUrl: string;
  readonly sessionId: string;
  private readonly fetchFn: FetchFn;

  constructor(baseUrl: string, sessionId: string, fetchFn: FetchFn = fetch) {
    this.baseUrl = baseUrl;
    this.sessionId = sessionId;
    this.fetchFn = fetchFn;
  }

  private target(pathname: string): string {
    return `${this.baseUrl}/session/${encodeURIComponent(this.sessionId)}${pathname}`;
  }

  async request(method: string, pathname: string, body?: unknown): Promise<any> {
    let response: Response;
    try {
      response = await this.fetchFn(this.target(pathname), {
        method,
        headers: body === undefined ? undefined : { 'content-type': 'application/json' },
        body: body === undefined ? undefined : JSON.stringify(body),
      });
    } catch (error) {
      throw new GeckoError(`Cannot reach geckodriver at ${this.baseUrl}: ${(error as Error).message}`);
    }
    const payload = (await response.json().catch(() => ({}))) as { value?: { error?: string; message?: string } };
    if (!response.ok || payload?.value?.error) throw new GeckoError(payload?.value?.message ?? `geckodriver ${method} ${pathname}: HTTP ${response.status}`, payload?.value?.error);
    return payload.value;
  }

  url(): Promise<string> {
    return this.request('GET', '/url');
  }
  title(): Promise<string> {
    return this.request('GET', '/title');
  }
  navigate(url: string): Promise<unknown> {
    return this.request('POST', '/url', { url });
  }
  back(): Promise<unknown> {
    return this.request('POST', '/back', {});
  }
  forward(): Promise<unknown> {
    return this.request('POST', '/forward', {});
  }
  refresh(): Promise<unknown> {
    return this.request('POST', '/refresh', {});
  }
  execute(script: string, args: unknown[] = []): Promise<any> {
    return this.request('POST', '/execute/sync', { script, args });
  }
  screenshot(): Promise<string> {
    return this.request('GET', '/screenshot');
  }
  windowHandles(): Promise<string[]> {
    return this.request('GET', '/window/handles');
  }
  switchWindow(handle: string): Promise<unknown> {
    return this.request('POST', '/window', { handle });
  }
  closeWindow(): Promise<unknown> {
    return this.request('DELETE', '/window');
  }
  windowHandle(): Promise<string> {
    return this.request('GET', '/window');
  }
  actions(actions: unknown): Promise<unknown> {
    return this.request('POST', '/actions', { actions });
  }
  elementValue(element: Record<string, string>, text: string): Promise<unknown> {
    const id = element[ELEMENT_KEY];
    if (!id) throw new GeckoError('The element has no WebDriver reference.');
    return this.request('POST', `/element/${encodeURIComponent(id)}/value`, { text });
  }
  deleteSession(): Promise<unknown> {
    return this.request('DELETE', '');
  }
}

export interface GeckoSessionFile {
  baseUrl: string;
  sessionId: string;
  port: number;
  pid: number;
}

export function sessionFileOf(profileDir: string): string {
  return path.join(profileDir, 'geckodriver-session.json');
}

/** Reattach to a session geckodriver created earlier in this process's profile. */
export async function attachGecko(profileDir: string, fetchFn: FetchFn = fetch): Promise<GeckoDriver> {
  const file = sessionFileOf(profileDir);
  let saved: GeckoSessionFile;
  try {
    saved = JSON.parse(fs.readFileSync(file, 'utf8')) as GeckoSessionFile;
  } catch {
    throw new GeckoError('There is no Firefox session to attach to.');
  }
  const driver = new GeckoDriver(saved.baseUrl, saved.sessionId, fetchFn);
  await driver.url(); // a dead session throws here
  return driver;
}

const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

/** Starts geckodriver, lets it create a Firefox session with this agent profile, and saves the address. */
export async function launchGecko(profileDir: string, env: NodeJS.ProcessEnv = process.env, fetchFn: FetchFn = fetch): Promise<{ driver: GeckoDriver; stop: () => Promise<void> }> {
  const executable = env.MIMI_GECKODRIVER_PATH || 'geckodriver';
  const port = Number(env.MIMI_GECKODRIVER_PORT) > 0 ? Number(env.MIMI_GECKODRIVER_PORT) : DEFAULT_PORT;
  const baseUrl = `http://127.0.0.1:${port}`;
  fs.mkdirSync(profileDir, { recursive: true });
  const child: ChildProcess = spawn(executable, ['--port', String(port), '--log', 'warn'], { stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true, env });
  child.stderr?.on('data', () => {}); // geckodriver's log is not part of the protocol
  const died = new Promise<never>((_, reject) => child.once('error', () => reject(new GeckoError(`Cannot start geckodriver at "${executable}". Install it or set MIMI_GECKODRIVER_PATH.`))));
  let ready = false;
  for (let attempt = 0; attempt < 80; attempt++) {
    const status = await Promise.race([
      fetchFn(`${baseUrl}/status`).then((response) => response.ok).catch(() => false),
      died,
    ]);
    if (status) {
      ready = true;
      break;
    }
    await wait(250);
  }
  if (!ready) {
    child.kill();
    throw new GeckoError('geckodriver did not start in time.');
  }
  let sessionId: string;
  try {
    const created = await fetchFn(`${baseUrl}/session`, {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({
        capabilities: {
          alwaysMatch: {
            browserName: 'firefox',
            'moz:firefoxOptions': { args: ['-profile', profileDir, '-no-remote'] },
          },
        },
      }),
    });
    const payload = await created.json() as { value?: { sessionId?: string; error?: string; message?: string } };
    if (!created.ok || !payload.value?.sessionId) throw new GeckoError(payload.value?.message ?? 'Firefox did not start.');
    sessionId = payload.value.sessionId;
  } catch (error) {
    child.kill();
    throw error;
  }
  fs.writeFileSync(sessionFileOf(profileDir), `${JSON.stringify({ baseUrl, sessionId, port, pid: child.pid ?? 0 } satisfies GeckoSessionFile)}\n`);
  return {
    driver: new GeckoDriver(baseUrl, sessionId, fetchFn),
    stop: async () => {
      try {
        await new GeckoDriver(baseUrl, sessionId, fetchFn).deleteSession();
      } catch {
        // The session may already be gone; the process still has to go.
      }
      child.kill();
      fs.rmSync(sessionFileOf(profileDir), { force: true });
    },
  };
}
