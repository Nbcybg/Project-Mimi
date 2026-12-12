import type { CardView, CodeReportData } from '@mimi/shared';
import type { MessagesRepo } from '../db/messages-repo.ts';
import type { ChatStore } from './chat-store.ts';
import type { CodeOrigin, CodeSession } from './code-session-store.ts';

/** How long a report waits for the chat to finish its own turn before it is posted anyway. */
const MAX_WAIT_MS = 10 * 60_000;
const RETRY_MS = 500;

export interface CodeReportsDeps {
  chats: ChatStore;
  messages: MessagesRepo;
  /** True while a turn of this chat runs: a message put into the middle of one would break its history. */
  busy: (chatId: number) => boolean;
  /** Something was posted into a chat outside a turn. */
  changed: (chatId: number) => void;
  /** The inbox notice (and the phone). */
  notify: (chatId: number | undefined, agent: string, title: string, body: string) => void;
}

export interface CodeReport {
  session: CodeSession;
  status: CodeReportData['status'];
  /** The first line: what happened. */
  headline: string;
  /** More of it, shown under the headline. */
  detail?: string;
}

const quote = (text: string): string => text.split(/\r?\n/).map((line) => `> ${line}`).join('\n');

/**
 * Tells the chat that gave a coding session its work what became of it, with a card that opens the
 * session. The words of the coding agent are quoted: they are its report, not the chat agent's own.
 */
export class CodeReports {
  private readonly deps: CodeReportsDeps;
  /** Per chat, oldest first: news is read in the order it happened. */
  private readonly queues = new Map<number, Array<{ origin: CodeOrigin; report: CodeReport; since: number }>>();
  private readonly timers = new Map<number, NodeJS.Timeout>();
  private closed = false;

  constructor(deps: CodeReportsDeps) {
    this.deps = deps;
  }

  post(origin: CodeOrigin, report: CodeReport): void {
    if (this.closed) return;
    const queue = this.queues.get(origin.chatId) ?? [];
    this.queues.set(origin.chatId, queue);
    queue.push({ origin, report, since: Date.now() });
    // After the caller is done: a tool that starts work answers its own turn first.
    this.schedule(origin.chatId, 0);
  }

  close(): void {
    this.closed = true;
    for (const timer of this.timers.values()) clearTimeout(timer);
    this.timers.clear();
    this.queues.clear();
  }

  private schedule(chatId: number, delay: number): void {
    if (this.timers.has(chatId)) return;
    this.timers.set(
      chatId,
      setTimeout(() => {
        this.timers.delete(chatId);
        this.flush(chatId);
      }, delay),
    );
  }

  private flush(chatId: number): void {
    const queue = this.queues.get(chatId);
    while (!this.closed && queue?.length) {
      const next = queue[0]!;
      if (this.deps.busy(chatId) && Date.now() - next.since < MAX_WAIT_MS) {
        this.schedule(chatId, RETRY_MS);
        return;
      }
      queue.shift();
      this.write(next.origin, next.report);
    }
    this.queues.delete(chatId);
  }

  private write(origin: CodeOrigin, report: CodeReport): void {
    const title = report.session.title || 'Code';
    const detail = report.detail?.trim().slice(0, 1200);
    const text = `**${title}** · ${report.headline}${detail ? `\n\n${quote(detail)}` : ''}`;
    const chatSession = this.deps.chats.getSession(origin.sessionId);
    const chatId = chatSession?.chatId === origin.chatId ? origin.chatId : undefined;
    if (chatSession && chatId !== undefined) {
      const messageId = this.deps.messages.append({ thread: chatSession.thread, traceId: `code-report:${report.session.id}`, agent: origin.agent, role: 'assistant', content: text, text });
      const data: CodeReportData = { codeId: report.session.id, title, folder: report.session.folder, status: report.status };
      const card: CardView = { type: 'code_report', fallback: `Code session #${report.session.id} · ${report.session.folder}`, data };
      this.deps.messages.addCard(messageId, card);
      this.deps.chats.touch(chatSession.id);
      this.deps.changed(chatId);
    }
    this.deps.notify(chatId, origin.agent, title, report.headline);
  }
}
