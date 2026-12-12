# Prompt สำหรับลงมือทำ: Model Dropdown + Hub Presets/Usage Logs (พร้อม popup รายละเอียด)

> วิธีใช้: คัดลอกข้อความในบล็อกด้านล่างไปวางให้ agent/ผู้พัฒนาที่จะลงมือทำ (เปิด session ใหม่ได้เลย) — คู่มืออ้างอิงภาพ: `design/model-dropdown-mockup.html` (mockup ที่ตรวจแก้มาหลายรอบแล้ว)

---

```
ลงมือทำ UI รายการโมเดลแบบ dropdown + หน้า Hub (Presets และประวัติการใช้งานโมเดล) ให้เป็นของจริงทั้งฝั่ง Windows (apps/windows) และเว็บ (packages/ui) โดยใช้ protocol ชุดเดียวกัน อ้างอิงภาพและพฤติกรรมจาก design/model-dropdown-mockup.html (ไฟล์ mockup ห้าม ship และห้ามแก้เป็น production ให้สร้าง UI จริงในโค้ดเดิมตาม pattern ของไฟล์นั้น ๆ)

## 0. ตรวจของเดิมก่อนแตะอะไร

- รัน `git status` ก่อน: working tree มีงานค้างของผู้ใช้อยู่ก่อนแล้ว ห้าม revert/ทับไฟล์ที่ไม่เกี่ยวกับงานนี้ และ commit เฉพาะไฟล์ที่งานนี้แตะเมื่อผู้ใช้สั่งเท่านั้น (ไม่ commit/push เอง)
- อ่านและยึดโครงเดิมเหล่านี้: `packages/shared/src/protocol.ts` (`SettingsView.models`, `PresetView`, `REASONING_EFFORTS`, `ModelUsageView`, ข้อความ `model-usage`), `packages/core/src/usage/logger.ts` (`recentModels`, ตาราง `usage_log`), `apps/windows/src/Mimi.Core/Desktop/WorkspaceChat.cs` (`ModelPicker.Groups`, `RecentList.MaxModels = 5`, `ChatEfforts`), `apps/windows/src/Mimi.App/Views/Workspace.Chat.cs` (`FillModels`), `apps/windows/src/Mimi.Core/Hub/Catalog.cs` (แท็บ models: Presets/ModelUsage/ModelPrices), `packages/ui/feature-providers.js` (`providerLogo`) และสคริปต์โลโก้ `scripts/fetch-provider-logos.mjs` + `scripts/render-provider-pngs.mjs`

## 1. ข้อมูลฝั่ง core ที่ต้องเติมก่อน (หน้า logs/detail จะจริงไม่ได้ถ้าไม่มีสิ่งนี้)

ปัจจุบัน `ModelUsageView` มีแค่ id/createdAt/agent/provider/model/inputTokens/outputTokens/costUsd และ `usage_log` เก็บแค่ token ขาเข้า/ขาออก/cached/duration/cost/user — ให้ขยายแบบบันทึกข้อมูลต่อ model call โดยบันทึกตอนเรียก provider (ไม่ใช่เดาจากชื่อ):

- ผลลัพธ์: `httpStatus` (number|null), `outcome` = success|fail|reject|cancel โดยนิยาม: success = ตอบสำเร็จ, fail = ได้ HTTP error (>=400), reject = ถูกบล็อกก่อนยิงจริง (งบหมด/ไม่มีสิทธิ์/ไม่รู้จักโมเดล — httpStatus เป็น null), cancel = ผู้ใช้หยุดกลางทาง (httpStatus เป็น null)
- เวลา: `durationMs` ต่อ call (มีใน DB แล้วบางส่วน — ส่งออกมาด้วย), `ttftMs` = milliseconds ถึง token แรก (streaming เท่านั้น; embedding/non-streaming ให้เป็น null แล้ว UI แสดง "—")
- Token แยก: input, output, reasoning, cacheRead (cache write ถ้ามีเก็บไว้แสดงใน detail ได้แต่ไม่บังคับ)
- คำอธิบาย request: requestId (ใช้ trace id ที่มีอยู่), stopReason, endpoint, method, streaming, protocol, product
- ตัวตนผู้เรียก: agent name, session id, user agent, location (เครื่อง/เขตเวลาเท่าที่ระบบรู้จริง)
- Request headers: เก็บเฉพาะ allowlist 4 ตัวเท่านั้น — `accept`, `content-type`, `user-agent`, `x-opencode-session` — ห้ามเก็บ Authorization/API key หรือ header อื่นเด็ดขาด
- ขยาย protocol ให้ตรงกันทั้ง TS (`protocol.ts`) และ C# (`apps/windows/src/Mimi.Core/Protocol/Models.cs` + Frames) และให้ backend กรองตามช่วงเวลาได้ (อย่างน้อย sinceHours) ไม่ใช่โหลด 30 วันทั้งหมดมาตัดเองฝั่ง client; เคารพ cap/pagination ที่มีอยู่เดิมหรือขยายอย่างมีเหตุผล
- ราคาไม่ทราบต้องคงพฤติกรรมเดิม: `costUnknown` แยกชัด ห้ามแสดงเป็น $0; ยอดรวมที่ไม่ครบให้มี `*` กำกับเหมือนรายงานปัจจุบัน

## 2. Model dropdown (ใช้คอมโพเนนต์เดียวกันทุกจุด)

จุดที่ใช้: Workspace composer (Windows `Workspace.Chat.cs`), ฟอร์ม agent/กองโมเดลใน Hub และตัวเลือกโมเดลทุกจุดของเว็บ — โครง tree เรียงตามนี้ทุกจุด:

1. ช่องค้นหา (กรอง ชื่อโมเดล/ref/ผู้ให้บริการ/ประเภท) — ขณะค้นหา ซ่อนกลุ่ม "ใช้ล่าสุด" เพื่อไม่แสดงซ้ำ (ตาม mockup)
2. ★ รายการโปรด
3. Preset
4. ใช้ล่าสุด 5 รายการ (ล่าสุดก่อน ไม่ซ้ำ; Windows ใช้ `layout.RecentModels` ที่มีอยู่ cap 5)
5. กลุ่มตามผู้ให้บริการ พับ/กางได้: หัวข้อกลุ่ม = โลโก้ผู้ให้บริการ + ชื่อผู้ให้บริการ + จำนวนโมเดล

กติกาการแสดงผลแต่ละแถว:

- **ไอคอนแถวโมเดล = โลโก้ตระกูลโมเดล ไม่ใช่โลโก้ gateway** (กฎ map ดูข้อ 4) ส่วนหัวข้อกลุ่มใช้โลโก้ผู้ให้บริการ
- **ในกลุ่มผู้ให้บริการ ไม่แสดงชื่อผู้ให้บริการซ้ำในแถว** (หัวข้อกลุ่มบอกอยู่แล้ว) และ**เยื้องแถวขวา 24px ใต้หัวข้อ พร้อมเส้นไกด์แนวตั้ง**ให้เห็นโครงต้นไม้ชัดเจน — แต่ในกลุ่ม รายการโปรด/ใช้ล่าสุด/Preset ซึ่งข้ามหลาย provider ให้ยังมีชื่อผู้ให้บริการในแถว
- แถวประกอบด้วย: icon | ชื่อโมเดล | (ผู้ให้บริการ เฉพาะกลุ่มข้าม provider) | ประเภทจาก API (`settings.models[].type`: chat/embedding/voice/image ฯลฯ; ไม่มี type ให้แสดง "—") | ราคา USD ต่อ 1M tokens แบบคู่ in · out จาก `settings.models[].cost` (cacheRead ดู tooltip/รายละเอียดแถว; ไม่มีราคาให้แสดง "ไม่ทราบราคา" สีเตือน ห้าม $0) | ปุ่ม ☆/★ สลับรายการโปรด | ช่อง effort:
  - โมเดล reasoning (`settings.models[].reasoning`): ปุ่ม `effort: <ค่า> ›` กดแล้วเปิดเมนูย่อยรายการ `REASONING_EFFORTS` (none, minimal, low, medium, high, xhigh, max) บวกตัวเลือกแรก "ค่าเริ่มต้นของโมเดล" (= ค่าเริ่มต้นของระบบ/default) ทำเครื่องหมาย ✓ ให้ค่าปัจจุบัน; การเลือก effort ต้องไม่เผลอ select โมเดลแถว
  - โมเดลไม่มี reasoning (embedding/voice ฯลฯ): แสดง `—` ปิดใช้ effort
  - แถว Preset: แสดงชิป effort ของ preset ตายตัว (`effort: high` หรือค่าของ preset) กดแถว = ใช้ preset ทั้งชุดรวม temperature/topP/topK/maxOutputTokens/reasoning ของมัน ไม่ใช่แค่เปลี่ยนโมเดล
- รายการโปรด: เป็นลิสต์ ref ที่ผู้ใช้กด ☆ เอง (แยกจาก `coding.models`/`FavouriteModel` ที่เป็นชุดสำหรับงาน coding คนละเรื่อง ห้ามผูกกัน) เก็บแบบ client-local ต่อเครื่องตาม pattern recentModels ที่มีอยู่ ถ้าจะ sync ข้ามเครื่องให้ใช้กลไก ui-set เดิมของ repo
- คลิกแถวโมเดล = เลือกโมเดลนั้น (และบันทึกลงใช้ล่าสุด) ปิด dropdown; คลิกแถว Preset = เลือก preset นั้น

## 3. ไอคอน: SVG จาก devicons, พื้นสีแบรนด์, ไอคอนขาว, เล็กลง, กึ่งกลางสายตา

- ต้นทางเดียว: devicons เป็น SVG ใน `packages/ui/assets/providers/<id>.svg` (เว็บโหลด `<img>` ตรง ๆ ตาม `feature-providers.js providerLogo` + `onerror` fallback ตัวอักษรตัวแรก; Windows ใช้ PNG ที่ render จาก SVG ชุดเดียวกันด้วย `scripts/render-provider-pngs.mjs` เพราะ WinUI วาด SVG ไม่ได้ — ถ้าทำพื้นสี/ขาว ให้ bake ลง PNG ตอน render)
- สไตล์ tile: พื้นหลัง = สีแบรนด์ของโมเดล (หัวข้อกลุ่ม = สีผู้ให้บริการ), รูปไอคอนย้อมขาวล้วน (เว็บใช้ `filter: brightness(0) invert(1)`; Windows bake เป็นขาวใน PNG), ขนาด tile ไอคอนในแถว 22px กับรูปข้างใน 9.5px, tile ฐาน 26px/รูป 11.3px, tile ใหญ่หัว popup 40px/รูป 17.6px (เล็กลงรวม ~37% จากขนาดเดิม 15/18/28px ที่เคยใช้)
- การ map ไอคอนแถวมาจาก "ตระกูลโมเดล" ก่อน (ใช้ metadata ที่มี ถ้าไม่มีให้ fallback ตาม prefix ชื่อโมเดล): `deepseek*` → DeepSeek ปลาวาฬ (devicon `deepseek`), `claude*` → Claude ดาวส้ม (devicon `claude-icon`, ไฟล์ `claude-agent.svg` — ไม่ใช่ตัว A ของ Anthropic; ตัว A ใช้เฉพาะหัวข้อกลุ่มผู้ให้บริการ Anthropic), `gemini*` → Google G สี่สี (devicon `google-original` — ห้ามใช้ wordmark `google-gemini` viewBox 600×135 ใน tile เล็ก ให้เพิ่มไฟล์ `google-g.svg` + slug ในสคริปต์ดึงโลโก้ โดยตรวจ URL ต้นทางให้ใช้ได้จริงก่อน commit ไฟล์), `gpt*`/`text-embedding*`/`tts*` → OpenAI, `glm*` → Z.ai, `llama*` → Meta; ถ้าไม่รู้จักตระกูลให้ fallback เป็นโลโก้ผู้ให้บริการ แล้วค่อย monogram ตัวอักษร
- สีพื้นแบรนด์ (ยึดค่าสีจากไฟล์ต้นฉบับเมื่อมี): DeepSeek #4D6BFE, Claude #D97757, Google #4285F4, Anthropic #181818, Meta #0082FB, OpenAI/Z.ai/OpenCode Go #000000, Groq #F55036
- จัดกึ่งกลางสายตา (optical center) ต่อไฟล์ด้วยค่า translate (% ของขนาดรูป) ที่วัดจาก centroid จริง: deepseek (3.1%, 3.1%), claude (−1.6%, 1.8%), google-g (1.4%, −1.8%), anthropic (1.2%, −2.3%), groq (−2.3%, 1.5%), meta (0.9%, 0.1%), openai/zai ไม่ต้องขยับ
- ยกเว้น OpenCode Go: โลโก้เป็นสี่เหลี่ยมซ้อน 2 ชั้น พอย้อมขาวล้วนแล้วรายละเอียดหาย — ใช้สีเดิมบน tile พื้นขาวเฉพาะไอคอนนี้

## 4. Hub — Presets

- ตารางแถว: icon (ตระกูลโมเดลของ preset) | ชื่อ preset | ชื่อโมเดล | ผู้ให้บริการ | ชิปพารามิเตอร์ที่ปรับแต่งจริงเท่านั้น (temp/top-p/top-k/max/reasoning เฉพาะค่าที่ preset ตั้งไว้ ไม่มีค่า = ไม่แสดงชิปนั้น) — คลิกแถวเปิดแผงแก้ preset เดิมที่มีอยู่แล้ว ห้ามทำ flow บันทึก preset ใหม่ทับของเดิม (`preset-save`/`preset-delete` ใช้ตามเดิม)

## 5. Hub — ประวัติการใช้งานโมเดล (หน้าใหม่/ปรับจาก model-usage เดิม)

- ตัวกรอง: ช่วงเวลาแบบ segmented `1 ชั่วโมง / 1 วัน / 7 วัน / 30 วัน` (ค่าเริ่มต้น 1 วัน), ชิปสถานะเลือกได้หลายอัน: success, fail, reject, cancel, 400, 402, 429, 500 (โชว์จำนวนต่อชิปในช่วงเวลานั้น), ช่องค้นหา โมเดล/provider/agent
- แถบสรุป: calls, success %, จำนวน fail/reject/cancel, tokens รวม, ค่าใช้จ่ายรวม (มี `*` ถ้ามี call ราคาไม่ทราบ)
- คอลัมน์แถว: วันที่เวลา | HTTP status (badge สี: 200 เขียว, 402/429 เหลือง, อื่น ๆ แดง, reject/cancel เป็นป้ายเทาไม่มีเลข) | icon โมเดล + ชื่อโมเดล | ผู้ให้บริการ | agent | TTFT (ms หรือ "—") | tokens รวม = input+output+cache read (มีบรรทัดย่อย in/out/cache) | ราคา | ›
- คลิกแถวเปิด popup รายละเอียด (modal) โครงตายตัว:
  - หัว: icon โมเดล (tile ใหญ่) | ชื่อโมเดล (ref เต็มใต้ชื่อ) | เวลาที่ใช้ทั้งหมดของ turn นั้น (duration) ด้านขวา
  - Request: Request ID, HTTP status, Stop reason, Endpoint, Method, Streaming, Protocol, Product, Time to first token (TTFT)
  - Model: Model name, Provider, Reasoning (tokens)
  - Tokens: Input, Output, Reasoning, Cache read, Cost (รวม in+out+cache read แสดงให้เห็นด้วย)
  - Identity/Client: Agent name, Session, User agent, Location
  - Request headers: แสดงเป็น**ตาราง** เสมอ มีปุ่มสลับ แนวตั้ง/แนวนอน ที่หัวตาราง — แนวตั้ง = คอลัมน์ Header|Value ต่อแถว (ค่าเริ่มต้น, เหมาะกับ popup แคบ/มือถือ), แนวนอน = header เป็นคอลัมน์ ค่าแถวเดียว (เลื่อนแนวนอนได้เมื่อล้น)

## 6. เทสต์และยืนยันผล (ห้ามจบแค่ typecheck)

- เพิ่ม/แก้เทสต์ให้ครอบคลุมอย่างน้อย: การจัดกลุ่ม dropdown (ลำดับ รายการโปรด→Preset→ล่าสุด 5→ตามผู้ให้บริการ, ตัดชื่อผู้ให้บริการซ้ำเฉพาะในกลุ่ม, ค้นหาแล้วซ่อนล่าสุด), การบันทึกและส่งออกฟิลด์ใหม่ใน usage (outcome/httpStatus/ttftMs/reasoning/cacheRead/headers allowlist โดยไม่มี Authorization หลุด), ตัวกรอง logs (ช่วงเวลา + สถานะ + HTTP code) และ protocol ทั้งสองฝั่ง TS/C# ตรงกัน
- รันให้ผ่าน: `npm run typecheck`, เทสต์ที่เกี่ยวกับงานนี้ (อย่างน้อยชุด usage/providers/model picker/catalog ทั้งฝั่ง TS และ `dotnet test apps/windows/tests/Mimi.Core.Tests` ที่เกี่ยวข้อง) — ถ้ามีเทสต์เดิมพังจากงานนี้ให้แก้ที่ต้นเหตุของงาน ห้ามแก้เทสต์เดิมให้ผ่านโดยไม่เข้าใจสาเหตุ
- ยืนยันด้วยภาพจากแอปจริง: เปิดแอป/เซิร์ฟเวอร์ เปิด dropdown ใน Workspace เห็นครบ 4 กลุ่ม+เมนู effort กด, เปิด Hub เห็น Presets และประวัติ logs กดตัวกรองแล้วรายการเปลี่ยน, คลิกแถวเปิด popup เห็นครบทุกหมวด สลับตาราง headers ทั้งสองแบบได้ — เก็บภาพประกอบการส่งงาน (ห้ามใช้ภาพจาก mockup เด็ดขาด)
- สรุปงานที่ส่ง: ไฟล์ที่แตะและเหตุผลสั้น ๆ ต่อไฟล์, ฟิลด์ใหม่ที่ core เริ่มบันทึก (และผลย้อนหลังที่ไม่มีข้อมูลจะแสดง "—" อย่างไร), ผลเทสต์ที่รันจริง, ข้อจำกัดที่เหลือ (เช่น provider ที่ไม่มีโลโก้ใน devicons จะ fallback monogram, ข้อมูลเก่าก่อนมีฟิลด์ใหม่จะไม่มี HTTP/TTFT/headers)
```
