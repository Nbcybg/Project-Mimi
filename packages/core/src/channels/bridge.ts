import { createHash, randomInt } from 'node:crypto';
import type { ChannelKind, ChannelLinkView } from '@mimi/shared';
import type { Db } from '../db/db.ts';

/**
 * Telegram and Slack as places to talk to Mimi, not only as triggers or connectors.
 *
 * A link joins one outside conversation to one chat of Mimi. It is claimed with a one-time
 * code, only in a private conversation, and afterwards only that sender there is heard;
 * anyone else gets silence. What they write is a message of that chat, in the same queue as
 * the app's, and the answers go back. Permission questions are never answered from outside:
 * the messenger is only told that one waits in the app.
 */

export const PAIR_MINUTES = 10;
const MAX_PAIR_FAILURES = 5;
/** Messages of one link that may wait for their answer at the same time. */
const MAX_WAITING = 5;
/** A message older than this arrived while nobody was listening: it is not run late. */
const MAX_AGE_MS = 60 * 60 * 1000;
const MAX_TEXT = 8000;
/** No 0/O, 1/I/L: the code is typed on a phone. */
const CODE_ALPHABET = 'ABCDEFGHJKMNPQRSTUVWXYZ23456789';
/** Pairing works, but there is no Teams transport until the hosted/billing decision is made. */
export const TEAMS_PENDING = 'Teams chat transport is not enabled yet (hosted/billing decision pending).';

interface Row {
  id: number;
  kind: ChannelKind;
  token_secret: string;
  app_secret: string | null;
  chat_id: number;
  external_chat: string | null;
  external_user: string | null;
  external_label: string | null;
  pair_hash: string | null;
  pair_expires: string | null;
  pair_failures: number;
  enabled: number;
  created_at: string;
}

/** A message as a messenger delivers it. */
export interface Incoming {
  kind: ChannelKind;
  /** The vault name of the bot token it came in on. */
  tokenSecret: string;
  externalChat: string;
  externalUser: string;
  /** A one-to-one conversation with the bot. Nothing else can be linked. */
  direct: boolean;
  text: string;
  /** Carries a file or a picture. */
  hasFile?: boolean;
  userLabel?: string;
  sentAt: Date;
}

export interface ChannelBridgeDeps {
  db: Db;
  chatExists(chatId: number): boolean;
  chatTitle(chatId: number): string;
  /** Puts a message in the chat's queue, as the app does. */
  submit(chatId: number, text: string, link: number): void;
  /** Sends text to the outside conversation. */
  send(link: { kind: ChannelKind; tokenSecret: string }, externalChat: string, text: string): Promise<void>;
  /** The set of links changed: the transports start or stop listening. */
  changed(): void;
  report(message: string): void;
  now?: () => Date;
}

const hashCode = (code: string) => createHash('sha256').update(code.trim().toUpperCase(), 'utf8').digest('hex');

export class ChannelBridge {
  private readonly deps: ChannelBridgeDeps;
  private readonly waiting = new Map<number, number>();
  private readonly errors = new Map<string, string>();
  /** Replies of one link leave in the order they were written. */
  private readonly outbox = new Map<number, Promise<void>>();

  constructor(deps: ChannelBridgeDeps) {
    this.deps = deps;
  }

  private now(): Date {
    return this.deps.now?.() ?? new Date();
  }

  private rows(): Row[] {
    return this.deps.db.prepare('SELECT * FROM channel_links ORDER BY id').all() as Row[];
  }

  private row(id: number): Row | undefined {
    return this.deps.db.prepare('SELECT * FROM channel_links WHERE id = ?').get(id) as Row | undefined;
  }

  views(): ChannelLinkView[] {
    const now = this.now().toISOString();
    return this.rows().map((row) => {
      const linked = row.external_user !== null;
      const error = this.errors.get(row.token_secret) ?? (row.app_secret ? this.errors.get(row.app_secret) : undefined) ?? (row.kind === 'teams' ? TEAMS_PENDING : undefined);
      return {
        id: row.id,
        kind: row.kind,
        chatId: row.chat_id,
        chatTitle: this.deps.chatTitle(row.chat_id),
        tokenSecret: row.token_secret,
        ...(row.app_secret ? { appSecret: row.app_secret } : {}),
        state: !row.enabled ? 'off' : linked ? 'linked' : row.pair_hash && (row.pair_expires ?? '') > now ? 'pairing' : 'expired',
        ...(row.external_label ? { externalLabel: row.external_label } : {}),
        ...(error ? { error } : {}),
      };
    });
  }

  /** The bots to listen to, by kind: every link that is on and either linked or still claimable. */
  listening(kind: ChannelKind): Array<{ tokenSecret: string; appSecret?: string }> {
    const live = new Set(this.views().filter((view) => view.kind === kind && (view.state === 'linked' || view.state === 'pairing')).map((view) => view.id));
    const seen = new Map<string, { tokenSecret: string; appSecret?: string }>();
    for (const row of this.rows()) {
      if (live.has(row.id)) seen.set(`${row.token_secret}\n${row.app_secret ?? ''}`, { tokenSecret: row.token_secret, ...(row.app_secret ? { appSecret: row.app_secret } : {}) });
    }
    return [...seen.values()];
  }

  /** What a transport says is wrong with a secret or its connection; cleared with undefined. */
  setError(secret: string, message: string | undefined): void {
    if (message) this.errors.set(secret, message.slice(0, 300));
    else this.errors.delete(secret);
  }

  create(input: { kind: ChannelKind; chatId: number; tokenSecret: string; appSecret?: string }): { id: number; code: string; expiresAt: string } {
    if (input.kind !== 'telegram' && input.kind !== 'slack' && input.kind !== 'teams') throw new Error('A channel is "telegram", "slack" or "teams".');
    const name = /^[A-Za-z_][A-Za-z0-9_]{0,63}$/;
    if (!name.test(input.tokenSecret)) throw new Error('Give the vault name of the bot token, e.g. TELEGRAM_BOT_TOKEN.');
    if (input.kind === 'slack' && !name.test(input.appSecret ?? '')) throw new Error('Slack also needs the vault name of the app-level token (xapp-…), e.g. SLACK_APP_TOKEN.');
    if (!this.deps.chatExists(input.chatId)) throw new Error(`Chat #${input.chatId} does not exist.`);
    const result = this.deps.db
      .prepare('INSERT INTO channel_links (kind, token_secret, app_secret, chat_id, created_at) VALUES (?, ?, ?, ?, ?)')
      .run(input.kind, input.tokenSecret, input.kind === 'slack' ? input.appSecret! : null, input.chatId, this.now().toISOString());
    return this.newCode(Number(result.lastInsertRowid));
  }

  /** A new code for a link; whoever was linked before is not any more. */
  newCode(id: number): { id: number; code: string; expiresAt: string } {
    if (!this.row(id)) throw new Error('There is no such channel.');
    const code = Array.from({ length: 8 }, () => CODE_ALPHABET[randomInt(CODE_ALPHABET.length)]).join('');
    const expiresAt = new Date(this.now().getTime() + PAIR_MINUTES * 60_000).toISOString();
    this.deps.db
      .prepare('UPDATE channel_links SET pair_hash = ?, pair_expires = ?, pair_failures = 0, external_chat = NULL, external_user = NULL, external_label = NULL, enabled = 1 WHERE id = ?')
      .run(hashCode(code), expiresAt, id);
    this.deps.changed();
    return { id, code, expiresAt };
  }

  setEnabled(id: number, enabled: boolean): void {
    if (this.deps.db.prepare('UPDATE channel_links SET enabled = ? WHERE id = ?').run(enabled ? 1 : 0, id).changes === 0) throw new Error('There is no such channel.');
    this.deps.changed();
  }

  remove(id: number): void {
    if (this.deps.db.prepare('DELETE FROM channel_links WHERE id = ?').run(id).changes === 0) throw new Error('There is no such channel.');
    this.waiting.delete(id);
    this.deps.changed();
  }

  private reply(link: Row, externalChat: string, text: string): Promise<void> {
    const previous = this.outbox.get(link.id) ?? Promise.resolve();
    const next = previous.then(() =>
      this.deps.send({ kind: link.kind, tokenSecret: link.token_secret }, externalChat, text).catch((error: Error) => {
        this.deps.report(`ส่งข้อความกลับทาง ${link.kind} ไม่ได้: ${error.message}`);
      }),
    );
    this.outbox.set(link.id, next);
    return next;
  }

  /** Resolves when everything queued to be sent so far has left. */
  async settled(): Promise<void> {
    await Promise.all([...this.outbox.values()]);
  }

  /** One message from a messenger. Silence is the answer to anyone who is not linked. */
  async receive(message: Incoming): Promise<void> {
    const text = message.text.trim();
    const link = this.rows().find(
      (row) =>
        row.kind === message.kind &&
        row.token_secret === message.tokenSecret &&
        row.external_chat === message.externalChat &&
        row.external_user === message.externalUser,
    );
    const pairing = /^(?:\/start|\/pair|!pair|pair)(?:@\w+)?\s+([A-Za-z0-9]{8})$/i.exec(text);
    if (pairing) {
      await this.claim(message, pairing[1]!);
      return;
    }
    if (!link || !link.enabled || !message.direct) return;
    if (/^(?:\/unpair|!unpair)(?:@\w+)?$/i.test(text)) {
      await this.reply(link, message.externalChat, 'เลิกเชื่อมแล้ว');
      this.remove(link.id);
      return;
    }
    if (this.now().getTime() - message.sentAt.getTime() > MAX_AGE_MS) {
      await this.reply(link, message.externalChat, 'ข้อความนี้ส่งมานานกว่า 1 ชั่วโมงแล้ว (ตอนนั้น Mimi ไม่ได้รับ) จึงไม่ได้สั่งงาน ส่งใหม่ถ้ายังต้องการ');
      return;
    }
    if (message.hasFile) {
      await this.reply(link, message.externalChat, 'ช่องนี้ยังรับไฟล์หรือรูปไม่ได้ แนบในแอป Mimi แทน');
      return;
    }
    if (!text) return;
    if (text.length > MAX_TEXT) {
      await this.reply(link, message.externalChat, `ข้อความยาวเกิน ${MAX_TEXT} ตัวอักษร`);
      return;
    }
    const waiting = this.waiting.get(link.id) ?? 0;
    if (waiting >= MAX_WAITING) {
      await this.reply(link, message.externalChat, `มี ${waiting} ข้อความรอคำตอบอยู่ รอให้ตอบก่อน`);
      return;
    }
    this.waiting.set(link.id, waiting + 1);
    try {
      this.deps.submit(link.chat_id, text, link.id);
    } catch (error) {
      this.waiting.set(link.id, waiting);
      await this.reply(link, message.externalChat, `รับข้อความไม่ได้: ${(error as Error).message}`);
    }
  }

  private async claim(message: Incoming, code: string): Promise<void> {
    const now = this.now().toISOString();
    const open = this.rows().filter(
      (row) => row.kind === message.kind && row.token_secret === message.tokenSecret && row.enabled && row.external_user === null && row.pair_hash !== null && (row.pair_expires ?? '') > now,
    );
    if (open.length === 0) return; // nothing is waiting: a stranger learns nothing
    const hash = hashCode(code);
    const match = open.find((row) => row.pair_hash === hash);
    if (!match || !message.direct) {
      // A wrong code counts against every code that is open on this bot; a right one sent in
      // a group has been shown to the group, so it is spent.
      for (const row of match ? [match] : open) {
        const failures = match ? MAX_PAIR_FAILURES : row.pair_failures + 1;
        this.deps.db
          .prepare('UPDATE channel_links SET pair_failures = ?, pair_hash = CASE WHEN ? >= ? THEN NULL ELSE pair_hash END WHERE id = ?')
          .run(failures, failures, MAX_PAIR_FAILURES, row.id);
      }
      if (match) await this.reply(match, message.externalChat, 'เชื่อมได้เฉพาะแชตส่วนตัวกับบอท โค้ดนี้ถูกยกเลิกแล้ว สร้างโค้ดใหม่ในแอป Mimi');
      this.deps.changed();
      return;
    }
    // One outside conversation talks to one chat: the newest claim replaces an older one.
    this.deps.db
      .prepare('DELETE FROM channel_links WHERE kind = ? AND token_secret = ? AND external_chat = ? AND external_user = ? AND id <> ?')
      .run(message.kind, message.tokenSecret, message.externalChat, message.externalUser, match.id);
    this.deps.db
      .prepare('UPDATE channel_links SET external_chat = ?, external_user = ?, external_label = ?, pair_hash = NULL, pair_expires = NULL, pair_failures = 0 WHERE id = ?')
      .run(message.externalChat, message.externalUser, (message.userLabel ?? '').slice(0, 80) || null, match.id);
    this.deps.changed();
    await this.reply(match, message.externalChat, `เชื่อมกับแชต "${this.deps.chatTitle(match.chat_id)}" ของ Mimi แล้ว · พิมพ์ได้เลย · เลิกเชื่อมด้วย /unpair (Slack ใช้ !unpair)`);
  }

  private target(id: number): Row | undefined {
    const link = this.row(id);
    return link?.enabled && link.external_chat !== null ? link : undefined;
  }

  /** A turn of this link stopped at a permission question. Only the app answers it. */
  waitingForPermission(id: number, tool: string): void {
    const link = this.target(id);
    if (link) void this.reply(link, link.external_chat!, `⏳ รอคุณอนุญาตในแอป Mimi: ${tool} (อนุญาตจากช่องนี้ไม่ได้)`);
  }

  /** The turn of a message of this link is over. */
  turnFinished(id: number, replies: Array<{ agent: string; text: string }>, error?: string): void {
    this.waiting.set(id, Math.max(0, (this.waiting.get(id) ?? 1) - 1));
    const link = this.target(id);
    if (!link) return;
    const spoken = replies.filter((reply) => reply.text.trim() !== '');
    const many = new Set(spoken.map((reply) => reply.agent)).size > 1;
    for (const reply of spoken) void this.reply(link, link.external_chat!, many ? `${reply.agent}: ${reply.text}` : reply.text);
    if (error) void this.reply(link, link.external_chat!, `เกิดข้อผิดพลาด: ${error}`);
    else if (spoken.length === 0) void this.reply(link, link.external_chat!, '(ไม่มีข้อความตอบ ดูรายละเอียดในแอป Mimi)');
  }
}
