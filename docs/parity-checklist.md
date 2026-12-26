# Mimi เทียบ opencode / Claude Code / Cursor — checklist (2026-11-28)

คำถามของเจ้าของ: "ระบบเทียบเท่า opencode, claude code, cursor ยัง — ถ้ายังทำ checklist มาเลย"
เอกสารนี้เทียบ**ข้อเท็จจริงจากโค้ด** ของ Mimi (core `packages/core`, pc-agent, แอป Windows) กับฟีเจอร์ที่สามผลิตภัณฑ์ประกาศ
ณ พ.ย. 2026 (opencode v2.3, Claude Code 2.1.332, Cursor 3.31) พร้อมข้อสรุปว่าอะไรต้องทำเพิ่ม

**สรุปสั้น:** Mimi ในฐานะ "แพลตฟอร์ม agent" มีเกือบทุกหมวดหลัก (agent แบบกำหนดเอง, skills ใช้รูปแบบ Claude ได้เลย,
MCP, สิทธิ์แบบ ask/allow/deny + plan, sub-agent, การจัด context/compaction, rewind, งานเบื้องหลัง) —
แต่**ไม่ใช่เครื่องมือเขียนโค้ดใน IDE** หมวดที่ขาดจริงและควรทำมี 4 หมวด: **hooks, โค้ดอ่านโปรเจกต์ (indexing/LSP),
config ระดับโปรเจกต์, plugin ecosystem แบบ package** — **ทั้งสี่หมวดเติมแล้วหมดในรอบ 2026-11-29** (ดูท้ายเอกสาร)

## ตารางเปรียบเทียบ

| หมวด | ฟีเจอร์ | opencode | Claude Code | Cursor | Mimi | หมายเหตุ |
|---|---|---|---|---|---|---|
| พื้นที่ทำงาน | หน้าจอหลัก | TUI + desktop + มือถือ + SDK | CLI + IDE ext + desktop + web + มือถือ | IDE + Agents Window + CLI + cloud + มือถือ | **เว็บ + แอป native 3 แพลตฟอร์ม + core self-host** | คนละประเภท: Mimi เป็นผู้ช่วยส่วนตัว ไม่ใช่ IDE |
| Agent | กำหนด agent เอง (prompt/โมเดล/เครื่องมือ) | ✅ หลายตัว สลับได้ | ✅ custom agents | ✅ (agent เดียวต่อ chat + Projects) | ✅ `agents/<ชื่อ>/agent.md` + หน้าจัดการ + Overseer สร้างให้ | Mimi แถม 7 ช่องโมเดลต่อ agent (chat/small/vision/…) |
| Agent | sub-agent / มอบงานข้าม agent | ✅ (background subagents) | ✅ (subagents + dynamic workflows) | ✅ (Projects = coordinator มอบงาน) | ✅ `send_to` (delegate/handoff), `send_agents` ขนาน, งาน `developer` มี sub-agent ในตัว | ระดับเทียบกันได้; ของ Mimi มี `can_message` allowlist |
| Agent | โหมด plan / ขออนุญาตก่อนแก้ | ✅ permissions | ✅ โหมด Auto/Manual/Accept-edits/Plan | ✅ โหมด Agent/Ask/Plan/Debug | ✅ `permission_mode: plan` + `plan_set`/`todo_*` + ประตู ask/allow/deny ต่อเครื่องมือ | เทียบเท่า |
| Agent | agent สร้าง/แก้ agent และระบบให้ (self-setup) | ❌ | ❌ | ❌ | ✅ **AI Overseer** + `overseer_powers` ให้ agent ใดก็ได้ | จุดแข็งของ Mimi ที่คู่แข่งไม่มี |
| Skills | รูปแบบ SKILL.md (open standard) | ✅ | ✅ (มาตรฐานนี้เป็นของ Claude เอง) | ✅ (อ่าน AGENTS.md; skill ผ่าน plugin) | ✅ **เข้ากันรูปแบบ Claude โดยตรง** (import .md/.zip, `metadata`/`allowed-tools` ผ่าน, `skill_create` ให้ agent เขียนเอง) | เทียบเท่า |
| Skills | เรียกด้วย slash command | ✅ /commands | ✅ /ชื่อสกิล | ✅ /goal /loop | ✅ **ทำแล้ว (2026-11-29)** — `/ชื่อสกิล` ในช่องแชต → core สั่ง `use_skill` ทันที + autocomplete บนเว็บ | `chat/engine.ts` (`slashCommand`) + `feature-chat.js` |
| MCP | client (ใช้ tool จาก server อื่น) | ✅ | ✅ | ✅ | ✅ stdio/HTTP/SSE + `runsOn: pc` + secret templating + untrusted กัน shell | เทียบเท่า (Mimi รัน MCP บนเครื่องผู้ใช้ได้ด้วย) |
| MCP | ตัวเองเป็น MCP server / skill จาก MCP | ❌ | ✅ (skills from MCP) | ✅ (MCP Apps) | ✅ **ทำแล้ว (2026-11-29)** — `/mcp` (Streamable HTTP) เปิดเครื่องมือ read-only ให้ opencode/Claude Code ด้วยโทเค็น `MIMI_MCP_TOKEN` | `mcp/server.ts` · skill จาก MCP = ข้อ 7 ยังเหลือ |
| Plugin | ระบบ plugin (โค้ดของคนอื่นขยายแอป) | ✅ (npm package + hooks + ตลาด) | ✅ (plugin/marketplace) | ✅ | ✅ ทางต่อครบ (custom tool/MCP/node/skill/pack — `docs/plugins.md`) + **pack จาก URL เดียวทำแล้ว (2026-11-29)** (`pack-install {url, sha256?}` นอกเหนือไฟล์ + `MIMI_PACK_CATALOG_URL`) | ตลาดกลางไม่มีโดยตั้งใจ — ผู้ดูแลเลือกต้นทางเอง |
| Hooks | lifecycle hooks (ก่อน/หลัง tool, SessionStart…) | ✅ (plugin hooks ทุกจุด) | ✅ PreToolUse/PostToolUse/SessionStart… | ❌ (ไม่เปิด) | ✅ **ทำแล้ว (2026-11-29)** — `user/hooks.json`: PreToolUse (กั้นก่อนประตูสิทธิ์)/PostToolUse/SessionStart/TurnEnd · shell/http/mcp | `hooks/hooks.ts` + `agent-loop.ts` + `chat/engine.ts` · ดู `docs/plugins.md` หัวข้อ 9 |
| เครื่องมือ | อ่าน/แก้ไฟล์หลายไฟล์, grep, shell เบื้องหลัง | ✅ | ✅ | ✅ | ✅ `read_file`/`write_file`/`edit_file`/`apply_patch`(multi-file, rollback)/`grep`/`find_files`/`find_symbols`(outline)/`web_fetch`/`run_shell`+`shell_output/stop`/`workspace_*` (checkpoint+diff+undo) | เทียบเท่าเชิงเครื่องมือ (web_fetch/find_symbols เพิ่ม 2026-11-29) |
| เครื่องมือ | git | ✅ | ✅ | (ผ่าน shell) | ✅ `git_*` (commit แต่ **ไม่ push/merge และกันไฟล์ลับ**) | โดยตั้งใจปลอดภัยกว่า |
| เครื่องมือ | เบราว์เซอร์ (agent ขับ) | ⚠️ (ผ่าน MCP/plugin) | ✅ | ✅ | ✅ CDP 15 เครื่องมือ + **computer use แอป native** + ยืมเบราว์เซอร์ผู้ใช้ (ดีไซน์) | Mimi แข็งเรื่อง computer-use กว่า |
| โค้ด | codebase indexing / LSP / ไปที่ definition | ❌ (grep) | ✅ (code intelligence) | ✅ (vector index + Instant Grep) | ✅ **เบาแล้ว (2026-11-29)** — `find_symbols`: outline class/function/method/type พร้อมไฟล์:บรรทัด (TS/JS, Python, C#, Go, Java) แดช `grep` | `pc-agent/tools/symbols.ts` · LSP/vector index ยังเป็นทางยาว |
| โค้ด | diff/แก้ใน editor (inline) | ✅ | ✅ | ✅ (จุดขาย) | ❌ แก้ผ่านเครื่องมือ ผลโชว์ในแชต/Workspace — Workspace ของแอปเป็นของคน ไม่ใช่ของ agent | ยอมรับได้ตามประเภทสินค้า |
| Session | หลาย session, สลับ, ค้นหาข้าม session | ✅ (tabs, /sessions) | ✅ | ✅ | ✅ ค้นหาทุกแชต (`search`), เปิด session เก่า, `list_sessions`/`read_session`/`search_history` ให้ agent | เทียบเท่า (ทำแล้วรอบนี้ตรวจซ้ำ) |
| Session | ส่งแทรก/คิวระหว่าง AI ตอบ | ✅ steer/queue | ✅ (queue) | ✅ (steering) | ✅ **ทำรอบนี้** — Enter เข้าคิว / Ctrl+Enter แทรก (แอป Windows สลับได้) | realtime.md 4 + reducer ของแอป |
| Context | compaction/สรุปอัตโนมัติ + มาตรวัด | ✅ /compact | ✅ อัตโนมัติ | ✅ อัตโนมัติ | ✅ สรุป rolling + มาตรวัด context % ในหัวแชต + งบรายวัน + ชั่วโมงเงียบ | เทียบเท่า |
| Context | ความจำถาวร (memory) | ⚠️ per-project instructions | ✅ CLAUDE.md + auto memory | ✅ rules + AGENTS.md | ✅ 3 ชั้น (profile/preferences + topic files + persona) + `profile.json` | ต่างแนว: ของ Mimi เป็น memory ผู้ใช้ ไม่ใช่ repo rules |
| Context | ไฟล์กฎระดับโปรเจกต์ (AGENTS.md ฯลฯ) | ✅ AGENTS.md | ✅ CLAUDE.md | ✅ .cursor/rules + nested AGENTS.md | ✅ **ทำแล้ว (2026-11-29)** — อ่าน `AGENTS.md`/`CLAUDE.md`/`.mimi/rules.md` จาก projectRoots (หรือโฟลเดอร์ที่อนุญาตถ้าไม่มี root) ใส่ prompt ทุก agent อัตโนมัติ | `loop/project-rules.ts` · `.mimi/` ต่อโปรเจกต์เริ่มที่ rules.md แล้ว |
| ความปลอดภัย | ประตูสิทธิ์ + ปฏิเสธ action | ✅ | ✅ (+ auto classifier) | ✅ | ✅ risk-based + per-agent + grants + **ประตู consent ที่สองบนเครื่องผู้ใช้** + กัน untrusted+shell | ของ Mimi แข็งกว่าเพราะมีสองชั้น |
| ความปลอดภัย | กัน prompt injection | บางส่วน | บางส่วน | บางส่วน | ✅ รั้ว untrusted-content กับ shell บังคับในระดับ core | จุดแข็ง |
| ย้อนกลับ | undo การแก้ไฟล์/checkpoint | ✅ /undo | ✅ checkpoints (100 ล่าสุด) | ✅ checkpoints | ✅ file snapshots + rewind แชต + task recipes มี undo receipt + `workspace_undo` | เทียบเท่าในงานที่ Mimi ทำ |
| งานเบื้องหลัง | agent รันต่อเบื้องหลัง/ตามเวลา | ⚠️ | ✅ background agents + schedule | ✅ cloud background agents | ✅ trigger cron/webhook/chat/telegram + งาน task ที่พักได้ + kill switch | เทียบเทียบได้ (Mimi มี workflow engine เต็มชุดที่คู่แข่งไม่มี) |
| ใช้แผนรายเดือน | ใช้ subscription แทน API key | ⚠️ (provider มาตรฐาน) | ✅ (ตัวเองคือ Claude) | ✅ (ตัวเองคือ Cursor) | ✅ **Claude ผ่าน Claude Code + ChatGPT plan + API 200+ จาก Models.dev** | เทียบเท่า |
| ภาพ/เสียง | โมเดลหลายทาง (vision/TTS/รูป/วีดีโอ) | ❌ | ⚠️ | ✅ (image gen) | ✅ `read_document`/`generate_image`/`generate_video`/`text_to_speech` + ถอดเสียงในแชต | เกินคู่แข่ง (ไม่ใช่สินค้าเดียวกัน) |

## สิ่งที่ควรทำต่อ (เรียงตามคุณค่าต่อ "เทียบเท่า")

**ทำแล้วหมด (2026-11-29) ยกเว้นข้อ 7:**

1. ~~Slash commands~~ **ทำแล้ว** — core `chat/engine.ts` จับ `/ชื่อ` → บอก run ให้เรียก `use_skill` ทันที (ข้อความที่เก็บยังเป็นข้อความที่พิมพ์) + autocomplete บนเว็บ (`feature-chat.js`, ใช้กล่องเดียวกับ @mention)
2. ~~Hooks~~ **ทำแล้ว** — `user/hooks.json` สี่ event (PreToolUse/PostToolUse/SessionStart/TurnEnd) สามชนิด (shell/http/mcp); PreToolUse ประเมิน*ก่อน*ประตูสิทธิ์ exit 2 = กั้น; ล้มเหลวแค่โน้ต ไม่พัง turn — ดูหัวข้อ 9 ใน `docs/plugins.md`
3. ~~โปรเจกต์โปรไฟล์~~ **ทำแล้ว** — `loop/project-rules.ts` อ่าน `AGENTS.md`/`CLAUDE.md`/`.mimi/rules.md` จาก projectRoots (ไม่มี root ก็โฟลเดอร์ที่อนุญาต) ใส่ `promptExtras` ทุก run (cache ต่อ mtime, จำกัด 20k/ไฟล์ 40k/รวม)
4. ~~find_symbols~~ **ทำแล้ว (เบา)** — `pc-agent/tools/symbols.ts`: regex outline ต่อภาษา (TS/JS, Python, C#, Go, Java) + กรอง name/kind — LSP/tree-sitter/vector index คือทางยาวต่อไป
5. ~~pack จาก URL~~ **ทำแล้ว** — `pack-preview`/`pack-install {url, sha256?}` (https, ≤4 MB, 5 วิ) + ช่องลิงก์บนหน้า Hub → แพ็ก; เช็ค sha256 ได้ถ้ามีค่าแฮชจากผู้จัด
6. ~~Mimi เป็น MCP server~~ **ทำแล้ว** — `POST /mcp` (MCP `2025-06-18` Streamable HTTP) ด้วยโทเค็น `MIMI_MCP_TOKEN`: เปิดเฉพาะ tool risk `read` (เมล/ปฏิทิน/memory/ค้นหา/gallery/find_symbols…), ผ่าน executor เดียวกับของ agent, บันทึกลงรายงานค่าใช้จ่าย
7. **Skills จาก MCP** (อ่าน skill ที่ server MCP ประกาศ แบบ Claude Code 2.1.332) — เหลืออย่างเดียว

หมวดที่ **ไม่ควรไล่ตาม** เพราะเป็นสินค้าคนละประเภท: Tab autocomplete, inline diff ใน editor, cloud VM รันโค้ด
(คู่สัมพันธ์ของ Mimi คือ Workspace ในเครื่อง + PC agent ที่ได้รับอนุญาตแล้ว)

## ผลตรวจ tools รอบ 2026-11-29 (ข้อ 7 ของงานรอบนี้)

นับจาก registry จริง (pc 82 + core-side families) เทียบชุดเครื่องมือของ opencode/Claude Code:

- **เติมแล้วรอบนี้**: `find_symbols` (outline 5 ภาษา) + **`web_fetch`** — อ่านหน้าเว็บ/API หนึ่ง URL เป็นข้อความ
  (แบบ WebFetch ของ Claude Code) ผ่าน `safeFetch` กัน LAN/redirect เหมือน custom tool — เดิมมีแต่ `web_search`
  กับเบราว์เซอร์ของ agent ซึ่งหนักกว่า
- **ครบแล้วเทียบกันได้**: ไฟล์อ่าน/เขียน/patch, grep/find_files, shell หน้า/หลัง, git (ไม่ push/merge โดยตั้งใจ),
  workspace checkpoint/undo, todo/plan, sub-agent (`send_to`/`send_agents`/task), web search/fetch, browser 15 ตัว,
  computer use, memory/sessions/rewind
- **ยังขาดจริง (ถ้าจะไล่ต่อ)**: (ก) LSP/ไปที่ definition/rename — `find_symbols` เป็น regex outline เบา ๆ เท่านั้น,
  (ข) NotebookEdit (.ipynb) — ไม่มีเครื่องมือจัดการ notebook, (ค) code index แบบ embeddings (knowledge base
  ยังเป็นเอกสาร ไม่ใช่โค้ด), (ง) **skills จาก MCP** — ข้อสุดท้ายของลิสต์ด้านบน
