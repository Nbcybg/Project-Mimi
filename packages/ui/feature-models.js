// Model dropdown + Hub usage history (design/model-dropdown-mockup.html, made real).
// One picker component everywhere a model is chosen: search, ★ favorites, Presets,
// recent 5 (hidden while searching), then collapsible provider groups. Row icons are
// model-family marks on brand-colour tiles (white glyph), provider headers are the
// provider's own mark. Favorites/recent/efforts live in client storage keys
// `mimi.modelPick.*`, which the app syncs through `ui-set` like other shared prefs.
(() => {
  'use strict';
  const M = () => window.Mimi;
  const el = (tag, cls, text) => M().el(tag, cls, text);
  const button = (cls, text, onClick, title) => M().button(cls, text, onClick, title);

  const EFFORTS = ['none', 'minimal', 'low', 'medium', 'high', 'xhigh', 'max'];
  let pickerSeq = 0;
  const ICON_SHIFT = {
    deepseek: 'translate(3.1%,3.1%)',
    'claude-agent': 'translate(-1.6%,1.8%)',
    'google-g': 'translate(1.4%,-1.8%)',
    anthropic: 'translate(1.2%,-2.3%)',
    groq: 'translate(-2.3%,1.5%)',
    meta: 'translate(0.9%,0.1%)',
  };
  const BRAND_COLORS = {
    deepseek: '#4D6BFE', 'claude-agent': '#D97757', 'google-g': '#4285F4', anthropic: '#181818',
    meta: '#0082FB', openai: '#000000', chatgpt: '#000000', zai: '#000000', 'opencode-go': '#000000', groq: '#F55036',
  };
  const providerOf = (ref) => {
    const text = String(ref || '');
    const slash = text.indexOf('/');
    return slash > 0 ? text.slice(0, slash) : '';
  };
  const modelNameOf = (ref) => {
    const text = String(ref || '');
    const slash = text.indexOf('/');
    return slash >= 0 ? text.slice(slash + 1) : text;
  };
  const stripInstance = (id) => String(id || '').replace(/-\d+$/, '');

  /** Logo file for a provider id (group header), mirroring Windows ProviderLogos.ProviderLogo. */
  function providerLogoFile(providerId) {
    let id = stripInstance(providerId || '');
    const aliases = {
      'chatgpt-plan': 'chatgpt', 'claude-subscription': 'anthropic', 'claude-acp': 'anthropic', 'claude-plan': 'anthropic',
      antigravity: 'google-g', 'antigravity-cli': 'google-g', 'gemini-cli': 'google-g', 'codex-acp': 'openai', 'copilot-cli': 'github-copilot',
      google: 'google-g', 'google-ultra': 'google-g',
    };
    if (aliases[id]) id = aliases[id];
    return id;
  }

  /** Model-family mark for a model name/ref: family first, then the provider, then monogram. */
  function familyForModel(refOrName, providerId) {
    const name = modelNameOf(refOrName).toLowerCase();
    const provider = providerId || providerOf(refOrName);
    if (name.startsWith('deepseek')) return { file: 'deepseek', label: 'DeepSeek' };
    if (name.startsWith('claude')) return { file: 'claude-agent', label: 'Claude' };
    if (name.startsWith('gemini')) return { file: 'google-g', label: 'Google (Gemini)' };
    if (name.startsWith('gpt') || name.startsWith('text-embedding') || name.startsWith('tts')) return { file: 'openai', label: 'OpenAI' };
    if (name.startsWith('glm')) return { file: 'zai', label: 'Z.ai' };
    if (name.startsWith('llama')) return { file: 'meta', label: 'Meta' };
    return { file: providerLogoFile(provider), label: provider || '' };
  }

  /** A brand tile: white glyph (web filter) on the brand colour; OpenCode Go keeps its colours on white. */
  function brandTile(file, label, sizeClass = 'sm') {
    const raw = file === 'opencode-go';
    const box = el('span', `mp-logo ${sizeClass}${raw ? ' raw' : ''}`);
    box.style.background = raw ? '#fff' : BRAND_COLORS[file] || '#444444';
    box.title = label || file || '';
    const letter = ((label || file || '?')[0] || '?').toUpperCase();
    if (file) {
      const img = el('img');
      img.src = `assets/providers/${encodeURIComponent(file)}.svg`;
      img.alt = '';
      img.loading = 'lazy';
      if (!raw && ICON_SHIFT[file]) img.style.transform = ICON_SHIFT[file];
      img.onerror = () => { img.remove(); box.textContent = letter; box.style.color = '#fff'; };
      box.append(img);
    } else {
      box.textContent = letter;
      box.style.color = '#fff';
    }
    return box;
  }
  const familyTile = (model, sizeClass) => {
    const family = familyForModel(model.ref || model.name || '', model.provider);
    return brandTile(family.file, family.label || modelNameOf(model.ref || ''), sizeClass);
  };
  const familyTileForRef = (ref, sizeClass = 'sm') => {
    const family = familyForModel(ref, providerOf(ref));
    return brandTile(family.file, family.label || modelNameOf(ref), sizeClass);
  };
  const providerTile = (providerId, providerName, sizeClass = 'sm') =>
    brandTile(providerLogoFile(providerId), providerName || providerId, sizeClass);

  const money = (n) => (n === null || n === undefined ? null : `$${Number(n).toFixed(2)}`);
  function priceOf(model) {
    if (!model || model.costUnknown || !model.cost || model.cost.input === null || model.cost.input === undefined) return null;
    return { input: model.cost.input, output: model.cost.output ?? null, cacheRead: model.cost.cacheRead ?? null };
  }
  /** "in · out/1M" for a row; null when the price is unknown (never $0). */
  function priceText(model) {
    const price = priceOf(model);
    if (!price) return null;
    return `${money(price.input)} · ${price.output === null ? '—' : money(price.output)}/1M`;
  }
  /** The preset knobs it actually sets, as [label, value] pairs (no chip for a default). */
  function paramChips(preset) {
    const chips = [];
    if (preset.temperature !== undefined && preset.temperature !== null) chips.push(['temp', preset.temperature]);
    if (preset.topP !== undefined && preset.topP !== null) chips.push(['top-p', preset.topP]);
    if (preset.topK !== undefined && preset.topK !== null) chips.push(['top-k', preset.topK]);
    if (preset.maxOutputTokens !== undefined && preset.maxOutputTokens !== null) chips.push(['max', preset.maxOutputTokens]);
    if (preset.reasoning) chips.push(['reasoning', preset.reasoning]);
    return chips;
  }

  const normalizeModel = (model, providerNames) => {
    const provider = model.provider || providerOf(model.ref);
    return {
      ...model,
      name: modelNameOf(model.ref),
      provider,
      providerName: providerNames.get(provider) || model.providerName || provider,
      type: model.type || '—',
    };
  };

  /**
   * The picker's tree (pure, so it is unit-tested): favorites → presets → recent 5
   * (hidden while searching) → provider groups. Provider groups carry showProvider=false.
   */
  function groupModels({ models, presets = [], favorites = [], recent = [], query = '', collapsed = new Set(), providerNames = new Map() }) {
    const kw = String(query || '').trim().toLowerCase();
    const words = kw.split(/\s+/).filter(Boolean);
    const match = (model) => !words.length || words.every((w) =>
      `${model.name} ${model.ref} ${model.providerName} ${model.type}`.toLowerCase().includes(w));
    const list = (models || []).map((model) => normalizeModel(model, providerNames));
    const byRef = new Map(list.map((model) => [model.ref.toLowerCase(), model]));
    const groups = [];
    const favs = (favorites || []).map((ref) => byRef.get(String(ref).toLowerCase())).filter((m) => m && match(m));
    if (favs.length) groups.push({ kind: 'favorites', models: favs, presets: [], showProvider: true, collapsed: false });
    const foundPresets = (presets || []).filter((preset) => {
      const model = byRef.get(String(preset.model).toLowerCase());
      if (!model) return false;
      return match(model) || (words.length > 0 && words.every((w) => preset.name.toLowerCase().includes(w)));
    });
    if (foundPresets.length) groups.push({ kind: 'presets', models: [], presets: foundPresets, showProvider: true, collapsed: false });
    if (!kw) {
      const lately = (recent || []).slice(0, 5).map((ref) => byRef.get(String(ref).toLowerCase())).filter(Boolean);
      if (lately.length) groups.push({ kind: 'recent', models: lately, presets: [], showProvider: true, collapsed: false });
    }
    const byProvider = new Map();
    for (const model of list) {
      if (!match(model)) continue;
      if (!byProvider.has(model.provider)) byProvider.set(model.provider, []);
      byProvider.get(model.provider).push(model);
    }
    for (const provider of [...byProvider.keys()].sort((a, b) =>
      String(byProvider.get(a)[0].providerName).localeCompare(String(byProvider.get(b)[0].providerName), undefined, { sensitivity: 'base' }))) {
      const isCollapsed = !kw && collapsed.has(provider);
      const groupModelsList = byProvider.get(provider).sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }));
      groups.push({
        kind: 'provider', provider, providerName: groupModelsList[0].providerName,
        models: isCollapsed ? [] : groupModelsList, allModels: groupModelsList,
        presets: [], showProvider: false, collapsed: isCollapsed,
      });
    }
    return groups;
  }

  // ----- client-local pick state (synced keys, see the header of this file) -----
  const readList = (key) => {
    try { const parsed = JSON.parse(M().store.get(key) || '[]'); return Array.isArray(parsed) ? parsed.filter((x) => typeof x === 'string') : []; } catch { return []; }
  };
  const writeList = (key, list) => M().store.set(key, JSON.stringify(list));
  const favoritesOf = () => readList('mimi.modelPick.favorites');
  const recentOf = () => readList('mimi.modelPick.recent');
  const touchRecent = (ref) => {
    const next = [ref, ...recentOf().filter((item) => item !== ref)].slice(0, 5);
    writeList('mimi.modelPick.recent', next);
  };
  const effortOf = (ref) => M().store.get(`mimi.modelPick.effort.${ref}`) || 'default';
  const setEffort = (ref, effort) => M().store.set(`mimi.modelPick.effort.${ref}`, effort);

  /**
   * The model dropdown as a form field: an element with a `.value` (preset name or model
   * ref, '' = the empty choice), so existing form code reads it like the old <select>.
   */
  function createPicker(opts = {}) {
    const settings = () => M().state.settings || { models: [], presets: [], providers: [] };
    const fits = opts.fits || (() => true);
    let value = opts.current || '';
    let notifyChange = null;
    const field = el('div', 'mp-field');
    field.dataset.modelpick = '1';
    const trigger = el('button', 'mp-trigger');
    trigger.type = 'button';
    const triggerText = el('span', 'mp-trigger-text');
    const caret = el('span', 'mp-caret', '▾');
    // The trigger is [triggerText, caret] from the start: paintTrigger only repaints the
    // text span — a span that was never appended left the button showing just "▾".
    trigger.append(triggerText, caret);
    const panel = el('div', 'mp-panel');
    panel.hidden = true;
    panel.id = `mp-panel-${++pickerSeq}`;
    panel.setAttribute('role', 'listbox');
    trigger.setAttribute('aria-haspopup', 'listbox');
    trigger.setAttribute('aria-expanded', 'false');
    trigger.setAttribute('aria-controls', panel.id);
    field.append(trigger, panel);

    // One open/close path for every exit (toggle, selection, Escape, click outside,
    // scroll of the page around the panel, resize), with its listeners removed on close.
    // Scrolling the panel's own list never closes it — that is the list being read.
    let panelListening = false;
    function removePanelListeners() {
      document.removeEventListener('pointerdown', onPanelPointerDown, true);
      document.removeEventListener('keydown', onPanelKeyDown, true);
      window.removeEventListener('scroll', onPanelScroll, true);
      window.removeEventListener('resize', onPanelResize);
      panelListening = false;
    }
    function closePanel(restoreFocus = false) {
      panel.hidden = true;
      trigger.setAttribute('aria-expanded', 'false');
      removePanelListeners();
      if (restoreFocus) trigger.focus();
    }
    function onPanelScroll(event) {
      if (!field.isConnected) return closePanel();
      if (event.target instanceof Node && panel.contains(event.target)) return;
      closePanel();
    }
    function onPanelResize() {
      closePanel();
    }
    function onPanelPointerDown(event) {
      if (!field.isConnected) return closePanel();
      if (!field.contains(event.target)) closePanel();
    }
    function onPanelKeyDown(event) {
      if (!field.isConnected) return closePanel();
      if (event.key === 'Escape') {
        event.preventDefault();
        closePanel(true);
      }
    }
    function openPanel() {
      panel.hidden = false;
      trigger.setAttribute('aria-expanded', 'true');
      // Fixed against the trigger's rect: a wide panel inside a narrow form column (or a
      // scrolling pane) would otherwise be clipped by the pane it overflows.
      const rect = trigger.getBoundingClientRect();
      const wide = Math.min(640, window.innerWidth - 16);
      panel.style.left = `${Math.min(Math.max(rect.left, 8), Math.max(8, window.innerWidth - wide - 8))}px`;
      panel.style.right = 'auto';
      panel.style.top = rect.bottom + 540 > window.innerHeight
        ? `${Math.max(8, rect.top - 546)}px`
        : `${rect.bottom + 6}px`;
      renderList();
      search.focus();
      if (!panelListening) {
        document.addEventListener('pointerdown', onPanelPointerDown, true);
        document.addEventListener('keydown', onPanelKeyDown, true);
        window.addEventListener('scroll', onPanelScroll, true);
        window.addEventListener('resize', onPanelResize);
        panelListening = true;
      }
    }

    const modelsNow = () => (settings().models || []).filter(fits);
    const presetsNow = () => (opts.withPresets === false ? [] : settings().presets || []).filter((preset) => {
      const model = (settings().models || []).find((entry) => entry.ref === preset.model);
      return !model || fits(model);
    });
    const providerNamesNow = () => new Map((settings().providers || []).map((p) => [p.id, p.name || p.id]));

    function labelFor(val) {
      if (!val) return opts.emptyLabel ? `— ${opts.emptyLabel} —` : 'เลือกโมเดล…';
      const preset = presetsNow().find((p) => p.name === val);
      if (preset) return `${preset.name} → ${modelNameOf(preset.model)}`;
      const model = modelsNow().find((m) => m.ref === val);
      if (model) return modelNameOf(model.ref);
      const extra = (opts.extraChoices || []).find((c) => c.value === val);
      return extra ? extra.label : val;
    }
    function paintTrigger() {
      triggerText.replaceChildren();
      const preset = presetsNow().find((p) => p.name === value);
      const model = modelsNow().find((m) => m.ref === value);
      if (preset) {
        const m = (settings().models || []).find((entry) => entry.ref === preset.model);
        if (m) triggerText.append(familyTile(m));
        triggerText.append(el('span', 'mp-trigger-name', `${preset.name} → ${modelNameOf(preset.model)}`));
      } else if (model) {
        triggerText.append(familyTile(model));
        triggerText.append(el('span', 'mp-trigger-name mono', modelNameOf(model.ref)));
        if (model.reasoning) triggerText.append(el('span', 'mp-eff-chip', `effort: ${effortOf(model.ref)}`));
      } else {
        triggerText.append(el('span', 'mp-trigger-name', labelFor(value)));
      }
      // Keep the one caret last, whatever repainted the text span before it.
      if (triggerText.parentElement !== trigger) trigger.prepend(triggerText);
      if (caret.parentElement !== trigger) trigger.append(caret);
      else if (trigger.lastElementChild !== caret) trigger.append(caret);
    }
    function setValue(next, fire = true) {
      value = next || '';
      paintTrigger();
      if (fire) {
        field.dispatchEvent(new Event('change', { bubbles: true }));
        notifyChange?.();
      }
    }
    Object.defineProperty(field, 'value', {
      get: () => value,
      set: (next) => { value = next || ''; paintTrigger(); },
    });
    Object.defineProperty(field, 'onchange', {
      get: () => notifyChange,
      set: (fn) => { notifyChange = fn; },
    });
    Object.defineProperty(field, 'disabled', {
      get: () => trigger.disabled,
      set: (off) => { trigger.disabled = Boolean(off); },
    });
    field._firstValue = () => {
      const presets = presetsNow();
      if (presets.length) return presets[0].name;
      const models = modelsNow();
      if (!models.length) return '';
      // A chat model first: the first listed model (sorted by name) may be an embedding,
      // which must not silently become the chat default. An unknown type counts as usable.
      const chat = models.find((model) => model.type === 'chat');
      const unknown = models.find((model) => model.type === undefined || model.type === null || model.type === '—');
      return (chat ?? unknown ?? models[0]).ref;
    };
    if (!value && !opts.emptyLabel && opts.defaultFirst !== false) value = field._firstValue();

    const collapsed = new Set();
    let openEffortFor = null;

    function effortCell(model) {
      if (!model.reasoning) return el('span', 'mp-effort mp-effort-none', '—');
      const btn = el('button', 'mp-effort', `effort: ${effortOf(model.ref)} ›`);
      btn.type = 'button';
      btn.title = 'เลือก reasoning effort (ไม่เปลี่ยนโมเดล)';
      btn.onclick = (event) => { event.stopPropagation(); openEffortFor = openEffortFor === model.ref ? null : model.ref; renderList(); };
      return btn;
    }
    function effortBox(model) {
      const box = el('div', 'mp-efforts');
      box.append(el('div', 'mp-efforts-h', `reasoning effort — ${model.name}`));
      for (const effort of ['default', ...EFFORTS]) {
        const cur = effortOf(model.ref);
        const row = el('button', 'mp-effort-opt', effort === 'default' ? 'ค่าเริ่มต้นของโมเดล' : effort);
        row.type = 'button';
        if (effort === cur) row.append(el('span', '', '✓'));
        row.onclick = (event) => {
          event.stopPropagation();
          setEffort(model.ref, effort);
          openEffortFor = null;
          if (value === model.ref) paintTrigger();
          renderList();
        };
        box.append(row);
      }
      return box;
    }
    function priceCell(model) {
      const price = priceOf(model);
      if (!price) {
        const warn = el('span', 'mp-price unknown', 'ไม่ทราบราคา');
        warn.title = 'API/catalog ไม่ทราบราคา — ไม่ใช่ $0';
        return warn;
      }
      const out = price.output === null ? '—' : money(price.output);
      const cell = el('span', 'mp-price', `${money(price.input)} · ${out}/1M`);
      cell.title = `input ${money(price.input)} · output ${out} · cache read ${price.cacheRead === null ? '—' : money(price.cacheRead)} ต่อ 1M tokens`;
      return cell;
    }
    function typeCell(model) {
      return el('span', `mp-type ${model.type}`, model.type || '—');
    }
    function starButton(model) {
      const isFav = favoritesOf().includes(model.ref);
      const btn = el('button', `mp-star${isFav ? ' on' : ''}`, isFav ? '★' : '☆');
      btn.type = 'button';
      btn.title = isFav ? 'เอาออกจากรายการโปรด' : 'เพิ่มในรายการโปรด';
      btn.onclick = (event) => {
        event.stopPropagation();
        const favs = favoritesOf();
        writeList('mimi.modelPick.favorites', isFav ? favs.filter((f) => f !== model.ref) : [model.ref, ...favs]);
        renderList();
      };
      return btn;
    }
    function selectModel(model) {
      touchRecent(model.ref);
      setValue(model.ref);
      closePanel(true);
    }
    function modelRow(model, showProvider) {
      const row = el('div', `mp-row${showProvider ? '' : ' noprov'}${value === model.ref ? ' sel' : ''}`);
      row.dataset.ref = model.ref;
      row.tabIndex = 0;
      row.setAttribute('role', 'option');
      row.setAttribute('aria-selected', String(value === model.ref));
      row.append(familyTile(model));
      const name = el('span', 'mp-name mono', model.name);
      name.title = model.ref;
      row.append(name);
      if (showProvider) row.append(el('span', 'mp-provider', model.providerName));
      row.append(typeCell(model), priceCell(model), starButton(model), effortCell(model));
      row.onclick = () => selectModel(model);
      row.onkeydown = (event) => {
        if (event.target !== row) return;
        if (event.key === 'Enter' || event.key === ' ') {
          event.preventDefault();
          selectModel(model);
        }
      };
      const host = el('div', 'mp-row-host');
      host.append(row);
      if (openEffortFor === model.ref) host.append(effortBox(model));
      return host;
    }
    function selectPreset(preset) {
      setValue(preset.name);
      closePanel(true);
    }
    function presetRow(preset) {
      const model = (settings().models || []).find((entry) => entry.ref === preset.model);
      const row = el('div', `mp-row${value === preset.name ? ' sel' : ''}`);
      row.dataset.preset = preset.name;
      row.tabIndex = 0;
      row.setAttribute('role', 'option');
      row.setAttribute('aria-selected', String(value === preset.name));
      if (model) row.append(familyTile(model)); else row.append(familyTileForRef(preset.model));
      const name = el('span', 'mp-name', preset.name);
      name.title = `preset: ${preset.name} → ${preset.model}`;
      const arrow = el('span', 'faint', ` → ${modelNameOf(preset.model)}`);
      name.append(arrow);
      row.append(name);
      row.append(el('span', 'mp-provider', model ? (providerNamesNow().get(providerOf(model.ref)) || providerOf(model.ref)) : providerOf(preset.model)));
      row.append(model ? typeCell(normalizeModel(model, providerNamesNow())) : el('span', 'mp-type', '—'));
      row.append(model ? priceCell(model) : el('span', 'mp-price unknown', 'ไม่ทราบราคา'));
      row.append(el('span', ''));
      const chip = el('span', 'mp-effort fixed', preset.reasoning ? `effort: ${preset.reasoning}` : 'effort: preset');
      chip.title = paramChips(preset).map(([k, v]) => `${k} ${v}`).join(' · ') || preset.name;
      row.append(chip);
      row.onclick = () => selectPreset(preset);
      row.onkeydown = (event) => {
        if (event.target !== row) return;
        if (event.key === 'Enter' || event.key === ' ') {
          event.preventDefault();
          selectPreset(preset);
        }
      };
      const host = el('div', 'mp-row-host');
      host.append(row);
      return host;
    }

    const search = el('input', 'mp-search');
    search.type = 'search';
    search.placeholder = 'ค้นหาโมเดล / provider / ประเภท…';
    const listHost = el('div', 'mp-list');
    function renderList() {
      listHost.replaceChildren();
      const query = search.value;
      const groups = groupModels({
        models: modelsNow(), presets: presetsNow(), favorites: favoritesOf(), recent: recentOf(),
        query, collapsed, providerNames: providerNamesNow(),
      });
      const headingFor = (kind) => kind === 'favorites' ? '★ รายการโปรด' : kind === 'presets' ? '🎛 Preset' : '◷ ใช้ล่าสุด';
      for (const extra of opts.extraChoices || []) {
        const row = el('button', 'mp-extra', extra.label);
        row.type = 'button';
        row.setAttribute('role', 'option');
        row.setAttribute('aria-selected', String(value === extra.value));
        row.onclick = () => { setValue(extra.value); closePanel(true); };
        listHost.append(row);
      }
      if (opts.emptyLabel) {
        const row = el('button', 'mp-extra', `— ${opts.emptyLabel} —`);
        row.type = 'button';
        row.setAttribute('role', 'option');
        row.setAttribute('aria-selected', String(!value));
        if (!value) row.classList.add('sel');
        row.onclick = () => { setValue(''); closePanel(true); };
        listHost.append(row);
      }
      if (!groups.length && !opts.emptyLabel && !(opts.extraChoices || []).length) {
        listHost.append(el('div', 'mp-empty', `ไม่พบโมเดลที่ตรงกับ “${query}”`));
      }
      for (const group of groups) {
        if (group.kind === 'provider') {
          const head = el('button', 'mp-prov-head');
          head.type = 'button';
          head.append(providerTile(group.provider, group.providerName));
          head.append(el('span', '', group.providerName || group.provider));
          head.append(el('span', 'mp-prov-count', `${group.allModels.length} โมเดล ${group.collapsed ? '▸' : '▾'}`));
          head.onclick = () => {
            if (collapsed.has(group.provider)) collapsed.delete(group.provider); else collapsed.add(group.provider);
            renderList();
          };
          listHost.append(head);
          for (const model of group.models) listHost.append(modelRow(model, false));
        } else {
          const head = el('div', 'mp-grp-h', headingFor(group.kind));
          const count = group.kind === 'presets' ? group.presets.length : group.models.length;
          head.append(el('span', 'mp-count', group.kind === 'presets' ? `${count} ชุดค่า` : `${count} รายการ`));
          listHost.append(head);
          for (const model of group.models) listHost.append(modelRow(model, true));
          for (const preset of group.presets) listHost.append(presetRow(preset));
        }
      }
    }
    search.oninput = renderList;
    panel.append(el('label', 'mp-searchbox', '⌕ '), search, listHost);
    panel.querySelector('.mp-searchbox').append(search);
    const foot = el('div', 'mp-foot');
    foot.append(el('span', '', 'ราคาเป็น USD ต่อ 1M tokens (in · out)'));
    panel.append(foot);
    trigger.onclick = () => {
      if (panel.hidden) openPanel();
      else closePanel();
    };
    paintTrigger();
    return field;
  }

  // ----- Hub: usage history -----
  const usageState = { rows: [], rangeH: 24, filters: new Set(), query: '', asked: false };
  const OUTCOME_FILTERS = ['success', 'fail', 'reject', 'cancel', '400', '402', '429', '500'];
  const fmtNum = (n) => Number(n || 0).toLocaleString('en-US');
  const dash = (v) => (v === null || v === undefined || v === '' ? '—' : String(v));
  const fmtDateOf = (iso) => {
    const date = new Date(iso);
    if (Number.isNaN(date.getTime())) return dash(iso);
    const locale = window.MimiI18n?.current?.() === 'th' ? 'th-TH' : 'en-GB';
    return date.toLocaleString(locale, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit', second: '2-digit' });
  };
  const fmtDuration = (ms) => {
    if (ms === null || ms === undefined) return '—';
    return ms >= 1000 ? `${(ms / 1000).toFixed(1)} s` : `${Math.round(ms)} ms`;
  };
  const outcomeOf = (row) => row.outcome || (row.httpStatus !== null && row.httpStatus !== undefined ? (row.httpStatus >= 400 ? 'fail' : 'success') : 'success');
  const providerNameOf = (id) => ((M().state.settings?.providers || []).find((p) => p.id === id)?.name) || id;
  // inputTokens already includes cache-read tokens (see ModelUsageView), so the total is
  // in + out; cache read is shown alongside, never added a second time.
  const totalTokens = (row) => (row.inputTokens || 0) + (row.outputTokens || 0);
  /** The one price text a row shows everywhere: list and detail must agree. */
  const usagePriceText = (row) =>
    row.costUnknown ? (outcomeOf(row) === 'success' ? 'ไม่ทราบราคา' : '—') : `$${Number(row.costUsd || 0).toFixed(4)}`;
  function httpBadge(row) {
    const outcome = outcomeOf(row);
    if (row.httpStatus === null || row.httpStatus === undefined) {
      return el('span', 'mp-http mut', outcome === 'cancel' ? 'cancel' : outcome === 'reject' ? 'reject' : outcome);
    }
    const cls = row.httpStatus === 200 ? 'ok' : row.httpStatus === 402 || row.httpStatus === 429 ? 'warn' : 'bad';
    return el('span', `mp-http ${cls}`, String(row.httpStatus));
  }
  function headerTable(pairs, mode) {
    const wrap = el('div', `mp-htable-wrap${mode === 'h' ? ' scroll' : ''}`);
    const table = el('table', `mp-htable${mode === 'h' ? ' horiz' : ''}`);
    const thead = el('thead'); const headRow = el('tr');
    if (mode === 'h') { for (const [k] of pairs) headRow.append(el('th', '', k)); }
    else { headRow.append(el('th', '', 'Header'), el('th', '', 'Value')); }
    thead.append(headRow);
    const tbody = el('tbody');
    if (mode === 'h') {
      const row = el('tr');
      for (const [, v] of pairs) row.append(el('td', '', v));
      tbody.append(row);
    } else {
      for (const [k, v] of pairs) {
        const row = el('tr');
        row.append(el('td', 'mp-hk', k), el('td', '', v));
        tbody.append(row);
      }
    }
    table.append(thead, tbody);
    wrap.append(table);
    return wrap;
  }
  function openUsageDetail(row) {
    const Kit = window.MimiKit;
    const settingsModels = (M().state.settings?.models || []);
    const modelEntry = settingsModels.find((m) => m.ref === `${row.provider}/${row.model}`);
    const outcome = outcomeOf(row);
    const headerPairs = Object.entries(row.headers || {});
    const kvRows = (pairs) => {
      const grid = el('div', 'mp-kv');
      for (const [k, v, cls] of pairs) grid.append(el('span', '', k), el('span', cls || '', v));
      return grid;
    };
    const section = (title, pairs) => {
      const box = el('div', 'mp-msec');
      box.append(el('h4', '', title), kvRows(pairs));
      return box;
    };
    // Same number the list row shows, whatever the outcome — a failed call that billed
    // tokens did cost money, and the detail must not claim it was free.
    const costText = row.costUnknown ? 'ไม่ทราบราคา (cost_unknown)' : usagePriceText(row);
    const headerHost = el('div');
    let headerMode = 'v';
    const paintHeaders = () => headerHost.replaceChildren(headerTable(headerPairs.length ? headerPairs : [['accept', '—'], ['content-type', '—'], ['user-agent', dash(row.userAgent)], ['x-opencode-session', dash(row.sessionId)]], headerMode));
    paintHeaders();
    const seg = el('div', 'mp-seg');
    for (const [mode, label] of [['v', 'แนวตั้ง'], ['h', 'แนวนอน']]) {
      const b = el('button', mode === headerMode ? 'on' : '', label);
      b.type = 'button';
      b.onclick = () => { headerMode = mode; seg.querySelectorAll('button').forEach((x) => x.classList.toggle('on', x === b)); paintHeaders(); };
      seg.append(b);
    }
    const headerSection = el('div', 'mp-msec');
    const headerTitle = el('h4', '', 'Request headers ');
    headerTitle.append(seg);
    headerSection.append(headerTitle, headerHost);
    const head = el('div', 'mp-modal-head');
    head.append(familyTileForRef(`${row.provider}/${row.model}`, 'lg'));
    const titles = el('div');
    titles.append(el('h3', '', modelNameOf(`${row.model}`) || row.model));
    titles.append(el('div', 'muted', `${row.provider}/${row.model} · ${row.httpStatus != null ? `HTTP ${row.httpStatus}` : outcome} · ${fmtDateOf(row.createdAt)}`));
    head.append(titles);
    const dur = el('div', 'mp-dur');
    dur.append(el('b', '', fmtDuration(row.durationMs)), el('span', '', 'เวลาทั้ง turn นี้'));
    head.append(dur);
    const body = [
      head,
      section('Request', [
        ['Request ID', dash(row.requestId)],
        ['HTTP status', row.httpStatus != null ? String(row.httpStatus) : `— (${outcome})`, row.httpStatus === 200 ? 'mp-ok' : row.httpStatus === 402 || row.httpStatus === 429 ? 'mp-warn' : row.httpStatus != null ? 'mp-bad' : ''],
        ['Stop reason', dash(row.stopReason)],
        ['Endpoint', dash(row.endpoint)],
        ['Method', dash(row.method)],
        ['Streaming', row.streaming === null || row.streaming === undefined ? '—' : row.streaming ? 'yes (SSE)' : 'no'],
        ['Protocol', dash(row.protocol)],
        ['Product', dash(row.product)],
        ['Time to first token (TTFT)', row.ttftMs != null ? `${fmtNum(row.ttftMs)} ms` : '—'],
      ]),
      section('Model', [
        ['Model name', row.model],
        ['Provider', providerNameOf(row.provider)],
        ['Type (จาก API)', modelEntry?.type || '—'],
      ]),
      section('Tokens', [
        ['Input', fmtNum(row.inputTokens || 0)],
        ['Output', fmtNum(row.outputTokens || 0)],
        ['Reasoning', fmtNum(row.reasoningTokens || 0)],
        ['Cache read', fmtNum(row.cacheReadTokens || 0)],
        ['Cache write', fmtNum(row.cacheWriteTokens || 0)],
        ['รวม (in+out)', fmtNum(totalTokens(row))],
        ['Cost', costText],
      ]),
      section('Identity / Client', [
        ['Agent name', dash(row.agent)],
        ['Session', dash(row.sessionId)],
        ['User agent', dash(row.userAgent)],
        ['Location', dash(row.location)],
      ]),
      headerSection,
    ];
    if (Kit?.modal) {
      const popup = Kit.modal({ title: `${row.provider}/${row.model}`, size: 'wide', body });
      popup.setFoot([button('btn', 'ปิด', () => popup.close())]);
    } else {
      M().toast(`${row.provider}/${row.model}`, fmtDateOf(row.createdAt));
    }
  }
  function askUsage() {
    usageState.asked = true;
    M().send({ type: 'model-usage', limit: 200, sinceHours: usageState.rangeH });
  }
  function renderUsage(panel) {
    panel.replaceChildren();
    const wrap = el('div', 'mp-logs');
    wrap.append(el('h3', '', 'ประวัติการใช้งานโมเดล'));
    const toolbar = el('div', 'mp-toolbar');
    const seg = el('div', 'mp-seg');
    for (const [hours, label] of [[1, '1 ชั่วโมง'], [24, '1 วัน'], [168, '7 วัน'], [720, '30 วัน']]) {
      const b = button(hours === usageState.rangeH ? 'on' : '', label, () => { usageState.rangeH = hours; askUsage(); renderUsage(panel); });
      seg.append(b);
    }
    toolbar.append(seg);
    const chips = el('span', 'mp-fchips');
    for (const key of OUTCOME_FILTERS) {
      const count = usageState.rows.filter((r) => key === outcomeOf(r) || String(r.httpStatus) === key).length;
      const chip = el('button', `mp-fchip${usageState.filters.has(key) ? ' on' : ''}`, key);
      chip.type = 'button';
      chip.append(el('span', 'mp-fchip-c', String(count)));
      chip.onclick = () => {
        if (usageState.filters.has(key)) usageState.filters.delete(key); else usageState.filters.add(key);
        renderUsage(panel);
      };
      chips.append(chip);
    }
    toolbar.append(chips);
    const search = el('input', 'mp-log-search');
    search.type = 'search';
    search.placeholder = 'ค้นหาโมเดล / provider / agent…';
    search.value = usageState.query;
    search.oninput = () => { usageState.query = search.value; renderUsageRows(wrap); };
    toolbar.append(el('label', 'mp-log-searchbox', '⌕ '), search);
    wrap.append(toolbar);
    const rowsHost = el('div'); rowsHost.id = 'mp-log-rows';
    wrap.append(rowsHost);
    panel.append(wrap);
    renderUsageRows(wrap);
    if (!usageState.asked) askUsage();
  }
  function renderUsageRows(wrap) {
    const host = wrap.querySelector('#mp-log-rows');
    if (!host) return;
    host.replaceChildren();
    const q = usageState.query.trim().toLowerCase();
    const rows = usageState.rows
      .filter((r) => !usageState.filters.size || [...usageState.filters].some((k) => k === outcomeOf(r) || String(r.httpStatus) === k))
      .filter((r) => !q || `${r.provider}/${r.model} ${r.agent}`.toLowerCase().includes(q));
    const okN = rows.filter((r) => outcomeOf(r) === 'success').length;
    const incomplete = rows.some((r) => r.costUnknown && outcomeOf(r) === 'success');
    const totCost = rows.reduce((s, r) => s + (r.costUnknown ? 0 : Number(r.costUsd || 0)), 0);
    const summary = el('div', 'mp-summary');
    const rangeLabel = usageState.rangeH === 1 ? '1 ชม.' : usageState.rangeH === 24 ? '1 วัน' : usageState.rangeH === 168 ? '7 วัน' : '30 วัน';
    for (const [label, value] of [
      ['calls', fmtNum(rows.length)],
      ['success', `${rows.length ? Math.round((okN / rows.length) * 100) : 0}%`],
      ['fail/reject/cancel', fmtNum(rows.length - okN)],
      ['tokens รวม', fmtNum(rows.reduce((s, r) => s + totalTokens(r), 0))],
      ['ค่าใช้จ่าย', `$${totCost.toFixed(4)}${incomplete ? ' *' : ''}`],
      ['ช่วงเวลา', rangeLabel],
    ]) {
      const item = el('span', '', `${label} `);
      item.append(el('b', '', value));
      summary.append(item);
    }
    host.append(summary);
    const table = el('div', 'mp-table mp-log-table');
    const head = el('div', 'hd');
    for (const label of ['วันที่ · เวลา', 'HTTP', 'โมเดล', 'ผู้ให้บริการ', 'agent', 'TTFT', 'tokens (รวม · in/out/cache)', 'ราคา', '']) head.append(el('span', '', label));
    table.append(head);
    if (!rows.length) {
      table.append(el('div', 'mp-empty', 'ไม่มีรายการในช่วงนี้ตามตัวกรอง — ลองขยายช่วงเวลาเป็น 7 วัน / 30 วัน'));
    }
    for (const row of rows) {
      const line = el('div', 'mp-logrow');
      line.append(el('span', 'mono', fmtDateOf(row.createdAt)));
      line.append(httpBadge(row));
      const modelCell = el('span', 'mp-modelcell');
      modelCell.append(familyTileForRef(`${row.provider}/${row.model}`));
      const mn = el('span', 'mp-mn mono', row.model);
      mn.title = `${row.provider}/${row.model}`;
      modelCell.append(mn);
      line.append(modelCell);
      line.append(el('span', 'muted', providerNameOf(row.provider)));
      line.append(el('span', '', row.agent || '—'));
      line.append(el('span', 'mono', row.ttftMs != null ? `${fmtNum(row.ttftMs)} ms` : '—'));
      const tok = el('span', 'mp-tok');
      tok.append(el('span', '', fmtNum(totalTokens(row))));
      tok.append(el('small', '', `in ${fmtNum(row.inputTokens || 0)} · out ${fmtNum(row.outputTokens || 0)} · cache ${fmtNum(row.cacheReadTokens || 0)}`));
      line.append(tok);
      const price = el('span', 'mono', usagePriceText(row));
      line.append(price);
      line.append(el('span', 'faint', '›'));
      line.onclick = () => openUsageDetail(row);
      table.append(line);
    }
    host.append(table);
    if (incomplete) host.append(el('p', 'hint', '* ราคาไม่ครบเมื่อบาง call ไม่ทราบราคา (cost_unknown) — ไม่แสดงเป็น $0'));
  }
  function onUsage(message) {
    usageState.rows = message.rows || [];
    usageState.asked = true;
    if (M().state.view === 'hub') { /* renderUsage repaints on the next hub render; repaint now if mounted */ }
    const host = document.querySelector('.mp-logs');
    if (host) {
      const panel = host.parentElement;
      if (panel) renderUsage(panel);
    }
  }

  window.MimiHooks = window.MimiHooks || {};
  window.MimiHooks.models = {
    createPicker, groupModels, familyForModel, providerLogoFile, brandTile, familyTile,
    familyTileForRef, providerTile, paramChips, priceText, priceOf,
    renderUsage, onUsage, EFFORTS, totalTokens, usagePriceText,
  };
})();
