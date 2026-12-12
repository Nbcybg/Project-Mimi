import type { TeamTaskStatus, TeamTaskView } from '@mimi/shared';
import type { Db } from '../db/db.ts';

interface Row {
  id: number;
  trace_id: string;
  parent_id: number | null;
  message_id: number | null;
  owner: string;
  assignee: string;
  title: string;
  status: TeamTaskStatus;
  result: string;
  evidence: string;
  tokens: number;
  budget_tokens: number;
  created_at: string;
  updated_at: string;
}

const view = (row: Row): TeamTaskView => ({
  id: row.id,
  traceId: row.trace_id,
  parentId: row.parent_id,
  messageId: row.message_id,
  owner: row.owner,
  assignee: row.assignee,
  title: row.title,
  status: row.status,
  result: row.result,
  evidence: row.evidence,
  tokens: row.tokens,
  budgetTokens: row.budget_tokens,
  createdAt: row.created_at,
  updatedAt: row.updated_at,
});

export interface NewTeamTask {
  traceId: string;
  parentId?: number | null;
  messageId?: number | null;
  owner: string;
  assignee: string;
  title: string;
  status?: TeamTaskStatus;
  budgetTokens?: number;
}

/**
 * The durable team board. Nothing here calls a model or sends anything: it only records
 * who owns a piece of work, what its helper reported, and the decision the user made.
 * Every change is broadcast so a client that was off when it happened catches up.
 */
export class TeamBoard {
  private readonly db: Db;
  private readonly changed?: (task: TeamTaskView) => void;

  constructor(db: Db, changed?: (task: TeamTaskView) => void) {
    this.db = db;
    this.changed = changed;
  }

  create(input: NewTeamTask): TeamTaskView {
    const now = new Date().toISOString();
    const result = this.db
      .prepare(
        `INSERT INTO team_tasks
           (trace_id, parent_id, message_id, owner, assignee, title, status, budget_tokens, created_at, updated_at)
         VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
      )
      .run(
        input.traceId,
        input.parentId ?? null,
        input.messageId ?? null,
        input.owner,
        input.assignee,
        input.title,
        input.status ?? 'todo',
        input.budgetTokens ?? 0,
        now,
        now,
      );
    const task = this.get(Number(result.lastInsertRowid));
    if (task) this.changed?.(task);
    return task!;
  }

  get(id: number): TeamTaskView | undefined {
    const row = this.db.prepare(`SELECT * FROM team_tasks WHERE id = ?`).get(id) as Row | undefined;
    return row ? view(row) : undefined;
  }

  /** The board node created for one agent-to-agent message. */
  forMessage(messageId: number): TeamTaskView | undefined {
    const row = this.db.prepare(`SELECT * FROM team_tasks WHERE message_id = ?`).get(messageId) as Row | undefined;
    return row ? view(row) : undefined;
  }

  list(): TeamTaskView[] {
    return (this.db.prepare(`SELECT * FROM team_tasks ORDER BY id`).all() as Row[]).map(view);
  }

  update(
    id: number,
    patch: Partial<Pick<TeamTaskView, 'status' | 'result' | 'evidence' | 'tokens' | 'owner' | 'assignee'>>,
  ): TeamTaskView | undefined {
    const current = this.get(id);
    if (!current) return undefined;
    const next = {
      status: patch.status ?? current.status,
      result: 'result' in patch ? patch.result! : current.result,
      evidence: 'evidence' in patch ? patch.evidence! : current.evidence,
      tokens: patch.tokens ?? current.tokens,
      owner: patch.owner ?? current.owner,
      assignee: patch.assignee ?? current.assignee,
    };
    this.db
      .prepare(`UPDATE team_tasks SET status = ?, result = ?, evidence = ?, tokens = ?, owner = ?, assignee = ?, updated_at = ? WHERE id = ?`)
      .run(next.status, next.result, next.evidence, next.tokens, next.owner, next.assignee, new Date().toISOString(), id);
    const task = this.get(id);
    if (task) this.changed?.(task);
    return task;
  }

  /**
   * An objection pauses the work: the helper may only give a reason and evidence. The
   * user decides whether to cancel, continue or edit; an agent cannot resolve it itself.
   * `taskId` is the board node's own id (never a message id that happens to match).
   */
  object(taskId: number, by: string, reason: string, evidence: string): TeamTaskView | undefined {
    const task = this.get(taskId);
    if (!task || task.assignee !== by) return undefined;
    if (task.status === 'done' || task.status === 'cancelled') return undefined;
    return this.update(task.id, {
      status: 'awaiting_user',
      evidence: evidence ? `${reason}\n${evidence}` : reason,
      result: '',
    });
  }

  /**
   * Startup sweep: a run cannot survive a restart, so work it left on the board is paused
   * (the user decides whether to resume). A node already waiting on the user stays that way.
   * The matching agent message is marked failed so nothing reads as still in flight.
   */
  reconcile(): number {
    const running = this.db.prepare(`SELECT id FROM team_tasks WHERE status = 'running'`).all() as Array<{ id: number }>;
    const note = 'The app restarted while this work was running. Resume it when you are ready.';
    for (const row of running) this.update(row.id, { status: 'paused', evidence: note });
    this.db
      .prepare(`UPDATE agent_messages SET status = 'failed', result = COALESCE(result, ?) WHERE status = 'running'`)
      .run(note);
    return running.length;
  }

  /** Every node still waiting on the user; the permission gate uses this to block sends. */
  pendingCount(traceId: string): number {
    const row = this.db
      .prepare(`SELECT COUNT(*) AS n FROM team_tasks WHERE trace_id = ? AND status IN ('objected', 'awaiting_user')`)
      .get(traceId) as { n: number };
    return row.n;
  }
}
