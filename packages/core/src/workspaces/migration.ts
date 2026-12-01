import path from 'node:path';
import type { FolderGrant, WorkflowView, WorkspaceMigrationResult, WorkspacePreviewView } from '@mimi/shared';
import { WORKSPACES_DIR } from '@mimi/pc-agent';
import { type AgentDefinition, type ShellPolicy, shellPolicyOf } from '../agents/loader.ts';
import { adapterByProvider } from '../providers/runtimes/adapters.ts';
import type { ModelService } from '../providers/routing.ts';
import type { ToolDefinition } from '../tools/registry.ts';
import { settingsRefusal } from './agent-workspaces.ts';

/**
 * Giving an agent a folder of its own changes where its relative paths point, so work that
 * ran yesterday can stop working. An agent that exists is therefore never moved silently:
 * the user sees what would change and asks for it. A new agent is always private unless the
 * user (or whatever defines it) says otherwise: nothing here guesses for them.
 */

export interface ImpactDeps {
  tool(name: string): ToolDefinition | undefined;
  expand?(name: string): string[] | undefined;
  models: Pick<ModelService, 'resolve'>;
}

export interface PrivateImpact {
  /** Reasons the agent cannot have a folder of its own at all. */
  blockers: string[];
  /** Tools it lists that would be off. */
  lostTools: Array<{ name: string; reason: string }>;
}

function runsOnCli(agent: AgentDefinition, models: ImpactDeps['models']): boolean {
  try {
    return adapterByProvider(models.resolve('chat', agent.models).provider) !== undefined;
  } catch {
    return false; // a model that cannot be resolved fails on its own, with its own message
  }
}

export function privateImpact(agent: AgentDefinition, shell: ShellPolicy, deps: ImpactDeps): PrivateImpact {
  const blockers: string[] = [];
  if (agent.overseerPowers) blockers.push('มีอำนาจ AI Overseer ซึ่งแก้ไฟล์ agent ได้ รวมถึงของตัวเอง');
  if (runsOnCli(agent, deps.models)) blockers.push('ใช้ CLI runtime เป็นโมเดล ซึ่งอ่านเขียนไฟล์ตามกฎของ CLI เอง');
  const names = [...new Set(agent.tools.flatMap((name) => deps.expand?.(name) ?? [name]))];
  const lostTools = names.flatMap((name) => {
    const tool = deps.tool(name);
    const reason = tool && settingsRefusal({ private: true, shell, ...(agent.workingFolder ? { workingFolder: agent.workingFolder } : {}) }, tool);
    return reason ? [{ name, reason }] : [];
  });
  return { blockers, lostTools };
}

/** Why this definition cannot have a folder of its own, and what to do about it; null when it can. */
export function privateBlock(agent: AgentDefinition, deps: ImpactDeps): string | null {
  const { blockers } = privateImpact(agent, shellPolicyOf({ ...agent, workspace: 'private' }), deps);
  return blockers.length > 0 ? `"${agent.name}" cannot have a folder of its own: ${blockers.join(' · ')}` : null;
}

/** What a user does when they do want an agent on all allowed folders: only they can say so. */
export const CHOOSE_SHARED = 'Mimi จะไม่ใช้โฟลเดอร์รวมให้เอง: ถ้าต้องการ ให้เลือก "ใช้โฟลเดอร์ที่อนุญาตทั้งหมด" เอง (privateWorkspace: false)';

// ---------- the preview ----------

/** Tool name -> the inputs that name files. */
const PATH_INPUTS: Record<string, string[]> = {
  read_file: ['path'],
  write_file: ['path'],
  edit_file: ['path'],
  apply_patch: ['patches'],
  move_path: ['from', 'to'],
  copy_path: ['from', 'to'],
  send_file: ['path'],
  read_document: ['path'],
  gallery_add: ['path'],
  statement_read: ['path'],
  pdf_merge: ['files', 'output'],
  pdf_split: ['path', 'output'],
  pdf_delete_pages: ['path', 'output'],
  pdf_rotate: ['path', 'output'],
};
const MAX_HISTORY = 2000;
const MAX_FILES = 100;
const CHAT_FILE_ID = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i;

function strings(value: unknown): string[] {
  if (typeof value === 'string') return [value];
  if (Array.isArray(value)) return value.flatMap((entry) => (typeof entry === 'string' ? [entry] : strings((entry as { path?: unknown })?.path)));
  return [];
}

/** The paths an agent's stored tool calls named, newest first. */
export function pathsUsed(contents: string[]): string[] {
  const found = new Set<string>();
  for (const stored of contents) {
    let parts: unknown;
    try {
      parts = JSON.parse(stored);
    } catch {
      continue;
    }
    if (!Array.isArray(parts)) continue;
    for (const part of parts as Array<{ type?: string; toolName?: string; input?: Record<string, unknown> }>) {
      if (part?.type !== 'tool-call' || !part.toolName) continue;
      for (const key of PATH_INPUTS[part.toolName] ?? []) {
        for (const value of strings(part.input?.[key])) if (value.trim()) found.add(value.trim());
      }
    }
  }
  return [...found];
}

/** The path module of the machine a folder is on (the PC may not be the core's system). */
const flavour = (folder: string) => (folder.includes('\\') ? path.win32 : path.posix);

/**
 * Where a path an agent used points, seen from the old working folder: `inside` it (so the
 * same words will mean a file in the new folder), or `outside` it.
 */
export function placeOf(value: string, base: string): { inside: string } | { outside: string } | null {
  const paths = flavour(base);
  const relative = paths.isAbsolute(value) ? paths.relative(base, value) : paths.normalize(value);
  if (relative === '' || relative === '.') return null;
  if (relative === '..' || relative.startsWith(`..${paths.sep}`) || paths.isAbsolute(relative)) return { outside: value };
  const clean = relative.split(paths.sep).join('/');
  return clean === WORKSPACES_DIR || clean.startsWith(`${WORKSPACES_DIR}/`) ? null : { inside: clean };
}

function workflowPaths(workflows: WorkflowView[]): Array<{ workflow: string; node: string; path: string }> {
  return workflows.flatMap((workflow) =>
    workflow.nodes.flatMap((node) => {
      const config = node.config as Record<string, unknown>;
      const input = (config.input ?? {}) as Record<string, unknown>;
      const values =
        node.type === 'file'
          ? [config.path, config.destination]
          : node.type === 'extract_file'
            ? [config.path]
            : node.type === 'chat'
              ? String(config.files ?? '').split('\n').filter((line) => !CHAT_FILE_ID.test(line))
              : node.type === 'tool'
                ? [input.path, input.from, input.to, input.output]
                : [];
      return values
        .filter((value): value is string => typeof value === 'string' && value.trim() !== '')
        .map((value) => ({ workflow: workflow.name, node: node.title || node.id, path: value.trim() }));
    }),
  );
}

/** Is this full path inside one of the folders the agent is given? */
function granted(value: string, grants: FolderGrant[], paths: path.PlatformPath): boolean {
  if (!paths.isAbsolute(value)) return false;
  return grants.some((grant) => {
    const relative = paths.relative(grant.path, value);
    return relative === '' || (relative !== '..' && !relative.startsWith(`..${paths.sep}`) && !paths.isAbsolute(relative));
  });
}

export interface MigrationDeps extends ImpactDeps {
  agent(name: string): AgentDefinition;
  save(agent: AgentDefinition): void;
  /** Stored content of the agent's own messages, newest first. */
  history(agent: string, limit: number): string[];
  workflows(agent: string): WorkflowView[];
  /** The folder the agent's relative paths start from now, and every folder it can reach now. */
  now(): { base: string; folders: string[]; onPc: boolean };
  /** What is at `relative` under the working folder, on the machine the tools run on. */
  probe(agent: string, relative: string): Promise<'file' | 'folder' | 'missing'>;
  /** Copies inside the working folder, as the agent still unconfined. Throws when it cannot. */
  copy(agent: string, from: string, to: string): Promise<void>;
  /** Creates the folders on the core's machine (the PC agent makes its own at first use). */
  prepare(agent: string): void;
  /** Why these grants cannot be given on the machine that runs the tools; empty when they can. */
  grantProblems(grants: FolderGrant[]): string[];
}

/** What the user chose to add to the new folder. */
export interface Access {
  shell?: ShellPolicy;
  sharedRead?: boolean;
  folders?: FolderGrant[];
}

export async function previewMigration(deps: MigrationDeps, name: string, access: Access = {}): Promise<WorkspacePreviewView> {
  const agent = deps.agent(name);
  const chosen = access.shell ?? shellPolicyOf({ ...agent, workspace: 'private' });
  const sharedRead = access.sharedRead ?? agent.sharedFolder === 'read';
  const grants = access.folders ?? agent.folders ?? [];
  const impact = privateImpact(agent, chosen, deps);
  const badGrants = deps.grantProblems(grants);
  const { base, folders, onPc } = deps.now();
  const paths = flavour(base);
  const root = paths.join(base, WORKSPACES_DIR);
  const flows = workflowPaths(deps.workflows(name));
  const outside = new Set<string>();
  const inside = new Set<string>();
  for (const value of pathsUsed(deps.history(name, MAX_HISTORY))) {
    const place = placeOf(value, base);
    if (!place) continue;
    if ('inside' in place) inside.add(place.inside);
    else outside.add(place.outside);
  }
  const references = flows.map((reference) => {
    if (reference.path.includes('{{')) return { ...reference, effect: 'check' as const };
    const place = placeOf(reference.path, base);
    if (place && 'inside' in place) inside.add(place.inside);
    // A full path keeps working only inside a granted folder; a relative one will point into
    // the new folder (one that climbs out of the old folder stops working).
    // With a working folder already chosen, relative paths keep pointing where they did.
    if (agent.workingFolder && !paths.isAbsolute(reference.path)) return { ...reference, effect: 'works' as const };
    const reachable = agent.workingFolder ? [...grants, { path: agent.workingFolder, access: 'write' as const }] : grants;
    const effect = paths.isAbsolute(reference.path)
      ? granted(reference.path, reachable, paths)
        ? ('works' as const)
        : ('breaks' as const)
      : place && 'outside' in place
        ? ('breaks' as const)
        : ('moves' as const);
    return { ...reference, effect };
  });
  const files: string[] = [];
  for (const relative of agent.workingFolder ? [] : inside) {
    if (files.length >= MAX_FILES) break;
    if ((await deps.probe(name, relative)) !== 'missing') files.push(relative);
  }
  return {
    agent: name,
    alreadyPrivate: agent.workspace === 'private',
    shell: chosen,
    onPc,
    workingFolderNow: agent.workingFolder ?? base,
    workingFolderAfter: agent.workingFolder ?? paths.join(root, 'Agents', name),
    sharedFolder: paths.join(root, 'Shared'),
    lostFolders: folders,
    lostTools: impact.lostTools,
    blockers: [...impact.blockers, ...badGrants],
    sharedFolderRead: sharedRead,
    folders: grants,
    files: files.sort(),
    outside: [...outside].filter((value) => !granted(value, grants, paths)).sort().slice(0, MAX_FILES),
    workflows: references,
  };
}

/**
 * Copies the chosen files into the new folder, then switches the agent. Originals stay where
 * they are and nothing is written over. If any file cannot be copied the agent is left as it
 * was, so it never ends up half moved.
 */
export async function applyMigration(deps: MigrationDeps, name: string, copy: string[], access: Access = {}): Promise<WorkspaceMigrationResult> {
  const preview = await previewMigration(deps, name, access);
  if (preview.alreadyPrivate) throw new Error(`"${name}" already has its own folder.`);
  if (preview.blockers.length > 0) throw new Error(`"${name}" cannot have its own folder yet: ${preview.blockers.join(' · ')}`);
  const unknown = copy.filter((file) => !preview.files.includes(file));
  if (unknown.length > 0) throw new Error(`Not in the preview (look again): ${unknown.join(', ')}`);
  deps.prepare(name);
  const result: WorkspaceMigrationResult = { agent: name, switched: false, copied: [], kept: [], failed: [] };
  // Parents before what is inside them, so a folder and a file in it do not collide.
  for (const relative of [...new Set(copy)].sort()) {
    try {
      await deps.copy(name, relative, [WORKSPACES_DIR, 'Agents', name, relative].join('/'));
      result.copied.push(relative);
    } catch (error) {
      const message = (error as Error).message;
      if (/already exists/i.test(message)) result.kept.push(relative);
      else result.failed.push({ path: relative, error: message });
    }
  }
  if (result.failed.length > 0) return result;
  const current = deps.agent(name);
  const { sharedFolder: _sharedFolder, folders: _folders, ...rest } = current;
  deps.save({
    ...rest,
    workspace: 'private',
    ...(access.shell ? { shellPolicy: access.shell } : {}),
    ...(preview.sharedFolderRead ? { sharedFolder: 'read' as const } : {}),
    ...(preview.folders.length > 0 ? { folders: preview.folders } : {}),
  });
  result.switched = true;
  return result;
}
