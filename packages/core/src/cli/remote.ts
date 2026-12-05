import readline from 'node:readline';
import { parseArgs } from 'node:util';
import type { JsonValue } from '@mimi/shared';
import { AppSettings } from '../app/app-settings.ts';
import { loadConfig } from '../config.ts';
import { LineReader } from './line-reader.ts';
import { workflowSummary } from './format.ts';
import { RemoteClient, renderEvent, type RemoteOptions, type RemoteAnswer } from './remote-client.ts';

const HELP = `mimi remote — talk to a core that is already running (this computer, a Pi, or a server)

Usage:
  npm run remote -- [--server URL] [--token TOKEN] [--agent NAME] <command>

Commands:
  chat                    interactive chat (same agent thread)
  ask "message"           send once, print the answer when the turn ends
  status                  connected core, agents, model, busy chats
  workflow <agent> <name> run a saved workflow by hand

Options:
  --server URL            http(s) origin or ws(s) URL (or MIMI_SERVER)
  --token TOKEN           core token (or MIMI_TOKEN; on this computer it is read from app settings)
  --agent NAME            agent for ask/chat
  --input JSON            workflow input
  --approve               allow tool permission questions without asking (ask mode)
  --json                  machine-readable output for ask/status/workflow
  --timeout MS            wait limit (default 60000; 300000 for a turn)
  --help                  this text

No core, database or scheduler is started here: reminders and workflows belong to the server.`;

function localToken(): string {
  try {
    return AppSettings.load(loadConfig().appSettingsPath).token;
  } catch {
    return '';
  }
}

function optionsFrom(values: Record<string, unknown>): { server: string; token: string; agent: string | undefined; timeoutMs: number } {
  const given = String(values.server ?? process.env.MIMI_SERVER ?? '');
  const local = given.length === 0 || /^(?:https?|wss?):\/\/(?:localhost|127\.0\.0\.1|\[::1\]|::1)(?::|\/|$)/i.test(given);
  // Reading the local app settings only fetches the saved token: no core, DB or scheduler is opened.
  const server = given || `http://127.0.0.1:${loadConfig().port}`;
  const token = String(values.token ?? process.env.MIMI_TOKEN ?? (local ? localToken() : ''));
  if (!token) throw new Error('No core token. Pass --token or set MIMI_TOKEN (a remote server never uses a local token).');
  return {
    server,
    token,
    agent: typeof values.agent === 'string' ? values.agent : undefined,
    timeoutMs: Number(values.timeout ?? 60_000),
  };
}

function printAnswer(answer: RemoteAnswer, json: boolean): void {
  if (json) {
    console.log(JSON.stringify(answer, null, 2));
    return;
  }
  if (answer.text) console.log(`${answer.agent}> ${answer.text}`);
  if (answer.reason !== 'stop') console.log(`  [${answer.reason}]`);
  if (answer.error) console.log(`  [error ${answer.errorCode ?? 'E-INTERNAL'}] ${answer.error}`);
  if (answer.usage) console.log(`  (${answer.rounds} round(s), ${answer.model} | $${answer.usage.costUsd.toFixed(5)})`);
}

async function interactive(base: RemoteOptions, agent: string | undefined): Promise<void> {
  const rl = readline.createInterface({ input: process.stdin, output: process.stdout });
  const lines = new LineReader(rl);
  const client = new RemoteClient({
    ...base,
    onEvent: (event) => {
      const text = renderEvent(event, '');
      if (text) process.stdout.write(text);
    },
    onPermission: async (request) => {
      process.stdout.write(`\n[permission] ${request.agent} wants ${request.tool} (${request.risk})\n  ${request.summary}\n`);
      const answer = await lines.next('Allow? [y/N] ');
      return /^(y|yes)$/i.test(answer?.trim() ?? '');
    },
  });
  try {
    const welcome = await client.connect();
    const agents = await client.ask({ type: 'agents-list' }, 'agents');
    let current = agent ?? agents.defaultAgent ?? agents.agents[0]?.name;
    if (!current) throw new Error('No agent exists yet on this core.');
    console.log(`Connected to ${welcome.version ?? 'Mimi'} (API ${welcome.api}) · chatting with ${current}`);
    console.log('Type /help for commands, /exit to quit.\n');
    while (true) {
      const line = (await lines.next('you> '))?.trim();
      if (line === undefined || line === '/exit' || line === '/quit') break;
      if (!line) continue;
      if (line.startsWith('/')) {
        switch (line.split(/\s+/)[0]) {
          case '/help':
            console.log('/agents  list agents · /agent <name>  switch · /triggers  active reminders/tasks · /exit  quit');
            break;
          case '/agents':
            console.log((await client.ask({ type: 'agents-list' }, 'agents')).agents.map((item) => item.name).join(', '));
            break;
          case '/agent': {
            const name = line.slice('/agent'.length).trim();
            if (!agents.agents.some((item) => item.name === name)) console.log(`No agent "${name}".`);
            else {
              current = name;
              console.log(`Now chatting with ${name}.`);
            }
            break;
          }
          case '/triggers': {
            const triggers = await client.listTriggers();
            console.log(triggers.length ? triggers.map((item) => JSON.stringify(item)).join('\n') : 'No active triggers.');
            break;
          }
          default:
            console.log('Unknown command. /help lists them.');
        }
        continue;
      }
      const answer = await client.askTurn(line, current);
      printAnswer(answer, false);
      console.log();
    }
  } finally {
    client.close();
    rl.close();
  }
}

async function main(): Promise<void> {
  const { values, positionals } = parseArgs({
    options: {
      server: { type: 'string' },
      token: { type: 'string' },
      agent: { type: 'string' },
      json: { type: 'boolean', default: false },
      input: { type: 'string' },
      approve: { type: 'boolean', default: false },
      timeout: { type: 'string' },
      help: { type: 'boolean', default: false },
    },
    allowPositionals: true,
  });
  if (values.help) {
    console.log(HELP);
    return;
  }
  const command = positionals[0] ?? 'chat';
  const base = optionsFrom(values);
  const json = values.json === true;

  if (command === 'chat') {
    if (positionals.length > 1) throw new Error('chat takes no message argument.');
    await interactive(base, base.agent);
    return;
  }

  const client = new RemoteClient({
    ...base,
    onPermission: async (request) => {
      if (!values.approve) {
        console.error(`  [permission denied in non-interactive mode] ${request.tool}: ${request.summary}`);
        return false;
      }
      return true;
    },
  });
  try {
    await client.connect();
    if (command === 'ask') {
      const text = positionals.slice(1).join(' ').trim();
      if (!text) throw new Error('ask needs a message: npm run remote -- ask "สวัสดี"');
      printAnswer(await client.askTurn(text, base.agent), json);
    } else if (command === 'status') {
      const status = await client.status();
      if (json) console.log(JSON.stringify(status, null, 2));
      else {
        console.log(`Server: ${status.server}`);
        console.log(`Core: ${status.version ?? '?'} (API ${status.api})`);
        console.log(`Agents: ${status.agents.join(', ') || 'none'} (default: ${status.defaultAgent ?? 'none'})`);
        console.log(`Default model: ${status.defaultModel || 'unset'}`);
        console.log(`Chats: ${status.chats} · active triggers: ${status.triggers} · busy: ${status.busyChats.join(', ') || 'none'}`);
      }
    } else if (command === 'workflow') {
      const [agent, name] = positionals.slice(1);
      if (!agent || !name) throw new Error('workflow needs an agent and a workflow name.');
      const input = values.input ? (JSON.parse(values.input) as Record<string, JsonValue>) : {};
      const result = await client.runWorkflow(agent, name, input);
      console.log(json ? JSON.stringify(result, null, 2) : workflowSummary(agent, name, result));
    } else {
      throw new Error(`Unknown command "${command}". ${HELP}`);
    }
  } finally {
    client.close();
  }
}

await main().catch((error: Error) => {
  console.error(error.message);
  process.exitCode = 1;
});
