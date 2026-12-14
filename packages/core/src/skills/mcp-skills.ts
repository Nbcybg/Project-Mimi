import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { isDeepStrictEqual } from 'node:util';
import type { McpSkillView, McpServerSpec } from '@mimi/shared';
import { parse as parseYaml } from 'yaml';
import { SKILL_NAME } from './skill-name.ts';
import { replaceFile } from '../app/replace-file.ts';
import type { Skill } from './skills.ts';

/**
 * Skills an MCP server offers (the `io.modelcontextprotocol/skills` extension, SEP-2640:
 * `skills/list`, `skills/get`, files through `resources/read`).
 *
 * The rules a host has to keep, and how they are kept here:
 * - nothing is downloaded on connect, listing or approval: only the list is read, and a
 *   file is fetched when the skill is used;
 * - the user approves a skill, and the approval holds the exact files (uri, sha256, size);
 *   any change ends it until the user approves again;
 * - every file is checked against the approved size and digest each time it is read;
 * - an approval belongs to one server as it is configured, never to a uri alone;
 * - a skill of the user's own is never replaced by one of a server with the same name;
 * - `allowed-tools` and `model` in a server's skill grant nothing: Mimi does not use them.
 */

export const SKILLS_EXTENSION = 'io.modelcontextprotocol/skills';
export const MAX_SKILL_FILES = 512;
export const MAX_SKILL_BYTES = 16 * 1024 * 1024;
/** What goes into a prompt or a tool answer; the same cap as a local bundled file. */
const MAX_TEXT_BYTES = 256 * 1024;
const MAX_LIST_PAGES = 20;
const MAX_LISTED_SKILLS = 200;

export interface McpSkillFile {
  uri: string;
  digest: string;
  size: number;
}

export interface McpSkillEntry {
  uri: string;
  frontmatter: Record<string, unknown>;
  resources: McpSkillFile[] | 'dynamic';
}

export interface McpSkillApproval {
  server: string;
  /** The server as it was configured when the user approved. */
  serverKey: string;
  uri: string;
  name: string;
  description: string;
  frontmatter: Record<string, unknown>;
  resources: McpSkillFile[];
  approvedAt: string;
}

const isObject = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null && !Array.isArray(value);

/** What makes a server the same server: how it is reached, not what it is called. Secrets stay as names. */
export function serverKey(spec: McpServerSpec): string {
  const identity =
    spec.transport === 'stdio'
      ? [spec.transport, spec.command ?? '', spec.args ?? [], spec.cwd ?? '', spec.runsOn ?? 'core']
      : [spec.transport, spec.url ?? '', spec.runsOn ?? 'core'];
  return createHash('sha256').update(JSON.stringify(identity), 'utf8').digest('hex');
}

/** Reads what `skills/list` answered, following `nextCursor`. Entries that are not objects are dropped. */
export async function listServerSkills(request: (method: string, params: unknown) => Promise<unknown>): Promise<McpSkillEntry[]> {
  const out: McpSkillEntry[] = [];
  let cursor: string | undefined;
  for (let page = 0; page < MAX_LIST_PAGES; page += 1) {
    const result = (await request('skills/list', cursor ? { cursor } : {})) as { skills?: unknown; nextCursor?: unknown };
    for (const raw of Array.isArray(result?.skills) ? result.skills : []) {
      if (!isObject(raw) || typeof raw.uri !== 'string' || !isObject(raw.frontmatter)) continue;
      const resources =
        raw.resources === 'dynamic'
          ? ('dynamic' as const)
          : Array.isArray(raw.resources)
            ? raw.resources.map((file) => ({
                uri: String((file as McpSkillFile)?.uri ?? ''),
                digest: String((file as McpSkillFile)?.digest ?? ''),
                size: Number((file as McpSkillFile)?.size),
              }))
            : [];
      out.push({ uri: raw.uri, frontmatter: raw.frontmatter, resources });
      if (out.length >= MAX_LISTED_SKILLS) return out;
    }
    cursor = typeof result?.nextCursor === 'string' && result.nextCursor ? result.nextCursor : undefined;
    if (!cursor) break;
  }
  return out;
}

/** The folder a skill's files live in: `skill://code-review/` for `skill://code-review/SKILL.md`. */
export const skillRoot = (uri: string) => uri.slice(0, -'SKILL.md'.length);

/** A listed file's path inside the skill folder. */
export const relativePath = (skillUri: string, fileUri: string) => fileUri.slice(skillRoot(skillUri).length);

/** Why Mimi will not offer an entry for approval, or null when it can. */
export function entryProblem(entry: McpSkillEntry): string | null {
  const match = /^skill:\/\/(.+)\/SKILL\.md$/.exec(entry.uri);
  if (!match) return 'the address is not skill://<name>/SKILL.md';
  const name = entry.frontmatter.name;
  if (typeof name !== 'string' || !SKILL_NAME.test(name) || name.length > 64) return 'the name must be lowercase letters, digits and "-", up to 64';
  if (match[1]!.split('/').at(-1) !== name) return 'the folder in the address does not match the name';
  const description = entry.frontmatter.description;
  if (typeof description !== 'string' || !description.trim() || description.length > 1024) return 'the description is missing or longer than 1024 characters';
  if (entry.resources === 'dynamic') return 'its files are "dynamic" (they can change without notice), so there is nothing fixed to approve';
  if (entry.resources.length === 0) return 'it lists no files';
  if (entry.resources.length > MAX_SKILL_FILES) return `it has more than ${MAX_SKILL_FILES} files`;
  const root = skillRoot(entry.uri);
  const seen = new Set<string>();
  let total = 0;
  for (const file of entry.resources) {
    if (!file.uri.startsWith(root)) return `the file ${file.uri} is outside the skill`;
    const parts = file.uri.slice(root.length).split('/');
    if (parts.some((part) => !part || part === '.' || part === '..') || /[\\?#%]/.test(parts.join('/'))) return `the file ${file.uri} has an unsafe path`;
    if (seen.has(file.uri)) return `the file ${file.uri} is listed twice`;
    seen.add(file.uri);
    if (!/^sha256:[0-9a-f]{64}$/.test(file.digest)) return `the file ${file.uri} has no sha256 digest`;
    if (!Number.isInteger(file.size) || file.size < 0) return `the file ${file.uri} has no size`;
    total += file.size;
  }
  if (total > MAX_SKILL_BYTES) return 'it is larger than 16 MiB';
  if (!seen.has(entry.uri)) return 'SKILL.md is not in its file list';
  return null;
}

/** One value for "exactly these files with exactly this description": what the user saw and approved. */
export function manifestDigest(entry: { frontmatter: Record<string, unknown>; resources: McpSkillFile[] | 'dynamic' }): string {
  const files = entry.resources === 'dynamic' ? ['dynamic'] : entry.resources.map((file) => `${file.uri} ${file.digest} ${file.size}`).sort();
  const sorted = (value: unknown): unknown =>
    Array.isArray(value)
      ? value.map(sorted)
      : isObject(value)
        ? Object.fromEntries(Object.keys(value).sort().map((key) => [key, sorted(value[key])]))
        : value;
  return createHash('sha256').update(JSON.stringify([files, sorted(entry.frontmatter)]), 'utf8').digest('hex');
}

/** What differs between the approved files and the ones listed now, as paths. */
export function manifestChanges(approval: McpSkillApproval, entry: McpSkillEntry): { added: string[]; removed: string[]; modified: string[] } {
  const before = new Map(approval.resources.map((file) => [file.uri, file.digest]));
  const after = new Map((entry.resources === 'dynamic' ? [] : entry.resources).map((file) => [file.uri, file.digest]));
  const path_ = (uri: string) => relativePath(approval.uri, uri);
  return {
    added: [...after.keys()].filter((uri) => !before.has(uri)).map(path_),
    removed: [...before.keys()].filter((uri) => !after.has(uri)).map(path_),
    modified: [...after.keys()].filter((uri) => before.has(uri) && before.get(uri) !== after.get(uri)).map(path_),
  };
}

/** `tools/mcp/skills.json`: what the user approved. */
export class McpSkillApprovals {
  private readonly file: string;

  constructor(file: string) {
    this.file = file;
  }

  list(): McpSkillApproval[] {
    let raw: { approvals?: unknown };
    try {
      raw = JSON.parse(fs.readFileSync(this.file, 'utf8')) as { approvals?: unknown };
    } catch {
      return [];
    }
    return (Array.isArray(raw.approvals) ? raw.approvals : []).filter(
      (entry): entry is McpSkillApproval => isObject(entry) && typeof entry.server === 'string' && typeof entry.uri === 'string' && typeof entry.name === 'string' && Array.isArray(entry.resources),
    );
  }

  get(server: string, uri: string): McpSkillApproval | undefined {
    return this.list().find((entry) => entry.server === server && entry.uri === uri);
  }

  put(approval: McpSkillApproval): void {
    this.write([...this.list().filter((entry) => !(entry.server === approval.server && entry.uri === approval.uri)), approval]);
  }

  remove(server: string, uri: string): boolean {
    const all = this.list();
    const next = all.filter((entry) => !(entry.server === server && entry.uri === uri));
    if (next.length === all.length) return false;
    this.write(next);
    return true;
  }

  removeServer(server: string): void {
    const all = this.list();
    const next = all.filter((entry) => entry.server !== server);
    if (next.length !== all.length) this.write(next);
  }

  private write(approvals: McpSkillApproval[]): void {
    fs.mkdirSync(path.dirname(this.file), { recursive: true });
    fs.writeFileSync(`${this.file}.tmp`, `${JSON.stringify({ approvals }, null, 2)}\n`, 'utf8');
    replaceFile(`${this.file}.tmp`, this.file);
  }
}

/** What the store needs from the MCP hub. */
export interface McpSkillSource {
  servers(): McpServerSpec[];
  /** The last list each server gave; reading it never connects. */
  listedSkills(server: string): McpSkillEntry[] | undefined;
  /** One request over the server's connection. */
  request(server: string, method: string, params: unknown, signal?: AbortSignal): Promise<unknown>;
}

/** An approved skill in the shape the rest of Mimi uses. Its header grants no tools and picks no model. */
export function remoteSkill(store: McpSkillStore, { approval, untrusted }: ApprovedMcpSkill): Skill {
  const { name: _name, description: _description, tools: _tools, model: _model, 'allowed-tools': _allowed, ...extra } = approval.frontmatter;
  return {
    name: approval.name,
    description: approval.description,
    tools: [],
    ...(Object.keys(extra).length > 0 ? { extra } : {}),
    file: `mcp:${approval.server} ${approval.uri}`,
    files: approval.resources.map((file) => relativePath(approval.uri, file.uri)).filter((file) => file !== 'SKILL.md').sort(),
    remote: {
      server: approval.server,
      untrusted,
      instructions: (signal) => store.readInstructions(approval, signal),
      file: (file, signal) => store.readFile(approval, file, signal),
    },
  };
}

/** A skill the user approved and that still is what was approved. */
export interface ApprovedMcpSkill {
  approval: McpSkillApproval;
  /** False only when the user marked the server as not carrying third-party content. */
  untrusted: boolean;
}

export class McpSkillStore {
  private readonly approvals: McpSkillApprovals;
  private readonly source: McpSkillSource;

  constructor(approvalsFile: string, source: McpSkillSource) {
    this.approvals = new McpSkillApprovals(approvalsFile);
    this.source = source;
  }

  /** Every skill a server lists or the user once approved, with its state. `localNames` are the user's own. */
  views(localNames: ReadonlySet<string>): McpSkillView[] {
    const specs = new Map(this.source.servers().map((spec) => [spec.name, spec]));
    const views: McpSkillView[] = [];
    const listedKeys = new Set<string>();
    const taken = new Set<string>(localNames);
    // Approved ones claim their names first, in the order they were approved.
    for (const approval of this.approvals.list().sort((a, b) => a.approvedAt.localeCompare(b.approvedAt))) {
      const spec = specs.get(approval.server);
      const entry = spec ? this.source.listedSkills(approval.server)?.find((candidate) => candidate.uri === approval.uri) : undefined;
      listedKeys.add(`${approval.server}\n${approval.uri}`);
      let state: McpSkillView['state'] = 'approved';
      let problem: string | undefined;
      let changes: McpSkillView['changes'];
      if (!spec) {
        state = 'unavailable';
        problem = 'the MCP server was removed';
      } else if (serverKey(spec) !== approval.serverKey) {
        state = 'changed';
        problem = 'the server now points somewhere else';
      } else if (!spec.enabled) {
        state = 'unavailable';
        problem = 'the MCP server is turned off';
      } else if (!entry) {
        state = 'unavailable';
        problem = 'the server no longer lists it';
      } else if (manifestDigest(entry) !== manifestDigest(approval)) {
        state = 'changed';
        problem = 'its files changed since you approved it';
        changes = manifestChanges(approval, entry);
      }
      if (taken.has(approval.name)) {
        state = 'unavailable';
        problem = `another skill is named "${approval.name}"; yours is used`;
      } else taken.add(approval.name);
      const current = entry && entryProblem(entry) === null ? entry : undefined;
      views.push(this.view(approval.server, spec, current ?? approval, state, problem, changes));
    }
    for (const spec of specs.values()) {
      if (!spec.enabled) continue;
      for (const entry of this.source.listedSkills(spec.name) ?? []) {
        if (listedKeys.has(`${spec.name}\n${entry.uri}`)) continue;
        const problem = entryProblem(entry) ?? (taken.has(String(entry.frontmatter.name)) ? `you already have a skill named "${String(entry.frontmatter.name)}"` : undefined);
        views.push(this.view(spec.name, spec, entry, problem ? 'blocked' : 'available', problem));
      }
    }
    return views.sort((a, b) => a.server.localeCompare(b.server) || a.name.localeCompare(b.name));
  }

  private view(
    server: string,
    spec: McpServerSpec | undefined,
    entry: { uri: string; frontmatter: Record<string, unknown>; resources: McpSkillFile[] | 'dynamic' },
    state: McpSkillView['state'],
    problem?: string,
    changes?: McpSkillView['changes'],
  ): McpSkillView {
    const files = entry.resources === 'dynamic' ? [] : entry.resources;
    const requested = entry.frontmatter['allowed-tools'] ?? entry.frontmatter.tools;
    const allowedTools = Array.isArray(requested) ? requested.map(String) : typeof requested === 'string' ? requested.split(/[,\s]+/).filter(Boolean) : [];
    return {
      id: `${server} ${entry.uri}`,
      server,
      serverTitle: spec?.title || server,
      uri: entry.uri,
      name: String(entry.frontmatter.name ?? ''),
      description: String(entry.frontmatter.description ?? '').slice(0, 1024),
      state,
      ...(problem ? { problem } : {}),
      ...(changes ? { changes } : {}),
      files: files.slice(0, 100).map((file) => ({ path: relativePath(entry.uri, file.uri), size: file.size })),
      fileCount: files.length,
      totalBytes: files.reduce((sum, file) => sum + (Number.isFinite(file.size) ? file.size : 0), 0),
      manifest: manifestDigest(entry),
      requestedTools: allowedTools.slice(0, 50),
      untrusted: spec?.untrusted !== false,
    };
  }

  /** The approved skills that can be used now. */
  usable(localNames: ReadonlySet<string>): ApprovedMcpSkill[] {
    const ok = new Set(this.views(localNames).filter((view) => view.state === 'approved').map((view) => `${view.server}\n${view.uri}`));
    return this.approvals
      .list()
      .filter((approval) => ok.has(`${approval.server}\n${approval.uri}`))
      .map((approval) => ({ approval, untrusted: this.source.servers().find((spec) => spec.name === approval.server)?.untrusted !== false }));
  }

  /** `manifest` is what the user was shown: a list that moved since then is not approved unseen. */
  approve(server: string, uri: string, manifest: string, localNames: ReadonlySet<string>): McpSkillApproval {
    const spec = this.source.servers().find((entry) => entry.name === server);
    if (!spec?.enabled) throw new Error(`MCP server "${server}" is not on.`);
    const entry = this.source.listedSkills(server)?.find((candidate) => candidate.uri === uri);
    if (!entry) throw new Error(`"${server}" does not list ${uri}. Refresh the server and try again.`);
    const problem = entryProblem(entry);
    if (problem) throw new Error(`This skill cannot be approved: ${problem}.`);
    if (manifestDigest(entry) !== manifest) throw new Error('The skill changed since it was shown to you. Look at it again, then approve.');
    const name = String(entry.frontmatter.name);
    const clash = localNames.has(name) || this.approvals.list().some((other) => other.name === name && !(other.server === server && other.uri === uri));
    if (clash) throw new Error(`There is already a skill named "${name}". Rename or delete it first.`);
    const approval: McpSkillApproval = {
      server,
      serverKey: serverKey(spec),
      uri,
      name,
      description: String(entry.frontmatter.description),
      frontmatter: entry.frontmatter,
      resources: entry.resources as McpSkillFile[],
      approvedAt: new Date().toISOString(),
    };
    this.approvals.put(approval);
    return approval;
  }

  revoke(server: string, uri: string): boolean {
    return this.approvals.remove(server, uri);
  }

  serverRemoved(server: string): void {
    this.approvals.removeServer(server);
  }

  /** A removed MCP skill is found by its name. */
  byName(name: string): McpSkillApproval | undefined {
    return this.approvals.list().find((approval) => approval.name === name);
  }

  /** One approved file, fetched now and checked against what was approved. */
  async readFile(approval: McpSkillApproval, relative: string, signal?: AbortSignal): Promise<string> {
    const uri = `${skillRoot(approval.uri)}${relative}`;
    const listed = approval.resources.find((file) => file.uri === uri);
    if (!listed) {
      const files = approval.resources.map((file) => relativePath(approval.uri, file.uri)).filter((file) => file !== 'SKILL.md');
      throw new Error(`No file "${relative}" in skill "${approval.name}". Files: ${files.join(', ') || 'none'}.`);
    }
    const spec = this.source.servers().find((entry) => entry.name === approval.server);
    if (!spec || serverKey(spec) !== approval.serverKey) throw new Error(`The MCP server of skill "${approval.name}" changed. Approve the skill again.`);
    if (listed.size > MAX_TEXT_BYTES) throw new Error(`"${relative}" is ${Math.round(listed.size / 1024)} KB; skill files are read up to ${MAX_TEXT_BYTES / 1024} KB.`);
    const result = (await this.source.request(approval.server, 'resources/read', { uri }, signal)) as { contents?: Array<{ uri?: string; text?: unknown; blob?: unknown }> };
    const content = result?.contents?.find((item) => item.uri === uri) ?? (result?.contents?.length === 1 ? result.contents[0] : undefined);
    const data = typeof content?.text === 'string' ? Buffer.from(content.text, 'utf8') : typeof content?.blob === 'string' ? Buffer.from(content.blob, 'base64') : undefined;
    if (!data) throw new Error(`"${approval.server}" did not send ${uri}.`);
    const digest = `sha256:${createHash('sha256').update(data).digest('hex')}`;
    if (data.length !== listed.size || digest !== listed.digest) {
      throw new Error(
        `"${relative}" of skill "${approval.name}" is not the file you approved (its size or sha256 differs), so it was not used. Refresh MCP server "${approval.server}", look at the change, and approve the skill again.`,
      );
    }
    return data.toString('utf8');
  }

  /** The instructions: `SKILL.md`, checked, with a frontmatter that matches the approved one. */
  async readInstructions(approval: McpSkillApproval, signal?: AbortSignal): Promise<string> {
    const source = await this.readFile(approval, 'SKILL.md', signal);
    const match = /^﻿?---\r?\n([\s\S]*?)\r?\n---[ \t]*(?:\r?\n|$)/.exec(source);
    let frontmatter: unknown;
    try {
      frontmatter = match ? parseYaml(match[1]!) : undefined;
    } catch {
      frontmatter = undefined;
    }
    // JSON round trip: YAML may read a date or a number-like key differently from the list's JSON.
    if (!isObject(frontmatter) || !isDeepStrictEqual(JSON.parse(JSON.stringify(frontmatter)), JSON.parse(JSON.stringify(approval.frontmatter)))) {
      throw new Error(`The header of skill "${approval.name}" does not match what "${approval.server}" listed, so it was not loaded.`);
    }
    return source.slice(match![0].length).trim();
  }
}
