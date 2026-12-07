# ทบทวนความปลอดภัยก่อนเปิดให้ผู้อื่นใช้ (Phase 5 ขั้น 5)

ทบทวนจากโค้ดจริง ณ 2026-10-27 และอัปเดตสถานะ 0.7.9 เมื่อ 2026-11-01 ครอบคลุม gateway (บัญชี/session/2FA), การแยกข้อมูลระหว่างผู้ใช้, ค่าลับ, แอป Mac/Windows, เว็บ/PWA, PC agent, packs, OpenAPI import และ Cloudflare quick tunnel
แต่ละข้อบอกว่า **แก้แล้ว** (มี test) หรือ **ยังเปิดอยู่** (พร้อมสิ่งที่แนะนำ)

> **รอบที่ 23 (2026-12-05, สถานะ 0.10.0):** สำรวจซ้ำโดย AI agent พบช่องใหม่ และแก้พร้อม test ทั้งหมด — ดูหัวข้อ **15** ท้ายไฟล์

## สรุป

| ระดับ | เรื่อง | สถานะ |
|---|---|---|
| สูง | expression ใน workflow และ custom tool แบบ code หลุด sandbox (`vm`) รันโค้ดใน core ได้ | แก้แล้ว: ย้ายไปรันใน process แยกที่ล็อกไว้ (ดูข้อ 2) |
| สูง | ลิงก์ `/#token=` บน gateway ทำให้เหยื่อเข้าบัญชีของผู้โจมตีได้ (chat ของเหยื่อไปอยู่ในบัญชีผู้โจมตี) | แก้แล้ว |
| กลาง | หน้าเว็บไม่มี CSP และถูกฝังใน iframe ของเว็บอื่นได้ (clickjacking) | แก้แล้ว |
| กลาง | ปลายทาง push มาจากอุปกรณ์ core ส่ง POST ไปที่อยู่ภายในเครือข่ายเซิร์ฟเวอร์ได้ (SSRF) | แก้แล้ว (ขั้น 4) |
| กลาง | PC agent: คำสั่ง shell/power/MCP ทำงานด้วยสิทธิ์เต็มของผู้ใช้ OS ไม่ถูกจำกัดด้วยโฟลเดอร์ที่อนุญาต | แก้แล้ว: ปิดเป็นค่าเริ่มต้นในแอป Mac |
| กลาง | ล็อกอินพร้อมกันจำนวนมากกิน CPU ได้ไม่จำกัด (scrypt ตั้งใจให้ช้า) | แก้แล้ว |
| กลาง | `undici` 7.30.0 (ผ่าน `@ai-sdk/provider-utils`) มีช่องโหว่ระดับ high ตาม `npm audit` | แก้แล้ว (0.7.9): อัปเดตเป็น 7.30.1, `npm audit` 0 ช่องโหว่ (ตรวจ 2026-11-01) |
| ต่ำ | `/auth/login` รับ body ทุก content-type | แก้แล้ว |
| ต่ำ | ไม่มีอายุสูงสุดของ session, ไม่มี 2FA, ผู้ใช้เปลี่ยนรหัสผ่านเองไม่ได้ | ปิดแล้ว: session หมดอายุ 90 วันหลังล็อกอิน (`MIMI_SESSION_MAX_DAYS`), 2FA แบบ TOTP ต่อบัญชีพร้อม recovery codes 10 รหัส, หน้าเปลี่ยนรหัสผ่านเอง และแจ้งเตือนอุปกรณ์อื่นเมื่อมีล็อกอินใหม่ |
| ต่ำ | แอป Mac ลงนามแบบ ad hoc, Electron fuses ค่าเริ่มต้น | ดีขึ้น (0.7.9): build ลงนาม/notarize ได้เมื่อตั้ง cert, updater ตรวจ SHA-256 + publisher และ build ตั้ง Electron fuses แล้ว (RunAsNode เปิด, NODE_OPTIONS/CLI inspect ปิด); แต่ release จริงยังไม่ได้ตั้ง cert (unsigned/ad hoc) |

## 1. ล็อกอินและ session (gateway)

ตรวจแล้วถูกต้อง:
- รหัสผ่าน: scrypt N=32768, r=8, p=1, salt 16 byte ต่อบัญชี, เทียบแบบ timing-safe; ผู้ใช้ที่ไม่มีอยู่/ถูกระงับ/รหัสผิด ตอบเหมือนกันและใช้เวลาเท่ากัน (dummy hash)
- session token สุ่ม 32 byte, เก็บเฉพาะ SHA-256, หมดอายุเมื่อไม่ได้ใช้ 30 วัน, ออกจากระบบ = เพิกถอนที่ server และปิด WebSocket ที่เปิดอยู่ทันที, คำสั่ง admin จากอีก process มีผลภายใน ~30 วินาที
- ลองผิด: 10 ครั้ง/ที่อยู่/10 นาที และ 20 ครั้ง/บัญชี → พัก 15 นาที (ใช้ `AuthLimiter` เดิม)
- log มีแค่ "ใคร ล็อกอินจาก IP ไหน" ไม่มีรหัสผ่านหรือ token (ตรวจใน container แล้ว)
- token อยู่ใน localStorage (หรือ sessionStorage เมื่อ "เครื่องนี้ไม่ใช่ของฉัน") ไม่ใช้ cookie จึงไม่มี CSRF แบบ cookie

แก้ในรอบนี้:
- **ลิงก์ที่มี token**: เดิมเว็บรับ `#token=` จาก URL เสมอ ผู้โจมตีส่งลิงก์ที่มี session ของตัวเองให้เหยื่อ เหยื่อจะอยู่ในบัญชีผู้โจมตีโดยไม่รู้ตัว
  ตอนนี้บน gateway รับเฉพาะในแอป Mac (ซึ่งใส่ลิงก์เอง) ส่วน core คนเดียวยังรับได้ (launcher ใช้) — ทดสอบกับ Edge จริงทั้งสองแบบ
- `/auth/login` รับเฉพาะ `application/json` (415 ถ้าไม่ใช่)
- ตรวจรหัสผ่านพร้อมกันได้ 4 ตัว รอคิวได้ 32 ที่เหลือได้ 503 + `Retry-After` (test: 40 คำขอพร้อมกัน)

ปิดแล้ว (0.7.9): อายุสูงสุดของ session (ค่าเริ่มต้น 90 วัน, `MIMI_SESSION_MAX_DAYS`) และ 2FA แบบ TOTP (RFC 6238, 6 หลัก/30 วินาที, รับ clock drift ±1 step; ตั้งเองใน Settings → โปรไฟล์ของฉัน เฉพาะโหมด gateway, secret เข้ารหัสด้วย key เดียวกับ token ของ core, รหัสหนึ่งใช้ได้ครั้งเดียวเพราะเก็บ `totp_last_step`, ผิดนับรวมกับ limiter ของการล็อกอิน, admin ปิดให้ด้วย `2fa-reset`)
เพิ่มภายหลัง: recovery codes 10 รหัส (80 บิต, เก็บเฉพาะ SHA-256, แสดงครั้งเดียว, ใช้ได้คนละครั้งและแทนที่ทั้งชุดได้ด้วยรหัสผ่าน), หน้าเปลี่ยนรหัสผ่านเอง (ต้องรู้รหัสเดิม; เพิกถอน session อื่นแต่เก็บ session ที่เปลี่ยน) และ `security-alert` แจ้งอุปกรณ์อื่นที่เปิดอยู่เมื่อมี session ใหม่ · ยังเปิด: ไม่มีประวัติ/อีเมลแจ้งเตือนล็อกอิน (อุปกรณ์ที่ปิดอยู่จะไม่เห็น)

## 2. การแยกข้อมูลระหว่างผู้ใช้

โครงสร้าง: core ของแต่ละคนเป็น Railway service แยก volume แยก ไม่มี public domain; gateway เป็นทางเข้าเดียว
- ทดสอบแล้ว (unit + Docker 3 container): HTTP, WebSocket, workflow, trigger, webhook, tool และการขออนุญาต ไม่ข้ามคน; token ของ core ไม่ออกจาก gateway; session token ใช้ตรงกับ core ไม่ได้
- private network ของ Railway เปิดถึงกันทุก service ในโปรเจกต์: core ของคนหนึ่งต่อ core อีกคนได้ แต่ทุกอย่างต้องใช้ token 256 บิตของ core นั้น
  ยกเว้น `/health`, หน้าเว็บ และ webhook (key สุ่ม 18 byte) — ทดสอบการเดา token ข้าม container แล้วถูกปฏิเสธ
- คำขอที่มาทาง private network ถึง gateway ปลอม `x-real-ip` ได้ (ไม่ผ่าน edge ของ Railway) จึงหลบการนับตาม IP ได้ แต่ยังติดการนับตามบัญชี (20 ครั้ง)
- **แก้แล้ว (เดิมระดับสูง)**: expression ใน workflow (`workflows/expressions.ts`) และ custom tool แบบ code (`tools/custom-tools.ts`)
  เดิมรันด้วย `vm` ใน process ของ core จึงหลุดไปถึง `process` ได้ (คีย์ API, token, ไฟล์) ตอนนี้รันใน **process แยก** (`workflows/sandbox.ts`)
  ที่เปิดค้างไว้หนึ่งตัวต่อ core หลายชั้น:
  - permission model ของ Node: อ่าน/เขียนไฟล์ไม่ได้, เปิด process ลูกไม่ได้, worker ไม่ได้, native addon ไม่ได้ (Node 25 ขึ้นไป: ออกเน็ตไม่ได้ด้วย)
  - environment ว่าง (ไม่มีคีย์), `--disallow-code-generation-from-strings` (eval / new Function ใช้ไม่ได้ทั้ง process)
  - ทุกคำขอได้ context ใหม่ที่ข้อมูลเข้ามาเป็นข้อความ JSON จึงไม่มี object ของ process นั้นให้เอื้อมถึง
  - จำกัดเวลา: expression 1 วินาที, code tool ตามที่ตั้ง (ค่าเริ่มต้น 10 วินาที) วนไม่จบ = process ถูกฆ่าแล้วเริ่มใหม่
  - ส่งเฉพาะตัวแปรที่ expression ใช้ (`$json`, `$items`, …) และรวมทุก expression ของ config หนึ่งเป็นคำขอเดียว (1,000 item ≈ 0.75 วินาที)
  test (`sandbox.test.ts`): ทางหนีที่รู้จัก 7 แบบ (constructor.constructor, eval, new Function, import ฯลฯ) ล้มทั้งใน expression และ code tool,
  ค่าที่ core ถือไว้ (canary ใน env และ global) มองไม่เห็น, probe ที่รันด้วย command line เดียวกับ sandbox อ่าน/เขียนไฟล์ เปิด process
  สร้าง worker และสร้างโค้ดจากข้อความไม่ได้ และ env ว่าง · ทดสอบซ้ำบน Linux + Node 24.22.1 (อิมเมจ production) ผ่าน ·
  ลองใส่แบบเดิม (vm ใน process) กลับไปชั่วคราว test จับได้ว่าเข้าถึง `process` ของ core ได้
- อิมเมจ Docker ใช้ **Node 26** (`node:26-bookworm-slim`) ตั้งแต่ 2026-10-27: permission model ปิดเน็ตของ process sandbox ด้วย
  ตรวจในอิมเมจจริงแล้ว: TCP และ `fetch` ได้ `ERR_ACCESS_DENIED` (ถ้ารัน core เองบน Node 24 ชั้นนี้จะไม่มี เหลือชั้นอื่นทั้งหมด)
- node "code" ของ workflow ใช้ sandbox เดียวกันแล้ว (`Sandbox.runNode`, 2026-10-29; ลบ `code-sandbox.ts`):
  context ใหม่ทุกครั้ง สร้างโค้ดจากข้อความไม่ได้ ผลลัพธ์ไม่เกิน 10 MB timeout 15 วินาที หยุด run = ฆ่า process แล้วเริ่มใหม่
  test ใน `sandbox.test.ts` ลองทางหนีแบบเดียวกับ code tool, import, ผลใหญ่เกิน, ลูปหลัง `await` และการ abort

## 3. ค่าลับ

- `MIMI_GATEWAY_SECRET` (≥ 32) เข้ารหัส token ของ core ในฐานข้อมูลบัญชี (AES-256-GCM, กุญแจจาก HKDF) ไฟล์ฐานข้อมูล mode 600
  สำเนาฐานข้อมูล (`accounts.ts backup`) ใช้ไม่ได้ถ้าไม่มี secret — เก็บ secret แยกจากสำเนา
- token ของ core อยู่ในตัวแปรของ service นั้นเท่านั้น; คำสั่ง `add`/`rotate-core-token` แสดงครั้งเดียวบนจอของ admin
- ใน core: `secrets.json`, `auth.json` mode 600 อยู่ใน volume ของคนนั้น; backup อัตโนมัติมีค่าลับด้วย (mode 600 อยู่ใน volume เดียวกัน)
  · **หมายเหตุ 2026-12-05**: mode 600 มีผลเฉพาะ POSIX — บน Windows โค้ดปัจจุบันล็อกไฟล์ด้วย ACL ของเจ้าของไฟล์ผ่าน `icacls` แทน
  (`app/file-perms.ts` ของ core และ `file-perms.ts` ของ pc-agent: ลบสิทธิ์ที่ inherit มา เหลือเจ้าของคนเดียว ตอนสร้างไฟล์ครั้งแรก)
- แนะนำบน Railway: ตั้ง `MIMI_GATEWAY_SECRET` และ `MIMI_TOKEN` เป็น sealed variable, จำกัดสมาชิก workspace ที่เห็น variables
- ข้อควรรู้: **admin ที่เข้า Railway ได้ อ่านข้อมูลของผู้ใช้ทุกคนได้** (volume, ตัวแปร) แจ้งผู้ใช้ไว้ในคู่มือแล้ว

## 4. เว็บ / PWA

- ไม่พบจุดที่ข้อความจากโมเดลหรือผู้ใช้กลายเป็น HTML: render ด้วย `textContent`, ลิงก์เฉพาะ `http(s)` (innerHTML มีแค่ไอคอนคงที่)
- แก้แล้ว: หน้าเว็บส่ง CSP (สคริปต์เฉพาะจาก server + import map ตาม hash, `frame-ancestors 'none'`, `object-src 'none'`, `base-uri 'none'`)
  · **แก้เอกสาร 2026-12-05**: core/gateway ปัจจุบันไม่เสิร์ฟ HTML เลย (`public-assets.ts` ตอบข้อความสั้น ๆ ให้ API เท่านั้น) —
  `X-Frame-Options`/HSTS จึงไม่มีในโค้ดรอบนี้ และไม่จำเป็นที่ core: การกัน iframe ของ UI ทำที่ CSP `frame-ancestors 'none'`
  ของโปรโตคอล `app://` ของแอป (`packages/desktop/ui-protocol.cjs`) ส่วนการเข้าผ่านเว็บ/เบราว์เซอร์ควรใช้ HTTPS จาก tunnel/reverse proxy ตามคู่มือ hosting อยู่แล้ว
- ออกจากระบบ: เลิก push ของเครื่องนี้ทั้งที่เบราว์เซอร์และที่ core, ล้าง localStorage/sessionStorage (ทดสอบกับ Edge จริง)

## 5. แอป Mac

- หน้าต่างใช้ partition ในหน่วยความจำ, `contextIsolation` + `sandbox`, preload รับคำสั่งเฉพาะจาก server ที่ตั้งไว้/หน้า connect, นำทางออกนอก server ไม่ได้
- token เก็บด้วย safeStorage (Keychain); ออกจากระบบ/ล็อกอัตโนมัติ = เพิกถอน + ล้าง + เริ่มใหม่ (ทดสอบ 27 ข้อ)
- แอปที่ build แล้วไม่ยอมเปิดเมื่อมี `--remote-debugging-port`
- ลงนาม/notarize: โค้ดพร้อมแล้ว (`scripts/signing.mjs`, `.github/workflows/release.yml`; updater ตรวจ SHA-256 + publisher ใน `packages/desktop/updater.cjs`) แต่ยังไม่ได้ตั้ง certificate/secrets จริง — build ที่ปล่อยจึงยัง unsigned (Windows) / ad hoc (macOS)
- Electron fuses: build ตั้งแล้ว (`scripts/fuses.mjs`): `RunAsNode` เปิดไว้เพราะ PC agent/Workspace terminal ใช้, `NODE_OPTIONS` และ `--inspect` ปิด
- ยังเปิด: ยังไม่ได้ทดสอบ signed/notarized build จริง และยังไม่ได้ตั้ง certificate

## 6. PC agent (การเข้าถึงไฟล์บนเครื่องผู้ใช้)

- path guard แปลง symlink ด้วย realpath ก่อนเทียบ, ปฏิเสธ `\0`, ทดสอบ `/etc/hosts` แล้วถูกปฏิเสธ
- แอป Mac เลือกโฟลเดอร์ได้เฉพาะโฟลเดอร์ย่อยในโฮมของผู้ใช้ OS (ไม่รับโฮมทั้งหมด, `Library`, `.ssh`, `.gnupg`)
- token ส่งทาง stdin ไม่อยู่ใน environment/รายการ process; ออกจากระบบแล้ว process หยุดและ gateway ตัดการเชื่อมต่อ
- เบราว์เซอร์ของ agent: ไม่ดาวน์โหลดไฟล์เอง, ไม่เปิด localhost/LAN (เว้นตั้ง `MIMI_BROWSER_ALLOW_LOCAL=1`), โปรไฟล์ถูกลบตอนออกจากระบบ
- **แก้แล้ว**: `run_shell`, `stop_process`, `power` และ MCP บน PC ทำงานด้วยสิทธิ์เต็มของผู้ใช้ OS (อ่านไฟล์นอกโฟลเดอร์ที่อนุญาตได้)
  ตอนนี้ในแอป Mac ปิดเป็นค่าเริ่มต้น เปิดได้ที่เมนู "อนุญาตให้รันคำสั่งบนเครื่องนี้ (shell)" (มีคำเตือน) ทุกคำสั่งยังต้องกดอนุญาตบนจอของเครื่อง
  `npm run pc-agent` แบบเดิมยังเปิดอยู่ (ตั้ง `MIMI_PC_SHELL=0` เพื่อปิด)

## 7. Task runner, session grants และ local consent (Sprint 1)

- Task เป็น object ชั้นแรก: `id`, goal, recipe, level, steps, gates, verification, receipt, trace id, thread และ timestamps เก็บในตาราง `tasks` (migration 022)
- Recipe เป็น deterministic: model ส่งได้แค่อินพุต; ลำดับขั้น, interface ที่อนุญาต (`pc` / `core` / `browser` / `api`) และ gate มาจาก recipe — model ตั้ง level เองไม่ได้
- **Session grant**: `PermissionGate` เก็บ grant ตาม `traceId + tool family` อายุ 30 นาที; server ออก grant เมื่อผู้ใช้เลือก `scope: "task"` เท่านั้น; override `deny` ใน settings ชนะ grant เสมอ; ค่า timeout ของ permission ใน assist mode เพิ่มเป็น 15 นาที
- **Local consent**: PC agent ถามบนเครื่องจริงก่อนทุก tool ที่ไม่ใช่ `read`; ถ้าเป็นงาน (มี `taskId`) จำการอนุญาตต่อ task + tool family 30 นาที, งานทั่วไปถามทุกครั้ง
  - (2026-12-07) สิ่งที่ core บอกว่า "ผู้ใช้อนุญาตแล้ว" ไม่มีผล (ฟิลด์ `granted` เดิมถูกถอด) · `taskId` มาจาก core จึง**ไม่จำ**คำตอบของ: คำสั่ง (risk `shell`), `git_commit`, tool ที่ถามเสมอ และการเขียนเข้า `.git`
  - tool อ่านของ git ไม่เริ่มโปรแกรมที่ repo ตั้งชื่อไว้ (fsmonitor, hooks, diff driver) และไม่มองโฟลเดอร์ที่จัดให้เหมือน bare repo เป็น repo · กล่องของ MCP แสดง argument ครบ
  - ที่ยังเหลือ: ภายในงาน (task) การอนุญาตเขียนไฟล์/คุมหน้าจอครั้งแรกครอบคลุมการทำแบบเดียวกัน 30 นาที (คุมหน้าจอได้เฉพาะแอปใน `MIMI_ALLOWED_APPS`) · การอ่านไฟล์ในโฟลเดอร์ที่อนุญาตไม่ถาม
  - "ไม่ต้องถามอีก" (`packages/pc-agent/src/remembered.ts`): เกิดจากการติ๊กบนจอเครื่องเท่านั้น เก็บใน `%APPDATA%\Mimi\pc-allowed.json` และปิดทั้งหมดถ้า file tool เข้าถึงไฟล์นั้นได้ · ขอบเขตมีแค่ `run_shell` (ข้อความ+โฟลเดอร์+hash ของไฟล์ที่คำสั่งเรียก) กับ `write_file`/`edit_file` ของไฟล์ข้อมูลไฟล์เดียว · tool ที่เปลี่ยนไฟล์อื่นใดลบคำสั่งที่จำไว้ทั้งหมด
  - ข้อจำกัดของข้อนั้น: hash ครอบคลุมเฉพาะไฟล์ที่เอ่ยชื่อในคำสั่ง + `package.json`/`Makefile` · ของที่คำสั่งโหลดต่อเอง (module, ดาวน์โหลด) ที่ถูกเปลี่ยนโดยไม่ผ่าน tool ของ Mimi จะไม่ถูกจับ
  - เปิดจาก desktop app: PC agent ส่งคำถามผ่าน stdio ให้ Electron แสดง dialog (ไม่ผ่าน core ที่อาจอยู่คนละเครื่อง)
  - headless: Windows ใช้ MessageBox ผ่าน PowerShell, macOS ใช้ `osascript`; ถ้าเปิด dialog ไม่ได้/ไม่ตอบ = ปฏิเสธ
  - organizer plan/verify (อ่านโฟลเดอร์และเขียนเฉพาะ journal ของตัวเอง) ไม่ถามซ้ำ; apply และ undo ที่ย้ายไฟล์จริงถาม
  - `MIMI_LOCAL_CONSENT=0` ปิดได้เฉพาะเมื่อเจ้าของเครื่องยอมรับความเสี่ยงนั้น (ไม่ใช่ค่าเริ่มต้น)
- **file-organizer invariants**: dry-run เป็นค่าเริ่มต้น, apply ต้องใช้ journal จาก dry-run, ไม่ลบไฟล์, overwrite ย้ายไฟล์เดิมไป `.mimi-organize/backups`, path guard ทุก path, ข้าม symlink/ไฟล์ซ่อน/ไฟล์ชั่วคราว, จำกัดไฟล์ต่อรอบ, ปฏิเสธ path นอก allowed dirs
- การตรวจสอบ: task จะ `completed` เมื่อ verification ผ่านเท่านั้น; receipt และ undo journal ถูกเก็บ; UI มีปุ่ม undo และ task id สำหรับ audit
- Tests: `tasks.test.ts` (plan → confirm → apply → verify → undo, denial, cancel, pause/resume), `file-organizer.test.ts` (conflict policies, max files, path guard), `local-consent.test.ts`, `permission-gate.test.ts`; CI matrix macOS + Windows รัน typecheck และ test
- ยังเปิด: การทดสอบ dialog จริงบน macOS/Windows ด้วยคน, การเก็บ receipt เป็นข้อความถาวรในประวัติแชต (ตอนนี้เป็น live task card), admin audit export และ policy รายองค์กร (Sprint 6), การควบคุมหน้าต่างที่ elevated/UAC

## 8. Workspace / developer task (Sprint 2)

- `workspace_run` รันคำสั่งใน cwd ที่ผ่าน path guard, ใช้ environment แบบ allowlist (ไม่ส่ง API key/token/MIMI_*), จำกัด output และ timeout, และฆ่า process tree เมื่อหมดเวลาหรือถูกหยุด
- policy: บล็อก `git push`, `git merge`, `git rebase`, `git commit`, publish และ push container เสมอ; คำสั่งทำลายข้อมูล (`rm -rf`, `git reset --hard`, `git clean -f`, `git restore`, `Remove-Item -Recurse -Force` ฯลฯ) ต้องมี `allow_destructive` และยังผ่าน permission gate
- `workspace_checkpoint` สร้าง commit ใต้ `refs/mimi/checkpoints/*` ผ่าน temporary index — ไม่เปลี่ยน HEAD และไม่แตะ index ของผู้ใช้; `.mimi-workspace/` ถูก exclude
- `workspace_undo` สำรองไฟล์ที่เปลี่ยน/เพิ่ม/untracked ไป `.mimi-workspace/undo/<timestamp>/` ก่อน แล้ว `read-tree` + `checkout-index` จาก checkpoint; ไม่ลบไฟล์ถาวรและไม่ใช้ `git reset --hard`/`git clean`
- git repository root ต้องอยู่ใน allowed folders; path นอก allowlist ถูกปฏิเสธ
- developer recipe ใช้ nested agent ที่มี tool allowlist (`workspace_*`, read/write/edit/list/find) และไม่ได้รับ `task_run`/`task_undo` เพื่อกันการเรียกซ้ำ; permission ทุกครั้งยังผ่าน gate เดียวกัน และ session grant ครอบ family `files.workspace` (workspace tools + write/edit)
- test command ตรวจจับจาก package.json/Cargo/go/pytest/Makefile; ถ้าไม่พบต้องให้ผู้ใช้ระบุ
- ยังเปิด: app allowlist ของคำสั่ง (Sprint 6), sandbox ของ process (ตอนนี้เป็น process ปกติภายใต้สิทธิ์ผู้ใช้), manual OS matrix

## 9. Media / photo pipeline (Sprint 3)

- `photo_scan` เป็น read-only: อ่านไฟล์, hash, ffprobe/ffmpeg, EXIF; ไม่เขียนต้นฉบับ
- `photo_apply` คัดลอกเท่านั้น (ต้นฉบับ read-only), conflict ใช้ชื่อใหม่, journal อยู่ใต้ `output/.mimi-media/`; `photo_undo` ย้ายผลลัพธ์ไป `.mimi-media/trash/` ไม่ลบ
- ffmpeg/ffprobe รันด้วย sanitized env, timeout, output cap และ retry หนึ่งครั้งเมื่ออ่านไฟล์ล้มเหลว; path guard ทุก path
- vision scoring เป็น optional: จำนวน sample ถูกจำกัดด้วย `vision_samples` และ `max_cost_usd` (ประเมินต่อ sample) และปิดโดยค่าเริ่มต้น; deterministic cull ไม่พึ่ง vision
- contact sheet และ transform เขียนเฉพาะ output folder ใหม่
- ยังเปิด: decoder ของ ffmpeg กับไฟล์ที่ถูกออกแบบมาโจมตี, การทดสอบกับไลบรารีรูปจริงบน macOS/Windows, และการจัดกลุ่ม near-duplicate ที่แม่นยำกว่านี้

## 10. Browser task layer / YouTube (Sprint 4)

- `browser_upload` ใช้ CDP `DOM.setFileInputFiles`; path ต้องอยู่ใน allowed folders และต้องเป็นไฟล์จริง
- `browser_wait` และ `browser_focus` ทำงานบน session เดียวกับ browser tools เดิม; ทุก call ผ่าน queue เดียว
- snapshot ตรวจ password field, OTP/2FA text และ CAPTCHA: ถ้าพบจะคืน `handoff` และเครื่องมือ upload จะไม่อัปโหลด; การพิมพ์รหัสผ่าน/OTP อัตโนมัติยังไม่ทำ ยกเว้น `browser_fill_secret` ที่ผู้ใช้ต้องอนุมัติทุกครั้ง (ค่ามาจาก vault ตามชื่อ, snapshot ซ่อนค่า, รับเฉพาะ password/payment field)
- YouTube recipe: validate file → confirm → open → handoff check → upload → metadata → public publish gate → verify URL; unlisted/private อนุมัติครั้งเดียว, public ต้องอนุมัติครั้งที่สอง
- public publish เป็น irreversible action: gate บังคับ; ไม่มี undo สำหรับ upload
- browser tools ยังเป็น third-party content (`untrustedInput`) และถูกแยกจาก shell ตามกฎเดิม เว้น browser ที่ผู้ใช้ดูหน้าต่าง
- ยังเปิด: การทดสอบกับ YouTube จริง (UI เปลี่ยนบ่อย), CAPTCHA/2FA ทุกผู้ให้บริการ, และ selector ที่เปราะบาง; ต้อง manual test

## 11. Native desktop layer / mail (Sprint 5)

- app allowlist: `MIMI_ALLOWED_APPS` (หรือ `pcAgent.apps` ใน config ของเดสก์ท็อป) ค่าเริ่มต้นว่าง = ปฏิเสธทุกแอป; `*` ต้องตั้งโดยเจตนา
- ref-based actions: `computer_observe` สร้าง ref จาก accessibility tree; click/type ต้องมี ref และแอปต้อง active; observe ใหม่หลังการเปลี่ยนแปลง
- secure fields: node ที่เป็น password (`IsPassword` / `AXSecureTextField`) ถูกปฏิเสธทั้งที่ tool และ adapter; ไม่มีการพิมพ์ password/OTP, ไม่แก้ CAPTCHA/2FA/UAC
- screenshots/highlight เป็นไฟล์ในแชต; เตือนว่าจออาจมีข้อมูลลับ; local consent ถามก่อน action ที่ไม่ใช่ read
- macOS: ต้องมี TCC Accessibility, Screen Recording, Automation; Windows: UIA + SendInput ใช้สิทธิ์ผู้ใช้ปัจจุบัน, ไม่ควบคุมหน้าต่าง elevated
- mail-pop3: เติมเฉพาะ field ที่ไม่ใช่ secret; รหัสผ่านผู้ใช้พิมพ์เอง; test mail ต้องยืนยันแยก; ไม่มี undo สำหรับการเพิ่มบัญชี
- audit: ทุก tool call ผ่าน PC agent log/chat permission; task receipt มีขั้นตอนและผล
- ยังเปิด: manual OS matrix จริง, ความแม่นยำของ accessibility tree ในแอปแต่ละเวอร์ชัน, และการทดสอบกับ mail provider จริง

## 12. Autonomy / audit (Sprint 6)

- background/L4 ปิดโดยค่าเริ่มต้น: `task_run` ที่ `background: true` ต้องมี `MIMI_ALLOW_BACKGROUND_TASKS=1`; งานยังใช้ daily budget และ trace budget เดิม
- restart recovery: task ที่ค้าง `running` / `awaiting_confirmation` / `paused` ถูกทำเป็น `paused` ตอนเปิด core; `task_resume` ทำได้เฉพาะ recipe ที่ประกาศ `resumable` และสร้าง task ใหม่ โดยเก็บ task เก่าไว้ audit
- kill switch: `task_kill` tool และ `task-kill` WebSocket message เรียก `cancelAll()`; task ที่ถูกยกเลิกจะไม่ทำงานต่อ
- notifications: งาน background ที่ `notify`/`background` จะส่ง `task-result` เข้า inbox ตาม preference/mute เดิม
- audit: `task_audit` export JSONL จากตาราง tasks; `task_list` แสดงสถานะ/receipt; ไม่มี telemetry
- ยังเปิด: admin policy รายองค์กร, audit retention อัตโนมัติ, UI สำหรับ task list/kill switch, และการทดสอบ background ข้าม restart จริง

## 13. Layer 2: in-place, apps, statements and vault fills

- in-place editing เขียนไฟล์ชั่วคราวในโฟลเดอร์เดียวกันก่อน แล้ว rename ทับต้นฉบับเมื่อสำเร็จเท่านั้น; ค่าเริ่มต้นเก็บ `<name>.mimi-backup<ext>`; ยังผ่าน path guard และยังไม่มี shell
- `install_app`: รับเฉพาะ package id ที่ผ่าน regex, ใช้ execFile แบบไม่มี shell และเลือกได้เฉพาะ winget/brew/choco/scoop/apt; เป็น `shell` risk จึงต้องผ่าน local consent และ permission gate; ความเสี่ยงที่เหลือคือพฤติกรรมของผู้จัดการแพ็กเกจเอง (UAC, script ของแพ็กเกจ)
- `statement_read`: อ่านไฟล์ใน allowed folders, จำกัด 20 MB, ไม่ต่อเครือข่ายและไม่แก้ไฟล์; ข้อความใน statement เป็นเนื้อหาจากบุคคลที่สาม จึงไม่ควรถือเป็นคำสั่ง; ไม่มี bank API หรือการโอนเงินตรง
- payments: operation ที่มี `confirmPhrase` ต้องส่งวลีตรงและถูกบังคับให้ถามทุกครั้ง (`alwaysAsk`); ไม่บันทึกวลีลง request ที่ส่งผู้ให้บริการ; audit อยู่ใน `tool_calls`/`run_log`
- `browser_fill_secret`: core อ่าน vault ตามชื่อที่ agent ส่ง, ส่งค่าลง PC ผ่าน internal tool ที่ agent ไม่เห็น schema, และไม่คืนค่าในผลลัพธ์; รับเฉพาะ password/payment field; snapshot ซ่อนค่า; task/session/always grant ใช้ไม่ได้; workflow และ `tool_test` ปฏิเสธ; local consent ของ PC ยังถามอีกชั้น
- ยังเปิด: การทดสอบกับหน้า checkout จริงที่ใช้ iframe/shadow DOM, การยืนยันตัวตนของผู้ใช้ก่อนอนุมัติ (ผู้ใช้ต้องตรวจ URL เอง), และ native secure fields ซึ่งยังบล็อกตามเดิม

## 14. 0.7.9: setup wizard, packs, OpenAPI import, tunnel และ 2FA

- **Setup wizard**: ใช้ message ปกติทั้งหมด (`provider-connect`, `settings-save`, `agent-save`, `chat-create`) จึงไม่สร้างทางเขียนข้อมูลใหม่; preset มาจาก server และถูกตัดเหลือเฉพาะ tool ที่ build นี้มี; preset ที่อ่านเว็บ/อีเมลไม่มี shell; ค่า API key ที่ผู้ใช้กรอกไปทางเดียวกับการตั้งค่าเดิม (vault/secrets) และ `mimi.setupDone` เป็นเพียงธงว่าตั้งค่าเสร็จแล้ว
- **Packs**: เป็นข้อมูล JSON ล้วน ไม่พก credential; ตรวจชื่อ agent/connector/tool/trigger กับของจริง, ห้ามชน id แพ็กในเครื่อง, ห้าม agent ที่ผสมเนื้อหาภายนอกกับ shell, workflow ถูกบันทึกแบบปิด; ติดตั้งไม่ทับของเดิมและบันทึกว่าใส่อะไรไว้ที่ `user/packs/<id>.json`
  - ถอนได้แล้ว: ลบเฉพาะ agent/connector/workflow ที่แพ็กสร้างและยังมีอยู่; ของที่ workflow/agent อื่นใช้อยู่จะถูกเก็บไว้; record ที่ติดตั้งก่อนมีระบบติดตามลบได้แต่ของยังอยู่ (แจ้งใน UI)
  - remote catalog (`MIMI_PACK_CATALOG_URL`) มีแล้ว: จำกัด https, 5 วินาที, 4 MB และตรวจแพ็กทุกตัว; ตั้งแต่ 0.10 มี **ลายเซ็น Ed25519**
    (`MIMI_PACK_CATALOG_KEY` — เซ็นกับไบต์ของ index ที่ `<url>.sig` พร้อม `serial` กัน replay ของ catalog เก่า; ไม่ตั้ง key = ไม่ได้เซ็น หน้าจอจะบอก) —
    แพ็กจากคนอื่นที่ไม่มีลายเซ็นยังเทียบเท่าโค้ดที่กระทำการแทนผู้ใช้ได้ ต้องอ่าน prompt/เครื่องมือ/workflow ในหน้า preview ก่อนติดตั้ง
    (รอบ 2026-12-05 เพิ่ม: catalog และ pack-by-URL ต้องเป็นที่อยู่สาธารณะ ผ่าน `assertPublicUrl`)
- **OpenAPI import**: JSON เท่านั้น ไม่เกิน 2 MB, server ต้องเป็น https และไม่ใช่ LAN/local, ห้ามชน native key หรือชื่อ tool เดิม, สูงสุด 50 imported connectors / 200 operations; ทุก operation เป็น `untrustedInput`, risk ตาม method, ไม่มี trigger, ไม่ใช้ absolute URL หรือยืม Google token; ไฟล์ที่เสียถูกข้ามพร้อม log และลบ/แทนที่ได้จาก UI
  - pagination (page/cursor/nextPageToken) และ `x-mimi-rate-limit` ถูก derive แล้ว; **ยังเปิด**: trigger และ `itemsPath` นอก `x-mimi-items-path` ไม่ถูก derive และยังไม่ได้ทดสอบกับ spec จริงจำนวนมาก
- **Cloudflare tunnel**: quick tunnel เปิด https ชั่วคราวให้ webhook/calendar push; named tunnel (`MIMI_CLOUDFLARED_TUNNEL` + URL/config) ให้ URL คงที่และเริ่มเองได้; ต้องมี `MIMI_TOKEN` ≥ 16 ตัว, ปฏิเสธเมื่อ core มี public address อยู่แล้ว, ปฏิเสธ ChatGPT plan ระหว่างเปิด, limiter นับ `cf-connecting-ip`, cloudflared ได้ environment ที่ไม่มี secret; ใครรู้ URL จะเห็นหน้าเข้าสู่ระบบแต่ยังต้องผ่านรหัสผ่าน/2FA
  - **ยังเปิด**: ไม่มี UI/Cloudflare Access ในตัว, named tunnel ต้องตั้ง env/config เอง, cloudflared เป็น binary ที่ผู้ใช้ติดตั้งเอง (supply chain ของเครื่องนั้น) และยังไม่ได้ทดสอบกับ Cloudflare จริงในรอบนี้
- **2FA และรหัสผ่าน**: recovery codes 10 รหัสถูกเก็บแบบ SHA-256 และใช้ได้ครั้งละรหัส; การสร้างชุดใหม่ต้องใช้รหัสผ่านและทำให้รหัสเก่าที่เหลือใช้ไม่ได้; หน้าเปลี่ยนรหัสผ่านเพิกถอน session อื่น; gateway ส่ง `security-alert` ไปยังอุปกรณ์อื่นที่เปิดอยู่เมื่อมี session ใหม่ (ไม่มีประวัติ/อีเมล) — UI smoke ของการเปิด/ปิด 2FA, recovery codes และ alert ยังไม่ได้ทำ

## 15. รอบสำรวจซ้ำ 2026-12-05 (0.10.0) — ช่องที่พบใหม่และแก่นของรอบนี้

สำรวจครอบทั้ง core server, PC agent, extension, web client, secrets และ sandbox โดยเทียบกับเอกสารนี้;
สิ่งที่เอกสารอ้างไว้ตรงกับโค้ดจริง (ตรวจจุดสำคัญแล้ว) ยกเว้นข้อ §3/§4 ที่แก้ไขด้านบน

**แก้แล้วในรอบนี้ (มี regression test ทุกข้อ):**

- **สูง–กลาง · DNS rebinding ใน SSRF guard**: `safeFetch` เดิม resolve ชื่อเพื่อตรวจว่าเป็น IP สาธารณะ แล้วส่ง *URL*
  ต่อให้ `fetch` ซึ่ง resolve DNS **ใหม่** — ผู้คุม DNS ของชื่อสาธารณะตอบ IP ปลอดภัยตอนเช็ค แต่ตอบ `127.0.0.1`/metadata/LAN ตอนเชื่อมต่อจริง
  ตอนนี้เมื่อไม่มี `fetchFn` ที่ถูก inject (production) คำขอรันบน http/https request ของโมดูลเอง พร้อม `lookup` ที่ **pin** ไปที่ IP
  ที่ตรวจแล้วเท่านั้น — Host header, TLS SNI และการตรวจ certificate ยึดชื่อที่ผู้ใช้ระบุเหมือนเดิม และยังเช็คใหม่ทุก hop ของ redirect
  (`workflows/net-guard.ts`; `tools/media-tools.ts` ที่เคยวน redirect เองก็เข้ามาในกติกาเดียวกัน;
  test ใน `connector-security.test.ts` ใช้ transport seam พิสูจน์ว่า lookup ที่ transport ได้รับคือชุด address ที่ตรวจแล้วเท่านั้น)
  ยังเหลือ: caller ที่ inject `fetchFn` จริงโดยไม่ส่ง `lookup` จะปิด guard (กติกาเดิมที่ test ใช้อยู่ — บอกไว้ใน doc comment แล้ว)
- **สูง–กลาง · shell hook template injection**: `{{summary}}`/`{{result}}`/`{{input}}` ฯลฯ (ค่าที่โมเดล/เนื้อหาภายนอกมีอิทธิพล)
  เคยถูกแทนลง command ก่อนรันผ่าน shell จริง ตอนนี้ schema ของ hooks ปฏิเสธ placeholder เหล่านั้นใน `command` ตั้งแต่อ่าน/บันทึกไฟล์
  ให้อ่านจากตัวแปร `MIMI_*` หรือ JSON บน stdin แทน; ที่ยังใช้ใน command ได้คือค่าที่ server สร้างเอง: `{{event}}` `{{thread}}`
  `{{chatId}}` `{{sessionId}}` `{{traceId}}` (`hooks/hooks.ts`; test ใน `hooks.test.ts` + `server.test.ts`)
- **กลาง · extension: selector injection ที่ secret field**: `ref` เคยถูกแทนเข้า CSS selector โดยไม่ escape —
  ref ที่ถูกออกแบบสามารถ match ไปยัง field ที่ snapshot ปิดไว้ได้ ตอนนี้ `borrowClick`/`borrowType` รับเฉพาะ `^e\d+$`
  เหมือน schema ฝั่ง PC (`extension/background.js`; test แยก source แล้วรันใน vm ที่ `injected.test.ts`)
- **ต่ำ · `POST /mcp` และ `POST /app/<action>` ไม่ผ่าน limiter** — ตอนนี้เข้า `AuthLimiter` เดียวกับ `/api` และ WS
  (ผิดเกินจะโดน 429/401 ตาม route) และ `MIMI_MCP_TOKEN` ต่ำกว่า 16 ตัวถูกปฏิเสธตั้งแต่ startup (`server.ts`, `config.ts`; test ใน `security.test.ts`)
- **ต่ำ · webhook `?secret=` บน POST/PUT** — secret ใน query จะไปโผล่ใน access log ของ proxy; ตอนนี้ query ใช้ได้เฉพาะ GET
  (ที่ทั้ง URL เป็น credential อยู่แล้วตามดีไซน์) ส่วน POST/PUT ต้องใช้ header `x-mimi-secret` (`http-api.ts`; test ใน `security.test.ts`)
- **ต่ำ · CSV injection (DDE) ในส่งออกแชต**: ข้อความที่ขึ้นต้นด้วย `=` `+` `-` `@` tab CR จะถูก Excel ตีความเป็นสูตร —
  ตอนนี้ขยายด้วย `'` นำหน้าให้เป็นข้อความ (`chat/chat-export.ts`; test ใน `storage-policy.test.ts`)
- **ต่ำ · dialog ยืนยันบนเครื่อง (PowerShell/osascript/zenity) เคยรับ `...process.env` เต็มชุด** รวม `MIMI_TOKEN` —
  ตอนนี้ใช้ `sanitizedEnv()` เดียวกับคำสั่งของผู้ใช้ + ตัวแปร `MIMI_CONSENT_*` (`pc-agent/local-consent.ts`, `dialogEnv`; test ใน `file-perms.test.ts`)
- **ต่ำ · `/api/calendar/push` เคยตอบ raw error message** ให้ผู้ไม่ผ่าน auth — ตอนนี้ตอบคำเดียว เหตุผลอยู่ใน log ของ server (`calendar/push.ts`)
- **ต่ำ · pack URL ไม่ผ่าน private-address check** — `MIMI_PACK_CATALOG_URL` และ pack-by-URL ตอนนี้ตรวจด้วย `assertPublicUrl`
  เหมือน `web_fetch` (`packs/packs.ts`, `packs/remote-catalog.ts`)
- **ต่ำ · relay ของ browser lending เทียบ token แบบไม่ timing-safe** — เปลี่ยนเป็น `timingSafeEqual` (`pc-agent/browser-lending/relay.ts`)

**ยังเปิด (ยอมรับไว้โดยชัดเจน):**

- ไฟล์ secrets บน POSIX ใช้ mode 600; บน Windows ใช้ ACL ผ่าน `icacls` ตอนสร้างไฟล์ — ถ้า `icacls` ล้ม จะปล่อยผ่านเงียบ ๆ
  (โปรไฟล์ผู้ใช้ยังกันคนอื่นอยู่) ไม่มีการใช้ DPAPI
- hook ชนิด http ใช้ `fetch` ตรง ๆ ไม่ผ่าน `safeFetch` — เป็นค่าที่ผู้ใช้เขียนเองจึงยอมรับได้ แต่ไม่สอดคล้องกับกติกาของ custom tool
- respond node ของ workflow ตั้ง response header ได้เกือบอิสระบน origin ของ core (Node ป้องกัน CRLF แล้ว; ผู้เขียน workflow เท่านั้นที่ทำได้)
- ทางหนีทั้งหมดของ `safeFetch` แบบ inject `fetchFn` ไม่ pin — ใช้กับ test และ connector runtime ที่เจาะจงเท่านั้น

## สิ่งที่ยังไม่ได้ตรวจ

deploy จริงบน Railway (header `Host`, `*.railway.internal`, IPv6), Android จริง/FCM, iPhone, Apple Silicon, Windows,
การทดสอบเจาะระบบโดยบุคคลภายนอก, การทบทวน dependency ทั้งหมด (ทำแค่ `npm audit`), UI smoke ของ setup wizard / packs /
OpenAPI import / tunnel / 2FA, tunnel จริงกับ Cloudflare + calendar push จริง, TOTP กับ authenticator app จริง,
signed/notarized build และ Android release signing, OpenAPI import กับ spec จริง, packs ที่ใช้ credential จริง,
การถอนแพ็กกับข้อมูลจริง, recovery codes และการเปลี่ยนรหัสผ่านผ่าน UI จริง, security alert กับอุปกรณ์จริง,
manual OS matrix และ real Gmail/Outlook/YouTube
