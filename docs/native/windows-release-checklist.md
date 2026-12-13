# Windows release checklist (2026-12-12)

> สร้างจาก HANDOFF รอบ 42, `apps/windows/README.md`, `docs/native/windows-qa-checklist.md`,
> `docs/review-wp12-windows-2026-12-10.md`, `apps/windows/package/README.md` และ `.github/workflows/release.yml`
> ติ๊กเมื่อ "พิสูจน์แล้ว" เท่านั้น (มีคำสั่ง/ภาพ/หลักฐาน) — ห้ามติ๊กเพราะเปิดดูผ่าน ๆ

## 0. ปิดงานค้างก่อน

- [x] งานใน working tree (Help page, `HelpTip`, tooltip, `HelpCatalog`) เสร็จและ commit (`43caab3`, 2026-12-12)
- [ ] push/ตั้ง remote ให้ repo local (GitHub `Nbcybg/Project-Mimi` เป็น public อยู่แล้ว แต่ repo local นี้ยังไม่มี remote และประวัติเพิ่ง init ใหม่ 2026-12-12 — ต้องเทียบ/รวมประวัติกับ remote ก่อน push ห้าม force ทับ)

> หมายเหตุ (ไม่ใช่เงื่อนไข release): API key ของ provider (เช่น OpenCode) เป็นของ**ผู้ใช้แต่ละคน** — ผู้ใช้เชื่อมต่อ provider เองในตัวช่วยติดตั้งตอนเปิดแอปครั้งแรก คีย์เก็บอยู่ที่เครื่อง/เซิร์ฟเวอร์ของผู้ใช้เอง แอปไม่แจก key และต้องไม่แพ็ก key ของเครื่องพัฒนาไปกับตัวติดตั้ง (งาน WP6 กันการรั่วไหลเรื่องนี้แล้ว) การต่ออายุ OpenCode key ที่เคยเจอ 401 (HANDOFF รอบ 42) จึงเป็นงานของเครื่องพัฒนาของเจ้าของล้วน ๆ ไม่ได้เป็นข้อที่ต้องผ่านเพื่อปล่อยแอป — อย่าใส่กลับเข้ามาใน checklist นี้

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
  - หลักฐานบางส่วน (2026-12-13, sandbox): Electron updater (`packages/desktop/updater.cjs`) ดาวน์โหลด zip โครง native จาก HTTP local + ตรวจ `SHA256SUMS.txt` + สลับไฟล์ (`/MIR`, เก็บ uninstaller) + เปิดแอปใหม่ — mechanism ผ่านครบ; เจอบั๊กจริงระหว่างทดสอบ (`detached:true` ทำให้ pipeline `tasklist|find` ใน `update.cmd` ค้าง) แก้ใน `updater.cjs` แล้ว (ตัด `detached` ฝั่ง win32, ยังมี `child.unref()`)
  - ยังขาด: รันในตัวแอป Electron GUI จริง + release จริงบน GitHub ด้วย tag ที่**ไม่ใช่** prerelease (`/releases/latest` ข้าม prerelease — `-rc`/`-beta` มองไม่เห็นจากตัวอัปเดตเด็ดขาด ดูหมายเหตุใน `release.yml`)
- [ ] ทดสอบติดตั้ง `setup.exe` ทับแอป Electron ที่ติดตั้งอยู่ (สร้าง installer ได้แล้ว; ยังไม่ได้ติดตั้งจริงเพราะจะทับแอปที่กำลังใช้อยู่)
- [ ] ทดสอบอัปเดต end-to-end (zip + `SHA256SUMS.txt` + ผู้ลงนามเดียวกัน)
  - หลักฐานบางส่วน (2026-12-13, sandbox): ฝั่ง native ใช้ `Updater.Download` ตัวจริงกับ zip + `SHA256SUMS.txt` ผ่าน HTTP, `CheckSignature` แบบ unsigned (ข้ามตามออกแบบ), สลับไฟล์หลัง process ปิดแล้วเปิดแอปใหม่ — ผ่านทั้ง native และ Electron JS; unit tests `UpdaterTests` 12/12 และ `desktop-updater.test.ts` ผ่าน
  - GitHub lookup จริง (`Nbcybg/Project-Mimi`): เวอร์ชันปัจจุบัน 0.11.0 ไม่ถูกเสนออัปเดต (latest บน GitHub คือ `0.8.1-prototype` เก่ากว่า), ส่วน 0.8.0 ถูกเสนอ `0.8.1-prototype` พร้อม `SHA256SUMS.txt` — ถูกต้อง
  - ยังขาด: release จริงรอบใหม่บน GitHub (ต้อง push + tag ที่ไม่ใช่ prerelease) และกรณี signed — "ผู้ลงนามเดียวกัน" ทดสอบได้แค่ mock ใน unit test จนกว่าจะมี cert จริง
- [ ] ใบรับรอง code signing + ตั้ง `WIN_CSC_*` (ถ้าจะปล่อยแบบ signed) — ขั้นตอนอยู่ที่ `docs/admin.md` หัวข้อ "ตั้ง code signing ของ Windows"; ตรวจก่อนซื้อว่า CA ส่งออก .pfx ได้ (คีย์บน HSM/token ทำให้ .pfx ไม่ได้)

## 3. WNS / package identity (ตัดสินใจ)

- [x] ตัดสินใจ: **ทำ WNS รอบนี้** (เจ้าของสั่ง 2026-12-13)
- [ ] ถ้าทำ: มี cert → sparse package ลงทะเบียน/เซ็น → Entra ID app → ทดสอบ end-to-end (`apps/windows/package/README.md` §4)
  - คืบหน้า (2026-12-13, เครื่องพัฒนา): สร้าง manifest จากแม่แบบได้, สร้าง dev certificate แบบ self-signed `CN=Mimi Dev` (PFX เก็บ**นอก repo**, เพิ่ม `*.pfx` ใน `.gitignore` แล้ว) และแพ็ก+เซ็น sparse `.msix` ด้วย MakeAppx/SignTool (SDK 26100) สำเร็จ — **แต่ลงทะเบียนบนเครื่องนี้ไม่ผ่าน**: `0x80073CF0 / 0x800B0109 The root certificate of the signature in the app package or bundle must be trusted` import เข้า user Root/TrustedPeople แล้วก็ไม่พอ ตัวติดตั้ง (AppX Deployment Service) เช็ค machine trust จึงต้อง import cert เข้า machine Root/TrustedPeople ด้วยสิทธิ์ admin ครั้งเดียว หรือใช้ cert สำหรับปล่อยจริงจาก CA ที่ Windows เชื่อถืออยู่แล้ว
  - ยังขาด: (1) ขั้น admin import cert ข้างบน หรือ cert ปล่อยจริง, (2) Entra ID app ของเจ้าของ (tenant/client ID/client secret — สร้างในบัญชี Microsoft ของเจ้าของเอง แล้วตั้ง `MIMI_WNS_TENANT_ID`/`MIMI_WNS_CLIENT_ID`/`MIMI_WNS_CLIENT_SECRET` ฝั่ง core/gateway), (3) ทดสอบ push end-to-end ตาม `apps/windows/package/README.md` §4
- (ไม่ใช้) ถ้าไม่ทำ: เขียนข้อจำกัด (ไม่มี push ตอนปิดแอป, ไม่มี widget) ใน release notes — ตัดสินใจทำ WNS แล้ว ข้อจำกัดเดิมใน §6 และร่าง release notes ให้คงไว้ก่อน และลบ/แก้เมื่อ WNS ผ่าน end-to-end จริงเท่านั้น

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
