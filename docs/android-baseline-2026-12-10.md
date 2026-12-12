# Baseline แอป Android บนเครื่องจริง — 2026-12-10 (แก้ตามรีวิว 2026-12-13)

สถานะ: **วัดบนเครื่องจริงแล้ว** (AN0) · ทำตาม [`plan-2026-12-10-android.md`](plan-2026-12-10-android.md) §2 AN0
· แก้ไขตาม [`review-an6-an0-2026-12-10.md`](review-an6-an0-2026-12-10.md) เมื่อ 2026-12-13: นับ RAM ของ process renderer ของ WebView ทุกแถว,
ใช้ `dumpsys SurfaceFlinger --latency` แทนการแปลง gfxinfo เป็น fps, แยก cold start กับ "เวลาจนข้อความในแชตขึ้น", ใส่ APK + เวลา build ทุกแถว,
วัดเบื้องหลัง 5 นาทีใหม่บน APK สุดท้าย และแก้สาเหตุของปุ่มเชื่อมต่อ

## APK ที่อ้างถึงในเอกสารนี้

| ชื่อย่อ | ไฟล์ APK | เวลา build | SHA-256 | UI ที่ฝัง (`packages/ui/app.js`) |
|---|---|---|---|---|
| **APK A** (สุดท้าย รอบนี้) | `mimi-tauri-0.1.0-arm64-20261212-234143.apk` | 2026-12-12 23:41:46 | `653540506D0A0E1AF6BB132FC588673D2409BA3D50B221F1659A958A5B9E4728` | `D23CF4273130C45F5A627D17BCB96C3075F1C1B020E4DDAEE558A49132D0B7AA` |
| **APK B** (2026-12-10) | `mimi-tauri-0.1.0-arm64-20261210-015715.apk` (ติดตั้ง 01:57:58) | 2026-12-10 01:57:15 (build ซ้ำ 02:34:40 ตรงไบต์) | `E5B0E61CE1EBFDD42419A187B6F1787CDD4EC3D58EC259B1037507BB5EB7B08A` | `8610B70E13965139A11B72D1CCF961D1BBB7DF607A89A765BFA2AD14EFA13025` |

APK A เซ็นด้วย keystore ทดลอง (`CN=Mimi Tauri Spike Debug`) **ไม่ใช่กุญแจปล่อย** ·
APK B เป็นตัวที่รีวิว AN6/AN0 วัด (รีวิว AN1/AN3 ใช้ `mimi-tauri-0.1.0-arm64-20261210-092054.apk` · ไฟล์ `…-013658.apk` ที่เปิด devtools ชั่วคราวเป็นตัวก่อนหน้า ใช้เฉพาะแถว slow-link ที่ระบุ)

## เครื่องที่วัด (จาก `adb getprop` ไม่ได้เดา)

| | |
|---|---|
| รุ่น | Samsung Galaxy Note10+ (**SM-N975F**) |
| Android | **12** (SDK 31) |
| ABI | arm64-v8a |
| WebView | Chromium/WebView **158.0.8127.92** |
| APK | `app.mimi.tauri` versionName **0.1.0** versionCode **1000**, minSdk 24, targetSdk 37, compileSdk 37 |

## วิธีวัด

- **core ทดสอบแยก ไม่ใช้ข้อมูลหรือคีย์ของเจ้าของ:** รัน core จริงจาก source บน workspace ชั่วคราว (temp dir, DB ในหน่วยความจำ) พร้อม agent ทดสอบ 3 ตัว (`mimi`, `tim`, `scout`) และ mock model ที่สตรีม 600 token ทุก 40 ms (~24 วินาที) token เป็นค่าทดสอบ · สคริปต์ `apps/tauri/scripts/baseline-core.mjs` และ `apps/tauri/scripts/send-message.mjs` **ย้ายจาก `out/` มา `scripts/` รอบนี้** เพื่อวัดซ้ำได้ (ใน `out/` git ไม่เก็บ)
- **การเชื่อมต่อ:** รอบ 2026-12-13 ต่อผ่าน LAN จริง `192.168.0.119:8787` (มือถือ `192.168.0.210`) · รอบ 2026-12-10 ใช้ `adb reverse tcp:8787 tcp:8787` ผ่าน USB เพราะยังไม่ได้เปิดพอร์ตใน firewall
- **ติดตั้ง:** `adb install -r` (key ทดลองเดิม) · เปิดแชต `mimi`
- **RAM:** process หลัก `dumpsys meminfo app.mimi.tauri` + **process renderer ของ WebView** หา pid จาก `dumpsys activity services app.mimi.tauri` → `isolatedProc=ProcessRecord{… <pid>:com.google.android.webview:sandboxed_process0…}` แล้ว `dumpsys meminfo <pid>` · TOTAL PSS / TOTAL RSS
- **FPS:** `dumpsys SurfaceFlinger --latency '<layer>'` ของ layer `app.mimi.tauri/app.mimi.tauri.MainActivity$_<id>#0` (ช่วงห่างระหว่าง timestamp ที่ frame ขึ้นจอจริง → fps) · `dumpsys gfxinfo` เก็บไว้เป็น **เวลา frame time เท่านั้น ไม่ใช่ fps**: percentile ของ gfxinfo คือระยะเวลาทำ 1 frame การเอาไปกลับเป็น fps (เช่น 42 ms → 24 fps) ไม่ถูกต้อง
- **เวลาเปิดแอป:** cold = `adb shell am force-stop app.mimi.tauri` ก่อนทุกครั้ง แล้ว `am start -W` (`LaunchState: COLD`) · `TotalTime` = จน Activity วาด frame แรก **ไม่ใช่จนเห็นข้อความในแชต** · "จนข้อความในแชตขึ้น" วัดแยกบน debug build (ตัวเดียวที่เปิด devtools) ด้วย Chrome DevTools Protocol: หลัง `am start` ให้ poll DOM จน `document.body.innerText` มี token สุดท้ายของคำตอบ (`token-599`) แล้วจับเวลาจากคำสั่ง `am start` (กำกับด้วย `performance.now()` ของหน้า) · APK A (release) เปิด devtools ไม่ได้ จึงวัดส่วนนี้บน release ไม่ได้
- **หมายเหตุ FPS รอบนี้:** `dumpsys SurfaceFlinger --latency` บนเครื่องนี้คืนแค่บรรทัด refresh period (16,666,666 ns) ไม่มี frame rows ทั้ง layer ของแอปและของ launcher → **ไม่ได้ตัวเลข FPS ใหม่รอบนี้** ตัวเลข SurfaceFlinger ที่เหลือในเอกสารเป็นของรีวิว 2026-12-10 บน APK B ตามที่ระบุ

## ผลที่วัดได้

### 1. เวลาเปิดแอป

| วัด | APK | ผล |
|---|---|---|
| `am start -W` แบบ cold ×3 (2026-12-13) | `mimi-tauri-0.1.0-arm64-20261212-234143.apk` · build 2026-12-12 23:41:46 | COLD `TotalTime` **260 / 264 / 279 ms** (`WaitTime` 262 / 266 / 281) |
| `am start -W` แบบ cold ×3 (2026-12-10, หน้า connect) | `mimi-tauri-0.1.0-arm64-20261210-015715.apk` · build 2026-12-10 01:57:15 | COLD **217 / 231 / 276 ms** (ทำซ้ำได้; เป็น frame แรก ไม่ใช่แชต) |
| จนข้อความในแชตขึ้นใน DOM ×3 (debug build, CDP) | โค้ดชุดเดียวกับ `mimi-tauri-0.1.0-arm64-20261212-234143.apk` · build 2026-12-12 23:41:46 (debug variant) | จาก `am start`: **1,887 / 2,179 / 2,147 ms** · หน้า `performance.now()` ตอนเจอข้อความ **754 / 715 / 962 ms** |
| first paint (เดิม) | `mimi-tauri-0.1.0-arm64-20261210-015715.apk` · build 2026-12-10 01:57:15 | 352–388 ms (paint ของหน้า ไม่ใช่แชต) |
| ช้า ~5 KiB/s: sign-in → รายการแชตครบ | `mimi-tauri-0.1.0-arm64-20261210-013658.apk` · build 2026-12-10 01:36:58 (devtools) | ~41 วินาที (ไม่วัดซ้ำรอบนี้) |

### 2. RAM (process หลัก + renderer ของ WebView)

| สถานะ | APK | หลัก PSS | Renderer PSS | รวม PSS | RSS หลัก / renderer |
|---|---|---|---|---|---|
| เปิดแชต idle | `mimi-tauri-0.1.0-arm64-20261212-234143.apk` · build 2026-12-12 23:41:46 | **202,773 KB** | **113,981 KB** | **316,754 KB (≈309 MB)** | 381,374 / 244,288 KB |
| ระหว่างสตรีมคำตอบ (สูงสุด 13 จุด ทุก 2 วิ) | `mimi-tauri-0.1.0-arm64-20261212-234143.apk` · build 2026-12-12 23:41:46 | **293,147 KB** | **114,470 KB** | **407,617 KB (≈398 MB)** | ไม่ได้เก็บ RSS ต่อจุด |
| อยู่เบื้องหลัง 5 นาที (HOME 00:03:47 → 00:08:47) | `mimi-tauri-0.1.0-arm64-20261212-234143.apk` · build 2026-12-12 23:41:46 | **107,451 KB** | **89,250 KB** | **196,701 KB (≈192 MB)** | 295,180 / 229,984 KB |
| เปิดแชตใหม่ ประวัติสั้น | `mimi-tauri-0.1.0-arm64-20261210-015715.apk` · build 2026-12-10 01:57:15 | 194,554 KB | 90,351 KB | 284,905 KB | — |
| ระหว่างสตรีม | `mimi-tauri-0.1.0-arm64-20261210-015715.apk` · build 2026-12-10 01:57:15 | 344,163–349,719 KB | 105,815–111,683 KB | ~450–460 MB | — |
| อยู่เบื้องหลัง 5 นาที | `mimi-tauri-0.1.0-arm64-20261210-015715.apk` · build 2026-12-10 01:57:15 | 116,878 KB | 87,149 KB | 204,027 KB | — |

- ตัวเลขเดิมของเอกสารนี้ (343,850 / 400,902 / 109,419 KB) เป็น **process หลักอย่างเดียว** ไม่รวม renderer 88–112 MB จึงต่ำกว่าความจริง
- ไฟล์หลักฐานเดิม `apps/tauri/out/meminfo-background-5min.txt` (105,474 KB / RSS 299,028 KB) เป็น process หลักอย่างเดียวและมาจาก APK รอบ devtools (บันทึก 01:55 ก่อนติดตั้ง APK B 01:57:58) → **ไม่ใช้แทนตัวเลข APK B/A** ตัวเลข 5 นาทีที่ใช้คือที่วัดซ้ำด้านบน
- PSS ขึ้นกับประวัติแชตที่วาดอยู่ ไม่ใช่ค่าคงที่ (แชตใน APK A มีคำตอบ 600 token)

### 3. FPS / frame time

| วัด | APK | วิธี | ผล |
|---|---|---|---|
| ระหว่างสตรีม | `mimi-tauri-0.1.0-arm64-20261210-015715.apk` · build 2026-12-10 01:57:15 | SurfaceFlinger --latency | 127 frame ใน 4.65 วิ = **~27 fps** · ช่วงห่าง p50 **33.4 ms** / p90 **50.1 ms** |
| ตอนเลื่อน (หน้า Overseer) | `mimi-tauri-0.1.0-arm64-20261210-015715.apk` · build 2026-12-10 01:57:15 | SurfaceFlinger --latency | ช่วงห่าง p50 **16.7 ms** = **~60 fps** |
| ระหว่างสตรีม | `mimi-tauri-0.1.0-arm64-20261210-015715.apk` · build 2026-12-10 01:57:15 | gfxinfo (frame time) | p50 **69 ms** (รีวิววัดซ้ำได้ 65 ms), p90 89, p95 101, p99 150 ms, janky 100% → **เวลา frame ไม่ใช่ fps** |
| ตอนเลื่อน | `mimi-tauri-0.1.0-arm64-20261210-015715.apk` · build 2026-12-10 01:57:15 | gfxinfo (frame time) | p50 **42 ms**, p90/p95 57, p99 65 ms, janky 100% |
| FPS รอบนี้ | `mimi-tauri-0.1.0-arm64-20261212-234143.apk` · build 2026-12-12 23:41:46 | SurfaceFlinger --latency | **วัดไม่ได้** — ทุก layer (แอปและ launcher) คืนแค่ refresh period ไม่มี frame rows |

### 4. ฉาก 2D/3D

**ยังไม่ได้วัด** — core ทดสอบไม่มี avatar/VRM หรือฉากที่เปิดอยู่ (ตรงตามเงื่อนไข "(ถ้าเปิด)" ในแผน)

## สิ่งที่เห็นนอกจากตัวเลข

1. **หน้าเว็บยังทำงานต่อหลังแอปไปเบื้องหลัง:** หลัง `onPause`/HOME หน้าเว็บยังยิง `/health` และประมวลผลต่ออีกระยะ (~1 นาทีจากที่วัดในรีวิว AN1/AN3) ก่อนระบบพัก process ไม่ใช่หยุดทันที ตัวเลขเบื้องหลังด้านบนจึงวัดหลัง HOME ครบ 5 นาที
2. **welcome/ประวัติก้อนใหญ่บนลิงก์ช้า (เดิม):** ที่ ~5 KiB/s แอปดึงข้อมูลต่อเนื่อง ~500 KB ใน ~100 วิ แล้วการเชื่อมต่อถูกตัด (ดู APK B) · `scripts/slow-link.mjs` ปัจจุบันมี error handler ของ socket แล้ว รีวิวรอบก่อนยังทำซ้ำอาการ ECONNRESET ไม่ได้
3. **ปุ่ม "เชื่อมต่อ" ของหน้า connect:** สาเหตุจริงคือ `<input type="url" … required>` ไม่ยอมรับ `192.168.x.x:8787` ที่ไม่มี scheme (เบราว์เซอร์ขึ้น "โปรดป้อน URL") ไม่ใช่ปุ่มไม่ตอบสนองต่อ `adb input tap` · พิมพ์ `http://192.168.0.119:8787` แล้วไปหน้า sign-in ได้ทันที · แก้รอบนี้เป็น `type="text" inputmode="url"` (`apps/tauri/src-tauri/src/connect.html:26`) ให้ตรงกับ `normalize_core` ที่รับที่อยู่ไม่มี scheme
4. หลังเปิดแอปใหม่ แอปกลับเข้าแชตล่าสุดที่เปิดไว้ ไม่ใช่แค่รายการแชต (ใช้ในข้อ 1 เพื่อวัด "จนข้อความขึ้น")

## ยังไม่ได้ลองด้วยมือ (ตามจริง)

- แตะ/พิมพ์ด้วยนิ้วจริงบนหน้า connect บน APK A (รอบนี้ทดสอบด้วยโค้ด/CDP ไม่ได้แตะจอจริง)
- FPS ใหม่บน APK A (SurfaceFlinger ไม่คืนข้อมูลรอบนี้) และฉาก 2D/3D
- slow-link ซ้ำบน APK A (ทำบน APK รอบ devtools เมื่อ 2026-12-10)
- แบตเตอรี่/ความร้อนระหว่างสตรีมยาว
- เวลา "จนเห็นข้อความในแชต" บน APK A (release เปิด devtools ไม่ได้; วัดบน debug variant)
