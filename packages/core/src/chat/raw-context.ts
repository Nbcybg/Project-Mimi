/**
 * The text a session's model was really given, for the Workspace's "raw context" page. The loop hands over
 * what it sent at every call (`SentPrompts`); a session with no call since the core started is put together
 * again from what is stored, and the page says so. Every text leaves here through `redact`.
 */
import type { RawContextBlock, RawContextView } from '@mimi/shared';
import type { ModelMessage, SystemModelMessage } from 'ai';
import { z } from 'zod';
import type { AgentDefinition } from '../agents/loader.ts';
import type { AgentLoopDeps } from '../loop/agent-loop.ts';
import { buildHistory, buildSystem } from '../loop/prompt-builder.ts';
import { estimateTokens } from '../loop/tokens.ts';
import type { ToolDefinition } from '../tools/registry.ts';
import { offeredTools } from './context-detail.ts';

export interface SentPrompt {
  at: string;
  model: string;
  system: SystemModelMessage[];
  messages: ModelMessage[];
  tools: ToolDefinition[];
}

/** The last prompt of each of the newest threads. In memory only: it is for looking at, not a second history. */
export class SentPrompts {
  private readonly byThread = new Map<string, SentPrompt>();
  private readonly max: number;

  constructor(max = 12) {
    this.max = max;
  }

  /** The lists are copied: the loop goes on adding to its own. */
  keep(thread: string, prompt: SentPrompt): void {
    this.byThread.delete(thread);
    this.byThread.set(thread, { ...prompt, system: [...prompt.system], messages: [...prompt.messages], tools: [...prompt.tools] });
    if (this.byThread.size > this.max) this.byThread.delete(this.byThread.keys().next().value!);
  }

  get(thread: string): SentPrompt | undefined {
    return this.byThread.get(thread);
  }
}

/** One block shows this much, and the page this much in all; what is left out is counted, never silent. */
const BLOCK_CHARS = 60_000;
const TOTAL_CHARS = 1_500_000;

const pretty = (value: unknown): string => (typeof value === 'string' ? value : (JSON.stringify(value, null, 2) ?? ''));

function schemaOf(tool: ToolDefinition): unknown {
  try {
    return z.toJSONSchema(tool.inputSchema as z.ZodType, { unrepresentable: 'any' });
  } catch {
    return tool.inputSchema ?? {};
  }
}

type Draft = Pick<RawContextBlock, 'kind' | 'name'> & { text: string };

/** One message as blocks: its words, its thinking, its tool calls and their results; a file is named, not dumped. */
function blocksOf(message: ModelMessage): Draft[] {
  if (message.role === 'system') return [{ kind: 'system', text: message.content }];
  const plain = message.role === 'tool' ? ('tool-result' as const) : message.role;
  if (typeof message.content === 'string') return [{ kind: plain, text: message.content }];
  return (message.content as Array<Record<string, unknown> & { type: string }>).map((part): Draft => {
    const name = typeof part.toolName === 'string' ? part.toolName : undefined;
    switch (part.type) {
      case 'text':
        return { kind: plain, text: String(part.text ?? '') };
      case 'reasoning':
        return { kind: 'thinking', text: String(part.text ?? '') };
      case 'tool-call':
        return { kind: 'tool-call', ...(name ? { name } : {}), text: pretty(part.input) };
      case 'tool-result': {
        const output = part.output as { value?: unknown } | undefined;
        return { kind: 'tool-result', ...(name ? { name } : {}), text: pretty(output && 'value' in output ? output.value : output) };
      }
      case 'file':
      case 'image':
        return { kind: 'file', name: String(part.filename ?? part.mediaType ?? 'file'), text: `[${String(part.mediaType ?? 'file')}]` };
      default:
        return { kind: plain, text: pretty(part) };
    }
  });
}

/** What the next call would be given, from what is stored. */
function rebuilt(deps: AgentLoopDeps, thread: string, agent: AgentDefinition): Omit<SentPrompt, 'at' | 'model'> {
  const state = deps.threads.ensureState(thread, () => deps.memory.renderSnapshot());
  return {
    system: buildSystem({
      agent,
      workingDir: agent.workingFolder ?? deps.workingDir?.(),
      extras: deps.promptExtras?.(agent),
      memorySnapshot: state.memorySnapshot,
      summaries: deps.threads.activeSummaries(thread),
      vars: deps.promptVars?.(agent),
    }),
    messages: buildHistory(deps.messages.after(thread, state.summarizedThrough), agent.name),
    tools: offeredTools(deps, agent),
  };
}

export function rawContext(deps: AgentLoopDeps, thread: string, agent: AgentDefinition, redact: (text: string) => string): RawContextView {
  const sent = deps.sentPrompts?.get(thread);
  const prompt = sent ?? rebuilt(deps, thread, agent);
  const drafts: Draft[] = [
    ...prompt.system.map((block) => ({ kind: 'system' as const, text: block.content })),
    // The order a provider puts them in: the tools stand with the fixed part, before the conversation.
    ...prompt.tools.map((tool) => ({ kind: 'tool' as const, name: tool.name, text: `${tool.description}\n\n${pretty(schemaOf(tool))}` })),
    ...prompt.messages.flatMap(blocksOf),
  ];
  let room = TOTAL_CHARS;
  const blocks = drafts
    .filter((draft) => draft.text.length > 0)
    .map((draft): RawContextBlock => {
      // Redacted before it is cut: a secret on the edge must not come through in half.
      const whole = redact(draft.text);
      const text = whole.slice(0, Math.min(BLOCK_CHARS, room));
      room -= text.length;
      return {
        kind: draft.kind,
        ...(draft.name ? { name: draft.name } : {}),
        text,
        tokens: estimateTokens(draft.text),
        ...(text.length < whole.length ? { cutChars: whole.length - text.length } : {}),
      };
    });
  return { source: sent ? 'sent' : 'rebuilt', at: sent?.at ?? null, model: sent?.model ?? '', blocks };
}
