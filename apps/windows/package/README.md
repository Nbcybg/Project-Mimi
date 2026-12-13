# Sparse package + WNS (Windows) — โครงและขั้นตอน

> **สถานะ 2026-12-13:** `scripts/build-win-native.mjs` ยังไม่ใส่ identity ให้ build ปกติเช่นเดิม แต่เดินสาย
> `windows-sparse-package.mjs` ด้วย dev certificate (self-signed `CN=Mimi Dev`, PFX นอก repo) จนแพ็กและเซ็น
> `.msix` สำเร็จบนเครื่องพัฒนาแล้ว — ขั้นลงทะเบียนยังติด `0x800B0109` (root certificate must be trusted):
> ต้อง import cert เข้า machine Root/TrustedPeople ด้วยสิทธิ์ admin ครั้งเดียว หรือใช้ cert ปล่อยจริงจาก CA
> ยังไม่ได้ลงทะเบียน Entra ID / ทดสอบ WNS จริง · ค่าจริง (cert ปล่อย + Entra) ต้องขอเจ้าของก่อนใช้
> เป้าหมาย: ให้แอป unpackaged มี **package identity** เพื่อให้ Windows App SDK `PushNotificationManager`
> ขอ WNS channel ได้ (`Services/WindowsPush.cs`) โดยไม่เปลี่ยนการแจกเป็น MSIX เต็ม

## 1. สิ่งที่ต้องมี

| สิ่ง | ที่มา | หมายเหตุ |
|---|---|---|
| Package identity (sparse package) | ไฟล์นี้ + `scripts/windows-sparse-package.mjs` | ต้องเซ็นด้วยใบรับรอง code signing |
| ใบรับรอง code signing | ซื้อ หรือ self-signed สำหรับ dev | `Publisher` ใน manifest ต้องตรงกับ subject ของ cert |
| Entra ID app (WNS) | Microsoft Entra admin center → App registrations | เก็บ Tenant ID + Client ID + Client secret |
| Windows SDK | MakeAppx.exe / SignTool.exe | ใช้แพ็กและเซ็น |

## 2. สร้าง sparse package

```powershell
# ตั้งค่าจริง (ห้าม commit ค่าเหล่านี้)
$env:MIMI_PFN = "MimiDesktop"                       # Package Name ที่ไม่ซ้ำ
$env:MIMI_PUBLISHER = "CN=Mimi Dev"                 # ต้องตรง subject ของใบรับรอง
$env:MIMI_PUBLISHER_DISPLAY_NAME = "Mimi"

# เขียน manifest ลง dist/win-sparse
node scripts/windows-sparse-package.mjs --arch x64

# แพ็ก + เซ็น (ต้องมี Windows SDK + PFX)
$env:MIMI_PFX = "C:\path\mimi-dev.pfx"
$env:MIMI_PFX_PASSWORD = "<รหัส PFX>"
node scripts/windows-sparse-package.mjs --arch x64 --pack
```

ติดตั้งแบบ dev (`-ExternalLocation` = โฟลเดอร์ที่มี `Mimi.exe` จริง):
```powershell
# เครื่อง dev ต้องเชื่อถือ cert ก่อน (Trusted People) แล้วจึงติดตั้ง
Add-AppxPackage -Path .\dist\win-sparse\Mimi-<version>-win-x64-sparse.msix `
  -ExternalLocation "$env:LOCALAPPDATA\Programs\Mimi"
# หรือลงทะเบียนจากโฟลเดอร์ (ยังไม่แพ็ก) + external location เดียวกัน
Add-AppxPackage -Register .\dist\win-sparse\AppxManifest.xml `
  -ExternalLocation "$env:LOCALAPPDATA\Programs\Mimi"
Get-AppxPackage MimiDesktop
```

แอปจริง (Mimi.exe) ยังอยู่ที่ `%LOCALAPPDATA%\Programs\Mimi` ตาม zip/setup.exe เดิม
manifest ใช้ `uap10:AllowExternalContent` จึงไม่ต้องย้ายไฟล์เข้า MSIX

## 3. ลงทะเบียน Entra ID (WNS)

1. Entra admin center → **App registrations** → New registration (ชื่ออะไรก็ได้)
2. คัดลอก **Application (client) ID** และ **Directory (tenant) ID**
3. **Certificates & secrets** → New client secret → คัดลอกค่า (เห็นครั้งเดียว)
4. ตั้งที่ **core หรือ gateway** (กุญแจอยู่ที่ gateway ตาม Q3):
   ```powershell
   $env:MIMI_WNS_TENANT_ID = "<tenant>"
   $env:MIMI_WNS_CLIENT_ID = "<client id>"
   $env:MIMI_WNS_CLIENT_SECRET = "<secret>"
   ```
5. เปิด core/gateway ใหม่ แล้วเช็ก:
   ```powershell
   curl -H "Authorization: Bearer <core token>" http://localhost:8787/api/push/info
   # ต้องเห็น platforms: ["wns"] และ wnsRemoteId = <client id>
   ```
6. เปิดแอป Windows ที่มี package identity → `WindowsPush.Start()` จะ `CreateChannelAsync(remoteId)`
   แล้ว POST `/api/push/register {platform:"wns", token:<channel URI>}` เอง (ดู `App.RegisterPush`)

## 4. ทดสอบ end-to-end (ยังไม่ได้ทำ)

1. ปิดแอปให้เหลือแค่ถาด (หรือปิดสนิทถ้า WNS เปิดแอปได้)
2. ทำให้เกิด notification ที่ไม่ใช่ `info` (เช่น reminder หรือ agent ตอบในแชตที่ไม่ได้เปิด)
3. WNS ต้องปลุก/เปิดแอปเข้าถาด → แอปดึง `GET /api/notifications?afterId=<id-1>`
4. toast แสดงข้อความจริง (payload มีแค่ id/kind/chatId — ไม่มีข้อความผ่าน Microsoft)
5. คลิก toast → เปิดแชตนั้น
6. ถอนการติดตั้ง/ออกจากระบบ → channel ถูกยกเลิก (`PushNotificationManager.Default.UnregisterAll()`)

## 5. ข้อควรระวัง

- **ห้าม commit** PFX, รหัส, client secret หรือ manifest ที่มีค่าจริง — เก็บใน CI secrets
- self-signed ใช้ทดสอบในเครื่อง dev เท่านั้น ผู้ใช้ทั่วไปจะเจอ SmartScreen/install ไม่ได้ถ้าไม่เชื่อถือ cert
- ชื่อ Package (PFN) เปลี่ยนภายหลังไม่ได้ง่าย ๆ — เลือกให้ตรงกับ product ก่อนแจก
- ถ้า `PushNotificationManager.IsSupported()` = false แอปจะใช้ socket เดิม (ไม่พัง) — อย่าถือว่า push ทำงานทุกเครื่อง
