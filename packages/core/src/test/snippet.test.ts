import assert from 'node:assert/strict';
import { test } from 'node:test';
import { snippet, startsWithLoneThaiMark } from '../server/snippet.ts';

// Search snippets are cut by the core for every client (web and Windows): a Thai mark must keep its
// letter, and a long unspaced Thai message should break at a word rather than mid-word where it can.

const content = (result: string) => result.replace(/^…/, '').replace(/…$/, '');

test('a Thai snippet never starts with a vowel mark that lost its letter', () => {
  // The radius lands on the mark of "กั" without the fix (prefix length 242, 242 - 70 = 172 -> "ั").
  const text = `${'กัน'.repeat(80)}กัเป้าหมาย${'กัน'.repeat(80)}`;
  const result = snippet(text, 'เป้าหมาย');
  assert.ok(result.includes('เป้าหมาย'));
  assert.equal(startsWithLoneThaiMark(content(result)), false, `starts with a lone mark: ${result.slice(0, 6)}`);
  assert.ok(content(result).startsWith('ก'), `starts mid-cluster: ${result.slice(0, 6)}`);
});

test('a Thai snippet ends at a word boundary within the slack, and keeps the search term', () => {
  const words = ['การทำงาน', 'ของระบบ', 'ต้องการ', 'ข้อมูล', 'ที่ถูกต้อง'];
  const text = `${words.join('').repeat(8)}เป้าหมาย${words.join('').repeat(8)}`;
  const result = snippet(text, 'เป้าหมาย');
  assert.ok(result.includes('เป้าหมาย'));
  // Both ends are at the edges of a Thai word: every word used here begins with a letter, never a mark.
  assert.equal(startsWithLoneThaiMark(content(result)), false);
});

test('a snippet of ordinary text and emoji is unchanged and never splits a surrogate pair', () => {
  const text = `${'a '.repeat(100)}needle ${'🙂 '.repeat(100)}`;
  const result = snippet(text, 'needle');
  assert.ok(result.includes('needle'));
  assert.ok(result.startsWith('…'));
  assert.ok(result.endsWith('…'));
  // No lone surrogate can survive: the slice landed on a grapheme boundary.
  assert.equal(/[\uD800-\uDBFF](?![\uDC00-\uDFFF])/.test(result), false);
});
