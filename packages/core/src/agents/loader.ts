import { randomBytes } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { parse as parseYaml, stringify as stringifyYaml } from 'yaml';
import { z } from 'zod';
import { REASONING_EFFORTS, type AgentPermissionMode, type FolderGrant } from '@mimi/shared';
import type { ModelSelection } from '../providers/routing.ts';
import { modelRefString } from '../providers/settings.ts';
import { RESERVED_NAMES } from '../loop/prompt-vars.ts';

const agentName = z
  .string()
  .regex(/^[a-z][a-z0-9_-]*$/, 'lowercase letters, digits, "-" or "_"')
  .refine((name) => !(RESERVED_NAMES as readonly string[]).includes(name), '"user" and "char" are reserved for prompts');
const AGENT_NAME = /^[a-z][a-z0-9_-]*$/;
/** Every agent is a folder of its own: the definition sits in `agent.md`. */
export const AGENT_FILE = 'agent.md';

/**
 * Tools that no longer exist. Agent files written before they were removed still list them;
 * they are dropped when the file is read (and so on the next save) instead of making the
 * agent fail with "Unknown tool" or refuse to be saved. Mimiamp was removed with client API 2.
 */
export const RETIRED_TOOLS: ReadonlySet<string> = new Set(['mimiamp']);
export const withoutRetiredTools = (tools: readonly string[]): string[] => tools.filter((name) => !RETIRED_TOOLS.has(name));

const FrontmatterSchema = z.strictObject({
  name: agentName,
  /** The name shown in chats; the file name stays the id. */
  display_name: z.string().default(''),
  description: z.string().default(''),
  /** What the other agents are told about this one (personality, how to work with it). */
  intro: z.string().default(''),
  /** Old agent files may still carry it; effort now lives in the model preset only. */
  effort: z.enum(REASONING_EFFORTS).optional(),
  // Same keys as the settings file; each one overrides it for this agent only.
  model: modelRefString.optional(),
  small_model: modelRefString.optional(),
  vision_model: modelRefString.optional(),
  transcript_model: modelRefString.optional(),
  web_model: modelRefString.optional(),
  image_model: modelRefString.optional(),
  speech_model: modelRefString.optional(),
  /** The speech engine's voice id; kept with the models but not a model itself. */
  speech_voice: z.string().max(200).optional(),
  video_model: modelRefString.optional(),
  tools: z.array(z.string()).default([]),
  /** Load tools on demand with tool_search instead of sending every schema up front. */
  lazy_tools: z.boolean().default(false),
  /** Tool name -> allow / ask / deny, for this agent only. It beats the global policy. */
  permissions: z.record(z.string(), z.enum(['allow', 'ask', 'deny'])).default({}),
  /** What the agent does with a tool that needs approval: ask (default), allow, deny, plan. */
  permission_mode: z.enum(['ask', 'allow', 'deny', 'plan']).default('ask'),
  /**
   * The AI Overseer's own powers: the authoring tools, the machine tools (run_shell,
   * browser_*…) and every agent's workflows. Off unless chosen; the reserved name
   * `overseer` has them by construction.
   */
  overseer_powers: z.boolean().default(false),
  /**
   * `private`: the agent's file tools see only its own folder and the shared one, and tools
   * that reach past folders (shell, git, browser, computer control, MCP) are off.
   * `shared` (the default): every allowed folder.
   */
  workspace: z.enum(['shared', 'private']).default('shared'),
  /** The id of a browser profile of this agent's own; left out, it uses the shared browser. */
  browser_profile: z.string().regex(/^p-[0-9a-f]{16}$/).optional(),
  /** The folder relative paths start from; the agent may read and write it. */
  working_folder: z.string().min(1).optional(),
  /** What the agent was made to work on: without a working folder of this kind it does not run. */
  requires_folder: z.enum(['repo', 'folder']).optional(),
  /** With a private folder: may the agent read the shared folder (it never writes it directly). */
  shared_folder: z.enum(['none', 'read']).default('none'),
  /** With a private folder: project folders added to it, each read only unless it says `write`. */
  folders: z.array(z.strictObject({ path: z.string().min(1), access: z.enum(['read', 'write']).default('read') })).max(20).default([]),
  /**
   * Commands (shell tools): `off`, `ask` (every command, whatever was allowed before) or
   * `normal` (the agent's ordinary permissions). Left out: `off` with a private folder, else
   * `normal`. A folder never holds a command in, so this is a choice of its own.
   */
  shell_policy: z.enum(['off', 'ask', 'normal']).optional(),
  /** Tools Mimi would add by itself (the place and comparison cards) that the person unticked. */
  tools_off: z.array(z.string()).default([]),
  /** Skills from the skill hub this agent may use. */
  skills: z.array(z.string()).default([]),
  can_message: z.array(agentName).default([]),
  /** How the agent is shown: a static picture (`sprite`) or a 3D VRM model (`vrm`). */
  character: z.enum(['sprite', 'vrm']).default('sprite'),
  /** The motion that loops by default while the VRM stands idle. */
  idle_motion: z.string().optional(),
  budgets: z
    .strictObject({
      max_rounds: z.number().int().positive().default(12),
      max_tokens: z.number().int().positive().default(200_000),
    })
    .prefault({}),
});

/** A new browser profile for one agent. Random, so no later agent ever gets the same one. */
export const newBrowserProfileId = (): string => `p-${randomBytes(8).toString('hex')}`;

export type ShellPolicy = 'off' | 'ask' | 'normal';

/** What the agent may do with commands: what it chose, else off next to a private folder. */
export function shellPolicyOf(agent: Pick<AgentDefinition, 'workspace' | 'shellPolicy'>): ShellPolicy {
  return agent.shellPolicy ?? (agent.workspace === 'private' ? 'off' : 'normal');
}

export interface AgentDefinition {
  name: string;
  displayName: string;
  description: string;
  /** Card the other agents see: personality, strengths, how to work with it. */
  intro?: string;
  models: ModelSelection;
  tools: string[];
  /** Tools that would be added at run time (`CARD_TOOL_NAMES`) and were unticked by the person: never added. */
  toolsOff?: string[];
  /** Only tool_search is sent up front; matching tools are added to the run on demand. */
  lazyTools?: boolean;
  /** A coding session's MCP servers (`mcp_<server>`), custom tools and plugins (`plugin_<name>`); no agent file has it. */
  extensions?: string[];
  /** Tool name (or preset name) -> allow / ask / deny for this agent. */
  permissions?: Record<string, 'allow' | 'ask' | 'deny'>;
  /** ask (default) | allow (never ask) | deny (never do) | plan (say what you will do, then ask). */
  permissionMode?: AgentPermissionMode;
  /**
   * The AI Overseer's own powers (authoring tools, machine tools, any agent's workflows).
   * The reserved agent `overseer` has them by construction; any other agent gets them
   * only when its file says `overseer_powers: true`.
   */
  overseerPowers?: boolean;
  /** Present when the agent works only in its own folder and the shared one. */
  workspace?: 'private';
  /** Present when the agent has a browser of its own (its logins are not the other agents'). */
  browserProfile?: string;
  /** The folder relative paths start from (private or not). */
  workingFolder?: string;
  requiresFolder?: 'repo' | 'folder';
  /** Present when a private agent may read the shared folder. */
  sharedFolder?: 'read';
  /** Project folders a private agent was given. Kept (and ignored) while it is not private. */
  folders?: FolderGrant[];
  /** Present when chosen; otherwise see `shellPolicyOf`. */
  shellPolicy?: ShellPolicy;
  skills: string[];
  /** Agents this one is allowed to message. */
  canMessage: string[];
  /** How the agent is shown: a static picture (`sprite`, the default) or a 3D VRM model (`vrm`). */
  character?: 'sprite' | 'vrm';
  /** The motion that loops by default while the VRM stands idle. */
  idleMotion?: string;
  budgets: { maxRounds: number; maxTokens: number };
  systemPrompt: string;
}

const FRONTMATTER = /^---\r?\n([\s\S]*?)\r?\n---[ \t]*(?:\r?\n|$)/;

/** Parses an `agents/<name>/agent.md` file: YAML frontmatter + system prompt body. */
export function parseAgentFile(source: string, origin = 'agent file'): AgentDefinition {
  const match = FRONTMATTER.exec(source);
  if (!match) throw new Error(`${origin}: missing "---" frontmatter block`);

  let raw: unknown;
  try {
    raw = parseYaml(match[1]!);
  } catch (error) {
    throw new Error(`${origin}: invalid YAML frontmatter: ${(error as Error).message}`);
  }
  const parsed = FrontmatterSchema.safeParse(raw);
  if (!parsed.success) {
    throw new Error(`${origin}: invalid frontmatter:\n${z.prettifyError(parsed.error)}`);
  }

  const systemPrompt = source.slice(match[0].length).trim();
  if (!systemPrompt) throw new Error(`${origin}: system prompt body is empty`);

  // `effort` stays accepted so old agent files keep loading; it is ignored now that effort
  // belongs to the model preset (one per model choice, independent for each capability).
  const { name, display_name, description, intro, effort: _legacyEffort, tools, tools_off, lazy_tools, permissions, permission_mode, overseer_powers, workspace, browser_profile, shell_policy, working_folder, requires_folder, shared_folder, folders, skills, can_message, budgets, character, idle_motion, ...models } = parsed.data;
  return {
    name,
    displayName: display_name,
    description,
    ...(intro ? { intro } : {}),
    models,
    tools: withoutRetiredTools(tools),
    ...(tools_off.length > 0 ? { toolsOff: tools_off } : {}),
    ...(lazy_tools ? { lazyTools: true } : {}),
    ...(Object.keys(permissions).length > 0 ? { permissions } : {}),
    ...(permission_mode !== 'ask' ? { permissionMode: permission_mode } : {}),
    ...(overseer_powers ? { overseerPowers: true } : {}),
    ...(workspace === 'private' ? { workspace: 'private' as const } : {}),
    ...(browser_profile ? { browserProfile: browser_profile } : {}),
    ...(shell_policy ? { shellPolicy: shell_policy } : {}),
    ...(working_folder ? { workingFolder: working_folder } : {}),
    ...(requires_folder ? { requiresFolder: requires_folder } : {}),
    ...(shared_folder === 'read' ? { sharedFolder: 'read' as const } : {}),
    ...(folders.length > 0 ? { folders } : {}),
    skills,
    canMessage: can_message,
    ...(character !== 'sprite' ? { character } : {}),
    ...(idle_motion !== undefined ? { idleMotion: idle_motion } : {}),
    budgets: { maxRounds: budgets.max_rounds, maxTokens: budgets.max_tokens },
    systemPrompt,
  };
}

export function agentFile(agentsDir: string, name: string): string {
  return path.join(agentsDir, name, AGENT_FILE);
}

export function loadAgent(agentsDir: string, name: string): AgentDefinition {
  const file = agentFile(agentsDir, name);
  if (!AGENT_NAME.test(name) || !fs.existsSync(file)) {
    throw new Error(`Unknown agent "${name}" (no ${file}). Available: ${listAgents(agentsDir).join(', ') || 'none'}`);
  }
  const agent = parseAgentFile(fs.readFileSync(file, 'utf8'), file);
  if (agent.name !== name) {
    throw new Error(`${file}: frontmatter name "${agent.name}" must match the folder name`);
  }
  return agent;
}

export function listAgents(agentsDir: string): string[] {
  if (!fs.existsSync(agentsDir)) return [];
  return fs
    .readdirSync(agentsDir, { withFileTypes: true })
    .filter((entry) => entry.isDirectory() && AGENT_NAME.test(entry.name))
    .filter((entry) => fs.existsSync(path.join(agentsDir, entry.name, AGENT_FILE)))
    .map((entry) => entry.name)
    .sort();
}

/** An agent whose file cannot be loaded, and why. */
export interface AgentFileProblem {
  name: string;
  file: string;
  /** Starts with the file's path. */
  message: string;
}

/**
 * Looks agents up by name. Files are read on every call, so edits apply to the next run.
 * These are files people write by hand, so one that cannot be loaded is left out of the
 * list and reported; it never costs the other agents.
 */
export class AgentCatalog {
  private readonly agentsDir: string;
  private readonly modelOverrides: () => Record<string, string>;
  private report = (problem: AgentFileProblem): void => console.warn(`agent "${problem.name}" skipped: ${problem.message}`);
  /** Agent name -> the problem already told, so reading the list again does not repeat it. */
  private readonly reported = new Map<string, string>();

  /** `modelOverrides` maps agent name -> chat model chosen in the app; it beats the agent file. */
  constructor(agentsDir: string, modelOverrides: () => Record<string, string> = () => ({})) {
    this.agentsDir = agentsDir;
    this.modelOverrides = modelOverrides;
  }

  get(name: string): AgentDefinition {
    const agent = loadAgent(this.agentsDir, name);
    const model = this.modelOverrides()[name];
    return model ? { ...agent, models: { ...agent.models, model } } : agent;
  }

  /** The agents that can be loaded, so `get` works for each of them. */
  names(): string[] {
    return this.scan().agents.map((agent) => agent.name);
  }

  list(): Array<{ name: string; displayName: string; description: string }> {
    return this.scan().agents.map((agent) => ({ name: agent.name, displayName: agent.displayName || agent.name, description: agent.description }));
  }

  /**
   * Every agent that has a file, loadable or not. For questions about what exists ("is this
   * name taken?", "is this agent gone?"), where a broken file must not pass for no agent.
   */
  allNames(): string[] {
    return listAgents(this.agentsDir);
  }

  has(name: string): boolean {
    return this.allNames().includes(name);
  }

  problems(): AgentFileProblem[] {
    return this.scan().problems;
  }

  /** Where problems are told from now on; the ones that exist already are told at once. */
  reportTo(report: (problem: AgentFileProblem) => void): void {
    this.report = report;
    this.reported.clear();
    this.scan();
  }

  private scan(): { agents: AgentDefinition[]; problems: AgentFileProblem[] } {
    const agents: AgentDefinition[] = [];
    const problems: AgentFileProblem[] = [];
    for (const name of this.allNames()) {
      try {
        agents.push(loadAgent(this.agentsDir, name));
        this.reported.delete(name); // mended: if it breaks again, that is said again
      } catch (error) {
        const file = agentFile(this.agentsDir, name);
        const reason = (error as Error).message;
        const problem = { name, file, message: reason.includes(file) ? reason : `${file}: ${reason}` };
        problems.push(problem);
        if (this.reported.get(name) === problem.message) continue;
        // Marked first: telling it may read the agents again.
        this.reported.set(name, problem.message);
        try {
          this.report(problem);
        } catch (failure) {
          console.warn(`${problem.message} (not reported: ${(failure as Error).message})`);
        }
      }
    }
    return { agents, problems };
  }
}

/** Renders an agent definition back into the `agents/<name>/agent.md` format. */
export function serializeAgent(agent: AgentDefinition): string {
  const frontmatter: Record<string, unknown> = { name: agent.name };
  if (agent.displayName) frontmatter.display_name = agent.displayName;
  if (agent.description) frontmatter.description = agent.description;
  if (agent.intro) frontmatter.intro = agent.intro;
  // One model per capability; a capability left out falls back to the global default.
  // The voice is not a model, but it is saved and read beside the speech model.
  for (const key of ['model', 'small_model', 'vision_model', 'transcript_model', 'web_model', 'image_model', 'speech_model', 'video_model', 'speech_voice'] as const) {
    if (agent.models[key]) frontmatter[key] = agent.models[key];
  }
  frontmatter.tools = agent.tools;
  if (agent.toolsOff && agent.toolsOff.length > 0) frontmatter.tools_off = agent.toolsOff;
  if (agent.lazyTools) frontmatter.lazy_tools = true;
  if (agent.permissions && Object.keys(agent.permissions).length > 0) frontmatter.permissions = agent.permissions;
  if (agent.permissionMode && agent.permissionMode !== 'ask') frontmatter.permission_mode = agent.permissionMode;
  if (agent.overseerPowers) frontmatter.overseer_powers = true;
  if (agent.workspace === 'private') frontmatter.workspace = 'private';
  if (agent.browserProfile) frontmatter.browser_profile = agent.browserProfile;
  if (agent.shellPolicy) frontmatter.shell_policy = agent.shellPolicy;
  if (agent.workingFolder) frontmatter.working_folder = agent.workingFolder;
  if (agent.requiresFolder) frontmatter.requires_folder = agent.requiresFolder;
  if (agent.sharedFolder) frontmatter.shared_folder = agent.sharedFolder;
  if (agent.folders && agent.folders.length > 0) frontmatter.folders = agent.folders;
  if (agent.skills.length > 0) frontmatter.skills = agent.skills;
  frontmatter.can_message = agent.canMessage;
  if (agent.character && agent.character !== 'sprite') frontmatter.character = agent.character;
  if (agent.idleMotion) frontmatter.idle_motion = agent.idleMotion;
  frontmatter.budgets = { max_rounds: agent.budgets.maxRounds, max_tokens: agent.budgets.maxTokens };
  return `---\n${stringifyYaml(frontmatter).trimEnd()}\n---\n${agent.systemPrompt.trim()}\n`;
}

/**
 * Writes an agent file. The definition is re-parsed first, so an invalid one never reaches disk.
 * A file that is there but cannot be loaded is never written over: nobody saw what is in it.
 */
export function saveAgent(agentsDir: string, agent: AgentDefinition): AgentDefinition {
  const source = serializeAgent(agent);
  const parsed = parseAgentFile(source, `agent "${agent.name}"`);
  if (fs.existsSync(agentFile(agentsDir, parsed.name))) loadAgent(agentsDir, parsed.name);
  fs.mkdirSync(path.join(agentsDir, parsed.name), { recursive: true });
  fs.writeFileSync(agentFile(agentsDir, parsed.name), source, 'utf8');
  return parsed;
}

/** Deletes an agent folder and removes the agent from every other agent's `can_message`. */
export function deleteAgent(agentsDir: string, name: string): boolean {
  const folder = path.join(agentsDir, name);
  if (!AGENT_NAME.test(name) || !fs.existsSync(path.join(folder, AGENT_FILE))) return false;
  fs.rmSync(folder, { recursive: true, force: true });
  for (const other of listAgents(agentsDir)) {
    let agent: AgentDefinition;
    try {
      agent = loadAgent(agentsDir, other);
    } catch {
      continue; // a broken file is left as written; it must not stop the delete half way
    }
    if (agent.canMessage.includes(name)) {
      saveAgent(agentsDir, { ...agent, canMessage: agent.canMessage.filter((peer) => peer !== name) });
    }
  }
  return true;
}
