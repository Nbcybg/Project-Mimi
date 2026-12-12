import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import vm from 'node:vm';

const source = fs.readFileSync(path.join(import.meta.dirname, '../../../../extension/background.js'), 'utf8');
const match = /\nfunction borrowPress\(key\) \{[\s\S]*?\n\}/.exec(source);
assert.ok(match, 'background.js must define borrowPress for the injected command');
const clickMatch = /\nfunction borrowClick\(ref\) \{[\s\S]*?\n\}/.exec(source);
assert.ok(clickMatch, 'background.js must define borrowClick for the injected command');
const typeMatch = /\nfunction borrowType\(ref, text, clear, submit\) \{[\s\S]*?\n\}/.exec(source);
assert.ok(typeMatch, 'background.js must define borrowType for the injected command');

test('a crafted ref cannot turn the selector into one that reaches a secret field', () => {
  // What the old string-built selector would have matched first for this ref: a password
  // box the snapshot marked secret. The ref never becomes part of a selector now.
  const secret = {
    hasAttribute: () => true,
    click: () => {
      throw new Error('the secret field was clicked');
    },
  };
  const querySelector = (selector: string) => (selector.includes('password') ? secret : null);
  const click = vm.runInNewContext(`(${clickMatch![0].trim()})`, { document: { querySelector } }) as (ref: string) => string;
  const type = vm.runInNewContext(`(${typeMatch![0].trim()})`, { document: { querySelector } }) as (ref: string, text: string, clear: boolean, submit: boolean) => string;
  const crafted = 'e1"], input[type=password], [data-mimi-ref="e1';
  assert.match(click(crafted), /No element/);
  assert.match(type(crafted, 'hi', true, false), /No element/);
});

test('a real ref is still refused on a secret field, and still clicks a normal one', () => {
  const secret = {
    hasAttribute: () => true,
    click: () => {
      throw new Error('the secret field was clicked');
    },
  };
  const normal = { hasAttribute: () => false, click: () => undefined };
  const forEl = (el: unknown) => vm.runInNewContext(`(${clickMatch![0].trim()})`, { document: { querySelector: () => el } }) as (ref: string) => string;
  assert.match(forEl(secret)('e1'), /Refused: this is a secret field/);
  assert.match(forEl(normal)('e2'), /Clicked e2\./);
});

test('Enter in a field submits its form when the page did not handle the key', () => {
  let submitted = 0;
  const form = { requestSubmit: () => void submitted++ };
  const input = { tagName: 'INPUT', closest: () => form, dispatchEvent: () => true };
  const context = {
    document: { activeElement: input },
    KeyboardEvent: class {
      key: string;
      cancelable: boolean;
      constructor(key: string, init: { cancelable?: boolean } = {}) {
        this.key = key;
        this.cancelable = init.cancelable === true;
      }
    },
  };
  const run = vm.runInNewContext(`(${match![0].trim()})`, context) as (key: string) => string;
  assert.match(run('Enter'), /form was submitted/);
  assert.equal(submitted, 1);
});

test('a page that handled the key is not submitted twice', () => {
  let submitted = 0;
  const form = { requestSubmit: () => void submitted++ };
  const input = { tagName: 'INPUT', closest: () => form, dispatchEvent: () => false };
  const run = vm.runInNewContext(`(${match![0].trim()})`, {
    document: { activeElement: input },
    KeyboardEvent: class {
      key: string;
      constructor(key: string) {
        this.key = key;
      }
    },
  }) as (key: string) => string;
  assert.equal(run('Enter'), 'Pressed Enter.');
  assert.equal(submitted, 0);
});
