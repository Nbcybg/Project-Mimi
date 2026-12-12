// Providers screen: curated provider cards in three groups (API key, monthly plan,
// local), each holding any number of connected instances (one credential per instance
// id: `openai`, `openai-2`, …), plus the free-form custom-provider form at the end.
// Definitions live in syncable files under providers/; keys stay in data/auth.json.
// Logos ship in assets/providers/ (devicons, see scripts/fetch-provider-logos.mjs), so
// they render offline; a provider with no logo file gets a monogram tile instead.
(() => {
  'use strict';
  const M = () => window.Mimi;
  const el = (tag, cls, text) => M().el(tag, cls, text);
  const button = (cls, text, onClick, title) => M().button(cls, text, onClick, title);

  let editingId = null;
  let authLink = null; // { id, url, deviceCode? } from the last provider-auth-url
  let adding = null; // { catalogId, instanceId, name, baseURL } — form preset from a card
  const expanded = new Set(); // curated card ids the person opened
  let logoSlugs = new Map(); // curated id -> devicons slug (null = monogram), from the last render
  let runtimesState = null; // { runtimes, local } from the last `runtimes` message
  let runtimesAsked = false;

  /** The same form is embedded in Settings and in the Overseer setup screen. */
  function rerender() {
    if (window.MimiHooks?.setup?.isOpen?.()) return window.MimiHooks.setup.render();
    if (M().state.view === 'overseer' && window.MimiHooks?.overseer?.render) window.MimiHooks.overseer.render();
    else M().renderSettings();
  }

  /** A provider's logo tile: the shipped SVG when the curated list names a slug, else its first letter. */
  function providerLogo(id, label) {
    const slug = logoSlugs.get(id);
    const box = el('span', 'prov-logo');
    const text = String(label || id || '?').trim();
    if (slug) {
      const img = el('img');
      img.src = `assets/providers/${encodeURIComponent(id)}.svg`;
      img.alt = '';
      img.loading = 'lazy';
      img.onerror = () => {
        img.remove();
        box.textContent = (text[0] || '?').toUpperCase();
      };
      box.append(img);
    } else {
      box.textContent = (text[0] || '?').toUpperCase();
    }
    return box;
  }

  /** Next free instance id for a card: `openai`, then `openai-2`, `openai-3`, … */
  function nextInstanceId(entry, view) {
    const taken = new Set((view.providers || []).map((provider) => provider.id));
    const base = entry.category === 'apikey' || entry.id === 'opencode-go' ? entry.id : entry.providerId || entry.id;
    if (!taken.has(base)) return base;
    for (let n = 2; ; n += 1) {
      const candidate = `${base}-${n}`;
      if (!taken.has(candidate)) return candidate;
    }
  }

  function row(provider, logoId) {
    const line = el('div', 'prov');
    const info = el('div');
    info.append(
      el('b', '', `${provider.name} (${provider.id})`),
      el(
        'small',
        '',
        `${provider.connected ? 'เชื่อมต่อแล้ว ✓' : 'ยังไม่มี credential เก็บในเครื่องนี้'} · ${provider.models} โมเดล${provider.baseURL ? ` · ${provider.baseURL}` : ''}`,
      ),
    );
    line.append(
      providerLogo(logoId || provider.id, provider.name),
      info,
      button('btn', 'แก้ไข', () => {
        editingId = provider.id;
        adding = null;
        M().ui.providerDirty = false;
        rerender();
      }),
      button('btn', 'ดึงโมเดลใหม่', () => {
        M().toast('กำลังดึงรายชื่อโมเดล…', provider.id);
        M().send({ type: 'provider-connect', id: provider.id });
      }),
      button(
        'btn danger',
        'ลบ',
        () => confirm(`ลบ "${provider.id}" พร้อม credential ในเครื่องนี้?`) && M().send({ type: 'provider-remove', id: provider.id }),
      ),
    );
    return line;
  }

  function form(view, editing, preset) {
    const form = el('div');
    form.oninput = () => {
      M().ui.providerDirty = true;
    };
    form.append(
      el('h4', '', editing ? `แก้ไข ${editing.id}` : preset ? `เพิ่ม key — ${preset.name}` : 'เพิ่มผู้ให้บริการ'),
      el(
        'p',
        'hint',
        editing
          ? 'เว้น API key ว่าง = ใช้คีย์เดิมในเครื่องนี้ · เปลี่ยน URL หรือคีย์แล้วระบบจะดึงรายชื่อโมเดลใหม่ให้เอง'
          : preset
            ? `คีย์นี้จะถูกเก็บแยกเป็นรายการใหม่ (${preset.instanceId}) ของ ${preset.name} — ใช้คู่กับคีย์เดิมได้ ไม่ทับกัน · คีย์เก็บในเครื่องนี้เท่านั้น ไม่ถูก sync`
            : 'เลือกจากรายชื่อ (เช่น deepseek, opencode, google) หรือพิมพ์ชื่อของคุณเองแล้วใส่ URL กับคีย์ ระบบจะดึงรายชื่อโมเดลและเก็บ credential ให้เอง · คีย์เก็บในเครื่องนี้เท่านั้น ไม่ถูก sync',
      ),
    );
    const id = M().textInput(editing ? editing.id : preset ? preset.instanceId : '', 'ชื่อผู้ให้บริการ เช่น deepseek');
    id.readOnly = Boolean(editing);
    id.setAttribute('list', 'provider-catalog');
    const datalist = el('datalist');
    datalist.id = 'provider-catalog';
    for (const entry of view.catalog || []) {
      const option = el('option');
      option.value = entry.id;
      option.label = entry.name;
      datalist.append(option);
    }
    const url = M().textInput(editing ? editing.baseURL || '' : preset ? preset.baseURL || '' : '', 'URL ของ API เช่น https://example.com/v1');
    const key = M().textInput('', editing ? 'เว้นว่าง = ใช้คีย์เดิม' : 'API key', 'password');
    const name = M().textInput(editing ? editing.name : preset ? preset.name : '', 'ชื่อที่แสดง (เว้นว่าง = ใช้ชื่อผู้ให้บริการ)');
    // Azure needs its resource name; Bedrock takes an AWS profile + region (the AWS
    // credential chain supplies the rest — it is not a plain API-key provider).
    const azureName = M().textInput(editing?.azureResourceName || '', 'เช่น my-resource (จาก https://my-resource.openai.azure.com)');
    const awsProfile = M().textInput(editing?.awsProfile || '', 'ชื่อโปรไฟล์ใน ~/.aws/credentials (เว้นว่าง = ตัวอย่าง environment)');
    const awsRegion = M().textInput(editing?.awsRegion || '', 'เช่น us-east-1, eu-central-1 (ว่าง = AWS_REGION จาก environment)');
    const manualModels = M().textInput('', 'เว้นว่าง = ดึงจากผู้ให้บริการ');
    const azureField = M().labelled('Azure resource name', azureName);
    const bedrockFields = el('div', 'grid2');
    bedrockFields.append(M().labelled('AWS profile', awsProfile), M().labelled('AWS region', awsRegion));
    const manualField = M().labelled('โมเดล (พิมพ์เองได้)', manualModels);
    const bedrockHint = el(
      'p',
      'hint',
      'Bedrock ไม่ใช้ API key ตรง ๆ: Mimi ใช้ credential chain ของ AWS (โปรไฟล์ที่เลือก, ตัวแปร AWS_* หรือ AWS_BEARER_TOKEN_BEDROCK) ตาม region ที่ตั้ง · ใส่ API key ได้ถ้ามี bearer token ของ Bedrock',
    );
    const extra = el('div');
    extra.append(azureField, bedrockFields, bedrockHint, manualField);
    const effectiveCatalog = () => {
      if (editing) return editing.canonical || editing.logoId || editing.id;
      if (preset) return preset.catalogId;
      return id.value.trim().toLowerCase();
    };
    const isAzure = () => effectiveCatalog() === 'azure' || effectiveCatalog().startsWith('azure-');
    const isBedrock = () => effectiveCatalog() === 'amazon-bedrock' || effectiveCatalog().startsWith('amazon-bedrock-');
    const refreshExtra = () => {
      azureField.hidden = !isAzure();
      bedrockFields.hidden = !isBedrock();
      bedrockHint.hidden = !isBedrock();
      manualField.hidden = !(isAzure() || isBedrock());
    };
    id.oninput = () => {
      M().ui.providerDirty = true;
      if (!editing && !preset) {
        const hit = (view.catalog || []).find((entry) => entry.id === id.value.trim().toLowerCase());
        if (hit) url.value = hit.baseURL || '';
        url.placeholder = hit && !hit.baseURL ? `ใช้ที่อยู่มาตรฐานของ ${hit.name} (ไม่ต้องกรอก)` : 'URL ของ API เช่น https://example.com/v1';
      }
      refreshExtra();
    };
    const grid = el('div', 'grid2');
    grid.append(M().labelled('ชื่อ', id), M().labelled('ชื่อที่แสดง', name), M().labelled('URL', url), M().labelled('API key', key));
    form.append(grid, datalist, extra);
    refreshExtra();
    // The models come from the provider itself; here they are only shown.
    if (editing) {
      const ids = editing.modelIds || [];
      const list = el('div', 'hstack models');
      for (const model of ids.slice(0, 60)) list.append(el('span', 'chip', model));
      if (ids.length > 60) list.append(el('span', 'chip', `+${ids.length - 60}`));
      if (ids.length === 0) list.append(el('span', 'hint', 'ยังไม่มีรายชื่อโมเดล — กด "ดึงโมเดลใหม่"'));
      form.append(M().labelled(`โมเดลที่ดึงมา (${ids.length})`, list));
    }

    const foot = el('div', 'foot');
    foot.append(el('span', 'msg'));
    if (editing || preset) {
      foot.append(
        button('btn ghost', 'ยกเลิก', () => {
          editingId = null;
          adding = null;
          M().ui.providerDirty = false;
          rerender();
        }),
      );
    }
    foot.append(
      button('btn pri', editing ? 'บันทึก' : 'เชื่อมต่อและดึงโมเดล', () => {
        const providerId = id.value.trim().toLowerCase();
        if (!providerId) return M().toast('ต้องมีชื่อผู้ให้บริการ', null, true);
        const manual = manualModels.value
          .split(',')
          .map((model) => model.trim())
          .filter(Boolean);
        const specials = {
          ...(isAzure() ? { azureResourceName: azureName.value.trim() } : {}),
          ...(isBedrock() ? { awsProfile: awsProfile.value.trim(), awsRegion: awsRegion.value.trim() } : {}),
          ...(manual.length > 0 ? { models: manual } : {}),
        };
        if (editing) {
          M().ui.providerDirty = false;
          const urlChanged = url.value.trim().replace(/\/+$/, '') !== (editing.baseURL || '').replace(/\/+$/, '');
          if (key.value.trim() || urlChanged || manual.length > 0) {
            // A new key or address: ask the provider for its models again.
            M().toast('กำลังบันทึกและดึงรายชื่อโมเดล…', providerId);
            M().send({
              type: 'provider-connect',
              id: providerId,
              ...(editing.canonical ? { catalogId: editing.canonical } : {}),
              name: name.value.trim() || undefined,
              baseURL: url.value.trim() || undefined,
              apiKey: key.value.trim() || undefined,
              ...specials,
            });
          } else {
            M().send({ type: 'provider-update', id: providerId, name: name.value.trim(), ...specials });
          }
        } else {
          M().ui.providerDirty = false;
          if (!key.value.trim() && !isBedrock() && !(view.catalog || []).some((entry) => entry.id === providerId) && !preset) {
            return M().toast('ต้องมี API key', 'ผู้ให้บริการใหม่ต้องมีคีย์', true);
          }
          if (!key.value.trim() && preset && !isBedrock()) {
            return M().toast('ต้องมี API key', `${preset.name} ต้องมีคีย์`, true);
          }
          M().toast('กำลังเชื่อมต่อและดึงรายชื่อโมเดล…', providerId);
          if (preset) adding = null;
          M().send({
            type: 'provider-connect',
            id: providerId,
            ...(preset ? { catalogId: preset.catalogId } : {}),
            name: name.value.trim() || undefined,
            baseURL: url.value.trim() || undefined,
            apiKey: key.value.trim() || undefined,
            ...specials,
          });
        }
      }),
    );
    form.append(foot);
    return form;
  }

  /** One instance as stored, looked up in the settings view (for the edit form). */
  function instanceProvider(entry, instance, byId) {
    return (
      byId.get(instance.id) || {
        id: instance.id,
        name: instance.name,
        connected: instance.connected,
        models: instance.modelCount,
        modelIds: [],
        canonical: instance.canonical,
        logoId: entry.id,
      }
    );
  }

  function cardShell(entry, statusText) {
    const card = el('div', `prov-card${expanded.has(entry.id) ? ' open' : ''}`);
    const head = el('button', 'prov-card-head');
    head.type = 'button';
    const texts = el('div');
    texts.append(el('b', '', entry.name), el('small', '', statusText));
    head.append(providerLogo(entry.id, entry.name), texts, el('span', 'chev', '›'));
    head.onclick = () => {
      if (expanded.has(entry.id)) {
        expanded.delete(entry.id);
        // Collapsing hides this card's body: a form left open here would vanish with no
        // way to cancel it (and would suppress the free-form form at the page bottom).
        if (adding && adding.catalogId === entry.id) adding = null;
        if (editingId && (entry.instances || []).some((instance) => instance.id === editingId)) editingId = null;
      } else expanded.add(entry.id);
      rerender();
    };
    card.append(head);
    return card;
  }

  function cardBody(card) {
    const body = el('div', 'prov-card-body');
    card.append(body);
    return body;
  }

  function keyLink(entry) {
    if (!entry.keyUrl) return null;
    const link = el('a', 'btn ghost', 'ขอ API key');
    link.href = entry.keyUrl;
    link.target = '_blank';
    link.rel = 'noopener noreferrer';
    return link;
  }

  /** API-key cards (and OpenCode Go): instances, then เพิ่ม key / เชื่อมต่อ. */
  function apiKeyCard(entry, view, byId) {
    const totalModels = entry.instances.reduce((sum, instance) => sum + (instance.modelCount || 0), 0);
    const status = entry.instances.length > 0 ? `เชื่อมต่อแล้ว · ${entry.instances.length} keys · ${totalModels} models` : 'ยังไม่เชื่อมต่อ';
    const card = cardShell(entry, status);
    if (!expanded.has(entry.id)) return card;
    const body = cardBody(card);
    for (const instance of entry.instances) body.append(row(instanceProvider(entry, instance, byId), entry.id));
    const actions = el('div', 'hstack');
    const add = button(
      'btn pri',
      entry.instances.length > 0 ? 'เพิ่ม key' : 'เชื่อมต่อ',
      () => {
        editingId = null;
        adding = {
          catalogId: entry.id,
          instanceId: nextInstanceId(entry, view),
          name: entry.name,
          baseURL: entry.baseURL || (view.catalog || []).find((catalog) => catalog.id === entry.id)?.baseURL || '',
        };
        M().ui.providerDirty = false;
        rerender();
      },
    );
    actions.append(add);
    const link = keyLink(entry);
    if (link) actions.append(link);
    body.append(actions);
    if (entry.special === 'opencode-go') {
      body.append(
        el(
          'p',
          'hint',
          'สมัคร OpenCode Go ที่ https://opencode.ai/console/go แล้วนำ API key มาวางที่นี่ (แพ็กเกจรายเดือนของ OpenCode ใช้โมเดลในเครือข่ายของ OpenCode)',
        ),
      );
    }
    const editing = editingId ? entry.instances.find((instance) => instance.id === editingId) : null;
    if (editing) body.append(form(view, instanceProvider(entry, editing, byId), null));
    else if (adding && adding.catalogId === entry.id) body.append(form(view, null, { ...adding, name: entry.name }));
    return card;
  }

  /**
   * Claude through the user's own Claude Code login (Pro/Max plan): no API key. It needs
   * Anthropic's own component, which Mimi does not ship; one button installs it when missing.
   */
  function claudePlanBody(body, entry) {
    const connected = entry.instances.length > 0;
    body.append(
      el(
        'p',
        'hint',
        'ใช้บัญชี Claude Pro/Max ของคุณแทน API key · ใช้ส่วนประกอบของ Anthropic (ไม่ใช่โอเพนซอร์ส) ซึ่งไม่ได้แถมมากับ Mimi: ปุ่มนี้จะดาวน์โหลดจาก npm เมื่อยังไม่มี (ใช้พื้นที่ราว 300 MB) · ครั้งแรกต้องล็อกอินด้วยคำสั่งที่ Mimi จะบอก (บนเซิร์ฟเวอร์: setup-token แล้วตั้ง CLAUDE_CODE_OAUTH_TOKEN) · ใช้โควตาของแผนรายเดือนและต้องเป็นไปตามข้อกำหนดของ Anthropic · เหมาะกับบัญชีของคนเดียว ไม่ควรแชร์ให้หลายคน',
      ),
      button(connected ? 'btn' : 'btn pri', connected ? 'ติดตั้งส่วนประกอบ / เชื่อมต่อใหม่' : 'ติดตั้งและเชื่อมต่อ', () => {
        if (!confirm('ถ้ายังไม่มี Mimi จะดาวน์โหลดส่วนประกอบของ Anthropic (ไม่ใช่โอเพนซอร์ส) จาก npm ลงเครื่องที่รัน Mimi (ใช้พื้นที่ราว 300 MB) แล้วเชื่อมต่อ ดำเนินการต่อ?')) return;
        M().toast('กำลังติดตั้งและเชื่อมต่อ Claude… ครั้งแรกอาจใช้หลายนาที', 'claude-subscription');
        M().send({ type: 'runtime-install', id: 'claude-plan', connect: true });
      }),
    );
  }

  /** ChatGPT through the user's own plan (Plus/Pro), signed in with OpenAI's official flow. */
  function chatgptPlanBody(body) {
    body.append(
      el(
        'p',
        'hint',
        'ล็อกอินด้วยบัญชี ChatGPT Plus/Pro ของคุณผ่านหน้าทางการของ OpenAI แล้ว Mimi จะใช้โควตาของแผน · ใช้ได้เมื่อ Mimi รันบนเครื่องของคุณเอง (ไม่รองรับเซิร์ฟเวอร์ที่เปิดให้เข้าทางอินเทอร์เน็ต) · ใช้โควตาของแผนและต้องเป็นไปตามเงื่อนไขของ OpenAI',
      ),
    );
    const actions = el('div', 'hstack');
    if (authLink && authLink.id === 'chatgpt-plan') {
      const link = el('a', 'btn pri', 'เปิดหน้าล็อกอิน ChatGPT');
      link.href = authLink.url;
      link.target = '_blank';
      link.rel = 'noopener noreferrer';
      actions.append(link, el('small', 'hint', 'ล็อกอินเสร็จแล้วหน้านี้จะอัปเดตเอง'));
    } else {
      actions.append(
        button('btn pri', 'เชื่อมต่อ', () => {
          M().toast('กำลังเตรียมหน้าล็อกอิน ChatGPT…', 'chatgpt-plan');
          M().send({ type: 'chatgpt-plan-connect' });
        }),
      );
    }
    body.append(actions);
  }

  /** GitHub Copilot through the device flow: the user types the code at github.com/login/device. */
  function copilotPlanBody(body) {
    body.append(
      el(
        'p',
        'hint',
        'ล็อกอินด้วยบัญชี GitHub ที่มี Copilot อยู่แล้ว: Mimi จะให้ลิงก์กับรหัสอุปกรณ์ เปิดลิงก์แล้วกรอกรหัสให้เสร็จ ระบบจะใช้โควตา Copilot ของบัญชีคุณเอง (ใช้ได้เมื่อ Mimi รันบนเครื่องของคุณเอง)',
      ),
    );
    const actions = el('div', 'hstack');
    if (authLink && authLink.id === 'github-copilot') {
      const link = el('a', 'btn pri', 'เปิดหน้า GitHub เพื่อกรอกรหัส');
      link.href = authLink.url;
      link.target = '_blank';
      link.rel = 'noopener noreferrer';
      actions.append(link);
      body.append(
        el('p', 'hint', 'กรอกรหัสนี้ที่หน้า GitHub:'),
        el('div', 'prov-device', authLink.deviceCode || ''),
        el('p', 'hint', 'กดอนุญาตให้ Mimi แล้วหน้านี้จะเชื่อมต่อให้เอง'),
      );
    } else {
      actions.append(
        button('btn pri', 'เชื่อมต่อ GitHub Copilot', () => {
          M().toast('กำลังขอรหัสอุปกรณ์จาก GitHub…', 'github-copilot');
          M().send({ type: 'copilot-plan-connect' });
        }),
      );
      body.append(actions);
    }
  }

  /** Google AI Ultra through Antigravity's own CLI (`agy acp`): sign-in happens inside `agy`. */
  function antigravityBody(body, entry) {
    const runtime = (runtimesState?.runtimes || []).find((item) => item.id === 'antigravity-cli');
    body.append(
      el(
        'p',
        'hint',
        'ใช้บัญชี Google ส่วนตัวที่มี AI Ultra ผ่าน Antigravity CLI ของ Google เอง (คำสั่ง `agy acp`) — Mimi ไม่ได้ทำ OAuth ของ Google เอง ส่วนการล็อกอินทำข้างใน `agy` ครั้งเดียวด้วยคำสั่ง agy acp --login บนเครื่องที่รัน Mimi',
      ),
    );
    if (runtime) {
      body.append(
        el(
          'p',
          'hint',
          runtime.installed
            ? `พบ Antigravity CLI แล้ว${runtime.path ? ` (${runtime.path})` : ''} · ${runtime.loginHint || ''}`
            : `ยังไม่พบ Antigravity CLI บนเครื่องนี้ · ${runtime.installHint || 'ติดตั้งจาก antigravity.google แล้วลองใหม่'}`,
        ),
      );
    }
    const actions = el('div', 'hstack');
    actions.append(
      button(entry.instances.length > 0 ? 'btn' : 'btn pri', entry.instances.length > 0 ? 'ติดตั้ง / เชื่อมต่อใหม่' : 'ติดตั้งและเชื่อมต่อ', () => {
        if (!confirm('เชื่อมต่อ Antigravity (`agy acp`) กับ Mimi? ถ้ายังไม่มีโปรแกรม Mimi จะบอกวิธีติดตั้งจาก Google ให้')) return;
        M().toast('กำลังเชื่อมต่อ Antigravity…', 'antigravity');
        M().send({ type: 'runtime-install', id: 'antigravity-cli', connect: true });
      }),
    );
    body.append(actions);
  }

  function planCard(entry, view, byId) {
    if (entry.special === 'opencode-go') return apiKeyCard(entry, view, byId);
    const totalModels = entry.instances.reduce((sum, instance) => sum + (instance.modelCount || 0), 0);
    const status = entry.instances.length > 0 ? `เชื่อมต่อแล้ว · ${totalModels} models` : 'ยังไม่เชื่อมต่อ';
    const card = cardShell(entry, status);
    if (!expanded.has(entry.id)) return card;
    const body = cardBody(card);
    for (const instance of entry.instances) body.append(row(instanceProvider(entry, instance, byId), entry.id));
    if (entry.special === 'claude-agent') claudePlanBody(body, entry);
    else if (entry.special === 'chatgpt-plan') {
      if (entry.instances.length === 0) chatgptPlanBody(body);
    } else if (entry.special === 'copilot-plan') {
      if (entry.instances.length === 0) copilotPlanBody(body);
    } else if (entry.special === 'antigravity') antigravityBody(body, entry);
    const editing = editingId ? entry.instances.find((instance) => instance.id === editingId) : null;
    if (editing) body.append(form(view, instanceProvider(entry, editing, byId), null));
    return card;
  }

  function localCard(entry) {
    const local = (runtimesState?.local || []).find((item) => item.id === entry.id);
    const status = !runtimesState
      ? 'กำลังตรวจหาในเครื่องนี้…'
      : local?.running
        ? `${local.connected ? 'เชื่อมต่อแล้ว' : 'ทำงานอยู่'} · ${local.models.length} โมเดล`
        : local?.connected
          ? 'เชื่อมต่อไว้ แต่ตอนนี้ไม่ตอบ'
          : 'ยังไม่พบเซิร์ฟเวอร์';
    const card = cardShell(entry, status);
    if (!expanded.has(entry.id)) return card;
    const body = cardBody(card);
    const defaults = { ollama: 'http://127.0.0.1:11434/v1', lmstudio: 'http://127.0.0.1:1234/v1', vllm: 'http://127.0.0.1:8000/v1' };
    body.append(el('p', 'hint', `${entry.name} บนเครื่องที่รัน Mimi: ${local?.baseURL || entry.baseURL || defaults[entry.id] || ''} · ไม่ต้องใช้ API key`));
    if (local && local.models.length > 0) {
      const chips = el('div', 'hstack models');
      for (const model of local.models.slice(0, 40)) chips.append(el('span', 'chip', model));
      if (local.models.length > 40) chips.append(el('span', 'chip', `+${local.models.length - 40}`));
      body.append(chips);
    }
    const actions = el('div', 'hstack');
    if (local?.running) {
      actions.append(
        button('btn pri', local.connected ? 'ดึงโมเดลใหม่' : 'เชื่อมต่อ', () => {
          M().toast(`กำลังเชื่อมต่อ ${entry.name}…`, entry.id);
          M().send({ type: 'local-connect', id: entry.id });
        }),
      );
    }
    if (local?.connected) {
      actions.append(
        button('btn danger', 'ยกเลิก', () => confirm(`ยกเลิกการเชื่อมต่อ "${entry.id}" ในเครื่องนี้?`) && M().send({ type: 'provider-remove', id: entry.id })),
      );
    }
    actions.append(
      button('btn', 'ตรวจหาใหม่', () => {
        M().toast('กำลังตรวจหาเซิร์ฟเวอร์ในเครื่องนี้…', entry.id);
        runtimesAsked = true;
        M().send({ type: 'runtimes-list' });
      }),
    );
    body.append(actions);
    return card;
  }

  /** Older cores send no curated list: fall back to the plain rows + plan boxes. */
  function legacyPlanBoxes(panel, entries) {
    const connected = entries.some((entry) => entry.id === 'claude-subscription');
    const box = el('div', 'prov');
    const info = el('div');
    info.append(
      el('b', '', 'ใช้ Claude แบบรายเดือน (Claude Code)'),
      el(
        'small',
        '',
        'ใช้บัญชี Claude Pro/Max ของคุณแทน API key · ใช้ส่วนประกอบของ Anthropic (ไม่ใช่โอเพนซอร์ส) ซึ่งไม่ได้แถมมากับ Mimi: ปุ่มนี้จะดาวน์โหลดจาก npm เมื่อยังไม่มี (ใช้พื้นที่ราว 300 MB) · ครั้งแรกต้องล็อกอินด้วยคำสั่งที่ Mimi จะบอก (บนเซิร์ฟเวอร์: setup-token แล้วตั้ง CLAUDE_CODE_OAUTH_TOKEN) · ใช้โควตาของแผนรายเดือนและต้องเป็นไปตามข้อกำหนดของ Anthropic · เหมาะกับบัญชีของคนเดียว ไม่ควรแชร์ให้หลายคน',
      ),
    );
    box.append(
      info,
      button(connected ? 'btn' : 'btn pri', connected ? 'ติดตั้งส่วนประกอบ / เชื่อมต่อใหม่' : 'ติดตั้งและเชื่อมต่อ', () => {
        if (!confirm('ถ้ายังไม่มี Mimi จะดาวน์โหลดส่วนประกอบของ Anthropic (ไม่ใช่โอเพนซอร์ส) จาก npm ลงเครื่องที่รัน Mimi (ใช้พื้นที่ราว 300 MB) แล้วเชื่อมต่อ ดำเนินการต่อ?')) return;
        M().toast('กำลังติดตั้งและเชื่อมต่อ Claude… ครั้งแรกอาจใช้หลายนาที', 'claude-subscription');
        M().send({ type: 'runtime-install', id: 'claude-plan', connect: true });
      }),
    );
    panel.append(box);
    if (!entries.some((entry) => entry.id === 'chatgpt-plan')) {
      const chat = el('div', 'prov');
      const chatInfo = el('div');
      chatInfo.append(el('b', '', 'ใช้ ChatGPT แบบรายเดือน (Sign in with ChatGPT)'));
      chat.append(chatInfo);
      const actions = el('div', 'hstack');
      if (authLink && authLink.id === 'chatgpt-plan') {
        const link = el('a', 'btn pri', 'เปิดหน้าล็อกอิน ChatGPT');
        link.href = authLink.url;
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
        actions.append(link);
      } else {
        actions.append(
          button('btn pri', 'เชื่อมต่อ', () => {
            M().toast('กำลังเตรียมหน้าล็อกอิน ChatGPT…', 'chatgpt-plan');
            M().send({ type: 'chatgpt-plan-connect' });
          }),
        );
      }
      chat.append(actions);
      panel.append(chat);
    }
  }

  const SECTIONS = [
    ['apikey', 'API Key (Pay as you go)', 'จ่ายตามการใช้จริง · เพิ่มได้หลายคีย์ต่อผู้ให้บริการ (แยกเป็นรายการ เช่น openai, openai-2)'],
    ['plan', 'แบบรายเดือน (Plan)', 'ใช้โควตาของแพ็กเกจรายเดือนของคุณเอง ไม่ต้องใช้ API key รายโทเค็น'],
    ['local', 'Local', 'โมเดลบนเครื่องที่รัน Mimi นี้ ไม่ต้องมี API key'],
  ];

  function render(panel) {
    const view = M().state.settings;
    if (!view) {
      panel.append(el('p', 'hint', 'กำลังโหลด…'));
      return;
    }
    const entries = view.providers || [];
    if (!view.curated) {
      logoSlugs = new Map();
      if (entries.length === 0) panel.append(el('p', 'hint', 'ยังไม่มีผู้ให้บริการ'));
      for (const provider of entries) panel.append(row(provider));
      legacyPlanBoxes(panel, entries);
      const editing = editingId ? entries.find((entry) => entry.id === editingId) || null : null;
      panel.append(form(view, editing, null));
      return;
    }
    // Safety net for the collapse path above: an add form whose card is not expanded
    // can never be reached or cancelled, so it must not survive a render.
    if (adding && !expanded.has(adding.catalogId)) adding = null;
    logoSlugs = new Map(view.curated.map((entry) => [entry.id, entry.logoSlug || null]));
    const byId = new Map(entries.map((provider) => [provider.id, provider]));
    const mapped = new Set(view.curated.flatMap((entry) => entry.instances.map((instance) => instance.id)));

    for (const [category, title, hint] of SECTIONS) {
      const cards = view.curated.filter((entry) => entry.category === category);
      if (cards.length === 0) continue;
      const section = el('div', 'prov-section');
      section.append(el('h4', '', title), el('p', 'hint', hint));
      const grid = el('div', 'prov-grid');
      for (const entry of cards) {
        grid.append(category === 'plan' ? planCard(entry, view, byId) : category === 'local' ? localCard(entry) : apiKeyCard(entry, view, byId));
      }
      section.append(grid);
      panel.append(section);
    }

    const unmapped = entries.filter((provider) => !mapped.has(provider.id));
    if (unmapped.length > 0) {
      const section = el('div', 'prov-section');
      section.append(el('h4', '', 'ผู้ให้บริการที่เพิ่มเอง'), el('p', 'hint', 'ผู้ให้บริการนอกเหนือจากรายการด้านบน ที่เพิ่มด้วย URL ของตัวเอง'));
      for (const provider of unmapped) section.append(row(provider));
      panel.append(section);
    }

    // The free-form form stays at the bottom; when a card's own form (add/edit an
    // instance) is open, that one is showing instead in its card.
    const editingUnmapped = editingId && unmapped.some((provider) => provider.id === editingId) ? byId.get(editingId) : null;
    if (editingUnmapped) panel.append(form(view, editingUnmapped, null));
    else if (!adding && !editingId) panel.append(form(view, null, null));
    else if (!adding && editingId && !mapped.has(editingId)) panel.append(form(view, byId.get(editingId) || null, null));

    if (!runtimesAsked) {
      runtimesAsked = true;
      M().send({ type: 'runtimes-list' });
    }
  }

  function onMessage(message) {
    if (message.type === 'runtimes') {
      const next = { runtimes: message.runtimes || [], local: message.local || [] };
      const same = JSON.stringify(runtimesState) === JSON.stringify(next);
      runtimesState = next;
      if (!same && !M().ui.providerDirty) rerender();
      return;
    }
    if (message.type === 'provider-auth-url') {
      authLink = message;
      rerender();
      return;
    }
    if (!message.saved || !message.settings) return;
    authLink = null;
    M().ui.providerDirty = false;
    const providers = message.settings.providers || [];
    if (editingId && !providers.some((entry) => entry.id === editingId)) editingId = null;
    if (adding && providers.some((entry) => entry.id === adding.instanceId)) adding = null;
  }

  window.MimiHooks = window.MimiHooks || {};
  window.MimiHooks.providers = { render, onMessage, providerLogo };
})();
