# แอป Android ของ Mimi = Tauri + Rust

**ตัดสินใจเมื่อ 2026-11-11 (เจ้าของโปรเจกต์):** แอป Android หลักของ Mimi คือแอป **Tauri 2 + Rust** ใน [`apps/tauri`](../apps/tauri)
ที่ครอบ UI เว็บตัวเดียวกับเดสก์ท็อปและ PWA (`packages/ui`) แอป **Kotlin + Jetpack Compose** เดิมที่เคยอยู่ใน `android/` **เลิกใช้และถอดออกจาก repo แล้ว**

เอกสารนี้มีไว้กันสับสนว่า "แอป Android" คืออะไร แก้ตรงไหน และ build ยังไง

## สั้น ๆ

| เรื่อง | คำตอบ |
|---|---|
| แอป Android ที่ใช้จริง | `apps/tauri` (package id `app.mimi.tauri`) |
| หน้าจอทั้งหมดมาจาก | `packages/ui` (JavaScript ธรรมดา ไม่มี build step) ใช้ร่วมกับเว็บ, PWA, Tauri เดสก์ท็อป และ Electron |
| ตรรกะ agent / ข้อมูล / sync | อยู่ที่ core (`packages/core`, Node) ไม่ได้รันบนมือถือ แอปต่อ core ผ่าน HTTP + WebSocket |
| แอป Kotlin เดิม (`android/`) | ถอดออกแล้ว สำรองไว้ที่ git tag `kotlin-android-final` |
| แอป Windows (WinUI) และ macOS (SwiftUI) ใน `apps/` | **ไม่เกี่ยวกับการตัดสินใจนี้** ยังเป็นโค้ดแยกของมันเอง |

## โครงสร้าง: อะไรอยู่ที่ไหน

```
packages/ui/                 หน้าจอทั้งหมด (แชต, agent, hub, ตั้งค่า) — แก้หน้าตา/พฤติกรรมของแอปที่นี่
apps/tauri/src-tauri/src/    ส่วน Rust ของเปลือก: หน้าเชื่อมต่อ, จำที่อยู่ core (core.txt), CSP, ถาด/หน้าต่าง (เดสก์ท็อป)
apps/tauri/src-tauri/gen/android/   โปรเจกต์ Android ที่ Tauri สร้างให้ มี Kotlin เล็กน้อย (MainActivity, NotifyService)
apps/tauri/src-tauri/tauri.conf.json   ชื่อแอป, identifier, CSP, ที่มาของ UI (frontendDist = packages/ui)
```

**อย่าสับสน:** `gen/android/` มีไฟล์ Kotlin จริง แต่เป็น "กาว" เล็ก ๆ ของ WebView (ขอบจอ/คีย์บอร์ด, แจ้งเตือน, ไมค์/กล้อง/ไฟล์แนบ,
บริการแจ้งเตือนเบื้องหลัง) ไม่ใช่แอป Kotlin เดิม และไม่ได้ถูกถอดออก

ถ้าจะ… | แก้ที่
--- | ---
เปลี่ยนหน้าตา/พฤติกรรมในแชต (เช่น ใครพูด) | `packages/ui/app.js`, `app.css`
เปลี่ยนวิธีที่แอปต่อ core / หน้าเชื่อมต่อ | `apps/tauri/src-tauri/src/lib.rs`, `apps/tauri/src-tauri/src/connect.html`
เปลี่ยนการทำงานเฉพาะ Android (แจ้งเตือนเบื้องหลัง, สิทธิ์) | `apps/tauri/src-tauri/gen/android/app/src/main/...`
เปลี่ยนตรรกะ agent / ส่งงานระหว่าง agent | `packages/core` (ต้อง deploy core ที่ใช้อยู่ด้วย)

## Build APK (บน Windows)

เครื่องมือที่ต้องมี: Rust (+ target `aarch64-linux-android`, `tauri android init` เพิ่มให้), JDK 17, Android SDK (platform 34, build-tools 34.0.0),
NDK 27.2.12479018 ตัวแปร `JAVA_HOME`, `ANDROID_HOME`, `NDK_HOME` (และ `GRADLE_USER_HOME` ถ้าไม่อยากใช้ไดรฟ์ C:) ตั้งเฉพาะตอนรันคำสั่งก็พอ

**ทางเดียวที่แนะนำ: สคริปต์ขั้นตอนเดียว** `apps/tauri/scripts/build-android.ps1` (ทำทางเลี่ยง symlink ให้เอง ไม่ต้องเปิด Developer Mode):

```powershell
$env:JAVA_HOME  = 'C:\Program Files\Microsoft\jdk-17.0.21.21-hotspot'
$env:ANDROID_HOME = 'P:\Android\Sdk'
$env:GRADLE_USER_HOME = 'P:\Android\gradle'
cd apps/tauri
.\scripts\build-android.ps1
```

สคริปต์รัน `npm run sync-ui` → `npx tauri android build --apk --target aarch64` (ยอมให้ล้มที่ขั้น symlink) →
คัดลอก `.so` ไป `jniLibs/arm64-v8a/` → `gradlew :app:assembleArm64Release -x rustBuildArm64Release` → `zipalign -p 4` → `apksigner sign`
แล้วพิมพ์ SHA-256 ของ `packages/ui/app.js`, เวลา build และที่อยู่ APK ตอนจบ (APK ลง `apps/tauri/out/`)

การเซ็น: ค่าถูกอ่านจากตัวแปรแวดล้อมเท่านั้น (ไม่เขียนลงไฟล์/ไม่พิมพ์): `MIMI_ANDROID_KEYSTORE`, `MIMI_ANDROID_KEYSTORE_PASSWORD`,
`MIMI_ANDROID_KEY_ALIAS`, `MIMI_ANDROID_KEY_PASSWORD` (ไม่ระบุรหัส key จะใช้รหัส keystore) · **ถ้าตั้ง `MIMI_ANDROID_KEYSTORE` ต้องตั้ง `MIMI_ANDROID_KEY_ALIAS` ด้วย** สคริปต์ไม่เดา alias ของ keystore จริง (keystore ทดลองมีคีย์เดียวจึงอ่าน alias ได้เอง) · ไม่ระบุ `MIMI_ANDROID_KEYSTORE`
สคริปต์จะเซ็นด้วย keystore ทดลอง (debug) และเตือนว่า **ไม่ใช่ build ปล่อยจริง** · ใช้ `-UnsignedOnly` ถ้าต้องการแค่ APK ที่ align แล้ว (ไฟล์ชั่วคราวระหว่าง align/sign อยู่ใน `apps/tauri/out/` และถูกลบเสมอ)
· ถ้า C: เหลือน้อยให้ตั้ง `GRADLE_USER_HOME` ไปไดรฟ์อื่น

ขั้นตอนเดิมด้วยมือ (สำรองไว้ถ้าสคริปต์ใช้ไม่ได้):

1. `npm run sync-ui` (เติม vendor/ และไอคอนที่ UI ต้องใช้ ซึ่งไม่ได้เก็บใน git)
2. `npx tauri android build --apk --target aarch64` (บน Windows จะล้มที่ขั้น symlink หลังคอมไพล์ Rust ได้ `.so` แล้ว)
3. คัดลอก `src-tauri/target/aarch64-linux-android/release/libmimi_tauri_lib.so` ไปที่ `src-tauri/gen/android/app/src/main/jniLibs/arm64-v8a/`
4. `cd src-tauri/gen/android && ./gradlew :app:assembleArm64Release -x rustBuildArm64Release` ได้ `app-arm64-release-unsigned.apk`
5. `zipalign -p 4` แล้ว `apksigner sign` (ด้วย keystore ที่เก็บนอก repo — อย่า commit keystore)

ไฟล์ UI ถูกฝังในไลบรารี `.so` ตอนคอมไพล์ ดังนั้น **แก้ `packages/ui` แล้วต้อง build ใหม่** ถึงจะอยู่ในแอป (เว็บ/PWA ได้การแก้ทันทีที่ deploy core)

เลขเวอร์ชันของแอปอยู่ที่ `gen/android/app/tauri.properties` (`versionName`, `versionCode`)

## สถานะและข้อจำกัดที่รู้ (อัปเดต 2026-12-13)

รายละเอียดการวัดและประวัติทั้งหมดอยู่ใน [`tauri-spike.md`](tauri-spike.md), [`android-an1-2026-12-10.md`](android-an1-2026-12-10.md) และ [`android-baseline-2026-12-10.md`](android-baseline-2026-12-10.md)

- เวอร์ชันปัจจุบัน **0.1.0** (versionCode 1000) ชื่อแอป `Mimi Tauri Spike` package `app.mimi.tauri` **ก่อนขึ้น Play Store ต้องตัดสินใจชื่อ/package id เพราะเปลี่ยนไม่ได้หลังเผยแพร่** (AN5 รอเจ้าของ)
- เซ็นด้วย keystore ทดลองเท่านั้น (`CN=Mimi Tauri Spike Debug`) ยังไม่มีกุญแจ release
- release build เปิด cleartext HTTP ไว้ (เพื่อ core บน LAN) ต้องจำกัดก่อนแจกจริง (AN4 รอเจ้าของ)
- แจ้งเตือนเบื้องหลังทำด้วย foreground service ที่ต่อ WebSocket **ไม่ใช่ FCM** — ไม่รอดการรีบูตหรือเมื่อระบบฆ่าแอป และยังไม่มี widget; ไม่มีตัวอัปเดตในแอป (ติดตั้ง APK ใหม่ทับเองด้วยกุญแจเดิม)
- **AN3 (แตะแจ้งเตือน → แชต):** วัดซ้ำ 2026-12-13 บน APK ล่าสุด/UI hash `D23CF4…D0B7AA` ทั้ง 3 สถานะ (ปิดสนิท, เบื้องหลัง, หน้าจอเปิด) เปิดแชตของแจ้งเตือนถูกต้องและ **ไม่มี chat-open ของแชตเดิมตามมาทับ** (บั๊กเดิมไม่ reproduce) — การแตะทำด้วย `adb input tap` ยังไม่ได้ลองด้วยนิ้วจริง · APK ที่ติดตั้งฝัง UI ตอน build จึงต้อง build ใหม่หลัง UI แก้
- **หน้าเว็บไม่ได้หยุดทันทีที่ `onPause`:** หลังแอปไปเบื้องหลัง JS ยังทำงานต่ออีกระยะ (~1 นาทีจากที่วัด) ก่อนระบบพัก process — อย่าถือว่า outbox/retry หยุดทันทีที่ล็อกจอ
- การรับข้อมูลของ NotifyService (AN1): `hello` ส่ง `client.api=3` + `notifyOnly=true` รับเฉพาะ `notification`/`pong`/close · วัดจริง 2026-12-13: `welcome` **187 B บนสาย (298 B หลังถอด)** idle **~1.9 KB/ชั่วโมง** ระหว่างสตรีม 600 token **0 B ของข้อมูลแอป** (เทียบ ~82.9 KB/turn ก่อนแก้ และไม่ reconnect กลางสตรีมบน slow-link 6/3 KB/s) · รายละเอียดและข้อจำกัดใน [`android-an-notifyonly-2026-12-13.md`](android-an-notifyonly-2026-12-13.md)
- **ไม่มี CI Android:** `release.yml` ไม่มี job Android แล้ว build ด้วยมือตามขั้นตอนด้านบน
- Baseline บนเครื่องจริง (Samsung Note10+, Android 12): RAM รวม WebView renderer, frame time/FPS, เวลาเปิดแอป ดู [`android-baseline-2026-12-10.md`](android-baseline-2026-12-10.md) — ฉาก 2D/3D ยังไม่ได้วัด

## แอป Kotlin เดิม (เลิกใช้)

ถอดออกจาก `main` แล้ว เก็บไว้ที่ git tag **`kotlin-android-final`** (commit `8a0f917`, ก่อนถอด) เปิดดูหรือกู้คืนได้:

```bash
git show kotlin-android-final:android/README.md           # อ่านไฟล์เดียว
git checkout kotlin-android-final -- android              # กู้ทั้งโฟลเดอร์กลับมาในเครื่อง
```

สิ่งที่แอป Kotlin เคยมีและแอป Tauri ตอนนี้ยังไม่มี (ถ้าต้องการค่อยพอร์ต): push ผ่าน FCM, widget หน้าจอหลัก, ตัวเช็กอัปเดตจาก GitHub release
เอกสารเก่าที่พูดถึง `android/` (เช่น `docs/native/`, `docs/native-phases-prompts.md`, `HANDOFF.md`) เก็บไว้เป็นประวัติ ไม่ได้แก้ตามนี้
