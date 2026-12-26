// OpenAI-compatible stand-in for a test core: streams a Thai answer word by word.
const http = require('node:http');
const port = Number(process.env.MOCK_PORT || 9911);

function lastUserText(body) {
  const messages = body.messages || [];
  for (let i = messages.length - 1; i >= 0; i--) {
    const m = messages[i];
    if (m.role !== 'user') continue;
    if (typeof m.content === 'string') return m.content;
    if (Array.isArray(m.content)) return m.content.filter((p) => p.type === 'text').map((p) => p.text).join(' ');
  }
  return '';
}

// The coding flow of a chat and an unattended job (docs/native/api-contract.md), scripted. In a chat:
// "#prepare <folder>", "#plan-session <folder>", "#job <folder>", "#job-stuck <folder>" (a job whose check never passes).
function codingFlow(body, res) {
  const messages = body.messages || [];
  const text = (m) => (typeof m.content === 'string' ? m.content : Array.isArray(m.content) ? m.content.map((p) => p.text || '').join(' ') : '');
  const asked = lastUserText(body).split('<context>')[0].trim();
  const afterTool = messages.length > 0 && messages[messages.length - 1].role === 'tool';
  const has = (name) => Array.isArray(body.tools) && body.tools.some((tool) => tool.function?.name === name);
  const usage = { prompt_tokens: 1200, completion_tokens: 300, total_tokens: 1500 };
  const send = (delta, finish) => {
    res.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-cache' });
    const piece = (d, f, u) => `data: ${JSON.stringify({ id: 'mock', object: 'chat.completion.chunk', created: Math.floor(Date.now() / 1000), model: body.model, choices: [{ index: 0, delta: d, finish_reason: f }], ...(u ? { usage: u } : {}) })}\n\n`;
    res.write(piece({ role: 'assistant', content: '' }, null));
    res.write(piece(delta, null));
    res.write(piece({}, finish, usage));
    res.end('data: [DONE]\n\n');
    return true;
  };
  const say = (content) => send({ content }, 'stop');
  const call = (name, args) => send({ tool_calls: [{ index: 0, id: `call_${messages.length}`, type: 'function', function: { name, arguments: JSON.stringify(args) } }] }, 'tool_calls');

  // Cards: "#map <thing> | <area>" asks for places, "#compare" for three cameras (no pictures given: the core looks for them).
  const map = /^#map +([^|]+)\|(.+)$/m.exec(asked);
  if (map && has('map_search')) return afterTool ? say('ร้านตามแผนที่ด้านบนค่ะ') : call('map_search', { query: map[1].trim(), area: map[2].trim() });
  if (/^#compare/m.test(asked) && has('show_comparison')) {
    if (afterTool) return say('งานวิดีโอเลือก FX30 ค่ะ');
    return call('show_comparison', {
      products: [
        { name: 'Fujifilm X-T6', price: '฿55,000', price_amount: 55000, rating: 4.7, reviews: 120 },
        { name: 'Sony FX30', price: '฿62,000', price_amount: 62000, rating: null, url: 'https://www.sony.co.th/', shop: 'Sony' },
        { name: 'Nikon ZR', price: '฿75,000', price_amount: 75000 },
      ],
      specs: [{ label: 'เซนเซอร์', values: ['APS-C', 'APS-C', 'Full frame'] }, { label: 'เหมาะกับ', values: ['ถ่ายภาพ', 'วิดีโอ', 'วิดีโอระดับหนัง'] }],
      budget_amount: 60000,
      currency: '฿',
    });
  }

  // "#side <title>" asks to open a side room.
  const side = /^#side +(.+)$/m.exec(asked);
  if (side && has('open_side_session')) return afterTool ? say('แตะการ์ดเพื่อเข้าห้องได้เลยค่ะ') : call('open_side_session', { title: side[1].trim(), brief: 'เล่นทายคำด้วยกัน', opening: 'พร้อมแล้วค่ะ ทายคำแรกเลย' });

  if (has('code_start_job')) {
    const found = /^#(prepare|plan-session|job-stuck|job) +(.+)$/m.exec(asked);
    if (!found) return false;
    if (afterTool) return say('รับทราบค่ะ มีอะไรคืบหน้าจะรายงานในแชตนี้');
    const [, what, folder] = found;
    if (what === 'prepare') return call('code_prepare_folder', { folder, plan_markdown: '# โปรแกรม animatic\n\n## ต้องมี\n- วางคีย์วิชวลบน timeline\n\n## ไม่ทำ\n- ส่งออกวิดีโอ' });
    if (what === 'plan-session') return call('code_start_session', { folder, title: 'วางแผนเทคนิค', task: '#plan อ่าน PLAN.md แล้วเขียนแผนเทคนิค', mode: 'plan' });
    const stuck = what === 'job-stuck';
    return call('code_start_job', {
      folder,
      title: stuck ? 'งานที่ติดขัด' : 'โปรแกรม animatic',
      brief: `${stuck ? '#stuck ' : ''}ทำตาม PLAN.md`,
      checks: ['node check.js'],
      max_tokens: 200000,
      estimate: 'ราว 20,000-60,000 token',
    });
  }
  const mine = messages.filter((m) => m.role === 'user').map(text).join('\n');
  if (/Review the work in this folder/.test(asked)) {
    return say('อ่านแล้ว ครบตามแผน\nHOW TO TEST:\nเปิดโฟลเดอร์แล้วรัน node check.js\nNOT VERIFIED:\n- ยังไม่ได้ดูหน้าตาบนจอ\nVERDICT: PASS');
  }
  if (/working unattended|The last round did not pass|^Continue the task/.test(asked)) {
    if (afterTool || !/working unattended/.test(asked)) return say('ทำเสร็จแล้ว\nSTATUS: DONE');
    return call('write_file', { path: 'check.js', content: mine.includes('#stuck') ? "console.error('ต่อ timeline ไม่ได้'); process.exit(1)" : "console.log('ok')" });
  }
  return false;
}

/** About 40 s of streaming, for measuring the app while an answer comes in. */
const LONG_ANSWER = Array.from({ length: 80 }, (_, n) => `ประโยคที่ ${n + 1} ของ **คำตอบยาว** สำหรับวัดเครื่อง`).join('\n\n');
const CODE_ANSWER = [
  'ดูตัวอย่างที่ [เอกสาร Python](https://docs.python.org/3/) ค่ะ',
  '```python\nfor row in range(3):\n    print("a line of code that is longer than the bubble of a narrow window is wide, so it has to scroll sideways", row)\n```',
  '| รุ่น | ราคาโดยประมาณ | เหมาะกับใคร | ข้อดีที่เด่น | ข้อเสีย | ร้านที่ขาย |\n|---|---|---|---|---|---|\n| Fujifilm X-T6 | 55,000 บาท | คนถ่ายภาพนิ่ง | สีสวยจากกล้องเลย | วิดีโอร้อนง่าย | BIG Camera |',
  ...Array.from({ length: 24 }, (_, i) => `บรรทัดที่ ${i + 1} ของคำตอบยาว`),
].join('\n\n');

// Speech, as the Typecast engine asks for it (its settings' options.baseURL points here): three seconds of a very
// quiet tone for any text. "GET /speech-count" says how many texts were spoken, so a test knows the core was used.
let spoken = 0;
function quietTone(seconds = 3, rate = 8000) {
  const samples = seconds * rate;
  const wav = Buffer.alloc(44 + samples * 2);
  wav.write('RIFF', 0);
  wav.writeUInt32LE(36 + samples * 2, 4);
  wav.write('WAVEfmt ', 8);
  wav.writeUInt32LE(16, 16);
  wav.writeUInt16LE(1, 20);
  wav.writeUInt16LE(1, 22);
  wav.writeUInt32LE(rate, 24);
  wav.writeUInt32LE(rate * 2, 28);
  wav.writeUInt16LE(2, 32);
  wav.writeUInt16LE(16, 34);
  wav.write('data', 36);
  wav.writeUInt32LE(samples * 2, 40);
  for (let i = 0; i < samples; i++) wav.writeInt16LE(Math.round(60 * Math.sin((i * 2 * Math.PI * 330) / rate)), 44 + i * 2);
  return wav;
}

http
  .createServer((req, res) => {
    let raw = '';
    req.on('data', (c) => (raw += c));
    req.on('end', async () => {
      if (req.url === '/v1/models') {
        res.writeHead(200, { 'content-type': 'application/json' });
        return res.end(JSON.stringify({ object: 'list', data: [{ id: 'mock-chat', object: 'model', context_length: 64000 }] }));
      }
      if (req.url === '/speech-count') return res.writeHead(200).end(String(spoken));
      if (req.url.startsWith('/v3/voices')) {
        res.writeHead(200, { 'content-type': 'application/json' });
        return res.end(JSON.stringify([{ voice_id: 'tc_test', voice_name: { eng: 'Test voice' }, gender: 'female' }]));
      }
      if (req.url === '/v1/text-to-speech') {
        spoken++;
        res.writeHead(200, { 'content-type': 'audio/wav' });
        return res.end(quietTone());
      }
      if (req.url !== '/v1/chat/completions') return res.writeHead(404).end();
      const body = JSON.parse(raw || '{}');
      const said = lastUserText(body).split('<context>')[0].trim().slice(0, 200);
      const messages = body.messages || [];
      const afterTool = messages.length > 0 && messages[messages.length - 1].role === 'tool';
      // "#refuse": the provider does not accept the key. "#code": an answer with a code block, a named link and a wide table.
      if (said.startsWith('#refuse')) {
        res.writeHead(401, { 'content-type': 'application/json' });
        return res.end(JSON.stringify({ error: { message: 'Incorrect API key provided', type: 'invalid_request_error', code: 'invalid_api_key' } }));
      }
      if (body.stream && codingFlow(body, res)) return;
      // A message holding "#write-file\" makes the model ask for write_file once (a Code session in manual mode asks permission first);
      // the answer after the tool's result is a plain line. With "#long" too, the file has 30 lines.
      // QA security script (2026-12-14): "#qa-write <path>" asks for write_file, "#qa-edit <path>" for
      // edit_file (replacing the "qa5-ok" a qa-write put there), "#qa-shell <command>" for run_shell and
      // "#qa-shellcwd <cwd> | <command>" for run_shell in a named working folder. The answer after the
      // tool result stays the plain line below, so a test can read the tool outcome from the chat.
      const qa = /^#qa-(write|edit|shell|shellcwd) +(.+)$/.exec(said);
      const qaTool = qa && !afterTool && Array.isArray(body.tools) ? body.tools.some((tool) => tool.function?.name === ({ write: 'write_file', edit: 'edit_file', shell: 'run_shell', shellcwd: 'run_shell' })[qa[1]]) : false;
      if (body.stream && qa && qaTool) {
        const qaPiece = (delta, finish) => `data: ${JSON.stringify({ id: 'mock', object: 'chat.completion.chunk', created: Math.floor(Date.now() / 1000), model: body.model, choices: [{ index: 0, delta, finish_reason: finish }] })}\n\n`;
        const qaPath = qa[2].trim().split(/\s+/)[0];
        const [name, args] =
          qa[1] === 'write'
            ? ['write_file', { path: qaPath, content: 'qa5-ok' }]
            : qa[1] === 'edit'
              ? ['edit_file', { path: qaPath, old_string: 'qa5-ok', new_string: 'qa5-edited' }]
              : qa[1] === 'shellcwd' && qa[2].includes('|')
                ? ['run_shell', { cwd: qa[2].split('|')[0].trim(), command: qa[2].split('|').slice(1).join('|').trim() }]
                : ['run_shell', { command: qa[2].trim() }];
        res.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-cache' });
        res.write(qaPiece({ role: 'assistant', content: '' }, null));
        res.write(qaPiece({ tool_calls: [{ index: 0, id: 'call_qa', type: 'function', function: { name, arguments: JSON.stringify(args) } }] }, null));
        res.write(qaPiece({}, 'tool_calls'));
        return res.end('data: [DONE]\n\n');
      }
      const wantsPlan = !afterTool && said.includes('#plan') && Array.isArray(body.tools) && body.tools.some((tool) => tool.function?.name === 'plan_write');
      const wantsFile = !afterTool && /#write-(file|page)/.test(said) && Array.isArray(body.tools) && body.tools.some((tool) => tool.function?.name === 'write_file');
      if (body.stream && (wantsFile || wantsPlan || afterTool)) {
        const piece = (delta, finish) => `data: ${JSON.stringify({ id: 'mock', object: 'chat.completion.chunk', created: Math.floor(Date.now() / 1000), model: body.model, choices: [{ index: 0, delta, finish_reason: finish }] })}\n\n`;
        res.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-cache' });
        if (wantsPlan) {
          res.write(piece({ role: 'assistant', content: '' }, null));
          const markdown = '# แผนแก้ปุ่ม\n\nแก้ปุ่ม checkout ให้กดซ้ำไม่ได้\n\n## ขั้นตอน\n1. อ่านโค้ดปุ่ม\n2. แก้ให้ล็อกปุ่มตอนส่ง\n- เพิ่มเทสต์\n\n```ts\nbutton.disabled = true;\n```';
          res.write(piece({ tool_calls: [{ index: 0, id: 'call_p', type: 'function', function: { name: 'plan_write', arguments: JSON.stringify({ title: 'แผนแก้ปุ่ม', markdown }) } }] }, null));
          res.write(piece({}, 'tool_calls'));
        } else if (wantsFile) {
          res.write(piece({ role: 'assistant', content: '' }, null));
          res.write(piece({ tool_calls: [{ index: 0, id: 'call_1', type: 'function', function: { name: 'write_file', arguments: JSON.stringify(said.includes('#write-page') ? { path: 'game.html', content: '<!doctype html><title>Game</title><body style="font:48px sans-serif"><h1>PLAY ME</h1>' } : { path: 'note.txt', content: said.includes('#long') ? Array.from({ length: 30 }, (_, i) => `line ${i + 1}`).join(String.fromCharCode(10)) : 'hello' }) } }] }, null));
          res.write(piece({}, 'tool_calls'));
        } else {
          res.write(piece({ role: 'assistant', content: '' }, null));
          res.write(piece({ content: `เสร็จแล้วค่ะ เขียนไฟล์ให้แล้ว (${said})` }, null));
          res.write(piece({}, 'stop'));
        }
        return res.end('data: [DONE]\n\n');
      }
      const answer = said.startsWith('#code') ? CODE_ANSWER : said.startsWith('#long') ? LONG_ANSWER : `สวัสดีค่ะ นี่คือคำตอบทดสอบจาก **mock LLM** คุณพิมพ์ว่า: "${said}" — ข้อความนี้ส่งมาทีละคำเพื่อทดสอบ streaming ค่ะ`;
      const words = answer.split(/(\s+)/);
      const chunk = (delta, finish, usage) =>
        `data: ${JSON.stringify({ id: 'mock', object: 'chat.completion.chunk', created: Math.floor(Date.now() / 1000), model: body.model, choices: [{ index: 0, delta, finish_reason: finish }], ...(usage ? { usage } : {}) })}\n\n`;
      if (!body.stream) {
        res.writeHead(200, { 'content-type': 'application/json' });
        return res.end(JSON.stringify({ id: 'mock', object: 'chat.completion', model: body.model, choices: [{ index: 0, message: { role: 'assistant', content: answer }, finish_reason: 'stop' }], usage: { prompt_tokens: 10, completion_tokens: 20, total_tokens: 30 } }));
      }
      res.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-cache' });
      res.write(chunk({ role: 'assistant', content: '' }, null));
      for (const w of words) {
        res.write(chunk({ content: w }, null));
        await new Promise((r) => setTimeout(r, 60));
      }
      res.write(chunk({}, 'stop', { prompt_tokens: 10, completion_tokens: words.length, total_tokens: 10 + words.length }));
      res.end('data: [DONE]\n\n');
    });
  })
  .listen(port, '127.0.0.1', () => console.log(`mock LLM on http://127.0.0.1:${port}/v1`));
