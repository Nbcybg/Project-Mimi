import type { ChatMessageView, StoredMessage } from '@mimi/shared';

/** A long output keeps its start and its end: what failed is usually at the bottom. */
const OUTPUT_HEAD = 6000;
const OUTPUT_TAIL = 2000;
/** How much of one call's input (a file's content, the two sides of an edit) goes back to a client. */
const INPUT_BUDGET = 16_000;

export const clipOutput = (text: string): string =>
  text.length <= OUTPUT_HEAD + OUTPUT_TAIL ? text : `${text.slice(0, OUTPUT_HEAD)}\n…\n${text.slice(-OUTPUT_TAIL)}`;

/** The input with its strings cut so that all of them together stay within the budget; the shape is kept. */
export function clipInput(input: unknown, budget = INPUT_BUDGET): unknown {
  let left = budget;
  const walk = (value: unknown): unknown => {
    if (typeof value === 'string') {
      const kept = value.length <= left ? value : `${value.slice(0, left)}…`;
      left = Math.max(0, left - value.length);
      return kept;
    }
    if (Array.isArray(value)) return value.map(walk);
    if (value && typeof value === 'object') return Object.fromEntries(Object.entries(value).map(([key, entry]) => [key, walk(entry)]));
    return value;
  };
  return walk(input);
}

interface Part {
  type?: string;
  toolCallId?: unknown;
  input?: unknown;
  output?: { type?: string; value?: unknown };
}

const partsOf = (message: StoredMessage | undefined, type: string): Part[] =>
  message && Array.isArray(message.content) ? (message.content as Part[]).filter((part) => part?.type === type) : [];

/**
 * What a Code session shows under each command: whether it worked, what it printed and what it was given.
 * The loop already stores both halves (the call in the assistant message, the result in a `tool` message
 * after it); this joins them. `toolRows` are the thread's `tool` messages, oldest first.
 */
export function withToolDetail(views: ChatMessageView[], rows: StoredMessage[], toolRows: StoredMessage[]): ChatMessageView[] {
  const byId = new Map(rows.map((row) => [row.id, row]));
  return views.map((view) => {
    if (view.tools.length === 0) return view;
    const calls = partsOf(byId.get(view.id), 'tool-call');
    const later = toolRows.filter((row) => row.id > view.id);
    const tools = view.tools.map((tool, index) => {
      const call = calls[index];
      if (!call) return tool;
      const id = String(call.toolCallId ?? '');
      let result: Part | undefined;
      for (const row of later) {
        result = partsOf(row, 'tool-result').find((part) => String(part.toolCallId ?? '') === id);
        if (result) break;
      }
      const given = { ...tool, id, input: clipInput(call.input ?? {}) };
      // A call with no stored result (the turn was stopped) says neither "worked" nor "failed".
      if (!result?.output) return given;
      const { type = 'text', value } = result.output;
      const output = typeof value === 'string' ? value : JSON.stringify(value ?? '');
      return { ...given, ok: !type.startsWith('error') && type !== 'execution-denied', output: clipOutput(output) };
    });
    return { ...view, tools };
  });
}
