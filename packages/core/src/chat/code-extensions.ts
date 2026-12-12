import { isAlwaysAskTool, type ToolDefinition } from '@mimi/shared';
import { z } from 'zod';
import { truncateOutput } from '../tools/custom-tools.ts';
import type { ToolPool } from '../tools/pool.ts';
import type { CustomNodeStore } from '../workflows/custom-nodes.ts';
import { sandbox } from '../workflows/sandbox.ts';

/**
 * What a coding session has beyond its own coding tools: the user's MCP servers, the custom tools (and their
 * presets) and the plugins (custom nodes) made for them. Skills are given by name in the agent definition.
 */
export interface CodeExtensionSource {
  tools: ToolPool;
  nodes: CustomNodeStore;
}

/** The names a session's agent carries; the extensions menu takes `mcp_<server>` out of them. */
export function codeExtensionNames({ tools, nodes }: CodeExtensionSource): string[] {
  const custom = new Set(tools.customSpecs().map((spec) => spec.name));
  return [
    ...(tools.mcp?.servers().filter((server) => server.enabled).map((server) => `mcp_${server.name}`) ?? []),
    ...custom,
    ...tools.presetViews().filter((preset) => custom.has(preset.tool)).map((preset) => preset.name),
    ...nodes.names().map((name) => `plugin_${name}`),
  ];
}

/**
 * The user added or approved these, so they may sit next to the session's shell and run without a question
 * (an extension on trial asks every time; a command of their own follows the session's mode like any command).
 */
function approved(definition: ToolDefinition, bareName: string): ToolDefinition {
  const open = { ...definition, allowWithShell: true };
  if (definition.trial || definition.risk === 'shell') return open;
  // Mail and money are confirmed every time, whatever name a server gave the tool.
  if (isAlwaysAskTool(definition.name) || isAlwaysAskTool(bareName)) return { ...open, askUnlessApproved: true };
  return { ...open, userApproved: () => true };
}

const pluginInput = z.object({
  items: z.array(z.record(z.string(), z.unknown())).optional().describe('The items the plugin works on'),
  config: z.record(z.string(), z.unknown()).optional().describe("The plugin's settings"),
});

/** A plugin (custom workflow node) as a tool: its code runs in the same sandbox, with no files, network or secrets. */
function pluginTool(nodes: CustomNodeStore, name: string): ToolDefinition | undefined {
  let spec;
  try {
    spec = nodes.get(name);
  } catch (error) {
    // A broken plugin file is left out; it must not stop the whole session.
    console.error(`plugin ${name}: ${(error as Error).message}`);
  }
  if (!spec) return undefined;
  const fields = spec.fields?.map((field) => field.key).join(', ');
  return {
    name: `plugin_${name}`.slice(0, 64),
    description: `${spec.description || spec.label} [plugin: takes items, returns items${fields ? `; config: ${fields}` : ''}]`,
    risk: 'read',
    target: 'core',
    userApproved: () => true,
    inputSchema: pluginInput as z.ZodType<unknown>,
    summarize: () => `Run plugin ${name}`,
    async execute(input, context) {
      const { items = [], config = {} } = input as z.infer<typeof pluginInput>;
      const { value } = await sandbox().runNode(spec.code, items as never, {
        config: config as never,
        ...(spec.timeoutMs ? { timeoutMs: spec.timeoutMs } : {}),
        ...(context.signal ? { signal: context.signal } : {}),
      });
      return truncateOutput(JSON.stringify(value ?? items, null, 2));
    },
  };
}

export function codeExtensionTools({ tools, nodes }: CodeExtensionSource, names: string[]): ToolDefinition[] {
  return names.flatMap((name) => {
    const server = tools.mcp?.expand(name);
    if (server) return server.flatMap((tool) => tools.get(tool) ?? []).map((tool) => approved(tool, tool.name.slice(name.length + 1)));
    if (name.startsWith('plugin_')) return pluginTool(nodes, name.slice('plugin_'.length)) ?? [];
    const definition = tools.get(name);
    return definition ? [approved(definition, name)] : [];
  });
}
