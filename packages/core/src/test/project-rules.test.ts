import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { ProjectRules } from '../loop/project-rules.ts';

function makeDir(): string {
  return fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-rules-'));
}

test('project rules: AGENTS.md, CLAUDE.md and .mimi/rules.md of every root reach the block', () => {
  const one = path.join(makeDir(), 'repo-one');
  const two = path.join(makeDir(), 'repo-two');
  fs.mkdirSync(path.join(one, '.mimi'), { recursive: true });
  fs.mkdirSync(two, { recursive: true });
  fs.writeFileSync(path.join(one, 'AGENTS.md'), 'Use pnpm, never npm.');
  fs.writeFileSync(path.join(one, 'CLAUDE.md'), 'Keep answers short.');
  fs.writeFileSync(path.join(one, '.mimi', 'rules.md'), 'This repo answers in Thai.');
  fs.writeFileSync(path.join(two, 'AGENTS.md'), 'Tests run with `dotnet test`.');

  const rules = new ProjectRules();
  const text = rules.render([one, two]);
  assert.match(text, /## Project rules/);
  assert.match(text, /### repo-one\/AGENTS\.md/);
  assert.match(text, /Use pnpm, never npm\./);
  assert.match(text, /### repo-one\/CLAUDE\.md/);
  assert.match(text, /### repo-one\/\.mimi\/rules\.md/);
  assert.match(text, /This repo answers in Thai\./);
  assert.match(text, /### repo-two\/AGENTS\.md/);
  assert.match(text, /`dotnet test`/);
});

test('project rules: no rules files is an empty block, a changed file is re-read', () => {
  const root = makeDir();
  const rules = new ProjectRules();
  assert.equal(rules.render([root]), '');
  fs.writeFileSync(path.join(root, 'AGENTS.md'), 'v1');
  assert.match(rules.render([root]), /v1/);
  fs.writeFileSync(path.join(root, 'AGENTS.md'), 'v2 rules');
  const when = new Date(Date.now() / 1000 + 10);
  fs.utimesSync(path.join(root, 'AGENTS.md'), when, when);
  assert.match(rules.render([root]), /v2 rules/);
  assert.doesNotMatch(rules.render([root]), /v1/, 'the old text is gone');
});

test('project rules: one file is capped, and the whole block has a ceiling', () => {
  const root = makeDir();
  fs.writeFileSync(path.join(root, 'AGENTS.md'), 'x'.repeat(25_000));
  const rules = new ProjectRules();
  assert.match(rules.render([root]), /\(truncated\)/);
  assert.ok(rules.render([root]).length < 20_500 + 400, 'the block stays small');

  const many = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-rules-many-'));
  for (let i = 0; i < 4; i++) {
    fs.mkdirSync(path.join(many, `repo-${i}`));
    fs.writeFileSync(path.join(many, `repo-${i}`, 'AGENTS.md'), 'y'.repeat(19_000));
  }
  const full = new ProjectRules().render(Array.from({ length: 4 }, (_, i) => path.join(many, `repo-${i}`)));
  assert.match(full, /the rest left out/);
  assert.ok(full.length < 40_500 + 1_600);
});
