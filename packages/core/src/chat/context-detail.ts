/**
 * What fills a session's context, for the chat's context page: the fixed parts of the prompt, the messages,
 * the tools (MCP ones by server), the skills, and what the agent can reach besides. Token numbers are
 * estimates (`loop/tokens.ts`); only the total the provider reported is exact.
 */
import type { SessionContextDetail } from '@mimi/shared';
import { z } from 'zod';
import type { AgentDefinition } from '../agents/loader.ts';
import type { AgentLoopDeps } from '../loop/agent-loop.ts';
import { buildSystem } from '../loop/prompt-builder.ts';
import { estimateMessageTokens, estimateTokens } from '../loop/tokens.ts';
import type { Skill } from '../skills/skills.ts';
import type { ToolDefinition } from '../tools/registry.ts';

export interface ContextSources {
  deps: AgentLoopDeps;
  /** The skills in this agent's own list, and every skill (one it loaded need not be its own). */
  skills: Skill[];
  mcpServers: string[];
  connectors: string[];
  plugins: string[];
}

function toolTokens(tool: ToolDefinition): number {
  let schema = '';
  try {
    schema = JSON.stringify(z.toJSONSchema(tool.inputSchema as z.ZodType, { unrepresentable: 'any' }));
  } catch {
    schema = JSON.stringify(tool.inputSchema ?? {});
  }
  return estimateTokens(`${tool.name} ${tool.description} ${schema}`);
}

/** The tools the agent is offered at the start of a turn; one that cannot be resolved now is left out. */
export function offeredTools(deps: AgentLoopDeps, agent: AgentDefinition): ToolDefinition[] {
  const tools: ToolDefinition[] = [];
  for (const name of agent.tools) {
    try {
      tools.push(...deps.tools.select([name]));
    } catch {
      // A dangling name, or a server that is not there now.
    }
  }
  try {
    tools.push(...(deps.extraTools?.(agent, { agent, userText: '' }) ?? []));
  } catch {
    // The extra tools need something only a running turn has: the list above still stands.
  }
  return [...new Map(tools.map((tool) => [tool.name, tool])).values()];
}

export function contextDetail(
  sources: ContextSources,
  thread: string,
  agent: AgentDefinition,
  usage: { inputTokens: number; cachedTokens: number },
): SessionContextDetail {
  const { deps } = sources;
  const state = deps.threads.ensureState(thread, () => deps.memory.renderSnapshot());
  const summaries = deps.threads.activeSummaries(thread);
  const messages = deps.messages.after(thread, state.summarizedThrough);

  // Which skills were loaded and which MCP tools were called, over the whole session.
  const skillCalls = new Map<string, number>();
  const mcpCalls = new Map<string, number>();
  const count = (map: Map<string, number>, key: string) => map.set(key, (map.get(key) ?? 0) + 1);
  const serverOf = (tool: string) => sources.mcpServers.find((server) => tool.startsWith(`mcp_${server}_`));
  for (const message of deps.messages.after(thread, 0)) {
    if (!Array.isArray(message.content)) continue;
    for (const part of message.content as Array<{ type?: string; toolName?: string; input?: { name?: unknown } }>) {
      if (part.type !== 'tool-call' || !part.toolName) continue;
      if ((part.toolName === 'use_skill' || part.toolName === 'load_skill') && typeof part.input?.name === 'string') count(skillCalls, part.input.name);
      const server = serverOf(part.toolName);
      if (server) count(mcpCalls, server);
    }
  }

  const tools = offeredTools(deps, agent);
  const mcp = sources.mcpServers
    .map((name) => {
      const own = tools.filter((tool) => serverOf(tool.name) === name);
      return { name, tools: own.length, tokens: own.reduce((sum, tool) => sum + toolTokens(tool), 0), calls: mcpCalls.get(name) ?? 0 };
    })
    .filter((server) => server.tools > 0 || server.calls > 0);

  const skillNames = new Set([...agent.skills, ...skillCalls.keys()]);
  const skills = sources.skills
    .filter((skill) => skillNames.has(skill.name))
    .map((skill) => ({
      name: skill.name,
      // Only the index line is always in the prompt; a loaded skill's text is counted with the messages.
      tokens: agent.skills.includes(skill.name) ? estimateTokens(`- ${skill.name}: ${skill.description}`) : 0,
      calls: skillCalls.get(skill.name) ?? 0,
    }));

  const memoryTokens = estimateTokens(state.memorySnapshot);
  const summaryTokens = summaries.reduce((sum, summary) => sum + estimateTokens(summary.content), 0);
  const skillTokens = skills.reduce((sum, skill) => sum + skill.tokens, 0);
  const system = buildSystem({ agent, workingDir: deps.workingDir?.(), extras: deps.promptExtras?.(agent), memorySnapshot: state.memorySnapshot, summaries });
  const systemTokens = Math.max(0, system.reduce((sum, block) => sum + estimateTokens(block.content), 0) - memoryTokens - summaryTokens - skillTokens);
  const mcpTokens = mcp.reduce((sum, server) => sum + server.tokens, 0);
  const plainToolTokens = tools.filter((tool) => !serverOf(tool.name)).reduce((sum, tool) => sum + toolTokens(tool), 0);
  // The same context by what it holds, for the zone graph of the Usage tab: a file tool's calls and
  // results, thinking, the shell, other tools, skills, and the rest (text, pictures, MCP, system).
  const zones: Record<'file' | 'thinking' | 'shell' | 'tool' | 'skill' | 'other', number> = { file: 0, thinking: 0, shell: 0, tool: 0, skill: 0, other: 0 };
  const FILE_TOOLS = new Set(['read_file', 'write_file', 'edit_file', 'apply_patch', 'list_dir', 'find_files', 'grep', 'git_status', 'git_diff', 'git_log', 'git_commit']);
  const SHELL_TOOLS = new Set(['run_shell', 'shell_output', 'shell_stop']);
  const SKILL_TOOLS = new Set(['use_skill', 'load_skill']);
  const zoneOf = (tool: string): keyof typeof zones =>
    SHELL_TOOLS.has(tool) ? 'shell' : FILE_TOOLS.has(tool) ? 'file' : SKILL_TOOLS.has(tool) ? 'skill' : tool.startsWith('mcp_') ? 'other' : 'tool';
  for (const message of messages) {
    if (!Array.isArray(message.content)) {
      zones.other += estimateMessageTokens(message);
      continue;
    }
    for (const part of message.content as Array<{ type?: string; toolName?: string }>) {
      const zone = part.type === 'reasoning' ? 'thinking' : (part.type === 'tool-call' || part.type === 'tool-result') && part.toolName ? zoneOf(part.toolName) : 'other';
      zones[zone] += estimateTokens(JSON.stringify(part));
    }
  }
  zones.other += systemTokens + memoryTokens + summaryTokens + mcpTokens;
  zones.skill += skillTokens;
  zones.tool += plainToolTokens;

  return {
    inputTokens: usage.inputTokens,
    cachedTokens: usage.cachedTokens,
    parts: [
      { key: 'messages', tokens: messages.reduce((sum, message) => sum + estimateMessageTokens(message), 0) },
      { key: 'system', tokens: systemTokens },
      { key: 'tools', tokens: plainToolTokens },
      { key: 'mcp', tokens: mcpTokens },
      { key: 'skills', tokens: skillTokens },
      { key: 'memory', tokens: memoryTokens },
      { key: 'summaries', tokens: summaryTokens },
    ],
    zones: (['file', 'thinking', 'shell', 'tool', 'skill', 'other'] as const).map((key) => ({ key, tokens: zones[key] })),
    messageCount: messages.filter((message) => message.role === 'user' || message.role === 'assistant').length,
    mcp,
    skills,
    memory: deps.memory.list().map((entry) => ({ path: entry.path, description: entry.description })),
    connectors: sources.connectors,
    plugins: sources.plugins,
  };
}
