import assert from 'node:assert/strict';
import { test } from 'node:test';
import { sessionTreeIds } from '../chat/code-session-tree.ts';

const node = (id: number, parentId: number | null = null) => ({ id, parentId });

test('two levels, then back to main: a sibling is not in the other fork’s tree', () => {
  const sessions = [node(1), node(2, 1), node(3, 1)];
  assert.deepEqual([...sessionTreeIds(sessions, 1)].sort(), [1, 2, 3]);
  assert.deepEqual([...sessionTreeIds(sessions, 2)], [2]);
  assert.deepEqual([...sessionTreeIds(sessions, 3)], [3]);
});

test('five levels down: a session holds everything below it, a leaf only itself', () => {
  // 1 → 2 → 3 → 4 → 5, with 6 forked from 3 (a branch of the middle).
  const sessions = [node(1), node(2, 1), node(3, 2), node(4, 3), node(5, 4), node(6, 3)];
  assert.deepEqual([...sessionTreeIds(sessions, 1)].sort(), [1, 2, 3, 4, 5, 6]);
  assert.deepEqual([...sessionTreeIds(sessions, 3)].sort(), [3, 4, 5, 6]);
  assert.deepEqual([...sessionTreeIds(sessions, 5)], [5]);
});

test('a session whose parent is gone is its own tree', () => {
  assert.deepEqual([...sessionTreeIds([node(7, 99)], 7)], [7]);
});
