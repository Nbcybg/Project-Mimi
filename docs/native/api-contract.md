# API contract (HTTP + คำสั่ง WebSocket)

> ใช้คู่กับ `realtime.md` (handshake, streaming, reconnect) และ `auth-and-session.md` (ล็อกอิน)
> client API **1** (ดู `api-versioning.md`) — ส่วนที่เพิ่มใน Phase 1 ระบุว่า **[api 1]**; บรรทัดอ้างอิงเป็นของโค้ดก่อน Phase 1 อาจเลื่อนไปเล็กน้อย
> ทุกข้อมาจากโค้ด `0.8.1-prototype` อ้างอิง `ไฟล์:บรรทัด` ตัวอย่างที่เขียนว่า "จริง" บันทึกจากเซิร์ฟเวอร์ทดสอบในเครื่อง (2026-11-02)
> ชนิดข้อมูล (TypeScript) เป็นแหล่งความจริง: `packages/shared/src/protocol.ts`, `events.ts`, `permissions.ts`, `knowledge.ts`,
> `workflows.ts`, `tools.ts`, `oauth.ts`, `connectors.ts`, `tasks.ts`, `calendar.ts`, `speech.ts`

## 0. กติกาทั่วไป

- **เวอร์ชัน [api 1]:** ทุกคำตอบ HTTP มี header `x-mimi-api: <API_VERSION>`; เช็กความเข้ากันได้ตาม `api-versioning.md` ก่อนใช้งาน
- **Base URL** คือ origin ของเซิร์ฟเวอร์ที่ผู้ใช้กรอก (core หรือ gateway) ทุก path ด้านล่างต่อจาก origin นั้น
  path ที่เซิร์ฟเวอร์ส่งกลับมาใน JSON (เช่น `"/api/files/12"`, `"/api/agent-image/mimi/avatar?v=…"`) เป็น
  **path สัมพัทธ์** ต้องต่อกับ base URL เอง
- **Auth:** `Authorization: Bearer <token>` ทุก `/api/*` ยกเว้น webhook (ดู A.9) — ไม่มี cookie ไม่มี CORS
  (`packages/core/src/server/http-api.ts:279-283, 332`)
- **Error ของ `/api/*`** เป็น JSON เสมอ: `{"error":"<ข้อความภาษาอังกฤษ>"}` status ตาม `HttpError`; error ที่ไม่ได้ระบุ status เป็น `400`
  (`http-api.ts:609-613`) ข้อความไม่มี error code (ต่างจาก WS) — แสดงตามที่ได้หรือแปลตาม status
- JSON body ของ `/api/*` สูงสุด 2 MB (`http-api.ts:125-136`) ต้องเป็น object (`400 "The request body must be a JSON object."`)
- **Rate limit:** มีเฉพาะการยืนยันตัวตนผิด (ดู `auth-and-session.md` ข้อ 4) ไม่มีโควตาจำนวน request
- **Cache:** JSON ทุกตัว `cache-control: no-store`; ไฟล์/รูป `private, max-age=3600` — ใช้ `?v=<version>` เป็น cache key ของรูป
- **รูปแบบเวลา:** ISO-8601 UTC (`2026-11-02T11:00:31.798Z`) ทั้งหมด

---

## ส่วน A — HTTP

### A.1 สาธารณะ (ไม่ต้องใช้ token)

| Method | Path | ตอบ | อ้างอิง |
|---|---|---|---|
| GET | `/health` | core: `{"ok":true,"version":"0.8.1-prototype","api":1,"minClientApi":1}` · gateway: `{…,"accounts":true}` **[api 1: `api`, `minClientApi`]** | `server.ts:2291-2294`, `gateway.ts:209-212` |
| GET | `/backgrounds/<name>.webp` | ภาพฉากหลังสำเร็จรูป (`public, max-age=31536000, immutable`) | `web-files.ts:246-267` |
| GET | `/icon.png`, `/icon-192.png`, `/icon-512.png`, `/icon-maskable-512.png`, `/apple-touch-icon.png` | ไอคอนแอป | `web-files.ts:122-129` |

เพลง (`/mimiamp/*`) เคยอยู่ในตารางนี้ — **ลบแล้วใน api 2** (Mimiamp ถูกเอาออกทั้งหมด — คำตอบ Q5 ใน `README.md`): `/mimiamp/*`, `/api/mimiamp/*`, เสียง YouTube และ frame `mimiamp` ไม่มีแล้ว ตอบ `404` / ไม่ส่ง

**`MIMI_SERVE_WEB=0` [api 1]:** หน้าเว็บ/สคริปต์ (`/`, `/app.js`, `/vendor/*`, `/sounds/*`, `/sw.js` …) ตอบ `404` ข้อความ `…(MIMI_SERVE_WEB=0)…`
ส่วนทุกอย่างในตารางนี้ยังเสิร์ฟตามปกติ — แอป native ต้อง bundle เสียง `chat_1..3.mp3` เอง

### A.2 บัญชี (gateway เท่านั้น)

`POST /auth/login`, `GET /auth/session`, `POST /auth/logout`, `POST /auth/password`, `POST /auth/2fa/{setup,enable,disable,recovery}`
— รายละเอียดเต็มใน `auth-and-session.md` ข้อ 3 บน core คนเดียว path เหล่านี้ตอบ `404`

### A.3 อัปโหลดไฟล์ไปแนบในแชต

```http
POST /api/upload?name=<ชื่อไฟล์ url-encoded>
Authorization: Bearer <token>
Content-Type: <mime ของไฟล์ เช่น image/jpeg, audio/wav, application/pdf>
X-Mimi-Caption: <คำอธิบาย url-encoded>        (ไม่บังคับ)

<bytes ของไฟล์ล้วน ๆ — ไม่ใช่ multipart>
```

- ขนาดสูงสุด **25 MB** (`packages/core/src/chat/attachments.ts:61`) เกิน = `413 {"error":"The file is larger than 25 MB."}` (`http-api.ts:79-95`)
- โควตาสื่อในแชตเต็ม = `507` (`http-api.ts:381-384`) ค่าเริ่มต้น 2,048 MB (`packages/core/src/app/app-settings.ts:119`)
- `kind` ตัดสินจาก mime: `image/*`→`image`, `audio/*`→`audio`, `video/*`→`video`, อื่น ๆ →`file` (`attachments.ts:70-72`)
- ตอบ `AttachmentView` (`protocol.ts:72-84`) — จริง:

```json
{"id":"9f7f9c4d-b7c4-4abe-b079-67ea082368c2","kind":"file","name":"note.txt","mime":"text/plain","size":10,"text":"","caption":"โน้ต","deletedAt":null}
```

- `text` ตอนอัปโหลดยังว่าง: เซิร์ฟเวอร์ถอดความ/อ่านไฟล์ตอน `chat-send` แล้วส่ง `text` ที่เติมแล้วมาใน `chat-message`
- จากนั้นส่ง `{"type":"chat-send","chatId":…,"attachments":["<id>"]}` ทาง WS (สูงสุด 100 ไฟล์ต่อข้อความ; เกิน = error ไม่ใช่ตัดทิ้ง)
- เสียงพูด: โมเดลถอดเสียงรับ **WAV / MP3** — เว็บแปลงเสียงที่อัดเป็น WAV 16-bit mono ก่อนส่ง (`packages/core/src/server/web/feature-voice.js:64, 233`)
  ดู `media.md`

### A.4 ดาวน์โหลดไฟล์ในแชต

`GET /api/files/<attachmentId>` → bytes (`http-api.ts:404-408`)

- `content-type` เป็น mime จริงเฉพาะชนิดที่ "แสดงในที่ได้" (`image/png|jpeg|webp|gif`, `audio/*`, `video/webm|mp4|ogg|quicktime`,
  `application/pdf`) อย่างอื่นเป็น `application/octet-stream` + `content-disposition: attachment` (`http-api.ts:98, 103-117`)
  — ใช้ `mime` ใน `AttachmentView` ตัดสินวิธีแสดง ไม่ใช่ header
- **รองรับ `Range` [api 1]**: `accept-ranges: bytes`, `206` + `content-range`, ช่วงผิด = `416` (ก่อน api 1 ส่งทั้งไฟล์ 200 เสมอ) — AVPlayer/ExoPlayer เล่นและเลื่อนจาก URL ตรง ๆ ได้ (ใส่ header Bearer)
- ทุกคำตอบมี `content-security-policy: default-src 'none'; sandbox`
- `404 {"error":"No such file."}`; ไฟล์ถูกลบตามระยะเก็บสื่อ = `410 {"error":"This media was removed after the retention period."}`
  (`AttachmentView.deletedAt` ไม่เป็น null)

### A.5 รูปและโมเดลของ agent, ชุด, ฉาก, แกลเลอรี

ทุกตัวต้องมี token; GET ตอบ bytes, POST (body = bytes ล้วน, `Content-Type` = mime) / DELETE ตอบ `{"ok":true}`
อัปโหลดนับเข้าโควตา "สื่อของผู้ใช้" (เต็ม = `507`, `http-api.ts:335-343`)

| Path | GET | POST (ขนาดสูงสุด) | DELETE | หลังเปลี่ยน broadcast | อ้างอิง |
|---|---|---|---|---|---|
| `/api/agent-image/<agent>/<avatar\|portrait>` | รูป | 8 MB | ✓ | `agents` | `http-api.ts:409-429` |
| `/api/sprite/agent/<agent>/<emojiKey>` | รูป | 8 MB | ✓ | `agents` | `http-api.ts:472-494` |
| `/api/sprite/outfit/<outfitId>/<emojiKey>` | รูป | 8 MB | ✓ | `wardrobe` | `http-api.ts:472-494` |
| `/api/agent-model/<agent>` | `model/vrm` | 128 MB | ✓ | `agents` | `http-api.ts:429-447` |
| `/api/agent-motions/<agent>` | `{"motions":[{name,version}]}` | – | – | – | `http-api.ts:448-452` |
| `/api/agent-motion/<agent>/<name>` | FBX (`application/octet-stream`) | 64 MB | ✓ | `agents` | `http-api.ts:453-471` |
| `/api/wardrobe-image/<outfitId>` | รูป | 8 MB | ✓ | `wardrobe` | `http-api.ts:584-603` |
| `/api/wardrobe-model/<outfitId>` | `model/vrm` | 128 MB | ✓ | `wardrobe` | `http-api.ts:565-583` |
| `/api/background-image/<backgroundId>` | รูป | 12 MB | ✓ | `backgrounds` | `http-api.ts:545-564` |
| `POST /api/chat-background?chat=<chatId>&name=<ชื่อ>` | – | 12 MB → `{"id":"chatbg-<chatId>-…"}` | – | `backgrounds` | `http-api.ts:528-544` |
| `POST /api/gallery/<agent>?title=&tags=a,b&description=` | – | 12 MB → `GalleryItemView` | – | `gallery-changed` | `http-api.ts:495-515` |
| `GET /api/gallery/<agent>/<id>` / `…/<id>/thumb` | รูป / preview | – | – | – | `http-api.ts:516-519` |
| `POST /api/gallery/<agent>/<id>/thumb` | – | 512 KB (JPEG ที่ client ย่อเอง) | – | – | `http-api.ts:520-525` |

**URL ของรูปใน view:** field `avatar`, `portrait`, `image`, `sprites[key]`, `model` ใน `AgentView` / `WardrobeOutfitView` / `BackgroundView`
คือ **version stamp** (หรือ `null` = ไม่มีรูป) ไม่ใช่ URL — ประกอบ URL เองแล้วต่อ `?v=<stamp>` เพื่อ cache เช่น
`/api/agent-image/mimi/avatar?v=<agent.avatar>` (`app.js` ใช้รูปแบบนี้, `feature-stage.js:331`)
ยกเว้น `GET /api/widget` ที่ให้ path พร้อม `?v=` มาแล้ว

### A.5.1 เสียงพูด (speech)

สร้างเสียงพูดจากข้อความ และดูรายชื่อเสียงของแต่ละ engine (เอาไว้ทำหน้าตั้งค่าเสียง)
ทั้งคู่ต้องมี token เหมือน `/api/*` ทุกตัว · engine ที่รองรับและวิธีเลือกเสียง: `speech-engines.md`

```http
POST /api/speech
Authorization: Bearer <token>
Content-Type: application/json

{"text":"สวัสดีค่ะ","agent":"mimi","voice":"<voice id>",
 "style":{"emotion":"ดีใจ","tone":"นุ่มนวล","voice":"soft","speed":1.1}}
```

- `text` บังคับ ยาว 1–5000 ตัวอักษร · `agent` ไม่ส่ง = agent หลักของแอป · `model` (`provider/model`) ส่งได้เฉพาะตอนลองเสียงในหน้าตั้งค่า
  ต้องเป็น speech model ของ provider ที่เชื่อมต่อแล้ว · `voice` ทับเสียงที่บันทึกไว้ · `style` ไม่บังคับ:
  `emotion`/`tone` กลายเป็นคำสั่งให้ engine, `speed` คือความเร็ว, `voice` เป็น **คำบรรยาย** (เช่น `"soft"`) ที่รวมเข้าไปในคำสั่ง
  ไม่ใช่ id ของเสียง
- ลำดับการเลือกเสียง: `voice` ที่ส่งมา → เสียงของ agent (`models.speech_voice` ใน `agent.md`) → เสียงของแอป
  (`defaults.speech_voice`) **เฉพาะเมื่อ agent ใช้ speech model เดียวกับแอป** (เสียงหนึ่งเป็นของ engine เดียว) → เสียงเริ่มต้นของ engine
- ตอบ `200` เป็น bytes ของเสียง, `content-type` ตามที่ engine ทำ (`audio/mpeg` เป็นหลัก) และ header
  `x-mimi-speech-model: provider/model` (โมเดลที่พูดจริง)
- ข้อความเดิมที่ขอซ้ำภายใน 24 ชั่วโมงตอบจาก cache บนดิสก์ของ core (`speech-cache/`) ไม่เรียก vendor และไม่นับเป็นการใช้โมเดล
  (เก็บเฉพาะเสียง ไม่เก็บข้อความ)
- error เป็น JSON `{"error":"…","code":"…"}`:

| status | code | เมื่อไร |
|---|---|---|
| `401` | – | ไม่มี token / token ผิด |
| `400` | `invalid_request` | `text` ว่าง, `model` ไม่ใช่ speech model ของ provider ที่เชื่อมต่อ, agent ไม่มีจริง |
| `409` | `no_speech_model` | ยังไม่ได้เลือก speech model (ของ agent หรือค่าเริ่มต้นของแอป) |
| `409` | `over_budget` | ถึงงบรายวันแล้ว — ข้อความเดียวกับที่เครื่องมือ `text_to_speech` ตอบ |
| `413` | `text_too_long` | `text` เกิน 5000 ตัวอักษร (หรือ body เกิน 64 KB) |
| `429` | `busy` | มีการเรียก vendor 4 ทางพร้อมกันอยู่ และรอ 10 วินาทีแล้วยังไม่ว่าง |
| `502` | `speech_failed` | vendor ปฏิเสธหรือล้มเหลว — ข้อความมี status และข้อความของ vendor ไม่มี header หรือ API key |

`GET /api/speech/voices?model=<provider/model>` (ไม่ส่ง `model` = speech model เริ่มต้น; `agent=<ชื่อ>` เลือกเสียงตาม agent) →
`{"model":"typecast/ssfm-v31","voices":[{"id":"…","name":"…","languages":["th"],"gender":"female","description":"…","previewUrl":"…"}]}`
เสียงภาษาไทยมาก่อนเสมอ (`languages` เป็น ISO 639-1, ไม่มีเมื่อ vendor ไม่ได้บอก) · `409 no_speech_model` เมื่อยังไม่มีโมเดลให้ถาม

### A.6 Widget และแจ้งเตือนแบบ poll (ออกแบบมาเพื่อ Android)

**`GET /api/widget[?since=<ISO>]`** — แชตล่าสุด 6 แชตที่มีข้อความ (`server.ts:2151-2189`) จริง:

```json
{"chats":[{"id":1,"title":"มิมิ","agent":"mimi","avatar":null,"preview":"สวัสดีค่ะ **ทดสอบ**","lastMessageAt":"2026-11-02T11:00:32.174Z","unread":0}],"busyChat":null}
```

- `title` = ชื่อแสดงของ agent (direct) หรือชื่อกลุ่ม; `avatar` = path พร้อม `?v=` หรือ `null`
- `unread` = จำนวนคำตอบ assistant ใน 60 ข้อความล่าสุดของ session ล่าสุดที่ใหม่กว่า `readAt` (**`since` ถูกรับแต่ไม่ได้ใช้**: พารามิเตอร์ชื่อ `_since` ใน `server.ts:2151`)

**`GET /api/notifications[?since=<ISO>]`** — notification ที่ **ยังไม่อ่าน** สูงสุด 30 รายการ ใหม่สุดก่อน ที่สร้างหลัง `since`
(`server.ts:2190-2197`):

```json
[{"id":12,"kind":"reminder","title":"…","body":"…","chatId":null,"createdAt":"2026-11-02T…"}]
```

แอป Android เดิม poll ตัวนี้ทุก 30 วินาทีจาก foreground service และจำ id ล่าสุดเพื่อไม่แจ้งซ้ำ (`android/…/PushService.java:47-71`,
`WidgetSync.java:305-329`) — ดู `push-and-background.md`

**`GET /api/notifications?afterId=<id>` [api 1]** — ทุก notification ที่ `id > afterId` **ทั้งที่อ่านแล้วและยังไม่อ่าน** เก่าสุดก่อน สูงสุด 100 รายการ
มี `read` เพิ่ม (ใช้ลบ notification ที่ผู้ใช้อ่านบนอุปกรณ์อื่นแล้ว) แอป native ใช้ตัวนี้ (`afterId=0` ครั้งแรก แล้วจำ id สุดท้าย) · `afterId` ไม่ใช่จำนวนเต็ม ≥0 = `400`

```json
[{"id":13,"kind":"reminder","title":"ยา","body":"กินยา","chatId":null,"createdAt":"2026-11-02T…","read":false}]
```

ชนิดของคำตอบ widget/notifications อยู่ใน `packages/shared/src/views.ts` (`WidgetView`, `NotificationSyncItem`) **[api 1]**

### A.6.1 Push token ของแอป native [api 1]

| Method | Path | body | ตอบ |
|---|---|---|---|
| POST | `/api/push/register` | `NativePushRegistration`: `{"platform":"fcm"\|"apns"\|"wns","token":"…","label"?:"Pixel 8","appVersion"?:"1.0.0","bundleId"?:"app.mimi.ios","sandbox"?:true}` | `{"ok":true,"device":PushDeviceView,"delivering":true\|false}` |
| POST | `/api/push/unregister` | `{"token":"…"}` | `{"ok":true,"removed":true\|false}` |
| GET | `/api/push/info` **[api 2]** | – | `{"platforms":["fcm"\|"apns"\|"wns"…],"wnsRemoteId"?:"<Entra ID app id>"}` — บริการที่ core นี้ (กุญแจของตัวเองหรือ relay ของ gateway) ส่งได้ · แอป Windows ใช้ `wnsRemoteId` สร้าง channel · core เก่าไม่มี = `404` |

- FCM token: `[\w:.-]{20,4096}`; APNs token: hex 32–200 ตัว; WNS **[api 2]**: channel URI `https://<…>.notify.windows.com/…` เท่านั้น (ไม่มี port/user) ผิดรูปแบบ = `400 {"error":"Native push: …"}`
- ลงทะเบียน token เดิมซ้ำ = อัปเดต (ไม่เพิ่มอุปกรณ์) — เรียกทุกครั้งที่แอปเริ่มและเมื่อ FCM/APNs ให้ token ใหม่ (`onNewToken`, `didRegisterForRemoteNotificationsWithDeviceToken`)
- `delivering: false` = core นี้ไม่มีกุญแจของแพลตฟอร์มนั้น (`MIMI_FCM_SERVICE_ACCOUNT` / `MIMI_APNS_*`): เก็บ token ไว้แต่จะไม่ได้ push → ใช้ poll `afterId` แทน
- `device.endpoint` = `native:<platform>:<id 16 hex>` (ไม่มี token จริง) ใช้กับ `push-unsubscribe` ได้เหมือน endpoint ของ Web Push
- `sandbox: true` = build สำหรับพัฒนา (APNs sandbox) · `bundleId` = topic ของ APNs (ไม่ส่ง = `MIMI_APNS_TOPIC`)
- เนื้อหาของ push ดู `push-and-background.md` ข้อ 2.2

### A.6.2 ตอบจากปุ่มบน notification (ไม่ต้องเปิด WS) [api 1]

| Method | Path | body | ตอบ |
|---|---|---|---|
| POST | `/api/permissions/<requestId>` | `{"allow":true,"scope"?:"once"\|"task"\|"session"\|"always"}` | `{"ok":true}` · ไม่รออยู่แล้ว = `404` |
| POST | `/api/approvals/<approvalId>` | `{"approved":true,"note"?:"…"}` | `{"ok":true}` · ไม่รออยู่แล้ว = `404` · id ไม่ใช่ตัวเลข = `400` |

ผลเหมือน WS `permission-response` / `approval-decide` ทุกอย่าง (อุปกรณ์อื่นได้ `permission-resolved` / `chat-changed`)

### A.7 Mimiamp (เครื่องเล่นเพลง) — ลบแล้ว

**ลบแล้วใน api 2** (Mimiamp ถูกเอาออกทั้งหมด — คำตอบ Q5 ใน `README.md`): `/mimiamp/*`, `/api/mimiamp/*`, เสียง YouTube และ frame `mimiamp` ไม่มีแล้ว ตอบ `404` / ไม่ส่ง
แอปต้องทนเซิร์ฟเวอร์เก่า (api ≤ 1) ที่ยังส่ง `{"type":"mimiamp",…}`: ข้ามไปเงียบ ๆ เหมือน frame ที่ไม่รู้จัก

### A.8 อื่น ๆ ที่ต้องมี token

| Method | Path | ตอบ | อ้างอิง |
|---|---|---|---|
| GET | `/api/backups/<mimi-backup-….tar.gz>` | `application/gzip` (ชื่อได้จาก frame `backups`) · ชื่อผิดรูปแบบ = `404` | `http-api.ts:387-399` |
| GET | `/api/export/chats.csv` | CSV ทุกแชต (UTF-8 + BOM) | `http-api.ts:345-360` |
| GET | `/api/export/chat/<chatId>.csv` | CSV แชตเดียว | `http-api.ts:345-360` |
| GET | `/api/skill-archive/<name>` | skill หนึ่งเป็นโฟลเดอร์ .zip (`<name>/SKILL.md` + ไฟล์ประกอบทุกไฟล์) — ส่งออกไปแชร์ต่อหรือให้ Claude ใช้ · ไม่มี skill นั้น = `404` | `http-api.ts` (`skillArchive.build`) |
| POST | `/api/skill-archive` | เนื้อหาคือ .zip ของโฟลเดอร์ skill (ของแอปนี้หรือของ Claude ก็ได้ — โฟลเดอร์ครอบนอกถูกถอดออก) → เก็บเป็น `skills/<name>/` แล้วตอบ `{ok, name, files}` + B `skills` · ไม่มี `SKILL.md` = `400` | `http-api.ts` (`skillArchive.import`) |
| POST | `/app/<action>` | ของแอป Electron (ให้ launcher เปิดหน้าต่าง) **แอป native ไม่ใช้**; ผ่าน gateway = 404 | `server.ts:2279-2286` |

### A.9 Webhook (เรียกจากบริการภายนอก ไม่ใช่แอป)

`POST|PUT|GET /api/webhook/<key>` และ `/api/workflow/<key>` บน core; บน gateway ต้องผ่าน `<gateway>/h/<id>/api/...`
(`http-api.ts:294-330`, `gateway.ts:366-381`) แอป native แค่ **แสดง URL ให้ผู้ใช้ copy**:
`<base>` + (`webhookBase` ถ้าเป็น gateway) + `TriggerInfo.webhook` (`app.js:5617`)

---

## ถามผู้ใช้ (`ask_user`) และขนาดที่ย่อบทสนทนา

- agent จะได้เครื่องมือ `ask_user` เฉพาะ turn ที่ `chat-send` / `code-send` ส่ง `canAsk: true` (client ต้องแสดงการ์ดคำถามได้)
- event `{"type":"question-request","request":{id, thread, agent, questions, createdAt, timeoutMs, chatId?, codeId?}}` ใน `chat-event` / `code-event`; `questions` 1-4 ข้อ ข้อละ `{header, question, options: [{label, description?}] (2-6), multiSelect?}`
- คำถามที่ยังรออยู่อยู่ใน `welcome.pendingQuestions` (มี `chatId` หรือ `codeId`) และ `LiveTurnView.pendingQuestions`; รอได้ 30 นาที; `question-resolved` = เอาการ์ดออก
- ตั้งค่า `session.compactAtTokens` (ใน `settings` คือ `sessionCompactAtTokens`): 0 = อัตโนมัติตามหน้าต่างของโมเดล; ค่าอื่น (>= 10000) = ย่อเมื่อถึงขนาดนั้น (ไม่เกิน 85% ของหน้าต่าง) และไม่ขึ้นเซสชันใหม่เพราะขนาด; งบ token ต่อเทิร์นของเอเจนต์และ `mesh.max_trace_tokens` ขยายเป็นอย่างน้อย 4 เท่าของค่าที่เลือก

## ส่วน B — คำสั่ง WebSocket (ClientMessage → ServerMessage)

สัญลักษณ์: **R** = ตอบเฉพาะ socket ที่ขอ, **B** = broadcast ทุก socket, `—` = ไม่มีคำตอบเมื่อสำเร็จ
ผิดพลาดทุกตัว = `{"type":"error","message","code","requestType"}` (R; `requestType` = type ของคำสั่งที่ล้ม **[api 1]**, คำสั่งที่ core ไม่รู้จัก = `code: "E-PROTOCOL"`) อ้างอิงบรรทัดคือ `case` ใน `packages/core/src/server/server.ts`
(หรือ `chat-api.ts`) — ชนิดเต็มของแต่ละ field ดู `protocol.ts:711-926` (client) และ `protocol.ts:943-1110` (server)

### B.1 เชื่อมต่อ / ระบบ

| ส่ง | ได้ | หมายเหตุ |
|---|---|---|
| `hello {role:'client', token, name?, client?}` | R `welcome` (มี `version`, `api`, `minClientApi` **[api 1]**) · `client.api < minClientApi` = close `4426` | ดู `realtime.md` ข้อ 2, `api-versioning.md` |
| `ping` | R `pong` | `server.ts:1153` |
| `presence {chatId\|null, visible}` | — (อาจ B `notifications`) | `server.ts:1156` |
| `ui-set {values}` | — (ส่ง `ui` ไปอุปกรณ์อื่น) | `server.ts:1736` |
| `tunnel-start` / `tunnel-stop` | — (สถานะมาใน `settings.tunnel`) | เฉพาะ core บนคอมพิวเตอร์ `server.ts:1294-1300` |

### B.2 แชต (`packages/core/src/server/chat-api.ts`)

| ส่ง | ได้ | หมายเหตุ |
|---|---|---|
| `chats-list` | R `chats {chats: ChatView[]}` | :411 |
| `chat-create {kind, agents[], title?}` | B `chats` + R `chat-history` | direct คืนแชตเดิมถ้ามี :414 |
| `chat-update {chatId, title?, agents?}` | B `chats` | :424 |
| `chat-delete {chatId}` | B `chats` | :433 |
| `chat-open {chatId, sessionId?, beforeId?, afterId?}` | R `chat-history` (+ B `chats` เมื่อ mark read) | 40/60 ข้อความต่อหน้า; `afterId` **[api 1]** = เฉพาะข้อความหลัง id นั้น เก่าสุดก่อน ≤200 (`hasMore` = ขอต่อจากตัวสุดท้าย) คำตอบมี `afterId` :437 |
| `chat-send {chatId, text, attachments?, replyTo?, clientId?, forward?, canAsk?, sessionId?, canSide?}` | B `busy`, `chat-session`, `chat-message`, `chat-event`…, `chat-turn-messages` **[api 1]**, `chats`, `busy done` | `sessionId`/`canSide` เป็นของห้องลูก (B.2.2 — เพิ่มแบบ optional, ไม่ดัน API version): `sessionId` = ส่งเข้าห้องนั้นเป๊ะ ๆ (ส่งเฉพาะเมื่อเห็น `defaultSessionId` ใน `chat-history` มาก่อน); `canSide` = client เปิดห้องลูกได้ agent จึงได้เครื่องมือห้องลูก · `realtime.md` ข้อ 4 :440 |
| `abort {chatId?}` | — | `server.ts:1176` |
| `session-new {chatId}` | B `chat-session (started)` + R `chat-history` | :473 |
| `session-finish {sessionId}` | B `chat-message` (สรุป+การ์ด `side_session kind:'report'` ในห้องหลัก) + B `chat-sessions`, `chats`; ไม่มีอะไรใหม่/สรุปล้ม = R `error` (`requestType: 'session-finish'`) | จบห้องลูกและสรุปกลับห้องหลัก — ดู B.2.2 |
| `session-update {sessionId, title?, pinned?, archived?, isChapter?, parentId?, unread?, fork?, messageId?}` | B `chats` + `chat-session`; `fork` ยัง R `chat-history` ของ session ใหม่ | เปลี่ยนชื่อ/ปัก/เก็บเข้าคลัง/ทำ chapter/ย้ายใต้ session/ทำ unread หรือ `fork` (คัดลอกข้อความถึง `messageId`) |
| `code-sessions-list` | R `code-sessions {sessions: CodeSessionView[]}` | Code session ของหน้าต่าง Workspace (ไม่ใช่แชต; ไม่โผล่ใน `chats`); รวมที่ archived (ฝั่ง client ซ่อนเอง); ปักไว้ก่อน แล้วใหม่สุดก่อน `waiting` = agent รอให้ผู้ใช้ตอบคำถามสิทธิ์ (มี permission-request ค้างบน thread ของ session) — ส่ง `code-sessions` ใหม่ทุกครั้งที่คำถามเปิด/ปิด |
| `code-session-create {folder, title?, mode?, model?, effort?, parentId?, confirm?, extraFolders?}` | R `code-session {session}` + B `code-sessions` | `folder` ต้องเป็นพาธเต็ม มีอยู่จริง เป็นโฟลเดอร์ และอยู่ใน allowedDirs (และ projectRoots ถ้าตั้งไว้) ไม่งั้น `error`; `model` ต้องเป็นโมเดลที่ core รู้จัก; mode เริ่มต้น `build`; `extraFolders` = โฟลเดอร์เสริมของ session (ไม่เกิน 8, ตรวจแบบเดียวกับ `folder`, ตัวที่ซ้ำกับโฟลเดอร์หลักถูกตัดทิ้ง) — agent ถูกบอกให้ใช้พาธเต็ม ไม่ได้ขยายสิทธิ์เกินโฟลเดอร์ที่อนุญาต |
| `code-session-update {id, title?, mode?, model?, effort?, pinned?, archived?, parentId?, unread?, read?, confirm?, extraFolders?}` | B `code-sessions` | ฟิลด์ที่ไม่ส่งไม่เปลี่ยน; `error` เมื่อไม่มี id, mode/effort ไม่รู้จัก หรือ nest วนกลับ; ตั้ง `mode: "bypass"` (ข้ามคำถามสิทธิ์ทั้งหมด) ต้องส่ง `confirm: true` หลังผู้ใช้ยืนยันแล้วเท่านั้น ทั้งตอนสร้างและตอนสลับ — สลับออกจาก bypass ไม่ต้อง. gate บังคับโหมดตาม thread ของ session: plan = อ่านอย่างเดียว (เขียนได้เฉพาะ `plan_write`), manual = ถามตามนโยบาย, auto = แก้ไฟล์เองได้ (write_file/edit_file/apply_patch/make_dir) ที่เหลือถาม, build = อนุมัติเองยกเว้นกฎ ask ของผู้ใช้, bypass = ข้ามทั้งหมด; ทุกโหมดเคารพ deny ของผู้ใช้ และ tool ที่ต้องถามเสมอ (ส่งเมล, จ่ายเงิน, ความลับ) ยังถามเสมอ; `section` ย้าย session (และที่ซ้อนอยู่ใต้มัน) เข้า section ที่ผู้ใช้ตั้งชื่อเอง ค่าว่าง = เอาออก (ยาวสุด 60 ตัว) และ `CodeSessionView.section` บอกค่าปัจจุบัน; `CodeSessionView.logFile` = ไฟล์ `history/<thread>.jsonl` บนเครื่องที่รัน core (มีเมื่อมีข้อความแล้ว; client บนเครื่องอื่นเปิดไม่ได้); `extraFolders` แทนที่ทั้งรายการ (`[]` = ลบหมด) |
| `code-session-delete {id}` | B `code-sessions` | ข้อความถูกซ่อน ไม่ลบจริง; session ลูกย้ายขึ้นบนสุด |
| `code-open {id, beforeId?}` | R `code-history {id, session, messages, hasMore, beforeId?, pendingPermissions?, pendingQuestions?}` | หน้าแรกบอกคำขออนุญาตและคำถามที่ session นี้ยังรออยู่ (`welcome.pendingPermissions` ของ Code session มี `codeId`); เปิด session: ข้อความล่าสุดเก่า→ใหม่ (`beforeId` = หน้าที่เก่ากว่า); หน้าแรกนับว่าอ่านแล้ว; `session.running` บอกว่ากำลังมี turn อยู่; ไม่มี id → `error`; `tools[]` ของข้อความ (ทั้งที่นี่และใน `code-turn-messages`) มี `id`, `input` (ข้อความยาวถูกตัด) และเมื่อมีผลแล้วมี `ok`, `output` (ยาวเกิน 8000 ตัวอักษรเก็บต้นและท้าย) |
| `code-send {id, text, clientId?, style?, canAsk?, queue?}` | B `code-sessions` (running) + `code-message {id, message}` (ข้อความผู้ใช้ที่เก็บแล้ว พร้อม `clientId`) + `code-event {id, agent, event}` ต่อทุกเหตุการณ์ (text-delta, tool-call/result, `permission-request` ฯลฯ) + `code-turn-messages {id, afterId, messages}` (คำตอบที่เก็บแล้ว) + B `code-sessions` (หยุดแล้ว) | รัน agent ของ session (`code-<id>`) ด้วยลูปเดียวกับแชต แต่ไม่มีแชต/กลุ่ม/handoff; ส่งซ้อนตอนกำลังทำงาน → `error` ("still working") เว้นแต่ส่ง `queue: true` ซึ่งเข้าคิวของ session (ไม่เกิน 50); ตั้งชื่ออัตโนมัติจากบรรทัดแรกถ้ายังไม่มีชื่อ; ถามสิทธิ์ตอบด้วย `permission-response` เหมือนแชต; ผิดพลาด → `error` มี `codeId` |
| `code-abort {id}` | `code-event` `run-finish` reason `aborted` + B `code-queue` ถ้ามีคิว | หยุด turn ที่กำลังทำงาน; ข้อความในคิวถูกพักไว้ |
| `code-queue-cancel {id, queueId}` | B `code-queue {id, items: [{id, text, paused}]}` | เอาข้อความหนึ่งออกจากคิว |
| `code-queue-resume {id}` | B `code-queue` | ให้คิวที่พักไว้เดินต่อ. คิวเดินเองเฉพาะหลัง turn จบด้วย `stop`/`handoff`; หยุด, error, หมดงบ หรือ core รีสตาร์ต = พักไว้จนกว่าจะสั่ง. `code-open` (หน้าแรก) ตอบ `code-queue` ตามหลัง `code-history` |
| `code-session-fork {id, text?, clientId?, style?, off?, canAsk?}` | R `code-session {session}` + B `code-sessions` | คัดลอก session พร้อมบทสนทนา (ตัด turn ที่ยังรันอยู่ออก); ถ้ามี `text` จะส่งข้อความนั้นในตัว fork ทันที |
| `code-plans {id}` | R `code-plans {id, folder, plans: {file,title,createdAt,updatedAt}[]}` | ไฟล์แผนที่ session นี้เขียนด้วย `plan_write` (ใหม่สุดก่อน) + โฟลเดอร์ที่เก็บ; ส่ง B เองทันทีที่ agent บันทึกแผน (`tool-result` ของ `plan_write` สำเร็จ) |
| `code-plan-read {id, file}` | R `code-plan {id, file, markdown}` | อ่านได้เฉพาะไฟล์ที่ session นี้เขียน ไม่งั้น `error` ("No such plan") |
| `code-plan-delete {id, file}` | B `code-plans` | ลบไฟล์แผนของ session นี้ (การลบ session ไม่ลบแผน) |
| `code-activity {id}` | R `code-activity {id, items: {at,tool,risk,ok,durationMs,error?}[], events: {at,kind,summary,detail?}[], usage: {tokens,costUsd,inputTokens?,outputTokens?,cachedTokens?,contextTokens?,windowTokens?,compactAtTokens?,treeTokens?,treeCostUsd?,treeUnknownCalls?,unknownCalls?,steps?:{at,contextTokens,outputTokens,costUsd}[],turn?:{startedAt,tokens,edits,errors,costUsd,unknownCalls}}` (items มี `input?` = บรรทัดสรุปว่าเรียกให้ทำอะไร; events = คำถามสิทธิ์ที่ถาม+คำตอบ และการเปลี่ยนโหมด) | การเรียก tool ของ agent `code-<id>` จากตาราง `tool_calls` (ใหม่สุดก่อน ≤200); `usage` = โทเคน (เข้า+ออก) และค่าใช้จ่ายประมาณของทุกการเรียกโมเดลของ session พร้อมส่วนของแท็บ Usage: `unknownCalls` = จำนวนการเรียกที่ไม่รู้ราคา (ไม่ใช่ $0), `contextTokens` = prompt ของการเรียกแบบ chat ครั้งล่าสุด, `windowTokens` = หน้าต่าง context ของโมเดล, `compactAtTokens` = ขนาดที่ผู้ใช้เลือกย่อ (0 = อัตโนมัติ), `treeTokens`/`treeCostUsd`/`treeUnknownCalls` = โทเคน/ค่าใช้จ่าย/จำนวนที่ไม่รู้ราคาของทั้ง session tree (session นี้ + ที่ fork ต่อมา), `steps` = การเรียกแบบ chat เรียงเก่า→ใหม่สำหรับกราฟ (ไม่รวมการเรียกช่วยอื่นหรือที่ถูกปฏิเสธ), `turn` = เทิร์นล่าสุดเท่านั้น: ทุกอย่างตั้งแต่ข้อความผู้ใช้ล่าสุด (`startedAt`) พร้อม `edits` = การเรียก write_file/edit_file/apply_patch ที่สำเร็จ และ `errors` = tool ที่ล้มเหลว; ส่ง B ทุกครั้งที่ turn จบ |
| `code-context {id}` | R `code-context {id, context: RawContextView}` | ข้อความจริงที่โมเดลได้รับ เป็นชิ้น `{kind,name?,text,tokens,cutChars?}`; `source: sent` = การเรียกล่าสุดตามที่ส่งจริง, `rebuilt` = ประกอบจากที่เก็บไว้ (ยังไม่มีการเรียกตั้งแต่ core เปิด). ความลับถูกแทนด้วย `[redacted]`; ชิ้นยาวเกิน 60,000 ตัวอักษรถูกตัดและบอกใน `cutChars` |
| `code-tasks {id}` | R `code-tasks {id, items: {pid,running,exitCode?,startedAt,cwd,command}[]}` | คำสั่งที่ agent เปิดเบื้องหลัง (`run_shell` background:true) และ cwd อยู่ในโฟลเดอร์ของ session; อ่านผ่าน `shell_output {json:true}` ของ PC agent (ใช้ได้ทั้งโหมด local/remote; PC agent เก่าที่ไม่รู้จัก json → รายการว่าง) |
| `code-task-output {id, pid}` | R `code-task-output {id, pid, text}` | ท้ายผลลัพธ์ (≤20,000 ตัวอักษร) ของคำสั่งนั้น; pid ที่ไม่ใช่ของโฟลเดอร์ session → `error` |
| `code-task-stop {id, pid}` | R `code-tasks {id, items}` | หยุดคำสั่งนั้นพร้อมลูก (ผู้ใช้กดเองจึงไม่ถามสิทธิ์) แล้วส่งรายการใหม่หลังรอ ~0.4 วินาที |
| `code-jobs-list` | R `code-jobs {jobs: CodeJobView[]}` | งานเขียนโค้ดอัตโนมัติ (ใหม่สุดก่อน); B `code-jobs` ทุกครั้งที่สถานะเปลี่ยน · ดูหัวข้อ "งานเขียนโค้ดจากแชต" ด้านล่าง |
| `code-job-stop {id}` | B `code-jobs` | หยุดงาน: ยกเลิก turn ที่ทำอยู่และถอนสิทธิ์บน PC |
| `code-job-resume {id, addTokens?, addUsd?}` | B `code-jobs` | ทำต่อจากที่พัก; `addTokens`/`addUsd` เพิ่มเพดาน (จำเป็นเมื่อ `reason` = `budget`); ถ้า PC ไม่มีสิทธิ์เดิมแล้ว จะถามบนจอ PC ใหม่ |
| `session-context {chatId, sessionId?}` | R `session-context {context: SessionContextView}` | ไม่มี agent = ไม่มีคำตอบ :481 |
| `rewind {sessionId, messageId}` | R `rewound {text, restored?, skipped?}` + B `chat-changed`, `chats` | ข้อความนั้นและหลังจากนั้นถูกซ่อน :506 |
| `message-pin {messageId, pinned}` | B `message-marks` | :525 |
| `message-react {messageId, emoji}` | B `message-marks` | emoji ≤16 ตัว toggle :526 |
| `search {query}` | R `search-results {query, hits: SearchHit[]}` | สูงสุด 80 ผล :549 |
| `approval-decide {id, approved, note?}` | — (แชตได้ `chat-changed`) | ไม่รอแล้ว = `error` `server.ts:1904` |
| `permission-response {requestId, allow, scope?}` | — (B `permission-resolved`) | `server.ts:1183` |
| `question-response {requestId, answers}` | B `question-resolved {requestId}` | คำตอบของ `ask_user`: `answers` = `[{picked: string[], other?}]` ตามลำดับคำถาม หรือ `null` = ปิดโดยไม่ตอบ; เก็บเฉพาะตัวเลือกที่เสนอจริง (ข้อที่เลือกได้ข้อเดียวเก็บข้อแรก); id ที่ไม่มีแล้ว = ตอบ `question-resolved` ให้เอาการ์ดออก |
| `permission-revoke {tool, agent?}` | B `settings` | `server.ts:1199` |
| `task-control {taskId, action: pause\|resume\|cancel}` | — (event `task-update`) | |
| `task-undo {taskId}` | B `chat-event` (task-*) | |
| `task-kill` | — | หยุดทุกงาน |
| `status-set {agent, key, value}` | — (B `status`) | key: location/outfit/current_task/mood/situation :577 |

ตัวอย่าง `chat-history` จริง (ตัด field ซ้ำ):

```json
{"type":"chat-history",
 "chat":{"id":1,"kind":"direct","title":"","agents":["mimi"],"lastMessageAt":"2026-11-02T11:00:32.174Z","preview":"สวัสดีค่ะ **ทดสอบ**","unread":false},
 "session":{"id":1,"chatId":1,"title":"สวัสดี","summary":"","auto":true,"createdAt":"…","lastMessageAt":"…","readAt":"…","unread":true},
 "sessions":[{…}],
 "messages":[
  {"id":1,"role":"user","agent":"mimi","text":"สวัสดี","createdAt":"…","attachments":[{"id":"9f7f…","kind":"file","name":"note.txt","mime":"text/plain","size":10,"text":"hello file","caption":"โน้ต","deletedAt":null}],
   "tools":[],"replyTo":null,"forwardedFrom":null,"approval":null,"pinned":false,"reactions":[]},
  {"id":2,"role":"assistant","agent":"mimi","text":"สวัสดีค่ะ **ทดสอบ**","speech":{"emotion":"ยินดี"},"createdAt":"…","attachments":[],
   "tools":[],"replyTo":null,"forwardedFrom":null,"approval":null,"pinned":false,"reactions":[]}],
 "hasMore":false,"pins":[],"live":null}
```

`tools[]` ของข้อความ assistant คือ `{name, summary}` ของเครื่องมือที่เรียกในขั้นนั้น; `approval` มีเมื่อ workflow ขออนุมัติ
(แสดงปุ่ม อนุมัติ/ปฏิเสธ → `approval-decide`)

**การแสดงข้อความ (`text`)** — เว็บไม่ได้ render Markdown เต็ม แค่ (`app.js:436-524`):
- ` ```…``` ` = code block
- `` `x` `` = inline code, `**x**` = ตัวหนา, `*x*` = "การกระทำ" (ตัวเอียงสีจาง), `https?://…` = ลิงก์ (เปิดเบราว์เซอร์), `@ชื่อ` = mention
- `==x==` = ไฮไลต์ (พื้นสีน้ำเงินอ่อน; `==` ที่มีช่องว่างติดอย่าง `a == b` ไม่นับ) — เพิ่มเมื่อ 2026-12-06 (Windows + Web)
- `# …` ถึง `###### …` = หัวข้อ, `- x` / `* x` / `• x` = ลิสต์จุด, `1. x` = ลิสต์เลข (เริ่มที่เลขแรกที่เขียน),
  `| a | b |` + บรรทัดคั่น `|---|---|` = ตาราง (ต้องมีบรรทัดคั่นและจำนวนช่องเท่าหัวตาราง ไม่งั้นเป็นข้อความธรรมดา; แถวสั้นถูกเติมให้ครบ; `\|` คือ | ในช่อง)
  — เพิ่มเมื่อ 2026-12-06 (Windows `MessageFormat.cs` + Web `app.js` `textBlocks`) · **macOS/Android ยังไม่ทำ จะเห็นเป็นอักขระดิบ**
- อย่างอื่นเป็นข้อความธรรมดา (ห้าม render เป็น HTML) — ข้อความ user ไม่มีแท็ก `<attachment>` แล้ว (ถูกตัดที่เซิร์ฟเวอร์: `chat-api.ts:148`)

**การ์ด (`cards`)** — คอมโพเนนต์ที่ agent แสดงใต้ข้อความ (เพิ่มเมื่อ 2026-12-06; **optional ทั้งหมด ไม่ดัน `MIN_CLIENT_API`**)
- `ChatMessageView.cards?: CardView[]` และ `LiveTurnView.cards?` (ระหว่างสตรีม) และ event `{"type":"card","card":CardView}` ใน `chat-event`
  (`packages/shared/src/cards.ts`) · เก็บลงคอลัมน์ `messages.cards` (migration 032) ติดกับข้อความ assistant ที่เรียก tool — ประวัติแชตจึงส่งการ์ดกลับมาให้
- `CardView = {type, fallback, data}` — `type` คือชื่อคอมโพเนนต์ในแคตตาล็อกของ Mimi (`comparison_products`, `places`, `code_report`, `side_session` — ตัวหลังดู B.2.2), `data` เป็นข้อมูลล้วน (ไม่มี HTML/โค้ด),
  `fallback` คือเนื้อหาเดียวกันเป็น markdown
- **client ต้อง:** รู้จัก `type` และ `data` มีรูปทรงถูก → วาดคอมโพเนนต์ ; ไม่รู้จัก/รูปทรงเสีย → วาด `fallback` ด้วยตัววาดข้อความตามปกติ (ห้ามทิ้งเงียบ ๆ)
- `comparison_products.data = {items:[{name, image?, price?, rating?, reviews?}] (2-4 ชิ้น), rows:[{label, values:[string…]}]}` — `values` เรียงตาม `items`;
  **`image` คือ attachment id เท่านั้น ไม่ใช่ลิงก์** (core ดึงรูปผ่าน `safeFetch` แล้วเก็บเอง; client โหลดจาก `GET /api/files/<id>` และห้ามโหลดที่อยู่อื่นจากข้อมูลการ์ด)
  รูปไม่ผูกกับข้อความ (ไม่โผล่ซ้ำเป็นไฟล์แนบ) และอยู่กับแชตต่อหลัง 7 วันตราบที่แชตยังอยู่ (รวมรูปของทุกการ์ดไม่เกิน 200 MB ใหม่สุดก่อน) — เมื่อไฟล์หาย การ์ดยังแสดงชื่อ/ราคา/สเปกตามเดิม
  ฟิลด์เสริมของแต่ละชิ้น: `imageSource?` (ชื่อเว็บที่มาของรูป), `url?` (http/https เท่านั้น), `shop?`, `budget?: 'within'|'over'`, `overBy?` (ข้อความพร้อมสกุลเงิน); ของการ์ด: `checkedAt?` (ISO)
- `places.data = {query, items:[{n, name, address?, lat, lon, category?, hours?, phone?, rating?, reviews?, distance?(เมตร)}], map?}` — `map = {width, height, tileSize, tiles:[{image, x, y}], pins:[{n, x, y}], attribution}` พิกเซลของกรอบทั้งหมด;
  `image` คือ id ของ attachment (core โหลดแผนที่ให้ ไคลเอนต์ไม่ต่อเน็ตเอง); ต้องแสดง `attribution` ทุกครั้งที่วาดแผนที่; ไม่มี `map` = แสดงเฉพาะรายชื่อ
- `code_report.data = {codeId, title, folder, status: finished|failed|stopped|waiting|paused}` — ข่าวของ code session หรืองานอัตโนมัติ ตัวข้อความคือรายงาน การ์ดมีปุ่มเปิด session `codeId` ในหน้า Workspace (core เขียนเอง ไม่ใช่ tool) · Windows วาดแล้ว; client อื่นเห็น `fallback`
- สร้างโดย tool `show_comparison` (`packages/core/src/tools/card-tools.ts`) ที่ตรวจ schema แล้วคืน error ให้โมเดลแก้ถ้าไม่ครบ
- Windows: `Mimi.Core/Chat/Cards.cs` (แยกข้อมูล) + `Mimi.App/Controls/CardControl.cs` · Web: `packages/ui/feature-cards.js` · **macOS/Android ยังไม่ทำ** — แอปรุ่นเก่ามองไม่เห็น `cards` (เห็นแต่แถว tool และข้อความที่โมเดลเขียนตามหลัง)

### B.2.1 งานเขียนโค้ดจากแชต (เพิ่มเมื่อ 2026-12-07; ทุกอย่าง optional สำหรับ client)

ผู้ช่วยแชตตัวเริ่มต้นมี tool `code_status`, `code_prepare_folder`, `code_start_session`, `code_send`, `code_start_job`, `code_resume_job`, `code_stop_job`
(ปิดได้ที่ `coding.chat`). ทุกตัวที่เริ่มหรือเปลี่ยนอะไรต้องกดยืนยันบนการ์ดทุกครั้ง; แชตอนุมัติคำถามสิทธิ์ไม่ได้ และเลือกโหมดหลวมกว่า `coding.maxMode` ไม่ได้ (`bypass` ไม่มีทางได้).
chat ไม่รอ turn: ผลกลับมาเป็นข้อความ assistant + การ์ด `code_report`.

- ตั้งค่า: `SettingsView.coding = {chat, maxMode: plan|manual|auto|build, models: [{model, effort, note}]}`; บันทึกด้วย `settings-save {coding}` (≤12 โมเดล; คู่ `model`+`effort` ซ้ำเก็บอันเดียว)
- ฐานข้อมูล: migration 036 (`code_sessions` จำแชตต้นทาง) และ 037 (ตาราง `code_jobs`) — เพิ่มอย่างเดียว
- `CodeJobView = {id, title, folder, state: waiting|running|paused|done|stopped, phase: code|check|review, reason, round, tokens, maxTokens, costUsd, maxUsd, codeId, createdAt, updatedAt}`
  · `reason` เมื่อพัก: `budget`, `three-failures`, `same-error`, `pc-offline`, `restart`, `permission-gone`, `expired`, `denied`, `no-answer`, `session-stopped`, `session-gone`, `busy`, `error`
- งานอัตโนมัติต้องมี PC agent ที่บอก `hello.jobs: true` (เปิด "ให้รันคำสั่งบนเครื่อง" ไว้) แม้ core อยู่บนเครื่องเดียวกันก็ตาม

### B.2.2 ห้องลูก (side session) — เพิ่มแบบ optional ทั้งหมด ไม่ดัน `API_VERSION`

ห้องลูกคือห้องย่อยใต้ห้องหลักของแชตตัวต่อตัว ใช้ทำกิจกรรมเดียว (เช่น เล่นเกม) ด้วยบริบทของตัวเอง ไม่พาประวัติห้องหลักไปด้วย เปิดจากข้อเสนอของ agent (ผู้ใช้ยืนยันบนการ์ดทุกครั้ง) จบด้วยการสรุปกลับไปโผล่ที่ห้องหลัก และกลับเข้าไปเล่นต่อได้หลายรอบ

- **client → core:** `chat-send` เพิ่ม `sessionId?` (ส่งเข้าห้องนั้นเป๊ะ ๆ) และ `canSide?` (client นี้เปิดการ์ดห้องลูกได้ จึงเสนอเครื่องมือให้ agent) · คำสั่งใหม่ `{type:'session-finish', sessionId}` = สั่งจบและสรุปห้องลูกนั้น (สรุปเสร็จการ์ด `report` ไปโผล่ที่ห้องหลัก; ไม่มีข้อความใหม่ตั้งแต่จบครั้งก่อน = `error`)
- **core → client:** `SessionView` เพิ่ม `side?: boolean` และ `finishRound?: number` (จบไปแล้วกี่รอบ) · `chat-history` เพิ่ม `defaultSessionId?: number` = ห้องหลักปัจจุบันที่ `chat-send` ธรรมดาจะลง และ `sessions` เรียง**ห้องหลักไว้ตัวแรก** ที่เหลือใหม่สุดก่อน · `QueuedTurnView.sessionId?` บอกว่าคิวนี้จ่าหน้าถึงห้องไหน · **frame ใหม่** `{type:'chat-sessions', chatId, sessions, defaultSessionId?}` = รายการห้องของแชตเปลี่ยน (เปิด/จบห้องลูก ห้องอื่นเปลี่ยน) — client อัปเดตรายการและป้ายของห้องบนจอ **ห้ามสลับหน้าจอ** ตาม frame นี้
- **การ์ด `side_session`** (`data = {chatId, sessionId, title, kind: 'opened'|'report', round}`): `opened` อยู่ใต้ข้อความเปิดห้องในห้องหลัก ปุ่ม "เข้าห้อง" เปิด `sessionId` นั้น; `report` อยู่ใต้ข้อความสรุปในห้องหลัก (ข้อความสรุป quote ไว้ด้วย `>`) — client ที่ไม่รู้จัก `type` นี้วาด `fallback` ตามกติกาการ์ดเดิม
- **เครื่องมือของ agent:** `open_side_session` (ยืนยันบนการ์ดทุกครั้ง ไม่มี "ไม่ต้องถามอีก" — อยู่ในรายการถามเสมอ) และ `finish_side_session`; เสนอเฉพาะแชตตัวต่อตัวและเฉพาะ turn ที่ client ส่ง `canSide`
- **กติกาเข้ากันได้กับ core/client เก่า (สำคัญ):**
  1. `chat-send` ไม่มี `sessionId` = พฤติกรรมเดิมทุกอย่าง (ลงห้องหลักปัจจุบัน รวมขึ้นห้องใหม่เมื่อเงียบนาน/ยาวเกิน)
  2. มี `sessionId` = ห้องนั้นเป๊ะ ๆ; ต้องเป็นของแชตเดียวกัน ไม่งั้น `error` และ**ไม่หมุนห้อง**
  3. core ส่ง `chat-session` เฉพาะห้องหลักปัจจุบัน การเปลี่ยนของห้องอื่นส่ง `chat-sessions` แทน (client เก่าจะสลับหน้าจอผิดถ้าได้ `chat-session` ของห้องอื่น)
  4. **client ส่ง `sessionId` เฉพาะเมื่อห้องบนจอไม่ใช่ห้องหลัก และ core เคยส่ง `defaultSessionId` มาให้** — core เก่าจะเมิน `sessionId` แล้วข้อความลงผิดห้อง ดังนั้นไม่มีฟิลด์นี้ = ทำแบบเดิม (ข้อจำกัดเดียวกันกับ `canSide`/`session-finish`: ส่งเมื่อ core รองรับเท่านั้น)
  5. ทุกการส่งซ้ำ (retry/outbox/คิวที่กดทำต่อ) ต้องจำ `sessionId` เดิม ส่วน forward ไม่ส่ง `sessionId`
  6. Telegram/Slack/งานเบื้องหลังลงห้องหลักเสมอ และไม่มีเครื่องมือเปิดห้องลูก; chat trigger ไม่ทำงานกับข้อความในห้องลูก
  7. ห้องลูกลึกชั้นเดียว เฉพาะแชตตัวต่อตัว ย้าย `parentId` ของห้องลูกไม่ได้ และ fork ของห้องลูกเป็นห้องลูกของแม่เดิม
  8. จบซ้ำโพสต์การ์ดสรุปใบใหม่ต่อท้าย ไม่แก้ใบเดิม (ประวัติเป็นแบบเพิ่มต่อท้าย การแก้ข้อความเก่าทำ prompt cache พัง)

**โปรโตคอล PC agent** (`PcMessage` / `PcRequest` ใน `packages/shared/src/protocol.ts`)

- เครื่องมือภายใน (agent ไม่เห็น): `folder_check {folder}`, `folder_prepare {folder, plan?}` (เขียน `PLAN.md`; แผนเก่าที่ต่างกันเก็บเป็น `PLAN.<เวลา>.md`),
  `job_open {jobId, folder, title, minutes}`, `job_status {jobId}`, `job_close {jobId}`
- `job_open` ถามคำถามเดียว**บนจอของ PC เอง** (ตอบจาก core/มือถือไม่ได้). สิทธิ์เก็บในหน่วยความจำของ PC agent เท่านั้น หมดตามเวลา (≤12 ชม.)
- คำขอ tool ของงานมี `job: <jobId>`: PC รันโดยไม่ถามเฉพาะ tool ไฟล์/shell/git commit ภายในโฟลเดอร์ของงาน; ไม่มีสิทธิ์ → ปฏิเสธคำสั่งที่เปลี่ยนอะไร. tool ที่ต้องถามเสมอยังถาม
- **shell จำกัดให้อยู่ในโฟลเดอร์ไม่ได้** — ระหว่างงาน คำสั่งมีสิทธิ์เท่าบัญชี Windows (กล่องถามบอกไว้)
- `PcRequest.granted` ถูกถอดแล้ว (2026-12-07): PC เชื่อเฉพาะคำตอบบนจอของตัวเอง; `folder_prepare` จากแชตจึงถามบนจอ PC ด้วย
- "ไม่ต้องถามอีก" เป็นเรื่องระหว่าง PC agent กับแอปบนเครื่องเดียวกัน (stdin/stdout) ไม่ผ่าน core: คำถามมี `remember: {kind: command|file, target}` · คำตอบ `{type: "consent-response", id, allow, remember}` · agent ส่ง `@@mimi-remembered@@[{id, kind, target}]` · แอปส่ง `{type: "forget-remembered", id, all}` · ที่เก็บคือ `MIMI_PC_ALLOWED_FILE`
- ไฟล์ที่ turn แก้และการย้อนกลับ (Code session) ก็เป็นเรื่องระหว่าง PC agent กับแอปบนเครื่องเดียวกันเท่านั้น core และ agent สั่งไม่ได้: แอปส่ง `{type: "turn-undo", id, action: list|diff|undo|redo|clear, turn?, turns?, thread?, path?, force?}` ทาง stdin · agent ตอบ `@@mimi-turns@@{id, ok, error?, turns?, path?, diff?, truncated?, done?, skipped?, locked?, backupDir?}` และส่ง `@@mimi-turns@@{ok, changed: <turn>}` เมื่อบันทึกของ turn เปลี่ยน · `turn` คือ `traceId` ของข้อความ (มีเฉพาะข้อความของ Code session ใน `code-history` และ `code-turn-messages`) · `force` = ไฟล์ที่ผู้ใช้ยืนยันให้เขียนทับแม้เปลี่ยนหลัง turn จบ · ที่เก็บคือ `MIMI_PC_UNDO_DIR` (ไม่ตั้ง = ไม่เก็บ) · `turns[]`: `{turn, thread, root, startedAt, files: [{path, name, kind, from, added, removed, binary, state: ready|changed|done|blocked, why}], notes: [background|outside-folder|commit|nested|unfinished|not-covered], noteDetail?, undone?, canUndo, canRedo}` · `clear` ลบสำเนาที่เก็บไว้ทั้งหมด (ตอบ `busy` ถ้ามีคำสั่งกำลังรัน) · `tool-cancel` ที่มาระหว่างอ่านโฟลเดอร์ทำให้เครื่องมือนั้นไม่เริ่ม
- PC ส่ง `{type: "job-ended", jobId, reason: stopped|expired|closed}`
- ข้อผิดพลาด: `E-JOB-DENIED`, `E-JOB-TIMEOUT`, `E-JOB-FOLDER` (โฟลเดอร์โปรแกรม Mimi เอง หรือโฟลเดอร์บนสุดที่ PC อนุญาตซึ่งมี `mimi-workspaces` — ต้องใช้โฟลเดอร์ย่อย), `E-JOB-GRANT`

### B.3 Agent, overseer, setup

| ส่ง | ได้ |
|---|---|
| `agents-list` | R `agents {agents: AgentView[], tools: ToolView[], defaultAgent}` (`server.ts:1530`) |
| `agent-save {agent: AgentView, renameFrom?}` | B `agents (saved)`, `settings` (`server.ts:2004`) |
| `agent-delete {name}` | B `agents`, `settings` |
| `agent-presets` | R `agent-presets {presets: AgentPresetView[]}` |
| `overseer-get` / `overseer-save {model}` | R/B `overseer {overseer: OverseerView}` |
| `memory-list` / `memory-save {path, description?, content}` / `memory-delete {path}` | R `memory {entries: MemoryView[]}` |
| `skills-list` / `skill-save {skill, renameFrom?}` / `skill-delete {name}` | R/B `skills` (`chat-api.ts:552-565`) — `SkillView.files` คือไฟล์ประกอบในโฟลเดอร์ของ skill (รูปแบบ Anthropic `skills/<name>/SKILL.md`; ไฟล์เดี่ยว `skills/<name>.md` แบบเดิมยังอ่านได้) · `skill-delete` ตัวติดตัวแอปปฏิเสธทันที |
| `preset-save {preset: PresetView, renameFrom?}` / `preset-delete {name}` | B `settings` (`chat-api.ts:569-576`) |

### B.4 ตั้งค่า, ผู้ให้บริการโมเดล, บัญชี

| ส่ง | ได้ |
|---|---|
| `settings-get` | R `settings {settings: SettingsView}` (`protocol.ts:570-640`) |
| `settings-save {keys?, defaults?, allowedDirs?, projectRoots?, storage?, session?, timezone?, coding?}` | R `settings (saved)` |
| `preferences-save {preferences: PreferencesView}` | B `settings` |
| `search-service-test {id?, service?, key?, keys?, query?}` | R `search-service-tested {id, ok, results?, reason?, detail?}` — ค้นจริงหนึ่งครั้ง ไม่เก็บอะไร (`id` = ตัวที่เก็บไว้, `service` = ตัวที่กำลังพิมพ์ คู่กับ `key`, `keys` = ค่าที่เพิ่งพิมพ์ของตัวสำเร็จรูป ชื่อ env → ค่า) |
| `search-service-save {service: SearchServiceDef, key?, untested?}` / `search-service-remove {id}` | B `settings (saved)` หรือ `error {requestType, reason}` — ลองค้นก่อนเก็บเสมอ เว้นแต่ `untested` |
| `provider-connect {id, name?, baseURL?, apiKey?, models?}` | B `settings` (หรือ `error` ถ้าเรียกรายชื่อโมเดลไม่ได้) |
| `provider-update {id, name?, baseURL?, models?}` / `provider-remove {id}` | B `settings` |
| `chatgpt-plan-connect` | R `provider-auth-url {id, url}` → เปิดเบราว์เซอร์ → B `settings` |
| `google-connect` / `microsoft-connect` | R `google-auth-url` / `microsoft-auth-url {url}` → เปิดเบราว์เซอร์ |
| `oauth-accounts` / `oauth-account-save {account, id?}` / `-remove {id}` / `-default {id}` | R/B `oauth-accounts` |
| `oauth-account-connect {id}` | R `oauth-auth-url {accountId, service, url}` → เมื่อเสร็จ B `oauth-accounts (saved)` |
| `connector-connections` / `connector-connection-save` / `-remove` / `-default` | R/B `connector-connections` (+ B `tools`) |
| `connector-connection-connect {id}` | R `connector-auth-url {connectionId, url}` |
| `connector-connection-test {connector, operation, input, account?}` | R `connector-test-result {ok, message}` |
| `connector-operation-options {reqId, …}` | R `connector-options {reqId, ok, options[]}` |
| `secrets-list` / `secrets-save {values}` | R/B `secrets {names[]}` (ค่าไม่เคยส่งกลับ) |
| `mail-watch` / `mail-watch-save {account, password?, smtpPassword?}` / `-delete {id}` / `-check` / `mail-account-test {id}` | R `mail-watch` |
| `calendar-sync` / `calendar-sync-now` / `calendar-calendars {account}` / `calendar-set {account, calendarId}` | R `calendar-sync` / `calendar-calendars` |
| `profile-get` / `profile-save {profile}` | R/B `profile` |
| `backups-list` / `backup-create {includeSecrets}` | R `backups {backups[], dir, created?}` → ดาวน์โหลด `GET /api/backups/<name>` |

**ความลับเดินทางทางเดียว:** API key, รหัสผ่านเมล, secret ส่งจาก client ไป server เท่านั้น (`settings-save.keys`,
`provider-connect.apiKey`, `search-service-save.key`, `search-service-test.key`/`keys`, `secrets-save`, `mail-watch-save.password`) เซิร์ฟเวอร์ไม่ส่งค่ากลับ (`protocol.ts:569`)
แอปห้ามเก็บค่าเหล่านี้ในเครื่องหลังส่งแล้ว

**บริการค้นเว็บ:** `SettingsView.search = {first, services: SearchServiceView[]}` (core รุ่นเก่าไม่มีช่องนี้ ให้ใช้ `toolKeys` แทน)
- `services` เรียงตามที่หน้าแสดง: ตัวสำเร็จรูปที่ต้องมีคีย์, ตัวที่ผู้ใช้เพิ่มเอง (`own: true`, id ขึ้นต้น `own-`), แล้ว `duckduckgo` · `place` = ลำดับที่จะถูกลอง (ไม่มี = ไม่ถูกใช้) · คีย์มีแค่ `keySet` (ครบทุกช่องแล้ว)
- ตัวสำเร็จรูปบอก `fields: [{env, kind: key|login|password|zone, set}]` ว่าต้องกรอกอะไร · ตัวที่ส่งผลของคนอื่นมี `engines` (`google`, `bing`), `engine` ที่ใช้อยู่ และ `engineEnv` ถ้าเลือกได้
- คีย์ของตัวสำเร็จรูปและตัวที่ใช้ก่อนบันทึกด้วย `settings-save.keys` (ชื่อใน `fields[].env`, `engineEnv` และ `MIMI_SEARCH_BACKEND`; ค่าว่าง = ลบ / อัตโนมัติ)
- `reason`: `key|quota|refused|blocked|timeout|network|redirect|shape|empty|service` ให้แอปแปลเป็นคำที่บอกว่าต้องทำอะไร · `detail`/`message` คือคำจากบริการ (ปิดคีย์แล้ว)
- เปลี่ยนที่อยู่ไปเซิร์ฟเวอร์อื่นต้องพิมพ์คีย์ใหม่ คีย์เดิมไม่ถูกส่งไปที่ใหม่

### B.5 แจ้งเตือน

| ส่ง | ได้ |
|---|---|
| `notifications-list` | R `notifications {items: NotificationItem[], unread}` (50 ล่าสุด) |
| `notifications-read {ids?}` | B `notifications` (ไม่ใส่ ids = อ่านทั้งหมด) |
| `push-key` / `push-subscribe` / `push-test` | Web Push — ดู `push-and-background.md` |
| `push-devices` / `push-unsubscribe {endpoint}` | R/B `push-devices` — รายการมีทั้ง Web Push และแอป native (`platform`), ลบได้ทั้งสองแบบ |
| `native-push-register {platform, token, label?, appVersion?, bundleId?, sandbox?}` / `native-push-unregister {token}` **[api 1]** | B `push-devices` (เหมือน A.6.1) |

### B.6 Trigger, workflow, เครื่องมือ (หน้าจัดการ)

| ส่ง | ได้ |
|---|---|
| `triggers-list` / `triggers-sync` | R `triggers {triggers: TriggerInfo[]}` (`triggers-sync` = เฉพาะ active และ mark ว่า sync แล้ว) |
| `trigger-create {trigger}` / `trigger-update {id, patch}` / `trigger-delete {id}` / `trigger-run {id}` / `trigger-cancel {id}` | B `triggers` |
| `workflows-list {agent?}` | R `workflows {workflows, pool, nodeTypes, customNodes}` |
| `workflow-save {workflow, renameFrom?}` / `workflow-delete {agent, name}` | B `workflows (saved)`, `triggers` |
| `workflow-run {agent, name, input?, pins?}` / `workflow-run-from {…, nodeId, runId}` | R `workflow-result {result}` + B `workflow-runs` |
| `workflow-runs {agent, name}` / `workflow-run-get {id}` | R `workflow-runs` / `workflow-run-record` |
| `workflow-test-node {workflow, node, input}` | R `workflow-node-result` |
| `workflow-expr-preview {reqId, text, json, nodes?, vars?}` | R `workflow-expr-preview {reqId, ok, value?, error?}` |
| `workflow-import-n8n\|make\|zapier {agent, json, save, reqId?}` | R `workflow-import` (+ B `workflows` เมื่อ save) |
| `trigger-pool-save {entry}` / `trigger-pool-delete {name}` | B `workflows` |
| `tools-list` | R `tools` (`ToolPoolView`) |
| `tool-save` / `tool-delete` / `tool-preset-save` / `tool-preset-delete` / `mcp-save` / `mcp-delete` / `mcp-refresh` | B `tools`, `agents` |
| `connector-import-preview\|save {source, key?, label?, replace?, reqId?}` / `connector-import-delete {key}` | R `connector-import-report` (+ B `tools`) |
| `packs-list` / `pack-preview\|pack-install {id?\|source?\|url?+sha256?, reqId?}` / `pack-update-preview\|pack-update {id?\|source?\|url?+sha256?, digest?, reqId?}` / `pack-remove-preview\|pack-remove {id}` | R `packs` / `pack-report` / `pack-update-report` / `pack-remove-report` (ลิงก์ใช้ https เท่านั้น, ≤ 4 MB, ตรวจ sha256 ถ้าส่งมา) |
| `hooks-list` / `hooks-save {hooks: HookDefinitionView[]}` | R/B `hooks {hooks, broken?, saved?}` — เขียน `user/hooks.json` ทั้งไฟล์; hook ผิด → `error.requestType=hooks-save` และไฟล์เดิมไม่เปลี่ยน (2026-12-05) |

### B.7 คลังความรู้, ตู้เสื้อผ้า, ฉาก, แกลเลอรี

| ส่ง | ได้ |
|---|---|
| `knowledge-list` / `knowledge-save {collection}` / `knowledge-delete {name}` | R/B `knowledge` |
| `knowledge-documents {collection}` / `knowledge-remove-document {collection, id}` | R `knowledge-documents` |
| `knowledge-add {collection, title?, text?, url?, attachmentId?, path?}` | R `knowledge-added {documentId, chunks, warning?}` + `knowledge-documents` (ไฟล์: อัปโหลดด้วย `/api/upload` ก่อนแล้วส่ง `attachmentId`) |
| `knowledge-search {query, collection?}` / `knowledge-embed {collection}` | R `knowledge-results` / `knowledge-embedded` |
| `wardrobe-list` / `wardrobe-save {outfit, renameFrom?}` / `wardrobe-delete {id}` | R/B `wardrobe {outfits}` |
| `backgrounds-list` / `background-save` / `background-delete` / `background-select {agent?, choice}` | R/B `backgrounds {items, settings}` (`choice`: id, `"none"`, `"auto"`, `""`) |
| `gallery-list {agent, query?, offset?, limit?}` / `gallery-update` / `gallery-delete` | R `gallery {…, total, items}` / B `gallery-changed` |

### B.8 คำสั่งเก่าที่แอป native ไม่ต้องใช้

`send {text, agent?}` (คุยแบบไม่มีแชต สำหรับ CLI: `server.ts:1168`) และ `history` → `history` (`server.ts:1235`)
frame `user-message` และ `event` ของ turn แบบนี้ไม่มี `chatId`

---

## ส่วน C — ชนิดข้อมูลหลักที่แอปแชตต้องใช้ (สรุป)

| ชนิด | ที่ | สาระ |
|---|---|---|
| `ChatView` | `protocol.ts:184-195` | `id, kind, title, agents[], lastMessageAt, preview, unread` — direct ที่ `title` ว่างให้ใช้ชื่อแสดงของ agent |
| `SessionView` | `protocol.ts:155-167` | `id, chatId, title, summary, auto, createdAt, lastMessageAt, readAt, unread` |
| `ChatMessageView` | `protocol.ts:87-110` | ดูตัวอย่าง B.2 |
| `AttachmentView` | `protocol.ts:72-84` | ดู A.3 |
| `AgentEvent` | `events.ts:26-69` | `run-start`, `text-delta`, `tool-call`, `tool-result`, `attachment`, `usage`, `permission-request`, `permission-decision`, `agent-activity`, `task-*`, `run-finish` |
| `RunFinishReason` | `events.ts:7-16` | `stop`, `max_rounds`, `max_tokens`, `trace_budget`, `handoff`, `aborted`, `error` |
| `PermissionRequest` | `permissions.ts:3-19` | ดู `realtime.md` ข้อ 5 |
| `LiveTurnView` | `protocol.ts:136-152` | turn ที่ยังวิ่งตอนเปิดแชต |
| `AgentView` | `protocol.ts:414-447` | `name, displayName?, avatar?, portrait?, sprites?, character?, status?, …` |
| `NotificationItem` | `protocol.ts:247-281` | `id, kind, title, body, chatId?, agent?, createdAt, read` |
| `SettingsView.ready` | `protocol.ts:637` | `false` = ยังไม่มี agent หรือ provider ยังไม่ต่อ → พาไปหน้า setup |
