# Windows release checklist (2026-12-12)

> สร้างจาก HANDOFF รอบ 42, `apps/windows/README.md`, `docs/native/windows-qa-checklist.md`,
> `docs/review-wp12-windows-2026-12-10.md`, `apps/windows/package/README.md` และ `.github/workflows/release.yml`
> ติ๊กเมื่อ "พิสูจน์แล้ว" เท่านั้น (มีคำสั่ง/ภาพ/หลักฐาน) — ห้ามติ๊กเพราะเปิดดูผ่าน ๆ

## 0. ปิดงานค้างก่อน

- [x] งานใน working tree (Help page, `HelpTip`, tooltip, `HelpCatalog`) เสร็จและ commit (`43caab3`, 2026-12-12)
- [ ] push (repo ยัง local-only ไม่มี remote)
- [ ] ต่ออายุ OpenCode API key (401 อยู่ตอนนี้) และรีสตาร์ทแอปให้รับ `MIMI_CONFIG`

## 1. ชุดตรวจอัตโนมัติ (ต้องเขียวทั้งหมด)

> รันเมื่อ 2026-12-12 บนเครื่องเจ้าของ (Windows) · `npm` ต้องเรียกผ่าน `npm.cmd` เพราะ `npm.ps1` ถูก execution policy บล็อก

- [x] `dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64` → 0 error / 0 warning
- [x] `dotnet test apps/windows/tests/Mimi.Core.Tests` → **679/679 ผ่าน**
- [x] `MIMI_SLOW_TEST=1` → **679/679 ผ่าน**
- [x] `dotnet test apps/windows/tests/Mimi.App.UiTests` (core + mock LLM) → **22 เทสต์ · ผ่าน 17 · ล้ม 2 · ข้าม 3** รอบแรก; รอบสอง ผ่าน 14 · ล้ม 5; 5 ตัวที่ล้มรันซ้ำแยกชุดผ่าน **5/5** และ StatusSync ผ่านเดี่ยวหลังแก้ → สรุป: ไม่มี regression แต่ชุด UI test เป็น flake บนเดสก์ท็อปจริง
  - แก้แล้ว: `StatusSyncTests.The_status_line_...` → `Status` แสดง "กำลังตอบ · เครือข่ายช้า" พร้อมกัน + unit test ใหม่
  - flake: `The_browser_opens_firefox_...` (ผ่านเดี่ยว 19 วิ) และ 5 ตัวของรอบสอง (ผ่านรวม 5/5)
  - ข้าม 3: FirstRun (ต้อง `MIMI_UI_TEST_FIRST_RUN=1`), model picker + hub models (ต้อง `MIMI_UI_TEST_MODEL_DATA=1`)
- [x] `npm test` → 1281 เทสต์: ผ่าน 1270 · ล้ม 2 · ข้าม 9; ตัวที่ล้มเป็น flake จากโหลดขนาน (`browser-profiles` และ `telegram end to end`) รันเดี่ยวผ่าน **6/6** และ **8/8**
- [x] `npm run typecheck` → ผ่าน
- [x] `node --check packages/ui/app.js` → ผ่าน

## 2. แพ็กและการแจกจ่าย

- [x] build แพ็กใหม่จากโค้ดรอบนี้ (`node scripts/build-win-native.mjs`) — **ห้ามแจก `dist/` เก่า** → `dist/win-native/Mimi-0.11.0-win-x64.zip` (183.8 MB) + `Mimi-0.11.0-win-x64-setup.exe` (108.1 MB, 2026-12-12 · ใช้ NSIS 3.11 portable เพราะเครื่องนี้ไม่มี makensis)
- [x] ตรวจแพ็กไม่มี gateway URL / ชื่อโมเดล / ราคาของเจ้าของ (`mimi.json` ส่วนตัวไม่หลุด) → ไม่มี `mimi.json`/`auth.json`/`provider-pricing.json`/`.env`; term เดียวที่เจอคือ `provider.opencode.api` ซึ่งเป็น URL สาธารณะที่มีอยู่แล้วในซอร์ส/เอกสาร
- [x] `release.yml` สลับจาก Electron (`npm run build:win`) เป็น `setup-dotnet` 10.x + `node scripts/build-win-native.mjs` (2026-12-12; YAML parse ผ่าน — ยังต้องรันบน CI และทดสอบ updater ก่อน tag จริง)
- [ ] ทดสอบ updater จากแอป Electron เดิม → แอป native (โครง zip `Mimi/Mimi.exe` เดียวกัน)
- [ ] ทดสอบติดตั้ง `setup.exe` ทับแอป Electron ที่ติดตั้งอยู่ (สร้าง installer ได้แล้ว; ยังไม่ได้ติดตั้งจริงเพราะจะทับแอปที่กำลังใช้อยู่)
- [ ] ทดสอบอัปเดต end-to-end (zip + `SHA256SUMS.txt` + ผู้ลงนามเดียวกัน)
- [ ] ใบรับรอง code signing + ตั้ง `WIN_CSC_*` (ถ้าจะปล่อยแบบ signed)

## 3. WNS / package identity (ตัดสินใจ)

- [ ] ตัดสินใจ: ปล่อยโดยไม่มี WNS หรือทำ WNS รอบนี้
- [ ] ถ้าทำ: มี cert → sparse package ลงทะเบียน/เซ็น → Entra ID app → ทดสอบ end-to-end (`apps/windows/package/README.md` §4)
- [ ] ถ้าไม่ทำ: เขียนข้อจำกัด (ไม่มี push ตอนปิดแอป, ไม่มี widget) ใน release notes

## 4. Manual QA (ดู `docs/native/windows-qa-checklist.md`)

- [ ] Visual QA 9 หน้า: แชต 2D, แชต VRM 3D, ContentDialog, แชตกลุ่ม, Workflow editor, Workspace, แกลเลอรี/3D, RTL+DPI 125/150%, ติดตั้งใหม่ (สว่าง/มืด)
- [ ] ส่งต่อ
- [ ] รีแอ็กชันบนเครื่องจริง
- [ ] ค้นหาข้อความหน้าเก่า (>10 หน้า ต้องบอกหาไม่เจอ ไม่ค้าง)
- [ ] การ์ดขออนุญาต (ต้องเพิ่ม tool call ใน `mock-llm.cjs` ก่อน)
- [ ] FlaUI ครบชุด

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
