import fs from 'node:fs';
import path from 'node:path';
import { PcAgent, type TurnRequest } from './client.ts';
import { LineReader, LocalConsent, StdioConsentPrompt } from './local-consent.ts';
import { stopAllBackground } from './tools/background.ts';
import { closeBrowserSession } from './tools/browser.ts';
import { startBorrowRelay, stopBorrowRelay } from './browser-lending/relay.ts';

// npm run pc-agent
//   MIMI_CORE_URL   WebSocket URL of the core (default ws://127.0.0.1:8787/ws)
//   MIMI_TOKEN      the same token the core uses (or a signed-in session, through the accounts gateway)
//   ALLOWED_DIRS    folders this PC lets the agents touch, separated by ";"
//   MIMI_TOKEN_STDIN=1  read the token from the first line of stdin instead (the desktop app
//                   starts it so: a token in the environment is visible to other programs)
//   MIMI_PC_NAME    how this PC shows up in Mimi (default: the computer's name)
//   MIMI_PC_SHELL=0 offer no tool that runs with the OS account's full rights (shell, power, MCP)
//   MIMI_LOCAL_CONSENT=0  do not ask on this machine before non-read tools (not recommended)
//   MIMI_CONSENT_STDIO=1  ask through the desktop app over stdin/stdout instead of an OS dialog
//   MIMI_PC_ALLOWED_FILE  where the desktop app keeps "do not ask again" ticks (only with MIMI_CONSENT_STDIO)
//   MIMI_PC_UNDO_DIR  where the desktop app keeps what undo needs (only with MIMI_CONSENT_STDIO)
//   MIMI_CONSENT_TIMEOUT_MS  how long a question waits at this screen before it counts as "no" (default 5 minutes)
const url = process.env.MIMI_CORE_URL ?? `ws://127.0.0.1:${process.env.MIMI_PORT ?? 8787}/ws`;
const allowedDirs = (process.env.ALLOWED_DIRS ?? '')
  .split(';')
  .map((dir) => dir.trim())
  .filter(Boolean)
  .map((dir) => path.resolve(dir));

// The first line carries the token; later lines answer the desktop app's consent dialogs.
const stdinLines = process.env.MIMI_TOKEN_STDIN === '1' ? new LineReader(process.stdin) : undefined;

async function readToken(): Promise<string | undefined> {
  if (!stdinLines) return process.env.MIMI_TOKEN;
  return (await stdinLines.next(30_000))?.trim() || undefined;
}

const token = await readToken();
if (!token) {
  console.error('MIMI_TOKEN is not set. Use the same value as on the core.');
  process.exit(1);
}
if (allowedDirs.length === 0) {
  console.error('ALLOWED_DIRS is not set. List the folders the agents may use, separated by ";".');
  process.exit(1);
}
for (const dir of allowedDirs) fs.mkdirSync(dir, { recursive: true });

console.log(`PC agent - allowed folders: ${allowedDirs.join('; ')}${process.env.MIMI_PC_SHELL === '0' ? ' (no shell commands)' : ''}`);
// MIMI_PC_SHELL=0: no commands with the OS account's full rights, only files in ALLOWED_DIRS and the browser.
const shell = process.env.MIMI_PC_SHELL !== '0';
const consentTimeoutMs = Number(process.env.MIMI_CONSENT_TIMEOUT_MS) > 0 ? Number(process.env.MIMI_CONSENT_TIMEOUT_MS) : undefined;
const consent =
  process.env.MIMI_LOCAL_CONSENT === '0'
    ? false
    : stdinLines && process.env.MIMI_CONSENT_STDIO === '1'
      ? new LocalConsent({
          timeoutMs: consentTimeoutMs,
          // Longer than the question itself: LocalConsent gives up first and tells the dialog to close.
          prompt: new StdioConsentPrompt(stdinLines, (line) => process.stdout.write(line), (consentTimeoutMs ?? 5 * 60_000) + 60_000),
        })
      : new LocalConsent({ timeoutMs: consentTimeoutMs });
// Started by the desktop app: it shows the jobs that may work unattended and what is remembered, and its
// stop and forget buttons come back on stdin.
const withApp = stdinLines !== undefined && process.env.MIMI_CONSENT_STDIO === '1';
const agent = new PcAgent({
  ...(withApp
    ? {
        // Only here: the tray is where a tick is taken back.
        ...(process.env.MIMI_PC_ALLOWED_FILE
          ? {
              rememberFile: process.env.MIMI_PC_ALLOWED_FILE,
              onRemembered: (entries) =>
                process.stdout.write(`@@mimi-remembered@@${JSON.stringify(entries.map((entry) => ({ id: entry.id, kind: entry.kind, target: entry.target })))}\n`),
            }
          : {}),
        onJobs: (jobs) =>
          process.stdout.write(`@@mimi-jobs@@${JSON.stringify(jobs.map((job) => ({ jobId: job.jobId, title: job.title, folder: job.folder, expiresAt: new Date(job.expiresAt).toISOString() })))}\n`),
      }
    : {}),
  // Undo of coding sessions: only with the app, where a person presses it.
  ...(withApp && process.env.MIMI_PC_UNDO_DIR
    ? { undoDir: process.env.MIMI_PC_UNDO_DIR, onTurnChanged: (changed: string) => process.stdout.write(`@@mimi-turns@@${JSON.stringify({ ok: true, changed })}\n`) }
    : {}),
  url,
  token,
  allowedDirs,
  shell,
  consent,
  name: process.env.MIMI_PC_NAME || undefined,
  log: (line) => console.log(`[pc-agent] ${line}`),
});
stdinLines?.intercept((line) => {
  if (!line.includes('"job-stop"') && !line.includes('"forget-remembered"') && !line.includes('"turn-undo"')) return false;
  try {
    const message = JSON.parse(line) as { type?: string; jobId?: string; id?: string; all?: boolean };
    if (message.type === 'turn-undo' && typeof message.id === 'string') {
      void agent.turnRequest(message as unknown as TurnRequest).then((reply) => process.stdout.write(`@@mimi-turns@@${JSON.stringify(reply)}\n`));
    } else if (message.type === 'job-stop' && typeof message.jobId === 'string') agent.stopJob(message.jobId);
    else if (message.type === 'forget-remembered' && (typeof message.id === 'string' || message.all === true)) agent.forgetRemembered(message.all ? undefined : message.id);
    else return false;
    return true;
  } catch {
    return false;
  }
});
agent.start();
// The extension's native host connects here when the user lends their browser. Failure to
// listen must not take the PC agent down: browser_borrow_* then reports "no lent browser".
void startBorrowRelay()
  .then((port) => console.log(`[pc-agent] browser lending relay on 127.0.0.1:${port}`))
  .catch((error: Error) => console.error(`[pc-agent] browser lending relay: ${error.message}`));

let stopping = false;
const stop = async () => {
  if (stopping) return;
  stopping = true;
  agent.stop();
  // The agents' browser goes too (its profile may be deleted next), and so do the commands
  // left running in the background; a few seconds at most, as the app waits only that long.
  await Promise.all([Promise.race([closeBrowserSession(), new Promise((resolve) => setTimeout(resolve, 3000))]), stopAllBackground(3000)]);
  await stopBorrowRelay().catch(() => {});
  process.exit(0);
};
process.on('SIGINT', () => void stop());
process.on('SIGTERM', () => void stop());
// Started by the desktop app: when it goes (or closes the pipe), so does this.
if (process.env.MIMI_TOKEN_STDIN === '1') process.stdin.on('end', () => void stop());
