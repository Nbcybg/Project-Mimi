import fs from 'node:fs';
import path from 'node:path';
import { buildZip, unzip } from '../zip.ts';
import { recordRevision } from './skill-history.ts';
import { parseSkill, readSkillBody, skillSource, SKILL_NAME, type Skill } from './skills.ts';

/** A zip of a whole skill folder: `SKILL.md` plus every file it bundles. */
export interface SkillArchive {
  name: string;
  /** Paths relative to the skill folder, forward slashes, `SKILL.md` first. */
  files: Array<{ path: string; data: Buffer }>;
}

/** The skill as a zip: the folder the Anthropic format describes, under `<name>/`. */
export function skillArchive(skill: Skill | null): Buffer | null {
  // A skill of an MCP server is the server's: there is no folder here to export.
  if (!skill || skill.remote || (skill.builtin && skill.body === undefined)) return null;
  const files: Array<[string, Buffer]> = [];
  // On disk the SKILL.md is kept as written (frontmatter fields this app does not model stay
  // intact); a built-in is rebuilt from what it carries.
  const instructions =
    skill.body !== undefined ? skillSource({ ...skill, body: readSkillBody(skill) }) : fs.readFileSync(skill.file, 'utf8');
  files.push([`${skill.name}/SKILL.md`, Buffer.from(instructions, 'utf8')]);
  if (skill.dir) {
    for (const relative of skill.files ?? []) {
      files.push([`${skill.name}/${relative}`, fs.readFileSync(path.join(skill.dir, ...relative.split('/')))]);
    }
  }
  return buildZip(files);
}

/** Reads the zip of a skill folder — as this app writes it, or as one downloaded for Claude
 * (a single top folder is stripped; `allowed-tools` is accepted by the parser). The name is
 * the `SKILL.md` frontmatter's: the folder is stored under it, whatever the zip called it.
 */
export function readSkillArchive(data: Buffer): SkillArchive {
  const unzipped = unzip(data);
  if (unzipped.size === 0) throw new Error('The zip has no files.');
  let entries = [...unzipped].map(([name, content]) => ({ path: name.replace(/\\/g, '/'), data: content }));
  entries = entries.filter((entry) => !entry.path.split('/').some((part) => part.startsWith('.') || part === '__MACOSX'));
  if (entries.length === 0) throw new Error('The zip has no files (only hidden entries).');
  // A skill zipped as its folder: everything under one directory, with SKILL.md at its root.
  const tops = new Set(entries.map((entry) => entry.path.split('/')[0]!));
  if (!entries.some((entry) => entry.path === 'SKILL.md') && tops.size === 1) {
    const only = `${[...tops][0]}/`;
    if (entries.some((entry) => entry.path === `${only}SKILL.md`)) {
      entries = entries
        .filter((entry) => entry.path.startsWith(only))
        .map((entry) => ({ path: entry.path.slice(only.length), data: entry.data }));
    }
  }
  const source = entries.find((entry) => entry.path === 'SKILL.md')?.data.toString('utf8');
  if (source === undefined) throw new Error('The zip has no SKILL.md at the top of the skill folder.');
  for (const entry of entries) {
    const parts = entry.path.split('/');
    if (parts.includes('..') || entry.path.startsWith('/') || parts.some((part) => !part)) {
      throw new Error(`"${entry.path}" is not a safe file path inside a skill folder.`);
    }
  }
  const parsed = parseSkill(source, 'SKILL.md');
  const files = entries.filter((entry) => entry.path !== 'SKILL.md');
  return { name: parsed.name, files: [{ path: 'SKILL.md', data: Buffer.from(source, 'utf8') }, ...files] };
}

/** Unpacks a skill archive into `<skills>/<name>/`, replacing a skill of that name. */
export function saveSkillArchive(skillsDir: string, archive: SkillArchive): Skill {
  if (!SKILL_NAME.test(archive.name)) throw new Error(`Skill name: lowercase letters, digits and "-", not "${archive.name}".`);
  const dir = path.join(skillsDir, archive.name);
  // The folder is the skill: replacing it replaces its bundled files too. The one it
  // replaces is kept as a revision.
  recordRevision(skillsDir, archive.name);
  fs.rmSync(dir, { recursive: true, force: true });
  fs.mkdirSync(dir, { recursive: true });
  const files: string[] = [];
  for (const entry of archive.files) {
    const target = path.join(dir, ...entry.path.split('/'));
    fs.mkdirSync(path.dirname(target), { recursive: true });
    fs.writeFileSync(target, entry.data);
    if (entry.path !== 'SKILL.md') files.push(entry.path);
  }
  recordRevision(skillsDir, archive.name);
  return parseSkill(fs.readFileSync(path.join(dir, 'SKILL.md'), 'utf8'), path.join(dir, 'SKILL.md'), dir);
}
