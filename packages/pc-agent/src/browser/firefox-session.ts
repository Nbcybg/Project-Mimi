import { browserIdleMs, checkUrl, SNAPSHOT_SCRIPT, type PageSnapshot, type TabInfo } from './session.ts';
import type { GeckoDriver } from './geckodriver.ts';

const SETTLE_MS = 700;
const LOAD_TIMEOUT_MS = 15_000;
const DEFAULT_SCROLL = 700;

export interface FirefoxDeps {
  /** Attach to a Firefox session geckodriver started earlier for this profile. */
  connect(): Promise<GeckoDriver>;
  /** Start geckodriver + Firefox and create a session for this profile. */
  start(): Promise<{ driver: GeckoDriver; stop: () => Promise<void> }>;
  allowLocal?: boolean;
  sleep?: (ms: number) => Promise<void>;
  /** Close the browser after this long idle, in ms (0 = never; default: env, else 120 s). */
  idleMs?: number;
}

const W3C_KEYS: Record<string, string> = {
  Enter: '\uE007',
  Tab: '\uE004',
  Escape: '\uE00C',
  Backspace: '\uE003',
  Delete: '\uE017',
  Space: ' ',
  ArrowUp: '\uE006',
  ArrowDown: '\uE00E',
  ArrowLeft: '\uE012',
  ArrowRight: '\uE013',
  PageUp: '\uE00E',
  PageDown: '\uE00F',
  Home: '\uE011',
  End: '\uE010',
};

interface Found {
  x: number;
  y: number;
  tag: string;
  type?: string;
  name: string;
  sensitive: boolean;
  element?: Record<string, string>;
}

/**
 * The 15 browser_* tools against Firefox through geckodriver (W3C WebDriver). It deliberately
 * exposes the same methods as BrowserSession so tools/browser.ts does not need per-engine logic.
 */
export class FirefoxSession {
  private driver: GeckoDriver | undefined;
  private stop: (() => Promise<void>) | undefined;
  private queue: Promise<unknown> = Promise.resolve();
  private idleTimer: NodeJS.Timeout | undefined;
  private activeJobs = 0;
  private readonly sleep: (ms: number) => Promise<void>;
  private readonly deps: FirefoxDeps;

  constructor(deps: FirefoxDeps) {
    this.deps = deps;
    this.sleep = deps.sleep ?? ((ms) => new Promise((resolve) => setTimeout(resolve, ms)));
  }

  run<T>(job: () => Promise<T>): Promise<T> {
    this.touch();
    this.activeJobs++;
    const next = this.queue.then(job, job);
    this.queue = next.catch(() => {});
    return next.finally(() => {
      this.activeJobs--;
      this.touch();
    });
  }

  /**
   * A sign-in the user does themselves needs a real window (WP5 5e). Firefox is only ever started as one
   * here (geckodriver gets no `-headless`), so there is nothing to do; the method exists so both engines
   * answer the same call.
   */
  async showWindow(): Promise<void> {}

  /** (Re)arms the idle close (WP4): a browser nobody drove for the budget closes itself, unless a job is running. */
  private touch(): void {
    if (this.idleTimer) clearTimeout(this.idleTimer);
    this.idleTimer = undefined;
    const ms = browserIdleMs(this.deps.idleMs);
    if (ms <= 0) return;
    this.idleTimer = setTimeout(() => {
      this.idleTimer = undefined;
      if (this.activeJobs === 0 && this.driver) void this.close().catch(() => {});
    }, ms);
    this.idleTimer.unref?.();
  }

  private async client(): Promise<GeckoDriver> {
    this.touch();
    if (!this.driver) {
      try {
        this.driver = await this.deps.connect();
      } catch {
        const started = await this.deps.start();
        this.driver = started.driver;
        this.stop = started.stop;
      }
    }
    return this.driver;
  }

  private async evaluate(script: string, args: unknown[] = []): Promise<any> {
    const driver = await this.client();
    // W3C Execute Script makes the text a function body: an expression needs an explicit
    // `return`, and an arrow function passed here must be called with the W3C `arguments`.
    const trimmed = script.trim();
    // The shared snapshot script is an IIFE already; the other arrows are not called yet.
    const body = trimmed.startsWith('return')
      ? script
      : trimmed.startsWith('(') && !trimmed.endsWith(')()')
        ? `return (${trimmed})(...arguments)`
        : `return ${script}`;
    return driver.execute(body, args);
  }

  private async waitLoaded(): Promise<void> {
    for (let elapsed = 0; elapsed < LOAD_TIMEOUT_MS; elapsed += 250) {
      const ready = await this.evaluate('return document.readyState === "complete"').catch(() => false);
      if (ready) return;
      await this.sleep(250);
    }
  }

  private async settle(): Promise<{ url: string; title: string; newTab: boolean }> {
    await this.waitLoaded();
    await this.sleep(SETTLE_MS);
    const driver = await this.client();
    const url = await driver.url();
    const title = await driver.title();
    if (!/^(about:blank|chrome-error:)/.test(url)) {
      try {
        checkUrl(url, this.deps.allowLocal);
      } catch {
        await driver.navigate('about:blank');
        throw new Error(`The tab ended up at a forbidden address (${url}); it was blanked.`);
      }
    }
    return { url, title, newTab: false };
  }

  private async find(ref: string): Promise<Found> {
    if (!/^e\d+$/.test(ref)) throw new Error('Take a new snapshot; refs are like e12.');
    const found = (await this.evaluate(
      `((ref) => {
        const el = document.querySelector('[data-mimi-ref="' + ref + '"]');
        if (!el) return null;
        el.scrollIntoView({ block: 'center', inline: 'center' });
        const r = el.getBoundingClientRect();
        const auto = String(el.getAttribute('autocomplete') || '').toLowerCase();
        const hint = [el.name, el.id, auto, el.getAttribute('aria-label'), el.placeholder].join(' ').toLowerCase();
        const sensitive = el.type === 'password' || auto.startsWith('cc-') || /card.?number|cvv|cvc|security.?code|\\bpin\\b|\\botp\\b|one.?time|2fa|verification.?code|authenticator|\\bpass(word|code)?\\b/.test(hint);
        return { x: r.left + r.width / 2, y: r.top + r.height / 2, tag: el.tagName.toLowerCase(), type: el.type || undefined, name: (el.getAttribute('aria-label') || el.innerText || el.placeholder || el.title || '').replace(/\\s+/g, ' ').trim().slice(0, 80), sensitive, element: el };
      })`,
      [ref],
    )) as Found | null;
    if (!found) throw new Error('Take a new snapshot; refs change when the page does.');
    return found;
  }

  private async pointer(x: number, y: number): Promise<void> {
    const driver = await this.client();
    await driver.actions([
        {
          type: 'pointer',
          id: 'mimi',
          parameters: { pointerType: 'mouse' },
          actions: [
            { type: 'pointerMove', x, y },
            { type: 'pointerDown', button: 0 },
            { type: 'pointerUp', button: 0 },
          ],
        },
    ]);
  }

  async open(raw: string, newTab = false): Promise<{ url: string; title: string }> {
    const url = checkUrl(raw, this.deps.allowLocal).toString();
    const driver = await this.client();
    const before = await driver.windowHandles();
    if (newTab) {
      await this.evaluate('window.open("", "_blank")');
      const after = await driver.windowHandles();
      const added = after.find((handle) => !before.includes(handle));
      if (added) await driver.switchWindow(added);
    }
    await driver.navigate(url);
    const settled = await this.settle();
    return { url: settled.url, title: settled.title };
  }

  async snapshot(): Promise<PageSnapshot> {
    const raw = await this.evaluate(SNAPSHOT_SCRIPT);
    const snapshot = typeof raw === 'string' ? JSON.parse(raw) : raw;
    if (!snapshot || !Array.isArray(snapshot.items)) throw new Error('The browser sent a bad snapshot.');
    return snapshot as PageSnapshot;
  }

  async click(ref: string): Promise<{ url: string; title: string; newTab: boolean; target: string }> {
    const found = await this.find(ref);
    const driver = await this.client();
    const before = await driver.windowHandles();
    await this.pointer(found.x, found.y);
    const settled = await this.settle();
    const after = await driver.windowHandles();
    const added = after.find((handle) => !before.includes(handle));
    if (added) await driver.switchWindow(added);
    return { ...settled, newTab: Boolean(added), target: `${found.tag} "${found.name}"` };
  }

  private async insert(ref: string, text: string, clear: boolean, submit: boolean): Promise<{ url: string; title: string; newTab: boolean }> {
    const found = await this.find(ref);
    const result = (await this.evaluate(
      `((ref, text, clear, submit) => {
        const el = document.querySelector('[data-mimi-ref="' + ref + '"]');
        if (!el) return 'missing';
        if (el.hasAttribute('data-mimi-secret') || el.type === 'password') return 'secret';
        const setter = Object.getOwnPropertyDescriptor(el.constructor.prototype, 'value')?.set;
        const value = clear ? String(text) : String(el.value || '') + String(text);
        if (setter) setter.call(el, value); else el.value = value;
        el.dispatchEvent(new Event('input', { bubbles: true }));
        if (submit) {
          const down = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true });
          const handled = !el.dispatchEvent(down);
          el.dispatchEvent(new KeyboardEvent('keyup', { key: 'Enter', bubbles: true }));
          if (!handled && el.tagName !== 'TEXTAREA') el.closest('form')?.requestSubmit?.();
        }
        return 'ok';
      })`,
      [ref, text, clear, submit],
    )) as string;
    if (result === 'secret') throw new Error('The user types passwords and one-time codes themselves.');
    if (result === 'missing') throw new Error('Take a new snapshot; refs change when the page does.');
    return this.settle();
  }

  async type(ref: string, text: string, options: { clear?: boolean; submit?: boolean } = {}): Promise<{ url: string; title: string; newTab: boolean }> {
    const found = await this.find(ref);
    if (found.type === 'password') throw new Error('The user types passwords themselves.');
    return this.insert(ref, text, options.clear !== false, options.submit === true);
  }

  async typeSecret(ref: string, text: string, options: { clear?: boolean; submit?: boolean } = {}): Promise<{ url: string; title: string; newTab: boolean }> {
    const found = await this.find(ref);
    if (!found.sensitive) throw new Error('browser_fill_secret only fills secret fields.');
    const driver = await this.client();
    await driver.elementValue(found.element!, text);
    if (options.submit) await this.press('Enter');
    return this.settle();
  }

  async upload(ref: string, files: string[]): Promise<{ url: string; title: string; newTab: boolean; files: number }> {
    const found = await this.find(ref);
    if (found.tag !== 'input' || found.type !== 'file') throw new Error('That ref is not a file input.');
    if (!found.element) throw new Error('The file input has no WebDriver reference.');
    const driver = await this.client();
    // Firefox accepts a newline-separated list of absolute paths on a file input.
    await driver.elementValue(found.element, files.join('\n'));
    return { ...(await this.settle()), files: files.length };
  }

  async focus(ref: string): Promise<{ url: string; title: string; target: string }> {
    const found = await this.find(ref);
    await this.evaluate('((ref) => document.querySelector(\'[data-mimi-ref="\' + ref + \'"]\')?.focus())', [ref]);
    const driver = await this.client();
    return { url: await driver.url(), title: await driver.title(), target: `${found.tag} "${found.name}"` };
  }

  async waitFor(options: { text?: string; selector?: string; url?: string; timeoutMs: number; pollMs: number }): Promise<PageSnapshot> {
    const until = Date.now() + options.timeoutMs;
    let last = await this.snapshot();
    while (Date.now() < until) {
      last = await this.snapshot();
      const text = options.text ? last.text.includes(options.text) : true;
      const url = options.url ? last.url.includes(options.url) : true;
      const selector = options.selector ? Boolean(await this.evaluate('((selector) => Boolean(document.querySelector(selector)))', [options.selector])) : true;
      if (text && url && selector) return last;
      if (last.handoff) return last;
      await this.sleep(options.pollMs);
    }
    throw new Error(`Timed out waiting for the page (${last.title || '(no title)'} - ${last.url}).`);
  }

  async select(ref: string, value: string): Promise<{ url: string; title: string; newTab: boolean }> {
    const result = (await this.evaluate(
      `((ref, value) => {
        const el = document.querySelector('[data-mimi-ref="' + ref + '"]');
        if (!el || el.tagName !== 'SELECT') return false;
        const option = [...el.options].find((candidate) => candidate.value === value || candidate.text.trim() === value);
        if (!option) return false;
        el.value = option.value;
        el.dispatchEvent(new Event('input', { bubbles: true }));
        el.dispatchEvent(new Event('change', { bubbles: true }));
        return true;
      })`,
      [ref, value],
    )) as boolean;
    if (!result) throw new Error('There is no such option in that drop-down.');
    return this.settle();
  }

  async press(name: string): Promise<{ url: string; title: string; newTab: boolean }> {
    const key = W3C_KEYS[name];
    if (!key) throw new Error(`Unknown key "${name}". Use one of: ${Object.keys(W3C_KEYS).join(', ')}.`);
    const driver = await this.client();
    await driver.actions([{ type: 'key', id: 'mimi', actions: [{ type: 'keyDown', key }, { type: 'keyUp', key }] }]);
    return this.settle();
  }

  async scroll(direction: 'up' | 'down', pixels = DEFAULT_SCROLL): Promise<{ y: number; height: number; view: number }> {
    return (await this.evaluate(
      `((direction, pixels) => {
        window.scrollBy(0, (direction === 'down' ? 1 : -1) * pixels);
        return { y: Math.round(scrollY), height: document.documentElement.scrollHeight, view: innerHeight };
      })`,
      [direction, pixels],
    )) as { y: number; height: number; view: number };
  }

  // geckodriver returns a viewport PNG; full-page capture and JPEG quality are CDP-only.
  async screenshot(_fullPage = false, _options?: { format?: 'png' | 'jpeg'; quality?: number }): Promise<Buffer> {
    const base64 = await (await this.client()).screenshot();
    return Buffer.from(base64, 'base64');
  }

  async history(action: 'back' | 'forward' | 'reload'): Promise<{ url: string; title: string }> {
    const driver = await this.client();
    if (action === 'reload') await driver.refresh();
    else if (action === 'back') await driver.back();
    else await driver.forward();
    const settled = await this.settle();
    return { url: settled.url, title: settled.title };
  }

  async tabs(): Promise<TabInfo[]> {
    const driver = await this.client();
    const handles = await driver.windowHandles();
    const active = await driver.windowHandle();
    const tabs: Array<{ index: number; url: string; title: string; active: boolean }> = [];
    for (const handle of handles) {
      await driver.switchWindow(handle);
      tabs.push({ index: tabs.length + 1, url: await driver.url(), title: await driver.title(), active: handle === active });
    }
    if (active) await driver.switchWindow(active);
    return tabs;
  }

  async switchTab(index: number): Promise<void> {
    const driver = await this.client();
    const handle = (await driver.windowHandles())[index - 1];
    if (!handle) throw new Error('There is no tab with that number.');
    await driver.switchWindow(handle);
  }

  async closeTab(index: number): Promise<void> {
    const driver = await this.client();
    const handle = (await driver.windowHandles())[index - 1];
    if (!handle) throw new Error('There is no tab with that number.');
    await driver.switchWindow(handle);
    await driver.closeWindow();
    const left = await driver.windowHandles();
    if (left[0]) await driver.switchWindow(left[0]);
  }

  async close(): Promise<void> {
    if (this.idleTimer) clearTimeout(this.idleTimer);
    this.idleTimer = undefined;
    if (this.driver) await this.driver.deleteSession().catch(() => {});
    if (this.stop) await this.stop().catch(() => {});
    this.driver = undefined;
    this.stop = undefined;
  }
}
