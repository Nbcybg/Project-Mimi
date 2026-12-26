import { randomUUID } from 'node:crypto';
import { REASONING_EFFORTS, type AgentEvent, type ReasoningEffort } from '@mimi/shared';
import type { AgentDefinition } from '../agents/loader.ts';
import type { MessagesRepo } from '../db/messages-repo.ts';
import type { RunInput } from '../loop/agent-loop.ts';
import { classifyError } from '../errors.ts';
import { TraceBudget } from '../mesh/budget.ts';
import { buildCodeSessionAgent, type CodeOutputStyle, withoutExtensions } from './code-session-agent.ts';
import { slashCommand, slashInstructions } from './engine.ts';
import type { CodeSession, CodeSessionStore } from './code-session-store.ts';

const isReasoningEffort = (value: string): value is ReasoningEffort => (REASONING_EFFORTS as readonly string[]).includes(value);

type RunFinish = Extract<AgentEvent, { type: 'run-finish' }>;

export interface CodeTurnDeps {
  sessions: CodeSessionStore;
  messages: MessagesRepo;
  /** Runs the agent loop (the same one every chat uses). */
  run: (input: RunInput) => AsyncGenerator<AgentEvent, RunFinish | undefined>;
  /** Summarises an old thread before it outgrows the model's window; a failure is not the turn's. */
  compact: (thread: string, agent: AgentDefinition) => Promise<void>;
  budgetFor: (traceId: string) => TraceBudget;
  endTrace: (traceId: string) => void;
  hasTool: (name: string) => boolean;
  /** The MCP servers, custom tools, plugins and skills a coding session may use now. */
  extensions?: () => { extensions: string[]; skills: string[] };
}

export type CodeTurnItem =
  /** The user's message is stored (the session now has it). */
  | { type: 'user-message'; id: number; text: string; createdAt: string; clientId?: string }
  | { type: 'event'; agent: string; event: AgentEvent };

/** A title for a session that has none yet: the first line of what was asked. */
export const titleFrom = (text: string): string => {
  const line = text.trim().split(/\r?\n/)[0]!.replace(/\s+/g, ' ');
  const cut = [...line].slice(0, 60).join('');
  return cut.length < line.length ? `${cut}…` : cut;
};

/**
 * One turn of a Code session: the user's message goes to the session's hidden agent and the loop answers,
 * streaming what it does. Like a chat turn, minus chats, groups and handoffs: a session has one agent that
 * talks to nobody else. The mode of the session is enforced by the permission gate, not here.
 */
export async function* runCodeTurn(
  deps: CodeTurnDeps,
  input: { session: CodeSession; text: string; clientId?: string; style?: CodeOutputStyle; off?: readonly string[]; userWords?: string; canAsk?: boolean; signal?: AbortSignal; readOnly?: boolean; tokenCap?: number },
): AsyncGenerator<CodeTurnItem> {
  const { session } = input;
  const text = input.text.trim();
  const base = buildCodeSessionAgent(session, deps.hasTool, input.style, input.readOnly);
  // A review only reads the project: no extensions there.
  const agent = withoutExtensions({ ...base, ...(input.readOnly ? {} : deps.extensions?.()) }, input.off ?? []);
  if (!session.title) deps.sessions.update(session.id, { title: titleFrom(text) });
  // Sending is reading: only what comes after is new.
  deps.sessions.markRead(session.id);
  try {
    await deps.compact(session.thread, agent);
  } catch {
    // A failed summary is retried next turn; the turn itself goes on.
  }
  // "/name args" naming a skill the session has: the run is told to use it first, as in a chat.
  const slash = slashCommand(text, (agent.skills ?? []).map((name) => ({ name })));
  const traceId = randomUUID();
  // Keep a failure in the log, as a chat does: after a restart the person still sees why no answer came.
  const keepFailure = (code: string | undefined, why: string) => {
    const failure = `ผิดพลาด [${code ?? 'E-INTERNAL'}]: ${why}`;
    deps.messages.append({ thread: session.thread, traceId, agent: agent.name, role: 'assistant', content: failure, text: failure });
  };
  let pending = true;
  try {
    const run = deps.run({ agent, ...(slash ? { instructions: slashInstructions(slash) } : {}), userText: text, thread: session.thread, traceId, budget: input.tokenCap === undefined ? deps.budgetFor(traceId) : new TraceBudget({ maxTokens: Math.max(1, input.tokenCap), maxRounds: 500, maxMs: 6 * 3600_000 }), ...(isReasoningEffort(session.effort) ? { reasoning: session.effort } : {}), ...(input.signal ? { signal: input.signal } : {}), ...(input.userWords === undefined ? {} : { userWords: input.userWords }), ...(input.canAsk ? { canAsk: true } : {}) });
    let step = await run.next();
    while (!step.done) {
      const event = step.value;
      if (pending && event.type === 'run-start' && event.userMessageId !== undefined) {
        pending = false;
        yield { type: 'user-message', id: event.userMessageId, text, createdAt: new Date().toISOString(), ...(input.clientId ? { clientId: input.clientId } : {}) };
      }
      yield { type: 'event', agent: agent.name, event };
      step = await run.next();
    }
    const finish = step.value;
    if (finish && (finish.reason === 'error' || finish.reason === 'trace_budget')) {
      // The turn died before anything of the agent's own was stored.
      keepFailure(finish.errorCode, finish.error ?? finish.reason);
    }
  } catch (error) {
    // Words that never reached the log stay with the sender; a question that did gets its answer: what went wrong.
    if (!pending && !input.signal?.aborted) {
      const classified = classifyError(error);
      keepFailure(classified.code, classified.message);
    }
    throw error;
  } finally {
    deps.endTrace(traceId);
    deps.sessions.touch(session.id);
  }
}
