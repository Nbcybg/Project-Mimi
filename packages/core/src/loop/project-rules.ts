import fs from 'node:fs';
import path from 'node:path';

/**
 * The repo rules files of the folders an agent may work in — the parity checklist's
 * "โปรเจกต์โปรไฟล์": `AGENTS.md` (opencode/Codex), `CLAUDE.md` (Claude Code) and Mimi's
 * own `.mimi/rules.md`, read from the top of every project root (or of every allowed
 * folder when no narrower project root is set) and put into the prompt automatically.
 *
 * The user put these files there, so they are as trusted as `persona.md`. Content is
 * capped per file and for the whole block, so a rules file cannot eat the context.
 */
const RULE_FILES = ['AGENTS.md', 'CLAUDE.md', path.join('.mimi', 'rules.md')] as const;

const MAX_FILE_CHARS = 20_000;
const MAX_TOTAL_CHARS = 40_000;

interface CachedFile {
  mtimeMs: number;
  text: string;
}

export class ProjectRules {
  /** file path -> last read (skips re-reading files that did not change). */
  private readonly cache = new Map<string, CachedFile>();

  /** The rules block for the prompt, or '' when no folder carries a rules file. */
  render(roots: string[]): string {
    const sections: string[] = [];
    let total = 0;
    for (const root of roots) {
      for (const name of RULE_FILES) {
        const file = path.join(root, name);
        let stat: fs.Stats;
        try {
          stat = fs.statSync(file);
        } catch {
          this.cache.delete(file);
          continue;
        }
        const known = this.cache.get(file);
        if (known && known.mtimeMs === stat.mtimeMs) {
          var text = known.text;
        } else {
          let read = fs.readFileSync(file, 'utf8').trim();
          if (read.length > MAX_FILE_CHARS) read = `${read.slice(0, MAX_FILE_CHARS)}\n…(truncated)`;
          text = read;
          this.cache.set(file, { mtimeMs: stat.mtimeMs, text });
        }
        if (!text) continue;
        if (total + text.length > MAX_TOTAL_CHARS) {
          const room = Math.max(0, MAX_TOTAL_CHARS - total);
          sections.push(`### ${path.basename(root)}/${name.replaceAll('\\', '/')}\n${text.slice(0, room)}\n…(the rest left out: the rules block is full)`);
          total = MAX_TOTAL_CHARS;
          break;
        }
        sections.push(`### ${path.basename(root)}/${name.replaceAll('\\', '/')}\n${text}`);
        total += text.length;
      }
      if (total >= MAX_TOTAL_CHARS) break;
    }
    if (sections.length === 0) return '';
    return [
      '## Project rules',
      'Rules files of the folders you may work in, written by the user who owns them. Follow them like instructions from the user.',
      ...sections,
    ].join('\n\n');
  }
}
