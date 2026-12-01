# ร่วมพัฒนา Mimi / Contributing

## CLA: ต้องยอมรับก่อนรวมโค้ด

Mimi แจกแบบ AGPL-3.0-only และมีสัญญาเชิงพาณิชย์ด้วย ([`LICENSING.md`](LICENSING.md)) จึงต้องให้ผู้ร่วมพัฒนายอมรับ
[Contributor License Agreement](CLA.md) **คุณยังเป็นเจ้าของลิขสิทธิ์ในงานของคุณ** แต่ให้สิทธิ์ Noobcyborg Studio นำไปแจก
ภายใต้เงื่อนไขอื่นได้ รวมถึงเชิงพาณิชย์ อ่านทั้งฉบับก่อนยอมรับ
(Signed-off-by / DCO อย่างเดียวไม่พอ)

**บุคคล:** เปิด pull request แล้วคอมเมนต์ประโยคนี้ให้ตรงทุกตัวอักษร จากบัญชี GitHub ของคุณเอง

```text
I have read the Mimi CLA version 1.0 and I agree to it.
```

bot จะบันทึกการยอมรับแล้วเปลี่ยนสถานะ **CLA** ของ PR เป็นผ่าน ยอมรับครั้งเดียวต่อเวอร์ชันของ CLA
**บันทึกนี้เป็นข้อมูลสาธารณะ** (ชื่อบัญชี GitHub, เลขบัญชี, เวอร์ชัน, เวลา, ลิงก์คอมเมนต์) อยู่ใน branch `cla-signatures`
ถ้าต้องการให้ตรวจใหม่ ให้คอมเมนต์ `recheck`

**นิติบุคคล:** ผู้มีอำนาจลงนามส่งเรื่องตามข้อ 10 ของ [`CLA.md`](CLA.md)

**ถ้า bot ยังไม่ผ่าน**

- ทุกคนที่เป็นผู้เขียน commit และคนเปิด PR ต้องยอมรับ
- อีเมลของ commit ต้องผูกกับบัญชี GitHub ไม่งั้น bot ระบุตัวผู้เขียนไม่ได้
- ถ้า commit มี `Co-authored-by:` ของคนที่ bot ระบุตัวไม่ได้ ผู้ดูแลต้องตรวจเอง

*English:* open a pull request and post the sentence above, exactly, from your own account. Signatures are
recorded publicly. Entities follow section 10 of the CLA.

## พัฒนาและทดสอบ

ต้องใช้ Node.js 24 ขึ้นไป (แอป Windows ต้องใช้ .NET 10 SDK ด้วย)

```bash
npm install
npm run typecheck
npm test
```

แอป Windows (`apps/windows`):

```bash
dotnet test tests/Mimi.Core.Tests
dotnet build src/Mimi.App/Mimi.App.csproj -p:Platform=x64
```

UI test ของ C# ใช้เมาส์และคีย์บอร์ดจริงของเครื่อง อย่ารันขณะใช้เครื่องทำงานอื่น

## ข้อควรรู้

- เพิ่มหรืออัปเดตแพ็กเกจ npm แล้วให้รัน `node scripts/third-party-notices.mjs` และ commit ผลลัพธ์
  อย่าเพิ่ม dependency ที่ license เข้ากับ AGPL-3.0 หรือการขายเชิงพาณิชย์ไม่ได้
- โค้ด สื่อ หรือฟอนต์ของคนอื่นต้องบอกที่มาและสัญญาอนุญาต (ข้อ 6 ของ CLA)
- ห้าม commit คีย์ รหัสผ่าน หรือข้อมูลใน `user/`
