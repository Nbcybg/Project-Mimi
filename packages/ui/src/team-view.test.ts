import assert from 'node:assert/strict';
import { test } from 'node:test';
import '../team-view.js';

interface TeamView {
  buildTeamTree(tasks: Array<{ id: number; parentId: number | null }>): Array<{ task: { id: number }; children: Array<{ task: { id: number } }> }>;
  taskLine(task: Record<string, unknown>): string;
  objectionText(event: Record<string, unknown>): string;
  modelSwitchText(event: Record<string, unknown>): string;
}

const view = (globalThis as unknown as { MimiTeamView: TeamView }).MimiTeamView;

test('team view: tasks become a parent/child tree in board order', () => {
  const tree = view.buildTeamTree([
    { id: 1, parentId: null },
    { id: 2, parentId: 1 },
    { id: 3, parentId: 2 },
    { id: 4, parentId: null },
  ]);
  assert.deepEqual(tree.map((node) => node.task.id), [1, 4]);
  assert.equal(tree[0]!.children[0]!.task.id, 2);
  assert.equal(tree[0]!.children[0]!.children[0]!.task.id, 3);
});

test('team view: the task line names status, owner, assignee and budget', () => {
  const line = view.taskLine({ title: 'เช็กวันลา', status: 'awaiting_user', owner: 'mimi', assignee: 'tim', tokens: 120, budgetTokens: 500 });
  assert.equal(line, 'เช็กวันลา — รอคุณยืนยัน · mimi → tim · 120/500 tokens');
});

test('team view: an objection shows the reason and its evidence', () => {
  assert.equal(
    view.objectionText({ by: 'tim', to: 'mimi', reason: 'Leave quota exceeded', evidence: '12 of 15 days used' }),
    'คัดค้านจาก tim ถึง mimi: Leave quota exceeded\nหลักฐาน: 12 of 15 days used',
  );
});

test('team view: a model switch is visible in the chat', () => {
  assert.equal(
    view.modelSwitchText({ from: 'test/chat', to: 'test/backup', code: 'E-RATE-429', reason: 'Rate limit reached' }),
    'สลับโมเดล test/chat → test/backup (E-RATE-429): Rate limit reached',
  );
});
