import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import type { ToolDefinition } from '@mimi/shared';
import { browserTools, closeBrowserSession } from '@mimi/pc-agent';

const GECKO = process.env.MIMI_GECKODRIVER_PATH ?? path.join(os.tmpdir(), 'opencode', 'geckodriver', 'geckodriver.exe');
const FIREFOX = fs.existsSync('C:\\Program Files\\Mozilla Firefox\\firefox.exe') || fs.existsSync('/usr/bin/firefox');
const available = fs.existsSync(GECKO) && FIREFOX;

/** The 15 browser_* tools against a real Firefox, through geckodriver. Skipped where neither is installed. */
test('firefox: open, snapshot, type, click, tabs and screenshot', { skip: !available, timeout: 120_000 }, async (t) => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-firefox-'));
  const server = http.createServer((_request, response) => {
    response.writeHead(200, { 'content-type': 'text/html; charset=utf-8' });
    response.end('<!doctype html><title>Firefox test</title><p id="status">สวัสดี</p><input id="q" aria-label="search"><button id="go" onclick="document.getElementById(\'status\').textContent=\'clicked\'">Go</button>');
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const port = (server.address() as AddressInfo).port;
  t.after(async () => {
    await closeBrowserSession().catch(() => {});
    server.close();
    fs.rmSync(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  });

  const previous = { ...process.env };
  process.env.MIMI_BROWSER_ENGINE = 'firefox';
  process.env.MIMI_GECKODRIVER_PATH = GECKO;
  process.env.MIMI_GECKODRIVER_PORT = '14544';
  process.env.MIMI_BROWSER_ALLOW_LOCAL = '1';
  process.env.MIMI_BROWSER_PROFILE = dir;
  t.after(() => {
    process.env = previous;
  });

  const tool = (name: string) => browserTools.find((candidate) => candidate.name === name)! as ToolDefinition<any>;
  const context = { traceId: 't', thread: 't', agent: 'mimi', allowedDirs: [] };
  const opened = await tool('browser_open').execute({ url: `http://127.0.0.1:${port}/` }, context, {});
  assert.match(opened, /Firefox test/);
  assert.match(opened, /สวัสดี/);

  const snapshot = await tool('browser_snapshot').execute({}, context, {});
  const input = /\[e(\d+)\] input.*"search"/.exec(snapshot)?.[1];
  assert.ok(input, `the search field has a ref in:\n${snapshot}`);
  const typed = await tool('browser_type').execute({ ref: `e${input}`, text: 'กาแฟ' }, context, {});
  assert.match(typed, /Typed into/);
  assert.match(typed, /value="กาแฟ"/);

  const clicked = await tool('browser_click').execute({ ref: 'e2' }, context, {});
  assert.match(clicked, /Clicked/);
  assert.match(clicked, /clicked/);

  const tabs = await tool('browser_tabs').execute({ action: 'list' }, context, {});
  assert.match(tabs, /Firefox test/);
  const picture = await tool('browser_screenshot').execute({}, context, {});
  assert.match(picture, /image\/png/);
  const check = await tool('browser_check').execute({}, context, {});
  assert.match(check, /"ok": true/);
});
