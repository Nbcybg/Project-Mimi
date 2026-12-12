import { randomUUID } from 'node:crypto';
import type { Db } from '../db/db.ts';
import type { CodeOrigin } from './code-session-store.ts';

/** `waiting` = for the question on the PC's screen. A job that stops to ask the owner is `paused`. */
export type CodeJobState = 'waiting' | 'running' | 'paused' | 'done' | 'stopped';
export type CodeJobPhase = 'code' | 'check' | 'review';

/** What the owner approved on the card. Changing a cap needs the owner again. */
export interface CodeJobSpec {
  /** What to build; the plan files in the folder carry the detail. */
  brief: string;
  /** The technical plan from the planning session, written into the folder as TECHPLAN.md. */
  techPlan: string;
  /** Build and test commands the job runs itself; all must exit 0. */
  checks: string[];
  coder: { model: string; effort: string };
  reviewer: { model: string; effort: string };
  maxTokens: number;
  /** 0 = no money cap (the token cap still holds). */
  maxUsd: number;
  /** How long the PC is asked to allow the job for. */
  hours: number;
}

export interface CodeJobProgress {
  round: number;
  /** The round the last failure was in; the next one starts when the coder takes the failure up. */
  failedRound?: number;
  /** Rounds that failed since the owner last said go. */
  failures: number;
  /** What the last failure looked like, to notice the same one coming back. */
  lastError: string;
  /** What the next coding turn must fix; '' on the first round. */
  feedback: string;
  /** Coding turns used in this round. */
  turns: number;
  coderId: number;
  reviewerIds: number[];
  /** The folder has been set up (git, TECHPLAN.md). */
  ready: boolean;
  /** Milestone commits made, and why the last one could not be. */
  commits: number;
  commitProblem: string;
  /** The commands that passed in the latest check. */
  passed: string[];
}

export interface CodeJob {
  id: string;
  title: string;
  folder: string;
  state: CodeJobState;
  phase: CodeJobPhase;
  /** Why it is paused or stopped, as a code: budget, three-failures, same-error, pc-offline, restart, … */
  reason: string;
  spec: CodeJobSpec;
  progress: CodeJobProgress;
  origin: CodeOrigin;
  createdAt: string;
  updatedAt: string;
}

interface Row {
  id: string;
  title: string;
  folder: string;
  state: string;
  phase: string;
  reason: string;
  spec: string;
  progress: string;
  origin_chat_id: number;
  origin_session_id: number;
  origin_agent: string;
  created_at: string;
  updated_at: string;
}

const toJob = (row: Row): CodeJob => ({
  id: row.id,
  title: row.title,
  folder: row.folder,
  state: row.state as CodeJobState,
  phase: row.phase as CodeJobPhase,
  reason: row.reason,
  spec: JSON.parse(row.spec) as CodeJobSpec,
  progress: JSON.parse(row.progress) as CodeJobProgress,
  origin: { chatId: row.origin_chat_id, sessionId: row.origin_session_id, agent: row.origin_agent },
  createdAt: row.created_at,
  updatedAt: row.updated_at,
});

export class CodeJobStore {
  private readonly db: Db;
  private readonly now: () => Date;
  onChange?: () => void;

  constructor(db: Db, now: () => Date = () => new Date()) {
    this.db = db;
    this.now = now;
  }

  newId(): string {
    return `job-${randomUUID().slice(0, 13)}`;
  }

  create(input: Pick<CodeJob, 'id' | 'title' | 'folder' | 'spec' | 'progress' | 'origin'>): CodeJob {
    const stamp = this.now().toISOString();
    this.db
      .prepare(
        `INSERT INTO code_jobs (id, title, folder, state, phase, spec, progress, origin_chat_id, origin_session_id, origin_agent, created_at, updated_at)
         VALUES (?, ?, ?, 'waiting', 'code', ?, ?, ?, ?, ?, ?, ?)`,
      )
      .run(input.id, input.title, input.folder, JSON.stringify(input.spec), JSON.stringify(input.progress), input.origin.chatId, input.origin.sessionId, input.origin.agent, stamp, stamp);
    this.onChange?.();
    return this.get(input.id)!;
  }

  get(id: string): CodeJob | undefined {
    const row = this.db.prepare('SELECT * FROM code_jobs WHERE id = ?').get(id) as Row | undefined;
    return row && toJob(row);
  }

  /** Newest first. */
  list(limit = 50): CodeJob[] {
    return (this.db.prepare('SELECT * FROM code_jobs ORDER BY created_at DESC, id DESC LIMIT ?').all(limit) as Row[]).map(toJob);
  }

  /** Jobs that are not over. */
  open(): CodeJob[] {
    return (this.db.prepare(`SELECT * FROM code_jobs WHERE state IN ('waiting', 'running', 'paused') ORDER BY created_at`).all() as Row[]).map(toJob);
  }

  save(job: CodeJob): CodeJob {
    this.db
      .prepare('UPDATE code_jobs SET state = ?, phase = ?, reason = ?, spec = ?, progress = ?, updated_at = ? WHERE id = ?')
      .run(job.state, job.phase, job.reason, JSON.stringify(job.spec), JSON.stringify(job.progress), this.now().toISOString(), job.id);
    this.onChange?.();
    return this.get(job.id)!;
  }
}
