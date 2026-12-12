# Baseline 2026-12-10 — แชต 2D / ย่อ / ถูกบัง / tray / Workspace บน Mimi 0.10.3

วัดจริงเมื่อ **2026-12-10 03:38–04:45** บนเครื่องเจ้าของ ด้วย `scripts/measure-resources.ps1`
(ทุกตัวเลขคัดลอกมาจาก CSV ที่บันทึกไว้ในโฟลเดอร์นี้ ไม่ได้เดา)

> ไฟล์ `docs/perf-baseline-2026-12-09.md` เป็นของ **Mimi 0.8.5** (build 2026-11-17) ซึ่งเป็นรุ่นเก่า
> ตัวเลขชุดนี้แทนที่เฉพาะส่วน Mimi.exe ของแอปรุ่นปัจจุบัน

## แอปที่วัด

| | |
|---|---|
| แอป | `C:\Users\noobc\AppData\Local\Programs\Mimi\Mimi.exe` |
| เวอร์ชัน | **0.10.3** (`ProductVersion` 0.10.3, `FileVersion` 0.10.3.0) |
| เครื่อง | AMD Ryzen 5 4500 (6C/12T), RAM 15.9 GB, NVIDIA GTX 1050 Ti 4 GB, จอ 2560×1440 |
| OS | Windows 10.0.26300 (Windows 11), Node v24.18.0 |

**Mimi 0.8.5 ที่ autostart เปิดค้างอยู่ (pid 13908, `dist\win-native\Mimi\Mimi.exe --background`)**
ถูกปิดชั่วคราว **โดยได้รับอนุญาตจากเจ้าของ** เพื่อไม่ให้วัดปนกัน แล้วเปิดคืนเป็น `--background`
หลังวัดเสร็จ (pid ใหม่) · **ไม่ได้แตะ registry autostart** · Mimi เปิดได้ทีละตัวต่อผู้ใช้ จึงต้องปิดก่อน
· รอบ tray วัด 0.10.3 ด้วย `MIMI_WINDOWS_HOME` แยกชั่วคราว (ไม่ได้แตะข้อมูลเจ้าของ)

## วิธีวัด (ทำซ้ำได้)

ทุกครั้งใช้หน้าต่าง 60 วิ, sample ทุก 2 วิ, CSV ละเอียดอยู่ในไฟล์ที่ระบุ

```powershell
# 1) tray (ไม่มีหน้าต่าง): 0.10.3 แยก home ชั่วคราว
$env:MIMI_WINDOWS_HOME = "$env:TEMP\mimi-verify-tray-0103"
Start-Process "$env:LOCALAPPDATA\Programs\Mimi\Mimi.exe" -ArgumentList '--background'
powershell -ExecutionPolicy Bypass -File scripts\measure-resources.ps1 -Seconds 60 -IntervalSeconds 2 `
  -Label tray-0.10.3 -OutFile docs\perf-baseline-2026-12-10-tray.csv

# 2) แชต 2D idle: เปิดแอปแล้วคลิกแชตแรกด้วย UI Automation
powershell -ExecutionPolicy Bypass -File scripts\measure-resources.ps1 -Seconds 60 -IntervalSeconds 2 `
  -Label chat-idle-0.10.3 -OutFile docs\perf-baseline-2026-12-10-chat-idle.csv

# 3) ย่อหน้าต่าง (ShowWindow SW_MINIMIZE) แล้ววัด
# 4) ถูกหน้าต่างอื่นบัง (Notepad ขยายเต็มจอทับ) แล้ววัด
# 5) เปิด Workspace (ปุ่ม nav-workspace) แล้ววัด
```

## ผล (Mimi.exe ของ 0.10.3 เท่านั้น)

| สถานการณ์ | CSV | Private MB เฉลี่ย (min–max) | Working set MB | CPU% เฉลี่ย / max | GPU 3D% เฉลี่ย / max | GPU dedicated MB | WebView2 ของ Mimi |
|---|---|---|---|---|---|---|---|
| tray ไม่มีหน้าต่าง | `perf-baseline-2026-12-10-tray.csv` | **104.0** (102.3–105.2) | 161.5 | 5.6 / 15.5 | 0 / 0 | 25.6 | **ไม่มี** |
| แชต 2D idle | `perf-baseline-2026-12-10-chat-idle.csv` | **189.5** (189.3–189.6) | 251.7 | 16.7 / 23.2 | **1.44 / 2** | 134.6 | **ไม่มี** |
| ย่อหน้าต่าง | `perf-baseline-2026-12-10-chat-minimized.csv` | **187.9** (187.5–188.3) | 249.8 | 5.6 / 12.5 | 0 / 0 | 134.6 | ไม่มี |
| ถูกหน้าต่างอื่นบัง | `perf-baseline-2026-12-10-chat-covered.csv` | **189.7** (189.0–190.0) | 251.8 | 15.7 / 23.6 | **2.10 / 5** | 134.6 | ไม่มี |
| เปิด Workspace | `perf-baseline-2026-12-10-workspace.csv` | **198.2** (197.7–202.2) | 267.8 | 5.2 / 8.6 | 0 / 0 | 145.2 | **มี ~139.5 MB** |

หมายเหตุ: มี `node.exe` ของ pc-agent อีก ~84.7 MB ใน tree ของ Mimi ทุกสถานการณ์ (แอปเริ่มเองตาม config)
— ไม่นับรวมในตัวเลข Mimi.exe ข้างบน · CSV ของรอบ tray มี Mimi 0.8.5 (pid 13908) ปนอยู่ด้วยเพราะยัง
เปิดค้างตอนเริ่มวัด; ตารางนี้ใช้เฉพาะแถว pid 22168 ของ 0.10.3 (กรองจาก `Pid` ใน CSV)

### WebView2 ตอนเปิด Workspace (ของ Mimi จริง)

| role | Private MB เฉลี่ย |
|---|---|
| browser | 31.6 |
| gpu-process | 62.2 (+14.4 MB dedicated) |
| renderer | 24.1 |
| utility (2 ตัว) | 11.1 + 7.3 |
| crashpad-handler | 3.2 |
| **รวม** | **~139.5** |

## ข้อสรุป S5: WebView2 ~330 MB ที่ค้างอยู่เป็นของใคร

**บน 0.10.3: ไม่ใช่ของ Mimi ตอนไม่มีหน้าต่าง/หน้าแชต** — ทั้งรอบ tray และแชต 2D
`msedgewebview2` ทุกโปรเซสที่เห็นถูกจัดเป็น `Tree=other` และ parent chain ชี้ไปที่
`SearchHost.exe` (Windows Search) · ข้อสังเกต 0.8.5 เดิมจึงตัดออกได้

**แต่** พอเปิด Workspace Mimi สร้าง WebView2 ของตัวเองขึ้นมาทันที (~139.5 MB private,
+14 MB GPU dedicated) เพราะ terminal ใน `Workspace.cs:204` เรียก `StartTerminal()`
(`:1158-1162`) ตั้งแต่เปิดหน้าต่าง Workspace ไม่รอให้เปิดแท็บ terminal → นี่คือส่วนที่ยังควรแก้
(สร้างเมื่อเปิดแท็บ, `MemoryUsageTargetLevel = Low` เมื่อไม่โฟกัส)

## สิ่งที่ยืนยันได้จากตัวเลขนี้

- แชต 2D idle: CPU **16.7% ของหนึ่ง core** และ GPU 3D ไม่เคยเป็น 0 (สูงสุด 2%) ทั้งที่ไม่มีอะไรเปลี่ยน
- ถูกหน้าต่างอื่นบัง: CPU 15.7% / GPU 3D 2.10% **ใกล้เคียงตอนมองเห็น** → แอนิเมชันยังวาดเต็มที่เมื่อถูกบัง (สาเหตุ S3)
- ย่อหน้าต่าง: CPU/GPU ลดลงจริง (5.6% / 0) → WinUI หยุดวาดตอนย่อ แต่ไม่ได้หยุดตอนถูกบัง
- Workspace: WebView2 ~140 MB ถูกสร้างทันทีที่เปิดหน้าต่าง

## ยังไม่ได้วัด (งานมือของเจ้าของ)

- **ระหว่าง stream คำตอบยาว**: ต้องเปิดแชตแล้วให้ agent ตอบยาวจริง (ใช้ token ของโมเดลจริง) หรือตั้ง core ทดสอบ + mock model ที่ขับแอปผ่าน UI ไม่ได้จากฝั่งนี้ · ขั้นตอน: เริ่ม `measure-resources.ps1 -Seconds 120 -Label stream` แล้วส่งคำถามยาวในแชตระหว่างนั้น
- **โหมด 3D / VRM**: ต้องมีโมเดลตัวละครจริง
- **Y่อ/ถูกบังตอน 3D**: ใช้ชุดคำสั่งเดียวกับข้างบนหลังตั้งโหมด 3D
- **รั่ว 30 นาที / 5 แชต / เปลี่ยนชุด 10 ครั้ง**: ใช้ `-Seconds 1800` ระหว่างใช้งาน
- **ยืนยันโหมด 2D ด้วยมือ**: รอบนี้ไม่มี WebView2 ของ Mimi บนหน้าแชต จึงสอดคล้องกับ 2D (หรือไม่มีตัวละคร) แต่ยังไม่ได้กดยืนยันด้วยตา
