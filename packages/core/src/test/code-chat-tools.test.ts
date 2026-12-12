import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import { codeHarness } from './code-harness.ts';
import { MockLanguageModelV4 } from 'ai/test';
import { simulateReadableStream } from 'ai';
import { textStep, toolStep } from './helpers.ts';

/** A scripted model whose script is filled in after the harness exists (its paths are only known then). */
function playing() {
  const steps: ReturnType<typeof textStep>[] = [];
  let at = 0;
  const model = new MockLanguageModelV4({
    doStream: async () => ({ stream: simulateReadableStream({ chunks: steps[Math.min(at++, steps.length - 1)]! }) }),
  });
  return { model, steps };
}

test('Mimi saves PLAN.md on the PC of a remote core and starts a session there; the report comes back with a link', async () => {
  const { model: mimi, steps: mimiSteps } = playing();
  const { model: coder, steps: coderSteps } = playing();
  const app = await codeHarness({ mimi, models: { 'lab/coder': coder }, remote: true });
  try {
    const folder = path.join(app.allowed, 'animatic');
    mimiSteps.push(
      toolStep('code_status', {}, 's1'),
      toolStep('code_prepare_folder', { folder, plan_markdown: '# Animatic\n\n- must: timeline' }, 's2'),
      toolStep('code_start_session', { folder, title: 'Animatic', task: 'Read PLAN.md and write README.md', mode: 'build', model: 'lab/coder' }, 's3'),
      textStep('เริ่มแล้วค่ะ จะรายงานในแชตนี้'),
    );
    coderSteps.push(toolStep('write_file', { path: 'README.md', content: 'hello' }, 'c1'), textStep('เขียน README.md แล้ว'));

    const turn = await app.say('ทำโปรแกรม animatic ให้หน่อย');
    const status = turn.results.find((result) => result.name === 'code_status')!;
    assert.match(status.output, /Code runs on the user's PC/);
    assert.ok(status.output.includes(app.allowed), 'the folders of the PC, not of the core');
    // Each step that changes something was confirmed on its own card, which no grant covers.
    assert.deepEqual(turn.cards.map((card) => [card.tool, card.noGrant]), [['code_prepare_folder', true], ['code_start_session', true]]);
    assert.match(turn.cards[1]!.summary, /โหมด: build/);
    assert.match(turn.cards[1]!.summary, /lab\/coder/);
    assert.equal(fs.readFileSync(path.join(folder, 'PLAN.md'), 'utf8'), '# Animatic\n\n- must: timeline');
    // The card in the chat does not answer for the PC: making the folder asked there, and so did the session's write.
    await app.until(() => fs.existsSync(path.join(folder, 'README.md')) || undefined, 'README.md');
    assert.deepEqual(app.asked.map((request) => request.tool), ['folder_prepare', 'write_file']);

    const report = await app.until(
      () => app.inbox.find((reply) => reply.type === 'chat-changed' && reply.chatId === app.chatId),
      'the report',
    );
    assert.ok(report);
    await app.until(() => app.inbox.find((reply) => reply.type === 'code-turn-messages'), 'the end of the code turn');
    let messages = await app.chatMessages();
    for (let wait = 0; wait < 100 && !messages.some((message) => message.text.includes('เสร็จแล้ว')); wait++) {
      await new Promise((resolve) => setTimeout(resolve, 100));
      messages = await app.chatMessages();
    }
    const done = messages.find((message) => message.text.includes('รอบนี้เสร็จแล้ว'))!;
    assert.match(done.text, /\*\*Animatic\*\*/);
    assert.match(done.text, /> เขียน README\.md แล้ว/);
    assert.deepEqual(done.cards?.map((card) => card.type), ['code_report']);
    assert.equal((done.cards![0]!.data as { codeId: number }).codeId, 1);
    // The PC's own question was also reported, once.
    assert.equal(messages.filter((message) => message.text.includes('บนจอคอมพิวเตอร์')).length, 1);
  } finally {
    await app.stop();
  }
});

test('a chat cannot start a session in a looser mode than the owner allows, send to a bypass session, or act without the card', async () => {
  const { model: mimi, steps: mimiSteps } = playing();
  const app = await codeHarness({ mimi });
  try {
    const folder = path.join(app.allowed, 'shop');
    fs.mkdirSync(folder, { recursive: true });
    app.send({ type: 'settings-save', coding: { maxMode: 'plan' } });
    await app.frame('settings', (reply) => reply.settings.coding.maxMode === 'plan');
    app.send({ type: 'code-session-create', folder, mode: 'bypass', confirm: true });
    const mine = (await app.frame('code-session')).session;

    mimiSteps.push(
      toolStep('code_start_session', { folder, title: 't', task: 'x', mode: 'bypass' }, 'a'),
      toolStep('code_start_session', { folder, title: 't', task: 'x', mode: 'build' }, 'b'),
      toolStep('code_send', { session_id: mine.id, message: 'do it' }, 'c'),
      toolStep('code_prepare_folder', { folder: path.join(app.allowed, 'no'), plan_markdown: '#' }, 'd'),
      textStep('ok'),
    );
    const turn = await app.say('go', (tool) => tool !== 'code_prepare_folder');
    const outputs = turn.results.map((result) => [result.name, result.ok]);
    assert.deepEqual(outputs, [['code_start_session', false], ['code_start_session', false], ['code_send', false], ['code_prepare_folder', false]]);
    assert.match(turn.results[0]!.output, /InvalidToolInput/);
    assert.match(turn.results[1]!.output, /mode "plan" at most/);
    assert.match(turn.results[2]!.output, /bypass mode/);
    assert.ok(!fs.existsSync(path.join(app.allowed, 'no')), 'denied on the card: nothing was made');
    app.send({ type: 'code-sessions-list' });
    assert.equal((await app.frame('code-sessions', () => true, app.inbox.length - 1)).sessions.length, 1);
  } finally {
    await app.stop();
  }
});

test("code_status gives the owner's favourite models in their words, and asks for a choice when there are none", async () => {
  const { model: mimi, steps } = playing();
  const app = await codeHarness({ mimi });
  try {
    steps.push(toolStep('code_status', {}, 'a'), textStep('ใช้ตัวไหนดีคะ'), toolStep('code_status', {}, 'b'), textStep('เลือกได้แล้วค่ะ'));
    const none = await app.say('ใช้โมเดลไหนเขียนโค้ดดี');
    assert.match(none.results[0]!.output, /not marked any favourite models/);
    assert.match(none.results[0]!.output, /do not guess/);

    const from = app.inbox.length;
    app.send({ type: 'settings-save', coding: { models: [{ model: 'lab/nothing-like-it', effort: '', note: 'x' }] } });
    await app.frame('error', () => true, from);

    app.send({
      type: 'settings-save',
      coding: {
        models: [
          { model: 'lab/coder', effort: 'low', note: 'ถูก ใช้เขียนโค้ดเยอะ ๆ' },
          { model: 'lab/reviewer', effort: 'high', note: 'รอบคอบ\nใช้ตรวจงาน' },
        ],
      },
    });
    await app.frame('settings', (reply) => reply.settings.coding.models.length === 2, from);
    const some = await app.say('แล้วตอนนี้ล่ะ');
    const output = some.results[0]!.output;
    assert.match(output, /- lab\/coder · effort low · ถูก ใช้เขียนโค้ดเยอะ ๆ/);
    assert.match(output, /- lab\/reviewer · effort high · รอบคอบ ใช้ตรวจงาน/);
    assert.match(output, /ask the user instead of guessing/);
  } finally {
    await app.stop();
  }
});
