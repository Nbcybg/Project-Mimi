import type { RiskLevel } from './tools.ts';

export interface PermissionRequest {
  id: string;
  traceId: string;
  /** The session thread, so a "allow for this session" grant covers exactly that conversation. */
  thread?: string;
  agent: string;
  tool: string;
  risk: RiskLevel;
  input: unknown;
  /** One-line human readable description of what the tool call will do. */
  summary: string;
  timeoutMs: number;
  /** When true the client offers only "this once" or deny; a grant would not be honoured. */
  noGrant?: boolean;
  /** When the tool asked (UTC ISO-8601), so the client can show the session it belongs to. */
  createdAt: string;
  /** The chat the question was asked in, when the server knows it (set when it is listed to a client). */
  chatId?: number;
  /** The Code session it was asked in, the same way (`welcome`, `code-history`). */
  codeId?: number;
}

export type PermissionDecision =
  | { allow: true; via: 'auto' | 'user' }
  | { allow: false; reason: 'denied' | 'timeout' | 'error' };

/**
 * How long an approval lasts: this one call, every call of the same tool family in this
 * task (trace), in this chat session, or until the user removes it (stored on the machine).
 */
export type PermissionScope = 'once' | 'task' | 'session' | 'always';

/**
 * How one agent treats every tool that would otherwise need the user's answer:
 * - ask:   the normal risk policy (the default)
 * - allow: run without asking (a tool that always asks, e.g. a vault secret, still does)
 * - deny:  never run it; read-only tools still work
 * - plan:  ask as usual, but the agent must say what it is about to do before it calls the tool
 * A per-tool allow / ask / deny in the agent's `permissions` beats this.
 */
export type AgentPermissionMode = 'ask' | 'allow' | 'deny' | 'plan';
export const AGENT_PERMISSION_MODES: readonly AgentPermissionMode[] = ['ask', 'allow', 'deny', 'plan'];

/**
 * Tools that are one family for "allow for this task" (also for a session and forever).
 * Approving the organizer also covers its undo, which only moves those same files back.
 * A tool that runs commands (`workspace_run`) is never in a family with tools that do not:
 * allowing a file to be written must not allow a command to run.
 */
const TOOL_FAMILIES: Record<string, string> = {
  organize_files: 'files.organize',
  undo_organize: 'files.organize',
  workspace_create: 'files.workspace',
  workspace_info: 'files.workspace',
  workspace_checkpoint: 'files.workspace',
  workspace_diff: 'files.workspace',
  workspace_undo: 'files.workspace',
  write_file: 'files.workspace',
  edit_file: 'files.workspace',
  photo_apply: 'media.photos',
  photo_undo: 'media.photos',
  photo_verify: 'media.photos',
  media_contact_sheet: 'media.photos',
  media_transform: 'media.photos',
  media_mux_cover: 'media.photos',
  image_crop: 'media.photos',
  image_rotate: 'media.photos',
  media_trim: 'media.video',
  media_subtitle: 'media.video',
  media_extract_audio: 'media.video',
  video_merge: 'media.video',
  pdf_merge: 'files.pdf',
  pdf_split: 'files.pdf',
  pdf_delete_pages: 'files.pdf',
  pdf_rotate: 'files.pdf',
  browser_open: 'browser.task',
  browser_upload: 'browser.task',
  browser_click: 'browser.task',
  browser_type: 'browser.task',
  browser_select: 'browser.task',
  browser_press: 'browser.task',
  browser_focus: 'browser.task',
  browser_wait: 'browser.task',
  browser_fill_secret: 'browser.secret',
  install_app: 'apps.install',
  statement_read: 'finance.statements',
  computer_observe: 'computer.desktop',
  computer_click: 'computer.desktop',
  computer_type: 'computer.desktop',
  computer_key: 'computer.desktop',
  computer_scroll: 'computer.desktop',
  computer_app: 'computer.desktop',
  computer_menu: 'computer.desktop',
  computer_wait: 'computer.desktop',
  computer_screenshot: 'computer.desktop',
  computer_highlight: 'computer.desktop',
};

export function toolFamily(tool: string): string {
  return TOOL_FAMILIES[tool] ?? tool;
}

/**
 * Tools whose calls are never covered by a task, session or forever grant: the user
 * must approve each one. Kept here so the permission gate sees it even when it only
 * knows the tool name.
 */
// `cli_switch_mode`: a CLI agent changing mode can turn its own permission questions off.
// The `code_*` tools hand work to a coding session from a chat: each one is confirmed on its own card.
// `open_side_session`: opening a side room is confirmed on its own card every time (no "never ask again").
const ALWAYS_ASK_TOOLS = new Set(['browser_fill_secret', 'cli_switch_mode', 'code_prepare_folder', 'code_start_session', 'code_send', 'code_start_job', 'code_resume_job', 'open_side_session']);
const MONEY_TOOLS = /_(refund_payment|create_payment_link|create_payout|transfer|send_payment)$/;
/** Lending the user's own signed-in browser is always a fresh "allow once", for every call. */
const BORROW_TOOLS = /^browser_borrow_/;
/**
 * Sending mail is confirmed every single time (owner decision 2026-12-01), even with an
 * "always allow" grant. Covers the built-in Gmail / Outlook / SMTP tools, connectors and
 * imported tools with the usual names. A custom tool or shell command with another name
 * cannot be recognised here and is out of scope until it declares what it sends.
 */
const EMAIL_SEND_TOOLS = new Set([
  'gmail_send',
  'gmail_reply',
  'outlook_send',
  'outlook_reply',
  'smtp_send',
  'smtp_reply',
  'send_email',
  'send_mail',
  'sendgrid_send_email',
]);
const EMAIL_SEND_PATTERN = /^(?:[a-z0-9]+_)?send_(?:email|mail)$/;

export function isAlwaysAskTool(tool: string): boolean {
  return ALWAYS_ASK_TOOLS.has(tool) || BORROW_TOOLS.test(tool) || MONEY_TOOLS.test(tool) || EMAIL_SEND_TOOLS.has(tool) || EMAIL_SEND_PATTERN.test(tool);
}

/** True when the confirmation must show the real recipient, subject, body and attachments. */
export function isEmailSendTool(tool: string): boolean {
  return EMAIL_SEND_TOOLS.has(tool) || EMAIL_SEND_PATTERN.test(tool);
}
