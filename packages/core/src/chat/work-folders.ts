import path from 'node:path';
import { folderCheckTool, folderPrepareTool, type WorkFolderState } from '@mimi/pc-agent';
import type { ToolContext } from '../tools/registry.ts';
import { PC_OFFLINE, type PcLink } from '../tools/executor.ts';
import { CodeSessionError } from './code-session-store.ts';

export interface WorkFoldersOptions {
  pc?: PcLink;
  /** The core runs on the user's own computer and works on its disk when no PC agent is connected. */
  localPcTools: boolean;
  allowedDirs: string[];
  projectRoots?: string[];
}

/**
 * The folders coding work happens in. They live on the computer the code tools run on: the PC agent's
 * when one is connected (the core may be on another machine and cannot see that disk), else this one.
 */
export class WorkFolders {
  private readonly options: WorkFoldersOptions;

  constructor(options: WorkFoldersOptions) {
    this.options = options;
  }

  /** Where the folders are, and which folders may be used there. */
  place(): { where: 'pc' | 'core' | 'offline'; allowedDirs: string[] } {
    if (this.options.pc?.online) return { where: 'pc', allowedDirs: this.options.pc.allowedDirs };
    if (this.options.localPcTools) {
      return { where: 'core', allowedDirs: this.options.projectRoots?.length ? this.options.projectRoots : this.options.allowedDirs };
    }
    return { where: 'offline', allowedDirs: [] };
  }

  /** An existing folder as the code tools will see it; anything else is told at once. */
  async existing(requested: string, thread = 'code-folders'): Promise<string> {
    const state = await this.run(folderCheckTool.name, { folder: requested.trim() }, thread);
    if (!state.exists) throw new CodeSessionError(`The folder "${requested.trim()}" does not exist`);
    return state.path;
  }

  /** The state of a folder that may not exist yet. */
  check(requested: string, thread = 'code-folders'): Promise<WorkFolderState> {
    return this.run(folderCheckTool.name, { folder: requested.trim() }, thread);
  }

  /** Makes the folder (and PLAN.md in it when `plan` is given). A write: the PC asks unless the user just approved it. */
  prepare(requested: string, plan: string | undefined, context: Pick<ToolContext, 'traceId' | 'thread' | 'agent'>): Promise<WorkFolderState> {
    return this.run(folderPrepareTool.name, { folder: requested.trim(), ...(plan === undefined ? {} : { plan }) }, context.thread, context);
  }

  private async run(tool: string, input: unknown, thread: string, from?: Pick<ToolContext, 'traceId' | 'thread' | 'agent'>): Promise<WorkFolderState> {
    const context: ToolContext = {
      traceId: from?.traceId ?? 'code-folders',
      thread,
      agent: from?.agent ?? 'code',
      allowedDirs: this.options.allowedDirs,
      ...(this.options.projectRoots?.length ? { projectRoots: this.options.projectRoots } : {}),
    };
    if (!(input as { folder: string }).folder) throw new CodeSessionError('A session needs a folder');
    try {
      let output: string;
      if (this.options.pc?.online) output = await this.options.pc.execute(tool, input, context);
      else if (this.options.localPcTools) {
        const definition = tool === folderPrepareTool.name ? folderPrepareTool : folderCheckTool;
        output = await definition.execute(definition.inputSchema.parse(input) as never, context);
      } else throw new Error(PC_OFFLINE);
      return JSON.parse(output) as WorkFolderState;
    } catch (error) {
      throw new CodeSessionError((error as Error).message);
    }
  }
}

/** Splits on both separators: a Windows path may be handled by a core that runs on Linux. */
const parts = (folder: string): string[] => folder.split(/[\\/]+/).filter(Boolean);
const windowsStyle = (folder: string): boolean => /^[a-z]:[\\/]|^\\\\/i.test(folder);

/** True when `child` is `folder` or inside it, whichever system the two paths come from. */
export function insideFolder(child: string, folder: string): boolean {
  const fold = (value: string) => (windowsStyle(folder) ? value.toLowerCase() : value);
  const a = parts(path.posix.normalize(child.replace(/\\/g, '/'))).map(fold);
  const b = parts(path.posix.normalize(folder.replace(/\\/g, '/'))).map(fold);
  return b.length <= a.length && b.every((part, index) => a[index] === part);
}

/** The last name of a folder path of either system. */
export const folderName = (folder: string): string => parts(folder).pop() ?? folder;
