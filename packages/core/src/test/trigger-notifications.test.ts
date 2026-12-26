import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import type { Notification, WorkflowView } from '@mimi/shared';
import { makeTestCore, type TestCore } from './core-helpers.ts';
import { scriptedModel, textStep, toolStep } from './helpers.ts';

/** Gives the agent its tools (the agent files are read again on every run). */
function setAgent(target: TestCore, frontmatter: string) {
  fs.writeFileSync(path.join(target.root, 'user', 'agents', 'mimi', 'agent.md'), `---\nname: mimi\nmodel: test/mimi\n${frontmatter}\n---\nYou are Mimi.`);
}

/** Makes a trigger due without waiting for the clock. */
function makeDue(target: TestCore, id: number): void {
  target.core.db.prepare(`UPDATE triggers SET next_fire_at = '2000-01-01T00:00:00.000Z' WHERE id = ?`).run(id);
}

/** Records every live notification. */
function watch(target: TestCore): Notification[] {
  const notifications: Notification[] = [];
  target.core.listeners.notification = (notification) => notifications.push(notification);
  return notifications;
}

test('core: a trigger that fails still notifies, with the reason', async () => {
  const target = await makeTestCore();
  const notifications = watch(target);
  const trigger = target.core.triggers.create({
    kind: 'agent_task',
    title: 'Broken brief',
    text: 'Do it',
    fireAt: new Date(Date.now() + 3_600_000).toISOString(),
    agent: 'ghost',
  });
  makeDue(target, trigger.id);

  assert.equal(await target.core.scheduler.tick(), 1);

  assert.equal(notifications.length, 1);
  assert.equal(notifications[0]!.kind, 'task-result', 'a kind the clients show ("info" only reaches the inbox)');
  assert.equal(notifications[0]!.triggerId, trigger.id);
  assert.match(notifications[0]!.title, /Broken brief/);
  assert.match(notifications[0]!.body, /Unknown agent "ghost"/);
  assert.match(target.core.triggers.get(trigger.id)!.lastResult!, /^error: /);
  await target.cleanup();
});

test('core: a workflow trigger reports what its run did', async () => {
  const target = await makeTestCore();
  const notifications = watch(target);
  const view: WorkflowView = {
    name: 'morning',
    agent: 'mimi',
    title: 'Morning report',
    description: '',
    enabled: true,
    trigger: { pool: 'schedule', config: { cron: '0 8 * * *' } },
    webhook: null,
    nodes: [{ id: 'n1', type: 'chat', title: 'แจ้ง', config: { text: 'ประจำวันเสร็จแล้ว' }, links: { main: [] } }],
  };
  const workflow = target.core.workflows.save(view);
  target.core.syncWorkflowSchedule(workflow);
  const trigger = target.core.triggers.byWorkflow('mimi/morning')!;
  makeDue(target, trigger.id);

  await target.core.scheduler.tick();

  assert.equal(notifications.length, 1);
  assert.equal(notifications[0]!.kind, 'task-result');
  assert.equal(notifications[0]!.triggerId, trigger.id);
  assert.equal(notifications[0]!.title, 'workflow: Morning report');
  assert.ok(notifications[0]!.body.length > 0);
  await target.cleanup();
});

test('core: an agent task notifies once when the agent notified the user itself', async () => {
  const mimi = scriptedModel([toolStep('notify_user', { message: 'ทำเสร็จแล้ว' }), textStep('รายงานสั้น ๆ')]);
  const target = await makeTestCore({ models: { mimi } });
  setAgent(target, 'tools: [notify_user]');
  const notifications = watch(target);
  const trigger = target.core.triggers.create({
    kind: 'agent_task',
    title: 'งานเช้า',
    text: 'ทำรายงาน',
    fireAt: new Date(Date.now() + 3_600_000).toISOString(),
    agent: 'mimi',
  });
  makeDue(target, trigger.id);

  await target.core.scheduler.tick();

  assert.equal(notifications.length, 1, 'the agent\'s own notice, not a second task-result');
  assert.equal(notifications[0]!.kind, 'message');
  assert.equal(notifications[0]!.body, 'ทำเสร็จแล้ว');
  await target.cleanup();
});

test('core: an agent task still notifies when notify_user failed', async () => {
  // The message is empty, so the tool rejects it: the call alone must not count as "the user was told".
  const mimi = scriptedModel([toolStep('notify_user', { message: '' }), textStep('รายงานสั้น ๆ')]);
  const target = await makeTestCore({ models: { mimi } });
  setAgent(target, 'tools: [notify_user]');
  const notifications = watch(target);
  const trigger = target.core.triggers.create({
    kind: 'agent_task',
    title: 'งานเช้า',
    text: 'ทำรายงาน',
    fireAt: new Date(Date.now() + 3_600_000).toISOString(),
    agent: 'mimi',
  });
  makeDue(target, trigger.id);

  await target.core.scheduler.tick();

  assert.equal(notifications.length, 1);
  assert.equal(notifications[0]!.kind, 'task-result');
  assert.equal(notifications[0]!.body, 'รายงานสั้น ๆ');
  await target.cleanup();
});
