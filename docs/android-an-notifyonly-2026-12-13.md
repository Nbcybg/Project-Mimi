# AN รอบใหม่ (notifyOnly / AN3 / AN7 / backoff / 4003) — 2026-12-13

ทำต่อจาก [`plan-2026-12-10-android.md`](plan-2026-12-10-android.md) บนเครื่องจริง **Samsung SM-N975F, Android 12 (SDK 31), arm64-v8a** ผ่าน adb/USB
APK ที่ติดตั้ง = APK ล่าสุดจาก `apps/tauri/out` (ตรวจไบต์ตรงกันแล้ว)

| | |
|---|---|
| APK | `mimi-tauri-0.1.0-arm64-20261212-234143.apk` (9,824,898 B) SHA-256 `653540506D0A0E1AF6BB132FC588673D2409BA3D50B221F1659A958A5B9E4728` |
| APK ที่ติดตั้งบนเครื่อง | ดึง `base.apk` กลับมาแล้ว hash ตรงกับ APK ข้างบนทุกไบต์ (lastUpdateTime 2026-12-13 00:11:16) |
| UI ที่ฝัง | `packages/ui/app.js` SHA-256 `D23CF4273130C45F5A627D17BCB96C3075F1C1B020E4DDAEE558A49132D0B7AA` (hash ปัจจุบันของไฟล์ตรงกับที่บันทึกตอน build) |
| core ทดสอบ | `apps/tauri/scripts/test-core.mjs` (workspace ชั่วคราว, mock model สตรีม 600 token × 40 ms, token ทดสอบ) |
| ตัววัด | `apps/tauri/scripts/ws-meter.mjs` + เน็ตช้า `scripts/slow-link.mjs` |

หมายเหตุ: ในรอบนี้ core เปิด `perMessageDeflate` (client ที่เสนอ) ทำให้ frame ถูกบีบอัด ตัววัดต้นทางถอด JSON ไม่ได้
ผมจึงใช้สำเนาใน `apps/tauri/out/an-2026-12-13/ws-meter-deflate.mjs` ที่เพิ่มการถอด deflate (context takeover ต่อทิศทาง)
**ไบต์ทั้งหมดยังนับจาก TCP จริงบนสาย** ส่วนชนิดข้อความถอดหลัง decompress

## 1. notifyOnly: ไบต์ของ connection `tauri-android`

`hello` ของบริการ (OkHttp) 159 B · `welcome` **187 B บนสาย / 298 B หลังถอด**:

```json
{"type":"welcome","agents":[...],"busy":false,"pendingPermissions":[],"version":"0.11.0","api":3,
 "minClientApi":1,"lite":true,"notifyOnly":true,"caps":["notify-only"]}
```

- **idle** (230 วินาที, tick ทุก 10 วิ): ลง 30 B + ขึ้น 90 B = **~1.9 KB/ชั่วโมง** (มีแต่ ping/pong)
- **ระหว่างแชตอื่นสตรีม 600 token**: connection เดิมไม่ถูกตัด ไม่ reconnect
  - ชนิดที่ได้รับระหว่างสตรีม: มีแต่ `ping`/`pong` — **ไม่มี `chat-event`/`chat-turn-messages`/`chat-message`/`queue`/`busy` เลย**
  - ตัวเลขต่อ turn: **0 B ของข้อมูลแอป** (ping/pong TCP รวม ~6 B ลง / ~6 B ขึ้นต่อ 30 วิ)
  - เทียบก่อนแก้ (2026-12-10, บันทึกใน `docs/android-an1-2026-12-10.md`): **~82.9 KB/turn** (chat-event 73,027 B + chat-turn-messages 6,171 B + อื่น ๆ) และถูกตัด connection ที่ 120.6 วิกลางสตรีม
  - ค่า ~822 B/turn ที่คาดไว้ **ไม่ตรงกับการวัดนี้**: ได้ 0 B เมื่อหน้าแอปเปิดดูแชตอยู่ และได้ `notification` 177 B บนสาย (187 B welcome + 177 B notify = 364 B) เมื่อแอปอยู่เบื้องหลัง/ล็อกจอ
- **slow-link 6 KB/s down / 3 KB/s up / 300 ms**: connection ของบริการอยู่นิ่ง **427 วินาที** ไม่มี close/reconnect ข้ามสตรีม 600 token เต็มรอบ (หน้าแอปโหลดสตรีม ~80 KB ไปด้วย) ได้ welcome 187 B + notification 177 B เท่านั้น

## 2. AN3: แตะแจ้งเตือน → เปิดแชตของแจ้งเตือน

สองแชต: chat 1 = direct `mimi`, chat 2 = group `AN3 second` (mimi, tim) · ข้อความแจ้งเตือน `💬 mimi · AN3 second`

| สถานะ | วิธี | ผล (`chat-open` ที่หน้าแอปส่ง) |
|---|---|---|
| ปิดสนิท | `am force-stop` แล้ว `am start --ei mimi_chat 2` (force-stop ลบแจ้งเตือน จึงใช้ intent แทนการแตะ ตามที่ตกลง) | เปิด `AN3 second` · `chat-open 2` สองครั้งตอน cold start ไม่มี chat-open ของแชตอื่น |
| เบื้องหลัง (หน้าแอปอยู่ chat 1) | แตะแจ้งเตือนในถาด | เปิด `AN3 second` · `chat-open 2` **ครั้งเดียว ไม่มี `chat-open 1` ตามมาทับ** |
| หน้าจอเปิดอยู่ (อยู่ chat 1) | แตะแจ้งเตือนในถาด | เปิด `AN3 second` · `chat-open 2` **ครั้งเดียว ไม่มี `chat-open 1` ตามมาทับ** |

**ข้อจำกัด:** การแตะทำด้วย `adb shell input tap` ไม่ใช่นิ้วจริง (ผมแตะจอจริงไม่ได้) — เจ้าของควรลองด้วยนิ้วหนึ่งครั้ง
**สถานะ:** บั๊ก AN3 ที่เคยขอให้ agent C แก้ใน §6 **ไม่ reproduce** บน UI hash นี้ในทั้ง 3 สถานะ

## 3. AN7: ส่งข้อความบน slow-link แล้วล็อกจอ

- ส่ง `AN7-slow-link-probe` จากหน้าแอปบน slow-link (clientId `pending-mxkquwav-1`) ก่อนล็อกจอ 25 วินาที
- `chat-send` ออกไป **1 ครั้งเท่านั้น** (ไม่มี retry ซ้ำ) · core ตอบ `chat-ack` และ turn จบ (`chat-turn-messages` มาถึงหน้าแอป)
- หลังปลดล็อก อ่าน history จาก core: **`AN7-slow-link-probe` ปรากฏ 1 ครั้ง** ใน chat 2 (6 ข้อความ) → ไม่หาย ไม่ซ้ำ
- **ข้อจำกัด:** turn จบภายใน 8 วินาทีหลังล็อกจอ ก่อน WebView จะถูกพักจริง (~1 นาที) → ยังไม่ได้ทดสอบเส้นทาง outbox ที่ส่งต่อ *หลัง* JS ถูก freeze

## 4. ทดสอบซ้ำ: core ตาย / token 4003

**Backoff หลัง core ตาย** (TCP listener ที่รับ handshake แล้วตัด connection ทันที, ผ่าน Wi-Fi ไม่ใช้ adb) — ระยะห่างระหว่าง attempt ของบริการ:

```text
1.6  2.4  5.5  10.8  17.1  49.0  45.0  36.4  55.3  (วินาที)
```

เพิ่มขึ้นแบบ exponential + jitter และอยู่ในช่วงครึ่งถึงเต็มของเพดาน 60 วิ ตรงกับ `ReconnectBackoff` · หน้าเว็บลองใหม่ทุก ~6.3 วิ

**Token ถูกปฏิเสธ 4003** (เซิร์ฟเวอร์หลอกปิดด้วย 4003):

- 18:44:16 หน้าเว็บ (WebView) ต่อเข้ามา 1 ครั้ง ได้ 4003 แล้วล้าง token/sign-out
- หลังนั้น **210 วินาทีไม่มี connection ใหม่เลย** (ทั้งหน้าและบริการ) → ไม่วน retry
- บริการเองไม่ได้รับ 4003 ในรอบนี้เพราะหน้าเว็บตัด token ก่อน · `ReconnectPolicy.shouldRetry(4003)=false` มี unit test คุมอยู่

**ตัด Wi-Fi / โหมดเครื่องบิน:** **ยังไม่ได้ทดสอบ** — adb/USB ขาดกลางรอบ (ดูด้านล่าง) จึงสั่งสลับเน็ตบนเครื่องไม่ได้

## 5. ข้อจำกัดของรอบนี้: USB adb หลุด

หลังปลดล็อกจอ adb ขาด (`adb devices` = transport offline / ไม่มี serial) แม้ Windows ยังเห็น `SAMSUNG Android ADB Interface` (problem code 0)
เปิด/ปิด USB ต้องสิทธิ์ administrator ซึ่งบัญชีนี้ไม่มี จึงแตะ/พิมพ์/สลับเน็ตบนเครื่องต่อไม่ได้อีก
สิ่งที่ยังทำได้ต่อไปคือการสังเกต connection ของแอปที่วิ่งกลับมาที่ PC ผ่าน Wi-Fi (backoff/4003 ข้างบน)

**สภาพเครื่องมือถือตอนจบรอบ:** ยังชี้ core ที่ `http://192.168.0.119:8787` (meter ทดสอบบน PC) และถูก sign-out แล้ว
token เดิมของเจ้าของถูกแทนที่/ล้างระหว่างทดสอบ — เจ้าของต้องตั้งเซิร์ฟเวอร์กลับเป็น `https://mimi-production-c4c7.up.railway.app` แล้วเข้าสู่ระบบใหม่บนเครื่อง

## 6. ไฟล์/หลักฐาน

- log ดิบ: `apps/tauri/out/an-2026-12-13/` (`meter-notifyonly-normal.jsonl`, `meter-slow.jsonl`, `meter-an3.jsonl`, `attempts.jsonl`, `close-4003.jsonl`, `frame-types*.txt`)
- เครื่องมือชั่วคราวที่ใช้ (ไม่อยู่ใน git): `ws-meter-deflate.mjs`, `attempt-logger.mjs`, `close-4003.mjs`, `check-history.mjs`
