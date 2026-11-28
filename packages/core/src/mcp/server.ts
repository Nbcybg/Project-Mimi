import { randomUUID } from 'node:crypto';
import { z } from 'zod';
import type { ToolContext, ToolDefinition } from '@mimi/shared';
import type { ToolExecutor } from '../tools/executor.ts';
import type { ToolCallRecord, UsageLogger } from '../usage/logger.ts';

/**
 * Mimi as an MCP **server** — the parity checklist's item 6: other MCP clients (opencode,
 * Claude Code, …) may use Mimi's tools. Streamable HTTP on the core's `/mcp`, authenticated
 * with its own read-only token (`MIMI_MCP_TOKEN`): the token lists and calls **read-risk
 * tools only** — mail, calendar, memory, search, gallery, `find_symbols`… — never a write,
 * shell or delete, so handing it to another program on the same machine grants reading,
 * not acting. Writes stay in Mimi's own agents, behind their permission gates.
 *
 * The JSON-RPC 2.0 methods of MCP `2025-06-18`: `initialize`, `ping`, `tools/list`,
 * `tools/call` (notifications are accepted silently). The same protocol version Mimi's own
 * MCP client speaks (`mcp/client.ts`).
 */
export const MCP_PROTOCOL_VERSION = '2025-06-18';

export interface McpServerOptions {
  /** The read-risk tools to expose; resolved at call time so a refresh applies at once. */
  tools: () => ToolDefinition<any>[];
  /** Runs the tool: the core's executor, which routes PC tools to the PC agent when one is online. */
  executor: ToolExecutor;
  /** Tool calls land on the cost report like any agent's. */
  usage?: Pick<UsageLogger, 'logToolCall'>;
  /** The folders the tools may read (the core's allowed folders). */
  allowedDirs: string[];
  /** The core's version, announced in `initialize`. */
  version: string;
  /** Test seam. */
  newTraceId?: () => string;
}

interface RpcResponse {
  jsonrpc: '2.0';
  id: unknown;
  result?: unknown;
  error?: { code: number; message: string };
}

const JSON_RPC_PARSE_ERROR = -32700;
const JSON_RPC_METHOD_NOT_FOUND = -32601;
const JSON_RPC_INVALID_PARAMS = -32602;

function jsonSchema(tool: ToolDefinition<any>): Record<string, unknown> {
  try {
    return z.toJSONSchema(tool.inputSchema) as Record<string, unknown>;
  } catch {
    // A schema the converter cannot read still tells the client: an object of these keys.
    return { type: 'object', additionalProperties: true };
  }
}

/**
 * Answers one MCP request. Returns the JSON-RPC response, or null for a notification (no
 * answer is expected, and Streamable HTTP answers 202).
 */
export async function handleMcpMessage(body: unknown, options: McpServerOptions): Promise<RpcResponse | null> {
  if (typeof body !== 'object' || body === null) {
    return { jsonrpc: '2.0', id: null, error: { code: JSON_RPC_PARSE_ERROR, message: 'Invalid JSON-RPC request.' } };
  }
  const message = body as { jsonrpc?: unknown; id?: unknown; method?: unknown; params?: unknown };
  const id = message.id ?? null;
  const reply = (result: unknown): RpcResponse => ({ jsonrpc: '2.0', id, result });
  const fail = (code: number, messageText: string): RpcResponse => ({ jsonrpc: '2.0', id, error: { code, message: messageText } });
  if (typeof message.method !== 'string' || message.method.length === 0) {
    return fail(JSON_RPC_PARSE_ERROR, 'Invalid JSON-RPC request.');
  }
  if (message.method.startsWith('notifications/')) return null;
  switch (message.method) {
    case 'initialize':
      return reply({
        protocolVersion: MCP_PROTOCOL_VERSION,
        capabilities: { tools: { listChanged: false } },
        serverInfo: { name: 'mimi', version: options.version },
        instructions:
          'Mimi, a local-first personal assistant. The tools here are read-only views of the user\'s data: mail, calendar, memory, chat history, the situation gallery and files of the allowed folders. Nothing here writes, sends or deletes.',
      });
    case 'ping':
      return reply({});
    case 'tools/list':
      return reply({ tools: options.tools().map((tool) => ({ name: tool.name, description: tool.description, inputSchema: jsonSchema(tool) })) });
    case 'tools/call': {
      const params = (message.params ?? {}) as { name?: unknown; arguments?: unknown };
      const name = typeof params.name === 'string' ? params.name : '';
      const tool = options.tools().find((entry) => entry.name === name);
      if (!tool) {
        return reply({
          content: [{ type: 'text', text: `Unknown tool "${name}". tools/list names every tool this server offers.` }],
          isError: true,
        });
      }
      const input = params.arguments ?? {};
      const parsed = tool.inputSchema.safeParse(input);
      if (!parsed.success) {
        return reply({ content: [{ type: 'text', text: `Invalid input:\n${z.prettifyError(parsed.error)}` }], isError: true });
      }
      const traceId = options.newTraceId?.() ?? `mcp-${randomUUID()}`;
      const context: ToolContext = {
        traceId,
        thread: 'mcp',
        agent: 'mcp',
        allowedDirs: options.allowedDirs,
      };
      const startedAt = Date.now();
      let output: string;
      let ok = true;
      try {
        output = await options.executor.execute(tool, parsed.data, context);
      } catch (error) {
        ok = false;
        output = `Tool failed: ${(error as Error).message}`;
      }
      options.usage?.logToolCall({
        traceId,
        agent: 'mcp',
        tool: tool.name,
        risk: tool.risk ?? 'read',
        ok,
        durationMs: Date.now() - startedAt,
        ...(!ok ? { error: output } : {}),
      } satisfies ToolCallRecord);
      return reply({ content: [{ type: 'text', text: output }], ...(ok ? {} : { isError: true }) });
    }
    default:
      return fail(JSON_RPC_METHOD_NOT_FOUND, `Method "${message.method}" is not part of MCP ${MCP_PROTOCOL_VERSION}.`);
  }
}

/** JSON-RPC's -32600 shape for a malformed `params`, so callers can answer uniformly. */
export const MCP_INVALID_PARAMS = JSON_RPC_INVALID_PARAMS;
