# รีวิวฝั่ง Windows: WP1b + WP3 (Outbox) + WP1e (client) + WP1f + WP2b — 2026-12-10 (ค่ำ)

ผู้ตรวจ: session รีวิว (ตรวจอย่างเดียว ไม่ได้แก้โค้ด) · เทียบกับ `docs/plan-2026-12-09-slow-network-cancel-resources.md` (§7 ชนะ) และ HANDOFF รอบ 27, 28, 29, 31 (WP2b)
ไฟล์ในโปรเจกต์ที่รีวิวนี้เขียน: **ไฟล์นี้ไฟล์เดียว** (build/test สร้าง `bin/`, `obj/` ตามปกติ) · ไม่ commit / push / deploy · ไม่แตะไฟล์ agent หรือ `mimi.json`

## สรุปสั้น

- ตัวเลขที่รายงานไว้ **ตรงกับที่รันซ้ำ**: เทสต์ 626/626, `MIMI_SLOW_TEST=1` 626/626, build 0 error / 0 warning, เกณฑ์ WP1 (1)(2)(4)(5) และ WP2 (1)–(5) ผ่าน
- แต่เจอ **บั๊กใหม่ 3 ข้อที่ต้องแก้ก่อนปล่อย** (ข้อ B1–B3) และบั๊กเล็ก 2 ข้อ (B4–B5)
  - **B1 (สำคัญที่สุด)**: บนแอปจริง "แทรก" ข้อความระหว่าง AI ตอบ ช่วงที่แอปยังไม่รู้ `clientId` ของ turn ที่วิ่ง (คือกรณีปกติบนเน็ตช้า) **ไม่หยุด turn เดิมเลย** turn เดิมวิ่งจนจบ ข้อความใหม่ต้องรอ 61 วินาที harness/เทสต์ของรอบ 29/31 มองไม่เห็นเพราะใช้ dispatcher แบบเข้าคิว ส่วนแอปใช้แบบเรียกทันทีถ้าอยู่บน UI thread
  - **B2**: `MimiSession.Ask` ไม่หมดเวลาเลยถ้าคำขอหาย เพราะ pong ทุก 25 วินาทีถูกนับเป็น "ความคืบหน้า" วัดได้ว่ารอเกิน 240 วินาที ทั้งที่ตั้ง timeout ไว้ 60 วินาที
  - **B3**: ตัววัดความเร็วนับ byte **หลังถอดการบีบอัด** ลิงก์ 5 KB/s จึงอ่านได้ 21–40 KB/s ทำให้ "เครือข่ายช้า" ไม่ขึ้นตอนโหลดก้อนใหญ่ และ `Ask` ไม่คูณ 5
- GUI จริงยังไม่มีใครเปิดดู รวมถึงรีวิวนี้ด้วย (ดูหัวข้อ "สิ่งที่เจ้าของต้องลองด้วยมือ")

## วิธีที่ใช้ตรวจ

- `dotnet test apps/windows/tests/Mimi.Core.Tests`, ตามด้วย `MIMI_SLOW_TEST=1` และ `dotnet build apps/windows/src/Mimi.App/Mimi.App.csproj -p:Platform=x64` (log: `…\scratchpad\test-normal.log`, `test-slow.log`, `build.log`)
- harness ของรีวิว: `C:\Users\noobc\AppData\Local\Temp\claude\s\815632814378\scratchpad\hx\` (`Program.cs`, `core.mjs`, `run.sh`, log ทุกรอบอยู่ใน `runs\`)
  - ดัดแปลงจาก harness ของรอบ 28/31 หลังอ่านโค้ดทั้งหมดแล้ว
  - อ้าง `Mimi.Core.dll` ที่คัดลอกจาก build ของรีวิวนี้
  - core ใช้ของจริงจาก source + mock model ที่หยุด stream จริงเมื่อถูก cancel
  - ทุกการวัดผ่าน `scripts/slow-link.mjs --down 5kb --up 3kb --latency 300ms` ใช้พอร์ต 8901–8971 (ไม่ชนกับ session อื่น)
- เพิ่มจาก harness เดิม 5 อย่าง:
  - โหมด `-winui`: dispatcher ที่ทำแบบเดียวกับ `WinUiDispatcher` ของแอป (`App.xaml.cs:27-33`: เรียกทันทีถ้าอยู่บน UI thread)
  - ตรวจ SHA-256 ของไฟล์ที่อัปโหลดแล้วดาวน์โหลดกลับ
  - เก็บค่า `SlowLink`/`BytesPerSecond` ระหว่าง stream
  - กรณีคำขอ `Ask` ที่หายไปกับ socket ที่ตายเงียบ
  - เกณฑ์ (3) ที่วัดผ่าน proxy แบบหน่วงขนานด้วย (`h1\slow-link-pipelined.mjs` ของรอบ 28)
- **ข้อควรระวังเรื่องตัวเลข**: `slow-link.mjs` หน่วง latency ทีละ chunk แบบต่อคิว เวลา "ตามหลัง" และเวลาขากลับจึงสูงกว่าเน็ตจริง (ดูเกณฑ์ (3))

## ผลรันซ้ำเทียบกับที่รายงาน

| รายการ | ที่รายงาน | ที่รันได้ | ผล |
|---|---|---|---|
| `dotnet test` | 626/626 | **626/626** (51 วิ) | ผ่าน |
| `MIMI_SLOW_TEST=1` | 626/626 | **626/626**: `MimiSocketSlowTests.A_socket_that_keeps_receiving_bytes_is_not_dropped` รันจริง 9 วิ | ผ่าน |
| build แอป x64 | 0 / 0 | **0 error, 0 warning** | ผ่าน |
| WP1 (1) เปิดแอป → รายการแชต ≤ 20 วิ | Online 1.42 / chats 5.46 วิ | Online **1.46** / chats **5.51 วิ** · ประวัติ 40 ข้อความ 0.96 วิ | ผ่าน* |
| WP1 (2) 200 ตัวอักษร ≤ 10 วิ | 0.71 วิ | **0.70 วิ**, ส่ง 1 ครั้ง | ผ่าน |
| WP1 (3) stream 1,000 token, socket ไม่หลุด, ตามหลัง ≤ ~3 วิ | กลาง 296 ms (proxy ขนาน) | socket เดียว, 159–163 เฟรม · `run-finish` ตามหลังโมเดล **420 ms** ผ่าน proxy ขนาน / **22.8 วิ** ผ่าน `slow-link.mjs` ของ repo | ผ่าน (มีข้อแม้ของ proxy) |
| WP1 (4) ทิ้ง 10 นาทีไม่ reconnect | 0 socket ใหม่ | **0 socket ใหม่**, สถานะ Online ตลอด 600 วิ | ผ่าน |
| WP1 (5) ตัดลิงก์ 60 วิ → ส่งครั้งเดียว | 1 สำเนา | ส่ง `chat-send` **5 เฟรม `clientId` เดิม** (4 บน socket เดิม + 1 บน socket ใหม่), ระหว่าง offline นับครั้งที่ 5–6, ack 57.2 วิหลังส่ง, **อยู่ในแชต 1 สำเนา**, turn เริ่ม 1 ครั้ง | ผ่าน |
| อัปโหลด 100 KB | 33.39 วิ | **33.41 วิ** | ผ่าน |
| อัปโหลด resume + ไฟล์ตรงต้นฉบับ | 122,880 B ใน 77 วิ | 160 KB, ฆ่า proxy 20 วิกลางทาง → ต่อจาก **65,536 B**, จบ 163,840 B ใน 89.9 วิ · **SHA-256 ตรงกับต้นฉบับ** (`5BAF24FC854B…`) | ผ่าน |
| WP2 (1) ยกเลิกก่อนออกจากเครื่อง | แถวหาย 2.5 ms, 0/0 เฟรม | ใช้ Esc ก่อน `welcome`: แถวหาย **3.4 ms**, ข้อความกลับกล่อง · เฟรมขาออก `chat-send` **0**, `cancel-send` **0**, `abort` **0** · ในแชต 0 สำเนา | ผ่าน |
| WP2 (2) อยู่ในคิว core → ไม่มี turn | `dropped` 5,601 ms | `dropped` **5,530 ms** · turn รวม 2 (seed + turn แรก) · "กำลังหยุด…" ขึ้นทันที | ผ่าน |
| WP2 (3) กำลัง stream → หยุด | 311 ms | Esc → stream ของโมเดลถูก cancel **311 ms**, token สุดท้าย 277 ms, token หลัง cancel **0** · ใช้ `cancel-send` (รู้ `clientId`) | ผ่าน |
| WP2 (4) `cancel-send` มาก่อน `chat-send` | `dropped`, 1→1 | `dropped`, turn **1 → 1**, Outbox ล้างรายการแล้ว | ผ่าน |
| WP2 (5) ส่งซ้ำหลังยกเลิก | 2→2 | หลัง `aborted` ส่งซ้ำ `clientId` เดิม → turn **2 → 2** | ผ่าน |
| socket ตายเงียบแล้วกด Stop | 9.9 วิ | โมเดลหยุด **9.86 วิ** หลังกด, socket ใหม่ 1 ตัว | ผ่าน |
| แทรกตอนรู้ `clientId` แล้ว | cancel-send 1, turn ใหม่ไม่ถูกหยุด | dispatcher ทั้งสองแบบ: `cancel-send` ออกที่ 1–2 ms, turn เดิมหยุด **622–626 ms**, turn ใหม่เริ่ม 683 ms และ **ไม่ถูกหยุด** | ผ่าน |
| **แทรกตอนยังไม่รู้ `clientId`** | abort 1, ผ่าน | dispatcher แบบเข้าคิว (เหมือน harness เดิม): ผ่าน (abort ออก 4 ms, turn เดิมหยุด 622 ms) · **dispatcher แบบแอปจริง: ไม่มี abort ออกเลย, turn เดิมวิ่งจนจบ, turn ใหม่เริ่มช้าไป 61.4 วิ** (รัน 2 รอบ ได้ผลเดิม) | **ไม่ผ่าน → B1** |

\* (1) วัดเฉพาะคลาสของ `Mimi.Core` ตอน Online แอป GUI ยังส่ง `wardrobe-list`, `backgrounds-list`, ดึงการแจ้งเตือน ฯลฯ (`Services/StageData.cs:36-38`, `App.xaml.cs:627-631`) แต่ส่งหลัง `chats-list` จึงไม่น่าบังรายการแชต · core ทดสอบมี agent เดียว ส่วน `MimiSession.OnState` ยังขอ `agents-list` **เต็ม** (มี tool pool) ก่อน `chats-list` (`MimiSession.cs:233-234`) กับ agent จริงของเจ้าของที่มีหลายร้อย tool รายการแชตจะมาช้ากว่าที่วัดได้ ยังไม่ได้วัดกับข้อมูลจริง

## ตรวจรายข้อ

| # | ข้อที่ตรวจ | ผล | หลักฐาน |
|---|---|---|---|
| 1 | ส่งซ้ำด้วย `clientId` เดิม 8 ครั้ง ตั้งได้ 5–10 | ผ่าน | `Outbox.cs:52, 62-72` (clamp 5–10), `:237` (Failed เมื่อ `Tries > maxTries` = ส่งครั้งแรก + ส่งซ้ำ 8) · backoff 1→60 วิ รวม ≈ 3 นาที (`:362-366`) · ตั้งผ่าน `MIMI_OUTBOX_RETRIES` (`MimiSocket.cs:215`) และ `mimi.sendRetries` (`ChatViewModel.cs:205-208`) · ยังไม่มีช่องในหน้าตั้งค่า (HANDOFF บอกไว้แล้ว) · รอบ outage เห็น `clientId` เดิมทุกเฟรม |
| 2 | ไม่เลิกลองถ้ายังได้ byte | ผ่าน | `Outbox.cs:233-236` (มี byte = เลื่อนไป `progressGrace` และไม่นับครั้ง) · `MimiSocket.cs:856-865` (pong ไม่นับ, เฟรมที่กำลังมา ≥ 512 B นับ) · เทสต์ `Bytes_from_the_core_mean_slow_not_dead…`, `Bytes_arriving_while_not_online…` |
| 3 | ไม่มีข้อความซ้ำ | ผ่าน | รอบ outage ส่ง 5 เฟรม ได้ 1 สำเนา, turn 1 · WP2 (4)(5) ไม่มี turn ซ้ำ |
| 4 | liveness ตาม byte | ผ่าน | `MimiSocket.cs:132` (ทุก chunk 4 KB), `:615-630`, `:931` (ตายเมื่อไม่มี byte เกิน `max(30 วิ, 4×RTT, ping+5)`) · `MIMI_SLOW_TEST` ผ่าน · ทิ้ง 10 นาทีไม่ต่อใหม่ |
| 5 | timeout แบบไม่มีความคืบหน้า | **บางส่วน** | HTTP: `NoProgressHandler.cs` (90 วิ, นับทั้งขาเขียนและกลาง body) ผ่าน · WebSocket `Ask`: **ไม่ผ่าน (B2)** |
| 6 | คำขอที่ควรล้มเร็วต้องไม่ค้าง | **ไม่ผ่าน** | B2: `Ask` ที่ตั้ง 60 วิ ยังค้างหลัง 240 วิ · B4: HTTP ที่ค้างโยน `TimeoutException` ซึ่งหลายจุดไม่ได้ดัก |
| 7 | อัปโหลด resume แล้วไฟล์ตรงต้นฉบับ | ผ่าน | SHA-256 ตรง (ตารางบน) · `MimiApi.cs:203-293` (409 = ไปต่อจาก offset ของ core, 404 = begin ใหม่, GET อยู่ในวง retry) · ข้อสังเกตเล็ก: `Begin` (`:145, :163`) ไม่อยู่ในวง retry ถ้าลิงก์หลุดตอนเริ่มพอดี อัปโหลดจะล้มทันที |
| 8 | แคชรูปบนดิสก์ | ผ่าน (unit test) | `Services/Images.cs:50-57` ลงดิสก์เฉพาะที่อยู่ที่เปลี่ยนตามรูป · `ImageCacheTests` ผ่าน · **ยังไม่เคยเห็นในแอปจริง** |
| 9 | `?w=` × DPI ใน `Avatar.cs`, `AttachmentView.cs` | ผ่าน (โค้ด) | `Avatar.cs:63` (`Size × RasterizationScale`), `AttachmentView.cs:95-96` (`360 × scale`) · ขั้นละ 256 px ขั้นต่ำ 256 (`ImageCache.cs:18-22`) · ข้อสังเกต: ถ้า `XamlRoot` ยังเป็น null ตอนสร้าง จะใช้ scale 1.0 จอ 150% จะได้รูป 512 px ในช่อง 540 px (เบลอเล็กน้อย) |
| 10 | แคชในหน่วยความจำมีเพดาน | ผ่าน | `Images.cs:16-18` LRU 150 MB ตามขนาดที่ถอดรหัสจริง (`:33-42`) · `DecodePixelWidth` (`:65`) |
| 11 | placeholder | ผ่าน (โค้ด) | ตัวอักษรแรกใน `Avatar`, กล่อง "🖼 ชื่อไฟล์" (`AttachmentView.cs:91, 155`) · ยังไม่เคยเห็นบนจอ |
| 12 | ยกเลิกแถว pending ที่ยังอยู่ในเครื่อง = ไม่มีเฟรมออกเลย | ผ่าน | WP2 (1): ออก 0/0/0 · `ChatViewModel.cs:1352-1370` + `Outbox.Cancel(out sent)` · ข้อสังเกต: ถ้า Outbox ไม่รู้จักแถวนั้น (เช่นหลัง `Socket.Stop()` ล้าง Outbox แต่แถวยังอยู่) จะส่ง `cancel-send` ออกไป ซึ่งไม่มีผลเสีย |
| 13 | เฟรมยกเลิกแซงคิว ไม่รอ welcome | ผ่าน | `MimiSocket.cs:445-489` (`Jumps`, คิว `urgent`, ส่งได้หลัง `hello`) · เทสต์ `A_priority_frame_goes_out_before_welcome…` |
| 14 | socket ตายแล้วต่อใหม่ทันที | ผ่าน | `WakeNow` (`:519-529`), ตัวเฝ้าเฟรมด่วน 8 วิ (`:636-666, :937-941`) · วัดได้ 9.86 วิ · ข้อเล็ก B5 |
| 15 | เฟรมเล็กกว่า 100 byte | ผ่าน | วัดบนสาย: `abort` 27 B, `cancel-send` 57–71 B |
| 16 | Esc / Stop ใช้ได้เมื่อ `Busy \|\| pending`, กดครั้งแรกยกเลิก pending ก่อน | ผ่าน (VM) / ตรวจไม่ได้ (GUI) | `CanStop` (`ChatViewModel.cs:475`), `EscapeStops`/`Escape` (`:1413-1421`), Stop ตอนไม่มี turn แต่มี pending = ยกเลิก pending (`:1496-1500`) · harness: ก่อน welcome `CanStop=True`, Esc ยกเลิก pending · ปุ่ม Stop ตั้งจากโค้ด (`ChatView.Composer.cs:54-55, 79-83`) ต้องดูบนจอ |
| 17 | การแทรก abort ถูกตัว | **ไม่ผ่าน** | ถูกตัวเมื่อรู้ `clientId` แต่ทาง fallback ใช้ไม่ได้บนแอปจริง → **B1** · ข้อจำกัดเดิมที่ HANDOFF บอกไว้แล้ว: ถ้า core จบ turn เดิมไปแล้วแต่แอปยังไม่เห็น `run-finish` แล้ว `abort` ไปถึงหลัง turn ใหม่เริ่ม turn ใหม่จะถูกหยุด (แก้ได้ที่ core ด้วย `clientId` ใน `run-start`) |
| 18 | ขึ้น "กำลังหยุด…" ทันที | ผ่าน (VM) · มีผลข้างเคียงใน B1 | harness: `Stopping=True` ทันทีทุกกรณี และขึ้นนำหน้าสถานะ (`ChatViewModel.cs:453-454`) · ใน B1 บรรทัดนี้หายไปเมื่อ `run-start` ที่มาช้าถึง ทั้งที่ turn เดิมยังไม่หยุด |
| 19 | ยังต่อ core รุ่นเก่าได้ | ผ่านบางส่วน (unit test + โค้ด) | `ClientHelloTests`, `UploadResumeTests` (caps ว่าง → `POST /api/upload` เดิม), เทสต์ E-PROTOCOL ของ `cancel-send` (`ViewModelTests.cs:683, 859`) ผ่าน · **ไม่ได้รันกับ core รุ่นเก่าจริง** |
| 20 | `Strings` ครบทั้ง en และ th | ผ่าน | en 2,052 คีย์ = th 2,052 คีย์ ไม่มีคีย์หายฝั่งใด, placeholder ตรงกันทุกคีย์ · คีย์ใหม่ (`chat.retrying_send`, `send_failed_after_retries`, `slow_network`, `stopping`, `cancel_send`) มีครบสองภาษา |
| 21 | unit test กรณียาก | **บางส่วน** | ack ช้า: มี (`A_send_waits_at_least_the_ack_floor…`, `Bytes_from_the_core_hold_the_retry_back`) · หลุดระหว่าง retry: มี (`After_a_drop_the_waiting_send_goes_out_on_the_new_socket_at_once`) · ยกเลิกระหว่างต่อใหม่: มี (`A_priority_frame_wakes_a_dead_socket…`, `Cancelling_a_message_still_only_here…`) · **ack ซ้ำ (chat-ack แล้วตามด้วย echo/ack อีกรอบ): ไม่มีเทสต์ที่ตั้งใจทดสอบ** · **ปิดแอประหว่างคิว: ไม่มีเทสต์ และไม่มีการจัดการ** (`App.Quit` → `Socket.Stop` → `outbox.Clear()`, `MimiSocket.cs:364`; ข้อความที่ยังไม่ถึง core หายเงียบ ไม่มีคำเตือน, `HoldForUnsaved` ดูแค่ workflow editor `App.xaml.cs:737-742`) · **เทสต์ VM ทุกตัวใช้ `QueueDispatcher` (`ViewModelTests.cs:315`) จึงไม่เห็น B1** |
| 22 | ขอบเขตไฟล์ | ผ่าน | ดูหัวข้อถัดไป |

### 6 จุดที่รอบ 31 บอกว่าปิดแล้ว

| # | จุด | ปิดจริงไหม | ผลข้างเคียง / หลักฐาน |
|---|---|---|---|
| 1 | แทรก/หยุดเล็ง turn ด้วย `cancel-send` | **ปิดครึ่งเดียว** | ทาง `cancel-send` ใช้ได้ (622 ms, turn ใหม่ไม่ถูกหยุด) · ทาง fallback (ยังไม่รู้ `clientId`) **พังบนแอปจริง → B1** |
| 2 | socket ตายเงียบไม่กลืนคำสั่งหยุด | ปิดจริง | 9.86 วิ, socket ใหม่ 1 ตัว · ข้อเล็ก B5 (เฟรมด่วนหายถ้าเขียนล้มหลังล้างคิว) |
| 3 | Esc, Esc | ปิดจริงใน VM | เทสต์ `Esc_Esc_takes_the_message_back_then_stops…` ผ่าน · harness: Esc แรกยกเลิก pending แล้วข้อความกลับกล่อง · TextBox จริง (ขึ้นบรรทัดด้วย `\r`) ยังต้องลองบนจอ |
| 4 | "กำลังหยุด…" นำหน้า "เครือข่ายช้า" | ปิดจริง | `ChatViewModel.cs:453-457` · แต่ "เครือข่ายช้า" เองแทบไม่ขึ้น เพราะ B3 |
| 5 | "กลับกล่อง" บนแถว failed = `cancel-send` | ปิดจริง | `DiscardPending → CancelPending` (`:1340-1370`), ยกเว้นแถวที่ core ปฏิเสธเอง (`Error` ไม่ว่าง) · เทสต์ `Back_to_the_box_of_a_send_that_left…` |
| 6 | ปุ่ม Stop ไม่หายตอนมีแต่ pending, ปุ่มยกเลิกซ่อนบนแถว failed | ตรวจไม่ได้ (GUI) | `ChatView.Composer.cs:54-55` (คิว `SyncStopButton` หลัง x:Bind), `:85-128` · ข้อสังเกต: ปุ่ม "ยกเลิก" เติม/ซ่อนเฉพาะใน `ContainerContentChanging` แถวเดิมที่เปลี่ยนจาก "กำลังส่ง" เป็น failed จะอัปเดตก็ต่อเมื่อ ListView สร้าง container ใหม่ (`Render` แทนที่ `PendingItem` ใน `Items` จึงน่าจะเกิด) ต้องดูบนจอ |

## ขอบเขตไฟล์ (ไม่มี git: เทียบเวลาแก้ไขของวันที่ 2026-12-10 และเนื้อหาเทียบกับ GitHub `main` 9eb2a6c)

- **ไฟล์ที่แก้วันนี้และอยู่ในรายการที่อนุญาต**: `Mimi.Core/Net/{Outbox,MimiSocket,MimiApi,NoProgressHandler,ImageCache,ClientHello,CancelFrames}.cs`, `MimiSession.cs`, `ViewModels/ChatViewModel.cs`, `Strings/{en,th}.json`, `Mimi.App/Services/Images.cs`, `Views/ChatView.Composer.cs`, `Controls/{Avatar,AttachmentView}.cs`, `App.xaml.cs`, `tests/Mimi.Core.Tests/*` และ `HANDOFF.md`
- **`App.xaml.cs` (13:00)**: เทียบกับ GitHub ต่างกัน 2 จุด
  - บรรทัด 57 (HttpClient) เป็นของงานนี้
  - บรรทัด 1006-1011 (callback `ShowSettings` ของ Workspace) ตรงกับ constructor ใหม่ใน `Views/Workspace.cs` ที่แก้วันที่ 12-09 จึงเป็นงานรอบ Workspace เมื่อวาน ไม่ใช่ของงานนี้ (ยืนยันจากเวลาไม่ได้ 100% เพราะไฟล์มีเวลาเดียว)
- **นอกรายการแต่เวลาแก้ไขเป็นวันนี้ (13:04 พร้อมกัน 5 ไฟล์)**: `Controls/CardControl.cs`, `Controls/SceneOverlay.cs`, `Controls/StageView.cs`, `Views/ChatView.Stage.cs`, `Views/ManagePage.Agent.cs` → **เนื้อหาเหมือน GitHub `main` ทุกไบต์** (diff ว่าง) แปลว่าถูกแตะแล้วคืนค่า ไม่มีการเปลี่ยนจริง (ตรงกับที่ HANDOFF รอบ 28 บอกว่า "ยังไม่ส่ง width" ที่จุดเหล่านี้)
- ไม่มีการแก้ XAML, `Protocol/*`, `packages/*` (ของ B) · `mimi.json` แก้ล่าสุด 2026-11-04 · ระหว่างรีวิวนี้ไม่มีไฟล์ source เปลี่ยน นอกจากรายงานของ session รีวิว core (`docs/review-wp12-core-2026-12-10.md`)

## บั๊ก

### บั๊กใหม่ (เกิดจากงานรอบ 27–31)

**B1 — สำคัญ: "แทรก" ตอนยังไม่รู้ `clientId` ไม่หยุด turn เดิมบนแอปจริง** (รอบ 29/31)
- สาเหตุที่ 1 `ChatViewModel.cs:1301` ส่ง `chat-send` ก่อน แล้ว `:1309` จึงใส่ `abortAfterSend[clientId]`
  - ในแอป `WinUiDispatcher.Post` เรียกทันทีเมื่ออยู่บน UI thread (`App.xaml.cs:31`)
  - socket Online ทำให้ `Outbox.MarkSent` แจ้ง `Sent` ระหว่าง `session.Send` และ `OnOutbox` (`:213-216`) วิ่งก่อนที่จะมีรายการใน `abortAfterSend` → **โอกาสส่ง abort ครั้งแรกหายไป**
  - หลังจากนั้นจะได้ส่งอีกทีก็ตอน `Sent` (เลื่อนเพราะมี byte) หรือ `Acked`
- สาเหตุที่ 2 `abortAfterSend` จำ `turnSeq` ของตอนกด Enter แต่บนเน็ตช้า `run-start` ของ turn เดิม **มาถึงแอปทีหลัง** `turnSeq` จึงเพิ่มจาก 0 เป็น 1 (`:668-675`) และ `ShouldAbort(0, 1, busy)` เป็นเท็จ (`:1535`) → `NoStopLeft` ไม่ส่ง abort ตลอดไป
  - `run-start` นั้นยังลบ "กำลังหยุด…" ทิ้งทั้งที่ turn เดิมยังไม่หยุด
- วัดได้ (2 รอบเหมือนกัน): `runs\insert-stream-winui-233357\harness.log`
  - ค่าภายใน: `turnSeq=0 abortAfterSend=1` → (10.79 วิ) `turnSeq=1 stopping=False` → `abortAfterSend=0` ไม่มีเฟรม abort/cancel-send ออก
  - turn เดิมวิ่งจนจบ ข้อความที่แทรกเริ่ม 61.4 วิหลัง Enter
  - กรณีเดียวกันด้วย dispatcher แบบเข้าคิว: abort ออก 4 ms, turn เดิมหยุด 622 ms
- เทสต์ของรอบ 29/31 (`An_inserted_message_stops_the_old_turn_only_while_it_still_goes_out` ฯลฯ) ใช้ `QueueDispatcher` จึงไม่เห็น

**B2 — `MimiSession.Ask` ไม่หมดเวลาเมื่อคำขอหาย** (รอบ 27)
- `MimiSession.cs:124-135` รอด้วย `WaitForSilence` ซึ่งนับ byte ทุกตัวรวม pong (`MimiSocket.cs:621, 955-973`) ขณะที่ heartbeat ส่ง ping ทุก 25 วิเสมอ (`:944-947`) → ช่วงเงียบไม่เคยถึง 60 วิ
- GitHub `main` เดิมใช้ `Task.Delay(timeout)` (หมดเวลาได้)
- วัดได้: `runs\ask-lost-233702\harness.log` ส่ง `settings-get` ลง socket ที่ตายเงียบ → แอปต่อใหม่ได้ที่ 37.5 วิ (Online) → `Ask(timeout 60 วิ)` **ยังรออยู่ที่ 240 วิ** · คำขอเดียวกันบน socket ใหม่ตอบปกติ
- ผล: หน้าจัดการที่ `await Ask(...)` ค้างไม่มีกำหนดเมื่อเฟรมหายตอนเน็ตหลุด (รายการใน `asks` ไม่ถูกลบ)

**B3 — วัดความเร็วจาก byte ที่ถอดการบีบอัดแล้ว** (รอบ 28 เปิด deflate แต่ไม่ได้ปรับตัววัด)
- `ClientWebSocketConnection` เปิด permessage-deflate (`MimiSocket.cs:67`) และ `BytesReceived` ส่งขนาดหลัง inflate (`:132`)
- `BytesPerSecond`/`SlowLink` (`:237-268`) จึงสูงกว่าสายจริงหลายเท่า
- วัดได้: `runs\wp1-main-*` ตอนโหลด welcome + ประวัติ 40 ข้อความผ่านลิงก์ 5 KB/s แอปอ่านได้ **40.2 → 21.5 KB/s และ `SlowLink=False`** (ทั้งรอบ proxy นับขาลงได้แค่ 26,189 B)
- ผล: "เครือข่ายช้า (~n KB/s)" ไม่ขึ้นตอนที่ควรขึ้นที่สุด และ `Ask` ไม่ขยายเวลา ×5

**B4 — เล็ก: ชนิด exception ของ HTTP ที่ค้างเปลี่ยนไป** (รอบ 27)
- เดิม `HttpClient.Timeout` โยน `TaskCanceledException` ตอนนี้ `NoProgressHandler` โยน `TimeoutException` (`NoProgressHandler.cs:39, 49, 97`)
- จุดที่ดัก `TaskCanceledException` ไว้รับ timeout จึงไม่ดักแล้ว:
  - `App.xaml.cs:1552` (ตรวจอัปเดต: task ที่ไม่มีใครรอ)
  - `Views/ManagePage.Gallery.cs:234`: อัปโหลดหลายรูป ถ้ารูปหนึ่งค้าง 90 วิ ทั้งชุดหยุดและข้อความ "กำลังอัปโหลด n/total" ค้างบนจอ
  - `Controls/VrmView.cs:129`: ถ้า motion หนึ่งค้าง motion ที่เหลือหายหมดแทนที่จะข้ามแค่ตัวนั้น
- แอปไม่ล่ม (`UnhandledException` ตั้ง `Handled = true`) · จากการอ่านโค้ด ยังไม่ได้ทำให้เกิดจริง

**B5 — เล็ก: เฟรมด่วนหายถ้าเขียนล้มตอนส่งหลัง `hello`/`welcome`** (รอบ 29)
- `MimiSocket.cs:684-697` และ `:721-739` ล้างคิว `urgent` ก่อนวนส่ง
- ถ้า `SendAsync` โยนกลางทาง (socket ใหม่พังทันที) `abort`/`cancel-send` ที่เหลือหายไป ไม่ถูกใส่คืน ต่างจาก `SendOrKeep` ที่ใส่คืน
- จากการอ่านโค้ด ยังไม่ได้ทำให้เกิดจริง

### บั๊กเดิม / ข้อจำกัดที่รู้อยู่แล้ว (ไม่ได้เกิดจากงานนี้ หรือ HANDOFF บอกไว้แล้ว)
- `scripts/slow-link.mjs` หน่วง latency ทีละ chunk แบบต่อคิว ทำให้เกณฑ์ (3) ดูแย่เกินจริง (22.8 วิ เทียบกับ 0.42 วิผ่าน proxy ขนาน) · เป็นไฟล์ของ WP0 รอบ 28 แจ้งไว้แล้ว
- `abort` (fallback) ไปฆ่า turn ใหม่ได้ ถ้า core จบ turn เดิมไปก่อนแล้วแต่แอปยังไม่เห็น `run-finish` · แก้ที่ core (`clientId` ใน `run-start`/`busy`) HANDOFF รอบ 31 บอกไว้แล้ว
- คิว `waiting` (เฟรมธรรมดา) หายถ้าเขียนล้มตอน flush หลัง welcome · มีมาตั้งแต่ GitHub `main`
- `Stop()` ตอนไม่มี turn วิ่งและไม่มี pending ยังส่ง `abort` (เดิมก็ส่ง) ซึ่ง core จะลบแถว `waiting` ของแชตนั้น · ตอนนี้เพิ่ม "กำลังหยุด…" ที่อาจค้างจน turn ถัดไป (`ChatViewModel.cs:1492-1506`)
  - ปุ่ม/Esc กันไว้ด้วย `CanStop` แล้ว จึงเกิดได้เฉพาะจังหวะชนกัน
- ปิดแอป (Quit) ระหว่างยังมีข้อความในคิว: ข้อความหายเงียบ ไม่มีคำเตือน (ข้อ 21) · ไม่ได้อยู่ในแผนโดยตรง แต่งานสั่งให้เทสต์ครอบกรณีนี้

## Prompt สำหรับ agent ที่จะแก้ (ทีละข้อ)

```text
แก้บั๊ก B1 ใน docs/review-wp12-windows-2026-12-10.md เท่านั้น: ใน apps/windows/src/Mimi.Core/ViewModels/ChatViewModel.cs ทาง "แทรก" ที่ยังไม่รู้ clientId ของ turn ที่วิ่ง (abortAfterSend) ต้องส่ง abort ทันทีที่ chat-send ออกไปจริง แม้ dispatcher เรียก OnOutbox แบบ inline บน UI thread (เหมือน WinUiDispatcher ใน App.xaml.cs:27-33) — ใส่ abortAfterSend ก่อนเรียก session.Send หรือเช็ก Outbox หลังส่งว่า FirstSent ไม่ใช่ null แล้ว — และ run-start ของ turn เดิมที่มาถึงช้าต้องไม่ทำให้ ShouldAbort ทิ้งคำสั่งหยุดหรือลบ "กำลังหยุด…" (เช่นนับ turnSeq เฉพาะ run-finish หรือจำว่า turn ไหนวิ่งอยู่ตอนกด Enter) โดยยังรักษากฎเดิมว่า abort ห้ามโดน turn ใหม่ของข้อความที่แทรก; เพิ่ม unit test ใน apps/windows/tests/Mimi.Core.Tests/ViewModelTests.cs ที่ใช้ dispatcher แบบ inline-บน-UI-thread และกรณี run-start มาหลัง Enter ซึ่งต้องล้มบนโค้ดปัจจุบัน; แตะได้เฉพาะ ChatViewModel.cs, ViewModelTests.cs และ HANDOFF.md; ห้าม commit/push/deploy ห้ามแก้ไฟล์ agent ของเจ้าของหรือ mimi.json; รัน dotnet test apps/windows/tests/Mimi.Core.Tests และ MIMI_SLOW_TEST=1 ซ้ำให้ผ่านทั้งหมด, build Mimi.App x64 ให้ 0 error/0 warning แล้วอัปเดต HANDOFF.md รอบใหม่ (รวมผลก่อน/หลังด้วย harness C:\Users\noobc\AppData\Local\Temp\claude\s\815632814378\scratchpad\hx โหมด insert-stream-winui)
```

```text
แก้บั๊ก B2 ใน docs/review-wp12-windows-2026-12-10.md เท่านั้น: MimiSession.Ask (apps/windows/src/Mimi.Core/MimiSession.cs:116-142) ต้องหมดเวลาได้เมื่อคำตอบไม่มา แม้ pong ยังมาทุก 25 วิ — นับ "ความคืบหน้า" เฉพาะ byte ของเฟรมที่ไม่ใช่ pong หรือเฟรมที่กำลังรับอยู่ (มีตัวนับแบบนี้ใน MimiSocket อยู่แล้ว เช่น lastData/Progress) และให้มีเพดานเวลารวม (เช่น 5 เท่าของ timeout) เพื่อไม่ให้ค้างไม่มีกำหนด; เพิ่ม unit test ที่ล้มบนโค้ดปัจจุบัน (socket ปลอมตอบ pong ตลอดแต่ไม่ตอบคำขอ → ต้องได้ TimeoutException) และให้เทสต์เดิม "ไม่ตัดระหว่างมี byte" ยังผ่าน; แตะได้เฉพาะ MimiSession.cs, Net/MimiSocket.cs (ถ้าจำเป็นต้องเปิดค่า), apps/windows/tests/ และ HANDOFF.md; ห้าม commit/push/deploy ห้ามแก้ไฟล์ agent ของเจ้าของหรือ mimi.json; รัน dotnet test (ปกติ และ MIMI_SLOW_TEST=1) ซ้ำให้ผ่านทั้งหมด, build Mimi.App x64 ให้ 0/0 และอัปเดต HANDOFF.md
```

```text
แก้บั๊ก B3 ใน docs/review-wp12-windows-2026-12-10.md เท่านั้น: ใน apps/windows/src/Mimi.Core/Net/MimiSocket.cs ค่า BytesPerSecond/SlowLink ต้องสะท้อนความเร็วบนสายจริงเมื่อเปิด permessage-deflate (ตอนนี้นับขนาดหลัง inflate จาก ClientWebSocket.ReceiveAsync ลิงก์ 5 KB/s จึงอ่านได้ 21–40 KB/s และ SlowLink=False) — เช่นประมาณจากเวลาที่เฟรมใช้ หรือหารด้วยอัตราบีบอัดที่วัดได้ โดยไม่แตะการนับ liveness (BytesReceived ยังต้องเกิดทุก chunk); เพิ่ม unit test ที่ล้มบนโค้ดปัจจุบัน; แตะได้เฉพาะ Net/MimiSocket.cs, apps/windows/tests/ และ HANDOFF.md; ห้าม commit/push/deploy ห้ามแก้ไฟล์ agent ของเจ้าของหรือ mimi.json; รัน dotnet test (ปกติ และ MIMI_SLOW_TEST=1) ซ้ำให้ผ่านทั้งหมด, build Mimi.App x64 ให้ 0/0, วัดซ้ำผ่าน scripts/slow-link.mjs (5kb/3kb/300ms) ว่า "เครือข่ายช้า" ขึ้นตอนโหลดประวัติแชต แล้วอัปเดต HANDOFF.md
```

```text
แก้บั๊ก B4 ใน docs/review-wp12-windows-2026-12-10.md เท่านั้น: apps/windows/src/Mimi.Core/Net/NoProgressHandler.cs ต้องโยน TaskCanceledException ที่มี TimeoutException เป็น InnerException (แบบเดียวกับ HttpClient.Timeout) แทน TimeoutException เปล่า เพื่อให้จุดเรียกเดิมที่ดัก TaskCanceledException (App.xaml.cs:1552, Views/ManagePage.Gallery.cs:234, Controls/VrmView.cs:129) ยังทำงาน และตรวจว่า MimiApi.Transient ยังนับเป็น transient; ปรับ NoProgressTests ให้ตรงและเพิ่มเทสต์ชนิด exception; แตะได้เฉพาะ NoProgressHandler.cs, MimiApi.cs (ถ้าจำเป็น), apps/windows/tests/ และ HANDOFF.md; ห้าม commit/push/deploy ห้ามแก้ไฟล์ agent ของเจ้าของหรือ mimi.json; รัน dotnet test (ปกติ และ MIMI_SLOW_TEST=1) ซ้ำให้ผ่านทั้งหมด, build Mimi.App x64 ให้ 0/0 และอัปเดต HANDOFF.md
```

```text
แก้บั๊ก B5 ใน docs/review-wp12-windows-2026-12-10.md เท่านั้น: ใน apps/windows/src/Mimi.Core/Net/MimiSocket.cs (Loop บรรทัดราว 684-697 และ 721-739) เฟรมด่วน (abort/cancel-send/permission-response) ที่ถูกล้างออกจากคิว urgent แล้วเขียนไม่สำเร็จเพราะ socket พัง ต้องกลับไปหัวคิว urgent เพื่อออกบน socket ถัดไป (เหมือน SendOrKeep) โดยไม่ส่งซ้ำตัวที่ออกไปแล้ว; เพิ่ม unit test ด้วย IWebSocketConnection ปลอมที่โยนตอน SendAsync หลัง hello ซึ่งต้องล้มบนโค้ดปัจจุบัน; แตะได้เฉพาะ Net/MimiSocket.cs, apps/windows/tests/ และ HANDOFF.md; ห้าม commit/push/deploy ห้ามแก้ไฟล์ agent ของเจ้าของหรือ mimi.json; รัน dotnet test (ปกติ และ MIMI_SLOW_TEST=1) ซ้ำให้ผ่านทั้งหมด, build Mimi.App x64 ให้ 0/0 และอัปเดต HANDOFF.md
```

ช่องว่างเรื่องเทสต์ (ไม่ใช่บั๊ก แต่งานสั่งไว้) — ทำพร้อม B1 หรือแยกก็ได้:

```text
เติมเทสต์ที่ขาดตาม docs/review-wp12-windows-2026-12-10.md ข้อ 21 เท่านั้น: ใน apps/windows/tests/Mimi.Core.Tests เพิ่มเทสต์ "ack ซ้ำ" (chat-ack แล้วตามด้วย echo chat-message และ chat-ack ซ้ำของ clientId เดียวกัน → แถว pending หายครั้งเดียว ไม่มีสถานะแปลก ไม่ส่งซ้ำ) และ "ปิดแอประหว่างคิว" (MimiSession.End/Socket.Stop ขณะ Outbox ยังมีรายการ → บันทึกพฤติกรรมจริงไว้ในเทสต์ แล้วเขียนใน HANDOFF.md ให้เจ้าของตัดสินใจว่าจะเตือนก่อนปิดหรือไม่ — ห้ามเพิ่มคำเตือนใน App เอง); แตะได้เฉพาะ apps/windows/tests/ และ HANDOFF.md; ห้าม commit/push/deploy ห้ามแก้ไฟล์ agent ของเจ้าของหรือ mimi.json; รัน dotnet test (ปกติ และ MIMI_SLOW_TEST=1) ซ้ำให้ผ่านทั้งหมด และอัปเดต HANDOFF.md
```

## สิ่งที่เจ้าของต้องลองด้วยมือ (GUI ยังไม่มีใครเปิดดูเลย)

ตั้งลิงก์ช้าก่อน: เปิด core ในเครื่องแล้ว `node scripts/slow-link.mjs --listen 127.0.0.1:8788 --target 127.0.0.1:8787 --down 5kb --up 3kb --latency 300ms` แล้วให้แอปต่อ `http://127.0.0.1:8788` (ดู `docs/slow-link.md`) · ลองที่ DPI จริงของจอ 1440p

1. **แถว pending**: ส่งข้อความตอนลิงก์ช้า แล้วดูว่า
   - ข้อความ "กำลังส่ง… ลองใหม่ครั้งที่ n/8" อ่านง่าย
   - ปุ่ม "ยกเลิก" ที่โค้ดเติมเข้าไปในฟอง อยู่ตำแหน่งที่ถูก ไม่ทับข้อความ
   - กดยกเลิกแล้วข้อความกลับกล่องพิมพ์
2. **ส่งไม่สำเร็จ**: ปิด slow-link ทิ้ง ส่งข้อความ รอ ~3 นาที แล้วดูว่า
   - แถวขึ้น "ส่งไม่ได้หลังลองใหม่ 8 ครั้ง" พร้อมปุ่ม ส่งใหม่ / กลับกล่อง
   - ปุ่ม "ยกเลิก" ที่เติมจากโค้ดต้อง **หายไป** บนแถวนี้
   - เปิด slow-link กลับ กด "ส่งใหม่" → ต้องถึงแค่สำเนาเดียว
3. **ปุ่ม Stop ตอนมีแต่ pending** (ไม่มี AI ตอบอยู่): ปุ่ม Stop ต้องโผล่และไม่กะพริบหาย · กด = ยกเลิกข้อความนั้น
4. **Esc, Esc**: ระหว่าง AI ตอบ ให้ส่งข้อความเข้าคิว
   - Esc ครั้งแรก: ข้อความกลับกล่อง
   - Esc ครั้งที่สอง (ไม่แก้ข้อความ) ต้องหยุดคำตอบ · ลองทั้งข้อความบรรทัดเดียวและหลายบรรทัด (Shift+Enter)
5. **"กำลังหยุด…"** ต้องขึ้นทันทีที่กด Stop และอยู่หน้าสุดของแถบสถานะ แล้วหายเมื่อหยุดจริง
6. **แทรก (Enter ระหว่าง AI ตอบ) บนลิงก์ช้า**: **ตอนนี้คาดว่าจะเห็นบั๊ก B1** — กด Enter เร็ว ๆ หลัง AI เริ่มตอบ แล้ว AI ตอบเดิมต่อจนจบ ข้อความใหม่ต้องรอ · ลองซ้ำหลังแก้ B1
7. **ตัวชี้ "เครือข่ายช้า (~n KB/s)"**: ตอนเปิดแชตที่มีประวัติยาวบนลิงก์ 5 KB/s **ตอนนี้คาดว่าจะไม่ขึ้น** (บั๊ก B3)
8. **รูป**: รูปประจำตัวและรูปในแชตต้องคมที่ DPI จริง · ก่อนรูปมาต้องเห็นกล่องเทา "🖼 ชื่อไฟล์" · กดรูปแล้วได้รูปเต็มขนาด · ปิดแล้วเปิดแอปใหม่ รูปเดิมต้องขึ้นเร็ว (มีแคชที่ `%LOCALAPPDATA%\Mimi\image-cache`)
9. **อัปโหลดไฟล์ ~200 KB** บนลิงก์ช้า แล้วฆ่า slow-link ระหว่างทาง ~20 วิแล้วเปิดใหม่ → ไฟล์ต้องส่งต่อจนครบและเปิดได้
10. **หน้าจัดการ (ตั้งค่า/agent)** ตอนเน็ตหลุดแล้วกลับ: ถ้ามีปุ่มหรือหน้าที่ค้าง "กำลังโหลด" ไม่จบ = อาการของ B2
11. **ลิงก์จริง** (มือถือแชร์เน็ตหรือ Railway): deflate ผ่าน proxy จริงได้ไหม (ถ้าพังแอปจะต่อ `?deflate=0` เองหลังพัง 2 ครั้ง)
12. **Quit จากถาด** ตอนยังมีข้อความ "กำลังส่ง…": ตอนนี้ข้อความหายเงียบ ไม่มีคำเตือน — ตัดสินใจว่ายอมรับได้หรือต้องการคำเตือน
