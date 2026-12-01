# License ของ Mimi / Licensing

Copyright (C) 2026 Noobcyborg Studio

Mimi ใช้สัญญาอนุญาตแบบคู่ ผู้ใช้เลือกทางใดทางหนึ่ง
Mimi is dual licensed; you use it under one of the two.

| | |
|---|---|
| **1. Open source** | GNU Affero General Public License **เวอร์ชัน 3 เท่านั้น** (`AGPL-3.0-only`) — ข้อความเต็มใน [`LICENSE`](LICENSE) |
| **2. Commercial** | สัญญาเชิงพาณิชย์จาก Noobcyborg Studio สำหรับผู้ที่ใช้ตามเงื่อนไข AGPL ไม่ได้ — ติดต่อ **sale@noobcyborg.com** |

เอกสารนี้เป็นคำอธิบาย ไม่ใช่ตัวสัญญา ถ้าขัดกับ [`LICENSE`](LICENSE) ให้ถือ `LICENSE`
This page explains; it is not a license. Where it differs from [`LICENSE`](LICENSE), `LICENSE` governs.

## AGPL-3.0-only

Mimi แจกให้โดยไม่มีการรับประกันใด ๆ (ดูข้อ 15 และ 16 ของ `LICENSE`)
Mimi comes with no warranty (sections 15 and 16 of `LICENSE`).

**ข้อ 13 (ใช้ผ่านเครือข่าย):** ถ้าคุณแก้ Mimi แล้วให้คนอื่นใช้ผ่านเครือข่าย ต้องให้คนเหล่านั้นได้ source ของเวอร์ชันที่แก้
ตั้ง `MIMI_SOURCE_URL` ให้ชี้ไปที่ source ของคุณ ค่านี้จะแสดงใน `GET /health` และหน้า Credits ของแอป
ถ้าไม่ตั้ง Mimi จะชี้ไปที่ repo หลัก ซึ่ง**ไม่ใช่** source ของเวอร์ชันที่คุณแก้

**Section 13 (network use):** if you modify Mimi and let others use it over a network, you must offer them the
source of your version. Set `MIMI_SOURCE_URL` to where it is; it is shown by `GET /health` and in the app's
Credits. Without it Mimi points at the main repository, which is **not** the source of your modified version.

## Commercial license

เงื่อนไข ราคา และขอบเขตกำหนดในสัญญาแยกต่างหาก ติดต่อ **sale@noobcyborg.com**
Terms, price and scope are set in a separate written agreement: **sale@noobcyborg.com**.

## สิ่งที่สัญญาอนุญาตของ Mimi ไม่ครอบคลุม / Not covered

สัญญาทั้งสองแบบครอบคลุมเฉพาะส่วนที่ Noobcyborg Studio มีสิทธิ์ให้
Either license covers only what Noobcyborg Studio has the right to license.

- **ส่วนประกอบของบุคคลอื่น** ใช้สัญญาอนุญาตของเจ้าของ: แพ็กเกจ npm ดู [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md) ·
  Node.js ที่แจกไปกับแอปบางรุ่น ดู [`licenses/`](licenses) · Rust crates, NuGet packages และไลบรารี Android
  ดูสัญญาอนุญาตของแต่ละตัว
  **บางตัวไม่ใช่โอเพนซอร์ส** เช่น ส่วนประกอบของ Microsoft ที่แอป Windows ใช้
  Third-party components keep their own licenses, and **some are not open source**.
- **ส่วนที่ผู้ใช้ติดตั้งเองจากในแอป** (CLI ของ agent และส่วนประกอบ "Claude แบบรายเดือน" ซึ่งมี Claude Agent SDK ของ Anthropic ที่เป็น
  proprietary) **Mimi ไม่ได้แจกมาด้วย** ใช้ตามเงื่อนไขของผู้พัฒนาแต่ละราย
  Components you install from inside the app, including Anthropic's proprietary Claude Agent SDK, are **not
  distributed with Mimi**; their makers' terms apply.
- **ฟอนต์ Kanit** ในแอป Windows (`apps/windows/src/Mimi.App/Assets/Fonts/`) เป็นของ The Kanit Project Authors ใช้ภายใต้
  SIL Open Font License 1.1 ([`licenses/Kanit-OFL.txt`](licenses/Kanit-OFL.txt)) ไม่ใช่ AGPL · สี่น้ำหนักถูกรวมเป็นไฟล์เดียว
  โดยไม่แก้ข้อมูลฟอนต์ (`scripts/font-collection.mjs`) · ไฟล์ license อยู่ข้างฟอนต์ในแอปด้วย
  The Kanit font bundled with the Windows app is under the SIL Open Font License 1.1, not the AGPL.
- **ไฟล์ภาพพื้นหลังและเสียง** สร้างด้วยบริการของผู้อื่นซึ่งมีเงื่อนไขของตัวเอง เอกสารนี้ **ไม่ให้สิทธิ์** ในไฟล์เหล่านี้
  ไม่ว่าภายใต้ AGPL หรือสัญญาเชิงพาณิชย์:
  Background images and sounds were made with other providers' services; **no license is granted** for them here:
  - `packages/ui/backgrounds/`, `packages/core/src/server/assets/backgrounds/`
  - `packages/ui/sounds/`, `apps/windows/src/Mimi.App/Assets/chat_*.mp3`
- **ชื่อและโลโก้ของบุคคลอื่น** เป็นของเจ้าของเครื่องหมายนั้น / Third-party names and logos belong to their owners.

## ร่วมพัฒนา / Contributing

การรับโค้ดต้องยอมรับ [`CLA.md`](CLA.md) ก่อน เพื่อให้ Noobcyborg Studio ยังออกสัญญาเชิงพาณิชย์ได้ ดู [`CONTRIBUTING.md`](CONTRIBUTING.md)
Contributions require the [`CLA.md`](CLA.md); see [`CONTRIBUTING.md`](CONTRIBUTING.md).
