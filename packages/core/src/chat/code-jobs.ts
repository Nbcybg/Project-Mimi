import type { ToolContext } from '../tools/registry.ts';
import { PC_OFFLINE, type PcLink } from '../tools/executor.ts';
import type { CodeHost, CodeTurnOptions, CodeTurnOutcome } from './code-host.ts';
import type { CodeJob, CodeJobSpec, CodeJobStore } from './code-job-store.ts';
import type { CodeReport, CodeReports } from './code-reports.ts';
import { codeAgentName } from './code-session-agent.ts';
import type { CodeOrigin, CodeSession, CodeSessionStore } from './code-session-store.ts';
import { folderName } from './work-folders.ts';

/** A round that fails this many times in all since the owner's last "go" stops and asks. */
export const MAX_FAILED_ROUNDS = 3;
/** Coding turns one round may take before it is checked as it stands. */
const MAX_TURNS_PER_ROUND = 12;
const CHECK_TIMEOUT_MS = 60 * 60_000;
const CHECK_TAIL = 4000;

export interface CodeJobsDeps {
  store: CodeJobStore;
  sessions: CodeSessionStore;
  reports: CodeReports;
  pc: PcLink | undefined;
  /** The core's own folder list, only to fill the context of a call the PC narrows itself. */
  allowedDirs: string[];
  usageOf: (agent: string) => { tokens: number; costUsd: number };
  host: () => CodeHost | undefined;
}

export interface NewCodeJob {
  title: string;
  folder: string;
  spec: CodeJobSpec;
  origin: CodeOrigin;
}

export interface MoreBudget {
  tokens?: number;
  usd?: number;
  hours?: number;
}

/** The job stops here: for the owner to decide, or because something it needs is gone. */
class Halt extends Error {
  readonly reason: string;
  readonly detail: string;

  constructor(reason: string, detail = '') {
    super(reason);
    this.reason = reason;
    this.detail = detail;
  }
}

const WHY: Record<string, string> = {
  'budget': 'ใช้ถึงเพดาน token หรือค่าใช้จ่ายที่อนุมัติไว้แล้ว',
  'three-failures': `ตรวจไม่ผ่าน ${MAX_FAILED_ROUNDS} รอบ`,
  'same-error': 'เจอ error เดิมซ้ำเป็นครั้งที่สอง',
  'pc-offline': 'คอมพิวเตอร์ออฟไลน์ จะทำต่อเองเมื่อกลับมา ถ้าสิทธิ์บนเครื่องยังอยู่',
  'restart': 'core ของ Mimi เริ่มใหม่ จะทำต่อเองเมื่อคอมพิวเตอร์ต่อกลับมา ถ้าสิทธิ์บนเครื่องยังอยู่',
  'permission-gone': 'สิทธิ์ทำงานเองบนคอมพิวเตอร์หมดแล้ว ถ้าให้ทำต่อ เครื่องจะถามบนจออีกครั้ง',
  'expired': 'หมดเวลาที่อนุญาตไว้บนคอมพิวเตอร์ ถ้าให้ทำต่อ เครื่องจะถามบนจออีกครั้ง',
  'denied': 'คุณตอบไม่อนุญาตบนจอคอมพิวเตอร์ จึงยังไม่ได้รันอะไร',
  'no-answer': 'ไม่มีใครตอบคำถามบนจอคอมพิวเตอร์ จึงยังไม่ได้รันอะไร',
  'session-stopped': 'session ของงานถูกกดหยุด',
  'session-gone': 'session ของงานถูกลบ',
  'busy': 'session ของงานกำลังถูกใช้อยู่',
  'error': 'เกิดข้อผิดพลาด',
};

/** Reasons after which the job carries on by itself once the PC is back with its grant. */
const WAITS_FOR_PC = new Set(['pc-offline', 'restart']);

const clip = (text: string, max: number): string => (text.length > max ? `…${text.slice(-max)}` : text);

/** What makes two failures "the same": the words without the numbers that change between runs. */
export const errorSignature = (label: string, detail: string): string =>
  `${label}\n${clip(detail.toLowerCase().replace(/0x[0-9a-f]+/g, '#').replace(/\d+/g, '#').replace(/\s+/g, ' ').trim(), 600)}`;

/** The reviewer's last word; undefined when it gave none. */
export function verdictOf(text: string): 'pass' | 'fail' | undefined {
  const all = [...text.matchAll(/^[\s*#>]*VERDICT\s*:\s*\**\s*(PASS|FAIL)\b/gim)];
  const last = all.at(-1)?.[1]?.toLowerCase();
  return last === 'pass' || last === 'fail' ? last : undefined;
}

const wantsMore = (text: string): boolean => /^[\s*#>]*STATUS\s*:\s*\**\s*CONTINUE\b/im.test(text.trim().split(/\r?\n/).slice(-4).join('\n'));

/** One heading of the reviewer's report, up to the next one. */
export function section(text: string, heading: string): string {
  const start = new RegExp(`^[\\s*#>]*${heading}\\s*:?[ \\t*]*`, 'im').exec(text);
  if (!start) return '';
  const rest = text.slice(start.index + start[0].length);
  const end = /^[\s*#>]*(HOW TO TEST|NOT VERIFIED|VERDICT)\b/im.exec(rest);
  return rest.slice(0, end ? end.index : undefined).trim();
}

/**
 * Runs unattended coding jobs: a coding session writes, the job runs the approved checks itself, another
 * session reviews, and the coder fixes, until the checks pass and the review says so.
 *
 * It holds no permission of its own. Every command goes to the PC with the job's id, and the PC runs it
 * only while the owner's answer on its own screen holds. The brakes are here: the token and money caps,
 * a stop after three failed rounds or the same error twice, and a pause (not a failure) when the PC is
 * away. What it has done is in the database, so a restart of the core does not lose a job.
 */
export class CodeJobs {
  private readonly deps: CodeJobsDeps;
  /** Jobs this process is working on. */
  private readonly running = new Map<string, AbortController>();
  /** Threads whose calls belong to a job right now. */
  private readonly threads = new Map<string, string>();
  private closed = false;

  constructor(deps: CodeJobsDeps) {
    this.deps = deps;
  }

  /** The server is up: whatever ran when the last one ended is not running now. */
  boot(): void {
    for (const job of this.deps.store.open()) {
      if (job.state !== 'paused') this.deps.store.save({ ...job, state: 'paused', reason: 'restart' });
    }
  }

  /** The job a call of this thread belongs to, for the request that goes to the PC. */
  jobFor(thread: string): string | undefined {
    return this.threads.get(thread);
  }

  /** Told whenever a job changes (the server broadcasts the list). */
  watch(listener: () => void): void {
    this.deps.store.onChange = listener;
  }

  list(): CodeJob[] {
    return this.deps.store.list();
  }

  get(id: string): CodeJob | undefined {
    return this.deps.store.get(id);
  }

  /** Tokens and estimated money the job's sessions have used. */
  spent(job: CodeJob): { tokens: number; costUsd: number } {
    return [job.progress.coderId, ...job.progress.reviewerIds].reduce(
      (total, id) => {
        const used = this.deps.usageOf(codeAgentName(id));
        return { tokens: total.tokens + used.tokens, costUsd: total.costUsd + used.costUsd };
      },
      { tokens: 0, costUsd: 0 },
    );
  }

  /** Why a job cannot be started or resumed now, or undefined. */
  unavailable(): string | undefined {
    if (!this.deps.host()) return 'Jobs can only be run by the Mimi server.';
    if (!this.deps.pc?.online) return `An unattended job needs the PC agent, because only the computer can allow it. ${PC_OFFLINE}`;
    if (this.deps.pc.jobs !== true) return 'The PC agent on that computer cannot run unattended jobs: turn on "allow running commands" there, or update Mimi on it.';
    return undefined;
  }

  /** Makes the job and starts it; the first thing it does is ask on the PC's screen. Returns at once. */
  start(input: NewCodeJob): CodeJob {
    const problem = this.unavailable();
    if (problem) throw new Error(problem);
    const same = this.deps.store.open().find((job) => job.folder === input.folder);
    if (same) throw new Error(`Job ${same.id} already works in that folder (${same.state}). Resume or stop it first.`);
    const coder = this.deps.sessions.create({
      folder: input.folder,
      title: `${input.title} · โค้ด`,
      mode: 'build',
      model: input.spec.coder.model,
      effort: input.spec.coder.effort,
    });
    this.deps.sessions.setOrigin(coder.id, input.origin);
    const job = this.deps.store.create({
      id: this.deps.store.newId(),
      title: input.title,
      folder: input.folder,
      spec: input.spec,
      origin: input.origin,
      progress: { round: 1, failures: 0, lastError: '', feedback: '', turns: 0, coderId: coder.id, reviewerIds: [], ready: false, commits: 0, commitProblem: '', passed: [] },
    });
    void this.run(job.id, true);
    return job;
  }

  /** The owner says go on: the failure count starts again, and caps may be raised. */
  resume(id: string, more: MoreBudget = {}): CodeJob {
    const job = this.deps.store.get(id);
    if (!job) throw new Error(`There is no job ${id}.`);
    if (job.state !== 'paused') throw new Error(`Job ${id} is ${job.state}; only a paused job can be resumed.`);
    const problem = this.unavailable();
    if (problem) throw new Error(problem);
    const spec = {
      ...job.spec,
      maxTokens: job.spec.maxTokens + Math.max(0, more.tokens ?? 0),
      maxUsd: job.spec.maxUsd > 0 ? job.spec.maxUsd + Math.max(0, more.usd ?? 0) : 0,
      hours: more.hours && more.hours > 0 ? more.hours : job.spec.hours,
    };
    if (this.over({ ...job, spec })) throw new Error('The job has already used its token or money cap. Resume it with more.');
    const saved = this.deps.store.save({ ...job, spec, state: 'waiting', reason: '', progress: { ...job.progress, failures: 0, lastError: '' } });
    void this.run(id, true);
    return saved;
  }

  /** The owner's stop, from the chat, the app or the PC's tray. */
  stop(id: string): CodeJob {
    const job = this.deps.store.get(id);
    if (!job) throw new Error(`There is no job ${id}.`);
    if (job.state === 'done' || job.state === 'stopped') return job;
    const saved = this.deps.store.save({ ...job, state: 'stopped', reason: 'stopped' });
    this.running.get(id)?.abort(new Halt('stopped'));
    this.close(saved);
    this.report(saved, { status: 'stopped', headline: 'หยุดงานอัตโนมัติตามที่สั่ง', detail: this.summaryLines(saved).join('\n') });
    return saved;
  }

  /** The PC connected or went away. */
  pcStatus(online: boolean): void {
    if (this.closed) return;
    if (!online) {
      for (const controller of this.running.values()) controller.abort(new Halt('pc-offline'));
      return;
    }
    // After the hello is handled: the hub knows by then what this PC agent can do.
    setImmediate(() => {
      for (const job of this.deps.store.open()) {
        if (job.state === 'paused' && WAITS_FOR_PC.has(job.reason) && !this.running.has(job.id) && !this.unavailable()) void this.run(job.id, false);
      }
    });
  }

  /** The job's permission ended on the PC. */
  pcEnded(id: string, why: 'stopped' | 'expired' | 'closed'): void {
    const job = this.deps.store.get(id);
    if (!job || job.state === 'done' || job.state === 'stopped' || why === 'closed') return;
    if (why === 'stopped') {
      // The stop button on the PC itself.
      this.stop(id);
      return;
    }
    const controller = this.running.get(id);
    if (controller) controller.abort(new Halt('expired'));
    else this.pause(job, 'expired');
  }

  /** A question went up while a job worked (in the app, or on the PC's screen): the chat is told. */
  asking(thread: string, where: 'app' | 'pc', what: string): void {
    const id = this.threads.get(thread);
    const job = id ? this.deps.store.get(id) : undefined;
    if (!job || job.state !== 'running') return;
    this.report(job, { status: 'waiting', headline: where === 'pc' ? 'รอคำตอบของคุณบนจอคอมพิวเตอร์ (ตอบจากแชตไม่ได้)' : 'รอการอนุญาตจากคุณ เปิด session เพื่อตอบ', detail: what });
  }

  /** The core is closing. Jobs stay as they are in the database for the next start. */
  shutdown(): void {
    this.closed = true;
    for (const controller of this.running.values()) controller.abort(new Halt('restart'));
    this.running.clear();
  }

  // ---- the work itself ----

  private async run(id: string, mayAsk: boolean): Promise<void> {
    if (this.running.has(id) || this.closed) return;
    const controller = new AbortController();
    this.running.set(id, controller);
    try {
      await this.permission(id, mayAsk, controller.signal);
      await this.rounds(id, controller.signal);
    } catch (error) {
      if (this.closed) return;
      const job = this.deps.store.get(id);
      // A stop or a finish has already said what happened.
      if (!job || job.state === 'done' || job.state === 'stopped') return;
      const halt = controller.signal.reason instanceof Halt ? controller.signal.reason : error instanceof Halt ? error : this.haltFor(error as Error);
      this.pause(job, halt.reason, halt.detail);
    } finally {
      if (this.running.get(id) === controller) this.running.delete(id);
    }
  }

  private haltFor(error: Error): Halt {
    const message = error.message;
    if (message === PC_OFFLINE || message.startsWith('PC agent ')) return new Halt('pc-offline');
    if (message.startsWith('E-JOB-DENIED')) return new Halt('denied');
    if (message.startsWith('E-JOB-TIMEOUT')) return new Halt('no-answer');
    if (message.startsWith('E-JOB-GRANT')) return new Halt('permission-gone');
    return new Halt('error', message);
  }

  /** The PC must hold the grant. Only the owner's own action (`mayAsk`) puts the question up again. */
  private async permission(id: string, mayAsk: boolean, signal: AbortSignal): Promise<void> {
    let job = this.need(id);
    const live = JSON.parse(await this.call(job, 'job_status', { jobId: job.id }, signal)) as { open?: boolean };
    if (!live.open) {
      if (!mayAsk) throw new Halt('permission-gone');
      this.report(job, {
        status: 'waiting',
        headline: 'ไปตอบคำถามบนจอคอมพิวเตอร์ เพื่ออนุญาตให้งานนี้ทำเอง (ตอบจากแชตหรือมือถือไม่ได้)',
        detail: `โฟลเดอร์: ${job.folder}`,
      });
      await this.call(job, 'job_open', { jobId: job.id, folder: job.folder, title: job.title, minutes: Math.round(job.spec.hours * 60) }, signal);
    }
    job = this.need(id);
    this.deps.store.save({ ...job, state: 'running', reason: '' });
  }

  private async rounds(id: string, signal: AbortSignal): Promise<void> {
    await this.setUp(id, signal);
    for (;;) {
      signal.throwIfAborted();
      const job = this.need(id);
      if (job.phase === 'code') await this.codeTurn(job, signal);
      else if (job.phase === 'check') await this.check(job, signal);
      else if (await this.review(job, signal)) return;
    }
  }

  /** Once per job: the folder gets its own repository (so milestones can be committed) and the technical plan. */
  private async setUp(id: string, signal: AbortSignal): Promise<void> {
    const job = this.need(id);
    if (job.progress.ready) return;
    const init = await this.call(job, 'run_shell', { command: 'git init' }, signal);
    const problem = /\[exit code 0\]\s*$/.test(init) ? '' : `git init ไม่สำเร็จ: ${clip(init.trim(), 200)}`;
    if (job.spec.techPlan.trim()) await this.call(job, 'write_file', { path: 'TECHPLAN.md', content: job.spec.techPlan }, signal);
    const now = this.need(id);
    this.deps.store.save({ ...now, progress: { ...now.progress, ready: true, commitProblem: problem } });
  }

  private async codeTurn(taken: CodeJob, signal: AbortSignal): Promise<void> {
    // The round is counted when the work on it starts: a job that stops at a failure is still in that round.
    const job =
      taken.progress.failedRound === taken.progress.round
        ? this.deps.store.save({ ...taken, progress: { ...taken.progress, round: taken.progress.round + 1 } })
        : taken;
    const coder = this.session(job.progress.coderId);
    const text = job.progress.turns > 0 ? this.continueBrief() : job.progress.feedback ? this.fixBrief(job) : this.firstBrief(job);
    const outcome = await this.turn(job, coder, text, {}, signal);
    const now = this.need(job.id);
    const turns = now.progress.turns + 1;
    const cutShort = outcome.reason === 'max_rounds' || outcome.reason === 'max_tokens';
    if ((cutShort || wantsMore(outcome.text)) && turns < MAX_TURNS_PER_ROUND) {
      this.deps.store.save({ ...now, progress: { ...now.progress, turns } });
      return;
    }
    await this.commit(job.id, `Mimi job: round ${now.progress.round}`, signal);
    const after = this.need(job.id);
    this.deps.store.save({ ...after, phase: 'check', progress: { ...after.progress, turns: 0, passed: [] } });
  }

  /** The job runs the approved commands itself: "it builds" is what the exit code says, not what a model says. */
  private async check(job: CodeJob, signal: AbortSignal): Promise<void> {
    const passed: string[] = [];
    for (const command of job.spec.checks) {
      const result = await this.shell(job, command, signal);
      if (!result.ok) {
        this.failed(job.id, `คำสั่งตรวจไม่ผ่าน: ${command}`, `The check \`${command}\` failed:\n\n${result.output}`, errorSignature(command, result.output));
        return;
      }
      passed.push(command);
    }
    const now = this.need(job.id);
    this.deps.store.save({ ...now, phase: 'review', progress: { ...now.progress, passed } });
  }

  /** A new session reads the work. True when the job is finished. */
  private async review(job: CodeJob, signal: AbortSignal): Promise<boolean> {
    const reviewer = this.deps.sessions.create({
      folder: job.folder,
      title: `${job.title} · ตรวจรอบ ${job.progress.round}`,
      mode: 'build',
      model: job.spec.reviewer.model,
      effort: job.spec.reviewer.effort,
      parentId: job.progress.coderId,
    });
    this.deps.sessions.setOrigin(reviewer.id, job.origin);
    const before = this.need(job.id);
    this.deps.store.save({ ...before, progress: { ...before.progress, reviewerIds: [...before.progress.reviewerIds, reviewer.id] } });

    let outcome = await this.turn(job, reviewer, this.reviewBrief(job), { readOnly: true }, signal);
    // A long review gets one more turn to reach its verdict.
    if (!verdictOf(outcome.text) && (outcome.reason === 'max_rounds' || outcome.reason === 'max_tokens')) {
      outcome = await this.turn(job, reviewer, 'Finish the review now and end with the VERDICT line.', { readOnly: true }, signal);
    }
    const verdict = verdictOf(outcome.text);
    if (verdict !== 'pass') {
      const problems = outcome.text.trim() || '(the reviewer said nothing)';
      this.failed(job.id, verdict ? 'ผู้ตรวจยังไม่ให้ผ่าน' : 'ผู้ตรวจไม่ได้สรุปผล', `The review did not pass:\n\n${clip(problems, 6000)}`, errorSignature('review', problems));
      return false;
    }
    await this.commit(job.id, `Mimi job: round ${job.progress.round} reviewed`, signal);
    this.finish(job.id, outcome.text);
    return true;
  }

  private failed(id: string, headline: string, feedback: string, signature: string): void {
    const job = this.need(id);
    const failures = job.progress.failures + 1;
    const same = job.progress.lastError === signature;
    const saved = this.deps.store.save({
      ...job,
      phase: 'code',
      progress: { ...job.progress, failures, lastError: signature, feedback, turns: 0, failedRound: job.progress.round },
    });
    if (same) throw new Halt('same-error', clip(feedback, 800));
    if (failures >= MAX_FAILED_ROUNDS) throw new Halt('three-failures', clip(feedback, 800));
    this.report(saved, { status: 'failed', headline: `รอบ ${job.progress.round}: ${headline} กำลังแก้ต่อ`, detail: clip(feedback, 600) });
  }

  private finish(id: string, review: string): void {
    const job = this.need(id);
    const saved = this.deps.store.save({ ...job, state: 'done', reason: '' });
    this.close(saved);
    const howTo = section(review, 'HOW TO TEST');
    const notVerified = section(review, 'NOT VERIFIED');
    this.report(saved, {
      status: 'finished',
      headline: `งานเสร็จแล้ว ลองได้ที่ ${job.folder}`,
      detail: [
        howTo ? `วิธีลอง:\n${clip(howTo, 600)}` : '',
        job.progress.passed.length
          ? `ตรวจแล้ว: คำสั่ง ${job.progress.passed.join(', ')} ผ่าน (งานรันเอง) และผู้ตรวจอีก session ให้ผ่าน`
          : 'ตรวจแล้ว: ผู้ตรวจอีก session อ่านแล้วให้ผ่าน ไม่มีคำสั่ง build/test ให้งานรันเอง จึงยังไม่ได้พิสูจน์ว่า build ได้',
        `ยังไม่ได้ตรวจ:\n${notVerified ? clip(notVerified, 500) : '- ผู้ตรวจไม่ได้ระบุ'}\n- ยังไม่มีคนลองใช้งานจริง`,
        ...this.summaryLines(saved),
      ]
        .filter(Boolean)
        .join('\n'),
    });
  }

  private pause(job: CodeJob, reason: string, detail = ''): void {
    // The same pause again (the PC flapping) is not news.
    if (job.state === 'paused' && job.reason === reason) return;
    const saved = this.deps.store.save({ ...job, state: 'paused', reason });
    this.report(saved, {
      status: 'paused',
      headline: `พักงานไว้: ${WHY[reason] ?? reason}`,
      detail: [detail ? clip(detail, 700) : '', ...this.summaryLines(saved), `ให้ทำต่อ: บอก Mimi ว่าทำต่อ หรือกดปุ่มทำต่อในหน้า Workspace (งาน ${saved.id})`].filter(Boolean).join('\n'),
    });
  }

  private summaryLines(job: CodeJob): string[] {
    const used = this.spent(job);
    return [
      `ใช้ไป ${used.tokens.toLocaleString('en-US')} token จากเพดาน ${job.spec.maxTokens.toLocaleString('en-US')}${used.costUsd > 0 ? ` · ประมาณ $${used.costUsd.toFixed(2)}` : ''} · รอบที่ ${job.progress.round}`,
      job.progress.commitProblem ? `commit: ${job.progress.commitProblem}` : job.progress.commits ? `commit ในโฟลเดอร์งาน ${job.progress.commits} ครั้ง (ไม่ได้ push)` : '',
    ].filter(Boolean);
  }

  private report(job: CodeJob, report: Omit<CodeReport, 'session'>): void {
    const session = this.deps.sessions.get(job.progress.coderId);
    // The card opens the coding session; the news is about the job, so it carries the job's name.
    if (session) this.deps.reports.post(job.origin, { session: { ...session, title: job.title }, ...report });
  }

  private need(id: string): CodeJob {
    const job = this.deps.store.get(id);
    if (!job || job.state === 'stopped') throw new Halt('stopped');
    return job;
  }

  private session(id: number): CodeSession {
    const session = this.deps.sessions.get(id);
    if (!session) throw new Halt('session-gone');
    return session;
  }

  private over(job: CodeJob): boolean {
    const used = this.spent(job);
    return used.tokens >= job.spec.maxTokens || (job.spec.maxUsd > 0 && used.costUsd >= job.spec.maxUsd);
  }

  /** One turn of a session of the job, inside the caps, with its calls marked as the job's. */
  private async turn(job: CodeJob, session: CodeSession, text: string, options: CodeTurnOptions, signal: AbortSignal): Promise<CodeTurnOutcome> {
    signal.throwIfAborted();
    const host = this.deps.host();
    if (!host) throw new Halt('error', 'The server cannot run sessions.');
    if (this.over(job)) throw new Halt('budget');
    // The grant may be gone without a word (the PC agent restarted): do not spend a turn finding out.
    await this.holds(job, signal);
    if (host.running(session.id)) throw new Halt('busy');
    const stop = () => host.abort(session.id);
    signal.addEventListener('abort', stop, { once: true });
    this.threads.set(session.thread, job.id);
    let outcome: CodeTurnOutcome;
    try {
      outcome = await host.send(session.id, text, {
        ...options,
        tokenCap: job.spec.maxTokens - this.spent(job).tokens,
        guard: () => this.over(this.deps.store.get(job.id) ?? job),
      });
    } finally {
      this.threads.delete(session.thread);
      signal.removeEventListener('abort', stop);
    }
    signal.throwIfAborted();
    if (outcome.reason === 'trace_budget' || (this.over(job) && outcome.reason !== 'stop')) throw new Halt('budget');
    if (outcome.reason === 'aborted') throw new Halt('session-stopped');
    if (outcome.reason === 'error') throw new Halt('error', `${outcome.errorCode ? `[${outcome.errorCode}] ` : ''}${outcome.error ?? ''}`);
    // A grant that ended during the turn leaves its tool calls refused; what came of it is not trusted.
    await this.holds(job, signal);
    return outcome;
  }

  private async holds(job: CodeJob, signal: AbortSignal): Promise<void> {
    const live = JSON.parse(await this.call(job, 'job_status', { jobId: job.id }, signal)) as { open?: boolean };
    if (!live.open) throw new Halt('permission-gone');
  }

  /** A command of the job itself, on the PC, under the job's grant. */
  private async call(job: CodeJob, tool: string, input: unknown, signal: AbortSignal): Promise<string> {
    signal.throwIfAborted();
    const pc = this.deps.pc;
    if (!pc?.online) throw new Halt('pc-offline');
    const thread = `job:${job.id}`;
    const context: ToolContext = { traceId: thread, thread, agent: job.origin.agent, allowedDirs: this.deps.allowedDirs, workingFolder: job.folder, signal };
    // job_open is the question itself, asked about the folder it names.
    if (tool === 'job_open') delete context.workingFolder;
    this.threads.set(thread, job.id);
    return pc.execute(tool, input, context);
  }

  /** A check runs in the background: a long build does not run into the 10 minute limit of one call. */
  private async shell(job: CodeJob, command: string, signal: AbortSignal): Promise<{ ok: boolean; output: string }> {
    const started = await this.call(job, 'run_shell', { command, background: true }, signal);
    const pid = Number(/pid (\d+)/.exec(started)?.[1]);
    if (!pid) return { ok: false, output: started };
    const deadline = Date.now() + CHECK_TIMEOUT_MS;
    let wait = 300;
    for (;;) {
      const read = await this.call(job, 'shell_output', { pid, wait_ms: wait, tail_chars: CHECK_TAIL }, signal);
      const [head = '', ...rest] = read.split('\n');
      const exited = /· exited (\S+) ·/.exec(head)?.[1];
      if (exited !== undefined) return { ok: exited === '0', output: rest.join('\n').trim() };
      if (Date.now() > deadline) {
        await this.call(job, 'shell_stop', { pid }, signal);
        return { ok: false, output: `Stopped after ${CHECK_TIMEOUT_MS / 60_000} minutes without finishing.\n${rest.join('\n').trim()}` };
      }
      wait = Math.min(wait * 2, 10_000);
    }
  }

  /** A milestone commit in the work folder. One that cannot be made is told, and does not stop the job. */
  private async commit(id: string, message: string, signal: AbortSignal): Promise<void> {
    const job = this.need(id);
    const attempt = () => this.call(job, 'git_commit', { path: job.folder, message }, signal);
    let made = 0;
    let problem = '';
    try {
      try {
        await attempt();
      } catch (error) {
        // A computer with no git identity: this repository gets one of its own, nothing global changes.
        if (!/user\.(name|email)|who you are|identity/i.test((error as Error).message)) throw error;
        await this.call(job, 'run_shell', { command: 'git config user.name "Mimi job"' }, signal);
        await this.call(job, 'run_shell', { command: 'git config user.email "mimi-job@localhost"' }, signal);
        await attempt();
      }
      made = 1;
    } catch (error) {
      signal.throwIfAborted();
      const text = (error as Error).message;
      if (text === PC_OFFLINE || text.startsWith('E-JOB-')) throw error;
      if (!/nothing to commit|nothing added to commit/i.test(text)) problem = clip(text.replace(/\s+/g, ' '), 200);
    }
    const now = this.need(id);
    this.deps.store.save({ ...now, progress: { ...now.progress, commits: now.progress.commits + made, commitProblem: problem } });
  }

  /** Takes the grant away on the PC, when it can be reached. */
  private close(job: CodeJob): void {
    for (const [thread, id] of this.threads) if (id === job.id && thread.startsWith('job:')) this.threads.delete(thread);
    const pc = this.deps.pc;
    if (!pc?.online || pc.jobs !== true) return;
    const thread = `job:${job.id}`;
    void pc.execute('job_close', { jobId: job.id }, { traceId: thread, thread, agent: job.origin.agent, allowedDirs: this.deps.allowedDirs }).catch(() => {});
  }

  // ---- what the sessions are told ----

  private checksLine(job: CodeJob): string {
    return job.spec.checks.length ? job.spec.checks.map((command) => `\`${command}\``).join(', ') : '(none were given)';
  }

  private firstBrief(job: CodeJob): string {
    return [
      `You are working unattended on a job in the folder ${folderName(job.folder)}: nobody will answer questions on the way, so decide sensibly and say what you decided.`,
      `Read PLAN.md first${job.spec.techPlan.trim() ? ', then TECHPLAN.md' : ''}.`,
      '',
      'The task:',
      job.spec.brief,
      '',
      'Rules:',
      '- Work only inside this folder.',
      '- Keep a .gitignore so dependencies and build output are not committed. Do not run git commit; the job commits after each round.',
      `- After you finish, the job runs these checks itself and they must pass: ${this.checksLine(job)}. Run them yourself before you finish.`,
      '- A command that may take more than a few minutes: run it with background: true and read it with shell_output.',
      '- End your reply with one line: "STATUS: DONE" when the whole task is done, or "STATUS: CONTINUE" when there is more and you want another turn.',
    ].join('\n');
  }

  private continueBrief(): string {
    return 'Continue the task. End your reply with "STATUS: DONE" or "STATUS: CONTINUE".';
  }

  private fixBrief(job: CodeJob): string {
    return [`The last round did not pass. Fix it:`, '', job.progress.feedback, '', `The checks that must pass: ${this.checksLine(job)}.`, 'End your reply with "STATUS: DONE" or "STATUS: CONTINUE".'].join('\n');
  }

  private reviewBrief(job: CodeJob): string {
    return [
      `Review the work in this folder against PLAN.md${job.spec.techPlan.trim() ? ' and TECHPLAN.md' : ''}. You did not write it, and you cannot change files.`,
      '',
      'The task was:',
      job.spec.brief,
      '',
      job.progress.passed.length ? `The job ran these checks and they passed: ${job.progress.passed.map((command) => `\`${command}\``).join(', ')}.` : 'No build or test command was run by the job.',
      'Read the code and check the must-have features one by one. You may run commands that only read or test. Fail only for what must be fixed; ideas for later do not fail it.',
      'End your reply with exactly these three parts:',
      'HOW TO TEST:',
      '(the steps for the owner)',
      'NOT VERIFIED:',
      '- (what you could not check, for example anything that needs a screen)',
      'VERDICT: PASS   (or VERDICT: FAIL, with the problems listed above it)',
    ].join('\n');
  }
}
