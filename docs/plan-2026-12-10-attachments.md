# แผนแก้ไฟล์แนบ (2026-12-10)

ขอบเขต: Windows app เป็นหลัก (`apps/windows`) + core (`packages/core`) + web (`packages/ui/app.js`) ที่ใช้ลิมิตเดียวกัน
สถานะ: **แผนเท่านั้น ยังไม่ได้แก้โค้ด** — ข้อที่ "เดา" ติดป้ายไว้ ต้องวัด/ทดสอบก่อนแก้

---

## 1. flow ปัจจุบัน (อ่านจากโค้ดจริง)

```
Ctrl+V / ลากวาง / ปุ่ม 📎 / โฟลเดอร์ / mic
   │
   ▼
ChatView.Composer.cs  OnComposerPaste        (paste: StorageItems หรือ Bitmap ที่ไม่มี Text)
ChatView.xaml.cs      AttachFiles/OnDrop/AttachFolder/OnMic
   │
   ▼
ChatView.Pictures.cs  UploadAll
   ├─ ไฟล์ทั่วไป  → ViewModel.Attach() อัปโหลดทันที (ไม่มี review)
   └─ รูป        → SendPictures(): เปิด ContentDialog (modal) มีพรีวิว + ติ๊ก + ช่อง caption ต่อรูป
                    กด "แนบ" → อัปโหลดทีละรูป (await ต่อกัน) พร้อมส่ง caption ไปใน header X-Mimi-Caption
   │
   ▼
ChatViewModel.Attach → MimiApi.Upload → POST /api/upload  (core: http-api.ts → AttachmentStore.save)
   │ caption ถูกเก็บ "ตอนอัปโหลด" ลงคอลัมน์ attachments.caption (≤ 500 ตัว)
   ▼
ChatViewModel.Staged (ObservableCollection<AttachmentView>)
   │ แสดงใน ChatView.xaml:321 เป็น "ปุ่มชื่อไฟล์ + ✕" เรียงแนวนอน — ไม่มีรูป ไม่มี caption
   ▼
Send → chat-send { attachments: [id…] } (core จำกัด 100 ไฟล์/ข้อความ — MAX_CHAT_ATTACHMENTS)
   ▼
agent-loop: ส่งให้โมเดลเป็น "ไบต์" เฉพาะรูป 6 ใบล่าสุด + PDF 3 ไฟล์ล่าสุด (รวม ≤ 20 MB)
            ที่เหลือโมเดลเห็นเป็นข้อความที่ vision model อ่านไว้ (<attachment><caption>…</caption>…)
```

## 2. ไล่ทีละข้อที่ผู้ใช้แจ้ง

### ข้อ 1 — วางรูปแล้วเด้ง caption ทันที (ไม่ควร)
**สาเหตุ (ยืนยันจากโค้ด):** `OnComposerPaste` → `SendPictures` เปิด `ContentDialog` ทุกครั้งที่วางรูป และโฟกัสช่อง caption อัตโนมัติ (`ChatView.Pictures.cs:92`).
ออกแบบให้ "caption = ขั้นบังคับก่อนแนบ" ทั้งที่ควรเป็น "ขั้นเสริมหลังแนบ".

**ที่แก้:** วางรูป → เข้า `Staged` ทันที (ไม่มี dialog, ไม่ขโมยโฟกัสจากช่องพิมพ์).
Caption แก้ได้โดย **คลิกที่รูปใน staged strip** (ตามที่ผู้ใช้ขอสำหรับ desktop) → เปิด viewer เล็ก ๆ (flyout/ dialog เดียว) มีรูปใหญ่ + ช่อง caption + ปุ่มลบ.
ปุ่ม 📎 / ลากวางไฟล์รูป: ใช้พฤติกรรมเดียวกัน (ไม่มี dialog) — ผู้ใช้ไม่ได้ร้องว่าต้องการ review ก่อน.

### ข้อ 2 — ใส่ caption แล้ว app กระตุกมาก
**ยังไม่รู้สาเหตุแน่ชัด — ห้ามเดาแล้วแก้ ต้องวัดก่อน.** ผู้ต้องสงสัย เรียงตามความน่าจะเป็น:
1. `BitmapImage` ของพรีวิวถูก decode **เต็มความละเอียด** (ไม่ตั้ง `DecodePixelWidth/Height`) — screenshot 4K = ~33 MB ต่อรูป และ `Image` ใน dialog ถูก re-measure ทุกครั้งที่ TextBox ข้างล่างเปลี่ยนความสูง (`AcceptsReturn` + `TextWrapping`) (`ChatView.Pictures.cs:62-70`).
2. `ContentDialog` ของ WinUI 3 วาด overlay ทับทั้งหน้าต่าง; บนเครื่องที่ GPU ช้า/จอใหญ่ การพิมพ์ใน dialog อาจกระตุกทั้งหน้า (ยังไม่ได้ลองเทียบ).
3. ไบต์รูปถูกคัดลอกหลายรอบ (`buffer.ToArray()`, `AsBuffer()`, `MemoryStream`) — เสียเวลาแต่ไม่น่าทำให้ "พิมพ์กระตุก".
4. Thai IME composition ใน TextBox ที่ถูกห่อด้วย ScrollViewer ใน dialog (ปัญหาเดียวกับที่เคยเจอใน Composer — ดู comment ที่ `ChatView.Composer.cs:42`).

**แผนวัด (ทำก่อนแก้):** วาง screenshot 4K, พิมพ์ caption ไทย 50 ตัว, จับด้วย PerfView/`DispatcherQueue` frame time หรือ Stopwatch ที่ `TextChanged`; ลองสลับทีละตัวแปร: (a) ตั้ง `DecodePixelHeight=320` (b) เอารูปออกจาก dialog (c) ใช้ flyout แทน dialog. มีฐานวัดเดิม `docs/perf-baseline-2026-12-09.md` ให้เทียบ.
**ข้อ 1 ที่แก้แล้วทำให้ปัญหานี้หายไปส่วนใหญ่ (ไม่มี dialog กลางทางวาง)** แต่ viewer ใหม่ต้องไม่กระตุกเหมือนกัน → ใช้ thumbnail decode เล็กใน strip และ decode ใหญ่เฉพาะตอนเปิด viewer, ช่อง caption `MaxLength=500` (ให้ตรงกับ core — ตอนนี้ UI ให้พิมพ์ 1000 แล้ว core ตัดเงียบ ๆ ที่ 500).

### ข้อ 3 — รูปที่แนบไม่โชว์ใน input
**สาเหตุ (ยืนยัน):** strip ที่ `ChatView.xaml:321-335` แสดงแค่ `Name` กับ ✕ — ไม่มี thumbnail, ไม่มีสถานะอัปโหลด, ไม่มี caption, ไม่เลื่อนแนวนอน (ล้นเมื่อไฟล์เยอะ), คลิก = **ลบ** (ไม่ใช่ดู).
ชื่อที่วางจากคลิปบอร์ดเป็น `pasted-20261210-101530.png` จึงแยกไม่ออกว่าเป็นรูปไหน.

**ที่แก้:** staged strip แบบการ์ด thumbnail:
- ช่อง ~72×72 รูปย่อ (ใช้ไบต์ในเครื่องโชว์ทันทีตั้งแต่ก่อนอัปโหลดเสร็จ → ไม่ต้องรอ network ช้า), มีวงหมุน/แถบความคืบหน้าระหว่างอัปโหลด, ไอคอน ⚠ + ปุ่มลองใหม่เมื่อพลาด
- มุมบนขวา ✕ ลบ; **คลิกที่การ์ด = เปิด viewer + แก้ caption**; ถ้ามี caption แล้วมีจุด/ไอคอนบอก
- ไฟล์ที่ไม่ใช่รูป: การ์ดไอคอน + ชื่อ + ขนาด (PDF บอกจำนวนหน้าไม่ได้ในเครื่อง — ข้าม)
- เลื่อนแนวนอนได้ (`ScrollViewer`) หรือ wrap 2 แถว; ตัวนับ "n ไฟล์ · x MB"
- เปลี่ยนชนิดข้อมูล: `Staged` ถือ `AttachmentView` (มาจาก server หลังอัปโหลด) — ต้องมี view-model ชั้นบางสำหรับสถานะ "กำลังอัปโหลด" ที่มีไบต์/thumbnail ในเครื่อง

### ข้อ 4 — ทำไมจำกัดจำนวนรูป / PDF 20 หน้า
พบลิมิตจริงหลายชั้น ซึ่ง**ขัดกันเอง** และบางอันเงียบ:

| ลิมิต | ที่ | ผลกับผู้ใช้ | ข้อเสนอ |
|---|---|---|---|
| 100 ไฟล์/ข้อความ | core `MAX_CHAT_ATTACHMENTS` (เกิน = error) | ไม่น่าโดนจริง | **เปลี่ยนเป็น 20 ตามคำตัดสิน §5** |
| **20 ไฟล์/ข้อความ** | web `app.js:2743,3430,3595` + Windows `FolderFiles.PerMessage` (ที่มาคือ "ค่าเก่า 20" ที่ core เลิกใช้แล้วแต่ UI ไม่ตาม) | เลือกเกิน 20 ถูกบล็อก ทั้งที่ core รับ 100 | ~~ยกเป็น 100~~ → **คง 20 และให้ core บังคับ 20 ด้วย** (§5 ข้อ 3); ดึงค่าเดียวจาก handshake แทนฮาร์ดโค้ดซ้ำ 3 ที่ |
| **รูป 6 ใบล่าสุด** ที่โมเดล "เห็นจริง" | core `agent-loop.ts:142 MAX_PROMPT_IMAGES = 6` | แนบ 10 รูป โมเดลเห็นเป็นภาพแค่ 6 รูปสุดท้าย รูปที่เหลือเป็นแค่ข้อความที่ vision model อ่านไว้ — **ผู้ใช้ไม่รู้** | ดูข้อเสนอด้านล่าง + แจ้งผู้ใช้ให้เห็น |
| PDF 3 ไฟล์ล่าสุด รวม ≤ 20 MB | `agent-loop.ts:144`, `attachments.ts:311` | เหมือนข้างบน | ดูด้านล่าง |
| ไฟล์ละ 25 MB | `MAX_ATTACHMENT_BYTES` | ปกติ | คงไว้ (วางรูปจากคลิปบอร์ดยังไม่เช็ก — เพิ่มเช็ก) |
| ข้อความรวมจากไฟล์ 120,000 ตัวอักษร (ต่อไฟล์ ≤ 60,000) | `attachments.ts:66-68,336` | เอกสารยาวถูกตัดพร้อมข้อความ `[file cut here]` | บอกผู้ใช้ตอนตัด |

**"PDF 20 หน้า" — ค้นทั้ง repo แล้ว ไม่พบลิมิตจำนวนหน้าในโค้ดเรา.** มีแต่ตัวเลข 20 ที่ใกล้เคียง: PDF ≤ **20 MB** (งบไบต์), และ 20 ไฟล์. ที่น่าจะเป็นไปได้: (ก) ผู้ใช้เห็นโมเดล/provider จำกัดหน้า (ขึ้นกับ provider — ยังไม่ได้ตรวจ), (ข) ข้อความถูกตัดที่ 60,000 ตัวอักษร ซึ่งเอกสารไทยยาว ๆ ถึงได้ราว 20 หน้า, (ค) อ่านผิดจาก 20 MB.
→ **ต้องถามผู้ใช้/ทดสอบ:** PDF กี่หน้าที่ขึ้นว่า 20 หน้า และข้อความ/ที่ไหนที่เห็น. ผมจะไม่แก้ตัวเลขนี้จนกว่าจะรู้ที่มา.

**ข้อเสนอเรื่อง "รูป 6 / PDF 3" (ผู้ใช้ตัดสินใจ — ดู §5):** ตัวเลขนี้คือค่า token/cost ไม่ใช่ข้อจำกัดเทคนิค. ทางเลือก: (ก) ยกเป็นงบแบบไดนามิก (เช่น รวมไม่เกิน N MB หรือ N รูปต่อ turn) แทนจำนวนตายตัว (ข) ให้ตั้งค่าได้ใน Settings (ค) คงไว้แต่แสดง UI: "โมเดลจะเห็นรูปล่าสุด 6 ใบ" บนการ์ดที่เกินโควต้า (รูปที่ 7+ ของข้อความเดียวกันจะถูกมองข้ามโดยไม่บอก).

### ข้อ 5 — flow การใส่รูปไม่ดี (ภาพรวมปัญหา)
นอกจากข้อ 1–4 ที่พบจากการไล่โค้ด:
1. **dialog ซ้อน/ต่อคิว:** วางรูปสองครั้งติดกัน → `ContentDialog.ShowAsync` ตัวที่สองโยน `COMException` (WinUI อนุญาต dialog เดียว) และ `SendPictures` **ไม่ดักจับ** (ต่างจาก `AttachmentView.ShowPicture`) → รูปที่ 2 หายเงียบ / async void crash.
2. **คัดลอกรูปจากเว็บ/Word ไม่ติด:** `OnComposerPaste` ปล่อยให้เป็นการวางข้อความเมื่อคลิปบอร์ดมี Bitmap **และ** Text (`ChatView.Composer.cs:212`) — รูปที่ copy จากเบราว์เซอร์/Office มักมี HTML+Bitmap ทั้งคู่ → ผู้ใช้ได้ข้อความแทนรูป.
3. **อัปโหลดทีละไฟล์แบบต่อคิว** หลังกด "แนบ" (`await` ใน foreach) และผู้ใช้ไม่เห็นความคืบหน้ารายไฟล์ (มีแค่ `Uploading` boolean). ช้าบนเน็ตช้า (ดู `docs/plan-2026-12-09-slow-network-cancel-resources.md`).
4. **caption ถูกล็อกตอนอัปโหลด** (header `X-Mimi-Caption`) → แก้ caption หลังแนบไม่ได้ ซึ่งขวางการออกแบบข้อ 1.
5. **ลิมิต UI ไม่ตรง core** (20 vs 100) และ `MaxLength` caption ไม่ตรง (1000 vs 500).
6. paste เป็นไฟล์ในคลิปบอร์ด/โฟลเดอร์ใช้ `UploadAll` ที่ **ไม่เช็กจำนวนรวมกับที่แนบค้างอยู่** (เช็กเฉพาะโฟลเดอร์).
7. ไฟล์ที่ใหญ่เกิน 25 MB แจ้งผ่าน `ViewModel.Error` ข้อเดียว — เกินหลายไฟล์ error ทับกันเหลือชื่อสุดท้าย.

---

## 3. งานที่จะทำ (เรียงลำดับ)

**A. core (เล็ก, ทดสอบได้ใน node test)**
- A1. endpoint ตั้ง/แก้ caption หลังอัปโหลด: `PUT /api/upload/<id>/caption` (body `{caption}`) → `AttachmentStore.setCaption(id, text)` (trim, ≤ 500; ปฏิเสธถ้าไฟล์ผูกกับข้อความไปแล้ว `message_id IS NOT NULL`). ไม่ต้อง migration (คอลัมน์มีอยู่แล้ว). เพิ่ม test.
- A2. เปิดเผยลิมิตให้ client (`maxAttachments`, `maxBytes`, `modelImages`, `modelPdfs`) ใน handshake/`/api/limits` เพื่อเลิกฮาร์ดโค้ดซ้ำ.
- A3. (หลังผู้ใช้ตัดสิน §5) ปรับ `MAX_PROMPT_IMAGES/PDFS`; ส่งสัญญาณกลับ client ว่ารูปไหน "โมเดลเห็นเป็นภาพ" / "เห็นเป็นข้อความ".

**B. Windows (หลัก)**
- B1. ถอด `SendPictures` ออกจากทางวาง/แนบ → ไปเข้า `Staged` ทันที; แก้ paste ให้รับ Bitmap+Text (ข้อ 5.2: ถ้ามี Bitmap และ Text เป็นแค่ HTML/ชื่อไฟล์ → ถือเป็นรูป; ถ้าข้อความจริง → วางข้อความ).
- B2. staged strip การ์ด thumbnail + สถานะอัปโหลด + ลองใหม่ + เลื่อนแนวนอน (ข้อ 3). thumbnail decode เล็ก (`DecodePixelHeight`).
- B3. viewer/แก้ caption: คลิกการ์ด → รูปใหญ่ + ช่อง caption + ลบ; caption บันทึกผ่าน A1 (debounce ตอนปิด ไม่ยิงทุกตัวอักษร).
- B4. อัปโหลดแบบขนาน 3 ไฟล์ + ดักทุก exception ของ dialog + เช็กจำนวนรวม/ขนาดรวม.
- B5. ยก `FolderFiles.PerMessage` เป็นค่าจาก A2 (แก้ test ที่อ้าง `PerMessage - 1` ใน `ChatPageTests.cs`).
- B6. สตริง en/th ใหม่ (`CatalogGuard` บังคับให้ครบทั้งสองภาษา).
- B7. วัด perf ข้อ 2 ก่อน/หลัง แล้วบันทึกตัวเลข.

**C. web (`packages/ui/app.js`)** — แค่ลิมิต 20 → ค่าจาก A2 (3 จุด) และ MaxLength caption. flow การ review แบบ Telegram ของ web ผู้ใช้ไม่ได้ติ — ไม่แตะ.

**D. macOS/Android** — มีลิมิต/caption ของตัวเอง (`ChatScreen.swift`, android) ยังไม่ได้ไล่; ไม่รวมในรอบนี้ นอกจากรับ A2.

## 4. ทดสอบ
- core: test A1 (แก้ได้/แก้ไม่ได้หลังส่ง/ตัด 500/ไม่มีไฟล์)
- Windows: unit test ตรรกะ paste-classifier + staged view-model (สถานะ, ลองใหม่, จำนวนรวม); ไม่มี UI test → ตรวจด้วยแอปจริงตามวิธีใน memory "Windows UI look": วาง screenshot, วางซ้ำ 3 ครั้งติด, copy รูปจากเบราว์เซอร์, แนบ 25 ไฟล์, พิมพ์ caption ไทย, ตัดเน็ต.
- ตรวจจริงกับโมเดล: แนบ 8 รูป ถามว่าเห็นกี่รูป (ยืนยันลิมิต 6); PDF ยาว 40 หน้า ถามหน้าสุดท้าย (ยืนยัน/หักล้าง "20 หน้า").

## 5. คำตัดสินของเจ้าของ (2026-12-10) — มีผลเหนือข้อเสนอด้านบนทุกจุดที่ขัดกัน

1. **PDF:** เจ้าของเคยทดลองแล้ว โมเดลอ่านได้ 20 หน้าเสมอ → ถือเป็นลิมิตจริง **คง 20 หน้าต่อ turn** (ไม่ต้องไล่หาที่มา).
2. **แชต: 20 รูปต่อ turn (จาก 6) และ PDF 20 หน้า — เกินแล้ว "แจ้งผู้ใช้"**. **Workspace (Code session): ไม่จำกัด** — ยืนยันจากโค้ด: ปุ่ม "+" ของ Workspace (`Workspace.ChatMenu.cs:122`) ไม่อัปโหลด แค่ใส่ path เต็มลงข้อความให้ agent อ่านจากดิสก์เอง จึงไม่ผ่านลิมิตของแชตอยู่แล้ว → **ไม่ต้องแก้ฝั่ง Workspace** (ยกเว้นถ้าอยากให้วางรูปใน Workspace composer ได้ ซึ่งยังไม่มีและไม่อยู่ในรอบนี้).
3. **20 ไฟล์ต่อ turn คือเพดานจริง** (ไม่ใช่ 100): เจ้าของตั้งใจ drop ลงมาที่ 20 → **ไม่ต้องยกลิมิต UI เป็น 100**; กลับกัน ให้ core บังคับ 20 ด้วย (ลด `MAX_CHAT_ATTACHMENTS` 100 → 20, แก้ `api-contract.md:67`) เพื่อให้ UI/core/ลิมิตโมเดลเป็นตัวเลขเดียวกัน และเลิกมี "แนบ 100 แต่โมเดลเห็น 6". ค่าเดียวนี้ส่งให้ client ผ่าน A2.
4. **ทุกทางเข้า (คัดลอกวาง / ลากวาง / เลือกจาก Explorer) เข้า input ทันที ไม่มี dialog** — รวมปุ่ม 📎 และโฟลเดอร์.

### ผลต่อแผน §3 (ที่แก้)
- **ตัด A2 "ยก 100" ออก** → A2 = เปิดเผย `maxAttachments=20`, `modelImages=20`, `modelPdfPages=20`, `maxBytes` ให้ client.
- **A3 กำหนดแล้ว:** `MAX_PROMPT_IMAGES` 6 → 20; PDF: นับหน้าและ **ส่งสัญญาณกลับ** ว่าไฟล์/หน้าไหนเกิน 20 ("โมเดลอ่านถึงหน้า 20") แสดงบนการ์ดใน staged strip (ก่อนส่ง) และใต้ข้อความที่ส่งแล้ว.
  - การนับหน้า PDF: ใน repo **ไม่มี library อ่าน PDF** (`pdfkit` เขียนอย่างเดียว). ตัวเลือก: (ก) เพิ่ม dependency `pdf-lib`/`unpdf` นับหน้า (แม่น, ต้องขออนุมัติเพิ่ม dependency) (ข) นับ `/Type /Page` ด้วย regex (ไม่ต้องมี dependency แต่พลาดกับ PDF ที่ใช้ object stream) → **เสนอ (ก)**; เป็นเรื่องตัดสินใจเรื่อง dependency ด้านล่าง.
  - ควรตัด PDF ให้เหลือ 20 หน้าก่อนส่งโมเดลเองหรือไม่ (แทนปล่อยให้ provider ตัด) — ถ้าใช้ `pdf-lib` ทำได้ถูก ๆ และพฤติกรรมตรงกับที่แจ้งผู้ใช้เสมอ; ถ้าไม่ตัดเอง การแจ้ง "หน้า 21+ ไม่ถูกอ่าน" อิงที่เจ้าของทดสอบมา ไม่ใช่สิ่งที่เรารับประกัน.
  - รูป 21+ ใน turn เดียว: เพราะ core รับแค่ 20 ไฟล์/ข้อความ รูปเกินจะถูกบล็อกที่ strip ตั้งแต่ต้น (แจ้ง "แนบได้สูงสุด 20 ไฟล์ ส่งชุดนี้ก่อน") — จึงเหลือเคสเดียวที่รูปเกินโควต้าโมเดล: แชตที่มีรูปจากข้อความก่อน ๆ รวมกันเกิน 20 (โมเดลได้ 20 ใบล่าสุด) → แจ้งในข้อความที่ได้รับผลกระทบ.
- **B1 ขยาย:** ปุ่ม 📎, ลากวาง, โฟลเดอร์ ไม่เปิด dialog (ตาม §5.4). `SendPicture` จากหน้า Workspace drawing ("ส่งไปแชต") ก็ใช้ทางเดียวกัน (เข้า `Staged`; caption แก้ทีหลังได้).
- **B5 แก้:** `FolderFiles.PerMessage = 20` **คงไว้ถูกแล้ว** — แค่ให้อ่านจาก A2 แทนค่าตายตัว และ `UploadAll` ต้องเช็ก "20 − ที่แนบค้างอยู่" ทุกทางเข้า ไม่ใช่เฉพาะโฟลเดอร์ (ข้อ 5.6) แล้วแจ้งจำนวนที่ข้าม.
- **C (web):** ลิมิต 20 ใน `app.js` คงไว้ถูกแล้ว; ไม่ต้องแก้ตัวเลข.

### เรื่อง dependency — **เจ้าของอนุมัติแล้ว: เพิ่ม `pdf-lib` ใน `packages/core`** (นับหน้า + ตัดเหลือ 20 หน้า ตามที่เสนอ)
`pdf-lib@^1.17.1` อยู่ใน lockfile อยู่แล้ว (เป็น dependency ของ `pc-agent`) → `npm install pdf-lib@^1.17.1 -w @mimi/core` ไม่ดึงของใหม่มาก.

---

## 6. รายละเอียดสำหรับ agent ที่รับไปทำ (handoff)

> สถานะโค้ด: **ยังไม่มีการแก้ใด ๆ** (ผมเริ่มแก้ไปนิดเดียวโดยเข้าใจผิดว่าให้ลงมือ แล้วย้อนกลับหมดแล้ว: ลบ migration/ไฟล์ที่สร้าง, คืน `db.ts` กับ `code-sessions.test.ts`, ถอน `pdf-lib` จาก `packages/core/package.json` — ตรวจแล้วไม่เหลือร่อง).
> repo นี้ไม่ใช่ git → ตรวจ diff ไม่ได้; ก่อนเริ่มให้ตรวจว่า `packages/core/package.json` ยังไม่มี `pdf-lib` และ `db/` ยังจบที่ `038-code-folders-queue.sql`.
> ต้องทำตามกฎเดิมของเจ้าของ: ห้าม deploy, ห้าม commit/push ถ้าไม่สั่ง, migration ใหม่ต้องมี test บน DB ที่มีข้อมูลจริง (0.10.1 เคยล่มเพราะ migration).

### 6.1 core (`packages/core/src`) — ทำก่อน ทดสอบด้วย node test ได้
1. **ลิมิต:** `chat/attachments.ts:63` `MAX_CHAT_ATTACHMENTS` 100 → **20** (แก้ comment ที่บอกว่า "cap of 20 silently dropped" ให้ตรงความจริง: ตอนนี้ error ชัดเจน ไม่ตัดเงียบ). แก้ test `test/chat-server.test.ts:582-583` (101 → 21 ไฟล์, `/at most 20 files/`) และ `docs/native/api-contract.md:67`.
2. `loop/agent-loop.ts:142` `MAX_PROMPT_IMAGES` 6 → **20** (ใส่คำอธิบายว่ามาจากเพดานต่อ turn ของเจ้าของ); `MAX_PROMPT_PDFS = 3` คงเดิม (เจ้าของไม่ได้สั่งเปลี่ยน — 20 คือ "หน้าต่อไฟล์"). ตรวจ test เดิมที่อ้างเลข 6 (`test/chat-media.test.ts` ฯลฯ).
3. **migration `db/039-attachment-pages.sql`:** `ALTER TABLE attachments ADD COLUMN pages INTEGER;` (NULL = ไม่ใช่ PDF / นับไม่ได้) → ลงทะเบียนใน `MIGRATIONS` (`db/db.ts`) และแก้ `test/code-sessions.test.ts:125` (`names.at(-1)`) เป็นไฟล์ใหม่. เพิ่ม test: DB เก่า (user_version 38 + แถว attachments จริง) ขึ้น 39 ได้โดยแถวเดิมไม่หาย.
4. **ไฟล์ใหม่ `chat/pdf-pages.ts`:** `MAX_MODEL_PDF_PAGES = 20`, `pdfPageCount(data): Promise<number|undefined>` และ `pdfFirstPages(data, n=20): Promise<Buffer|undefined>` (`PDFDocument.load(data, {ignoreEncryption:true, updateMetadata:false, throwOnInvalidObject:false})`; `copyPages` หน้า 0..n-1; คืน undefined ถ้าหน้า ≤ n หรืออ่านไม่ได้ — ห้ามโยน exception ทำให้อัปโหลดล้ม).
5. **`AttachmentStore`:**
   - `Attachment`/`AttachmentRow`/`toAttachment` เพิ่ม `pages: number | null`; `save()` รับ `pages?` (อัปโหลดเสร็จแล้วเรียกนับก่อน save — ที่ handler ของ `/api/upload` ซึ่งเป็น async อยู่แล้ว).
   - ถ้า PDF > 20 หน้า: เก็บ **สำเนาตัดเหลือ 20 หน้า** ข้างไฟล์จริงชื่อ `<id>.first20` (ไฟล์เดิมเต็มครบ ดาวน์โหลดได้เหมือนเดิม). เหตุผลที่เก็บเป็นไฟล์: `promptFiles()` เป็น sync และถูกเรียกทุก turn — ไม่ควรตัดซ้ำ.
   - `readForModel(id)`: คืนไบต์ `<id>.first20` ถ้ามี ไม่งั้นไบต์ปกติ. ใช้ใน `promptFiles()` (ตรงที่ `this.read(attachment.id)` ของ PDF) และใน `readAttachment()` (ที่ส่งให้ vision model อ่านเป็นข้อความ; `data` ของ PDF) และ `core.ts` `readMedia` path ของ `addKnowledge` **ไม่ต้องตัด** (knowledge base คือเอกสารที่ผู้ใช้ตั้งใจเก็บ — ยืนยันกับเจ้าของถ้าสงสัย).
   - `expireOlderThan()` ต้อง unlink `<id>.first20` ด้วย; `clone()` ต้องคัดลอก `.first20` และ `pages`; `filePath()` regex `^[0-9a-f-]{36}$` ห้ามให้ client ขอ `.first20` ได้.
   - `setCaption(id, text)`: trim, ตัด 500 (เหมือน `save`), คืน `Attachment | undefined`; **ปฏิเสธถ้าไฟล์ผูกกับข้อความแล้ว** (`message_id IS NOT NULL` → 409) เพราะ caption ถูกส่งให้โมเดลไปแล้ว.
6. `renderAttachment()`: ถ้า `pages > 20` ใส่ `pages="43" read_pages="1-20"` ใน tag `<attachment>` เพื่อให้โมเดลรู้ว่าไม่ได้เห็นทั้งเล่ม (เพิ่มเฉพาะกรณีเกิน → ไม่กระทบ test เดิมที่เทียบสตริง).
7. **HTTP (`server/http-api.ts`)** — โครงเป็น if/else-if chain ที่ `resource === 'upload'`:
   - `GET /api/upload` → `{ maxFiles: 20, maxBytes: 26214400, modelImages: 20, modelPdfPages: 20 }` (ค่าจาก const ที่ export ไม่ฮาร์ดโค้ดซ้ำ).
   - `PUT /api/upload/<id>/caption` body JSON `{caption}` → `setCaption` → คืน `AttachmentView`; 404 ถ้าไม่มี id, 409 ถ้าผูกข้อความแล้ว. ใช้ `readJson`.
   - `toAttachmentView()` และ `packages/shared/src/protocol.ts` `AttachmentView`: เพิ่ม `pages?: number` — **ใส่เฉพาะเมื่อมีค่า** (`...(pages ? { pages } : {})`) เพื่อไม่ให้ test/ไคลเอนต์ที่เทียบ object ตรง ๆ พัง (Swift/Kotlin/C# ไม่ควรต้องแก้).
8. **tests ใหม่ (node):** `setCaption` (ปกติ / ตัด 500 / ผูกข้อความแล้ว = ปฏิเสธ / id ไม่มี); PDF 30 หน้าสร้างด้วย `pdf-lib` ใน test → `pages=30`, มี `.first20`, `readForModel` ได้ 20 หน้า, ไฟล์เต็มยังครบ; PDF 5 หน้าไม่มี `.first20`; PDF เสีย/เข้ารหัส → `pages` ว่าง อัปโหลดสำเร็จ; `expireOlderThan` ลบ `.first20`; `clone`; `GET /api/upload` ตรงค่าคงที่; `chat-send` 21 ไฟล์ = error; `promptFiles` ส่งรูปได้ 20 ใบ (ไม่ใช่ 6).

### 6.2 Windows (`apps/windows/src`) — หลัง core
ไฟล์หลัก: `Mimi.App/Views/ChatView.Pictures.cs`, `ChatView.Composer.cs` (`OnComposerPaste`), `ChatView.xaml` (strip ที่บรรทัด ~321), `ChatView.xaml.cs` (`AttachFiles/AttachFolder/OnDrop/OnUnstage`), `Mimi.Core/ViewModels/ChatViewModel.cs` (`Attach`, `Staged`, `Unstage`), `Mimi.Core/Net/MimiApi.cs` (`Upload` ~บรรทัด 111), `Mimi.Core/Chat/FolderFiles.cs`, `Mimi.Core/Protocol/Models.cs` (`AttachmentView` เพิ่ม `Pages`), `Mimi.Core/Strings/{en,th}.json` (`CatalogGuard` บังคับให้ครบสองภาษา).
1. **ถอด dialog:** `SendPictures` ไม่ถูกเรียกจากทางวาง/แนบ/ลาก/โฟลเดอร์/Explorer อีก — ทุกทางเรียก `ViewModel.Attach()` โดยตรง. เก็บ `SendPicture(png, name)` (จาก drawing ของ Workspace) ให้เข้า `Staged` ทางเดียวกัน. ลบโค้ด dialog ที่ไม่ใช้แล้ว.
2. **paste:** ถ้าคลิปบอร์ดมี `Bitmap` → ถือเป็นรูป **แม้มี Text ด้วย** เมื่อ Text เป็นแค่ HTML/ชื่อไฟล์/URL ของรูป (รูปที่ copy จากเบราว์เซอร์/Word); ถ้ามีข้อความจริง (มีหลายคำ/ขึ้นบรรทัด และไม่ใช่ HTML-img) → วางข้อความตามเดิม. แยกตรรกะนี้เป็น static method ใน `Mimi.Core` เพื่อ unit test ได้. ดัก exception ทั้งหมดของทางนี้ (ปัจจุบัน `async void`).
3. **เช็กจำนวนทุกทางเข้า** ใน `UploadAll`: `room = maxFiles − Staged.Count − กำลังอัปโหลด`; เกิน → รับเท่าที่ได้ + แจ้งจำนวนที่ข้าม ("แนบได้สูงสุด 20 ไฟล์ — ส่งชุดนี้ก่อน"). ขนาดเกิน 25 MB รวมเป็นข้อความเดียว (ไม่ให้ error ทับกัน); เช็กขนาดรูปที่วางจากคลิปบอร์ดด้วย. `FolderFiles.PerMessage` อ่านจาก `GET /api/upload` (ค่าตั้งต้น 20 ถ้าเรียกไม่ได้).
4. **staged strip = การ์ดรูปย่อ** (แทนปุ่มชื่อ+✕): รูปย่อ ~72×72 decode เล็ก (`DecodePixelHeight`) จากไบต์ในเครื่องทันที (ไม่รอ network); สถานะ กำลังอัปโหลด/พลาด+ลองใหม่; ✕ ลบ; จุดบอกว่ามี caption; ไฟล์อื่น = ไอคอน+ชื่อ+ขนาด; PDF > 20 หน้า = ป้ายเตือน "โมเดลอ่านหน้า 1–20"; เลื่อนแนวนอนได้; ตัวนับ "n/20 ไฟล์". ต้องมี view-model ชั้นบางสำหรับไฟล์ที่ "ยังอัปโหลดไม่เสร็จ" (ถือไบต์/thumbnail ในเครื่อง) — `Staged` ปัจจุบันถือ `AttachmentView` ที่มาจาก server เท่านั้น. ระวัง `CanSend`/`Uploading` เดิมและ `unsent` (ไฟล์ที่ค้างในแชตอื่น, `ChatViewModel.cs:1348`).
5. **คลิกการ์ด = viewer + caption:** รูปใหญ่ (decode ใหญ่เฉพาะตอนเปิด) + `TextBox` caption `MaxLength=500` + ลบ; บันทึกด้วย `PUT /api/upload/<id>/caption` ตอนปิด/เสียโฟกัส (ไม่ยิงทุกตัวอักษร); ถ้ายังอัปโหลดไม่เสร็จให้รอ id แล้วค่อยบันทึก. **ห้ามกระตุก:** ดูข้อ 7.
6. **อัปโหลดขนาน 3 ไฟล์**; ปุ่มส่งรอให้เสร็จ (พฤติกรรมเดิม).
7. **วัดอาการกระตุกก่อน/หลัง** (ข้อ 2 ของผู้ใช้ — สาเหตุยังไม่ยืนยัน): ใช้ screenshot 4K + พิมพ์ caption ไทย 50 ตัวใน viewer ใหม่ เทียบกับ dialog เดิมก่อนถอด; บันทึกตัวเลขลง `docs/perf-baseline-*`. ถ้า viewer ใหม่ยังกระตุก ลองตามลำดับ: thumbnail decode เล็ก → ไม่ใส่รูปใหญ่ใน tree เดียวกับ TextBox → ใช้ Flyout แทน ContentDialog.
8. **tests (xunit, `apps/windows/tests/Mimi.Core.Tests`):** paste-classifier; `UploadAll` room/ข้ามไฟล์เกิน; staged view-model (สถานะ, ลองใหม่, ลบระหว่างอัปโหลด, ข้ามแชต); แก้ `ChatPageTests.cs:50` ให้ใช้ค่า limit; string catalog th/en ครบ.
9. UI ไม่มี UI test → ตรวจในแอปจริง: วาง screenshot / วางซ้ำ 3 ครั้งติด / copy รูปจากเบราว์เซอร์ / ลากจาก Explorer / แนบ 25 ไฟล์ (ต้องเห็นข้อความเกินลิมิต) / PDF 40 หน้า (ต้องเห็นป้ายเตือน) / พิมพ์ caption ไทย / ตัดเน็ตระหว่างอัปโหลด / สลับแชตระหว่างอัปโหลด.

### 6.3 ไม่ทำในรอบนี้
Workspace (Code session) ไม่แตะ (path ลงข้อความ ไม่จำกัดอยู่แล้ว); web `app.js` ลิมิต 20 ถูกอยู่แล้ว (แค่ `MaxLength` caption 500 ถ้าไม่ตรง — ตรวจ); macOS/Android; การวางรูปใน Workspace composer; deploy/commit/push.

### 6.4 ลำดับและการตรวจรับ
core (6.1) → รัน `node --test` ชุด chat-media/chat-server/code-sessions/attachments + typecheck → Windows (6.2) → `dotnet build` + `dotnet test` → ตรวจในแอปจริงตามข้อ 9. ตรวจรับ = ผู้ใช้วางรูปแล้วเห็นรูปย่อใน input ทันที ไม่มี dialog, คลิกรูปแล้วใส่ caption ได้ไม่กระตุก, เกิน 20 มีข้อความบอก, PDF > 20 หน้ามีป้ายเตือน และโมเดลเห็น 20 รูปใน turn เดียว.
