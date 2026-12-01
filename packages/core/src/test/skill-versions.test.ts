import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { type TestContext, test } from 'node:test';
import { latestRevision, MAX_REVISIONS, restoreRevision, revisionFiles, setBuiltinBase, skillRevisions } from '../skills/skill-history.ts';
import { builtinHasUpdate, deleteSkill, loadSkills, readSkillBody, saveSkill, skillExamples, skillVersion } from '../skills/skills.ts';

function skillsDir(t: TestContext): string {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-skill-history-'));
  t.after(() => fs.promises.rm(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 }));
  return dir;
}

const save = (dir: string, body: string, name = 'poem', renameFrom?: string) => saveSkill(dir, { name, description: 'Writes poems', body }, renameFrom);
const bodyOf = (dir: string, name = 'poem') => readSkillBody(loadSkills(dir).find((skill) => skill.name === name)!);

test('every change of a skill is a revision, and an older one can be put back', (t) => {
  const dir = skillsDir(t);
  save(dir, 'ONE');
  save(dir, 'TWO');
  save(dir, 'TWO'); // nothing changed: no new revision
  assert.deepEqual(skillRevisions(dir, 'poem').map((revision) => [revision.number, revision.current]), [[2, true], [1, false]]);

  restoreRevision(dir, 'poem', 1);
  assert.equal(bodyOf(dir), 'ONE');
  // Restoring is a change of its own, so it can be taken back too.
  assert.deepEqual(skillRevisions(dir, 'poem').map((revision) => [revision.number, revision.current]), [[3, true], [2, false], [1, false]]);
  restoreRevision(dir, 'poem', 2);
  assert.equal(bodyOf(dir), 'TWO');
  assert.throws(() => restoreRevision(dir, 'poem', 99), /no revision 99/);
  // The history folder is not a skill.
  assert.deepEqual(loadSkills(dir).filter((skill) => !skill.builtin).map((skill) => skill.name), ['poem']);
});

test('what was edited by hand is kept before it is overwritten, bundled files included', (t) => {
  const dir = skillsDir(t);
  save(dir, 'ONE');
  fs.writeFileSync(path.join(dir, 'poem', 'SKILL.md'), '---\nname: poem\ndescription: Writes poems\n---\nBY HAND\n');
  fs.mkdirSync(path.join(dir, 'poem', 'references'));
  fs.writeFileSync(path.join(dir, 'poem', 'references', 'forms.md'), '# Forms');
  save(dir, 'THREE');
  const byHand = skillRevisions(dir, 'poem').find((revision) => revision.number === 2)!;
  assert.equal(byHand.files, 2);
  fs.rmSync(path.join(dir, 'poem', 'references'), { recursive: true });
  restoreRevision(dir, 'poem', byHand.number);
  assert.equal(bodyOf(dir), 'BY HAND');
  assert.equal(fs.readFileSync(path.join(dir, 'poem', 'references', 'forms.md'), 'utf8'), '# Forms');
});

test('history follows a rename, goes with a delete, and is capped', (t) => {
  const dir = skillsDir(t);
  save(dir, 'ONE');
  save(dir, 'TWO', 'verse', 'poem');
  assert.equal(skillRevisions(dir, 'poem').length, 0);
  assert.equal(skillRevisions(dir, 'verse').length, 2);
  for (let index = 0; index < MAX_REVISIONS + 5; index += 1) save(dir, `BODY ${index}`, 'verse');
  const kept = skillRevisions(dir, 'verse');
  assert.equal(kept.length, MAX_REVISIONS);
  assert.equal(kept[0]!.number, latestRevision(dir, 'verse'));
  assert.equal(fs.readdirSync(path.join(dir, '.history', 'verse')).filter((file) => file.endsWith('.zip')).length, MAX_REVISIONS);
  assert.equal(deleteSkill(dir, 'verse'), true);
  assert.equal(fs.existsSync(path.join(dir, '.history', 'verse')), false);
});

test('a revision changed on disk is not restored', (t) => {
  const dir = skillsDir(t);
  save(dir, 'ONE');
  save(dir, 'TWO');
  const history = path.join(dir, '.history', 'poem');
  fs.copyFileSync(path.join(history, '2.zip'), path.join(history, '1.zip'));
  assert.throws(() => revisionFiles(dir, 'poem', 1), /changed on disk/);
});

test('your copy of a built-in skill says when the app ships a newer one', (t) => {
  const dir = skillsDir(t);
  const builtin = loadSkills(dir).find((skill) => skill.name === 'storyteller')!;
  assert.equal(builtin.builtin, true);
  assert.deepEqual(skillExamples(builtin), ['เริ่มเรื่อง']);
  saveSkill(dir, { name: 'storyteller', description: 'mine', body: 'MY WAY' });
  const mine = () => loadSkills(dir).find((skill) => skill.name === 'storyteller')!;
  assert.equal(builtinHasUpdate(dir, mine()), false, 'the copy was just made from the shipped text');
  setBuiltinBase(dir, 'storyteller', 'the digest of an older shipped text');
  assert.equal(builtinHasUpdate(dir, mine()), true);
  // A later save keeps the base: editing your copy does not hide that the shipped one moved.
  saveSkill(dir, { name: 'storyteller', description: 'mine', body: 'MY NEW WAY' });
  assert.equal(builtinHasUpdate(dir, mine()), true);
});

test('examples and version are read from the header, nested the Claude way too', () => {
  assert.deepEqual(skillExamples({ extra: { examples: [' a ', 7, '', 'b'] } }), ['a', 'b']);
  assert.deepEqual(skillExamples({ extra: { metadata: { examples: 'one' } } }), ['one']);
  assert.deepEqual(skillExamples({}), []);
  assert.equal(skillVersion({ extra: { metadata: { version: 2 } } }), '2');
  assert.equal(skillVersion({ extra: { version: '1.4.0', metadata: { version: 2 } } }), '1.4.0');
  assert.equal(skillVersion({}), undefined);
});
