import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { after, test } from 'node:test';
import { readSkillArchive, saveSkillArchive, skillArchive } from '../skills/skill-archive.ts';
import { deleteSkill, loadSkills, readSkillBody, readSkillFile, saveSkill, skillSource } from '../skills/skills.ts';
import { buildZip, unzip } from '../zip.ts';

const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-skills-'));
after(() => fs.rmSync(tmp, { recursive: true, force: true }));

/** A skills folder with one skill folder of the Anthropic shape: SKILL.md plus bundled files. */
function skillsWith(name: string, files: Record<string, string> = {}): string {
  const dir = path.join(tmp, `dir-${name}-${Math.random().toString(36).slice(2, 6)}`, 'skills');
  fs.mkdirSync(path.join(dir, name), { recursive: true });
  fs.writeFileSync(path.join(dir, name, 'SKILL.md'), `---\nname: ${name}\ndescription: Skill ${name}\n---\nDo the thing.\n`);
  for (const [file, content] of Object.entries(files)) {
    fs.mkdirSync(path.dirname(path.join(dir, name, file)), { recursive: true });
    fs.writeFileSync(path.join(dir, name, file), content);
  }
  return dir;
}

test('a skill folder (the Anthropic format) loads with its bundled files; the flat format still loads', () => {
  const dir = skillsWith('pdf', { 'forms.md': '# Forms', 'scripts/fill.py': 'print(1)' });
  fs.writeFileSync(path.join(dir, 'flat.md'), '---\nname: flat\ndescription: legacy\n---\nOld shape');
  // A folder of the same name is the skill; the flat file beside it is retired on its next save.
  fs.mkdirSync(path.join(dir, 'both'), { recursive: true });
  fs.writeFileSync(path.join(dir, 'both', 'SKILL.md'), '---\nname: both\ndescription: folder wins\n---\nFolder');
  fs.writeFileSync(path.join(dir, 'both.md'), '---\nname: both\ndescription: flat loses\n---\nFlat');

  const skills = loadSkills(dir).filter((skill) => !skill.builtin);
  const pdf = skills.find((skill) => skill.name === 'pdf')!;
  assert.deepEqual([pdf.file, pdf.files?.sort()], [path.join(dir, 'pdf', 'SKILL.md'), ['forms.md', 'scripts/fill.py']]);
  assert.equal(readSkillBody(pdf), 'Do the thing.');
  assert.equal(readSkillFile(pdf, 'scripts/fill.py'), 'print(1)');
  assert.throws(() => readSkillFile(pdf, '../flat.md'), /not a file of skill "pdf"/);
  assert.throws(() => readSkillFile(pdf, 'nope.md'), /No file "nope\.md" in skill "pdf"/);
  const flat = skills.find((skill) => skill.name === 'flat')!;
  assert.deepEqual([readSkillBody(flat), flat.files], ['Old shape', []]);
  assert.equal(skills.find((skill) => skill.name === 'both')!.description, 'folder wins');

  // The folder name and the frontmatter name are the same thing.
  fs.mkdirSync(path.join(dir, 'other'), { recursive: true });
  fs.writeFileSync(path.join(dir, 'other', 'SKILL.md'), '---\nname: mismatch\ndescription: x\n---\nBody');
  assert.throws(() => loadSkills(dir), /must match the folder name/);
});

test('Claude skills load as they are: allowed-tools is the tool list', () => {
  const dir = skillsWith('processing-pdfs');
  fs.writeFileSync(
    path.join(dir, 'processing-pdfs', 'SKILL.md'),
    '---\nname: processing-pdfs\ndescription: Extract text from PDFs\nallowed-tools:\n  - read_file\n---\nUse pdfplumber.',
  );
  const skill = loadSkills(dir).find((entry) => entry.name === 'processing-pdfs')!;
  assert.deepEqual(skill.tools, ['read_file']);
  assert.equal(readSkillBody(skill), 'Use pdfplumber.');
});

test('saving writes the folder format and retires a flat file of that name', () => {
  const dir = path.join(tmp, `dir-save-${Math.random().toString(36).slice(2, 6)}`);
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, 'song.md'), '---\nname: song\ndescription: old\n---\nOld body');

  const saved = saveSkill(dir, { name: 'song', description: 'new', body: 'New body' });
  assert.deepEqual([saved.file, saved.files], [path.join(dir, 'song', 'SKILL.md'), []]);
  assert.match(fs.readFileSync(saved.file, 'utf8'), /^---\nname: song\ndescription: new\n---\nNew body\n$/);
  assert.ok(!fs.existsSync(path.join(dir, 'song.md')), 'the flat file is retired by the save');
  assert.deepEqual(loadSkills(dir).find((skill) => skill.name === 'song')!.files, []);
});

test('saving a renamed skill moves its bundled files; deleting takes the folder with it', () => {
  const dir = skillsWith('moved', { 'references/forms.md': '# Forms' });

  const saved = saveSkill(dir, { name: 'renamed', description: 'x', body: 'New' }, 'moved');
  assert.deepEqual(saved.files, ['references/forms.md']);
  assert.ok(fs.existsSync(path.join(dir, 'renamed', 'references', 'forms.md')));
  assert.ok(!fs.existsSync(path.join(dir, 'moved')), 'the old folder is gone');
  assert.equal(readSkillFile(loadSkills(dir).find((skill) => skill.name === 'renamed')!, 'references/forms.md'), '# Forms');

  assert.equal(deleteSkill(dir, 'renamed'), true);
  assert.ok(!fs.existsSync(path.join(dir, 'renamed')));
  assert.equal(deleteSkill(dir, 'missing'), false);
});

test('a skill archive is the folder as a zip, and comes back as the same skill', () => {
  const dir = skillsWith('pdf', { 'references/forms.md': '# Forms', 'scripts/fill.py': 'print(1)' });
  const skill = loadSkills(dir).find((entry) => entry.name === 'pdf')!;

  const zip = skillArchive(skill)!;
  assert.deepEqual([...unzip(zip).keys()].sort(), ['pdf/SKILL.md', 'pdf/references/forms.md', 'pdf/scripts/fill.py']);

  // The zip this app writes is the zip it reads: the skill comes back with its files.
  deleteSkill(dir, 'pdf');
  const round = saveSkillArchive(dir, readSkillArchive(zip));
  assert.equal(round.name, 'pdf');
  assert.deepEqual(round.files?.sort(), ['references/forms.md', 'scripts/fill.py']);
  assert.deepEqual(loadSkills(dir).find((entry) => entry.name === 'pdf')!.files?.sort(), ['references/forms.md', 'scripts/fill.py']);
});

test('a zip shared as the skill folder (Claude style) imports with its junk left out', () => {
  const dir = path.join(tmp, `dir-import-${Math.random().toString(36).slice(2, 6)}`);
  fs.mkdirSync(dir, { recursive: true });
  const zip = buildZip([
    ['processing-pdfs/SKILL.md', Buffer.from('---\nname: processing-pdfs\ndescription: Extract text from PDFs\nallowed-tools:\n  - read_file\n---\nUse pdfplumber.')],
    ['processing-pdfs/references/forms.md', Buffer.from('# Forms')],
    ['__MACOSX/processing-pdfs/._SKILL.md', Buffer.from('macOS junk')],
    ['processing-pdfs/.DS_Store', Buffer.from('junk')],
  ]);
  const saved = saveSkillArchive(dir, readSkillArchive(zip));
  assert.equal(saved.name, 'processing-pdfs');
  assert.deepEqual(saved.files, ['references/forms.md']);
  assert.equal(readSkillFile(loadSkills(dir).find((skill) => skill.name === 'processing-pdfs')!, 'references/forms.md'), '# Forms');
});

test('an archive without SKILL.md, or with paths that leave the folder, is refused', () => {
  assert.throws(() => readSkillArchive(buildZip([['x/README.md', Buffer.from('no skill here')]])), /no SKILL\.md at the top/);
  assert.throws(
    () => readSkillArchive(buildZip([['SKILL.md', Buffer.from('---\nname: sneaky\ndescription: x\n---\nBody')], ['/etc/passwd', Buffer.from('x')]])),
    /not a safe file path/,
  );
  // A file named ".." is dropped as junk, not written anywhere outside the skill folder.
  const sneaky = readSkillArchive(buildZip([['SKILL.md', Buffer.from('---\nname: sneaky\ndescription: x\n---\nBody')], ['../evil.txt', Buffer.from('x')]]));
  assert.deepEqual([sneaky.name, sneaky.files.map((file) => file.path)], ['sneaky', ['SKILL.md']]);
  assert.throws(() => readSkillArchive(buildZip([])), /no files/);
});

test('skillSource builds the file the parser reads back', () => {
  const source = skillSource({ name: 'built-in', description: 'ships with the app', tools: ['read_memory'], body: 'BODY' });
  assert.match(source, /^---\nname: built-in\ndescription: ships with the app\ntools:\n  - read_memory\n---\nBODY\n$/);
  const dir = path.join(tmp, `dir-source-${Math.random().toString(36).slice(2, 6)}`);
  fs.mkdirSync(path.join(dir, 'built-in'), { recursive: true });
  fs.writeFileSync(path.join(dir, 'built-in', 'SKILL.md'), source);
  const skill = loadSkills(dir).find((entry) => entry.name === 'built-in')!;
  assert.deepEqual([skill.description, skill.tools, readSkillBody(skill)], ['ships with the app', ['read_memory'], 'BODY']);
});

test('frontmatter Mimi does not model (Claude metadata, a BOM) survives a save', () => {
  const dir = skillsWith('claude-style');
  const file = path.join(dir, 'claude-style', 'SKILL.md');
  fs.writeFileSync(
    file,
    Buffer.concat([
      Buffer.from('\uFEFF'),
      Buffer.from(
        '---\nname: claude-style\ndescription: Written by Claude Code\nallowed-tools:\n  - read_file\nmetadata:\n  license: MIT\n  version: 2\n---\nDo it the Claude way.\n',
      ),
    ]),
  );
  const loaded = loadSkills(dir).find((entry) => entry.name === 'claude-style')!;
  // allowed-tools is read as the tool list (not written back a second time); the rest rides along.
  assert.deepEqual([loaded.tools, loaded.extra], [['read_file'], { metadata: { license: 'MIT', version: 2 } }]);
  // An edit through the hub keeps what it does not edit.
  saveSkill(dir, { name: 'claude-style', description: 'Written by Claude Code', tools: ['read_file'], body: 'Do it the Claude way.', extra: loaded.extra });
  const rewritten = fs.readFileSync(file, 'utf8');
  assert.match(rewritten, /license: MIT/);
  assert.doesNotMatch(rewritten, /allowed-tools/);
  assert.doesNotMatch(rewritten[0]!, /\uFEFF/);
  assert.deepEqual(loadSkills(dir).find((entry) => entry.name === 'claude-style')!.extra, { metadata: { license: 'MIT', version: 2 } });
});
