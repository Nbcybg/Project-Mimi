/**
 * Plain-text lines shared by the terminal clients. Kept free of sockets and cores so the
 * wording can be tested without starting one.
 */

export interface ModelSwitchLike {
  from: string;
  to: string;
  reason: string;
  code: string;
}

/** "test/chat → test/backup: E-RATE-429 Rate limit reached" */
export function modelSwitchText(event: ModelSwitchLike): string {
  return `${event.from} → ${event.to}: ${event.code} ${event.reason}`;
}

/** The readable `workflow` answer: which workflow, for which agent, and its short result. */
export function workflowSummary(agent: string, name: string, result: unknown): string {
  const data = (result && typeof result === 'object' ? result : {}) as { name?: unknown; ok?: unknown; result?: unknown };
  const title = typeof data.name === 'string' && data.name.trim() ? data.name : name;
  const status = data.ok === false ? 'failed' : 'ok';
  const raw =
    typeof data.result === 'string' && data.result.trim()
      ? data.result
      : typeof result === 'string'
        ? result
        : JSON.stringify(result) ?? 'no result';
  const line = raw.replace(/\s+/g, ' ').trim();
  return `${title} (${agent}) — ${status}\n${line.length > 300 ? `${line.slice(0, 297)}...` : line}`;
}
