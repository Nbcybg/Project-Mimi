# slow-link — จำลองลิงก์ช้าให้ Mimi

`scripts/slow-link.mjs` เป็น TCP proxy เล็ก ๆ ที่หน่วงและจำกัดความเร็ว วางไว้ **ระหว่างไคลเอนต์กับ core**
เพื่อทดสอบเน็ตช้าแบบซ้ำได้โดยไม่ต้องใช้โมเด็มหรือ NetLimiter

```
ไคลเอนต์ (แอป Windows / เบราว์เซอร์ / Android)
        │  ws://<เครื่องนี้>:8788
        ▼
  slow-link.mjs  (หน่วง / จำกัด / loss / outage)
        │  ws://127.0.0.1:8787
        ▼
      core
```

## เริ่มใช้

เปิด core ในเครื่องก่อน (พอร์ตเริ่มต้น 8787):

```powershell
npm run serve
```

แล้วเปิด proxy ในอีกหน้าต่าง:

```powershell
node scripts/slow-link.mjs --target 127.0.0.1:8787 --down 5kb --up 3kb --latency 300ms
```

จากนั้นตั้งแอป (Windows/เว็บ/Android) ให้ชี้ไป `ws://127.0.0.1:8788` (หรือ `ws://<IP ของ PC>:8788`)
แทนพอร์ต 8787 · เมื่อพิมพ์ `LISTEN host:port` แปลว่าพร้อมแล้ว

## ตัวเลือกทั้งหมด

| ตัวเลือก | ความหมาย | ค่าเริ่มต้น |
|---|---|---|
| `--listen <host:port>` | ที่อยู่ที่ไคลเอนต์ต่อเข้ามา | `0.0.0.0:8788` |
| `--target <host:port>` | core จริง | `127.0.0.1:8787` |
| `--down <rate>` | ความเร็วขาลง (server → client) | ไม่จำกัด |
| `--up <rate>` | ความเร็วขาขึ้น (client → server) | ไม่จำกัด |
| `--latency <time>` | หน่วงต่อ chunk ที่อ่านได้ | 0 |
| `--jitter <time>` | สุ่มหน่วงเพิ่ม 0..N | 0 |
| `--loss <percent>` | สุ่มค้าง slice 1 KB ด้วยความน่าจะเป็น p แล้วส่งซ้ำหลัง RTO 200 ms (เพิ่มเท่าตัวถ้าเสียติดกัน) — **byte ไม่หาย** | 0 |
| `--outage-after <time>` | เริ่ม "เน็ตหาย" (เงียบทั้งสองทิศ ไม่ปิด socket) หลังผ่านไปเท่านี้ | 0 (ปิด) |
| `--outage-for <time>` | เน็ตกลับมาหลังเงียบไปเท่านี้ | 0 (ปิด) |
| `--drop-after <bytes>` | ตัดลิงก์เมื่อข้อมูลขาลงครบ N byte | 0 (ไม่ตัด) |
| `--quiet` | ไม่พิมพ์สถิติทุกวินาที | ปิด |
| `--help` | ข้อความช่วยเหลือ | |

- ขนาดรับ `b/kb/mb` (1 kb = 1024 byte) หรือ `kb/s` · เวลารับ `ms/s` · `--outage-after/--outage-for`
  ตัวเลขเปล่า = **วินาที**
- `--loss` ไม่ได้ทำให้ byte หายเหมือน packet loss ของ UDP: TCP จริงจะรอส่งซ้ำ proxy จึงค้างแล้วส่ง slice เดิมซ้ำ
- `--outage-after 60 --outage-for 60` = เกณฑ์ WP1 ข้อ (5) "ตัดลิงก์ 60 วิแล้วคืน" (ไม่ปิด socket)

## เทสต์อัตโนมัติ

proxy test และเทสต์เร็ว (reset, half-close, loss, outage) รันทุกครั้งใน `npm test` ·
เทสต์ลิงก์ช้าจริงของ core (ล้มบนโค้ดปัจจุบันตามสาเหตุ A) เปิดด้วย:

```powershell
$env:MIMI_SLOW_TEST='1'; $env:MIMI_SLOW_SECONDS='90'
node --test --test-timeout=400000 packages/core/src/test/slow-link.test.ts
```

ปรับความเร็วได้ด้วย `MIMI_SLOW_DOWN`, `MIMI_SLOW_UP`, `MIMI_SLOW_LATENCY` (เช่น `MIMI_SLOW_DOWN=1mb` เป็นชุดควบคุม)

## ทดสอบจากมือถือ Android ในวง LAN (§7 ข้อ 5)

1. เปิด core ในเครื่อง PC: `npm run serve` (ฟัง 8787)
2. เปิด proxy ให้ฟังทุกอินเทอร์เฟซ: `node scripts/slow-link.mjs --listen 0.0.0.0:8788 --target 127.0.0.1:8787 --down 5kb --up 5kb --latency 300ms`
3. เปิด firewall ขาเข้าพอร์ต 8788 — **ให้เจ้าของเครื่องรันเองใน PowerShell แบบ administrator**:
   ```powershell
   New-NetFirewallRule -DisplayName "Mimi slow-link 8788" -Direction Inbound -Protocol TCP -LocalPort 8788 -Action Allow
   ```
   (ลบภายหลัง: `Remove-NetFirewallRule -DisplayName "Mimi slow-link 8788"`)
4. หา IP ของ PC: `ipconfig` → IPv4 ของ Wi-Fi/Ethernet เช่น `192.168.1.20` (มือถือต้องอยู่วงเดียวกัน)
5. ในแอป Android ตั้งที่อยู่เซิร์ฟเวอร์เป็น `ws://192.168.1.20:8788` แล้วเชื่อมต่อ
6. เมื่อเลิกทดสอบ: ปิด proxy (Ctrl+C), ลบ firewall rule ถ้าไม่ใช้ต่อ

หมายเหตุ: proxy นี้ไม่ทำ TLS จึงใช้ได้เฉพาะ core ในเครื่องแบบ `ws://` — core บนคลาวด์ (Railway)
ที่ต้องใช้ `wss://` ต่อผ่าน proxy นี้ไม่ได้ · ขณะรัน ใครในวง LAN ก็เข้าถึง proxy ได้ ปิดเมื่อเสร็จ

## ทำซ้ำสาเหตุ B ของเว็บ/Android (client ตัด socket ทั้งที่ยังได้ byte)

1. เปิด core ในเครื่อง (8787) แล้วเปิด browser ที่ `http://localhost:8787` (ถ้ายังไม่มี UI ให้ใช้ `packages/ui` ที่ core เสิร์ฟ)
2. เปิด proxy: `node scripts/slow-link.mjs --target 127.0.0.1:8787 --down 5kb --up 5kb --latency 300ms`
3. เปิด UI ผ่าน proxy แทน: `http://127.0.0.1:8788` (HTTP และ WebSocket ของหน้าเดียวกันจึงวิ่งผ่าน proxy ทั้งคู่) แล้วเข้าสู่ระบบ
4. เปิดแชตที่มีประวัติยาว (เฟรม `chat-history` ใหญ่) และเลื่อนดู — ที่ 5 KB/s เฟรมใหญ่ใช้เวลาหลายสิบวินาที
5. สังเกต (DevTools → Network → WS หรือ log ของแอป): ไคลเอนต์ยิง `ping` เมื่อเงียบ 12 วิ และปิด socket ถ้าไม่มี traffic ครบภายใน probe 4 วิ (`packages/ui/app.js` ราว 6574–6597) ทั้งที่เฟรมใหญ่ยังไหลเข้าอยู่ → เห็นconnecting/ต่อใหม่ทั้งที่เน็ตยังส่งข้อมูล
6. Android: ทำแบบเดียวกับหัวข้อก่อนหน้า (ชี้ `ws://<IP>:8788`) แล้วเปิดแชตยาว ๆ
7. ชุดควบคุม: รัน proxy ด้วย `--down 1mb --up 1mb --latency 0` แล้วทำเรื่องเดิม — ต้องไม่ถูกตัด เพื่อพิสูจน์ว่าล้มเพราะความเร็ว ไม่ใช่เพราะ proxy
