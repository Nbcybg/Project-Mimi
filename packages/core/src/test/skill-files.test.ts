import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { createSkillAuthorTools } from '../skills/author-tools.ts';
import { installSkill, parseSkillSource } from '../skills/skill-install.ts';
import { addSkillFile, loadSkills, readSkillFile, removeSkillFile, saveSkill } from '../skills/skills.ts';
import { buildZip } from '../zip.ts';

const tempDir = (t: { after(fn: () => void): void }) => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-skill-files-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  return dir;
};
/** The skills in the folder, without the ones shipped with the app. */
const own = (dir: string) => loadSkills(dir).filter((skill) => !skill.builtin);
const CONTEXT = { traceId: 't', thread: 't', agent: 'mimi', allowedDirs: [] };

test('skill_create writes reference files beside SKILL.md, the Claude skill folder', async (t) => {
  const dir = tempDir(t);
  const [tool] = createSkillAuthorTools({ skills: () => own(dir), skillsDir: dir, attach: () => {}, changed: () => {} });
  const input = tool!.inputSchema.parse({
    name: 'trip-plan',
    description: 'Plan a trip. Use when the user names a destination.',
    body: 'Read references/checklist.md first.',
    files: [{ path: 'references/checklist.md', content: '# Checklist\n- passport' }],
  });
  assert.match(tool!.summarize(input), /1 file/);
  await tool!.execute(input, CONTEXT);
  const [skill] = own(dir);
  assert.deepEqual(skill!.files, ['references/checklist.md']);
  assert.match(readSkillFile(skill!, 'references/checklist.md'), /passport/);

  // Scripts and anything outside the folder are refused before a byte is written.
  for (const bad of ['scripts/run.sh', '../x.md', 'references/../../x.md', 'SKILL.md', 'references/.hidden', '/etc/x']) {
    await assert.rejects(tool!.execute({ name: 'other', description: 'd', body: 'b', files: [{ path: bad, content: 'x' }] }, CONTEXT), /file/i, bad);
  }
  assert.deepEqual(own(dir).map((each) => each.name), ['trip-plan']);
});

test('a file can be added to and removed from a skill, a flat one becoming a folder', (t) => {
  const dir = tempDir(t);
  fs.writeFileSync(path.join(dir, 'notes.md'), '---\nname: notes\ndescription: d\n---\nbody\n');
  addSkillFile(dir, own(dir)[0]!, 'references/a.md', Buffer.from('A'));
  let [skill] = own(dir);
  assert.deepEqual(skill!.files, ['references/a.md']);
  assert.equal(fs.existsSync(path.join(dir, 'notes.md')), false);
  removeSkillFile(dir, skill!, 'references/a.md');
  [skill] = own(dir);
  assert.deepEqual(skill!.files, []);
  assert.throws(() => removeSkillFile(dir, skill!, 'SKILL.md'), /file/i);
});

test('a skill source: the forms people paste, the install command of a CLI included', () => {
  const repo = { url: 'https://codeload.github.com/acme/skills/zip/HEAD', path: '' };
  assert.deepEqual(parseSkillSource('acme/skills'), repo);
  assert.deepEqual(parseSkillSource('https://github.com/acme/skills.git'), repo);
  assert.deepEqual(parseSkillSource('npx skills add acme/skills'), repo);
  assert.deepEqual(parseSkillSource('npx -y skills add acme/skills --skill pdf'), { ...repo, skill: 'pdf' });
  assert.deepEqual(parseSkillSource('acme/skills/office/pdf'), { ...repo, path: 'office/pdf' });
  assert.deepEqual(parseSkillSource('https://github.com/acme/skills/tree/main/office/pdf'), {
    url: 'https://codeload.github.com/acme/skills/zip/main',
    path: 'office/pdf',
  });
  assert.deepEqual(parseSkillSource('https://example.com/pdf.zip'), { url: 'https://example.com/pdf.zip', path: '' });
  for (const bad of ['', 'pdf', 'http://example.com/pdf.zip', 'file:///c/skill.zip', 'npm install left-pad']) {
    assert.throws(() => parseSkillSource(bad), /skill source/i, bad);
  }
});

test('installing from a repository: one skill is picked out of many, with its files', async (t) => {
  const dir = tempDir(t);
  const skillMd = (name: string) => Buffer.from(`---\nname: ${name}\ndescription: d\n---\nbody\n`);
  const zip = buildZip([
    ['skills-main/README.md', Buffer.from('readme')],
    ['skills-main/office/pdf/SKILL.md', skillMd('pdf')],
    ['skills-main/office/pdf/references/forms.md', Buffer.from('forms')],
    ['skills-main/office/docx/SKILL.md', skillMd('docx')],
  ]);
  const download = async () => zip;
  await assert.rejects(installSkill(dir, { source: 'acme/skills' }, { skills: () => own(dir), download }), /docx, pdf/);
  const done = await installSkill(dir, { source: 'acme/skills', skill: 'pdf' }, { skills: () => own(dir), download });
  assert.equal(done.name, 'pdf');
  assert.deepEqual(done.files, ['references/forms.md']);
  // Never over a skill the person already has, unless they say so.
  saveSkill(dir, { name: 'docx', description: 'mine', body: 'mine' });
  await assert.rejects(installSkill(dir, { source: 'acme/skills/office/docx' }, { skills: () => own(dir), download }), /already/);
  await installSkill(dir, { source: 'acme/skills/office/docx', replace: true }, { skills: () => own(dir), download });
  assert.deepEqual(own(dir).map((skill) => skill.name).sort(), ['docx', 'pdf']);
});
