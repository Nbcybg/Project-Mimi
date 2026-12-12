# ทางต่อขยาย (Plugin surfaces) ของ Mimi

เอกสารสำหรับคนอยาก**เพิ่มความสามารถให้ Mimi** — ทั้งผู้ใช้ที่ติดตั้งเอง, คนทำแจกให้ผู้อื่น และ agent (เช่น AI Overseer)
ที่สร้างสิ่งเหล่านี้ให้ผู้ใช้ผ่านเครื่องมือของตัวเอง ทุกทางด้านล่างทำงานอยู่แล้วใน core (ไม่มีส่วนที่ต้อง compile ใหม่)
และส่วนใหญ่ "เพิ่มแล้วใช้ได้ทันที" โดยไม่ต้องรีสตาร์ท

| ทางต่อ | เอาไว้ทำอะไร | เก็บที่ไหน | เอกสารเพิ่ม |
|---|---|---|---|
| **Custom tool** (http / code / shell) | เพิ่มเครื่องมือเดี่ยวให้ agent เรียกใช้ | `user/tools/*.json` | หัวข้อ 2 |
| **Hook (lifecycle)** | โค้ดของคุณที่ core เรียกเอง ก่อน/หลังเครื่องมือ และตอนแชตเริ่ม/จบ | `user/hooks.json` | หัวข้อ 9 |
| **Preset ของ tool** | ตั้งค่า/คีย์ลับให้ custom tool หรือ tool ที่มีอยู่ แล้วมอบเป็นชื่อเดียวให้ agent | `user/tools/*.json` + vault ของเครื่อง | หัวข้อ 2 |
| **MCP server** | ต่อเครื่องมือจาก MCP server ใด ๆ (stdio / HTTP / SSE) | `user/tools/mcp/servers.json` | หัวข้อ 3 |
| **Connector (OpenAPI)** | ให้บริการภายนอกกลายเป็นเครื่องมือ `คีย์_operation` ของ agent และ node | นำเข้าผ่านหน้า Hub | [`connectors/openapi-import.md`](connectors/openapi-import.md) |
| **Pack** | มัดรวม agent + connector + workflow แจกทีเดียว | `user/packs/` | [`packs.md`](packs.md) · ติดตั้งจาก URL ได้ (`pack-install {url, sha256?}`) |
| **Skill** | คู่มือ/สคริปต์ทำงานเฉพาะทาง (รูปแบบเดียวกับ Claude `SKILL.md`) | `user/skills/<ชื่อ>/SKILL.md` | หัวข้อ 5 |
| **Custom workflow node** (`custom:<ชื่อ>`) | node ที่เขียนเองสำหรับ workflow | `user/nodes/<ชื่อ>.json` | หัวข้อ 6 |
| **Trigger pool** | trigger ที่ผู้ใช้สร้างเองให้ workflow | `user/triggers/` | หัวข้อ 7 |
| **Plugin ยืม browser** | agent ใช้เบราว์เซอร์จริงของผู้ใช้ (session ที่ล็อกอินอยู่) | extension + native messaging | มีโค้ดแล้ว ยังไม่ลองจริง [`browser-lending.md`](browser-lending.md) |

กติกาความปลอดภัยกลาง (ใช้กับทุกทาง):

- สิ่งที่สร้างจากข้างนอกคือ **โค้ดที่กระทำการแทนคุณ** — อ่าน description / โค้ด / prompt ก่อนยืนยันทุกครั้ง
- เครื่องมือที่อ่านเนื้อหาภายนอก (เว็บ, อีเมล, connector ที่นำเข้า, MCP ที่ปิดกั้น `untrusted`) **ห้ามอยู่กับ agent ที่มีเครื่องมือ shell** — core บังคับอยู่แล้วทั้งตอนบันทึกและตอนรัน
- **คีย์ลับไม่เก็บในไฟล์ plugin** — ใช้ `{{secret.ชื่อ}}` / ตั้งค่าใน Hub → คีย์ลับ (เก็บใน vault ของเครื่อง)
- งานที่มีความเสี่ยง (`write` / `shell` / `delete` / `network`) ผ่านระบบขออนุญาตเหมือนเครื่องมือในตัวทุกตัว

---

## 1. เลือกทางไหน

- อยากให้ agent **เรียก API ที่ Mimi ไม่มี** → custom tool `http` หรือ MCP server ถ้ามีสำเร็จ
- อยากได้ **บริการเต็มชุด** (หลาย operation + connection + trigger) → นำเข้า OpenAPI หรือใช้ connector สำเร็จ
- อยากแจก **"ประสบการณ์" ครบชุด** (agent + งานอัตโนมัติ) → pack
- อยากสอน agent **วิธีทำงานแบบเฉพาะทาง** → skill
- อยากเพิ่ม **ขั้นตอนใน workflow** ที่ core ยังไม่มี → custom node

## 2. Custom tool (http / code / shell)

รูปแบบไฟล์ (บันทึกผ่านหน้า **Hub → Node & Tools → เครื่องมือที่สร้างเอง** หรือ frame `tool-save`):
core ตรวจทันทีตอนบันทึก — tool ที่จะพังตอนเรียกใช้จะถูกปฏิเสธก่อน (`tool-store.ts`)

```json
{
  "name": "shorten_url",
  "description": "ย่อลิงก์ด้วยบริการย่อลิงก์ของฉัน",
  "kind": "http",
  "params": [{ "key": "url", "type": "string", "required": true, "description": "ลิงก์ที่จะย่อ" }],
  "settings": [{ "key": "token", "label": "API token", "type": "secret", "required": true }],
  "config": {
    "method": "POST",
    "url": "https://api.example.com/shorten",
    "headers": { "authorization": "Bearer {{settings.token}}" },
    "body": "{\"url\": \"{{input.url}}\"}",
    "timeoutMs": 60000
  }
}
```

- `name`: ตัวพิมพ์เล็ก ตัวเลข `-` `_` (เช่นเดียวกับชื่อ tool ในไฟล์ agent) · `kind`: `http` | `code` | `shell`
- **template** ที่ใช้ได้ทุกช่อง: `{{input.ชื่อ}}` (ค่าที่ model ส่ง), `{{settings.ชื่อ}}`, `{{secret.ชื่อ}}`,
  `{{env.ชื่อ}}` และ `{{ชื่อ}}` (= input ก่อนแล้ว settings)
- `http`: `method` GET/POST/PUT/PATCH/DELETE/HEAD · GET/HEAD ถือ risk `read`, อื่น ๆ `network` ·
  `allowLocal: true` เมื่อผู้ใช้ตั้งใจให้ชี้ LAN/localhost ได้ (ปกติถูกกั้น) · ผลลัพธ์ตัดที่ 20,000 ตัวอักษร
- `code`: `config.code` เป็น JavaScript รันใน **sandbox แยก process** (ไม่มี network/ไฟล์/env — เหมือน node `code` ของ workflow)
- `shell`: `config.command` — รันผ่าน PC agent เมื่อกำหนด `runsOn: "pc"` (เข้าระบบขออนุญาตของเครื่องนั้น) · risk `shell`
- **preset** = ชื่อเดียวที่แพ็ก tool + ค่า settings ที่กรอกแล้ว ให้ agent ใช้โดยไม่ต้องเห็นช่องตั้งค่า:

```json
{ "name": "shorten_mine", "tool": "shorten_url", "label": "ย่อลิงก์ (ของฉัน)", "settings": { } }
```

ค่า `secret` ของ preset ส่งแยกใน `tool-preset-save {preset, secrets}` — ลง **vault ของเครื่อง** (`data/secrets.json`)
ไม่เคยอยู่ในไฟล์ preset ที่ sync ไปมา

Frames: `tools-list` · `tool-save {tool, renameFrom?}` · `tool-delete {name}` · `tool-preset-save` · `tool-preset-delete`

## 3. MCP server

Mimi เป็น **MCP client**: ต่อ server ใดก็ได้ แล้วเครื่องมือของ server นั้นจะกลายเป็น `mcp_<server>_<tool>`
(agent ใส่ `mcp_<server>` ในช่อง tools เพื่อเอาทั้ง family ก็ได้) จัดการที่ **Hub → Node & Tools → MCP server**

ไฟล์ `user/tools/mcp/servers.json` (ชื่อ server: พิมพ์เล็ก ตัวเลข `-` ยาว ≤ 24):

```json
{
  "servers": [
    {
      "name": "my-tools",
      "title": "เครื่องมือของฉัน",
      "enabled": true,
      "transport": "stdio",
      "command": "node",
      "args": ["C:/path/to/server.js"],
      "env": { "API_KEY": "{{secret.MY_KEY}}" },
      "risk": "read",
      "untrusted": false,
      "runsOn": "core"
    }
  ]
}
```

- `transport`: `stdio` (command/args/cwd) · `http` (Streamable HTTP) · `sse` (url + headers) — headers/env ใช้ `{{secret.ชื่อ}}` ได้
- `runsOn`: `core` (รันที่เครื่องเซิร์ฟเวอร์) หรือ `pc` (**รันบนเครื่องผู้ใช้ผ่าน PC agent** — server เปิดค้างไว้ที่เครื่องคุณ เหมาะกับ tool ที่ต้องเห็นไฟล์/โปรแกรมในเครื่อง)
- stdio server ได้ **env สะอาด** (PATH ฯลฯ เท่านั้น) — ไม่มีคีย์ของ Mimi หลุดไปให้ plugin
- `risk` (read/write/shell/delete/network) และ `untrusted`: MCP ที่เป็น `untrusted` ถูกกฎเดียวกับเนื้อหาภายนอก — ใช้กับ agent ที่มี shell ไม่ได้
- ตรวจสุขภาพทุก 15 นาที + เชื่อมต่อใหม่อัตโนมัติ (backoff 1 วิ → 60 วิ, 5 ครั้ง)
- เพิ่มเสร็จ core ดึงรายชื่อ tool ทันที (frame `mcp-save` แล้ว broadcast `tools`/`agents` — ไม่ต้องรีสตาร์ท)

Frames: `mcp-save {server, renameFrom?}` · `mcp-refresh {name}` · `mcp-delete {name}`

**กลับทาง — Mimi เป็น MCP server:** ตั้ง `MIMI_MCP_TOKEN` (ค่าอะไรก็ได้ที่เดายาก) core จะเปิด `POST /mcp`
(MCP `2025-06-18` Streamable HTTP) ให้โปรแกรม MCP อื่น (opencode, Claude Code, …) เรียกเครื่องมือของ Mimi:
**เฉพาะ tool ที่ risk เป็น `read`** — อีเมล ปฏิทิน memory ค้นหาแชต gallery `find_symbols` ฯลฯ — โทเค็นนี้จึงเป็น
read-only โดยชนิด (write/shell/delete ไม่ถูก list เลย) การเรียกผ่าน executor เดียวกับของ agent และขึ้นรายงาน
ค่าใช้จ่ายเหมือนกัน ใช้ใน opencode ใส่ URL `http://127.0.0.1:8787/mcp` + header
`Authorization: Bearer <MIMI_MCP_TOKEN>` (ไม่ตั้งตัวแปร = endpoint ปิด)

## 4. แจกต่อ: pack และ remote catalog

- **pack** = agent + connector (OpenAPI) + workflow + checklist มัดเดียว: รูปแบบไฟล์และกติกาทั้งหมดอยู่ที่ [`packs.md`](packs.md)
  (preview ก่อนติดตั้งเสมอ · workflow ของ pack บันทึกแบบปิด · ถอนการติดตั้งแบบไม่ทำลายของเดิม)
- **pack จาก URL**: หน้า Hub → แพ็ก ใส่ลิงก์ `.json` (https) ได้เลย — frame `pack-preview`/`pack-install {url, sha256?}`;
  core โหลดเอง (5 วิ, ≤ 4 MB) แล้วผ่านหน้าตรวจเหมือนไฟล์ ถ้าผู้จัดให้ค่า sha256 มาด้วย ใส่ใน `sha256`
  เพื่อ pin ตัวที่อ่านรีวิวไว้ (แฮชไม่ตรง = ปฏิเสธ)
- **remote catalog**: ตั้ง `MIMI_PACK_CATALOG_URL` เป็น JSON (https, ≤ 4 MB) ที่ core อ่านตอนเปิด — แพ็กภายนอกแสดงป้าย "ระยะไกล"
  และผ่านกฎเดียวกับไฟล์ · **ไม่มี central marketplace** — ผู้ดูแลเลือก URL ที่ไว้ใจเอง

## 5. Skill

รูปแบบเดียวกับ Anthropic: โฟลเดอร์ `user/skills/<ชื่อ>/SKILL.md` (frontmatter `name`/`description`
+ `model`/`tools` ถ้าจะให้รันแยกเป็นงานของตัวเอง) พร้อมไฟล์ประกอบ `references/` `scripts/` — key อื่นของ Claude
(`metadata`, `allowed-tools` ฯลฯ) ผ่านมาได้โดยไม่หาย นำเข้าได้จาก `.md` (หลายไฟล์แบบ JSON) หรือ `.zip` (≤ 64 MB,
รายงานเครื่องมือ/โมเดลที่ถูกตัดทิ้ง) ที่หน้า Hub → Skills หรือให้ agent เขียนเองด้วยเครื่องมือ `skill_create`
(ทุกครั้งที่บันทึกต้องผ่านการอนุมัติ)

## 6. Custom workflow node (`custom:<ชื่อ>` / node `plugin`)

node ที่เขียน JavaScript เอง รันใน sandbox แยก process (ไม่มีไฟล์/network/ความลับ — เห็นแค่ `items` กับ `$config`)
เก็บที่ `user/nodes/<ชื่อ>.json` เขียนได้สองทาง: **สั่ง AI Overseer** ("ทำ node ที่แปลง Subject เป็นตัวพิมพ์ใหญ่" —
มันจะอ่าน `node_schema` แล้วเรียก `node_save` รอการอนุมัติ) หรือแก้ไฟล์เอง

```json
{
  "name": "uppercase-subject",
  "label": "Uppercase subject",
  "description": "Turn each item's Subject into upper case",
  "code": "return items.map((json) => ({ ...json, Subject: String(json.Subject || \"\").toUpperCase() }));",
  "timeoutMs": 5000,
  "outputs": ["main"],
  "fields": [{ "key": "suffix", "label": "Suffix", "type": "string", "required": false }]
}
```

- ใช้ใน workflow เป็น node type **`custom:uppercase-subject`** (หรือ node `plugin` เดิม — เลือกชื่อเดียวกัน)
- `outputs` หลายทางได้: คืน item ที่มี `"$output": "<key>"` เพื่อแยกทางออก
- กฎเหมือน node `code`: **ห้ามใส่คีย์ลับในโค้ด/config** — งานที่ต้อง login ให้เขียนเป็น custom tool หรือ connector แทน

## 7. Trigger pool

trigger ที่ผู้ใช้สร้างเอง (`user/triggers/`) กลายเป็น `trigger_custom` ให้ workflow ใด ๆ เริ่มได้ —
สร้างผ่านหน้า **Hub → Trigger** (เพิ่ม trigger ใน pool) หรือให้ Overseer สร้าง นิยามแต่ละตัวบอกเองว่ารับ field อะไร

## 8. Plugin ยืม browser (สถานะ: มีโค้ดแล้ว, ยังไม่ลองกับเบราว์เซอร์จริง)

agent ทำงานในเบราว์เซอร์จริงของผู้ใช้ (คุกกี้/session ที่ล็อกอินอยู่แล้ว) ผ่าน extension (MV3) + native messaging
โดยผู้ใช้กด "ยืม" ให้ต่อครั้ง เครื่องมือ `browser_borrow_*` เป็น always-ask ทุกตัว ห้ามพิมพ์ช่องลับ และแยกจาก
`browser_*`/โปรไฟล์ของ agent — โค้ดอยู่ที่ [`extension/`](../extension/README.md) และ
`packages/pc-agent/src/browser-lending/` · วิธีติดตั้ง/เปิดใช้งานอยู่ใน README ของ extension ·
ยังไม่ได้ลองกับ Chrome/Edge/Firefox จริงและยังไม่ขึ้น store · อ่านดีไซน์เต็มที่
[`browser-lending.md`](browser-lending.md)

## 9. Hook (lifecycle ของ agent)

โค้ดของคุณเองที่ core เรียกตอนเกิดเหตุการณ์ตายตัว ของ agent — แบบ Claude Code แต่เข้ากับสถาปัตยกรรม Mimi:
ประเมิน*ก่อน*ประตูสิทธิ์ (`permissions/gate.ts`) เสมอ ไฟล์เดียว `user/hooks.json` แก้แล้วมีผลทันทีไม่ต้องรีสตาร์ท

```json
{
  "hooks": [
    {
      "name": "format-after-edit",
      "event": "PreToolUse",
      "matcher": "write_file|edit_file|apply_patch",
      "type": "shell",
      "command": "node my-guards/prettier.js"
    },
    {
      "name": "no-force-push",
      "event": "PreToolUse",
      "matcher": "run_shell|workspace_run",
      "type": "shell",
      "command": "node my-guards/no-force-push.js"
    },
    { "name": "audit", "event": "PostToolUse", "type": "http", "url": "https://example.com/mimi-audit" },
    { "name": "on-open", "event": "SessionStart", "type": "shell", "command": "notify-send \"Mimi เริ่ม session ใหม่\"" }
  ]
}
```

- **event**: `PreToolUse` (ก่อนประตูสิทธิ์) · `PostToolUse` (หลัง tool รันจริง เห็นผลลัพธ์) · `SessionStart` (session แชตเปิดใหม่) · `TurnEnd` (คำตอบจบ พร้อมเหตุผล)
- **matcher**: regular expression กับชื่อ tool (Pre/PostToolUse เท่านั้น) — ไม่ใส่คือทุก tool
- **type**: `shell` (คำสั่ง) · `http` (ยิง JSON ของ payload ไป URL, `body` ใส่เองได้เป็น template) · `mcp` (เรียก tool ของ MCP server ที่ต่อไว้ เช่น `"tool": "mcp_notify_alert"`)
- template `{{tool}}` `{{agent}}` `{{summary}}` `{{input}}` `{{result}}` `{{reason}}` ใช้ได้ใน **body ของ http hook และ input ของ mcp hook** —
  ส่วน **command ของ shell hook** รับได้เฉพาะ placeholder ที่ server สร้างเอง (`{{event}}` `{{thread}}` `{{chatId}}` `{{sessionId}}` `{{traceId}}`)
  เพราะค่าอย่าง summary/input/result คือสิ่งที่โมเดลหรือหน้าเว็บช่วยกำหนดได้ — วางลงบรรทัดคำสั่งคือเปิดช่อง command injection
  ให้อ่านจากตัวแปร `MIMI_SUMMARY` `MIMI_INPUT` ฯลฯ หรือ JSON บน stdin แทน (core จะปฏิเสธไฟล์ที่ใส่ placeholder เหล่านั้นใน command พร้อมบอกเหตุผล)
- และ shell hook ได้ payload เป็น JSON บน stdin กับตัวแปร `MIMI_TOOL` `MIMI_INPUT` ฯลฯ ด้วย
- **การกั้น (PreToolUse เท่านั้น)**: shell exit code **2** (เหตุผลใน stderr) · http ตอบ **403** (เหตุผลใน body) ·
  mcp คืนข้อความขึ้นต้น **`block: ...`** — เครื่องมือไม่ถูกรัน agent เห็นข้อความ "Blocked by hook" และพูดต่อเองได้
- hook ล้ม (exit อื่น/http พัง/mcp ไม่มี) **ไม่พัง turn** — core โน้ตในแชตให้เห็น แล้วทำงานต่อ
- shell hook ได้ **env สะอาด** (PATH ฯลฯ + ตัวแปร MIMI_* เท่านั้น) เหมือน stdio server ของ MCP — คีย์ของ Mimi ไม่รั่ว
- `timeoutMs` (default 10 วิ) และ `enabled: false` ปิดตัวเดียวได้

กติกาเดียวกับทางต่ออื่น: hook เป็นโค้ดที่กระทำการแทนคุณ — อ่าน command ทุกบรรทัดก่อนวางไฟล์นี้

---

## ให้ agent (หรือ Overseer) สร้างให้

ทุกทางข้างบนมี "เครื่องมือของ agent" อยู่แล้ว — บอก AI Overseer เป็นภาษาธรรมดาได้เลย เช่น
*"ทำ tool ย่อลิงก์จาก API นี้ token ตั้งไว้ในคีย์ลับ"*, *"เพิ่ม MCP server ตัวนี้แล้วให้เลขาใช้ได้"*,
*"ทำ node ที่คัดแถวที่ Subject ขึ้นต้นด้วย [URGENT]"* — Overseer จะเรียก `tool_schema`/`mcp`/`node_schema` ฯลฯ
และทุกการบันทึกผ่านการขออนุญาตก่อนเสมอ (frontmatter `overseer_powers: true` ให้ agent ตัวอื่นมีอำนาจชุดเดียวกันได้)
