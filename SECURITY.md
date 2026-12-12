# Security

## รายงานช่องโหว่ / Reporting a vulnerability

**อย่าเปิด issue หรือ PR สาธารณะสำหรับช่องโหว่** ใช้ปุ่ม **Report a vulnerability** ในแท็บ Security ของ
[repo บน GitHub](https://github.com/Nbcybg/Project-Mimi/security) (รายงานแบบส่วนตัว)

**Please do not open a public issue or pull request for a vulnerability.** Use **Report a vulnerability** on the
repository's Security tab.

บอกให้ครบ: รุ่นหรือ commit, ระบบปฏิบัติการ, ขั้นตอนทำซ้ำ, และผลที่เกิด / Include the version or commit, the
platform, steps to reproduce, and the impact.

โครงการนี้ยังไม่กำหนดเวลาตอบรับ และไม่มีโปรแกรมเงินรางวัล / No response time is promised and there is no bounty.

## รุ่นที่แก้ / Supported versions

แก้เฉพาะรุ่นล่าสุด / Fixes go into the latest release only.

## ขอบเขตที่ Mimi ป้องกัน / What Mimi sets out to enforce

- ใครเรียกเซิร์ฟเวอร์ต้องมีโทเค็นหรือบัญชี (gateway: รหัสผ่าน + 2FA ที่เลือกเปิดได้)
- เครื่องมือเสี่ยงต้องขออนุญาต และ PC agent มีประตูอนุญาตที่สองบนเครื่องของผู้ใช้
- เนื้อหาจากภายนอกอยู่กับ agent ตัวเดียวกับ shell ไม่ได้
- PC agent บังคับโฟลเดอร์ที่อนุญาตของเครื่องตัวเอง เซิร์ฟเวอร์ขยายไม่ได้
- ช่องแชตภายนอก (Telegram / Slack) ฟังเฉพาะผู้ที่จับคู่ด้วยโค้ดในแชตส่วนตัว และอนุญาตเครื่องมือจากช่องนั้นไม่ได้
- skill จาก MCP ต้องได้รับอนุมัติ และทุกไฟล์ถูกตรวจ sha256 กับสิ่งที่อนุมัติ

## สิ่งที่ **ไม่ใช่** ขอบเขตป้องกัน / What is **not** a boundary

- **โฟลเดอร์ของ agent ไม่ได้ขังคำสั่ง shell** และไม่ใช่ sandbox · agent ที่รัน shell ได้ทำได้เท่าที่ผู้ใช้ของระบบทำได้
  An agent's folder does not hold shell commands in. It is not a sandbox.
- **คีย์ลับเก็บเป็นไฟล์ที่ไม่ได้เข้ารหัส** บนเครื่องที่รันเซิร์ฟเวอร์ (`data/secrets.json` และไฟล์ token อื่น) สิทธิ์ไฟล์แบบ
  `0600` ไม่มีผลบน Windows · ใครอ่านโฟลเดอร์ผู้ใช้ได้ อ่านคีย์ได้
  Secrets are stored unencrypted on the server's disk.
- **ไฟล์สำรองมีคีย์ลับรวมอยู่** ยกเว้นเลือกแบบไม่รวม และไฟล์สำรองไม่ได้เข้ารหัส
- โปรไฟล์เบราว์เซอร์ที่แยกตาม agent แยกคุกกี้ระหว่าง agent **ไม่ได้กัน** โปรแกรมอื่นบนเครื่อง หรือ agent ที่รัน shell ได้
- ข้อความที่โมเดลอ่านจากภายนอกอาจพยายามสั่งโมเดล (prompt injection) กฎข้างบนลดความเสียหาย ไม่ได้กันได้ทั้งหมด

รายละเอียดการตรวจที่ทำแล้ว: [`docs/security-review.md`](docs/security-review.md)
