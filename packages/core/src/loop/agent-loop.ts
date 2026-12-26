import { randomUUID } from 'node:crypto';
import { hostname } from 'node:os';
import type {
  AgentEvent,
  AgentPermissionMode,
  MeshContext,
  MessageRole,
  ReasoningEffort,
  RunFinishReason,
  SpeechStyle,
  ToolCall,
  ToolResult,
  UsageSnapshot,
} from '@mimi/shared';
import { isAlwaysAskTool, parseSpeech, stripSpeechFromContent } from '@mimi/shared';
import {
  type LanguageModelUsage,
  type ModelMessage,
  streamText,
  tool,
  type ToolSet,
} from 'ai';
import { z } from 'zod';
import { type AgentDefinition, type ShellPolicy, shellPolicyOf } from '../agents/loader.ts';
import type { MessagesRepo } from '../db/messages-repo.ts';
import { classifyError, formatError, httpStatusOf } from '../errors.ts';
import type { HookEngine } from '../hooks/hooks.ts';
import type { ThreadRepo } from '../db/thread-repo.ts';
import type { MemoryStore } from '../memory/store.ts';
import type { SentPrompts } from '../chat/raw-context.ts';
import type { TraceBudget } from '../mesh/budget.ts';
import type { PermissionGate } from '../permissions/gate.ts';
import {
  type BridgedTool,
  claudeModelWithTools,
  EventQueue,
  isClaudeSubscription,
  withSideEvents,
} from '../providers/claude-subscription.ts';
import { claudeSignInError, loadClaudeModule } from '../providers/claude-component.ts';
import { retryAfterOf } from '../providers/failover.ts';
import { formatModelRef, type ModelRef, providerOptionsFor } from '../providers/registry.ts';
import type { AcpToolCall } from '../providers/runtimes/acp-client.ts';
import { adapterByProvider, isAcpRuntime } from '../providers/runtimes/adapters.ts';
import type { RuntimeService } from '../providers/runtimes/service.ts';
import type { ModelService } from '../providers/routing.ts';
import { isCodeAgentName } from '../chat/code-session-agent.ts';
import { createToolSearchTool, TOOL_ACTIVATE_MARK, type SearchableTool } from '../tools/tool-search.ts';
import type { ToolExecutor } from '../tools/executor.ts';
import type { ToolContext, ToolDefinition, ToolSource } from '../tools/registry.ts';
import type { UsageLogger } from '../usage/logger.ts';
import { timeZoneName, type TimeZoneSource } from '../timezone.ts';
import type { PromptVars } from './prompt-vars.ts';
import { runtimeToolRisk } from './runtime-permissions.ts';
import { type AgentWorkspaces, asksForCommand, missingFolder, settingsRefusal, type WorkspaceSettings } from '../workspaces/agent-workspaces.ts';
import {
  buildHistory,
  buildSystem,
  extractText,
  volatileContext,
  withCacheBreakpoints,
} from './prompt-builder.ts';

/** The call as the user may see it: a secret-bearing input is hidden before storage or display. */
function redactedCall(call: ToolCall, tools: ToolDefinition[]): ToolCall {
  const definition = tools.find((candidate) => candidate.name === call.name);
  return definition?.redactInput ? { ...call, input: definition.redactInput(call.input) } : call;
}

/** The content of an assistant message with sensitive tool inputs hidden. */
function redactedContent(content: unknown, tools: ToolDefinition[]): unknown {
  if (!Array.isArray(content)) return content;
  return content.map((part) => {
    if (!part || typeof part !== 'object' || (part as { type?: unknown }).type !== 'tool-call') return part;
    const call = part as { toolName?: unknown; input?: unknown };
    if (typeof call.toolName !== 'string') return part;
    const definition = tools.find((candidate) => candidate.name === call.toolName);
    if (!definition?.redactInput) return part;
    return { ...part, input: definition.redactInput(call.input) };
  });
}

/** Supplies the agent-to-agent tools (`send_to`, `reply`) for a run. */
export interface MeshToolProvider {
  toolsFor(agent: AgentDefinition, mesh: MeshContext | undefined): ToolDefinition<any>[];
}

export interface AgentLoopDeps {
  /** Keeps what each model call was given, for the raw context page. */
  sentPrompts?: SentPrompts;
  /** A message when today's spending limit is reached; model calls stop until tomorrow. */
  budgetCheck?: () => string | null;
  messages: MessagesRepo;
  threads: ThreadRepo;
  memory: MemoryStore;
  usage: UsageLogger;
  models: ModelService;
  /** Per-agent folders: required to run an agent with `workspace: private`. */
  workspaces?: Pick<AgentWorkspaces, 'settings' | 'folders'>;
  /** A private agent's folders as the machine that runs its file tools names them. */
  workspacePaths?: (agent: string) => { own: string; shared: string };
  /** Agent CLIs (ACP); absent in setups that only call model APIs. */
  runtimes?: Pick<RuntimeService, 'model' | 'claudeProvider' | 'claudeComponent'>;
  tools: ToolSource;
  executor: ToolExecutor;
  gate: PermissionGate;
  /** Lifecycle hooks (`user/hooks.json`): PreToolUse can stop a call before the gate; PostToolUse watches results. */
  hooks?: HookEngine;
  /** The agent's own allow / ask / deny policy, read at call time so edits apply next turn. */
  agentPermissions?: (agent: string) => Record<string, 'allow' | 'ask' | 'deny'> | undefined;
  /** The agent's default for tools that need approval: ask, allow, deny or plan. */
  agentPermissionMode?: (agent: string) => AgentPermissionMode | undefined;
  allowedDirs: string[];
  /** Approved project roots for shell commands; empty means any allowed folder. */
  projectRoots?: string[];
  timezone: TimeZoneSource;
  mesh?: MeshToolProvider;
  /** Folder shown to the model as its working folder; defaults to the first allowed folder. */
  workingDir?: () => string | undefined;
  /** Stable text appended to every agent's instructions (persona file, skill index). */
  promptExtras?: (agent: AgentDefinition) => string;
  /** Values for {{user}}, {{char}} and {{agent id}} in an agent's instructions. */
  promptVars?: (agent: AgentDefinition) => PromptVars;
  /** Lines for the volatile block at the bottom of the prompt (the agent's status). */
  contextExtras?: (agent: AgentDefinition) => string;
  /** Tools that exist only for this run (the agent's skills). */
  extraTools?: (agent: AgentDefinition, input: RunInput) => ToolDefinition<any>[];
  /** The conversation size the user chose to compact at; 0 or left out = none. */
  compactAtTokens?: () => number;
  now?: () => Date;
  /** The user's files: tied to the message that carries them, and shown as they are to a model that can read them. */
  media?: {
    link(attachmentIds: string[], messageId: number): void;
    promptFiles(
      messageIds: number[],
      options: { images: number; pdfs: number },
    ): Map<number, { parts: Array<{ type: 'file'; data: Buffer; mediaType: string; filename: string }>; stripIds: Set<string> }>;
  };
}

/** How many of a session's newest images a vision-capable chat model gets as pictures. */
/** A model call that streams nothing for this long is cut (0 = never). MIMI_MODEL_STALL_SECONDS sets it. */
function stallMs(): number {
  const seconds = Number(process.env.MIMI_MODEL_STALL_SECONDS ?? 120);
  return Number.isFinite(seconds) && seconds >= 0 ? seconds * 1000 : 120_000;
}
const MAX_PROMPT_IMAGES = 6;
/** How many of a session's newest PDFs a document-capable chat model gets as documents. */
const MAX_PROMPT_PDFS = 3;

export interface RunInput {
  agent: AgentDefinition;
  /**
   * What wakes the agent: the user's message, or a rendered agent-to-agent message.
   * Leave it out in a group chat when the agent is answering what is already in the thread.
   */
  userText?: string;
  thread?: string;
  /** The thread is shared by several agents: their messages are shown to each other by name. */
  group?: boolean;
  /** Stable instructions for this conversation (group rules), appended to the agent's own. */
  instructions?: string;
  /** Extra lines for the volatile block stored with the message (what the last session was about). */
  context?: string;
  /** Files sent with `userText` (already read into it as text). */
  attachments?: string[];
  signal?: AbortSignal;
  /** Shared by every run that belongs to the same user turn or scheduled task. */
  traceId?: string;
  mesh?: MeshContext;
  budget?: TraceBudget;
  /** A nested task agent may not start or undo other tasks. */
  noTaskTools?: boolean;
  /** Reasoning effort for this run (a Code session's own choice); it replaces the model preset's. */
  reasoning?: ReasoningEffort;
  /** A nested task agent gets no skills, workflows or overseer tools. */
  noExtraTools?: boolean;
  /** A nested task agent may not message other agents. */
  noMeshTools?: boolean;
  /** What the person typed themself for this run; left out when an agent or a schedule wrote the words. */
  userWords?: string;
  /** The person sent the message from a client that can show a question: `ask_user` is offered. */
  canAsk?: boolean;
  /** The person sent the message from a client that can open side sessions: the side-session tools are offered. */
  canSide?: boolean;
}

const DENIAL_TEXT = {
  denied: 'The user denied this tool call; it was not run.',
  timeout: 'The permission request timed out; the tool was not run.',
  error: 'The permission request failed; the tool was not run.',
  policy: 'This tool is disabled by the permission settings; it was not run.',
} as const;

/** Tool schemas only, no `execute`: the loop runs tools itself, behind the permission gate. */
function toSdkTools(tools: ToolDefinition[]): ToolSet | undefined {
  if (tools.length === 0) return undefined;
  return Object.fromEntries(
    tools.map((definition) => [
      definition.name,
      tool({ description: definition.description, inputSchema: definition.inputSchema }),
    ]),
  );
}

/** Tools in the agent's list that its settings turn off. */
const offToolsNote = (off: string[]) =>
  off.length > 0 ? `## Tools turned off for you\n${off.join(', ')} are in your list but off because of your folder or shell settings. When a task needs one, say so; do not pretend it was done.` : '';

/**
 * An agent without web tools must say so, not send the user to a PC agent (WP5 5a): searching and
 * reading the web runs on the server and never needs one. `ask_web` counts as a web tool (its
 * summary is filtered, so it can sit next to a shell); a coding session has no agent page to
 * send the user to, so its note only says plainly that it cannot look things up live.
 */
const webToolsNote = (hasWebTools: boolean, hasAskWeb: boolean, isCode: boolean) =>
  hasWebTools || hasAskWeb
    ? ''
    : isCode
      ? '## Web tools\n'
        + 'web_search and web_fetch run on the server; they never need the PC agent. You have no web lookup tool in this coding session: '
        + 'when the user asks you to look something up or read a web page, say plainly that this session cannot look it up live, '
        + 'and do not present anything as checked against the current web. Never say a PC agent is needed just to search or read the web.'
      : '## Web tools\n'
        + 'web_search and web_fetch run on the server; they never need the PC agent. You have neither on your list: '
        + 'when the user asks you to look something up or read a web page, say this agent has not had its web tools '
        + 'enabled yet and the user can turn them on on your agent page. Never say a PC agent is needed just to search or read the web.';

/** What a private agent is told, so it does not try what is off for it, or take an empty folder for "no such file". */
const ownFolderNote = (settings: WorkspaceSettings, places: { own: string; shared: string }, off: string[], problems: string[]) =>
  [
    `## Your folders\n${
      settings.workingFolder
        ? `Your working folder is "${settings.workingFolder}" (read and write): relative paths start there. You also have a folder of your own, "${places.own}".`
        : 'Your files live in your working folder (read and write).'
    } Your file tools reach nothing else except what is listed here:\n${
      [
        settings.sharedRead ? `- the shared folder "${places.shared}" (read only)` : '',
        ...(settings.folders ?? []).map((grant) => `- "${grant.path}" (${grant.access === 'write' ? 'read and write' : 'read only'})`),
      ]
        .filter(Boolean)
        .join('\n') || '- nothing else'
    }`,
    problems.length > 0 ? `Granted but not usable now: ${problems.join('; ')}.` : '',
    'If a file or folder you were asked about is not there, do not conclude it does not exist: say which folders you can reach, and that the user can add a folder on your agent page.',
    `Git, the browser, computer control and MCP tools are off for you. ${
      settings.shell === 'off'
        ? 'Shell commands are off too.'
        : `Shell commands start in your working folder${settings.shell === 'ask' ? ' and the user is asked before every one' : ''}. They are not limited to your folders; keep to them unless the user asks for more.`
    }`,
    'To hand a file to another agent use share_file; take one with receive_file.',
    offToolsNote(off),
  ]
    .filter(Boolean)
    .join('\n\n');

const SHELL_ORDER: Record<ShellPolicy, number> = { off: 0, ask: 1, normal: 2 };
const stricterShell = (a: ShellPolicy, b: ShellPolicy): ShellPolicy => (SHELL_ORDER[a] <= SHELL_ORDER[b] ? a : b);

/** A response message without tool parts; null when nothing is left of it. */
function textOnly(message: ModelMessage): ModelMessage | null {
  if (message.role !== 'assistant') return message.role === 'tool' ? null : message;
  if (!Array.isArray(message.content)) return message;
  const parts = message.content.filter((part) => part.type === 'text');
  return parts.length > 0 ? { ...message, content: parts } : null;
}

/**
 * Runs a tool while forwarding the events it emits (sub-agent activity) as they happen.
 * Returns the tool's output, or throws what the tool threw.
 */
async function* executeStreaming(
  deps: AgentLoopDeps,
  definition: ToolDefinition,
  input: unknown,
  context: ToolContext,
  budget?: TraceBudget,
): AsyncGenerator<AgentEvent, string> {
  const pending: AgentEvent[] = [];
  /** Set while the tool waits for the user's answer (`ask_user`). */
  let answered: (() => void) | undefined;
  let wake: (() => void) | null = null;
  let settled = false;
  const notify = () => {
    wake?.();
    wake = null;
  };
  const execution = deps.executor
    .execute(definition, input, {
      ...context,
      emit: (event) => {
        if (event.type === 'question-request') answered ??= budget?.waitForUser();
        pending.push(event);
        notify();
      },
    })
    .finally(() => {
      answered?.();
      settled = true;
      notify();
    });
  execution.catch(() => {}); // surfaced by the await below

  while (true) {
    while (pending.length > 0) yield pending.shift()!;
    if (settled) break;
    await new Promise<void>((resolve) => {
      wake = resolve;
    });
  }
  return await execution;
}

/** The tool's own one-line description of a call, for the activity log; nothing when it cannot be made. */
function inputLine(definition: ToolDefinition<any> | undefined, input: unknown): { input: string } | Record<string, never> {
  if (!definition) return {};
  try {
    const parsed = definition.inputSchema.safeParse(input);
    const line = parsed.success ? definition.summarize(parsed.data) : '';
    return line ? { input: line } : {};
  } catch {
    return {};
  }
}

async function* runToolCall(
  deps: AgentLoopDeps,
  tools: ToolDefinition[],
  call: ToolCall,
  context: ToolContext,
  everyTime: (definition: ToolDefinition) => boolean,
  budget?: TraceBudget,
): AsyncGenerator<AgentEvent, ToolResult> {
  const definition = tools.find((candidate) => candidate.name === call.name);
  yield { type: 'tool-call', call: redactedCall(call, tools), risk: definition?.risk ?? null };

  const finish = (ok: boolean, output: string): ToolResult => ({
    callId: call.id,
    name: call.name,
    ok,
    output,
  });
  let result: ToolResult;

  const parsed = definition?.inputSchema.safeParse(call.input);
  const approved = definition && parsed?.success ? definition.userApproved?.(parsed.data) === true : false;
  const askNow = definition ? everyTime(definition) || (definition.askUnlessApproved === true && !approved) : false;
  if (!definition || !parsed) {
    result = finish(false, `Unknown tool "${call.name}".`);
  } else if (!parsed.success) {
    result = finish(false, `Invalid tool input:\n${z.prettifyError(parsed.error)}`);
  } else {
    let denial: string | null = null;
    const modeOptions = {
      thread: context.thread,
      agent: context.agent,
      overrides: deps.agentPermissions?.(context.agent) ?? {},
      mode: deps.agentPermissionMode?.(context.agent),
      ...(askNow ? { everyTime: true } : {}),
      ...(approved ? { preapproved: true } : {}),
    };
    // The hook policy runs before the permission gate: a PreToolUse hook can stop a call
    // outright (deterministic, no model, no question asked) — the parity checklist's hooks.
    const hooked = deps.hooks
      ? await deps.hooks.preToolUse({
          event: 'PreToolUse',
          tool: definition.name,
          risk: definition.risk,
          summary: definition.summarize(parsed.data),
          input: definition.redactInput ? definition.redactInput(parsed.data) : parsed.data,
          agent: context.agent,
          thread: context.thread,
          traceId: context.traceId,
        })
      : null;
    if (hooked?.blocked) {
      denial = hooked.blocked;
    } else {
      const mode = deps.gate.modeFor(definition.name, definition.risk, context.traceId, modeOptions);
      if (mode === 'deny') {
        denial = DENIAL_TEXT.policy;
      } else if (mode === 'ask') {
        const request = deps.gate.createRequest({
          traceId: context.traceId,
          thread: context.thread,
          agent: context.agent,
          tool: definition.name,
          risk: definition.risk,
          input: definition.redactInput ? definition.redactInput(parsed.data) : parsed.data,
          summary: definition.summarize(parsed.data),
          ...(definition.alwaysAsk || askNow ? { noGrant: true } : {}),
        });
        const answered = budget?.waitForUser();
        yield { type: 'permission-request', request };
        const decision = await deps.gate.decide(request, context.signal, modeOptions);
        answered?.();
        yield { type: 'permission-decision', requestId: request.id, decision };
        if (!decision.allow) denial = DENIAL_TEXT[decision.reason];
      }
    }

    if (denial) {
      result = finish(false, denial);
    } else {
      try {
        result = finish(true, yield* executeStreaming(deps, definition, parsed.data, context, budget));
      } catch (error) {
        // With the stable code, so a timeout or a rate limit says so in the tool row.
        result = finish(false, `Tool failed: ${formatError(error)}`);
      }
      // A PostToolUse hook watches what the tool did (auto-format the edited file, log
      // elsewhere); it cannot change the result, and a failure is only noted.
      if (deps.hooks) {
        await deps.hooks.postToolUse({
          event: 'PostToolUse',
          tool: definition.name,
          risk: definition.risk,
          summary: definition.summarize(parsed.data),
          input: definition.redactInput ? definition.redactInput(parsed.data) : parsed.data,
          result: { ok: result.ok, output: result.output },
          agent: context.agent,
          thread: context.thread,
          traceId: context.traceId,
        });
      }
    }
  }

  yield { type: 'tool-result', result };
  return result;
}

/**
 * Runs one agent loop: model call -> tool calls -> model call ... until the model
 * stops asking for tools, hands the turn to another agent, or a budget is hit.
 * Everything is persisted as it happens.
 */
export async function* runAgent(deps: AgentLoopDeps, input: RunInput): AsyncGenerator<AgentEvent> {
  const { agent, signal, budget } = input;
  const thread = input.thread ?? 'main';
  const traceId = input.traceId ?? randomUUID();

  // Config errors (unknown tool or model, missing API key) surface before anything is stored.
  const withEffort = (ref: ModelRef): ModelRef => (input.reasoning ? { ...ref, params: { ...ref.params, reasoning: input.reasoning } } : ref);
  // Over the daily budget: refuse before anything is stored besides the blocked attempt itself
  // (a `reject` usage row: never fired at the provider, so httpStatus stays null).
  const overBudget = deps.budgetCheck?.();
  if (overBudget) {
    try {
      const info = deps.models.info(withEffort(deps.models.resolve('chat', agent.models)));
      deps.usage.logCall({
        runId: null, traceId, agent: agent.name, kind: 'chat', model: info,
        inputTokens: 0, outputTokens: 0, cachedTokens: 0, durationMs: 0,
        outcome: 'reject', httpStatus: null, stopReason: 'rejected: budget',
        sessionId: thread, location: `${hostname()} · ${timeZoneName(deps.timezone)}`,
      });
    } catch { /* the budget refusal itself is the error the caller sees */ }
    throw new Error(overBudget);
  }
  const modelRef = withEffort(deps.models.resolve('chat', agent.models));
  const modelInfo = deps.models.info(modelRef);
  const failover = deps.models.failover;
  const startSwitch = failover?.start(modelRef);
  let activeRef = failover ? withEffort(failover.currentRef()) : modelRef;
  // The model actually running this turn: a start() switch to a backup must be reflected
  // everywhere below, not only in activeRef.
  let activeInfo = startSwitch ? deps.models.info(activeRef) : modelInfo;
  const declaredNames = [...new Set(agent.tools.flatMap((name) => deps.tools.expand?.(name) ?? [name]))];
  const declaredTools = (names: string[]): ToolDefinition[] =>
    names.map((name) => deps.tools.get(name)).filter((tool): tool is ToolDefinition => tool !== undefined && usable(tool));
  // Claude through the user's plan, and ACP agent CLIs: the CLI runs the tool loop, calling
  // Mimi's tools over MCP.
  const acp = isAcpRuntime(modelInfo.npm) && deps.runtimes !== undefined;
  // A CLI that owns its own tool loop cannot change model mid-turn: its bridge is bound to one model.
  const bridged = isClaudeSubscription(modelInfo.npm) || isAcpRuntime(modelInfo.npm);
  // The stricter of the definition being run and the one on disk. A private folder is enforced
  // or the run does not happen.
  const onDisk = deps.workspaces?.settings(agent.name);
  const confined = agent.workspace === 'private' || onDisk?.private === true;
  const shell = stricterShell(shellPolicyOf(agent), onDisk?.shell ?? 'normal');
  const settings: WorkspaceSettings = {
    private: confined,
    shell,
    sharedRead: agent.sharedFolder === 'read',
    folders: agent.folders ?? [],
    ...(agent.workingFolder ? { workingFolder: agent.workingFolder } : {}),
  };
  if (agent.requiresFolder && !agent.workingFolder) throw new Error(missingFolder(agent.name, agent.requiresFolder));
  if (confined && !deps.workspaces) throw new Error(`E-CONFIG: "${agent.name}" has a folder of its own, which this setup cannot enforce.`);
  if (confined && isAcpRuntime(modelInfo.npm)) {
    throw new Error(`E-CONFIG: "${agent.name}" has its own folder, and a command-line agent cannot be kept inside it (it reads files by its own rules). Pick an API model for this agent, or turn its own folder off.`);
  }
  const folders = confined ? deps.workspaces!.folders(agent.name, settings) : undefined;
  const usable = (definition: ToolDefinition) => settingsRefusal(settings, definition) === null;
  // Listed and off: named to the agent, so it can say so instead of working around the gap.
  const turnedOff = declaredNames.filter((name) => {
    const definition = deps.tools.get(name);
    return definition !== undefined && !usable(definition);
  });
  /**
   * `shell_policy: ask`: every command is put to the user, whatever was allowed before. So is a call of an extension on
   * trial, and every command while one is in the run: its text is not trusted yet.
   */
  const everyTime = (definition: ToolDefinition): boolean =>
    definition.trial === true || (shell === 'ask' && asksForCommand(definition)) || (definition.risk === 'shell' && tools.some((tool) => tool.trial));
  // The CLI sees a fixed tool list, so tools cannot be loaded on demand there.
  const lazy = agent.lazyTools === true && !bridged;
  const toolSearch = lazy
    ? createToolSearchTool(
        declaredTools(declaredNames).map(
          (tool): SearchableTool => ({
            name: tool.name,
            description: tool.description,
            risk: tool.risk,
            ...((tool as ToolDefinition & { connector?: string }).connector ? { connector: (tool as ToolDefinition & { connector: string }).connector } : {}),
          }),
        ),
      )
    : undefined;
  const tools = [
    ...(lazy ? (toolSearch ? [toolSearch] : []) : deps.tools.select(agent.tools)),
    ...(input.noMeshTools ? [] : (deps.mesh?.toolsFor(agent, input.mesh) ?? [])),
    ...(input.noExtraTools ? [] : (deps.extraTools?.(agent, input) ?? [])),
  ].filter(usable);
  // A web tool the agent can actually call: declared, registered and not turned off (WP5 5a's
  // prompt note follows this, not the raw list, so a dangling name claims nothing).
  const hasWebTools = declaredNames.some(
    (name) => (name === 'web_search' || name === 'web_fetch') && !turnedOff.includes(name) && deps.tools.get(name) !== undefined,
  );
  const hasAskWeb = declaredNames.some(
    (name) => name === 'ask_web' && !turnedOff.includes(name) && deps.tools.get(name) !== undefined,
  );
  const loadSearchedTools = (output: string): void => {
    if (!lazy || !output.includes(TOOL_ACTIVATE_MARK)) return;
    const raw = output.slice(output.lastIndexOf(TOOL_ACTIVATE_MARK) + TOOL_ACTIVATE_MARK.length).trim();
    let names: unknown;
    try {
      names = JSON.parse(raw);
    } catch {
      return;
    }
    if (!Array.isArray(names)) return;
    const allowed = new Set(declaredNames);
    for (const name of names) {
      if (typeof name !== 'string' || !allowed.has(name) || tools.some((tool) => tool.name === name)) continue;
      const tool = deps.tools.get(name);
      if (tool && usable(tool)) tools.push(tool);
    }
  };

  let handoff: { messageId: number; to: string } | undefined;
  const toolContext: ToolContext = {
    traceId,
    thread,
    agent: agent.name,
    ...(folders
      ? { allowedDirs: folders.allowedDirs, readOnlyDirs: folders.readOnlyDirs, sharedDir: folders.sharedDir, workspace: agent.name, ...(shell === 'off' ? {} : { workspaceShell: true }) }
      : {
          // With a working folder, relative paths start there; every allowed folder stays reachable.
          allowedDirs: agent.workingFolder ? [agent.workingFolder, ...deps.allowedDirs] : deps.allowedDirs,
          ...(agent.workingFolder ? { workingFolder: agent.workingFolder } : {}),
          ...(deps.projectRoots?.length ? { projectRoots: deps.projectRoots } : {}),
        }),
    signal,
    mesh: input.mesh,
    requestHandoff: (request) => {
      handoff = request;
    },
  };

  /** Events of tools the CLI runs while the model stream is open (permission asks, results). */
  const sideEvents = new EventQueue();
  /** A tool as the CLI sees it: it asks, and the call goes through the same gate and executor as any other. */
  const bridgeTool = (definition: ToolDefinition): BridgedTool => ({
    name: definition.name,
    description: definition.description,
    inputSchema: definition.inputSchema,
    run: async (rawInput) => {
      const call: ToolCall = { id: randomUUID(), name: definition.name, input: rawInput };
      const toolStartedAt = Date.now();
      const steps = runToolCall(deps, tools, call, toolContext, everyTime, budget);
      let step = await steps.next();
      while (!step.done) {
        sideEvents.push(step.value);
        step = await steps.next();
      }
      const result = step.value;
      deps.usage.logToolCall({
        traceId,
        agent: agent.name,
        tool: definition.name,
        risk: definition.risk ?? 'unknown',
        ok: result.ok,
        durationMs: Date.now() - toolStartedAt,
        ...(result.ok ? {} : { error: result.output }),
      });
      return result.output;
    },
  });
  /**
   * A CLI asking about one of its own tools: the same hooks, policy, grants and questions as a
   * tool of Mimi's. An agent that reads third-party content gets no shell, here either.
   */
  const askForRuntime = async (call: AcpToolCall): Promise<boolean> => {
    const { name, risk } = runtimeToolRisk(call, deps.allowedDirs);
    // `tools` too: a skill of an MCP server makes `use_skill` a reader of third-party text.
    if (risk === 'shell' && (shell === 'off' || [...declaredTools(declaredNames), ...tools].some((tool) => tool.untrustedInput && !tool.allowWithShell))) return false;
    const label = adapterByProvider(modelRef.provider)?.name ?? modelRef.provider;
    const summary = `${label}: ${call.title ?? name}`.slice(0, 500);
    const asked = { title: call.title, locations: call.locations, input: call.rawInput };
    const hooked = await deps.hooks?.preToolUse({ event: 'PreToolUse', tool: name, risk, summary, input: asked, agent: agent.name, thread, traceId });
    if (hooked?.blocked) return false;
    const modeOptions = {
      thread,
      agent: agent.name,
      overrides: deps.agentPermissions?.(agent.name) ?? {},
      mode: deps.agentPermissionMode?.(agent.name),
      ...(risk === 'shell' && (shell === 'ask' || tools.some((tool) => tool.trial)) ? { everyTime: true } : {}),
    };
    const mode = deps.gate.modeFor(name, risk, traceId, modeOptions);
    if (mode !== 'ask') return mode === 'auto';
    const request = deps.gate.createRequest({ traceId, thread, agent: agent.name, tool: name, risk, input: asked, summary, ...(isAlwaysAskTool(name) || modeOptions.everyTime ? { noGrant: true } : {}) });
    sideEvents.push({ type: 'permission-request', request });
    const answered = budget?.waitForUser();
    const decision = await deps.gate.decide(request, signal, modeOptions);
    answered?.();
    sideEvents.push({ type: 'permission-decision', requestId: request.id, decision });
    return decision.allow;
  };
  let model = !bridged
    ? await deps.models.languageModel(activeRef)
    : acp
      ? deps.runtimes!.model(
          modelRef.provider,
          modelRef.model,
          {
            tools: tools.map(bridgeTool),
            permission: askForRuntime,
            activity: (activity) => {
              const name = `cli_${activity.kind}`;
              if (activity.type === 'start') {
                const risk = runtimeToolRisk({ toolCallId: activity.id, kind: activity.kind }, deps.allowedDirs).risk;
                sideEvents.push({ type: 'tool-call', call: { id: activity.id, name, input: activity.input }, risk });
                return;
              }
              sideEvents.push({ type: 'tool-result', result: { callId: activity.id, name, ok: activity.ok, output: activity.output } });
              deps.usage.logToolCall({
                traceId,
                agent: agent.name,
                tool: name,
                risk: 'unknown',
                ok: activity.ok,
                durationMs: activity.durationMs,
                ...(activity.ok ? {} : { error: activity.output }),
              });
            },
          },
          deps.allowedDirs[0],
        )
      : isAcpRuntime(modelInfo.npm)
        ? await deps.models.languageModel(modelRef)
        : await claudeModelWithTools(modelRef.model, tools.map(bridgeTool), agent.budgets.maxRounds, await (deps.runtimes ? deps.runtimes.claudeProvider() : loadClaudeModule(null)));

  const persist = (role: MessageRole, content: unknown, context?: string, speech?: SpeechStyle) => {
    const clean = role === 'assistant' && speech === undefined ? stripSpeechFromContent(content) : { content };
    return deps.messages.append({
      thread,
      traceId,
      agent: agent.name,
      role,
      content: clean.content,
      text: extractText(role, clean.content),
      speech: speech ?? clean.speech,
      context,
    });
  };

  // Prompt = stable prefix (persona, memory snapshot, summaries) -> raw messages since the
  // last compaction -> the new user message with the volatile block. Only the tail is new.
  const state = deps.threads.ensureState(thread, () => deps.memory.renderSnapshot());
  const places = folders ? (deps.workspacePaths?.(agent.name) ?? { own: folders.allowedDirs[0]!, shared: folders.sharedDir }) : undefined;
  const system = buildSystem({
    agent,
    workingDir: agent.workingFolder ?? (places ? places.own : deps.workingDir ? deps.workingDir() : deps.allowedDirs[0]),
    extras: [places ? ownFolderNote(settings, places, turnedOff, folders!.problems) : offToolsNote(turnedOff), webToolsNote(hasWebTools, hasAskWeb, isCodeAgentName(agent.name)), deps.promptExtras?.(agent), input.instructions].filter(Boolean).join('\n\n'),
    memorySnapshot: state.memorySnapshot,
    summaries: deps.threads.activeSummaries(thread),
    vars: deps.promptVars?.(agent),
  });
  // Without a message of its own (a group member answering the others), the run still
  // stores a row: it carries the volatile block, so the prompt can be rebuilt byte for byte.
  const userMessageId = persist(
    'user',
    input.userText ?? '',
    volatileContext(
      deps.now?.() ?? new Date(),
      timeZoneName(deps.timezone),
      [deps.contextExtras?.(agent), input.context].filter(Boolean).join('\n'),
    ),
  );
  if (input.attachments?.length) deps.media?.link(input.attachments, userMessageId);
  const tail = deps.messages.after(thread, state.summarizedThrough);
  // A model that can see documents gets the files themselves, not only their description.
  const wantsImages = activeInfo.imageInput;
  const wantsPdf = activeInfo.inputs?.includes('pdf') ?? false;
  const media =
    deps.media && (wantsImages || wantsPdf)
      ? deps.media.promptFiles(
          tail.filter((message) => message.role === 'user').map((message) => message.id),
          { images: wantsImages ? MAX_PROMPT_IMAGES : 0, pdfs: wantsPdf ? MAX_PROMPT_PDFS : 0 },
        )
      : undefined;
  const messages = buildHistory(tail, agent.name, { group: input.group, media });
  let providerOptions = providerOptionsFor(activeInfo);

  const runId = deps.usage.startRun({ traceId, agent: agent.name, model: activeRef });
  // What this call actually used, recorded at the provider boundary — dialect/product from the
  // resolved runtime, endpoint from the provider's configured base URL, identity from this machine.
  const callLocation = `${hostname()} · ${timeZoneName(deps.timezone)}`;
  const detailFor = (info: typeof activeInfo, extra: Record<string, unknown> = {}) => ({
    streaming: true,
    protocol: info.npm,
    product: info.ref.provider,
    endpoint: info.baseURL ?? null,
    method: bridged ? null : 'POST',
    sessionId: thread,
    userAgent: 'Mimi-Core',
    location: callLocation,
    // The headers Mimi hands the SDK for this model (allowlist-filtered by the logger);
    // absent for plain providers, whose rows keep request_headers NULL rather than guessed.
    headers: info.requestHeaders,
    ...extra,
  });
  const startedAt = Date.now();
  const total: UsageSnapshot = { inputTokens: 0, outputTokens: 0, cachedTokens: 0, costUsd: 0 };
  let rounds = 0;
  /** A turn that already called a tool is never retried on another model: no duplicate side effects. */
  let callsThisRun = 0;
  let contextTokens = 0;
  let text = '';
  let speech: SpeechStyle | undefined;
  let reason: RunFinishReason = 'stop';
  let error: string | undefined;
  let errorCode: string | undefined;
  /** Some models end a turn with no text at all (everything went into reasoning); they get one more go. */
  let nudged = false;
  /** The rounds are used up: one last call without tools, so the turn ends with an answer and not in silence. */
  let closing = false;

  yield { type: 'run-start', traceId, agent: agent.name, model: formatModelRef(activeRef), userMessageId };
  if (startSwitch) yield { type: 'model-switch', ...startSwitch };

  try {
    while (true) {
      if (signal?.aborted) {
        reason = 'aborted';
        break;
      }
      const exhausted = budget?.exhausted();
      if (exhausted) {
        reason = 'trace_budget';
        error = exhausted;
        errorCode = 'E-BUDGET';
        break;
      }
      rounds++;
      text = '';
      const callStartedAt = Date.now();
      const recovered = failover && !bridged ? failover.recover() : null;
      if (recovered) {
        activeRef = withEffort(failover!.currentRef());
        activeInfo = deps.models.info(activeRef);
        providerOptions = providerOptionsFor(activeInfo);
        model = await deps.models.languageModel(activeRef);
        yield { type: 'model-switch', from: recovered.from, to: recovered.to, reason: recovered.reason, code: recovered.code };
      }
      const prompt = withCacheBreakpoints(activeInfo.npm, system, messages);
      deps.sentPrompts?.keep(thread, { at: new Date().toISOString(), model: formatModelRef(activeRef), system, messages, tools });
      // A provider that accepts the request and then goes silent would hold the turn (and, in a
      // group, every agent queued behind it) until someone presses stop: cut the call instead.
      const roundAbort = new AbortController();
      const forwardAbort = () => roundAbort.abort();
      signal?.addEventListener('abort', forwardAbort, { once: true });
      const STALL_MS = stallMs();
      let stalled = false;
      let stallTimer: ReturnType<typeof setTimeout> | undefined;
      // A CLI that runs the tools itself is silent while one runs, and while the user is being
      // asked (minutes): that is not a model gone quiet, so the clock stops until it is over.
      const waitingOn = new Set<string>();
      const watchStall = () => {
        if (STALL_MS <= 0) return;
        clearTimeout(stallTimer);
        if (waitingOn.size > 0) return;
        stallTimer = setTimeout(() => {
          stalled = true;
          roundAbort.abort();
        }, STALL_MS);
      };
      const stopWatching = () => {
        clearTimeout(stallTimer);
        signal?.removeEventListener('abort', forwardAbort);
      };
      watchStall();
      const result = streamText({
        model,
        instructions: prompt.system,
        messages: prompt.messages,
        // Rebuilt every round so tools loaded by tool_search are offered at once.
        tools: bridged ? undefined : toSdkTools(tools),
        // The tools stay listed (the prompt cache and earlier calls need them); they are only not to be used.
        ...(closing ? { toolChoice: 'none' as const } : {}),
        providerOptions,
        ...activeRef.params,
        abortSignal: roundAbort.signal,
        // Errors arrive as stream parts and are handled below; skip the default console dump.
        onError: () => {},
      });

      const calls: ToolCall[] = [];
      let usage: LanguageModelUsage | undefined;
      let aborted = false;
      let ttftMs: number | null = null;
      /** The first SDK-reported TTFT wins; later steps must not overwrite the first value. */
      let sdkTtftMs: number | null = null;
      let stopReason: string | null = null;
      // One usage row per call, whichever exit (success, abort, error, stall) records it first.
      let usageLogged = false;
      const recordCall = (detail: Record<string, unknown>) => {
        if (usageLogged) return undefined;
        usageLogged = true;
        return deps.usage.logCall({
          runId, traceId, agent: agent.name, kind: 'chat', model: activeInfo,
          inputTokens: usage?.inputTokens ?? 0,
          outputTokens: usage?.outputTokens ?? 0,
          cachedTokens: usage?.inputTokenDetails.cacheReadTokens ?? 0,
          cacheWriteTokens: usage?.inputTokenDetails.cacheWriteTokens ?? 0,
          reasoningTokens: usage?.outputTokenDetails.reasoningTokens ?? 0,
          durationMs: Date.now() - callStartedAt,
          ...detailFor(activeInfo, detail),
        });
      };
      // The voice direction line is metadata, not answer text; keep it out of the
      // live stream too so the CLI and any other client never show the brackets.
      const stream = {
        buffer: '',
        settled: false,
        push(delta: string): string {
          if (this.settled) return delta;
          this.buffer += delta;
          if (!this.buffer.trimStart().startsWith('[')) {
            this.settled = true;
            const visible = this.buffer;
            this.buffer = '';
            return visible;
          }
          if (this.buffer.indexOf('\n') === -1 && this.buffer.length < 600) return '';
          return this.release();
        },
        release(): string {
          const parsed = parseSpeech(this.buffer);
          const visible = parsed.speech ? parsed.text : this.buffer;
          this.buffer = '';
          this.settled = true;
          return visible;
        },
        flush(): string {
          return this.settled ? '' : this.release();
        },
      };
      try {
        for await (const item of withSideEvents(result.stream, sideEvents)) {
          if ('event' in item) {
            const event = item.event;
            if (event.type === 'tool-call') waitingOn.add(`tool:${event.call.id}`);
            if (event.type === 'tool-result') waitingOn.delete(`tool:${event.result.callId}`);
            if (event.type === 'permission-request') waitingOn.add(`ask:${event.request.id}`);
            if (event.type === 'permission-decision') waitingOn.delete(`ask:${event.requestId}`);
          }
          watchStall();
          if ('event' in item) {
            yield item.event;
            continue;
          }
          const part = item.part;
          if (ttftMs === null && (part.type === 'text-delta' || part.type === 'reasoning-start' || part.type === 'reasoning-delta' || part.type === 'tool-call' || part.type === 'tool-input-delta')) {
            ttftMs = Date.now() - callStartedAt;
          }
          if (part.type === 'text-delta') {
            text += part.text;
            const visible = stream.push(part.text);
            if (visible) yield { type: 'text-delta', text: visible };
          } else if (part.type === 'reasoning-start') {
            // Thinking began. Some models think without ever revealing the text (an empty reasoning
            // part), so say so at once with an empty delta: a client shows the wait from here.
            yield { type: 'reasoning-delta', text: '' };
          } else if (part.type === 'reasoning-delta') {
            // The model's thinking: shown (to clients that asked) but never stored as the answer.
            yield { type: 'reasoning-delta', text: part.text };
          } else if (part.type === 'tool-input-start') {
            // A tool call began; its arguments may be long or secret, so only the name goes out.
            yield { type: 'tool-input-start', id: part.id, name: part.toolName };
          } else if (part.type === 'tool-call') {
            if (part.providerExecuted) continue; // the CLI already ran it through the bridge
            callsThisRun++;
            calls.push({ id: part.toolCallId, name: part.toolName, input: part.input });
          } else if (part.type === 'finish-step') {
            usage = part.usage;
            stopReason = part.rawFinishReason ?? part.finishReason ?? null;
            // The SDK's own time-to-first-output for this step; the delta timing above is the fallback.
            // Only the first SDK value sticks — a later step's is not the first output of the call.
            const sdkTtft = (part as { performance?: { timeToFirstOutputMs?: number | null } }).performance?.timeToFirstOutputMs;
            if (sdkTtftMs === null && typeof sdkTtft === 'number' && Number.isFinite(sdkTtft)) {
              sdkTtftMs = Math.round(sdkTtft);
              ttftMs = sdkTtftMs;
            }
          } else if (part.type === 'abort') {
            aborted = true;
          } else if (part.type === 'error') {
            throw part.error;
          }
        }
      } catch (caught) {
        // Record the failed attempt at the boundary it died on: HTTP error = fail, stopped by
        // the user = cancel, never got a status (local/config/abort before firing) = reject.
        // A stalled (timed-out) call has no status either, but it did fire, so it is a fail.
        const status = httpStatusOf(caught);
        // Our own stall cut aborts the round too, but that is a timeout, never a user cancel.
        const isAbort = !stalled && (aborted || signal?.aborted === true || (caught as { name?: string })?.name === 'AbortError');
        // "Reached the provider" = any sign of life from it: a stall cut, a first token, or usage.
        const fired = stalled || ttftMs !== null || usage !== undefined;
        const errorUrl = (caught as { url?: unknown })?.url;
        recordCall({
          outcome: isAbort ? 'cancel' : status !== null || fired ? 'fail' : 'reject',
          httpStatus: isAbort || stalled ? null : status,
          ttftMs,
          stopReason: stalled
            ? 'timeout'
            : stopReason ?? (isAbort ? 'cancelled by user' : status !== null || fired ? '— (error)' : classifyError(caught).code),
          ...(typeof errorUrl === 'string' && errorUrl ? { endpoint: errorUrl } : {}),
        });
        if (stalled) throw new Error(`E-TIMEOUT: the model sent nothing for ${Math.round(STALL_MS / 1000)} s, so the call was cut`);
        // Only a call that never reached a tool is safe to repeat. The switch is a user-visible event,
        // and the failed attempt does not use up a model round.
        const switched = failover && !bridged && callsThisRun === 0 ? failover.fail(caught, retryAfterOf(caught)) : null;
        if (switched) {
          activeRef = withEffort(failover!.currentRef());
          activeInfo = deps.models.info(activeRef);
          providerOptions = providerOptionsFor(activeInfo);
          model = await deps.models.languageModel(activeRef);
          text = '';
          usage = undefined;
          rounds--;
          yield { type: 'model-switch', ...switched };
          continue;
        }
        throw isClaudeSubscription(modelInfo.npm) ? claudeSignInError(caught, deps.runtimes?.claudeComponent()?.program) : caught;
      } finally {
        stopWatching();
      }
      if (stalled) {
        // The stream ended quietly instead of throwing: record the timed-out call once, here,
        // before throwing — after the throw nothing would log it at all.
        recordCall({ outcome: 'fail', httpStatus: null, ttftMs, stopReason: 'timeout' });
        throw new Error(`E-TIMEOUT: the model sent nothing for ${Math.round(STALL_MS / 1000)} s, so the call was cut`);
      }
      const rest = stream.flush();
      if (rest) yield { type: 'text-delta', text: rest };
      if (aborted) {
        recordCall({ outcome: 'cancel', httpStatus: null, ttftMs, stopReason: stopReason ?? 'cancelled by user' });
        reason = 'aborted';
        break;
      }

      // The SDK rejects malformed calls (unknown tool, bad input) itself and puts the
      // error result in the response; only the calls still open are ours to run.
      const rejected = new Map<string, string>();
      // The CLI ran several steps inside this one call; its tool traffic was shown as events
      // already, and only the written answer belongs in the transcript.
      if (bridged) usage = await result.totalUsage;
      for (const response of await result.responseMessages) {
        const raw = bridged ? textOnly(response) : response;
        if (!raw) continue;
        // Keep the direction line out of the transcript the model sees next round too.
        const clean = raw.role === 'assistant' ? stripSpeechFromContent(raw.content) : { content: raw.content };
        const message: ModelMessage = clean.content === raw.content ? raw : ({ ...raw, content: clean.content } as ModelMessage);
        messages.push(message);
        if (message.role === 'system') continue;
        const storedContent = message.role === 'assistant' ? redactedContent(message.content, tools) : message.content;
        const storedId = persist(message.role, storedContent as typeof message.content, undefined, clean.speech);
        // Files a tool of this round sends are shown under the message that called it.
        if (message.role === 'assistant') toolContext.messageId = storedId;
        if (message.role !== 'tool') continue;
        for (const part of message.content) {
          if (part.type !== 'tool-result') continue;
          const value = 'value' in part.output ? part.output.value : undefined;
          rejected.set(part.toolCallId, typeof value === 'string' ? value : 'Tool call rejected.');
        }
      }

      // A completed stream answered: HTTP 200 at the boundary (the SDK would have thrown otherwise).
      const snapshot = recordCall({ outcome: 'success', httpStatus: bridged ? null : 200, ttftMs, stopReason })!;
      total.inputTokens += snapshot.inputTokens;
      total.outputTokens += snapshot.outputTokens;
      total.cachedTokens += snapshot.cachedTokens;
      total.costUsd += snapshot.costUsd;
      if (snapshot.costUnknown) total.costUnknown = true;
      if (snapshot.costUncertain) total.costUncertain = true;
      contextTokens = snapshot.inputTokens + snapshot.outputTokens;
      budget?.charge(contextTokens);
      yield { type: 'usage', round: rounds, usage: snapshot };

      if (bridged && handoff) {
        reason = 'handoff';
        break;
      }
      if (calls.length === 0) {
        if (closing) {
          reason = 'max_rounds';
          break;
        }
        if (parseSpeech(text).text.trim() || nudged || rounds >= agent.budgets.maxRounds) break;
        nudged = true;
        // Not stored: it only steers this run.
        messages.push({ role: 'user', content: '(Your last reply came out empty. Write your answer to the message above now, as plain text.)' });
        continue;
      }

      const results: ToolResult[] = [];
      for (const call of calls) {
        const rejection = rejected.get(call.id);
        if (closing && rejection === undefined) {
          // Asked for no more tools and called one all the same: answered, so the stored history stays valid, but not run.
          results.push({ callId: call.id, name: call.name, ok: false, output: 'Not run: this turn has used all its steps.' });
          continue;
        }
        if (rejection === undefined) {
          const definition = tools.find((candidate) => candidate.name === call.name);
          const toolStartedAt = Date.now();
          const result = yield* runToolCall(deps, tools, call, toolContext, everyTime, budget);
          results.push(result);
          deps.usage.logToolCall({
            traceId,
            agent: agent.name,
            tool: call.name,
            risk: definition?.risk ?? 'unknown',
            ok: result.ok,
            durationMs: Date.now() - toolStartedAt,
            ...(result.ok ? {} : { error: result.output }),
            ...inputLine(definition, call.input),
          });
          loadSearchedTools(result.output);
          continue;
        }
        yield { type: 'tool-call', call: redactedCall(call, tools), risk: null };
        yield {
          type: 'tool-result',
          result: { callId: call.id, name: call.name, ok: false, output: rejection },
        };
        deps.usage.logToolCall({
          traceId,
          agent: agent.name,
          tool: call.name,
          risk: 'unknown',
          ok: false,
          durationMs: 0,
          error: rejection,
        });
      }
      if (results.length > 0) {
        const toolMessage: ModelMessage = {
          role: 'tool',
          content: results.map((toolResult) => ({
            type: 'tool-result' as const,
            toolCallId: toolResult.callId,
            toolName: toolResult.name,
            output: { type: toolResult.ok ? 'text' : 'error-text', value: toolResult.output },
          })),
        };
        messages.push(toolMessage);
        persist('tool', toolMessage.content);
      }

      if (handoff) {
        reason = 'handoff';
        break;
      }
      // A user who keeps long conversations (a compaction size) needs room for a few rounds of that size in one turn;
      // the limit of the whole trace (mesh.max_trace_tokens, raised the same way) still holds above it.
      if (total.inputTokens + total.outputTokens >= Math.max(agent.budgets.maxTokens, 4 * (deps.compactAtTokens?.() ?? 0))) {
        reason = 'max_tokens';
        break;
      }
      if (rounds >= agent.budgets.maxRounds) {
        if (closing || bridged || budget?.exhausted()) {
          reason = 'max_rounds';
          break;
        }
        closing = true;
        // Not stored: it only steers this run.
        messages.push({
          role: 'user',
          content:
            '(You have used every step of this turn and cannot call tools any more. Answer the message above now, in its language, from what you found so far. Say plainly what is still missing or not done.)',
        });
      }
    }
  } catch (caught) {
    reason = signal?.aborted ? 'aborted' : 'error';
    if (reason === 'error') {
      const classified = classifyError(caught);
      error = classified.message;
      errorCode = classified.code;
    }
  }

  deps.usage.finishRun(runId, {
    status: reason,
    rounds,
    usage: total,
    durationMs: Date.now() - startedAt,
    error,
  });
  const spoken = parseSpeech(text);
  text = spoken.text;
  speech = spoken.speech;
  yield {
    type: 'run-finish',
    traceId,
    reason,
    rounds,
    usage: total,
    contextTokens,
    text,
    speech,
    handoff: reason === 'handoff' ? handoff : undefined,
    error,
    errorCode,
  };
}
