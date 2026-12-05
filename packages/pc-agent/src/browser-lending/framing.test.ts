import assert from 'node:assert/strict';
import { test } from 'node:test';
import { encodeFrame, FrameReader } from './framing.ts';

test('native messaging frames survive arbitrary chunk boundaries', () => {
  const frame = encodeFrame({ t: 'register', browser: 'edge' });
  const reader = new FrameReader();
  assert.deepEqual(reader.push(frame.subarray(0, 2)), []);
  assert.deepEqual(reader.push(frame.subarray(2, 5)), []);
  assert.deepEqual(reader.push(frame.subarray(5)), [{ t: 'register', browser: 'edge' }]);
});

test('several frames in one chunk are all returned', () => {
  const frames = Buffer.concat([encodeFrame({ id: 1 }), encodeFrame({ id: 2 })]);
  assert.deepEqual(new FrameReader().push(frames), [{ id: 1 }, { id: 2 }]);
});

test('a frame beyond the browser limit is refused', () => {
  assert.throws(() => encodeFrame({ data: 'x'.repeat(5 * 1024 * 1024) }), /too large/);
});
