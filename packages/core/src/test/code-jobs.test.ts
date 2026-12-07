import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import type { CodeJobView } from '@mimi/shared';
import { simulateReadableStream } from 'ai';
import { MockLanguageModelV4 } from 'ai/test';
import { errorSignature, section, verdictOf } from '../chat/code-jobs.ts';
import { codeHarness, type HarnessOptions } from './code-harness.ts';
import { textStep, toolStep } from './helpers.ts';

/** A scripted model whose script is filled in as the test goes; the last step repeats. */
function playing() {
  const steps: ReturnType<typeof textStep>[] = [];
  let at = 0;
  const model = new MockLanguageModelV4({
    doStream: async () => ({ stream: simulateReadableStream({ chunks: steps[Math.min(at++, steps.length - 1)]! }) }),
  });
  const restart = () => {
    steps.length = 0;
    at = 0;
  };
  return { model, steps, restart };
}

const REVIEW_OK = 'อ่านแล้ว ครบตามแผน\nHOW TO TEST:\nรัน node check.js\nNOT VERIFIED:\n- หน้าตาบนจอ\nVERDICT: PASS';

async function jobApp(options: Pick<HarnessOptions, 'say'> = {}) {
  const mimi = playing();
  const coder = playing();
  const reviewer = playing();
  const app = await codeHarness({ mimi: mimi.model, models: { 'lab/coder': coder.model, 'lab/reviewer': reviewer.model }, remote: true, ...options });
  const folder = path.join(app.allowed, 'animatic');
  const job = async (match: (job: CodeJobView) => boolean, from = 0) => (await app.frame('code-jobs', (reply) => !!reply.jobs[0] && match(reply.jobs[0]), from)).jobs[0]!;
  /** Mimi starts a job on a folder that already has its plan. */
  const startJob = async (input: Record<string, unknown> = {}) => {
    fs.mkdirSync(folder, { recursive: true });
    fs.writeFileSync(path.join(folder, 'PLAN.md'), '# Animatic');
    mimi.steps.push(
      toolStep('code_start_job', { folder, title: 'Animatic', brief: 'Build what PLAN.md says', checks: ['node check.js'], coder_model: 'lab/coder', reviewer_model: 'lab/reviewer', max_tokens: 200_000, ...input }, `j${mimi.steps.length}`),
      textStep('ไปตอบที่จอคอมค่ะ'),
    );
    return app.say('เริ่มได้เลย');
  };
  /** The chat once a message with these words is in it. */
  const chatWith = async (words: string) => {
    for (let wait = 0; wait < 150; wait++) {
      const messages = await app.chatMessages();
      if (messages.some((message) => message.text.includes(words))) return messages;
      await new Promise((resolve) => setTimeout(resolve, 100));
    }
    throw new Error(`no message with "${words}": ${(await app.chatMessages()).map((message) => message.text).join('\n---\n')}`);
  };
  const check = (content: string) => toolStep('write_file', { path: 'check.js', content }, `w${coder.steps.length}`);
  return { app, folder, mimi, coder, reviewer, job, startJob, chatWith, check };
}

const passing = "console.log('ok')";
const failing = (word: string) => `console.error('boom ${word}'); process.exit(1)`;
const slow = 'setTimeout(() => {}, 2500)';

test('reading the verdict, the headings and what makes two errors the same', () => {
  assert.equal(verdictOf('fine\nVERDICT: PASS'), 'pass');
  assert.equal(verdictOf('VERDICT: PASS\nlater\n**VERDICT:** FAIL'), 'fail');
  assert.equal(verdictOf('I think the verdict is pass'), undefined);
  assert.equal(section(REVIEW_OK, 'HOW TO TEST'), 'รัน node check.js');
  assert.equal(section(REVIEW_OK, 'NOT VERIFIED'), '- หน้าตาบนจอ');
  assert.equal(errorSignature('npm test', 'failed in 12ms at line 40'), errorSignature('npm test', 'failed in 9ms  at line 7'));
  assert.notEqual(errorSignature('npm test', 'boom alpha'), errorSignature('npm test', 'boom beta'));
});

test('the whole flow on a remote core: plan, one question on the PC, code, failed check, fix, review, report', async () => {
  const { app, folder, mimi, coder, reviewer, job, chatWith, check } = await jobApp();
  try {
    mimi.steps.push(toolStep('code_prepare_folder', { folder, plan_markdown: '# Animatic\n\n- must: timeline' }, 'm1'), textStep('บันทึกแผนแล้ว'));
    await app.say('ขอแผนก่อน');

    reviewer.steps.push(toolStep('plan_write', { title: 'tech', markdown: '# Tech plan\nPlain Node.' }, 'p1'), textStep('เขียนแผนเทคนิคแล้ว'));
    mimi.steps.push(toolStep('code_start_session', { folder, title: 'Plan', task: 'Write the technical plan', mode: 'plan', model: 'lab/reviewer' }, 'm2'), textStep('กำลังวางแผน'));
    await app.say('วางแผนเทคนิคเลย');
    await chatWith('รอบนี้เสร็จแล้ว');

    coder.steps.push(check(failing('first')), textStep('เขียนแล้ว\nSTATUS: DONE'));
    coder.steps.push(toolStep('write_file', { path: 'check.js', content: passing }, 'w-fix'), textStep('แก้แล้ว\nSTATUS: DONE'));
    // The reviewer tries to change a file first: a review cannot.
    reviewer.steps.push(toolStep('write_file', { path: 'sneaky.txt', content: 'x' }, 'r1'), textStep(REVIEW_OK));
    mimi.steps.push(
      toolStep('code_start_job', { folder, title: 'Animatic', brief: 'Build what PLAN.md says', plan_session_id: 1, checks: ['node check.js'], coder_model: 'lab/coder', reviewer_model: 'lab/reviewer', max_tokens: 200_000 }, 'm3'),
      textStep('ไปตอบที่จอคอมค่ะ'),
    );
    const turn = await app.say('เริ่มงานได้');
    assert.deepEqual(turn.cards.map((card) => [card.tool, card.noGrant]), [['code_start_job', true]]);
    assert.match(turn.cards[0]!.summary, /เพดาน: 200,000 token/);
    assert.match(turn.cards[0]!.summary, /node check\.js/);

    const done = await job((item) => item.state === 'done');
    assert.equal(done.round, 2);
    assert.ok(done.tokens > 0);
    // One question on the PC for the whole job, after the one for making the folder; nothing else was asked there.
    assert.deepEqual(app.asked.map((request) => request.tool), ['folder_prepare', 'job_open']);
    assert.equal(fs.readFileSync(path.join(folder, 'TECHPLAN.md'), 'utf8'), '# Tech plan\nPlain Node.');
    assert.equal(fs.readFileSync(path.join(folder, 'check.js'), 'utf8'), passing);
    assert.equal(fs.existsSync(path.join(folder, 'sneaky.txt')), false);
    const log = execFileSync('git', ['-C', folder, 'log', '--oneline'], { encoding: 'utf8' });
    assert.match(log, /Mimi job: round 1/);
    assert.match(log, /Mimi job: round 2/);

    const messages = await chatWith('งานเสร็จแล้ว');
    const finished = messages.find((message) => message.text.includes('งานเสร็จแล้ว'))!;
    assert.ok(finished.text.includes(folder));
    assert.match(finished.text, /รัน node check\.js/);
    assert.match(finished.text, /หน้าตาบนจอ/);
    assert.match(finished.text, /ยังไม่มีคนลองใช้งานจริง/);
    assert.deepEqual(finished.cards?.map((card) => card.type), ['code_report']);
    assert.ok(messages.some((message) => message.text.includes('รอบ 1: คำสั่งตรวจไม่ผ่าน')));
  } finally {
    await app.stop();
  }
});

test('the same error twice stops and asks; after the owner says go, three failed rounds stop it again', async () => {
  const { app, folder, mimi, coder, job, startJob, chatWith } = await jobApp();
  try {
    coder.steps.push(toolStep('write_file', { path: 'check.js', content: failing('same') }, 'a'), textStep('STATUS: DONE'), textStep('แก้แล้ว\nSTATUS: DONE'), textStep('STATUS: DONE'));
    await startJob();
    const first = await job((item) => item.state === 'paused');
    assert.equal(first.reason, 'same-error');
    assert.equal(first.round, 2);
    await chatWith('เจอ error เดิมซ้ำ');

    // Three different errors in a row.
    coder.restart();
    for (const word of ['alpha', 'beta', 'gamma']) coder.steps.push(toolStep('write_file', { path: 'check.js', content: failing(word) }, word), textStep('STATUS: DONE'));
    const from = app.inbox.length;
    mimi.steps.push(toolStep('code_resume_job', { job_id: first.id }, 'r'), textStep('ทำต่อแล้ว'));
    const turn = await app.say('ทำต่อ');
    assert.deepEqual(turn.cards.map((card) => card.tool), ['code_resume_job']);
    const second = await job((item) => item.state === 'paused', from);
    assert.equal(second.reason, 'three-failures');
    // The PC still held the grant: no second question.
    assert.deepEqual(app.asked.map((request) => request.tool), ['job_open']);
    assert.ok(fs.readFileSync(path.join(folder, 'check.js'), 'utf8').includes('gamma'));

    app.send({ type: 'code-job-stop', id: first.id });
    await job((item) => item.state === 'stopped', from);
  } finally {
    await app.stop();
  }
});

test('the token cap stops the job, and only more budget lets it go on', async () => {
  const { app, mimi, coder, reviewer, job, startJob, check } = await jobApp();
  try {
    coder.steps.push(check(passing), textStep('STATUS: CONTINUE', { input: 30_000 }), textStep('STATUS: DONE'));
    reviewer.steps.push(textStep(REVIEW_OK));
    await startJob({ max_tokens: 10_000 });
    const paused = await job((item) => item.state === 'paused');
    assert.equal(paused.reason, 'budget');
    mimi.steps.push(toolStep('code_resume_job', { job_id: paused.id }, 'r1'), textStep('ยังไม่ได้ค่ะ'));
    const refused = await app.say('ทำต่อ');
    assert.match(refused.results[0]!.output, /cap/);

    const from = app.inbox.length;
    app.send({ type: 'code-job-resume', id: paused.id, addTokens: 500_000 });
    const done = await job((item) => item.state === 'done', from);
    assert.equal(done.maxTokens, 510_000);
  } finally {
    await app.stop();
  }
});

test('a no on the PC screen runs nothing', async () => {
  const { app, folder, job, startJob } = await jobApp({ say: () => false });
  try {
    await startJob();
    const paused = await job((item) => item.state === 'paused');
    assert.equal(paused.reason, 'denied');
    assert.equal(fs.existsSync(path.join(folder, '.git')), false);
    assert.deepEqual(fs.readdirSync(folder), ['PLAN.md']);
  } finally {
    await app.stop();
  }
});

test('a PC that goes away pauses the job; with a new agent the owner says go and the PC asks again', async () => {
  const { app, folder, coder, reviewer, job, startJob, chatWith } = await jobApp();
  try {
    coder.steps.push(toolStep('write_file', { path: 'check.js', content: slow }, 'a'), textStep('STATUS: DONE'));
    reviewer.steps.push(textStep(REVIEW_OK));
    await startJob();
    await job((item) => item.phase === 'check' && item.state === 'running');
    let from = app.inbox.length;
    await app.stopPc();
    const paused = await job((item) => item.state === 'paused', from);
    assert.equal(paused.reason, 'pc-offline');

    from = app.inbox.length;
    await app.startPc();
    const gone = await job((item) => item.reason === 'permission-gone', from);
    assert.equal(gone.state, 'paused');
    // Nothing went up on the screen by itself.
    assert.equal(app.asked.length, 1);
    await chatWith('สิทธิ์ทำงานเองบนคอมพิวเตอร์หมดแล้ว');

    from = app.inbox.length;
    app.send({ type: 'code-job-resume', id: gone.id });
    await job((item) => item.state === 'done', from);
    assert.deepEqual(app.asked.map((request) => request.tool), ['job_open', 'job_open']);
    assert.ok(fs.existsSync(path.join(folder, '.git')));
  } finally {
    await app.stop();
  }
});

test('a job survives a restart of the core and carries on with the grant the PC still holds', async () => {
  const { app, coder, reviewer, job, startJob } = await jobApp();
  try {
    coder.steps.push(toolStep('write_file', { path: 'check.js', content: slow }, 'a'), textStep('STATUS: DONE'));
    reviewer.steps.push(textStep(REVIEW_OK));
    await startJob();
    const before = await job((item) => item.phase === 'check' && item.state === 'running');
    const from = app.inbox.length;
    await app.restartCore();
    const done = await job((item) => item.state === 'done', from);
    assert.equal(done.id, before.id);
    assert.deepEqual(app.asked.map((request) => request.tool), ['job_open']);
  } finally {
    await app.stop();
  }
});

test('the stop button on the PC stops the job', async () => {
  const { app, coder, job, startJob, chatWith } = await jobApp();
  try {
    coder.steps.push(toolStep('write_file', { path: 'check.js', content: slow }, 'a'), textStep('STATUS: DONE'));
    await startJob();
    const running = await job((item) => item.phase === 'check' && item.state === 'running');
    const from = app.inbox.length;
    assert.equal(app.pc!.stopJob(running.id), true);
    await job((item) => item.state === 'stopped', from);
    await chatWith('หยุดงานอัตโนมัติตามที่สั่ง');
  } finally {
    await app.stop();
  }
});

test('without a PC agent there is no unattended job', async () => {
  const mimi = playing();
  const app = await codeHarness({ mimi: mimi.model });
  try {
    const folder = path.join(app.allowed, 'x');
    fs.mkdirSync(folder, { recursive: true });
    mimi.steps.push(toolStep('code_start_job', { folder, title: 'X', brief: 'x', max_tokens: 20_000 }, 'a'), textStep('ต้องเปิด PC agent ก่อนค่ะ'));
    const turn = await app.say('เริ่มเลย');
    assert.match(turn.results[0]!.output, /needs the PC agent/);
  } finally {
    await app.stop();
  }
});
