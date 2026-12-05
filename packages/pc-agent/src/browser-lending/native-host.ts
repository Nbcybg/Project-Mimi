import fs from 'node:fs';
import net from 'node:net';
import { encodeFrame, FrameReader } from './framing.ts';
import { STATE_FILE, type BorrowState } from './relay.ts';

/**
 * Chrome/Edge/Firefox start this as their native messaging host. It speaks the browser's
 * length-prefixed JSON on stdio and relays it to the running PC agent over localhost.
 * Never write to stdout except protocol frames; diagnostics go to stderr (the browser logs it).
 */
const stateFile = process.env.MIMI_BROWSER_LENDING_STATE ?? STATE_FILE;
let state: BorrowState;
try {
  state = JSON.parse(fs.readFileSync(stateFile, 'utf8')) as BorrowState;
} catch {
  process.stderr.write(`Mimi browser lending: no running PC agent (cannot read ${stateFile}).\n`);
  process.exit(1);
}

const socket = net.createConnection({ host: '127.0.0.1', port: state.port });
const reader = new FrameReader();
let authenticated = false;
let lineBuffer = '';
let attempts = 0;

const fail = (message: string) => {
  process.stderr.write(`Mimi browser lending: ${message}\n`);
  socket.destroy();
  process.exit(1);
};

socket.on('connect', () => socket.write(`${JSON.stringify({ t: 'auth', token: state.token })}\n`));
socket.on('error', () => {
  if (++attempts === 1) setTimeout(() => socket.connect({ host: '127.0.0.1', port: state.port }), 250);
  else fail('cannot reach the PC agent relay. Is Mimi connected and the PC agent running?');
});
socket.on('close', () => process.exit(0));
socket.on('data', (chunk: string) => {
  lineBuffer += chunk;
  let end = lineBuffer.indexOf('\n');
  while (end >= 0) {
    const line = lineBuffer.slice(0, end).trim();
    lineBuffer = lineBuffer.slice(end + 1);
    if (!line) continue;
    if (!authenticated) {
      const reply = JSON.parse(line) as { ok?: boolean };
      if (!reply.ok) fail('the PC agent refused the relay token.');
      authenticated = true;
    } else {
      process.stdout.write(encodeFrame(JSON.parse(line)));
    }
    end = lineBuffer.indexOf('\n');
  }
});

process.stdin.on('data', (chunk: Buffer) => {
  for (const message of reader.push(chunk)) {
    if (!authenticated || !socket.writable) continue;
    socket.write(`${JSON.stringify(message)}\n`);
  }
});
process.stdin.on('error', () => process.exit(0));
process.stdin.on('end', () => {
  socket.destroy();
  process.exit(0);
});
