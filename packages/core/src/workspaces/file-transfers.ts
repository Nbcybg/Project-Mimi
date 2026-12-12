import { randomUUID } from 'node:crypto';
import { shareFetchTool, sharePublishTool } from '@mimi/pc-agent';
import { z } from 'zod';
import type { Db } from '../db/db.ts';
import { defineTool, type ToolContext, type ToolDefinition } from '../tools/registry.ts';

export interface FileTransfer {
  id: string;
  owner: string;
  recipient: string | null;
  name: string;
  size: number;
  sha256: string;
  note: string;
  location: 'core' | 'pc';
  traceId: string;
  createdAt: string;
}

export interface FileReceipt {
  transferId: string;
  agent: string;
  ok: boolean;
  detail: string;
  createdAt: string;
}

interface Row {
  id: string;
  owner: string;
  recipient: string | null;
  name: string;
  size: number;
  sha256: string;
  note: string;
  location: 'core' | 'pc';
  trace_id: string;
  created_at: string;
}

const toTransfer = ({ trace_id, created_at, ...row }: Row): FileTransfer => ({ ...row, traceId: trace_id, createdAt: created_at });
const LISTED = 50;

/** The manifest of handed-over files. */
export class FileTransferStore {
  private readonly db: Db;
  private readonly now: () => Date;

  constructor(db: Db, now: () => Date = () => new Date()) {
    this.db = db;
    this.now = now;
  }

  add(transfer: Omit<FileTransfer, 'createdAt'>): void {
    this.db
      .prepare('INSERT INTO file_transfers (id, owner, recipient, name, size, sha256, note, location, trace_id, created_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)')
      .run(transfer.id, transfer.owner, transfer.recipient, transfer.name, transfer.size, transfer.sha256, transfer.note, transfer.location, transfer.traceId, this.now().toISOString());
  }

  /** A transfer `agent` sent, was sent, or that is open to everyone. */
  visible(id: string, agent: string): FileTransfer | undefined {
    const row = this.db
      .prepare('SELECT * FROM file_transfers WHERE id = ? AND (owner = ? OR recipient = ? OR recipient IS NULL)')
      .get(id, agent, agent) as Row | undefined;
    return row && toTransfer(row);
  }

  list(agent: string): FileTransfer[] {
    const rows = this.db
      .prepare('SELECT * FROM file_transfers WHERE owner = ? OR recipient = ? OR recipient IS NULL ORDER BY created_at DESC, rowid DESC LIMIT ?')
      .all(agent, agent, LISTED) as Row[];
    return rows.map(toTransfer);
  }

  receipt(transferId: string, agent: string, ok: boolean, detail: string): void {
    this.db
      .prepare('INSERT INTO file_receipts (transfer_id, agent, ok, detail, created_at) VALUES (?, ?, ?, ?, ?)')
      .run(transferId, agent, ok ? 1 : 0, detail.slice(0, 500), this.now().toISOString());
  }

  receipts(transferId: string): FileReceipt[] {
    const rows = this.db.prepare('SELECT * FROM file_receipts WHERE transfer_id = ? ORDER BY id').all(transferId) as Array<{ transfer_id: string; agent: string; ok: number; detail: string; created_at: string }>;
    return rows.map((row) => ({ transferId: row.transfer_id, agent: row.agent, ok: row.ok === 1, detail: row.detail, createdAt: row.created_at }));
  }

  /** Follows a renamed agent. */
  renameAgent(from: string, to: string): void {
    this.db.prepare('UPDATE file_transfers SET owner = ? WHERE owner = ?').run(to, from);
    this.db.prepare('UPDATE file_transfers SET recipient = ? WHERE recipient = ?').run(to, from);
  }
}

export interface ShareToolDeps {
  store: FileTransferStore;
  /** Runs a tool where the agent's files are (the executor: this machine or the PC agent). */
  run: (tool: ToolDefinition<any>, input: unknown, context: ToolContext) => Promise<string>;
  location: () => 'core' | 'pc';
  agentNames: () => string[];
}

export const SHARE_TOOL_NAMES = ['share_file', 'shared_files', 'receive_file'] as const;

const describe = (transfer: FileTransfer) =>
  `${transfer.id} · "${transfer.name}" · ${transfer.size} bytes · from ${transfer.owner}${transfer.recipient ? ` to ${transfer.recipient}` : ' to everyone'} · ${transfer.createdAt} · SHA-256 ${transfer.sha256}${transfer.note ? ` · ${transfer.note}` : ''}`;

export function createShareTools(deps: ShareToolDeps): ToolDefinition<any>[] {
  const share = defineTool({
    name: 'share_file',
    description:
      'Hand a file to another agent: a copy goes into the shared folder and its owner, size and SHA-256 are recorded. Name the agent in "to" (or leave it out for any agent), then tell them the id this returns; they take it with receive_file. Everything in the shared folder can be read by every agent.',
    risk: 'write',
    target: 'core',
    inputSchema: z.object({
      path: z.string().min(1).describe('The file to hand over'),
      to: z.string().optional().describe('The agent it is for'),
      note: z.string().max(300).optional().describe('What it is'),
    }),
    summarize: (input) => `Share ${input.path}${input.to ? ` with ${input.to}` : ' with every agent'}`,
    async execute(input, context) {
      const recipient = input.to?.trim() || null;
      if (recipient && (recipient === context.agent || !deps.agentNames().includes(recipient))) {
        throw new Error(`"${recipient}" is not another agent.`);
      }
      const id = randomUUID();
      const location = deps.location();
      const stored = JSON.parse(await deps.run(sharePublishTool, { path: input.path, transfer: id }, context)) as { name: string; size: number; sha256: string };
      deps.store.add({ id, owner: context.agent, recipient, name: stored.name, size: stored.size, sha256: stored.sha256, note: input.note?.trim() ?? '', location, traceId: context.traceId });
      return `Shared "${stored.name}" (${stored.size} bytes, SHA-256 ${stored.sha256}). Transfer id: ${id}. ${recipient ? `Give ${recipient} this id` : 'Any agent can take it with this id'}: receive_file.`;
    },
  });

  const list = defineTool({
    name: 'shared_files',
    description: 'The files handed over by or to you (and those open to every agent), newest first, with their recorded owner, size and SHA-256.',
    risk: 'read',
    target: 'core',
    inputSchema: z.object({}),
    summarize: () => 'List shared files',
    async execute(_input, context) {
      const found = deps.store.list(context.agent);
      return found.length === 0 ? 'No shared files.' : found.map(describe).join('\n');
    },
  });

  const receive = defineTool({
    name: 'receive_file',
    description:
      'Take a shared file by its transfer id. The copy is made only if its SHA-256 still matches what was recorded when it was shared; by default it lands in received/ in your folder.',
    risk: 'write',
    target: 'core',
    inputSchema: z.object({ id: z.string().min(1), save_as: z.string().optional().describe('Where to put it (must not exist yet)') }),
    summarize: (input) => `Take shared file ${input.id.slice(0, 8)}${input.save_as ? ` as ${input.save_as}` : ''}`,
    async execute(input, context) {
      const transfer = deps.store.visible(input.id.trim(), context.agent);
      if (!transfer) throw new Error(`No shared file "${input.id}" for you.`);
      try {
        const taken = JSON.parse(
          await deps.run(shareFetchTool, { transfer: transfer.id, name: transfer.name, sha256: transfer.sha256, ...(input.save_as?.trim() ? { save_as: input.save_as.trim() } : {}) }, context),
        ) as { path: string; size: number };
        deps.store.receipt(transfer.id, context.agent, true, taken.path);
        return `Verified and saved "${transfer.name}" from ${transfer.owner} to ${taken.path} (${taken.size} bytes, SHA-256 matches).`;
      } catch (error) {
        deps.store.receipt(transfer.id, context.agent, false, (error as Error).message);
        throw error;
      }
    },
  });

  return [share, list, receive] as ToolDefinition<any>[];
}
