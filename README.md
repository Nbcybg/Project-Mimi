# Mimi

<p align="center">
  <img src="design/screens/11-mobile-direct.png" width="360" alt="Mimi — หน้าจอแชตกับ agent บนมือถือ" />
</p>

<p align="center">
  ผู้ช่วย AI ส่วนตัวแบบ local-first ที่รันบนเครื่องของคุณเอง<br />
  แชตกับ agent หลายตัว · workflow อัตโนมัติ · connector 50 บริการ · PC agent · มือถือและเดสก์ท็อป
</p>

<p align="center">
  <a href="#เริ่มต้นใช้งาน">เริ่มต้น</a> ·
  <a href="#คำสั่งที่ใช้บ่อย">คำสั่ง</a> ·
  <a href="#โครงสร้างโปรเจกต์">โครงสร้าง</a> ·
  <a href="#เอกสาร">เอกสาร</a> ·
  <a href="CHANGELOG.md">Changelog</a>
</p>

Mimi คือ **core ตัวเดียว** (Node.js + SQLite) ที่เก็บแชต ความจำ ไฟล์ และการตั้งค่าทั้งหมดไว้ในโฟลเดอร์ของผู้ใช้
แล้วเปิดให้เข้าจากหน้าเว็บ/PWA, แอป Android, แอป macOS/Windows หรือ CLI พร้อมกันได้
โมเดล AI เรียกผ่าน API ของผู้ให้บริการที่คุณใส่คีย์เอง — ไม่มีข้อมูลแชตวิ่งผ่านเซิร์ฟเวอร์กลางของ Mimi

```
เว็บ / PWA ─┐
Android ────┼── HTTP + WebSocket ──> Mimi core (Node + SQLite)
Desktop ────┘                              ├── AI providers
                                           ├── workflows / triggers / scheduler
PC agent ──────────────────────────────────┤── connectors (Google, Microsoft, …)
                                           └── user/ (แชต, ความจำ, ไฟล์, secrets)
```

## ทำอะไรได้

- **แชตกับ agent หลายตัว** — แชตเดี่ยวและแชตกลุ่ม, @mention เป็นคิว, agent คุย/ส่งงานต่อกันได้, แก้ prompt และโมเดลแยกต่อ agent
- **ตัวละคร 3D** — VRM/VRoid พร้อมท่าทาง สีหน้า และ lip-sync, ชุดและฉากหลัง, โหมดมือถือแบบเต็มจอ
- **เสียงและสื่อ** — ข้อความเสียง ถอดเสียง ถ่ายรูป แนบไฟล์ วิดีโอ PDF และคำบรรยายรายรูป
- **ความจำและ session** — memory หลายชั้น, สรุปบทสนทนาอัตโนมัติ, context meter, งบ token/ค่าใช้จ่าย
- **ใช้แผนรายเดือนแทน API key** — Claude Pro/Max ผ่าน Claude Code หรือ ChatGPT Plus/Pro ผ่าน "Sign in with ChatGPT" (ข้อจำกัดและเงื่อนไขเป็นไปตามผู้ให้บริการ)
- **Workflow engine** — trigger ตามเวลา/webhook, expression, code node ที่แยก process, run history, approval, retry และ idempotency
- **Connectors** — 50 บริการ native / 218 operations + นำเข้า API อื่นจาก OpenAPI 3.x (JSON) เป็น connector ได้เอง, Google (Gmail, Calendar, Drive, Sheets, Docs, YouTube), Microsoft (Outlook, Calendar, To Do, OneDrive), MCP, custom HTTP/code/shell tools
- **แพ็ก** — ชุด agent + connector + workflow สำเร็จรูป ติดตั้งและถอนได้ทีละแพ็ก โดยลบเฉพาะของที่แพ็กสร้างและเก็บของที่ยังถูกใช้อยู่; **ติดตั้งจาก URL ได้** (เช็ค sha256 กันได้) และเพิ่ม remote catalog ผ่าน `MIMI_PACK_CATALOG_URL` (Hub → แพ็ก, [`docs/packs.md`](docs/packs.md))
- **เทียบเครื่องมือเขียนโค้ดได้ครบ** — คำสั่งลัด `/ชื่อสกิล` ในช่องแชต (autocomplete บนเว็บ), lifecycle hooks (`user/hooks.json` — PreToolUse กั้นคำสั่งก่อนประตูสิทธิ์, PostToolUse, SessionStart, TurnEnd; shell/http/mcp), อ่าน `AGENTS.md`/`CLAUDE.md`/`.mimi/rules.md` ของโปรเจกต์ใส่ prompt อัตโนมัติ และเครื่องมือโค้ด `grep`/`find_symbols` — ตารางเทียบ opencode/Claude Code/Cursor อยู่ที่ [`docs/parity-checklist.md`](docs/parity-checklist.md)
- **Mimi เป็น MCP server** — ตั้ง `MIMI_MCP_TOKEN` แล้ว opencode/Claude Code ใช้เครื่องมือของ Mimi (อีเมล ปฏิทิน memory ค้นหาแชต `find_symbols`…) ผ่าน `POST /mcp` ได้ — โทเค็นนี้เป็น read-only โดยชนิด (เครื่องมือ write/shell/delete ไม่ถูก list เลย)
- **นำเข้า** — workflow จาก n8n, Make, Zapier (เป็น draft พร้อม report) และ connector จาก OpenAPI (Hub → Node & Tools → นำเข้า OpenAPI)
- **PC agent** — ให้ agent ใช้เครื่องของคุณผ่านโฟลเดอร์ที่อนุญาต, เบราว์เซอร์ของ agent และ shell (ปิดเป็นค่าเริ่มต้น) พร้อมเครื่องมืออ่านเว็บ/โค้ดของตัวเอง (`web_search`, `web_fetch`, `find_symbols`)
- **Task ที่ตรวจสอบได้** — recipe แบบ deterministic, แผนก่อนลงมือ, อนุมัติครั้งเดียวทั้งงาน, ใบเสร็จ และ undo (เริ่มด้วย `file-organizer` ที่ย้ายไฟล์ตามชนิดโดยไม่ลบไฟล์)
- **Workspace / Developer task** — ตรวจ repo, รันเทสต์ที่ fail, checkpoint, ให้ agent แก้โค้ด, รันเทสต์ซ้ำ, แสดง diff และ undo โดยไม่ commit/push/merge
- **คัดรูป (Photo cull)** — หารูปซ้ำ/เบลอ, contact sheet, คัดลอก keep/reject ไปโฟลเดอร์ใหม่, vision แบบสุ่มตามงบ และ undo โดยต้นฉบับไม่ถูกแก้
- **Browser task / YouTube** — อัปโหลดไฟล์ผ่าน CDP, รอข้อความ/selector/URL, handoff login/2FA/CAPTCHA ให้ผู้ใช้ทำเอง และ gate ก่อนเผยแพร่ public
- **Native desktop / Mail** — ควบคุมแอปผ่าน accessibility tree แบบ ref, app allowlist, ปฏิเสธ secure field และ recipe ช่วยตั้งค่า POP3 โดยให้ผู้ใช้พิมพ์รหัสผ่านเอง
- **Layer 2 tools** — แก้ PDF/รูป/วิดีโอในที่พร้อม backup, เผาซับ/แยกเสียง, ติดตั้งหรืออัปเดตแอปผ่าน winget/brew/choco/scoop/apt, อ่าน statement CSV/OFX/QIF, เติมรหัสผ่าน/ข้อมูลบัตรจาก vault ในเบราว์เซอร์ (อนุมัติทุกครั้ง) และ Stripe payment/refund ที่ต้องพิมพ์วลียืนยัน
- **Autonomy / Audit** — background task แบบ opt-in, task resume หลัง restart, inbox notification, task list, JSONL audit export และ kill switch
- **เริ่มใช้เร็ว** — first-run setup wizard พาเลือกผู้ให้บริการ (API key หรือแผน Claude/ChatGPT), สร้าง agent ตั้งต้น, ตั้งโฟลเดอร์, เชื่อม PC agent และทดสอบแชตในหน้าจอเดียว
- **ความปลอดภัยบัญชี** — session หมดอายุสูงสุด 90 วัน (`MIMI_SESSION_MAX_DAYS`), 2FA แบบ TOTP พร้อม recovery codes 10 รหัส, เปลี่ยนรหัสผ่านเองได้ (ออกจากระบบเครื่องอื่น), แจ้งเตือนอุปกรณ์อื่นเมื่อมีล็อกอินใหม่ และ admin reset ได้ด้วย `accounts 2fa-reset`
- **เข้าจากอินเทอร์เน็ต** — เปิด Cloudflare quick tunnel ใน Settings (URL เปลี่ยนทุกครั้ง) หรือตั้ง named tunnel ให้ URL คงที่และเริ่มเองตอนเปิด core (ต้องติดตั้ง `cloudflared` เอง)
- **เดสก์ท็อปพร้อมอัปเดตตรวจสอบได้** — build ลงนาม Authenticode/Developer ID + notarize เมื่อตั้ง certificate; release มี `SHA256SUMS.txt`, updater ตรวจขนาด/SHA-256/publisher และ build ปิด Electron fuses ที่ไม่จำเป็นก่อนติดตั้ง
- **เบราว์เซอร์ในแอป (เดสก์ท็อป)** — Chromium ที่มากับแอป เก็บคุกกี้แยกโปรไฟล์ agent สั่งเปิดหน้า คลิก พิมพ์ และอ่านเนื้อหาผ่านเครื่องมือ `browser_*` ได้จริง
- **แจ้งเตือน** — in-app, Web Push, กระดิ่ง, อีเมลเฝ้าดู และแจ้งเตือนเบื้องหลังบน Android (ยังไม่มี widget)
- **หลายผู้ใช้** — โหมด gateway + core แยกต่อคน (แยก container/volume ต่อผู้ใช้)
- **สำรองข้อมูล** — backup อัตโนมัติวันละครั้ง เก็บ 7 ชุดล่าสุด และสำรอง/กู้คืนจากในแอป

## ภาพหน้าจอ

| แชตเดสก์ท็อป | Agent | Hub — โมเดลและ Skill |
| --- | --- | --- |
| ![แชต](design/screens/1-chat.png) | ![Agent](design/screens/6-agents.png) | ![Hub](design/screens/12-hub-models-skills.png) |

ดูหน้าจออื่นได้ที่ [`design/screens/`](design/screens/) และ mockup ทั้งหมดที่ [`design/ui-mockup.html`](design/ui-mockup.html)

## เริ่มต้นใช้งาน

### สิ่งที่ต้องมี

- **Node.js 24 ขึ้นไป** (โปรเจกต์รัน TypeScript บน Node โดยตรง ไม่มีขั้น build)
- npm
- ถ้าเครื่องไม่มี prebuilt binary ของ `better-sqlite3` อาจต้องมี Python 3, `make` และ C++ compiler
- สำหรับ Android (Tauri + Rust): Rust, JDK 17, Android SDK + NDK — ดู [`docs/android.md`](docs/android.md)

```bash
git clone https://github.com/Nbcybg/Project-Mimi.git
cd Project-Mimi
npm ci
cp .env.example .env
```

แก้ `.env` อย่างน้อย:

```dotenv
MIMI_TOKEN=<สุ่มยาวอย่างน้อย 32 ตัวอักษร>
DEEPSEEK_API_KEY=<คีย์ของผู้ให้บริการโมเดล>
```

สุ่ม token:

```bash
node -e "console.log(require('crypto').randomBytes(32).toString('base64url'))"
```

### รันแบบเดสก์ท็อป

```bash
npm run app
```

เปิด core บนเครื่องนี้พร้อมหน้าต่าง Electron (tray) — ปิดหน้าต่างแล้วแอปยังทำงานอยู่ที่ tray
ถ้าไม่ได้ติดตั้ง Electron จะเปิดในเบราว์เซอร์ปกติแทน

### รันแบบเซิร์ฟเวอร์ / เปิดจากมือถือ

```bash
npm run serve
```

เปิด `http://127.0.0.1:8787` แล้วใส่ `MIMI_TOKEN`
ถ้าไม่ตั้ง `MIMI_TOKEN` ระบบจะสร้าง token ชั่วคราวให้ครั้งเดียวและพิมพ์ URL พร้อม `#token=` ใน terminal

ครั้งแรกให้ไปที่ **ตั้งค่า → ผู้ให้บริการโมเดล** เพิ่ม provider และ API key
(หรือใส่คีย์ใน `.env`) จากนั้นสร้าง agent ที่แท็บ **Agent** หรือบอก **Overseer** เป็นภาษาธรรมดาว่าอยากได้ผู้ช่วยแบบไหน

### Docker

```bash
cp .env.example .env
# ใส่ MIMI_TOKEN และคีย์โมเดลใน .env
docker compose up -d --build
```

`docker-compose.yml` เปิดพอร์ตเฉพาะ `127.0.0.1:8787` — เข้าจากข้างนอกผ่าน Tailscale, Cloudflare Tunnel หรือ reverse proxy ที่มี HTTPS
ข้อมูลอยู่ใน `./user` และ backup อยู่ใน `./backups`

## คำสั่งที่ใช้บ่อย

| คำสั่ง | ทำอะไร |
| --- | --- |
| `npm run app` | เปิด core + หน้าต่างเดสก์ท็อป (Electron tray) |
| `npm run app:install` | ติดตั้ง shortcut ของแอป |
| `npm run serve` | เปิด core แบบไม่มีหน้าต่าง (เซิร์ฟเวอร์) |
| `npm run desktop` | เปิดหน้าต่าง Electron จาก source ต่อกับ core ที่รันอยู่ |
| `npm run chat` | แชตกับ agent ใน terminal |
| `npm run accounts` | จัดการบัญชีผู้ใช้ของ gateway (`add`, `list`, `passwd`, `logout`, …) |
| `npm run backup` / `npm run restore -- <file>` | สำรอง / กู้คืนข้อมูล (ต้องปิดแอปก่อน restore) |
| `npm run models` | ดูรายการโมเดลของผู้ให้บริการที่มีคีย์ |
| `npm run memory` | ดู/แก้ memory |
| `npm run cost` | สรุปค่าใช้จ่ายของโมเดล |
| `npm run mcp` | จัดการ MCP server |
| `npm run google-auth` | ล็อกอิน Google สำหรับ Gmail/Calendar |
| `npm run pc-agent` | รัน PC agent บนเครื่องที่ต้องการให้ agent ใช้ |
| `npm run typecheck` | ตรวจ TypeScript ทั้งโปรเจกต์ |
| `npm test` | รัน test ทั้งหมด (`node:test`) |
| `npm run build:mac` / `npm run build:win` | สร้างแอป macOS / Windows ใน `dist/` |
| `npm run build:desktop` | สร้างแพ็กเกจ Windows แบบพกพา (build บน Windows) |

รัน test เฉพาะไฟล์:

```bash
node --test --test-timeout=60000 packages/core/src/test/<file>.test.ts
```

## โครงสร้างโปรเจกต์

| โฟลเดอร์ | หน้าที่ |
| --- | --- |
| `packages/core` | หัวใจทั้งหมด: server (HTTP/WebSocket), chat engine, agent loop, workflow, scheduler, connectors, tools, memory, DB, CLI และเว็บ client |
| `packages/shared` | Type และ protocol ที่ใช้ร่วมกันระหว่าง core, PC agent และ client |
| `packages/pc-agent` | ตัวแทนบนเครื่องผู้ใช้ สำหรับ file/shell/browser tools |
| `packages/desktop` | เปลือก Electron: หน้าต่างแชต, tray, notification, updater |
| `apps/tauri` | **แอป Android** (Tauri 2 + Rust ครอบ `packages/ui`) และเปลือกเดสก์ท็อปทดลอง — ดู [`docs/android.md`](docs/android.md) |
| `packages/core/src/server/web` | หน้าเว็บ/PWA — JavaScript ธรรมดา ไม่มี build step |
| `docs` | คู่มือผู้ใช้ ผู้ดูแล ระบบ hosting ความปลอดภัย และ connector |
| `design` | mockup และภาพหน้าจอ |
| `test-harness` | scenario สำหรับทดสอบ agent แบบ end-to-end |

## การตั้งค่า

ค่าหลักอยู่ใน `.env` (ดูทั้งหมดที่ [`.env.example`](.env.example)) และค่าที่ตั้งในแอปจะเก็บใน `app-settings.json` / `secrets.json`

| ตัวแปร | ค่าเริ่มต้น | ความหมาย |
| --- | --- | --- |
| `MIMI_TOKEN` | — | shared secret ของทุก client และ PC agent; ตั้งให้ยาว ≥ 32 ตัวอักษรเมื่อเปิดจากภายนอก |
| `MIMI_HOST` | `127.0.0.1` | ใช้ `0.0.0.0` เมื่อต้องการให้เครื่องอื่นต่อเข้ามา |
| `PORT` / `MIMI_PORT` | `8787` | พอร์ตของ core |
| `MIMI_USER` | `~/Documents/Mimi` | โฟลเดอร์ข้อมูลของผู้ใช้ (Docker ใช้ `/app/user`) |
| `MIMI_DB` | `<user>/data/mimi.db` | ตำแหน่งฐานข้อมูล SQLite |
| `MIMI_CONFIG` | `mimi.example.json` (ถ้าไม่มี `mimi.json` ข้าง ๆ) | ไฟล์ตั้งค่าโมเดล/compaction/memory; ไฟล์ส่วนตัวของเจ้าของชี้ไปนอก repo ด้วยตัวแปรนี้ |
| `MIMI_TIMEZONE` | `Asia/Bangkok` | timezone ของ scheduler และ trigger |
| `ALLOWED_DIRS` | `<user>/workspace` | โฟลเดอร์ที่ file/shell tools เข้าถึงได้ คั่นด้วย `;` |
| `MIMI_LOCAL_PC_TOOLS` | `1` | `0` = ให้ file/shell tools ทำงานผ่าน PC agent เท่านั้น (เหมาะกับ cloud) |
| `MIMI_PROJECT_ROOTS` | — | โฟลเดอร์โปรเจกต์ (คั่น `;`) — `AGENTS.md`/`CLAUDE.md`/`.mimi/rules.md` ที่นั่นเข้า prompt ทุก agent อัตโนมัติ และ shell ถือเป็นขอบเขต cwd |
| `MIMI_MCP_TOKEN` | — | โทเค็น read-only ที่เปิด `POST /mcp` ให้ MCP client อื่น (opencode/Claude Code) ใช้เครื่องมือ read ของ Mimi — ไม่ตั้ง = ปิด |
| `MIMI_CORE_URL` | `ws://127.0.0.1:8787/ws` | ที่อยู่ core สำหรับ PC agent |
| `MIMI_PUBLIC_URL` | — | URL สาธารณะของ core ใช้สร้าง OAuth redirect (`/oauth/callback`) |
| `MIMI_CLOUDFLARED` | — | path ของ cloudflared เมื่อไม่ได้อยู่ใน PATH |
| `MIMI_CLOUDFLARED_TUNNEL` / `_URL` / `_CONFIG` / `_AUTOSTART` | — | named tunnel: ชื่อ tunnel, URL คงที่ (หรือ hostname ใน config), ไฟล์ config, และ `0` เพื่อไม่เริ่มเอง |
| `MIMI_PACK_CATALOG_URL` | — | remote catalog ของแพ็ก (https JSON array หรือ `{ "packs": [...] }`, ไม่มีลายเซ็น) |
| `MIMI_CLIENT_IP_HEADER` | — | header ที่ reverse proxy ใส่มา เช่น `x-real-ip` (Railway) |
| `MIMI_PUSH_CONTACT` | `mailto:mimi@localhost` | ผู้ติดต่อสำหรับบริการ Web Push |
| `DEEPSEEK_API_KEY` ฯลฯ | — | คีย์โมเดล; ปกติใส่ในหน้า Settings แทน |

### ข้อมูลอยู่ที่ไหน

- `~/Documents/Mimi` (หรือ `MIMI_USER`) เก็บ agents, skills, workflows, memory, sessions, ไฟล์แนบ และ `data/`
- `data/mimi.db` — ฐานข้อมูลหลัก (schema migration อยู่ใน `packages/core/src/db/`)
- `data/secrets.json`, `data/auth.json` — คีย์และ token (โหมดไฟล์ 600)
- `backups/` — backup อัตโนมัติวันละครั้ง เก็บ 7 ชุดล่าสุด (มี secrets อยู่ด้วย เก็บให้ดี)
- สำรองเองได้ที่ **ตั้งค่า → สำรอง / กู้คืนข้อมูล** หรือ `npm run backup`

## Deploy

- **เครื่องที่บ้าน + Tailscale** (แนะนำ) — ไม่เปิดสู่อินเทอร์เน็ต ได้ HTTPS และ Push
- **Cloudflare Tunnel** — ได้ URL สวย ๆ และรับ webhook จากภายนอก; เปิด quick tunnel ชั่วคราวจาก Settings ได้ทันที หรือตั้ง named tunnel ใน `.env` เพื่อให้ URL คงที่
- **VPS + Docker** — `docker compose up -d` แล้วเข้าผ่าน tunnel/proxy
- **Railway** — ใช้ `Dockerfile` ในโปรเจกต์, mount volume ที่ `/app/user`, healthcheck `/health`, ตั้ง `MIMI_BACKUP_DIR` และ `MIMI_CLIENT_IP_HEADER`

ขั้นตอนละเอียดอยู่ใน [`docs/hosting.md`](docs/hosting.md)
โหมดหลายผู้ใช้ (gateway + core แยกต่อคน) และการดูแลระบบอยู่ใน [`docs/admin.md`](docs/admin.md)

## แอปมือถือและเดสก์ท็อป

- **Android**: **Tauri 2 + Rust** (`apps/tauri`) ครอบ UI เดียวกับเว็บ (`packages/ui`) — ยังไม่มี build อัตโนมัติ วิธี build ดู [`docs/android.md`](docs/android.md) · แอป Kotlin เดิมเลิกใช้และถอดออกแล้ว (สำรองที่ git tag `kotlin-android-final`)
- **macOS**: `npm run build:mac` ได้ `dist/mac/Mimi.app` และ zip
- **Windows**: `npm run build:win` ได้ zip และตัวติดตั้ง `.exe`
- แอปเดสก์ท็อปเช็กอัปเดตจาก GitHub "latest release" (แอป Android ยังไม่มีตัวอัปเดตในแอป)

## ทดสอบ

```bash
npm run typecheck
npm test
```

test ทั้งหมดใช้ `node:test`, รันแบบ offline และไม่ยิง API จริง
งานที่มีหลาย agent ทำพร้อมกันมี contract กลางอยู่ที่ [`docs/agent-prompts/00-shared-context.md`](docs/agent-prompts/00-shared-context.md)

## เอกสาร

| เอกสาร | เนื้อหา |
| --- | --- |
| [`docs/user-guide.md`](docs/user-guide.md) | คู่มือผู้ใช้ |
| [`docs/plugins.md`](docs/plugins.md) | ทางต่อขยายทั้งหมด: custom tool, MCP, pack, skill, hooks, custom node |
| [`docs/parity-checklist.md`](docs/parity-checklist.md) | เทียบ Mimi กับ opencode/Claude Code/Cursor + ผลตรวจ tools |
| [`docs/admin.md`](docs/admin.md) | ผู้ดูแลระบบ, บัญชี, backup, ค่าใช้จ่าย |
| [`docs/hosting.md`](docs/hosting.md) | ย้าย Mimi ไปรันที่อื่น / Docker / Railway / หลายผู้ใช้ |
| [`docs/security-review.md`](docs/security-review.md) | ผลทบทวนความปลอดภัยและสิ่งที่ยังเปิดอยู่ |
| [`docs/tech-review.md`](docs/tech-review.md) | เหตุผลด้านสถาปัตยกรรมและสิ่งที่ควรแยกต่อไป |
| [`docs/connectors/README.md`](docs/connectors/README.md) | connector platform และวิธีเพิ่ม connector |
| [`docs/agent-prompts/README.md`](docs/agent-prompts/README.md) | roadmap และ prompt สำหรับแบ่งงานให้ agent |
| [`CHANGELOG.md`](CHANGELOG.md) | สิ่งที่เปลี่ยนในแต่ละเวอร์ชัน |

## ความปลอดภัย

Mimi ให้ agent ใช้เครื่องและบัญชีของคุณได้จริง — ปฏิบัติกับ `MIMI_TOKEN` เหมือนรหัสผ่าน:

- ตั้ง token ยาวและสุ่มจริง โดยเฉพาะเมื่อ core เปิดจากภายนอก
- อย่าเปิดพอร์ต `8787` สู่อินเทอร์เน็ตโดยตรง ใช้ HTTPS ผ่าน Tailscale, Cloudflare Tunnel หรือ reverse proxy
- ผู้ที่เข้าถึงเซิร์ฟเวอร์/volume ได้สามารถอ่านข้อมูลของผู้ใช้ได้
- เปิด 2FA ใน Settings (โหมด gateway) และปรับ `MIMI_SESSION_MAX_DAYS` ตามนโยบาย; เก็บ recovery codes ไว้ให้ดี ถ้าหมดให้ผู้ดูแลรัน `accounts 2fa-reset`
- quick tunnel เปิดหน้าเข้าสู่ระบบให้ใครก็ตามที่รู้ URL — ใช้ชั่วคราวและปิดเมื่อเสร็จ; อย่าใช้แทน HTTPS/โดเมนถาวร
- workflow, tool, connector, pack, hook และ MCP ที่ได้จากคนอื่นมีสิทธิ์กระทำการแทนคุณได้ — อ่านก่อนเปิดใช้
- รายละเอียดและสิ่งที่ยังไม่ปิดดูที่ [`docs/security-review.md`](docs/security-review.md)

## สถานะ

เวอร์ชันปัจจุบัน **0.10.0** — โปรเจกต์ยังอยู่ในช่วงพัฒนา API และรูปแบบข้อมูลอาจเปลี่ยนได้
ดูสิ่งที่เปลี่ยนล่าสุดที่ [`CHANGELOG.md`](CHANGELOG.md)

## Security & privacy

[`SECURITY.md`](SECURITY.md) (report a vulnerability privately) · [`PRIVACY.md`](PRIVACY.md) (draft: where data lives and when it leaves)

## License

Copyright (C) 2026 Noobcyborg Studio

Mimi ใช้ [GNU AGPL เวอร์ชัน 3 เท่านั้น](LICENSE) (`AGPL-3.0-only`) หรือสัญญาเชิงพาณิชย์จาก Noobcyborg Studio
(ติดต่อ **sale@noobcyborg.com**) · ส่วนประกอบของบุคคลอื่นและไฟล์สื่อบางไฟล์ไม่อยู่ภายใต้สัญญาเหล่านี้
ดู [`LICENSING.md`](LICENSING.md) และ [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md)
ต้องการร่วมพัฒนา ดู [`CONTRIBUTING.md`](CONTRIBUTING.md)
