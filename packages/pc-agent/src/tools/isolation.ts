import fs from 'node:fs';
import path from 'node:path';
import type { FolderGrant } from '@mimi/shared';
import { resolveAllowedPath } from './path-guard.ts';

/**
 * Per-agent folders. NOT a sandbox: it limits what Mimi's file tools will open, and nothing
 * else. A shell command is not held by it (its working folder is only where it starts).
 *
 * A private agent starts with its own folder only. The shared folder (read only) and project
 * folders are added one by one. For a private agent the file tools see: its own (`<base>/mimi-workspaces/Agents/<agent>`) and the shared one
 * (`<base>/mimi-workspaces/Shared`), where `<base>` is the machine's first allowed folder.
 * Each machine works these out for itself: the core never sends a path.
 *
 * The folder name `mimi-workspaces` matters: the user folder already has `agents/` (the agent
 * definitions), and Windows does not tell `Agents` from `agents`.
 */
export const WORKSPACES_DIR = 'mimi-workspaces';

/**
 * Every tool on the machine a confined agent may use. Each one reaches files only through the
 * folder check, and starts no program that could read elsewhere. Anything not named here is
 * refused, so a tool added later stays off until someone has checked it. Left out on purpose:
 * shells; git that changes anything (a repository's hooks and settings run programs; reading is
 * CONFINED_GIT_TOOLS below); ffmpeg (a playlist names other files); the browser, screen,
 * clipboard and app control (they act on the whole computer).
 */
export const CONFINED_PC_TOOLS: ReadonlySet<string> = new Set([
  'read_file',
  'write_file',
  'edit_file',
  'apply_patch',
  'grep',
  'find_files',
  'find_symbols',
  'list_dir',
  'file_info',
  'make_dir',
  'move_path',
  'copy_path',
  'delete_path',
  'organize_files',
  'undo_organize',
  'pdf_merge',
  'pdf_split',
  'pdf_delete_pages',
  'pdf_rotate',
  'statement_read',
  // Used by share_file / receive_file in the core.
  'share_publish',
  'share_fetch',
]);

/**
 * Reading a repository: for a confined agent with a working folder, on that repository only,
 * with everything in git's settings that starts a program switched off (git-confined.ts).
 */
export const CONFINED_GIT_TOOLS: ReadonlySet<string> = new Set(['git_status', 'git_diff', 'git_log']);

/**
 * The command tools a private agent gets when its shell policy allows commands. The folders do
 * not hold them: a command can `cd ..`, use a full path, and read whatever this account can.
 */
export const PRIVATE_SHELL_TOOLS: ReadonlySet<string> = new Set(['run_shell', 'shell_output', 'shell_stop']);

const AGENT_FOLDER = /^[a-z][a-z0-9_-]*$/;
/** Names Windows treats as devices, not files. */
const DEVICE_NAME = /^(con|prn|aux|nul|com\d|lpt\d)$/;

export function isAgentFolderName(name: string): boolean {
  return AGENT_FOLDER.test(name) && !DEVICE_NAME.test(name);
}

const sameFolder = (a: string, b: string) =>
  process.platform === 'win32' ? a.toLowerCase() === b.toLowerCase() : a === b;

/**
 * Creates `segments` under `base` and proves each is a real folder. A link or junction put in
 * the place of one (by an agent that can run commands, say) would move the fence with it.
 */
function realFolder(base: string, segments: string[]): string {
  fs.mkdirSync(base, { recursive: true });
  let current = fs.realpathSync.native(base);
  for (const segment of segments) {
    const next = path.join(current, segment);
    try {
      fs.mkdirSync(next);
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code !== 'EEXIST') throw error;
    }
    const stat = fs.lstatSync(next);
    if (!stat.isDirectory() || !sameFolder(fs.realpathSync.native(next), next)) {
      throw new Error(`"${next}" must be an ordinary folder, but it is a link or a file. Remove it, then try again.`);
    }
    current = next;
  }
  return current;
}

export function sharedFolder(base: string): string {
  return realFolder(path.resolve(base), [WORKSPACES_DIR, 'Shared']);
}

export function agentFolder(base: string, agent: string): string {
  if (!isAgentFolderName(agent)) throw new Error(`"${agent}" cannot have a folder of its own: pick another agent name.`);
  return realFolder(path.resolve(base), [WORKSPACES_DIR, 'Agents', agent]);
}

/**
 * The tools known never to write a file: only these see the read-only folders. Every other
 * tool gets the writable folders alone, so a new or unchecked one cannot write where the
 * agent may only read. (copy_path and share_publish also read their source from them.)
 */
export const READ_ONLY_CAPABLE_TOOLS: ReadonlySet<string> = new Set([
  'read_file',
  'grep',
  'find_files',
  'find_symbols',
  'list_dir',
  'file_info',
  'statement_read',
  'send_file',
  'read_document',
  'gallery_add',
]);

export interface Confinement {
  /** Folders the agent may read and write. The first is where relative paths start: its working folder, else its own. */
  allowedDirs: string[];
  /** The working folder as this machine has it, when it has one and can give it. */
  working?: string;
  /** Folders it may read only. */
  readOnlyDirs: string[];
  /** Where hand-overs go through (share_file); reading it directly needs the grant. */
  sharedDir: string;
  /** Grants this machine cannot give, each with the reason. They are not in the lists above. */
  problems: string[];
}

export interface Grants {
  /** This machine's ALLOWED_DIRS: every granted folder must be inside one of them. */
  allowedDirs?: string[];
  sharedRead?: boolean;
  folders?: FolderGrant[];
  /** Where the agent's relative paths start; read and write. */
  workingFolder?: string;
}

function overlapping(a: string, b: string): boolean {
  return isInside(a, b) || isInside(b, a);
}

function isInside(child: string, parent: string): boolean {
  const fold = (value: string) => (process.platform === 'win32' ? value.toLowerCase() : value);
  const relative = path.relative(fold(parent), fold(child));
  return relative === '' || (relative !== '..' && !relative.startsWith(`..${path.sep}`) && !path.isAbsolute(relative));
}

/**
 * Why a folder cannot be a project folder: the agents' own folders live under the machine's first allowed
 * folder, so that folder itself (or one holding or inside them) would reach all of them.
 */
export function workspacesProblem(folder: string, base: string): string | undefined {
  let root = path.resolve(base);
  try {
    root = fs.realpathSync.native(root);
  } catch {
    // Not made yet: the written path is what there is to compare.
  }
  return overlapping(folder, path.join(root, WORKSPACES_DIR)) ? `it would reach agents' own folders (${WORKSPACES_DIR}); choose a project folder` : undefined;
}

/** The folder is above the agents' own folders, not one of them or inside one. */
function holdsWorkspaces(folder: string, base: string): boolean {
  let root = path.resolve(base);
  try {
    root = fs.realpathSync.native(root);
  } catch {
    // Not made yet: the written path is what there is to compare.
  }
  return !isInside(folder, path.join(root, WORKSPACES_DIR));
}

/**
 * Narrow only: whoever asks, a granted folder must exist inside this machine's own allowed
 * folders, and must not reach any agent's private folder. `mayHoldWorkspaces` is for an agent that is
 * not confined: it may use every allowed folder anyway, so its working folder may be the top one (often
 * the only one allowed), just not a folder inside the agents' own.
 */
export function checkGrant(base: string, grant: FolderGrant, allowedDirs: string[], mayHoldWorkspaces = false): { folder: string } | { problem: string } {
  const named = String(grant?.path ?? '');
  const refuse = (why: string) => ({ problem: `"${named}": ${why}` });
  if (!path.isAbsolute(named)) return refuse('give the full path');
  let folder: string;
  try {
    folder = resolveAllowedPath(named, allowedDirs);
  } catch {
    return refuse('it is not inside the folders this computer allows');
  }
  try {
    if (!fs.statSync(folder).isDirectory()) return refuse('it is not a folder');
  } catch {
    return refuse('it does not exist on this computer');
  }
  const problem = workspacesProblem(folder, base);
  if (problem && !(mayHoldWorkspaces && holdsWorkspaces(folder, base))) return refuse(problem);
  return { folder };
}

export function confine(base: string, agent: string, grants: Grants = {}): Confinement {
  const own = agentFolder(base, agent);
  const shared = sharedFolder(base);
  const result: Confinement = { allowedDirs: [own], readOnlyDirs: grants.sharedRead ? [shared] : [], sharedDir: shared, problems: [] };
  const taken: string[] = [];
  if (grants.workingFolder) {
    const checked = checkGrant(base, { path: grants.workingFolder, access: 'write' }, grants.allowedDirs ?? [path.resolve(base)]);
    if ('problem' in checked) {
      result.problems.push(checked.problem);
    } else {
      result.working = checked.folder;
      result.allowedDirs.unshift(checked.folder);
      taken.push(checked.folder);
    }
  }
  for (const grant of (grants.folders ?? []).filter((entry) => entry.path !== grants.workingFolder)) {
    const checked = checkGrant(base, grant, grants.allowedDirs ?? [path.resolve(base)]);
    if ('problem' in checked) {
      result.problems.push(checked.problem);
    } else if (taken.some((other) => overlapping(other, checked.folder))) {
      // A read-only folder inside a writable one would not be read only.
      result.problems.push(`"${grant.path}": it overlaps another granted folder`);
    } else {
      taken.push(checked.folder);
      (grant.access === 'write' ? result.allowedDirs : result.readOnlyDirs).push(checked.folder);
    }
  }
  return result;
}

/** Inputs that name a file a tool changes. */
const WRITTEN_INPUTS = ['path', 'to', 'output', 'save_as', 'from', 'folder', 'patches'];
/** A path segment as Windows would take it: no trailing dots or spaces, no stream suffix, any case. */
const segmentName = (segment: string) => segment.split(':')[0]!.replace(/[. ]+$/, '').toLowerCase();

/** True for a path in, or at, a `.git` folder. */
export function isInsideGitFolder(target: string): boolean {
  return target.split(/[\\/]/).some((segment) => segmentName(segment) === '.git');
}

/**
 * A repository's `.git` holds hooks and settings that run programs the next time the user uses
 * git. A confined agent may read it and never writes into it, even in a folder it may write.
 */
export function gitWriteRefusal(tool: string, input: unknown, folders: Pick<Confinement, 'allowedDirs' | 'readOnlyDirs'>): string | null {
  if (READ_ONLY_CAPABLE_TOOLS.has(tool) || !input || typeof input !== 'object') return null;
  const given = input as Record<string, unknown>;
  const named = WRITTEN_INPUTS.flatMap((key) => {
    // These two read their source and write elsewhere.
    if ((tool === 'copy_path' && key === 'from') || (tool === 'share_publish' && key === 'path')) return [];
    const value = given[key];
    if (typeof value === 'string') return [value];
    return Array.isArray(value) ? value.map((entry) => String((entry as { path?: unknown })?.path ?? '')) : [];
  });
  for (const value of named.filter(Boolean)) {
    let target: string;
    try {
      target = resolveAllowedPath(value, [...folders.allowedDirs, ...folders.readOnlyDirs], folders.allowedDirs[0]);
    } catch {
      continue; // out of reach: the tool refuses it itself
    }
    if (isInsideGitFolder(target)) {
      return `"${value}" is inside a .git folder: it holds hooks and settings that run programs, so an agent with its own folder only reads it.`;
    }
  }
  return null;
}

/** The `allowedDirs` a tool of this name works with. */
export function foldersForTool(confinement: Pick<Confinement, 'allowedDirs' | 'readOnlyDirs'>, tool: string): string[] {
  return READ_ONLY_CAPABLE_TOOLS.has(tool) ? [...confinement.allowedDirs, ...confinement.readOnlyDirs] : confinement.allowedDirs;
}

/** `transfers/<id>` inside the shared folder, where handed-over files are kept. */
export function transfersFolder(shared: string): string {
  return realFolder(shared, ['transfers']);
}
