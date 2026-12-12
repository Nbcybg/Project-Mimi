# Baseline แอป Android บนเครื่องจริง — 2026-12-10

สถานะ: **วัดบนเครื่องจริงแล้ว** (AN0) · ทำตาม [`plan-2026-12-10-android.md`](plan-2026-12-10-android.md) §2 AN0
· APK ที่วัดสร้างจาก `main` ปัจจุบันด้วย [`apps/tauri/scripts/build-android.ps1`](../apps/tauri/scripts/build-android.ps1)

## เครื่องที่วัด (จาก `adb getprop` ไม่ได้เดา)

| | |
|---|---|
| รุ่น | Samsung Galaxy Note10+ (**SM-N975F**) |
| Android | **12** (SDK 31) |
| ABI | arm64-v8a |
| WebView | Chromium/WebView **158.0.8127.92** (จาก logcat) |
| APK | `app.mimi.tauri` versionName **0.1.0** versionCode **1000**, minSdk 24, targetSdk 37, compileSdk 37 |
| ลายเซ็น | keystore ทดลอง (`CN=Mimi Tauri Spike Debug`) — **ไม่ใช่กุญแจปล่อย** |
| UI ที่ฝังใน APK | `packages/ui/app.js` SHA-256 `8610B70E13965139A11B72D1CCF961D1BBB7DF607A89A765BFA2AD14EFA13025` (ไม่เปลี่ยนระหว่าง build) |

## วิธีวัด

- **core ทดสอบแยก ไม่ใช้ข้อมูลหรือคีย์ของเจ้าของ:** รัน core จริงจาก source (`startServer`) บน workspace ชั่วคราว (temp dir, DB ในหน่วยความจำ) พร้อม agent ทดสอบ 3 ตัว (`mimi`, `tim`, `scout`) และ mock model ที่สตรีมข้อความ 600 token ทุก 40 ms (คำตอบยาว ~24 วินาที) · token เป็นค่าทดสอบเท่านั้น · สคริปต์ที่ใช้คือ `apps/tauri/out/baseline-core.mjs` (อยู่ใน `out/` ที่ git ไม่เก็บ)
- **การเชื่อมต่อ:** `adb reverse tcp:8787 tcp:8787` ผ่าน USB แทนการให้มือถือต่อผ่าน IP ใน LAN เพราะยังไม่ได้เปิดพอร์ตใน Windows Firewall · ผลต่อแอปเท่ากับต่อ core ที่ `127.0.0.1:8787`
- **ติดตั้ง:** `adb install -r` (APK เซ็นด้วย debug key เดิม) · เปิดแชต `mimi` แล้ววัด
- **RAM:** `adb shell dumpsys meminfo app.mimi.tauri` (TOTAL PSS / TOTAL RSS)
- **FPS:** `dumpsys gfxinfo app.mimi.tauri reset` → ทำ gesture → อ่านสรุป (janky %, percentile ของ frame time)
- **เวลาเปิดแอป:** `adb shell am start -W` (TotalTime) + `performance.getEntriesByType('paint'/'navigation')` ในหน้า
- **หมายเหตุ build:** การวัดที่ต้องบังคับ UI ด้วย devtools ใช้ APK ที่เปิด `WebView.setWebContentsDebuggingEnabled(true)` ชั่วคราว 1 บรรทัดใน `MainActivity.kt` แล้วถอดออกและ build ใหม่ · ตัวเลข RAM/FPS/เวลาเปิดหลักที่รายงานด้านล่างวัดซ้ำบน APK สุดท้ายที่ไม่มีบรรทัดนั้นแล้ว ได้ผลใกล้เดิม

## ผลที่วัดได้

### 1. เวลาเปิดแอปจนเห็นแชต

| ครั้ง | `am start -W` TotalTime |
|---|---|
| ครั้งแรกทันทีหลังติดตั้ง | 692 ms |
| หลังจากนั้น (5 ครั้ง) | 319 / 256 / 241 / 249 / **240** ms |

- ในหน้า: DOMContentLoaded 326–343 ms, first paint **352–388 ms** · ตอนที่อ่านค่า (~400 ms) รายการแชต 4 รายการถูกวาดแล้ว
- **บนลิงก์ช้า 5 KiB/s (down) / 3 KiB/s (up), latency 300 ms:** หน้า sign-in พร้อมภายใน **~3 วินาที** แต่รายการแชตครบหลัง sign-in **~41 วินาที** (เทียบ ~0.4 วินาทีบนลิงก์ปกติ)

### 2. RAM

| สถานะ | TOTAL PSS | TOTAL RSS |
|---|---|---|
| เปิดแชต idle (APK สุดท้าย, 5 วินาทีหลังเปิดใหม่) | **343,850 KB (≈336 MB)** | 520,662 KB |
| เปิดแชตครั้งแรกก่อนมีประวัติยาว (ตัวอย่างเทียบ) | 223,960 KB (≈219 MB) | 403,146 KB |
| ระหว่างสตรีมคำตอบ (ค่าสูงสุดที่เห็น) | **400,902 KB (≈392 MB)** | 593,262 KB |
| อยู่เบื้องหลัง 5 นาที | **109,419 KB (≈107 MB)** | 301,720 KB |

- PSS ตอน idle ขึ้นกับประวัติแชตที่วาดอยู่ (343 MB คือเปิดแชตที่มีคำตอบยาวอยู่แล้ว) ไม่ใช่ค่าคงที่
- ระหว่าง slow-link ~5 KB/s: PSS อยู่ราว 160–240 MB และแกว่งตามการต่อใหม่ (ดู §4)

### 3. FPS (`dumpsys gfxinfo`)

| การกระทำ | frames | janky | p50 | p90 | p95 | p99 |
|---|---|---|---|---|---|---|
| เลื่อนแชต (6 สวายป์) — APK สุดท้าย | 57 | **100%** | **42 ms** | 57 ms | 57 ms | 65 ms |
| เลื่อนแชต — รอบ devtools | 31 | 100% | 44 ms | 65 ms | 69 ms | 85 ms |
| ระหว่างสตรีมคำตอบ — APK สุดท้าย | 718 | **100%** | **69 ms** | 89 ms | 101 ms | 150 ms |
| ระหว่างสตรีมคำตอบ — รอบ devtools | 859 | 99.5% | 61 ms | 77 ms | 81 ms | 117 ms |

อ่านแบบตรงไปตรงมา: frame time 42–150 ms คือ ~7–24 fps ตอนเลื่อนและตอนสตรีม บน Note10+ เครื่องนี้

### 4. ฉาก 2D/3D

**ยังไม่ได้วัด** — core ทดสอบไม่มี avatar/VRM หรือฉากที่เปิดอยู่ จึงไม่มีอะไรให้วัด (ตรงตามเงื่อนไข "(ถ้าเปิด)" ในแผน) ถ้าต้องการตัวเลข ต้องมี agent ที่ตั้งตัวละคร/ฉากได้ก่อน

## สิ่งที่เห็นนอกจากตัวเลข

1. **welcome/ประวัติก้อนใหญ่บนลิงก์ช้า:** ที่ 5 KiB/s หลัง sign-in แอปดึงข้อมูลต่อเนื่อง ~500 KB ใน ~100 วินาที แล้วการเชื่อมต่อถูกตัด (slow-link เห็น ECONNRESET) แล้วแอปต่อใหม่ — สนับสนุนข้อสงสัยของ AN1 ว่า client ปกติได้ welcome ก้อนใหญ่ทุกครั้งที่ต่อ
2. **`scripts/slow-link.mjs` ตายเมื่อเจอ ECONNRESET** (unhandled error → process exit 1) ควรจับ error ของ socket แล้วปิด connection เดียวนั้นแทนที่จะล้มทั้ง proxy (เป็นไฟล์ของ agent D จึงไม่ได้แก้เอง)
3. **ปุ่ม "เชื่อมต่อ" ของหน้า connect ไม่ตอบสนองต่อ `adb input tap`/คีย์บอร์ดแบบสังเคราะห์** (ช่องข้อความตอบสนองปกติ) ยังไม่ยืนยันว่าเกิดกับนิ้วจริงหรือไม่ · ผมใช้ `fetch('/set?core=…')` จาก devtools ผ่าน WebView แทน และหน้าเพจทำงานถูกต้อง (บันทึก core แล้วเปิด UI ได้)
4. หลังเปิดแอปใหม่ แอปกลับเข้าแชตล่าสุดที่เปิดไว้ ไม่ใช่แค่รายการแชต

## ยังไม่ได้ลองด้วยมือ (ตามจริง)

- แตะ/พิมพ์ด้วยนิ้วจริงบนหน้า connect และหน้าต่าง ๆ ของ UI (ข้อ 3 ข้างบน)
- ฉาก 2D/3D และ FPS ของฉาก
- การวัด slow-link ซ้ำบน APK สุดท้าย (ทำบน APK รอบ devtools ก่อน และยังไม่มีตัวเลข FPS บนลิงก์ช้า)
- แบตเตอรี่/ความร้อนระหว่างสตรีมยาว
