// The snapshot of a real page. Same ref/label shape as the agent's own browser, but nothing
// secret is ever returned. `executeScript` returns the value of this expression.
(() => {
  const MAX_ITEMS = 120;
  const MAX_TEXT = 6000;
  document.querySelectorAll('[data-mimi-ref],[data-mimi-secret]').forEach((el) => {
    el.removeAttribute('data-mimi-ref');
    el.removeAttribute('data-mimi-secret');
  });
  const shown = (el) => {
    const r = el.getBoundingClientRect();
    if (r.width < 1 || r.height < 1) return false;
    const s = getComputedStyle(el);
    return s.visibility !== 'hidden' && s.display !== 'none' && s.opacity !== '0';
  };
  const selector = 'a[href],button,input,textarea,select,summary,[role=button],[role=link],[role=checkbox],[role=tab],[role=menuitem],[role=option],[onclick],[contenteditable=""],[contenteditable=true]';
  const secretField = (el) => {
    const auto = String(el.getAttribute('autocomplete') || '').toLowerCase();
    const hint = [el.name, el.id, auto, el.getAttribute('aria-label'), el.placeholder].join(' ').toLowerCase();
    return el.type === 'password' || auto.startsWith('cc-') || /card.?number|cvv|cvc|security.?code|\bpin\b|\botp\b|one.?time|2fa|verification.?code|authenticator|\bpass(word|code)?\b/.test(hint);
  };
  const items = [];
  for (const el of document.querySelectorAll(selector)) {
    if (items.length >= MAX_ITEMS) break;
    if (!shown(el) || (el.tagName === 'INPUT' && el.type === 'hidden')) continue;
    const ref = 'e' + (items.length + 1);
    el.setAttribute('data-mimi-ref', ref);
    const field = el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.tagName === 'SELECT';
    const sensitive = field && secretField(el);
    if (sensitive) el.setAttribute('data-mimi-secret', '1');
    const name = (el.getAttribute('aria-label') || el.innerText || el.placeholder || el.title || el.alt || '').replace(/\s+/g, ' ').trim().slice(0, 80);
    items.push({
      ref,
      tag: el.tagName.toLowerCase(),
      type: el.type || undefined,
      role: el.getAttribute('role') || undefined,
      name,
      value: field && !sensitive && el.type !== 'checkbox' && el.type !== 'radio' ? String(el.value || '').slice(0, 80) : undefined,
      sensitive: sensitive || undefined,
      href: el.href ? String(el.href).slice(0, 140) : undefined,
      checked: el.type === 'checkbox' || el.type === 'radio' ? el.checked : undefined,
      disabled: el.disabled || undefined,
    });
  }
  const text = ((document.body && document.body.innerText) || '').replace(/\n{3,}/g, '\n\n').trim();
  const lower = text.toLowerCase();
  const password = [...document.querySelectorAll('input[type=password]')].some(shown);
  const captcha = /recaptcha|hcaptcha|captcha|cf-turnstile/i.test(lower) || [...document.querySelectorAll('iframe')].some((frame) => /recaptcha|hcaptcha|captcha/i.test(String(frame.src)));
  const twoFactor = /verification code|one-time code|two-factor|2fa|authenticator/i.test(lower);
  const handoff = captcha
    ? { kind: 'captcha', detail: 'The page shows a CAPTCHA. The user must solve it in the browser window.' }
    : twoFactor
      ? { kind: '2fa', detail: 'The page asks for a one-time code. The user must enter it in the browser window.' }
      : password
        ? { kind: 'login', detail: 'The page asks for a password. The user must sign in in the browser window.' }
        : undefined;
  return JSON.stringify({
    url: location.href,
    title: document.title,
    text: text.slice(0, MAX_TEXT),
    truncated: text.length > MAX_TEXT,
    items,
    scroll: { y: Math.round(scrollY), height: document.documentElement.scrollHeight, view: innerHeight },
    ...(handoff ? { handoff } : {}),
  });
})()
