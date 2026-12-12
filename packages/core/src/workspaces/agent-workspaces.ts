import fs from 'node:fs';
import path from 'node:path';
import { agentFolder, checkGrant, confine, type Confinement, CONFINED_GIT_TOOLS, CONFINED_PC_TOOLS, foldersForTool, gitWriteRefusal, isAgentFolderName, PRIVATE_SHELL_TOOLS, sharedFolder, WORKSPACES_DIR } from '@mimi/pc-agent';
import type { FolderGrant } from '@mimi/shared';
import type { ShellPolicy } from '../agents/loader.ts';
import type { ToolExecutor } from '../tools/executor.ts';
import type { ToolContext, ToolDefinition } from '../tools/registry.ts';

/**
 * Two settings of an agent, applied in one place around the executor, so they hold for chat
 * turns, sub-agents, tasks and workflows alike:
 *
 * - `workspace: private`: Mimi's file tools open only the agent's own folder and the shared
 *   one, and tools that reach past them are off. The PC agent applies this again on its own
 *   machine. THIS IS NOT A SANDBOX: it limits tools, not processes.
 * - `shell_policy`: whether the agent may run commands. A folder never holds a command in
 *   (the working folder is only where it starts), so an agent that may run commands can reach
 *   whatever the computer's account can, private folder or not.
 *
 * An agent without a private folder still sees every allowed folder, private ones included.
 */

/** Core tools that would let a confined agent act outside its folder. */
const REFUSED_CORE_TOOLS: ReadonlySet<string> = new Set([
  // Writing workflows: a workflow runs later, unattended, with nodes of its own choosing.
  'workflow_save',
  'workflow_enable',
  'workflow_disable',
  'workflow_delete',
  // Drives the browser on the machine.
  'browser_fill_secret',
]);

type Judged = Pick<ToolDefinition, 'name' | 'risk' | 'target'> & { presetOf?: string };

/** A preset is judged by the tool it is made of, whatever it is called. */
const baseName = (tool: Judged) => tool.presetOf ?? tool.name;

/** Runs commands (or manages one that is running): what the shell policy is about. */
export function isCommandTool(tool: Judged): boolean {
  const name = baseName(tool);
  return tool.risk === 'shell' || PRIVATE_SHELL_TOOLS.has(name);
}

/** What `shell_policy: ask` asks about; reading the output of an approved command is not asked again. */
export const asksForCommand = (tool: Judged) => tool.risk === 'shell';

/** Why `tool` is off for an agent with a private folder, or null when it may use it. */
export function confinedRefusal(tool: Judged, commands = false, working = false): string | null {
  const name = baseName(tool);
  if (name.startsWith('mcp_')) return 'an MCP server reads files by its own rules';
  if (isCommandTool(tool)) {
    if (!commands) return 'its shell policy is off (a command is not held in by folders)';
    return tool.target === 'pc' && !PRIVATE_SHELL_TOOLS.has(name) ? 'it can reach outside the agent’s own folder' : null;
  }
  if (REFUSED_CORE_TOOLS.has(name)) return 'it can act outside the agent’s own folder';
  if (CONFINED_GIT_TOOLS.has(name)) return working ? null : 'it reads only the repository that is the agent’s working folder, and none is set';
  if (tool.target === 'pc' && !CONFINED_PC_TOOLS.has(name)) return 'it can reach outside the agent’s own folder';
  return null;
}

export interface WorkspaceSettings {
  private: boolean;
  shell: ShellPolicy;
  sharedRead?: boolean;
  folders?: FolderGrant[];
  workingFolder?: string;
  /** What the agent was made to work on; without a working folder, file tools do not run. */
  requiresFolder?: 'repo' | 'folder';
}

/** Said when an agent that needs a folder has none: never replaced by an empty or shared one. */
export const missingFolder = (agent: string, kind: 'repo' | 'folder') =>
  `E-WORKSPACE: "${agent}" works on ${kind === 'repo' ? 'a git repository' : 'a folder you choose'} and none is set. Choose it on the agent's page; Mimi does not use an empty folder or the first allowed folder instead.`;

/** Core tools that open or write files in the folders of the call (any PC tool may). */
const CORE_FILE_TOOLS: ReadonlySet<string> = new Set(['send_file', 'read_document', 'gallery_add', 'export_document', 'gmail_attachments', 'outlook_attachments']);

/** Searches that succeed with nothing: for a private agent that must not read as "there is no such file". */
const EMPTY_RESULT: Record<string, RegExp> = {
  find_files: /^No files found\./,
  grep: /^No matches/,
  find_symbols: /^No symbols/,
  list_dir: / is empty\.$/,
};
const OUT_OF_REACH = /outside the allowed folders|ENOENT|no such file or directory|does not exist|is not a folder|is not a file/i;

/**
 * Says where a private agent can look, whenever it could not find or open something: an empty
 * folder answers "not found" without failing, and the user would not know what to change.
 */
export function reachNote(agent: string, settings: WorkspaceSettings, problems: string[] = []): string {
  const places = [
    ...(settings.workingFolder ? [`${settings.workingFolder} (โฟลเดอร์ทำงาน อ่านและเขียน)`] : []),
    'โฟลเดอร์ของตัวเอง (อ่านและเขียน)',
    ...(settings.sharedRead ? ['Shared (อ่านอย่างเดียว)'] : []),
    ...(settings.folders ?? []).map((grant) => `${grant.path} (${grant.access === 'write' ? 'อ่านและเขียน' : 'อ่านอย่างเดียว'})`),
  ];
  const broken = problems.length > 0 ? ` โฟลเดอร์ที่ให้ไว้แต่ใช้ไม่ได้: ${problems.join('; ')}.` : '';
  return `[ขอบเขตของ agent "${agent}": เครื่องมือไฟล์เห็นเฉพาะ ${places.join(' · ')}.${broken} ถ้าไฟล์อยู่ที่อื่น ไม่ได้แปลว่าไม่มีไฟล์: บอกผู้ใช้ให้เพิ่มโฟลเดอร์ให้ agent นี้ (หน้า agent → โฟลเดอร์) หรือคัดลอกไฟล์เข้ามา]`;
}

/** Why `tool` is off under these settings, or null. */
export function settingsRefusal(settings: WorkspaceSettings, tool: Judged): string | null {
  if (settings.private) return confinedRefusal(tool, settings.shell !== 'off', Boolean(settings.workingFolder));
  return settings.shell === 'off' && isCommandTool(tool) ? 'its shell policy is off' : null;
}

export interface AgentWorkspacesOptions {
  /** The folder the workspaces live under: the first allowed folder, read at call time. */
  base: () => string;
  /** What the agent's definition says. Throws for an unknown or broken agent. */
  declared: (agent: string) => WorkspaceSettings;
  agentsDir: string;
  /** Every folder this machine allows; granted folders must be inside one. */
  allowedDirs: () => string[];
  /** True while file tools run on a connected PC (which checks grants itself). */
  pcOnline?: () => boolean;
  /** Folders no workspace may touch: agent definitions, keys and the database live there. */
  protectedDirs: string[];
}

function overlaps(a: string, b: string): boolean {
  const fold = (value: string) => (process.platform === 'win32' ? value.toLowerCase() : value);
  const real = (value: string) => {
    try {
      return fs.realpathSync.native(value);
    } catch {
      return path.resolve(value);
    }
  };
  const inside = (child: string, parent: string) => {
    const relative = path.relative(fold(parent), fold(child));
    return relative === '' || (!relative.startsWith('..') && !path.isAbsolute(relative));
  };
  return inside(real(a), real(b)) || inside(real(b), real(a));
}

export class AgentWorkspaces {
  private readonly options: AgentWorkspacesOptions;

  constructor(options: AgentWorkspacesOptions) {
    this.options = options;
  }

  private folderOf(agent: string): string {
    return path.join(this.options.base(), WORKSPACES_DIR, 'Agents', agent);
  }

  /**
   * When in doubt, the strictest: an agent file that cannot be read, or an agent that is gone
   * but left a private folder (a task resumed after the agent was deleted), keeps its folder
   * and runs no commands.
   */
  settings(agent: string): WorkspaceSettings {
    try {
      return this.options.declared(agent);
    } catch {
      const doubtful = isAgentFolderName(agent) && (fs.existsSync(path.join(this.options.agentsDir, agent)) || fs.existsSync(this.folderOf(agent)));
      return doubtful ? { private: true, shell: 'off' } : { private: false, shell: 'normal' };
    }
  }

  isPrivate(agent: string): boolean {
    return this.settings(agent).private;
  }

  /** The agent's folders on the core's machine, created if need be. */
  folders(agent: string, settings: WorkspaceSettings = this.settings(agent)): Confinement {
    const confinement = confine(this.options.base(), agent, {
      allowedDirs: this.options.allowedDirs(),
      sharedRead: settings.sharedRead === true,
      folders: settings.folders ?? [],
      ...(settings.workingFolder ? { workingFolder: settings.workingFolder } : {}),
    });
    const guarded = (folder: string) => this.options.protectedDirs.find((entry) => overlaps(folder, entry));
    const own = confinement.allowedDirs.find((folder) => folder !== confinement.working);
    const clash = guarded(own!);
    if (clash) {
      throw new Error(`E-CONFIG: the private folder "${own}" would reach Mimi's own files in "${clash}". Choose another first allowed folder in Settings.`);
    }
    // A granted folder that holds Mimi's own files is not given.
    const keep = (folder: string) => {
      const hit = folder !== own && guarded(folder);
      if (hit) confinement.problems.push(`"${folder}": it holds Mimi's own files`);
      return !hit;
    };
    confinement.allowedDirs = confinement.allowedDirs.filter(keep);
    confinement.readOnlyDirs = confinement.readOnlyDirs.filter(keep);
    if (confinement.working && !confinement.allowedDirs.includes(confinement.working)) delete confinement.working;
    return confinement;
  }

  /** `reachNote` with what this machine cannot give right now. */
  note(agent: string): string {
    const settings = this.settings(agent);
    return reachNote(agent, settings, this.options.pcOnline?.() ? [] : this.folders(agent, settings).problems);
  }

  /** A failure that is about reach gets the note saying where the agent can look. */
  explainFailure(agent: string, message: string): string {
    return this.isPrivate(agent) && OUT_OF_REACH.test(message) && !message.includes(`ขอบเขตของ agent "${agent}"`) ? `${message}
${this.note(agent)}` : message;
  }

  /** Runs a call of `agent`, adding where it can look when it finds nothing or is stopped at a wall. */
  async explaining(agent: string, tool: Judged, run: () => Promise<string>): Promise<string> {
    if (!this.isPrivate(agent)) return run();
    let output: string;
    try {
      output = await run();
    } catch (error) {
      const message = (error as Error).message;
      if (!OUT_OF_REACH.test(message)) throw error;
      throw new Error(`${message}\n${this.note(agent)}`);
    }
    return EMPTY_RESULT[baseName(tool)]?.test(output) ? `${output}\n${this.note(agent)}` : output;
  }

  /**
   * `unattended`: a task or a workflow, where nobody is asked at each call, so a policy of
   * "ask every time" cannot be kept and commands do not run.
   */
  refusal(agent: string, tool: Judged, unattended = false): string | null {
    const settings = this.settings(agent);
    const why = settingsRefusal(settings, tool);
    if (why) return why;
    return unattended && settings.shell === 'ask' && asksForCommand(tool) ? 'its shell policy asks before every command, and a task or workflow cannot' : null;
  }

  /** The context a tool call of this agent runs with. */
  context(context: ToolContext, agent: string = context.agent, tool?: Judged): ToolContext {
    const settings = this.settings(agent);
    const usesFiles = !tool || tool.target === 'pc' || CORE_FILE_TOOLS.has(baseName(tool));
    if (settings.requiresFolder && !settings.workingFolder && usesFiles) throw new Error(missingFolder(agent, settings.requiresFolder));
    if (!settings.private) return settings.workingFolder ? this.inWorkingFolder(context, agent, settings.workingFolder, tool) : context;
    // What an outer call carried never counts: it is set again from this agent's settings.
    const { projectRoots: _projectRoots, workspaceShell: _shell, workspaceSharedRead: _sharedRead, workspaceFolders: _folders, workingFolder: _working, ...rest } = context;
    const confinement = this.folders(agent, settings);
    // Run on this machine, a folder it cannot give stops the call rather than quietly missing.
    if (tool?.target === 'pc' && !this.options.pcOnline?.() && confinement.problems.length > 0) {
      throw new Error(`E-WORKSPACE: a folder granted to "${agent}" cannot be used: ${confinement.problems.join('; ')}. Change the agent's folders (Agent page).`);
    }
    // Without its working folder here, relative paths would silently mean the agent's empty
    // one: a tool of the core then gets no folder at all. (A connected PC checks its own.)
    const lost = settings.workingFolder !== undefined && confinement.working === undefined;
    return {
      ...rest,
      allowedDirs: lost ? [] : tool ? foldersForTool(confinement, baseName(tool)) : confinement.allowedDirs,
      readOnlyDirs: lost ? [] : confinement.readOnlyDirs,
      sharedDir: confinement.sharedDir,
      workspace: agent,
      ...(settings.workingFolder ? { workingFolder: settings.workingFolder } : {}),
      ...(settings.shell === 'off' ? {} : { workspaceShell: true }),
      ...(settings.sharedRead ? { workspaceSharedRead: true } : {}),
      ...(settings.folders?.length ? { workspaceFolders: settings.folders } : {}),
    };
  }

  /** An agent on all allowed folders whose relative paths start in its working folder. */
  private inWorkingFolder(context: ToolContext, agent: string, folder: string, tool?: Judged): ToolContext {
    const allowed = context.allowedDirs.filter((dir) => dir !== folder);
    const checked = checkGrant(this.options.base(), { path: folder, access: 'write' }, this.options.allowedDirs());
    if ('folder' in checked) return { ...context, allowedDirs: [checked.folder, ...allowed.filter((dir) => dir !== checked.folder)], workingFolder: folder };
    // A connected PC checks it against its own folders; this machine need not have it.
    if (this.options.pcOnline?.() && tool?.target === 'pc') return { ...context, workingFolder: folder };
    if (tool?.target === 'pc') throw new Error(`E-WORKSPACE: the working folder of "${agent}" cannot be used: ${checked.problem}.`);
    return { ...context, allowedDirs: [], workingFolder: folder };
  }

  /** Why this call would write where a confined agent may not (a repository's `.git`). */
  writeRefusal(agent: string, tool: Judged, input: unknown): string | null {
    return this.isPrivate(agent) ? gitWriteRefusal(baseName(tool), input, this.folders(agent)) : null;
  }

  /** The shared folder of an agent that is not confined (it is inside its allowed folders). */
  shared(): string {
    return sharedFolder(this.options.base());
  }

  /** Follows a renamed agent. A folder already under the new name is left as it is. */
  rename(from: string, to: string): boolean {
    if (!isAgentFolderName(from) || !isAgentFolderName(to) || !fs.existsSync(this.folderOf(from)) || fs.existsSync(this.folderOf(to))) return false;
    agentFolder(this.options.base(), to); // makes the parents, as real folders
    fs.rmdirSync(this.folderOf(to));
    fs.renameSync(this.folderOf(from), this.folderOf(to));
    return true;
  }
}

/** The outermost executor: nothing runs for a confined agent without passing here. */
export class ConfinedExecutor implements ToolExecutor {
  private readonly inner: ToolExecutor;
  private readonly workspaces: AgentWorkspaces;

  constructor(inner: ToolExecutor, workspaces: AgentWorkspaces) {
    this.inner = inner;
    this.workspaces = workspaces;
  }

  async execute(tool: ToolDefinition, input: unknown, context: ToolContext): Promise<string> {
    const why = this.workspaces.refusal(context.agent, tool, context.taskId !== undefined);
    if (why) throw new Error(`"${tool.name}" is off for "${context.agent}": ${why}.`);
    const writing = this.workspaces.writeRefusal(context.agent, tool, input);
    if (writing) throw new Error(writing);
    return this.workspaces.explaining(context.agent, tool, () => this.inner.execute(tool, input, this.workspaces.context(context, context.agent, tool)));
  }
}
