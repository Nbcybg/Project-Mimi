import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import type { ToolContext } from '@mimi/shared';
import { createExportTools } from '../tools/export-tools.ts';

test('export_document: plain files are written as they are, never over another file, and never a script', async (t) => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-export-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const [tool] = createExportTools({ workDir: dir });
  const context = { traceId: 't', thread: 'main', agent: 'mimi', allowedDirs: [] } as unknown as ToolContext;
  const make = async (filename: string, content: string) => tool!.execute(tool!.inputSchema.parse({ filename, content }), context);
  const read = (name: string) => fs.readFileSync(path.join(dir, name), 'utf8');

  const page = '<!doctype html>\n<h1>เกมงู</h1>\n';
  assert.match(String(await make('เกม.html', page)), /text\/html/);
  assert.equal(read('เกม.html'), page);
  await make('เกม.html', 'second');
  assert.equal(read('เกม.html'), page, 'the first one is still there');
  assert.equal(read('เกม (2).html'), 'second');

  await make('รายการ.csv', 'ชื่อ,ราคา\n');
  assert.equal(read('รายการ.csv'), '\uFEFFชื่อ,ราคา\n', 'Excel needs the mark to read Thai');
  await make('สรุป.docx', '# หนึ่ง');
  const word = fs.readFileSync(path.join(dir, 'สรุป.docx'));
  await make('สรุป.docx', '# สอง');
  assert.deepEqual(fs.readFileSync(path.join(dir, 'สรุป.docx')), word);
  assert.ok(fs.existsSync(path.join(dir, 'สรุป (2).docx')));

  await make('../outside.txt', 'x');
  assert.ok(fs.existsSync(path.join(dir, 'outside.txt')) && !fs.existsSync(path.join(dir, '..', 'outside.txt')));
  for (const name of ['run.bat', 'run.ps1', 'run.js', 'run.hta', 'noending', 'page.html.exe']) await assert.rejects(make(name, 'x'), /must end in/, name);
});
