import assert from 'node:assert/strict';
import { test } from 'node:test';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

// The web model dropdown lives in packages/ui/feature-models.js (a browser script).
// Its grouping/family logic is pure, so load the file with a `window` global and
// exercise those functions directly — the same tree the picker renders.
async function loadModelsHook(): Promise<any> {
  const g = globalThis as any;
  if (!g.window) g.window = g;
  const file = path.join(g.window.__mimiRoot ?? path.resolve(import.meta.dirname, '../../..'), 'ui', 'feature-models.js');
  await import(pathToFileURL(file).href);
  return g.window.MimiHooks.models;
}

const providerNames = new Map([
  ['opencode-go', 'OpenCode Go'],
  ['openai', 'OpenAI'],
  ['anthropic', 'Anthropic'],
  ['google', 'Google'],
  ['deepseek', 'DeepSeek'],
]);
const models = [
  { ref: 'opencode-go/deepseek-v4-flash', type: 'chat', reasoning: true, cost: { input: 0.27, output: 1.09, cacheRead: 0.03 } },
  { ref: 'opencode-go/glm-5.2', type: 'chat', reasoning: true, cost: { input: 1.4, output: 4.4, cacheRead: 0.26 } },
  { ref: 'openai/gpt-5', type: 'chat', reasoning: true, cost: { input: 1.25, output: 10, cacheRead: 0.125 } },
  { ref: 'openai/text-embedding-3-small', type: 'embedding', reasoning: false, cost: { input: 0.02, output: null, cacheRead: null } },
  { ref: 'anthropic/claude-sonnet-4.5', type: 'chat', reasoning: true, cost: null, costUnknown: true },
];
const presets = [
  { name: 'chat-flash', model: 'opencode-go/deepseek-v4-flash', temperature: 1, topP: 0.95, reasoning: 'high' },
  { name: 'bare', model: 'openai/gpt-5' },
];

test('web picker groups: favorites → presets → recent 5 → providers, provider name only outside provider groups', async () => {
  const hook = await loadModelsHook();
  const groups = hook.groupModels({
    models, presets, providerNames,
    favorites: ['anthropic/claude-sonnet-4.5'],
    recent: ['openai/gpt-5', 'opencode-go/glm-5.2', 'anthropic/claude-sonnet-4.5', 'opencode-go/deepseek-v4-flash'],
  });
  assert.deepEqual(groups.map((g: any) => g.kind), ['favorites', 'presets', 'recent', 'provider', 'provider', 'provider']);
  assert.equal(groups[0].models[0].name, 'claude-sonnet-4.5');
  assert.equal(groups[0].showProvider, true);
  assert.deepEqual(groups[1].presets.map((p: any) => p.name), ['chat-flash', 'bare']);
  assert.deepEqual(groups[2].models.map((m: any) => m.ref), ['openai/gpt-5', 'opencode-go/glm-5.2', 'anthropic/claude-sonnet-4.5', 'opencode-go/deepseek-v4-flash']);
  const providerGroups = groups.filter((g: any) => g.kind === 'provider');
  assert.ok(providerGroups.every((g: any) => g.showProvider === false), 'rows inside a provider group never repeat the provider name');
  // Provider groups sort by their display name: Anthropic, OpenAI, OpenCode Go.
  assert.deepEqual(providerGroups.map((g: any) => g.provider), ['anthropic', 'openai', 'opencode-go']);
});

test('web picker: searching hides recent and matches name/ref/provider/type; collapsed providers list no rows', async () => {
  const hook = await loadModelsHook();
  const searched = hook.groupModels({ models, presets, providerNames, favorites: [], recent: ['openai/gpt-5'], query: 'deepseek' });
  assert.deepEqual(searched.map((g: any) => g.kind), ['presets', 'provider']);
  assert.equal(searched[1].models[0].name, 'deepseek-v4-flash');
  const byType = hook.groupModels({ models, presets: [], providerNames, query: 'embedding' });
  assert.equal(byType[0].models[0].name, 'text-embedding-3-small');
  const collapsed = hook.groupModels({ models, presets: [], providerNames, collapsed: new Set(['openai']) });
  const openai = collapsed.find((g: any) => g.provider === 'openai');
  assert.equal(openai.collapsed, true);
  assert.equal(openai.models.length, 0);
  assert.equal(openai.allModels.length, 2, 'the header still knows the count while folded');
  const searchingOpen = hook.groupModels({ models, presets: [], providerNames, collapsed: new Set(['openai']), query: 'gpt' });
  assert.equal(searchingOpen[0].collapsed, false, 'a search reopens folded groups');
});

test('web picker: family marks, price text and preset chips follow the spec', async () => {
  const hook = await loadModelsHook();
  assert.equal(hook.familyForModel('opencode-go/deepseek-v4-flash').file, 'deepseek');
  assert.equal(hook.familyForModel('anthropic/claude-sonnet-4.5').file, 'claude-agent', 'Claude starburst, not the Anthropic A');
  assert.equal(hook.familyForModel('google/gemini-2.5-flash').file, 'google-g');
  assert.equal(hook.familyForModel('openai/gpt-5').file, 'openai');
  assert.equal(hook.familyForModel('openai/text-embedding-3-small').file, 'openai');
  assert.equal(hook.familyForModel('zai/glm-5.2').file, 'zai');
  assert.equal(hook.familyForModel('groq/llama-3.3-70b').file, 'meta');
  assert.equal(hook.familyForModel('acme/thing-1').file, 'acme', 'unknown family falls back to the provider logo id');
  assert.equal(hook.providerLogoFile('google'), 'google-g');
  assert.equal(hook.providerLogoFile('anthropic-2'), 'anthropic');

  assert.equal(hook.priceText(models[0]), '$0.27 · $1.09/1M');
  assert.equal(hook.priceText(models[4]), null, 'unknown price is not $0');
  assert.equal(hook.priceText({ ref: 'x/y', costUnknown: true }), null);

  assert.deepEqual(hook.paramChips(presets[0]), [['temp', 1], ['top-p', 0.95], ['reasoning', 'high']]);
  assert.deepEqual(hook.paramChips(presets[1]), [], 'a preset with no knobs set shows no chips');
});

// ----- createPicker against a minimal fake DOM -----
// paintTrigger/_firstValue live inside createPicker, which needs a DOM; this stand-in
// implements only what the picker construction, painting and panel toggle touch.
class FakeEl {
  tagName: string;
  children: FakeEl[] = [];
  parent: FakeEl | null = null;
  dataset: Record<string, string> = {};
  style: Record<string, string> = {};
  attributes = new Map<string, string>();
  classSet = new Set<string>();
  classList: any;
  ownText = '';
  hidden = false;
  type = '';
  placeholder = '';
  value: any = '';
  title = '';
  tabIndex = 0;
  id = '';
  src = '';
  alt = '';
  loading: any = '';
  disabled = false;
  onclick: any = null;
  oninput: any = null;
  onkeydown: any = null;
  onerror: any = null;
  constructor(tag: string) {
    this.tagName = tag.toUpperCase();
    this.classList = {
      add: (...cs: string[]) => cs.forEach((c) => this.classSet.add(c)),
      remove: (...cs: string[]) => cs.forEach((c) => this.classSet.delete(c)),
      toggle: (c: string, force?: boolean) => {
        if (force === undefined ? !this.classSet.has(c) : force) this.classSet.add(c);
        else this.classSet.delete(c);
      },
      contains: (c: string) => this.classSet.has(c),
    };
  }
  get parentElement(): FakeEl | null { return this.parent; }
  get isConnected(): boolean { return true; }
  get firstElementChild(): FakeEl | null { return this.children[0] ?? null; }
  get lastElementChild(): FakeEl | null { return this.children[this.children.length - 1] ?? null; }
  get lastChild(): FakeEl | null { return this.lastElementChild; }
  get textContent(): string { return this.ownText + this.children.map((c) => c.textContent).join(''); }
  set textContent(value: string) {
    for (const child of this.children) child.parent = null;
    this.children = [];
    this.ownText = String(value ?? '');
  }
  append(...nodes: any[]) {
    for (const node of nodes) {
      const child = typeof node === 'string' ? FakeEl.text(node) : node as FakeEl;
      child.remove();
      child.parent = this;
      this.children.push(child);
    }
  }
  private static text(value: string): FakeEl {
    const node = new FakeEl('#text');
    node.ownText = value;
    return node;
  }
  prepend(node: FakeEl) {
    node.remove();
    node.parent = this;
    this.children.unshift(node);
  }
  replaceChildren(...nodes: any[]) {
    for (const child of this.children) child.parent = null;
    this.children = [];
    this.ownText = '';
    this.append(...nodes);
  }
  remove() {
    if (!this.parent) return;
    const at = this.parent.children.indexOf(this);
    if (at >= 0) this.parent.children.splice(at, 1);
    this.parent = null;
  }
  matches(sel: string): boolean {
    return sel.startsWith('.') ? this.classSet.has(sel.slice(1)) : this.tagName === sel.toUpperCase();
  }
  querySelector(sel: string): FakeEl | null {
    for (const child of this.children) {
      if (child.matches(sel)) return child;
      const found = child.querySelector(sel);
      if (found) return found;
    }
    return null;
  }
  querySelectorAll(sel: string): FakeEl[] {
    const out: FakeEl[] = [];
    const walk = (node: FakeEl) => {
      for (const child of node.children) {
        if (child.matches(sel)) out.push(child);
        walk(child);
      }
    };
    walk(this);
    return out;
  }
  contains(node: FakeEl | null): boolean {
    for (let current: FakeEl | null = node; current; current = current.parent) if (current === this) return true;
    return false;
  }
  setAttribute(name: string, value: string) {
    this.attributes.set(name, value);
    if (name === 'id') this.id = value;
  }
  getAttribute(name: string): string | null { return this.attributes.get(name) ?? null; }
  focus() {}
  dispatchEvent(): boolean { return true; }
  addEventListener() {}
  removeEventListener() {}
  getBoundingClientRect() { return { left: 10, top: 10, bottom: 40, right: 210, width: 200, height: 30 }; }
}

const fakeEl = (tag: string, cls?: string, text?: any): FakeEl => {
  const node = new FakeEl(tag);
  if (cls) for (const c of cls.split(/\s+/).filter(Boolean)) node.classSet.add(c);
  if (text !== undefined && text !== null) node.ownText = String(text);
  return node;
};

interface FakeDom {
  createPicker: (opts?: any) => any;
  setSettings: (nextModels: any[], nextPresets: any[]) => void;
  keydown: (event: any) => void;
  pointerdown: (event: any) => void;
  find: (root: FakeEl, pred: (node: FakeEl) => boolean) => FakeEl | null;
  restore: () => void;
}

async function installFakeDom(): Promise<FakeDom> {
  const g = globalThis as any;
  const hook = await loadModelsHook();
  const store = new Map<string, string>();
  const settings: any = { models, presets, providers: [...providerNames].map(([id, name]) => ({ id, name })) };
  g.Mimi = {
    el: fakeEl,
    button: (cls: string, text: string, onClick: any, title?: string) => {
      const node = fakeEl('button', cls, text);
      node.onclick = onClick;
      if (title) node.title = title;
      return node;
    },
    store: {
      get: (key: string) => store.get(key) ?? null,
      set: (key: string, value: string) => void store.set(key, value),
    },
    state: { settings },
  };
  const handlers = new Map<string, Set<(event: any) => void>>();
  const listen = (type: string, fn: (event: any) => void) => {
    if (!handlers.has(type)) handlers.set(type, new Set());
    handlers.get(type)!.add(fn);
  };
  const unlisten = (type: string, fn: (event: any) => void) => handlers.get(type)?.delete(fn);
  const previous = { document: g.document, addEventListener: g.addEventListener, removeEventListener: g.removeEventListener, innerWidth: g.innerWidth, innerHeight: g.innerHeight };
  g.document = { addEventListener: listen, removeEventListener: unlisten, querySelector: () => null };
  g.addEventListener = listen;
  g.removeEventListener = unlisten;
  g.innerWidth = 1280;
  g.innerHeight = 900;
  const find = (root: FakeEl, pred: (node: FakeEl) => boolean): FakeEl | null => {
    if (pred(root)) return root;
    for (const child of root.children) {
      const found = find(child, pred);
      if (found) return found;
    }
    return null;
  };
  return {
    createPicker: hook.createPicker,
    setSettings: (nextModels, nextPresets) => {
      settings.models = nextModels;
      settings.presets = nextPresets;
    },
    keydown: (event) => handlers.get('keydown')?.forEach((fn) => fn(event)),
    pointerdown: (event) => handlers.get('pointerdown')?.forEach((fn) => fn(event)),
    find,
    restore: () => {
      g.document = previous.document;
      if (previous.addEventListener === undefined) delete g.addEventListener;
      else g.addEventListener = previous.addEventListener;
      if (previous.removeEventListener === undefined) delete g.removeEventListener;
      else g.removeEventListener = previous.removeEventListener;
      g.innerWidth = previous.innerWidth;
      g.innerHeight = previous.innerHeight;
      delete g.Mimi;
    },
  };
}

const triggerOf = (dom: FakeDom, field: FakeEl): FakeEl => dom.find(field, (n) => n.classSet.has('mp-trigger'))!;
const triggerTextOf = (dom: FakeDom, field: FakeEl): FakeEl => dom.find(field, (n) => n.classSet.has('mp-trigger-text'))!;

test('web picker trigger: the text span is in the trigger, one caret last, for empty/model/preset values', async () => {
  const dom = await installFakeDom();
  try {
    dom.setSettings(models, presets);
    const empty = dom.createPicker({ current: '', defaultFirst: false });
    assert.equal(triggerOf(dom, empty).children[0], triggerTextOf(dom, empty), 'trigger starts [triggerText, caret]');
    assert.equal(triggerTextOf(dom, empty).parentElement, triggerOf(dom, empty));
    assert.match(triggerTextOf(dom, empty).textContent, /เลือกโมเดล…/, 'an unchosen picker says so');
    assert.equal(triggerOf(dom, empty).querySelectorAll('.mp-caret').length, 1);
    assert.ok(triggerOf(dom, empty).lastElementChild!.classSet.has('mp-caret'), 'caret stays rightmost');

    const chosen = dom.createPicker({ current: 'openai/gpt-5', defaultFirst: false });
    assert.match(triggerTextOf(dom, chosen).textContent, /gpt-5/, 'a chosen model shows its name at once');
    assert.match(triggerTextOf(dom, chosen).textContent, /effort:/, 'a reasoning model shows its effort chip');
    chosen.value = 'opencode-go/deepseek-v4-flash';
    assert.match(triggerTextOf(dom, chosen).textContent, /deepseek-v4-flash/);
    chosen.value = 'openai/text-embedding-3-small';
    assert.equal(triggerTextOf(dom, chosen).querySelectorAll('.mp-eff-chip').length, 0, 'no effort chip without reasoning');
    assert.equal(triggerOf(dom, chosen).querySelectorAll('.mp-caret').length, 1, 'repaints never duplicate the caret');
    assert.ok(triggerOf(dom, chosen).lastElementChild!.classSet.has('mp-caret'));

    const preset = dom.createPicker({ current: 'chat-flash', defaultFirst: false });
    assert.match(triggerTextOf(dom, preset).textContent, /chat-flash → deepseek-v4-flash/, 'a preset shows preset → model');
  } finally {
    dom.restore();
  }
});

test('web picker: picking a preset repaints the trigger, and Escape/outside-click close with one caret', async () => {
  const dom = await installFakeDom();
  try {
    dom.setSettings(models, presets);
    const field = dom.createPicker({ current: '', defaultFirst: false });
    const trigger = triggerOf(dom, field);
    const panel = dom.find(field, (n) => n.classSet.has('mp-panel'))!;
    trigger.onclick();
    assert.equal(panel.hidden, false, 'the panel opens');
    const row = dom.find(panel, (n) => n.dataset.preset === 'chat-flash')!;
    assert.ok(row, 'the preset row is listed');
    row.onclick();
    assert.equal(field.value, 'chat-flash');
    assert.equal(panel.hidden, true, 'picking closes the panel');
    assert.match(triggerTextOf(dom, field).textContent, /chat-flash → deepseek-v4-flash/, 'the trigger follows the pick');
    assert.equal(trigger.querySelectorAll('.mp-caret').length, 1);

    trigger.onclick();
    assert.equal(panel.hidden, false);
    dom.keydown({ key: 'Escape', preventDefault() {} });
    assert.equal(panel.hidden, true, 'Escape closes the panel');
    trigger.onclick();
    dom.pointerdown({ target: new FakeEl('body') });
    assert.equal(panel.hidden, true, 'an outside click closes the panel');
    assert.equal(trigger.querySelectorAll('.mp-caret').length, 1, 'still one caret after open/close cycles');
  } finally {
    dom.restore();
  }
});

test('web picker _firstValue: a chat model beats a leading embedding; unknown type is usable', async () => {
  const dom = await installFakeDom();
  try {
    dom.setSettings(
      [
        { ref: 'lab/embed-1', type: 'embedding' },
        { ref: 'lab/chat-1', type: 'chat' },
      ],
      [],
    );
    const picker = dom.createPicker({ current: '', defaultFirst: false });
    assert.equal(picker._firstValue(), 'lab/chat-1', 'the default is the chat model, not embed-1 sorted first');
    dom.setSettings(
      [
        { ref: 'lab/embed-1', type: 'embedding' },
        { ref: 'lab/mystery-1' },
      ],
      [],
    );
    const mystery = dom.createPicker({ current: '', defaultFirst: false });
    assert.equal(mystery._firstValue(), 'lab/mystery-1', 'a model of unknown type counts as usable');
  } finally {
    dom.restore();
  }
});

test('web usage: total is in+out (cache read already inside input) and a failed, billed row prices the same in list and detail', async () => {
  const hook = await loadModelsHook();
  const billed = { inputTokens: 1000, outputTokens: 200, cacheReadTokens: 400 };
  assert.equal(hook.totalTokens(billed), 1200, 'cache read must not be counted twice');
  const failed = { ...billed, outcome: 'fail', httpStatus: 500, costUsd: 0.0123, costUnknown: false };
  assert.equal(hook.usagePriceText(failed), '$0.0123', 'a failed call that billed tokens shows its real cost');
  assert.equal(hook.usagePriceText({ ...failed, costUnknown: true, outcome: 'success' }), 'ไม่ทราบราคา');
  assert.equal(hook.usagePriceText({ ...failed, costUnknown: true }), '—');
});
