# แผน: ห้องลูก (side session) ใน chat — แม่/ลูก + สรุปกลับ

เขียน 2026-12-16 จากการอ่านโค้ด **ยังไม่มีการแก้โค้ดใด ๆ** และยังไม่ได้รันเทสต์
ฐานโค้ด: **`origin/main` (4a46ef4)** — local `main` ตามหลังอยู่ 16 commits อย่าอ้างเลขบรรทัดจาก local

## 0. ลำดับการทำ

```
WP0 (คนเดียว, ต้องเสร็จก่อน)
 ├─ WP-A  core: routing        ┐
 ├─ WP-B  core: เปิด/จบห้องลูก   │ ทำพร้อมกันได้ 4 ตัว
 ├─ WP-C  แอป Windows          │ ไม่แตะไฟล์ซ้ำกัน
 └─ WP-D  เว็บ (ใช้บน Android)    ┘
WP-E (คนเดียว) รวม + ทดสอบจริง
```

- branch รวม: `feat/side-sessions` แตกจาก `origin/main`
- แต่ละ WP ทำใน git worktree ของตัวเอง: `side/wp0`, `side/a-routing`, `side/b-lifecycle`, `side/c-windows`, `side/d-web`
- A–D แตกจาก `feat/side-sessions` **หลัง** WP0 ถูก merge เข้าไปแล้ว
- commit ใน branch ตัวเองได้ **ห้าม push ห้าม deploy**

**เจ้าของต้องทำก่อนเริ่ม:** โฟลเดอร์หลักมีงานค้างไม่ได้ commit (`packages/ui/app.js` +69 บรรทัดเรื่อง reconnect,
`mock-llm.cjs`, `windows-release-checklist.md`, `SecurityQaUiTests.cs`) worktree จะมองไม่เห็น และ WP-D จะชนกับ `app.js`
ควร commit ให้เข้า `origin/main` ก่อน

## 1. เป้าหมาย

1. ผู้ใช้พูดในห้องหลัก "มิมิ มาเล่นยากซี่กัน"
2. มิมิเสนอเปิดห้องลูก ผู้ใช้กดยืนยัน มีการ์ด "เข้าห้อง"
3. เล่นในห้องลูก (context ของตัวเอง ไม่ส่งประวัติห้องหลักไปด้วย)
4. กด "จบและสรุป" หรือบอกมิมิว่าพอแล้ว การ์ดสรุปไปโผล่ที่ห้องหลัก
5. กลับเข้าห้องลูกเล่นต่อได้ จบอีกครั้งได้สรุปครั้งที่ 2

**นอกขอบเขต:** มิมิตื่นขึ้นมาทำงานต่อเองเมื่อได้สรุป, ลูกหลายตัวทำพร้อมกัน, worktree, ห้องกลุ่ม, ลูกซ้อนลูก, Code session

## 2. ข้อตัดสินใจ (ใช้ค่านี้ ถ้าเจ้าของไม่สั่งเปลี่ยน)

| # | เรื่อง | ค่าที่ใช้ |
|---|---|---|
| D1 | เปิด session เก่าแล้วพิมพ์ | ข้อความเข้า session ที่เห็นอยู่ (ของเดิม: เด้งไปห้องล่าสุด) |
| D2 | สรุปลงที่ไหน | ห้องหลักปัจจุบัน (ถ้ายังไม่มีข้อความของผู้ใช้ ลงห้องแม่) |
| D3 | จบซ้ำ | โพสต์การ์ดใหม่ต่อท้าย **ไม่แก้ใบเดิม** เพราะประวัติเป็นแบบเพิ่มต่อท้าย การแก้ข้อความเก่าทำให้ prompt cache พัง |
| D4 | Telegram / Slack / งานเบื้องหลัง | ลงห้องหลักเสมอ และไม่มีเครื่องมือเปิดห้องลูก |
| D5 | การยืนยันเปิดห้องลูก | ถามทุกครั้ง ไม่มี "ไม่ต้องถามอีก" |

## 3. สัญญากลาง (WP0 สร้าง ทุกคนยึด)

### 3.1 ฐานข้อมูล
ไฟล์ `packages/core/src/db/040-side-sessions.sql` (ยืนยันก่อนว่า 040 ยังว่าง) แล้วเพิ่มใน `MIGRATIONS` ของ `db/db.ts`

```sql
ALTER TABLE sessions ADD COLUMN side INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sessions ADD COLUMN brief TEXT NOT NULL DEFAULT '';
ALTER TABLE sessions ADD COLUMN finish_round INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sessions ADD COLUMN finished_upto INTEGER NOT NULL DEFAULT 0;
```

`db.test.ts` ยืนยัน `user_version` = 39 อยู่สองจุด ต้องเป็น 40

### 3.2 `ChatStore` (WP0 ทำให้เสร็จจริง ไม่ใช่ stub)
- `Session` เพิ่ม `side, brief, finishRound, finishedUpto`
- `defaultSession(chatId)` = session ใหม่สุดที่ `side = 0`
- `currentSession` ใช้ `defaultSession` แทน `sessions(chatId, 1)`
- `previousSession` ข้าม `side = 1`
- `newSideSession({ chatId, parentId, title, brief })`
- `hasUserMessage(thread)`
- `markFinished(id, uptoMessageId)` คืนเลขรอบ

ข้อมูลเดิมทุกแถวเป็น `side = 0` พฤติกรรมเดิมต้องไม่เปลี่ยน

### 3.3 โปรโตคอล (`packages/shared/src/protocol.ts`, `cards.ts`) — เพิ่มอย่างเดียว ไม่ขยับ `API_VERSION`

| ของ | เพิ่ม |
|---|---|
| `chat-send` | `sessionId?: number`, `canSide?: boolean` |
| client ใหม่ | `{ type: 'session-finish', sessionId }` |
| `SessionView` | `side?: boolean`, `finishRound?: number` |
| `chat-history` | `defaultSessionId?: number` |
| server ใหม่ | `{ type: 'chat-sessions', chatId, sessions, defaultSessionId? }` |
| `QueuedTurnView` | `sessionId?: number` |
| `CARD_TYPES` | `'side_session'` |
| data ของการ์ด | `{ chatId, sessionId, title, kind: 'opened' \| 'report', round }` |

ภายใน core: `TurnPayload`, `ChatTurnInput` เพิ่ม `sessionId?`, `canSide?` / `RunInput` เพิ่ม `canSide?`

### 3.4 กฎ (ทุก WP ต้องรักษา)
1. `chat-send` ไม่มี `sessionId` → `currentSession` เหมือนเดิม (รวมการขึ้นห้องใหม่เมื่อเงียบนาน/ยาวเกิน)
2. มี `sessionId` → ห้องนั้น ต้องเป็นของ chat นั้น ไม่งั้น error และไม่หมุนห้อง
3. core ส่ง `chat-session` **เฉพาะห้องหลักปัจจุบัน** การเปลี่ยนของห้องอื่นส่ง `chat-sessions` (แอปเก่าจะสลับหน้าจอผิดถ้าได้ `chat-session` ของห้องอื่น)
4. `chat-history.sessions` เรียงห้องหลักไว้ตัวแรก ที่เหลือใหม่สุดก่อน พร้อม `defaultSessionId`
5. client ส่ง `sessionId` เฉพาะเมื่อห้องบนจอไม่ใช่ห้องหลัก **และ** core ส่ง `defaultSessionId` มา (core เก่าจะเมิน `sessionId` แล้วข้อความลงผิดห้อง ดังนั้นไม่มีฟิลด์นี้ = ทำแบบเดิม)
6. ทุกการส่งซ้ำ (retry, outbox, คิวที่กดทำต่อ) ต้องจำ `sessionId` เดิม ส่วน forward ไม่ส่ง
7. Telegram, chat trigger, heartbeat, delegation, workflow ลงห้องหลัก และ chat trigger ต้องไม่ทำงานกับข้อความในห้องลูก
8. ห้องลูกลึกชั้นเดียว เฉพาะ direct chat ย้าย `parentId` ไม่ได้ และ fork ของห้องลูกเป็นห้องลูกของแม่เดิม

### 3.5 stub ที่ WP0 ต่อสายไว้ให้ (เพื่อให้ A กับ B ไม่ต้องแก้ไฟล์เดียวกัน)
- `chat/side-sessions.ts`: `class SideSessions` มี `open(...)`, `context(session): string`, `finish(sessionId, signal?)` และ `host` สำหรับ `busy(chatId)` / `changed(chatId)`
  deps: `chats`, `messages`, ฟังก์ชันสรุป (`engine.summarize`), `agents`
- `chat/side-tools.ts`: `createSideTools(deps, thread): ToolDefinition[]` (stub คืน `[]`)
- `core.ts`: สร้าง `core.sideSessions` และใส่ `createSideTools` ใน `extraTools` เมื่อ `runInput.canSide` (ที่เดียวกับ `askUserTool`)
- `chat-api.ts`: `case 'session-finish'` เรียก `core.sideSessions.finish`
- `permissions.ts`: เพิ่ม `open_side_session` ใน `ALWAYS_ASK_TOOLS`
- `docs/native/api-contract.md`: บันทึกข้อ 3.3–3.4

## 4. Work packages

### WP0 — สัญญากลาง
ทำข้อ 3 ทั้งหมด **จบเมื่อ:** `npm run typecheck`, `npm run lint`, `npm test` ผ่าน, มีเทสต์ของ `ChatStore` ที่เพิ่ม, พฤติกรรมเดิมไม่เปลี่ยน

### WP-A — core routing
**ไฟล์ของคุณ:** `chat/engine.ts`, `server/chat-api.ts`, `server/server.ts`, `chat/turn-queue.ts`, `core.ts`, `loop/agent-loop.ts`, เทสต์ใหม่ `test/side-routing.test.ts`

- ส่ง `sessionId`, `canSide` จาก `chat-send` → `submitTurn` → คิว → `runQueued` → `engine.runTurn` → `RunInput`
- `engine.runTurn`: มี `sessionId` ใช้ห้องนั้น ไม่เรียก `currentSession`
- ข้อความแรกของห้องลูกใช้ `sideSessions.context(session)` แทน `carryOver` เงื่อนไขคือ `session.side && !chats.hasUserMessage(thread)` **ไม่ใช่** `isFirstMessage` เพราะห้องลูกมีข้อความเปิดของมิมิอยู่ก่อนแล้ว
- กฎข้อ 3: ไล่ทุกจุดที่ broadcast `chat-session` (ใน `runTurn`, สาขา trigger ของ `chat-send`, `session-update`, `session-new`, fork)
- `seenSends` ตอบซ้ำด้วย `historyMessage(chatId)` ต้องส่ง `sessionId` ด้วย ไม่งั้นแอปถูกดึงกลับห้องหลัก
- เปลี่ยน `chats.sessions(chat.id, 1)` เป็น `defaultSession` ใน `chatView`, `session-context`, `listeners.chatChanged`, ข้อมูล widget ใน `server.ts`
- `postUserMessage` รับ `sessionId`, ข้าม `chatTriggers` เมื่อเป็นห้องลูก (มีสองจุด: `chat-send` และ `runQueued`)
- `forkSession`: fork ของห้องลูกเป็นห้องลูกของแม่เดิม / `session-update` เมิน `parentId` ของห้องลูก

**เทสต์:** ส่งเข้าห้องเก่าแล้วห้องหลักไม่เปลี่ยน / ส่งโดยไม่มี `sessionId` ตอนมีห้องลูกใหม่กว่า ลงห้องหลัก / sessionId ของ chat อื่น = error / turn ในห้องลูกไม่มี `chat-session` / ส่ง `clientId` ซ้ำ / คิวรอด restart แล้วยังเข้าห้องเดิม / prompt ของห้องลูกไม่มีประวัติห้องแม่

### WP-B — เปิดและจบห้องลูก
**ไฟล์ของคุณ:** `chat/side-sessions.ts`, `chat/side-tools.ts`, `chat/session-tools.ts`, เทสต์ใหม่ `test/side-lifecycle.test.ts`
**ห้ามแตะ** `core.ts`, `chat-api.ts`, `engine.ts` ถ้าสายที่ WP0 ต่อไว้ไม่พอ ให้รายงาน อย่าแก้เอง

- `open_side_session { title ≤80, brief ≤4000, opening ≤1000 }`: `risk: 'write'`, ให้เฉพาะห้องที่ไม่ใช่ห้องลูกใน direct chat ใช้ `originOf` (จาก `code-chat-tools.ts`) หาห้องแม่ สร้างห้องลูก เก็บ `opening` เป็นข้อความ assistant ในห้องลูก แนบการ์ด `kind: 'opened'` ด้วยวิธีเดียวกับ `tools/card-tools.ts` (`messages.addCard` + `emit`) ผลลัพธ์บอกโมเดลว่าอย่าทำกิจกรรมนั้นในห้องนี้ ให้ผู้ใช้กดการ์ดเข้าไป
- `context(session)`: บอกว่าเป็นห้องลูก, `brief`, ข้อความเปิดที่พูดไปแล้ว (`sanitizeHistory` ตัดข้อความ assistant ที่มาก่อน user ทิ้ง จึงต้องใส่ตรงนี้), ให้อยู่กับเรื่องนี้ และเรียก `finish_side_session` เมื่อผู้ใช้บอกว่าจบ
- `finish_side_session {}`: เฉพาะในห้องลูก `risk: 'read'` แค่เข้าคิว เพราะ turn ยังไม่จบ
- `finish()`: รอ chat ว่าง (แบบเดียวกับ `code-reports.ts`) → ถ้าไม่มีข้อความผู้ใช้หลัง `finishedUpto` ให้ error "ยังไม่มีอะไรใหม่ให้สรุป" → สรุปด้วย `summarize` (**คืนชื่อห้องเดิม** เพราะมันเขียนทับ title) → `markFinished` → โพสต์ตาม D2: ข้อความ assistant ที่ quote สรุป (`> `) พร้อมการ์ด `kind: 'report'` → `host.changed`
  สรุปล้มเหลว = ไม่ mark และแจ้ง error
- กดจบสองครั้งติดกันต้องได้การ์ดเดียว
- `list_sessions` บอกว่าแถวไหนเป็นห้องลูกของห้องไหน

หมายเหตุ: `summarize` อ่านแค่ 60 ข้อความล่าสุด ยอมรับได้ในรอบนี้

**เทสต์:** เปิดแล้วมีการ์ดขออนุญาต / ปฏิเสธแล้วไม่มีห้อง / เครื่องมือไม่โผล่เมื่อไม่มี `canSide`, ในห้องกลุ่ม, ในห้องลูก / จบแล้วสรุปลงห้องถูก / จบซ้ำได้รอบ 2 / ไม่มีข้อความใหม่ / โมเดลสรุปล้ม

### WP-C — แอป Windows
**ไฟล์ของคุณ:** `apps/windows/**` เท่านั้น

- `Protocol/Frames.cs`, `Models.cs`: ฟิลด์ใหม่, `ChatSend(..., sessionId)` พร้อม `canSide = true`, `SessionFinish`, parse `chat-sessions`
- `Chat/ChatTimeline.cs`: เก็บ `DefaultSessionId`; `Latest` เทียบกับค่านี้ (ไม่มี = `Sessions[0]` แบบเดิม); `chat-sessions` อัปเดตรายการและ flag ของห้องบนจอ **ห้ามสลับห้อง** ระวังสาขา `ChatSession` เดิมที่เปลี่ยน `Session` แม้ `Started = false`
- `PutSession` แทรกที่ index 0 แต่ `OpenSession` ถือว่า `SessionList[0]` คือล่าสุด ให้ใช้ `DefaultSessionId`
- `ViewModels/ChatViewModel.cs`: ตอนส่งไม่ต้อง `Load` ห้องล่าสุดอีก (เมื่อ core รองรับ); จุดเรียก `ChatSend` มี 4 จุด (ส่ง, retry, ส่งต่อหลัง rewind, forward) จัดตามกฎ 5–6; bubble ที่รอส่งจำ `sessionId`; `FinishSide()`, `BackToMain()`
- rewind / regenerate ยังใช้ได้เฉพาะห้องหลักเหมือนเดิม
- `Controls/CardControl.cs`, `Chat/Cards.cs`: การ์ด `side_session` ปุ่ม "เข้าห้อง" (`SideCardOpen`)
- แถบบนห้อง: ห้องลูก = "อยู่ในห้องลูก · จบและสรุป (`SideFinish`) · กลับห้องหลัก (`SideBack`)"; ห้องเก่า = "กำลังคุยในห้องเก่า · กลับล่าสุด" ต้องมีบน **หน้าตัวละคร** (`ChatView.Stage.cs`, ไม่มี header) ด้วย
- เมนู session ทั้งสองที่: ห้องลูกเยื้องอยู่ใต้แม่ และไม่มีเมนู "ย้ายใต้"
- ข้อความ UI ใส่ทั้ง `Strings/en.json` และ `th.json` (อ่าน `I18N.md`)

**เทสต์:** `dotnet test apps/windows/tests/Mimi.Core.Tests` + เทสต์ใหม่ `SideSessionTests.cs` (frame, timeline ไม่สลับห้อง, ส่งพร้อม sessionId, core เก่า), `dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64`
**ห้ามเปิด Mimi.exe ถ้าหน้าต่างหน้าสุดเป็นเกมเต็มจอ** (เคยแย่งปุ่มกดของเจ้าของ) ถ้าไม่ได้เปิดดูให้บอกตรง ๆ

### WP-D — เว็บ (เจ้าของใช้บน Android ด้วย)
**ไฟล์ของคุณ:** `packages/ui/**` เท่านั้น

- `app.js`: `state.latest` ใช้ `defaultSessionId`; กล่องพิมพ์ต้องไม่ถูกซ่อนในห้องลูก/ห้องเก่า (เมื่อ core รองรับ); outbox `chat-send` จำ `sessionId` และส่ง `canSide`; รับ `chat-sessions`; ปุ่ม rewind ยังจำกัดเฉพาะห้องหลัก
- แผง session: ห้องลูกเยื้องใต้แม่; แถบ "จบและสรุป / กลับห้องหลัก"
- `feature-cards.js`: เพิ่ม `side_session` ใน `CATALOG` พร้อมปุ่มเข้าห้อง
- คำแปลใน `i18n.js`
- ไม่แก้ส่วน reconnect / slow link ที่มีอยู่

**เทสต์:** `npm run lint`, ตรวจในเบราว์เซอร์กับ core ทดสอบหรือ frame จำลอง ทั้งจอกว้างและ 375px

### WP-E — รวมและทดสอบจริง (หลัง A–D)
1. merge A → B → C → D เข้า `feat/side-sessions`
2. `npm run typecheck && npm run lint && npm test`, unit test และ build ของ Windows
3. เทสต์ปลายทางด้วย scripted model: เปิด → เล่น → จบ → สรุปในห้องหลัก → เล่นต่อ → จบรอบ 2
4. ลองกับโมเดลจริงหนึ่งรอบบน core ทดสอบ: มิมิเสนอเปิดห้องลูกตอนที่ควร และ **ไม่เสนอ** กับคำถามสั้น ๆ (ถ้าเสนอพร่ำเพรื่อ ให้ปรับ description ของเครื่องมือ)
5. เทียบ input token จาก `usage_log`: กิจกรรมเดียวกันเล่นในห้องหลักที่ยาว เทียบกับห้องลูก รายงานตัวเลขจริง
6. แอปเก่ากับ core ใหม่ และแอปใหม่กับ core เก่า: ข้อความไม่หายและไม่ลงผิดห้อง
7. อัปเดต `CHANGELOG.md`

## 5. กติกาทุก agent

- แตะเฉพาะไฟล์ของ WP ตัวเอง ต้องแก้นอกขอบเขต = หยุดแล้วรายงาน
- ห้ามแตะ `founder/`, `mimi.json` หรือไฟล์ agent ส่วนตัวของเจ้าของ ห้ามเพิ่ม dependency
- ใน worktree ใหม่ต้อง `npm ci` ก่อน (Node ≥ 24) เครื่องมี RAM 16 GB และ C: ใกล้เต็ม ตรวจพื้นที่ก่อน
- ระหว่างทำขนานกันให้รันเฉพาะเทสต์ของตัวเอง (`node --test --test-timeout=60000 <ไฟล์>`) เก็บ `npm test` เต็มชุดไว้ให้ WP0 และ WP-E
- รายงานตอนจบ: branch, commit, สิ่งที่ทำ, คำสั่งที่รันพร้อมผล, สิ่งที่ **ไม่ได้** ทดสอบ, สิ่งที่ต่างจากแผน

## 6. Prompt สำหรับส่งให้ agent

ส่ง WP0 ก่อนตัวเดียว เมื่อ merge แล้วจึงส่ง A–D พร้อมกัน แล้วปิดด้วย E

### WP0
```text
อ่าน P:\Project_Code\Project-Mimi-main\docs\plan-2026-12-16-side-sessions.md ทั้งไฟล์ แล้วทำ WP0 เท่านั้น
ถ้ายังไม่มี branch feat/side-sessions ให้สร้างจาก origin/main จากนั้นทำใน git worktree ของคุณเองบน branch side/wp0
ทำสัญญากลางข้อ 3 ให้ครบ ต่อสาย stub ให้ WP-A กับ WP-B ทำต่อได้โดยไม่ต้องแก้ไฟล์เดียวกัน
พฤติกรรมเดิมต้องไม่เปลี่ยน typecheck, lint, npm test ต้องผ่าน
ผ่านแล้ว commit และ merge เข้า feat/side-sessions ห้าม push ห้าม deploy รายงานตามข้อ 5
```

### WP-A
```text
อ่าน P:\Project_Code\Project-Mimi-main\docs\plan-2026-12-16-side-sessions.md แล้วทำ WP-A (core routing) เท่านั้น
ตรวจก่อนว่า WP0 อยู่ใน feat/side-sessions แล้ว ถ้ายังไม่มีให้หยุด
ทำใน git worktree ของคุณเองบน branch side/a-routing แตกจาก feat/side-sessions
แตะเฉพาะไฟล์ของ WP-A รักษากฎข้อ 3.4 ทุกข้อ มี agent อื่นทำ WP-B, C, D พร้อมกันอยู่
commit ใน branch ของคุณ ห้าม merge ห้าม push รายงานตามข้อ 5
```

### WP-B
```text
อ่าน P:\Project_Code\Project-Mimi-main\docs\plan-2026-12-16-side-sessions.md แล้วทำ WP-B (เปิดและจบห้องลูก) เท่านั้น
ตรวจก่อนว่า WP0 อยู่ใน feat/side-sessions แล้ว ถ้ายังไม่มีให้หยุด
ทำใน git worktree ของคุณเองบน branch side/b-lifecycle แตกจาก feat/side-sessions
ห้ามแก้ core.ts, chat-api.ts, engine.ts ถ้า stub ของ WP0 ไม่พอให้รายงาน มี agent อื่นทำ WP-A, C, D พร้อมกันอยู่
commit ใน branch ของคุณ ห้าม merge ห้าม push รายงานตามข้อ 5
```

### WP-C
```text
อ่าน P:\Project_Code\Project-Mimi-main\docs\plan-2026-12-16-side-sessions.md แล้วทำ WP-C (แอป Windows) เท่านั้น
ตรวจก่อนว่า WP0 อยู่ใน feat/side-sessions แล้ว ถ้ายังไม่มีให้หยุด
ทำใน git worktree ของคุณเองบน branch side/c-windows แตกจาก feat/side-sessions
แตะเฉพาะ apps/windows ทำตามสัญญาข้อ 3 ได้เลยโดยไม่ต้องรอ core ของ WP-A/B ใช้ frame จำลองในเทสต์
ห้ามเปิด Mimi.exe ถ้าหน้าต่างหน้าสุดเป็นเกมเต็มจอ
commit ใน branch ของคุณ ห้าม merge ห้าม push รายงานตามข้อ 5
```

### WP-D
```text
อ่าน P:\Project_Code\Project-Mimi-main\docs\plan-2026-12-16-side-sessions.md แล้วทำ WP-D (เว็บ) เท่านั้น
ตรวจก่อนว่า WP0 อยู่ใน feat/side-sessions แล้ว ถ้ายังไม่มีให้หยุด
ทำใน git worktree ของคุณเองบน branch side/d-web แตกจาก feat/side-sessions
แตะเฉพาะ packages/ui ทำตามสัญญาข้อ 3 ได้เลยโดยไม่ต้องรอ core ของ WP-A/B ตรวจทั้งจอกว้างและ 375px
commit ใน branch ของคุณ ห้าม merge ห้าม push รายงานตามข้อ 5
```

### WP-E
```text
อ่าน P:\Project_Code\Project-Mimi-main\docs\plan-2026-12-16-side-sessions.md แล้วทำ WP-E (รวมและทดสอบจริง)
ตรวจก่อนว่า side/a-routing, side/b-lifecycle, side/c-windows, side/d-web ทำเสร็จครบ ถ้าขาดให้บอกว่าขาดอะไรแล้วหยุด
รวมเข้า feat/side-sessions แก้จุดที่ต่อกันไม่ติดได้ทุกไฟล์ แล้วทดสอบตาม WP-E ทุกข้อ
ใช้ core ทดสอบ ห้ามใช้ข้อมูลจริงของเจ้าของ ห้าม merge เข้า main ห้าม push ห้าม deploy รายงานตามข้อ 5
```
