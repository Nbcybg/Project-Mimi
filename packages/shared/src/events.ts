import type { CardView } from './cards.ts';
import type { PermissionDecision, PermissionRequest } from './permissions.ts';
import type { AttachmentView } from './protocol.ts';
import type { SpeechStyle } from './speech.ts';
import type { TaskPlanView, TaskReceiptView, TaskStatus, TaskStepView, TaskView } from './tasks.ts';
import type { RiskLevel, ToolCall, ToolResult } from './tools.ts';

export type RunFinishReason =
  | 'stop'
  | 'max_rounds'
  | 'max_tokens'
  /** The trace-wide budget (tokens, rounds or time across all agents) ran out. */
  | 'trace_budget'
  /** The agent passed the turn to another agent, which now answers the user. */
  | 'handoff'
  | 'aborted'
  | 'error';

export interface UsageSnapshot {
  inputTokens: number;
  outputTokens: number;
  cachedTokens: number;
  costUsd: number;
  /** The model's price is unknown, so `costUsd` does not cover this call (it is not $0). */
  costUnknown?: boolean;
  /** A conditional provider price could not be read exactly; `costUsd` uses the base price. */
  costUncertain?: boolean;
}

/** One question of `ask_user`: a tab of its own, with answers to pick from. */
export interface UserQuestion {
  /** The tab's label. */
  header: string;
  question: string;
  options: Array<{ label: string; description?: string }>;
  multiSelect?: boolean;
}

export interface QuestionRequest {
  id: string;
  thread: string;
  agent: string;
  questions: UserQuestion[];
  createdAt: string;
  timeoutMs: number;
  /** The chat or Code session it belongs to, where the server says (`welcome`, `chat-history`). */
  chatId?: number;
  codeId?: number;
}

/** The answer to one question: the labels picked, and what the user typed instead or besides. */
export interface QuestionAnswer {
  picked: string[];
  other?: string;
}

/** Everything an agent run emits. The CLI renders these; clients receive the same stream. */
export type AgentEvent =
  | {
      type: 'run-start';
      traceId: string;
      agent: string;
      model: string;
      /** Id of the stored message that woke the agent, when the run stored one. */
      userMessageId?: number;
    }
  | { type: 'text-delta'; text: string }
  /** The model's thinking, as it comes; never stored or sent to a client that did not ask for it. */
  | { type: 'reasoning-delta'; text: string }
  /** The model began writing a tool call: its name only (the arguments may be big or secret, so they are not streamed). */
  | { type: 'tool-input-start'; id: string; name: string }
  | { type: 'tool-call'; call: ToolCall; risk: RiskLevel | null }
  | { type: 'permission-request'; request: PermissionRequest }
  /** The agent waits for the user to answer its questions (`ask_user`); answered with `question-response`. */
  | { type: 'question-request'; request: QuestionRequest }
  | { type: 'permission-decision'; requestId: string; decision: PermissionDecision }
  | { type: 'tool-result'; result: ToolResult }
  /** A file the agent sent to the user (made or picked by a tool), shown under its message. */
  | { type: 'attachment'; attachment: AttachmentView }
  /** A component the agent shows under its message (a product comparison); stored with that message. */
  | { type: 'card'; card: CardView }
  | { type: 'usage'; round: number; usage: UsageSnapshot }
  /**
   * The model was changed because the first one hit a limit or failed. `resetAt` is an epoch
   * in milliseconds when the old model may be tried again, when the provider says.
   */
  | { type: 'model-switch'; from: string; to: string; reason: string; code: string; resetAt?: number }
  /** Something a sub-agent did while working on agent-to-agent message `messageId`. */
  | { type: 'agent-activity'; agent: string; messageId: number; event: AgentEvent }
  /**
   * A peer objected to work it was given. The board pauses the work and only the user may
   * decide; the helper may suggest, but may not cancel the task or send anything itself.
   */
  | { type: 'team-objection'; taskId: number; by: string; to: string; reason: string; evidence?: string }
  /** A task started, changed or finished; the chat renders these as a task card. */
  | { type: 'task-start'; task: TaskView }
  | { type: 'task-update'; task: TaskView }
  | { type: 'task-step'; taskId: string; step: TaskStepView }
  | { type: 'task-plan'; taskId: string; plan: TaskPlanView }
  | { type: 'task-receipt'; taskId: string; receipt: TaskReceiptView; undo?: boolean }
  | { type: 'task-finish'; taskId: string; status: TaskStatus; receipt?: TaskReceiptView }
  | {
      type: 'run-finish';
      traceId: string;
      reason: RunFinishReason;
      rounds: number;
      usage: UsageSnapshot;
      /** Size of the conversation in the model's context after this run (last prompt + reply). */
      contextTokens: number;
      /** The text of the agent's final answer, without its voice direction line. */
      text: string;
      /** How the final answer should sound when it is read aloud. */
      speech?: SpeechStyle;
      /** Set when reason is `handoff`. */
      handoff?: { messageId: number; to: string };
      error?: string;
      /** Stable code for `error`, e.g. E-RATE-429. */
      errorCode?: string;
    };
