import { randomUUID } from 'node:crypto';
import type { QuestionAnswer, QuestionRequest, UserQuestion } from '@mimi/shared';
import { z } from 'zod';
import { defineTool, type ToolDefinition } from '../tools/registry.ts';

/** How long a question waits before the agent is told to go on without an answer. */
export const QUESTION_TIMEOUT_MS = 30 * 60_000;
const MAX_OTHER = 2000;

export type QuestionOutcome = { answers: QuestionAnswer[] } | { answers: null; reason: 'dismissed' | 'timeout' | 'stopped' };

/**
 * The questions agents have put to the user and are waiting on. Like permission requests they are held in
 * memory only: the turn that asked is paused inside its tool call, and a restart ends both.
 */
export class UserQuestions {
  private readonly waiting = new Map<string, { request: QuestionRequest; settle: (outcome: QuestionOutcome) => void }>();
  /** Told when a question is answered, closed or given up, so every client takes its card away. */
  onResolved?: (request: QuestionRequest) => void;
  private readonly timeoutMs: number;

  constructor(timeoutMs = QUESTION_TIMEOUT_MS) {
    this.timeoutMs = timeoutMs;
  }

  /** Opens a question; `announce` shows it once it can be answered. Resolves with the answer or why there is none. */
  ask(input: { thread: string; agent: string; questions: UserQuestion[] }, announce: (request: QuestionRequest) => void, signal?: AbortSignal): Promise<QuestionOutcome> {
    if (signal?.aborted) return Promise.resolve({ answers: null, reason: 'stopped' });
    const request: QuestionRequest = { id: randomUUID(), ...input, createdAt: new Date().toISOString(), timeoutMs: this.timeoutMs };
    return new Promise((resolve) => {
      const settle = (outcome: QuestionOutcome) => {
        if (!this.waiting.delete(request.id)) return;
        clearTimeout(timer);
        signal?.removeEventListener('abort', onAbort);
        this.onResolved?.(request);
        resolve(outcome);
      };
      const onAbort = () => settle({ answers: null, reason: 'stopped' });
      const timer = setTimeout(() => settle({ answers: null, reason: 'timeout' }), this.timeoutMs);
      timer.unref?.();
      this.waiting.set(request.id, { request, settle });
      signal?.addEventListener('abort', onAbort, { once: true });
      announce(request);
    });
  }

  /**
   * A client's answer, one entry per question; null closes the card without answering. Only offered options
   * are kept (and one of them where only one may be picked). Returns false when nothing waits under that id.
   */
  respond(requestId: string, answers: unknown): boolean {
    const entry = this.waiting.get(requestId);
    if (!entry) return false;
    if (!Array.isArray(answers)) {
      entry.settle({ answers: null, reason: 'dismissed' });
      return true;
    }
    entry.settle({
      answers: entry.request.questions.map((question, at) => {
        const given = (answers[at] ?? {}) as { picked?: unknown; other?: unknown };
        const offered = new Set(question.options.map((option) => option.label));
        const picked = Array.isArray(given.picked) ? [...new Set(given.picked.filter((label): label is string => typeof label === 'string' && offered.has(label)))] : [];
        const other = typeof given.other === 'string' ? given.other.trim().slice(0, MAX_OTHER) : '';
        return { picked: question.multiSelect ? picked : picked.slice(0, 1), ...(other ? { other } : {}) };
      }),
    });
    return true;
  }

  pending(): QuestionRequest[] {
    return [...this.waiting.values()].map((entry) => entry.request);
  }
}

const NO_ANSWER = {
  dismissed: 'The user closed the questions without answering. Do not ask them again now: go on with your best judgement, or stop and say what you need.',
  timeout: 'The user did not answer in time. Go on with your best judgement and say what you assumed, or stop and say what you need.',
  stopped: 'The turn was stopped before the user answered.',
} as const;

/** What the model reads back: each question with what the user picked or wrote. */
export function describeAnswers(questions: UserQuestion[], answers: QuestionAnswer[]): string {
  const lines = questions.map((question, at) => {
    const answer = answers[at];
    const parts = [...(answer?.picked ?? []), ...(answer?.other ? [`(typed) ${answer.other}`] : [])];
    return `${at + 1}. ${question.question}\n   -> ${parts.length > 0 ? parts.join('; ') : '(left unanswered)'}`;
  });
  return `The user answered:\n${lines.join('\n')}`;
}

const InputSchema = z.object({
  questions: z
    .array(
      z.object({
        header: z.string().min(1).max(24).describe('A very short label for the tab of this question'),
        question: z.string().min(1).max(500),
        options: z
          .array(z.object({ label: z.string().min(1).max(120), description: z.string().max(300).optional() }))
          .min(2)
          .max(6)
          .describe('The answers to pick from; put the one you recommend first. The user can always type their own instead.'),
        multiSelect: z.boolean().optional().describe('True when more than one option may be picked'),
      }),
    )
    .min(1)
    .max(4),
});

/**
 * `ask_user`: puts up to four questions with answers to pick from in front of the user, one tab each, and waits.
 * It is offered only to a run the user started from a client that can show the card.
 */
export function createAskUserTool(questions: UserQuestions): ToolDefinition<any> {
  return defineTool({
    name: 'ask_user',
    description:
      'Ask the user to decide something and wait for the answer. Use it when the next step depends on a choice that is theirs and that you cannot settle from the conversation or the files. ' +
      'Send all the questions you have at once (up to 4), each with 2 to 6 answers to pick from; do not add an "other" option, the user can always type their own. ' +
      'Do not use it for permission to run a tool, nor for something you can find out yourself.',
    risk: 'read',
    target: 'core',
    inputSchema: InputSchema,
    summarize: (input) => input.questions.map((entry) => entry.question).join(' · ').slice(0, 200),
    async execute(input, context) {
      const emit = context.emit;
      if (!emit) throw new Error('Nobody can answer a question here.');
      const outcome = await questions.ask(
        { thread: context.thread, agent: context.agent, questions: input.questions },
        (request) => emit({ type: 'question-request', request }),
        context.signal,
      );
      return outcome.answers === null ? NO_ANSWER[outcome.reason] : describeAnswers(input.questions, outcome.answers);
    },
  });
}
