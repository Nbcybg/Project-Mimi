// The "Claude plan" provider runs on Anthropic's Claude Agent SDK and its `claude` program, through
// `ai-sdk-provider-claude-code`. The SDK and the program are proprietary, so Mimi does not ship them:
// the user installs them on the machine that runs Mimi (one click in the app, ManagedRuntimes), or
// by hand with npm.

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

export const CLAUDE_PACKAGE = 'ai-sdk-provider-claude-code';

/** What Mimi uses of the package. */
export interface ClaudeModule {
  createClaudeCode(settings?: Record<string, unknown>): (modelId: string) => unknown;
  createAiSdkMcpServer(name: string, tools: never): unknown;
}

export interface ClaudeComponent {
  /** `managed`: installed by Mimi; `system`: installed by hand where Node finds packages. */
  source: 'managed' | 'system';
  /** The module to import, as a file URL. */
  module: string;
  /** The `claude` program that came with a managed install. */
  program?: string;
}

const isFile = (file: string) => {
  try {
    return fs.statSync(file).isFile();
  } catch {
    return false;
  }
};

/** The `claude` program of this system under a `node_modules` folder, or null. */
function claudeProgram(modules: string, platform: NodeJS.Platform, arch: string): string | null {
  const file = platform === 'win32' ? 'claude.exe' : 'claude';
  // Linux has a package for each C library.
  for (const suffix of platform === 'linux' ? ['', '-musl'] : ['']) {
    const candidate = path.join(modules, '@anthropic-ai', `claude-agent-sdk-${platform}-${arch}${suffix}`, file);
    if (isFile(candidate)) return candidate;
  }
  return null;
}

/**
 * The module and program of a finished install in `installDir`, or null when either is missing: npm
 * can end well without the program (an optional dependency), and the first turn would then fail.
 */
export function claudeInstall(installDir: string, platform: NodeJS.Platform = process.platform, arch: string = process.arch): { module: string; program: string } | null {
  const root = path.join(installDir, 'node_modules', CLAUDE_PACKAGE);
  try {
    const manifest = JSON.parse(fs.readFileSync(path.join(root, 'package.json'), 'utf8')) as { main?: string; exports?: Record<string, string | { import?: string; default?: string }> };
    const main = manifest.exports?.['.'];
    const entry = typeof main === 'string' ? main : (main?.import ?? main?.default ?? manifest.main);
    if (!entry) return null;
    const module = path.resolve(root, entry);
    const program = claudeProgram(path.join(installDir, 'node_modules'), platform, arch);
    return module.startsWith(path.resolve(root) + path.sep) && isFile(module) && program ? { module, program } : null;
  } catch {
    return null;
  }
}

/** A copy installed by hand, found the way Node finds any package from here. */
export function installedByHand(): string | null {
  try {
    const url = import.meta.resolve(CLAUDE_PACKAGE);
    return isFile(fileURLToPath(url)) ? url : null;
  } catch {
    return null;
  }
}

export const asModuleUrl = (file: string) => pathToFileURL(file).href;

export const CLAUDE_MISSING =
  'E-CONFIG: ยังไม่ได้ติดตั้งส่วนประกอบ Claude บนเครื่องที่รัน Mimi (เป็นซอฟต์แวร์ของ Anthropic จึงไม่ได้แถมมากับ Mimi) · ' +
  'กด "ติดตั้งและเชื่อมต่อ Claude" ในหน้าผู้ให้บริการของแอป (ติดตั้งเอง: npm install -w @mimi/core ai-sdk-provider-claude-code)';

export async function loadClaudeModule(component: ClaudeComponent | null): Promise<ClaudeModule> {
  if (!component) throw new Error(CLAUDE_MISSING);
  return (await import(component.module)) as ClaudeModule;
}

/**
 * A reply that failed because nobody is signed in. The CLI says "Please run /login", which only
 * means something inside its own terminal, and a copy Mimi installed is not on PATH: say what to
 * run instead. Any other error is returned as it is.
 */
export function claudeSignInError(error: unknown, program: string | undefined): unknown {
  if ((error as { name?: unknown } | null)?.name !== 'AI_LoadAPIKeyError') return error;
  return new Error(
    `E-AUTH: Claude ยังไม่ได้ล็อกอิน หรือการล็อกอินหมดอายุ · รันคำสั่งนี้บนเครื่องที่รัน Mimi แล้วส่งข้อความใหม่: ${claudeLoginCommand(program)} ` +
      '(เซิร์ฟเวอร์ที่ใช้ CLAUDE_CODE_OAUTH_TOKEN: สร้าง token ใหม่ด้วย setup-token)',
    { cause: error },
  );
}

/** The command that signs in, as it can be pasted into a terminal on the machine that runs Mimi. */
export function claudeLoginCommand(program: string | undefined, platform: NodeJS.Platform = process.platform): string {
  if (!program) return 'claude auth login';
  // PowerShell needs `&` before a quoted program.
  return platform === 'win32' ? `& "${program}" auth login` : `'${program.replaceAll("'", "'\\''")}' auth login`;
}
