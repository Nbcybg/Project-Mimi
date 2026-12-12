# Browser: engine ของ Workspace และดีไซน์ "plugin ยืม browser"

เอกสารนี้สรุปสถานะปัจจุบันของเบราว์เซอร์ทั้งสองแบบของแอป และดีไซน์ของงานที่ยังไม่ได้ลงมือ
(ยืมเบราว์เซอร์จริงของผู้ใช้ + agent ขับ Firefox) เพื่อให้รอบถัดไปลงมือได้ทันที

## สถานะปัจจุบัน

| ส่วน | engine | คุมยังไง | โค้ด |
|---|---|---|---|
| แผงเบราว์เซอร์ใน Workspace | เลือกได้: **ในแผง (WebView2/Chromium)** หรือ **หน้าต่างจริงของ Firefox / Edge / Chrome** ด้วยโปรไฟล์ของ Mimi (`-profile`/`--user-data-dir`, Firefox ใช้ `-no-remote`) | ไม่คุม — คนใช้เลื่อน/ล็อกอินเองในหน้าต่างนั้น; โหมดในแผงมีปุ่มวาดทับภาพเว็บ | `Mimi.Core/Desktop/HumanBrowser.cs`, `Views/Workspace.cs` |
| เบราว์เซอร์ของ agent ("เปิดเบราว์เซอร์ของ Mimi") | Edge/Chrome (CDP) หรือ Firefox เมื่อ `MIMI_BROWSER_ENGINE=firefox` (W3C/geckodriver) | Edge/Chrome: `--remote-debugging-port=0` + อ่าน `DevToolsActivePort` · Firefox: geckodriver สร้าง session กับโปรไฟล์เดียวกัน | `Mimi.Core/Desktop/AgentBrowser.cs`, `packages/pc-agent/src/browser/{launcher,cdp,session,geckodriver,firefox-session}.ts` |

ทำไมแผง Workspace ไม่ "ฝัง" Firefox: WebView2 เป็น Chromium เท่านั้น และ Mozilla **ไม่มีตัวฝังเอนจิ้น Gecko
แบบ official สำหรับ WinUI/.NET** (GeckoFX ตายแล้ว ไม่รองรับ Firefox รุ่นใหม่) จึงเป็นโหมดเปิดหน้าต่างจริงแทน

## งานที่เหลือ 1 — agent ขับ Firefox ได้ (ทำแล้ว 2026-12-03: เลือก **geckodriver**)

เป้าหมาย: "เปิดเบราว์เซอร์ของ Mimi" เปลี่ยน engine เป็น Firefox ได้ และเครื่องมือ `browser_*` 15 ตัว
ทำงานกับหน้าต่างนั้นเหมือนเดิม · เจ้าของตัดสินใช้ **geckodriver** (W3C WebDriver มาตรฐาน) แทน Marionette ตรง ๆ
และอนุญาตให้ติดตั้ง Firefox เพื่อทดสอบจริง

- ไฟล์ใหม่: `packages/pc-agent/src/browser/{geckodriver,firefox-session}.ts` — ไคลเอนต์ HTTP ไปยัง geckodriver
  (session/url/execute/actions/window/screenshot/element value) และ `FirefoxSession` ที่มี method ชุดเดียวกับ
  `BrowserSession` ทุกตัว · `SNAPSHOT_SCRIPT` ถูก export มาใช้ร่วมกัน (ต้องใส่ `return` ให้ W3C Execute Script
  และเรียก arrow ด้วย `arguments`)
- แอป Windows เลือก Firefox เองเมื่อมี `geckodriver.exe` ข้าง Mimi.exe และติดตั้ง Firefox ไว้ (ไม่ได้ตั้ง `MIMI_BROWSER_ENGINE` หรือ `MIMI_BROWSER_PATH`); ไม่งั้นใช้ Edge/Chrome ตามเดิม (`AgentBrowser.Engine`)
- เลือก engine: `MIMI_BROWSER_ENGINE=firefox` ใน env ของ PC agent · `MIMI_GECKODRIVER_PATH` ชี้ binary
  (ถ้าไม่ตั้งหา `geckodriver` บน PATH) · `MIMI_GECKODRIVER_PORT` กำหนดพอร์ต (default 4444) ·
  session ถูกบันทึกไว้ในโปรไฟล์เพื่อให้ attach ใหม่ได้
- แพ็ก: `scripts/fetch-geckodriver.mjs` โหลด v0.37.1 (ตรวจ SHA-256) แล้ว `build-win.mjs` /
  `build-win-native.mjs` คัด `geckodriver.exe` ไปข้าง ๆ แอป · ทั้ง C# และ Electron ส่ง path นี้ให้ PC agent
- ทดสอบจริง: `packages/core/src/test/firefox-browser.test.ts` (ข้ามถ้าไม่มี Firefox/geckodriver) —
  open/snapshot/type/click/tabs/screenshot/check ผ่านกับ Firefox ที่ติดตั้งใหม่ ·
  `packages/pc-agent/src/browser/firefox-session.test.ts` ทดสอบด้วย fake WebDriver
- ข้อจำกัด: `full_page` และ JPEG quality เป็นของ CDP — geckodriver คืน PNG ของ viewport (ถ้าใหญ่เกิน
  เพดาน tool จะแจ้งให้ถ่ายแบบไม่ full-page) · การพิมพ์ใช้ JS native setter + input event (ไม่ใช่ hardware keys)
  · ต้องมี geckodriver.exe ติดไปกับแอปและ Firefox ติดตั้งบนเครื่องผู้ใช้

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

## สถานะหลังลงมือ (2026-12-03) — ทำขั้น 1–4 แล้ว, ยังไม่ได้ลองกับเบราว์เซอร์จริง

สิ่งที่เพิ่ม:

| ส่วน | ไฟล์ | หมายเหตุ |
|---|---|---|
| Extension MV3 (โค้ดร่วม, 3 manifest) | `extension/{manifest.chrome,manifest.edge,manifest.firefox}.json`, `background.js`, `content.js`, `popup.html`, `popup.js`, `README.md` | Chrome/Edge ใช้ `key` เดียวกันจึง id คงที่; Firefox ใช้ `browser-lending@mimi.app`; โหลด unpacked ยังไม่ขึ้น store |
| Native host + framing | `packages/pc-agent/src/browser-lending/{native-host,framing}.ts` | stdio แบบ 32-bit length-prefixed JSON ตามสเปก; `.cmd` wrapper ตั้ง `ELECTRON_RUN_AS_NODE` ตอนอยู่ในแอปที่ติดตั้ง |
| Relay ใน pc-agent | `packages/pc-agent/src/browser-lending/relay.ts` | TCP เฉพาะ 127.0.0.1 พอร์ตสุ่ม + token ใน `~/.mimi/browser-lending.json`; host ต้อง auth ก่อน; เริ่มตอน pc-agent สตาร์ท |
| ติดตั้ง host | `packages/pc-agent/src/browser-lending/install.ts` | เขียน 3 manifest + registry key HKCU ของ Chrome/Edge/Firefox; มี `--uninstall` |
| ชุดเครื่องมือ | `packages/pc-agent/src/browser-lending/tools.ts` | `browser_borrow_*` 8 ตัว: snapshot/open/click/type/press/scroll/tabs/check — `alwaysAsk`, `untrustedInput`, **ไม่** `allowWithShell`, แยกจาก `browser_*` และโปรไฟล์ของ agent |
| กติกาสิทธิ์ | `packages/shared/src/permissions.ts`, `packages/core/src/tools/executor.ts` | ขึ้นต้น `browser_borrow_` = always-ask ทุกตัว (รวม gate ที่รู้แต่ชื่อ); ไม่ถูกบังคับใส่ browser profile |
| ตรวจสอบ | `packages/pc-agent/src/browser-lending/*.test.ts` | framing, relay auth/routing/gating, คุณสมบัติ tool, manifest, และ snapshot ด้วย DOM จำลอง (ยืนยันไม่ส่งค่ารหัส/OTP) |
| แจกในแพ็ก | `scripts/{build-win,build-mac,build-win-native}.mjs` | คัด `extension/` ไป `browser-extension/` ข้าง ๆ แอป |
| ติดตั้งอัตโนมัติ | `App.xaml.cs` (`StartPcAgent` → `EnsureBrowserLendingHost`), `remote.cjs` (`startPcAgent`), `Mimi.Core/Desktop/BrowserLending.cs` | ครั้งแรกที่ connect PC ถ้ายังไม่มี `.cmd` marker; ล้มเหลวแล้วลองใหม่ครั้งต่อไป · มี toast/notification แจ้งผล |

**สิ่งที่ยังไม่ทำ/ต้องระวัง**: ยังไม่ได้ลองกับ Chrome/Edge/Firefox จริง, ยังไม่ได้กด Lend ใน popup จริง,
ไม่ได้รัน native host จากแพ็กที่ติดตั้ง (`.cmd` + `ELECTRON_RUN_AS_NODE`), และไม่ได้ขึ้น store ·
แอป C#/Electron รัน `install.ts` ให้เองตอน connect PC ครั้งแรกแล้ว (ผู้ใช้ยังรันคำสั่งเองตาม `extension/README.md` ได้)
ปุ่ม `press` ส่ง KeyboardEvent จากสคริปต์ในหน้า ไม่ใช่ input ของระบบ · สำหรับ Enter ในช่องกรอกเพิ่ม
`form.requestSubmit()` เมื่อหน้าไม่ได้จัดการคีย์เอง (มีเทสต์) แต่บางเว็บที่ใช้ keydown/custom event อาจยังต้องให้
ผู้ใช้กดเองในหน้าต่างจริง การสลับแท็บ/เปิดแท็บทำใน background ตามปกติ

**งานที่เหลือ 1 ทำแล้ว**: agent ขับ Firefox ผ่าน geckodriver (`docs/browser-lending.md` หัวแรก) —
ตัดสินแล้วว่ไม่ใช้ Marionette ตรง ๆ; ยังต้องระวังข้อจำกัด full-page/JPEG และการแจก geckodriver.exe ในตัวติดตั้ง
