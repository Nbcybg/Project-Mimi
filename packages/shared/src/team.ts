/**
 * The team work board (plan 2026-12-01, item 1). A task is a persistent node in a tree:
 * the agent that owns a piece of work delegates a child to a peer, and the result (or an
 * objection) comes back to that owner. The user decides at the objection / confirmation
 * points; helpers never cancel or send on their own.
 */
export type TeamTaskStatus =
  | 'todo'
  | 'running'
  | 'awaiting_peer'
  | 'objected'
  | 'awaiting_user'
  | 'paused'
  | 'done'
  | 'failed'
  | 'cancelled';

export interface TeamTaskView {
  id: number;
  traceId: string;
  parentId: number | null;
  /** The agent-to-agent message this node was created for, when it is delegated work. */
  messageId: number | null;
  /** The agent responsible for this node (the one who delegated it, if any). */
  owner: string;
  /** The agent doing it. */
  assignee: string;
  title: string;
  status: TeamTaskStatus;
  /** The helper's result, once it comes back. */
  result: string;
  /** Reason plus source for an objection, so the user can judge it. */
  evidence: string;
  tokens: number;
  budgetTokens: number;
  createdAt: string;
  updatedAt: string;
}
