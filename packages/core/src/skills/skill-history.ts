import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { buildZip, unzip } from '../zip.ts';
import { replaceFile } from '../app/replace-file.ts';

/**
 * Revisions of a skill folder. Every change keeps a zip of the whole folder under
 * `<skills>/.history/<name>/`, so an edit, an import or an update can be taken back. The
 * folder has no SKILL.md of its own, so `loadSkills` never reads it as a skill.
 */

export const HISTORY_DIR = '.history';
/** How many revisions a skill keeps; the oldest is dropped. */
export const MAX_REVISIONS = 20;

export interface SkillRevision {
  /** Counts up from 1 and is never reused, so "revision 4" keeps meaning the same text. */
  number: number;
  /** sha256 over every file of the folder (names and contents). */
  digest: string;
  at: string;
  files: number;
}

interface HistoryIndex {
  revisions: SkillRevision[];
  /** For a copy of a skill that ships with the app: the digest of the built-in text it came from. */
  builtinBase?: string;
}

type SkillFiles = Array<[string, Buffer]>;

const historyDir = (skillsDir: string, name: string) => path.join(skillsDir, HISTORY_DIR, name);
const indexFile = (skillsDir: string, name: string) => path.join(historyDir(skillsDir, name), 'index.json');
const zipFile = (skillsDir: string, name: string, number: number) => path.join(historyDir(skillsDir, name), `${number}.zip`);

function readIndex(skillsDir: string, name: string): HistoryIndex {
  try {
    const raw = JSON.parse(fs.readFileSync(indexFile(skillsDir, name), 'utf8')) as HistoryIndex;
    return Array.isArray(raw.revisions) ? raw : { revisions: [] };
  } catch {
    return { revisions: [] };
  }
}

function writeIndex(skillsDir: string, name: string, index: HistoryIndex): void {
  fs.mkdirSync(historyDir(skillsDir, name), { recursive: true });
  const file = indexFile(skillsDir, name);
  fs.writeFileSync(`${file}.tmp`, `${JSON.stringify(index, null, 2)}\n`, 'utf8');
  replaceFile(`${file}.tmp`, file);
}

/** The files of a skill as they are on disk now (`SKILL.md` first), or null when there is none. */
function currentFiles(skillsDir: string, name: string): SkillFiles | null {
  const dir = path.join(skillsDir, name);
  if (fs.existsSync(path.join(dir, 'SKILL.md'))) {
    const out: SkillFiles = [];
    const walk = (folder: string, prefix: string) => {
      for (const entry of fs.readdirSync(folder, { withFileTypes: true })) {
        if (entry.name.startsWith('.') || entry.name === '__MACOSX') continue;
        if (entry.isDirectory()) walk(path.join(folder, entry.name), `${prefix}${entry.name}/`);
        else if (entry.isFile()) out.push([`${prefix}${entry.name}`, fs.readFileSync(path.join(folder, entry.name))]);
      }
    };
    walk(dir, '');
    return out.sort(([a], [b]) => (a === 'SKILL.md' ? -1 : b === 'SKILL.md' ? 1 : a < b ? -1 : 1));
  }
  const flat = `${dir}.md`;
  return fs.existsSync(flat) ? [['SKILL.md', fs.readFileSync(flat)]] : null;
}

export function filesDigest(files: SkillFiles): string {
  const hash = createHash('sha256');
  for (const [name, data] of [...files].sort(([a], [b]) => (a < b ? -1 : 1))) {
    hash.update(`${name}\0${createHash('sha256').update(data).digest('hex')}\n`, 'utf8');
  }
  return hash.digest('hex');
}

/**
 * Keeps the folder as it is now, unless the newest revision already is exactly that.
 * Called before a change (which also catches a file edited by hand) and after it.
 */
export function recordRevision(skillsDir: string, name: string): SkillRevision | undefined {
  const files = currentFiles(skillsDir, name);
  if (!files) return undefined;
  const index = readIndex(skillsDir, name);
  const digest = filesDigest(files);
  const newest = index.revisions.at(-1);
  if (newest?.digest === digest) return newest;
  const revision: SkillRevision = { number: (newest?.number ?? 0) + 1, digest, at: new Date().toISOString(), files: files.length };
  fs.mkdirSync(historyDir(skillsDir, name), { recursive: true });
  fs.writeFileSync(zipFile(skillsDir, name, revision.number), buildZip(files));
  index.revisions.push(revision);
  while (index.revisions.length > MAX_REVISIONS) {
    const dropped = index.revisions.shift()!;
    fs.rmSync(zipFile(skillsDir, name, dropped.number), { force: true });
  }
  writeIndex(skillsDir, name, index);
  return revision;
}

/** Newest first. `current` marks the revision the folder matches now. */
export function skillRevisions(skillsDir: string, name: string): Array<SkillRevision & { current: boolean }> {
  const files = currentFiles(skillsDir, name);
  const digest = files ? filesDigest(files) : '';
  const revisions = [...readIndex(skillsDir, name).revisions].reverse();
  const current = revisions.find((revision) => revision.digest === digest)?.number;
  return revisions.map((revision) => ({ ...revision, current: revision.number === current }));
}

/** The files one revision kept; throws when there is no such revision. */
export function revisionFiles(skillsDir: string, name: string, number: number): SkillFiles {
  const revision = readIndex(skillsDir, name).revisions.find((entry) => entry.number === number);
  if (!revision) throw new Error(`Skill "${name}" has no revision ${number}.`);
  let files: SkillFiles;
  try {
    files = [...unzip(fs.readFileSync(zipFile(skillsDir, name, number)))];
  } catch (error) {
    throw new Error(`Revision ${number} of skill "${name}" cannot be read: ${(error as Error).message}`);
  }
  if (filesDigest(files) !== revision.digest) throw new Error(`Revision ${number} of skill "${name}" was changed on disk; it is not restored.`);
  return files;
}

/** Puts the folder back to a revision. What was there becomes a revision first, so this is undoable. */
export function restoreRevision(skillsDir: string, name: string, number: number): void {
  const files = revisionFiles(skillsDir, name, number);
  recordRevision(skillsDir, name);
  const dir = path.join(skillsDir, name);
  fs.rmSync(dir, { recursive: true, force: true });
  fs.rmSync(`${dir}.md`, { force: true });
  for (const [relative, data] of files) {
    const parts = relative.split('/');
    if (parts.includes('..') || relative.startsWith('/') || parts.some((part) => !part)) {
      throw new Error(`"${relative}" is not a safe file path inside a skill folder.`);
    }
    const target = path.join(dir, ...parts);
    fs.mkdirSync(path.dirname(target), { recursive: true });
    fs.writeFileSync(target, data);
  }
  recordRevision(skillsDir, name);
}

/** The number of the newest kept revision, without reading the folder. */
export function latestRevision(skillsDir: string, name: string): number | undefined {
  return readIndex(skillsDir, name).revisions.at(-1)?.number;
}

/** A renamed skill keeps its history. */
export function moveHistory(skillsDir: string, from: string, to: string): void {
  const source = historyDir(skillsDir, from);
  if (!fs.existsSync(source)) return;
  const target = historyDir(skillsDir, to);
  fs.rmSync(target, { recursive: true, force: true });
  fs.renameSync(source, target);
}

/** A deleted skill takes its history with it: "delete" means the text is gone. */
export function deleteHistory(skillsDir: string, name: string): void {
  fs.rmSync(historyDir(skillsDir, name), { recursive: true, force: true });
}

export function builtinBase(skillsDir: string, name: string): string | undefined {
  return readIndex(skillsDir, name).builtinBase;
}

export function setBuiltinBase(skillsDir: string, name: string, digest: string | undefined): void {
  const { builtinBase: _old, ...index } = readIndex(skillsDir, name);
  writeIndex(skillsDir, name, { ...index, ...(digest ? { builtinBase: digest } : {}) });
}
