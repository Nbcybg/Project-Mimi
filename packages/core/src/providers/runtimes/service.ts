import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import type { LanguageModel } from 'ai';
import type { LocalServerView, RuntimeView } from '@mimi/shared';
import type { ProviderDef } from '../settings.ts';
import { createAcpModel, probeRuntime, type RuntimeTurn } from './acp-model.ts';
import { ACP_RUNTIME_NPM, adapterById, adapterByProvider, CLAUDE_PLAN_COMPONENT, CLI_DEFAULT_MODEL, RUNTIME_ADAPTERS, type RuntimeAdapter } from './adapters.ts';
import { asModuleUrl, claudeInstall, claudeLoginCommand, CLAUDE_MISSING, type ClaudeComponent, type ClaudeModule, installedByHand, loadClaudeModule } from '../claude-component.ts';
import { checkClaudeLogin, CLAUDE_SUBSCRIPTION_MODELS, CLAUDE_SUBSCRIPTION_NPM } from '../claude-subscription.ts';
import { type DetectOptions, detectLocalServers, localBaseURL, localModelDefs, type LocalServer } from './local-models.ts';
import { locateRuntime, type RuntimeLaunch } from './locate.ts';
import { ManagedRuntimes, type NpmRunner } from './managed.ts';

/** A CLI agent's own window is managed by the CLI; this is what Mimi plans compaction around. */
const CLI_CONTEXT_LIMIT = 200_000;

export interface RuntimeServiceOptions {
  /** Where managed installs live (`user/data/runtimes`). */
  dir: string;
  /** The folder a CLI starts in when the caller names none. */
  cwd: () => string;
  env?: NodeJS.ProcessEnv;
  npm?: NpmRunner;
  fetchFn?: DetectOptions['fetchFn'];
  /** Where a hand-installed Claude component is, or null. Tests replace the lookup. */
  claudeByHand?: () => string | null;
}

/** The provider file entry a connected runtime or local server is stored as. */
export interface RuntimeProvider {
  id: string;
  def: ProviderDef;
  models: string[];
}

/** Finds, installs and runs the agent CLIs, and detects model servers on this machine. */
export class RuntimeService {
  readonly managed: ManagedRuntimes;
  private readonly options: RuntimeServiceOptions;

  constructor(options: RuntimeServiceOptions) {
    this.options = options;
    this.managed = new ManagedRuntimes(options.dir, options.npm);
  }

  private get env(): NodeJS.ProcessEnv {
    return this.options.env ?? process.env;
  }

  adapter(id: string): RuntimeAdapter {
    if (id === CLAUDE_PLAN_COMPONENT.id || id === CLAUDE_PLAN_COMPONENT.providerId) return CLAUDE_PLAN_COMPONENT;
    const adapter = adapterById(id) ?? adapterByProvider(id);
    if (!adapter) throw new Error(`Unknown runtime "${id}". Known: ${RUNTIME_ADAPTERS.map((entry) => entry.id).join(', ')}.`);
    return adapter;
  }

  locate(adapter: RuntimeAdapter): RuntimeLaunch | null {
    return locateRuntime(adapter, { env: this.env, managedDir: this.managed.dir });
  }

  private mustLocate(adapter: RuntimeAdapter): RuntimeLaunch {
    const launch = this.locate(adapter);
    if (!launch) {
      throw new Error(`E-CONFIG: ${adapter.name} is not installed on the machine that runs Mimi. Install it from Settings → runtimes, run "${adapter.installHint}", or set ${adapter.pathEnv}.`);
    }
    return launch;
  }

  /** The Claude plan component: what Mimi installed, else a copy installed by hand, else null. */
  claudeComponent(): ClaudeComponent | null {
    const managed = this.managed.installedVersion(CLAUDE_PLAN_COMPONENT);
    const install = managed ? claudeInstall(path.join(this.managed.dir, CLAUDE_PLAN_COMPONENT.id, managed)) : null;
    if (install) return { source: 'managed', module: asModuleUrl(install.module), program: install.program };
    const byHand = (this.options.claudeByHand ?? installedByHand)();
    return byHand ? { source: 'system', module: byHand } : null;
  }

  claudeProvider(): Promise<ClaudeModule> {
    return loadClaudeModule(this.claudeComponent());
  }

  /** Whether "install and connect" can go straight to connecting. */
  ready(adapter: RuntimeAdapter): boolean {
    const managed = this.managed.installedVersion(adapter);
    if (managed && adapter.managed && managed !== adapter.managed.version) return false;
    return adapter.library ? this.claudeComponent() !== null : this.locate(adapter) !== null;
  }

  private claudeView(connected: boolean): RuntimeView {
    const adapter = CLAUDE_PLAN_COMPONENT;
    const found = this.claudeComponent();
    const managedVersion = this.managed.installedVersion(adapter);
    return {
      id: adapter.id,
      providerId: adapter.providerId,
      name: adapter.name,
      installed: found !== null,
      ...(found ? { source: found.source, path: found.program ?? fileURLToPath(found.module) } : {}),
      ...(managedVersion ? { managedVersion } : {}),
      pinnedVersion: adapter.managed!.version,
      canInstall: true,
      updateAvailable: Boolean(managedVersion && managedVersion !== adapter.managed!.version),
      busy: this.managed.isBusy(adapter),
      connected,
      pathEnv: adapter.pathEnv,
      loginHint: found?.program ? `ล็อกอินครั้งเดียวบนเครื่องที่รัน Mimi: ${claudeLoginCommand(found.program)}` : adapter.loginHint,
      installHint: adapter.installHint,
    };
  }

  /** What the settings screen shows. `connected` tells which providers are saved. */
  views(connected: (providerId: string) => boolean): RuntimeView[] {
    const clis = RUNTIME_ADAPTERS.map((adapter): RuntimeView => {
      let launch: RuntimeLaunch | null = null;
      let problem: string | undefined;
      try {
        launch = this.locate(adapter);
      } catch (error) {
        problem = (error as Error).message;
      }
      const managedVersion = this.managed.installedVersion(adapter);
      return {
        id: adapter.id,
        providerId: adapter.providerId,
        name: adapter.name,
        installed: launch !== null,
        ...(launch ? { source: launch.source, path: launch.path } : {}),
        ...(managedVersion ? { managedVersion } : {}),
        ...(adapter.managed ? { pinnedVersion: adapter.managed.version } : {}),
        canInstall: Boolean(adapter.managed),
        updateAvailable: Boolean(managedVersion && adapter.managed && managedVersion !== adapter.managed.version),
        busy: this.managed.isBusy(adapter),
        connected: connected(adapter.providerId),
        pathEnv: adapter.pathEnv,
        loginHint: adapter.loginHint,
        installHint: adapter.installHint,
        ...(problem ? { problem } : {}),
      };
    });
    return [this.claudeView(connected(CLAUDE_PLAN_COMPONENT.providerId)), ...clis];
  }

  /** Starts the CLI to prove it works and is signed in, and returns the provider to save. */
  async connect(id: string): Promise<RuntimeProvider> {
    const adapter = this.adapter(id);
    if (adapter.library) {
      // Uses the Claude Code login on this machine: no key and no URL to store.
      const component = this.claudeComponent();
      if (!component) throw new Error(CLAUDE_MISSING);
      await checkClaudeLogin(this.env, component.program);
      return {
        id: adapter.providerId,
        def: { name: 'Claude (plan)', npm: CLAUDE_SUBSCRIPTION_NPM, models: CLAUDE_SUBSCRIPTION_MODELS },
        models: Object.keys(CLAUDE_SUBSCRIPTION_MODELS),
      };
    }
    const cwd = this.options.cwd();
    fs.mkdirSync(cwd, { recursive: true });
    const probe = await probeRuntime(adapter, this.mustLocate(adapter), cwd, this.env);
    const models = [{ value: CLI_DEFAULT_MODEL, name: 'ค่าเริ่มต้นของ CLI' }, ...probe.models.filter((model) => model.value !== CLI_DEFAULT_MODEL && !/\s/.test(model.value))];
    return {
      id: adapter.providerId,
      def: {
        name: adapter.name,
        npm: ACP_RUNTIME_NPM,
        env: [],
        models: Object.fromEntries(models.map((model) => [model.value, { name: model.name, tool_call: true, limit: { context: CLI_CONTEXT_LIMIT } }])),
      },
      models: models.map((model) => model.value),
    };
  }

  /** A runtime's model for one call. Without `turn` it can only write text. */
  model(providerId: string, modelId: string, turn?: RuntimeTurn, cwd?: string): LanguageModel {
    const adapter = this.adapter(providerId);
    return createAcpModel({
      adapter,
      modelId,
      env: this.env,
      launch: () => this.mustLocate(adapter),
      cwd: () => {
        const folder = cwd ?? this.options.cwd();
        fs.mkdirSync(folder, { recursive: true });
        return folder;
      },
      ...(turn ? { turn } : {}),
    });
  }

  detectLocal(): Promise<LocalServer[]> {
    return detectLocalServers({ env: this.env, ...(this.options.fetchFn ? { fetchFn: this.options.fetchFn } : {}) });
  }

  localBaseURL(id: LocalServer['id']): string {
    return localBaseURL(id, this.env);
  }

  localViews(servers: LocalServer[], savedModels: (providerId: string) => string[] | undefined): LocalServerView[] {
    return servers.map((server) => {
      const saved = savedModels(server.id);
      return {
        id: server.id,
        name: server.name,
        baseURL: server.baseURL,
        running: server.running,
        models: server.models.map((model) => model.id),
        connected: saved !== undefined,
        changed: saved !== undefined && server.running && saved.join('\n') !== server.models.map((model) => model.id).join('\n'),
      };
    });
  }

  /** The provider to save for a local server that is running now. */
  async localProvider(id: string): Promise<RuntimeProvider> {
    const server = (await this.detectLocal()).find((entry) => entry.id === id);
    if (!server) throw new Error(`Unknown local model server "${id}".`);
    if (!server.running) throw new Error(`E-NETWORK: ${server.name} is not answering at ${server.baseURL} on the machine that runs Mimi. Start it, then try again.`);
    if (server.models.length === 0) throw new Error(`${server.name} is running but has no chat model. Download one, then try again.`);
    return {
      id: server.id,
      def: { name: server.name, npm: '@ai-sdk/openai-compatible', api: server.baseURL, env: [], models: localModelDefs(server.models) },
      models: server.models.map((model) => model.id),
    };
  }
}
