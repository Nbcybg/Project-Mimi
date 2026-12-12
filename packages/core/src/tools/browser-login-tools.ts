import { randomUUID } from 'node:crypto';
import { browserRequestLoginTool, type BrowserLoginRequestInput } from '@mimi/pc-agent';
import type { PcLoginOutcome, PcLoginView } from '@mimi/shared';
import { z } from 'zod';
import { defineTool, type ToolContext } from './registry.ts';
import { PC_OFFLINE, type PcLink } from './executor.ts';

/**
 * `browser_request_login` (WP5 5e): the agent asks the user to sign in themselves. The PC agent opens
 * the page in a visible window of the calling agent's own browser profile, the app shows a card with
 * "finished" / "cancel" (on the web/Android only a note that this has to be done at the PC), and the
 * user types their password in that window — never in the chat, never through a tool. While they do,
 * every other browser tool on that profile answers that the user is signing in (a screenshot would show
 * the password), and the only thing this tool ever returns is whether they finished, cancelled, or the
 * wait timed out: no page content, no snapshot, nothing typed.
 */

/** How long the window stays up for the user before the wait gives up on its own (tests shrink it with MIMI_LOGIN_TIMEOUT_MS). */
export const DEFAULT_LOGIN_TIMEOUT_MS = 5 * 60_000;
const MAX_LOGIN_TIMEOUT_MS = 10 * 60_000;

export function loginTimeoutMs(env: NodeJS.ProcessEnv = process.env): number {
  const parsed = Number(env.MIMI_LOGIN_TIMEOUT_MS);
  const value = Number.isFinite(parsed) && parsed > 0 ? Math.floor(parsed) : DEFAULT_LOGIN_TIMEOUT_MS;
  return Math.min(Math.max(value, 1_000), MAX_LOGIN_TIMEOUT_MS);
}

/** Slack over the PC's own wait, so the card only goes away after the PC agent has certainly given up. */
const LOGIN_GRACE_MS = 15_000;

/** What the core server wires in once it exists (a core without it cannot show the card). */
export interface BrowserLoginRelay {
  pc: PcLink;
  /** The core runs on the user's machine and may run PC tools in-process (no PC agent socket needed). */
  localPcTools: boolean;
  /** How this PC shows up in Mimi, read when a wait starts. */
  pcName(): string | undefined;
  /** The chat and session the asking agent was working in, when the core can tell. */
  sessionOf(thread: string): { chatId: number; sessionId: number } | undefined;
  /** The agent's raw name as the card shows it (the core knows the display name). */
  agentName(agent: string): string;
  /** The core tells every client a sign-in is waiting: the card goes up. */
  announce(view: PcLoginView): void;
  /** The wait ended (done, cancel, timeout, gone): the card goes away on every device. */
  ended(id: string, outcome: PcLoginOutcome): void;
}

interface PendingLogin {
  view: PcLoginView;
  /** The call's context, reused for the answer call the card sends. */
  context: ToolContext;
}

const pending = new Map<string, PendingLogin>();
let relay: BrowserLoginRelay | undefined;

/** The server (startServer) wires itself in; without it the tool says so instead of pretending. */
export function wireBrowserLogin(next: BrowserLoginRelay | undefined): void {
  relay = next;
}

/** The sign-in windows still waiting for the user, oldest first (the welcome frame replays them). */
export function pendingBrowserLogins(): PcLoginView[] {
  return [...pending.values()].map((entry) => entry.view);
}

/** Runs the PC agent's side of the sign-in: down the socket, or in this process when the core is the PC. */
function runExecutor(input: BrowserLoginRequestInput, context: ToolContext): Promise<string> {
  if (relay?.pc.online) return relay.pc.execute('browser_request_login', input, context);
  if (relay?.localPcTools) return browserRequestLoginTool.execute(input, context, {});
  return Promise.reject(new Error(PC_OFFLINE));
}

/**
 * The card's answer reached the core: tell the PC, which ends the wait it is holding. The tool call
 * itself comes back on its own; this only returns whether there was a wait to end at all.
 */
export function resolveBrowserLogin(id: string, outcome: 'done' | 'cancel'): boolean {
  const entry = pending.get(id);
  if (!entry || !relay) return false;
  void runExecutor({ action: 'answer', login_id: id, outcome }, entry.context).catch(() => {});
  return true;
}

/** The agent-facing tool. The schema agents see is just {url, reason}; the two-phase driving stays here. */
export function createBrowserLoginTool() {
  return defineTool({
    name: 'browser_request_login',
    description:
      'Open a sign-in page in a visible browser window on the user\'s PC (this agent\'s own profile) and ask the user to log in themselves. They type their password in that window — never in the chat, never through you; there is no field to fill for them. The tool waits and answers only "the user has signed in" / "the user cancelled" / "nobody finished in time": no page content, no snapshot, nothing typed. While they sign in, every other browser tool on this profile answers that the profile is locked. After a finished answer continue with browser_open / browser_snapshot as usual — the sign-in is kept in the profile. Use this for pages that need a login, before reading them any other way.',
    risk: 'network',
    target: 'core',
    inputSchema: z.object({
      url: z.string().min(1).describe('Address of the sign-in page, e.g. https://example.com/login'),
      reason: z.string().min(1).max(300).describe('Shown on the card: why this sign-in is needed'),
    }),
    summarize: (input) => `Ask the user to sign in at ${input.url}`,
    async execute(input, context) {
      const link = relay;
      if (!link || (!link.pc.online && !link.localPcTools)) throw new Error(PC_OFFLINE);

      const id = randomUUID();
      const timeoutMs = loginTimeoutMs();
      const askedAt = Date.now();
      const session = context.thread ? link.sessionOf(context.thread) : undefined;
      const pcName = link.pcName();
      const view: PcLoginView = {
        id,
        url: input.url,
        reason: input.reason.slice(0, 300),
        agent: link.agentName(context.agent),
        ...(session ? { chatId: session.chatId, sessionId: session.sessionId } : {}),
        ...(pcName ? { pcName } : {}),
        askedAt: new Date(askedAt).toISOString(),
        expiresAt: new Date(askedAt + timeoutMs).toISOString(),
      };

      let settled = false;
      let timer: NodeJS.Timeout | undefined;
      const close = (outcome: PcLoginOutcome) => {
        if (settled) return;
        settled = true;
        if (timer) clearTimeout(timer);
        pending.delete(id);
        link.ended(id, outcome);
      };
      // The PC answers on its own (finished, cancelled, its own timer); this is only the backstop for
      // a PC that never comes back, so the agent and the card are not left hanging.
      const backstop = new Promise<'timeout'>((resolve) => {
        timer = setTimeout(() => resolve('timeout'), timeoutMs + LOGIN_GRACE_MS);
        timer.unref?.();
      });
      const entry: PendingLogin = { view, context };
      pending.set(id, entry);

      // The turn's stop button also takes the window's wait down: it must not outlive the turn that asked.
      const onAbort = () => {
        if (!settled) void runExecutor({ action: 'answer', login_id: id, outcome: 'cancel' }, context).catch(() => {});
      };
      context.signal?.addEventListener('abort', onAbort, { once: true });

      link.announce(view);
      const backend = runExecutor(
        { action: 'open', url: input.url, reason: input.reason, login_id: id, timeout_ms: timeoutMs },
        context,
      );
      // The backstop may answer first; a late failure after that is nobody's news.
      backend.catch(() => {});
      try {
        const answer = await Promise.race([backend, backstop]);
        if (answer !== 'done' && answer !== 'cancel' && answer !== 'timeout') {
          throw new Error(`The PC agent answered "${String(answer).slice(0, 80)}" to the sign-in request, which this core does not understand. Update Mimi on that computer.`);
        }
        close(answer);
        return (
          answer === 'done'
            ? `The user has signed in at ${input.url}. The browser profile is unlocked again, and the sign-in is kept in it: continue with browser_open or browser_snapshot as usual. Nothing of what the user typed was read.`
            : answer === 'cancel'
              ? `The user cancelled signing in at ${input.url}. The browser profile is unlocked again. Ask them how to proceed instead of trying another way on your own.`
              : `Nobody finished signing in at ${input.url} within ${Math.max(1, Math.round(timeoutMs / 60_000))} minutes, so the wait was given up. The browser profile is unlocked again; ask the user to be at the PC, then try again.`
        );
      } catch (error) {
        // 'cancelled' is the turn being stopped: the card says cancelled, not gone.
        close((error as Error).message === 'cancelled' ? 'cancel' : 'gone');
        throw error;
      } finally {
        context.signal?.removeEventListener('abort', onAbort);
      }
    },
  });
}
