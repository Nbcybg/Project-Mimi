import { createHash } from 'node:crypto';
import fs from 'node:fs/promises';
import path from 'node:path';
import { defineTool, type ToolContext } from '@mimi/shared';
import { z } from 'zod';
import { sharedFolder, transfersFolder } from './isolation.ts';
import { resolveAllowedPath } from './path-guard.ts';

/**
 * The two halves of handing a file from one agent to another, run on the machine that has the
 * files. The core calls them and keeps the manifest (owner, size, SHA-256) in its database,
 * where no agent can write. These tools are internal: agents use share_file and receive_file.
 */

export const MAX_SHARED_BYTES = 100 * 1024 * 1024;
const TRANSFER_ID = z.string().regex(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/);
const FILE_NAME = z
  .string()
  .min(1)
  .max(255)
  .refine((name) => name !== '.' && name !== '..' && !/[\\/\0]/.test(name), 'a file name, without folders');

const sha256 = (data: Buffer) => createHash('sha256').update(data).digest('hex');
const sharedOf = (context: ToolContext) => context.sharedDir ?? sharedFolder(context.allowedDirs[0] ?? process.cwd());

async function readShareable(file: string): Promise<Buffer> {
  const stat = await fs.stat(file);
  if (!stat.isFile()) throw new Error(`"${path.basename(file)}" is not a file.`);
  if (stat.size > MAX_SHARED_BYTES) throw new Error(`"${path.basename(file)}" is larger than ${MAX_SHARED_BYTES / 1048576} MB.`);
  return fs.readFile(file);
}

export const sharePublishTool = defineTool({
  name: 'share_publish',
  description: 'Internal: copy a file into the shared folder and report its size and SHA-256.',
  risk: 'write',
  target: 'pc',
  inputSchema: z.object({ path: z.string().min(1), transfer: TRANSFER_ID }),
  summarize: (input) => `Put a copy of ${input.path} in the shared folder`,
  async execute(input, context) {
    if (context.allowedDirs.length === 0) throw new Error('No folders are allowed on this machine.');
    const source = resolveAllowedPath(input.path, [...context.allowedDirs, ...(context.readOnlyDirs ?? [])], context.allowedDirs[0]);
    // The bytes read once are both what is hashed and what is written.
    const data = await readShareable(source);
    const folder = path.join(transfersFolder(sharedOf(context)), input.transfer);
    await fs.mkdir(folder); // fails if it is there: a transfer is never written over
    const copy = path.join(folder, path.basename(source));
    await fs.writeFile(copy, data, { flag: 'wx' });
    return JSON.stringify({ name: path.basename(source), path: copy, size: data.length, sha256: sha256(data) });
  },
});

export const shareFetchTool = defineTool({
  name: 'share_fetch',
  description: 'Internal: copy a handed-over file, only if its SHA-256 is the one in the manifest.',
  risk: 'write',
  target: 'pc',
  inputSchema: z.object({
    transfer: TRANSFER_ID,
    name: FILE_NAME,
    sha256: z.string().regex(/^[0-9a-f]{64}$/),
    save_as: z.string().min(1).optional(),
  }),
  summarize: (input) => `Take the shared file ${input.name}${input.save_as ? ` as ${input.save_as}` : ''}`,
  async execute(input, context) {
    const shared = sharedOf(context);
    const stored = resolveAllowedPath(path.join('transfers', input.transfer, input.name), [shared]);
    let data: Buffer;
    try {
      data = await readShareable(stored);
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
      throw new Error(`E-VERIFY: "${input.name}" is not in the shared folder of this machine any more (it was removed, or it was shared on another machine).`);
    }
    const found = sha256(data);
    if (found !== input.sha256) {
      throw new Error(`E-VERIFY: "${input.name}" changed after it was shared (expected SHA-256 ${input.sha256}, found ${found}). Nothing was copied.`);
    }
    const target = resolveAllowedPath(input.save_as ?? path.join('received', input.transfer.slice(0, 8), input.name), context.allowedDirs);
    await fs.mkdir(path.dirname(target), { recursive: true });
    try {
      // The verified bytes themselves are written, so nothing can be swapped in between.
      await fs.writeFile(target, data, { flag: 'wx' });
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code === 'EEXIST') throw new Error(`"${target}" already exists; give another save_as.`);
      throw error;
    }
    return JSON.stringify({ path: target, size: data.length, sha256: found });
  },
});

export const shareTools = [sharePublishTool, shareFetchTool];
