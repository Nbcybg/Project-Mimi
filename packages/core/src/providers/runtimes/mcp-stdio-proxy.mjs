// Every ACP agent can start an MCP server over stdio; only some can call one over HTTP.
// This is that stdio server: it passes each message to the core's loopback bridge, which is
// where Mimi's tools and their permission gate are. Started by the agent, with the address
// and the one-turn token in its environment (see tool-bridge.ts).
import { createInterface } from 'node:readline';

const url = process.env.MIMI_BRIDGE_URL;
const token = process.env.MIMI_BRIDGE_TOKEN;
if (!url || !token) {
  process.stderr.write('mimi tool proxy: MIMI_BRIDGE_URL and MIMI_BRIDGE_TOKEN are required\n');
  process.exit(1);
}

const write = (message) => process.stdout.write(`${JSON.stringify(message)}\n`);

async function forward(line) {
  let message;
  try {
    message = JSON.parse(line);
  } catch {
    write({ jsonrpc: '2.0', id: null, error: { code: -32700, message: 'Invalid JSON.' } });
    return;
  }
  const hasId = message?.id !== undefined && message?.id !== null;
  try {
    // No fetch timeout: a tool call waits for the user's approval and for the tool itself.
    const { request } = await import('node:http');
    const body = Buffer.from(line, 'utf8');
    const reply = await new Promise((resolve, reject) => {
      const call = request(url, { method: 'POST', headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json', 'content-length': body.length } }, (response) => {
        const chunks = [];
        response.on('data', (chunk) => chunks.push(chunk));
        response.on('end', () => resolve({ status: response.statusCode, text: Buffer.concat(chunks).toString('utf8') }));
        response.on('error', reject);
      });
      call.on('error', reject);
      call.end(body);
    });
    if (reply.status === 202 || !reply.text) return;
    if (reply.status !== 200) throw new Error(`bridge answered ${reply.status}`);
    write(JSON.parse(reply.text));
  } catch (error) {
    if (hasId) write({ jsonrpc: '2.0', id: message.id, error: { code: -32603, message: `Mimi is not answering: ${error.message}` } });
  }
}

const lines = createInterface({ input: process.stdin, crlfDelay: Infinity });
lines.on('line', (line) => {
  if (line.trim()) void forward(line);
});
lines.on('close', () => process.exit(0));
