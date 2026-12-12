# แผน 2026-12-09 — เน็ตช้ามาก (38–56 kbps), ยกเลิกระหว่างรอส่ง, RAM/GPU

> **อ่าน §7 ก่อน** — คำตอบของเจ้าของ (2026-12-09) แก้/ทับบางข้อด้านล่าง ถ้าขัดกัน §7 ชนะ

เขียนให้ agent หลายตัวรับไปทำแยกกันได้ แต่ละ "ชุดงาน" (WP) บอกไฟล์ สาเหตุที่เจอในโค้ด และเกณฑ์ว่างานเสร็จ
ข้อที่ **ยังไม่ได้พิสูจน์ด้วยการรัน** ติดป้าย `[สมมติฐาน]` — ให้ยืนยันก่อนลงมือแก้ใหญ่ (WP0 ทำให้ยืนยันได้)

## 0. ข้อเท็จจริงที่ต้องรู้ก่อน

- **ที่เจ้าของเจอ**: เน็ต 38–56 kbps = ประมาณ **4.7–7 KB/s** ใช้ไม่ได้ (โดนตัด, ส่งไม่ได้, ไม่มี retry), กด cancel ไม่ได้ระหว่างรอส่ง, RAM/GPU สูง
- **เครื่องเจ้าของ** (วัดจริง 2026-12-09): Ryzen 5 4500 (6 คอร์), **RAM 15.9 GB**, **GTX 1050 Ti 4 GB** (การ์ดจอระดับเริ่มต้นรุ่นเก่า ไม่ใช่ hi-end), จอ **2560×1440 @ ~100 Hz**
  → การ์ดจอคือคอขวดจริง ไม่ใช่ RAM ตอนวัด (โหมด `--background`, ไม่มีหน้าต่าง): Mimi.exe 192 MB + WebView2 6 โปรเซส ~380 MB + node 79 MB + firefox 7 โปรเซส ~480 MB (ยังไม่รู้ว่าเป็นของ Mimi หรือของเจ้าของ) รวม ≈ 1.1 GB — **ต้องวัดซ้ำตอนเปิดแชตที่มีตัวละคร 3D** (WP0)
- ไคลเอนต์มี 3 ตัวที่ต้องแก้ให้ตรงกัน: **Windows** (C#, `apps/windows/src/Mimi.Core/Net/MimiSocket.cs`), **เว็บ UI / Android-Tauri** (`packages/ui/app.js` ราว 6470–6700), **macOS** (`apps/macos/Sources/MimiKit/Net/MimiSocket.swift`) · เซิร์ฟเวอร์เดียว `packages/core/src/server/server.ts`
- ข้อมูลทุกอย่างวิ่งบน WebSocket เส้นเดียว (`docs/native/realtime.md`) — เสียเส้นเดียว แชต/ตั้งค่า/รายการ หายพร้อมกัน

---

## 1. สาเหตุที่น่าจะทำให้ "เน็ตช้าแล้วโดนตัด" (อ่านจากโค้ด)

ลำดับความน่าจะเป็นสูง→ต่ำ ทุกข้อชี้ไปที่ **"ไม่มีอะไรทนต่อลิงก์ที่ช้ามาก ไม่ว่าจะ timeout หรือขนาด payload"**

| # | สาเหตุ | หลักฐานในโค้ด |
|---|---|---|
| A | **เซิร์ฟเวอร์ตัด socket ถ้า pong ไม่กลับใน 30–60 วิ** — pong ของไคลเอนต์ถูกส่งหลังจากไคลเอนต์อ่านก้อนข้อมูลที่ค้างอยู่ในท่อขาลงหมดเท่านั้น ถ้าท่อมี broadcast ค้าง 150 KB ที่ 4.7 KB/s = 32 วิ → pong มาช้า → `socket.terminate()` | `server.ts:3326-3335` (`HEARTBEAT_MS = 30_000`, `alive` ถูกเซ็ตเฉพาะตอนได้ `pong`, ไม่ใช่เมื่อได้ข้อมูลอะไรก็ตามจาก client) |
| B | **ไคลเอนต์นับว่า "เงียบ" ตามเฟรมที่รับครบทั้งก้อน ไม่ใช่ตาม byte** — เฟรมใหญ่ (welcome, `agents-list`, `chat-history` 40 ข้อความ) ใช้เวลาโหลดนานกว่า `ping+5 = 30 วิ` → client ฆ่า socket เองแล้วต่อใหม่ → ได้ burst เดิมซ้ำ → วนไม่จบ | `MimiSocket.cs:307-343` (`lastTraffic` อัปเดตหลัง `ReceiveAsync` คืนเฟรมครบเท่านั้น), `:382-399` Heartbeat (`ping + 5 s`), `:219-236` Probe 5 วิ; เว็บ: `app.js:6574-6597` probe 4 วิ, ปิดถ้าเงียบเกิน 12–18 วิ |
| C | **ไม่บีบอัด** — `new WebSocketServer({server, path, maxPayload, verifyClient})` ไม่ตั้ง `perMessageDeflate` (ค่าเริ่มต้นฝั่ง server ของ `ws` = ปิด) JSON + ภาษาไทย (3 byte/ตัว) บีบได้ 5–10 เท่า | `server.ts:3193-3208`, ไม่มี `perMessageDeflate` ทั้ง repo |
| D | **stream คำตอบหนักเกินท่อ** — ทุก `text-delta` เป็น 1 เฟรมแยก มี envelope ~120–150 byte (`{"type":"chat-event","chatId":..,"sessionId":..,"agent":..,"event":{...}}`) + ส่ง **ถึงทุก client ทุกแชต** ไม่มี subscription ที่ 30–60 token/s ≈ 5–9 KB/s **มากกว่าท่อ 4.7 KB/s ทั้งเส้น** | `chat-api.ts:422` (`broadcast` ต่อ delta), `server.ts:173-176` (broadcast ไม่ดู `bufferedAmount`), `realtime.md` §1 "ไม่มีการ subscribe ราย chat" |
| E | **burst หลังต่อ**: `welcome` (มี `agents.list()` เต็ม) + ชุดขอ 10 ข้อความ (`overseer-get`, `agents-list`, `settings-get`, `chats-list`, `skills-list`, `tools-list`, `workflows-list`, `secrets-list`, `mail-watch`, `calendar-sync`) ทุกครั้งที่ต่อใหม่ agent ที่มี 400 tool ทำให้ `agents-list` ใหญ่มาก | `realtime.md` §2.1; HANDOFF รอบ 24 บอกว่ามี agent 401 tool |
| F | **ไม่มี retry ของข้อความที่ส่ง** — ไคลเอนต์ใส่ frame ใน `waiting` (สูงสุด 100) แล้วส่งหลัง `welcome`; ไม่มี ack timeout, ไม่ส่งซ้ำเมื่อ `chat-ack` ไม่มา, ไม่มี UI "กำลังลองใหม่ครั้งที่ N" · ฝั่ง server **รองรับส่งซ้ำอยู่แล้ว** (dedup ด้วย `clientId`, `seenSends`) แต่ client ไม่ได้ใช้ | `MimiSocket.cs:238-252, 338`; `chat-api.ts:736-748` |
| G | **HTTP ไม่มี retry/resume** — อัปโหลดไฟล์/รูป (`POST /api/upload`) ก้อนเดียว timeout รวม 5 นาที ไม่ chunk ไม่ resume; ที่ 5 KB/s อัปโหลด 1 MB = 3.5 นาที, 2 MB ล้มแน่ | `App.xaml.cs:57` (`Timeout = 5 min`), `MimiApi.cs:113` |
| H | **`Ask(...)` ของหน้าจัดการ timeout สั้น** — ค่าเริ่มต้น 60 วิ (บางที่ 15 วิ) แล้วโยน `TimeoutException` "server did not respond" ทั้งที่ผ่าน WebSocket ที่กำลังโหลดเฟรมใหญ่อยู่ | `MimiSession.cs:90-102`, `WorkflowEditor.cs:1168` (15 s) |
| I | **เซิร์ฟเวอร์ `hello` 10 วิ** — client ส่ง hello ทันทีหลัง connect จึงปกติผ่าน แต่ถ้าการ upgrade/TLS handshake ช้าจน client ยังไม่ได้ส่ง ก็ปิด `4001` (`[สมมติฐาน]` เกิดได้เมื่อ handshake บน 38k ใช้เกิน 10 วิ ซึ่ง TLS+WS upgrade ≈ 5–8 KB อาจใช้ 2–4 วิ ปกติยังรอด แต่ไม่มีที่เหลือ) | `server.ts:113, 3216` |

---

## 2. ชุดงาน

### WP0 — เครื่องมือวัด (ทำก่อน ใช้ตรวจ WP1–WP4 ทุกชิ้น)

เป้า: ทดสอบลิงก์ช้าแบบซ้ำได้ และวัด RAM/GPU จริงของแอป ไม่ต้องเดา

1. **จำลองลิงก์ช้า**: สคริปต์ `scripts/slow-link.mjs` — TCP proxy ธรรมดา (Node) ที่หน่วงและจำกัดความเร็ว ตั้งค่าได้ `--down 5kb --up 3kb --latency 300ms --drop-after N` วาง **ระหว่างไคลเอนต์กับ core ในเครื่อง** (ws:// ไม่ต้องมี TLS) — ใช้ซ้ำใน test อัตโนมัติและทดสอบมือ · (ทางเลือก: Clumsy / NetLimiter ถ้ามี แต่ต้องมีสคริปต์ในรีโปเพื่อให้ agent อื่นรันได้)
2. **test อัตโนมัติ** ฝั่ง core (`packages/core/src/server/*.test.ts` รูปแบบเดิม ดู `npm test`): เปิด server จริง + ws client ต่อผ่าน proxy ตั้ง 5 KB/s ตรวจว่า (ก) socket ไม่ถูกตัดใน 5 นาที ขณะ stream คำตอบ 2,000 token (ข) `chat-send` ถึงภายใน N วิ
3. **วัดทรัพยากร** `scripts/measure-resources.ps1`: เก็บ working set / private bytes ของ `Mimi.exe`, `msedgewebview2.exe` (แยก `--type=gpu-process|renderer`), `node.exe`, `firefox.exe`, และ GPU 3D/Dedicated memory ต่อ pid (`Get-Counter '\GPU Engine(*)\Utilization Percentage'`, `'\GPU Process Memory(*)\Dedicated Usage'`) ทุก 2 วิ เป็น CSV · สถานการณ์วัด: (a) เปิดหน้า chat ที่มีตัวละคร VRM ค้าง 2 นาที (b) พิมพ์ stream คำตอบยาว (c) ย่อหน้าต่าง/คลุมด้วยหน้าต่างอื่น (d) เปิด Workspace + terminal + browser
4. ผลวัด "ก่อนแก้" บันทึกใน `docs/perf-baseline-2026-12-09.md` (ตัวเลขจริง ไม่ใช่เดา) — WP4 ใช้ตัวเลขนี้ตัดสินว่าแก้อะไรก่อน

เสร็จเมื่อ: `node scripts/slow-link.mjs` + test ล้มบนโค้ดปัจจุบันตามสาเหตุ A/B (พิสูจน์สมมติฐานของข้อ 1) และมีไฟล์ baseline

---

### WP1 — ทำให้ลิงก์ช้ามากใช้ได้ (core + ทุกไคลเอนต์)  ← **เร่งด่วนสุด**

แยกเป็น 4 ชิ้นย่อยที่ทำขนานกันได้ ถ้า WP1a (server) ไม่ชนกับ WP1b–d (client)

**WP1a — เซิร์ฟเวอร์** (`packages/core/src/server/server.ts`, `chat-api.ts`)
- **liveness ตาม byte ไม่ใช่ pong**: `socket.on('message')` ทุกครั้งให้ `alive.add(socket)` (ได้ข้อมูลจาก client = ยังมีชีวิต); และถ้ามีข้อมูลค้างส่ง (`socket.bufferedAmount > 0`) แต่ตัวเลขลดลงจากรอบก่อน = ยังส่งอยู่ → ไม่ terminate; terminate เฉพาะเมื่อ **ทั้ง** ไม่มี pong/ข้อความ **และ** `bufferedAmount` ไม่ลดลงติดกัน ≥ 3 รอบ (ค่าอ้างอิงเริ่ม 90 วิ ตั้งผ่าน env `MIMI_WS_DEAD_SECONDS`)
- **`perMessageDeflate`** เปิดที่ `WebSocketServer` พร้อมตั้ง `threshold: 256`, `zlibDeflateOptions: { level: 6 }`, `concurrencyLimit` ต่ำ และ `serverNoContextTakeover: false` (ประหยัดมากกว่า) — **ตรวจว่า Railway proxy / Cloudflare tunnel / gateway (`gateway.ts`) ส่งต่อ extension ได้** ถ้ากลืนก็ต้องมี fallback เป็นไม่บีบ และ test ทั้งสองแบบ · ผลที่คาดหวัง: JSON 5–10 เท่า — **วัดก่อน/หลังด้วย WP0 แล้วบันทึกตัวเลข**
- **รวมก้อน `text-delta`** (coalesce) ต่อ (chatId, socket): สะสม delta ไว้ส่งทุก 150–250 ms (ปรับตาม `bufferedAmount`: ยิ่งค้างมาก ยิ่งรวมนาน สูงสุด ~1.5 วิ) และ **flush ทันที** เมื่อมี `tool-call`/`tool-result`/`run-finish`/`permission-request` (เหตุการณ์ที่ไม่ใช่ delta ห้ามหน่วง) · เฟรมใหม่แบบเบา `{"type":"chat-delta","c":1,"s":1,"t":"…"}` หรือคง `chat-event` เดิมแต่รวมข้อความ — **ต้องรักษาโปรโตคอลเดิม**: เพิ่มโดยไม่เปลี่ยนความหมาย เพราะแอป Windows/Android รุ่นเก่ายังต่ออยู่ (ดู `docs/native/api-versioning.md` ให้ bump `API_VERSION` และใช้ `hello.client.api` แยกว่าไคลเอนต์รองรับหรือไม่ ไคลเอนต์เก่าได้พฤติกรรมเดิม)
- **subscription ต่อแชต**: ไคลเอนต์ที่ส่ง `presence`/`chat-open` แล้วจึงได้ `chat-event` ของแชตนั้น (หรือของแชตที่ตัวเอง busy) — แชตอื่นส่งแค่ `busy`/`chats` ที่เล็กอยู่แล้ว · ไคลเอนต์ที่ไม่ประกาศความสามารถ = broadcast เหมือนเดิม
- **backpressure**: `broadcast` ข้าม/รวมเฟรมที่ "ทดแทนได้" (`chats`, `status`, `settings` ฯลฯ ที่เป็น snapshot ทั้งชุด) ถ้า `client.bufferedAmount` เกิน ~64 KB — เก็บเฉพาะอันล่าสุดต่อ type แล้วส่งตอน `drain`; **ห้ามทิ้ง** เฟรมแบบ event ที่ต้องครบ (`chat-message`, `tool-*`, `run-finish`, `permission-*`)
- **ลดขนาด `welcome`**: ไม่ใส่ `agents` เต็ม (ส่งรายการย่อ — ชื่อ/สถานะ) และให้ `agents-list` ส่งแบบแบ่งหน้า/แยก tool list (agent 401 tool ไม่ควรเดินทางทุกครั้งที่ต่อ) · ชุดขอ 10 ข้อความหลัง `welcome` (`realtime.md` §2.1) เปลี่ยนเป็น **ขอทีละอย่างเมื่อหน้านั้นเปิด** (lazy) อย่างน้อยฝั่งไคลเอนต์ใหม่ — ขั้นต่ำสำหรับแชต = `agents-list` (ย่อ), `chats-list`, `settings-get`
- **ping ระดับแอปตอบทันทีและเล็ก** (มีอยู่แล้ว `case 'ping'` `server.ts:1702` — ตรวจว่าไม่ถูกคิวหลังงานหนัก)
- `HELLO_TIMEOUT_MS` เพิ่มเป็น 30 วิ (`server.ts:113`), ปรับได้ด้วย env

**WP1b — ไคลเอนต์ Windows** (`apps/windows/src/Mimi.Core/Net/MimiSocket.cs`, `MimiSession.cs`, `ViewModels/ChatViewModel.cs`)
- **อัปเดต `lastTraffic` ทุก chunk ที่อ่านได้** ใน `ClientWebSocketConnection.ReceiveAsync` (ไม่ใช่เมื่อเฟรมครบ) — ต้องเพิ่ม callback/event `OnBytes` ใน `IWebSocketConnection` (อย่าลืมตัวปลอมใน `apps/windows/tests/`)
- **heartbeat แบบปรับตามความเร็ว**: วัด RTT ของ ping/pong ล่าสุด + อัตรา byte/s; ค่าตัดสินว่า "ตาย" = `max(30 วิ, 4×RTT เฉลี่ย, เวลาที่เฟรมที่กำลังรับน่าจะเสร็จ)` · ถ้ากำลังรับ byte อยู่ ไม่นับว่าตาย · `Probe` 5 วิ → ปรับเป็นอย่างน้อย 15 วิ และยกเลิกเมื่อมี byte เข้า
- **เลิกส่ง ping ที่ยัดคิวท่อ**: ไม่ส่ง app-level ping ขณะมีเฟรมกำลังรับ/ส่งค้าง (ping ยังเป็นสัญญาณ liveness แต่ถ้าท่ออิ่มอยู่แล้วก็มีสัญญาณอยู่แล้ว)
- **backoff**: 1 → 15 วิ เหมาะกับเน็ตปกติ; เพิ่ม jitter ±20% และไม่รีเซ็ต backoff เป็น 1 วิ เมื่อ `welcome` มา แต่ socket ตายอีกใน < 30 วิ (กันวงต่อ-ตัดถี่ ๆ)
- **ไม่ทำ `Send` แล้วลืม**: `Send(frame)` ปัจจุบันใส่ `waiting` แล้วเงียบ ๆ — ให้ `chat-send` มี **ack timeout** (รอ `chat-ack`/`chat-message` echo เฉพาะ `clientId` นั้น) ถ้าไม่มาใน `max(20 วิ, ขนาดเฟรม/ความเร็วที่วัดได้ ×3)` → **ส่งซ้ำด้วย `clientId` เดิม** (server dedup แล้ว, `chat-api.ts:736`) ครั้งที่ 2, 3 … หน่วงเพิ่มแบบ exponential สูงสุด ~1 นาที, ไม่จำกัดจำนวนครั้งจนกว่าผู้ใช้กดยกเลิก (WP2) หรือ ได้ `chat-ack` · สถานะ pending แสดง "กำลังส่ง… ลองใหม่ครั้งที่ N" (ข้อความใหม่ใน `Strings/en.json` + `th.json`, ดู `PendingStatusOf` ที่ `ChatViewModel.cs:774`) แทนที่จะค้าง "กำลังส่ง" เฉย ๆ
- **`MimiSession.Ask` timeout**: ค่าเริ่มต้น 60 วิ → นับ "เวลาไม่มีความคืบหน้า" ไม่ใช่เวลารวม (ถ้ายังมี byte เข้า = ไม่หมดเวลา) และขยายตามสัญญาณเครือข่ายช้า (`session.SlowLink` true เมื่อ throughput วัดได้ < 20 KB/s → คูณ 5) — แก้ที่เดียวใน `MimiSession.cs:90-102` ไม่ต้องไล่แก้ 15 จุดเรียก
- **`HttpClient`** (`App.xaml.cs:57`): `Timeout = 5 min` เป็น "ทั้งคำขอ" → เปลี่ยนเป็น `InfiniteTimeSpan` + ตั้ง timeout "ไม่มีความคืบหน้า" เอง (ผ่าน `CancellationTokenSource.CancelAfter` ที่รีเซ็ตเมื่อมี byte) · **อัปโหลดแบบ chunk + resume** (WP1e)
- **แสดงสถานะเครือข่ายให้ผู้ใช้เห็น**: ตัวชี้ "เครือข่ายช้า (~5 KB/s)" ในหัวแชต เมื่อวัดได้ว่าช้า — ผู้ใช้จะได้รู้ว่าไม่ได้ค้าง

**WP1c — ไคลเอนต์เว็บ UI / Android-Tauri** (`packages/ui/app.js` ราว 6460–6710)
- ทำข้อเดียวกับ WP1b: liveness ตาม byte (WebSocket API ในเบราว์เซอร์ไม่ให้เห็น chunk → ใช้ `bufferedAmount` ของ socket ขาขึ้น + นับเวลาตั้งแต่ `onmessage` ล่าสุดแต่ **ไม่ปิด socket ถ้ายังมีเฟรมรอ**; ขยายค่า 12 / 18 วิ ที่ `app.js:6574` และ probe 4 วิ `:6597` เป็นแบบปรับตาม RTT ที่วัด)
- ส่งซ้ำ `chat-send` ด้วย `clientId` เดิม + แสดงสถานะ "กำลังลองใหม่"
- ประกาศความสามารถ (`hello.client.caps`) ให้ server ส่งแบบรวม delta / subscription ได้
- อย่าให้ `socket.close()` ถูกเรียกขณะรับเฟรมใหญ่

**WP1d — ไคลเอนต์ macOS** (`apps/macos/.../MimiSocket.swift`): ทำให้เท่ากับ Windows หลังแก้เสร็จ (เอกสาร `docs/native/realtime.md` §7 เป็นสัญญากลาง — **อัปเดตเอกสารตามค่าใหม่**) · ลำดับความสำคัญต่ำสุด ถ้าเจ้าของไม่ใช้ Mac ให้ทิ้งไว้เป็นหมายเหตุ

**WP1e — อัปโหลดไฟล์ทนเน็ตช้า** (core `http-api.ts` + `MimiApi.cs` + `app.js`)
- endpoint ใหม่แบบ resumable: `POST /api/upload/begin` → id, `PUT /api/upload/<id>?offset=N` ก้อนละ 64–256 KB, `GET /api/upload/<id>` ถามขนาดที่ได้รับแล้ว; ส่งต่อได้หลังหลุด · endpoint เดิมคงไว้เพื่อไคลเอนต์เก่า
- ไคลเอนต์ **ย่อรูปก่อนอัปโหลด** (ด้านยาว ≤ 1600 px, JPEG ~80%) เมื่อวัดได้ว่าลิงก์ช้า — รูปจากกล้อง 3 MB → ~200 KB (ลดจาก 10 นาที เหลือ 40 วิ)
- แสดง progress + ปุ่มยกเลิกต่อไฟล์

เกณฑ์เสร็จของ WP1 (วัดผ่าน WP0): ที่ 5 KB/s ลง / 3 KB/s ขึ้น, latency 300 ms —
(1) เปิดแอป → เห็นรายการแชตและพิมพ์ได้ภายใน ≤ 20 วิ (2) ส่งข้อความ 200 ตัวอักษรได้ผลลัพธ์ "ถึง server" ภายใน ≤ 10 วิ (3) stream คำตอบ 1,000 token โดย socket **ไม่หลุดเลย** และข้อความทันตามหลังไม่เกิน ~3 วิ (4) ทิ้งไว้ 10 นาทีไม่มีการ reconnect โดยไม่จำเป็น (5) ถ้าตัดลิงก์ 60 วิแล้วคืน ข้อความที่ค้างถูกส่งเอง **ครั้งเดียว** (ไม่เบิ้ล) · ที่ 56 kbps จริง ๆ ควรลื่นกว่านี้

---

### WP2 — ยกเลิกได้ทุกจังหวะ (ก่อนส่งถึง server, รอคิว, กำลังคิด, กำลัง stream)

เป้า: กดหยุดแล้ว **เลิกเสียเงิน token ทันทีเท่าที่ทำได้** และไม่ต้องรอเครือข่าย

สาเหตุที่เจอ:
1. ปุ่ม/Esc หยุดแสดงเฉพาะเมื่อ `Busy` (server บอกว่า turn วิ่ง) — ข้อความที่ยัง "กำลังส่ง" (pending, ยังไม่ถึง server หรือยังไม่ได้ `chat-ack`) **ไม่มีปุ่มยกเลิก** (`ChatView.Composer.cs:193`, `ChatViewModel.cs:774`)
2. `Stop()` ส่ง `abort` ผ่าน `session.Send` เหมือนเฟรมทั่วไป → ถ้า socket ไม่ Online ก็เข้า `waiting` **ต่อท้าย `chat-send`** → ส่งทั้งคู่หลังต่อใหม่: server เริ่ม turn ก่อน แล้วค่อยได้ `abort` → เสีย token ช่วงนั้น (`MimiSocket.cs:238-252`)
3. `abort` ที่ server (`server.ts:1725-1731`) ทำงานเฉพาะเมื่อ turn **กำลังวิ่งแล้ว** (`activeByChat.get(chatId)`) ถ้าข้อความยังอยู่ในคิวของแชต (turn ก่อนหน้ายังไม่จบ) หรือรอ slot (จำกัด 4 turn ทั้งเซิร์ฟเวอร์ `server.ts:1170`) — `abort` ไม่ทำอะไร ต้องใช้ `queue-cancel` (id ของแถวคิว) ซึ่ง client ไม่รู้ id จนกว่า server ส่ง `queue` มา
4. `abort` ไม่รู้ว่าจะหยุด "ข้อความไหน" — มันหยุด turn ปัจจุบันของแชต ซึ่งอาจเป็นข้อความอื่น (กรณีส่งหลายข้อความ)
5. หยุดแล้วจริง ๆ `abort` ส่งต่อไป `streamText({abortSignal})` (`agent-loop.ts:715-746`) ถูกต้อง — **ตรวจเพิ่ม** ว่า provider ทุกตัวที่ใช้ (รวม runtimes CLI `acp-model.ts`, ตัวที่ไม่ใช่ fetch) ยกเลิก HTTP request ต้นทางจริง ไม่ใช่แค่หยุดอ่าน; และ tool ที่กำลังรัน (`run_shell`, PC agent job) ถูกยกเลิก (`[สมมติฐาน]` ยังไม่ได้ตรวจเส้นทางนี้)

งาน:
- **WP2a เซิร์ฟเวอร์**
  - เฟรมใหม่ `cancel-send {chatId, clientId}`: ทำงานได้ทุกสถานะ — (i) ยังไม่ได้คิว → ทำเครื่องหมาย `clientId` เป็น "ยกเลิกแล้ว" (tombstone `seenSends` ต่อ TTL) เพื่อกัน `chat-send` ที่มาถึงทีหลังไม่ถูกประมวลผล (ลำดับสลับกันบนเน็ตช้า) (ii) อยู่ในคิว/รอ slot → `queue-cancel` ให้ (iii) กำลังวิ่ง → abort ของ turn นั้น **เฉพาะถ้าเป็น turn ของข้อความนี้** (ผูก `clientId` ↔ `activeByChat`) · ตอบ `chat-cancelled {chatId, clientId, state: 'dropped'|'aborted'|'unknown'}`
  - `abort` เดิม: คงไว้ แต่เมื่อไม่มี turn วิ่ง ให้ยกเลิกแถวคิวที่ยัง `waiting` ของแชตนั้นด้วย (ตามที่ client ไม่รู้ id) · **เมื่อ abort แล้ว** ตรวจว่า run ถัดไปในคิวไม่ถูกเริ่มโดยไม่ตั้งใจ (ตั้ง semantics ชัด: `abort` = หยุดตัวที่กำลังตอบ; `cancel-send` = เลิกข้อความนี้)
  - **เซิร์ฟเวอร์ตรวจเอง** ว่า client ที่เริ่ม turn หลุดไปนานเกิน N นาทีและ turn ยัง **ไม่มีเอาต์พุตที่แสดงแล้ว** (ยัง `run-start` ไม่ถึง `text-delta`) → ถามผ่าน setting `abortOnDisconnect` (ค่าเริ่มต้นปิด เพราะอุปกรณ์อื่นอาจดูอยู่) — **ให้ถามเจ้าของก่อนเปิดเป็นค่าเริ่มต้น**
- **WP2b ไคลเอนต์ Windows**
  - **ปุ่มยกเลิกบนแถว pending** ("กำลังส่ง…" / "เข้าคิว…" / "กำลังลองใหม่…"): เปลี่ยน `ChatViewModel` ให้ `CancelPending(clientId)` ทำ — ถ้ายังอยู่ใน `waiting` ของ `MimiSocket` (ยังไม่ออกจากเครื่อง) → **ลบออกจากคิวในเครื่องทันที** ไม่ต้องส่งอะไร (เพิ่ม `MimiSocket.Withdraw(predicate)`); ถ้าส่งไปแล้ว → `cancel-send` ด้วย **ช่องทางลัด** (ข้อถัดไป) แล้วคืนข้อความกลับกล่องพิมพ์ (ใช้ `DiscardPending` ที่มีอยู่ ซึ่งคืน text/files/reply)
  - **เฟรมที่ "ยกเลิก" ต้องแซงคิว**: `Send(frame, priority: true)` สำหรับ `abort`/`cancel-send`/`permission-response` — ไปหัวคิว `waiting` และไม่รอ `welcome` (ถ้า socket เปิดอยู่แต่ยังไม่ Online — เช่นกำลังโหลด `welcome` ก้อนใหญ่ — ส่งเลย); และถ้า socket ตาย ให้ **ต่อใหม่แบบเร่ง** (ข้าม backoff) เพื่อส่งคำสั่งนี้ · ถ้าเปิดแล้วส่งไม่ทัน ให้ทำให้เฟรมเล็กมาก (< 100 byte)
  - **Esc / ปุ่ม Stop แสดงเมื่อ `Busy || มี pending`** (`ChatView.Composer.cs:193`, ปุ่มส่งที่เปลี่ยนเป็นปุ่มหยุด); Esc ครั้งเดียวยกเลิกข้อความ pending ล่าสุดก่อน แล้วค่อยหยุด turn
  - ผู้ใช้ "แทรก" (`Send(queued:false)` ที่เรียก `Stop()` ทันทีหลัง `ChatSend` — `ChatViewModel.cs:1134`) ใช้ `cancel-send` ของข้อความที่ค้าง/abort เฉพาะ turn ที่ตั้งใจ ไม่ใช่ abort ทั้งแชตแบบเดิมที่อาจหยุดผิดตัวเมื่อเน็ตช้าจนเฟรมสลับลำดับ
  - แสดงผลของ "หยุด" ทันทีฝั่ง UI (แถว "กำลังหยุด…") แล้วค่อยยืนยันด้วย `run-finish reason:'aborted'`/`chat-cancelled` — อย่ารอ server จึงเปลี่ยนสถานะ
- **WP2c เว็บ UI / Android** (`app.js`): ทำเหมือน WP2b (ปุ่มหยุดบน bubble ที่กำลังส่ง, เฟรมยกเลิกแซงคิว, ลบจากคิวในเครื่อง)
- **WP2d ตรวจการยกเลิกต้นทาง**: test (mock provider ที่ตอบช้า) ว่า `abort` ทำให้ HTTP/stream ต้นทางปิดภายใน ≤ 1 วิ และ tool shell/PC job หยุด; ถ้า provider ใดไม่หยุด → แก้ที่ provider นั้น · รวมกรณี `stallMs` 120 วิ (`agent-loop.ts:137`) — ไม่ใช่ปัญหาของข้อนี้ แต่อย่าลืมว่าบนเน็ตช้าฝั่ง **server→model** ไม่ช้า จึงคงเดิม

เกณฑ์เสร็จของ WP2 (test ที่ลิงก์ 5 KB/s + `slow-link` สั่งหน่วง): (1) ข้อความที่ยังไม่ออกจากเครื่อง → กดยกเลิก = หายทันที, **ไม่มีเฟรม chat-send ออกไปเลย** (2) ข้อความที่ออกไปแล้วแต่ยังอยู่ในคิว → ยกเลิกแล้ว **ไม่มี turn เริ่ม** (3) กำลัง stream → กดหยุดแล้ว **ไม่มี `text-delta` ใหม่ถูกใช้โมเดลสร้างต่อ** (ตรวจที่ usage/ตัวนับ token ของ mock provider หยุดเดิน ภายใน ≤ 1–2 วิหลัง server รับ abort) (4) ลำดับสลับ (`cancel-send` มาถึงก่อน `chat-send`) ก็ยัง "ไม่เริ่ม turn" (5) `chat-send` ซ้ำด้วย `clientId` เดียวกันหลังยกเลิกไม่เริ่ม turn ใหม่

---

### WP3 — (ไม่ใช่งานแยก) ผูก WP1 + WP2 เข้าด้วยกัน: คิวส่งขาออกที่ชัดเจน

ถ้าอยากให้เป็นโครงสร้างที่เก็บง่าย ให้สร้าง **Outbox** ฝั่งไคลเอนต์แทนการกระจาย logic ใน `MimiSocket.Send`/`ChatViewModel.Deliver`:
`Outbox` เก็บรายการ {clientId, frame, state: queued|sent|acked|failed|cancelled, tries, nextTry} · retry/backoff/ack-timeout/ยกเลิก/แซงคิวอยู่ที่เดียว · ทดสอบหน่วยได้โดยไม่ต้องมี socket จริง (มีรูปแบบ `IWebSocketConnection` ปลอมอยู่แล้ว) — **แนะนำ**: ให้ agent เดียวทำ WP1b ส่วน "ส่งซ้ำ" และ WP2b ส่วน "ยกเลิก" รวมกันที่ Outbox นี้ เพื่อไม่ให้สองงานแก้ `MimiSocket.cs` / `ChatViewModel.cs` ชนกัน

---

### WP4 — RAM / GPU

**ข้อเท็จจริงของเครื่องเจ้าของ**: GTX 1050 Ti 4 GB + จอ 1440p ~100 Hz — แอปที่วาด 3D ทุกเฟรมที่ความละเอียดจอเต็มและ MSAA จะกินการ์ดนี้หนัก แม้ CPU/RAM ยังโล่ง นี่คือจุดสงสัยอันดับ 1 `[สมมติฐาน — ยืนยันด้วย WP0]`

สาเหตุที่เจอในโค้ด:
| # | จุด | หลักฐาน |
|---|---|---|
| R1 | **ตัวละคร VRM วาดไม่หยุด**: `requestAnimationFrame(tick)` วนตลอด ไม่จำกัด FPS (วิ่งตามจอ 100 Hz), ไม่หยุดเมื่อหน้าต่างถูกบัง/ย่อ/ไม่ได้อยู่หน้าแชต, `antialias: true` (MSAA), `setPixelRatio(min(devicePixelRatio, 2))` — ที่ 1440p อาจเป็น canvas ใหญ่มาก | `Assets/web/vrm.html:32-33, 340-358` |
| R2 | **WebView2 หลายตัว**: VRM, terminal (Workspace), browser (Workspace) — แต่ละตัวมี renderer ~100–130 MB + gpu-process ร่วม ~75 MB; วัดตอนนี้ 6 โปรเซส ~380 MB | `VrmView.cs:20`, `Workspace.cs:53`, `Workspace.Browser.cs` |
| R3 | **Firefox** (เบราว์เซอร์ของ agent / PC agent) 7 โปรเซส ~480 MB `[สมมติฐาน: ยังไม่รู้ว่าเป็นของ Mimi]` — ตรวจว่า agent ปิด Firefox เมื่อว่างไหม (`packages/pc-agent/src/browser/session.ts` `close()` ที่ `:515`; หา idle-timeout) | `pc-agent/src/browser/session.ts` |
| R4 | **รูป/พื้นหลัง** (`Assets/backgrounds/*.webp`, แกลเลอรี, wardrobe) ถอดรหัสเต็มความละเอียดเป็น bitmap ในหน่วยความจำ `[สมมติฐาน]` — ตรวจ `StageView`/ChatView ว่า decode ที่ขนาดแสดงผล (`DecodePixelWidth`) หรือไม่ | `Controls/StageView.cs`, `Views/ChatView.Background.cs` |
| R5 | **WinUI**: รายการแชตยาว สร้าง control ทุกแถว (รอบ 24 แก้ฟอร์ม agent แล้ว ด้วย `ItemsRepeater`/`RowFactory`) — ตรวจ timeline ยาว (นับหมื่นข้อความ) ใช้ virtualization ไหม | `ChatView.xaml(.cs)`, `ViewModels/ChatViewModel.cs` `Items` |
| R6 | **core (node)** ปกติ ~80 MB ตอนนิ่ง — ตรวจว่า heap โตตอนมีแชต/agent หลายตัวไหม (`liveTurns`, `seenSends`, ประวัติใน memory) | `server.ts:1226`, `chat-api.ts` |

งาน (เรียงตามผลที่คาด/ความเสี่ยงต่ำ — ตัดสินด้วยตัวเลข WP0):
1. **VRM**: (a) จำกัด FPS = 30 (ตั้ง 24–60 ผ่านการตั้งค่า "คุณภาพตัวละคร: ประหยัด/สมดุล/สูง" ค่าเริ่มต้น **สมดุล = 30 FPS, pixelRatio ≤ 1, ไม่ใช้ MSAA**) โดยใช้ตัวจับเวลาใน `tick` แทน rAF เปล่า (b) **หยุดวาดเมื่อมองไม่เห็น**: `document.visibilityState` + ข้อความ `pause`/`resume` จาก C# เมื่อหน้าต่างย่อ/ไม่ได้อยู่แชต/ตัวละครถูกซ่อน/แอปอยู่ background (`VrmView.cs` ส่ง `PostWebMessageAsJson`; ต้นทาง `MainWindow` มี event active/minimized อยู่แล้ว `attentionClock` ดู `MainWindow.xaml.cs:243-261`) (c) **ลดการวาดเมื่อนิ่ง**: ไม่มีท่า/ไม่พูด → 15 FPS หรือวาดเมื่อมี `dirty` (d) ตัดขนาด canvas ให้เท่าขนาดที่แสดง (ไม่เกิน ~720 px ด้านสูงเป็นค่าเริ่มต้น) (e) `powerPreference: 'high-performance'` ไม่ใช่คำตอบเมื่อมีการ์ดเดียว — ข้าม (f) `renderer.dispose()`/ปล่อย WebView2 เมื่อออกจากหน้าแชตนานเกิน N วิ แล้วสร้างใหม่ตอนกลับมา
2. **WebView2 ร่วม**: ใช้ `CoreWebView2Environment` เดียว (user data folder เดียวกันอยู่แล้ว `App.xaml.cs:161-163`) + `--disable-gpu`-ไม่ (ทำให้ช้า) · ตั้ง `MemoryUsageTargetLevel = Low` เมื่อ pane ไม่ใช่โฟกัส/ซ่อน (WebView2 API `CoreWebView2.MemoryUsageTargetLevel`) · สร้าง terminal/browser WebView2 **เมื่อเปิดแท็บ ไม่ใช่ตอนเปิดหน้า Workspace** และ `Close()` เมื่อปิด
3. **Firefox**: ให้ปิดเองเมื่อ agent ว่างเกิน N วินาที (ค่าเริ่มต้น ~120 วิ) และจำกัดจำนวนแท็บ; ตรวจ `--headless` (`[สมมติฐาน: อาจไม่ใช่ headless]`); แจ้งในหน้า Workspace ว่ากินเท่าไร
4. **รูป**: `DecodePixelWidth/Height` ตามขนาดที่แสดง; พื้นหลังที่ซ่อนอยู่ปล่อยทิ้ง
5. **ลดโปรเซส**: พิจารณาว่า core ในเครื่อง (node) จำเป็นไหมเมื่อผู้ใช้ต่อ core บนคลาวด์ (Railway) — `Mimi.exe --background` + node.exe ถูกเปิดอยู่เสมอหรือเปล่า (`LocalCore.cs`, `App.xaml.cs`) · ถ้าใช้ core ไกลอยู่ ไม่ควรเปิด node ในเครื่อง `[ตรวจก่อน]`
6. **หน้าตั้งค่า "ประสิทธิภาพ"** ในแอป Windows: โหมด ประหยัด/สมดุล/สูง (คุมข้อ 1 + ตัวละคร 3D เปิด/ปิด + แอนิเมชัน WinUI), และแสดงการใช้ RAM/GPU ปัจจุบันของแอป (อ่านจาก `Process` + PDH counters) เพื่อให้เจ้าของเห็นเองว่าอะไรกิน
7. **ตรวจรั่ว**: ใช้ `measure-resources.ps1` วัดเปิดแชต 30 นาที ตัวเลขต้องนิ่ง (private bytes ไม่โตต่อเนื่อง); ถ้าโต ใช้ `dotnet-gcdump`/Edge DevTools (`CoreWebView2.OpenDevToolsWindow`)

เกณฑ์เสร็จของ WP4 (บนเครื่องเจ้าของ GTX 1050 Ti 1440p): (1) แชตเปิด + ตัวละคร 3D โหมดสมดุล: GPU 3D ของ `msedgewebview2 gpu-process` เฉลี่ย **≤ 15%** และ GPU dedicated memory ≤ ~300 MB (2) แอปย่อ/ถูกบัง: GPU ≈ 0%, CPU ≈ 0 (3) รวม RAM ทุกโปรเซสของ Mimi ตอนเปิดแชตตัวละคร ≤ ~700 MB (ตัวเลขเป้าหมาย ปรับหลังเห็น baseline จริง ใน `perf-baseline`) (4) เปิดทิ้ง 30 นาที private bytes ไม่โต > 10% — **ตัวเลขทั้งหมดต้องมาจากการวัดจริง** ไม่ใช่เดา

---

## 3. ลำดับ / การแบ่งให้ agent

```
WP0 (วัด)  ──┬─▶ WP1a (server) ────────┐
             ├─▶ WP1b+WP2b+WP3 (Windows: Outbox/socket/ปุ่มยกเลิก) ─▶ WP1e (upload) 
             ├─▶ WP1c+WP2c (เว็บ/Android)  ← รอสัญญา (เฟรมใหม่) จาก WP1a/WP2a
             ├─▶ WP2a (server: cancel-send)  ← ทำใน server.ts เดียวกับ WP1a → **agent เดียวกัน** 
             └─▶ WP4 (RAM/GPU, ขนานทั้งหมด ไม่แตะ socket)
WP1d (macOS) หลังสุด
```

| agent | งาน | ไฟล์หลักที่แตะ (กันชน) |
|---|---|---|
| **A: core** | WP1a + WP2a + WP2d + WP0 ส่วน test | `packages/core/src/server/server.ts`, `chat-api.ts`, `http-api.ts`, `shared/src/protocol.ts`, `docs/native/realtime.md`, `api-versioning.md` |
| **B: Windows net** | WP1b + WP2b + WP3 (Outbox) + WP1e ฝั่ง client | `apps/windows/src/Mimi.Core/Net/*`, `MimiSession.cs`, `ViewModels/ChatViewModel.cs`, `Views/ChatView.Composer.cs`, `Strings/*.json`, `tests/` |
| **C: เว็บ/Android** | WP1c + WP2c | `packages/ui/app.js` (+ `feature-chat.js`) |
| **D: perf** | WP0 ส่วนสคริปต์วัด + WP4 | `Assets/web/vrm.html`, `Controls/VrmView.cs`, `Views/Workspace*.cs`, `App.xaml.cs`(เฉพาะ WebView2), `pc-agent/src/browser/session.ts` |

ข้อตกลงร่วม: A ต้องเผยแพร่ **สัญญาเฟรมใหม่ก่อน** (ชื่อ/ฟิลด์ของ `cancel-send`, `chat-cancelled`, `chat-delta` หรือรูปแบบรวม delta, `caps` ใน `hello`) เป็นหัวข้อใน `docs/native/realtime.md` ภายในชั่วโมงแรก เพื่อให้ B/C เขียนตรงกันได้ · ทุกอย่าง **ย้อนกลับเข้ากันได้** กับไคลเอนต์รุ่นเก่า (ดู `MIN_CLIENT_API`) — อย่ายก `MIN_CLIENT_API`

## 4. กฎที่ agent ทุกตัวต้องทำ

- `npm run typecheck`, `npm test`, และ `dotnet test apps/windows/tests/Mimi.Core.Tests` ต้องผ่านก่อนส่งงาน (HANDOFF บอกเทสต์ UI FlaUI บางตัวล้มอยู่เดิม — ห้ามนับเป็นความผิดของงานนี้ แต่ต้องรายงาน)
- ทุก bug-fix ที่มีสาเหตุตามข้อ 1 ต้องมี regression test ที่ล้มบนโค้ดเดิม (ใช้ `slow-link` ใน WP0)
- ข้อความ UI ใหม่ใส่ทั้ง `en.json` และ `th.json` (ดู `apps/windows/I18N.md`)
- **ยังไม่ commit / push / deploy** จนกว่าเจ้าของสั่ง (Railway มี volume — deploy ไม่ใช่ zero-downtime ตามบันทึกรอบ 0.10.1 และมี migration เสี่ยงล่ม); ถ้ามี migration ใหม่ต้องถามก่อน
- อัปเดต `HANDOFF.md` รอบใหม่ (รูปแบบเดิม) เมื่อจบ และเขียนสิ่งที่ **ยังไม่ได้ลองด้วยมือ** ให้ชัด
- ห้ามเดาตัวเลขประสิทธิภาพ — ใส่ตัวเลขที่วัดจาก `measure-resources.ps1` / `slow-link.mjs` ทุกครั้งที่อ้างว่าดีขึ้น

## 5. ความเสี่ยง / สิ่งที่ต้องถามเจ้าของก่อน

1. **`abortOnDisconnect`** (server หยุด turn เองเมื่อ client ที่ส่งหลุดนานและยังไม่มีเอาต์พุต) — ประหยัด token แต่ถ้าเปิดบนอุปกรณ์หลายเครื่องอาจหยุดงานที่เจ้าของยังอยากได้ → ค่าเริ่มต้นปิด ถามก่อนเปลี่ยน
2. **ประสบการณ์ที่ลดลง** ตามค่าเริ่มต้นใหม่ของตัวละคร 3D (30 FPS, ไม่ MSAA) — ให้ตัวเลือก "สูง" กลับมาเหมือนเดิม; เจ้าของยอมรับค่าเริ่มต้นแบบ "สมดุล" ไหม
3. **perMessageDeflate** อาจไม่ผ่าน proxy/tunnel บางตัว และกิน CPU ของ Railway เล็กน้อย — วัดก่อนเปิดเป็นค่าเริ่มต้น
4. **Firefox 480 MB** — ถ้าเป็นของเจ้าของเอง ไม่ใช่ของ Mimi ให้ตัด R3 ออก (ตรวจ `Get-CimInstance Win32_Process` ดู parent)
5. ตัวเลข "38–56 kbps" ทดสอบผ่านอะไร (โมเด็มจำลอง, ตั้งค่า throttle ของเครื่อง, หรือเน็ตจริง)? ถ้าเป็น **throttle ที่ปลายสาย Windows** (เช่น NetLimiter/clumsy) ผลอาจต่างจากลิงก์ช้าจริงที่มี latency สูงและ packet loss — WP0 ให้จำลองทั้ง latency 300–800 ms และ loss 2–5% ด้วย

---

## 6. WP5 — agent ค้นเว็บ/เปิดเว็บโดยไม่ต้องต่อ PC agent (เพิ่ม 2026-12-09)

**คำถามเจ้าของ**: ค้นหา/เข้าเว็บไม่ควรต้องมี PC agent ใช่ไหม หรือควรมี "โมเดลสำหรับเข้าอินเทอร์เน็ต" เป็นช่องแยกเหมือน vision/audio

**คำตอบจากโค้ด: ใช่ ไม่ควรต้องใช้ PC agent และตอนนี้ก็ไม่ต้องอยู่แล้ว — ปัญหาคือ agent ไม่มี tool เว็บ หรือถูกห้ามไม่ให้มี**

หลักฐาน:
1. `web_search`, `web_fetch`, `map_search`, `weather` เป็น tool `target: 'core'` — รันบน core เอง (`packages/core/src/tools/web-tools.ts`) ไม่ผ่าน PC agent; `web_search` ไม่มี key ก็ใช้ได้ (ตกไป DuckDuckGo HTML)
2. มีเฉพาะ tool ตระกูล `browser_*` กับ `run_shell`/`read_file` เท่านั้นที่เป็นของ PC (`executor.ts:41-88` ข้อความ `PC_OFFLINE`)
3. **agent จริงในเครื่องเจ้าของ** (`Documents\Mimi\agents\*\agent.md`, ตรวจด้วย grep 2026-12-09): `mimi` (agent หลัก) **ไม่มี `web_search` และไม่มี `web_fetch`**, `tim` มีแค่ `map_search`, มีเพียง `mikang` ที่มี `web_search` (และไม่มี agent ใดมี `web_fetch`) → agent ที่ไม่มี tool เว็บจึงตอบว่าต้องใช้เครื่อง/PC agent
4. preset ที่ให้ตอนสร้าง agent (`agents/presets.ts:33, :53`) มี `web_search` แต่ **ไม่มี `web_fetch`** → ค้นเจอลิงก์แล้วอ่านหน้าไม่ได้ ต้องไปพึ่ง `browser_open` (PC)
5. **กฎความปลอดภัย**: tool ที่ `untrustedInput` (web_search/web_fetch) อยู่ร่วมกับ `run_shell`/overseer powers ไม่ได้ (`tools/registry.ts:17`, `core.ts:1181-1190`, `agent-loop.ts:561`) และ prompt ของ Overseer สั่งให้ "ใช้ `browser_open` สำหรับเว็บ" (`overseer/overseer.ts:24-26, 118`) → agent ที่มีเชลล์ (Overseer, agent ที่เปิด overseer powers, agent เขียนโค้ด) **ค้นเว็บได้ทางเดียวคือผ่าน PC agent** นี่คือสาเหตุที่ "ต้องต่อ PC agent" จริง ๆ
6. ข้อความ error ของ `web_fetch` บอกให้ "ใช้ browser tools" เมื่อหน้าว่าง/JS (`web-tools.ts:336, 342`) โดยไม่รู้ว่า PC ต่ออยู่ไหม — ชี้ไปหาของที่ใช้ไม่ได้

### งานย่อย (ทำตามลำดับ; 5a–5b ถูกและเสี่ยงต่ำ ทำก่อน)

**5a — เปิดทางเว็บให้ agent ที่ไม่มีเชลล์ (ไม่ต้องเขียนโค้ดใหม่ส่วนใหญ่)**
- เพิ่ม `web_fetch` ให้ preset ทุกตัวที่มี `web_search` (`presets.ts`) และเพิ่ม `web_search` + `web_fetch` เป็นค่าเริ่มต้นของ agent หลักที่สร้างใหม่ (ถ้าไม่มีเชลล์)
- **agent ที่มีอยู่แล้ว (`mimi`, `tim`, ฯลฯ) ไม่แก้ไฟล์ของเจ้าของเอง** — ทำหน้า "ความสามารถ" ในฟอร์ม agent ให้มีสวิตช์ **"ค้น/อ่านเว็บ"** ที่เปิดคู่ `web_search`+`web_fetch` ในคลิกเดียว (Windows: `ManagePage.Agent.cs`, `Hub/Catalog.cs`; เว็บ: `feature-agent-tools.js`) และถ้า agent มีเชลล์ให้แสดงเหตุผลว่าทำไมสวิตช์ถูกล็อก (ข้อ 5)
- เติมบรรทัดใน system prompt พื้นฐานของ agent ทุกตัว: ถ้าไม่มี tool เว็บ **ให้บอกว่า "agent นี้ยังไม่ได้เปิดเครื่องมือค้นเว็บ"** ไม่ใช่ "ต้องต่อ PC agent" (ตอนนี้โมเดลเดาเอง)
- แก้ข้อความ error ของ `web_fetch`: ถ้า `pc.online` เป็นเท็จ ไม่ต้องแนะนำ browser tools, ให้บอกว่าหน้านี้ต้องใช้ JavaScript และเครื่องมือเบราว์เซอร์ต้องต่อ PC agent (ดู 5d)
- เกณฑ์เสร็จ: agent ใหม่จาก preset ถาม "ข่าววันนี้" / "สรุปหน้า https://…" ได้ **โดยไม่มี PC agent ต่ออยู่** (test ด้วย mock provider + `PC_OFFLINE` เป็นตัวพิสูจน์ว่าไม่ได้เรียก tool ฝั่ง PC)

**5b — ทำให้ค้นเว็บบน core "นิ่ง" โดยไม่ต้องมี key**
- DuckDuckGo HTML ที่ใช้เมื่อไม่มี Serper key เป็นการ scrape หน้าเว็บ มักโดนบล็อกจาก IP ของ datacenter (Railway) `[สมมติฐาน — ทดสอบจากเครื่องที่ deploy จริง]` และ parser พึ่ง class ของ HTML (`parseDuckDuckGo`) พังง่าย
- เพิ่ม backend ที่เลือกได้ใน "Tool keys": Serper (มีแล้ว), **Brave Search API**, **Tavily**, **SearXNG (URL ของเจ้าของ/ self-host)**, DuckDuckGo (ค่าเริ่มต้นสำรอง) + ตั้งค่า `search_backend: auto|serper|brave|tavily|searxng|duckduckgo` และลำดับ fallback (ตัวแรกล้ม → ตัวถัดไป) พร้อมข้อความชัดเจนเมื่อโดนบล็อกว่าต้องใส่ key ไหน
- cache ผลค้นหา/หน้าเว็บสั้น ๆ (เช่น 10 นาที) ลดการเรียกซ้ำและ token ที่ agent วนค้นซ้ำ
- **ผูกกับ WP1**: ผลค้น/หน้าเว็บ 20,000 ตัวอักษรเป็นก้อนใหญ่ผ่านลิงก์ช้า — ตัวย่อด้วยโมเดล (5c) ยังช่วยลดทั้ง token และขนาดที่ส่งลงเครื่อง

**5c — ช่อง "โมเดลเว็บ" (`web_model`) คู่กับ vision/transcript — ตามที่เจ้าของเสนอ**
- ตำแหน่ง: เพิ่มคีย์ใหม่ `web_model` ข้างกัน `vision_model` / `transcript_model` ในทุกที่ที่คีย์โมเดลอยู่: `providers/settings.ts` (SettingsSchema ราว 72–81), `app/app-settings.ts` (`MODEL_KEYS`, `ModelKey`), `providers/model-requirements.ts` (`MODEL_NEEDS`, `MODEL_CAPABILITY` เพิ่มความสามารถ `web`), `providers/routing.ts` (resolve), `packages/shared/src/protocol.ts` (+ สำเนา `apps/tauri/.../agent-staging/shared` ที่สร้างอัตโนมัติ — ห้ามแก้ตรง ๆ), `ui/app.js`, Windows `Hub/Catalog.cs` + `Strings/en.json`/`th.json`, และ **override รายตัว agent** (agent มี `checkModelChoice` อยู่แล้ว)
- ความหมาย (ให้เลือกโหมดต่อโมเดลที่ตั้ง):
  1. **`digest` (ค่าเริ่มต้น, ใช้ได้กับทุกโมเดล รวม DeepSeek/GLM ที่ใช้อยู่)** — core ค้น/โหลดหน้า แล้วส่งให้ `web_model` (โมเดลถูกและไม่มี tool) สรุปให้ตรงคำถามพร้อมอ้างลิงก์ แล้วคืนสั้น ๆ ให้ agent หลัก → ลด token ของ agent หลักมาก (หน้า 20k ตัวอักษร → ~500) และ **ลดขนาดลงเครื่องบนเน็ตช้า**
  2. **`native`** — ถ้า provider ของโมเดลมี search ในตัว (Gemini grounding, OpenAI web_search, Anthropic web_search, Perplexity Sonar) ใช้ tool ฝั่ง provider เลย ตรวจจากแคตตาล็อกโมเดล (เพิ่ม flag `search` ใน `ModelDef`)
- **ข้อควรรู้ก่อนทำ**: โมเดลที่ `mimi.json` ตั้งอยู่ตอนนี้ (`opencode/deepseek-v4.1-flash`, `glm-5.3-flash`) **ไม่มี search ในตัว** (ดู `modalities` ใน `mimi.json`) → โหมด `native` ไม่ช่วยเจ้าของจนกว่าจะเปลี่ยนไปใช้โมเดล/ผู้ให้บริการอื่น; โหมด `digest` ช่วยได้ทันที และ **ไม่แก้ปัญหา "ไม่มี tool เว็บ" (5a) — ต้องทำ 5a ก่อน**
- เกณฑ์เสร็จ: ตั้ง `web_model` แล้ว tool `web_search`/`web_fetch` (หรือ tool ใหม่ `web_research {question, urls?}` ที่ค้น+อ่าน+สรุปในคำสั่งเดียว ลดรอบวน agent) คืนผลสรุปจากโมเดลนั้น ไม่ได้เรียกโมเดลหลัก; ค่าใช้จ่าย/ token ของโมเดลนี้บันทึกใน `usage` แยกเป็น role `web`

**5d — agent ที่มีเชลล์ (Overseer, agent เขียนโค้ด) ค้นเว็บได้ โดยไม่ต้องพึ่ง PC และไม่ทำลายกฎความปลอดภัย**
- อย่าถอดกฎ "untrusted กับ shell อยู่ด้วยกันไม่ได้" (เป็นกันการฉีดคำสั่งผ่านหน้าเว็บ — `docs/security-review.md`)
- ใช้ **การมอบหมาย**: tool ใหม่ `ask_web {question, urls?}` (risk `read`, `target:'core'`, **ไม่ใช่ `untrustedInput` ต่อ agent ผู้เรียก**) ที่รัน sub-turn ใน core ด้วย agent/โมเดลที่ **ไม่มีเชลล์และไม่มี tool อื่นนอกจาก web_search/web_fetch** (ใช้ `web_model` จาก 5c) แล้วส่งกลับ "ข้อความสรุป" เท่านั้น (ตัดลิงก์/โค้ดที่เป็นคำสั่ง, จำกัดความยาว, ติดป้ายว่าเป็นข้อมูลจากภายนอก) — ผู้เรียกไม่เห็นเนื้อหาเว็บดิบ → การฉีด prompt ต้องผ่านโมเดลที่ไม่มีมือก่อน
- **ต้องให้เจ้าของตัดสินเรื่องความเสี่ยงก่อนทำ** (สรุปจากเว็บยังเป็นข้อความที่ผู้โจมตีมีส่วนกำหนดได้บางส่วน) ถ้าไม่ผ่าน → คงเดิมแต่แก้ prompt/ข้อความ error ให้บอกตรง ๆ ว่า "agent ที่มีเชลล์ค้นเว็บต้องใช้ PC agent หรือ ask_web"
- เปลี่ยน prompt ของ Overseer (`overseer.ts:24-26, 118`) จาก "ใช้ browser_open สำหรับเว็บ" เป็น "ใช้ `ask_web` ก่อน; `browser_open` เฉพาะหน้าที่ต้องล็อกอิน/เรนเดอร์ JS"

**5e — หน้า JavaScript / ต้องล็อกอิน (ที่ `web_fetch` อ่านไม่ได้) โดยไม่ต้อง PC**
- เบราว์เซอร์จริง (`browser_*`) ต้องอยู่บนเครื่องที่มีหน้าจอ/โปรไฟล์ของผู้ใช้ → ยังต้อง PC agent โดยธรรมชาติ และถูกต้องที่เป็นแบบนั้นสำหรับหน้าที่ล็อกอิน
- สำหรับ "เรนเดอร์ JS สาธารณะ" ตัวเลือกเสริม (**ปิดเป็นค่าเริ่มต้น และต้องถามเจ้าของ** เพราะ URL ถูกส่งไปบริการภายนอก — กฎความเป็นส่วนตัว): ผู้ให้บริการ reader/เรนเดอร์ (เช่น Jina Reader, Browserless) ตั้งเป็น fallback ของ `web_fetch` เมื่อหน้าว่าง; หรือ headless Chromium บน core เอง (หนัก — มี Railway RAM/ดิสก์ จึงไม่แนะนำ)
- ถ้าไม่ทำ: อย่างน้อย `web_fetch` ต้องบอกให้ตรง (ดู 5a ข้อ error)

### การแบ่งงาน

| agent | งาน | ไฟล์ |
|---|---|---|
| **E: web** | 5a → 5b → 5c → (5d,5e เมื่อเจ้าของอนุมัติ) | `tools/web-tools.ts`, `agents/presets.ts`, `providers/settings.ts`, `app/app-settings.ts`, `providers/model-requirements.ts`, `providers/routing.ts`, `overseer/overseer.ts`, `shared/src/protocol.ts`, UI (`feature-agent-tools.js`, `app.js`), Windows `Hub/Catalog.cs`, `ManagePage.Agent.cs`, `Strings/*.json` |

ชนไฟล์กับ agent A (WP1a/2a) ที่ `server.ts`/`protocol.ts` — E ควรเริ่มที่ `tools/*` และ `providers/*` ก่อน และ merge `protocol.ts` ทีหลัง A · ทำ 5a ได้ทันที ไม่ต้องรอ WP ใด

### คำถามที่ต้องถามเจ้าของก่อน (WP5)
1. เปิด `web_search` + `web_fetch` ให้ agent `mimi` (และตัวอื่นที่ต้องการ) เลยไหม — ผมไม่แก้ไฟล์ agent ของเจ้าของเอง
2. ยอมรับ `ask_web` (5d) ไหม — เปลี่ยนความเสี่ยงของ prompt-injection เล็กน้อยแลกกับไม่ต้องใช้ PC agent
3. ยอมให้ส่ง URL ไปบริการ reader ภายนอก (5e) ไหม หรือให้ตัดออก
4. จะซื้อ/ใช้ key ของ Serper/Brave/Tavily ไหม (ถ้าไม่ ค่าเริ่มต้น DuckDuckGo ยังไม่นิ่งบน Railway ตามสมมติฐานข้อ 5b)

---

## 7. การตัดสินใจของเจ้าของ (2026-12-09) — ทับข้อความด้านบนเมื่อขัดกัน

### เน็ตช้า / ยกเลิก / ทรัพยากร (§5 ข้อ 1–5)

| ข้อ | คำตอบเจ้าของ | ผลต่อแผน |
|---|---|---|
| 1 `abortOnDisconnect` | **ลองส่งซ้ำ 5–10 ครั้ง จนแน่ใจว่าหลุดจริง ไม่ใช่เน็ตช้า แล้วค่อยตีกลับ** | WP1b/WP3: ส่งซ้ำด้วย `clientId` เดิมสูงสุด **8 ครั้ง** (ตั้งได้ 5–10 ในค่าตั้งค่า) ก่อนนับว่า "ส่งไม่สำเร็จ" และแสดงปุ่ม ส่งใหม่/ยกเลิก — **ห้ามหยุดลองเมื่อยังได้ byte จาก server** (แปลว่าเน็ตช้า ไม่ใช่หลุด) · "หลุดจริง" = ครบ N ครั้ง **และ** ไม่ได้ byte ใด ๆ ตลอดช่วงนั้น (เวลารวมโดยประมาณ 2–3 นาทีด้วย backoff 1→60 วิ) · ฝั่ง server `abortOnDisconnect` **ตีความตามนี้**: grace ≈ เท่ากัน (~3 นาที), หยุดเฉพาะ turn ที่ยังไม่มีข้อความออกจอ และไม่มีอุปกรณ์อื่นที่ `presence.visible` — เป็นการตีความของผู้เขียนแผน ถ้า agent สงสัยให้ถามเจ้าของ |
| 2 ตัวละคร 3D | **(แก้ความเข้าใจ)** เจ้าของ **ทดสอบด้วยโหมด 2D** — ไม่ได้บอกให้เลิก 3D · ทำหน้า "กราฟิก" แบบเกมเป็นตัวเลือก | **VRM/3D ยังเป็นฟีเจอร์เต็ม ห้ามถอด ห้ามเปลี่ยนค่าเริ่มต้นเป็น 2D** · ที่ผมเขียนก่อนหน้าว่า "ค่าเริ่มต้น = 2D / ไม่สร้าง VRM" **ยกเลิก** · และสำคัญกว่า: **เมื่อเจ้าของใช้ 2D แล้วยังกิน RAM/GPU หนัก สมมติฐาน R1 (VRM วาดไม่หยุด) ไม่ใช่สาเหตุของเคสนี้** → WP4 ต้องไล่หาสาเหตุฝั่ง 2D ก่อน (ดู "WP4 แก้ไข 2D" ด้านล่าง) ส่วนการลด FPS/หยุดวาดของ 3D ยังทำ เพราะผู้ใช้ 3D ได้ประโยชน์ |
| 3 `perMessageDeflate` | **ได้** | WP1a เปิดได้เลย แต่ยังต้องวัดก่อน/หลังและมี fallback เมื่อ proxy กลืน extension |
| 4 Firefox ~480 MB | **มาจาก Workspace ที่ใช้ Firefox แทน Chrome** (ตัดสินใจรอบ 2026-12-06) | ตัด R3 ออก (ไม่ใช่ agent browser ที่ค้าง) — ไม่ต้องเขียน idle-kill ของ `pc-agent/src/browser/session.ts` · เก็บแค่ข้อสังเกต: Firefox หลายโปรเซสเป็นเรื่องปกติ ไม่นับเป็นบั๊ก |
| 5 ทดสอบด้วยอะไร | **ผ่าน PC และ Android** | **WP1c (เว็บ UI/Android-Tauri) + WP2c ขึ้นเป็นลำดับเดียวกับ Windows** ไม่ใช่งานรอง · macOS ยังต่ำสุด · WP0 ต้องให้ `slow-link.mjs` ผูก `0.0.0.0` ให้มือถือในวงเดียวกันต่อเข้ามาทดสอบได้ (ใส่คำอธิบายขั้นตอนใน `docs/`) |

**หน้ากราฟิก (WP4, สไตล์เกม)** — หน้าตั้งค่าเดียว มี preset **ต่ำ / กลาง / สูง / กำหนดเอง**: (โหมด 2D/3D เป็นของแต่ละ agent/แชตอยู่แล้ว — **ไม่ย้ายมาหน้านี้**) · FPS ของ 3D (15/30/60/ไม่จำกัด) · ความละเอียดการวาด (50–100%) · anti-aliasing · หยุดวาดเมื่อหน้าต่างถูกบัง/ย่อ (เปิดเสมอใน "ต่ำ/กลาง") · แอนิเมชัน WinUI · พื้นหลังเคลื่อนไหว · เลือกค่าเริ่มต้นจากชื่อ GPU/VRAM (เครื่องนี้ GTX 1050 Ti 4 GB → "กลาง" หรือ "ต่ำ") · แสดง RAM/GPU ปัจจุบันของแอปข้าง ๆ (ข้อ 6 ของ WP4) · เก็บในค่า `ui` ที่ซิงก์ข้ามอุปกรณ์ **เฉพาะ** ข้อที่ไม่ผูกกับเครื่อง (โหมด 2D/3D) ส่วนที่ผูกกับ GPU เก็บต่อเครื่อง
- **หลักฐานเพิ่ม (วัดตอนแอปรัน `--background` ไม่มีหน้าต่าง)**: ยังมี `msedgewebview2` renderer 132 MB + gpu-process 73 MB + browser process 125 MB ค้างอยู่ → **มี WebView2 ถูกสร้างทั้งที่ไม่มีหน้าจอ** — ไม่ใช่ VRM: `VrmView` เรียก `EnsureCoreWebView2Async` เฉพาะตอนมีโมเดลที่ต้องแสดง (`VrmView.cs:44, 119, 164`) ต้องหาว่าเป็นตัวไหน (terminal ของ Workspace `Workspace.cs:1162`? ตัวอย่างตัวละครใน `ManagePage.Character.cs:23`? อย่างอื่น?) แล้วเปลี่ยนเป็นสร้างเมื่อใช้งานจริงและ `Close()` เมื่อไม่ใช้
- **ข้อควรระวังการวัด**: ตัวเลขข้างบนวัดตอน `--background` (ไม่มีหน้าต่าง) **ยังไม่ใช่ตอนใช้งานจริง** — WP0 ต้องวัดตอนเปิดหน้าต่างแชตในโหมด 2D ก่อนเสมอ

### WP4 แก้ไข 2D — สิ่งที่ไล่โค้ดเจอหลังเจ้าของบอกว่าใช้ 2D (ยังเป็นสมมติฐาน ต้องวัดยืนยัน)
เรียงตามความน่าจะเป็นที่กิน RAM/GPU ในโหมด 2D (ทั้งหมดอยู่ใน `apps/windows/src/Mimi.App`):
- **S1 รูปทุกใบถูกถอดรหัสที่ความละเอียดเต็ม** — ค้น `DecodePixelWidth/Height` ทั้งโปรเจกต์ **ไม่เจอเลย** (`Services/Images.cs:34` `new BitmapImage()`, `StageView.cs:218`, `ChatListView.xaml.cs:33` avatar ทุกแถวของรายการแชต `new BitmapImage(new Uri(file))`, `ChatView.Stage.cs:907/1119`, `ChatView.Pictures.cs:68`, `AttachmentView.cs:77`) รูปตัวละคร/พื้นหลัง 2D ขนาด 2000×3000 px = ~24 MB ต่อรูปในหน่วยความจำ (ไม่ใช่ขนาดไฟล์) ที่จอ 1440p และ GPU 4 GB ที่ต้องอัปโหลดเป็น texture ทุกใบ → แก้: ตั้ง `DecodePixelWidth/Height` ตามขนาดที่แสดงจริง (× DPI) ทุกจุด, avatar ในรายการ ≤ 96 px
- **S2 แคชรูปไม่มีเพดาน** — `Images.cs:14` เก็บ `BitmapImage` ทุกใบ **ตลอดอายุแอป** (`Clear()` มี แต่ต้องดูว่าถูกเรียกเมื่อไร) เปลี่ยนชุดแต่งตัว/พื้นหลัง/แกลเลอรีบ่อย ๆ = RAM โตเรื่อย ๆ → แก้: LRU จำกัดตามขนาดไบต์ที่ถอดรหัสแล้ว (เช่น 150–250 MB ปรับได้ในหน้ากราฟิก)
- **S3 แอนิเมชัน "หายใจ" วิ่งไม่หยุด** — `StageView.cs:46-59` `DoubleAnimation` ScaleY 1→1.007 วน `Forever` พร้อม `EnableDependentAnimation = true` (รันบน UI thread ไม่ใช่ compositor) ทำให้แอป **ไม่เคยว่าง** วาดซ้ำทั้ง Image ตัวละคร + ฉากทุกเฟรมตามจอ ~100 Hz แม้ไม่มีอะไรเปลี่ยน (ผลต่างแค่ 0.7% แทบมองไม่เห็น) → แก้: ย้ายไปใช้ Composition animation (ไม่ใช้ dependent animation), หยุดเมื่อหน้าต่างไม่ active/ถูกบัง/ย่อ, ปิดได้ใน "กราฟิก" (ค่า "ต่ำ" = ปิด)
- **S4 ผลเอฟเฟกต์เลเยอร์** — `OpacityTransition` หลายตัว, `ThemeShadow` (`SceneOverlay.cs:43`, `ChatListView.xaml:133`), ไล่สีซ้อนหลายชั้นบนฉาก (`StageView.PaintShade`), ฉากที่ `Clip` เป็น `RectangleGeometry` ทุก `SizeChanged` — ตรวจด้วย PIX/GPU counter ว่าตัวไหนแพง ก่อนแก้
- **S5 WebView2 ที่ค้างโดยไม่รู้ที่มา ~330 MB** (ดูด้านบน)
- **S6 พื้นหลัง/รูปมาทางเน็ตทุกครั้งที่เปิดแอป** — `Images.Load` ดึงผ่าน `api().Bytes(path)` และ "เก็บแคชในหน่วยความจำ" เท่านั้น (ไม่มีแคชบนดิสก์) → รูปเต็มขนาดถูกโหลดใหม่ทุกครั้งที่เปิดแอป **ซึ่งเป็นภาระของ WP1 ด้วย** (เน็ตช้า 5 KB/s โหลดรูป 2 MB = 7 นาที): แคชบนดิสก์ตามค่า `?v=` + ขอขนาดย่อจาก server (`?w=`) + แสดงภาพเบลอ/placeholder ก่อน → เพิ่มเป็น **WP1f**
- **เกณฑ์ WP4 (2D)**: เปิดแชตโหมด 2D ทิ้ง 10 นาที: GPU 3D ของแอป ≤ ~3% และ CPU ≈ 0 เมื่อไม่มีอะไรเปลี่ยน (ไม่มี frame loop ว่างเปล่า) · RAM รวมของ Mimi ตอนเปิด 5 แชต/เปลี่ยนชุด 10 ครั้ง ไม่โตเกิน ~150 MB จากจุดเริ่ม · ตัวเลขทั้งหมดต้องมาจากการวัดจริง (WP0)
- **เกณฑ์ WP4 (3D, สำหรับคนที่ใช้)**: เหมือนข้อ 1 เดิมของ WP4 — ลด FPS/หยุดวาดเมื่อมองไม่เห็นผ่านหน้า "กราฟิก"

### WP5 — ค้นเว็บ

| ข้อ | คำตอบเจ้าของ | ผลต่อแผน |
|---|---|---|
| 1 เปิด web_search/web_fetch ให้ `mimi` | **เจ้าของไปแก้ agent เอง** แค่ให้เอกสารแก่ AI Overseer ว่าทำได้ (Overseer ไม่รู้) | **ไม่แก้ไฟล์ agent ของเจ้าของ** · 5a เหลือเฉพาะ: preset/ค่าเริ่มต้น + สวิตช์ในฟอร์ม + ข้อความ error · **เอกสารให้ Overseer ทำแล้ว** ที่ `packages/core/src/overseer/overseer.ts` หัวข้อ "Reading the web" (แก้ถ้อยคำ "browser tools are the safe way" ที่ทำให้ Overseer เข้าใจผิด + แก้คำอธิบาย Workspace ที่ยังเขียนว่า Chromium) — **ข้อจำกัด:** `ensureOverseer` เขียน prompt ตอนสร้างไฟล์ครั้งแรกเท่านั้น (`overseer.ts` ราวบรรทัด 153) ติดตั้งที่มีไฟล์ overseer อยู่แล้ว (รวม core บน Railway) จะ **ไม่ได้ prompt ใหม่** จนกว่าจะแก้ไฟล์/รีเซ็ต → agent E ควรทำกลไก "คู่มือ built-in ต่อท้าย prompt ตอนรัน" แยกจากส่วนที่ผู้ใช้แก้ได้ เพื่อให้คู่มืออัปเดตถึงทุกเครื่อง (ถามเจ้าของก่อนเปลี่ยนพฤติกรรมไฟล์ที่ผู้ใช้แก้ได้) |
| 2 `ask_web` | **ได้** | 5d ทำได้ (หลัง 5c) · เมื่อสร้างเสร็จต้อง **อัปเดต Overseer prompt** ให้รู้จัก `ask_web` (ตอนนี้ prompt พูดถึงแค่ researcher agent/`agent_message` เพราะ `ask_web` ยังไม่มี — ห้ามอ้างความสามารถที่ยังไม่มี) |
| 3 (ข้อ 5e เรื่องบริการ reader ภายนอก) | เจ้าของตอบเป็น **"ให้ app เด้ง popup ให้ผู้ใช้ล็อกอินเอง agent จะไม่เห็น"** | **ตัด 5e แบบ reader ภายนอกออก (ไม่ทำ)** แทนด้วย **5e ใหม่ = popup ล็อกอิน** ด้านล่าง |
| 4 ใช้ backend ไหน | ถามกลับว่า Claude ใช้ตัวไหน | ตอบในแชต: ไม่ทราบ (ดูคำตอบ) → 5b ใช้ Serper (มีโค้ดแล้ว) เป็นตัวหลัก + Brave เป็นสำรอง |

**5e ใหม่ — popup ล็อกอิน (หน้าที่ต้องล็อกอิน; agent ไม่เห็นรหัสผ่าน)**
- tool `browser_request_login {url, reason}` (risk `network`, ต้อง PC agent): PC agent เปิดหน้าต่าง **เห็นได้จริง (ไม่ headless)** ของโปรไฟล์เบราว์เซอร์ของ agent ที่ URL นั้น และ app ขึ้นการ์ด/popup "ล็อกอินที่นี่ แล้วกด เสร็จแล้ว" — ผู้ใช้พิมพ์รหัสเองในหน้าต่างนั้น (ไม่ผ่านแชต ไม่ผ่าน tool) · พอกดเสร็จ หน้าต่างปิด cookie อยู่ในโปรไฟล์ agent แล้ว agent กลับไปใช้ `browser_open/snapshot` ได้ · tool คืนแค่ "สำเร็จ/ยกเลิก/หมดเวลา" ไม่คืนอะไรจากหน้านั้น
- **จุดที่ต้องเห็นเอง**: ระหว่างผู้ใช้กรอก ห้าม `browser_snapshot`/screenshot ของ agent ทำงานกับหน้านั้น (ล็อกโปรไฟล์ไว้จน "เสร็จแล้ว") ไม่เช่นนั้น agent เห็นรหัสในช่อง (ช่อง password ไม่ปรากฏใน snapshot ปกติแต่ screenshot จะเห็น) — เป็นเงื่อนไขของงาน
- **ต่างจากที่มีอยู่**: `browser_fill_secret` (กรอกจากตู้ลับ), OAuth connector (Gmail ฯลฯ), browser lending (`docs/browser-lending.md`, ยืมแท็บของผู้ใช้) และ Firefox ของ Workspace (ล็อกอินในโปรไฟล์ Mimi ของ **คน** — คนละโปรไฟล์กับ browser ของ agent ตามคู่มือ) — เช็คก่อนว่าทับซ้อนกับ browser lending แค่ไหน อาจต่อยอดแทนสร้างใหม่
- **Android**: ใช้ไม่ได้โดยตรง เพราะ browser ของ agent อยู่บน PC (ถ้าไม่มี PC ต่ออยู่ ก็ไม่มีเบราว์เซอร์ให้ล็อกอิน) — บน Android ให้ใช้ OAuth connector สำหรับบริการที่รองรับ; เฟรม/การ์ดขอล็อกอินที่ไปถึง Android ควรบอกว่า "ทำที่ PC" หรือเปิดหน้าล็อกอินที่ PC · v1 ทำเฉพาะ Windows
- เกณฑ์เสร็จ: ผู้ใช้ล็อกอินเว็บที่ต้อง login ผ่าน popup แล้ว agent อ่านหน้านั้นได้ · ตรวจใน log/ประวัติแชต/tool output **ไม่มีรหัสผ่านหรือ cookie ปรากฏเลย** (test ด้วยรหัสทดสอบ)

**5b ปรับ**: backend ค้นหาหลัก = **Serper** (มีโค้ดและ key slot แล้ว: ผลแบบ Google, ภาษาไทยดี) → เพิ่ม **Brave Search API** เป็นสำรอง; Tavily/SearXNG เป็นทางเลือกท้ายแผน · DuckDuckGo คงเป็น fallback ไม่มี key · โควตาฟรี/ราคาของแต่ละเจ้าไม่ยืนยันในแผนนี้ — ตรวจหน้าราคาจริงก่อนเสนอเจ้าของ

### งานของ Agent E (web) หลังตอบ
1. ~~เอกสาร Overseer~~ ทำแล้ว (แต่ต้องมีกลไกให้ถึงติดตั้งเดิม ตามข้างบน)
2. 5a (preset + สวิตช์ + ข้อความ error) → 5b (Serper หลัก + Brave สำรอง + cache) → 5c (`web_model`) → 5d (`ask_web`, แล้วอัปเดต Overseer prompt) → 5e ใหม่ (popup ล็อกอิน; Windows)
3. **ไม่แตะไฟล์ agent ในเครื่องเจ้าของ**

### 7.1 ข้อมูลอ้างอิงเพิ่ม: "search ไม่ใช่ fetch" (เจ้าของแนบอินโฟกราฟิก 2026-12-09)
อินโฟกราฟิกที่เจ้าของหามา (ระบุท้ายภาพว่า "source snapshot inspected · September 4, 2026" แต่ไม่ทราบว่าใครทำ/ตรวจ source ตัวไหน และเก่ากว่า 3 เดือน, ยังไม่ได้ยืนยันกับเอกสารทางการ — ใช้เป็น **แนวทางออกแบบ** ไม่ใช่ข้อเท็จจริงเรื่อง backend ของเจ้าไหน) แยกสองท่อ: (1) ค้นหา = เทิร์นแยกที่ใช้โมเดลค้นหา คืนเฉพาะ ชื่อ+URL+ข้อค้นพบ กลับเข้าบทสนทนาหลัก (2) อ่านหน้า = GET → แปลง HTML เป็น Markdown → ให้โมเดลเล็กสกัดคำตอบตามคำถาม → ส่งเฉพาะคำตอบกลับ (Markdown ดิบเฉพาะกรณีไว้ใจได้)
ตรงกับ 5c/5d ของแผนนี้ และเพิ่มสองข้อให้ Agent E:
- **`web_fetch` แปลง HTML → Markdown** (เก็บหัวข้อ ลิสต์ ลิงก์ ตาราง) แทน `pageText` (`tools/web-tools.ts:113`) ที่ตัด tag ทิ้งหมด — โมเดลอ่านโครงสร้างหน้าได้ดีกว่ามาก
- **`web_fetch {url, question?}`**: ถ้ามี `question` และตั้ง `web_model` ไว้ → โมเดลเล็กสกัดคำตอบจากหน้า (prompt = คำถาม + Markdown ของหน้า) แล้วคืนเฉพาะคำตอบ ไม่ส่ง 20,000 ตัวอักษรเข้าบทสนทนาหลัก (ประหยัด token และ **ประหยัดขนาดที่ส่งลงเครื่องบนเน็ตช้า**) · ไม่มี `question` → คืน Markdown ดิบเท่าเดิม · ผลของโมเดลสกัดยังติดป้าย untrusted
- `web_search` / `ask_web` เป็นเทิร์นย่อยแยก: คืนเฉพาะ ชื่อ + URL + ข้อค้นพบสั้น ๆ (ไม่คืนหน้าเต็ม)

### 7.2 เอกสารทางการ: Claude API web search tool (อ่านจริง 2026-12-09)
แหล่ง: https://platform.claude.com/docs/en/agents-and-tools/tool-use/web-search-tool — เป็นเอกสารของ **Claude API** (ผู้ใช้ API เรียกใช้) ไม่ใช่เอกสารของ Claude Code/แอป Claude และ **ไม่ได้ระบุว่า backend ค้นหาเป็นเจ้าไหน และไม่ได้พูดถึงโมเดลค้นหาแยก** — จึงยังตอบไม่ได้ว่าใช้ Brave หรือไม่ (ห้ามเขียนในโค้ด/เอกสารของ Mimi ว่า Anthropic ใช้เจ้าไหน)
สิ่งที่หน้านี้ยืนยัน และเกี่ยวกับ 5c โหมด `native` (ใช้ได้เมื่อเจ้าของเลือกโมเดล Claude ผ่าน Anthropic API เท่านั้น — โมเดลใน `mimi.json` ตอนนี้ไม่ใช่):
- เป็น **server tool**: Anthropic รันการค้นหาเอง วนได้หลายครั้งใน request เดียว · ชื่อ tool `web_search`, เวอร์ชัน `web_search_20250305` (พื้นฐาน), `web_search_20260209` (+dynamic filtering ที่ให้ Claude เขียนโค้ดกรองผล), `web_search_20260318` (+`response_inclusion`)
- พารามิเตอร์: `max_uses` (จำกัดต่อเทิร์น, ค้นล้มก็นับ), `allowed_domains` **หรือ** `blocked_domains` (ใส่ทั้งสองได้ 400), `user_location` (type `approximate`; city/region/country/timezone), `allowed_callers`
- ผลลัพธ์มี `url`, `title`, `page_age`, `encrypted_content` (ต้องส่งกลับเหมือนเดิมในเทิร์นถัดไป); **citation เปิดตลอด** (`cited_text` ≤ 150 ตัวอักษร) และต้องแสดงที่มาต่อผู้ใช้ปลายทาง · error คืน HTTP 200 พร้อม `web_search_tool_result_error`
- ราคาในหน้า: **10 ดอลลาร์ต่อ 1,000 ครั้งค้น** + ค่า token ปกติ (ผลค้นนับเป็น input token; ค้นล้มไม่คิดเงิน) — ตรวจหน้าจริงอีกครั้งตอนทำ เพราะราคาเปลี่ยนได้
- เวอร์ชัน 20260209 ขึ้นไป **ไม่เข้าเกณฑ์ ZDR/HIPAA โดยปริยาย** (เพราะ dynamic filtering) — ถ้าตั้ง `allowed_callers: ["direct"]` จะปิดส่วนนั้น
- หน้านี้ **ไม่มีเรื่อง prompt injection** (ซึ่งเป็นเหตุผลที่ Mimi ยังต้องคงกฎ untrusted/shell) และพูดถึง web fetch แค่ในลิงก์ "next steps" — **ยังไม่ได้อ่านหน้า web fetch tool** ถ้า Agent E จะอ้างว่า fetch สกัดด้วยโมเดลเล็ก ต้องอ่านหน้านั้นเองก่อน
- ฝั่ง Mimi ต้องตรวจว่า provider package ที่ใช้ (`@ai-sdk/anthropic`) เปิด tool ฝั่ง provider นี้ได้และจัดการ `encrypted_content` ให้ครบหรือไม่ ก่อนสัญญาว่าโหมด `native` ใช้งานได้

### 7.3 เป้าหมายจริงของ `web_model` = **ราคา** (เจ้าของชี้แจง 2026-12-09) — ทับความหมายของ 5c ที่เน้นโหมด native
เหตุผล: agent หลักใช้โมเดลแพง แต่งานอ่านหน้าเว็บ/สกัดข้อมูลไม่ต้องใช้โมเดลแพง → ให้โมเดลถูก (เจ้าของยกตัวอย่าง mimo) อ่านหน้าแทน แล้วส่งเฉพาะคำตอบสั้น ๆ กลับไปที่โมเดลแพง
- **โหมด `digest` คือหัวใจ** (โหมด `native` ของ Claude API ใช้โมเดลตัวเดียวกับ agent หลัก จึง **ไม่ประหยัด** — ลำดับความสำคัญต่ำสุด)
- **ลำดับ fallback** (ตามรูปแบบ `providers/routing.ts:88-93`, ต่อ capability ใหม่ `web`): `agent.web_model` → `defaults.web_model` → **`small_model`** → `model` (แนะนำให้ตกไป `small_model` ก่อน เพราะเป็นโมเดลถูกที่เจ้าของตั้งไว้แล้ว ทำให้ได้ผลประหยัดทันทีแม้ยังไม่ตั้ง `web_model`; ถ้าไม่มีทั้งคู่ก็ใช้ `model` และ **ต้องบอกผู้ใช้ว่าไม่ได้ประหยัด**) · ตั้งต่อ agent ได้ (routing รองรับ override ใน frontmatter อยู่แล้ว)
- **ที่มาของการประหยัด (แก้ถ้อยคำเดิมให้แม่นขึ้น)**: หน้าเว็บที่เข้าบทสนทนาหลักถูกส่งซ้ำทุกรอบของ agent loop ที่ตามมา (จนกว่าจะ compaction) แต่ถ้า provider มี cache ส่วนที่ซ้ำคิดแค่ราคา cache read (ของ Gemini 4 Argon = 1/20 ของ input) ดังนั้น **ส่วนใหญ่ของการประหยัดมาจากการอ่านครั้งแรกที่ไม่ผ่าน cache** ส่วนรอบต่อ ๆ ไปประหยัดเพิ่มอีกเล็กน้อย · digest ทำให้ก้อนนั้นเหลือไม่กี่ร้อย token · โมเดลถูกจ่ายค่าอ่านหน้าแค่ครั้งเดียว
- **ตัวอย่างคำนวณ (สมมติฐานของผู้เขียนแผน ไม่ใช่ผลวัด)**: ราคาต่อ 1M token — Gemini 4 Argon (จากภาพที่เจ้าของส่ง 2026-12-09) input $4.00 / output $20.00 / cache read $0.20; mimo-v2.6-flash $0.14 / $0.28 / $0.0028; deepseek-v4.1-flash $0.15 / $0.60 / $0.003 (**ราคาของ mimo/deepseek ในที่นี้ดึงจาก `/models` ของ OpenCode 2026-12-09 — ค่าใน `mimi.json` ผิดจากนี้ ดู §7.5**) · สมมติ 3 หน้า หน้าละ ~10,000 token, หน้าอยู่ในบริบทต่ออีก 5 รอบ (ผ่าน cache), digest เหลือ ~300 token/หน้า
  - ไม่ digest: อ่านครั้งแรก 30,000 × $4/1M = $0.120 + รอบต่อ 5 × 30,000 × $0.20/1M = $0.030 → **≈ $0.15**
  - digest ด้วย mimo: mimo อ่าน 30,000 × $0.14/1M = $0.0042 + เขียน 900 × $0.28/1M = $0.00025; Argon อ่านสรุป 900 × $4/1M = $0.0036 + รอบต่อ 5 × 900 × $0.20/1M = $0.0009 → **≈ $0.009** (ถูกลง ~17 เท่า)
  - digest ด้วย deepseek flash: ≈ $0.010 (และ **ช่วงเวลา peak ราคา ×2** ตาม §7.5)
  - ตัวเลขจริงขึ้นกับ: ขนาดหน้า (ภาษาไทยใช้ token มากกว่าภาษาอังกฤษต่อตัวอักษร), จำนวนรอบที่เหลือ, cache ติดจริงไหม, และ output ของ Argon ($20/1M) ที่ digest **ไม่ได้ลด** (ลดเฉพาะส่วน input ที่เป็นหน้าเว็บ) — ต้องวัดตามข้อถัดไปก่อนอ้างกับเจ้าของ
- Gemini 4 Argon ยังไม่มีใน `mimi.json` (provider `opencode` มีเฉพาะ deepseek/glm/mimo) — ถ้าเจ้าของใช้ ต้องมีรายการราคาใน catalog/override เพื่อให้ `usage/` คำนวณค่าใช้จ่ายถูก
- **ต้องวัดจริงก่อนอ้างตัวเลข**: เทสต์เปรียบเทียบงานเดียวกัน (ค้น+อ่าน 3 หน้า) ระหว่าง "ไม่มี digest" กับ "มี digest" ด้วย mock provider/usage ที่บันทึกไว้ แล้วรายงาน token และ USD ของโมเดลหลักกับโมเดลเว็บแยกกัน (ใช้ราคาจาก catalog ใน `providers/pricing.ts` ไม่ใช่ตัวเลขที่เดา)
- **ข้อเสียที่ต้องมีทางออก**: โมเดลถูกอาจสกัดพลาด/ตกข้อมูล และข้อความดิบที่ agent หลักต้องการจริง (โค้ด ตาราง ตัวเลขแม่นยำ) หายไป → `web_fetch` ต้องมีพารามิเตอร์ `raw: true` (หรือไม่ส่ง `question`) เพื่อขอหน้าดิบ, ให้ digest คืน "คำตอบ + ข้อความที่อ้างจากหน้า (ย่อ) + URL" เสมอ, และจำกัดโมเดลเว็บให้ต้องมี context พอกับหน้า (ตัดหน้าเป็นช่วงถ้ายาวเกิน)
- **การบันทึกค่าใช้จ่าย**: usage ของโมเดลเว็บต้องบันทึกเป็น role `web` แยกจาก role chat (ดู `usage/`) เพื่อให้เจ้าของเห็นว่าประหยัดได้จริง และให้ **budget ต่อ trace** (`E-BUDGET`) นับรวมทั้งสองโมเดล — ตรวจว่าตอนนี้ budget นับ sub-call ของโมเดลอื่นอย่างไร
- `web_search` (Serper/Brave) ไม่ต้อง digest: ผลเป็น snippet สั้นอยู่แล้ว ค่าใช้จ่ายเป็นต่อครั้งค้น ไม่ใช่ token — digest เกี่ยวกับ `web_fetch` เป็นหลัก

### 7.4 WP6 — ราคาและตัวเลือกโมเดลต้องไม่รั่วไปถึงลูกค้า (เจ้าของชี้ 2026-12-09)
**ปัญหาที่ตรวจเจอ**: `mimi.json` ที่ root ถูก **แพ็กไปกับทุกตัวติดตั้งและ image** (`scripts/pack-core.mjs:24` คัดลอก `mimi.json` เข้า `core/`; `Dockerfile:24`; `docker-compose.yml:18`) และไม่อยู่ใน `.gitignore` ลูกค้าที่ได้แอปจึงเห็นว่าเจ้าของใช้ผู้ให้บริการ/เกตเวย์ไหน (`https://opencode.ai/zen/go/v1`), โมเดลอะไรต่อบทบาท (chat/vision/transcript), และราคาต่อโมเดลที่ใส่ไว้มือ — ในไฟล์ **ไม่มี API key** (มีแค่ชื่อ env `OPENCODE_API_KEY`) ตรวจแล้ว · repo ตาม `package.json` คือ `Nbcybg/Project-Mimi` (AGPL) ผมตรวจไม่ได้ว่าเป็น public หรือ private (ไม่มี `gh` ในเครื่อง) — ถ้า public ไฟล์นี้เปิดอยู่แล้ว
**หลักการใหม่ (เจ้าของกำหนด)**: ราคามาจาก **ผู้ให้บริการ** ไม่ใช่ที่เจ้าของพิมพ์เอง; ถ้า API ไม่บอก → ไม่ต้องมี หรือ **ให้ผู้ใช้กรอกเอง**
1. **ลำดับแหล่งราคา**: (a) API ของผู้ให้บริการเมื่อมีราคา (ถ้ารายการ `/models` ของ provider นั้นส่งมา — ตรวจรายเจ้า เช่น `providers/discovery.ts`) → (b) แคตตาล็อกสาธารณะ models.dev (ข้อมูลทั่วไป ไม่บอกว่าเจ้าของเลือกอะไร) → (c) **ผู้ใช้กรอกเองต่อโมเดล** ในหน้า Hub → โมเดล/พูลโมเดล เก็บใน user settings (ไม่ใช่ใน repo) → (d) ไม่ทราบ = ไม่มีราคา
2. **"ไม่ทราบราคา" ต้องไม่เป็น $0**: ตอนนี้ `estimateCost` คืน 0 เมื่อไม่มีราคา (`providers/pricing.ts`, `registry.ts:64`) จึงทำให้หน้าใช้งาน/budget ต่อ trace ต่ำกว่าจริงเงียบ ๆ → เก็บเป็น `unknown` แยกจาก 0, แสดง "ไม่ทราบราคา — ค่าใช้จ่ายไม่ครบ" และให้ budget บอกว่านับไม่ครบ (ไม่ใช่ปล่อยผ่าน)
3. **`mimi.json` ที่แพ็กต้องเป็นค่าเริ่มต้นกลาง ๆ**: ไม่มี provider/เกตเวย์/โมเดล/ราคาของเจ้าของ — ติดตั้งใหม่ให้ผ่าน setup wizard เลือกผู้ให้บริการและใส่ key เอง · ค่าของเจ้าของย้ายไปไฟล์ส่วนตัว (`MIMI_CONFIG` ชี้ไปนอก repo หรือในโฟลเดอร์ผู้ใช้) และเอา `mimi.json` ของ repo ออกจากการแพ็ก หรือแทนด้วย `mimi.example.json` · **การเปลี่ยนนี้กระทบ core ที่ deploy บน Railway และเครื่องเจ้าของที่อ่านไฟล์นี้อยู่ — ห้ามลบ/แก้ `mimi.json` ปัจจุบันจนกว่าจะมีไฟล์ส่วนตัวรองรับและเจ้าของยืนยัน**
4. ราคาที่ผู้ใช้กรอกซิงก์ข้ามอุปกรณ์ผ่านค่า `ui`/settings ของ core ได้ (ไม่ใช่ในแอป) และ override ราคาจาก models.dev ได้
5. ตัวเลขราคาในเอกสาร/ตัวอย่างของแผนนี้เป็นตัวอย่างเท่านั้น — **ห้ามคัดลอกไปไว้ในโค้ดหรือ default config**
เกณฑ์เสร็จ: แพ็กตัวติดตั้งแล้วค้นทั้งโฟลเดอร์ `core/` ไม่พบชื่อ `opencode`/โมเดล/ราคาของเจ้าของ · ใส่โมเดลที่ไม่มีราคา → หน้าใช้งานขึ้น "ไม่ทราบราคา" ไม่ใช่ $0 · ผู้ใช้กรอกราคาแล้วคำนวณถูก · ผู้ใช้ใหม่ผ่าน wizard ได้โดยไม่ต้องแก้ไฟล์

### 7.5 ดึงราคาจาก API ของผู้ให้บริการ (เจ้าของเสนอ — **ตรวจแล้วทำได้จริง** 2026-12-09)
ผมเรียก `/models` สาธารณะของสองเจ้าจากเครื่องนี้ (ไม่ต้องใช้ key, ไม่ส่งข้อมูลส่วนตัว) ได้ผลดังนี้:
- **OpenRouter** `https://openrouter.ai/api/v1/models` (475 โมเดล) — `pricing.prompt`, `pricing.completion`, `pricing.input_cache_read`, `pricing.input_cache_write` เป็น **สตริงราคาต่อ 1 token (USD)** → คูณ 1,000,000 · มีคีย์อื่นเช่น `image`, `audio`, `web_search`, `internal_reasoning`
- **OpenCode** `https://opencode.ai/zen/go/v1/models` (37 โมเดล) และ `https://opencode.ai/zen/v1/models` (116 โมเดล) — ทุกโมเดลมี `cost.text.input.price`, `cost.text.input.cache.read`, `cost.text.output.price` (USD ต่อ 1M token) และ `limit.context/output`, `modalities`, `capabilities` · **`gemini-4-argon` ตรงกับภาพที่เจ้าของส่ง** (input 4 / output 20 / cache read 0.2) → ยืนยันว่าเป็นแหล่งเดียวกับหน้าราคา
- **ราคาไม่ใช่ตัวเลขเดียว**: OpenCode ส่ง `cost.multipliers[]` เป็นเงื่อนไข เช่น `deepseek-v4.1-flash` **×2 เฉพาะวันจันทร์–ศุกร์ UTC 01:00–04:00 และ 06:00–10:00**, บางรุ่น ×0.5 ถ้าวันที่ก่อนกำหนด (`when.date.lt`) หรือเป็น batch (`when.batch.equals`) → ต้องคำนวณตามเวลาจริงของการเรียก ไม่ใช่ตัวเลขเดียว
- **ค่าใน `mimi.json` ผิดจากผู้ให้บริการ** (เทียบวันนี้): `deepseek-v4.1-flash` ใน `mimi.json` 0.28 / 0.42 / cache 0.028 แต่จริง **0.15 / 0.60 / 0.003**; `glm-5.3-flash` 0.5 / 2.0 / 0.05 แต่จริง **0.15 / 0.5 / 0.03**; `mimo-v2.6-flash` 0.5 / 2.0 / 0.05 แต่จริง **0.14 / 0.28 / 0.0028** · **และ context** ในไฟล์ตั้งไว้ 128,000 / 200,000 / 200,000 แต่จริง **~1,000,000 ทั้งสามรุ่น** — ผลคือ compaction (`threshold 0.65` ของ context) ถูกสั่งเร็วเกินจริงหลายเท่า เสียทั้ง token และคุณภาพบทสนทนา · ข้อนี้เกิดตามหลักฐานจากการเทียบ ไม่ได้รัน core จริงดู — ให้ agent ยืนยัน
**ข้อกำหนดของ WP6 ที่ปรับตามนี้ (ทับ §7.4 ข้อ 1):**
1. ขยาย `discoverModels` (`providers/discovery.ts`) ให้ `DiscoveredModel` ส่ง `cost` และ `limit` กลับ โดย **ตรวจรูปแบบจากฟิลด์ที่มี ไม่ใช่เดาจากชื่อผู้ให้บริการ**: มี `pricing.prompt` = สไตล์ OpenRouter · มี `cost.text.input.price` = สไตล์ OpenCode · มี `cost.input` = สไตล์ models.dev · ไม่มี = ไม่ทราบ (ปัจจุบันอ่านแค่ `id`/`name`/`context_length` — `discovery.ts:73-80`)
2. ลำดับความสำคัญ: **ราคาที่ผู้ใช้กรอก > ราคาจาก API ผู้ให้บริการ > models.dev > ไม่ทราบ** · ราคาจาก API เก็บแคชในโฟลเดอร์ข้อมูลของผู้ใช้ (ไม่ใช่ใน repo) รีเฟรชตามรอบ (เช่น 6–24 ชม. และตอนเชื่อมต่อ provider) ล้มเหลวก็ใช้ของเดิมที่แคช
3. `estimateCost` (`providers/pricing.ts`) รับ **เวลาของการเรียก (UTC) และ batch flag** แล้วใช้ `multipliers` ที่เงื่อนไขตรง (`utc_days`, `utc_hours`, `date`, `batch`) — ตัวประเมินเงื่อนไขเขียนแบบจำกัดชุด (whitelist ของคีย์ที่รู้จัก) เจอคีย์ไม่รู้จัก → ใช้ราคาฐานและติดป้าย "อาจไม่ตรง" ไม่ใช่เดา
4. ใช้ `limit.context/output` จากผู้ให้บริการด้วย เพื่อแก้ปัญหา compaction เร็วเกิน (ผู้ใช้ override ได้ที่ `compaction.context_cap` ที่มีอยู่แล้ว)
5. คำนวณค่าใช้จ่ายแยกโมเดลบทบาท `web` (ดู §7.3) ด้วยราคาชุดเดียวกัน
เกณฑ์เสร็จเพิ่ม: เชื่อมต่อ OpenRouter และ OpenCode ในเครื่องทดสอบแล้วราคา/context ตรงกับ `/models` ของเจ้านั้น (test ด้วย fixture ที่บันทึกไว้ ไม่ยิงเน็ตจริงใน `npm test`) · ตัวอย่าง `deepseek-v4.1-flash` ช่วง peak คิด ×2 ช่วงอื่นคิดปกติ · ถอดราคา/context ที่พิมพ์มือใน `mimi.json` ออกได้โดยพฤติกรรมไม่เสีย
