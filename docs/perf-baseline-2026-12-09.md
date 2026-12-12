# Baseline 2026-12-09/10 — ลิงก์ช้าและทรัพยากร (WP0)

> **หมายเหตุ 2026-12-10 — ไฟล์นี้เป็นรุ่นเก่า:** ตัวเลขของ `Mimi.exe` วัดจาก
> `dist\win-native\Mimi\Mimi.exe` เวอร์ชัน **0.8.5** (build 2026-11-17) ที่ autostart เปิดค้างอยู่
> ไม่ใช่ 0.10.3 หรือโค้ดปัจจุบัน ใช้เป็นประวัติเท่านั้น · baseline ใหม่ของแอปรุ่นปัจจุบัน
> อยู่ที่ `docs/perf-baseline-2026-12-10.md`

วัดจริงบนเครื่องเจ้าของ ไม่ได้เดาตัวเลข ทุกค่าในไฟล์นี้มาจาก
`scripts/slow-link.mjs`, `scripts/measure-resources.ps1` หรือเทสต์
`packages/core/src/test/slow-link.test.ts` ในรอบนี้ (เริ่มวัด 2026-12-09 22:45,
จบหลังเที่ยงคืนเล็กน้อยจึงมีวันที่ 2026-12-10 ใน CSV)

## เครื่องที่วัด

| | |
|---|---|
| CPU | AMD Ryzen 5 4500, 6 cores / 12 threads |
| RAM | 15.9 GB |
| GPU | NVIDIA GeForce GTX 1050 Ti, 4 GB (driver 32.0.15.8228) |
| จอ | 2560×1440 @ primary |
| OS | Windows 10.0.26300, Node v24.18.0 |
| แอปที่วัด | `dist\win-native\Mimi\Mimi.exe` (เริ่ม 2026-12-09 22:45:16), หน้าต่างชื่อ "Mimi" |

## เครื่องมือ (WP0)

- `scripts/slow-link.mjs` — TCP proxy ที่หน่วงและจำกัดความเร็ว ใช้ได้ทั้งในเทสต์และทดสอบมือ
  - `--listen` ค่าเริ่มต้น `0.0.0.0:8788` เพื่อให้มือถือในวง LAN เดียวกันต่อเข้ามาได้ (§7 ข้อ 5)
  - `--target 127.0.0.1:8787`, `--down 5kb`, `--up 3kb`, `--latency 300ms`, `--jitter`, `--loss`, `--drop-after`
  - พิมพ์ `LISTEN <host>:<port>` บน stdout เมื่อพร้อม และสถิติบน stderr ทุกวินาที (ยกเลิกด้วย `--quiet`)
- `scripts/measure-resources.ps1` — เก็บ working set / private bytes / CPU% /
  GPU 3D% / GPU dedicated memory ต่อโปรเซสทุก N วินาทีเป็น CSV
  - แยก `Tree = mimi|other` ด้วย parent chain: WebView2 ของ SearchHost หรือ node ของเชลล์ไม่ถูกนับเป็นของ Mimi
  - GPU อ่านผ่าน CIM (`Win32_PerfFormattedData_GPUPerformanceCounters_*`) จึงใช้ได้บน Windows ภาษาไทย
    โดยไม่ต้องพึ่งชื่อ counter ที่แปลภาษา
- เทสต์ `packages/core/src/test/slow-link.test.ts` — รัน server จริง + WebSocket client ผ่าน proxy
  - ปกติถูก skip (ไม่ทำให้ `npm test` ยาว/ล้ม) เปิดด้วย `MIMI_SLOW_TEST=1`
  - ตัวอย่างเต็ม: `MIMI_SLOW_TEST=1 MIMI_SLOW_SECONDS=300 node --test --test-timeout=600000 packages/core/src/test/slow-link.test.ts`

## ผลลิงก์ช้า (down 5 KB/s, up 5 KB/s, latency 300 ms)

รัน: `MIMI_SLOW_TEST=1 MIMI_SLOW_SECONDS=90 node --test --test-timeout=360000 packages/core/src/test/slow-link.test.ts`

| การทดสอบ | ผล | ตัวเลขจริง |
|---|---|---|
| proxy เอง: ส่ง 16 KB ไป-กลับที่ 8 KB/s | ผ่าน | 1,173 ms (คาด ~2 วิจาก 8 KB burst + 2 ทิศทาง) |
| `chat-send` → `chat-ack` ที่ 5 KB/s up | ผ่าน | **674 ms** (เกณฑ์ ≤ 10 วิ) |
| socket อยู่รอด 90 วิ ขณะ stream คำตอบยาวที่ 5 KB/s down | **ล้ม** | **ไม่มี pong** หลัง 90 วิ; socket ปิดที่ **95.2 วิ** code 1006; รับได้ 322,868 bytes |

**สรุป: เทสต์ล้มบนโค้ดปัจจุบันตามสาเหตุ A ในแผน** (server heartbeat 30 วิ + alive เฉพาะ pong
ทำให้ client ที่ยังอ่านอยู่แต่ pong ถูกค้างหลังข้อมูลก้อนใหญ่ถูกตัดที่ ~60 วิ; client เห็น close
ช้ากว่านั้นเพราะข้อมูลที่ค้างในบัฟเฟอร์ยังไหลต่อ) — ตัวเลขยืนยันว่า client ไม่ได้เงียบ:
มันรับข้อมูลต่อเนื่องกว่า 322 KB จนถึงตอนถูกตัด ไม่ใช่ลิงก์ตายจริง

สาเหตุ B (heartbeat ฝั่งไคลเอนต์ Windows/เว็บ) อยู่นอกเทสต์ core นี้ ยังไม่ได้พิสูจน์ในรอบนี้
ต้องรอ client ของ agent B/C

หมายเหตุ: `MIMI_SLOW_SECONDS=300` คือเกณฑ์ 5 นาทีเต็มตามแผน ยังไม่ได้รันเต็ม 5 นาที
(รัน 90 วิก็ล้มแล้ว จึงพอพิสูจน์ A; full run ทำได้ด้วยคำสั่งข้างบน)

## ผล RAM/GPU: แชต 2D เปิดค้าง (idle) 120 วิ, 60 samples

รัน: `powershell -ExecutionPolicy Bypass -File scripts\measure-resources.ps1 -Seconds 120 -IntervalSeconds 2 -Label 2d-chat-idle -Note "chat window open, 2D stage (no Mimi WebView2), app idle" -OutFile docs\perf-baseline-2026-12-09-2d-chat.csv`

สภาพตอนวัด: หน้าต่างแชตเปิดอยู่จริง (UI automation เห็น `Messages` list + `Composer`)
และ **ไม่มี WebView2 ของ Mimi** — msedgewebview2 ทั้ง 6 โปรเซสเป็นของ `SearchHost.exe`
(Windows Search/Cortana, pid 12948 ← 9612) ไม่ใช่ของ Mimi; ในโหมด 2D ไม่มี VRM WebView2

| โปรเซส | Private MB เฉลี่ย (min–max) | Working set เฉลี่ย | CPU% เฉลี่ย / max | GPU 3D% เฉลี่ย / max | GPU dedicated MB เฉลี่ย / max |
|---|---|---|---|---|---|
| Mimi.exe | 250.2 (249.9–250.5) | 285.2 | 18.6 / 56.5 | 3.27 / 12 | 128.5 (128.1–128.6) |
| node.exe (pc-agent, ลูกของ Mimi) | 82.4 | ~51 | 0 | 0 | 0 |
| **รวม tree ของ Mimi** | **332.6 MB** ณ sample สุดท้าย | 335.7 | | | |

ตัวเลข "other" ที่ไม่ใช่ของ Mimi ในรอบเดียวกัน (ไม่นับใน tree):
msedgewebview2 ของ SearchHost รวม ~245 MB private (gpu-process 115.1 MB, dedicated 50.6 MB)
และ node ของเชลล์ ~97 MB (สองโปรเซส)

ข้อสังเกตจากตัวเลข (ยังไม่สรุปสาเหตุ):

- Mimi.exe ใช้ CPU เฉลี่ย **18.6% ของหนึ่ง core** ตลอด 120 วิที่ไม่ได้ทำอะไร
  (บน 12 threads ≈ 1.6% ของ CPU รวม) และไม่เคยต่ำกว่า ~11%
- GPU 3D ของ Mimi **ไม่เคยเป็น 0** ใน 60 samples (1–12%) ทั้งที่ไม่มีตัวละคร 3D
  และมี GPU dedicated ค้าง ~128 MB
- GPU ลดเหลือ 1% อยู่ช่วงกลาง ~22 samples แล้วกลับขึ้น 7–12% ตอนท้าย
  (ยังไม่รู้ว่าเกิดจากหน้าต่างถูกบัง/โฟกัสเปลี่ยนหรืออย่างอื่น)
- Firefox ไม่ได้เปิดตอนวัด จึงไม่มีตัวเลขของ Firefox

## ยังไม่ได้วัด (ต้องทำด้วยมือ)

- โหมด 3D / VRM (ทั้ง FPS, RAM, GPU) และการย่อหน้าต่าง/ถูกบังในโหมด 2D
- ขณะ stream คำตอบยาวบนแอปจริง (เทสต์ slow-link วัดเฉพาะ socket ของ core)
- Workspace + terminal + browser, Firefox หลายแท็บ
- แชต 5 ห้อง / เปลี่ยนชุด 10 ครั้ง และการเปิดทิ้ง 30 นาทีเพื่อดูการรั่วของ private bytes
- มือถือ Android ผ่าน slow-link (proxy ผูก 0.0.0.0 แล้ว แต่ยังไม่ได้ลองจากเครื่องจริง)
- เทสต์ 5 นาทีเต็มของ slow-link
