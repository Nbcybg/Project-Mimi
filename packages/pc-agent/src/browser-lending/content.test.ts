import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import vm from 'node:vm';

class FakeElement {
  readonly attrs = new Map<string, string>();
  type = '';
  name = '';
  id = '';
  placeholder = '';
  title = '';
  alt = '';
  href = '';
  src = '';
  value = '';
  checked = false;
  disabled = false;
  innerText = '';
  clicked = false;

  readonly tagName: string;

  constructor(tagName: string, props: Record<string, unknown> = {}) {
    this.tagName = tagName;
    Object.assign(this, props);
  }

  getAttribute(name: string) {
    return this.attrs.get(name) ?? null;
  }
  setAttribute(name: string, value: string) {
    this.attrs.set(name, value);
  }
  removeAttribute(name: string) {
    this.attrs.delete(name);
  }
  hasAttribute(name: string) {
    return this.attrs.has(name);
  }
  getBoundingClientRect() {
    return { width: 100, height: 20 };
  }
  click() {
    this.clicked = true;
  }
}

function matches(selector: string, el: FakeElement): boolean {
  if (selector === 'iframe') return el.tagName === 'IFRAME';
  if (selector === 'input[type=password]') return el.tagName === 'INPUT' && el.type === 'password';
  if (selector === 'a[href]') return el.tagName === 'A' && Boolean(el.href);
  if (selector.startsWith('[') && selector.endsWith(']')) return el.hasAttribute(selector.slice(1, -1));
  return el.tagName.toLowerCase() === selector.toLowerCase();
}

function snapshotOf(elements: FakeElement[], text = 'Welcome') {
  const all = [...elements];
  const body = new FakeElement('BODY');
  body.innerText = text;
  const document = {
    title: 'A page',
    body,
    documentElement: { scrollHeight: 1000 },
    querySelectorAll(selector: string) {
      return all.filter((el) => selector.split(',').some((part) => matches(part.trim(), el)));
    },
  };
  const source = fs.readFileSync(path.join(import.meta.dirname, '../../../../extension/content.js'), 'utf8');
  const context = { document, location: { href: 'https://example.com/a' }, scrollY: 0, innerHeight: 800, getComputedStyle: () => ({ visibility: 'visible', display: 'block', opacity: '1' }), JSON };
  const result = vm.runInNewContext(source, context) as string;
  return { snapshot: JSON.parse(result) as { items: Array<Record<string, unknown>>; text: string; handoff?: { kind: string } }, elements };
}

test('the lent-browser snapshot gives refs and visible values but never a secret', () => {
  const search = new FakeElement('INPUT', { type: 'text', name: 'q', value: 'hello' });
  const password = new FakeElement('INPUT', { type: 'password', name: 'pass', value: 'hunter2' });
  const { snapshot } = snapshotOf([search, password]);

  assert.equal(snapshot.items[0]!.ref, 'e1');
  assert.equal(snapshot.items[0]!.value, 'hello');
  assert.equal(snapshot.items[1]!.sensitive, true);
  assert.equal(snapshot.items[1]!.value, undefined);
  assert.equal(snapshot.items[1]!.tag, 'input');
  assert.equal(JSON.stringify(snapshot).includes('hunter2'), false);
  assert.match(snapshot.handoff!.kind, /login/);
});

test('a secret field is marked so click and type refuse it', () => {
  const otp = new FakeElement('INPUT', { type: 'text', id: 'one-time-code', value: '123456' });
  const { snapshot, elements } = snapshotOf([otp], 'Enter your one-time code');
  assert.equal(snapshot.items[0]!.sensitive, true);
  assert.match(snapshot.handoff!.kind, /2fa/);
  assert.equal(elements[0]!.hasAttribute('data-mimi-secret'), true);
  assert.equal(elements[0]!.hasAttribute('data-mimi-ref'), true);
});
