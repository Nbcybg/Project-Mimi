# แพ็ก (Packs)

แพ็กคือชุด **agent + connector (OpenAPI) + workflow** ที่ใช้คู่กัน ติดตั้งทีเดียวจาก Hub → แพ็ก
พร้อมรายการสิ่งที่ยังต้องตั้งค่า (credential checklist) โค้ดอยู่ที่ `packages/core/src/packs/`
(`packs.ts` = ตรวจ/ติดตั้ง, `catalog.ts` = แพ็กที่มากับแอป) และหน้าจอที่ `server/web/feature-packs.js`

## แพ็กที่มากับแอป

| id | ทำอะไร | ต้องมี |
|---|---|---|
| `morning-brief` | 07:00 ดึงพยากรณ์อากาศจาก Open-Meteo → เลขาสรุป → แจ้งเตือน | ผู้ให้บริการโมเดล |
| `fx-watch` | วันทำการ 09:00 อัตรา USD/THB จาก Frankfurter → แจ้งเตือน | ผู้ให้บริการโมเดล (สำหรับ agent ของแพ็ก) |
| `mail-digest` | 18:00 อีเมลที่ยังไม่อ่านจาก Gmail → เลขาสรุป → แจ้งเตือน | ผู้ให้บริการโมเดล, บัญชี Google |

Open-Meteo และ Frankfurter ไม่ต้องใช้คีย์ จึงใช้ได้ทันทีหลังติดตั้งและเปิด workflow

## ติดตั้งแล้วเกิดอะไรขึ้น

1. **ตรวจก่อน (preview)** — ไม่เปลี่ยนอะไรเลย แสดง agent (พร้อม system prompt และเครื่องมือ, เครื่องมือเสี่ยงอย่าง
   รันคำสั่ง/ลบ ถูกไฮไลต์), connector, workflow, checklist และคำเตือน
2. **ติดตั้ง** ตามลำดับ connector → agent → workflow
   - connector นำเข้าผ่านทางเดียวกับ Hub → Node & Tools → นำเข้า OpenAPI (กฎเดียวกันทั้งหมด: JSON, https,
     ไม่ใช่เครื่องในวง LAN, untrusted, risk ตาม method) ถ้า key นั้นนำเข้าไว้แล้วจะใช้ตัวเดิม
   - agent ที่มีชื่อซ้ำ = ใช้ตัวเดิม ไม่แก้เครื่องมือหรือ prompt ของมัน
   - workflow ชื่อซ้ำ = ได้ชื่อใหม่ (`-2`, `-3`, …) และ **ทุกตัวถูกบันทึกแบบปิด** ให้ตรวจก่อนเปิดเอง
3. บันทึกสิ่งที่ติดตั้งไว้ที่ `user/packs/<id>.json` เพื่อแสดง checklist ในหัวข้อ "ติดตั้งแล้ว" (กด "ตรวจ checklist อีกครั้ง"
   หลังตั้งค่าบัญชีเสร็จ)

## ถอนการติดตั้ง

Hub → แพ็ก → การ์ดที่ติดตั้งแล้ว → **ถอนการติดตั้ง** จะตรวจก่อนว่าจะลบอะไร แล้วค่อยยืนยัน

- ลบเฉพาะสิ่งที่แพ็ก **สร้าง** ตอนติดตั้ง (agent / OpenAPI connector / workflow) และเฉพาะที่ยังมีอยู่
- agent หรือ connector ที่ใช้ของเดิมอยู่แล้วไม่ถูกแตะ; ของที่ workflow/agent อื่นยังใช้จะถูกเก็บไว้และแสดงเหตุผล
- workflow ของแพ็กถูกลบ; agent ที่แพ็กสร้างจะถูกลบเมื่อไม่มี workflow อื่นเหลืออยู่ (ถ้ามี จะเก็บ agent ไว้)
- แพ็กที่ติดตั้งก่อนมีระบบติดตามรายการ: ลบได้เฉพาะรายการติดตั้ง ของที่ติดตั้งไว้ยังอยู่ ต้องลบเองจากหน้าของแต่ละอย่าง
- ไม่มี rollback ย้อนสถานะก่อนติดตั้ง เพราะการติดตั้งไม่เคยทับของเดิม; ถ้าอยากเก็บ workflow ไว้ ให้ทำสำเนาก่อนถอน

## ติดตั้งจาก URL

Hub → แพ็ก มีช่อง **ลิงก์แพ็ก (.json, https)** — ใส่ URL ของแพ็กกด "ดูและติดตั้ง" แล้วผ่านหน้าตรวจก่อนยืนยันเหมือนไฟล์:

- core โหลดเอง: **https เท่านั้น**, 5 วินาที, ≤ 4 MB (`fetchPackText`)
- ถ้าผู้จัดแพ็กให้ค่า **sha256** มา ส่งใน frame (`pack-install {url, sha256}`) — core แฮชไฟล์ที่โหลดได้แล้วเทียบ
  ไม่ตรง = ปฏิเสธก่อนติดตั้ง (pin ตัวที่คุณอ่านรีวิวไว้ กัน URL ถูกเปลี่ยนเนื้อหาหลังรีวิว)
- แพ็กจาก URL ต้องไม่ใช้ id ที่ซ้ำกับแพ็กในเครื่อง/remote catalog (กฎเดียวกับแพ็กไฟล์)

## Remote catalog

ตั้ง `MIMI_PACK_CATALOG_URL` เป็น JSON แบบ https (อาร์เรย์ของแพ็ก หรือ `{ "serial": 1, "packs": [...] }`) เพื่อเพิ่มแพ็กจากภายนอก
ตอนเปิด core และเมื่อกด "อ่าน catalog ภายนอกใหม่" (`pack-catalog-refresh`):

- จำกัด 5 วินาทีและ 4 MB; รายการที่ผิดรูปแบบหรือ id ซ้ำกับแพ็กในเครื่องจะถูกข้าม และหน้าแพ็กบอกเหตุผล
- แพ็กที่มาจาก remote แสดงป้าย **ระยะไกล** และติดตั้งผ่านกฎเดียวกับแพ็กไฟล์
- ไม่มี central marketplace: ผู้ดูแลเลือก URL เอง อ่าน prompt/เครื่องมือ/workflow ก่อนติดตั้งเสมอ

### ลายเซ็น

ตั้ง `MIMI_PACK_CATALOG_KEY` เป็น public key แบบ Ed25519 ของผู้เผยแพร่ (PEM หรือ 32 byte แบบ base64) แล้ว core จะใช้
catalog เฉพาะเมื่อ:

- `<url>.sig` เป็นลายเซ็น (base64) ของ **byte ของไฟล์ index ตรง ๆ**
- index มี `serial` เป็นจำนวนเต็ม และ**ไม่น้อยกว่า**ค่าที่เคยรับจากคีย์และ URL เดียวกัน (กันส่งชุดเก่ากลับมา เก็บใน
  `data/pack-catalog.json`)

ไม่ผ่านข้อใด = ไม่ใช้ catalog นั้นเลย ไม่ได้ลดไปใช้แบบไม่มีลายเซ็น · ไม่ตั้งคีย์ = ใช้ได้เหมือนเดิม และหน้าแพ็กบอกว่าไม่มีลายเซ็น

ผู้เผยแพร่:

```
node scripts/pack-catalog.mjs keygen keys          # สร้างคู่คีย์ (เก็บ private key นอก repo)
node scripts/pack-catalog.mjs sign index.json keys/pack-catalog-private.pem
node scripts/pack-catalog.mjs verify index.json <public key>
```

ลายเซ็นยืนยันว่า catalog มาจากผู้ถือคีย์ **ไม่ได้ยืนยันว่าเนื้อหาปลอดภัย**

## รุ่นและการอัปเดต

แพ็กมี `version` (เทียบแบบ semantic version), `changelog: [{version, notes}]` และ `examples: [{agent, prompt}]`

- แพ็กใน catalog ที่ใหม่กว่า **และมาจากแหล่งเดียวกับตอนติดตั้ง** แสดง "⬆ มีรุ่น x" · แพ็กจากไฟล์หรือลิงก์อัปเดตด้วยไฟล์/ลิงก์
  รุ่นใหม่ · แหล่งอื่นที่ใช้ id เดียวกันอัปเดตทับไม่ได้
- `pack-update-preview` บอกทุกอย่างที่จะเกิด แล้ว `pack-update` ต้องส่ง `digest` ของรุ่นที่ดูไว้
- **ของที่คุณแก้ ไม่ถูกทับและไม่ถูกลบ** · agent และ connector ที่รุ่นใหม่ไม่มีแล้วถูกเก็บไว้ · ของที่คุณลบไปแล้วไม่ถูกสร้างใหม่
- workflow ที่เพิ่มหรือแทนที่ถูกบันทึก**แบบปิด** · agent ที่แทนที่เปลี่ยนเฉพาะชื่อที่แสดง คำอธิบาย คำสั่ง และเครื่องมือ
  (โมเดล skill งบ และโฟลเดอร์คงเดิม) และรายงานบอกเครื่องมือที่ได้เพิ่ม
- รุ่นใหม่ที่ผิดกฎ (เช่น เนื้อหาจากภายนอกคู่กับ shell) ถูกปฏิเสธทั้งรุ่น
- แพ็กที่ติดตั้งก่อนมีระบบนี้ต้องถอนแล้วติดตั้งใหม่ จึงจะอัปเดตได้

## ลองใช้

`pack-try` เปิดแชตของ agent ในตัวอย่างและเติมข้อความไว้ในช่องพิมพ์ ผู้ใช้เป็นคนกดส่ง

## Checklist

ได้มาจากสิ่งที่ **workflow ใช้จริง** บวกกับที่แพ็กประกาศเอง:

- ผู้ให้บริการโมเดล — เสมอ
- connector ที่ต้องมี connection (auth ไม่ใช่ `none`) — จาก connector ของแพ็กและ node `connector`
- บัญชี Google / Microsoft — จาก node `tool` ที่ใช้ `gmail_*`, `calendar_*`, `drive_*`, `sheets_*`, `contacts_*` /
  `outlook_*`, `onedrive_*`, `todo_*` หรือ connector Google
- คีย์ลับ — จาก `$secret.NAME` / `{{secret.NAME}}` ใน workflow

เครื่องมือที่ agent แค่ "มีสิทธิ์ใช้" (เช่น Gmail ของเลขา) ไม่นับเป็นสิ่งที่ต้องมี สถานะ ✓/! ตรวจจากของจริงในเครื่องทุกครั้ง

## รูปแบบไฟล์แพ็ก (`format: 1`)

```json
{
  "format": 1,
  "id": "my-pack",
  "name": "ชื่อที่แสดง",
  "description": "ทำอะไร",
  "version": "1.0.0",
  "author": "ชื่อ",
  "tags": ["daily"],
  "agents": [
    { "name": "helper", "displayName": "ผู้ช่วย", "description": "…", "systemPrompt": "…", "tools": ["web_search"] }
  ],
  "connectors": [
    { "key": "my_api", "label": "My API", "openapi": { "openapi": "3.0.3", "info": {}, "servers": [], "paths": {} } }
  ],
  "workflows": [
    {
      "name": "daily-check", "agent": "helper", "title": "…", "description": "…",
      "trigger": { "pool": "schedule", "config": { "cron": "0 8 * * *" } },
      "nodes": [
        { "id": "call", "type": "connector", "config": { "connector": "my_api", "operation": "list", "input": {} }, "links": { "main": ["notify"] } },
        { "id": "notify", "type": "notify", "config": { "title": "…" }, "links": { "main": [] } }
      ]
    }
  ],
  "credentials": [
    { "kind": "secret", "key": "MY_TOKEN", "label": "Token ของ My API", "why": "…", "url": "https://example.com/tokens" }
  ]
}
```

ข้อจำกัดและการตรวจ:

- JSON เท่านั้น ไม่เกิน 4 MB · agent ≤ 8, connector ≤ 8, workflow ≤ 20 · `id` ห้ามซ้ำกับแพ็กที่มากับแอป
- ชื่อ agent ห้ามเป็น `overseer` · เครื่องมือทุกตัวต้องมีอยู่ (หรือมาจาก connector ในแพ็ก)
- agent ที่มีเครื่องมืออ่านเนื้อหาภายนอก (web, mail, connector ที่นำเข้า) ห้ามมีเครื่องมือ shell ด้วย
- workflow ต้องอ้าง agent ที่อยู่ในแพ็กหรือในแอป, trigger ที่มีจริง, connector/tool ที่มีจริง แล้วผ่าน validation ปกติของ workflow
- `credentials[].kind` = `provider` | `connector` | `google` | `microsoft` | `secret` · ลิงก์ `url` รับเฉพาะ `https://`
- แพ็กไม่มีทางพก credential: ค่าลับต้องตั้งเองใน Hub → คีย์ลับ / บัญชี

**แพ็กจากคนอื่นคือโค้ดที่กระทำการแทนคุณได้** อ่าน system prompt, เครื่องมือ และ workflow ในหน้าตรวจก่อนยืนยันทุกครั้ง

## Messages

| Client | Server |
|---|---|
| `packs-list` | `packs { catalog, installed }` (installed มี `credentials` ปัจจุบัน) |
| `pack-preview { reqId, id \| source }` | `pack-report { reqId, action: 'preview', ok, report, errors }` |
| `pack-install { reqId, id \| source }` | `pack-report { action: 'install', … }` แล้ว broadcast agents / settings / tools / connections / workflows / packs |
| `pack-remove-preview { reqId, id }` | `pack-remove-report { action: 'preview', report, errors }` (ไม่เปลี่ยนอะไร) |
| `pack-remove { reqId, id }` | `pack-remove-report { action: 'remove', report, errors }` แล้ว broadcast เหมือน install |
