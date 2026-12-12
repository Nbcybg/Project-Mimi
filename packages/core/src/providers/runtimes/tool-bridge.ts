import { randomBytes, timingSafeEqual } from 'node:crypto';
import http from 'node:http';
import { fileURLToPath } from 'node:url';
import { z } from 'zod';
import type { BridgedTool } from '../claude-subscription.ts';
import type { AcpMcpServer } from './acp-client.ts';

/**
 * Mimi's tools as an MCP server for one turn of a CLI agent. It listens on loopback only, with
 * a token made for this turn, and is gone when the turn ends. A call runs through `tool.run`,
 * which is the same permission gate and executor every other tool call goes through.
 */

const PROTOCOL_VERSION = '2025-06-18';
const MAX_BODY = 8 * 1024 * 1024;
const PROXY = fileURLToPath(new URL('./mcp-stdio-proxy.mjs', import.meta.url));

export interface ToolBridge {
  server: AcpMcpServer;
  close(): void;
}

function schemaOf(tool: BridgedTool): Record<string, unknown> {
  try {
    return z.toJSONSchema(tool.inputSchema as z.ZodType, { io: 'input', unrepresentable: 'any' }) as Record<string, unknown>;
  } catch {
    const json = (tool.inputSchema as { jsonSchema?: unknown }).jsonSchema;
    return (json as Record<string, unknown> | undefined) ?? { type: 'object', additionalProperties: true };
  }
}

async function handle(message: any, tools: BridgedTool[]): Promise<unknown> {
  const id = message?.id;
  if (typeof message?.method !== 'string') return { jsonrpc: '2.0', id: id ?? null, error: { code: -32600, message: 'Invalid request.' } };
  if (id === undefined || id === null) return null; // a notification
  const reply = (result: unknown) => ({ jsonrpc: '2.0', id, result });
  switch (message.method) {
    case 'initialize':
      return reply({ protocolVersion: PROTOCOL_VERSION, capabilities: { tools: { listChanged: false } }, serverInfo: { name: 'mimi', version: '1' } });
    case 'ping':
      return reply({});
    case 'tools/list':
      return reply({ tools: tools.map((tool) => ({ name: tool.name, description: tool.description, inputSchema: schemaOf(tool) })) });
    case 'tools/call': {
      const tool = tools.find((candidate) => candidate.name === message.params?.name);
      if (!tool) return reply({ content: [{ type: 'text', text: `Unknown tool "${message.params?.name}".` }], isError: true });
      try {
        return reply({ content: [{ type: 'text', text: await tool.run(message.params?.arguments ?? {}) }] });
      } catch (error) {
        return reply({ content: [{ type: 'text', text: `Tool failed: ${(error as Error).message}` }], isError: true });
      }
    }
    default:
      return { jsonrpc: '2.0', id, error: { code: -32601, message: `Unknown method "${message.method}".` } };
  }
}

export async function startToolBridge(tools: BridgedTool[], nodePath: string = process.execPath): Promise<ToolBridge> {
  const token = randomBytes(32).toString('hex');
  const expected = Buffer.from(`Bearer ${token}`);
  const server = http.createServer((request, response) => {
    const given = Buffer.from(request.headers.authorization ?? '');
    // A browser page reaching loopback by DNS rebinding sends its own Host name and no token.
    if (given.length !== expected.length || !timingSafeEqual(given, expected) || !/^127\.0\.0\.1(:\d+)?$/.test(request.headers.host ?? '')) {
      response.writeHead(401).end();
      return;
    }
    if (request.method !== 'POST') {
      response.writeHead(405).end();
      return;
    }
    const chunks: Buffer[] = [];
    let size = 0;
    request.on('data', (chunk: Buffer) => {
      size += chunk.length;
      if (size > MAX_BODY) request.destroy();
      else chunks.push(chunk);
    });
    request.on('end', () => {
      void (async () => {
        let body: unknown;
        try {
          body = JSON.parse(Buffer.concat(chunks).toString('utf8'));
        } catch {
          response.writeHead(400).end();
          return;
        }
        const answer = await handle(body, tools);
        if (answer === null) response.writeHead(202).end();
        else response.writeHead(200, { 'content-type': 'application/json' }).end(JSON.stringify(answer));
      })().catch(() => response.writeHead(500).end());
    });
  });
  // A call may wait many minutes for the user: Node's own request limits must not cut it.
  server.requestTimeout = 0;
  server.headersTimeout = 10_000;
  await new Promise<void>((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => resolve());
  });
  server.unref();
  const { port } = server.address() as { port: number };
  return {
    server: {
      name: 'mimi',
      command: nodePath,
      args: [PROXY],
      env: [
        { name: 'MIMI_BRIDGE_URL', value: `http://127.0.0.1:${port}/mcp` },
        { name: 'MIMI_BRIDGE_TOKEN', value: token },
        ...(process.versions.electron ? [{ name: 'ELECTRON_RUN_AS_NODE', value: '1' }] : []),
      ],
    },
    close: () => {
      server.close();
      server.closeAllConnections();
    },
  };
}
