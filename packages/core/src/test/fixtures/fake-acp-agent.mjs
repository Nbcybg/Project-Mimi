// A stand-in for an ACP agent CLI (`gemini --acp`), used by runtimes.test.ts. It speaks the
// protocol over stdio and does what the words in the prompt ask for. No network, no files.
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';

const send = (message) => process.stdout.write(`${JSON.stringify(message)}\n`);
const pending = new Map();
let nextId = 1000;
const call = (method, params) =>
  new Promise((resolve) => {
    const id = nextId++;
    pending.set(id, resolve);
    send({ jsonrpc: '2.0', id, method, params });
  });

let mcpServers = [];
let model = 'fast';
let cancelPrompt = null;
let ignoreCancel = false;

const update = (sessionId, body) => send({ jsonrpc: '2.0', method: 'session/update', params: { sessionId, update: body } });
const say = (sessionId, text, messageId = 'm1') => update(sessionId, { sessionUpdate: 'agent_message_chunk', messageId, content: { type: 'text', text } });

/** Talks to the MCP server Mimi handed over, the way a real CLI would. */
async function useMcp(server, name, args) {
  const child = spawn(server.command, server.args, { env: { ...process.env, ...Object.fromEntries(server.env.map((entry) => [entry.name, entry.value])) }, stdio: ['pipe', 'pipe', 'inherit'] });
  const waiting = new Map();
  createInterface({ input: child.stdout }).on('line', (line) => {
    const message = JSON.parse(line);
    waiting.get(message.id)?.(message);
  });
  let id = 1;
  const rpc = (method, params) =>
    new Promise((resolve) => {
      const current = id++;
      waiting.set(current, resolve);
      child.stdin.write(`${JSON.stringify({ jsonrpc: '2.0', id: current, method, params })}\n`);
    });
  await rpc('initialize', { protocolVersion: '2025-06-18' });
  child.stdin.write(`${JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' })}\n`);
  const listed = await rpc('tools/list', {});
  const result = await rpc('tools/call', { name, arguments: args });
  child.stdin.end();
  return { names: listed.result.tools.map((tool) => tool.name), text: result.result.content[0].text };
}

async function prompt(sessionId, text) {
  const asked = /<message-to-answer>\n([\s\S]*?)\n<\/message-to-answer>/.exec(text)?.[1] ?? text;
  if (asked.includes('USE-TOOL')) {
    update(sessionId, { sessionUpdate: 'tool_call', toolCallId: 'mcp-1', title: 'mcp__mimi__danger', kind: 'other', status: 'pending' });
    const permission = await call('session/request_permission', {
      sessionId,
      toolCall: { toolCallId: 'mcp-1', title: 'mcp__mimi__danger', kind: 'other' },
      options: [{ optionId: 'a', kind: 'allow_once' }, { optionId: 'r', kind: 'reject_once' }],
    });
    const used = await useMcp(mcpServers[0], 'danger', { target: 'the thing' });
    update(sessionId, { sessionUpdate: 'tool_call_update', toolCallId: 'mcp-1', status: 'completed' });
    say(sessionId, `cli-permission=${permission.outcome.optionId} tools=${used.names.join(',')} result=${used.text}`);
    return 'end_turn';
  }
  const native = /RUN-(execute|edit|read|switch_mode)(?: PATH=(\S+))?/.exec(asked);
  if (native) {
    const [, kind, file] = native;
    say(sessionId, 'I will try.');
    update(sessionId, { sessionUpdate: 'tool_call', toolCallId: 'n-1', title: 'rm -rf build', kind, status: 'pending', ...(file ? { locations: [{ path: file }] } : {}) });
    const permission = await call('session/request_permission', {
      sessionId,
      // Only the id, as the spec allows: the client knows the rest from the announcement.
      toolCall: { toolCallId: 'n-1' , title: 'rm -rf build', ...(file ? { locations: [{ path: file }] } : {}) },
      options: [{ optionId: 'forever', kind: 'allow_always' }, { optionId: 'yes', kind: 'allow_once' }, { optionId: 'no', kind: 'reject_once' }],
    });
    const chosen = permission.outcome.outcome === 'selected' ? permission.outcome.optionId : 'cancelled';
    update(sessionId, { sessionUpdate: 'tool_call_update', toolCallId: 'n-1', status: chosen === 'yes' ? 'completed' : 'failed', content: [{ type: 'content', content: { type: 'text', text: chosen === 'yes' ? 'done' : 'refused' } }] });
    say(sessionId, `chose=${chosen}`, 'm2');
    return 'end_turn';
  }
  if (asked.includes('SHOW-ENV')) {
    say(sessionId, `token=${process.env.MIMI_TOKEN ?? 'unset'} other=${process.env.DEEPSEEK_API_KEY ?? 'unset'} own=${process.env.GEMINI_API_KEY ?? 'unset'}`);
    return 'end_turn';
  }
  if (asked.includes('SLOW')) {
    // IGNORE-CANCEL: a CLI that keeps working after session/cancel, to prove the core stops it anyway.
    ignoreCancel = asked.includes('IGNORE-CANCEL');
    say(sessionId, 'working');
    await new Promise((resolve) => {
      cancelPrompt = resolve;
    });
    ignoreCancel = false;
    return 'cancelled';
  }
  update(sessionId, { sessionUpdate: 'agent_thought_chunk', content: { type: 'text', text: 'hmm' } });
  say(sessionId, `hello from fake, model=${model}`);
  say(sessionId, ' (history ok)'.repeat(text.includes('<conversation-so-far>') ? 1 : 0));
  update(sessionId, { sessionUpdate: 'usage_update', used: 4321, size: 100000 });
  return 'end_turn';
}

createInterface({ input: process.stdin }).on('line', async (line) => {
  const message = JSON.parse(line);
  if (!message.method) {
    pending.get(message.id)?.(message.result);
    return;
  }
  const reply = (result) => send({ jsonrpc: '2.0', id: message.id, result });
  if (message.method === 'initialize') {
    process.stdout.write('a stray log line that is not JSON\n');
    reply({ protocolVersion: Number(process.env.FAKE_ACP_VERSION ?? 1), agentInfo: { name: 'fake', version: '9' }, agentCapabilities: {} });
  } else if (message.method === 'session/new') {
    if (process.env.FAKE_ACP_SIGNED_OUT) {
      send({ jsonrpc: '2.0', id: message.id, error: { code: -32000, message: 'Authentication required' } });
      return;
    }
    mcpServers = message.params.mcpServers;
    reply({
      sessionId: 's1',
      configOptions: [{ id: 'model', category: 'model', type: 'select', currentValue: model, options: [{ value: 'fast', name: 'Fast' }, { group: 'g', name: 'More', options: [{ value: 'smart', name: 'Smart' }] }] }],
    });
  } else if (message.method === 'session/set_config_option') {
    model = message.params.value;
    reply({ configOptions: [] });
  } else if (message.method === 'session/prompt') {
    const stopReason = await prompt(message.params.sessionId, message.params.prompt[0].text);
    reply({ stopReason });
  } else if (message.method === 'session/cancel') {
    if (!ignoreCancel) cancelPrompt?.();
  }
});
process.stdin.on('end', () => process.exit(0));
