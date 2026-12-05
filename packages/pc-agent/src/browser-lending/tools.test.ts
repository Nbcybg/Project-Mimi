import assert from 'node:assert/strict';
import { test } from 'node:test';
import { defineTool, isAlwaysAskTool } from '@mimi/shared';
import { z } from 'zod';
import { ToolRegistry, shellConflict } from '../../../../packages/core/src/tools/registry.ts';
import { browserBorrowTools } from './tools.ts';

test('borrowed-browser tools are separate, always-ask, and cannot share an agent with a shell', () => {
  assert.equal(browserBorrowTools.length, 8);
  const registry = new ToolRegistry();
  registry.register(...browserBorrowTools);
  for (const name of registry.names()) {
    const tool = registry.get(name)!;
    assert.match(name, /^browser_borrow_/);
    assert.equal(tool.target, 'pc');
    assert.equal(tool.alwaysAsk, true);
    assert.equal(tool.untrustedInput, true);
    assert.equal(tool.allowWithShell, undefined, 'a lent browser is stricter than the agent-owned one');
    assert.equal(isAlwaysAskTool(name), true, 'the permission gate knows the name too');
  }
  const shell = defineTool({ name: 'run_shell', description: 'fake', risk: 'shell', target: 'pc', inputSchema: z.object({}), summarize: () => 'shell', execute: async () => '' });
  assert.ok(shellConflict([...browserBorrowTools, shell]));
  registry.register(shell);
  assert.throws(() => registry.select(['browser_borrow_snapshot', 'run_shell']), /shell/);
});
