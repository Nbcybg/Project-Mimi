import type { z } from 'zod';
import type { AgentEvent } from './events.ts';
import type { ToolSettingValues, ToolSpec } from './tools.ts';

/** Present when the run was started by a message from another agent. */
export interface MeshContext {
  messageId: number;
  from: string;
  mode: 'delegate' | 'handoff';
  /** How many agent-to-agent messages deep this run is within its trace. */
  hop: number;
}

/** A folder a private agent was given besides its own (a project folder). */
export interface FolderGrant {
  path: string;
  access: 'read' | 'write';
}

export interface ToolContext {
  traceId: string;
  thread: string;
  agent: string;
  /** The task this tool call belongs to, when a recipe is running. */
  taskId?: string;
  /** Set on the PC when the call runs under an unattended job's grant, so what it starts can be stopped with the job. */
  jobId?: string;
  /** Folder allowlist for file/shell access; the first entry is the default working folder. */
  allowedDirs: string[];
  /**
   * Approved project roots for shell commands. Empty or absent keeps the older behaviour
   * (any folder in `allowedDirs`); otherwise `cwd` must lie inside one of them as well.
   */
  projectRoots?: string[];
  /** Set when this call is confined to an agent's own folder: the agent it is. The PC agent confines it on its side too. */
  workspace?: string;
  /** The shared folder of a confined call. */
  sharedDir?: string;
  /** A confined agent whose shell policy allows commands (which the folders do not hold). */
  workspaceShell?: boolean;
  /** Browser tools: the id of the agent's own browser profile; left out, the shared one. */
  browserProfile?: string;
  /** Folders a confined call may read and never write. Only tools known not to write see them in `allowedDirs`. */
  readOnlyDirs?: string[];
  /** What was granted to the confined agent, for the machine that runs the call to check against its own folders. */
  workspaceSharedRead?: boolean;
  workspaceFolders?: FolderGrant[];
  /** The folder the agent's relative paths start from (its repository, the folder it manages), checked where the call runs. */
  workingFolder?: string;
  signal?: AbortSignal;
  mesh?: MeshContext;
  /** The stored assistant message that made this call; files the tool sends are shown under it. */
  messageId?: number;
  /** Streams an event to the user while the tool is still running (sub-agent activity). */
  emit?(event: AgentEvent): void;
  /** Ends the current run after this tool call and passes the user-facing turn to another agent. */
  requestHandoff?(handoff: { messageId: number; to: string }): void;
}

export interface ToolDefinition<Input = unknown> extends ToolSpec {
  /** For a preset: the tool it is made of (rules about what a tool can reach follow this name). */
  presetOf?: string;
  inputSchema: z.ZodType<Input>;
  /** One line shown in permission prompts. */
  summarize(input: Input): string;
  /**
   * What the user may see of the input: permission cards, chat tool-call rows and stored
   * history. Use it for values that must not be kept in clear text (a secret).
   */
  redactInput?(input: Input): unknown;
  /**
   * Returns the text handed back to the model. Throw to report a failure.
   * `settings` are the values of the preset this tool runs as, when there is one.
   */
  execute(input: Input, context: ToolContext, settings?: ToolSettingValues): Promise<string>;
}

/** Identity helper that infers the input type from the schema. */
export function defineTool<Input>(tool: ToolDefinition<Input>): ToolDefinition<Input> {
  return tool;
}

/**
 * A tool result that is a file instead of text, e.g. a browser screenshot taken on the
 * user's PC: this mark, then JSON {@link ToolFile}. The core keeps the file as a chat
 * attachment and the agent gets its id, so nothing has to stay on the PC.
 */
export const TOOL_FILE_MARK = '\u0000mimi-file\u0000';

export interface ToolFile {
  name: string;
  mime: string;
  /** base64 */
  data: string;
}

export function toolFileOutput(file: ToolFile): string {
  return `${TOOL_FILE_MARK}${JSON.stringify(file)}`;
}

/** The file inside a tool result, or null for an ordinary text result. */
export function parseToolFile(output: string): ToolFile | null {
  if (!output.startsWith(TOOL_FILE_MARK)) return null;
  try {
    const file = JSON.parse(output.slice(TOOL_FILE_MARK.length)) as Partial<ToolFile>;
    return typeof file.name === 'string' && typeof file.mime === 'string' && typeof file.data === 'string'
      ? { name: file.name, mime: file.mime, data: file.data }
      : null;
  } catch {
    return null;
  }
}
