# แผนงาน Android (Tauri) — ทำขนานกับแผน 2026-12-09 โดยไม่ทับกัน

เขียนเมื่อ 2026-12-10 ให้ agent อีกตัวทำ (agent F) **ยังไม่มีอะไรถูกลงมือทำ** · อ่านร่วมกับ [`plan-2026-12-09-slow-network-cancel-resources.md`](plan-2026-12-09-slow-network-cancel-resources.md) (เรียกว่า "แผนหลัก")

## 0. ข้อเท็จจริงที่อ่านมาจากโค้ดและเอกสาร (ไม่ได้รันอะไร)

- แอป Android = **Tauri 2 + Rust** ที่ `apps/tauri` ครอบ UI เว็บ `packages/ui` ตัวเดียวกับเว็บ/PWA/เดสก์ท็อป (`docs/android.md`) ตรรกะ agent ทั้งหมดอยู่ที่ core ผ่านเน็ต ไม่มีโหมดรันในเครื่อง (ทิศทางจัดจำหน่ายที่เจ้าของตกลงไว้)
- โค้ดที่เป็นของ Android จริง ๆ มีน้อย:
  - `src-tauri/src/lib.rs` (315 บรรทัด) หน้าเชื่อมต่อ จำที่อยู่ core · `connect.html` · `shell.js` (241 บรรทัด ใช้ร่วมกับเดสก์ท็อป)
  - Kotlin กาว `src-tauri/gen/android/app/src/main/java/app/mimi/tauri/`: `MainActivity.kt` (ขอบจอ/คีย์บอร์ด, ปุ่ม back, สะพาน `window.MimiAndroid`), `Notifier.kt`, `NotifyService.kt` — โฟลเดอร์ `generated/` เป็นของ Tauri อย่าแก้
  - `AndroidManifest.xml`, `build.gradle.kts`
- **ยังไม่เคยวัดอะไรบนเครื่องจริง** (RAM, FPS, เวลาเปิดแอป) — `tauri-spike.md` บอกเองว่ามีแค่ขนาด APK 9.2 MB
- `NotifyService.kt`: foreground service ต่อ WebSocket `/ws` ด้วย OkHttp (`pingInterval 30 s`, retry 1→60 s) ส่ง `hello` แล้วสนใจแค่ frame `notification` ตอนแอปไม่อยู่หน้าจอ ไม่รอดรีบูตหรือเมื่อระบบฆ่าแอป
- ฝั่ง core มี FCM/APNs/WNS แล้ว (`notify/native-push.ts`, `docs/native/push-and-background.md` §2.2, §3) แต่แอป Tauri ยังไม่ลงทะเบียน token
- `WebView.onPause()` หยุด JavaScript ของหน้าตอนแอปไปเบื้องหลัง (`tauri-spike.md` รอบ 5)
- release build ตั้ง `usesCleartextTraffic = true` (`build.gradle.kts:21,30`) ชื่อแอป `Mimi Tauri Spike` เวอร์ชัน `0.1.0` package id `app.mimi.tauri` เซ็นด้วย keystore ทดลอง
- build บน Windows ล้มที่ขั้น symlink ต้องใช้ทางเลี่ยง 3 ขั้นด้วยมือ (`docs/android.md`)

## 1. กติกาไม่ให้ทับกัน (อ่านก่อนเริ่ม)

| agent F **แก้ได้** | agent F **ห้ามแตะ** (เป็นของ agent อื่นในแผนหลัก) |
|---|---|
| `apps/tauri/**` ยกเว้น `src/desktop.rs` | `packages/ui/**` (agent C) |
| `docs/android.md`, `docs/tauri-spike.md`, ไฟล์ใหม่ `docs/android-*.md` | `packages/core/**`, `docs/native/realtime.md` (agent A) |
| `apps/tauri/scripts/**` (สคริปต์ build ใหม่) | `apps/windows/**` (agent B, D) |
| | `Documents\Mimi\agents\*`, `mimi.json` ของเจ้าของ |

- ต้องการให้ agent อื่นแก้อะไร → **ไม่แก้เอง** เขียนเป็นข้อใน §6 "คำขอถึง agent อื่น" ของเอกสารนี้ เจ้าของจะส่งต่อ
- UI ถูกฝังใน `.so` ตอนคอมไพล์ (`npm run sync-ui` คัดลอก `packages/ui`) ขณะที่ agent C กำลังแก้ `app.js` สำเนานั้นอาจครึ่ง ๆ กลาง ๆ → ทุกครั้งที่ build ให้บันทึกวันที่/เวลาและ hash ของ `packages/ui/app.js` ลงรายงาน และ **ห้ามถือ build ที่ได้ระหว่างที่ C ยังทำอยู่เป็น build ปล่อย**
- ห้าม commit/push/deploy ห้ามสร้างหรือ commit keystore (เจ้าของถือเอง) ตั้งค่า `JAVA_HOME`, `ANDROID_HOME`, `NDK_HOME`, `GRADLE_USER_HOME` เฉพาะตอนรันคำสั่ง ชี้ไปไดรฟ์ P: (C: เหลือน้อย)
- build Gradle/WinUI ชนกันเองได้: ถ้า agent B กำลังบิลด์ `apps/windows` อย่าวัด RAM/เวลาบนเครื่องเดียวกันพร้อมกัน ตัวเลขจะเพี้ยน

## 2. งาน (เรียงลำดับ)

### AN0 — วัด baseline บนเครื่องจริงก่อน (ต้องใช้มือถือของเจ้าของ)
ผลที่ได้: `docs/android-baseline-2026-12-10.md`
- build APK จาก `main` ปัจจุบัน ติดตั้งด้วย `adb` วัดด้วย `adb shell dumpsys meminfo app.mimi.tauri`, `dumpsys gfxinfo` ได้อย่างน้อย: เวลาเปิดแอปจนเห็นแชต, RAM ตอนเปิดแชต / ตอนสตรีมคำตอบ / ตอนอยู่เบื้องหลัง 5 นาที, FPS ตอนเลื่อน และ (ถ้าเปิด) ตอนฉาก 2D/3D
- ถ้ามีสคริปต์จำลองเน็ตช้าจาก agent D (WP0, `scripts/slow-link.mjs`) ให้ผูกที่ `0.0.0.0` แล้วให้มือถือต่อผ่าน IP ของ PC ในวง LAN วัดซ้ำที่ ~5–7 KB/s ถ้ายังไม่มีก็ทำส่วนที่ไม่ต้องใช้ก่อน อย่ารอ
- ตัวเลขทุกตัวต้องบอกวิธีวัดและรุ่นเครื่อง/เวอร์ชัน Android อย่าเดา
- **ผมไม่รู้รุ่นมือถือของเจ้าของ** ให้ถามจากเจ้าของ ไม่เดา

### AN1 — NotifyService ทนเน็ตช้า และไม่ดูดข้อมูลที่ไม่ต้องใช้
สิ่งที่อนุมานจากโค้ด (**ต้องยืนยันด้วยการวัดก่อนแก้**):
- บริการเบื้องหลังต่อเข้ามาเป็น client ปกติ จึงน่าจะได้ `welcome` ก้อนใหญ่ทุกครั้งที่ต่อใหม่ และ frame broadcast ของทุกแชต (รวม `text-delta` ทีละ token ตามสาเหตุ E/F ของแผนหลัก) ทั้งที่ใช้แค่ `notification` → เปลืองเน็ตมือถือและแบต
- `pingInterval(30 s)` ของ OkHttp ปิดการเชื่อมต่อถ้า pong ไม่กลับมาก่อนรอบ ping ถัดไป บนลิงก์ 5–7 KB/s ที่มี frame ใหญ่คั่น pong อาจมาช้าจนบริการวนเชื่อมต่อใหม่ ซึ่งดาวน์โหลด `welcome` ซ้ำอีก
ที่ต้องทำ:
1. วัดจริงด้วย proxy จำลองเน็ตช้า: นับไบต์ที่บริการรับต่อชั่วโมงตอนไม่มีกิจกรรม และจำนวนครั้งที่ต่อใหม่
2. ถ้ายืนยัน ให้เลือก **ทางไหนทางหนึ่ง** (เจ้าของตัดสินใจ — §5 ข้อ 1):
   - (ก) ให้บริการเลิกใช้ WebSocket แล้ว **poll `GET /api/notifications?afterId=`** ซึ่งมีอยู่แล้วและเบามาก (`push-and-background.md` §3) ใช้ได้โดยไม่แก้ core
   - (ข) ให้บริการยังใช้ WebSocket แต่ขอ core ให้มีโหมด "รับเฉพาะ notification" (ต้องขอ agent A ผ่าน §6)
3. ปรับ ping/timeout ให้ผ่อนกว่าเดิมบนลิงก์ช้า และใช้ backoff + jitter ไม่ใช่ทวีคูณล้วน
4. ทดสอบ: ตัดสัญญาณกลางทาง, สลับ Wi-Fi/ข้อมูลมือถือ, token ถูกปฏิเสธ (close 4003) ต้องหยุดไม่วนซ้ำ

### AN2 — รอดการรีบูต/ระบบฆ่าแอป (ต้องให้เจ้าของเลือกก่อน — §5 ข้อ 2)
ปัจจุบัน foreground service ตายแล้วไม่กลับมา ตัวเลือก:
- **FCM** (ฝั่ง core พร้อม: ลงทะเบียน `native-push-register`, ส่งผ่าน relay ที่ gateway): ต้องมีโปรเจกต์ Firebase และ `google-services.json` ที่เจ้าของสร้างเอง ผูกกับ Google; ใช้ `content: "minimal"` แล้วแอปดึงข้อความจริงเอง (ตามข้อตกลง Q4 ในเอกสาร push)
- **ไม่ใช้ Google**: `BOOT_COMPLETED` receiver + WorkManager poll (ขั้นต่ำ 15 นาที ไม่ทันเวลาจริง) หรือ UnifiedPush (ผู้ใช้ต้องลงแอปเพิ่ม)
- ไม่ว่าทางไหน ให้ตรวจ battery optimization / ตัวฆ่าแอปของผู้ผลิตเครื่อง และมีทางขอผู้ใช้ยกเว้น **ผมยังไม่รู้ว่าเครื่องเจ้าของยี่ห้ออะไร**
- ห้ามเขียน service account/คีย์ลง repo

### AN3 — แตะแจ้งเตือนแล้วไปที่แชตนั้น
`MainActivity.kt` มี `takePendingChat()` และ `Notifier.post(... chatId)` แล้ว แต่เอกสาร `tauri-spike.md` รอบ 5 ยังเขียนว่า "ยังไม่พาไปแชตนั้น" **สถานะปัจจุบันไม่ชัด — ให้ทดสอบบนเครื่องจริงก่อน** ว่าทำงานตอนแอปปิดสนิท / อยู่เบื้องหลัง / อยู่หน้าจอ ถ้าไม่ทำงานค่อยแก้ (สะพานอยู่ฝั่ง Kotlin แต่การเปิดแชตอยู่ที่ `packages/ui` ถ้าต้องแก้ UI ให้เขียนใน §6)

### AN4 — ความปลอดภัยการเชื่อมต่อ
- release ตั้ง `usesCleartextTraffic = true` เพราะ core บน LAN เป็น `http/ws` Network Security Config ของ Android ระบุได้ตามชื่อโดเมน ไม่รองรับช่วง IP (CIDR) จึงจำกัดเฉพาะวง LAN ด้วยไฟล์นั้นไม่ได้
- ทางที่ทำได้: ตรวจ `normalize_core` / `connect.html` ใน `lib.rs` ว่าตอนนี้ยอมรับที่อยู่แบบไหน แล้ว **ให้หน้าเชื่อมต่อปฏิเสธหรือเตือนชัดเจนเมื่อเป็น `http://` ที่ไม่ใช่ IP ภายใน/`.local`** ส่วน Railway เป็น https อยู่แล้ว
- ตัวเลือกใหญ่กว่า (ทำ build สองแบบ: Play Store ห้าม cleartext / sideload อนุญาต) ให้เจ้าของเลือก — §5 ข้อ 3

### AN5 — ตัวตนของแอปก่อนขึ้น Play Store (ต้องให้เจ้าของตัดสิน — §5 ข้อ 4)
- **package id เปลี่ยนไม่ได้หลังเผยแพร่** ตอนนี้เป็น `app.mimi.tauri` ชื่อ `Mimi Tauri Spike` เวอร์ชัน `0.1.0` (ใน `tauri.conf.json` และ `package.json` มี `0.0.1` อีกที่ เลขไม่ตรงกัน)
- agent F ทำได้: เสนอชื่อ/ไอคอน/เวอร์ชันให้เจ้าของเลือก เตรียมตำแหน่งแก้ทั้งหมด (`tauri.conf.json`, `package.json`, `gen/android/app/tauri.properties`, `strings.xml`) แต่ **ไม่เปลี่ยน package id จนกว่าเจ้าของยืนยัน**
- การสร้าง release keystore และบัญชี Play Console เป็นของเจ้าของ (ข้อมูลลับ/บัญชี/ค่าธรรมเนียม) agent F เขียนขั้นตอนให้ทำเองเท่านั้น

### AN6 — สคริปต์ build ขั้นตอนเดียว
ผลที่ได้: `apps/tauri/scripts/build-android.ps1` (หรือ `.mjs`)
- ทำทางเลี่ยง symlink ให้อัตโนมัติ: `npm run sync-ui` → `tauri android build` (ยอมให้ล้มที่ขั้น symlink) → คัดลอก `libmimi_tauri_lib.so` ไป `jniLibs/arm64-v8a/` → `gradlew :app:assembleArm64Release -x rustBuildArm64Release` → `zipalign -p 4` → `apksigner sign`
- path ของ keystore และรหัสผ่านอ่านจากตัวแปรแวดล้อมหรือพรอมต์ **ห้ามเขียนลงไฟล์/ล็อก**; ไม่ระบุก็ใช้ keystore ทดลองและพิมพ์เตือนว่าไม่ใช่ตัวปล่อยจริง
- พิมพ์ hash ของ `packages/ui/app.js` และเวลา build ตอนจบ (ดู §1)
- เช็กว่าไม่ต้องเปิด Developer Mode (เป็นการแก้ค่าระบบ ห้ามแก้เอง)

### AN7 — รอตรวจกับงาน agent C (หลัง C เสร็จ)
`WebView.onPause()` หยุด JS ตอนแอปไปเบื้องหลัง → ระบบ Outbox/retry ที่ agent C เขียนใน `app.js` จะ **ส่งซ้ำไม่ได้ตอนล็อกจอหรือสลับแอป** ให้ทดสอบเมื่อ C เสร็จ: กดส่งบนเน็ตช้าแล้วล็อกจอ → ข้อความต้องไม่หาย ไม่ซ้ำ (core ตัดซ้ำด้วย `clientId`) และกลับมาแล้วต้องส่งต่อได้ ถ้าไม่ได้ให้บันทึกใน §6 ไม่แก้ `app.js` เอง

### ไม่ทำในรอบนี้ (ตั้งใจ)
- widget หน้าจอหลัก (แอป Kotlin เดิมมี Tauri ยังไม่มี) และตัวอัปเดตในแอป: ไม่ใช่ตัวบล็อก ถ้าลง Play Store ระบบอัปเดตเองได้ ให้ถามเจ้าของว่าต้องการ sideload แยกหรือไม่
- รันโมเดลในเครื่อง: ขัดกับทิศทางจัดจำหน่าย

## 3. เรียงลำดับและสิ่งที่พึ่งกัน

| งาน | รอใคร | เริ่มได้เลยไหม |
|---|---|---|
| AN6 สคริปต์ build | ไม่รอใคร | ใช่ (ทำก่อน เพราะ AN0 ใช้) |
| AN0 baseline | สคริปต์เน็ตช้าของ D (เฉพาะส่วนวัดเน็ตช้า) + มือถือจริง | ส่วนปกติเริ่มได้ |
| AN1 | AN0; ถ้าเลือกทาง (ข) ต้องรอ agent A | หลัง AN0 |
| AN2, AN5 | เจ้าของตัดสินใจ §5 | ไม่ — รอคำตอบ |
| AN3, AN4 | ไม่รอใคร | ใช่ |
| AN7 | agent C เสร็จ | ไม่ |

## 4. เกณฑ์เสร็จ
- ทุกข้อมีผลที่วัด/ทดลองจริงบนมือถือ ไม่ใช่แค่ "build ผ่าน" ข้อที่ยังไม่ได้ลองด้วยมือให้ระบุชัดใน `HANDOFF.md`
- ทดสอบ Rust ด้วย `cargo test` ถ้าแตะ `lib.rs`; Kotlin ที่เพิ่มตรรกะ (retry/backoff) แยกเป็นฟังก์ชันที่ทดสอบได้ด้วย unit test
- อัปเดต `docs/android.md` ส่วน "สถานะและข้อจำกัดที่รู้" ให้ตรงของจริง (ตอนนี้บางข้ออาจล้าสมัย เช่น ข้อ AN3)
- ไม่ commit/push/deploy ไม่แตะไฟล์ในตาราง "ห้ามแตะ"

## 5. คำถามถึงเจ้าของ (agent F ห้ามเดา — หยุดถาม)
1. **AN1:** ถ้าวัดแล้วบริการเบื้องหลังดูดข้อมูลมาก — เปลี่ยนเป็น poll `/api/notifications` (ไม่ต้องแก้ core, ช้ากว่าเล็กน้อย) หรือรอให้ core มีโหมดรับเฉพาะ notification?
2. **AN2:** ยอมให้ผูก FCM (Google/Firebase) หรือไม่? ถ้าไม่ ยอมรับว่าแจ้งเตือนอาจช้า/หายเมื่อระบบฆ่าแอปได้ไหม
3. **AN4:** Play Store ห้าม cleartext ได้ไหม (ต้องใช้ https เท่านั้น) หรือยังต้องต่อ core ที่บ้านผ่าน `http://` จากแอปตัวเดียวกัน?
4. **AN5:** ชื่อแอปและ package id สุดท้ายคืออะไร (เปลี่ยนไม่ได้หลังเผยแพร่)? ใช้ `app.mimi.tauri` ต่อหรือเปลี่ยน
5. รุ่นมือถือ / ยี่ห้อ / เวอร์ชัน Android ที่ใช้ทดสอบ

## 6. คำขอถึง agent อื่น (agent F เติมที่นี่ ห้ามแก้ไฟล์ของคนอื่นเอง)

- **ถึง agent C (packages/ui) — AN3, วัดบน Samsung SM-N975F/Android 12 เมื่อ 2026-12-10:** แตะแจ้งเตือนแล้วไม่จบที่แชตนั้น `packages/ui/app.js` `wake()` เรียก `openNotifiedChat()` (ซึ่งเรียก `openChat(id)` ส่ง `chat-open` ของแชตจากแจ้งเตือน) แล้วยังไหลต่อถึงบล็อก catch-up ที่ส่ง `chat-open` ของ `state.chat` เดิมทันทีในรอบเดียวกัน ผลคือ meter เห็น `chat-open` 2 ครั้งและ `chat-history` 2 ครั้งหลังแตะ แล้วประวัติของแชตเดิมมาทีหลังจึงทับแชตที่ควรเปิด (ฝั่ง Kotlin ส่ง chatId ถูกต้องแล้ว ยืนยันด้วย log ชั่วคราว `takePendingChat -> 1`) · ขอให้: ถ้า `openNotifiedChat()` เปิดแชตจากแจ้งเตือนสำเร็จ ให้ข้าม catch-up `chat-open` ของแชตเดิม (หรืออัปเดต `state.chat` ให้เป็นแชตใหม่ก่อนตัดสินใจ) · cold start จาก intent ของแจ้งเตือนทำงานถูกต้องอยู่แล้ว ไม่ต้องแตะส่วนนั้น
- **ถึง agent A (packages/core) — AN1, เจ้าของเลือกทาง (ข) เมื่อ 2026-12-10:** ขอโหมด "รับเฉพาะ notification" สำหรับ client ที่ไม่ได้แสดง UI (NotifyService ของแอป Android) · ข้อเสนอ: `hello` มี flag เพิ่ม (เช่น `notifyOnly: true`) แล้ว server ส่งให้เฉพาะ `welcome` (หรือ welcome แบบย่อ), `notification`, `ping`/`pong`, close/error ที่จำเป็น — ไม่ต้องส่ง `chats`, `busy`, `queue`, `chat-event`, `chat-message`, `chat-turn-messages` ฯลฯ ให้ client นั้น · เหตุผลจากการวัด: service รับเพิ่ม ~83 KB ต่อคำตอบ 600 token (ในนั้น `chat-event` 73,027 B) แต่ใช้จริงแค่ `notification` 418 B และบนลิงก์ 6 KB/s ข้อมูลค้างทำให้ pong ช้าแล้วถูกตัดต่อใหม่ · หมายเหตุ: heartbeat 30 วิ ของ core เองก็ตัด connection ที่ pong ค้างหลังข้อมูลได้ จึงควรพิจารณา heartbeat/read timeout ของ client ที่ `notifyOnly` ด้วย · ผมไม่แก้ core เอง

## 7. Prompt สำหรับ agent F (บรรทัดเดียว)
```text
อ่าน docs/plan-2026-12-10-android.md (ถ้าขัดกับแผน 2026-12-09 ให้ §1 ของเอกสารนี้ชนะ) แล้วทำ AN6 กับ AN0 ก่อน แล้วหยุดรอผมตรวจ แตะเฉพาะไฟล์ใน apps/tauri (ยกเว้น desktop.rs) และ docs/android*.md ห้ามแตะ packages/ui, packages/core, apps/windows ห้าม commit/push/deploy ห้ามสร้างหรือ commit keystore ข้อที่ต้องให้เจ้าของเลือกใน §5 ให้หยุดถาม ไม่ต้องเดา ทุกข้อต้องมีผลวัดจริงบนมือถือ จบแล้วอัปเดต HANDOFF.md พร้อมบอกสิ่งที่ยังไม่ได้ลองด้วยมือ
```
