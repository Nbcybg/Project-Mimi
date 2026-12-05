// Bridge between the native messaging host (the PC agent) and the browser tab the user lends.
// Lending lives only in this process's memory: closing the browser or the app ends it.
const api = globalThis.browser ?? chrome;
const NATIVE_HOST = 'app.mimi.browser';
let port = null;
let borrowed = false;
let browserName = 'browser';
let error = '';

function send(message) {
  if (!port) return;
  try {
    port.postMessage(message);
  } catch (cause) {
    error = String(cause && cause.message ? cause.message : cause);
  }
}

function connect() {
  try {
    port = api.runtime.connectNative(NATIVE_HOST);
  } catch (cause) {
    error = String(cause && cause.message ? cause.message : cause);
    setTimeout(connect, 3000);
    return;
  }
  error = '';
  port.onDisconnect.addListener(() => {
    borrowed = false;
    port = null;
    error = api.runtime.lastError?.message ?? 'The native host disconnected.';
    setTimeout(connect, 3000);
  });
  port.onMessage.addListener((message) => void onNativeMessage(message));
  if (typeof api.runtime.getBrowserInfo === 'function') {
    api.runtime.getBrowserInfo((info) => {
      browserName = /firefox/i.test(info.name) ? 'firefox' : /edg/i.test(info.name) ? 'edge' : 'chrome';
      send({ t: 'register', browser: browserName, version: 1 });
    });
  } else {
    send({ t: 'register', browser: browserName, version: 1 });
  }
}

function activeTab() {
  return new Promise((resolve, reject) => {
    api.tabs.query({ active: true, currentWindow: true }, (tabs) => {
      if (api.runtime.lastError) reject(new Error(api.runtime.lastError.message));
      else resolve(tabs[0]);
    });
  });
}

function result(id, ok, data, failure) {
  send(ok ? { t: 'result', id, ok: true, data } : { t: 'result', id, ok: false, error: failure });
}

// Injected functions: no closures, only the arguments passed with `args`.
// A ref is always "e" plus digits (content.js makes them, the PC tools check the same
// pattern), so anything else is refused before it can become part of a selector —
// a crafted ref must not be able to reach past the secret-field refusal.
function borrowClick(ref) {
  if (!/^e\d+$/.test(ref)) return 'No element ' + ref + ' on this page; take a new snapshot.';
  const el = document.querySelector('[data-mimi-ref="' + ref + '"]');
  if (!el) return `No element ${ref} on this page; take a new snapshot.`;
  if (el.hasAttribute('data-mimi-secret')) return 'Refused: this is a secret field; the user types it themselves.';
  el.click();
  return `Clicked ${ref}.`;
}

function borrowType(ref, text, clear, submit) {
  if (!/^e\d+$/.test(ref)) return 'No element ' + ref + ' on this page; take a new snapshot.';
  const el = document.querySelector('[data-mimi-ref="' + ref + '"]');
  if (!el) return `No element ${ref} on this page; take a new snapshot.`;
  if (el.hasAttribute('data-mimi-secret')) return 'Refused: this is a secret field (password, OTP or card); the user types it themselves.';
  const setter = Object.getOwnPropertyDescriptor(el.constructor.prototype, 'value')?.set;
  const value = clear ? String(text ?? '') : String(el.value ?? '') + String(text ?? '');
  if (setter) setter.call(el, value);
  else el.value = value;
  el.dispatchEvent(new Event('input', { bubbles: true }));
  el.focus();
  if (submit) {
    el.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    el.dispatchEvent(new KeyboardEvent('keyup', { key: 'Enter', bubbles: true }));
  }
  return `Typed into ${ref}.`;
}

function borrowPress(key) {
  const el = document.activeElement || document.body;
  // A synthetic KeyboardEvent has no default action in most browsers: an Enter in a field
  // will not submit its form. Do that explicitly unless the page handled the key itself.
  const down = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
  const handled = !el.dispatchEvent(down);
  el.dispatchEvent(new KeyboardEvent('keyup', { key, bubbles: true, cancelable: true }));
  let submitted = false;
  if (key === 'Enter' && !handled && el.tagName !== 'BUTTON' && el.tagName !== 'TEXTAREA') {
    const form = typeof el.closest === 'function' ? el.closest('form') : null;
    if (form && typeof form.requestSubmit === 'function') {
      form.requestSubmit();
      submitted = true;
    }
  }
  return `Pressed ${key}.${submitted ? ' The form was submitted.' : ''}`;
}

function borrowScroll(direction, pixels) {
  window.scrollBy({ top: (direction === 'down' ? 1 : -1) * pixels, behavior: 'instant' });
  return `Scrolled ${direction} ${pixels}px.`;
}

async function execute(message) {
  const { name, args = {} } = message.command ?? {};
  if (name === 'snapshot' || name === 'check') {
    const tab = await activeTab();
    const injected = await api.scripting.executeScript({ target: { tabId: tab.id }, files: ['content.js'] });
    return JSON.parse(injected[0].result);
  }
  if (name === 'open') {
    const url = new URL(String(args.url ?? ''));
    if (url.protocol !== 'http:' && url.protocol !== 'https:') throw new Error('Only http(s) addresses are allowed.');
    const tab = await api.tabs.create({ url: url.toString() });
    return `Opened ${tab.url || url.toString()} in the current browser.`;
  }
  if (name === 'tabs') {
    const tabs = await new Promise((resolve, reject) => {
      api.tabs.query({ currentWindow: true }, (found) => {
        if (api.runtime.lastError) reject(new Error(api.runtime.lastError.message));
        else resolve(found);
      });
    });
    if (args.action === 'switch' && args.index) {
      const target = tabs[Number(args.index) - 1];
      if (!target) throw new Error('There is no tab with that number.');
      await api.tabs.update(target.id, { active: true });
    }
    return tabs.map((tab, i) => ({ index: i + 1, title: tab.title || '', url: tab.url || '', active: Boolean(tab.active) }));
  }
  const injections = {
    click: [borrowClick, [String(args.ref ?? '')]],
    type: [borrowType, [String(args.ref ?? ''), String(args.text ?? ''), args.clear !== false, args.submit === true]],
    press: [borrowPress, [String(args.key ?? '')]],
    scroll: [borrowScroll, [args.direction === 'up' ? 'up' : 'down', Number(args.pixels ?? 700)]],
  };
  const injection = injections[name];
  if (!injection) throw new Error(`Unknown lent-browser command: ${name}.`);
  const tab = await activeTab();
  const injected = await api.scripting.executeScript({ target: { tabId: tab.id }, func: injection[0], args: injection[1] });
  return injected[0].result;
}

async function onNativeMessage(message) {
  if (message?.t !== 'command') return;
  if (!borrowed) {
    result(message.id, false, undefined, 'The user is not lending the browser right now.');
    return;
  }
  if (!['snapshot', 'open', 'click', 'type', 'press', 'scroll', 'tabs', 'check'].includes(message.command?.name)) {
    result(message.id, false, undefined, 'Unknown lent-browser command.');
    return;
  }
  try {
    const data = await execute(message);
    result(message.id, true, data);
  } catch (cause) {
    result(message.id, false, undefined, String(cause && cause.message ? cause.message : cause));
  }
}

api.runtime.onMessage.addListener((message) => {
  if (message?.t === 'state') return Promise.resolve({ borrowed, connected: Boolean(port), browser: browserName, error });
  if (message?.t === 'borrow') {
    borrowed = Boolean(message.active);
    send({ t: 'borrow', active: borrowed });
    return Promise.resolve({ borrowed });
  }
  return undefined;
});

connect();
