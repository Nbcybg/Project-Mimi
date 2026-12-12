import assert from 'node:assert/strict';
import fs from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { BorrowRelay, type BorrowState } from './relay.ts';

const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

/** A stand-in for the extension's native host: it authenticates, then answers commands. */
async function fakeHost(port: number, token: string, autoAnswer: boolean) {
  const socket = net.createConnection({ host: '127.0.0.1', port });
  const received: Array<Record<string, any>> = [];
  await new Promise<void>((resolve) => socket.once('connect', resolve));
  socket.setEncoding('utf8');
  let buffer = '';
  socket.on('data', (chunk: string) => {
    buffer += chunk;
    let end = buffer.indexOf('\n');
    while (end >= 0) {
      const message = JSON.parse(buffer.slice(0, end)) as Record<string, any>;
      buffer = buffer.slice(end + 1);
      received.push(message);
      if (message.t === 'auth-ok') socket.write(`${JSON.stringify({ t: 'register', browser: 'edge' })}\n`);
      if (message.t === 'command' && autoAnswer) {
        socket.write(`${JSON.stringify({ t: 'borrow', active: true })}\n`);
        socket.write(`${JSON.stringify({ t: 'result', id: message.id, ok: true, data: 'e1' })}\n`);
      }
      end = buffer.indexOf('\n');
    }
  });
  socket.write(`${JSON.stringify({ t: 'auth', token })}\n`);
  await wait(50);
  return { socket, received };
}

test('relay publishes a token, requires lending, and routes one command to one answer', async () => {
  const stateFile = path.join(fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-borrow-relay-')), 'state.json');
  const relay = new BorrowRelay(stateFile);
  const port = await relay.start();
  const state = JSON.parse(fs.readFileSync(stateFile, 'utf8')) as BorrowState;
  assert.equal(state.port, port);
  assert.match(state.token, /^[0-9a-f]{48}$/);
  assert.throws(() => relay.command({ name: 'snapshot' }), /no borrowed browser/);

  const host = await fakeHost(port, state.token, false);
  assert.deepEqual(relay.info(), { browser: 'edge', borrowed: false, connected: true });
  assert.throws(() => relay.command({ name: 'snapshot' }), /no borrowed browser/);

  host.socket.write(`${JSON.stringify({ t: 'borrow', active: true })}\n`);
  await wait(20);
  const answer = relay.command({ name: 'click', args: { ref: 'e1' } });
  await wait(20);
  const command = host.received.find((message) => message.t === 'command')!;
  assert.equal(command.command.name, 'click');
  host.socket.write(`${JSON.stringify({ t: 'result', id: command.id, ok: true, data: 'Clicked e1.' })}\n`);
  assert.deepEqual(await answer, { ok: true, data: 'Clicked e1.' });

  const refused = relay.command({ name: 'check' });
  await wait(20);
  const second = host.received.filter((message) => message.t === 'command').at(-1)!;
  host.socket.write(`${JSON.stringify({ t: 'result', id: second.id, ok: false, error: 'secret field refused' })}\n`);
  await assert.rejects(() => refused, /secret field refused/);

  host.socket.destroy();
  await wait(20);
  assert.equal(relay.info().connected, false);
  await relay.stop();
  assert.equal(fs.existsSync(stateFile), false);
});

test('a host with the wrong token never becomes the borrowed browser', async () => {
  const stateFile = path.join(fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-borrow-relay-')), 'state.json');
  const relay = new BorrowRelay(stateFile);
  const port = await relay.start();
  const socket = net.createConnection({ host: '127.0.0.1', port });
  await new Promise<void>((resolve) => socket.once('connect', resolve));
  socket.write(`${JSON.stringify({ t: 'auth', token: 'wrong' })}\n`);
  await wait(100);
  assert.equal(socket.destroyed, true);
  assert.equal(relay.info().connected, false);
  await relay.stop();
});
