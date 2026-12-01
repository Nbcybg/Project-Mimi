import { randomUUID } from 'node:crypto';
import type {
  LanguageModelV4,
  LanguageModelV4CallOptions,
  LanguageModelV4FinishReason,
  LanguageModelV4Message,
  LanguageModelV4StreamPart,
  LanguageModelV4Usage,
} from '@ai-sdk/provider';
import { estimateTokens } from '../../loop/tokens.ts';
import type { BridgedTool } from '../claude-subscription.ts';
import {
  ACP_PROTOCOL_VERSION,
  type AcpConfigOption,
  AcpConnection,
  type AcpContentBlock,
  AcpError,
  type AcpHandlers,
  type AcpPermissionOption,
  type AcpToolCall,
  type AcpUpdate,
  modelChoices,
} from './acp-client.ts';
import { CLI_DEFAULT_MODEL, type RuntimeAdapter, runtimeEnv } from './adapters.ts';
import type { RuntimeLaunch } from './locate.ts';
import { startToolBridge, type ToolBridge } from './tool-bridge.ts';

/** Starting a CLI and opening a session; the first start of one can be slow. */
const SETUP_TIMEOUT_MS = 90_000;
/** After "cancel", how long the CLI has to stop by itself. */
const CANCEL_GRACE_MS = 3000;
const HISTORY_RESULT_CHARS = 1500;

/** What the CLI did with one of its own tools. */
export type RuntimeActivity =
  | { type: 'start'; id: string; kind: string; title: string; input: unknown }
  | { type: 'end'; id: string; kind: string; ok: boolean; output: string; durationMs: number };

export interface RuntimeTurn {
  /** Mimi's tools, offered to the CLI through MCP. */
  tools?: BridgedTool[];
  /** Asks about something the CLI wants to do with its own tools. Without it the answer is no. */
  permission?: (toolCall: AcpToolCall) => Promise<boolean>;
  activity?: (event: RuntimeActivity) => void;
}

export interface AcpModelOptions {
  adapter: RuntimeAdapter;
  modelId: string;
  /** Resolved at call time, so installing or updating the CLI applies to the next turn. */
  launch: () => RuntimeLaunch;
  cwd: () => string;
  env?: NodeJS.ProcessEnv;
  turn?: RuntimeTurn;
}

const kindOf = (kind: string | undefined) => (kind && /^[a-z_]+$/.test(kind) ? kind : 'other');

/**
 * Is this call one of Mimi's own tools, seen from the CLI's side? Those pass Mimi's gate when
 * they run, so asking here as well would ask twice. The match is strict on purpose: only the
 * exact names CLIs give an MCP tool of the server "mimi", never for a call that runs, edits,
 * deletes or moves something, and never when the input is a command line.
 */
export function isBridgedCall(toolCall: AcpToolCall & { name?: string }, tools: readonly string[]): boolean {
  if (toolCall.kind && !['other', 'read', 'search', 'think', 'fetch'].includes(toolCall.kind)) return false;
  const input = toolCall.rawInput;
  if (input && typeof input === 'object' && 'command' in input) return false;
  const given = [toolCall.name, toolCall.title].filter((value): value is string => typeof value === 'string');
  return tools.some((tool) =>
    given.some((value) => value === `mcp__mimi__${tool}` || value === `mimi__${tool}` || value === `mimi_${tool}` || value === `${tool} (mimi MCP Server)`),
  );
}

/** The option that carries the user's decision. "Always" is never chosen: Mimi keeps being the one asked. */
export function permissionOption(options: AcpPermissionOption[], allow: boolean): string | null {
  const wanted = allow ? ['allow_once'] : ['reject_once', 'reject_always'];
  for (const kind of wanted) {
    const found = options.find((option) => option.kind === kind);
    if (found) return found.optionId;
  }
  return null;
}

function textOfResult(output: unknown): string {
  const value = (output as { value?: unknown } | undefined)?.value;
  const text = typeof value === 'string' ? value : JSON.stringify(value ?? output ?? '');
  return text.length > HISTORY_RESULT_CHARS ? `${text.slice(0, HISTORY_RESULT_CHARS)}…` : text;
}

function lines(message: LanguageModelV4Message): string {
  if (message.role === 'system') return message.content;
  return message.content
    .map((part) => {
      if (part.type === 'text') return part.text;
      if (part.type === 'tool-call') return `[used tool ${part.toolName}]`;
      if (part.type === 'tool-result') return `[result of ${part.toolName}: ${textOfResult(part.output)}]`;
      if (part.type === 'file') return `[file: ${part.filename ?? part.mediaType}]`;
      return '';
    })
    .filter(Boolean)
    .join('\n');
}

/**
 * Each turn is a new CLI session: Mimi's stored conversation is the one that counts (it can be
 * rewound, compacted and edited), so the whole of it is written into one prompt.
 */
export function renderPrompt(prompt: LanguageModelV4Message[], images: boolean): AcpContentBlock[] {
  const system = prompt.filter((message) => message.role === 'system').map(lines).join('\n\n').trim();
  const rest = prompt.filter((message) => message.role !== 'system');
  let lastUser = -1;
  rest.forEach((message, index) => {
    if (message.role === 'user') lastUser = index;
  });
  const current = lastUser >= 0 ? rest.slice(lastUser) : rest;
  const earlier = lastUser >= 0 ? rest.slice(0, lastUser) : [];
  const label = { user: 'User', assistant: 'You', tool: 'Tool' } as const;
  const history = earlier.map((message) => `${label[message.role as keyof typeof label]}: ${lines(message)}`).join('\n\n');
  const sections = [
    system && `<instructions>\n${system}\n</instructions>`,
    history && `<conversation-so-far>\n${history}\n</conversation-so-far>`,
    `<message-to-answer>\n${current.map(lines).join('\n\n')}\n</message-to-answer>`,
  ].filter(Boolean);
  const blocks: AcpContentBlock[] = [{ type: 'text', text: sections.join('\n\n') }];
  const latest = current[0];
  if (images && latest && latest.role === 'user') {
    for (const part of latest.content) {
      if (part.type !== 'file' || !part.mediaType.startsWith('image/')) continue;
      const data = (part.data as { type?: string; data?: unknown }).type === 'data' ? (part.data as { data: unknown }).data : part.data;
      const base64 = typeof data === 'string' ? data : data instanceof Uint8Array ? Buffer.from(data).toString('base64') : null;
      if (base64 && !/^https?:/i.test(base64)) blocks.push({ type: 'image', data: base64, mimeType: part.mediaType });
    }
  }
  return blocks;
}

function describeContent(content: unknown): string {
  if (!Array.isArray(content)) return '';
  return content
    .map((item) => {
      const entry = item as { type?: string; content?: { text?: string }; path?: string };
      if (entry.type === 'content') return entry.content?.text ?? '';
      if (entry.type === 'diff') return `changed ${entry.path}`;
      return '';
    })
    .filter(Boolean)
    .join('\n')
    .slice(0, 8000);
}

interface Session {
  connection: AcpConnection;
  sessionId: string;
  configOptions: AcpConfigOption[] | undefined;
  images: boolean;
  agentName: string;
}

async function openSession(
  adapter: RuntimeAdapter,
  launch: RuntimeLaunch,
  cwd: string,
  env: NodeJS.ProcessEnv,
  handlers: AcpHandlers,
  mcpServers: ToolBridge['server'][],
  onStart: (connection: AcpConnection) => void,
): Promise<Session> {
  const connection = new AcpConnection({ command: launch.command, args: launch.args, env: runtimeEnv(adapter, env), cwd }, handlers);
  onStart(connection);
  try {
    const hello = await connection.request<{ protocolVersion?: number; agentInfo?: { name?: string; version?: string }; agentCapabilities?: { promptCapabilities?: { image?: boolean } } }>(
      'initialize',
      { protocolVersion: ACP_PROTOCOL_VERSION, clientCapabilities: { fs: { readTextFile: false, writeTextFile: false }, terminal: false }, clientInfo: { name: 'mimi', version: '1' } },
      SETUP_TIMEOUT_MS,
    );
    if (hello.protocolVersion !== ACP_PROTOCOL_VERSION) {
      throw new AcpError(`E-CONFIG: ${adapter.name} speaks ACP version ${hello.protocolVersion}; Mimi speaks version ${ACP_PROTOCOL_VERSION}.`);
    }
    const session = await connection.request<{ sessionId: string; configOptions?: AcpConfigOption[] }>('session/new', { cwd, mcpServers }, SETUP_TIMEOUT_MS);
    return {
      connection,
      sessionId: session.sessionId,
      configOptions: session.configOptions,
      images: hello.agentCapabilities?.promptCapabilities?.image === true,
      agentName: [hello.agentInfo?.name, hello.agentInfo?.version].filter(Boolean).join(' '),
    };
  } catch (error) {
    connection.close();
    if (error instanceof AcpError && error.authRequired) throw new AcpError(`E-AUTH: ${adapter.name} is not signed in. ${adapter.loginHint}`, error.code);
    throw error;
  }
}

/** Starts the CLI once to see that it answers and which models it offers. */
export async function probeRuntime(
  adapter: RuntimeAdapter,
  launch: RuntimeLaunch,
  cwd: string,
  env: NodeJS.ProcessEnv = process.env,
): Promise<{ agent: string; models: Array<{ value: string; name: string }> }> {
  const session = await openSession(adapter, launch, cwd, env, { update: () => {}, permission: async () => null }, [], () => {});
  session.connection.close();
  return { agent: session.agentName, models: modelChoices(session.configOptions)?.choices ?? [] };
}

const FINISH: Record<string, LanguageModelV4FinishReason['unified']> = {
  end_turn: 'stop',
  max_tokens: 'length',
  refusal: 'content-filter',
  max_turn_requests: 'other',
  cancelled: 'other',
};

/**
 * A model that is a CLI agent: one call is one whole turn of the agent, tools and all.
 * Only its written answer comes out as text; what it did goes to `turn.activity`.
 */
export function createAcpModel(options: AcpModelOptions): LanguageModelV4 {
  const { adapter, modelId, turn = {} } = options;

  async function run(call: LanguageModelV4CallOptions, emit: (part: LanguageModelV4StreamPart) => void, onStart: (connection: AcpConnection) => void): Promise<void> {
    const tools = turn.tools ?? [];
    const toolNames = tools.map((tool) => tool.name);
    const seen = new Map<string, { kind: string; startedAt: number; output: string; hidden: boolean; done: boolean }>();
    let used: number | undefined;
    let answer = '';
    let messageId: unknown;
    /** A tool ran since the last text: what follows is a new paragraph. */
    let paragraph = false;
    let textId: string | null = null;
    let thoughtId: string | null = null;
    let live = false;

    const closeBlocks = () => {
      if (textId) emit({ type: 'text-end', id: textId });
      if (thoughtId) emit({ type: 'reasoning-end', id: thoughtId });
      textId = thoughtId = null;
    };

    const track = (update: AcpUpdate | (AcpToolCall & { name?: string })) => {
      const id = update.toolCallId;
      if (!id) return;
      let entry = seen.get(id);
      if (!entry) {
        const kind = kindOf(update.kind);
        entry = { kind, startedAt: Date.now(), output: '', hidden: isBridgedCall(update as AcpToolCall, toolNames), done: false };
        seen.set(id, entry);
        if (!entry.hidden) {
          turn.activity?.({ type: 'start', id, kind, title: update.title ?? kind, input: { title: update.title, ...(update.locations ? { locations: update.locations } : {}), ...(update.rawInput === undefined ? {} : { input: update.rawInput }) } });
        }
      }
      const written = describeContent(update.content);
      if (written) entry.output = written;
      if (!entry.done && (update.status === 'completed' || update.status === 'failed')) {
        entry.done = true;
        if (!entry.hidden) {
          turn.activity?.({ type: 'end', id, kind: entry.kind, ok: update.status === 'completed', output: entry.output, durationMs: Date.now() - entry.startedAt });
        }
      }
    };

    const handlers: AcpHandlers = {
      update: (update) => {
        if (update.sessionUpdate === 'usage_update') used = update.used;
        if (!live) return;
        if (update.sessionUpdate === 'agent_message_chunk' || update.sessionUpdate === 'agent_thought_chunk') {
          const block = update.content as AcpContentBlock | undefined;
          if (block?.type !== 'text' || !block.text) return;
          if (update.sessionUpdate === 'agent_thought_chunk') {
            if (!thoughtId) {
              closeBlocks();
              thoughtId = randomUUID();
              emit({ type: 'reasoning-start', id: thoughtId });
            }
            emit({ type: 'reasoning-delta', id: thoughtId, delta: block.text });
            return;
          }
          // A new message id, or text after a tool, starts a new paragraph of the same answer.
          const next = (update as { messageId?: unknown }).messageId;
          const gap = answer && (paragraph || (next && messageId && next !== messageId)) ? '\n\n' : '';
          paragraph = false;
          messageId = next ?? messageId;
          if (!textId) {
            closeBlocks();
            textId = randomUUID();
            emit({ type: 'text-start', id: textId });
          }
          answer += gap + block.text;
          emit({ type: 'text-delta', id: textId, delta: gap + block.text });
          return;
        }
        if (update.sessionUpdate === 'tool_call' || update.sessionUpdate === 'tool_call_update') {
          if (update.sessionUpdate === 'tool_call') paragraph = true;
          track(update);
        }
      },
      permission: async (toolCall, offered) => {
        if (isBridgedCall(toolCall, toolNames)) return permissionOption(offered, true);
        // The question may carry only an id; what was announced before says what it is about.
        const kind = toolCall.kind ?? seen.get(toolCall.toolCallId)?.kind;
        const allow = turn.permission ? await turn.permission({ ...toolCall, kind: kindOf(kind) }) : false;
        return permissionOption(offered, allow);
      },
    };

    let bridge: ToolBridge | undefined;
    let connection: AcpConnection | undefined;
    let sessionId: string | undefined;
    let grace: NodeJS.Timeout | undefined;
    const abort = () => {
      if (connection && sessionId) connection.cancel(sessionId);
      grace = setTimeout(() => connection?.close(), sessionId ? CANCEL_GRACE_MS : 0);
    };
    call.abortSignal?.addEventListener('abort', abort, { once: true });
    try {
      call.abortSignal?.throwIfAborted();
      if (tools.length > 0) bridge = await startToolBridge(tools);
      const session = await openSession(adapter, options.launch(), options.cwd(), options.env ?? process.env, handlers, bridge ? [bridge.server] : [], (started) => {
        connection = started;
        onStart(started);
      });
      sessionId = session.sessionId;
      if (modelId !== CLI_DEFAULT_MODEL) {
        const choices = modelChoices(session.configOptions);
        if (!choices?.choices.some((choice) => choice.value === modelId)) {
          throw new AcpError(`E-MODEL: ${adapter.name} does not offer the model "${modelId}". Pick "${CLI_DEFAULT_MODEL}", or connect the runtime again to refresh its list.`);
        }
        if (choices.current !== modelId) {
          await session.connection.request('session/set_config_option', { sessionId, configId: choices.configId, value: modelId }, SETUP_TIMEOUT_MS);
        }
      }
      call.abortSignal?.throwIfAborted();
      const blocks = renderPrompt(call.prompt, session.images);
      live = true;
      const result = await session.connection.request<{ stopReason?: string }>('session/prompt', { sessionId, prompt: blocks });
      call.abortSignal?.throwIfAborted();
      closeBlocks();
      // ACP reports no tokens per turn. The context figure is the CLI's own when it sends one;
      // everything else is an estimate, and no price is known (the CLI bills its own account).
      const inputTokens = used ?? estimateTokens(blocks[0]!.text ?? '');
      const outputTokens = estimateTokens(answer);
      const usage: LanguageModelV4Usage = {
        inputTokens: { total: inputTokens, noCache: inputTokens, cacheRead: 0, cacheWrite: 0 },
        outputTokens: { total: outputTokens, text: outputTokens, reasoning: 0 },
      };
      const stop = result.stopReason ?? 'end_turn';
      emit({ type: 'finish', usage, finishReason: { unified: FINISH[stop] ?? 'other', raw: stop } });
    } finally {
      for (const [id, entry] of seen) {
        if (!entry.done && !entry.hidden) turn.activity?.({ type: 'end', id, kind: entry.kind, ok: false, output: 'The CLI reported no result.', durationMs: Date.now() - entry.startedAt });
      }
      clearTimeout(grace);
      call.abortSignal?.removeEventListener('abort', abort);
      connection?.close();
      bridge?.close();
    }
  }

  const stream = (call: LanguageModelV4CallOptions): ReadableStream<LanguageModelV4StreamPart> => {
    let connection: AcpConnection | undefined;
    let open = true;
    return new ReadableStream<LanguageModelV4StreamPart>({
      start(controller) {
        controller.enqueue({ type: 'stream-start', warnings: [] });
        const emit = (part: LanguageModelV4StreamPart) => {
          if (open) controller.enqueue(part);
        };
        run(call, emit, (started) => {
          connection = started;
        }).then(
          () => {
            if (open) controller.close();
            open = false;
          },
          (error: unknown) => {
            if (open) controller.error(error);
            open = false;
          },
        );
      },
      cancel() {
        open = false;
        connection?.close();
      },
    });
  };

  return {
    specificationVersion: 'v4',
    provider: adapter.providerId,
    modelId,
    supportedUrls: {},
    doStream: async (call) => ({ stream: stream(call) }),
    doGenerate: async (call) => {
      const reader = stream(call).getReader();
      let text = '';
      let finish: Extract<LanguageModelV4StreamPart, { type: 'finish' }> | undefined;
      while (true) {
        const { done, value } = await reader.read();
        if (done) break;
        if (value.type === 'text-delta') text += value.delta;
        if (value.type === 'finish') finish = value;
      }
      if (!finish) throw new AcpError('The CLI ended without finishing its answer.');
      return { content: [{ type: 'text', text }], finishReason: finish.finishReason, usage: finish.usage, warnings: [] };
    },
  };
}
