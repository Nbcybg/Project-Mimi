# ตรวจงาน core ของ WP1a + WP2a + WP2d (+ ฝั่ง server ของ WP1e/WP1f และ `notifyOnly`) — 2026-12-10

ผู้ตรวจ: session ตรวจ (ตรวจอย่างเดียว ไม่แก้โค้ด) · ช่วงเวลา 17:50–18:20 และ 23:29–00:05 (เว้นช่วงเพราะติดโควตาการใช้งาน) · เกณฑ์อ้างอิง: `docs/plan-2026-12-09-slow-network-cancel-resources.md` (§7 ชนะ),
`docs/plan-2026-12-10-android.md` §6, `docs/native/realtime.md` §9, `HANDOFF.md` รอบ 27 (WP1a), 30, 32

**สรุปสั้น**: ของที่ HANDOFF อ้างไว้ส่วนใหญ่ **รันซ้ำแล้วผ่านจริง** (typecheck, `npm test` ทั้งชุด 0 ล้ม, `MIMI_SLOW_TEST=1` 3 รอบ, เกณฑ์ WP2 (2)–(5))
แต่เจอ **บั๊กใหม่ 3 ข้อ** ในงาน WP1a ที่เทสต์เดิมไม่ครอบ (ข้อ N1 สำคัญสุด: ตัวตัด socket ที่ตายจริงใช้ไม่ได้เมื่อ server ยังส่งเฟรมให้อยู่)
และ 1 ข้อเล็ก (nit) — รายละเอียดและ prompt แก้อยู่ใน §3–§4

---

## 1. คำสั่งที่รันเองและผล

| คำสั่ง | ผล |
|---|---|
| `npm run typecheck` (17:51) | **ผ่าน** (exit 0, 22 วิ) |
| `npm test` ทั้งชุด (17:52–17:54) | **1175 เทสต์: ผ่าน 1166 · ล้ม 0 · ข้าม 9** (exit 0, 113 วิ) — `telegram end to end` **ผ่าน** (5,001 ms) |
| `node --test --test-name-pattern "telegram end to end" packages/core/src/test/channels.test.ts` × 3 | ผ่าน 3/3 · 2,175 / 2,182 / 2,175 ms |
| `MIMI_SLOW_TEST=1 node --test --test-timeout=600000 packages/core/src/test/slow-link.test.ts` × 3 | **ผ่าน 3/3 รอบ** (pass 10, fail 0, skip 1 ทุกรอบ) — §2.2 |
| `MIMI_SLOW_TEST=1 MIMI_SLOW_IDLE=1 … --test-name-pattern "idle client"` (600 วิ) | ผ่าน — §2.1 ข้อ (4) |
| `MIMI_MEASURE=1 node --test --test-name-pattern "WP1 timings" packages/core/src/test/realtime-measure.test.ts` | ผ่าน — §2.1 |
| สคริปต์ทดลองของผู้ตรวจ (อยู่ใน scratchpad นอกโปรเจกต์) | `byteswritten.mjs`, `dead-peer.mjs`, `png-bomb.mjs` — ผลใน §3 |

### 1.1 `telegram end to end` ที่ล้มในรอบ 30/32 — สาเหตุ
- **ไม่ได้มากับงานนี้ และไม่ใช่พอร์ตชน**: เทสต์ใช้พอร์ต `0` (สุ่ม) ทั้ง fake Telegram (`channels.test.ts:145`) และ core (`:227`) ·
  ค่า `http://127.0.0.1:9` ของ Slack เป็นแค่ปลายทางที่ไม่มีใคร listen · ไม่มีไฟล์ของ telegram/channels ถูกแก้วันนี้ (ไม่อยู่ในรายการ mtime §5)
- **เป็นเทสต์ที่ไวต่อโหลดเครื่อง**: รันเดี่ยวใช้ ~2.2 วิ, ในชุดใหญ่ (ไฟล์เทสต์รันขนานกัน) ใช้ 5.0 วิ (รอบนี้) · ทุกขั้นรอด้วย
  `until(..., timeoutMs = 10_000)` (`channels.test.ts:211`) และ polling ของ fake Bot API หน่วง 30 ms ต่อรอบ (`:142`) ·
  ตอนรอบ 30/32 มี `npm test` ค้าง 2 ชุด (pid 25756/26560/11172, 18288/4400/17288) + agent B/C รันเทสต์/แอปในโฟลเดอร์เดียวกัน →
  ขั้นใดขั้นหนึ่งเกิน 10 วิ → ล้ม · รอบนี้รันตอนเครื่องว่างกว่า จึงผ่าน
- ตัดสิน: **บั๊กเดิมของเทสต์ (flaky ตามโหลด)** ไม่ใช่ regression ของ WP1/WP2 · ถ้าจะแก้: ขยาย `until` ของเทสต์นี้ หรือรอด้วยเหตุการณ์แทนเวลา

### 1.2 process ที่ค้าง
- 17:52: ยังเห็น `npm test` ค้าง 2 ชุด (12:55: pid 24164→25756→8964→26560→11172 · 14:49: pid 18288→26444→4400→17288) — **ผู้ตรวจไม่ได้ปิด**
- 23:30: **ไม่พบ process ชุดนั้นแล้ว** (ไม่ได้ปิดโดยผู้ตรวจ — มีคนอื่นปิดหรือเครื่องปิด process เอง) · pc-agent ที่ติดตั้ง (pid 13184) ก็ไม่อยู่แล้ว,
  ตอนนี้มี pc-agent ของ `dist\win-native` (pid 22208, 19:17)
- ระหว่างรันรอบ 23:29 มี session ตรวจอีกตัวเปิด core + `slow-link` ของตัวเองที่พอร์ต **8911/8912 และ 8921/8922** (scratchpad `…\815632814378\…`) ·
  เทสต์ของผู้ตรวจใช้พอร์ต 0 ทั้งหมด จึง **ไม่ชน** แต่แย่ง CPU กันได้ (อ่านตัวเลขเวลาด้วยเผื่อนี้)

---

## 2. เกณฑ์ WP1 และ WP2 ผ่าน `scripts/slow-link.mjs` ที่ 5 KB/s

### 2.1 WP1 (5 KB/s ลง / 3 KB/s ขึ้น / 300 ms)
วัดด้วย `MIMI_MEASURE=1 … --test-name-pattern "WP1 timings" realtime-measure.test.ts` (core จริง + mock model, agent `mimi` ถือ tool ครบ 403 ตัว → `agents-list` เต็ม 183,853 B) 2 แบบ:
(ก) ผ่าน `scripts/slow-link.mjs` ของโปรเจกต์ (23:51–23:55) · (ข) สำเนาเทสต์เดียวกันใน scratchpad ที่ชี้ไป proxy แบบ pipeline ของ agent B
(`…\399206304110\scratchpad\wp1b\slow-link-pipelined.mjs` — ต่างจากของโปรเจกต์แค่หน่วง latency นับจากเวลาที่ chunk มาถึง และไม่ pause ต้นทาง) (23:55–23:59)
· ไม่ได้แก้ไฟล์ในโปรเจกต์

| เกณฑ์ WP1 | ไคลเอนต์เดิม (ก) | API 3 + deflate (ก) | API 3 + deflate (ข) pipeline | ผล |
|---|---|---|---|---|
| (1) เปิดแอป → เห็นรายการแชต + settings + เปิดแชต ≤ 20 วิ | 108,049 ms (ขาลง 548,631 B) ❌ | **3,509 ms** (3,798 B) | **2,004 ms** (3,804 B) | ✅ สำหรับไคลเอนต์ API 3 (ไคลเอนต์เดิมยังช้าตามคาด เพราะชุดขอ 10 ข้อความ) |
| (2) ส่ง 200 ตัวอักษร → ถึง server ≤ 10 วิ | 749 ms | **685 ms** | 700 ms | ✅ |
| (3) stream 3,000 ตัวอักษร (1,000 delta, server ใช้ ~31.3 วิ) ไม่หลุด + ตามหลัง ≤ ~3 วิ | ไม่หลุด, `run-finish` ช้ากว่า server 39,604 ms | ไม่หลุด, 157 เฟรม 2,985 B, ช้ากว่า 20,961 ms | ไม่หลุด, 162 เฟรม 3,129 B, **ช้ากว่า 314 ms** | ✅ เมื่อวัดด้วย proxy ที่หน่วงแบบลิงก์จริง (ข) · ตัวเลข (ก) พองเพราะ `slow-link.mjs` ต่อคิว latency ทีละ chunk (≈3 chunk/วิ) — ไม่ใช่ปัญหาของ core · ข้อควรรู้: (ข) ไม่ pause ต้นทาง ฝั่ง server จึงไม่เห็นคิวค้าง (ไม่ได้ทดสอบเส้นทาง backpressure) และวัดที่ `run-finish` ไม่ใช่ทุกจุดระหว่าง stream |
| (4) ทิ้ง 10 นาทีไม่ reconnect | `MIMI_SLOW_IDLE=1` 600 วิที่ 5 KB/s: **ยังต่ออยู่, pong ได้** (602 วิ, 23:30–23:40) | | | ✅ (ฝั่ง server; การ reconnect เองของไคลเอนต์เป็นงาน WP1b/WP1c) |
| (5) ตัดลิงก์ 60 วิแล้วคืน → ส่งเองครั้งเดียว | slow-link outage 60 วิ: socket ไม่ถูกตัด, ข้อความ + ส่งซ้ำ clientId เดิม = **เก็บ 1 ครั้ง 1 turn**, ack 65.0 วิ (3/3 รอบ) | | | ✅ (ฝั่ง server: dedup ด้วย clientId) |

### 2.2 `MIMI_SLOW_TEST=1` 3 รอบ (`slow-link.test.ts`, ลิงก์ 5 KB/s, 300 ms)
รัน 23:29:41–23:51:26 ทั้งไฟล์ (ไม่กรองชื่อ) · **ผ่านทั้ง 3 รอบ: pass 10 · fail 0 · skip 1** (ตัวที่ข้ามคือ idle 600 วิ ซึ่งรันแยก)

| ตัววัด | รอบ 1 | รอบ 2 | รอบ 3 |
|---|---|---|---|
| สาเหตุ A: stream 300 วิที่ 5 KB/s ลง — socket ไม่ถูกตัด | pong ได้, 745,508 B | pong ได้, 745,508 B | pong ได้, 745,508 B |
| `chat-send` → `chat-ack` ที่ 5 KB/s ขึ้น | 777 ms | 793 ms | 780 ms |
| เน็ตหาย 60 วิ: ส่งระหว่างหาย + ส่งซ้ำ clientId เดิม → `chat-ack` | 65.0 วิ (1 ข้อความ, 1 turn) | 65.0 วิ | 65.0 วิ |
| `cancel-send` ระหว่าง stream: abort ถึง provider | 312 ms | 311 ms | 309 ms |
| ↳ chunk สุดท้ายของโมเดลเทียบเวลา abort | −1 ms (51 chunk) | −1 ms | −1 ms |
| ↳ `chat-cancelled aborted` / `run-finish` ถึงไคลเอนต์ | 15,870 / 16,181 ms | 15,900 / 16,207 ms | 15,887 / 16,200 ms |
| ในคิว → `dropped` (แถวหายจาก server) | 3,355 ms (371 ms) | 3,312 ms (375 ms) | 3,365 ms (372 ms) |
| ลำดับสลับ → `dropped` | 681 ms | 685 ms | 685 ms |
| ส่งซ้ำหลังยกเลิก → `dropped` | 678 ms | 686 ms | 689 ms |
| turn ที่วิ่ง → `aborted` | 684 ms | 685 ms | 687 ms |
| turn ที่เริ่ม / โมเดลถูกเรียก | 1 / 1 | 1 / 1 | 1 / 1 |

ตัวเลข "ถึงไคลเอนต์" 15–16 วิ ส่วนใหญ่เป็นของ `slow-link.mjs` ที่หน่วงต่อคิวทีละ chunk (delta ที่ค้างในท่อขาลงต้องออกก่อน) — ตัวที่บอกว่า **เลิกเสีย token เมื่อไร** คือ "abort ถึง provider" ~310 ms

### 2.3 WP2 ข้อ (1)–(5)
| เกณฑ์ WP2 | ผล | หลักฐาน |
|---|---|---|
| (1) ข้อความที่ยังไม่ออกจากเครื่อง → ยกเลิกแล้วไม่มี `chat-send` ออกไป | ❔ ฝั่ง core วัดไม่ได้ (เป็นงานไคลเอนต์ WP2b/WP2c — ตรวจโดย session อื่น) | – |
| (2) ออกไปแล้วแต่อยู่ในคิว → ไม่มี turn เริ่ม | ✅ 3/3 | แถวหายจาก server 371–375 ms, turn 1 (ตัวแรกเท่านั้น), โมเดลถูกเรียก 1 |
| (3) กำลัง stream → ไม่มี delta ใหม่ถูกสร้างต่อภายใน 1–2 วิ | ✅ 3/3 | abort ถึง provider 309–312 ms หลังกด, chunk สุดท้าย −1 ms จาก abort |
| (4) ลำดับสลับ (`cancel-send` มาก่อน `chat-send`) ไม่เริ่ม turn | ✅ 3/3 | `dropped` 681–685 ms, `chat-send` ตามมาได้ `dropped` |
| (5) `chat-send` ซ้ำ clientId เดิมหลังยกเลิก ไม่เริ่ม turn | ✅ 3/3 | `dropped` 678–689 ms, ไม่มี turn ใหม่ |

---

## 3. ตรวจรายข้อ

สถานะ: ✅ ผ่าน · ❌ ไม่ผ่าน (บั๊ก) · ⚠️ ผ่านแบบมีเงื่อนไข/ข้อจำกัดที่ต้องรู้ · ❔ ตรวจไม่ได้ในรอบนี้

| # | ข้อ | ผล | หลักฐาน |
|---|---|---|---|
| 1 | liveness ตาม byte: **ไม่ตัด socket ที่ยังส่ง** | ✅ | `peer-link.ts:142-158` นับ `bufferedAmount` ที่ลดลง · `slow-link.test.ts` สาเหตุ A (stream 300 วิที่ 5 KB/s) ผ่าน 3/3 รอบ (§2.2) · idle 600 วิไม่หลุด (§2.1 ข้อ 4) |
| 2 | liveness: **ตัด socket ที่ตายจริงได้** | ❌ **บั๊กใหม่ N1** | ตัดได้เฉพาะ socket ที่ตายตอน **ไม่มีอะไรส่ง** · ถ้า server ยังมีเฟรมส่งถึง socket นั้นอย่างน้อย 1 ครั้งต่อรอบ heartbeat จะ **ไม่ถูกตัดเลย** และคิวโตไม่หยุด — ดู N1 |
| 3 | `perMessageDeflate` + fallback เมื่อ proxy กลืน | ⚠️ | เปิดที่ `server.ts:3335-3344` (threshold 256, level 6) · fallback 2 ชั้น: `/ws?deflate=0` ถอดข้อเสนอใน `upgrade` listener ที่มาก่อน ws (`server.ts:3358-3367`) และ `MIMI_WS_DEFLATE=0` · เทสต์ `realtime-api3.test.ts:336,356,371` ผ่าน · **ข้อจำกัด**: การสลับไป `?deflate=0` อัตโนมัติเป็นหน้าที่ของไคลเอนต์ใหม่ — **ไคลเอนต์รุ่นเก่าที่เป็นเบราว์เซอร์/WebView (เว็บเดิม, Android-Tauri รุ่นเก่า) เสนอ deflate เองเสมอ** จึงได้เฟรมบีบอัดทันทีหลังอัปเดต core ถ้า proxy จริงกลืนคำตอบ ไคลเอนต์เก่าจะหลุด `1002` วนโดยไม่มีทางสลับ เหลือแค่ `MIMI_WS_DEFLATE=0` ทั้งเซิร์ฟเวอร์ → **ต้องลอง Railway จริงก่อน deploy** (§6) · gateway (`packages/core/src/gateway`) ยังไม่เปิด deflate (นอกขอบเขต, HANDOFF บอกไว้แล้ว) |
| 4 | delta coalesce **flush ทันทีเมื่อเจอเหตุการณ์ที่ไม่ใช่ delta** | ✅ | `peer-link.ts:193-197` เหตุการณ์อื่นเรียก `send()` ซึ่ง `flush()` ก่อนเสมอ (`:179-182`) · คำตอบ `reply()` ก็ผ่าน `peer.send` (`server.ts:1762-1771`) จึงไม่แซง text ที่รอ · pong ใช้ `raw()` ไม่รอคิวโดยตั้งใจ (`server.ts:1798-1800`) · จังหวะ 180 ms นับจาก text ที่รอนานสุด (`peer-link.ts:206-217`, แก้บั๊ก debounce แล้ว) · เทสต์ `peer-link.test.ts:86,134`, `realtime-api3.test.ts:158` ผ่าน |
| 5 | subscription ต่อแชต | ✅ (nit) | `peer-link.ts:173-176`, กรองเฉพาะ `chat-event` (`server.ts:189-197`), ผูกแชตจาก `chat-open`/`chat-send`/`presence` (`server.ts:3490-3492`) · ไม่ประกาศ cap = ทุกแชตเหมือนเดิม · เทสต์ `realtime-api3.test.ts:191` ผ่าน · **nit**: `presence` ที่ `chatId: null` (แอปไป background) ล้าง subscription ด้วย (`server.ts:3492`) ทั้งที่ `realtime.md:382` เขียนว่านับเฉพาะ presence ที่มี chatId — ผลคือ event ของแชตที่ตัวเองกำลังรอคำตอบหยุดจนกว่าจะ `chat-open` ใหม่ (ไคลเอนต์ที่ทำตาม §7.3 กู้ได้ด้วย `chat-history.live`) ควรแก้เอกสารหรือโค้ดให้ตรงกัน |
| 6 | welcome-lite | ✅ | `server.ts:3426-3434` agents เหลือ `{name, displayName?}`, `lite: true` · `agents-summary` แบ่งหน้า · เทสต์ `realtime-api3.test.ts:123` ผ่าน |
| 7 | `notifyOnly` (คำขอใน android §6) | ✅ | ต้อง `api >= 3` (`server.ts:3419`) · welcome ย่อ (`:3427-3460`) · กรองทุก broadcast ด้วย `accepts()` (`peer-link.ts:166-170`, `server.ts:191`) และ loop `ui` แยก (`server.ts:2448-2452`) · ไม่นับเป็น "เครื่องกลับมา" ของ abortOnDisconnect (`:3422`) · `pong` ตอบทันที · เทสต์ `realtime-api3.test.ts:217,386`, `peer-link.test.ts:184` ผ่าน · HANDOFF รอบ 27 วัดได้ 822 B ต่อ 1 turn (เดิม ~83 KB) |
| 8 | อัปโหลด chunk + resume: path traversal | ✅ | id ใช้เป็น key ของ `Map` เท่านั้น ไฟล์ชั่วคราวตั้งชื่อด้วย `randomUUID()` (`upload-sessions.ts:82-83`) · ชื่อไฟล์ตอนจบผ่าน `attachments.save` ที่ตัดเหลือส่วนท้าย + ตัดอักขระอันตราย (`chat/attachments.ts:166-167`) |
| 9 | อัปโหลด: ขนาดสูงสุด | ✅ (หมายเหตุ) | `begin` ปฏิเสธ `size > 25 MB` (`upload-sessions.ts:80`), ทุก chunk ตรวจผลรวม (`:123-130`) และ chunk ≤ 1 MB (`http-api.ts:165,322`) · ไม่มีเทสต์ 413 แต่ตรรกะตรง · **หมายเหตุ**: quota ของสื่อแชตตรวจตอน `finish` เท่านั้น — ไฟล์ค้างระหว่างทางได้ถึง 100 × 25 MB = 2.5 GB บนดิสก์ชั่วคราว (ต้องมี token) |
| 10 | อัปโหลด: upload id ของผู้ใช้อื่น | ✅ (ตามสถาปัตยกรรม) | core เป็นของผู้ใช้คนเดียว (token เดียว ทุก endpoint ต้อง `Authorization`, `http-api.ts:242`) จึงไม่มี "ผู้ใช้อื่น" ใน core เดียวกัน · id เป็น UUIDv4 เดาไม่ได้ · ถ้าภายหลังมีหลายผู้ใช้ต่อ core ต้องผูก id กับผู้ใช้ |
| 11 | อัปโหลด: ไฟล์ค้าง | ❌ **บั๊กใหม่ N3** | กวาดทิ้งแบบ lazy เฉพาะตอนมีคำขอใหม่ (`upload-sessions.ts:73,101,113,172`) และ session อยู่ในหน่วยความจำ — core ปิด/รีสตาร์ต/ล่ม แล้ว `.part` **ค้างถาวร** · พบจริงในเครื่องนี้: `%TEMP%\mimi-uploads\` มี 5 ไฟล์ 1.1 MB เวลา 12:39–14:28 ยังอยู่ตอน 23:30 · โฟลเดอร์นี้ใช้ร่วมกันทุก core ในเครื่อง (รวมเทสต์) |
| 12 | `?w=` ย่อรูป: ขนาดสูงสุด | ❌ **บั๊กใหม่ N2** | จำกัดแค่ความกว้างที่ขอ 16–4096 (`image-resize.ts:18-24`) **ไม่จำกัดขนาดภาพต้นฉบับ** ก่อน `inflateSync` และ `Buffer.alloc(width*height*4)` (`:113,119`) และถอดรหัสแบบ sync บน event loop — PNG ไฟล์ 62 KB ขนาด 8000×8000 ทำให้ RSS +307 MB และค้าง event loop 828 ms (ทั้งเซิร์ฟเวอร์ รวม heartbeat/ทุก socket) · ขนาดโตแบบกำลังสอง |
| 13 | `?w=` แคช | ✅ (ข้อจำกัดเดิม) | LRU 32 MB key = sha1 ของไฟล์ + ความกว้าง (`image-resize.ts:27-53`) ไม่เก็บกรณีไม่ได้ย่อ · ย่อได้เฉพาะ PNG — JPEG/WebP คืนต้นฉบับ (รู้อยู่แล้วใน HANDOFF รอบ 27, ต้องถามเจ้าของเรื่อง dependency `sharp`) |
| 14 | `cancel-send` ทุกสถานะ | ✅ | `chat-api.ts:785-801` + `server.ts:1582-1598`: ยังไม่ถึง → `dropped` + tombstone · ในคิว/รอ slot/พัก → ลบแถว `dropped` · กำลังวิ่งของ clientId นี้ → `aborted` (ไม่แตะ turn อื่น) · จบแล้ว → `unknown` · งานที่รอ slot ตรวจซ้ำก่อนเริ่ม (`server.ts` `queueTurn` `idle()` 2 จุด) · เทสต์ `cancel-send.test.ts:106,133,165` ผ่าน + slow-link 3 รอบ (§2.3) |
| 15 | ลำดับสลับ (cancel มาก่อน send) | ✅ | `chat-api.ts:747-751` · slow-link: `dropped` 677–688 ms, `chat-send` ที่ตามมาได้ `dropped` ไม่ใช่ `chat-ack` (§2.3) |
| 16 | tombstone TTL | ✅ | 15 นาที (`chat-api.ts:114`, `:799`) ตรง `realtime.md:453` · **nit N4**: `clientId` ของ `cancel-send` ไม่ถูกตรวจรูปแบบ (`chat-api.ts:790`) ต่างจาก `chat-send` (`:740` regex 1–120 ตัว) — ใส่สตริงยาวได้ถึง `maxPayload` 4 MB และจำนวนไม่จำกัดภายใน 15 นาที (ต้องมี token) |
| 17 | ส่ง `clientId` ซ้ำหลังยกเลิก | ✅ | ได้ `chat-cancelled dropped` ไม่เริ่ม turn (`chat-api.ts:748-751`) · slow-link `repeat after cancel -> dropped` (§2.3) |
| 18 | `abort` ไม่เริ่ม run ถัดไปเอง | ✅ | ไม่มี turn วิ่ง → ลบแถว `waiting` ของแชตนั้น (`server.ts:1824-1836`) และงานที่รอ slot ไม่เริ่ม ไม่มี `busy` แฟลช (`cancel-send.test.ts:197`) · มี turn วิ่ง → หยุดเฉพาะตัวนั้น แถวที่ผู้ใช้ส่งต่อคิวไว้เริ่มต่อ (ตาม semantics `abort` = หยุดตัวที่กำลังตอบ, `realtime.md:457-458`) — ไม่มีเทสต์เฉพาะกรณี "มี turn วิ่ง + แถวรอ" แต่โค้ดชัด · ข้อจำกัดเดิมของสัญญา: `abort` ที่มาถึงหลัง turn เก่าจบพอดีจะหยุด turn ใหม่ (ไคลเอนต์ใหม่เลี่ยงด้วย `cancel-send`; agent B ขอ `clientId` ใน `run-start`) |
| 19 | `abortOnDisconnect` ค่าเริ่มต้นปิด | ✅ | `server.ts:1188` ต้องตั้ง `MIMI_ABORT_ON_DISCONNECT=1` · เทสต์ `cancel-send.test.ts:232` ผ่าน |
| 20 | `abortOnDisconnect` นับเฉพาะเครื่องที่ส่ง | ✅ (ตีความ) | `sentBy` → `active.owner` ตอน `claimNext` (`server.ts:1519-1527, 1790-1795`) · ตอนปิดนับเฉพาะ `active.owner === socket` (`:3519-3535`) · ไคลเอนต์ใดก็ได้ hello ระหว่าง grace = ถือว่ากลับมา (ไม่มี device id — เป็นการตีความ ต้องให้เจ้าของรู้) · เทสต์ `cancel-send.test.ts:270` ผ่าน · ข้อความที่ยังรอคิวตอนเครื่องหลุดไม่ถูกนับ (HANDOFF รอบ 32 บอกแล้ว) |
| 21 | abort ปิดการเรียกต้นทาง ≤ 1 วิ: provider ที่ bundle | ✅ | `abort-origin.test.ts:108` (openai-compatible, openai, anthropic, google, deepseek ปิด HTTP < 1 วิ), `:155` SSE จริงไม่มี delta หลัง abort · slow-link: abort ถึง provider 309–312 ms หลังกด, chunk สุดท้าย −1 ms จาก abort (§2.3) |
| 22 | abort: `acp-model.ts` (CLI) | ⚠️ | ทาง stream (แชตใช้ทางนี้): `cancel()` ปิด connection ทันที (`acp-model.ts:382-385`) → `acp-client.ts:238-251` ฆ่า process · เทสต์ `runtimes.test.ts:358` (CLI ที่ไม่สนใจ cancel หยุด < 1 วิ) ผ่าน · **ข้อจำกัด**: ทาง `doGenerate` (ไม่ใช่ stream เช่นงานสรุป/ความจำ) รอ `CANCEL_GRACE_MS = 3000` (`acp-model.ts:31,313`) ก่อนปิด — เกิน 1 วิ แต่ไม่ใช่ทาง chat turn · ไฟล์นี้ **ไม่ถูกแก้** (เท่ากับ dist 0.10.3) |
| 23 | abort: `claude-subscription`, `chatgpt-plan` | ❔ | ต้องติดตั้ง component ภายนอก/บัญชีจริง — ตรวจไม่ได้ (HANDOFF บอกแล้ว) · `chatgpt-plan` ส่ง `signal` ต่อ (อ่านโค้ดตาม HANDOFF รอบ 32) |
| 24 | หยุด `run_shell` บนเครื่อง core | ✅ | `abort-origin.test.ts:207` ผ่าน (ไฟล์ marker ไม่ถูกเขียน) |
| 25 | หยุด PC job / tool บน PC | ❌ **บั๊กเดิม (รู้แล้ว)** | core ส่ง `tool-cancel` และคืน `cancelled` < 1 วิ (`pc-hub.ts:190-199`, `abort-origin.test.ts:233`) แต่ `packages/pc-agent/src` **ไม่มีตัวจัดการ `tool-cancel`** (grep ไม่พบ) → คำสั่งบน PC วิ่งต่อจนจบ — นอกขอบเขตไฟล์ของ agent A (HANDOFF รอบ 30 บอกแล้ว) |
| 26 | client รุ่นเก่า (ไม่ส่ง caps / api เดิม) | ✅ (ยกเว้นข้อ 3) | caps อ่านเฉพาะ `api >= 3` (`server.ts:3415-3418`) · `API_VERSION = 3`, `MIN_CLIENT_API = 1` ไม่ยก (`protocol.ts:22,24`) · `cancel-send` ไม่ broadcast · เทสต์ `cancel-send.test.ts:308` และ `npm test` เดิมทั้งหมดผ่าน · ยกเว้น deflate ที่ไคลเอนต์เบราว์เซอร์รุ่นเก่าได้โดยอัตโนมัติ (ข้อ 3) · หมายเหตุ: สำเนา `apps/tauri/src-tauri/agent-staging/shared/src/protocol.ts` ยังเป็น `API_VERSION = 2` (ไฟล์สร้างอัตโนมัติ ต้อง sync ตอน build Tauri) |
| 27 | ไม่มี race เมื่อหลาย socket ของผู้ใช้เดียวกัน | ✅ | `PeerLink` แยกต่อ socket (delta/คิว/subscription ไม่ปนกัน) · `seenSends`/tombstone เป็นของทั้ง core (ส่งซ้ำจาก socket ใหม่ = duplicate, ยกเลิกจาก socket อื่นก็มีผล) · `sentBy` ชี้ socket ล่าสุดที่ส่ง clientId นั้น · ทุกขั้นระหว่าง `idle()` → `activeByChat.set` → `claimNext` อยู่ใน tick เดียว ไม่มี await คั่น (`server.ts` `queueTurn`/`drainChat`) · `chat-cancelled` ตอบเฉพาะ socket ที่ขอ อุปกรณ์อื่นรู้ผลผ่าน `queue`/`run-finish` · ไม่ได้ทดสอบโหลดหลายเครื่องจริง |

### N1 — socket ที่ตายจริงไม่ถูกตัด ถ้า server ยังส่งเฟรมให้ (บั๊กใหม่, ความรุนแรง: กลาง)
- **ที่**: `packages/core/src/server/peer-link.ts:79-84` (`sentBytes`) และ `:147` (`moved = … || written > this.written`)
- **สาเหตุ**: comment บอกว่า `bytesWritten` "โตเฉพาะเมื่อ kernel รับข้อมูล" — **ไม่จริงใน Node**: `net.Socket.bytesWritten` รวมข้อมูลที่ยังค้างใน
  buffer ของ stream ด้วย ทดลองด้วย ws จริงกับ client ที่หยุดอ่าน (Node 24.18.0): หลัง kernel buffer เต็ม `bufferedAmount` และ `bytesWritten` โตเท่ากันทุกวินาที
  (`t=7s buffered=50,004 written=350,157` → `t=12s buffered=300,024 written=600,177`) ทั้งที่ไม่มี byte ออกจากเครื่องเลย
- **ผล**: ทุกครั้งที่ server เขียนเฟรมใหม่ลง socket ที่ตาย (chat-event ของ turn ที่ stream อยู่, `busy`, `chat-message`, `notification`, …) heartbeat ถัดไปนับว่า "ขยับ"
  → `stale()` ไม่เคยจริง → ไม่ตัด และคิวในหน่วยความจำโตตามทุกเฟรม จนกว่าจะเงียบครบ 90 วิ หรือ TCP ของ OS ตัดเอง (Linux/Railway ~15 นาที)
- **พิสูจน์** (`dead-peer.mjs`, ใช้ `PeerLink` จริง + ลำดับเดียวกับ heartbeat ใน `server.ts:3547-3558`, deadMs 3 วิ, client หยุดอ่าน):
  `idle` → ตัดที่ 3,025 ms ✅ · `traffic` (ส่ง 1 เฟรมต่อรอบ) → **ยังไม่ตัดที่ 12,095 ms = 4× deadMs** ❌
- เทสต์เดิมไม่ครอบ: `peer-link.test.ts:45` ใช้ FakeSocket ที่สมมติแบบเดียวกับ comment, `realtime-api3.test.ts:430` ทดสอบเฉพาะ socket ตายที่ไม่มีอะไรค้าง
- แนวแก้: ใช้ "ไบต์ที่ออกไปแล้วจริง" = `bytesWritten − writableLength` (หรือ `bytesWritten − bufferedAmount`) เป็นตัววัด แทน `bytesWritten` ดิบ

### N2 — `?w=` ไม่จำกัดขนาดภาพต้นฉบับ (บั๊กใหม่, ความรุนแรง: กลาง-ต่ำ — ต้องมี token แต่ภาพมาจากเว็บ/agent ได้)
- **ที่**: `packages/core/src/server/image-resize.ts:97-119` (อ่าน `width/height` จาก IHDR แล้ว `inflateSync` ไม่มี `maxOutputLength`, `Buffer.alloc(width*height*4)`) · เรียกแบบ sync จาก `http-api.ts:276-279`
- **พิสูจน์** (`png-bomb.mjs`, PNG สีเทาทั้งภาพ): 4000×4000 ไฟล์ 15,623 B → 279 ms, RSS 79→151 MB · **8000×8000 ไฟล์ 62,290 B → 828 ms ค้าง event loop, RSS 125→432 MB**
  · โตตามพื้นที่ภาพ: 20000×20000 (ยังเป็นไฟล์ไม่กี่ร้อย KB) ต้องจองราว 2 GB — เกิน RAM ของ instance Railway ได้
- แนวแก้: ตรวจ `width*height` จาก IHDR ก่อน (เช่น ≤ 40 ล้านพิกเซล) ถ้าเกินคืนต้นฉบับ, ใส่ `maxOutputLength` ให้ `inflateSync` = `(stride+1)*height`

### N3 — ไฟล์ `.part` ของอัปโหลดค้างถาวรหลัง core ปิด (บั๊กใหม่, ความรุนแรง: ต่ำ)
- **ที่**: `packages/core/src/server/upload-sessions.ts:68` (โฟลเดอร์ร่วม `os.tmpdir()/mimi-uploads`), `:172-177` (กวาดเฉพาะ session ในหน่วยความจำ และเฉพาะตอนมีคำขอ)
- **พิสูจน์**: `%TEMP%\mimi-uploads\` มี 5 ไฟล์ (65,536–262,144 B, เวลา 12:39, 12:40, 12:41, 12:42, 14:28) ค้างอยู่ตอน 23:30 ไม่มี core ไหนรู้จัก
- แนวแก้: ตอนสร้าง `UploadSessions` ลบ `*.part` ที่เก่ากว่า TTL ในโฟลเดอร์ และมีตัวจับเวลา (unref) กวาดเป็นระยะ

### N4 (nit) — `cancel-send` ไม่ตรวจรูปแบบ `clientId`
- `chat-api.ts:790` รับสตริงใดก็ได้ ส่วน `chat-send` ใช้ `^[\w.:-]{1,120}$` (`:740`) · ผล: tombstone ยาวเกินจำเป็น/จำนวนไม่จำกัด 15 นาที (ต้องมี token) · ใส่ regex เดียวกัน

---

## 4. Prompt ให้ agent อื่นแก้ (ข้อละบรรทัด)

N1:
```text
แก้บั๊ก N1 ใน docs/review-wp12-core-2026-12-10.md เท่านั้น: packages/core/src/server/peer-link.ts progress() ใช้ net.Socket.bytesWritten ซึ่งรวมข้อมูลที่ยังค้างในคิว ทำให้ socket ที่ตายแล้วแต่ server ยังส่งเฟรมให้ทุกรอบ heartbeat ไม่ถูกตัดเลย ให้เปลี่ยนเป็นนับไบต์ที่ออกไปจริง (bytesWritten ลบ writableLength หรือ bufferedAmount) แล้วเพิ่ม regression test ใน packages/core/src/test/realtime-api3.test.ts (หรือ peer-link.test.ts) ที่ใช้ ws จริงกับ client ที่หยุดอ่านและ server ส่งเฟรมทุกรอบ ต้องถูกตัดภายใน MIMI_WS_DEAD_SECONDS (ต้องล้มบนโค้ดเดิม) และ client ช้าที่ยังอ่านอยู่ต้องไม่ถูกตัด แก้ comment ที่ peer-link.ts:80-81 ให้ถูก แตะเฉพาะสองไฟล์นี้กับ HANDOFF.md ห้าม commit/push/deploy ห้ามแก้ไฟล์ agent หรือ mimi.json รัน npm run typecheck, npm test และ MIMI_SLOW_TEST=1 slow-link.test.ts ซ้ำ แล้วอัปเดต HANDOFF.md รอบใหม่
```

N2:
```text
แก้บั๊ก N2 ใน docs/review-wp12-core-2026-12-10.md เท่านั้น: packages/core/src/server/image-resize.ts ไม่จำกัดขนาดภาพต้นฉบับของ ?w= (PNG 62 KB ขนาด 8000x8000 ทำให้ RSS +307 MB และค้าง event loop 828 ms) ให้ตรวจ width*height จาก IHDR ก่อนถอดรหัส ถ้าเกินเพดาน (เสนอ 40 ล้านพิกเซล) คืนภาพต้นฉบับไม่ย่อ และใส่ maxOutputLength ให้ inflateSync เท่ากับขนาดที่ IHDR บอก เพิ่ม regression test ใน packages/core/src/test/realtime-api3.test.ts (หรือไฟล์เทสต์ใหม่ใน packages/core/src/test) ที่ส่ง PNG ใหญ่แต่ไฟล์เล็กแล้วต้องได้ต้นฉบับกลับเร็วและไม่จองหน่วยความจำมาก แตะเฉพาะไฟล์เหล่านี้กับ HANDOFF.md ห้าม commit/push/deploy ห้ามแก้ไฟล์ agent หรือ mimi.json รัน npm run typecheck และ npm test ซ้ำ แล้วอัปเดต HANDOFF.md รอบใหม่
```

N3:
```text
แก้บั๊ก N3 ใน docs/review-wp12-core-2026-12-10.md เท่านั้น: packages/core/src/server/upload-sessions.ts ทิ้งไฟล์ .part ไว้ใน os.tmpdir()/mimi-uploads ถาวรเมื่อ core ปิดหรือรีสตาร์ต (เครื่องนี้มี 5 ไฟล์ค้างตั้งแต่ 12:39) และกวาดเฉพาะตอนมีคำขอ ให้ลบ *.part ที่เก่ากว่า TTL ตอนสร้าง UploadSessions และกวาดเป็นระยะด้วยตัวจับเวลา unref (อย่าลบของ core อื่นที่ยังใช้อยู่ภายใน TTL) เพิ่ม regression test ใน packages/core/src/test (ใช้ dir ของเทสต์เอง) แตะเฉพาะไฟล์นี้ ไฟล์เทสต์ และ HANDOFF.md ห้าม commit/push/deploy ห้ามแก้ไฟล์ agent หรือ mimi.json ห้ามลบไฟล์ใน %TEMP%\mimi-uploads ของเครื่องจริงเอง รัน npm run typecheck และ npm test ซ้ำ แล้วอัปเดต HANDOFF.md รอบใหม่
```

N4 (ไม่เร่ง, รวมกับข้อใดก็ได้):
```text
แก้ nit N4 ใน docs/review-wp12-core-2026-12-10.md เท่านั้น: packages/core/src/server/chat-api.ts case 'cancel-send' ให้ตรวจ clientId ด้วย regex เดียวกับ chat-send (^[\w.:-]{1,120}$) ไม่ตรงให้ข้ามเงียบ ๆ เพิ่มเทสต์ใน packages/core/src/test/cancel-send.test.ts แตะเฉพาะสองไฟล์นี้กับ HANDOFF.md ห้าม commit/push/deploy ห้ามแก้ไฟล์ agent หรือ mimi.json รัน npm run typecheck และ npm test ซ้ำ แล้วอัปเดต HANDOFF.md รอบใหม่
```

---

## 5. ขอบเขตไฟล์ (โปรเจกต์ไม่มี git — เทียบเวลาแก้ไขวันที่ 2026-12-10)

คำสั่ง: `find packages docs scripts HANDOFF.md mimi.json apps/windows/src apps/macos -type f -newermt '2026-12-10 05:00'` (+ ช่วงก่อน 05:00 แยกดู)

| เวลา | ไฟล์ | ของใคร / ตรงขอบเขตไหม |
|---|---|---|
| 12:23 | `packages/core/src/server/image-resize.ts` (ใหม่) | WP1a ✓ |
| 14:20 | `server/http-api.ts`, `server/upload-sessions.ts` (ใหม่) | WP1a ✓ |
| 14:22 | `test/realtime-api3.test.ts` | WP1a ✓ |
| 14:23 | `docs/native/api-versioning.md` | WP1a ✓ |
| 14:32 | `server/peer-link.ts` (ใหม่), 14:33 `test/peer-link.test.ts` | WP1a ✓ — ดูด้านล่าง |
| 14:58 | `test/realtime-measure.test.ts` | WP1a ✓ |
| **15:28** | **`packages/core/src/chat/turn-queue.ts`** | ⚠️ **ไม่อยู่ในรายการไฟล์ของรอบ 30/32 และไม่อยู่ในขอบเขตที่สั่ง** (`server/*`) · เนื้อหาต่างจาก `dist/win-native-0.10.3` แค่ฟิลด์ `canAsk?: boolean` ใน `TurnPayload` (ของงาน `ask_user` 2026-12-08) ไม่มีโค้ดเกี่ยวกับ WP2 · ไม่มีสำเนาก่อนแก้ให้เทียบ จึงยืนยันไม่ได้ว่ารอบ 30 แก้อะไร — ให้ agent รอบ 30 ชี้แจง |
| 15:35 | `server/chat-api.ts` | WP2a ✓ |
| 15:44 | `server/pc-hub.ts`, `packages/shared/src/protocol.ts` | WP2a/WP2d ✓ |
| 15:45 | `test/runtimes.test.ts`, `test/fixtures/fake-acp-agent.mjs` | WP2d ✓ |
| 16:02–16:10 | `test/native-clients.test.ts`, `test/remote-cli.test.ts`, `test/chat-server.test.ts` | แก้เทสต์เดิมที่ค้าง/ล้าสมัย (รอบ 30 บอกไว้) ✓ |
| 16:55–17:02 | `test/cancel-send.test.ts`, `server/server.ts` (16:56), `test/slow-link.test.ts`, `test/abort-origin.test.ts`, `docs/native/realtime.md` | รอบ 32 ✓ |
| 17:17 | `HANDOFF.md` | ✓ |
| — | `packages/core/src/loop/agent-loop.ts` (2026-12-09 01:10), `providers/runtimes/acp-model.ts` (2026-11-30, เท่ากับ dist 0.10.3), `providers/*` | **ไม่ถูกแก้วันนี้** — WP2d ไม่ต้องแก้ provider เพราะเทสต์ผ่านบนโค้ดเดิม (ตรงกับ HANDOFF) ✓ |
| — | `mimi.json`, `Documents\Mimi\agents\*` | ไม่ถูกแก้ ✓ |

ไฟล์อื่นที่แก้วันนี้แต่ **ไม่ใช่ของ core** (ของ agent B/C/D/F ตามแผน ไม่นับเป็นความผิดของงานนี้): `packages/ui/app.js` (16:58), `packages/ui/i18n.js` (15:25),
`packages/ui/icon.png` (14:35), `apps/windows/src/Mimi.Core/**` (Net/*, Strings/*, ViewModels/ChatViewModel.cs, MimiSession.cs), `apps/windows/src/Mimi.App/**`
(13:00–16:58), `scripts/slow-link.mjs` + `measure-resources.ps1` (03:19–03:23, WP0), `apps/tauri/**` · ก่อน 05:00: `packages/core/src/db/db.ts`,
`test/code-sessions.test.ts`, `packages/core/package.json`, `package-lock.json` (01:50 — ไม่ใช่ WP1/WP2, น่าจะเป็นงาน attachments/อื่น ให้เจ้าของรู้ไว้)

**`peer-link.ts` ถูกแก้เพราะอะไร**: เป็น **ไฟล์ใหม่ของ WP1a** (รอบ 27) รวม liveness ต่อ socket, รวม delta, subscription, notify-only, พัก snapshot ·
แก้ครั้งสุดท้าย 14:32 เพื่อปิดบั๊กที่ agent B เจอผ่าน slow-link: **delta ไม่ออกเลยจนจบ turn** (timer ถูกตั้งใหม่ทุก delta แบบ debounce → เปลี่ยนเป็นนับจาก
text ที่รอนานสุด `peer-link.ts:206-217`) และบั๊ก snapshot (`status` ต่อ agent, `code-queue` ต่อ id, รวม `ui`, ไม่พักเฟรมยืนยัน, ทิ้งของที่พักเมื่อมีอันใหม่ออกไปก่อน)
— ตรงกับ HANDOFF รอบ 27 ข้อ 1–3 · รอบ 30/32 **ไม่ได้แตะ** ไฟล์นี้ (mtime 14:32 ก่อนรอบ 30)

---

## 6. สิ่งที่เจ้าของต้องลองด้วยมือ

1. **Railway proxy กับ `permessage-deflate`** (ก่อนหรือทันทีหลัง deploy — ห้าม agent deploy เอง): ต่อ `wss://<โดเมน>/ws` ด้วย client ที่เสนอ deflate
   (เช่น เปิดเว็บ UI ใน Chrome แล้วดู DevTools → Network → WS → Headers ว่าคำตอบมี `Sec-WebSocket-Extensions: permessage-deflate`) แล้วส่ง/รับข้อความยาว ๆ
   ถ้าหลุด `1002` ทันทีหลัง `welcome` ให้ตั้ง `MIMI_WS_DEFLATE=0` ใน Railway ทันที (ไคลเอนต์รุ่นเก่าแก้เองไม่ได้ — ดูข้อ 3 ของ §3) · ถ้าใช้ Cloudflare tunnel ให้ลองแบบเดียวกัน
2. **แอปจริง + โมเดลจริง ผ่านเน็ตช้า** (ที่ตรวจทั้งหมดใช้ ws client ใน Node + mock model): กดหยุด/ยกเลิกตอน "กำลังส่ง", "เข้าคิว", "กำลังคิด", "กำลัง stream"
   บน Windows, เว็บ และ Android แล้วดูหน้าใช้งาน (usage) ว่า token หยุดเดินภายใน 1–2 วิ · ลองกับโมเดล/ผู้ให้บริการที่ใช้จริง (`opencode`) เพราะเทสต์ครอบเฉพาะ provider ที่ bundle
3. **runtime CLI จริง** (Claude Code/Codex ผ่าน ACP ถ้าใช้): กดหยุดระหว่างตอบแล้วดูใน Task Manager ว่า process ของ CLI หายภายใน ~1 วิ
4. **คำสั่งบน PC** (`run_shell` ผ่าน PC agent): ตอนนี้ **กดหยุดแล้วคำสั่งบน PC ยังวิ่งต่อ** (pc-agent ไม่รู้จัก `tool-cancel`) — อย่าทดสอบด้วยคำสั่งที่อันตราย
5. **`abortOnDisconnect`** ยังปิดอยู่ ถ้าจะเปิด (`MIMI_ABORT_ON_DISCONNECT=1`) ให้ลองกับ 2 เครื่องจริง: เครื่องที่ส่งหลุด 3 นาที ขณะอีกเครื่องเปิดแชตอยู่/ไม่ได้เปิด ·
   รู้ไว้ว่า "เครื่องใดก็ได้ที่ต่อเข้ามาระหว่างนั้น = ถือว่าเครื่องเดิมกลับมา"
6. **มือถือจริง** (Android NotifyService ใช้ `notifyOnly`): ทิ้งไว้ 1 ชั่วโมงบนเน็ตมือถือแล้วดูปริมาณข้อมูลของแอป · ล็อกจอระหว่างส่ง (AN7)
7. รูป `.webp`/JPEG ผ่าน `?w=` ยังได้ขนาดเต็ม — ถ้าจะให้ย่อต้องตัดสินใจเรื่อง dependency (`sharp`)

---

## 7. ข้อสังเกตอื่น (ไม่ใช่บั๊กของงานนี้)
- `scripts/slow-link.mjs` ยังหน่วง latency แบบต่อคิวทีละ chunk (ไม่ pipeline) — ตัวเลข "ถึงไคลเอนต์" ที่ 300 ms จึงพองเกินจริง (WP0, agent B/C/A รายงานตรงกัน)
- `MAX_CONCURRENT_TURNS`/`waiters` ไม่ได้เปลี่ยน · deflate ใช้ zlib limiter ของ `ws` ร่วมทั้ง process (concurrency 4) — เครื่องผู้ใช้คนเดียวพอ
- `pc-hub.ts`: ถ้า `signal` ถูก abort ไปแล้ว **ก่อน** เรียก PC tool จะไม่มี `onAbort` (ไม่ได้ตรวจว่า loop ป้องกันอยู่แล้วหรือไม่ — แค่บันทึกไว้)
