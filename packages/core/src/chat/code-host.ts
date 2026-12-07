/** How a turn of a coding session ended. */
export interface CodeTurnOutcome {
  /** The loop's finish reason, or `aborted` / `error` when there was none. */
  reason: string;
  /** The agent's final answer. */
  text: string;
  error?: string;
  errorCode?: string;
}

/** Limits a job puts on one turn. */
export interface CodeTurnOptions {
  /** No tool that writes files or commits: a review reads and runs, it does not change. */
  readOnly?: boolean;
  /** Most tokens this turn may use. */
  tokenCap?: number;
  /** Asked as the turn goes; true stops it. */
  guard?: () => boolean;
}

/**
 * What runs the turns of coding sessions: the server, which streams them to the clients. The chat tools
 * and the job controller start work through it, so a turn they start looks like any other on screen.
 */
export interface CodeHost {
  /** Starts one turn and resolves when it is over. Throws at once when the session is busy or gone. */
  send(id: number, text: string, options?: CodeTurnOptions): Promise<CodeTurnOutcome>;
  running(id: number): boolean;
  abort(id: number): void;
  /** True while a permission question of this session waits for an answer. */
  waiting(thread: string): boolean;
  /** True while a turn of this chat runs. */
  chatBusy(chatId: number): boolean;
}
