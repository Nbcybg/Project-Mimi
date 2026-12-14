import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import type {
  AgentView,
  ConnectorSpec,
  JsonValue,
  PackCredentialView,
  PackRemoveView,
  PackReportView,
  PackSummaryView,
  PackUpdateView,
  ToolDefinition,
  WorkflowNode,
  WorkflowView,
} from '@mimi/shared';
import type { ImportedConnectors } from '../connectors/imported.ts';
import { assertPublicUrl } from '../workflows/net-guard.ts';
import { AGENT_NAME, WORKFLOW_NAME } from '../workflows/workflow-store.ts';
import { compareVersions } from './versions.ts';
import { replaceFile } from '../app/replace-file.ts';

/**
 * Packs: starter agents, OpenAPI connectors and workflows that belong together, installed
 * in one go with a list of the credentials they still need. A pack is data only (JSON); it
 * never carries a credential. Installing adds what is missing and never overwrites: an agent
 * or connector that exists is reused, a workflow name that is taken gets a suffix, and every
 * workflow is saved switched off so the user reviews it first. What was installed is kept in
 * `user/packs/<id>.json` so the checklist can be shown again later.
 */

export const PACK_FORMAT = 1;
const MAX_SOURCE_BYTES = 4 * 1024 * 1024;
const MAX_AGENTS = 8;
const MAX_CONNECTORS = 8;
const MAX_WORKFLOWS = 20;
const MAX_PROMPT = 20_000;
const PACK_ID = /^[a-z][a-z0-9-]{1,47}$/;
const SECRET_REF = /(?:\$secret\.|\{\{\s*secret\.)([A-Za-z_][A-Za-z0-9_]*)/g;

export interface PackAgent {
  name: string;
  displayName?: string;
  description: string;
  systemPrompt: string;
  tools: string[];
  /** `shared`: this agent is made to work in all allowed folders. Left out = a folder of its own. */
  workspace?: 'shared';
}

export interface PackConnector {
  key: string;
  label?: string;
  /** An OpenAPI 3.x document (object), imported like Hub > Node & Tools > นำเข้า OpenAPI. */
  openapi: Record<string, unknown>;
}

export type PackWorkflow = Pick<WorkflowView, 'name' | 'agent' | 'title' | 'description' | 'trigger' | 'nodes'> &
  Partial<Pick<WorkflowView, 'vars' | 'notes'>>;

export interface PackCredential {
  kind: PackCredentialView['kind'];
  key: string;
  label: string;
  why?: string;
  url?: string;
}

export interface MimiPack {
  format: number;
  id: string;
  name: string;
  description: string;
  version: string;
  author?: string;
  tags?: string[];
  agents?: PackAgent[];
  connectors?: PackConnector[];
  workflows?: PackWorkflow[];
  credentials?: PackCredential[];
  /** What each release changed, newest first. */
  changelog?: Array<{ version: string; notes: string }>;
  /** Requests to try the pack with, each for one of its agents. */
  examples?: Array<{ agent: string; prompt: string }>;
}

/** Where an installed pack came from; it is updated from the same place only. */
export type PackOrigin = 'builtin' | 'remote' | 'file';

/** The parts of an agent a pack sets; the rest of the agent is the user's. */
export interface PackAgentFields {
  displayName: string;
  description: string;
  systemPrompt: string;
  tools: string[];
}

export interface PackDeps {
  dir: string;
  imported: ImportedConnectors;
  connector(key: string): ConnectorSpec | undefined;
  tool(name: string): ToolDefinition | undefined;
  agentNames(): string[];
  saveAgent(view: AgentView): void;
  /** Removes an agent and everything that belongs to it; false when it was already gone. */
  deleteAgent(name: string): boolean;
  hasTrigger(pool: string): boolean;
  workflowNames(agent: string): string[];
  /** Validates, stores and schedules; throws when the workflow is not valid. */
  saveWorkflow(view: WorkflowView): void;
  /** A workflow as stored now, to tell whether the user changed it. */
  workflow(agent: string, name: string): WorkflowView | undefined;
  /** The pack-set fields of an agent as it is now. */
  agentFields(name: string): PackAgentFields | undefined;
  /** Writes those fields and leaves everything else of the agent as it is. */
  updateAgent(name: string, fields: PackAgentFields): void;
  /** Removes one workflow and its schedules/runs; false when it was already gone. */
  deleteWorkflow(agent: string, name: string): boolean;
  /** Removes an imported connector and its tools; native connectors throw. */
  deleteConnector(key: string): void;
  /** True when a workflow or agent other than `ignore` still uses a tool of this connector. */
  connectorInUse(key: string, ignore: { workflows?: string[]; agents?: string[] }): boolean;
  credentialOk(kind: PackCredentialView['kind'], key: string): boolean;
}

export interface PackPlan {
  report?: PackReportView;
  errors: string[];
  /** Install only: something was written (errors then list the parts that failed). */
  installed?: boolean;
}

export interface PackUpdatePlan {
  report?: PackUpdateView;
  errors: string[];
  /** Apply only: the update ran (errors then list the parts that failed). */
  updated?: boolean;
}

const originWords = (origin: PackOrigin) => (origin === 'builtin' ? 'the app' : origin === 'remote' ? 'the remote catalog' : 'a file or link');

const describeTools = (tools: string[], risky: string[]) => `${tools.length} tools${risky.length ? ` · risky: ${risky.join(', ')}` : ''}`;

export interface PackRemovePlan {
  report?: PackRemoveView;
  errors: string[];
  /** Remove only: something was deleted. */
  removed?: boolean;
}

interface PackCreated {
  agents: string[];
  connectors: string[];
  /** `source` is the name in the pack, when the saved one had to differ. */
  workflows: Array<{ agent: string; name: string; source?: string; digest?: string }>;
  /** Each created agent as it was saved, to tell whether the user changed it since. */
  agentDigests?: Record<string, string>;
}

interface StoredPack {
  format: number;
  installedAt: string;
  updatedAt?: string;
  builtin: boolean;
  origin?: PackOrigin;
  pack: MimiPack;
  created?: PackCreated;
}

const digestOf = (value: unknown): string => {
  const sorted = (entry: unknown): unknown =>
    Array.isArray(entry)
      ? entry.map(sorted)
      : typeof entry === 'object' && entry !== null
        ? Object.fromEntries(
            Object.keys(entry)
              .sort()
              .flatMap((key) => ((entry as Record<string, unknown>)[key] === undefined ? [] : [[key, sorted((entry as Record<string, unknown>)[key])]])),
          )
        : entry;
  return createHash('sha256').update(JSON.stringify(sorted(value)) ?? '', 'utf8').digest('hex');
};

/** What of a workflow the pack wrote. Switching it on or off is not a change of it. */
const workflowDigest = (view: WorkflowView): string =>
  digestOf({ title: view.title, description: view.description, trigger: view.trigger, nodes: view.nodes, vars: view.vars ?? {}, notes: view.notes ?? [] });

const agentDigest = (fields: PackAgentFields): string =>
  digestOf({ displayName: fields.displayName, description: fields.description, systemPrompt: fields.systemPrompt.trim(), tools: [...fields.tools].sort() });

const fieldsOfPackAgent = (agent: PackAgent): PackAgentFields => ({
  displayName: agent.displayName ?? agent.name,
  description: agent.description,
  systemPrompt: agent.systemPrompt,
  tools: agent.tools,
});

/** The pack's own wording of a workflow, to tell whether a new release changed it. */
const packWorkflowDigest = (workflow: PackWorkflow): string =>
  digestOf({ title: workflow.title, description: workflow.description, trigger: workflow.trigger, nodes: workflow.nodes, vars: workflow.vars ?? {}, notes: workflow.notes ?? [] });

const isObject = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null && !Array.isArray(value);
const text = (value: unknown, max: number): string | undefined => (typeof value === 'string' && value.trim() ? value.trim().slice(0, max) : undefined);

/** Reads a pack from JSON text (or an object); throws with the first thing that is wrong. */
export function parsePack(source: unknown): MimiPack {
  let raw: unknown = source;
  if (typeof source === 'string') {
    if (Buffer.byteLength(source, 'utf8') > MAX_SOURCE_BYTES) throw new Error('the pack file is larger than 4 MB');
    try {
      raw = JSON.parse(source);
    } catch (error) {
      throw new Error(`the pack is not valid JSON: ${(error as Error).message}`);
    }
  }
  if (!isObject(raw)) throw new Error('a pack is a JSON object');
  if (raw.format !== PACK_FORMAT) throw new Error(`unknown pack format (expected "format": ${PACK_FORMAT})`);
  const id = text(raw.id, 48);
  if (!id || !PACK_ID.test(id)) throw new Error('"id" must be 2-48 characters: a-z, 0-9 and "-", starting with a letter');
  const name = text(raw.name, 80);
  const description = text(raw.description, 600);
  if (!name || !description) throw new Error('"name" and "description" are required');
  const list = <T>(key: string, max: number): T[] => {
    const value = raw[key];
    if (value === undefined) return [];
    if (!Array.isArray(value)) throw new Error(`"${key}" must be a list`);
    if (value.length > max) throw new Error(`a pack has at most ${max} ${key}`);
    return value as T[];
  };
  const agents = list<unknown>('agents', MAX_AGENTS).map((entry, index) => {
    if (!isObject(entry)) throw new Error(`agents[${index}] is not an object`);
    const agentName = text(entry.name, 40)?.toLowerCase();
    if (!agentName || !AGENT_NAME.test(agentName) || agentName === 'overseer') throw new Error(`agents[${index}]: invalid name`);
    const tools = Array.isArray(entry.tools) ? entry.tools.filter((tool): tool is string => typeof tool === 'string').slice(0, 200) : [];
    return {
      name: agentName,
      displayName: text(entry.displayName, 60) ?? agentName,
      description: text(entry.description, 300) ?? '',
      systemPrompt: typeof entry.systemPrompt === 'string' ? entry.systemPrompt.slice(0, MAX_PROMPT) : '',
      tools,
      ...(entry.workspace === 'shared' ? { workspace: 'shared' as const } : {}),
    };
  });
  const connectors = list<unknown>('connectors', MAX_CONNECTORS).map((entry, index) => {
    if (!isObject(entry) || !isObject(entry.openapi)) throw new Error(`connectors[${index}] needs an "openapi" document`);
    const key = text(entry.key, 64);
    if (!key) throw new Error(`connectors[${index}] needs a "key"`);
    return { key, ...(text(entry.label, 80) ? { label: text(entry.label, 80)! } : {}), openapi: entry.openapi };
  });
  const workflows = list<unknown>('workflows', MAX_WORKFLOWS).map((entry, index) => {
    if (!isObject(entry)) throw new Error(`workflows[${index}] is not an object`);
    const workflowName = text(entry.name, 60);
    if (!workflowName || !WORKFLOW_NAME.test(workflowName)) throw new Error(`workflows[${index}]: invalid name`);
    const agent = text(entry.agent, 40);
    if (!agent) throw new Error(`workflows[${index}] needs an "agent"`);
    if (!isObject(entry.trigger) || typeof entry.trigger.pool !== 'string') throw new Error(`workflows[${index}] needs a trigger`);
    if (!Array.isArray(entry.nodes)) throw new Error(`workflows[${index}] needs "nodes"`);
    return {
      name: workflowName,
      agent,
      title: text(entry.title, 120) ?? workflowName,
      description: text(entry.description, 600) ?? '',
      trigger: { pool: entry.trigger.pool, config: isObject(entry.trigger.config) ? (entry.trigger.config as Record<string, JsonValue>) : {} },
      nodes: entry.nodes as WorkflowNode[],
      ...(isObject(entry.vars) ? { vars: entry.vars as Record<string, JsonValue> } : {}),
      ...(Array.isArray(entry.notes) ? { notes: entry.notes as PackWorkflow['notes'] } : {}),
    };
  });
  const kinds = new Set(['provider', 'connector', 'google', 'microsoft', 'secret']);
  const credentials = list<unknown>('credentials', 30).flatMap((entry) => {
    if (!isObject(entry) || !kinds.has(String(entry.kind)) || !text(entry.key, 64) || !text(entry.label, 120)) return [];
    const url = text(entry.url, 300);
    return [
      {
        kind: entry.kind as PackCredential['kind'],
        key: text(entry.key, 64)!,
        label: text(entry.label, 120)!,
        ...(text(entry.why, 300) ? { why: text(entry.why, 300)! } : {}),
        // Only plain https links are shown to the user.
        ...(url && /^https:\/\/[^\s"'<>]+$/.test(url) ? { url } : {}),
      },
    ];
  });
  const tags = Array.isArray(raw.tags) ? raw.tags.filter((tag): tag is string => typeof tag === 'string').map((tag) => tag.slice(0, 30)).slice(0, 10) : [];
  const changelog = list<unknown>('changelog', 100).flatMap((entry) =>
    isObject(entry) && text(entry.version, 20) && text(entry.notes, 2000) ? [{ version: text(entry.version, 20)!, notes: text(entry.notes, 2000)! }] : [],
  );
  const examples = list<unknown>('examples', 8).flatMap((entry) =>
    isObject(entry) && text(entry.agent, 40) && text(entry.prompt, 500) ? [{ agent: text(entry.agent, 40)!, prompt: text(entry.prompt, 500)! }] : [],
  );
  return {
    format: PACK_FORMAT,
    id,
    name,
    description,
    version: text(raw.version, 20) ?? '1.0.0',
    ...(text(raw.author, 80) ? { author: text(raw.author, 80)! } : {}),
    tags,
    agents,
    connectors,
    workflows,
    credentials,
    ...(changelog.length > 0 ? { changelog } : {}),
    ...(examples.length > 0 ? { examples } : {}),
  };
}

/** One value for the whole content of a pack: an update applies what was previewed. */
export const packDigest = (pack: MimiPack): string => digestOf(pack);

/** Reads a remote catalog: a JSON array of packs or `{ "packs": [...] }`. */
export function parsePackList(source: unknown, reserved: Iterable<string> = []): { packs: MimiPack[]; errors: string[] } {
  const list = Array.isArray(source) ? source : isObject(source) && Array.isArray(source.packs) ? source.packs : undefined;
  if (!list) return { packs: [], errors: ['a pack catalog is a JSON array or {"packs": [...]}'] };
  const ids = new Set(reserved);
  const packs: MimiPack[] = [];
  const errors: string[] = [];
  for (const [index, raw] of list.entries()) {
    try {
      const pack = parsePack(raw);
      if (ids.has(pack.id)) throw new Error(`"${pack.id}" is already in the catalog`);
      ids.add(pack.id);
      packs.push(pack);
    } catch (error) {
      errors.push(`packs[${index}]: ${(error as Error).message}`);
    }
  }
  return { packs, errors };
}

/** Which account a built-in tool works through, judged by its name. */
function accountOfTool(name: string): 'google' | 'microsoft' | null {
  if (/^(gmail|calendar|contacts|drive|sheets)_/.test(name)) return 'google';
  if (/^(outlook|onedrive)_/.test(name) || /^todo_(lists|tasks|create|update|delete)$/.test(name)) return 'microsoft';
  return null;
}

export function packSummary(pack: MimiPack, builtin: boolean, installedAt?: string): PackSummaryView {
  return {
    id: pack.id,
    name: pack.name,
    description: pack.description,
    version: pack.version,
    ...(pack.author ? { author: pack.author } : {}),
    tags: pack.tags ?? [],
    agents: (pack.agents ?? []).map((agent) => agent.displayName ?? agent.name),
    connectors: (pack.connectors ?? []).map((connector) => connector.label ?? connector.key),
    workflows: (pack.workflows ?? []).map((workflow) => workflow.title),
    builtin,
    ...(installedAt ? { installedAt } : {}),
    ...(pack.changelog?.length ? { changelog: pack.changelog } : {}),
    ...(pack.examples?.length ? { examples: pack.examples } : {}),
  };
}

/**
 * Downloads a pack from a URL — the "pack-by-URL" of the parity checklist: one address the
 * user pastes into the Hub installs a pack, with the same rules as a file: https only, 5
 * seconds, at most 4 MB, and an optional `sha256` of the exact bytes so the user can pin
 * what they read about (a signature that survives the URL being repointed).
 */
export async function fetchPackText(url: string, sha256?: string, fetchFn: typeof fetch = fetch): Promise<string> {
  let parsed: URL;
  try {
    parsed = new URL(url.trim());
  } catch {
    throw new Error(`"${url}" is not a URL`);
  }
  if (parsed.protocol !== 'https:') throw new Error('a pack URL must use https');
  // On the real transport the address is also checked: a pack URL the user pasted is fine,
  // a pack that points into this machine's own network is not.
  if (fetchFn === fetch) {
    try {
      await assertPublicUrl(parsed.toString());
    } catch {
      throw new Error('a pack URL must be on the public internet, not this machine\'s network');
    }
  }
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 5000);
  try {
    const response = await fetchFn(parsed, { signal: controller.signal, headers: { accept: 'application/json' } });
    if (!response.ok) throw new Error(`the pack URL answered HTTP ${response.status}`);
    const text = await response.text();
    if (Buffer.byteLength(text, 'utf8') > MAX_SOURCE_BYTES) throw new Error('the pack is larger than 4 MB');
    if (sha256 !== undefined && sha256.trim() !== '') {
      const digest = createHash('sha256').update(text, 'utf8').digest('hex');
      if (digest !== sha256.trim().toLowerCase()) throw new Error(`sha256 mismatch: the URL serves a pack that hashes to ${digest}`);
    }
    return text;
  } finally {
    clearTimeout(timer);
  }
}

export class PackInstaller {
  private readonly deps: PackDeps;
  private catalog = new Map<string, MimiPack>();
  private readonly builtin: MimiPack[];
  private readonly builtinIds: Set<string>;
  private remoteIds = new Set<string>();

  constructor(deps: PackDeps, catalog: MimiPack[] = [], remote: MimiPack[] = []) {
    this.deps = deps;
    this.builtin = catalog;
    this.builtinIds = new Set(catalog.map((pack) => pack.id));
    this.setRemote(remote);
  }

  /** Replaces the remote part of the catalog (it was read again). */
  setRemote(remote: MimiPack[]): void {
    const added = remote.filter((pack) => !this.builtinIds.has(pack.id));
    this.remoteIds = new Set(added.map((pack) => pack.id));
    this.catalog = new Map([...this.builtin, ...added].map((pack) => [pack.id, pack]));
  }

  /** Whether the catalog has this pack, and from where. */
  originOf(id: string): PackOrigin | undefined {
    return this.builtinIds.has(id) ? 'builtin' : this.remoteIds.has(id) ? 'remote' : undefined;
  }

  catalogViews(): PackSummaryView[] {
    return [...this.catalog.values()].map((pack) => ({
      ...packSummary(pack, this.builtinIds.has(pack.id)),
      ...(this.remoteIds.has(pack.id) ? { remote: true } : {}),
    }));
  }

  /** A catalog pack by id, a pack from JSON text, or one downloaded from a URL; throws when none works. */
  resolve(input: { id?: string; source?: string }): { pack: MimiPack; builtin: boolean } {
    if (input.source !== undefined) {
      const pack = parsePack(input.source);
      if (this.catalog.has(pack.id)) throw new Error(`"${pack.id}" is the id of a built-in pack or a remote catalog pack; give the file its own id`);
      return { pack, builtin: false };
    }
    const pack = this.catalog.get(String(input.id ?? ''));
    if (!pack) throw new Error(`no pack "${String(input.id ?? '')}" in the catalog`);
    return { pack, builtin: this.builtinIds.has(pack.id) };
  }

  private credentials(pack: MimiPack, workflows: PackWorkflow[], toolNames: string[], plannedConnectors: Map<string, ConnectorSpec>): PackCredentialView[] {
    const items = new Map<string, PackCredential>();
    const add = (item: PackCredential) => {
      const id = `${item.kind}:${item.key}`;
      if (!items.has(id)) items.set(id, item);
    };
    add({ kind: 'provider', key: 'model', label: 'ผู้ให้บริการโมเดล', why: 'agent และ node "agent" ต้องมีโมเดลคุยที่เชื่อมต่อแล้ว' });
    for (const item of pack.credentials ?? []) items.set(`${item.kind}:${item.key}`, item);
    const connectorKeys = new Set<string>([...plannedConnectors.keys(), ...(pack.connectors ?? []).map((connector) => connector.key)]);
    for (const workflow of workflows) {
      for (const node of workflow.nodes) {
        if (node.type === 'connector' && typeof node.config?.connector === 'string') connectorKeys.add(node.config.connector);
        if (node.type === 'tool' && typeof node.config?.tool === 'string') toolNames.push(node.config.tool);
      }
      for (const match of JSON.stringify(workflow).matchAll(SECRET_REF)) {
        add({ kind: 'secret', key: match[1]!, label: `ค่าลับ ${match[1]}`, why: `workflow "${workflow.title}" อ่านค่านี้จากคีย์ลับ` });
      }
    }
    for (const name of toolNames) {
      const account = accountOfTool(name);
      if (account) add({ kind: account, key: account, label: account === 'google' ? 'บัญชี Google' : 'บัญชี Microsoft', why: `เครื่องมือ ${name}` });
      const owner = [...plannedConnectors.values()].find((spec) => name.startsWith(`${spec.key}_`));
      const tool = this.deps.tool(name) as (ToolDefinition & { connector?: string }) | undefined;
      if (owner) connectorKeys.add(owner.key);
      else if (tool?.connector) connectorKeys.add(tool.connector);
    }
    for (const key of connectorKeys) {
      const spec = plannedConnectors.get(key) ?? this.deps.connector(key);
      if (!spec || spec.auth.kind === 'none') continue;
      if (spec.auth.kind === 'oauth2' && spec.auth.extra?.provider === 'google') {
        add({ kind: 'google', key: 'google', label: 'บัญชี Google', why: `connector ${spec.label}` });
      } else {
        add({ kind: 'connector', key, label: `Connection ของ ${spec.label}`, why: `${spec.auth.kind} · ตั้งที่ Hub → บัญชี` });
      }
    }
    return [...items.values()].map((item) => ({ ...item, ok: this.deps.credentialOk(item.kind, item.key) }));
  }

  /** Checks a pack against this app without changing anything. */
  plan(pack: MimiPack): PackPlan {
    const errors: string[] = [];
    const warnings: string[] = [];
    const planned = new Map<string, ConnectorSpec>();
    const connectors: PackReportView['connectors'] = [];
    for (const entry of pack.connectors ?? []) {
      if (this.deps.imported.has(entry.key)) {
        const spec = this.deps.connector(entry.key)!;
        connectors.push({ key: entry.key, label: spec.label, action: 'reuse', operations: spec.operations.length });
        warnings.push(`connector "${entry.key}" นำเข้าไว้แล้ว ใช้ตัวเดิม`);
        continue;
      }
      if (this.deps.connector(entry.key)) {
        errors.push(`connector "${entry.key}": the key of a built-in connector`);
        continue;
      }
      const result = this.deps.imported.plan(JSON.stringify(entry.openapi), { key: entry.key, ...(entry.label ? { label: entry.label } : {}) });
      if (result.errors.length > 0 || !result.spec) {
        errors.push(...result.errors.map((error) => `connector "${entry.key}": ${error}`));
        continue;
      }
      planned.set(result.spec.key, result.spec);
      connectors.push({ key: result.spec.key, label: result.spec.label, action: 'import', operations: result.spec.operations.length });
    }

    const plannedTools = new Map<string, { risk: string; untrusted: boolean }>();
    for (const spec of planned.values()) {
      for (const operation of spec.operations) plannedTools.set(`${spec.key}_${operation.key}`, { risk: operation.risk, untrusted: true });
    }
    const toolInfo = (name: string) => {
      const tool = this.deps.tool(name);
      return tool ? { risk: tool.risk, untrusted: Boolean(tool.untrustedInput && !tool.allowWithShell) } : plannedTools.get(name);
    };

    const existing = new Set(this.deps.agentNames());
    const agents: PackReportView['agents'] = [];
    for (const agent of pack.agents ?? []) {
      const reuse = existing.has(agent.name);
      const unknown = agent.tools.filter((name) => !toolInfo(name));
      if (!reuse && unknown.length > 0) errors.push(`agent "${agent.name}": unknown tools ${unknown.join(', ')}`);
      const known = agent.tools.filter((name) => toolInfo(name));
      if (!reuse && known.some((name) => toolInfo(name)!.untrusted) && known.some((name) => toolInfo(name)!.risk === 'shell')) {
        errors.push(`agent "${agent.name}": tools that read outside content cannot share an agent with shell tools`);
      }
      const risky = known.filter((name) => ['shell', 'delete'].includes(toolInfo(name)!.risk));
      if (reuse) warnings.push(`มี agent "${agent.name}" อยู่แล้ว workflow ของแพ็กจะใช้ตัวนี้ (ไม่แก้เครื่องมือหรือคำสั่งของมัน)`);
      agents.push({ name: agent.name, displayName: agent.displayName ?? agent.name, action: reuse ? 'reuse' : 'create', tools: agent.tools, risky, systemPrompt: agent.systemPrompt, ...(agent.workspace === 'shared' ? { usesAllFolders: true } : {}) });
    }

    const agentNames = new Set([...existing, ...(pack.agents ?? []).map((agent) => agent.name)]);
    const connectorKnown = (key: string) => planned.has(key) || Boolean(this.deps.connector(key));
    const workflows: PackReportView['workflows'] = [];
    const taken = new Map<string, Set<string>>();
    for (const workflow of pack.workflows ?? []) {
      const where = `workflow "${workflow.name}"`;
      if (!agentNames.has(workflow.agent)) errors.push(`${where}: agent "${workflow.agent}" is neither in the pack nor in this app`);
      if (!this.deps.hasTrigger(workflow.trigger.pool)) errors.push(`${where}: unknown trigger "${workflow.trigger.pool}"`);
      for (const node of workflow.nodes) {
        if (!isObject(node) || typeof node.id !== 'string' || typeof node.type !== 'string' || !isObject(node.config)) {
          errors.push(`${where}: a node is malformed`);
          continue;
        }
        const config = node.config;
        if (node.type === 'connector' && typeof config.connector === 'string' && !config.connector.includes('{{') && !connectorKnown(config.connector)) {
          errors.push(`${where}: unknown connector "${config.connector}"`);
        }
        if (node.type === 'tool' && typeof config.tool === 'string' && !config.tool.includes('{{') && !toolInfo(config.tool)) {
          errors.push(`${where}: unknown tool "${config.tool}"`);
        }
        if ((node.type === 'agent' || node.type === 'agent_call') && typeof config.agent === 'string' && !config.agent.includes('{{') && !agentNames.has(config.agent)) {
          errors.push(`${where}: agent "${config.agent}" is neither in the pack nor in this app`);
        }
      }
      const names = taken.get(workflow.agent) ?? new Set(existing.has(workflow.agent) ? this.deps.workflowNames(workflow.agent) : []);
      taken.set(workflow.agent, names);
      let finalName = workflow.name;
      for (let index = 2; names.has(finalName); index += 1) finalName = `${workflow.name}-${index}`;
      names.add(finalName);
      if (finalName !== workflow.name) warnings.push(`มี workflow "${workflow.name}" อยู่แล้ว ตัวใหม่ใช้ชื่อ "${finalName}"`);
      workflows.push({ name: finalName, agent: workflow.agent, title: workflow.title, trigger: workflow.trigger.pool });
    }
    warnings.push('workflow ทุกตัวถูกบันทึกแบบปิดไว้ ตรวจแล้วเปิดเองที่หน้า Workflow');

    const report: PackReportView = {
      id: pack.id,
      name: pack.name,
      agents,
      connectors,
      workflows,
      // What the workflows need; tools an agent merely may use (e.g. Gmail for a secretary) are not required.
      credentials: this.credentials(pack, pack.workflows ?? [], [], planned),
      warnings,
    };
    return { report, errors };
  }

  /**
   * Installs what the plan allows: connectors, then agents, then workflows (off). Parts that
   * fail are listed in `errors`; the rest stays installed.
   */
  install(pack: MimiPack, builtin: boolean): PackPlan {
    const plan = this.plan(pack);
    if (!plan.report || plan.errors.length > 0) return plan;
    const errors: string[] = [];
    const previous = this.readStored(pack.id)?.created;
    const created: PackCreated = {
      agents: [...new Set(previous?.agents ?? [])],
      connectors: [...new Set(previous?.connectors ?? [])],
      workflows: [...(previous?.workflows ?? [])],
      agentDigests: { ...previous?.agentDigests },
    };
    for (const entry of pack.connectors ?? []) {
      const row = plan.report.connectors.find((connector) => connector.key === entry.key);
      if (row?.action !== 'import') continue;
      const saved = this.deps.imported.save(JSON.stringify(entry.openapi), { key: entry.key, ...(entry.label ? { label: entry.label } : {}) });
      errors.push(...saved.errors.map((error) => `connector "${entry.key}": ${error}`));
      if (saved.errors.length === 0 && !created.connectors.includes(entry.key)) created.connectors.push(entry.key);
    }
    for (const agent of pack.agents ?? []) {
      if (plan.report.agents.find((row) => row.name === agent.name)?.action !== 'create') continue;
      try {
        this.deps.saveAgent({
          name: agent.name,
          displayName: agent.displayName ?? agent.name,
          description: agent.description,
          systemPrompt: agent.systemPrompt,
          models: {},
          tools: agent.tools,
          // Only what the pack itself declares; the installer sees it in the report.
          ...(agent.workspace === 'shared' ? { privateWorkspace: false } : {}),
          canMessage: [],
          budgets: { maxRounds: 12, maxTokens: 200_000 },
        });
        if (!created.agents.includes(agent.name)) created.agents.push(agent.name);
        const saved = this.deps.agentFields(agent.name);
        if (saved) created.agentDigests![agent.name] = agentDigest(saved);
      } catch (error) {
        errors.push(`agent "${agent.name}": ${(error as Error).message}`);
      }
    }
    for (const [index, workflow] of (pack.workflows ?? []).entries()) {
      const row = plan.report.workflows[index]!;
      try {
        this.deps.saveWorkflow({
          name: row.name,
          agent: workflow.agent,
          title: workflow.title,
          description: workflow.description,
          enabled: false,
          trigger: workflow.trigger,
          webhook: null,
          nodes: workflow.nodes,
          ...(workflow.vars ? { vars: workflow.vars } : {}),
          ...(workflow.notes ? { notes: workflow.notes } : {}),
        });
        if (!created.workflows.some((entry) => entry.agent === row.agent && entry.name === row.name)) {
          const saved = this.deps.workflow(row.agent, row.name);
          created.workflows.push({ agent: row.agent, name: row.name, source: workflow.name, ...(saved ? { digest: workflowDigest(saved) } : {}) });
        }
      } catch (error) {
        errors.push(`workflow "${row.name}": ${(error as Error).message}`);
      }
    }
    const origin: PackOrigin = builtin ? 'builtin' : this.catalog.get(pack.id) === pack ? 'remote' : 'file';
    this.writeStored({ format: PACK_FORMAT, installedAt: new Date().toISOString(), builtin, origin, pack, created });
    // The checklist after installing: connectors that now exist may need a connection.
    const after = this.plan(pack).report;
    return { report: { ...plan.report, credentials: after?.credentials ?? plan.report.credentials }, errors, installed: true };
  }

  private writeStored(stored: StoredPack): void {
    fs.mkdirSync(this.deps.dir, { recursive: true });
    const file = path.join(this.deps.dir, `${stored.pack.id}.json`);
    fs.writeFileSync(`${file}.tmp`, `${JSON.stringify(stored, null, 2)}\n`, 'utf8');
    replaceFile(`${file}.tmp`, file);
  }

  /**
   * What moving an installed pack to a newer release would do, or does. `next` comes from
   * the same place the pack was installed from. Nothing the user changed is overwritten or
   * removed; an added or replaced workflow is saved switched off; agents and connectors the
   * new release dropped are kept. `expect` is the digest of the release that was previewed.
   */
  update(next: MimiPack, from: PackOrigin, apply?: { expect: string }): PackUpdatePlan {
    const stored = this.readStored(next.id);
    if (!stored) return { errors: [`no installed pack "${next.id}"`] };
    const origin: PackOrigin | undefined = stored.origin ?? (stored.builtin ? 'builtin' : undefined);
    if (!stored.created || !origin) {
      return { errors: ['this pack was installed before updates were tracked: remove it and install it again'] };
    }
    if (origin !== from) {
      return { errors: [`"${next.id}" was installed from ${originWords(origin)}; it is not updated from ${originWords(from)}`] };
    }
    const old = parsePack(stored.pack);
    if (compareVersions(next.version, old.version) <= 0) {
      return { errors: [`version ${next.version} is not newer than the installed ${old.version}`] };
    }
    const digest = packDigest(next);
    if (apply && apply.expect !== digest) return { errors: ['the new release changed since it was previewed: preview it again'] };

    const created = stored.created;
    const items: PackUpdateView['items'] = [];
    const errors: string[] = [];
    const steps: Array<{ label: string; run: () => void }> = [];

    const newConnectorTools = new Map<string, { risk: string; untrusted: boolean }>();
    const oldConnectors = new Map((old.connectors ?? []).map((entry) => [entry.key, entry]));
    for (const entry of next.connectors ?? []) {
      const before = oldConnectors.get(entry.key);
      const ours = created.connectors.includes(entry.key) && this.deps.imported.has(entry.key);
      if (this.deps.connector(entry.key) && !ours) continue;
      if (ours && before && digestOf(before.openapi) === digestOf(entry.openapi)) continue;
      const options = { key: entry.key, ...(entry.label ? { label: entry.label } : {}) };
      const planned = this.deps.imported.plan(JSON.stringify(entry.openapi), options);
      if (!planned.spec || planned.errors.length > 0) {
        errors.push(...planned.errors.map((error) => `connector "${entry.key}": ${error}`));
        continue;
      }
      for (const operation of planned.spec.operations) newConnectorTools.set(`${planned.spec.key}_${operation.key}`, { risk: operation.risk, untrusted: true });
      items.push({ kind: 'connector', name: entry.key, action: ours ? 'replace' : 'add', detail: `${planned.spec.operations.length} operation` });
      steps.push({
        label: `connector "${entry.key}"`,
        run: () => {
          const saved = this.deps.imported.save(JSON.stringify(entry.openapi), options);
          if (saved.errors.length > 0) throw new Error(saved.errors.join('; '));
          if (!created.connectors.includes(entry.key)) created.connectors.push(entry.key);
        },
      });
    }
    for (const key of created.connectors) {
      if (!(next.connectors ?? []).some((entry) => entry.key === key)) items.push({ kind: 'connector', name: key, action: 'keep', detail: 'not in the new release; kept' });
    }

    const toolInfo = (name: string) => {
      const tool = this.deps.tool(name);
      return newConnectorTools.get(name) ?? (tool ? { risk: tool.risk, untrusted: Boolean(tool.untrustedInput && !tool.allowWithShell) } : undefined);
    };
    const checkTools = (agent: PackAgent): boolean => {
      const unknown = agent.tools.filter((name) => !toolInfo(name));
      if (unknown.length > 0) errors.push(`agent "${agent.name}": unknown tools ${unknown.join(', ')}`);
      const mixed = agent.tools.some((name) => toolInfo(name)?.untrusted) && agent.tools.some((name) => toolInfo(name)?.risk === 'shell');
      if (mixed) errors.push(`agent "${agent.name}": tools that read outside content cannot share an agent with shell tools`);
      return unknown.length === 0 && !mixed;
    };

    const existing = new Set(this.deps.agentNames());
    const added = new Set<string>();
    const oldAgents = new Map((old.agents ?? []).map((agent) => [agent.name, agent]));
    const noteAgent = (name: string) => {
      const saved = this.deps.agentFields(name);
      if (saved) (created.agentDigests ??= {})[name] = agentDigest(saved);
    };
    for (const agent of next.agents ?? []) {
      const before = oldAgents.get(agent.name);
      const ours = created.agents.includes(agent.name);
      if (!existing.has(agent.name)) {
        if (ours) {
          items.push({ kind: 'agent', name: agent.name, action: 'keep', detail: 'you deleted it; not created again' });
          continue;
        }
        if (!checkTools(agent)) continue;
        added.add(agent.name);
        const risky = agent.tools.filter((name) => ['shell', 'delete'].includes(toolInfo(name)!.risk));
        items.push({
          kind: 'agent',
          name: agent.name,
          action: 'add',
          detail: `${agent.tools.length} tools${risky.length ? ` · risky: ${risky.join(', ')}` : ''}`,
          systemPrompt: agent.systemPrompt,
          ...(agent.workspace === 'shared' ? { usesAllFolders: true } : {}),
        });
        steps.push({
          label: `agent "${agent.name}"`,
          run: () => {
            this.deps.saveAgent({
              name: agent.name,
              ...fieldsOfPackAgent(agent),
              models: {},
              ...(agent.workspace === 'shared' ? { privateWorkspace: false } : {}),
              canMessage: [],
              budgets: { maxRounds: 12, maxTokens: 200_000 },
            });
            created.agents.push(agent.name);
            noteAgent(agent.name);
          },
        });
        continue;
      }
      // An agent that was there before the pack is the user's: an update does not touch it.
      if (!ours) continue;
      if (before && agentDigest(fieldsOfPackAgent(before)) === agentDigest(fieldsOfPackAgent(agent))) continue;
      const current = this.deps.agentFields(agent.name);
      if (!current || created.agentDigests?.[agent.name] !== agentDigest(current)) {
        items.push({ kind: 'agent', name: agent.name, action: 'keep', detail: 'you changed it; yours is kept' });
        continue;
      }
      if (!checkTools(agent)) continue;
      const gained = agent.tools.filter((name) => !current.tools.includes(name));
      const lost = current.tools.filter((name) => !agent.tools.includes(name));
      items.push({
        kind: 'agent',
        name: agent.name,
        action: 'replace',
        detail: [
          gained.length ? `new tools: ${gained.join(', ')}` : '',
          lost.length ? `tools taken away: ${lost.join(', ')}` : '',
          current.systemPrompt.trim() !== agent.systemPrompt.trim() ? 'new instructions' : '',
        ]
          .filter(Boolean)
          .join(' · '),
        systemPrompt: agent.systemPrompt,
      });
      steps.push({
        label: `agent "${agent.name}"`,
        run: () => {
          this.deps.updateAgent(agent.name, fieldsOfPackAgent(agent));
          noteAgent(agent.name);
        },
      });
    }
    for (const name of created.agents) {
      if (!(next.agents ?? []).some((agent) => agent.name === name)) items.push({ kind: 'agent', name, action: 'keep', detail: 'not in the new release; kept' });
    }

    const willExist = new Set([...existing, ...added]);
    const oldWorkflows = new Map((old.workflows ?? []).map((workflow) => [`${workflow.agent}/${workflow.name}`, workflow]));
    const mine = new Map(created.workflows.map((entry) => [`${entry.agent}/${entry.source ?? entry.name}`, entry]));
    const taken = new Map<string, Set<string>>();
    const namesOf = (agent: string) => {
      if (!taken.has(agent)) taken.set(agent, new Set(existing.has(agent) ? this.deps.workflowNames(agent) : []));
      return taken.get(agent)!;
    };
    const checkWorkflow = (workflow: PackWorkflow): boolean => {
      const problems: string[] = [];
      if (!willExist.has(workflow.agent)) problems.push(`its agent "${workflow.agent}" would not exist`);
      if (!this.deps.hasTrigger(workflow.trigger.pool)) problems.push(`unknown trigger "${workflow.trigger.pool}"`);
      for (const node of workflow.nodes) {
        const tool = isObject(node) && node.type === 'tool' && isObject(node.config) ? node.config.tool : undefined;
        if (typeof tool === 'string' && !tool.includes('{{') && !toolInfo(tool)) problems.push(`unknown tool "${tool}"`);
      }
      errors.push(...problems.map((problem) => `workflow "${workflow.name}": ${problem}`));
      return problems.length === 0;
    };
    const viewOf = (workflow: PackWorkflow, name: string): WorkflowView => ({
      name,
      agent: workflow.agent,
      title: workflow.title,
      description: workflow.description,
      enabled: false,
      trigger: workflow.trigger,
      webhook: null,
      nodes: workflow.nodes,
      ...(workflow.vars ? { vars: workflow.vars } : {}),
      ...(workflow.notes ? { notes: workflow.notes } : {}),
    });
    for (const workflow of next.workflows ?? []) {
      const key = `${workflow.agent}/${workflow.name}`;
      const before = oldWorkflows.get(key);
      const entry = mine.get(key);
      if (before && packWorkflowDigest(before) === packWorkflowDigest(workflow)) continue;
      if (!entry) {
        if (before) continue; // the pack had it and this install never created it
        if (!checkWorkflow(workflow)) continue;
        const names = namesOf(workflow.agent);
        let name = workflow.name;
        for (let index = 2; names.has(name); index += 1) name = `${workflow.name}-${index}`;
        names.add(name);
        items.push({ kind: 'workflow', name: `${workflow.agent}/${name}`, action: 'add', detail: 'saved switched off' });
        steps.push({
          label: `workflow "${name}"`,
          run: () => {
            this.deps.saveWorkflow(viewOf(workflow, name));
            const saved = this.deps.workflow(workflow.agent, name);
            created.workflows.push({ agent: workflow.agent, name, source: workflow.name, ...(saved ? { digest: workflowDigest(saved) } : {}) });
          },
        });
        continue;
      }
      const shown = `${entry.agent}/${entry.name}`;
      const current = this.deps.workflow(entry.agent, entry.name);
      if (!current) {
        items.push({ kind: 'workflow', name: shown, action: 'keep', detail: 'you deleted it; not created again' });
        continue;
      }
      if (entry.digest !== workflowDigest(current)) {
        items.push({ kind: 'workflow', name: shown, action: 'keep', detail: 'you changed it; yours is kept' });
        continue;
      }
      if (!checkWorkflow(workflow)) continue;
      items.push({ kind: 'workflow', name: shown, action: 'replace', detail: current.enabled ? 'it is switched off until you check it again' : 'stays switched off' });
      steps.push({
        label: `workflow "${entry.name}"`,
        run: () => {
          this.deps.saveWorkflow(viewOf(workflow, entry.name));
          const saved = this.deps.workflow(entry.agent, entry.name);
          if (saved) entry.digest = workflowDigest(saved);
        },
      });
    }
    for (const [key, entry] of mine) {
      if ((next.workflows ?? []).some((workflow) => `${workflow.agent}/${workflow.name}` === key)) continue;
      const shown = `${entry.agent}/${entry.name}`;
      const current = this.deps.workflow(entry.agent, entry.name);
      if (!current) continue;
      if (entry.digest !== workflowDigest(current)) {
        items.push({ kind: 'workflow', name: shown, action: 'keep', detail: 'not in the new release, and you changed it; kept' });
        continue;
      }
      items.push({ kind: 'workflow', name: shown, action: 'remove', detail: 'not in the new release' });
      steps.push({
        label: `workflow "${entry.name}"`,
        run: () => {
          this.deps.deleteWorkflow(entry.agent, entry.name);
          created.workflows.splice(created.workflows.indexOf(entry), 1);
        },
      });
    }

    const report: PackUpdateView = {
      id: next.id,
      name: next.name,
      from: old.version,
      to: next.version,
      changelog: (next.changelog ?? []).filter((entry) => compareVersions(entry.version, old.version) > 0),
      items,
      digest,
    };
    if (!apply || errors.length > 0) return { report, errors };
    const failed: string[] = [];
    for (const step of steps) {
      try {
        step.run();
      } catch (error) {
        failed.push(`${step.label}: ${(error as Error).message}`);
      }
    }
    // A partly applied update keeps the old version on record, so it is offered again.
    this.writeStored({ ...stored, updatedAt: new Date().toISOString(), origin, pack: failed.length === 0 ? next : old, created });
    return { report, errors: failed, updated: true };
  }

  /** The release the catalog has for an installed pack, when it is newer and from the same place. */
  private newerInCatalog(stored: StoredPack): MimiPack | undefined {
    const origin: PackOrigin | undefined = stored.origin ?? (stored.builtin ? 'builtin' : undefined);
    const candidate = this.catalog.get(stored.pack.id);
    if (!candidate || !stored.created || origin !== this.originOf(stored.pack.id)) return undefined;
    return compareVersions(candidate.version, stored.pack.version) > 0 ? candidate : undefined;
  }

  private readStored(id: string): StoredPack | undefined {
    if (!PACK_ID.test(id)) return undefined;
    try {
      const stored = JSON.parse(fs.readFileSync(path.join(this.deps.dir, `${id}.json`), 'utf8')) as StoredPack;
      parsePack(stored.pack);
      return stored;
    } catch {
      return undefined;
    }
  }

  /**
   * Lists what removing an installed pack would delete, or deletes it. Only items the pack
   * created are touched; something another workflow or agent still uses is kept and listed.
   */
  remove(id: string, apply = false): PackRemovePlan {
    if (!PACK_ID.test(id)) return { errors: [`"${id}" is not a pack id`] };
    const stored = this.readStored(id);
    if (!stored) return { errors: [`no installed pack "${id}"`] };
    const pack = parsePack(stored.pack);
    const report: PackRemoveView = { id: pack.id, name: pack.name, remove: { agents: [], connectors: [], workflows: [] }, kept: [] };
    const errors: string[] = [];
    if (!stored.created) {
      report.legacy = true;
      for (const agent of pack.agents ?? []) report.kept.push({ kind: 'agent', name: agent.name, reason: 'installed before removal tracked ownership; kept' });
      for (const connector of pack.connectors ?? []) report.kept.push({ kind: 'connector', name: connector.key, reason: 'installed before removal tracked ownership; kept' });
      for (const workflow of pack.workflows ?? []) report.kept.push({ kind: 'workflow', name: `${workflow.agent}/${workflow.name}`, reason: 'installed before removal tracked ownership; kept' });
      if (apply) fs.rmSync(path.join(this.deps.dir, `${id}.json`), { force: true });
      return { report, errors, removed: apply };
    }

    const existingAgents = new Set(this.deps.agentNames());
    const names = new Map<string, string[]>();
    const workflowNames = (agent: string): string[] => {
      if (!names.has(agent)) names.set(agent, this.deps.workflowNames(agent));
      return names.get(agent)!;
    };
    const planned = new Set<string>();
    for (const workflow of stored.created.workflows) {
      if (!workflowNames(workflow.agent).includes(workflow.name)) continue;
      report.remove.workflows.push({ agent: workflow.agent, name: workflow.name });
      planned.add(`${workflow.agent}/${workflow.name}`);
    }
    const agents: string[] = [];
    for (const agent of stored.created.agents) {
      if (!existingAgents.has(agent)) continue;
      const remaining = workflowNames(agent).filter((name) => !planned.has(`${agent}/${name}`));
      if (remaining.length > 0) {
        report.kept.push({ kind: 'agent', name: agent, reason: `still has workflow(s): ${remaining.join(', ')}` });
        continue;
      }
      agents.push(agent);
      report.remove.agents.push(agent);
    }
    const ignore = { workflows: [...planned], agents };
    for (const key of stored.created.connectors) {
      if (!this.deps.connector(key)) continue;
      if (this.deps.connectorInUse(key, ignore)) {
        report.kept.push({ kind: 'connector', name: key, reason: 'still used by another workflow or agent' });
        continue;
      }
      report.remove.connectors.push(key);
    }

    if (!apply) return { report, errors };
    // The report carries names only; what the record keeps about each workflow stays in the record.
    for (const workflow of [...report.remove.workflows]) {
      try {
        this.deps.deleteWorkflow(workflow.agent, workflow.name);
      } catch (error) {
        errors.push(`workflow "${workflow.name}": ${(error as Error).message}`);
      }
    }
    for (const agent of [...report.remove.agents]) {
      try {
        if (this.deps.workflowNames(agent).length > 0) {
          report.remove.agents.splice(report.remove.agents.indexOf(agent), 1);
          report.kept.push({ kind: 'agent', name: agent, reason: 'still has workflow(s) after removing the pack workflows' });
          continue;
        }
        this.deps.deleteAgent(agent);
      } catch (error) {
        errors.push(`agent "${agent}": ${(error as Error).message}`);
      }
    }
    for (const key of [...report.remove.connectors]) {
      try {
        this.deps.deleteConnector(key);
      } catch (error) {
        errors.push(`connector "${key}": ${(error as Error).message}`);
      }
    }
    if (errors.length === 0) fs.rmSync(path.join(this.deps.dir, `${id}.json`), { force: true });
    return { report, errors, removed: true };
  }

  /** Installed packs with their checklist as it is now; unreadable records are skipped. */
  installed(): PackSummaryView[] {
    let names: string[];
    try {
      names = fs.readdirSync(this.deps.dir).filter((name) => name.endsWith('.json')).sort();
    } catch {
      return [];
    }
    return names.flatMap((name) => {
      try {
        const stored = JSON.parse(fs.readFileSync(path.join(this.deps.dir, name), 'utf8')) as StoredPack;
        const pack = parsePack(stored.pack);
        const planned = new Map<string, ConnectorSpec>();
        const newer = this.newerInCatalog({ ...stored, pack });
        return [
          {
            ...packSummary(pack, Boolean(stored.builtin), stored.installedAt),
            credentials: this.credentials(pack, pack.workflows ?? [], [], planned),
            ...(newer ? { updateVersion: newer.version } : {}),
          },
        ];
      } catch {
        return [];
      }
    });
  }
}
