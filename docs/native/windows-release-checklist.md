# Windows release checklist (2026-12-12)

> สร้างจาก HANDOFF รอบ 42, `apps/windows/README.md`, `docs/native/windows-qa-checklist.md`,
> `docs/review-wp12-windows-2026-12-10.md`, `apps/windows/package/README.md` และ `.github/workflows/release.yml`
> ติ๊กเมื่อ "พิสูจน์แล้ว" เท่านั้น (มีคำสั่ง/ภาพ/หลักฐาน) — ห้ามติ๊กเพราะเปิดดูผ่าน ๆ

## 0. ปิดงานค้างก่อน

- [x] งานใน working tree (Help page, `HelpTip`, tooltip, `HelpCatalog`) เสร็จและ commit (`43caab3`, 2026-12-12)
- [x] push/ตั้ง remote ให้ repo local — เสร็จ 2026-12-13: ตั้ง `origin` เป็น `Nbcybg/Project-Mimi`, สำรอง main เก่า (`9eb2a6c`, 2026-12-08) เป็น branch `backup/main-2026-12-13-before-local-history` บน GitHub ก่อน แล้วแทนที่ `main` ด้วยประวัติ local (init ใหม่ 2026-12-12, ไม่มี merge-base กับของเดิม) แบบ force-with-lease; branch สำรองเดิมทุกก้อนไม่ถูกแตะ

> หมายเหตุ (ไม่ใช่เงื่อนไข release): API key ของ provider (เช่น OpenCode) เป็นของ**ผู้ใช้แต่ละคน** — ผู้ใช้เชื่อมต่อ provider เองในตัวช่วยติดตั้งตอนเปิดแอปครั้งแรก คีย์เก็บอยู่ที่เครื่อง/เซิร์ฟเวอร์ของผู้ใช้เอง แอปไม่แจก key และต้องไม่แพ็ก key ของเครื่องพัฒนาไปกับตัวติดตั้ง (งาน WP6 กันการรั่วไหลเรื่องนี้แล้ว) การต่ออายุ OpenCode key ที่เคยเจอ 401 (HANDOFF รอบ 42) จึงเป็นงานของเครื่องพัฒนาของเจ้าของล้วน ๆ ไม่ได้เป็นข้อที่ต้องผ่านเพื่อปล่อยแอป — อย่าใส่กลับเข้ามาใน checklist นี้

## 1. ชุดตรวจอัตโนมัติ (ต้องเขียวทั้งหมด)

> รันสด 2026-12-13 บนเครื่องเจ้าของ (Windows) ที่ HEAD `d15d23c` (รวมรอบ UI `42d2e9c`) · `npm` ต้องเรียกผ่าน `npm.cmd` เพราะ `npm.ps1` ถูก execution policy บล็อก · ผลของรอบ 2026-12-12 (บน `43caab3`) เก็บไว้เทียบใต้แต่ละข้อที่เปลี่ยน

- [x] `dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64` → 0 error / 0 warning (รันซ้ำ 2026-12-13)
- [x] `dotnet test apps/windows/tests/Mimi.Core.Tests` → **680/680 ผ่าน** (2026-12-13; รอบก่อน 679/679)
- [x] `MIMI_SLOW_TEST=1` → **680/680 ผ่าน** (2026-12-13)
- [ ] `dotnet test apps/windows/tests/Mimi.App.UiTests` (core + mock LLM) → **ยังยืนยันไม่ได้ในรอบ 2026-12-13**: รันเต็มชุด (ตั้ง test core + mock LLM ตาม README) ได้ **22 เทสต์ · ผ่าน 9 · ล้ม 10 · ข้าม 3** และรันซ้ำเฉพาะ 10 ตัวที่ล้มได้ **0/10** (อาการ: `not found: Composer`/`RailButton`, `NoClickablePointException`, "the Workspace must be in front for key presses" — ภาพหน้าจอที่ `%TEMP%\mimi-ui-shots\`)
  - เทียบรอบ 2026-12-12 (ก่อน `42d2e9c`): ผ่าน 17 · ล้ม 2 · ข้าม 3 และตัวที่ล้มรันแยกชุดผ่านหมด — รอบนี้พิสูจน์ไม่ได้ว่าเป็น regression จากรอบ UI (`42d2e9c`: breathing/page-enter animations, ChatListNav) หรือสภาพแวดล้อม (foreground ถูกแย่งระหว่างรันยาว 12 นาที) เพราะรันซ้ำแยกชุดก็ยังล้ม ต้องรันใหม่บนเดสก์ท็อปว่าง ๆ ก่อนตัดสิน
  - ข้าม 3 (เท่าเดิม): FirstRun (ต้อง `MIMI_UI_TEST_FIRST_RUN=1`), model picker + hub models (ต้อง `MIMI_UI_TEST_MODEL_DATA=1`); ไม่ตั้ง `MIMI_UI_TEST_CORE`/`MIMI_UI_TEST_TOKEN` = ข้ามหมด 22
- [x] `npm test` → 1281 เทสต์: ผ่าน 1270 · ล้ม 2 · ข้าม 9 (รันซ้ำ 2026-12-13, ตัวเลขเท่าเดิม); ตัวที่ล้มรอบนี้คือ `telegram end to end` กับ `claude-component` (server install) — รันเดี่ยวสองไฟล์ผ่านรวม **14/14** (flake จากโหลดขนานเหมือนเดิม)
- [x] `npm run typecheck` → ผ่าน (รันซ้ำ 2026-12-13)
- [x] `node --check packages/ui/app.js` → ผ่าน (รันซ้ำ 2026-12-13)

## 2. แพ็กและการแจกจ่าย

- [x] build แพ็กใหม่จากโค้ดรอบนี้ (`node scripts/build-win-native.mjs`) — **ห้ามแจก `dist/` เก่า** → `dist/win-native/Mimi-0.11.0-win-x64.zip` (186.3 MB) + `Mimi-0.11.0-win-x64-setup.exe` (108.1 MB, build ซ้ำ 2026-12-13 จาก HEAD `d15d23c` · ใช้ NSIS 3.11 portable ที่ `%TEMP%\opencode\nsis` เพราะเครื่องนี้ไม่มี makensis ใน PATH)
- [x] ตรวจแพ็กไม่มี gateway URL / ชื่อโมเดล / ราคาของเจ้าของ (`mimi.json` ส่วนตัวไม่หลุด) → ไม่มี `mimi.json`/`auth.json`/`provider-pricing.json`/`.env` (สแกนซ้ำแพ็ก 2026-12-13: ไม่พบไฟล์ดังกล่าวเลย มี `core/mimi.example.json` แทน); term เดียวที่เจอคือ `provider.opencode.api` ซึ่งเป็น URL สาธารณะที่มีอยู่แล้วในซอร์ส/เอกสาร
- [x] `release.yml` สลับจาก Electron (`npm run build:win`) เป็น `setup-dotnet` 10.x + `node scripts/build-win-native.mjs` (2026-12-12; 2026-12-13 เพิ่ม: หน้า release มีตาราง SHA-256 ทุกไฟล์ติดตั้ง + build-provenance attestation ทุก asset + ขั้นตอน SmartScreen "More info → Run anyway" — prototype unsigned/open-source)
  - รันบน CI จริงแล้ว (2026-12-13, tag `v0.11.1-prototype`): สองรอบแรกล้มที่ windows job — (1) `fetch-geckodriver` แกะ zip ด้วย Expand-Archive ไม่ทำงานบน cache เย็น (แก้เป็น tar.exe) (2) Node บน runner เป็น 24.23.0 แต่ไฟล์ license ใน repo เป็นของ 24.18.0 (แก้โดย pin setup-node เป็น 24.18.0) — รอบสาม (run `49088383162`) **ผ่านทุก job** และ release `v0.11.1-prototype` มี assets ครบ (win zip/setup + mac 2 ตัว + `SHA256SUMS.txt`), body มีตาราง checksum/ขั้นตอน SmartScreen/provenance จริง และ attestation ของ zip ตรวจพบ 1 รายการตาม digest
- [ ] ทดสอบ updater จากแอป Electron เดิม → แอป native (โครง zip `Mimi/Mimi.exe` เดียวกัน)
  - หลักฐานบางส่วน (2026-12-13, sandbox): Electron updater (`packages/desktop/updater.cjs`) ดาวน์โหลด zip โครง native จาก HTTP local + ตรวจ `SHA256SUMS.txt` + สลับไฟล์ (`/MIR`, เก็บ uninstaller) + เปิดแอปใหม่ — mechanism ผ่านครบ; เจอบั๊กจริงระหว่างทดสอบ (`detached:true` ทำให้ pipeline `tasklist|find` ใน `update.cmd` ค้าง) แก้ใน `updater.cjs` แล้ว (ตัด `detached` ฝั่ง win32, ยังมี `child.unref()`)
  - ยังขาด: รันในตัวแอป Electron GUI จริง (เครื่องนี้ติดตั้ง **native** 0.11.0 อยู่ ไม่มี Electron เก่าให้ทดสอบ hand-off — ต้อง build Electron จากประวัติสำรอง v0.10.3 ใน sandbox เพิ่ม) — ส่วนเส้นทาง native→native แบบ unsigned ทดสอบจริงผ่านแล้ว ดูข้อถัดไป
- [ ] ทดสอบติดตั้ง `setup.exe` ทับแอป Electron ที่ติดตั้งอยู่ (สร้าง installer ได้แล้ว; ยังไม่ได้ติดตั้งจริงเพราะจะทับแอปที่กำลังใช้อยู่)
- [x] ทดสอบอัปเดต end-to-end (zip + `SHA256SUMS.txt` + ผู้ลงนามเดียวกัน) — **เคส unsigned ผ่านจริงบนแอปที่ติดตั้งอยู่ (2026-12-13)**: แอป native 0.11.0 (unsigned) ที่ `Programs\Mimi` อัปเดตตัวเองเป็น **0.11.1** ผ่านปุ่มในหน้า Settings → ดาวน์โหลด zip จาก release `v0.11.1-prototype` บน GitHub → ตรวจ `SHA256SUMS.txt` → `CheckSignature` ข้ามตามออกแบบเพราะตัวปัจจุบัน unsigned → สลับไฟล์แบบ `/MIR` → เปิดใหม่เอง; พิสูจน์ลูกโซ่แฮช: SHA-256 ของ zip ที่โหลดมา = digest บนหน้า release (`c44a872e…`) และ SHA-256 ของ `Mimi.exe` ที่ติดตั้ง (`59D5A706…`) = ไฟล์เดียวกันใน zip เป๊ะ, Authenticode ของทั้งสองฝั่งเป็น `NotSigned` — **อัปเดตแบบ unsigned ใช้ได้จริง ไม่บล็อกการปล่อย prototype**
  - หลักฐานเสริมก่อนหน้า (2026-12-13, sandbox): ฝั่ง native ใช้ `Updater.Download` ตัวจริงกับ zip + `SHA256SUMS.txt` ผ่าน HTTP, สลับไฟล์หลัง process ปิดแล้วเปิดแอปใหม่ — ผ่านทั้ง native และ Electron JS; unit tests `UpdaterTests` 12/12 และ `desktop-updater.test.ts` ผ่าน; GitHub lookup จริงก่อนมี release ใหม่ก็ถูกต้อง (0.11.0 ไม่ถูกเสนอเพราะ latest เก่ากว่า)
  - เหลือเฉพาะเคส signed: "ผู้ลงนามเดียวกัน" ทดสอบได้แค่ mock ใน unit test จนกว่าจะมี cert จริง (release นี้ unsigned โดยตั้งใจ)
  - หมายเหตุเล็ก: โฟลเดอร์ stage `%LOCALAPPDATA%\Mimi-update` ค้างหลังอัปเดตจริงหนึ่งครั้ง (`rmdir` ในสคริปต์สลับไฟล์ไม่สำเร็จเพราะไฟล์ถูกสแกนชั่วคราว) — ลบมือแล้วหาย อัปเดตรอบถัดไปลบ stage ทิ้งก่อนดาวน์โหลดอยู่แล้ว
- [ ] ใบรับรอง code signing + ตั้ง `WIN_CSC_*` (ถ้าจะปล่อยแบบ signed) — ขั้นตอนอยู่ที่ `docs/admin.md` หัวข้อ "ตั้ง code signing ของ Windows"; ตรวจก่อนซื้อว่า CA ส่งออก .pfx ได้ (คีย์บน HSM/token ทำให้ .pfx ไม่ได้)

## 3. WNS / package identity (ตัดสินใจ)

- [x] ตัดสินใจ: **ทำ WNS รอบนี้** (เจ้าของสั่ง 2026-12-13)
- [ ] ถ้าทำ: มี cert → sparse package ลงทะเบียน/เซ็น → Entra ID app → ทดสอบ end-to-end (`apps/windows/package/README.md` §4)
  - คืบหน้า (2026-12-13, เครื่องพัฒนา): สร้าง manifest จากแม่แบบได้, สร้าง dev certificate แบบ self-signed `CN=Mimi Dev` (PFX เก็บ**นอก repo**, เพิ่ม `*.pfx` ใน `.gitignore` แล้ว) และแพ็ก+เซ็น sparse `.msix` ด้วย MakeAppx/SignTool (SDK 26100) สำเร็จ — **แต่ลงทะเบียนบนเครื่องนี้ไม่ผ่าน**: `0x80073CF0 / 0x800B0109 The root certificate of the signature in the app package or bundle must be trusted` import เข้า user Root/TrustedPeople แล้วก็ไม่พอ ตัวติดตั้ง (AppX Deployment Service) เช็ค machine trust จึงต้อง import cert เข้า machine Root/TrustedPeople ด้วยสิทธิ์ admin ครั้งเดียว หรือใช้ cert สำหรับปล่อยจริงจาก CA ที่ Windows เชื่อถืออยู่แล้ว
  - ยังขาด: (1) ขั้น admin import cert ข้างบน หรือ cert ปล่อยจริง, (2) Entra ID app ของเจ้าของ (tenant/client ID/client secret — สร้างในบัญชี Microsoft ของเจ้าของเอง แล้วตั้ง `MIMI_WNS_TENANT_ID`/`MIMI_WNS_CLIENT_ID`/`MIMI_WNS_CLIENT_SECRET` ฝั่ง core/gateway), (3) ทดสอบ push end-to-end ตาม `apps/windows/package/README.md` §4
  - **ตัดสินใจ 2026-12-13: แยก sparse package (MSIX) ออกจากการปล่อย prototype นี้** เพราะต้องใช้ cert ที่ Windows เชื่อถือได้ — release นี้จึงไม่มี WNS push ตอนปิดแอป/widget (เขียนเป็นข้อจำกัดใน release notes แล้ว) และ WNS กลับมาทำเมื่อมี cert
- (ไม่ใช้) ถ้าไม่ทำ: เขียนข้อจำกัด (ไม่มี push ตอนปิดแอป, ไม่มี widget) ใน release notes — ตัดสินใจทำ WNS แล้ว ข้อจำกัดเดิมใน §6 และร่าง release notes ให้คงไว้ก่อน และลบ/แก้เมื่อ WNS ผ่าน end-to-end จริงเท่านั้น

## 4. Manual QA (ดู `docs/native/windows-qa-checklist.md`)

- [ ] Visual QA 9 หน้า: แชต 2D, แชต VRM 3D, ContentDialog, แชตกลุ่ม, Workflow editor, Workspace, แกลเลอรี/3D, RTL+DPI 125/150%, ติดตั้งใหม่ (สว่าง/มืด)
- [ ] ส่งต่อ
- [ ] รีแอ็กชันบนเครื่องจริง
- [ ] ค้นหาข้อความหน้าเก่า (>10 หน้า ต้องบอกหาไม่เจอ ไม่ค้าง)
- [ ] การ์ดขออนุญาต (เงื่อนไขก่อนหน้าเสร็จแล้ว: `mock-llm.cjs` มี tool call `write_file` — เหลือรัน QA จริงบนเครื่อง)
- [ ] FlaUI ครบชุด (รัน 2026-12-13 ตาม §1: 9 ผ่าน · 10 ล้ม · 3 ข้าม และรันซ้ำตัวที่ล้มยังไม่ผ่าน — ยังติ๊กไม่ได้จนกว่าจะรันผ่านบนเดสก์ท็อปว่าง)

## 5. Manual test จาก README / review

- [ ] ถาด/เมนู, toast + คลิกเปิดแชต
- [ ] ปุ่มมีเดีย/SMTC, EQ ฟังด้วยหู, อัดเสียง, แนบไฟล์/ลากวาง
- [ ] การ์ดขออนุญาต + approval กับเครื่องมือจริง, PC agent + กล่อง consent
- [ ] ล็อกอัตโนมัติ, เปิดตอนเข้าสู่ระบบ
- [ ] gateway + 2FA จริง, YouTube จริง
- [ ] หน้าจัดการ: OAuth Google/Microsoft, กล่องเมลจริง, MCP server, นำเข้า OpenAPI/n8n, อัปโหลดรูป/VRM/คลังความรู้, สำรองข้อมูล, 2FA, tunnel, การ์ด task, อ่านออกเสียงไทย, แชตกลุ่มหลาย agent
- [ ] B1–B5 บน GUI: แทรกบนลิงก์ช้า, ตัวชี้ "เครือข่ายช้า", Stop ตอน pending, Esc Esc, "กำลังหยุด…", อัปโหลด resume, Quit ตอนส่งค้าง (12 ข้อท้าย `docs/review-wp12-windows-2026-12-10.md`)
- [ ] รอบ 41: ดึงราคาจาก provider จริง, wizard บนติดตั้งใหม่, Hub ราคาโมเดล, ราคา peak, แคชราคาบน core ที่ deploy
- [ ] Windows 10 จริง
- [ ] arm64 บนเครื่อง arm64 จริง

## 6. ข้อจำกัดที่ต้องเขียนใน release notes (ถ้ายังไม่แก้)

> ร่างครบแล้วที่ `docs/native/windows-release-notes-draft.md` (2026-12-12)

- [x] ไม่มี WNS push ตอนปิดแอป / ไม่มี Windows widget
- [x] เปิดแอปครั้งแรกหลังย้ายจาก Electron ต้องล็อกอินใหม่
- [x] snippet ค้นหาภาษาไทยอาจเริ่มกลางพยางค์
- [x] build unsigned (ถ้ายังไม่มี cert)
- [x] Windows 10 / arm64 ยังไม่ยืนยัน
