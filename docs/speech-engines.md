# Speech engines (เสียงพูด)

> เครื่องมือ `text_to_speech` ของ agent และ `POST /api/speech` ใช้ engine เดียวกัน
> สัญญาของ endpoint: `native/api-contract.md` A.5.1 · ค่าที่บันทึก: `speech_model` + `speech_voice`

Mimi พูดได้ผ่านสามเจ้า เลือกได้ที่หน้า Hub → โมเดล หรือในไฟล์ agent (`speech_model`, `speech_voice`)

| engine | provider id | โมเดล | พูดไทย | กุญแจ |
|---|---|---|---|---|
| ElevenLabs | `elevenlabs` | `eleven_v4`, `eleven_v4_turbo`, `eleven_v3`, `eleven_multilingual_v2`, `eleven_flash_v2_5` | v3 และ v4 | https://elevenlabs.io/app/settings/api-keys |
| Typecast | `typecast` | `ssfm-v31`, `ssfm-v30`, `ssfm-v21` | v30 และ v31 | https://typecast.ai/developers/api/api-key |
| BytePlus Seed Speech | `byteplus-speech` | `dola-seed-tts-3.0` | ใช่ (Seed TTS 3.0) | https://console.byteplus.com |

## เลือก engine

1. ต่อ provider ในหน้าตั้งค่า (วางกุญแจ) — speech model ไม่มี `/models` ให้ดึง เซิร์ฟเวอร์จึงใช้รายการโมเดลที่ Mimi รู้จัก
   และตรวจกุญแจผ่านรายการเสียงของเจ้าที่มี endpoint นั้น
2. เลือก `speech_model` เป็นค่าเริ่มต้นของแอป (`defaults.speech_model`) หรือของ agent คนใดคนหนึ่ง (`models.speech_model` ใน `agent.md`)
   agent ที่ไม่ได้เลือกจะใช้ของแอป
3. ถ้าไม่ได้เลือกเลย `text_to_speech` และ `/api/speech` ตอบว่าไม่มีโมเดลให้พูด (`no_speech_model`) ไม่เดาให้

## เลือกเสียง (voice)

เสียงเป็น id ของ engine นั้น เก็บเป็นข้อความธรรมดา (`speech_voice`) ไม่ใช่โมเดล: ไม่มีราคา ไม่มี preset และไม่ขึ้นในรายการโมเดล

- `GET /api/speech/voices?model=<provider/model>` คืนรายการเสียงพร้อมชื่อ ภาษา (ถ้าเจ้าบอก) และตัวอย่างเสียง
  เสียงภาษาไทยมาก่อน
- ลำดับการใช้เสียง: `voice` ที่ส่งมากับคำขอ → `speech_voice` ของ agent → `speech_voice` ของแอป
  **เฉพาะเมื่อ agent ใช้ speech model เดียวกับแอป** → เสียงเริ่มต้นของ engine
  (ElevenLabs: `21m00Tcm4TlvDq8ikWAM` · Seed: `multi_female_tess_v3_uranus_bigtts` · Typecast: เสียง built-in ตัวแรกที่เจ้าให้มา
  ไม่ใช่เสียงที่โคลนไว้)
- เสียงที่บันทึกไว้แล้วเจ้าปฏิเสธ (ลบไปแล้ว) Mimi จะลองใหม่หนึ่งครั้งด้วยเสียงเริ่มต้น ไม่ปล่อยให้ agent เงียบ

## ความเป็นส่วนตัวและค่าใช้จ่าย

- **ข้อความที่จะพูดถูกส่งไปยังเจ้าของ engine นั้น** (ElevenLabs, Typecast หรือ BytePlus) พร้อมกุญแจของคุณ
  อย่าใส่ความลับลงในข้อความที่ให้พูด
- การเรียกคิดเงินตามราคาของเจ้าต่อครั้ง และถูกบันทึกในประวัติการใช้ (`kind: speech`)
  ยกเว้นคำตอบจาก cache: ข้อความเดิมที่ขอซ้ำภายใน 24 ชั่วโมง (หรือเกิน 100 MB เก่าถูกทิ้งก่อน) ฟรีและไม่ถูกบันทึก
  cache เก็บแค่ไฟล์เสียง ไม่เก็บข้อความ
