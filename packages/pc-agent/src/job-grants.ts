/**
 * The "work unattended" permission of one coding job, held by this computer.
 *
 * A grant is made only by an answer to a question on this computer's own screen (`PcAgent` asks it),
 * is bound to one job id and one folder, ends at a set time, and can be taken away here at any moment.
 * It lives in memory only: restarting the PC agent forgets every grant, so there is no file the core
 * could try to write to give itself one.
 *
 * What it cannot do: shell commands run with the full rights of the OS account. The folder limits the
 * file tools and where a command starts, not what the command itself reaches. The question says so.
 */
export interface JobGrant {
  jobId: string;
  /** The real path of the one folder the job may work in. */
  folder: string;
  title: string;
  expiresAt: number;
  /** Aborts when the grant ends, so a command that is running stops with it. */
  signal: AbortSignal;
}

export type JobEndReason = 'stopped' | 'expired' | 'closed';

/** The tools a grant answers for. Every other tool that changes something still asks on screen. */
export const JOB_TOOLS: ReadonlySet<string> = new Set(['write_file', 'edit_file', 'apply_patch', 'make_dir', 'run_shell', 'shell_stop', 'git_commit']);

export const MAX_JOB_MINUTES = 12 * 60;
export const DEFAULT_JOB_MINUTES = 4 * 60;

export const isJobId = (value: unknown): value is string => typeof value === 'string' && /^[\w-]{1,64}$/.test(value);

/** Text from the core that goes into the question: one line and short, so it cannot pose as part of the question. */
export const oneLine = (value: unknown, max = 80): string =>
  [...String(value ?? '').replace(/[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]+/gu, ' ').replace(/\s+/g, ' ').trim()].slice(0, max).join('');

export const jobMinutes = (value: unknown): number => {
  const minutes = Math.floor(Number(value));
  return Number.isFinite(minutes) && minutes > 0 ? Math.min(minutes, MAX_JOB_MINUTES) : DEFAULT_JOB_MINUTES;
};

export interface JobGrantsOptions {
  now?: () => number;
  /** A grant ended (the user stopped it, its time ran out, or the job closed it). */
  ended?: (grant: JobGrant, reason: JobEndReason) => void;
  /** The set of live grants changed; the desktop app shows them with a stop button. */
  changed?: (grants: JobGrant[]) => void;
}

export class JobGrants {
  private readonly grants = new Map<string, { grant: JobGrant; controller: AbortController; timer: NodeJS.Timeout }>();
  private readonly options: JobGrantsOptions;
  private readonly now: () => number;

  constructor(options: JobGrantsOptions = {}) {
    this.options = options;
    this.now = options.now ?? Date.now;
  }

  open(input: { jobId: string; folder: string; title: string; minutes: number }): JobGrant {
    this.end(input.jobId, 'closed');
    const controller = new AbortController();
    const lasts = jobMinutes(input.minutes) * 60_000;
    const grant: JobGrant = { jobId: input.jobId, folder: input.folder, title: input.title, expiresAt: this.now() + lasts, signal: controller.signal };
    const timer = setTimeout(() => this.end(input.jobId, 'expired'), lasts);
    timer.unref?.();
    this.grants.set(input.jobId, { grant, controller, timer });
    this.options.changed?.(this.list());
    return grant;
  }

  get(jobId: string): JobGrant | undefined {
    const entry = this.grants.get(jobId);
    if (!entry) return undefined;
    // The timer may be late (a computer that slept): the clock decides.
    if (entry.grant.expiresAt <= this.now()) {
      this.end(jobId, 'expired');
      return undefined;
    }
    return entry.grant;
  }

  list(): JobGrant[] {
    return [...this.grants.values()].map((entry) => entry.grant);
  }

  end(jobId: string, reason: JobEndReason): boolean {
    const entry = this.grants.get(jobId);
    if (!entry) return false;
    this.grants.delete(jobId);
    clearTimeout(entry.timer);
    entry.controller.abort();
    this.options.ended?.(entry.grant, reason);
    this.options.changed?.(this.list());
    return true;
  }

  endAll(reason: JobEndReason): void {
    for (const jobId of [...this.grants.keys()]) this.end(jobId, reason);
  }
}
