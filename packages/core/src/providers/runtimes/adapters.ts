/**
 * Agent runtimes: command-line agents that speak the Agent Client Protocol (ACP) over stdio.
 * Each one is offered to Mimi as a provider (`gemini-cli/default`, `codex-acp/<model>`), so an
 * agent chooses its runtime the same way it chooses a model. The CLI uses the user's own login
 * or key; Mimi stores neither.
 *
 * Launch arguments come from each project's documentation (checked 2026-11-30). The one that
 * its README does not spell out is `claude-agent-acp`, which is started with no arguments.
 * Versions are the ones published on the npm registry that day; change `version` to move a pin.
 */

/** The `npm` value of a provider that is an ACP runtime; no SDK package of that name exists. */
export const ACP_RUNTIME_NPM = 'mimi:acp';

/** The model id that leaves the choice to the CLI's own settings. */
export const CLI_DEFAULT_MODEL = 'default';

export interface RuntimeAdapter {
  id: string;
  /** The provider id models of this runtime are referred to by. */
  providerId: string;
  name: string;
  /** Command name looked up on PATH. */
  bin: string;
  /** Arguments that put the CLI into ACP mode on stdio. */
  args: string[];
  /** Environment variable that names the executable and beats every other way of finding it. */
  pathEnv: string;
  /** The npm package Mimi can install and pin for the user; absent when the CLI is not on npm. */
  managed?: { pkg: string; version: string };
  /** Environment variables the CLI may need; every other secret is kept from it. */
  keyEnv: string[];
  /** What the user does once, in a terminal, to sign the CLI in. */
  loginHint: string;
  installHint: string;
  /** Not a command-line agent: a package Mimi loads (the Claude plan component). */
  library?: boolean;
}

/**
 * What the "Claude plan" provider needs and Mimi does not ship (providers/claude-component.ts). It
 * is installed, updated and removed like a runtime; `version` pins the package, which in turn pins
 * Anthropic's SDK.
 */
export const CLAUDE_PLAN_COMPONENT: RuntimeAdapter = {
  id: 'claude-plan',
  providerId: 'claude-subscription',
  name: 'Claude แบบรายเดือน (Claude Agent SDK)',
  bin: 'claude',
  args: [],
  pathEnv: '',
  managed: { pkg: 'ai-sdk-provider-claude-code', version: '4.4.1' },
  keyEnv: [],
  loginHint: 'หลังติดตั้ง ล็อกอินหนึ่งครั้งด้วยคำสั่ง claude auth login บนเครื่องที่รัน Mimi (เซิร์ฟเวอร์: ตั้ง CLAUDE_CODE_OAUTH_TOKEN)',
  installHint: 'ซอฟต์แวร์ของ Anthropic (ไม่ใช่โอเพนซอร์ส ใช้ตามเงื่อนไขของ Anthropic) ดาวน์โหลดจาก npm ใช้พื้นที่ราว 300 MB',
  library: true,
};

export const RUNTIME_ADAPTERS: readonly RuntimeAdapter[] = [
  {
    id: 'claude',
    providerId: 'claude-acp',
    name: 'Claude Agent (ACP)',
    bin: 'claude-agent-acp',
    args: [],
    pathEnv: 'MIMI_CLAUDE_ACP_PATH',
    managed: { pkg: '@agentclientprotocol/claude-agent-acp', version: '0.113.0' },
    keyEnv: ['ANTHROPIC_API_KEY', 'ANTHROPIC_AUTH_TOKEN', 'ANTHROPIC_BASE_URL', 'CLAUDE_CODE_OAUTH_TOKEN', 'CLAUDE_CODE_EXECUTABLE'],
    loginHint: 'ล็อกอิน Claude ในเครื่องที่รัน Mimi: claude auth login (เซิร์ฟเวอร์: ตั้ง CLAUDE_CODE_OAUTH_TOKEN)',
    installHint: 'npm install -g @agentclientprotocol/claude-agent-acp',
  },
  {
    id: 'codex',
    providerId: 'codex-acp',
    name: 'Codex (ACP)',
    bin: 'codex-acp',
    args: [],
    pathEnv: 'MIMI_CODEX_ACP_PATH',
    managed: { pkg: '@agentclientprotocol/codex-acp', version: '2.12.1' },
    keyEnv: ['CODEX_API_KEY', 'OPENAI_API_KEY', 'CODEX_PATH', 'CODEX_CONFIG', 'MODEL_PROVIDER', 'INITIAL_AGENT_MODE', 'NO_BROWSER'],
    loginHint: 'ล็อกอิน ChatGPT ผ่าน Codex หรือตั้ง CODEX_API_KEY / OPENAI_API_KEY บนเครื่องที่รัน Mimi',
    installHint: 'npm install -g @agentclientprotocol/codex-acp',
  },
  {
    id: 'gemini',
    providerId: 'gemini-cli',
    name: 'Gemini CLI',
    bin: 'gemini',
    args: ['--acp'],
    pathEnv: 'MIMI_GEMINI_PATH',
    managed: { pkg: '@google/gemini-cli', version: '0.71.1' },
    keyEnv: ['GEMINI_API_KEY', 'GOOGLE_API_KEY', 'GOOGLE_GENAI_USE_VERTEXAI', 'GOOGLE_CLOUD_PROJECT', 'GOOGLE_APPLICATION_CREDENTIALS'],
    loginHint: 'รัน gemini หนึ่งครั้งเพื่อล็อกอิน หรือตั้ง GEMINI_API_KEY บนเครื่องที่รัน Mimi',
    installHint: 'npm install -g @google/gemini-cli',
  },
  {
    id: 'opencode',
    providerId: 'opencode-cli',
    name: 'opencode',
    bin: 'opencode',
    args: ['acp'],
    pathEnv: 'MIMI_OPENCODE_PATH',
    managed: { pkg: 'opencode-ai', version: '1.19.6' },
    keyEnv: ['ANTHROPIC_API_KEY', 'OPENAI_API_KEY', 'GEMINI_API_KEY', 'OPENROUTER_API_KEY', 'OPENCODE_API_KEY', 'OPENCODE_CONFIG'],
    loginHint: 'รัน opencode auth login บนเครื่องที่รัน Mimi',
    installHint: 'npm install -g opencode-ai',
  },
  {
    id: 'qwen',
    providerId: 'qwen-cli',
    name: 'Qwen Code',
    bin: 'qwen',
    args: ['--acp'],
    pathEnv: 'MIMI_QWEN_PATH',
    managed: { pkg: '@qwen-code/qwen-code', version: '0.29.1' },
    keyEnv: ['OPENAI_API_KEY', 'OPENAI_BASE_URL', 'OPENAI_MODEL', 'DASHSCOPE_API_KEY'],
    loginHint: 'รัน qwen แล้วพิมพ์ /auth บนเครื่องที่รัน Mimi',
    installHint: 'npm install -g @qwen-code/qwen-code',
  },
  {
    id: 'copilot',
    providerId: 'copilot-cli',
    name: 'GitHub Copilot CLI',
    bin: 'copilot',
    args: ['--acp', '--stdio'],
    pathEnv: 'MIMI_COPILOT_PATH',
    managed: { pkg: '@github/copilot', version: '1.0.117' },
    keyEnv: ['GH_TOKEN', 'GITHUB_TOKEN', 'COPILOT_GITHUB_TOKEN'],
    loginHint: 'รัน copilot แล้วพิมพ์ /login บนเครื่องที่รัน Mimi',
    installHint: 'npm install -g @github/copilot',
  },
  {
    id: 'goose',
    providerId: 'goose-cli',
    name: 'goose',
    bin: 'goose',
    args: ['acp'],
    pathEnv: 'MIMI_GOOSE_PATH',
    keyEnv: ['GOOSE_PROVIDER', 'GOOSE_MODEL', 'ANTHROPIC_API_KEY', 'OPENAI_API_KEY', 'GOOGLE_API_KEY', 'OPENROUTER_API_KEY'],
    loginHint: 'ตั้งค่าโมเดลของ goose บนเครื่องที่รัน Mimi (goose configure)',
    installHint: 'ติดตั้งจาก https://github.com/aaif-goose/goose แล้วตั้ง MIMI_GOOSE_PATH ถ้าไม่อยู่ใน PATH',
  },
  {
    // Google AI Ultra through Antigravity's own CLI: `agy acp` is Google's documented ACP
    // server. There is no official npm package to pin (`agy` installs from Google's own
    // installer), so like goose it is found on PATH / MIMI_ANTIGRAVITY_PATH and
    // `runtime-install {connect: true}` connects it when it is already there.
    id: 'antigravity-cli',
    providerId: 'antigravity',
    name: 'Google AI Ultra (Antigravity)',
    bin: 'agy',
    args: ['acp'],
    pathEnv: 'MIMI_ANTIGRAVITY_PATH',
    keyEnv: ['GEMINI_API_KEY', 'GOOGLE_API_KEY'],
    loginHint: 'ล็อกอินบัญชี Google ส่วนตัวที่มี AI Ultra บนเครื่องที่รัน Mimi: agy acp --login',
    installHint: 'ติดตั้ง Antigravity CLI จาก https://antigravity.google/docs/cli/install แล้วตั้ง MIMI_ANTIGRAVITY_PATH ถ้าไม่อยู่ใน PATH',
  },
];

export function isAcpRuntime(npm: string): boolean {
  return npm === ACP_RUNTIME_NPM;
}

export function adapterById(id: string): RuntimeAdapter | undefined {
  return RUNTIME_ADAPTERS.find((adapter) => adapter.id === id);
}

export function adapterByProvider(providerId: string): RuntimeAdapter | undefined {
  return RUNTIME_ADAPTERS.find((adapter) => adapter.providerId === providerId);
}

/** Names that look like credentials. */
const SECRET_NAME = /(_|^)(TOKEN|SECRET|PASSWORD|PASSWD|API_KEY|APIKEY|PRIVATE_KEY|CREDENTIALS?|COOKIE)(_|$)/i;

/**
 * The environment a runtime starts with: the machine's own, minus Mimi's settings (the core's
 * password among them) and minus every credential this CLI has no use for.
 */
export function runtimeEnv(adapter: RuntimeAdapter, env: NodeJS.ProcessEnv): NodeJS.ProcessEnv {
  const allowed = new Set(adapter.keyEnv.map((name) => name.toUpperCase()));
  const out: NodeJS.ProcessEnv = {};
  for (const [name, value] of Object.entries(env)) {
    const upper = name.toUpperCase();
    if (upper.startsWith('MIMI_')) continue;
    if (SECRET_NAME.test(upper) && !allowed.has(upper)) continue;
    out[name] = value;
  }
  return out;
}
