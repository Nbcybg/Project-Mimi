# Browser: engine ของ Workspace และดีไซน์ "plugin ยืม browser"

เอกสารนี้สรุปสถานะปัจจุบันของเบราว์เซอร์ทั้งสองแบบของแอป และดีไซน์ของงานที่ยังไม่ได้ลงมือ
(ยืมเบราว์เซอร์จริงของผู้ใช้ + agent ขับ Firefox) เพื่อให้รอบถัดไปลงมือได้ทันที

## สถานะปัจจุบัน

| ส่วน | engine | คุมยังไง | โค้ด |
|---|---|---|---|
| แผงเบราว์เซอร์ใน Workspace | เลือกได้: **ในแผง (WebView2/Chromium)** หรือ **หน้าต่างจริงของ Firefox / Edge / Chrome** ด้วยโปรไฟล์ของ Mimi (`-profile`/`--user-data-dir`, Firefox ใช้ `-no-remote`) | ไม่คุม — คนใช้เลื่อน/ล็อกอินเองในหน้าต่างนั้น; โหมดในแผงมีปุ่มวาดทับภาพเว็บ | `Mimi.Core/Desktop/HumanBrowser.cs`, `Views/Workspace.cs` |
| เบราว์เซอร์ของ agent ("เปิดเบราว์เซอร์ของ Mimi") | Edge หรือ Chrome ที่ติดตั้งไว้ (CDP) | PC agent ขับผ่าน Chrome DevTools Protocol: `--remote-debugging-port=0` + อ่านไฟล์ `DevToolsActivePort` จากโปรไฟล์ | `Mimi.Core/Desktop/AgentBrowser.cs`, `packages/pc-agent/src/browser/{launcher,cdp,session}.ts` |

ทำไมแผง Workspace ไม่ "ฝัง" Firefox: WebView2 เป็น Chromium เท่านั้น และ Mozilla **ไม่มีตัวฝังเอนจิ้น Gecko
แบบ official สำหรับ WinUI/.NET** (GeckoFX ตายแล้ว ไม่รองรับ Firefox รุ่นใหม่) จึงเป็นโหมดเปิดหน้าต่างจริงแทน

## งานที่เหลือ 1 — agent ขับ Firefox ได้ (Marionette)

เป้าหมาย: "เปิดเบราว์เซอร์ของ Mimi" เปลี่ยน engine เริ่มต้นเป็น Firefox ได้ และเครื่องมือ `browser_*`
ของ agent (15 ตัว) ทำงานกับหน้าต่างนั้นเหมือนเดิม

- ทำไมต้องเขียนใหม่: Firefox ไม่พูด CDP (Remote Agent แบบ CDP ของ Firefox ไม่เปิดใน release build) —
  ทางที่ใช้ได้จริงคือ **Marionette** (ในตัว Firefox เอง) เริ่มด้วย `-marionette` พอร์ต 2828 หรือ **geckodriver**
  (WebDriver W3C ต้องแพ็ก binary เพิ่มในชุดติดตั้ง)
- แนวทาง: เพิ่ม `packages/pc-agent/src/browser/marionette.ts` (ไคลเอนต์ TCP แบบเดียวกับ cdp.ts: ไม่ใช้ dependency
  เพิ่ม) + `FirefoxSession` ที่มี method ชุดเดียวกับ `BrowserSession` (open/snapshot/click/type/select/press/
  scroll/history/tabs/upload/wait/focus/check/screenshot/close) — `SNAPSHOT_SCRIPT` ใน session.ts เป็น JS ล้วน
  ใช้กับ `WebDriver:ExecuteScript` ได้เฉย ๆ; อินพุตใช้ `WebDriver:PerformActions`; แท็บใช้ window handles
- จุดที่ต้องระวัง: `browser_upload` (CDP มี DOM.setFileInputFiles — Marionette ใช้การส่งพาธไฟล์ผ่าน
  elementSendKeys ซึ่ง Firefox อัปโหลดให้เอง), การแนบ session กับหน้าต่างที่แอปเปิดไว้ (Marionette
  เริ่มตอนลานช์เท่านั้น จึงต้องสั่ง `-marionette` ตอน AgentBrowser เปิดหน้าต่าง), และการทดสอบกับ Firefox จริง
- ตัดสินใจก่อนลงมือ: ใช้ Marionette ตรง ๆ (ไม่มี binary เพิ่ม) หรือ geckodriver (มาตรฐานกว่า แต่ชุดติดตั้งใหญ่ขึ้น)

## งานที่เหลือ 2 — "plugin ยืม browser" (Edge / Firefox / Chrome)

เป้าหมาย: agent ทำงานใน **เบราว์เซอร์จริงที่ผู้ใช้ล็อกอินอยู่แล้ว** (คุกกี้/session ของผู้ใช้) โดยผู้ใช้กดยืมให้ต่อครั้ง
ไม่ใช่โปรไฟล์ของ agent ที่แยกไว้

ทำไมต้องเป็น extension: Chrome ≥136 และ Edge รุ่นใหม่ **ปิดกั้น `--remote-debugging-port` กับ user-data-dir
เริ่มต้น** แล้ว (ป้องกันมัลแวร์) — จึงขับเบราว์เซอร์จริงของผู้ใช้ด้วย CDP ตรง ๆ ไม่ได้อีก ทางที่เหลือคือ
extension ที่ผู้ใช้ติดตั้งเอง + native messaging

สถาปัตยกรรม:

```
agent (บน core/pc-agent) ── tool browser_* ──> ตัว relay ใน pc-agent (localhost)
   │                                                     ▲
   │                                     stdio (JSON ยาวนำหน้าด้วยความยาว 32-bit)
   │                                                     │
   └────────── คำสั่งผ่าน native messaging host ◀────────┘
pc-agent เป็น "native messaging host" ของ extension:
   - Chrome/Edge: HKCU\Software\Google\Chrome\NativeMessagingHosts\app.mimi.browser (+ Edge ทาง Microsoft)
   - Firefox:     HKCU\Software\Mozilla\NativeMessagingHosts\app.mimi.browser
extension (MV3 เดียวกันทั้งสามตัว, ต่างกันแค่ manifest ที่คัดลอก):
   - content script อ่านโครงหน้า (คืน ref/label รูปแบบเดียวกับ formatSnapshot ปัจจุบัน)
   - คลิก/พิมพ์/เลื่อนในแท็บจริงผ่าน chrome.scripting / browser.scripting
   - ตัดการเชื่อมต่อได้ทุกเมื่อ (ผู้ใช้ปิดสวิตช์ในหน้า extension) — "ยืม" ต้องกดใหม่ทุกครั้งที่เปิดแอป
กติกาความปลอดภัย (ยืมมากกว่านี้ต้องเข้มกว่าโปรไฟล์ของ agent เพราะเป็น session จริงของผู้ใช้):
   - เครื่องมือชุดยืมเป็น "always ask" ทุกตัว (เหมือน browser_fill_secret) — ไม่มี อนุญาตตลอด
   - ห้ามพิมพ์ในช่องรหัสผ่าน/OTP/CAPTCHA เหมือนเดิม (session.ts type() ปฏิเสิตช่อง sensitive)
   - หน้า extension แจ้งชัดว่า "Mimi กำลังยืมเบราว์เซอร์นี้" พร้อมปุ่มหยุดยืม
   - untrusted-content + shell ยังแยกกันตามกติกา registry.ts
```

ขั้นตอน: (1) extension ตัวเล็กที่ส่ง snapshot กลับมาก่อน (อ่านอย่างเดียว) (2) native host + registry key
(3) คำสั่งเขียน (คลิก/พิมพ์) ผ่านการขออนุญาต (4) เครื่องมือ `browser_borrow_*` ชุดใหม่แยกจาก `browser_*`
เพื่อไม่ปนกับโปรไฟล์ของ agent

ประมาณการ: ใกล้เคียงกับงาน CDP ทั้งชุดที่มีอยู่วันนี้ (browser/ + tools/browser.ts ~900 บรรทัด) บวก
การติดตั้ง registry และการแจก extension ให้ผู้ใช้โหลดเอง (โหลด unpacked หรือ store ของแต่ละเบราว์เซอร์)
