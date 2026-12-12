export interface TraceLimits {
  maxTokens: number;
  maxRounds: number;
  maxMs: number;
}

/**
 * Spending cap shared by every agent run inside one trace (a user turn or a
 * scheduled task and everything it delegates). Per-agent budgets alone cannot
 * stop agents from passing work back and forth forever.
 */
export class TraceBudget {
  private readonly limits: TraceLimits;
  private readonly now: () => number;
  private readonly startedAt: number;
  private tokens = 0;
  private rounds = 0;
  private waiting = 0;
  private waitingSince = 0;
  private waited = 0;

  constructor(limits: TraceLimits, now: () => number = Date.now) {
    this.limits = limits;
    this.now = now;
    this.startedAt = now();
  }

  /** Records one model call. */
  charge(tokens: number): void {
    this.tokens += tokens;
    this.rounds += 1;
  }

  /** Tokens already spent before this router got the trace back (a resume after a restart). */
  precharge(tokens: number): void {
    this.tokens += Math.max(0, tokens);
  }

  /**
   * The turn is paused for the user (a question, a permission card): that time is not the agents' to spend.
   * Call what it returns once they answered or the wait was given up. Waits that overlap count once.
   */
  waitForUser(): () => void {
    if (this.waiting++ === 0) this.waitingSince = this.now();
    let over = false;
    return () => {
      if (over) return;
      over = true;
      if (--this.waiting === 0) this.waited += this.now() - this.waitingSince;
    };
  }

  /** Why the trace must stop, or null while there is budget left. */
  exhausted(): string | null {
    if (this.tokens >= this.limits.maxTokens) {
      return `Trace token budget used up (${this.tokens} of ${this.limits.maxTokens}).`;
    }
    if (this.rounds >= this.limits.maxRounds) {
      return `Trace round budget used up (${this.rounds} of ${this.limits.maxRounds} model calls).`;
    }
    const paused = this.waited + (this.waiting > 0 ? this.now() - this.waitingSince : 0);
    if (this.now() - this.startedAt - paused >= this.limits.maxMs) {
      return `Trace time budget used up (${Math.round(this.limits.maxMs / 1000)}s).`;
    }
    return null;
  }
}
