import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { AgentEvent } from '@mimi/shared';
import { createAskUserTool, UserQuestions } from '../chat/user-questions.ts';
import { runAgent } from '../loop/agent-loop.ts';
import { TraceBudget } from '../mesh/budget.ts';
import { makeAgent, makeHarness, scriptedModel, textStep, toolStep } from './helpers.ts';

const ASKED = { questions: [{ header: 'DB', question: 'Which?', options: [{ label: 'A' }, { label: 'B' }] }] };

test('time the user takes to answer a question or a permission card is not spent from the turn', async () => {
  let clock = 0;
  const budget = new TraceBudget({ maxTokens: 1_000_000, maxRounds: 50, maxMs: 1000 }, () => clock);
  const questions = new UserQuestions();
  const harness = makeHarness(scriptedModel([toolStep('ask_user', ASKED, 'a'), toolStep('danger', { target: 'x' }, 'd'), textStep('done')]));
  harness.deps.extraTools = () => [createAskUserTool(questions)];

  let finish: Extract<AgentEvent, { type: 'run-finish' }> | undefined;
  for await (const event of runAgent(harness.deps, { agent: makeAgent({ tools: ['danger'] }), userText: 'go', budget })) {
    if (event.type === 'question-request') {
      clock += 60_000;
      questions.respond(event.request.id, [{ picked: ['A'] }]);
    }
    if (event.type === 'permission-request') clock += 60_000;
    if (event.type === 'run-finish') finish = event;
  }
  assert.equal(finish?.reason, 'stop');
  assert.equal(budget.exhausted(), null);
  // The agents' own time still counts.
  clock += 1000;
  assert.match(budget.exhausted()!, /time budget/);
});

test('waits that overlap are left out once', () => {
  let clock = 0;
  const budget = new TraceBudget({ maxTokens: 1, maxRounds: 1, maxMs: 100 }, () => clock);
  const first = budget.waitForUser();
  clock = 50;
  const second = budget.waitForUser();
  clock = 500;
  first();
  first();
  assert.equal(budget.exhausted(), null, 'still waiting for the second');
  second();
  clock = 599;
  assert.equal(budget.exhausted(), null);
  clock = 600;
  assert.match(budget.exhausted()!, /time budget/);
});
