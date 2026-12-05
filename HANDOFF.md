# Mimi handoff — 2026-11-03 (เครื่อง Windows → ทำต่อบน Mac; ล่าสุดรอบที่ 7 บน Mac)

> **หมายเหตุ 2026-11-11:** แอป Android native (Kotlin, `android/`) ถูกถอดออกแล้ว Android = Tauri + Rust ดู [`docs/android.md`](docs/android.md)
> ส่วนที่พูดถึง `android/` ด้านล่างเป็นประวัติ (โค้ดเดิมอยู่ที่ git tag `kotlin-android-final`)

## รอบที่ 24 (2026-12-06) — UI แอป Windows: เมนูคลิกขวา/fork/nest กลับมา, "2 ข้อความล่าสุด", คำทักทายของมิมิ · **ยังไม่ commit / push / deploy**

ตามคำขอเจ้าของ 4 ข้อจากภาพหน้า chat list:
- **คลิกขวา/fork/nest หาย** — สาเหตุ 2 ข้อ: (1) 2026-12-03 ใส่ `MenuFlyout` ร่วมใน `App.xaml` ให้ทุก `TextBlock`/`RichTextBlock`
  (`App.OnTextMenuOpening`) เมนูนั้นรับคลิกขวาก่อน → `ContextRequested` ของ bubble ไม่ถูกเรียกเมื่อคลิกบนตัวหนังสือ (เมนูข้อความที่มี
  "แยก session จากข้อความนี้" เลยเปิดไม่ได้) แก้: `MessageText.FillMenu` ตั้ง flyout ของตัวหนังสือในข้อความให้เป็นเมนูข้อความ
  (`ChatView.OnMessageTextLoaded` → `FillMessageMenu`) และ label ใน bubble (ชื่อ/เวลา/quote/tools) ตั้ง `ContextFlyout="{x:Null}"`
  (2) หน้าจอตัวละคร (solo) ซ่อน `ChatHeader` ซึ่งมีเมนู session (fork / อยู่ใต้ session…) กับเมนูแชต → เพิ่มปุ่ม ⋯ (`SoloMore`)
  ข้าง ⚙ เรียก `FillSessions` + `FillChat` ชุดเดียวกับ header
- **"2 ข้อความล่าสุด" เหลือข้อความเดียว** — `ChatViewModel.Render` นับข้อความ agent ที่มีแต่ tool (ไม่วาดอะไรเมื่อปิด "แสดง prompt")
  เป็น 1 ใน 2 → เพิ่ม `CountsAsNewest` + เทสต์
- **คำทักทาย** — `Greeting.For(hour, day)` คืน `Hello(Title, Line, Mood)` 12 ชุด (th/en) เลือกตามวัน; หัวมิมิแทนลูกแก้วที่
  `Assets/MimiHeads` (`MimiHeads.Pick`; ยังไม่มีรูป → ลูกแก้วเดิม) ดู README.txt ในโฟลเดอร์
- **ฟอร์ม agent ช้าจนแอปล้ม (เจ้าของเจอ 2026-12-06)** — ทำซ้ำได้: agent ที่มี 401 tool เปิดฟอร์มครั้งที่ 1 ≈1 วิ → ครั้งที่ 12 ≈11 วิ → timeout
  สาเหตุ `ManagePage.Agent.cs`: การ์ด tools สร้าง CheckBox ทุก tool, การ์ด permissions สร้าง ComboBox ทุก tool ที่เลือก, และทุกเฟรม
  `lookups.Changed` (เปิดฟอร์มส่ง `lookups.Refresh()` = 6 เฟรม) วาดใหม่หมด รวมการ์ดของฟอร์มที่ปิดแล้ว แก้: `ItemsRepeater` + `Controls/RowFactory.cs`
  (สร้างเฉพาะแถวที่เห็น), `KeepFresh` (วาดซ้ำครั้งเดียวต่อชุดเฟรม และเฉพาะเมื่อการ์ดอยู่บนจอ) ผล ≈110 ms คงที่ · เทสต์ใหม่
  `AgentFormSpeedTests.cs` (ต้องให้ agent `test` ของ core ทดสอบมี `tools:` หลายตัว)
- เทสต์: `Mimi.Core.Tests` 414/414 · build App x64 Debug ผ่าน · UI tests (FlaUI) ผ่านทั้งชุดเมื่อแยกรัน; `StatusSyncTests` "mood updated" ยังล้ม (เดิม),
  และ SignIn ล้มถ้าแป้นพิมพ์อยู่ภาษาไทยตอนเทสต์พิมพ์ token
- **ยังไม่ได้ลองด้วยมือ**: คลิกขวาบนข้อความจริงและปุ่ม ⋯ ในหน้าจอตัวละคร (build + unit test เท่านั้น); รูปหัวมิมิยังไม่มี
  จึงยังไม่เห็น `HeadPicture` ทำงานจริง; `ConnectView` ยังใช้ลูกแก้วอยู่

## รอบที่ 23 (2026-12-05) — สำรวจความปลอดภัยซ้ำ (AI agent) + แก้ MEDIUM/LOW ทั้งชุด · **ยังไม่ commit / push / deploy**

ตามคำขอเจ้าของ: "เช็คโครงการครบมั้ย มี bug มั้ย ลองสำรวจความปลอดภัย" — ผู้ช่วย (opencode/GLM) สำรวจโค้ดจริงทั้ง core
(`server`, `hooks`, `workflows/net-guard`, `chat/chat-export`, `calendar/push`, `packs`, `config`, `app/secrets`,
`providers/auth-store`, `gateway/accounts`), PC agent (`local-consent`, `browser-lending/relay`), extension
(`background.js`) และ web UI โดยเทียบกับ `docs/security-review.md` — สรุปเต็มอยู่ที่หัวข้อ **15** ของไฟล์นั้น
สิ่งที่เอกสารอ้างไว้ตรงกับโค้ดจริง (ตรวจแล้ว) ยกเว้นสองจุดที่แก้ในเอกสาร (X-Frame-Options/HSTS ที่เลิกเสิร์ฟหน้าเว็บไปแล้ว,
mode 600 บน Windows)

### สิ่งที่ทำ (ทุกข้อมี regression test)
- **DNS rebinding ใน SSRF guard (กลาง–สูง)** — `safeFetch` เดิมเช็ค DNS ทีเดียวแล้วให้ `fetch` resolve ใหม่เอง:
  ผู้คุม DNS ของชื่อสาธารณะผ่านเช็คด้วย IP ปลอดภัยแล้วต่อ `127.0.0.1`/metadata จริง ตอนนี้เมื่อไม่มี `fetchFn` ถูก inject
  คำขอรันบน http/https request ของ `net-guard.ts` เองพร้อม `lookup` ที่ pin ไปที่ address ที่ตรวจแล้วเท่านั้น
  (Host/SNI/certificate ยังยึดชื่อที่ผู้ใช้ระบุ, เช็คใหม่ทุก hop ของ redirect, signal เดิมใช้ได้, ไม่มี signal จะมี cap 300 วิ)
  `tools/media-tools.ts` ที่เคยวน redirect เองก็เข้ามาในกติกาเดียวกัน (`onTarget` บอก URL สุดท้ายสำหรับชื่อไฟล์)
  เพิ่ม seam `CoreOptions.connectorFetch` สำหรับ test ที่ต้องแทน fetch ของ connector (แทนการแปะ `globalThis.fetch`
  ที่จะโดน pin bypass แล้วยิงเน็ตจริง — `connector-phase2.test.ts` ถูกย้ายมาใช้ seam แล้ว)
- **shell hook template injection (กลาง–สูง)** — `{{summary}}`/`{{result}}`/`{{input}}` ฯลฯ (ค่าที่โมเดล/เว็บภายนอกปั้นได้)
  เคยถูกแทนลง command ก่อนรันผ่าน shell จริง ตอนนี้ `parseHookList` ปฏิเสธตั้งแต่อ่าน/บันทึก พร้อมบอกว่าให้อ่านจาก
  `MIMI_*` หรือ stdin แทน; command ใช้ได้เฉพาะ `{{event}}` `{{thread}}` `{{chatId}}` `{{sessionId}}` `{{traceId}}`
  (ค่าที่ server สร้างเอง — test เดิมที่ใช้ `{{thread}}` ยังผ่าน) · อัปเดต `docs/plugins.md` (ตัวอย่าง `{{input.path}}`
  เดิมไม่เคยถูกแทนจริงอยู่แล้ว เปลี่ยนเป็นสคริปต์อ่าน stdin)
- **extension: selector injection (กลาง)** — `borrowClick`/`borrowType` ตรวจ `^e\d+$` ก่อนแตะ querySelector
  (เหมือน schema ฝั่ง PC) ref ที่ปั้นไม่สามารถหลบ `data-mimi-secret` ได้อีก
- **ต่ำ** — `POST /mcp` และ `POST /app/<action>` เข้า `AuthLimiter` เดียวกับ `/api` (429/401 เมื่อโดนบล็อก) และ
  `MIMI_MCP_TOKEN` ต่ำกว่า 16 ตัวถูกปฏิเสธตั้งแต่ `loadConfig` · webhook `?secret=` เฉพาะ GET (POST/PUT ใช้ header) ·
  chat CSV ขยาย `'` หน้าเซลล์ที่ Excel ตีความเป็นสูตร (DDE) · dialog ยืนยันบนเครื่อง (PowerShell/osascript/zenity)
  ใช้ `sanitizedEnv()` + `dialogEnv()` แทน `...process.env` (ไม่รั่ว `MIMI_TOKEN`) · `/api/calendar/push` ตอบคำเดียว
  เหตุผลอยู่ใน log · `MIMI_PACK_CATALOG_URL`/pack-by-URL ผ่าน `assertPublicUrl` · relay ของ browser lending
  ใช้ `timingSafeEqual`
- **Windows: ไฟล์ลับได้ ACL เจ้าของเดียว** — mode 0600 ไม่มีผลบน Windows; เพิ่ม `restrictFileToOwner`
  (`icacls /inheritance:r /grant:r <user>:(F)` ตอนสร้างไฟล์ครั้งแรก ล้มเงียบ ๆ ไม่พังงาน) ทั้ง core
  (`app/file-perms.ts`: secrets.json, auth.json, chatgpt-plan, accounts.db) และ pc-agent (`file-perms.ts`: relay state)
  ไฟล์ใหม่ที่ spawn program ถูก guard test ของโปรเจกต์ (`exe-search.test.ts`) จับว่าต้อง import `@mimi/shared` — แก้แล้ว
- เอกสาร: `docs/security-review.md` หัวข้อ 15 ใหม่ + แก้ §3/§4 ที่ stale + §14 packs (ลายเซ็น Ed25519 มีแล้ว) ·
  `CHANGELOG.md` (Unreleased) · `.env.example` (MIMI_MCP_TOKEN ≥ 16)

### ผลตรวจ
- `npm.cmd run typecheck` → ผ่าน (ทุก phase)
- `npm.cmd test` → **1023/1023 ผ่าน** (~121 วิ; baseline 1015 + ใหม่ 8: pin ของ safeFetch, `resolvePublicUrl`,
  limiter ของ /mcp+app, gate ของ `MIMI_MCP_TOKEN`, hook placeholder, DDE ของ CSV, dialogEnv+file-perms 2, extension 2)
- `npm.cmd run lint` → **0 error / 45 warning** (เท่าเดิม)
- `dotnet test` → **407/407 ผ่าน** (รอบตรวจก่อนแก้ — โค้ดฝั่ง C# ไม่ถูกแตะรอบนี้; `{{summary}}` ใน C# test เป็น mcp input
  ซึ่งยังอนุญาต)
- ระวังสภาพแวดล้อม: ครั้งแรกรัน full suite ค้าง 20 นาทีเพราะ **Edge 38 process + node ตัวหนึ่งค้างจากรอบก่อน** ทำให้
  test ช้า ~10 เท่า — เก็บ zombie แล้วรันใหม่ผ่านปกติ (เป็น known issue ที่ HANDOFF รอบ 15 เคยจดไว้เรื่อง Edge ค้าง)

### ยังไม่ได้ทดสอบ (ตามจริง)
- pinned transport ยังไม่ได้ยิงเว็บจริงนอกเครื่อง (test ใช้ transport seam + createConnection จำลอง; พฤติกรรม
  `http.request(URL, { lookup })` กับ HTTPS จริง/SNI ควรเช็คอีกครั้งเมื่อมีเว็บจริง)
- icacls ตรวจแค่ "ไม่พังงาน" บนเครื่อง Windows นี้ ยังไม่ได้อ่าน ACL กลับมายืนยันว่า inherit ถูกตัดจริงทุกเคส
  (และยังไม่ได้ทดสอบบนโดเมน/บัญชีที่ `USERDOMAIN` แปลก ๆ)
- hook ที่ผู้ใช้เขียน `{{tool}}` ไว้แล้วใน `user/hooks.json` จะโดนปฏิเสธทั้งไฟล์ตอนโหลด (ไฟล์ broken, แจ้งในแชต)
  — การ migrate ของจริงในมือผู้ใช้ยังไม่ได้ลอง
- test ที่ยังใช้ `globalThis.fetch` แปะกับ route ที่ `allowLocal: true` (tool-pool, connector-security) ยังเหมือนเดิม
  ไม่โดน pin กระทบ แต่ควรย้ายมาใช้ seam เมื่อมีโอกาส

### ไฟล์ที่แตะ
- `packages/core/src/workflows/net-guard.ts` (pin + `resolvePublicUrl` + `PinnedTransport`/`onTarget`),
  `tools/media-tools.ts`, `core.ts` (connectorFetch), `hooks/hooks.ts`, `chat/chat-export.ts`, `calendar/push.ts`,
  `packs/{packs.ts,remote-catalog.ts}`, `config.ts`, `server/server.ts`, `app/{secrets.ts,file-perms.ts}` (ใหม่),
  `providers/{auth-store.ts,chatgpt-plan.ts}`, `gateway/accounts.ts`
- `packages/pc-agent/src/{local-consent.ts,file-perms.ts (ใหม่)}`, `browser-lending/relay.ts`
- `extension/background.js`
- test: `test/{connector-security,hooks,server,security,storage-policy,chat-server-แก้ตาม,connector-phase2,core-helpers}.ts`,
  `pc-agent/src/{file-perms.test.ts (ใหม่),browser-lending/{injected,relay}.test.ts}`
- เอกสาร: `docs/security-review.md`, `docs/plugins.md`, `CHANGELOG.md`, `HANDOFF.md`, `.env.example`

## รอบที่ 22 (2026-12-05) — ปิดช่องเมลใน workflow + cooldown ตาม Retry-After + ปุ่ม reassign C# · **ยังไม่ commit / push / deploy**

ทำตาม `C:\Users\noobc\.opencode\plan\mimi-round22-2026-12-05-deepseek.md` ทีละ Phase 1 → 5
ทุก fix มี regression test และผ่าน typecheck + `npm test` + `dotnet test` ใน phase ที่แตะ

### สิ่งที่ทำ
- **Phase 1 — workflow ห้ามเครื่องมือ always-ask รันเงียบ**
  - `workflows/runner.ts`: tool node และ mcp node ใช้ `isAlwaysAskTool(toolName)` คู่กับ `tool.alwaysAsk` เดิม;
    connector node ตรวจ `isAlwaysAskTool('<connector>_<operation>')` เพิ่มจาก `operation.confirmPhrase`
  - เทสต์: `gmail_send` แม้ `allow: true` + policy `allow` → โยนและไม่ execute; `sendgrid_send_email` → โยน;
    tool write ธรรมดาที่ยังติ๊ก allow ยังรัน (กัน regression)
- **Phase 2 — เมลใน workflow = รอคนยืนยัน (ใช้ approval / parked run เดิม)**
  - `isEmailSendTool()` → สร้างข้อความยืนยันจาก `summarize` + input จริง (ผู้รับ/cc/หัวเรื่อง/เนื้อความ/ไฟล์แนบ
    ตาม field ที่ tool ส่งมา ไม่ hardcode รายชื่อ field) แล้วถามผ่าน `deps.requestApproval`
  - top-level run ใช้ `RunSuspended` kind ใหม่ `email` + `parkedRuns`/`approvals.requestParked`
    → คำถามอยู่ในแชต มีปุ่ม และ run รอดข้ามรีสตาร์ต; core `park()` รู้จัก kind `email`
  - approved → execute จริงครั้งเดียวแล้วไปต่อ; rejected/timeout → node ล้มข้อความ “ไม่ได้ส่งอีเมล” และไม่มีเมลออก;
    run ที่ถามไม่ได้ (sub-workflow / node test) → fail closed เหมือน Phase 1; `deny` ในการตั้งค่าชนะคำถามเมล
    (ไม่ถาม ไม่ส่ง)
  - หลาย item = ยืนยันทีละฉบับ: resume ส่งเฉพาะ call ที่อนุมัติ แล้ว park ใหม่เพื่อถามฉบับถัดไป (ไม่ส่งซ้ำ)
  - ครอบ tool / mcp / connector; `browser_fill_secret` และเงิน (`confirmPhrase`) ยังโยนเหมือนเดิม
  - `suspended.kind = 'email'`; `packages/ui/feature-workflows.js` แสดงข้อความรอคำตอบในแชตเหมือน approval
- **Phase 3 — cooldown ตาม `Retry-After`**
  - สำรวจแล้ว: error ที่ถึง `failover.fail` คือ `part.error` ของ ai-sdk stream; `APICallError` พก
    `responseHeaders` (และมี `Headers`/`cause` ให้เดินต่อ) → เข้าถึง header ได้จริง จึงทำ
  - เพิ่ม `retryAfterOf()` อ่าน `retry-after` (วินาทีหรือ HTTP date), `retryAfterMs`/`retryAfter`, เดิน `cause`
    4 ชั้น, cap 24 ชม.; `fail(error, retryAfterMs?)` ใช้ค่านั้นแทน cooldown คงที่ และ agent-loop ส่งค่าจาก caught
  - ไม่มี header → ใช้ `fallback.cooldownSeconds` เดิม; ไม่ hardcode เวลารายผู้ให้บริการ
- **Phase 4 — แอป C#: ปุ่ม “มอบหมายใหม่”**
  - `Hub/Catalog.cs`: action reassign ส่ง `("assignee", input["assignee"])` และ Ask key เป็น `assignee`
    (เดิมส่ง `owner` ทำให้ core ตอบ “Choose a new assignee”)
  - `team.reassign` = “มอบหมายใหม่” / “Reassign”; เปลี่ยน key `team.new_owner` → `team.new_assignee`
    (“ผู้รับงานใหม่” / “New assignee”) และลบ key เก่าที่ไม่ใช้แล้ว
  - ตรวจ Hub → ทีม ส่วนอื่นแล้วตรง core: columns tokens/evidence, status map ครบ, `When:` ของ pause/resume อ้างสถานะถูก
- **Phase 5 — lint**
  - ลบ `const now` ที่ไม่ใช้ใน `mesh/board.ts`, `socketUrl` ใน `cli/remote.ts`, type `ServerMessage` ใน `remote-cli.test.ts`

### ผลตรวจ
- `npm.cmd run typecheck` → ผ่าน (Phase 1, 2, 3, 5 และรอบสุดท้าย)
- `npm.cmd test` → Phase 1 **1012/1012**, Phase 2 **1014/1014**, Phase 3 **1015/1015**, Phase 5 **1015/1015**
- `dotnet test apps/windows/tests/Mimi.Core.Tests` → **407/407** (Phase 1, 2, 3, 4, 5)
- `dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64` → **0 error / 0 warning**
- `npm.cmd run lint` → **0 error / 45 warning** (จาก 48)
- หมายเหตุ: `npm test` รอบ Phase 3 ครั้งแรกค้างที่ real-browser test หลัง agent server รีสตาร์ต (>2 ชม.)
  — kill process ที่ค้างแล้วรันใหม่ผ่าน **1015/1015**; ไม่ใช่ failure ของเทสต์ที่เพิ่ม

### ยังไม่ได้ทดสอบ (ตามจริง)
- **ไม่ได้เปิดแอปจริง / กดปุ่ม reassign จริง / รัน FlaUI** ตามกติกา — ตรวจด้วย unit test (`CatalogTests`)
- ยังไม่ได้ทดสอบ workflow เมลกับ Gmail / SendGrid จริง หรือข้ามรีสตาร์ตของ core จริง (เทสต์ระดับ runner +
  parked run JSON และ `parkingDeps`)
- `Retry-After` ทดสอบด้วย error จำลอง (header/Headers/cause/HTTP-date/cap); ยังไม่ได้ยิงผู้ให้บริการจริงที่ส่ง header
- ยังเปิดอยู่ตามแผน: custom tool ที่ส่งเมลแต่ชื่อไม่ตรง pattern (รอ flag ประกาศเอง), shell ที่อาจส่งเมล,
  chat node ใน workflow ตามเวลาที่เจอ permission gate แล้ว fail-closed (รอจน timeout = ปฏิเสธ)
- UI run summary ของ `kind: 'email'` แก้ข้อความแล้วแต่ยังไม่ได้เปิดดูด้วยตา

### ไฟล์ที่แตะ
- Phase 1–2: `packages/core/src/workflows/runner.ts`, `packages/core/src/core.ts`,
  `packages/shared/src/workflows.ts`, `packages/core/src/test/{workflows.test.ts,parked-runs.test.ts}`,
  `packages/ui/feature-workflows.js`
- Phase 3: `packages/core/src/providers/failover.ts`, `packages/core/src/loop/agent-loop.ts`,
  `packages/core/src/test/failover.test.ts`
- Phase 4: `apps/windows/src/Mimi.Core/Hub/Catalog.cs`, `apps/windows/src/Mimi.Core/Strings/{th,en}.json`,
  `apps/windows/tests/Mimi.Core.Tests/CatalogTests.cs`
- Phase 5: `packages/core/src/mesh/board.ts`, `packages/core/src/cli/remote.ts`,
  `packages/core/src/test/remote-cli.test.ts`
- เอกสาร: `CHANGELOG.md`, `HANDOFF.md`

## รอบที่ 21 (2026-12-05) — bugfix ตามแผนตรวจ 2026-12-01 (Phase 1–4) · **ยังไม่ commit / push / deploy**

ทำตาม `C:\Users\noobc\.opencode\plan\mimi-bugfix-2026-12-05-deepseek.md` ทีละ Phase 1 → 4
ทุก fix มี regression test และผ่าน typecheck + `npm test` + `dotnet test` ของทุก phase

### สิ่งที่ทำ
- **Phase 1 — failover/โมเดลที่ใช้จริง**
  - `agent-loop.ts`: `usage.startRun` ใช้ `activeRef` และ `usage.logCall` ใช้ `activeInfo` (อัปเดตตามการสลับ),
    ความสามารถรับรูป/PDF (`wantsImages`/`wantsPdf`) อ่านจาก `activeInfo` หลัง `failover.start()` แล้ว
  - `failover.ts`: ถ้าโมเดลหลักพักอยู่และไม่มีตัวสำรองว่าง จะโยน `E-RATE: no backup model is available …`
    แทนการลองตัวที่พักเงียบ ๆ (เลือกทางนี้เพราะไม่ทำให้ event/สตรีมเพี้ยน)
  - `cli/chat.ts` + `cli/format.ts`: `npm run chat` แสดงบรรทัด `[model from → to: code reason]` (ทั้ง run หลักและ sub-agent)
- **Phase 2 — `--json` ของ workflow**
  - `cli/remote.ts`: โหมดปกติพิมพ์สรุปสั้น (ชื่อ workflow, agent, ok/failed, ผลบรรทัดเดียว ≤300 ตัวอักษร)
    โหมด `--json` ยังพิมพ์ `WorkflowResult` ดิบ · ตัวจัดรูปอยู่ใน `cli/format.ts` และเทสต์ทั้งสองโหมด
- **Phase 3 — กระดานทีม**
  - `team_tasks.create` เริ่มที่ `todo`; `runDelegate` เปลี่ยนเป็น `running` เมื่อผู้รับเริ่มทำจริง
  - `object_to_owner` ตั้ง board เป็น `awaiting_user` และ `agent_messages.status = 'objected'`
    (migration ใหม่ `031-team-objection.sql` เพราะ SQLite แก้ CHECK เดิมไม่ได้) → ไม่ค้าง `running` อีก
  - `board.object()` รับ **task id** อย่างเดียว (ไม่เดาจาก message id ที่บังเอิญซ้ำ) และ router หา node จาก message ก่อน
  - `team-action resume` ปลุก assignee ใหม่ผ่าน `MeshRouter.resumeTask()` ซึ่งใช้ path เดียวกับ `send_to`
    โดยอ่านงานต้นทางจาก `agent_messages` เดิม (ไม่เพิ่มคอลัมน์ source) · token ที่ใช้ไปก่อนพักถูก pre-charge
    เข้า trace budget แต่จำนวนรอบ/เวลาเดิมยังไม่ถูกคืน
  - reassign เปลี่ยน `assignee` (คนทำ) ไม่แตะ `owner` และอัปเดต `agent_messages.to_agent` ให้ resume ไปคนใหม่
  - `boardUpdate` บันทึก token ของ run (`input + output`) ลง `team_tasks.tokens` เมื่อจบ/ล้ม/หมดเวลา
  - `TeamBoard.reconcile()` เรียกตอน `createCore`: งาน `running` → `paused` พร้อม note ว่ารีสตาร์ต,
    `agent_messages` ที่ค้าง `running` → `failed`; งาน `awaiting_user` คงเดิม
- **Phase 4 — UI กระดานทีมใน `packages/ui`**
  - เพิ่มเมนู/หน้า **ทีม** (`#view-team`) แสดงต้นไม้งาน พร้อมสถานะ เจ้าของ → ผู้ทำ ผล หลักฐาน token/budget
    และปุ่มพัก/ส่งต่อ/ยกเลิก/มอบหมายใหม่
  - event `team-objection` ขึ้นการ์ดในแชตทันที (เหตุผล + หลักฐาน + ส่งต่อ/พักไว้แก้/ยกเลิก)
  - event `model-switch` แสดงในแชต/บรรทัด sub-agent
  - กติกาการแสดงผลแยกเป็น `packages/ui/team-view.js` (ไม่ผูก DOM) + เทสต์ `packages/ui/src/team-view.test.ts`
  - **ยังไม่แตะ UI ฝั่งแอป C#** ตามแผน (ยกไปรอบหน้า)

### ผลตรวจ
- `npm.cmd run typecheck` → ผ่านทุก phase
- `npm.cmd test` → **1011/1011 ผ่าน** (baseline 999 + เทสต์ใหม่; มี browser test flaky 1 ครั้งแล้วผ่านเมื่อรันซ้ำ)
- `dotnet test apps/windows/tests/Mimi.Core.Tests` → **407/407 ผ่าน**
- ไม่มี commit/push/deploy (โฟลเดอร์นี้ไม่ใช่ git repo)

### ยังไม่ได้ทดสอบ (ตามจริง)
- **ไม่ได้เปิดแอปจริง / ใช้เมาส์-คีย์บอร์ด / รัน FlaUI** ตามกติกาเจ้าของ — UI web ใหม่ยังไม่ได้เปิดดูด้วยตา
  (ตรวจด้วย unit test ของ `team-view.js` + `node --check` เท่านั้น)
- ยังไม่ได้ทดสอบ resume/reassign/objection ผ่าน UI จริงหรือข้ามรีสตาร์ตกับงาน agent จริง (เทสต์อยู่ระดับ core/DB/socket)
- ยังไม่ได้ลองกับผู้ให้บริการโมเดลจริง: การสลับ + โมเดลสำรองที่ความสามารถรูป/PDF ต่างกัน, cooldown จริง
- งานนอกขอบเขตรอบนี้ยังเปิดอยู่: กติกาเมลกับ workflow ตามเวลา/shell/custom tool ชื่ออื่น (รอเจ้าของตัดสิน),
  cooldown จากเวลารีเซ็ตจริงของผู้ให้บริการ, และ UI กระดานทีมฝั่งแอป C#

### ไฟล์ที่แตะ
- Phase 1: `packages/core/src/{loop/agent-loop.ts,providers/failover.ts,cli/chat.ts,cli/format.ts,cli/remote-client.ts}`,
  `packages/core/src/test/{failover.test.ts,cli-format.test.ts}`
- Phase 2: `packages/core/src/cli/remote.ts`, `packages/core/src/test/remote-cli.test.ts`
- Phase 3: `packages/core/src/db/{db.ts,031-team-objection.sql}`, `packages/core/src/mesh/{board.ts,router.ts,budget.ts}`,
  `packages/core/src/{core.ts,server/server.ts}`, `packages/shared/src/protocol.ts`,
  `packages/core/src/test/{mesh.test.ts,team-board.test.ts,chat-server.test.ts,db.test.ts,chat-media.test.ts}`
- Phase 4: `packages/ui/{index.html,app.js,team-view.js}`, `packages/ui/src/team-view.test.ts`
- เอกสาร: `CHANGELOG.md`, `HANDOFF.md`

## รอบที่ 20 (2026-12-05) — 4.2 แชตว่าง + 4.5 คำแปล + 5.2 เตรียม FlaUI + Phase 3B scaffold · **ยังไม่ commit / push / deploy**

เจ้าของเลือก layout แชตว่าง: **ลูกแก้วใหญ่กลางจอ + การ์ด 2×2 ใต้** · ยังไม่ให้รัน FlaUI/เปิดแอปบนเครื่อง
(เตรียมโค้ด/ขั้นตอนก่อน) · Phase 3B ยังไม่มี Entra ID/ใบรับรอง (ทำ scaffold + เอกสารก่อน)

### สิ่งที่ทำ
- **4.2 แชตว่าง** — `Views/ChatListView.xaml`: เพิ่ม `OrnamentView Kind="Orb"` 116 px กลางพื้นที่ว่าง
  เหนือหัวข้อ "เริ่มจากงาน…" + คำแนะนำสั้น ๆ (`chatlist.choose_a_job_or_type`, th/en) แล้วตามด้วยการ์ดงาน 2×2 เดิม ·
  ย้าย `xmlns:controls` ขึ้น root (เดิมประกาศเฉพาะ element หัว)
- **4.5 คำแปลอังกฤษ** — ไล่คีย์ `chat.*` / `common.*` / `settings.*` (หน้าแชต/ตั้งค่า/การ์ดขออนุญาต) และสแกนว่า
  `en.json` ไม่มีตัวอักษรไทยค้าง · แก้ 2 ประโยคให้เป็นธรรมชาติ (`chat.all_messages_and_sessions_of_this`,
  `chat.some_of_these_already_show_in`) · ไม่ได้เปลี่ยนคำศัพท์เฉพาะ (MCP, RAG, token, …)
- **5.2 เตรียม FlaUI** — `tests/Mimi.App.UiTests/ChatActionTests.cs` (partial ของชุดเดิม) เพิ่มเทสต์รีแอ็กชัน
  ไป-กลับผ่าน core (ถูกใจ → เมนูเป็นเลิกถูกใจ → เอาออก) โดยหาเมนูจากท้ายชื่อ (กันอีโมจิ) — **ยังไม่ได้รัน**
  เนื่องจากเจ้าของยังไม่ให้ใช้เมาส์/คีย์บอร์ด · ส่งต่อ/ค้นหา session เก่า/การ์ดขออนุญาต เป็นขั้นมือใน
  `docs/native/windows-qa-checklist.md` (พร้อมขั้น Visual QA 4.1 ทั้ง 9 หน้า)
- **Phase 3B scaffold (ยังไม่ลงทะเบียน/เซ็นจริง)** — `apps/windows/package/Package.appxmanifest.template`
  (sparse package + `uap10:AllowExternalContent`), `apps/windows/package/README.md` (Entra ID + WNS + ใบรับรอง +
  ทดสอบ end-to-end), `scripts/windows-sparse-package.mjs` (สร้าง `AppxManifest.xml`, `--pack` ใช้ MakeAppx `/nv`
  + SignTool) · ทดลองกับ Windows SDK 10.0.26100: MakeAppx แพ็กผ่านเมื่อใช้ `/nv` (ยังไม่เซ็น/ติดตั้งจริง)

### ผลตรวจ
- `dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64` → **0 error, 0 warning**
- `dotnet build apps/windows/tests/Mimi.App.UiTests/Mimi.App.UiTests.csproj` → **0 error, 0 warning**
- `dotnet test apps/windows/tests/Mimi.Core.Tests` → **407/407 ผ่าน**
- `npm run typecheck` → ผ่าน · `npm test` → **999/999 ผ่าน**
- `node --check scripts/windows-sparse-package.mjs` ผ่าน · MakeAppx pack แม่แบบ sparse ผ่าน (ไม่เซ็น)

### ยังไม่ได้ทดสอบ (ตามจริง)
- **4.1 Visual QA ยังไม่ได้เปิดแอปดู** (ทั้ง 9 หน้า/ธีมมืด-สว่าง/DPI/RTL) · **4.2 ยังไม่ได้เห็นผลจริงบนจอ**
- **5.2 ยังไม่ได้รัน** `ChatActionTests` (FlaUI) และยังไม่มีเทสต์อัตโนมัติของส่งต่อ/ค้นหาเก่า/การ์ดขออนุญาต
- **Phase 3B ยังไม่ได้**: ลงทะเบียน Entra ID, ขอ/เชื่อถือใบรับรอง, ติดตั้ง sparse package, เปิด WNS จริง,
  ทดสอบปิดแอป → push → toast → คลิกเปิดแชต · build script ปกติยังไม่ใส่ identity
- ยังไม่ได้ build ตัวติดตั้ง/arm64/Windows 10 1809+ ตาม Phase 5.4 และยังไม่ได้รัน checklist มือ Phase 5.1

### ไฟล์ที่แตะ
`apps/windows/src/Mimi.App/Views/ChatListView.xaml`, `Strings/en.json`, `Strings/th.json`,
`apps/windows/tests/Mimi.App.UiTests/ChatActionTests.cs`, `docs/native/windows-qa-checklist.md`,
`docs/native/README.md`, `apps/windows/package/{Package.appxmanifest.template,README.md}`,
`scripts/windows-sparse-package.mjs`

## รอบที่ 19 (2026-12-05) — Phase 4.3 (ฟอร์มไฟล์นำเข้า) + 4.4 (snippet ไทย) + Phase 5.3 (NU1904) · **ยังไม่ commit / push / deploy**

ทำเฉพาะงานที่ตรวจด้วยโค้ดได้ · **Phase 4.1/4.2 (Visual QA / แชตว่าง) ยังไม่ทำ** เพราะต้องเปิดแอปจริงดูด้วยตา
และ 4.2 ต้องให้เจ้าของเลือก layout ก่อน · 4.5 (ตรวจคำแปลอังกฤษทั้งชุด) ยังไม่ได้ไล่อ่านครบ

### สิ่งที่ทำ
- **4.3 ฟอร์ม "แปะ JSON" → FileOpenPicker** — `Hub/Entities.cs` เพิ่ม `EntityAction.PickInto` (ค่าเริ่มต้น `source`)
  และ `Views/ManagePage.cs` ใช้ช่องนั้น · OpenAPI (ตรวจ/นำเข้า): เอา `source` Multiline ออกจากฟอร์ม เหลือ key/label/replace
  แล้วเปิด FileOpenPicker `.json` อ่านเนื้อหาเอง · Workflow import n8n/Make/Zapier: เอา `json` Multiline ออก
  เหลือ source/agent/save แล้วเลือกไฟล์ `.json` เข้า `json` · ลบ key ที่ไม่ใช้ (`manage.export_file_json`,
  `manage.openapi_3_x_content_json`) · core ยังรับเฉพาะเนื้อหา JSON (ไม่รองรับ URL สำหรับสองงานนี้) จึงไม่มีช่อง URL
- **4.4 Search snippet ตัดกลางพยางค์ไทย** — แยกเป็น `packages/core/src/server/snippet.ts` ใช้ `Intl.Segmenter`
  (grapheme เสมอ + ขอบคำไทยเมื่ออยู่ในระยะ 16 ตัวอักษร) ขอบ snippet จึงไม่ขึ้นต้นด้วยสระ/วรรณยุกต์ที่ขาดพยัญชนะ
  (`…ั`) และไม่ตัดกลางอีโมจิ · `chat-api.ts` ใช้ตัวใหม่ · เทสต์ใหม่ `snippet.test.ts` 3 ตัว (มีเคสที่เดิมตัดที่ `ั` พอดี)
- **5.3 NU1904** — `tests/Mimi.App.UiTests/Mimi.App.UiTests.csproj` pin `System.Drawing.Common` **9.0.0**
  ทับ 5.0.2 ที่ FlaUI ดึงมาทางอ้อม · restore + build UiTests ผ่าน 0 warning (NU1904 หาย)

### ผลตรวจ
- `dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64` → **0 error, 0 warning**
- `dotnet build apps/windows/tests/Mimi.App.UiTests/Mimi.App.UiTests.csproj` → **0 error, 0 warning** (NU1904 หาย)
- `dotnet test apps/windows/tests/Mimi.Core.Tests` → **407/407 ผ่าน** (เดิม 405 + ใหม่ 2: `ImportPickerTests`)
- `npm run typecheck` → ผ่าน
- `npm test` → **999/999 ผ่าน** (ใหม่ 3: `snippet.test.ts`)

### ยังไม่ได้ทดสอบ (ตามจริง)
- **4.1 Visual QA ยังไม่ได้เริ่ม**: ยังไม่ได้เปิดแอปดูทีละหน้า (แชต/ตัวละคร 2D/VRM, dialog + ธีมมืด, กลุ่ม, workflow,
  Workspace, แกลเลอรี, RTL/DPI/ลากหน้าต่าง) · **4.2 แชตว่าง** ยังไม่เสนอ layout ให้เจ้าของเลือก · 4.5 ยังไม่ได้ไล่คำแปลครบ
- ยังไม่ได้กดปุ่มนำเข้า OpenAPI / n8n/Make/Zapier ด้วยเมาส์จริงกับไฟล์จริง (unit test ตรวจเฉพาะ action/frame)
- ยังไม่ได้รัน UI test (FlaUI) · ยังไม่ได้ทดสอบ snippet ในหน้าค้นหาจริงของแอป/เว็บ
- ยังไม่ได้รัน `dotnet test` ของ UiTests (ต้องมี core + token ตาม README และขออนุญาตเจ้าของก่อนรันเมาส์จริง)

### ไฟล์ที่แตะ
`apps/windows/src/Mimi.Core/Hub/{Catalog.cs,Entities.cs}`, `Strings/{th,en}.json`,
`apps/windows/src/Mimi.App/Views/ManagePage.cs`, `tests/Mimi.Core.Tests/ImportPickerTests.cs`,
`apps/windows/tests/Mimi.App.UiTests/Mimi.App.UiTests.csproj`,
`packages/core/src/server/{snippet.ts,chat-api.ts}`, `packages/core/src/test/snippet.test.ts`

## รอบที่ 18 (2026-12-05) — Phase 2: หน้าจัดการ lifecycle hooks (`user/hooks.json`) · **ยังไม่ commit / push / deploy**

ทำตามแผนข้อ 7 รอบ 2 · core เพิ่ม frame `hooks-list` / `hooks-save` และแอป C# มีแท็บ Hub → Hook
แก้ไฟล์ JSON ด้วยฟอร์มจริง (ไม่ต้องเปิดไฟล์เอง)

### สิ่งที่ทำ
- **core** — `packages/core/src/hooks/hooks.ts`: แยก `parseHookList` / `readHooksFile` / `writeHooksFile`
  (ตรวจ schema strict + matcher regex + ช่องบังคับของแต่ละชนิดก่อนเขียน; เขียน `{"hooks":[…]}` แบบอ่านง่าย),
  `HookEngine.view()` (รายการดีล่าสุด + `broken` เมื่อไฟล์เสีย) และ `save()` (เขียนแล้วโหลดใหม่ทันที) ·
  `core.ts` expose `hooks` ใน `Core` · `server.ts` เพิ่ม `hooks-list` (R `hooks`) และ `hooks-save`
  (ตรวจแล้ว broadcast `hooks {saved}`; hook ผิด → `error.requestType=hooks-save` ไฟล์เดิมไม่เปลี่ยน) ·
  `packages/shared/src/protocol.ts` เพิ่ม `HookDefinitionView`, ClientMessage และ ServerMessage
- **แอป C#** — `Hub/Catalog.cs` เพิ่ม entity `Hooks` (Single) เป็น `FieldKind.Rows`: การ์ดต่อ hook
  (เพิ่ม/ลบ), ช่อง name / event (Choice 4 จังหวะ) / matcher / type (shell/http/mcp) / enabled / timeout,
  ช่องของแต่ละชนิดด้วย `ShowWhen` (shell: command; http: url/method/headers/body; mcp: tool/input) ·
  `SaveHooks()` ตัดช่องว่างและช่องของชนิดอื่นออกก่อนส่ง (core strict) · แท็บ Hub ใหม่ "Hook" ต่อจาก Skill ·
  `Requests`/`ReplyNote` แสดงเหตุผลเมื่อไฟล์เสีย
- i18n th/en ครบ (23 key ใหม่) · `docs/native/api-contract.md` B.6 อัปเดต frame แพ็ก (url/sha256/update) + hooks

### ผลตรวจ
- `dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64` → **0 error, 0 warning**
- `dotnet test apps/windows/tests/Mimi.Core.Tests` → **405/405 ผ่าน** (เดิม 403 + ใหม่ 2: `HooksCatalogTests`)
- `npm run typecheck` → ผ่าน
- `npm test` → **996/996 ผ่าน** (ใหม่ 1: `server.test.ts` "hooks: the management screen reads, saves, refuses a wrong hook and reports a broken file")

### ยังไม่ได้ทดสอบ (ตามจริง)
- **ยังไม่ได้เปิดแอปจริงกดเพิ่ม/ลบ hook ในฟอร์ม** และยังไม่ได้ยืนยันว่า `user/hooks.json` ที่แอปเขียน
  ถูก core อ่านแล้วทำงานจริง (เทสต์ฝั่ง core ตรวจ frame/ไฟล์; ฝั่ง C# ตรวจ frame ที่สร้าง)
- ยังไม่ได้สร้าง hook shell ที่เขียน log แล้วคุยกับ agent จน hook ทำงาน / แก้ผ่านฟอร์ม / ลบ ตามตรวจรับ
- ยังไม่ได้ลอง hook ชนิด http/mcp จาก UI · ยังไม่ได้รัน UI test (FlaUI)

### ไฟล์ที่แตะ
`packages/core/src/hooks/hooks.ts`, `core.ts`, `server/server.ts`, `test/server.test.ts`,
`packages/shared/src/protocol.ts`, `apps/windows/src/Mimi.Core/Hub/Catalog.cs`,
`Strings/{th,en}.json`, `tests/Mimi.Core.Tests/HooksCatalogTests.cs`, `docs/native/api-contract.md`

## รอบที่ 17 (2026-12-05) — Phase 1.1 (slash autocomplete) + 1.2 (แพ็กจากไฟล์/ลิงก์) · **ยังไม่ commit / push / deploy**

เริ่มตาม `C:\Users\noobc\.opencode\plan\mimi-windows-handoff-deepseek.md` ข้อ 7 รอบ 1 · ชั้น A ของ Phase 3
(G-PUSH-2 ฝั่ง gateway) ตรวจแล้วว่า **ทำเสร็จก่อนรอบนี้แล้ว**: `packages/core/src/gateway/gateway.ts` มี
`GET/POST /push/relay`, `notify/native-push.ts` ส่ง WNS raw push, และ `test/push-wns-relay.test.ts` ครอบ relay +
WNS ครบ (ผ่านใน `npm test`) — รอบนี้จึงไม่แก้โค้ดฝั่ง gateway

### สิ่งที่ทำ
- **1.1 `/ชื่อสกิล` ในช่องพิมพ์** — `Mimi.Core/Chat/Mentions.cs` เพิ่ม `SlashTyping` (เฉพาะต้นข้อความ,
  `^/([a-z0-9-]*)$` เหมือน `app.js` renderMention), `SlashOptions`, `SlashApply` ·
  `Protocol/Models.cs` `AgentView` รับ `skills` จาก frame `agents` (โดเมนเดียวกับ `use_skill` ไม่ต้องเพิ่ม frame) ·
  `ChatViewModel` เพิ่ม `HasSkillCommands` + `SlashOptions(text,caret)` รวมสกิลของ agent ในแชต (ไม่ซ้ำ) ·
  `Views/ChatView.Composer.cs` ใช้ popup เดิม: `/` ต้นข้อความแสดงรายการ, Tab/Enter/คลิกเติม `"/ชื่อ "`,
  Esc ปิด, hint ใต้ช่องพิมพ์บอกเมื่อมีสกิล (`chat.type_slash_skill_name_to_run_the`)
- **1.2 แพ็กจากไฟล์/ลิงก์** — `Hub/Entities.cs` `EntityAction.PickFile` ใหม่ · `Views/ManagePage.cs` เปิด
  FileOpenPicker อ่าน `.json` ใส่ `input["source"]` ก่อนสร้าง frame · `Hub/Catalog.cs` entity แพ็ก:
  ปุ่มติดตั้ง/ตรวจไฟล์เดิมเปลี่ยนจาก `FieldKind.Multiline` (แปะ JSON) เป็น file picker, เพิ่ม
  **ติดตั้งจากลิงก์ (https)** / **ตรวจลิงก์ก่อนติดตั้ง** (`pack-install` / `pack-preview` พร้อม `url` + `sha256`
  ไม่บังคับ), และ **อัปเดตจากลิงก์** (`pack-update-preview` — core รับ `url`+`sha256` อยู่แล้ว) ·
  ลบ key ที่ไม่ใช้แล้ว (`manage.pack_file_content_json`, `manage.newer_pack_file_content_json`) และเพิ่ม key ใหม่ th/en ครบ
- เทสต์ใหม่: `PackLinkTests` (3 ตัว — ไฟล์/ลิงก์/sha256/ไม่มีช่องแปะ JSON), `ViewModelTests` slash (1 ตัว),
  `ElectronParityTests` slash regex (1 ตัว) · พิมพ์ `/` ต้นข้อความยังกันอีเมล/ข้อความกลางประโยค

### ผลตรวจ
- `dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64` → **0 error, 0 warning**
- `dotnet test apps/windows/tests/Mimi.Core.Tests` → **403/403 ผ่าน** (เดิม 398 + ใหม่ 5)
- `npm run typecheck` → ผ่าน
- `npm test` → **995/995 ผ่าน** (รวม `push-wns-relay.test.ts` ของชั้น A)

### ยังไม่ได้ทดสอบ (ตามจริง)
- **ยังไม่ได้เปิดแอปจริงพิมพ์ `/`** ด้วยเมาส์/คีย์บอร์ด และยังไม่ได้ยืนยันว่า skill ถูกเรียกจริงในแชต
- **ยังไม่ได้ติดตั้งแพ็กจาก file picker หรือลิงก์ https จริงกับ core** (unit test ตรวจเฉพาะ frame/action;
  การดาวน์โหลด https ใช้เทสต์เดิม `fetchPackText` กับ fake fetch) — ยังไม่ได้ลอง sha256 ผิดกับ core จริง
- ยังไม่ได้รัน UI test (FlaUI) ของสองฟีเจอร์นี้ · ยังไม่ได้ build ตัวติดตั้ง/ทดสอบบนเครื่องจริง
- ข้อจำกัดที่รู้: ตัวพิมพ์ใหญ่ใน `/SU` ไม่ขึ้นรายการ (เหมือนเว็บที่ regex เป็น a-z เท่านั้น) — พิมพ์เล็กเพื่อดูรายการ

### ไฟล์ที่แตะ
`apps/windows/src/Mimi.Core/Chat/Mentions.cs`, `Protocol/Models.cs`, `ViewModels/ChatViewModel.cs`,
`Hub/Catalog.cs`, `Hub/Entities.cs`, `Strings/{th,en}.json`, `apps/windows/src/Mimi.App/Views/ChatView.Composer.cs`,
`Views/ManagePage.cs`, `tests/Mimi.Core.Tests/{PackLinkTests,ViewModelTests,ElectronParityTests}.cs`,
`apps/windows/README.md`, `docs/native/feature-inventory.md`, `CHANGELOG.md`

## รอบที่ 16 (2026-12-03) — เริ่มข้อ 3 (Teams), 5 (browser extension), 8 (linter ใน CI) · **ยังไม่ commit / push / deploy**

เจ้าของตัดสินในรอบนี้: **(3)** ทำ groundwork ของ Teams ก่อน ยังไม่ตัดสิน hosted/billing · **(5)** ทำขั้น 1–4 ของ
`docs/browser-lending.md` เลย · **(8)** อนุญาตโหลดแพ็กเกจสำหรับ linter

### สถานะ/ตรวจสอบ
- `npm run typecheck` ผ่าน · `npm run lint` ผ่าน (0 error, 46 warning ของ unused binding เดิม — ตั้งให้เป็น warning
  เพื่อไม่บล็อก CI; ค่อยเก็บทีหลัง) · `npm test` **984/984** · `Mimi.Core.Tests` **369/369**
- **เมนูคลิกขวาของแอป C# (2026-12-03/04 ต่อ)**: check แล้วพบ WebView2 ของเทอร์มินัล/VRM ปิด `AreDefaultContextMenusEnabled`
  (ไม่มีเมนูเลย) — เปลี่ยนเป็นเปิด + กรองคำสั่งใน `Controls/WebContextMenu.cs` ตาม `Mimi.Core/Desktop/TextContextMenu.cs`
  (ตัด/คัดลอก/วาง/เลือกทั้งหมด; เบราว์เซอร์เพิ่ม ย้อน/ถัดไป/โหลดใหม่/ลิงก์; ที่เหลือกดแล้วไม่โชว์) · เจ้าของยืนยันว่า control ของ WinUI
  ก็ไม่โชว์เมนูเช่นกัน จึงใส่ `MenuFlyout` ร่วมใน `App.xaml`/`App.xaml.cs` ให้ทุก TextBox/RichEditBox/PasswordBox/TextBlock/
  RichTextBlock (สร้างรายการตอนเปิดตาม target, รหัสผ่านไม่ให้คัดลอก/ตัด) + คีย์ `common.{copy,cut,paste,select_all}` th/en ·
  เมนูข้อความเพิ่ม "คัดลอกข้อความที่เลือก" (`Controls/MessageText.cs`, `Views/ChatView.xaml.cs`, คีย์ `chat.copy_selection`) ·
  **ลิมิตไฟล์**: `chat-send` เคย `slice(0,20)` แบบเงียบ → เปลี่ยนเป็น `MAX_CHAT_ATTACHMENTS=100` ใน `chat/attachments.ts` และ error
  ชัดเจนเมื่อเกิน (`server/chat-api.ts`), อัปเดต `docs/native/api-contract.md` + เทสต์ใหม่ใน `chat-server.test.ts` ·
  `Mimi.Core.Tests` **398/398** · build App x64 0 error 0 warning
- **QoL 10 ข้อ (2026-12-04)**: (1) toggle `mimi.suggestReplies` กันข้อความแนะนำใส่ช่องพิมพ์ · (2) toggle `mimi.ctrlEnterQueue`
  + ปุ่ม ⌃↵ ในช่องพิมพ์สลับ Enter/Ctrl+Enter · (3)(4) `session-update` frame ใหม่ + migration `030-session-organization.sql`
  (`pinned`, `archived`, `is_chapter`, `parent_id`) ให้ rename/unread/pin/archive/chapter/nest/**fork** (`core.forkSession` คัดลอกข้อความ)
  · (5) เมนูข้อความเพิ่ม quote/attach selection · (6) chapter แสดงเป็น 📖 ในเมนู session · (7) `AppConfig.KeepAwake` +
  `Win32.SetThreadExecutionState` · (8) รายการแชตแบ่ง section ตาม workingFolder ของ agent (header เฉพาะเมื่อมี >1 section) ·
  (9) Workspace มี pane "Changes" (`git status --porcelain`, copy / ส่งเข้าแชต) · (10) การ์ด connector ในตั้งค่า ·
  `Mimi.Core.Tests` **398/398** · typecheck ผ่าน · build App x64 0 error 0 warning · node เต็ม **994/995**
  (เทสต์จริง Firefox ล้มเพราะ local-network guard ในเครื่องนี้ ไม่เกี่ยวกับการเปลี่ยนแปลง; migration v14 → 30 แก้แล้วโดยให้เทสต์
  drop คอลัมน์ใหม่ของ session ด้วย)
- **ข้อจำกัดที่เหลือของ QoL ทำต่อแล้ว (2026-12-04)**: fork ตอนนี้ `attachments.clone()` ไฟล์ของข้อความด้วย (เทสต์ใน `chat-server.test.ts`
  ตรวจ id ใหม่) · chapter มีรายการกดข้ามใน status panel (`Views/ChatView.Stage.cs`) · Workspace → Changes มีปุ่ม "ดู diff"
  (`git diff --stat` + `git diff`, จำกัด 30k ตัวอักษร) · หัวแชตมีปุ่ม 🔌 แสดง connector ที่มี/เชื่อมต่อแล้ว ·
  `Mimi.Core.Tests` **398/398** · build x64 0 error 0 warning · **ยังไม่ได้ลองกดด้วยเมาส์จริง**
- โฟลเดอร์ยังไม่ใช่ git repo → ยังไม่ commit/push และยังไม่ build ตัวติดตั้ง/ deploy เหมือนรอบ 15
- **ยังไม่ได้ลองกับเบราว์เซอร์จริง** (Chrome/Edge/Firefox), ยังไม่ได้รัน native host จากแพ็กที่ติดตั้ง,
  ยังไม่ได้กด Lend ใน popup จริง

### สิ่งที่ทำ
**Teams (ข้อ 3 — groundwork เท่านั้น)**
- `ChannelKind` มี `teams` · migration `029-channel-teams.sql` (สร้างตาราง `channel_links` ใหม่เพราะ SQLite แก้ CHECK ไม่ได้,
  user_version 28→29 — อัปเดต expectation ใน `db.test.ts`, `chat-media.test.ts`) · `bridge.create/receive/claim`
  รับ teams · `views()` โชว์ `TEAMS_PENDING` · `server.ts` send ปฏิเสธ teams ชัดเจน · Hub ของ C# มีปุ่ม "เชื่อม Teams"
  พร้อมคำแปล th/en · เทสต์ pairing ตามตัวใน `channels.test.ts`
- **ยังไม่มี transport** — ต้องตัดสิน hosted/billing (บอทต้องมี HTTPS สาธารณะ) ก่อนเชื่อมจริง; ตามกติกาเดิม
  คำขออนุญาตต้องตอบในแอป ไม่ใช่จากแชตภายนอก

**Browser extension (ข้อ 5 — ตามสเปก 4 ขั้น)**
- `extension/`: MV3 โค้ดร่วม 3 manifest (Chrome/Edge ใช้ `key` เดียวกัน → id คงที่, Firefox ใช้ id ของตัวเอง),
  `background.js`, `content.js` (ref/label แบบเดิม + mark `data-mimi-secret`), popup แจ้งสถานะ/ปุ่มหยุดยืม, README
- `packages/pc-agent/src/browser-lending/`: `framing.ts` (native messaging 32-bit), `relay.ts` (localhost + token,
  ต้อง auth แล้วกด Lend ก่อนส่งคำสั่ง), `native-host.ts`, `install.ts` (registry HKCU 3 เบราว์เซอร์ + `.cmd` wrapper
  ที่รันด้วย `node` หรือ `ELECTRON_RUN_AS_NODE` ในแอปที่ติดตั้ง), `tools.ts` (`browser_borrow_*` 8 ตัว)
- กติกา: `alwaysAsk` ทุกตัว (ทั้ง spec และ `isAlwaysAskTool` ใน shared), `untrustedInput`, **ไม่** `allowWithShell`,
  ไม่ถูกบังคับใส่ browser profile ของ agent (`executor.ts`) · เทสต์: framing/relay/tools/manifest/snapshot ด้วย DOM จำลอง
- `scripts/{build-win,build-mac,build-win-native}.mjs` คัด extension ไป `browser-extension/` · `docs/browser-lending.md`,
  `docs/plugins.md`, `CHANGELOG.md` อัปเดตแล้ว
- **ต่อจากรอบนี้ (2026-12-03 ต่อ):** แอป C# (`App.StartPcAgent` → `EnsureBrowserLendingHost`) และ Electron
  (`remote.cjs startPcAgent`) เรียก `install.ts` เองครั้งแรกที่ connect PC แล้ว — กันซ้ำด้วยไฟล์ `.cmd`,
  ล้มเหลวแล้วลองใหม่ได้, มี toast/notification · เพิ่ม `BrowserLending.cs` + เทสต์ C# · `browser_borrow_press`
  สำหรับ Enter เรียก `form.requestSubmit()` ถ้าหน้าไม่ได้จัดการคีย์ (เทสต์ 2 ตัว) · `Mimi.Core.Tests` 370/370,
  App x64 build 0/0
- **ทำต่อ (2026-12-03 อีกช่วง):** เจ้าของตัดสินใช้ **geckodriver** และอนุญาตติดตั้ง Firefox — ติดตั้ง Firefox จริง
  + geckodriver 0.37.1 (ตรวจ SHA-256) แล้ว · เพิ่ม `browser/geckodriver.ts`, `browser/firefox-session.ts`
  (`FirefoxSession` ใช้ method ชุดเดียวกับ `BrowserSession`, เลือกด้วย `MIMI_BROWSER_ENGINE=firefox`),
  `scripts/fetch-geckodriver.mjs` + คัด binary ใน `build-win`/`build-win-native`, ส่ง path/engine ให้ PC agent
  จาก C# และ Electron, `AgentBrowser` เปิด Firefox ได้ · เทสต์ fake WebDriver 6 ตัว + **เทสต์จริงกับ Firefox**
  (open/snapshot/type/click/tabs/screenshot/check) ผ่าน · `npm test` 993/993, `Mimi.Core.Tests` 370/370
- **ยังไม่ทำ:** ทดสอบ extension จริง 3 เบราว์เซอร์, ขึ้น store, full-page/JPEG screenshot ของ Firefox (CDP-only—
  ตอนนี้ได้ PNG viewport) · บางเว็บที่ใช้ custom key handler อาจยังต้องให้ผู้ใช้กด Enter เองในหน้าต่างจริง

**Linter (ข้อ 8)**
- โหลด `eslint@^9` + `typescript-eslint@^8` เป็น devDependency (lockfile อัปเดต; version 0.9.1→0.10.0 ด้วย) ·
  `eslint.config.js`, `npm run lint` / `lint:fix` · step ใหม่ใน `.github/workflows/test.yml` หลัง typecheck
- รัน `node scripts/third-party-notices.mjs` แล้วตาม `CONTRIBUTING.md` (devDependency ถูกข้ามโดยสคริปต์)

## รอบที่ 15 (2026-12-01 ค่ำ) — v0.10.0 ขึ้น GitHub แล้ว · **ยังไม่ได้ปล่อย release และยังไม่ได้ deploy**

อ่านหัวข้อนี้ก่อน · คำว่า "ยังไม่ commit / push" ในรอบที่ 13–14 เป็นสถานะก่อนรอบนี้

### สถานะ
- `main` = `b46dc38` (v0.10.0) ตามด้วย commit เอกสารส่งต่อ · ของเดิม v0.9.1 อยู่ที่ branch `backup/main-2026-12-01-v0.9.1`
  (`2777179`)
- ตรวจก่อน push: `npm run typecheck` ผ่าน · `npm test` 960/961 (ข้อที่ไม่ผ่าน: "real browsers" เกิน 60 วิ, รันแยกด้วยเวลา
  180 วิ ผ่าน 6/6 และใช้ราว 55 วิ) · `Mimi.Core.Tests` 355/355 · build แอป x64 `-p:Version=0.10.0` 0 error 0 warning
- **ไม่ได้ push tag `v*`** (จะเรียก `release.yml` เผยแพร่ release ทันที) · **Railway ยังไม่ได้ deploy** · ไม่ได้ build ตัวติดตั้ง
- โฟลเดอร์โปรเจกต์ยังไม่ใช่ git repo · วิธี push: clone ใหม่ แล้ว `git --git-dir=<clone>/.git --work-tree=<โฟลเดอร์โปรเจกต์>
  add -A -- .` โดยตัดไฟล์ภายในและไฟล์สถานะของเครื่องออก ตรวจ `git diff --cached` ก่อน commit

### งานที่เหลือ

**ก่อนปล่อยให้ผู้ใช้**
- [ ] ดูผล CI ของ `b46dc38` (รอบก่อน ๆ บน GitHub ล้ม รวมถึง 0.9.1)
- [ ] build ตัวติดตั้ง Windows แล้วตรวจว่า `Assets/Fonts/Kanit.ttc`, `OFL.txt` และไฟล์ license ติดไปครบ ·
  **ห้ามแจก `dist/` ที่ build ไว้ก่อน 0.10.0**
- [ ] ลองแอปกับข้อมูลจริง: ฐานข้อมูลจะเป็น schema 27 ให้สำรองก่อน
- [ ] ตัดสินใจ push tag `v0.10.0` (ผู้ใช้จะได้รับอัปเดต) และ deploy Railway (deploy ด้วยมือ)

**ตั้งค่าบน GitHub**
- [ ] branch protection ของ `main`: ตั้งสถานะ `CLA` เป็น required (ไม่ตั้งก็ไม่กันอะไร) แล้วลองเปิด PR จากบัญชีอื่น
- [ ] เปิด private vulnerability reporting (`SECURITY.md` ชี้ไปทางนี้)

**หน้าตาใหม่ของแอป Windows**
- [ ] ยังไม่ได้ดูด้วยตา: workflow, Workspace, แกลเลอรี, กล่องโต้ตอบ, แชตที่มีตัวละคร/พื้นหลัง, แชตกลุ่ม, ธีมมืดหลังใส่
  Kanit, RTL, DPI อื่น, ลาก/ขยายหน้าต่างจากแถบบนใหม่
- [ ] ยังไม่ได้รัน UI test หลังเปลี่ยนหน้าตา (`tests/Mimi.App.UiTests` ใช้เมาส์/คีย์บอร์ดจริง ต้องถามเจ้าของก่อน)
- [ ] ทางเลือกที่ยังไม่ทำ: เมนูล่างแถวเดียว (ต้องย้ายบางรายการไปเมนู), ลูกแก้วกับคำแนะนำในแชตว่าง
- เว็บ UI ยังเป็นหน้าตาเดิม และไม่มีหน้า runtime, แถบคิวแชต, ตั้งค่าโฟลเดอร์เพิ่ม/shell

**รายการ 14 ข้อ**
- ยังไม่เริ่ม: 2 (มือถือ; iOS ต้องใช้ Mac, push/store ต้องใช้บัญชี), 3 (Teams; ต้องตัดสิน hosted/billing),
  13 (ต้องมีเครื่อง Sunshine), 14 (เครื่องนี้ไม่มี Docker/Nix) · 9 รอไฟล์ export ตัวอย่างของ Grok Bot
- ทำบางส่วน: 5 (ยังไม่มี browser extension), 8 (ยังไม่มี linter ใน CI, UI E2E ฯลฯ · `PRIVACY.md` ยังเป็นร่าง)

**ยังไม่เคยลองกับของจริง:** Telegram / Slack, skill จาก MCP server, CLI runtime, ติดตั้งแล้วล็อกอิน Claude,
Ollama / LM Studio, PC จริงที่มีกล่องขออนุญาต, macOS / Linux, Docker

**งานดูแล**
- [ ] `browser-profiles.test.ts` "real browsers" ใช้เวลาชิดหรือเกิน 60 วิ
- [ ] เทสต์ทิ้งโฟลเดอร์ temp ค้าง (`mimi-root-*`, `mimi-hooks-*`, `mimi-rules-*`, `mimi-browser-*`) และอาจทิ้ง Edge ค้าง
- [ ] โปรเจกต์ UI test มี `NU1904` (`System.Drawing.Common` 5.0.2, ช่องโหว่ critical, ดึงมาทางอ้อม)

## รอบที่ 14 (2026-12-01) — ต่อรายการ 14 ข้อ: ทำ 10, 4, 5 (ส่วนโปรไฟล์), 12, 8 (บางส่วน) · **ยังไม่ commit / push / deploy**

- **ข้อ 10**: `skills/skill-history.ts` (zip ต่อรุ่นใน `skills/.history/`, สูงสุด 20) · `skills/mcp-skills.ts` (SEP-2640: `skills/list`,
  `resources/read`; อนุมัติผูก digest + ตัวตนของ server; ไม่ดาวน์โหลดก่อนใช้) · กฎ untrusted/shell บังคับใน `core.ts`
  (`ownSkillTools`) และ `agent-loop.ts` นับ `use_skill` ในกฎ shell ของ CLI runtime · `skill-try`
  - สเปกอ่านจากหน้า overview + SEP (ไฟล์ `specification/beta/skills.mdx` เปิดไม่ได้ HTTP 503) · **ยังไม่ได้ลองกับ MCP server จริง**
- **ข้อ 4**: `packs/{versions,remote-catalog}.ts` · `PackInstaller.update` (ของที่ผู้ใช้แก้ไม่ถูกทับ · อัปเดตจากแหล่งเดิมเท่านั้น ·
  preview + digest) · `docs/packs.md`
- **ข้อ 5**: `browser_profile:` ใน agent.md เป็น id สุ่ม · `BrowserProfileExecutor` · PC hello `browserProfiles` ·
  **การตัดสินใจของผู้ช่วย (เจ้าของยังไม่ได้ยืนยัน):** agent ใหม่ได้โปรไฟล์ของตัวเอง agent เดิมใช้ร่วม (ตามหลักเดียวกับโฟลเดอร์) ·
  เทสต์ใช้ Edge จริง (แยกคุกกี้ + อยู่หลังเปิดใหม่) · **ยังไม่ได้ทำ: extension ตาม `docs/browser-lending.md`** · Electron built-in
  browser กับหลายโปรไฟล์ยังไม่ได้ลองจริง · แอป C# ไม่ได้ลบโปรไฟล์ตอนออกจากระบบ (เหมือนเดิม)
- **ข้อ 12**: `channels/{bridge,slack-socket}.ts` · migration `027` (schema 27) · Telegram ใช้ลูปเดียวกับ workflow trigger
  (บอทเดียวกัน = workflow ก็ได้ข้อความด้วย) · **ยังไม่ได้ลองกับ Telegram / Slack จริง** · รับเฉพาะข้อความตัวอักษร
- **ข้อ 8 (บางส่วน)**: `SECURITY.md` (ใช้ GitHub private vulnerability reporting — **เจ้าของต้องเปิดใน repo settings**) ·
  `PRIVACY.md` ฉบับร่าง · **ยังไม่ได้ทำ:** linter ใน CI (ต้องดาวน์โหลดแพ็กเกจ ต้องขออนุญาต), UI E2E, benchmark, Storybook,
  status page, analytics แบบ opt-in, หน้า marketing
- **ข้อ 7 (แอป C#, ทำใน session แยก)**: `Mimi.Core/Strings/{th,en}.json` · RTL ตาม `"@direction"` · ธีมจากไฟล์ JSON
  (`apps/windows/themes/ocean.json` เป็นตัวอย่าง) · วิธีเพิ่มข้อความอยู่ใน `apps/windows/I18N.md` · **ยังไม่ได้เปิดแอปจริง**
  (เสี่ยงสุด: `Mimi.App/Controls/Tr.cs` ใส่ข้อความใน XAML ถ้าพลาดแอปอาจพังตอนเปิด) · คำแปลอังกฤษใหม่ยังไม่มีคนตรวจ ·
  ตรวจซ้ำจาก session หลัก: `Mimi.Core.Tests` 308/308 · build แอป x64 0 error 0 warning
- พบระหว่างข้อ 7 (ยังไม่แก้): โปรเจกต์ UI test มี `NU1904` — `System.Drawing.Common` 5.0.2 (ดึงมาทางอ้อม) มีช่องโหว่ระดับ critical
- **ยังไม่เริ่ม**: 2 (iOS ต้องใช้ Mac; push/store ต้องใช้บัญชี), 3 (ต้องตัดสินรูปแบบ hosted/billing ก่อน), 13 (ต้องมีเครื่อง
  Sunshine), 14 (เครื่องนี้ไม่มี Docker/Nix) · 9 รอไฟล์ export ตัวอย่างของ Grok Bot
- หน้าจอ C# ใหม่ทั้งหมด compile + unit test เท่านั้น **ยังไม่ได้เปิดดูในแอปจริง** · เว็บ UI ไม่มีหน้าของฟีเจอร์ใหม่
  (ข้อยกเว้น: session ข้อ 7 รายงานภายหลังว่าเปิดแอปจริงและรัน UI test ผ่าน 5/5 · ดูภาพหน้าจอเฉพาะบางหน้า)
- **ตรวจรวมหลังทุก session (เย็น 2026-12-01):** `WebLinks.Safe` (ตัวตรวจลิงก์จากเซิร์ฟเวอร์ ใช้ใน `SetupWizard` และ
  `ManagePage`) · แก้เทสต์ไม่เสถียรใน `workspace-policy.test.ts` (ทำซ้ำได้ก่อนแก้) · typecheck ผ่าน · `npm test` 960/961
  (รอบแรก 953/956 มี Node หน่วยความจำหมด 1 ครั้ง) · `Mimi.Core.Tests` 333/333 · build แอป x64 0 error 0 warning ·
  ไม่ได้รัน UI test และไม่ได้เปิดแอปซ้ำหลังแก้
- **ยังไม่แก้:** `browser-profiles.test.ts` "real browsers" ใช้ราว 63–77 วิ บนเครื่องนี้ตอนนี้ เกินเวลา 60 วิ เมื่อรันทั้งชุด
  (รันเฉพาะไฟล์ผ่าน 6/6) · เทสต์ทิ้งโฟลเดอร์ temp ค้าง (`mimi-root-*`, `mimi-hooks-*`, `mimi-rules-*`, `mimi-browser-*`)
  และอาจทิ้ง Edge ค้างเมื่อเทสต์เบราว์เซอร์หมดเวลา
- **หน้าตาใหม่ของแอป C# (ค่ำ 2026-12-01):** ตามภาพอ้างอิงแอปแชต AI ที่เจ้าของส่ง (รอบแรกตามแนวหน้าเมนู visual novel
  เจ้าของว่า "ใกล้แล้ว" แต่สีกับปุ่มยังไม่ทันสมัย) · ชุดสีใหม่ + สีของปุ่ม/ช่องกรอก (`ControlTheme`), แสงฟุ้งและลูกแก้วจากโค้ด
  (`Ornament`), แถบชื่อหน้าต่างโปร่ง, คำทักทายตามเวลา, การ์ดงาน 2×2, เมนูล่างลอย · `Mimi.Core.Tests` 353/353 · build x64 0/0 ·
  ดูในแอปจริงกับเซิร์ฟเวอร์จำลอง: เชื่อมต่อ, หน้าแรก, แชต, ผู้ช่วย, ตั้งค่า, ตัวช่วยตั้งค่า, ธีมสว่าง/มืด/พีช ·
  **ยังไม่ได้ดู:** workflow, Workspace, แกลเลอรี, กล่องโต้ตอบ, แชตที่มีตัวละคร/พื้นหลัง, RTL, ลากย้าย/ขยายหน้าต่างจากแถบใหม่,
  DPI อื่น · ไม่ได้รัน UI test · เจ้าของยังไม่ได้ตอบว่าชอบหรือไม่
  - ต่อมาเจ้าของอนุญาตให้ดาวน์โหลด **Kanit** (google/fonts, OFL 1.1) · อยู่ที่ `Assets/Fonts/Kanit.ttc` (สี่น้ำหนักรวมด้วย
    `scripts/font-collection.mjs` ตารางข้อมูลตรงต้นฉบับ) · **ห้ามเปลี่ยนกลับเป็นไฟล์แยก**: ทดลองแล้ว WinUI ใช้แค่ไฟล์ที่ระบุและ
    ปลอมตัวหนา · `Mimi.Core.Tests` 355/355 · ยังไม่ได้ build ตัวติดตั้ง (จึงยังไม่ได้ยืนยันว่าฟอนต์ติดไปในแพ็ก) ·
    หน้า Workspace กับกล่องโต้ตอบยังไม่ได้ดูว่าขึ้น Kanit
  - เจ้าของสั่ง: **หน้าแชตใช้ฟอนต์ระบบ** (`ChatView.xaml` ตั้ง `XamlAutoFontFamily` ที่ตัวหน้า แถวข้อความ และช่องพิมพ์) ·
    ปุ่มในกล่องข้อความ เมนู และกล่องโต้ตอบยังเป็น Kanit · ดูในแอปจริงแล้วเฉพาะแชตตัวต่อตัว · `Mimi.Core.Tests` 355/355

## รอบที่ 13 (2026-11-30 → 12-01) — รายการช่องว่าง 14 ข้อ (เป้าฝั่งแอป C#): ทำ 1, 6, 11

ผลตรวจล่าสุด (หลังแก้การเรียกโปรแกรมบน Windows): `npm run typecheck` ผ่าน · `npm test` 922/922 · `Mimi.Core.Tests` 224/224 ·
`dotnet build` (App x64) 0 error 0 warning · **ยังไม่ได้ commit / push / deploy**

- **ข้อ 1 (ACP + adapter registry + managed CLI + ตรวจจับ + picker)**: ใหม่ `providers/runtimes/`
  (`adapters.ts` 7 CLI + pin เวอร์ชันจาก npm วันที่ 2026-11-30 · `locate.ts` ลำดับ `MIMI_*_PATH` → ที่ Mimi ติดตั้ง → PATH,
  อ่าน `.cmd` shim แล้วรันโดยไม่ผ่าน shell · `managed.ts` ติดตั้งแบบ staging แล้วสลับ · `acp-client.ts`/`acp-model.ts`
  = CLI เป็น `LanguageModelV4` · `tool-bridge.ts` + `mcp-stdio-proxy.mjs` เปิดเครื่องมือของ Mimi ให้ CLI บน loopback
  โทเคนต่อ turn) · สิทธิ์ของเครื่องมือ CLI อยู่ `loop/runtime-permissions.ts` · "per-agent runtime" = runtime เป็น provider
  จึงเลือกในช่องโมเดลเดิม ไม่เพิ่ม schema ของ agent.md
- **ข้อ 11**: `local-models.ts` (Ollama + LM Studio) · แอป C#: รายการในหน้าผู้ให้บริการ + การ์ดใน SetupWizard
- **ข้อ 6 ส่วนคิว**: migration `025-turn-queue.sql` + `chat/turn-queue.ts` · แอป C#: `Chat/TurnQueueBoard.cs` + แถบคิว
- **บั๊กเดิมที่แก้**: watchdog 120 วิ ตัด turn ของ Claude plan ระหว่างรอผู้ใช้อนุญาต/เครื่องมือรันนาน
- **ยังไม่ได้ตรวจ**: CLI ตัวจริงทุกตัว (เครื่องนี้ไม่มี และไม่ได้ดาวน์โหลด) · ติดตั้งผ่าน npm จริง (เทสต์ใช้ npm ปลอม) ·
  Ollama/LM Studio ตัวจริง · หน้าจอ C# ใหม่ยังไม่ได้เปิดดูหรือรัน UI test (compile + unit test เท่านั้น) ·
  `claude-agent-acp` ไม่มีเอกสารระบุ args (สมมติว่าไม่มี) · เว็บ UI ไม่มีหน้า runtime และแถบคิว
- **ข้อ 6 ที่เหลือ ทำแล้ว (2026-12-01) ตามคำตอบ 3 ข้อของเจ้าของ**: (1) agent ใหม่แยกอัตโนมัติ + agent เดิมย้ายแบบ
  opt-in ผ่านหน้าพรีวิว (2) PC agent บังคับแบบ narrow-only (3) shell เป็น policy ต่อ agent และห้ามเรียกว่า sandbox
  - core: `workspaces/agent-workspaces.ts` (กฎ + `ConfinedExecutor` ชั้นนอกสุด) · `migration.ts` · `file-transfers.ts`
    (migration `026`) · workflow เรียก tool ตรง จึงมีชั้นของตัวเองใน `core.ts` (`fencedTool`, `scoped`) ·
    `permissions/gate.ts` เพิ่ม `everyTime`
  - PC: `pc-agent/src/tools/isolation.ts` (allowlist เครื่องมือ: **เครื่องมือใหม่ถูกปิดจนกว่าจะเพิ่มในลิสต์**) + `share.ts`
  - แอป C#: `ManagePage.Workspace.cs` + `Hub/WorkspaceText.cs`
  - โฟลเดอร์อยู่ `<allowed[0]>/mimi-workspaces/` ไม่ใช่ `~/Mimi/Agents` เพราะ userDir มี `agents/` อยู่แล้ว และ Windows
    ไม่แยกตัวพิมพ์
  - **เจ้าของตัดสินใจแล้ว (2026-12-01)**: ห้าม fallback เงียบไปโฟลเดอร์รวม — agent ใหม่แยกเสมอ แล้วเติม Shared (อ่านอย่างเดียว)
    หรือโฟลเดอร์โปรเจกต์ตามงาน · โฟลเดอร์รวมใช้เมื่อผู้ใช้เลือกเองหรือผู้สร้างประกาศไว้เท่านั้น (`newAgentIsPrivate` ที่เดาจาก
    เครื่องมือถูกลบแล้ว) · เหตุผล: เครื่องมือส่วนใหญ่ไม่ error ในโฟลเดอร์ว่าง จึงต้องบอกขอบเขตเมื่อไม่พบ (`reachNote`)
  - อ่านอย่างเดียวบังคับด้วย `READ_ONLY_CAPABLE_TOOLS` ใน `isolation.ts` (fail-closed: เครื่องมือนอกลิสต์เห็นเฉพาะโฟลเดอร์ที่เขียนได้)
  - **เจ้าของตัดสินใจเรื่อง preset แล้ว**: `coder` / `pc-helper` ไม่ใช้โฟลเดอร์รวมและไม่ fallback ไป `ALLOWED_DIRS[0]` · `coder` ต้องเลือก
    repo ตอนสร้าง · `pc-helper` ต้องเลือกโฟลเดอร์ที่จะจัดการ · `secretary` / `researcher` เริ่มด้วยโฟลเดอร์ว่างได้ → ทำเป็น
    `requiresFolder` + `workingFolder` (agent.md: `requires_folder`, `working_folder`) · บังคับที่ `saveAgentView` (ครอบ pack ด้วย)
    และ `agent_save` ของ Overseer · `presetOf` จับแอปรุ่นเก่าจาก system prompt ที่ตรงกัน (แก้ prompt ก่อนสร้างจะจับไม่ได้) ·
    เขียนเข้า `.git` ไม่ได้ (`gitWriteRefusal`) · C#: `Hub/PresetAgents.cs` · เว็บ: ช่องโฟลเดอร์ในตัวช่วยและหน้าแก้ agent
  - **เจ้าของสั่งเปิด git อ่านอย่างเดียว (2026-12-01)** ให้ agent ที่แยกโฟลเดอร์และมีโฟลเดอร์ทำงาน: `tools/git-confined.ts`
    (ชี้ `--git-dir` ตรง ๆ · รัน git ด้วย path เต็ม · ปิดการตั้งค่าที่รันโปรแกรมได้ · ปฏิเสธ repo ที่ include ไฟล์ที่ agent เขียนได้) ·
    เทสต์ `confined-git.test.ts` มี control ว่า git ปกติรันโปรแกรมที่ฝังไว้จริง และลองถอดตัวกันทีละตัวแล้วเทสต์ล้มครบ 8 แบบ ·
    **เพิ่มตัวกันใหม่ต้องเพิ่มเทสต์แบบเดียวกัน** · commit และรันเทสต์ยังต้องเปิด shell
  - **ข้อบกพร่องเดิมเรื่องการเรียกโปรแกรมบน Windows แก้แล้ว** (โปรแกรมที่เรียกด้วยชื่อถูกหยิบจากโฟลเดอร์ทำงานได้) ·
    `shared/src/exe-search.ts` ตั้ง `NoDefaultCurrentDirectoryInExePath` ตอน import · **ไฟล์ใหม่ที่ใช้ `node:child_process`
    ต้อง import `@mimi/shared`** (มีเทสต์ `pc-agent/src/exe-search.test.ts` ตรวจ) · คำสั่งที่ผู้ใช้หรือ agent เขียนส่ง env ผ่าน
    `userCommandEnv()` จึงทำงานเหมือนเดิม · C# และ `desktop/workspace.cjs` ใช้ path เต็ม (`Desktop/Programs.cs`)
- **ยังไม่เริ่ม**: ข้อ 2, 3, 4, 5, 7, 8, 9, 10, 12, 13, 14 · ข้อ 9 ต้องมีตัวอย่างไฟล์ export ของ Grok Bot ·
  ข้อ 8: เจ้าของเลือกแล้ว (2026-12-01) **AGPL-3.0-only + CLA + commercial license** — ทำแล้ว: `LICENSE` · `LICENSING.md` · `CLA.md` 1.0 ·
  `CONTRIBUTING.md` · `licenses/` (Node.js) · `THIRD-PARTY-NOTICES.md` (`node scripts/third-party-notices.mjs`) ·
  `server/source-info.ts` (`/health` → `license`, `source` · `MIMI_SOURCE_URL`) · bot CLA `.github/scripts/cla.mjs`
  (ยังไม่เคยรันบน GitHub จริง) · SECURITY / PRIVACY ยังไม่เริ่ม
- **ส่วนประกอบ Claude แบบรายเดือนไม่อยู่ใน dependency แล้ว** (`ai-sdk-provider-claude-code` + Claude Agent SDK เป็น proprietary):
  ติดตั้งตามคำขอผ่าน `ManagedRuntimes` (`claude-plan` ใน `adapters.ts` · `providers/claude-component.ts`) · ปุ่มเดียว =
  `runtime-install {id:'claude-plan', connect:true}` · เทสต์ `claude-component.test.ts` มีตัวกันไม่ให้แพ็กเกจกลับเข้า lockfile ·
  ตัว build Windows ใส่ npm ไปกับ `node.exe`

## รอบที่ 12 (2026-11-29) — งาน 8 ข้อของเจ้าของ: parity ข้อ 1–6 + ตรวจ tools + บั๊กตั้งค่าแอป Windows

ทำบนเครื่อง Windows x64 · ผลตรวจ: `npm run typecheck` ผ่าน · ชุดเทสต์ node เต็ม (`npm test` จาก root) **818/818**
(เพิ่ม 21 ตัว) · `dotnet build` (App x64) 0 error · `Mimi.Core.Tests` **109/109**

- **1) slash commands ในช่องแชต (ทำแล้ว)**: core `chat/engine.ts` — `slashCommand()` จับ `/ชื่อ args` เฉพาะเมื่อเป็นชื่อ
  skill ของ agent ที่ตอบ (โดเมนเดียวกับ `use_skill`) → ใส่ `instructions` บอก run ให้เรียก `use_skill` ทันที
  โดย**ข้อความที่เก็บยังเป็นข้อความที่ผู้ใช้พิมพ์**; ไม่ใช่คำสั่ง (path แปลก ๆ, ชื่อไม่มี, `/` กลางข้อความ) = ข้อความธรรมดา ·
  เว็บ: `renderMention` ใน `app.js` เด้งรายชื่อ skill ของแชตเมื่อพิมพ์ `/` ต้นข้อความ (กล่องเดียวกับ @mention, Tab/Enter เติม)
  + hint ใต้ช่องพิมพ์ · แอป C#/มือถือพิมพ์ `/ชื่อ` แล้ว core จัดการให้อยู่แล้ว (autocomplete ฝั่ง C# = รอบหน้า)
- **2) lifecycle hooks (ทำแล้ว — ช่องว่างใหญ่สุด)**: ใหม่ `hooks/hooks.ts` (`HookEngine`) + ไฟล์ **`user/hooks.json`**
  (แก้แล้วมีผลทันที, cache ตาม mtime, ไฟล์เสีย = ใช้ลิสต์เดิมต่อ + โน้ตครั้งเดียว) · สี่ event:
  **PreToolUse** (ประเมิน*ก่อน*ประตูสิทธิ์ `agent-loop.ts` — exit 2 (shell) / 403 (http) / `block:` (mcp) = กั้น,
  เหตุผลไปถึงโมเดล) · **PostToolUse** (หลังรันจริง เห็น result — auto-format/log) · **SessionStart** · **TurnEnd**
  (สองตัวหลังเสียบที่ `chat/engine.ts`) · สามชนิด shell/http/mcp (mcp hooks วิ่งผ่าน `McpHub.get().execute`)
  · shell ได้ **env สะอาด + MIMI_* variables + payload เป็น JSON บน stdin**; hook ล้ม = โน้ตเข้าแชตเท่านั้น ไม่พัง turn
  · เทสต์ `hooks.test.ts` 8 ตัว + integration ผ่าน core จริงใน `chat.test.ts`
- **3) AGENTS.md / โปรเจกต์โปรไฟล์ (ทำแล้ว)**: ใหม่ `loop/project-rules.ts` — อ่าน `AGENTS.md` (opencode) / `CLAUDE.md`
  (Claude) / **`.mimi/rules.md`** (ของ Mimi — ชิ้นแรกของ `.mimi/` ต่อโปรเจกต์) จาก projectRoots ตอนมี,
  ไม่มีก็ top-level ของโฟลเดอร์ที่อนุญาต → เป็นบล็อก "## Project rules" ใน `promptExtras` ทุก agent
  (cache ต่อ mtime, จำกัด 20k/ไฟล์ 40k/รวม) · เทสต์ `project-rules.test.ts` 3 ตัว + integration
- **4) `find_symbols` (ทำแล้ว — code intelligence เบา)**: ใหม่ `pc-agent/tools/symbols.ts` — outline
  class/interface/type/record/struct/enum/function/method พร้อม `ไฟล์:บรรทัด` ด้วย regex ต่อภาษา
  (**TS/JS/JSX, Python, C#, Go, Java**), สแกนทั้งโฟลเดอร์หรือไฟล์เดียว, กรอง `name`/`kind`, ข้าม node_modules/จุดเริ่ม
  ต้นโฟลเดอร์ลับ, ไฟล์ ≤ 512 KB · เทสต์ใน `coding-tools.test.ts` 2 ตัว · LSP/vector ยังเป็นทางยาว (จดไว้ใน checklist)
- **5) pack จาก URL (ทำแล้ว)**: `fetchPackText()` ใน `packs.ts` (https เท่านั้น, 5 วิ, ≤ 4 MB, **`sha256` ตรวจได้**
  = pin ตัวที่อ่านรีวิวไว้) · handler `pack-preview`/`pack-install {url, sha256?}` ใน `server.ts` กลายเป็น async
  (โหลด URL แล้วเข้า resolve/plan/install เดิม) · เว็บ `feature-packs.js` มีช่อง "ลิงก์แพ็ก (.json, https)"
  · เทสต์ `packs.test.ts` +1 · แอป C# ใช้ได้เฉพาะทางไฟล์เหมือนเดิม (URL = รอบหน้า)
- **6) Mimi เป็น MCP server (ทำแล้ว)**: ใหม่ `mcp/server.ts` — **`POST /mcp`** MCP `2025-06-18` Streamable HTTP
  (initialize/ping/tools/list/tools/call, notifications เงียบ, zod→JSON Schema) ด้วยโทเค็นใหม่ **`MIMI_MCP_TOKEN`**
  (ไม่ตั้ง = endpoint ปิด; `Authorization: Bearer`, เข้า opencode/Claude Code ได้) · **read-only โดยชนิด**:
  list เฉพาะ tool risk `read` (เมล/ปฏิทิน/memory/search/gallery/find_symbols…) — write/shell/delete ไม่ถูกเห็นเลย ·
  ผ่าน `core.deps.executor` เดียวกับ agent (PC tools วิ่งไปเครื่องผู้ใช้ได้) + บันทึก `usage.logToolCall` · เทสต์ `mcp-server.test.ts` 4 ตัว
- **7) ตรวจ tools ว่าขาดอะไร**: นับจาก registry จริง — **เติม `web_fetch`** ทันทีที่พอจุดขาด (อ่าน URL หนึ่งเป็นข้อความ
  แบบ WebFetch ของ Claude Code; ผ่าน `safeFetch` กัน LAN/redirect — ระหว่างทำ**พบว่า guard จะปิดตัวเมื่อส่ง fetchFn
  เข้าไปโดยไม่มี lookup** จึงส่ง fetchFn เฉพาะเมื่อมี injection ของเทสต์ + เพิ่ม seam `lookup`) · ผลตรวจเต็ม
  (เหลือจริง: LSP/go-to-definition, NotebookEdit, embeddings สำหรับโค้ด, **skills จาก MCP** = ข้อสุดท้ายของลิสต์ parity)
  จดใน `docs/parity-checklist.md` หัว "ผลตรวจ tools รอบ 2026-11-29" · เทสต์ `web-tools.test.ts` 3 ตัว
- **8) บั๊กแอป Windows "ตั้งค่าอะไรไม่เกิดขึ้นเลย" (แก้แล้ว 4 จุด)**: (ก) `Ui.Seg` กดปุ่มที่เลือกอยู่เดิมทำให้
  **เสีย selection** โดย handler ไม่ยิง (ทำตาม pattern tab ของ ManagePage — ปุ่มที่เลือกอยู่ถูกกดซ้ำจะถูกตรวจกลับ)
  (ข) สวิตช์เสียง/ภาษา/ธีม **วาดครั้งเดียวตอนเปิดแอป** แล้วค่าจริงจากเซิร์ฟเวอร์ (`welcome`/`ui`) มาทีหลังไม่มีใครรับ —
  เพิ่ม **`MimiSession.UiChanged`** event แล้ว `SettingsSections.Appearance` วาดใหม่ (ค) หน้าจัดการทุกหน้าเพิ่ม
  **banner สถานะเชื่อมต่อ** (ออฟไลน์/หลุด/โทเค็นหมดอายุ/แอปเก่า — บอกว่ารายการจากเซิร์ฟเวอร์รอ และบันทึกจะ
  ส่งเมื่อกลับมาเชื่อมต่อ แทนหน้าตายเงียบ + reload เมื่อ online) (ง) **เปิดหน้าตั้งค่าได้แม้ยังไม่ล็อกอิน** (tray →
  ตั้งค่าเครื่องนี้ ไม่ใช่กดเงียบ; หน้าที่ต้องใช้เซิร์ฟเวอร์มี banner อธิบาย) + ปุ่ม Agents/Hub/ค้นหา/แจ้งเตือนตอน
  ยังไม่ล็อกอิน **toast แจ้งแทนเงียบ** + `ShowChats` พาไปหน้าเข้าสู่ระบบเมื่อไม่ได้ล็อกอิน (ไม่ติดหลุม)
- **เอกสาร**: `parity-checklist.md` (ตาราง + ลิสต์ 1–6 ว่าทำแล้ว + ผลตรวจ tools — **ไฟล์นี้เคยโดนล้างเป็น 0 ไบต์
  ระหว่างแก้, สร้างคืนครบ**) · `plugins.md` หัวข้อ 9 hooks + แถวตาราง + pack-URL + ย่อหน้า "Mimi เป็น MCP server"
  · `packs.md` หัว "ติดตั้งจาก URL" · `user-guide.md` หัว "คำสั่งลัด /ชื่อสกิล" + "กฎของโปรเจกต์ (AGENTS.md)" +
  บูลเลต `find_symbols` ในหัวข้อ Developer task

**ยังไม่ได้ทำ/รอบหน้า**: skills จาก MCP (parity ข้อ 7 ข้อเดียวที่เหลือ), autocomplete `/` บนแอป C# (โค้ดหลัง
core รับแล้ว), หน้า UI แก้ hooks.json, pack-URL บนแอป C#, LSP/tree-sitter แทน regex outline, ทดสอบมือ
บนแอปจริง (settings หลังแก้, slash บนเว็บ, `/mcp` กับ opencode จริง), Marionette driver + wrap i18n ที่เหลือ
ตาม I18N.md


## รอบที่ 11 (2026-11-28) — บนเครื่อง Windows: งาน 8 ข้อของเจ้าของ (session เก่า, parity, step 0, plugin docs, บั๊กข้อความหาย, แทรก/คิว, แกลเลอรี, tool nodes)

ทำบนเครื่อง Windows x64 · ผลตรวจ: `dotnet build` (Core + App x64) 0 error · `Mimi.Core.Tests` **109/109**
(เพิ่ม 5 ตัว) · node: `gallery.test.ts` 3/3, `chat.test.ts` 16/16

- **1) agent อ่าน session เก่าได้ (check แล้ว — ได้)**: agent มี `list_sessions`/`read_session` + `search_history`
  (`all_sessions`) · แอป Windows มีครบเท่าเว็บ: ค้นหาทุกแชต (หน้า Search + ช่องค้นในรายการแชต), เปิด session เก่า
  (แถบ "กำลังดู session เก่า" + เมนู session), มาตรวัด context, rewind — `feature-inventory.md` #13–15 "ทำแล้ว" จริง
- **2) เทียบ opencode/Claude Code/Cursor**: สรุปเป็น **[`docs/parity-checklist.md`](docs/parity-checklist.md)**
  (ตาราง + สิ่งที่ควรทำเรียงคุณค่า: slash commands, hooks, โปรเจกต์โปรไฟล์, code intelligence เบา, pack-by-URL,
  Mimi เป็น MCP server) — สรุปสั้น: หมวด agent/skills/MCP/สิทธิ์/context เทียบได้, หมวด IDE (Tab/inline diff) ไม่ใช่สินค้าเดียวกัน
- **3) step 0 clean up**: ขั้น "เริ่มใช้งาน" ของตัวช่วยตั้งค่า — เพิ่ม pill "ยังไม่ได้เชื่อมต่อผู้ให้บริการ" ตอนยังไม่มี,
  ทาง ChatGPT เรียก `Later()` (ถาม settings ซ้ำ) เหมือนทาง Claude ที่มีอยู่แล้ว — logic อื่นในขั้น 0 ตรวจแล้วเรียบร้อย
  (ทางเลือกแผนรายเดือนขึ้นก่อน, API key พับไว้, error เป็นภาษาไทย)
- **4) เอกสาร plugin**: สร้าง **[`docs/plugins.md`](docs/plugins.md)** — ทางต่อขยายทั้งหมดในที่เดียว (custom tool
  http/code/shell + preset + `{{secret.}}`, MCP server + `runsOn: pc`, OpenAPI, pack + remote catalog, skill,
  custom node `user/nodes`, trigger pool, plugin ยืม browser ซึ่งยังเป็นดีไซน์) พร้อมตัวอย่าง JSON และ frames ที่ใช้
- **5) บั๊กข้อความที่ส่งแล้วหาย (แก้แล้ว + เทสต์)**: `ChatTimeline.cs` — (ก) `OnMessage` เคยทิ้ง pending ทั้งที่
  **ไม่ได้** merge ข้อความเข้าจอ (echo เป็นตัวเดียวที่มี clientId และชุดจบ turn เอาแต่คำตอบ — ข้อความเลยหายถาวร)
  ตอนนี้ทิ้งเฉพาะเมื่อ merge, (ข) `OnHistory` เคย prune pending ด้วยเทียบ text เปล่า ๆ (คำซ้ำจากเมื่อวางทำ pending วันนี้หาย
  / ข้อความตอบกลับ+แนบไฟล์ที่ core เก็บเป็นข้อความประกอบ match ไม่เจอเลยซ้ำเป็นสองแถว) ตอนนี้เทียบ clientId ก่อน
  แล้วเทียบ "คำเดิม + เก็บหลังเวลาที่พิมพ์" แบบ `pruneConfirmed` ของเว็บ (`PendingMessage` มี `CreatedAt` แล้ว),
  (ค) `Load()` ของแชทเดิมพา pending ตาม (เดิมแทนทำให้หายตอนเปลี่ยนหน้า)
- **6) แทรก/เข้าคิวระหว่าง AI ตอบ (ทำแล้ว)**: core มีคิวต่อแชทอยู่แล้ว (`server.ts` queueTurn) ไม่ต้องแก้เซิร์ฟเวอร์ —
  แอป: **Enter = แทรก** (ส่ง `chat-send` แล้วตามด้วย `abort` → turn ใหม่เริ่มทันที), **Ctrl+Enter = เข้าคิว**
  (ส่งเฉย ๆ, bubble บอก "อยู่ในคิว รอคำตอบนี้จบ…"), hint ใต้ช่องพิมพ์ปรับใหม่ · note ตอนถูกสั่งหยุด/ครบงบเป็นข้อความกลาง
  เหมือนเว็บ ("ถูกสั่งหยุด", "ครบจำนวนรอบสูงสุด", "ใช้ token ครบงบ", "ใช้งบของรอบนี้หมด") + คำแปลอังกฤษใน `Loc.EnglishApp`
- **7) แกลเลอรี/สถานการณ์ (check แล้ว — ใช้ได้)**: logic = agent ใช้ `gallery_search`/`gallery_show` แล้วรูปที่โชว์
  เก็บเป็น `status.situation` ของ agent (ทุกอุปกรณ์เห็นพร้อมกัน, `status_set` ตั้งเองไม่ได้), รูปอยู่ที่
  `agents/<ชื่อ>/gallery/` + `index.json`, หน้าจัดการ (#44) อัปโหลด/แก้/ลบ + thumbnail ที่แอปทำเอง · ไม่มีระบบ "sequence"
  แยก (เป็นแค่ชื่ออื่นของ situation เดียวกัน) · เทสต์ core ผ่านบนเครื่องนี้ (gallery 3/3) · **ยังไม่เคยมีเทสต์/มือ
  บน Windows UI** (SceneOverlay/ManagePage.Gallery ไม่มีเทสต์ — รายการเหลือ: ทดลองจริง + thumbnail ฝั่งเซิร์ฟเวอร์
  ตาม server-gaps) · เพิ่มหัวข้ออธิบายใน `docs/user-guide.md`
- **8) tool nodes**: inventory ครบใน parity-checklist + plugin docs · ตรวจแล้ว: **task tools ไม่หายจริง** —
  `extraTools` (task/work/skill) ใส่ให้ทุก run รวมถึง agent แบบ lazy (แค่ไม่อยู่ใน catalog ของ `tool_search`
  ตามดีไซน์: work/skill tools โชว์เสมอ) · ข้อเสนอแก้ต่ออยู่ท้าย parity-checklist (slash, hooks, AGENTS.md,
  find_symbols, pack-by-URL, MCP server ของ Mimi, skills จาก MCP)

**รอบ 11.5 (2026-11-28 ต่อ) — situation เป็นมินิเกม VN + ปลดล็อก gallery**: คำถามเจ้าของ "จะเอา situation ไปใช้ยังไง
มันไม่มีระบบสร้างแบบ ooc.ai" → ทำ 3 อย่าง: **(ก) ปลดล็อก** — รูปแกลเลอรีเริ่มล็อกทุกรูป ครั้งแรกที่ถูกโชว์บนแชต (agent
`gallery_show` หรือผู้ใช้ "แสดงในแชต") = ปลดล็อก (`GalleryItemView.unlockedAt` + `gallery { unlocked }` — additive),
`gallery_search` บอก agent ว่ารูปไหนยังล็อก + เหลือกี่รูป, หน้าแกลเลอรีของแอป Windows ขึ้น 🔒 และ "ปลดล็อกแล้ว X/Y",
ตัว mark อยู่ที่ listener ของ `status.onChange` ใน server.ts (จับทุกทาง) + `gallery_show` ทำเองเพื่อให้ถูกนอกเซิร์ฟเวอร์ด้วย
· **(ข) skill ในตัว `storyteller`** — สอน agent เล่าเรื่องแบบ VN (ฉากสั้น, ตัวเลือก 1) 2) 3) ที่จุดพลิก, CG ที่จุดที่คุ้มค่าเท่านั้น,
`status_set`/`memo_save` เก็บสถานะเรื่อง, "เริ่มเรื่อง" = เสนอฉากเปิด, จบหน้า cliffhanger)
· **(ค) [`docs/situation-game.md`](docs/situation-game.md)** — แผนที่เทียบ ooc (การ์ด=agent.md, ตาราง scene=ชื่อ/แท็ก/คำอธิบาย,
memories=memory+memo), สูตรตั้งเกม 5 ขั้น, และ prompt สำเร็จรูปให้ Overseer สร้างทั้งเกม (ตัวละคร + วาด 12 CG ด้วย
`generate_image` แล้ว `gallery_add` — อันนี้ ooc ทำไม่ได้) · ผลตรวจ: typecheck ผ่าน, gallery+chat-server **12/12** (เทสต์ใหม่:
markShown/unlockedCount, gallery_show ปลดล็อกครั้งเดียว, search บอก locked, status-set ของผู้ใช้ก็ปลดล็อก), แอป x64 build ผ่าน
· **ยังไม่มี (บอกไว้ในเอกสารแล้ว)**: ตลาดแชร์เรื่อง, quick-reply ปุ่มกด, แพ็กบรรจุรูปไม่ได้, thumbnail ฝั่งเซิร์ฟเวอร์

**ยังไม่ได้ทำ/รอบหน้า**: ทดสอบมือบนแอปจริง (แทรก/คิว, ำ, browser, เกม situation), hooks/slash commands/AGENTS.md ตามลิสต์ parity,
thumbnail ฝั่งเซิร์ฟเวอร์ (sharp), Marionette driver + lending plugin, wrap สตริง i18n ที่เหลือตาม I18N.md


## รอบที่ 10 (2026-11-28) — บนเครื่อง Windows: งาน 11 ข้อของเจ้าของ (i18n, pill, ำ, error code, Microsoft, PC agent, sub-agent, browser, คู่มือ)

ทำบนเครื่อง Windows x64 · ผลตรวจ: `npm run typecheck` ผ่าน · `dotnet build` 0 error · `Mimi.Core.Tests` **104/104**
· ชุดเทสต์ node เป้าหมาย (chat, permission-gate, skills-format, agent-features, tools, overseer-tools, chat-server,
local-consent, pc-consent-hub) ผ่านก่อนแก้เทสต์คาดหวัง 2 ตัวที่เป็นพฤติกรรมใหม่โดยตั้งใจ

- **บั๊ก "ำ"**: x:Bind TwoWay เขียน `.Text` กลับทุก keystroke กลาง TSF composition → sync เองแบบไม่เขียนค่าเดิมกลับ
  (`ChatView.xaml` ลบ binding, `ChatView.Composer.cs` + `SearchView`) · **ยังไม่ได้ลองพิมพ์ด้วยมือบนเครื่องจริง** — FlaUI พิมพ์ไทยไม่ได้ ต้องทดสอบมือ
- **Error code โชว์ในแชต**: turn ที่ล้มถูกเก็บเป็นข้อความ (`ผิดพลาด [E-TIMEOUT]: …` — core `chat/engine.ts`) อยู่ข้าม reload,
  แอปหลังโน้ตชั่วคราวเมื่อข้อความจริงมา (`ChatTimeline.OnTurnMessages`), toast error แชตอื่น, Graph/Google 400 = `E-CONFIG`
  พร้อม `error.code` + request-id ของ Graph
- **Microsoft วันที่ shift**: `wallClock` เดิมตัด `Z` ทิ้งแล้วแปลง UTC เป็นเวลาท้องถิ่นเฉย ๆ — แก้ด้วย `parseDate` (zone-aware),
  calendarView ส่งเป็น instant, To Do อ่านกลับแปลง UTC→วันที่โซน, `all_day` ใหม่, validate รูปแบบ/ช่วงก่อนส่ง · แกนเดียวกันที่ Google
- **PC ถามซ้ำ**: "อนุญาตครั้งนี้" ตอนนี้ครอบคำถามของ PC ด้วย (`gate.markOnce` consume ครั้งเดียว 60 วิ) + **รีเฟรช staging pc-agent
  ของแอป Tauri** (`npm run stage-agent`) ที่เป็นของเก่าก่อนมี `granted`
- **อำนาจระดับ Overseer ให้ agent ได้**: frontmatter `overseer_powers: true` + สวิตช์ในหน้า Agent (C#) + `agent_save`
  ของ Overseer รับ/ตั้งได้ · กัน untrusted+shell ทั้งตอน save และตอนรัน
- **Skills**: คง `metadata`/`allowed-tools` ของ Claude ผ่านการแก้ได้ (`extra` + passthrough), BOM อ่านได้, zip import ตรวจ
  model/tools แล้วรายงาน `droppedTools`/`droppedModel`, unzip cap 64 MB — **การ import .md/.zip + references ทำงานครบตามแบบ Claude อยู่แล้ว** (รอบก่อน)
- **Pill**: `Ui.Pill` = `.pill` ของเว็บ (พื้นสีจาง 14% มุมโค้งเต็ม ตามธีม)
- **Browser**: Workspace เลือก engine ได้ — หน้าต่างจริง Firefox/Edge/Chrome โปรไฟล์ของ Mimi (`HumanBrowser.cs`)
  · **agent ขับ Firefox ผ่าน Marionette ยังไม่ทำ** (เครื่องนี้ไม่มี Firefox จึงยังไม่เขียน driver ที่ทดสอบไม่ได้) และ
  **plugin ยืม browser** (extension + native messaging 3 เบราว์เซอร์) เป็นดีไซน์อยู่ที่ `docs/browser-lending.md`
- **i18n**: รายการ hardcode ทั้งหมด (53 ไฟล์ ~1,585 ข้อความ + XAML 123) อยู่ที่ `apps/windows/I18N.md` · `Loc.T` รองรับ
  `{…}` + ตารางใหม่ `Loc.EnglishApp` (แยกจากตารางเว็บที่ regenerate จาก i18n.js ได้) · wrap แล้ว: โน้ต error/สถานะ task/สถานะ
  PC/กล่อง consent · **ที่เหลือใน I18N.md ยังไม่ wrap** (เว็บเองก็ยังไม่แปลหน้าจัดการ)
- **คู่มือ**: `docs/user-guide.md` เพิ่ม Windows, Skills, รหัส E-…, Workspace · แก้ consent 15→5 นาที · `docs/error-codes.md` ปรับ
- **ยังไม่ได้ทำ/รอบหน้า**: Marionette driver, lending plugin, wrap สตริงที่เหลือตาม I18N.md, ทดสอบมือ ำ/consent/browser จริงบนเครื่อง


## คำตอบ Q1–Q12 (2026-11-03) และสิ่งที่เปลี่ยน — ตารางเต็มใน `docs/native/README.md`

- Q1 ลำดับ **Android → Windows → Mac → iOS** (iOS อาจไว้ท้ายสุด) — ตรงกับที่ทำมา: ถัดไปคือ Mac
- Q2 รองรับโหมด core คนเดียว · Q12 ใช้ `app.mimi.android` + keystore เดิม
- Q3 push ผ่าน **relay ที่ gateway** → งานเซิร์ฟเวอร์ G-PUSH-2 (กุญแจ FCM/APNs/WNS อยู่ที่ gateway, core ส่งต่อ) ปลดล็อก WNS ของ Windows
- Q4 ส่งแค่ id แล้วแอปดึงเนื้อหาเอง — ค่าเริ่มต้นปัจจุบัน (`MIMI_NATIVE_PUSH_CONTENT` = `minimal`) ตรงอยู่แล้ว
- Q5 **เอา Mimiamp ออกทั้งหมด** (ยืนยันแล้ว): แอป native ทุกตัว (Android `feature:mimiamp`, Windows `MimiampView`/`Mimi.Core/Mimiamp`), เว็บ (`feature-mimiamp.js`, `web/mimiamp/`),
  เซิร์ฟเวอร์ (`/mimiamp/*`, `/api/mimiamp/*`, YouTube audio, เครื่องมือ `mimiamp` ของ agent, `packages/shared/src/mimiamp.ts`), เพลง demo 285 MB ใน `mimiamp/` ของ repo, Dockerfile/docs
  — ใช้เครื่องมือคุมเครื่องเปิดแอปเพลงแทน · **ลบแล้วในรอบที่ 6** (client API 2) ยกเว้นส่วนของ Android ที่ไม่มีในเครื่องนี้ (ดูรอบที่ 6)
- Q6 VRM ทำหลังฟีเจอร์อื่นครบหมด (จุดขาย) → แอป Mac/iOS ทำ VRM เป็นลำดับท้าย
- Q7 **รวม PC agent เข้าแอปเดสก์ท็อป** → แอป Mac ต้องมี PC agent ในตัว (Windows ตอนนี้ใส่ node + pc-agent ในชุดติดตั้งและแอปคุมเอง)
- Q8 **เก็บ WinUI 3** (ยืนยันแล้ว) — แต่ละแพลตฟอร์มเป็น native ของตัวเอง: แอป Mac/iOS = SwiftUI แชร์โค้ดผ่าน Swift package
- Q9 แจกผ่านเว็บของเรา + GitHub release ไม่ลง store → Mac: ยังควร notarize (ต้องมี Apple Developer ID ไม่งั้น Gatekeeper เตือน) ·
  ⚠️ **iOS นอก App Store แทบแจกให้คนทั่วไปไม่ได้** (TestFlight ก็ผ่าน App Store Connect) — ต้องคุยก่อนเริ่ม Phase 4
- Q10 **ต้องครบใน native ก่อนปล่อย** (ไม่พึ่งหน้าเว็บ) → Android ตอนนี้มีแค่ MVP (ไม่มี Hub/Agent/ตั้งค่า/workflow) ต้องทำเพิ่มจนครบเท่า Windows
- Q11 **รองรับเซิร์ฟเวอร์ทุกเวอร์ชัน** → แอปต้องทนเซิร์ฟเวอร์เก่าที่ไม่มี `api` ใน `/health` และ frame ใหม่ ๆ (ทำงานแบบลดฟีเจอร์ ไม่ปฏิเสธ)

## งาน 2026-11-04 รอบที่ 8 (อ่านก่อน) — บน Mac Intel: ปรับ UI แอป Windows/Android ให้ตรง Electron + สร้าง `android/core/data` ใหม่

คำสั่งของเจ้าของโปรเจกต์: "ลอง … และแก้ได้มั้ย" (ย้ายเป็น native ระยะยาว ไม่ใช้ WebView) → เทียบ UI native กับเว็บ (`app.css`) แล้วแก้

- **Windows (WinUI) — แก้จากการอ่าน CSS เทียบโค้ด, ยังไม่ได้ build XAML/ดูหน้าจอจริง (เครื่องนี้ Mac)**: ต้อง build บน Windows แล้วดูก่อนปล่อย
  - bubble แชต: มุม 14 + หาง 4, padding 8×12/13, ระยะห่างข้อความ 12, กล่อง quote (`ChatView.xaml`, `BubbleRadius/BubblePadding` ใน `ChatView.xaml.cs`); bubble ตอน stream/กำลังส่งใช้ค่าเดียวกัน (เดิม 12 ต่างจากข้อความที่เก็บแล้ว)
  - สถานะ "กำลังตอบ / กำลังดูรูป / กำลังถอดเสียง / ส่งต่อ / sub-agent" (`ChatTimeline` เก็บ `HandoffFrom/To`, `SubAgent` + เทสต์; `ChatViewModel.Status`) · ยังไม่มีชิปลอย `.typing-chip`
  - แชตตัวละคร (.solo): fade ตามสัดส่วนความสูง (ใส 0–18%, ทึบที่ 46%), composer แบบมือถือ (ไมค์/แนบ 48, ช่อง min 48 มุม 24, ส่งอยู่ในช่อง), bubble กลม 16/18
  - อัดเสียง: บรรทัดเวลา + Esc ยกเลิก (`ChatView.xaml.cs`) — ยังไม่ได้ลองอัดจริง; ยังไม่มีกดค้าง/ปัดยกเลิก/`#rec-bar`
  - ยังไม่ได้แยกโหมดมือถือ/เดสก์ท็อป (เว็บแยกที่ 820px; native ใช้แบบมือถืออย่างเดียว)
- **Android**: `android/core/data` **หายจริง** (`.gitignore` เคยกัน `data/`; ไม่มีใน `_old/` และ zip ใน Downloads) → **เขียนใหม่** ตาม `docs/native/android-core-data-prompt.md`
  (1,267 บรรทัด: Session/EncryptedSharedPreferences, MimiSocket, repo 5 ตัว, DataModule) · build + unit test ผ่านทุกโมดูล · ทดสอบกับ core จริง + mock LLM บน emulator: ล็อกอินด้วย token → รายการ agent → ส่งข้อความ → ได้คำตอบ
  - **เขียนใหม่ = ไม่ใช่ของเดิม**: ถ้าหาโฟลเดอร์จริงจากเครื่อง Windows เจอ ให้เทียบ/แทนที่ แล้วลบ `MimiampRepository` + endpoint เพลงในนั้น (ตาม Q5)
  - ออกจากระบบแล้วจำที่อยู่เซิร์ฟเวอร์ไว้ (`PersistentSessionStore.signOut`)
  - UI ให้ตรงเว็บ: แชต direct ใช้แบบ .solo (bubble ครีม/ทึบจาง, เวลาใต้ bubble, ปุ่ม glass, ช่องพิมพ์แคปซูลมีปุ่มส่งในช่อง, ข้อความชิดล่าง), รายการแชต (โลโก้ M, online, แท็บแคปซูล, + ใหม่, วงแหวน avatar, ส่วน "เริ่มคุยกับ"), หน้าเชื่อมต่อเป็นการ์ด
  - **ยังไม่ได้ทำ/ลอง**: แชตกลุ่ม, หน้า gateway + 2FA, อัดเสียง, แนบไฟล์/รูป, push (FCM), widget, reconnect, ตั้งค่า/ค้นหา/เมนูล่างของเว็บ, `FileRepository` ไม่มีเทสต์, `directChat` อาจได้ id ผิดถ้ามีแชต direct ของ agent เดียวกันเด้งมาพร้อมกัน
  - debug build ต่อ `http://` ได้อยู่แล้ว (`app/src/debug/AndroidManifest.xml`) → emulator ต่อ core ที่ `http://10.0.2.2:<port>`
  - emulator บน Mac Intel ช้ามาก (ขึ้น "System UI isn't responding" ตอนบูต): พิมพ์ผ่าน `adb input text` ตัวอักษรหายถ้าพิมพ์ยาว — แบ่งเป็นท่อน ๆ
  - **ตามมา (รอบเดียวกัน)**: task cards + ตอบกลับ/คัดลอก/react/ปักหมุด + แถบหมุด ใน Android — `core:model` (`TaskCard`, `MessageMarks`, `PinView`, เทสต์ 3 ตัวใหม่), `ChatRepository.pin/react/taskControl/taskUndo/send(replyTo)`, UI ใน `ChatScreen.kt` (กดค้างที่ข้อความ) · ลองบน emulator กับ core จริงแล้ว: ปักหมุด, react ❤️, ตอบกลับ (กล่อง quote) · **การ์ดงานยังไม่เคยเห็นบนเครื่อง** (mock core ไม่รัน task) · ยังไม่มี: ส่งต่อ (forward), `task-kill`, แตะแถบหมุดแล้วเลื่อนไปที่ข้อความ
  - **ตัวละคร + ตั้งค่าแชต (Android)**: รูปตัวละครหลังแชต direct ตามอีโมจิล่าสุด (`lastEmojiKey` ใน `core:model`, sprite → portrait → sprite อื่น → avatar), ฉากหลังสำเร็จรูป 11 แบบ, ขนาดตัวอักษร, ข้อความบนตัวละคร (ไม่แสดง/2 ล่าสุด/ทั้งหมด), สไลเดอร์ขนาด/ตำแหน่ง, fade ด้านบน — `ChatLookStore` บน `UiSettings` (**sync กับอุปกรณ์อื่นแล้ว**: `ui-set`, `welcome.ui`, frame `ui` ด้วย key เดียวกับเว็บ; `UiSettings` ต้องถูกสร้างตอนเริ่มแอป — inject ใน `MimiApp` — ไม่งั้นพลาด `welcome`), เมนูเฟืองมุมขวาบน · ลองบน emulator ด้วยรูป portrait รูปเดียว (ไอคอนแอป) · ยังไม่เคยเห็น sprite ต่ออีโมจิ/ชุด/VRM จริง · ยังไม่มี: ธีมต่อแชต, อัปโหลดฉากหลังเอง, กฎฉากหลังตามเวลา, แกลเลอรีทับแชต
  - **ค้นหา + session (Android)**: `ChatRepository.search/openSession/newSession/askContext`, `core:model` (`SearchHit`, `SessionContextView`, `ServerFrame.SearchResults/SessionContext`, timeline เก็บ `sessions/latest/context`, เทสต์ 3 ตัวใหม่ + เทสต์ search กับ core จำลอง), `SearchScreen.kt` (+ช่องค้นหาในรายการแชต), ส่วน Session ในแผ่นตั้งค่าแชต + แถบ "กำลังดู session เก่า" · ลองบน emulator กับ core จริงแล้ว · ยังไม่ได้ทำ: rewind (#13), มาตรวัด context ที่หัวแชต
  - **Rewind + การ์ดงาน (Android)**: rewind = กดค้างข้อความของตัวเอง → ย้อนกลับมาตรงนี้ → ยืนยัน (`ServerFrame.Rewound`, `ChatRepository.rewind/rewound` + reload เต็มหลัง rewound, กฎเดียวกับเว็บ: เฉพาะข้อความของเรา / session ล่าสุด / ไม่ busy) · **การ์ดงานทดสอบกับของจริงแล้ว**: core + PC agent (`npm run pc-agent` กับ `ALLOWED_DIRS` โฟลเดอร์ทดลอง, `MIMI_LOCAL_CONSENT=0`, `MIMI_PC_SHELL=0`) + mock LLM ที่เรียก `task_run` (`file-organizer`): ขั้นตอน, ขออนุญาต, สรุปผล, ปุ่มย้อนไฟล์กลับ ใช้ได้ · แก้ UI: การ์ดงานแสดงขั้นละบรรทัด, ไม่ fade ข้อความเก่าขณะมีคำถาม/งานค้าง · mock LLM ที่ใช้อยู่ใน scratchpad ของเซสชัน (ไม่ได้เก็บใน repo)
  - **sync ตั้งค่าแชต**: ค่าเริ่มต้น `bubbles` เปลี่ยนเป็น 2 (ทั้งหมด) ตามเว็บ · ตำแหน่งตัวละครอยู่ที่ `mimi.view.mobile.<agent>.2d` (ต่อ agent, y ของเว็บเป็นบวก=ขึ้น) · ทดสอบสองทางกับ core จริง (probe `ui-set` → แอปเปลี่ยนตาม; แอปเปลี่ยน → probe ได้ frame `ui`) · ข้อจำกัด: ถ้าแก้ตอนออฟไลน์ แล้ว `welcome.ui` มาทับ ค่านั้นอาจหาย
- ทดสอบ core ในเครื่อง: `npm ci` ที่ root (ติดตั้ง `node_modules` แล้ว) + `npm rebuild better-sqlite3` · core `MIMI_ROOT=<โฟลเดอร์ทดสอบ> PORT=8790 ... npm run serve` + `node apps/windows/tests/tools/mock-llm.cjs` (ตามหัวข้อ "UI test" ใน `apps/windows/README.md`) — **ปิดไปแล้วตอนจบรอบ**
- ผลเทสต์ท้ายรอบ: Android ทุกโมดูลผ่าน; `Mimi.Core.Tests` 81/85 (4 ตัวที่ตกผูกกับ Windows ตกอยู่แล้ว); `mac-typecheck` ผ่าน
- ไม่มี git ที่นี่ — ไม่มีอะไรถูก commit/push

## งาน 2026-11-03 รอบที่ 7 (อ่านก่อน) — บน Mac Intel: ที่แอป Windows ยังขาด (WNS) แล้วเริ่ม Phase 3 (แอป Mac)

คำสั่งของเจ้าของโปรเจกต์: "งั้นแก้ สิ่งที่ app ขาดก่อน จบแล้วไป p3"

- **WNS + relay ที่ gateway (ทำแล้ว)** — CHANGELOG ใต้ "Windows app … round 6":
  - เซิร์ฟเวอร์: `notify/native-push.ts` ตัวส่ง WNS (raw push, token ของ Entra ID app `MIMI_WNS_TENANT_ID/_CLIENT_ID/_CLIENT_SECRET`,
    channel ต้องเป็น `https://*.notify.windows.com` เท่านั้น), platform `wns`, `GET /api/push/info`, **relay** `notify/push-relay.ts` +
    `GET/POST /push/relay` ของ gateway (core ตั้ง `MIMI_PUSH_RELAY_URL` แล้วยืนยันตัวด้วย core token ของตัวเอง; `AccountStore.coreOwner`) —
    เป็นการเพิ่มล้วน (ไม่ต้องขึ้น API) · เทสต์ `push-wns-relay.test.ts` 2/2 · ไม่ต้องมี migration (คอลัมน์ platform ไม่มี CHECK)
  - แอป Windows: `Services/WindowsPush.cs` (Windows App SDK `PushNotificationManager`), `App.RegisterPush` / `NotificationsFromPush`,
    เปิดจาก push = เข้าถาด, `MimiApi.PushInfo/RegisterWns/UnregisterPush` · compile ผ่าน mac-typecheck, unit test 79/83 (4 ตัวเดิมของ Windows)
  - ⚠️ ยังไม่ได้ทดสอบกับ WNS จริง: ต้องลงทะเบียน Entra ID app + ทดสอบบน Windows · build แบบ self-contained อาจต้องมี Singleton package
    ของ Windows App Runtime ในเครื่อง ไม่งั้น `IsSupported()` = false แล้วใช้ socket แบบเดิม
  - **Windows widget ทำไม่ได้**: ต้องมี package identity (MSIX / sparse package ที่ลงนามด้วยใบรับรอง) — แจก zip/setup.exe ที่ไม่ลงนาม (Q9)
- **Phase 3 แอป Mac เริ่มแล้ว** — `apps/macos/` (อ่าน `apps/macos/README.md`): SwiftUI + **SwiftPM, build ด้วย Command Line Tools ได้ ไม่ต้องติดตั้ง Xcode**
  (ตรวจแล้ว: SwiftUI, MenuBarExtra, Swift Testing ใช้ได้กับ CLT) · `Support/build-app.sh` ทำ `build/Mimi.app` (ไอคอน, ad hoc)
  - MimiKit (ใช้ร่วมกับ iOS) / MimiDesktop (PC agent ในตัว, core ในเครื่อง, keychain, config.json เดียวกับ Electron) / Mimi (UI)
  - ทำแล้ว: ล็อกอิน (token / gateway + 2FA / เซิร์ฟเวอร์ในเครื่องนี้), รายการแชต + แชตกลุ่มใหม่, แชต streaming ครบชุดหลัก, การ์ดขออนุญาต/อนุมัติ/งาน, ไฟล์, หมุด,
    รีแอ็กชัน, `@ชื่อ`, menu bar, แจ้งเตือน, ออกจากระบบอัตโนมัติ, PC agent + consent, เบราว์เซอร์ของ Mimi, ตั้งค่า
  - ผลตรวจ: `swift test` **28/28** รวม 2 ตัวกับ **core จริง + LLM จำลอง** (ล็อกอิน → socket → สร้างแชต → ส่ง → stream → เก็บ) และ **PC agent จริงต่อ core ได้**
  - ⚠️ ยังไม่ได้ดู UI ด้วยตา (ขอสิทธิ์ computer use คุมแอปแล้วไม่ได้รับ) — ให้เจ้าของเปิด `open -n --env MIMI_MACOS_HOME=/tmp/mimi-mac-test apps/macos/build/Mimi.app` ดู
  - **ยังขาดเพื่อให้เท่าแอป Windows** (รายการเต็มใน `apps/macos/README.md` "ยังไม่มี"): หน้าจัดการ (Agent/Hub/Workflow/Overseer/ตั้งค่า Mimi),
    ตัวช่วยตั้งค่า, ค้นหา, กล่องแจ้งเตือน, session, เสียง, เวทีตัวละคร, Workspace, ตัวอัปเดต, เปิดตอนเข้าสู่ระบบ, APNs, VRM (ท้ายสุด)
- 🐞 **พบบั๊กของ core (ยังไม่แก้)**: ไฟล์ agent ที่ frontmatter ผิด (เช่นคีย์ `displayName` แทน `display_name`) ทำให้ **core ทั้งตัวล่ม**
  ตอนมีคนต่อ WebSocket (`AgentCatalog.list()` โยน error ใน handler ของ `hello`, `server.ts` ~บรรทัด 2392) — ควรข้ามไฟล์นั้นแล้วแจ้งเตือนแทน
- `npm test` บนเครื่องนี้: รันรวมแล้ว `server.test.ts` ค้าง (CPU 0%) และ 2 ตัวหมดเวลา 60 วินาทีตอนเครื่องหนัก (developer, gateway admin CLI) —
  **รันเดี่ยวผ่านหมด** (gateway 19/19, server 16/16, developer 1/1) เหมือนที่บันทึกไว้รอบ 5
- ไม่มี git ที่นี่ — ไม่มีอะไรถูก commit/push

## งาน 2026-11-03 รอบที่ 6 (อ่านก่อน) — บน Mac Intel: เอา Mimiamp ออก (Q5) + เทียบแอป Windows กับ Electron อีกรอบ

คำสั่งของเจ้าของโปรเจกต์: "อ่านเอกสาร handoff แล้วลงมือทำเลย แล้วเทียบกับ งาน electron เก่าว่ายังขาดอะไรบ้าง"

- **สำเนาก่อนแก้**: `_old/2026-11-03-before-mimiamp-removal/` (ทั้งโปรเจกต์ยกเว้น node_modules/bin/obj + เพลง demo 285 MB ย้ายไปไว้ที่ `mimiamp-root/`) — ลบได้เมื่อ commit แล้ว
- **เอา Mimiamp ออก (ทำแล้ว)** — รายละเอียด CHANGELOG หัวข้อ "Mimiamp removed (client API 2)":
  - เซิร์ฟเวอร์: ลบ `packages/core/src/mimiamp/`, `tools/mimiamp-tools.ts`, route `/mimiamp/*` + `/api/mimiamp/*` (core และ gateway), frame `mimiamp`,
    `MIMI_MUSIC_DIR`, dependency `@distube/ytdl-core` (`npm uninstall` แล้ว lock อัปเดตแล้ว); `packages/shared/src/mimiamp.ts` → `views.ts` (เหลือชนิด widget/notifications)
    · **`API_VERSION` = 2**, `MIN_CLIENT_API` = 1 · overseer prompt บอกให้ใช้เครื่องมือ PC เปิดแอปเพลง · เทสต์ `mimiamp.test.ts` ลบ, `native-clients.test.ts` เช็กว่าเป็น 404
  - เว็บ: ลบ `feature-mimiamp.js`, `web/mimiamp/`, ปุ่ม nav, CSS ~550 บรรทัด
  - Windows: ลบ `MimiampView`, `Audio/{AudioPlayer,MediaKeys}.cs`, `Mimi.Core/Mimiamp/`, `MimiampViewModel`, mini player, ปุ่ม/เมนูถาด, ค่าเพลงใน AppConfig, API/โมเดล/frame
  - Android: ลบ `feature/mimiamp` + route/ปุ่ม/permission `MODIFY_AUDIO_SETTINGS` + โมเดล/frame · ⚠️ **`android/core/data/` ไม่มีในโฟลเดอร์นี้** (ดูข้อถัดไป)
    จึงยังไม่ได้ลบ `MimiampRepository` และ endpoint เพลงใน `MimiApi` ของ core:data — **Android build ไม่ผ่านจนกว่าจะลบส่วนนั้น** บนเครื่องที่มีโค้ดครบ
    (`libs.versions.toml` ยังมี media3 เผื่อ core:data ใช้ — ลบได้ถ้าไม่มีใครใช้)
  - repo: ลบ `mimiamp/` (285 MB), Dockerfile/.dockerignore/.env.example/README/docs ทั้งหมดที่พูดถึง
- ⚠️ **พบ**: `.gitignore` มี `data/` ซึ่งกัน `android/core/data/` (โมดูลโค้ดของ Android) ออกจาก git ด้วย — โฟลเดอร์นี้ (น่าจะมาจาก zip ของ GitHub) จึงไม่มีโมดูลนั้น
  แปลว่า **บน GitHub อาจไม่มี `android/core/data` เลย** · แก้ `.gitignore` แล้ว (`!android/core/data/`) — ต้องเอาโฟลเดอร์จริงจากเครื่อง Windows (`P:\Project_Code\...\android\core\data`) มา commit
- **เทียบกับ Electron (ทำแล้ว)**: เทียบทุก frame ที่เว็บส่ง/รับ + ทุก `/api/*` ที่เว็บเรียก กับโค้ด C# (เหลือแค่ Web Push ที่ native ไม่ใช้) แล้วไล่ `packages/desktop/` + กล่องพิมพ์ —
  ที่ขาดแล้วทำในรอบนี้ (ตาราง "รอบที่ 6" ใน `apps/windows/README.md`):
  1. อัปโหลดฉากหลังของแชตจากเครื่อง 2. ตั้งเวลาสลับฉากหลัง 3. "เปิดเบราว์เซอร์ของ Mimi" (ถาด + ตั้งค่า) 4. `@ชื่อ` ในแชตกลุ่ม 5. Esc หยุดคำตอบ
  6. Ctrl+V รูป/ไฟล์ 7. ตรวจรูป + คำบรรยายก่อนส่ง (รวม "ส่งเข้าแชต" ของ Workspace) · แก้บั๊ก: ฉากหลัง "ไม่มี" ไปใช้ฉากของ agent
  - ไฟล์ใหม่: `Mimi.Core/{Chat/Mentions.cs, Desktop/BackgroundRules.cs, Desktop/AgentBrowser.cs}`, `Mimi.App/Views/ChatView.{Composer,Background,Pictures}.cs`,
    `tests/Mimi.Core.Tests/ElectronParityTests.cs`
  - **ยังขาด (ตามจริง)**: WNS (รอ G-PUSH-2/Q3), Windows widget (#19, ต้อง package identity) · ตรวจรูปทำแบบเรียบกว่าเว็บ (ไม่มีโหมด viewer/คำบรรยายร่วม)
    · เบราว์เซอร์ของ Mimi บน Windows เป็น Edge/Chrome ไม่ใช่ Chromium ของ Electron (ไม่มีแถบที่อยู่ของตัวเอง)
- **ผลตรวจบน Mac**: `npm run typecheck` ผ่าน · `npm test` **754 ผ่าน / 0 ตก / 7 ข้าม** (761) · แอป Windows compile ผ่านด้วย mac-typecheck
  (แก้ `check.sh` ให้ลบ stub เก่าก่อน — เดิม stub ของหน้าที่ลบไปแล้วยังถูก compile; ตรวจแล้วว่าจับ error จริง) · unit test Windows **78/82** (4 ตัวที่ตกคือ path `C:\`/DPAPI/สคริปต์ swap ของ Windows เหมือนเดิม)
  · Android `:core:model:test :core:ui:test` ผ่าน (`--offline`, SDK ที่ `~/Library/Android/sdk`, สร้าง `android/local.properties` แล้ว)
- ⚠️ **ยังไม่ได้รันบน Windows**: รอบ 5 + รอบ 6 ทั้งหมดต้อง build + UI test (2 ตัวที่แก้: เอาขั้นเพลงออก) + ลองมือ: อัปโหลดฉากหลัง, ช่วงเวลา, เปิดเบราว์เซอร์ของ Mimi
  แล้วให้ agent ใช้ต่อ, @ชื่อ, วางรูป, หน้าตรวจรูป · XAML ที่แก้: `MainWindow.xaml` (ลบปุ่มเพลง + mini player), `SettingsView.xaml` (ปุ่มเบราว์เซอร์) — mac-typecheck ไม่ตรวจ XAML
- ไม่มี git ที่นี่ — ไม่มีอะไรถูก commit/push

## งาน 2026-11-03 รอบที่ 5 — บน Mac Intel: ฟีเจอร์ที่ยังขาดของแอป Windows ให้ครบเท่า Electron — บน Mac Intel: ฟีเจอร์ที่ยังขาดของแอป Windows ให้ครบเท่า Electron

คำสั่งของเจ้าของโปรเจกต์: "เอาให้ feature ครบ ตาม electron เก่า … feature ต้องครบก่อน แล้วค่อยเริ่ม phase เครื่อง mac"

- เครื่องนี้: macOS 15.7 Intel (x86_64), Node 26.5, .NET 10 SDK ติดตั้งที่ `~/.dotnet` (dotnet-install.sh, ไม่ใช้ sudo),
  Swift 6.1 จาก Command Line Tools — **ยังไม่มี Xcode** (ต้องติดตั้งจาก App Store ก่อน Phase 3 ถ้าจะทำแอป Mac แบบ .app/Xcode project)
- โฟลเดอร์นี้**ไม่ใช่ git repo** (ไม่มี `.git`) — ไม่มีอะไรถูก commit; ถ้าจะ push ต้องคัดลอกทับ clone ของ `Nbcybg/Project-Mimi` แล้วตรวจ `git status`
- **ทำแล้ว** (รายละเอียด: ตาราง "รอบที่ 5" ใน `apps/windows/README.md`, CHANGELOG หัวข้อ "what the Electron app still had over it"):
  workflow editor (preview expression, คำแนะนำ path + "{ } เลือกข้อมูล", โน้ตบนผัง, node connector + ตัวเลือกจากบริการ, ย้อน/ทำซ้ำ, คัดลอก/วาง,
  จัดเรียงอัตโนมัติ, node preset, vars เป็นแถว) · VRM ท่า Mixamo + ท่ายืนเฉย + หน้าตัวละคร 3D · ภาพสถานการณ์ทับแชต (#25) · หน้าจัดการแกลเลอรี (#44) ·
  ฟอร์มย่อยของ preset เครื่องมือ / connection / โปรไฟล์ · Workspace "ส่งเข้าแชต" · **โหมดเซิร์ฟเวอร์ในเครื่องนี้** (แอปเปิด/ปิด core เอง)
- ไฟล์ใหม่: `apps/windows/src/Mimi.Core/{Hub/WorkflowAssist.cs, Desktop/LocalCore.cs}`, `Mimi.App/{Controls/SceneOverlay.cs, Views/ManagePage.Character.cs,
  Views/ManagePage.Gallery.cs}`, `tests/Mimi.Core.Tests/{WorkflowAssistTests,LocalCoreTests}.cs`, `tests/tools/mac-typecheck/*`,
  `packages/core/src/app/native-host.ts` + `packages/core/src/test/native-host.test.ts`, `scripts/pack-core.mjs` (เรียกจาก `build-win-native.mjs`)
- เซิร์ฟเวอร์: เพิ่มแค่ `native-host.ts` (ตัวเปิด core แบบไม่มีหน้าต่าง) — ไม่ได้เปลี่ยน frame/JSON จึงไม่ต้องขึ้น `API_VERSION`, DB schema ยังเป็น 24
- ผลตรวจบน Mac: แอป Windows **compile ผ่าน** ด้วย `apps/windows/tests/tools/mac-typecheck/check.sh` (C# ทุกไฟล์จริง, XAML ไม่ถูกตรวจ — รอบนี้ไม่ได้แก้ .xaml),
  unit test **82/87** (5 ตัวที่ตกเป็นของเดิมที่ผูก path `C:\` / DPAPI ของ Windows — ตกเหมือนกันก่อนแก้), `native-host.test.ts` ผ่าน,
  typecheck ผ่าน · `npm test` รวมบน Mac Intel นี้: 754/770 (7 skipped) — ที่ตกเป็นเทสต์จับเวลาเมื่อรันพร้อมกันทั้งชุด
  (`connector-performance`, `developer`, `pc-stdin` ×2, `sandbox` ×3) และรอบหนึ่ง `server.test.ts` ค้าง (CPU 0% 30 นาที ต้องหยุดเอง) —
  **ทุกไฟล์นี้ผ่านครบเมื่อรันเดี่ยว** (server 16/16, sandbox 5/5, connector-performance 5/5, pc-stdin 2/2, developer 1/1); เครื่องนี้ช้ากว่าเครื่องเดิม
- ⚠️ **ยังไม่ได้รันบน Windows เลย**: ทุกอย่างของรอบนี้ต้อง build + UI test บน Windows (`dotnet build …`, UI test 3/3 เดิม) และลองด้วยมือ:
  ผังโน้ต/ย้อน, node connector กับบริการจริง, VRM + .fbx จริง, ภาพสถานการณ์, แกลเลอรีเพิ่มหลายรูป, ปุ่มเซิร์ฟเวอร์ในเครื่องนี้ (ชุดติดตั้งใหม่ +~240 MB เพราะมี `core/`)
- ยังไม่มี (ต้องรอ/ทำไม่ได้ตอนนี้): WNS (รอ Q3), Windows widget (ต้อง package identity)
- **ถัดไป: Phase 3 (แอป Mac, SwiftUI)** ตาม `docs/native-phases-prompts.md` — ต้องตอบก่อน: ติดตั้ง Xcode ไหม (หรือ build ด้วย SwiftPM จาก CLT เท่าที่ทำได้),
  Q1–Q12 ใน `docs/native/README.md` (โดยเฉพาะ Q7 PC agent ในแอป Mac) · โหมดเซิร์ฟเวอร์ในเครื่องนี้ใช้ `native-host.ts` ตัวเดียวกันได้บน Mac

## ทำต่อบน Mac (อ่านก่อน)

- งานทั้งหมดถึงรอบที่ 4 อยู่บน GitHub `main` แล้ว (`Nbcybg/Project-Mimi`) · `main` เดิมก่อนรวมงานแอป native สำรองไว้ที่ branch
  `backup/main-2026-11-03-before-native` · บน Mac: `git clone` (หรือ `git pull`) → `npm install` → `npm test`
- ไม่อยู่ใน git (สร้างใหม่ได้): `node_modules/`, `dist/` (ตัวติดตั้ง Windows x64/arm64 ของรอบที่ 4 อยู่ที่เครื่อง Windows `P:\Project_Code\New folder\Project-Mimi-main\dist\win-native\`),
  `apps/windows/**/bin|obj`, `android/local.properties`, `_old/`, `user/`, `.env` · core ทดสอบ + LLM จำลองของ session นี้อยู่ใน scratchpad ของเครื่อง Windows (สร้างใหม่ตาม `apps/windows/README.md` หัวข้อ "UI test")
- แอป Windows **build/ทดสอบบน Mac ไม่ได้** (WinUI 3 ต้องใช้ Windows) — บน Mac ทำได้: แก้โค้ด C# (ไม่ได้ compile), งานเซิร์ฟเวอร์ (`packages/`), Phase 3 (แอป Mac), Android

### ฟีเจอร์ที่ยังขาดของแอป Windows (ตามจริง หลังรอบที่ 4)

- ยังไม่มี:
  - workflow editor: preview expression (`workflow-expr-preview`), สร้าง/แก้/ย้ายโน้ตบนผัง (ตอนนี้แสดงอย่างเดียว), ตัวเลือกของ node Connector จากบริการ (`connector-operation-options`)
  - VRM: ท่า Mixamo (`motions`, `idleMotion`) ยังไม่เล่น (มีแค่หายใจ/กะพริบ/อารมณ์/ขยับปาก)
  - รูปแกลเลอรี/ภาพสถานการณ์ทับแชต (#25) — ตอนนี้แค่สั่งเอาออกได้
  - ฟอร์มย่อยแทน JSON ทำแล้วเฉพาะกล่องเมล — preset เครื่องมือ, ช่องของ connection, ข้อมูลโปรไฟล์, `vars` ของ workflow ยังเป็น JSON
  - Workspace: ปุ่ม "ส่งภาพที่วาดเข้าแชต" (Electron มี; ตอนนี้คัดลอกแล้ววาง)
  - WNS (แจ้งเตือนตอนแอปปิด, รอ Q3), Windows widget (#19, ต้อง package identity)
  - **โหมด "เซิร์ฟเวอร์ในเครื่องนี้"**: แอป native ยังไม่เปิด core ให้เองแบบ `npm run app` (launcher.ts) ของเดิม — ตอนนี้ต้องรัน core เองแล้วต่อ `http://localhost:8787`
    (ถ้าทำ: ใส่ core ลงชุดติดตั้ง (มี `node.exe` อยู่แล้ว), แอปเปิด/ปิด core เอง, สร้าง token ให้, ชี้ localhost อัตโนมัติ)
- ทำแล้วแต่ยังไม่ได้ลองของจริง: VRM กับไฟล์ `.vrm` จริง, เบราว์เซอร์ Workspace กับเว็บจริง, ตัวช่วยตั้งค่ากับผู้ให้บริการจริง, รายการทดสอบมือเดิม
  (ถาด, toast, ปุ่มมีเดีย, ไมค์, PC agent + consent, setup.exe ทับ Electron, gateway + 2FA), arm64 บนเครื่องจริง, Windows 10

### ต้องตัดสินใจ

- **คลังเพลงของ Mimiamp** (คุยค้างไว้): ตอนนี้คลังอยู่บนเซิร์ฟเวอร์ (`<user>/mimiamp` บน volume, เพลง demo 285 MB เป็น .wav ใน `mimiamp/` ของ repo)
  และสตรีมด้วย Range — กิน bandwidth มากสุดของเซิร์ฟเวอร์ · แอป Windows เล่นไฟล์ในเครื่องได้แล้ว (เพิ่มเองทีละไฟล์, `config.json` → `windows.localTracks`) ทางเลือก:
  1. ฝังเพลงในตัวติดตั้ง — ไฟล์ติดตั้งใหญ่ขึ้นเท่าคลัง (ตอนนี้ +285 MB ถ้าไม่แปลงเป็น mp3/opus), เปลี่ยนเพลงต้องออกเวอร์ชันใหม่
  2. โฟลเดอร์ในเครื่อง (เช่น `เพลง\Mimiamp`) ที่แอปสแกนเอง — เพิ่ม/ลบเพลงได้เอง ไม่ต้องผ่านเซิร์ฟเวอร์ (ผู้เขียนแนะนำข้อนี้ + เพลง demo ชุดเล็กเป็น mp3 ในตัวติดตั้ง)
  - ต้องคิดต่อ: คำสั่ง `mimiamp` จาก agent และเพลย์ลิสต์ที่เก็บบนเซิร์ฟเวอร์อ้างถึง track ของคลังเซิร์ฟเวอร์ — ถ้าคลังอยู่ในเครื่อง agent จะไม่เห็นรายชื่อเพลง
    (ต้องให้แอปส่งรายชื่อเพลงในเครื่องขึ้นไป หรือให้ agent สั่งด้วยชื่อ/คำค้นแทน id) และมือถือจะเปิดเพลงในเครื่อง PC ไม่ได้
- เดิม: `release.yml` แจกแอป native แทน Electron ไหม, ผลทดสอบ APK บนมือถือ, คำตอบ Q1–Q12 (`docs/native/README.md`)

## งาน 2026-11-03 รอบที่ 4 (อ่านก่อน) — หน้าตาแบบต้นแบบ Electron + ส่วนที่ขาดของแอป Windows

คำสั่งของเจ้าของโปรเจกต์: ทำส่วนที่ขาดให้จบ (ฟอร์มเฉพาะแทน JSON, workflow ลากวาง + ทดสอบ node, ตัวละคร 2D + VRM 3D, หน้าตาต่อแชต,
ตัวช่วยตั้งค่าทีละขั้น, ธีมสว่าง, Workspace) + **UI แชต / ตั้งค่า / Mimiamp ให้เหมือนตัวต้นแบบ Electron** แล้ว build เพื่อ test
**กติกาเปลี่ยน: ใช้ WebView ได้ถ้าจำเป็น** — ใช้ WebView2 แค่ 3 ที่: เบราว์เซอร์ของ Workspace, ตัวละคร VRM 3D (three-vrm), จอเทอร์มินัล (xterm.js)

- **ทำแล้ว** (รายละเอียด + ไฟล์: ตาราง "รอบที่ 4" ใน `apps/windows/README.md`, CHANGELOG หัวข้อ "the Electron look, the editors and the Workspace"):
  ธีมมืด/สว่าง (`Services/Theme.cs`), หน้ารายการแชตเป็นแผงข้างแบบเว็บ + nav, ตั้งค่า 4 แท็บแบบเว็บ, แชตแบบเว็บ + เวที (ฉากหลัง + ตัวละคร 2D/3D) +
  แผง "ข้อมูล" (สถานะ agent, หน้าตาต่อแชต), Mimiamp สกิน blue edition + visualizer + pan + เพลงในเครื่อง, ฟอร์มย่อย (กล่องเมล) + ผลลัพธ์แบบอ่านได้ (รายงานแพ็ก,
  ผลรัน workflow), workflow editor ลากวาง + ทดสอบ node, ตัวช่วยตั้งค่า 5 ขั้น, หน้าต่าง Workspace (ไฟล์ / เบราว์เซอร์ + วาด / เทอร์มินัล ConPTY)
- ไฟล์ใหม่: `Mimi.App/{Services/Theme.cs, Services/StageData.cs, Controls/{Ui,StageView,VrmView,ResultView,SpecForm}.cs, Views/{ChatView.Stage,SettingsSections,
  WorkflowEditor,SetupWizard,Workspace}.cs, Native/ConPty.cs, Assets/web/{vrm,terminal}.html}`, `Mimi.Core/{Hub/WorkflowDraft.cs, Mimiamp/Spectrum.cs}`,
  `tests/Mimi.Core.Tests/EditorAndLookTests.cs`, `tests/Mimi.App.UiTests/{FeatureTourTests,WindowShot}.cs` · csproj คัดลอก three/three-vrm/xterm จาก
  `node_modules` และ `backgrounds/*.webp` เข้า `Assets/` (ต้อง `npm install` ก่อน build)
- ผลตรวจ: build 0 error, unit test **75/75**, UI test **3/3** (ตัวใหม่: ธีม, หน้าตาแชต + ฉากหลัง, Mimiamp, สร้าง workflow + เพิ่ม node + ทดสอบ node, ตัวช่วยตั้งค่า,
  Workspace จนเทอร์มินัลขึ้น prompt) กับ core ทดสอบ + LLM จำลองในเครื่อง · `dist/win-native/` build ใหม่ทั้ง x64 และ arm64 (zip + setup.exe, unsigned)
  และ UI test 3/3 ผ่านกับ `dist/win-native/Mimi/Mimi.exe` (self-contained Release) ด้วย
- ⚠️ **ยังไม่ได้ลอง**: VRM กับไฟล์ `.vrm` จริง (ไม่มีไฟล์ตัวอย่างในเครื่อง — ตรวจแค่ว่าหน้า three-vrm โหลดได้), ท่า Mixamo ยังไม่เล่น, เบราว์เซอร์ Workspace
  กับเว็บจริง (ไม่ได้เปิดเว็บภายนอกระหว่างทดสอบ), ตัวช่วยตั้งค่ากับผู้ให้บริการจริง (ChatGPT/Claude/API key)
- ยังไม่มี: preview expression ใน workflow editor, แก้โน้ตบนผัง, รูปแกลเลอรี/ภาพสถานการณ์ทับแชต, ฟอร์มย่อยของ preset เครื่องมือ/connection/โปรไฟล์ (ยัง JSON), WNS
- กับดักที่เจอ: `OpacityTransition` กับ `RenderTransform*` บน element เดียวกันไม่ได้ (แอป crash ตอนเริ่ม → ย้าย transform ไปที่ตัวห่อ);
  ConPTY ต้องตั้ง `STARTF_USESTDHANDLES` (ไม่งั้นเมื่อ std handle ของแอปถูก redirect shell จะเขียนไปที่นั่นแทน); `TextBox.TextChanged` ของ WinUI มาแบบ async
  (UI test ต้องรอสักครู่หลังพิมพ์ก่อนกดบันทึก); UIA มองไม่เห็นป้ายข้าง WebView2 บางตัว; เริ่มแอปไม่สำเร็จจะเขียน `start-error.txt` ใน `%LOCALAPPDATA%\Mimi`
- ⚠️ เครื่องนี้มีแอป Mimi ที่ติดตั้งจริงและล็อกอินอยู่ (`%LOCALAPPDATA%\Programs\Mimi`) — ทดสอบด้วย `MIMI_WINDOWS_HOME` เสมอ และ UI test ถ่ายภาพเฉพาะหน้าต่างของแอปทดสอบ
  (PrintWindow) ไม่ถ่ายจอ
- ไม่ได้แตะเซิร์ฟเวอร์ (`packages/`) — ไม่ต้องขึ้น `API_VERSION`

## งาน 2026-11-03 รอบที่ 3 — แอป Windows ให้ครบเท่าแอป Electron

คำสั่งของเจ้าของโปรเจกต์: "เอาให้ครบเหมือนตัวที่เป็น electron … function ทุกอย่างใช้ได้เหมือนกัน UI เหมือนกัน จบแล้วปิดเครื่อง" —
session นี้จบด้วยการสั่งปิดเครื่อง (`shutdown /s /t 120`) หลังเขียนไฟล์นี้; **core ทดสอบ (8787) และ LLM จำลอง (9911) ที่รันไว้ในเครื่องจะหายไป**
(สร้างใหม่ตาม `apps/windows/README.md` หัวข้อ "UI test")

- **ทำแล้ว**: ทุกหน้าของเว็บอยู่ในแอป Windows ผ่านเมนู ☰ — Agent, Hub 10 แท็บ, Workflow, AI Overseer, ตั้งค่า Mimi (3 แท็บ) — ด้วยหน้าจัดการแบบ generic
  (`apps/windows/src/Mimi.Core/Hub/{Entities,Catalog,Lookups}.cs`, `Mimi.App/Views/ManagePage.cs`, `Mimi.App/Controls/{JsonForm,WorkflowGraph}.cs`)
  + แชตที่เหลือ: การ์ด task, แถบ session + มาตรวัด context, อ่านออกเสียง, อีโมจิ, แชตกลุ่ม, ดาวน์โหลด CSV/ลบแชต; Mimiamp เปลี่ยนชื่อ/ส่งออก/นำเข้าเพลย์ลิสต์
- โครงใหม่ใน Core: `MimiSession.Raw` (ทุก frame เป็น JSON), `MimiSession.Ask` (ส่ง frame แล้วรอคำตอบ/error), `UiValue/SetUi` (`ui-set`),
  `MimiApi.SendBody/PostJson`, `ClientFrames.Json` (ตัด field ระดับบนที่เป็น null ทิ้ง)
- กับดักที่เจอ: แก้ของเดิมต้องส่ง `renameFrom` = ชื่อเดิม**เสมอ** (core เช็ก `renameFrom !== name && exists`); WinUI เปิด ContentDialog ได้ทีละอัน
  (`ManagePage.ShowDialog` รอ/ลองใหม่); TextBox แบบอ่านอย่างเดียวหลายบรรทัดไม่ส่งข้อความให้ UI Automation (ใช้ TextBlock ที่เลือกข้อความได้);
  ScrollViewer ของ WinUI 3 เป็น sealed; `MIMI_DEBUG_LOG=<ไฟล์>` เปิด log ขั้นตอนของ dialog ในหน้าจัดการ
- **ยังไม่เหมือน/ยังไม่มี** (ตามจริง): ฟอร์มเป็นแบบทั่วไป (ค่าซับซ้อนแก้เป็น JSON, ผลแสดงเป็น JSON) ไม่ใช่หน้าตาเดียวกับเว็บ; workflow canvas ลากวาง/ทดสอบ node;
  เวทีตัวละคร 2D + VRM 3D + หน้าตาต่อแชต; Workspace; setup wizard แบบทีละขั้น; ธีมสว่าง; Mimiamp pan/visualizer/ไฟล์ในเครื่อง; WNS — รายละเอียด
  `apps/windows/README.md` และตารางท้าย `docs/native/feature-inventory.md`
- ผลตรวจ: build 0 warning (x64 Debug + Release x64/arm64), unit test **66/66**, UI test **2/2** ผ่าน 3 รอบติด
  (ตัวใหม่เปิดทุกหน้าทุกแท็บ, เพิ่ม/แก้/ลบ skill, ติดตั้งแพ็ก → ดูผัง workflow → ถอนแพ็ก); `dist/win-native/` มี zip + setup.exe ทั้ง x64 และ arm64 ของรอบนี้
- ไม่ได้แตะเซิร์ฟเวอร์ (`packages/`) รอบนี้ — `npm test` ไม่ได้รันซ้ำ (ผลล่าสุด 768/768)
- ยังรออยู่เหมือนเดิม: ผลทดสอบ APK บนมือถือ, ตัดสินใจ `release.yml`, คำตอบ Q3 (WNS) และ Q1–Q12
- ถัดไปที่แนะนำ: เปิดแอปด้วยตาบนเครื่องจริงทีละหน้า (ภาพหน้าจอใน UI test ของหน้าจัดการบน VM นี้ออกมาดำ) → ฟอร์มเฉพาะของหน้าที่ใช้บ่อย
  (agent, trigger, กล่องเมล) แทน JSON → workflow canvas → เวทีตัวละคร 2D

## งาน 2026-11-03 รอบที่ 2

- **arm64**: `node scripts/build-win-native.mjs --arch arm64` ผ่าน (exe เป็น ARM64 จริง) — ไม่มี node.exe arm64 ในชุด (PC agent ใช้ node ใน PATH),
  ยังไม่ได้รันบนเครื่อง arm64 · ⚠️ สคริปต์ล้าง `dist/win-native/` ทุกครั้ง: build arm64 แล้ว x64 ต้องเก็บไฟล์ของ arch แรกไว้ก่อน
  (ตอนนี้ใน `dist/win-native/` มีทั้ง x64 และ arm64 zip + setup.exe ที่รวมงานรอบนี้แล้ว)
- **Phase 6 ชุดแรกบน Windows = ฟีเจอร์แชตเฟส A ที่ขาด** (เลือกก่อน Hub เพราะ feature-inventory จัดเป็น "ต้องมีก่อนปล่อย"):
  เมนูข้อความ (ถูกใจ/รีแอ็กชัน/ตอบกลับ/ส่งต่อ/คัดลอก/ปักหมุด/rewind), แถบหมุด, ค้นหา (Ctrl+K), กล่องแจ้งเตือน (กระดิ่ง)
  - โค้ด: `apps/windows/src/Mimi.Core/{Protocol/Models.cs, Protocol/Frames.cs, Protocol/MessageFormat.cs (Highlight), Chat/ChatTimeline.cs (Pins, Latest),
    ViewModels/ChatViewModel.cs, ViewModels/SearchViewModel.cs, ViewModels/InboxViewModel.cs}`,
    `apps/windows/src/Mimi.App/{Views/ChatView.*, Views/SearchView.*, Views/InboxView.*, Controls/HighlightText.cs, MainWindow.*, App.xaml.cs}`
  - ไม่ได้แตะเซิร์ฟเวอร์ (ใช้ frame ที่มีอยู่แล้ว) จึงไม่ต้องขึ้น `API_VERSION`
  - ผลตรวจ: build 0 warning, unit test **59/59** (5 รอบ), UI test 1/1 (เพิ่มขั้นปักหมุด/ตอบกลับ/ค้นหา/เลิกปักหมุด/กล่องแจ้งเตือน) กับ core ทดสอบในเครื่อง
  - สถานะทำแล้ว/เหลือต่อฟีเจอร์: ตารางท้าย `docs/native/feature-inventory.md`; สิ่งที่ยังไม่ได้ทดสอบมือ: `apps/windows/README.md`
- ชุดถัดไปที่แนะนำ (Windows): การ์ดงาน #10 + session #14 → TTS #20 → Overseer #31 → แชตกลุ่ม #16 → แล้วจึง Hub/ตั้งค่า (เฟส B)
- ยังรออยู่เหมือนเดิม: ผลทดสอบ APK บนมือถือ, ตัดสินใจ `release.yml`, คำตอบ Q3 (WNS)

## งาน 2026-11-03 บนเครื่อง Windows

- เครื่องนี้: Windows 11 x64, Node 24.18 — เครื่องมืออยู่ที่ `P:\tools\` (ไม่ได้ติดตั้งลงระบบ):
  JDK `P:\tools\jdk-17.0.20.1+1`, Android SDK `P:\tools\android-sdk` (platform 35/36, build-tools 35, platform-tools; `cmdline-tools\latest`
  ถูกแทนด้วยเวอร์ชันใหม่ 2026-11-02), Gradle home `P:\tools\gradle-home`, .NET 10 SDK `P:\tools\dotnet`, NuGet cache `P:\tools\nuget-packages`, NSIS `P:\tools\nsis-3.10`
  — ไม่มี Hyper-V/WHPX จึงไม่มี emulator
- `node_modules` ที่คัดลอกมาจาก Mac ใช้ไม่ได้ (workspace link เป็นโฟลเดอร์จริง → Node ไม่ strip type) — ลบแล้ว `npm install` ใหม่
  (`better-sqlite3`/`node-pty` install script ถูก allowScripts บล็อก แต่ better-sqlite3 มี prebuild win32-x64 อยู่แล้ว)
- เซิร์ฟเวอร์: typecheck ผ่าน, **`npm test` 768/768 ผ่าน** (ไม่มี skip บน Windows)
- **Phase 2 (Android)**: `:core:model:test testDebugUnitTest assembleDebug` ผ่านบน Windows (unit test 21/21) —
  ทำ APK debug ที่ชี้ `http://192.168.0.119:8787` ไว้ที่ `dist/android/Mimi-p2test-debug.apk` ให้เจ้าของโปรเจกต์ทดสอบบนมือถือจริง
  (ไม่มี emulator) กับ core ทดสอบ + LLM จำลองบนเครื่องนี้ — **ผลทดสอบบนมือถือยังไม่ได้รับ** เกณฑ์ "เสร็จ" ของ Phase 2 ยังเปิดอยู่
  ```powershell
  $env:JAVA_HOME="P:\tools\jdk-17.0.20.1+1"; $env:GRADLE_USER_HOME="P:\tools\gradle-home"; cd android; .\gradlew.bat "-PmimiHost=http://<IP>:8787" assembleDebug
  ```
- **Phase 3/4 ข้าม** (ต้องใช้ Mac) — ตามที่เจ้าของโปรเจกต์สั่ง "test p2 แล้วไป p5"
- **Phase 5 (Windows native) — MVP เสร็จ**: `apps/windows/` — WinUI 3 (Windows App SDK 2.6.4) + .NET 10 ไม่มี WebView;
  ดู [`apps/windows/README.md`](apps/windows/README.md) (ขอบเขต, เหตุผลที่เลือก, สถานะ, สิ่งที่ยังไม่ทำ/ไม่ได้ทดสอบ)
  - ผลตรวจ: build ผ่าน (0 warning), unit test 52 ตัวผ่าน (รัน 10 รอบไม่ล้ม), UI test (FlaUI) ล็อกอิน → แชตใหม่ → คำตอบ stream ครบ →
    Mimiamp เล่นเพลง (นาฬิกาเดิน) → ออกจากระบบ (token หาย) ผ่านทั้ง Debug และ Release self-contained
  - แจกจ่าย: `node scripts/build-win-native.mjs` → `dist/win-native/Mimi/`, `Mimi-0.8.1-prototype-win-x64.zip` (131 MB),
    `Mimi-0.8.1-prototype-win-x64-setup.exe` (88 MB, NSIS) — **ยังไม่ได้ลองติดตั้ง setup.exe จริง**, unsigned
  - `release.yml` ยังไม่เปลี่ยน (ยังแจก Electron; ชื่อ zip ชนกัน ต้องเลือกตัวใดตัวหนึ่ง)
  - ไฟล์ใหม่นอก `apps/windows/`: `scripts/build-win-native.mjs`, `scripts/windows-icons.mjs`; แก้ `.gitignore`, `CHANGELOG.md`,
    `docs/native/{README,windows-stack,feature-inventory}.md`, `android/README.md`
  - กับดักที่เจอ (แก้แล้ว): CommunityToolkit.Mvvm 8.4 โหลด generator ซ้ำกับ SDK 10 → `apps/windows/Directory.Build.targets` ตัดให้เหลือ roslyn5.0;
    `EnableMsixTooling=false` ทำให้ publish ไม่มี `Mimi.pri` → แอป crash `0xC000027B` ตอนเปิด (ต้องเป็น `true` แม้ไม่ใช่ MSIX);
    build Debug เป็น framework-dependent ต้องตั้ง `DOTNET_ROOT=P:\tools\dotnet` ก่อนเปิด exe
- ⚠️ เครื่องนี้มีแอป Electron ที่ล็อกอินอยู่จริงที่ `%APPDATA%\Mimi` (มี session.bin) — ทดสอบแอป native ให้ตั้ง `MIMI_WINDOWS_HOME`
  เป็นโฟลเดอร์อื่นเสมอ (UI test ตั้งให้เอง และปิด PC agent ใน config ทดสอบ) และ**อย่า**เปิดแอป native แบบไม่ตั้งตัวแปรนี้บนเครื่องนี้
- ยังไม่มี git ในโฟลเดอร์นี้ — ไม่มีอะไรถูก commit

### สภาพแวดล้อมทดสอบที่รันอยู่ (ชั่วคราว หายเมื่อปิด session)

- core ทดสอบ `0.0.0.0:8787` (LAN `http://192.168.0.119:8787`) + LLM จำลอง `127.0.0.1:9911` — ข้อมูลอยู่ในโฟลเดอร์ scratchpad ของ session
  (`...\scratchpad\mimi-test\`: `mimi.json`, `user/agents/mimi/agent.md`, `test-token.txt`, `run-core.ps1`, `ws-smoke.mjs`) ไม่ใช่ `user/` จริง
- token ทดสอบอยู่ใน `test-token.txt` (31 ตัว, core เตือนว่าสั้นกว่า 32 — ตั้งใจให้พิมพ์บนมือถือได้ ใช้กับข้อมูลทดสอบเท่านั้น)
- สร้างใหม่ได้ตาม `apps/windows/README.md` หัวข้อ "UI test" (LLM จำลองอยู่ที่ `apps/windows/tests/tools/mock-llm.cjs`) — firewall ของ Windows
  อนุญาต Node บน Private network แล้ว มือถือจึงต่อเข้ามาได้

### กำลังรอ

- **ผลทดสอบ APK บนมือถือจริงจากเจ้าของโปรเจกต์** (เริ่มทดสอบ 2026-11-03): ล็อกอินด้วย token → แชต streaming → Mimiamp เล่นต่อเมื่อปิดจอ
  → ถ้าผ่าน: อัปเดต "สถานะ Phase 2" ใน `android/README.md` + `docs/native/README.md`; ถ้ามีปัญหา: แก้ใน `android/` แล้ว build APK ใหม่ (คำสั่งด้านบน)

### งานถัดไปของ Phase 5 (เรียงตามความสำคัญ)

1. ทดสอบมือ: ติดตั้ง `setup.exe` (ทับแอป Electron ในโฟลเดอร์เดิม — ระวัง session จริง), ถาด/เมนู, toast + คลิกเปิดแชต, ปุ่มมีเดีย/SMTC,
   ไมค์, แนบไฟล์/ลากวาง, การ์ดขออนุญาตกับเครื่องมือจริง, PC agent + กล่อง consent, ล็อกอัตโนมัติ, เปิดตอนเข้าสู่ระบบ, gateway + 2FA จริง
2. ตัดสินใจ `release.yml`: แจกแอป native แทน Electron ไหม (ถ้าใช่ แทนขั้น `build:win` ด้วย setup-dotnet 10 + `build-win-native.mjs`)
3. WNS (ต้อง sparse package + Azure app + ตัวส่งใน `packages/core/src/notify/native-push.ts`) — คำถาม Q3 ยังไม่มีคำตอบ
4. build arm64, ทดสอบ Windows 10
5. Phase 6 ฟีเจอร์ที่เหลือ (Hub, ตั้งค่า, ค้นหา, pin/react/reply, TTS ฯลฯ) ตาม `docs/native/feature-inventory.md`

## สถานะ (2026-11-02, เครื่องเดิม)

- เวอร์ชันใน `package.json` **0.8.1-prototype** · DB schema ล่าสุด **version 24** (`024-native-push.sql`)
- **โฟลเดอร์นี้ไม่มี `.git`** (สำเนาที่ทำงานอยู่ไม่ใช่ git repo) — งานตั้งแต่ 2026-11-02 ยังไม่ถูก commit ที่ไหนเลย
  ตอนย้ายเครื่องต้อง **คัดลอกทั้งโฟลเดอร์** (หรือคัดลอกทับลงใน clone ของ repo แล้ว commit) ไม่อย่างนั้นงานหาย
- ข้อมูลในส่วน "ทำเสร็จแล้ว / 0.7.9" ด้านล่างเป็นของ 2026-11-01 (อ้าง commit/branch ของเครื่องเดิม) — ตรวจกับ repo จริงอีกครั้ง
- งานใหม่ 2026-11-02: **แอป native** (เลิกครอบเว็บ) — Phase 0 สเปก, Phase 1 เซิร์ฟเวอร์, Phase 2 Android (รายละเอียดข้อถัดไป)
- เทสต์ล่าสุด (2026-11-02): typecheck ผ่าน; `npm test` **759 pass / 2 fail / 7 skipped (768)** — 2 ตัวที่ fail
  (`connector-performance` 100-node ≤5 s และ `pc-stdin` packaged layout ≤8 s) เป็นเรื่องเวลาเพราะเครื่องโหลดหนัก
  ทั้งคู่ fail กับโค้ด **ก่อน** แก้ด้วยเมื่อโหลดเท่ากัน (ทดสอบเทียบแล้ว) — บนเครื่องใหม่ที่ว่าง ควรรันซ้ำให้ผ่านครบ
- Android: build ผ่าน, unit test 21 ตัวผ่าน; **ยังไม่ได้ทดสอบ flow เต็มบน emulator** (emulator ค้างเพราะเครื่องเดิมโหลด 40–130 และ RAM หมด)
- สำเนาก่อนแก้: `_old/2026-11-02-before-native/` (server ก่อน Phase 1 + แอป Android WebView เดิม; อยู่ใน `.gitignore`)

## แอป native (2026-11-02)

เป้าหมาย: แอป **native แท้ ไม่ใช้ WebView** ทุกแพลตฟอร์ม เซิร์ฟเวอร์ทำหน้าที่ประมวลผล เก็บข้อมูล และ sync เท่านั้น
prompt ของแต่ละเฟสอยู่ที่ `docs/native-phase0-prompt.md` และ `docs/native-phases-prompts.md`
ลำดับ: 0 สเปก → 1 เซิร์ฟเวอร์ → 2 Android → 3 Mac → 4 iOS → 5 Windows → 6 ฟีเจอร์หนัก → 7 ปิดงาน

### Phase 0 — สเปก API (เสร็จ)

- `docs/native/` 10 ไฟล์: `README.md` (สารบัญ + คำถาม Q1–Q12 + ลำดับเฟส), `api-contract.md`, `realtime.md`,
  `auth-and-session.md`, `feature-inventory.md` (56 ฟีเจอร์ แบ่งเฟส A/B/C), `media.md`, `push-and-background.md`,
  `server-gaps.md` (มีสถานะ แก้แล้ว/เหลือ ทุกข้อ), `windows-stack.md` (แนะนำ WinUI 3 + C#), `api-versioning.md`
- ทุกข้ออ้าง `ไฟล์:บรรทัด` ของโค้ดก่อน Phase 1 (บรรทัดอาจเลื่อนไปเล็กน้อยหลังแก้) ส่วนที่เพิ่มใน Phase 1 มีป้าย **[api 1]**
- **คำถาม Q1–Q12 ใน `docs/native/README.md` ยังไม่มีใครตอบ** — สำคัญสุด: Q3 (กุญแจ FCM/APNs อยู่ที่ไหน),
  Q4 (ข้อความผ่าน Google/Apple ได้ไหม; ตอนนี้ค่าเริ่มต้นคือไม่ส่งข้อความจริง), Q9 (ช่องทางแจกจ่าย), Q2 (โหมด token เดียว)

### Phase 1 — เซิร์ฟเวอร์ (เสร็จ, client API 1)

รายละเอียดใน `CHANGELOG.md` (Unreleased → "Native clients, Phase 1") และ `docs/native/server-gaps.md`

- เช็กเวอร์ชัน: `API_VERSION` / `MIN_CLIENT_API` / close `4426` ใน `packages/shared/src/protocol.ts`; `/health` + `welcome` มี `api`,
  header `x-mimi-api`, `hello.client`; นโยบายใน `docs/native/api-versioning.md`
- Push native: `packages/core/src/notify/native-push.ts` (FCM HTTP v1 + APNs HTTP/2, payload `minimal` เป็นค่าเริ่มต้น),
  ตาราง `native_push_tokens` (`db/024-native-push.sql`), WS `native-push-register/unregister`, `POST /api/push/register|unregister`
  — env: `MIMI_FCM_SERVICE_ACCOUNT`, `MIMI_APNS_KEY` / `_KEY_ID` / `_TEAM_ID` / `_TOPIC`, `MIMI_NATIVE_PUSH_CONTENT`
- แชต: frame `chat-turn-messages` + `chat-open {afterId}` (`packages/core/src/server/chat-api.ts`)
- สื่อ: Range ของ `/api/files/:id` และ `/api/mimiamp/youtube/:id/audio`; gateway ส่ง `/mimiamp/*` ที่มี Bearer ไป core ของคนนั้น;
  เว็บในโหมด gateway โหลดเพลงด้วย token (`feature-mimiamp.js` `gatewayFileUrl`)
- **เพลงออกจาก Docker image แล้ว** (`Dockerfile`, `.dockerignore`) — อยู่ใน `<user>/mimiamp` บน volume, อัปโหลดด้วย
  `POST /api/mimiamp/files?name=` หรือ `railway volume files upload` (`docs/hosting.md` "เพลงของ Mimiamp บนเซิร์ฟเวอร์")
  ⚠️ ก่อน deploy ครั้งถัดไปต้องอัปโหลดเพลงในโฟลเดอร์ `mimiamp/` ขึ้น volume ไม่อย่างนั้นบน Railway เหลือแค่เพลง demo
- `MIMI_SERVE_WEB=0` (core + gateway), `GET /api/notifications?afterId=`, `POST /api/permissions/:id`, `POST /api/approvals/:id`,
  `E-PROTOCOL` + `error.requestType`, ชนิด Mimiamp/widget ย้ายไป `packages/shared/src/mimiamp.ts`
- เทสต์ใหม่ `packages/core/src/test/native-clients.test.ts` (12 ตัว รวม FCM/APNs กับบริการจำลอง); แก้เทสต์ที่ผูก schema 23 → 24
  และรูป `/health` (`db`, `chat-media`, `gateway`, `server` tests)
- ยังเหลือ: WNS (Windows), relay push ผ่าน gateway, ทดสอบ FCM/APNs กับ Google/Apple จริง, ข้อ P2/P3 ใน `server-gaps.md`
  (reqId กลาง, device token ของโหมด core, ฯลฯ)

### Phase 2 — Android (โค้ดครบ MVP, ยังไม่ผ่านเกณฑ์ "เสร็จ")

รายละเอียดใน `android/README.md` (หัวข้อ "สถานะ Phase 2")

- `android/` เขียนใหม่ทั้งหมด: Kotlin + Compose + Material 3, MVVM + Hilt + Coroutines/Flow, Retrofit + OkHttp WebSocket, Room cache,
  token ใน EncryptedSharedPreferences — 7 module: `app`, `core:{model,data,ui}`, `feature:{auth,chat,mimiamp}`
- Gradle wrapper 8.13, AGP 8.7.3, Kotlin 2.0.21, compileSdk/targetSdk 35, minSdk 23; package `app.mimi.android` (ติดตั้งทับแอปเดิมได้ถ้าเซ็นด้วยกุญแจเดิม)
- MVP: เชื่อมต่อ/ล็อกอิน (core token หรือ gateway + 2FA) + เช็กเวอร์ชัน, รายการแชต, แชต streaming (เครื่องมือ, การ์ดขออนุญาต,
  อนุมัติ, รูป, ไฟล์แนบ, ข้อความเสียง WAV), Mimiamp (Media3 + MediaSession เล่นพื้นหลัง, เพลย์ลิสต์, YouTube, shuffle/repeat,
  EQ 10 แบนด์, คำสั่งจาก agent), FCM (เมื่อใส่ `-PfcmProjectId/AppId/ApiKey/SenderId`) + poll ทุก 15 นาที, widget, ตัวเช็กอัปเดตจาก GitHub
- `.github/workflows/release.yml` job Android ใช้ `./gradlew` + Firebase ids จาก repository variables (ไม่บังคับ)
- **ยังไม่ได้ทดสอบ**: ล็อกอิน → แชต → เล่นเพลงในพื้นหลัง บน emulator, `connectedDebugAndroidTest` (Compose UI test เขียนแล้ว),
  FCM จริง, widget, EQ บนเครื่องจริง, ติดตั้งทับแอป WebView ที่เซ็นด้วยกุญแจจริง
- ไม่มีในแอป (ใช้เว็บไปก่อน): Hub, Agent, ตั้งค่า, workflow, trigger, คลังความรู้, ค้นหา, pin/react/reply/rewind, อ่านออกเสียง, ตัวละคร/VRM

## ทำเสร็จแล้ว (ก่อน 2026-11-02)

### 0.7.9 (commits `b8cd476` → `d722831`)

- **Setup wizard** — เปิดอัตโนมัติเมื่อเริ่มครั้งแรกแล้วยังแชตไม่ได้: ผู้ให้บริการ (Claude plan,
  ChatGPT plan หรือ API key + โมเดลหลัก) → starter agent (เลขาส่วนตัว / นักค้นคว้า /
  ผู้ช่วยจัดการเครื่อง / ผู้ช่วยเขียนโค้ด) → โฟลเดอร์ที่อนุญาต → PC agent → ทดสอบแชต
  - ใช้ message ปกติ (`provider-connect`, `settings-save`, `agent-save`, `chat-create`)
    จึงได้ผลเหมือนตั้งค่าเองทุกอย่าง; `mimi.setupDone` ถูก sync ข้ามอุปกรณ์
  - เปิดใหม่ได้ที่ปุ่ม **ตัวช่วยตั้งค่า** ในหน้า Settings; preset ที่อ่านเว็บ/อีเมลไม่มี shell
  - โค้ด: `packages/core/src/server/web/feature-setup.js`,
    `packages/core/src/agents/presets.ts`
- **OpenAPI import ในแอป** — Hub → Node & Tools → **+ นำเข้า OpenAPI**
  - preview ก่อน ไม่เขียนอะไร; ยืนยันแล้วเก็บที่ `user/connectors/imported/<key>.json`
    และเพิ่ม tools ทันทีโดยไม่ต้องรีสตาร์ท; แก้ทับ/ลบได้
  - JSON เท่านั้น (2 MB), server ต้องเป็น https และไม่ใช่ LAN/local,
    สูงสุด 50 imported connectors / 200 operations ต่อ connector
  - operation ที่นำเข้าเป็น `untrustedInput` ทั้งหมด, risk ตาม method, เพิ่ม trigger ไม่ได้,
    ใช้ absolute URL หรือยืม Google token ไม่ได้
  - derive pagination จากชื่อ param/response ที่พบบ่อย (page + size, cursor/pageToken + next)
    และอ่าน `x-mimi-rate-limit` (requests, perMs, burst); trigger และ `itemsPath` นอก
    `x-mimi-items-path` ยังไม่ derive
  - โค้ด: `packages/core/src/connectors/{openapi,imported}.ts`,
    `packages/core/src/server/web/feature-tools.js`, `docs/connectors/openapi-import.md`
- **Accounts gateway: session maximum age + 2FA** —
  - session หมดอายุ `MIMI_SESSION_MAX_DAYS` (ค่าเริ่มต้น 90) หลังล็อกอิน แม้ใช้งานต่อเนื่อง
  - TOTP ต่อบัญชี (RFC 6238, 6 หลัก, 30 วินาที, รับ clock drift ±1 step):
    ตั้งใน Settings → โปรไฟล์ของฉัน (เฉพาะโหมด gateway), secret เข้ารหัสด้วย
    `MIMI_GATEWAY_SECRET`, รหัสใช้ได้ครั้งเดียว (`totp_last_step`), รหัสผิดนับรวมกับ limiter
  - recovery codes 10 รหัสตอนเปิด 2FA (80 บิต, SHA-256, แสดงครั้งเดียว, ใช้ได้คนละครั้ง;
    สร้างชุดใหม่ได้ด้วยรหัสผ่าน) และหน้าเปลี่ยนรหัสผ่านเอง (ออกจากระบบเครื่องอื่น)
  - admin ปิดให้ด้วย `node packages/core/src/cli/accounts.ts 2fa-reset <ชื่อ>` (ออกจากระบบทุกเครื่อง)
  - แจ้งเตือนอุปกรณ์อื่นที่เปิดอยู่เมื่อมี session ใหม่ (`security-alert`)
  - โค้ด: `packages/core/src/gateway/{accounts,totp,gateway}.ts`,
    `packages/core/src/server/web/app.js` (`twoFactorPanel`, `passwordPanel`)
- **Cloudflare tunnel** — Settings → แอปและระบบ → **เข้าจากอินเทอร์เน็ต (Cloudflare Tunnel)**
  - เรียก `cloudflared tunnel --url http://127.0.0.1:<port>`; หา binary จาก PATH,
    โฟลเดอร์ติดตั้งปกติ หรือ `MIMI_CLOUDFLARED`
  - URL เป็น `https://<random>.trycloudflare.com` และ **เปลี่ยนทุกครั้งที่เริ่ม**;
    ใช้กับ webhook และ calendar push อัตโนมัติเมื่อยังไม่ได้ตั้ง public URL
  - ปฏิเสธเมื่อ core มี public address อยู่แล้ว หรือ `MIMI_TOKEN` สั้นกว่า 16 ตัว;
    ระหว่างเปิด tunnel เชื่อม ChatGPT plan ไม่ได้; limiter นับ `cf-connecting-ip`;
    cloudflared ไม่ได้รับ secret ใน environment
  - named tunnel: ตั้ง `MIMI_CLOUDFLARED_TUNNEL` + `_URL` หรือ `_CONFIG` (อ่าน hostname
    จาก ingress) → URL คงที่ และเริ่มเองตอนเปิด core เว้น `MIMI_CLOUDFLARED_AUTOSTART=0`
  - ไม่ได้ bundle cloudflared (ผู้ใช้ต้องติดตั้งเอง) และไม่มี UI สร้าง tunnel ใน Cloudflare
  - โค้ด: `packages/core/src/app/tunnel.ts`, `packages/shared/src/protocol.ts`,
    `packages/core/src/server/web/app.js` (`tunnelPanel`)
- **Signed builds + checked updates** — `scripts/signing.mjs` และ `release.yml`
  - Windows Authenticode (`WIN_CSC_*`, signtool), macOS Developer ID + hardened runtime
    (`APPLE_SIGN_IDENTITY`), notarize (`APPLE_ID`, `APPLE_APP_PASSWORD`, `APPLE_TEAM_ID`)
  - ทุก release มี `SHA256SUMS.txt`; updater ตรวจขนาด + SHA-256 และถ้าแอปเดิมลงนามแล้ว
    ตัวใหม่ต้องลงนามโดย publisher เดียวกัน (Authenticode subject / Team ID)
  - **ยังไม่ได้ตั้ง certificate/secrets จริง** จึงยังได้ build แบบ unsigned (Windows) /
    ad hoc (macOS)
  - Electron fuses ตั้งก่อนลงนาม (`scripts/fuses.mjs`): RunAsNode เปิด, NODE_OPTIONS/CLI inspect ปิด
  - โค้ด: `scripts/signing.mjs`, `scripts/fuses.mjs`, `scripts/build-{mac,win}.mjs`,
    `packages/desktop/updater.cjs`, `.github/workflows/release.yml`
- **Packs** — Hub → แพ็ก; ชุด agent + OpenAPI connector + workflow พร้อม credential checklist
  - 3 แพ็กในเครื่อง: `morning-brief` (Open-Meteo), `fx-watch` (Frankfurter),
    `mail-digest` (Gmail) — สองตัวแรกไม่ต้องใช้คีย์
  - preview ไม่เปลี่ยนอะไร; ติดตั้งตามลำดับ connector → agent → workflow;
    workflow ถูกบันทึกแบบปิดทุกตัว; ชื่อซ้ำไม่ทับ; บันทึกสถานะที่ `user/packs/<id>.json`
  - รับไฟล์แพ็ก `format: 1` (JSON ≤ 4 MB, agent ≤ 8, connector ≤ 8, workflow ≤ 20)
  - **ถอนการติดตั้งได้แล้ว** (working tree): preview ก่อนลบ, ลบเฉพาะของที่แพ็กสร้างและยังมีอยู่,
    เก็บของที่ workflow/agent อื่นใช้; record เก่าที่ไม่มีข้อมูล ownership ลบได้แต่ของยังอยู่
  - remote catalog ผ่าน `MIMI_PACK_CATALOG_URL` (https, 5 วินาที, 4 MB, ตรวจทุกแพ็ก,
    ไม่มีลายเซ็น); catalog ในเครื่องยังเป็น 3 แพ็ก
  - โค้ด: `packages/core/src/packs/{packs,catalog}.ts`,
    `packages/core/src/server/web/feature-packs.js`, `docs/packs.md`

### ก่อนหน้า (0.7.8 และเก่ากว่า)

- MCP: stdio, Streamable HTTP, HTTP+SSE; `mcp_<server>_<tool>`; `{{secret.NAME}}`;
  health check ทุก 15 นาที; reconnect + backoff 1s → 60s สูงสุด 5 ครั้ง
- Per-agent permission matrix (`permissions` ใน `agent.md`), approval แบบ
  once/task/session/always, always grants แยกตาม agent, grant เก่าแบบ flat list
- Coding tools: `grep`, multi-file `apply_patch`, `git_status/diff/log/commit`,
  background `run_shell` + `shell_output/shell_stop`, rewind รองรับ `apply_patch`,
  project allowlist (core narrowing, PC agent intersect)
- Secret safety: redact ค่า vault จริงจาก run history/debug/error; `git_commit`
  ปฏิเสธไฟล์ secret เว้น `allow_secrets: true`
- Subagent (`send_to` cap, `send_agents` ≤ 8), plan/todo tools, `lazy_tools` + `tool_search`
- Custom node `custom:<name>` หลาย output; workflow nodes `assert`, `debug`,
  `json_schema`, `mcp`, `agent_call`, `notify`; `$secret.NAME` ในทุก expression
- Overseer ชั้น 1: machine/web tools, mail/notify, trigger control, vault, OAuth,
  workflow enable/disable, self-edit (สร้าง/เปลี่ยนชื่อไม่ได้)
- Layer 2: in-place PDF/image/media (temp + rename, backup), `install_app` ผ่าน
  winget/brew/choco/scoop/apt, `statement_read` (CSV/TSV/OFX/QFX/QIF), Stripe
  payment/refund พร้อม `confirmPhrase` + `alwaysAsk`, `browser_fill_secret`
- Realtime calendar sync Google/Microsoft: watch/subscription, sync token/delta link,
  `GET/POST /api/calendar/push/<token>`, gateway `/h/<id>`, trigger `calendar`,
  dedupe + lock, poll ทุก 15 นาทีเป็น safety net, ปิดด้วย `MIMI_CALENDAR_SYNC=0`
  - Google watch ปฏิทินที่เลือก (ค่าเริ่มต้น primary); Graph ใช้ `/me/events`
    หรือ `/me/calendars/<id>/events` ตามที่เลือก
- Integrations: Google Calendar update/delete, Drive upload/share/metadata,
  Contacts (Google/Outlook), OneDrive upload, PDF merge/split/delete/rotate,
  image crop/rotate, video merge, subtitle (soft/burn), extract audio
- Packaging: `pdf-lib` เป็น dependency ของ `@mimi/pc-agent`;
  `scripts/pack-pc-agent.mjs` คัดลอก zod/pdf-lib/pako/tslib/@pdf-lib;
  build-win/build-mac/test `pc-stdin` ใช้ตัวเดียวกัน

## ไฟล์สำคัญ

- แอป native — สเปก: `docs/native/*`; โปรโตคอล/เวอร์ชัน: `packages/shared/src/{protocol,mimiamp}.ts`;
  push native: `packages/core/src/notify/{native-push,notifications}.ts`; เทสต์: `packages/core/src/test/native-clients.test.ts`;
  แอป Android: `android/` (อ่าน `android/README.md`)
- Setup wizard: `packages/core/src/server/web/feature-setup.js`,
  `packages/core/src/agents/presets.ts`
- Packs: `packages/core/src/packs/{packs,catalog}.ts`,
  `packages/core/src/server/web/feature-packs.js`, `docs/packs.md`
- OpenAPI import: `packages/core/src/connectors/{openapi,imported}.ts`,
  `packages/core/src/server/web/feature-tools.js`, `docs/connectors/openapi-import.md`
- Tunnel: `packages/core/src/app/tunnel.ts`, `packages/shared/src/protocol.ts`,
  `packages/core/src/core.ts` (calendar follow), `packages/core/src/server/web/app.js`
- Signing/update: `scripts/signing.mjs`, `scripts/fuses.mjs`, `scripts/build-{mac,win}.mjs`,
  `packages/desktop/updater.cjs`, `.github/workflows/release.yml`, `docs/admin.md`
- Gateway/2FA: `packages/core/src/gateway/{accounts,totp,main,gateway}.ts`,
  `packages/core/src/cli/accounts.ts`, `packages/core/src/server/web/app.js`
- Calendar sync: `packages/core/src/calendar/{sync,api,push}.ts`,
  `packages/core/src/server/server.ts` (push route/listeners),
  `packages/core/src/gateway/gateway.ts` (`/h` route),
  `packages/core/src/workflows/runner.ts` (calendar trigger items),
  `packages/shared/src/calendar.ts`
- MCP: `packages/pc-agent/src/mcp/client.ts`, `packages/core/src/mcp/hub.ts`
- Permissions: `packages/core/src/permissions/gate.ts`,
  `packages/core/src/loop/agent-loop.ts`, `packages/core/src/tasks/runner.ts`,
  `packages/core/src/workflows/runner.ts`
- Agent flags: `packages/core/src/agents/loader.ts`
- Coding tools: `packages/pc-agent/src/tools/{search,patch,git,background,run-shell}.ts`
- In-place output: `packages/pc-agent/src/tools/output-target.ts`
- Apps: `packages/pc-agent/src/tools/apps.ts`
- Statements: `packages/pc-agent/src/tools/statement.ts`
- Vault fills: `packages/pc-agent/src/tools/secret-fill.ts`,
  `packages/core/src/tools/browser-secret-tools.ts`,
  `packages/pc-agent/src/tools/browser/session.ts`
- Payment guard: `packages/core/src/connectors/{runtime,tool-adapter,registry}.ts`,
  `packages/core/src/connectors/services/stripe.ts`
- PDF/media editing: `packages/pc-agent/src/tools/{pdf,media}.ts`
- Drive/contacts: `packages/core/src/google/{tools,sheets}.ts`,
  `packages/core/src/microsoft/tools.ts`
- Lazy tools: `packages/core/src/tools/tool-search.ts`
- Plan/todo: `packages/core/src/chat/plan-tools.ts`
- Workflow runner: `packages/core/src/workflows/runner.ts`
- Run history/redaction: `packages/core/src/workflows/{run-history,redact}.ts`
- Workflow authoring: `packages/core/src/workflows/author-tools.ts`
- Custom nodes: `packages/core/src/workflows/custom-nodes.ts`
- Overseer: `packages/core/src/overseer/{tools,diagnostics,versions}.ts`
- Tool log: `packages/core/src/usage/logger.ts`, `packages/core/src/db/023-tool-calls.sql`
- Google/Microsoft APIs: `packages/core/src/google/{auth,tools,sheets}.ts`,
  `packages/core/src/microsoft/{auth,tools,drive}.ts`
- UI: `packages/core/src/server/web/app.js`, `feature-tools.js`, `feature-agent-tools.js`

## งานที่เหลือ

### ฟีเจอร์/ขอบเขตที่ยังขาด (ตรวจจากโค้ด 2026-11-01)

- **Packs**: remote catalog ผ่าน `MIMI_PACK_CATALOG_URL` มีแล้ว (working tree) แต่ยังไม่มี
  ลายเซ็น/central marketplace — ต้องเลือก URL ที่ไว้ใจ; catalog ในเครื่องยังเป็น 3 แพ็ก
- **TOTP**: recovery codes, หน้าเปลี่ยนรหัสผ่าน และแจ้งเตือนอุปกรณ์อื่นเมื่อมีล็อกอินใหม่มีแล้ว
  (working tree); ยังไม่มีประวัติ/อีเมลแจ้งเตือนสำหรับอุปกรณ์ที่ปิดอยู่
- **Tunnel**: quick tunnel ยังเป็นค่าเริ่มต้น (URL เปลี่ยนทุกครั้ง); named tunnel
  ใช้ได้ผ่าน `MIMI_CLOUDFLARED_TUNNEL` + `_URL`/`_CONFIG` และเริ่มเองได้
  (working tree) — แต่ยังไม่มี UI สร้าง/ล็อกอิน Cloudflare และต้องติดตั้ง cloudflared เอง
- **Signing**: โค้ด/runtime พร้อม (`scripts/signing.mjs`, `release.yml`, `SHA256SUMS.txt`,
  publisher check) และ Electron fuses ตั้งแล้ว (`scripts/fuses.mjs`) แต่ยังไม่ได้ตั้ง
  certificate/secrets จริง; build ที่ปล่อยจึงยัง unsigned/ad hoc
- **OpenAPI import**: JSON only (แอป), 2 MB, 50 connectors / 200 operations;
  pagination (page/cursor/nextPageToken) และ `x-mimi-rate-limit` ทำแล้ว (working tree);
  ยังไม่ derive triggers และ `itemsPath` นอก `x-mimi-items-path`; operation ที่ import
  เป็น untrusted และใช้ร่วมกับ shell ไม่ได้
- **Calendar**: ทั้ง Google และ Microsoft เลือกปฏิทินได้แล้ว (working tree: list/พิมพ์ id,
  Microsoft มีตัวเลือก "ทุกปฏิทิน"; เปลี่ยนแล้วหยุด subscription/channel เก่าและเริ่ม baseline ใหม่)
  — Graph lifecycle notifications ทำแล้ว (`subscriptionRemoved` สร้างใหม่, `missed` ทำให้ sync,
  `reauthorizationRequired` แจ้งให้ reconnect)
- **Strategic (ตั้งใจยังไม่ทำ)**: RBAC/SSO/audit retention, voice realtime,
  IDE extension/repo index, local model runtime (iOS native อยู่ในแผนแอป native แล้ว: Phase 4)

### การตรวจที่ยังไม่ได้ทำ

- UI smoke: setup wizard, packs install/remove, OpenAPI import, tunnel start/stop,
  2FA enable/disable, recovery codes, เปลี่ยนรหัสผ่าน และแจ้งเตือนล็อกอินใหม่
- Tunnel จริงกับ Cloudflare (quick + named) + calendar push จริง (end-to-end กับ Google/Graph)
- เลือกปฏิทิน Google/Microsoft และ Graph lifecycle notifications กับบัญชีจริง
- TOTP กับ authenticator app จริง (Google Authenticator/1Password/Authy)
- Signed + notarized desktop build, ตรวจ fuses ในไฟล์ที่ build แล้ว และ Android release signing
- OpenAPI import กับ spec จริง และ packs ที่ต้องใช้ credential จริง
- Manual OS matrix (macOS/Windows), real Gmail/Outlook/YouTube
- Backup/restore และ multi-user gateway บน deploy จริง (Railway headers, IPv6)

### สิ่งที่ต้องตัดสินใจก่อนเริ่มงานใหม่

- branch `main` มี 7 commits ที่ยังไม่ push + งาน Workspace terminal ใน working tree —
  commit/push เมื่อผู้ใช้สั่งเท่านั้น
- DB schema เป็น 24; เทสต์บางตัวผูก version นี้ (`db.test.ts`, `chat-media.test.ts`) ถ้าจะเพิ่ม migration ต้องอัปเดตเทสต์ด้วย
- calendar sync ใช้ไฟล์ `calendar-sync.json` ไม่มี migration; การแก้ schema ไฟล์ต้องรองรับของเก่า
- push ต้องมี public HTTPS จริง (tunnel/gateway) ถึงจะทดสอบ end-to-end กับ Graph/Google ได้;
  เทสต์ใน repo ใช้ fake fetch
- UI smoke ของฟีเจอร์ 0.7.9 (setup wizard / packs / OpenAPI import / tunnel / 2FA /
  recovery codes / เปลี่ยนรหัสผ่าน / security alert) ยังไม่ได้รัน; ไม่มีในชุดเทสต์อัตโนมัติ
  จึงไม่ถูกตรวจซ้ำโดย `npm test`
- ก่อน tag `v0.7.9-prototype` ต้อง commit งาน Workspace terminal และตัดสินใจเรื่อง
  CHANGELOG (ปัจจุบัน 0.7.9 มีหัวข้อของตัวเองแล้ว)

## ตรวจสอบ

เซิร์ฟเวอร์ (root ของโปรเจกต์):

```bash
npm install
npm run typecheck
npm test
```

บน PowerShell ที่ติด execution policy ใช้ node ตรง:

```powershell
node node_modules/typescript/bin/tsc -p packages/shared/tsconfig.json
node node_modules/typescript/bin/tsc -p packages/pc-agent/tsconfig.json
node node_modules/typescript/bin/tsc -p packages/core/tsconfig.json
node --test --test-timeout=60000 "packages/*/src/**/*.test.ts"
```

Android (ต้องมี JDK 17 + Android SDK; `android/local.properties` เป็นของเครื่อง ต้องสร้างใหม่):

```bash
cd android && ./gradlew :core:model:test testDebugUnitTest assembleDebug
```

```bash
cd android && ./gradlew connectedDebugAndroidTest
```

แอป Windows native (ต้องมี .NET 10 SDK; บนเครื่องนี้ใช้ `P:\tools\dotnet\dotnet.exe` และตั้ง `NUGET_PACKAGES=P:\tools\nuget-packages`):

```powershell
dotnet test apps/windows/tests/Mimi.Core.Tests
dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64
$env:MIMI_UI_TEST_CORE="http://localhost:8787"; $env:MIMI_UI_TEST_TOKEN="<token>"; dotnet test apps/windows/tests/Mimi.App.UiTests
$env:DOTNET="P:\tools\dotnet\dotnet.exe"; $env:MAKENSIS="<makensis.exe>"; node scripts/build-win-native.mjs
```

ผลล่าสุด (2026-11-03 รอบ 5, Mac Intel): typecheck ผ่าน, `npm test` 754/770 (ตกเฉพาะเทสต์จับเวลาตอนรันทั้งชุด — ผ่านเมื่อรันเดี่ยว), Windows unit test 82/87 บน Mac (5 ตัวต้องใช้ Windows), แอป Windows compile ผ่านด้วย mac-typecheck

ผลก่อนหน้า (2026-11-03, Windows): typecheck ผ่าน, `npm test` 768/768, Android unit test 21/21, Windows unit test 75/75 + UI test 3/3 (รอบที่ 4)

ผลก่อนหน้า (2026-11-02, เครื่องเดิม): typecheck ผ่าน, `npm test` 759/768 (2 fail เรื่องเวลาเพราะเครื่องโหลด ดู "สถานะ"), Android unit test 21/21

## ย้ายเครื่อง (checklist)

1. คัดลอก **ทั้งโฟลเดอร์โปรเจกต์** ไม่ต้องเอา `node_modules/` (ต้อง `npm install` ใหม่บนเครื่องปลายทางเสมอ — link ของ workspace ไม่รอดการคัดลอก),
   `android/.gradle/`, `android/**/build/`, `android/local.properties`, `apps/windows/**/bin/`, `apps/windows/**/obj/`, `dist/`
   (สร้างใหม่ได้) — แต่ **ต้องเอา** `_old/` (สำเนาก่อนแก้) และ `user/` / `.env` ถ้ามีบนเครื่องเดิม (ข้อมูลจริง เก็บให้ดี)
2. ไม่มี `.git` ในโฟลเดอร์นี้: ถ้าเครื่องใหม่มี clone ของ repo ให้คัดลอกไฟล์ทับแล้วตรวจ `git status` ก่อน commit
   (งาน 2026-11-02 แตะ `packages/`, `android/`, `docs/`, `Dockerfile`, `.dockerignore`, `.gitignore`, `.github/workflows/release.yml`,
   `CHANGELOG.md`, `HANDOFF.md`, `mimiamp/README.md`)
3. เครื่องใหม่: Node ≥24 (ใช้ 26), `npm install`; Android: JDK 17, Android SDK (platform 35 — Gradle ติดตั้งเองได้ถ้ายอมรับ license แล้ว),
   `android/local.properties` = `sdk.dir=<ที่อยู่ SDK>`; emulator API 30+ (เครื่องเดิมใช้ AVD `ampblue` API 36)
4. รัน `npm test` บนเครื่องใหม่ให้ผ่านครบ (คาดว่า 2 ตัวที่ fail เรื่องเวลาจะผ่านเมื่อเครื่องว่าง)
5. ไม่ต้องย้ายข้อมูลทดสอบชั่วคราวของ session เดิม (core/gateway ทดสอบ, บัญชี `tester`, mock LLM) — อยู่ในโฟลเดอร์ชั่วคราวของเครื่องเดิม

## จุดเริ่มของ session ถัดไป

0000. (2026-11-03 หลังรอบ 7) แอป Windows เหลือแค่ widget (ทำไม่ได้ถ้าไม่ลงนาม) + ทดสอบบน Windows · Phase 3 แอป Mac เริ่มแล้ว →
    ทำแอป Mac ต่อตามรายการ "ยังไม่มี" ใน `apps/macos/README.md` (เริ่มที่ค้นหา/กล่องแจ้งเตือน/session แล้วหน้าจัดการ) · แก้บั๊ก core ล่มเพราะไฟล์ agent ผิด
000. (2026-11-03 หลังรอบ 6) Mimiamp ลบแล้ว (api 2) และแอป Windows เทียบ Electron อีกรอบแล้ว (เหลือ WNS/widget) →
    (1) เอา `android/core/data/` จากเครื่อง Windows มาใส่ แล้วลบ `MimiampRepository` + endpoint เพลงในนั้น ให้ Android build ผ่าน
    (2) บนเครื่อง Windows: build + UI test + ลองมือรอบ 5–6 (3) **Phase 3 แอป Mac (SwiftUI)** — prompt ใน `docs/native-phases-prompts.md` อัปเดตตาม Q1–Q12 แล้ว
00. (2026-11-03 หลังรอบ 5, บน Mac Intel) ฟีเจอร์ของแอป Windows เท่า Electron แล้ว (เหลือ WNS/widget) · Q1–Q12 ตอบแล้ว (หัวข้อ "คำตอบ Q1–Q12" ด้านบน)
    → (ก) ~~เอา Mimiamp ออกทั้งหมด (Q5)~~ ทำแล้วรอบ 6 → (ข) **Phase 3 แอป Mac (SwiftUI)** มี PC agent ในตัว (Q7), ไม่มี Mimiamp, VRM ทำท้ายสุด (Q6), ต้องครบก่อนปล่อย (Q10)
    · ตัดสินใจก่อนว่าติดตั้ง Xcode (App Store, เจ้าของทำเอง) หรือเริ่มด้วย SwiftPM + Command Line Tools
    · ใช้ `native-host.ts` สำหรับโหมดเซิร์ฟเวอร์ในเครื่องนี้ · ค้างฝั่ง Windows (ต้องมีเครื่อง Windows): build + UI test + ทดสอบมือของรอบ 5 ทั้งหมด
0. (2026-11-03) รับผลทดสอบ APK บนมือถือจริงจากเจ้าของโปรเจกต์ แล้วแก้ตามนั้น; Phase 5 ที่เหลือ: WNS, ทดสอบมือ (ถาด, toast, SMTC, ไมค์,
   PC agent, ติดตั้งทับ Electron), arm64, ตัดสินใจเรื่อง release.yml (แจก Electron หรือแอป native) — รายการเต็มใน `apps/windows/README.md`
1. อ่าน `HANDOFF.md` นี้ แล้ว `docs/native/README.md`
2. ทำ Phase 2 ให้จบ: บนเครื่องที่ไม่โหลดหนัก รัน core ในเครื่อง (`npm run serve` หรือ gateway) + emulator แล้วทดสอบ
   ล็อกอิน → แชต streaming → เล่น Mimiamp ในพื้นหลัง (emulator ใช้ `http://10.0.2.2:<port>`; ⚠️ ช่องเซิร์ฟเวอร์ใส่โดเมน Railway
   production ไว้เป็นค่าเริ่มต้น — **เปลี่ยนเป็นเซิร์ฟเวอร์ในเครื่องก่อนกด "ถัดไป"** หรือ build ด้วย `-PmimiHost=...`) และ `connectedDebugAndroidTest`
3. ขอคำตอบ Q1–Q12 (`docs/native/README.md`) ก่อนทำ push จริง (Q3/Q4) และก่อน Phase 3 (Mac)
4. ห้ามเรียกเซิร์ฟเวอร์ production ด้วยข้อมูลจริง ห้าม deploy/push/commit/tag จนกว่าผู้ใช้จะสั่ง
5. DB schema เป็น 24; ถ้าเพิ่ม migration ต้องอัปเดต `db.test.ts` และ `chat-media.test.ts`
6. ถ้าเปลี่ยน JSON/frame ที่แอป native ใช้ อ่าน `docs/native/api-versioning.md` ก่อน (เพิ่มได้ ลบ/เปลี่ยนต้องขึ้น `API_VERSION`)
7. ข้อควรรู้เดิม: ทดสอบ `browser_fill_secret` ต้องอัปเดต PC agent ด้วย; Stripe payment ต้องส่ง `confirm` ให้ตรง;
   quick tunnel URL เปลี่ยนทุกครั้ง อย่าใช้แทน `MIMI_PUBLIC_URL`
