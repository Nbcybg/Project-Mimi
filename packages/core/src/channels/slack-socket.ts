import type { Incoming } from './bridge.ts';

/**
 * Slack's Socket Mode: the app opens a WebSocket with its app-level token, so no public
 * address is needed. Only direct messages of people are passed on. One connection per
 * app token; each event is acknowledged and handled once.
 */

export const SLACK_API = 'https://slack.com/api';
const MAX_MESSAGE = 3900;

export interface SlackDeps {
  secret(name: string): string | undefined;
  receive(message: Incoming): void;
  /** What is wrong with a secret or its connection; undefined when it works again. */
  status(secret: string, error: string | undefined): void;
  fetchFn?: typeof fetch;
  apiBase?: string;
  retryMs?: number;
}

/** Slack reads `<…>` as mentions and links: written as text, they stay text. */
export const slackText = (text: string): string => text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');

async function call(deps: Pick<SlackDeps, 'fetchFn' | 'apiBase'>, method: string, token: string, body?: unknown): Promise<Record<string, unknown>> {
  const response = await (deps.fetchFn ?? fetch)(`${deps.apiBase ?? SLACK_API}/${method}`, {
    method: 'POST',
    headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json; charset=utf-8' },
    body: JSON.stringify(body ?? {}),
    signal: AbortSignal.timeout(30_000),
  });
  const answer = (await response.json().catch(() => ({}))) as Record<string, unknown>;
  if (!response.ok || answer.ok !== true) throw new Error(`Slack ${method}: ${String(answer.error ?? `HTTP ${response.status}`)}`);
  return answer;
}

export async function sendSlack(deps: Pick<SlackDeps, 'fetchFn' | 'apiBase'>, token: string, channel: string, text: string): Promise<void> {
  let rest = text;
  do {
    let at = rest.length;
    if (at > MAX_MESSAGE) {
      const line = rest.lastIndexOf('\n', MAX_MESSAGE);
      at = line > MAX_MESSAGE / 2 ? line : MAX_MESSAGE;
    }
    await call(deps, 'chat.postMessage', token, { channel, text: slackText(rest.slice(0, at)), unfurl_links: false });
    rest = rest.slice(at).replace(/^\n/, '');
  } while (rest);
}

interface Wanted {
  appSecret: string;
  tokenSecrets: string[];
}

export class SlackHub {
  private readonly deps: SlackDeps;
  private readonly loops = new Map<string, { controller: AbortController; done: Promise<void>; wanted: Wanted }>();
  private readonly seen = new Set<string>();

  constructor(deps: SlackDeps) {
    this.deps = deps;
  }

  /** Opens connections for the app tokens that are wanted now and closes the others. */
  sync(links: Array<{ tokenSecret: string; appSecret?: string }>): void {
    const wanted = new Map<string, Wanted>();
    for (const link of links) {
      if (!link.appSecret) continue;
      const entry = wanted.get(link.appSecret) ?? { appSecret: link.appSecret, tokenSecrets: [] };
      if (!entry.tokenSecrets.includes(link.tokenSecret)) entry.tokenSecrets.push(link.tokenSecret);
      wanted.set(link.appSecret, entry);
    }
    for (const [secret, loop] of this.loops) {
      const next = wanted.get(secret);
      if (!next) {
        loop.controller.abort();
        this.loops.delete(secret);
      } else loop.wanted.tokenSecrets = next.tokenSecrets;
    }
    for (const [secret, entry] of wanted) {
      if (this.loops.has(secret)) continue;
      const controller = new AbortController();
      this.loops.set(secret, { controller, wanted: entry, done: this.run(entry, controller.signal) });
    }
  }

  active(): string[] {
    return [...this.loops.keys()];
  }

  async close(): Promise<void> {
    const loops = [...this.loops.values()];
    this.loops.clear();
    for (const loop of loops) loop.controller.abort();
    await Promise.all(loops.map((loop) => loop.done));
  }

  private async run(wanted: Wanted, signal: AbortSignal): Promise<void> {
    const retryMs = this.deps.retryMs ?? 30_000;
    const pause = (ms: number) =>
      new Promise<void>((resolve) => {
        if (signal.aborted) return resolve();
        const done = () => {
          clearTimeout(timer);
          signal.removeEventListener('abort', done);
          resolve();
        };
        const timer = setTimeout(done, ms);
        signal.addEventListener('abort', done, { once: true });
      });
    while (!signal.aborted) {
      try {
        const token = this.deps.secret(wanted.appSecret);
        if (!token) throw new Error(`there is no secret "${wanted.appSecret}"`);
        const opened = await call(this.deps, 'apps.connections.open', token);
        if (signal.aborted) break;
        const asked = await this.listen(String(opened.url), wanted, signal);
        // Slack asks for a new connection now and then: that one is opened at once.
        if (!asked) await pause(retryMs);
      } catch (error) {
        if (signal.aborted) break;
        this.deps.status(wanted.appSecret, (error as Error).message);
        await pause(retryMs);
      }
    }
  }

  /** Until the connection ends. True when Slack asked for the reconnect. */
  private listen(url: string, wanted: Wanted, signal: AbortSignal): Promise<boolean> {
    return new Promise<boolean>((resolve) => {
      const socket = new WebSocket(url);
      let asked = false;
      const stop = () => socket.close();
      signal.addEventListener('abort', stop, { once: true });
      const finish = () => {
        signal.removeEventListener('abort', stop);
        resolve(asked);
      };
      socket.addEventListener('close', finish);
      socket.addEventListener('error', () => {
        this.deps.status(wanted.appSecret, 'the Slack connection failed');
      });
      socket.addEventListener('message', (event) => {
        let frame: { type?: string; envelope_id?: string; payload?: { event_id?: string; event?: Record<string, unknown> } };
        try {
          frame = JSON.parse(String(event.data)) as typeof frame;
        } catch {
          return;
        }
        if (frame.type === 'hello') this.deps.status(wanted.appSecret, undefined);
        if (frame.type === 'disconnect') {
          asked = true;
          socket.close();
          return;
        }
        if (frame.envelope_id) socket.send(JSON.stringify({ envelope_id: frame.envelope_id }));
        const message = frame.payload?.event;
        if (frame.type !== 'events_api' || !message || message.type !== 'message') return;
        // Edits, joins and what bots (this one included) write are not a person talking.
        if (message.bot_id !== undefined || (message.subtype !== undefined && message.subtype !== 'file_share')) return;
        const id = frame.payload?.event_id ?? `${String(message.channel)}:${String(message.ts)}`;
        if (this.seen.has(id)) return;
        this.seen.add(id);
        if (this.seen.size > 2000) this.seen.delete(this.seen.values().next().value!);
        for (const tokenSecret of wanted.tokenSecrets) {
          this.deps.receive({
            kind: 'slack',
            tokenSecret,
            externalChat: String(message.channel ?? ''),
            externalUser: String(message.user ?? ''),
            direct: message.channel_type === 'im',
            text: String(message.text ?? '').replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&amp;/g, '&'),
            hasFile: Array.isArray(message.files) && message.files.length > 0,
            userLabel: String(message.user ?? ''),
            sentAt: new Date(Number(message.ts ?? 0) * 1000),
          });
        }
      });
    });
  }
}
