// Hub → Search services: which web search the assistants use, its key, a real test search, and
// services the user adds (a SearXNG at home, any address that answers with JSON). The Windows app
// has the same page (Mimi.Core/Hub/Catalog.Search.cs).
(() => {
  'use strict';
  const M = () => window.Mimi;
  const Kit = () => window.MimiKit;
  const t = window.t;
  const el = (tag, cls, text) => M().el(tag, cls, text);
  const button = (cls, text, onClick, title) => M().button(cls, text, onClick, title);

  const REASONS = ['key', 'quota', 'refused', 'blocked', 'timeout', 'network', 'redirect', 'shape', 'empty'];
  const reasonText = (reason) => t(`search.why.${REASONS.includes(reason) ? reason : 'service'}`);

  /** Logos that ship (assets/providers, see scripts/fetch-provider-logos.mjs); the others get their first letter. */
  const LOGOS = { google: 'google-g', bing: 'bing', brave: 'brave', duckduckgo: 'duckduckgo', exa: 'exa', tavily: 'tavily', searchapi: 'searchapi' };
  const ENGINES = { google: 'Google', bing: 'Bing' };

  /** What waits for an answer of the core: { popup, out, button } of the open popup. */
  let testing = null;
  let saving = null;

  function logo(id, name) {
    const box = el('span', 'prov-logo');
    const letter = () => { box.textContent = (name.trim()[0] || '?').toUpperCase(); };
    if (!Object.hasOwn(LOGOS, id)) {
      letter();
      return box;
    }
    const img = el('img');
    img.src = `assets/providers/${LOGOS[id]}.svg`;
    img.alt = '';
    img.onerror = letter;
    box.append(img);
    return box;
  }

  /** The services; a core from before this page only knows its two or three keys. */
  function view() {
    const settings = M().state.settings;
    if (!settings) return null;
    if (settings.search) return settings.search;
    const keys = settings.toolKeys || {};
    return {
      first: keys.searchBackend || 'auto',
      old: true,
      services: [
        { id: 'serper', name: 'Serper', own: false, keySet: Boolean(keys.serper), fields: [{ env: 'SERPER_API_KEY', kind: 'key', set: Boolean(keys.serper) }], keyUrl: 'https://serper.dev/api-keys' },
        { id: 'brave', name: 'Brave Search', own: false, keySet: Boolean(keys.brave), fields: [{ env: 'BRAVE_API_KEY', kind: 'key', set: Boolean(keys.brave) }], keyUrl: 'https://api-dashboard.search.brave.com/app/keys' },
        { id: 'duckduckgo', name: 'DuckDuckGo', own: false, keySet: false },
      ],
    };
  }
  /** Something better than DuckDuckGo is set up. */
  const ready = (search) => search.services.some((service) => service.id !== 'duckduckgo' && (service.keySet || (service.own && service.keyIn === 'none')));
  const about = (service) => (service.own ? service.url : t(`search.about.${service.id}`));
  const saveKeys = (keys) => M().send({ type: 'settings-save', keys });

  // ---------- one real search ----------

  /** Draws an answer: the first results, or the reason in words with what the service said under it. */
  function paintTest(out, message) {
    out.hidden = false;
    if (message.ok) {
      const list = el('div', 'search-results');
      for (const result of message.results || []) {
        const row = el('div');
        row.append(el('b', '', result.title || result.link), el('small', '', result.link));
        if (result.snippet) row.append(el('p', '', result.snippet));
        list.append(row);
      }
      out.replaceChildren(el('p', 'oktxt', t('search.test_ok')), list);
      return;
    }
    out.replaceChildren(el('p', 'badtxt', reasonText(message.reason)));
    if (message.detail) out.append(el('p', 'failure-code', message.detail));
  }

  function runTest(frame, out, control) {
    testing = { out, control };
    control.disabled = true;
    out.hidden = false;
    out.replaceChildren(el('p', 'hint', t('search.testing')));
    M().send({ type: 'search-service-test', ...frame });
  }

  function testBox() {
    const out = el('div', 'search-test');
    out.setAttribute('aria-live', 'polite');
    out.hidden = true;
    return out;
  }

  function openTest(service) {
    const out = testBox();
    const query = M().textInput('', t('search.test_words'));
    const go = button('btn pri', t('search.test'), () => runTest({ id: service.id, query: query.value.trim() || undefined }, out, go));
    const popup = Kit().modal({ title: t('search.test_title', { name: service.name }), body: [Kit().field(t('search.test_query'), query), out] });
    // Typing a search is nothing to lose.
    popup.body.addEventListener('input', () => { popup.dirty = false; });
    popup.setFoot([button('btn ghost', t('search.close'), () => popup.done()), go]);
    go.click();
  }

  // ---------- what a built-in service needs ----------

  function openKey(service, old, engine) {
    const inputs = service.fields.map((field) => ({ field, input: M().textInput('', t(field.set ? 'search.key_replace' : field.kind === 'key' ? 'search.key_paste' : 'search.type_here'), field.kind === 'key' || field.kind === 'password' ? 'password' : 'text') }));
    const pick = service.engineEnv ? Kit().select(service.engines.map((id) => [id, ENGINES[id]]), engine || service.engine) : null;
    const link = el('a', 'btn ghost', t('search.get_key'));
    link.href = service.keyUrl;
    link.target = '_blank';
    link.rel = 'noopener noreferrer';
    const out = testBox();
    /** What is typed, by the name of its setting. */
    const typed = () => {
      const keys = Object.fromEntries(inputs.filter(({ input }) => input.value.trim()).map(({ field, input }) => [field.env, input.value.trim()]));
      if (pick) keys[service.engineEnv] = pick.value;
      return keys;
    };
    const test = old ? null : button('btn', t('search.test'), () => runTest({ id: service.id, keys: typed() }, out, test));
    const helps = ['brightdata', 'dataforseo'].includes(service.id) ? el('p', 'hint', t(`search.help.${service.id}`)) : null;
    const popup = Kit().modal({
      title: service.name,
      sub: about(service),
      body: [
        helps,
        ...inputs.map(({ field, input }, index) => Kit().field(t(`search.field.${field.kind}`), input, index === inputs.length - 1 ? t('search.key_kept') : undefined)),
        link,
        pick ? Kit().field(t('search.engine'), pick) : null,
        out,
      ].filter(Boolean),
    });
    popup.setFoot(
      [
        test,
        button('btn pri', t('search.save'), () => {
          const keys = typed();
          if (inputs.some(({ field, input }) => !field.set && !input.value.trim())) return M().toast(t('search.no_key_typed'), null, true);
          if (inputs.every(({ input }) => !input.value.trim()) && (!pick || pick.value === service.engine)) return popup.done();
          saveKeys(keys);
          popup.done();
        }),
      ],
      [
        service.fields.some((field) => field.set)
          ? button('btn danger', t('search.key_remove'), async () => {
              if (!(await Kit().confirmDelete(`API key · ${service.name}`, t('search.key_remove_ask')))) return;
              saveKeys(Object.fromEntries(service.fields.map((field) => [field.env, ''])));
              popup.done();
            })
          : null,
      ],
    );
  }

  // ---------- a service of the user's own ----------

  function openOwn(service) {
    const name = M().textInput(service?.name, t('search.own.name_like'));
    const url = M().textInput(service?.url, 'http://localhost:8080');
    const keyIn = Kit().select(['none', 'bearer', 'header', 'query'].map((kind) => [kind, t(`search.own.key_${kind}`)]), service?.keyIn || 'none', () => arrange());
    const keyName = M().textInput(service?.keyName, '');
    const key = M().textInput('', t(service?.keySet ? 'search.key_replace' : 'search.key_paste'), 'password');
    const nameField = Kit().field(t('search.own.key_name'), keyName);
    const keyField = Kit().field('API key', key, t('search.key_kept'));
    const parts = [
      ['resultsPath', 'results'],
      ['titleField', 'title'],
      ['linkField', 'url'],
      ['snippetField', 'content'],
    ].map(([part, like]) => ({ part, input: M().textInput(service?.[part], like) }));
    const more = el('details', 'search-more');
    more.open = parts.some(({ input }) => input.value);
    const grid = el('div', 'grid2');
    grid.append(...parts.map(({ part, input }) => Kit().field(t(`search.own.${part}`), input)));
    more.append(el('summary', '', t('search.own.where')), el('p', 'hint', t('search.own.where_hint')), grid);
    const out = testBox();
    function arrange() {
      nameField.hidden = keyIn.value !== 'header' && keyIn.value !== 'query';
      keyField.hidden = keyIn.value === 'none';
      keyName.placeholder = keyIn.value === 'query' ? 'api_key' : 'X-API-Key';
    }
    arrange();
    /** The frame of what is typed, or null (said why) when something is missing. */
    const draft = () => {
      if (!name.value.trim() || !url.value.trim()) {
        M().toast(t('search.own.need'), null, true);
        return null;
      }
      const typed = { name: name.value.trim(), url: url.value.trim(), keyIn: keyIn.value, keyName: keyName.value.trim() };
      if (service) typed.id = service.id;
      for (const { part, input } of parts) typed[part] = input.value.trim();
      return { service: typed, ...(key.value.trim() && keyIn.value !== 'none' ? { key: key.value.trim() } : {}) };
    };
    const popup = Kit().modal({
      title: service ? service.name : t('search.own.add'),
      sub: t('search.own.lead'),
      body: [Kit().field(t('search.own.name'), name), Kit().field(t('search.own.url'), url, t('search.own.url_hint')), Kit().field(t('search.own.key_how'), keyIn), nameField, keyField, more, out],
    });
    const test = button('btn', t('search.test'), () => {
      const frame = draft();
      if (frame) runTest(frame, out, test);
    });
    const send = (untested) => {
      const frame = draft();
      if (!frame) return;
      saving = { popup, out, control: save, anyway: () => send(true) };
      save.disabled = true;
      out.hidden = false;
      out.replaceChildren(el('p', 'hint', t('search.testing')));
      M().send({ type: 'search-service-save', ...frame, ...(untested ? { untested: true } : {}) });
    };
    const save = button('btn pri', t('search.save'), () => send(false));
    popup.setFoot(
      [test, save],
      [
        service
          ? button('btn danger', t('search.own.remove'), async () => {
              if (!(await Kit().confirmDelete(service.name, t('search.own.remove_ask')))) return;
              M().send({ type: 'search-service-remove', id: service.id });
              popup.done();
            })
          : null,
      ],
    );
  }

  // ---------- the page ----------

  function serviceCard(service, search) {
    const keyless = service.id === 'duckduckgo';
    const usable = keyless || service.keySet || (service.own && service.keyIn === 'none');
    const first = service.id === search.first || (search.first === 'auto' && service.place === 1);
    const state = first ? ['ok', t('search.first')] : !usable ? ['todo', t(service.fields?.some((field) => field.set) ? 'search.partly' : 'search.no_key')] : service.place ? ['', t('search.backup', { place: service.place })] : ['', t(search.old ? 'search.set' : 'search.unused')];
    const edit = () => (service.own ? openOwn(service) : openKey(service, search.old));
    return Kit().card({
      title: service.name,
      icon: logo(service.id, service.name),
      desc: about(service),
      badges: service.engineEnv && usable ? [ENGINES[service.engine]] : [],
      state,
      cls: 'search-card',
      actions: [
        keyless ? null : { label: t(service.own ? 'search.edit' : service.keySet ? 'search.key_change' : 'search.key_add'), pri: !usable, onClick: edit },
        usable && !search.old ? { label: t('search.test'), onClick: () => openTest(service) } : null,
        usable && !first ? { label: t(keyless ? 'search.use_only' : 'search.use_first'), onClick: () => saveKeys({ MIMI_SEARCH_BACKEND: service.id }) } : null,
      ],
    });
  }

  /** Google and Bing sell no search of their own to new customers: their cards lead to the services that hand their results on. */
  function engineCard(engine, search) {
    const through = search.services.filter((service) => service.engines?.includes(engine));
    return Kit().card({
      title: ENGINES[engine],
      icon: logo(engine, ENGINES[engine]),
      desc: t('search.engine_through', { name: ENGINES[engine] }),
      cls: 'search-card',
      actions: through.map((service) => ({ label: service.name, onClick: () => openKey(service, search.old, engine) })),
    });
  }

  function render() {
    const wrap = el('div');
    const search = view();
    if (!search) {
      M().send({ type: 'settings-get' });
      wrap.append(el('p', 'hint', t('search.loading')));
      return wrap;
    }
    if (!ready(search)) wrap.append(el('p', 'search-notice', t('search.only_duck')));
    if (search.old) wrap.append(el('p', 'hint', t('search.old_core')));
    const chosen = search.services.find((service) => service.id === search.first);
    wrap.append(
      Kit().section(t('search.which'), chosen ? t(chosen.id === 'duckduckgo' ? 'search.now_only' : 'search.now_first', { name: chosen.name }) : t('search.now_auto'), [
        search.first === 'auto' ? null : button('btn ghost', t('search.use_auto'), () => saveKeys({ MIMI_SEARCH_BACKEND: '' })),
        search.old ? null : button('btn pri', t('search.own.add'), () => openOwn(null)),
      ]),
      Kit().grid(search.services.map((service) => serviceCard(service, search))),
    );
    if (!search.old) wrap.append(Kit().section(t('search.engines'), t('search.engines_lead')), Kit().grid(Object.keys(ENGINES).map((engine) => engineCard(engine, search))));
    return wrap;
  }

  function onMessage(message) {
    if (message.type === 'search-service-tested') {
      if (!testing) return;
      paintTest(testing.out, message);
      testing.control.disabled = false;
      testing = null;
      return;
    }
    if (message.type === 'settings') {
      if (saving && message.saved) {
        saving.popup.done();
        saving = null;
      }
    }
  }

  /** An error about this page is shown where the person is looking; true = handled. */
  function onError(message) {
    if (message.requestType === 'search-service-test' && testing) {
      paintTest(testing.out, { ok: false, reason: message.reason, detail: message.message });
      testing.control.disabled = false;
      testing = null;
      return true;
    }
    if (message.requestType === 'search-service-save' && saving) {
      const { out, control, anyway } = saving;
      saving = null;
      control.disabled = false;
      // Without a reason the core refused what was typed, not what the service answered.
      if (message.reason) paintTest(out, { ok: false, reason: message.reason, detail: message.message });
      else out.replaceChildren(el('p', 'badtxt', message.message));
      if (message.reason && message.reason !== 'key') out.append(button('btn ghost sm', t('search.own.save_anyway'), anyway));
      out.scrollIntoView({ block: 'nearest' });
      return true;
    }
    return false;
  }

  window.MimiHooks = window.MimiHooks || {};
  window.MimiHooks.search = { render, onMessage, onError, ready: () => { const search = view(); return !search || ready(search); } };
})();
