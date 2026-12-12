import fs from 'node:fs/promises';
import path from 'node:path';
import { defineTool } from '@mimi/shared';
import { z } from 'zod';
import { missingPathError, resolveAllowedPath } from './path-guard.ts';

const SKIPPED_FOLDERS = new Set(['node_modules', '.git', '.mimi-trash', '.mimi-organize', '.mimi-workspace']);
const MAX_FILE_BYTES = 512 * 1024;
const DEFAULT_MAX_RESULTS = 200;
const MAX_LINE_SNIPPET = 140;

/** `*.ts`, `src/**`, a bare extension; case-insensitive (grep's rule). */
function globRegExp(glob: string): RegExp {
  const normalized = glob.replaceAll('\\', '/');
  const escaped = normalized.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*\*/g, '\u0000').replace(/\*/g, '[^/]*').replace(/\?/g, '[^/]').replace(/\u0000/g, '.*');
  return new RegExp(`^${escaped}$`, 'i');
}

/**
 * One outline pattern: a kind and a regular expression whose first (or second) group is the
 * symbol's name. Line-based and deliberately cheap — this is the "code intelligence เบา ๆ"
 * of the parity checklist, a companion to grep, not a parser.
 */
interface SymbolPattern {
  kind: string;
  /** The group index that carries the name. */
  name: 1 | 2;
  re: RegExp;
}

const TS_PATTERNS: SymbolPattern[] = [
  { kind: 'class', name: 1, re: /^(?:export\s+)?(?:default\s+)?(?:abstract\s+)?class\s+([A-Za-z_$][\w$]*)/ },
  { kind: 'interface', name: 1, re: /^(?:export\s+)?(?:default\s+)?interface\s+([A-Za-z_$][\w$]*)/ },
  { kind: 'type', name: 1, re: /^(?:export\s+)?type\s+([A-Za-z_$][\w$]*)\s*[=<{]/ },
  { kind: 'function', name: 1, re: /^(?:export\s+)?(?:default\s+)?(?:async\s+)?function\s*\*?\s*([A-Za-z_$][\w$]*)/ },
  { kind: 'function', name: 1, re: /^(?:export\s+)?(?:const|let|var)\s+([A-Za-z_$][\w$]*)\s*(?::[^=]*)?=\s*(?:async\s+)?function\b/ },
  { kind: 'function', name: 1, re: /^(?:export\s+)?(?:const|let|var)\s+([A-Za-z_$][\w$]*)\s*(?::[^=]*)?=\s*(?:async\s+)?(?:\([^)]*\)|[A-Za-z_$][\w$]*)\s*=>/ },
  // Only members that say what they are (public/private/async/get/…): a bare `name(...) {` is
  // more often control flow than a method, and a wrong outline is worse than a short one.
  { kind: 'method', name: 1, re: /^\s+(?:(?:public|private|protected|readonly|static|override|abstract|async|get|set)\s+)+([A-Za-z_$][\w$]*)\s*(?:<[^>]*>)?\s*\(/ },
];

const PY_PATTERNS: SymbolPattern[] = [
  { kind: 'class', name: 1, re: /^class\s+([A-Za-z_]\w*)/ },
  { kind: 'function', name: 1, re: /^(?:async\s+)?def\s+([A-Za-z_]\w*)/ },
  { kind: 'method', name: 1, re: /^\s+(?:async\s+)?def\s+([A-Za-z_]\w*)/ },
];

const CS_PATTERNS: SymbolPattern[] = [
  { kind: 'class', name: 2, re: /^(?:\[[^\]]*\]\s*)?(?:(?:public|private|protected|internal|static|sealed|abstract|partial)\s+)*(class)\s+([A-Za-z_]\w*)/ },
  { kind: 'interface', name: 2, re: /^(?:\[[^\]]*\]\s*)?(?:(?:public|private|protected|internal|static|sealed|abstract|partial)\s+)*(interface)\s+([A-Za-z_]\w*)/ },
  { kind: 'record', name: 2, re: /^(?:\[[^\]]*\]\s*)?(?:(?:public|private|protected|internal|static|sealed|abstract|partial)\s+)*(record)\s+([A-Za-z_]\w*)/ },
  { kind: 'struct', name: 2, re: /^(?:\[[^\]]*\]\s*)?(?:(?:public|private|protected|internal|static|sealed|abstract|partial)\s+)*(struct)\s+([A-Za-z_]\w*)/ },
  { kind: 'enum', name: 2, re: /^(?:\[[^\]]*\]\s*)?(?:(?:public|private|protected|internal|static|sealed|abstract|partial)\s+)*(enum)\s+([A-Za-z_]\w*)/ },
  { kind: 'method', name: 1, re: /^\s+(?:(?:public|private|protected|internal|static|virtual|override|async|sealed|extern|new|partial)\s+)+(?:[\w<>,\s.?[\]]*\s+)?([A-Za-z_]\w*)\s*(?:<[^>]*>)?\s*\([^;{]*\)\s*(?:\{|=>)/ },
];

const GO_PATTERNS: SymbolPattern[] = [
  { kind: 'function', name: 1, re: /^func\s+([A-Za-z_]\w*)\s*\(/ },
  { kind: 'method', name: 1, re: /^func\s+\([^)]*\)\s+([A-Za-z_]\w*)/ },
  { kind: 'type', name: 1, re: /^type\s+([A-Za-z_]\w*)\s+(?:struct|interface)\b/ },
];

const JAVA_PATTERNS: SymbolPattern[] = [
  { kind: 'class', name: 2, re: /^(?:(?:public|private|protected|static|final|abstract|sealed|strictfp)\s+)*(class)\s+([A-Za-z_]\w*)/ },
  { kind: 'interface', name: 2, re: /^(?:(?:public|private|protected|static|final|abstract|sealed)\s+)*(interface)\s+([A-Za-z_]\w*)/ },
  { kind: 'enum', name: 2, re: /^(?:(?:public|private|protected|static|final|abstract|sealed)\s+)*(enum)\s+([A-Za-z_]\w*)/ },
  { kind: 'record', name: 2, re: /^(?:(?:public|private|protected|static|final|abstract|sealed)\s+)*(record)\s+([A-Za-z_]\w*)/ },
  { kind: 'method', name: 1, re: /^\s+(?:(?:public|private|protected|static|final|abstract|synchronized|native|default)\s+)+(?:[\w<>,\s.?[\]]*\s+)?([A-Za-z_]\w*)\s*(?:<[^>]*>)?\s*\([^;{]*\)\s*(?:\{|=>|throws)/ },
];

/** Extension -> the language's outline patterns. Files of an unknown language carry no symbols. */
const BY_EXTENSION: Record<string, SymbolPattern[]> = {
  ts: TS_PATTERNS, mts: TS_PATTERNS, cts: TS_PATTERNS, js: TS_PATTERNS, mjs: TS_PATTERNS, cjs: TS_PATTERNS,
  py: PY_PATTERNS, cs: CS_PATTERNS, go: GO_PATTERNS, java: JAVA_PATTERNS,
  // JSX runs the TS rules; the odd `.tsx`/`.jsx` extension list stays explicit.
  tsx: TS_PATTERNS, jsx: TS_PATTERNS,
};

export function patternsFor(file: string): SymbolPattern[] | undefined {
  const extension = path.extname(file).slice(1).toLowerCase();
  return BY_EXTENSION[extension];
}

interface SymbolHit {
  file: string;
  line: number;
  kind: string;
  name: string;
  snippet: string;
}

/**
 * The outline of one file's text: every line checked against its language's patterns. The raw
 * line is matched (a method lives on its indentation); the trimmed line is what is shown.
 */
export function outlineSymbols(file: string, text: string, patterns: SymbolPattern[]): SymbolHit[] {
  const hits: SymbolHit[] = [];
  for (const [index, raw] of text.split(/\r?\n/).entries()) {
    const snippet = raw.trim();
    if (!snippet || snippet.startsWith('//') || snippet.startsWith('*') || snippet.startsWith('/*') || snippet.startsWith('#!')) continue;
    for (const pattern of patterns) {
      const match = pattern.re.exec(raw);
      if (!match) continue;
      const name = match[pattern.name] ?? match[1];
      if (!name) break;
      hits.push({ file, line: index + 1, kind: pattern.kind, name, snippet: snippet.slice(0, MAX_LINE_SNIPPET) });
      break;
    }
  }
  return hits;
}

/**
 * `find_symbols`: the outline of a file or of a folder's code — classes, functions, methods and
 * types with file and line, like a small ctags next to `grep`. It never leaves the allowed
 * folders and only reads the languages it knows (TypeScript/JavaScript, Python, C#, Go, Java).
 */
export const findSymbolsTool = defineTool({
  name: 'find_symbols',
  description:
    'Outline the symbols of code (class, interface, function, method, type…) with file and line — one file, or every code file under a folder. Filter by name or kind. A light companion to grep for finding where something is defined. Knows TypeScript/JavaScript, Python, C#, Go and Java; skips node_modules and .git.',
  risk: 'read',
  target: 'pc',
  inputSchema: z.object({
    path: z.string().optional().describe('A file to outline, or a folder to scan; defaults to the working folder'),
    name: z.string().optional().describe('Only symbols whose name contains this (case-insensitive)'),
    kind: z.string().optional().describe('Only this kind: class, interface, function, method, type, record, struct, enum'),
    glob: z.string().optional().describe('When scanning a folder: only files whose path matches, e.g. *.ts or src/**'),
    max_results: z.number().int().min(1).max(1000).optional().describe('Default 200'),
    max_depth: z.number().int().min(1).max(20).optional().describe('Default 12'),
    max_file_bytes: z.number().int().min(1024).max(4 * 1024 * 1024).optional().describe('Default 512 KB'),
  }),
  summarize: (input) => `find symbols ${input.kind ? `${input.kind} ` : ''}${input.name ? `"${input.name}" ` : ''}in ${input.path ?? '.'}`,
  async execute(input, context) {
    const root = resolveAllowedPath(input.path ?? '.', context.allowedDirs);
    let stat;
    try {
      stat = await fs.stat(root);
    } catch (error) {
      throw missingPathError(error, root, context.allowedDirs);
    }
    const wanted = input.name?.trim().toLowerCase();
    const kind = input.kind?.trim().toLowerCase();
    const limit = input.max_results ?? DEFAULT_MAX_RESULTS;
    const include = input.glob?.trim() ? globRegExp(input.glob.trim()) : undefined;
    const hits: SymbolHit[] = [];
    const scannedFiles: string[] = [];
    let capped = false;

    const scanFile = async (full: string, relative: string): Promise<void> => {
      const patterns = patternsFor(full);
      if (!patterns) return;
      let buffer: Buffer;
      try {
        const fileStat = await fs.stat(full);
        if (fileStat.size > (input.max_file_bytes ?? MAX_FILE_BYTES)) return;
        buffer = await fs.readFile(full);
      } catch {
        return;
      }
      if (buffer.includes(0)) return;
      scannedFiles.push(relative);
      for (const hit of outlineSymbols(relative, buffer.toString('utf8'), patterns)) {
        if (wanted && !hit.name.toLowerCase().includes(wanted)) continue;
        if (kind && hit.kind !== kind) continue;
        hits.push(hit);
        if (hits.length >= limit) {
          capped = true;
          return;
        }
      }
    };

    if (stat.isFile()) {
      await scanFile(root, path.basename(root));
      if (scannedFiles.length === 0) {
        throw new Error(`"${input.path ?? '.'}" is not a code file find_symbols reads — it knows TypeScript/JavaScript, Python, C#, Go and Java.`);
      }
    } else {
      const maxDepth = input.max_depth ?? 12;
      const walk = async (dir: string, depth: number): Promise<void> => {
        if (capped || depth > maxDepth) return;
        let entries;
        try {
          entries = await fs.readdir(dir, { withFileTypes: true });
        } catch {
          return;
        }
        entries.sort((a, b) => a.name.localeCompare(b.name));
        for (const entry of entries) {
          if (capped) return;
          const full = path.join(dir, entry.name);
          if (entry.isDirectory()) {
            if (!SKIPPED_FOLDERS.has(entry.name) && !entry.name.startsWith('.')) await walk(full, depth + 1);
            continue;
          }
          if (!entry.isFile()) continue;
          const relative = path.relative(root, full).replaceAll('\\', '/');
          if (include && !include.test(relative) && !include.test(entry.name)) continue;
          await scanFile(full, relative);
        }
      };
      await walk(root, 1);
    }

    if (hits.length === 0) {
      return `No symbols${wanted ? ` named "${wanted}"` : ''}${kind ? ` of kind ${kind}` : ''} in ${scannedFiles.length} code file(s) under ${root}.`;
    }
    const lines = hits.map((hit) => `${hit.file}:${hit.line}: ${hit.kind} ${hit.name} — ${hit.snippet}`);
    return `${hits.length}${capped ? '+' : ''} symbol(s) in ${scannedFiles.length} code file(s) under ${root}:\n${lines.join('\n')}`;
  },
});
