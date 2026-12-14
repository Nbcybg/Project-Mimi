import { safeFetch } from '../workflows/net-guard.ts';
import { buildZip, unzip } from '../zip.ts';
import { readSkillArchive, saveSkillArchive } from './skill-archive.ts';
import { SKILL_NAME, type Skill } from './skills.ts';

const MAX_DOWNLOAD_BYTES = 32 * 1024 * 1024;
const DOWNLOAD_TIMEOUT_MS = 60_000;

export interface SkillSource {
  /** A zip over https. */
  url: string;
  /** The folder inside it to install from; '' for anywhere. */
  path: string;
  /** Which skill, when the zip holds several. */
  skill?: string;
}

const badSource = (raw: string) =>
  new Error(`"${raw}" is not a skill source. Give a GitHub repository ("owner/repo" or "owner/repo/folder"), a github.com link, or an https link to a .zip.`);

const github = (owner: string, repo: string, ref: string, folder: string[], skill?: string): SkillSource => {
  if ([owner, repo, ref, ...folder].some((part) => !/^[\w.-]+$/.test(part) || part === '..' || part === '.')) throw badSource(`${owner}/${repo}`);
  return { url: `https://codeload.github.com/${owner}/${repo.replace(/\.git$/, '')}/zip/${ref}`, path: folder.join('/'), ...(skill ? { skill } : {}) };
};

/**
 * What a person pastes to name a skill. The `npx skills add …` line of the skills CLI is
 * understood too, but nothing is run: the files are fetched and unpacked, no install script.
 */
export function parseSkillSource(raw: string): SkillSource {
  const words = raw.trim().split(/\s+/);
  let skill: string | undefined;
  if (words[0] === 'npx') {
    let at = 1;
    while (words[at]?.startsWith('-')) at++;
    if (!/^skills(@[\w.-]+)?$/.test(words[at] ?? '') || words[at + 1] !== 'add') throw badSource(raw);
    const rest = words.slice(at + 2);
    const flag = rest.findIndex((word) => word === '--skill' || word === '-s');
    if (flag >= 0) skill = rest[flag + 1];
    words.splice(0, words.length, rest[0] ?? '');
  }
  if (words.length !== 1 || !words[0]) throw badSource(raw);
  let source = words[0];
  if (/^https:\/\//i.test(source)) {
    const url = new URL(source);
    if (url.hostname !== 'github.com' || url.pathname.endsWith('.zip')) {
      if (!url.pathname.endsWith('.zip')) throw badSource(raw);
      return { url: url.toString(), path: '', ...(skill ? { skill } : {}) };
    }
    const [owner, repo, kind, ref, ...rest] = url.pathname.split('/').filter(Boolean);
    if (!owner || !repo || (kind && kind !== 'tree' && kind !== 'blob') || (kind && !ref)) throw badSource(raw);
    if (rest.at(-1) === 'SKILL.md') rest.pop();
    return github(owner, repo, ref ?? 'HEAD', rest, skill);
  }
  if (/^[\w.-]+\/[\w.-]+@[\w.-]+$/.test(source)) [source, skill] = source.split('@') as [string, string];
  const [owner, repo, ...folder] = source.split('/').filter(Boolean);
  if (!owner || !repo || source.includes(':')) throw badSource(raw);
  return github(owner, repo, 'HEAD', folder, skill);
}

async function downloadZip(url: string): Promise<Buffer> {
  const response = await safeFetch(url, { signal: AbortSignal.timeout(DOWNLOAD_TIMEOUT_MS) });
  if (!response.ok || !response.body) throw new Error(`Could not download the skill (${response.status}) from ${url}.`);
  const chunks: Buffer[] = [];
  let size = 0;
  for await (const chunk of response.body) {
    size += chunk.length;
    if (size > MAX_DOWNLOAD_BYTES) throw new Error(`The download is larger than ${MAX_DOWNLOAD_BYTES / 1024 / 1024} MB.`);
    chunks.push(Buffer.from(chunk));
  }
  return Buffer.concat(chunks);
}

/** Downloads a skill folder and unpacks it into the skills folder. Nothing in it is run. */
export async function installSkill(
  skillsDir: string,
  request: { source: string; skill?: string; replace?: boolean },
  deps: { skills: () => Skill[]; download?: (url: string) => Promise<Buffer> },
): Promise<{ name: string; files: string[] }> {
  const source = parseSkillSource(request.source);
  const wanted = request.skill ?? source.skill;
  let entries = [...unzip(await (deps.download ?? downloadZip)(source.url))].map(([name, data]) => ({ path: name.replace(/\\/g, '/'), data }));
  // A repository download puts everything under `<repo>-<ref>/`.
  const tops = new Set(entries.map((entry) => entry.path.split('/')[0]!));
  if (tops.size === 1 && entries.every((entry) => entry.path.includes('/'))) {
    entries = entries.map((entry) => ({ path: entry.path.slice(entry.path.indexOf('/') + 1), data: entry.data }));
  }
  const top = [...tops][0] ?? 'skill';
  let folders = entries
    .filter((entry) => entry.path === 'SKILL.md' || entry.path.endsWith('/SKILL.md'))
    .map((entry) => entry.path.slice(0, -'SKILL.md'.length));
  if (source.path) folders = folders.filter((folder) => folder.startsWith(`${source.path}/`));
  const label = (folder: string) => folder.split('/').filter(Boolean).at(-1) ?? top;
  if (wanted) folders = folders.filter((folder) => label(folder) === wanted);
  if (folders.length === 0) throw new Error(`No skill (a folder with SKILL.md) ${wanted ? `named "${wanted}" ` : ''}found in ${request.source}.`);
  if (folders.length > 1) {
    throw new Error(`${request.source} holds several skills: ${folders.map(label).sort().join(', ')}. Say which one (the "skill" field).`);
  }
  const folder = folders[0]!;
  const own = entries.filter((entry) => entry.path.startsWith(folder)).map((entry) => [`skill/${entry.path.slice(folder.length)}`, entry.data] as [string, Buffer]);
  const archive = readSkillArchive(buildZip(own));
  const existing = deps.skills().find((each) => each.name === archive.name);
  if (existing?.remote) throw new Error(`"${archive.name}" is a skill of MCP server "${existing.remote.server}" and cannot be replaced.`);
  if (existing && !request.replace) throw new Error(`A skill named "${archive.name}" already exists. Set replace to true to overwrite it.`);
  if (!SKILL_NAME.test(archive.name)) throw new Error(`Skill name: lowercase letters, digits and "-", not "${archive.name}".`);
  const saved = saveSkillArchive(skillsDir, archive);
  return { name: saved.name, files: saved.files ?? [] };
}
