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

- [x] `dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64` → 0 error / 0 warning (รันซ้ำ 2026-12-14 บน branch `fix/windows-ui-round` หลังแก้ warning CS0252 ใน `ChatView.Composer.cs` ที่รอบ UI ทิ้งไว้ 2 ตัว; รอบก่อน 2026-12-13)
- [x] `dotnet test apps/windows/tests/Mimi.Core.Tests` → **694/694 ผ่าน** (2026-12-14; 680 เดิม + slash/capability/model-picker จากรอบ UI + FileDrop 3 ตัวรอบนี้; รอบ 680/680 เมื่อ 2026-12-13)
- [x] `MIMI_SLOW_TEST=1` → **680/680 ผ่าน** (2026-12-13)
- [x] `dotnet test apps/windows/tests/Mimi.App.UiTests` (core + mock LLM) → **ผ่าน 2 รอบติด** (2026-12-14, `main` `e3c9c70` + การแก้รอบนี้ที่ยังไม่ commit ตอนติ๊ก): แต่ละรอบ = ชุดเต็ม **26/26** (`MIMI_UI_TEST_MODEL_DATA=1`, FirstRun ข้ามในคำสั่งนี้) + FirstRun **1/1** แยกคำสั่งบน core ที่ยังไม่มี API key · core ทดสอบสร้างใหม่ที่ `P:\tools\mimi-uitest` (โมเดลจำลอง 302 ตัว, skill `alpha-note`/`beta-toolkit`), แชต 1 ครั้งก่อนเพื่อให้มีประวัติ usage, ไม่มี `MIMI_CONFIG`
  - แก้ในแอป (พบจากเทสต์): (1) terminal เช็กแค่ `event.code` — ปุ่ม Ctrl+V/C ที่โปรแกรมส่งมา (ไม่มี scan code) บนแป้นไทยกลายเป็นตัว "อ" เข้าเชลล์ → เช็ก `keyCode` เพิ่ม (`terminal.html`) (2) คิวของ Workspace ถูกสร้างใหม่ทุก frame ทำให้ UI Automation เห็นแถวเป็นขนาด 0×0 → สร้างใหม่เฉพาะตอนคิวเปลี่ยน (ก่อนแก้ล้ม 2/2 ตอนรันเดี่ยว, หลังแก้ผ่าน 8/8) (3) ช่องค้นหาโมเดลมี automation id/ชื่อแล้ว
  - แก้ในเทสต์: ชื่อเมนู Hub ("ของกลาง"), หา `mock-chat` ผ่านช่องค้นหา, ซูม workflow โดยวางเมาส์บนการ์ด, ลากเลือกใน terminal จากกรอบ terminal, นับแถว usage ที่อยู่ใต้ขอบจอ
  - **ยังค้าง:** บน core ที่ใช้ซ้ำหลายรอบ (session รออนุญาตค้างราว 90 ตัว) `Opening_an_agent_form…` (element หายก่อน Invoke) และ `The_session_list…` (คลิกขวาแล้วเมนูไม่ขึ้น) ล้มเป็นช่วง ๆ; รันคู่กันอีกครั้งผ่าน ยังไม่รู้ต้นเหตุ ต้องใช้ core ใหม่ทุกครั้งตาม README
  - (ประวัติ) รอบ 2026-12-13: รันเต็มชุด (ตั้ง test core + mock LLM ตาม README) ได้ **22 เทสต์ · ผ่าน 9 · ล้ม 10 · ข้าม 3** และรันซ้ำเฉพาะ 10 ตัวที่ล้มได้ **0/10** (อาการ: `not found: Composer`/`RailButton`, `NoClickablePointException`, "the Workspace must be in front for key presses" — ภาพหน้าจอที่ `%TEMP%\mimi-ui-shots\`)
  - เทียบรอบ 2026-12-12 (ก่อน `42d2e9c`): ผ่าน 17 · ล้ม 2 · ข้าม 3 และตัวที่ล้มรันแยกชุดผ่านหมด — รอบนี้พิสูจน์ไม่ได้ว่าเป็น regression จากรอบ UI (`42d2e9c`: breathing/page-enter animations, ChatListNav) หรือสภาพแวดล้อม (foreground ถูกแย่งระหว่างรันยาว 12 นาที) เพราะรันซ้ำแยกชุดก็ยังล้ม ต้องรันใหม่บนเดสก์ท็อปว่าง ๆ ก่อนตัดสิน
  - ข้าม 3 (เท่าเดิม): FirstRun (ต้อง `MIMI_UI_TEST_FIRST_RUN=1`), model picker + hub models (ต้อง `MIMI_UI_TEST_MODEL_DATA=1`); ไม่ตั้ง `MIMI_UI_TEST_CORE`/`MIMI_UI_TEST_TOKEN` = ข้ามหมด 22
  - รอบ `fix/windows-ui-round` (2026-12-14, core ทดสอบพอร์ต 8791 + `mock-llm.cjs` 9911, ถอด env `MIMI_CONFIG` ออก, seeded 305 โมเดล): **รันเดี่ยวผ่าน 2 ตัว** — extensions menu เดิม **1/1** และ Workspace model picker (groups + effort menu) **1/1** (`--filter` ทีละตัว, ภาพที่ `%TEMP%\opencode\mimi-ui-shots-uiround\`); **ชุดเต็มยังไม่ได้รันรอบนี้** และเทสต์ใหม่ 5 ตัวใน `UiRoundTests.cs` (terminal Ctrl+C/V, wide tools/slash, extensions-used, workflow drag/wheel, model picker ยาว+capability) **คอมไพล์ผ่านแต่ยังรันไม่จบ** — กลางรอบหน้าต่างหน้าสุดกลายเป็นเกมเต็มจอ (`BlackDesert64`) จึงหยุดงาน GUI ตามกติกาห้ามแย่ง focus (ดูบันทึกท้าย §4)
- [x] `npm test` → 1282 เทสต์: ผ่าน 1272 · ล้ม 1 · ข้าม 9 (รัน 2026-12-13/14 บน `fix/windows-ui-round`); ตัวที่ล้มคือ `telegram end to end` — รันเดี่ยวกลับ **8/8 ผ่าน** (2026-12-14, `node --test packages/core/src/test/channels.test.ts`) เป็น flake โหลดขนานเหมือนเดิม · ในชุดเดียวกัน `"/name" in a code session tells the model to run that skill, unless the skill is switched off` **ผ่าน** (หลักฐานฝั่ง core ของ `/skill` ใน code session — บนเซิร์ฟเวอร์ต้อง deploy core ใหม่ถึงจะมีผล)
- [x] `npm run typecheck` → ผ่าน (รันซ้ำ 2026-12-14)
- [x] `node --check packages/ui/app.js` → ผ่าน (รันซ้ำ 2026-12-14)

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
- [x] FlaUI ครบชุด — ผ่าน 2 รอบติด 2026-12-14 (รายละเอียดและข้อค้างใน §1)

### รอบ UI 2026-12-13 (`fix/windows-ui-round`) — ตรวจ 2026-12-14 กับ core ทดสอบ + mock LLM

> ตั้ง test core ที่ `%TEMP%\opencode\mimi-core-ui-round` (agent `test`, สกิล `alpha-note`/`beta-toolkit`, 305 โมเดลรวม vision/image/speech/transcription) เริ่มโดย**ถอด env `MIMI_CONFIG` ออก** + `MIMI_MODELS_OFFLINE=1` — ไม่แตะ config/ข้อมูลจริงของเจ้าของ, ไม่เรียก production · กลางรอบหน้าต่างหน้าสุดกลายเป็นเกมเต็มจอ (`BlackDesert64`, ตรวจพบ 2026-12-14) จึงหยุดงานที่ต้องใช้เมาส์/คีย์จริงทันทีตามกติกา — ข้อที่ต้องใช้ foreground จึง**ยังไม่ได้ตรวจจริง**ด้านล่าง (เทสต์เขียนไว้ใน `apps/windows/tests/Mimi.App.UiTests/UiRoundTests.cs` คอมไพล์ผ่าน รอเดสก์ท็อปว่าง)

- [ ] ลากไฟล์เข้า/ออกจากแอป — **ยังไม่ได้ตรวจด้วยเมาส์จริง** (ไม่มีเทสต์ Explorer drag เพิ่ม เพราะยังรันไม่ผ่านในรอบนี้) · ที่พิสูจน์แล้วคือ logic ฝั่ง Core: `FileDrop` unit test ใหม่ 3 ตัวผ่านในชุด 694/694 (2026-12-14) — ไม่ทับไฟล์เดิม, โฟลเดอร์ชื่อมีจุด `"v1.2"` ได้ชื่อ `"v1.2 (2)"` (แก้บั๊ก: เดิมตัดที่จุดได้ `"v1 (2).2"`), dotfile `.env` → `.env (2)`, junction ในโฟลเดอร์ที่ก๊อปไม่ถูกตามเข้าไป · ไฟล์ symlink ที่คัดลอกข้ามเครื่องยังไม่ได้ทดสอบ
- [ ] `Ctrl+C`/`Ctrl+V` ใน terminal ของ Workspace — **ยังไม่ได้ตรวจจริง** (เทสต์ `The_terminal_pastes_with_Ctrl_V_and_copies_a_selection_with_Ctrl_C` เขียนแล้ว: วางคำสั่งผ่าน clipboard แล้วเช็กไฟล์ที่ shell เขียน, เลือกข้อความแล้วก๊อปเช็ก clipboard — รอเดสก์ท็อปว่าง; โค้ด `terminal.html` อาศัย paste/copy event ของเบราว์เซอร์ผ่าน handler ของ xterm.js ซึ่งอ่านเจอในตัวไลบรารีแล้ว แต่ยังไม่เคยเห็นผลบนจอ)
- [x] เมนู extensions ใน Workspace (พื้นฐาน) — เทสต์เดิม `The_extensions_menu_lists_mcp_servers_and_skills_with_a_switch_each_that_is_remembered` **ผ่าน 1/1** รันเดี่ยวบน core ทดสอบ 2026-12-14 (ภาพ `mimi-ui-ws-extensions*.png` ใน `%TEMP%\opencode\mimi-ui-shots-uiround\`) · บรรทัด "ใช้แล้ว/ยังไม่ได้ใช้" และ badge จำนวนที่เพิ่มรอบนี้อยู่ในเทสต์ใหม่แต่**ยังไม่ได้รัน**
- [ ] panel แชตหน้ากว้าง + แท็บ tools — เปิดหน้ากว้าง 1440×920 และเปิดแชตได้จริง (ภาพ `mimi-ui-tools-failure-0.png`, 2026-12-14) แต่**ยังพิสูจน์แท็บ tools/slash ไม่ได้** (วาง `/` ด้วย Ctrl+V ไม่สำเร็จเพราะหน้าต่างไม่ขึ้นหน้าสุดหน้าตอนนั้น) · บั๊กที่อ่านโค้ดเจอและแก้แล้ว: คำสั่ง `/tools` ในหน้ากว้างเคยเปิดหน้าเต็มแทนแท็บใน panel ลอย — ตอนนี้ `OpenToolsPage` เปิด `OpenRail("tools")` เมื่อ wide ≥700 (ยังต้องรัน GUI ยืนยัน)
- [ ] ลากเมาส์/ล้อเมาส์ใน workflow editor — **ยังไม่ได้ตรวจจริง** (เทสต์ `The_workflow_canvas_drags_a_node_pans_on_empty_ground_and_zooms_on_the_wheel` เขียนแล้ว: ลาก node, wheel ซูมเช็กขนาดการ์ด, ลากพื้นว่าง pan)
- [ ] ตัวเลือกโมเดลใหม่ (เลื่อนรายการยาว + กรองตาม capability) — เปิด picker บน core 305 โมเดล**ผ่าน**โดยเทสต์เดิม (groups/effort, ภาพ `mimi-ui-model-picker.png`, 2026-12-14) และ logic กรองพิสูจน์แล้วใน unit test (`A_model_is_offered_only_where_the_core_accepts_it_for_that_capability`) · **ยังไม่ได้ตรวจจริง**: เลื่อนถึงแถวสุดท้าย `bulk-299` และการกรอง vision ในฟอร์ม agent (เทสต์ใหม่เขียนแล้ว รอเดสก์ท็อปว่าง)
- [x] `/skill` ใน code session (ฝั่ง core) — `npm test` เต็มชุดผ่านเทสต์ `"/name" in a code session tells the model to run that skill, unless the skill is switched off` (2026-12-13/14) · **ต้อง deploy core ใหม่ขึ้นเซิร์ฟเวอร์ถึงจะมีผลกับเครื่องจริง** — เป็นงานกดของเจ้าของ ห้าม deploy เอง
- แก้เพิ่มรอบนี้ (2026-12-14): warning CS0252 ใน `ChatView.Composer.cs` (build กลับไป 0 warning), `FileDrop` ชื่อโฟลเดอร์มีจุด + ไม่ตาม symlink ไฟล์ในโฟลเดอร์ที่ก๊อป (พร้อม test), `/tools` หน้ากว้างเปิดแท็บใน panel (`ChatView.Stage.cs`/`ChatView.Tools.cs`)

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
