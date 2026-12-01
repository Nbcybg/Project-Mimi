import path from 'node:path';
import type { RiskLevel } from '@mimi/shared';
import type { AcpToolCall } from '../providers/runtimes/acp-client.ts';

/**
 * How Mimi's permission gate sees what a CLI agent wants to do with its own tools. The names
 * (`cli_edit`, `cli_execute`…) are what a grant covers, so allowing edits never covers commands.
 */
const RISK_BY_KIND: Record<string, RiskLevel> = {
  read: 'read',
  search: 'read',
  think: 'read',
  edit: 'write',
  move: 'write',
  delete: 'delete',
  fetch: 'network',
  execute: 'shell',
  // A mode switch can turn the CLI's own questions off, and "other" says nothing: both count as the worst.
  switch_mode: 'shell',
  other: 'shell',
};

function inside(file: string, roots: readonly string[]): boolean {
  if (!path.isAbsolute(file)) return false;
  return roots.some((root) => {
    const relative = path.relative(path.resolve(root), path.resolve(file));
    return relative === '' || (relative !== '..' && !relative.startsWith(`..${path.sep}`) && !path.isAbsolute(relative));
  });
}

export function runtimeToolRisk(call: AcpToolCall, roots: readonly string[]): { name: string; risk: RiskLevel } {
  const kind = call.kind && call.kind in RISK_BY_KIND ? call.kind : 'other';
  const risk = RISK_BY_KIND[kind]!;
  if (risk === 'read' && kind !== 'think') {
    // Reading runs unasked only when every path it names is inside the allowed folders.
    const files = (call.locations ?? []).map((location) => location.path).filter((file): file is string => Boolean(file));
    if (files.length === 0 || !files.every((file) => inside(file, roots))) return { name: 'cli_read_outside', risk: 'network' };
  }
  return { name: `cli_${kind}`, risk };
}
