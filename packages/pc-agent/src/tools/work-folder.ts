import fs from 'node:fs/promises';
import path from 'node:path';
import { defineTool } from '@mimi/shared';
import { z } from 'zod';
import { workspacesProblem } from './isolation.ts';
import { resolveProjectPath } from './path-guard.ts';

/**
 * The work folder of a coding job, checked and made on the computer that will hold it. The core may be
 * on another machine, so it cannot look at the disk itself. Internal tools: no agent sees them.
 */

/** The folder as this computer sees it, or the reason it cannot be used. */
export interface WorkFolderState {
  path: string;
  exists: boolean;
  /** True when it is a folder with nothing in it (or does not exist yet). */
  empty: boolean;
  /** Why an unattended job cannot work there (sessions of the user's own still may be made). */
  noJob?: string;
}

const MAX_FILE_BYTES = 256 * 1024;

async function inspect(requested: string, allowedDirs: string[], projectRoots: string[] | undefined): Promise<WorkFolderState> {
  const text = requested.trim();
  if (!text) throw new Error('A work folder needs a path.');
  // A relative path would start from some allowed folder of this computer, which is not what was meant.
  if (!path.isAbsolute(text)) throw new Error(`The folder "${text}" must be a full path on that computer.`);
  let resolved: string;
  try {
    resolved = resolveProjectPath(text, allowedDirs, projectRoots);
  } catch {
    throw new Error(`The folder "${text}" is not inside the folders Mimi may work in (${allowedDirs.join('; ') || 'none'}).`);
  }
  // Said now, so a job is not confirmed for a folder the PC then refuses to work in.
  const reaches = allowedDirs[0] ? workspacesProblem(resolved, allowedDirs[0]) : undefined;
  const noJob = reaches ? { noJob: `${reaches}; a new folder inside it works` } : {};
  try {
    const stat = await fs.stat(resolved);
    if (!stat.isDirectory()) throw new Error(`"${text}" is a file, not a folder.`);
    return { path: resolved, exists: true, empty: (await fs.readdir(resolved)).length === 0, ...noJob };
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
    return { path: resolved, exists: false, empty: true, ...noJob };
  }
}

export const folderCheckTool = defineTool({
  name: 'folder_check',
  description: 'Internal: check a work folder on this computer.',
  risk: 'read',
  target: 'pc',
  inputSchema: z.object({ folder: z.string().min(1) }),
  summarize: (input) => `Check the folder ${input.folder}`,
  async execute(input, context) {
    return JSON.stringify(await inspect(input.folder, context.allowedDirs, context.projectRoots));
  },
});

export const folderPrepareTool = defineTool({
  name: 'folder_prepare',
  description: 'Internal: create a work folder and its plan file.',
  risk: 'write',
  target: 'pc',
  inputSchema: z.object({
    folder: z.string().min(1),
    /** Written as PLAN.md in the folder. */
    plan: z.string().max(MAX_FILE_BYTES).optional(),
  }),
  summarize: (input) => `Create the work folder ${input.folder}${input.plan !== undefined ? ' with PLAN.md' : ''}`,
  async execute(input, context) {
    const state = await inspect(input.folder, context.allowedDirs, context.projectRoots);
    await fs.mkdir(state.path, { recursive: true });
    if (input.plan !== undefined) {
      const file = path.join(state.path, 'PLAN.md');
      const old = await fs.readFile(file, 'utf8').catch(() => undefined);
      // An older plan that differs is kept beside the new one: it may be the owner's own text.
      if (old !== undefined && old !== input.plan) {
        const stamp = new Date().toISOString().replace(/[-:]/g, '').slice(0, 15);
        await fs.writeFile(path.join(state.path, `PLAN.${stamp}.md`), old, 'utf8');
      }
      await fs.writeFile(file, input.plan, 'utf8');
    }
    return JSON.stringify({ ...state, exists: true, empty: false });
  },
});

export const workFolderTools = [folderCheckTool, folderPrepareTool];
