import type { CodeHost, CodeTurnOutcome } from './code-host.ts';
import type { CodeReports } from './code-reports.ts';
import type { CodeOrigin, CodeSession, CodeSessionStore } from './code-session-store.ts';

/**
 * Work a chat agent hands to coding sessions. A turn started here is not waited for: when it ends, or
 * stops to ask for permission, the chat that gave the work is told.
 */
export class CodeOrchestrator {
  /** Set by the server once it can run turns. */
  host: CodeHost | undefined;
  private readonly sessions: CodeSessionStore;
  private readonly reports: CodeReports;
  /** Turns started from a chat that still run: session id → whether "waiting" was already reported. */
  private readonly watched = new Map<number, { told: boolean }>();

  constructor(sessions: CodeSessionStore, reports: CodeReports) {
    this.sessions = sessions;
    this.reports = reports;
  }

  private need(): CodeHost {
    if (!this.host) throw new Error('Coding sessions can only be run by the Mimi server.');
    return this.host;
  }

  running(id: number): boolean {
    return this.host?.running(id) ?? false;
  }

  waiting(session: CodeSession): boolean {
    return this.host?.waiting(session.thread) ?? false;
  }

  /** Gives a session its next message and returns at once; the outcome is reported to `origin`. */
  start(session: CodeSession, text: string, origin: CodeOrigin): void {
    const host = this.need();
    if (host.running(session.id)) throw new Error(`Coding session #${session.id} is still working. Wait for its report.`);
    this.sessions.setOrigin(session.id, origin);
    this.watched.set(session.id, { told: false });
    host
      .send(session.id, text)
      .then((outcome) => this.finished(session.id, origin, outcome))
      .catch((error) => this.finished(session.id, origin, { reason: 'error', text: '', error: (error as Error).message }))
      .finally(() => this.watched.delete(session.id));
  }

  /** A turn stopped at a question (in the app, or on the PC's own screen): the chat is told once per turn. */
  asking(thread: string, where: 'app' | 'pc', what: string): void {
    const session = this.sessions.byThread(thread);
    const watch = session && this.watched.get(session.id);
    if (!session?.origin || !watch || watch.told) return;
    watch.told = true;
    this.reports.post(session.origin, {
      session,
      status: 'waiting',
      headline: where === 'pc' ? 'รอคำตอบของคุณบนจอคอมพิวเตอร์ (ตอบจากแชตไม่ได้)' : 'รอการอนุญาตจากคุณ เปิด session เพื่อตอบ',
      detail: what,
    });
  }

  private finished(id: number, origin: CodeOrigin, outcome: CodeTurnOutcome): void {
    const session = this.sessions.get(id);
    if (!session) return;
    const failed = outcome.reason === 'error' || outcome.reason === 'trace_budget';
    const stopped = outcome.reason === 'aborted';
    const short = outcome.reason === 'max_rounds' || outcome.reason === 'max_tokens';
    this.reports.post(origin, {
      session,
      status: failed ? 'failed' : stopped ? 'stopped' : 'finished',
      headline: failed
        ? 'ทำไม่สำเร็จ'
        : stopped
          ? 'ถูกหยุดก่อนเสร็จ'
          : short
            ? 'หมดโควตาของรอบนี้ก่อนเสร็จ สั่งต่อได้'
            : 'รอบนี้เสร็จแล้ว (ยังไม่ได้ตรวจผลลัพธ์แยกต่างหาก)',
      detail: failed ? `${outcome.errorCode ? `[${outcome.errorCode}] ` : ''}${outcome.error ?? outcome.reason}` : outcome.text,
    });
  }
}
