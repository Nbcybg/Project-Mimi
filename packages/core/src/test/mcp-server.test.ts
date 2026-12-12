import assert from 'node:assert/strict';
import { test } from 'node:test';
import { z } from 'zod';
import type { ToolDefinition } from '@mimi/shared';
import { handleMcpMessage, MCP_PROTOCOL_VERSION, type McpServerOptions } from '../mcp/server.ts';
import type { ToolExecutor } from '../tools/executor.ts';

function makeTool(overrides: Partial<ToolDefinition<any>>): ToolDefinition<any> {
  return {
    name: 'read_memory',
    description: 'Read one memory file',
    risk: 'read',
    target: 'core',
    inputSchema: z.object({ path: z.string().min(1) }),
    summarize: (input: { path: string }) => `Read ${input.path}`,
    ...overrides,
  } as ToolDefinition<any>;
}

function makeOptions(tools: ToolDefinition<any>[], calls: string[] = []): McpServerOptions {
  return {
    tools: () => tools,
    executor: {
      async execute(tool: ToolDefinition<any>, input: unknown) {
        calls.push(tool.name);
        return `ran ${tool.name}: ${JSON.stringify(input)}`;
      },
    } as unknown as ToolExecutor,
    allowedDirs: ['/tmp/mimi'],
    version: 'test',
  };
}

const rpc = (method: string, params?: unknown) => ({ jsonrpc: '2.0', id: 1, method, ...(params === undefined ? {} : { params }) });

test('mcp server: initialize answers the protocol version and names Mimi', async () => {
  const answer = await handleMcpMessage(rpc('initialize'), makeOptions([]));
  const result = answer?.result as { protocolVersion: string; serverInfo: { name: string; version: string }; instructions: string };
  assert.equal(result?.protocolVersion, MCP_PROTOCOL_VERSION);
  assert.deepEqual(result?.serverInfo, { name: 'mimi', version: 'test' });
  assert.match(result?.instructions, /read-only/i);
});

test('mcp server: tools/list names every tool with a JSON schema; tools/call runs through the executor', async () => {
  const readTool = makeTool({});
  const writeTool = makeTool({ name: 'write_memory', risk: 'write' });
  const options = makeOptions([readTool, writeTool]);
  const listed = await handleMcpMessage(rpc('tools/list'), options);
  assert.deepEqual(
    (listed?.result as { tools: Array<{ name: string }> }).tools.map((tool) => tool.name),
    ['read_memory', 'write_memory'],
    'the handler lists exactly what it is given; the server wiring filters read-risk tools',
  );
  const schema = (listed?.result as { tools: Array<{ inputSchema: Record<string, unknown> }> }).tools[0]!.inputSchema;
  assert.equal(schema.type, 'object');
  assert.ok(schema.properties && typeof schema.properties === 'object' && 'path' in schema.properties, 'the zod schema became JSON');

  const calls: string[] = [];
  const run = await handleMcpMessage(rpc('tools/call', { name: 'read_memory', arguments: { path: 'profile' } }), makeOptions([readTool], calls));
  assert.deepEqual(calls, ['read_memory']);
  assert.deepEqual((run?.result as { content: Array<{ type: string; text: string }> }).content, [
    { type: 'text', text: 'ran read_memory: {"path":"profile"}' },
  ]);
});

test('mcp server: unknown tools, invalid input and unknown methods answer as MCP expects', async () => {
  const options = makeOptions([makeTool({})]);
  const unknown = await handleMcpMessage(rpc('tools/call', { name: 'nope', arguments: {} }), options);
  assert.equal((unknown?.result as { isError: boolean }).isError, true);
  assert.match(JSON.stringify(unknown?.result), /Unknown tool/);

  const invalid = await handleMcpMessage(rpc('tools/call', { name: 'read_memory', arguments: {} }), options);
  assert.equal((invalid?.result as { isError: boolean }).isError, true);
  assert.match(JSON.stringify(invalid?.result), /Invalid input/);

  const failed = await handleMcpMessage(
    rpc('tools/call', { name: 'read_memory', arguments: { path: 'x' } }),
    {
      ...options,
      executor: {
        async execute() {
          throw new Error('boom');
        },
      } as unknown as ToolExecutor,
    },
  );
  assert.equal((failed?.result as { isError: boolean }).isError, true);
  assert.match(JSON.stringify(failed?.result), /boom/);

  assert.deepEqual((await handleMcpMessage(rpc('no/such/method'), options))?.error, {
    code: -32601,
    message: 'Method "no/such/method" is not part of MCP 2025-06-18.',
  });
  assert.equal(await handleMcpMessage({ jsonrpc: '2.0', method: 'notifications/initialized' }, options), null, 'notifications get no answer');
  assert.deepEqual((await handleMcpMessage('not an object', options))?.error?.code, -32700);
});

test('mcp server: tool calls land on the cost report, failures too', async () => {
  const logged: unknown[] = [];
  const options: McpServerOptions = {
    ...makeOptions([makeTool({})]),
    usage: { logToolCall: (call) => logged.push(call) },
    newTraceId: () => 'trace-fixed',
  };
  await handleMcpMessage(rpc('tools/call', { name: 'read_memory', arguments: { path: 'p' } }), options);
  const failing: McpServerOptions = {
    ...options,
    executor: {
      async execute() {
        throw new Error('nope');
      },
    } as unknown as ToolExecutor,
  };
  await handleMcpMessage(rpc('tools/call', { name: 'read_memory', arguments: { path: 'p' } }), failing);
  assert.equal(logged.length, 2);
  assert.equal((logged[0] as Record<string, unknown>).traceId, 'trace-fixed');
  assert.equal((logged[1] as Record<string, unknown>).ok, false);
});
