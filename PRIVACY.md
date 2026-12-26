# Privacy — ซอฟต์แวร์ Mimi

> **ฉบับร่าง** เขียนจากการอ่านโค้ดเมื่อ 2026-12-01 ยังไม่ได้ให้ทนายตรวจ · เอกสารนี้อธิบาย**ตัวซอฟต์แวร์**
> ถ้ามีผู้เปิดบริการ Mimi ให้คนอื่นใช้ (รวมถึงเวอร์ชันที่ให้บริการเชิงพาณิชย์) ผู้นั้นต้องมีนโยบายความเป็นส่วนตัวของตัวเอง
>
> **Draft**, written from the code. It describes the software. Whoever runs Mimi as a service for others needs
> their own privacy policy.

## ข้อมูลอยู่ที่ไหน / Where data lives

Mimi เป็นซอฟต์แวร์ที่คุณรันเอง ข้อมูลอยู่ในโฟลเดอร์ผู้ใช้บนเครื่องหรือเซิร์ฟเวอร์ที่คุณรัน: agent, skill, workflow,
ความจำ, ประวัติแชตและบันทึกการใช้ (ฐานข้อมูล SQLite), ไฟล์แนบ, คีย์ลับและ token (ไม่ได้เข้ารหัส ดู
[`SECURITY.md`](SECURITY.md)) · โปรไฟล์เบราว์เซอร์ของ agent อยู่บนเครื่องที่เปิดเบราว์เซอร์ และไม่รวมในไฟล์สำรอง

**สำเนาไฟล์สำหรับย้อนกลับ (แอป Windows):** เมื่อ Code session แก้ไฟล์ แอปเก็บเนื้อหาไฟล์ก่อนและหลังแก้ไว้ใน
`%APPDATA%\Mimi\undo` บนเครื่องนั้น (ไม่เข้ารหัส ไม่ส่งออกจากเครื่อง) ไฟล์ที่ git ไม่ได้ ignore ถูกเก็บด้วย รวมถึง
ไฟล์ที่มีรหัสลับถ้ามี เก็บไม่เกิน 30 รอบล่าสุด (ราว 300 MB) กับสำรองก่อนย้อนกลับอีกราว 300 MB
When a coding session changes files, the Windows app keeps their contents before and after, unencrypted, in
`%APPDATA%\Mimi\undo` on that computer, secrets in files git does not ignore included.

**จากการค้นในโค้ดไม่พบการส่งข้อมูลการใช้งาน (telemetry / analytics) กลับไปหาผู้พัฒนา Mimi**
(connector ชื่อ Google Analytics / Search Console เป็นเครื่องมือที่คุณเชื่อมเอง) · ผู้ให้บริการภายนอกด้านล่างยังเห็นคำขอที่ส่งถึงเขา

No usage telemetry to Mimi's developer was found in the code. The services below do see what is sent to them.

## ข้อมูลออกไปข้างนอกเมื่อไร / When data leaves

| ปลายทาง | ส่งอะไร | เมื่อไร |
|---|---|---|
| ผู้ให้บริการโมเดลที่คุณเชื่อม (API, แพ็กเกจสมาชิก, CLI) | บทสนทนา คำสั่งของ agent ความจำที่ใส่ในคำสั่ง ผลของเครื่องมือ และไฟล์ที่โมเดลต้องอ่าน | ทุกครั้งที่ agent ตอบ รวมงานเบื้องหลัง (สรุป ความจำ) |
| `models.dev` | คำขอรายการโมเดล (ไม่มีบทสนทนา) | เมื่ออ่านรายการโมเดล |
| บริการค้นหา: DuckDuckGo, Nominatim (OpenStreetMap) และตัวที่คุณใส่คีย์หรือเพิ่มเองใน Hub → บริการค้นเว็บ (Serper, Brave, Exa, Tavily, SerpApi, SearchApi, Bright Data, DataForSEO) | คำค้น กับประเทศและภาษา | เมื่อ agent ใช้เครื่องมือค้น |
| `tile.openstreetmap.org` (OpenStreetMap) | ตำแหน่งของแผนที่ที่จะวาด (เลขแผ่นแผนที่) จากเซิร์ฟเวอร์ของคุณ ไม่ใช่จากเครื่องที่เปิดแชต | เมื่อการ์ดแสดงแผนที่ เซิร์ฟเวอร์เปลี่ยนไปใช้บริการอื่นหรือปิดได้ (`MIMI_MAP_TILE_URL`, `MIMI_MAP_SEARCH_URL`) |
| OpenWeather | ตำแหน่งหรือชื่อเมือง | เมื่อใช้เครื่องมืออากาศ |
| บริการที่คุณเชื่อม: Google, Microsoft, เมล, connector, MCP server, custom tool | ตามคำสั่งที่เรียก | เมื่อ agent หรือ workflow เรียก |
| เว็บไซต์ | คำขอจากเบราว์เซอร์ของ agent และ `web_fetch` | เมื่อ agent เปิดหน้า |
| **Telegram / Slack** (ช่องแชต) | คำตอบของ agent ในข้อความที่มาจากช่องนั้น และชื่อเครื่องมือที่รออนุญาต | เฉพาะช่องที่คุณเชื่อม · ผู้ให้บริการแชตเห็นข้อความ |
| บริการ push: Web Push, Firebase, Apple, Windows | ตามค่าเริ่มต้น push ของแอป native **ไม่มีเนื้อหาข้อความ** (`MIMI_NATIVE_PUSH_CONTENT=full` จึงส่งหัวข้อและเนื้อหา) | เมื่อเปิดการแจ้งเตือน |
| push relay ของ accounts gateway (`MIMI_PUSH_RELAY_URL`) | การแจ้งเตือนที่จะส่งต่อไปบริการ push | เฉพาะเมื่อตั้งค่าไว้ |
| Cloudflare (อุโมงค์) | ทราฟฟิกระหว่างอุปกรณ์กับเซิร์ฟเวอร์ผ่านเครือข่ายของ Cloudflare | เมื่อคุณเปิดอุโมงค์ |
| GitHub | คำขอตรวจรุ่นใหม่ของแอป desktop | เมื่อแอปตรวจอัปเดต |
| catalog แพ็กภายนอก (`MIMI_PACK_CATALOG_URL`) | คำขอดาวน์โหลด | เฉพาะเมื่อตั้งค่าไว้ |
| npm | ดาวน์โหลดส่วนประกอบ CLI ที่คุณกดติดตั้ง | เมื่อกดติดตั้ง |

ตารางนี้อาจไม่ครบทุกปลายทาง: เครื่องมือ workflow และ connector ที่คุณเพิ่มเองส่งข้อมูลไปที่ที่คุณกำหนด
The list may not be complete: tools, workflows and connectors you add send data wherever you point them.

ผู้ให้บริการแต่ละรายใช้ข้อมูลตามเงื่อนไขของเขาเอง / Each service handles data under its own terms.

## ลบข้อมูล / Deleting data

- ลบ agent: ลบไฟล์ของ agent, workflow, การอนุญาตที่ให้ไว้ ถอดออกจากแชต (แชตที่ไม่เหลือสมาชิกถูกลบ) และลบโปรไฟล์
  เบราว์เซอร์ของมัน (ถ้าเครื่องที่มีเบราว์เซอร์ต่ออยู่ ถ้าไม่ต่อ Mimi จะแจ้ง) · **ยังไม่ได้ตรวจว่าข้อความและไฟล์เก่าทุกชิ้น
  ถูกลบออกจากฐานข้อมูลและดิสก์** ถ้าต้องการให้หายแน่นอน ใช้ "ลบทั้งหมด"
  Whether every past message and file leaves the database and disk has not been verified.
- ลบ skill: ลบประวัติรุ่นด้วย
- ลบทั้งหมด: ลบโฟลเดอร์ผู้ใช้ โฟลเดอร์สำรอง และโปรไฟล์เบราว์เซอร์ (`~/.mimi/`)
- สำเนาสำหรับย้อนกลับ: กด "ลบสำเนาที่เก็บไว้" ในกล่องไฟล์ที่แก้ (ลบสำรองก่อนย้อนกลับด้วย) หรือลบโฟลเดอร์
  `%APPDATA%\Mimi\undo`
- ข้อมูลที่ส่งไปผู้ให้บริการภายนอกแล้ว ต้องลบที่ผู้ให้บริการนั้น
