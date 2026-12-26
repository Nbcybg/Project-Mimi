# Changelog

## 0.12.1 - 2026-12-26

### Fixed

- **"A server on this computer" starts again (Windows app).** In the zip and the installer the core stopped at once with a Node error, because links between its own packages became copied folders. The build folder still had the links, so tests there passed. The release now starts the core from the unpacked zip and from the installed app before anything goes out.

## 0.12.0 - 2026-12-26

- **"Do it in the Workspace" under an answer with code (Windows app).** An answer holding a whole page, a long JSON file
  or a long block of code now has a button that opens a new coding session with your own request waiting in the message
  box. Nothing is sent until you press send, and words already typed there are kept.
- **Small repairs in the chat (Windows app).** A message of several lines now reaches the core with proper line breaks,
  so code typed or pasted into it is drawn as code on every device. Turning the wheel over a code block moves the chat
  and no longer slides the block sideways. An answer coming in no longer says "sending" while another message waits.
- **Code blocks in colour (Windows app).** Comments, text, numbers and keywords have their own colours in the chat and
  the Workspace, in the common languages, JSON and HTML (with the script and style inside it). A language it does not
  know stays plain.
- **See what a turn changed, and take it back (Windows app, coding sessions).** An answer that changed files now ends
  with a box such as "Changed 3 files +120 -30". It opens to each file with its own numbers, and pressing one shows
  its diff. Undo puts back only the files that turn changed; a file changed again since is named and left alone unless
  you choose otherwise, what it replaces is backed up first, and Redo takes the undo back. It works in folders with
  and without git, never moves your branch, index or stashes, and only a press of the button can start it. Files
  ignored by git, files over 10 MB and changes a background command makes later are not covered; the box says so.
  The Changes tab shows the numbers per file too. The saved copies stay on this computer (see PRIVACY.md) and can be deleted from the box.
- **Mimi can make files in the chat.** Ask for a file and the assistant writes it: Word, PDF, plain text, Markdown, CSV
  that Excel opens in Thai, JSON or a whole web page in one .html. It asks before it writes, never replaces a file that is
  there, and makes nothing that Windows would run on a double click. The assistant you already have gets this without a
  change to its settings; untick `export_document` to take it away.
- **Enter while Mimi is answering now queues (Windows app).** The message waits for the answer to end, as in the Workspace
  and on the web, and is shown under the answer it waits for; Ctrl+Enter stops the answer and goes first, also ahead of
  messages already waiting (this needs the server of this version too). The send button does the same as Enter. The ⌃↵ button beside
  the message box swaps the two, and a choice made there before is kept.
- **The only allowed folder can be the project folder.** With one folder allowed on the computer, a Workspace session opened
  in that folder was refused every tool. It works now. Agents limited to their own folders, and coding jobs that run
  unattended, still need a folder inside it.
- **The setup wizard waits for a main model.** On a fresh install it let a new user go on without choosing one, and the first
  message failed with "Unknown provider". It now stays on that step until a model is chosen.
- **A stray key cannot allow anything on this computer (Windows app).** The question of the PC agent comes to the front while you
  may be typing, and Windows takes the letter Y for "Yes". A letter alone, or a click in the box's first half second, no longer counts.
- **Readable over any picture (Windows app).** In the dark theme the round buttons, the times and the small notes of a chat had
  almost no contrast over a bright background picture; they now have their own dark backing.
- **Finishing a side room says what it does (Windows app).** "Finish and summarize" shows that it is summarizing, cannot be
  pressed twice meanwhile, and says when the summary is in the main room.
- **No more empty bubbles.** A step in which the model sent only a line break before using a tool showed a bubble with
  nothing but the time in it.
- **Maps: other services, and fewer requests.** The place search and the map pictures can come from another service, or be
  switched off, with a setting on the server (`MIMI_MAP_SEARCH_URL`, `MIMI_MAP_TILE_URL`, `MIMI_MAP_ATTRIBUTION`). Map
  pictures already stored are found again after a restart instead of being fetched anew.
- **Credits.** OpenStreetMap and its license are named on the credits page, and the Windows app carries the licenses of the
  packages inside it (`licenses/windows-packages.txt`).
- **Pictures and maps in the chat (Windows, web and phone).** Asking for a place shows a real map with numbered pins, the
  list of places and a directions button. Comparing products shows a picture of each, the price, the shop's link and
  whether it fits your budget. Mimi looks for the pictures itself, keeps them with the chat, and in a narrow window the
  products stand under each other. Agents that can search the web get both without a change to their settings. The map
  comes from OpenStreetMap.
- **Reading a shop's page keeps the price and picture** the page declares. Searching the web needs a key or a service of
  your own (next item): with neither, searches go to DuckDuckGo, which often refuses.
- **Choose your search service (Windows, web and phone).** Hub → Search services lists Serper, Brave, Exa, Tavily,
  SerpApi, SearchApi, Bright Data, DataForSEO and DuckDuckGo with their logos and where each stands, a link to get a key and a "Try a search" button that shows real results or says what
  is wrong. Pick the one to use first; the others stay in reserve. A service that is not listed can be added by its
  address: a SearXNG of your own, or any service that answers with JSON. It is tried once before it is saved. Google and
  Bing give no search keys to new customers any more; their cards lead to the services that hand on their results, and
  those let you choose between the two. The search
  keys moved here from Tool keys and keep their values.
- **The Workspace can look things up (all apps).** A coding session asks a separate reader for the web (`ask_web`, now
  with several searches at once) instead of saying it has no web tools.
- **Git history in the Workspace (Windows app).** A new tab shows the tree of branches and commits, with the branch and
  tag names and where the folder stands now. A commit opens to its message and files, a file to its changes. Open it
  from the "+" of the side panel or by pressing the branch name under the message box. It only looks: nothing is checked
  out, committed or downloaded.
- **Changes tab: file names and safety (Windows app).** Files with Thai names are listed by their name instead of by
  numbers. Looking at a folder's changes no longer starts a program that the folder's own git settings name (file
  watcher, filters, external diff, text converter).
- **Workspace: easier to read, and it no longer freezes (Windows app).** The conversation, the plan and the message box use
  a Thai font with loops. Tables are drawn as tables and links can be pressed. "See diff" in a folder without git says so
  instead of hanging the app. Question and permission cards stay still while an answer streams, so they can be pressed.
- **See the exact text sent to the model (Windows app).** The Workspace's Usage tab has "See what was sent to the model":
  the system text, the tools and every message as the last call sent them, with keys and passwords covered.
- **Easier to start (Windows app).** "Use this computer" is the first button of the connect page. The setup wizard says
  what a key is and where to get a free one, folds the monthly plans away, and "Next" prepares the assistant for you.
  Buttons that need a sign-in say so instead of doing nothing. The menu entry of the Workspace is now called Workspace.
- **Errors and permissions in plain words (Windows and web).** A failed answer says what to do about it and has a "Try
  again" button; the code stays under it. A permission card asks in a sentence, with the raw input folded away. A turn
  that failed in the Workspace stays in the conversation after a restart.
- **Code in answers (Windows and web).** A code block names its language and has a "Copy" button in words; the Windows app
  can save it as a file. `[name](address)` is a link, wide tables scroll sideways instead of breaking words, and the mouse
  wheel over code or a comparison moves the chat.
- **Workspace: pages and changes (Windows app).** An HTML file the agent wrote has a "View page" button that opens it in the
  Browser tab. The Changes tab can show only what the latest turn wrote. Files have a right-click menu. The working
  line counts the seconds, and Send and Stop are both there while an answer runs.
- **An answer always ends in words.** When a turn reaches its limit of rounds, the model is asked once more to sum up what
  it has. A slow summary of the last session no longer holds up the first message of a new one, and reading a web page
  for a question gives up after 40 seconds and uses the page itself.
- **Tools you untick stay off.** `map_search` and `show_comparison` came back after they were unticked for an agent.
- **Kinds of places in your language.** Place cards say "ร้านสะดวกซื้อ" or "Convenience store", not the map's own tag.
- **Fixed (Windows app):** the Workspace redrew its conversation without a pause; the terminal stayed black after the folder
  was changed; opening a file marked it as edited; `localhost` without `http://` was refused as an address.
- **A new chat follows its answers (Windows app).** The first messages of a new chat no longer arrive below the screen.
- **Workspace: a Usage tab and a station rail (Windows app).** The Usage tab shows the context against the
  model's window, the cache share, tokens and cost of the session and of its whole fork tree, a graph of the
  context per model call with a forecast, what fills the context, and the newest turn with a running clock. A
  price nobody knows is written as "price unknown", never US$0.00. The rail beside the chat has one dot per
  message to jump to and shows where forks left the conversation.
- **Motion and status lines (Windows app).** A thinking pill with a clock, short movement for lists, chips, cards and
  sections that fold, and a soft top edge on the character screen's messages. Status lines name the agent that is
  answering instead of the app. The web app names the agent too.
- **Every shortcut in one list (Windows app).** Ctrl+/ shows all keys in groups, taken from one catalogue; F1 on the
  guide opens it as well.
- **Copy and paste (Windows app).** Copy a message as text or Markdown, paste files and pictures into the message box,
  and press ↑ in an empty box to bring back the last message you sent.
- **Tool rows open to their input and output (Windows app).** JSON is drawn as a tree that folds, in live and in stored
  answers: the core now sends each call's id, input, result and output with the history.
- **Triggers say when they ran or failed.** A finished or failed trigger is a real notification instead of a silent
  inbox note, and the Windows app catches up on the ones it missed while it was offline.
- **The Workspace's Browser tab is part of the window (Windows app).** Pages open inside the panel with the Chromium
  engine of Windows (WebView2), with back, forward, reload, drawing on the page and "open in this computer's browser".
  The separate Firefox window is gone; sign in to your sites once more, or import. The agent's own browser is unchanged.
- **Import from another browser (Windows app).** Mimi lists the browsers found on this computer (Edge, Chrome, Brave,
  Vivaldi, Opera, Firefox) and takes only what you tick: history from all of them, cookies from Firefox or from a
  cookie file you exported, site by site. Edge, Chrome and the others lock their cookies, and Mimi leaves that lock
  alone. Saved passwords are not imported. Everything stays on this computer.
- **Workspace: shortcuts and live files (Windows app).** A keyboard button, Ctrl+/ and F1 open the list of shortcuts, and
  the Files tab follows files that an agent or another program writes.
- **Fixed (Windows app):** sections that fold (Help, agent form, workflows) opened blank; popup lists took too long to
  settle.
- **Fixed (Windows app):** the menu of skills and MCP servers closed or lost a click when the core's answer came while it
  was open; an unfinished code block showed raw marks while streaming; the "show prompt" switch was not saved.
- **Read answers aloud with ElevenLabs, Typecast or Seed TTS 3.0 (BytePlus).** The Windows app reads answers with
  the chosen engine, with a voice picker, "Try this voice" and "Stop reading"; the Windows voice is the fallback.
  The core has `POST /api/speech` and `GET /api/speech/voices`, a one-day audio cache and the daily spending
  limit. Tested against mock servers only: no real vendor key has been used yet.
- **The model's thinking is shown instead of a silent bubble (Windows app).** A "Thinking... N s" counter, the
  thinking text behind a click, and a notice with Stop after 30 s of silence. Clients that do not declare the
  `thinking` capability get what they got before.
- **Fixed: typing stuttered while an answer streamed (Windows app).** Streamed words are drawn at most once per
  33 ms and finished markdown is reused: typing p95 went from 48 ms to about 10 ms in a 3,590-token stream, and a
  long answer keeps following the newest words.
- **Side sessions (ห้องลูก): a separate room for one activity, summarised back to the main room.**
  In a one-to-one chat the agent can propose a side session — a game, roleplay or a long aside — with the
  `open_side_session` tool. Every opening asks for confirmation on a card under the agent's message (no
  "never ask again"); the room then runs on its own context: a self-contained brief and the agent's opening
  words, with none of the main room's history carried in. The user finishes with `finish_side_session` or the
  room's "จบและสรุป" button; the activity since the last finish is summarised and posted to the current main
  room as a report card (`side_session`, kind `report`). The room can be re-entered and finished again
  — each finish appends a new card (round 1, 2, …) and never rewrites earlier ones. Rooms sit one level
  deep, the main room stays the default for plain sends, chat triggers never take side-room messages, and
  Telegram/Slack/background work always land in the main room and cannot open side rooms. The protocol grew
  additively (`sessionId`/`canSide` on `chat-send`, `chat-sessions`, `session-finish`, `defaultSessionId`,
  `side_session` cards; `API_VERSION` unchanged), schema v40 adds `side/brief/finish_round/finished_upto`
  to `sessions`, and older apps keep working: they ignore the new frames, and new apps only address a side
  room when the core named the main session (`defaultSessionId`). Ships in the core, the web UI (Android
  included) and the Windows app. Measured with a scripted model on a test core: the same activity prompt
  cost 4,375 input tokens in a long main room (60 messages) against 861 in a fresh side room (−80%).
- **Windows app: the model picker no longer stalls the agent form, and its lists only offer models the core accepts.**
  Opening a model list built a row for every connected model (each with its own logo decode) inside a plain
  StackPanel — with hundreds of models from several providers the picker took seconds to open and rebuilt
  everything on each search keystroke. The list is now an `ItemsRepeater` (only the rows on screen are made,
  like the tools card), logo glyphs are decoded once and shared, and the model/preset lists are built once
  per settings view instead of per field. Measured on a test core with 605 models: picker open 7.3 s → 2.3 s
  (UI-automation polling included). The picker also filters by capability now (vision/transcript/web/image/
  speech/video for the matching field, chat for the main model — mirroring the web picker and the core's
  MODEL_NEEDS): picking a text-only model for the image reader used to be refused when saving, which read
  as "the model will not save". The choice already in use stays listed even when it no longer fits.
- **Web credits no longer claim Electron by default.** The Credits dialog's "Built with" list said
  "Electron / Chromium" on every platform; it now names the shell the page actually runs in
  (Tauri / WebView2, Electron / Chromium in the Electron desktop build, nothing in a plain browser) —
  the Windows app is the native WinUI build and says so in its own credits. The desktop-only toasts
  (open browser / Workspace) drop the "(Electron)" wording for the same reason.
- **In-app guide and custom tooltips (Windows app).** A searchable **คู่มือการใช้งาน / User guide** page (☰ menu,
  tray menu, a `?` in the window header that opens the current page's topic, also on the sign-in page and the
  character chat) with 14 topics in Thai and English, related-topic buttons and a button to each topic's page.
  Hints now render as the app's own tooltip (`Controls/HelpTip.cs`, themed, wrapping, optional title) instead of
  plain text — `tr:Tr.Tip` and the shared button helpers write through it — and fields with a hint get a small
  `?` beside their label (hover shows the hint, click opens the guide at that page's topic).

## 0.11.1 - 2026-12-13

- **Prototype unsigned release process (Windows + macOS).** The release workflow now puts a SHA-256
  checksum table of every installer file on the release page (the same `SHA256SUMS.txt` the updater
  verifies), attaches a GitHub Actions build-provenance attestation to every asset
  (`gh attestation verify <file> --repo Nbcybg/Project-Mimi`), and writes the SmartScreen
  "More info → Run anyway" steps for the unsigned build. The sparse MSIX package (WNS push while
  the app is closed, Windows widget) is deliberately not in this prototype: it needs a trusted
  signing certificate.
- **Fixed: the Electron updater's Windows swap script could hang forever.** `startSwap` spawned
  `update.cmd` detached, and a detached cmd hangs on the script's `tasklist | find` pipeline, so
  files were never swapped. The win32 spawn is no longer detached (`child.unref()` remains); both
  the native and Electron updaters now pass a sandbox end-to-end (download, checksum, swap, relaunch).

## 0.11.0 - 2026-12-12

- **Providers: cards in three groups, several keys per provider, and three new ways in.** The settings screen
  (web and Windows) now shows curated provider cards — API Key (pay as you go), monthly plans, and Local — each
  with its logo shipped in the app (devicons; offline). A second key is its own provider (`openai`, `openai-2`, …)
  defined by its catalog entry, so models pick as `openai-2/<model>`. Azure takes its resource name, Amazon
  Bedrock an AWS profile + region (the AWS credential chain, not a plain key). New: GitHub Copilot by device-flow
  sign-in, OpenCode Go with a console API key, Google AI Ultra through the Antigravity CLI (`agy acp`), and vLLM
  detected as a local server at `127.0.0.1:8000`.
- **Server in Docker: plan files live in the user folder.** `MIMI_PLAN_DIR` is `/app/user/plan` in the image. Without
  it the core aimed at root's home folder, which its user cannot write and which does not survive a new deploy.

## 0.10.3 - 2026-12-06

- **Code sessions (Windows app, core; added 2026-12-07).** The Workspace window has real coding sessions: five
  permission modes, a plan file, activity, background tasks, usage, fork and share, and a sidebar of sessions. A
  session can use MCP servers, skills and plugins, and can search for and install them. Its browser tab is Firefox
  only. Database migrations 033-035.
- **Mimi can run a coding job from the chat (added 2026-12-07).** Plan, work folder, coding session, review and fix,
  on your own computer after one question on its screen. The computer no longer takes the core's word that you
  already said yes, and offers "do not ask again" for one exact command or data file. Database migrations 036-037.
  Tried with a scripted test model only, not with a real one.
- **Upright window layouts (Windows app, added 2026-12-08).** Chat settings is a full page, the Hub is a grid of
  cards, and the workflow editor has a new layout for upright and desktop sizes.
- **Chat page (Windows app, added 2026-12-07).** Dates, jump to a quoted message, tool output, media inside the app,
  copy a code block, answer again, a model per chat, and a right-click menu on text boxes.
- **Chat text: tables, headings, lists and highlights (Windows app and web).** A reply can now carry `| a | b |`
  tables (with the `|---|---|` line under the header), headings (`#` to `######`), bullet and numbered lists and
  `==highlight==`. They were raw characters before. A table needs its divider line and as many cells as the header
  to count as one (a short row is filled in, `\|` is a bar inside a cell); anything else, and anything inside a
  code block, stays plain text. The model's instructions say these are available and to keep highlights to one or
  two summary sentences. The macOS and Android apps do not draw them yet and show the raw characters.
- **Cards: a reply can show a component next to its text, starting with a product comparison.** The new
  `show_comparison` tool takes 2-4 products (name, price, stars, picture link) and a table of specs, checks them
  (one value per product in every row; an error goes back to the model to fix), and the chat draws a card: a
  picture, name, price and stars per product with the spec table under them (Windows app and web; it scrolls
  sideways when narrow). The model never types layout. A client that does not know a card's type, or gets damaged
  data, draws the card's markdown table instead. The `scout` researcher preset has the tool.
  - **Pictures cannot track or reach the network.** The core downloads each product picture through the same guard
    as every outgoing request (no local addresses, redirects re-checked), accepts only PNG, JPEG, GIF or WebP by
    their bytes (no SVG) up to 5 MB, and stores it as a chat file; the card holds the file's id, never the link, and
    no client loads an address from card data. A picture that cannot be fetched leaves the card without it and the
    model is told which one failed. Pictures expire with other chat media after 7 days; the card keeps its text.
  - **Protocol:** a `card` event, and an optional `cards` list on a stored message and on a live turn, kept with the
    assistant message that called the tool so a chat opened later shows them. Everything is optional, so
    `MIN_CLIENT_API` stays 1; an older app simply does not see the card (it still sees the model's comment under
    it). See `docs/native/api-contract.md` B.2.
  - **Database:** migration 032 adds one nullable column, `messages.cards` (no table is rebuilt). Tried on a copy of
    a real v17 database (to v32, no broken keys) before this release; 0.10.1's migration bug is why.

## 0.10.2 - 2026-12-06

- **Windows app: an agent's settings form no longer gets slower every time it is opened.** The tools card made a CheckBox
  for every tool the core offers (about 400) and the permissions card a ComboBox for every chosen tool, and every answer
  of the core ("agents", "tools", "settings"… six when a form opens) drew them all again — including the cards of forms
  already closed. Opening a form with many tools took seconds and grew to 11 s after a dozen opens, until the app stopped
  answering. Both lists now make only the rows on screen (`ItemsRepeater`), a card repaints once per burst of frames and
  only while it is on screen. Measured on a test core with 401 tools: about 110 ms per open, flat, instead of 1 s → 11 s.
- **Windows app: right-click on a message works again, and the character screen has its sessions menu back.** The shared
  text menu added to every `TextBlock`/`RichTextBlock` on 2026-12-03 answered the right-click first, so the message
  menu (love, react, reply, forward, copy, pin, **fork from here**, rewind) never opened over the words — only in the
  gaps of the bubble. A message's own text now carries that menu as its flyout (with "copy / quote / attach selection"
  when words are highlighted), and its name, time, quote and tool labels no longer take the click. On the character
  screen the header is hidden, which took the sessions menu with it (**fork this session, nest under…**, pin, chapter,
  rename, archive, the session list) and the chat's menu: a ⋯ button next to ⚙ brings both back.
- **Windows app: "2 latest messages" no longer shows one.** An agent message that is only tool lines draws nothing when
  the prompt is hidden, yet it counted as one of the two — leaving a single bubble. Only blocks with something to read
  (words, a file, a quote, an approval, a streaming answer) are counted now.
- **Windows app: the chat list greets in Mimi's voice.** Twelve hellos (three per part of the day), each a title and a
  small line under it, picked by the day so they stay put for the day. Mimi's head replaces the orb beside it: drop
  pictures named for a mood (`happy.png`, `sleepy-2.webp` …) in `Assets/MimiHeads`; with none there the orb stays.

## 0.10.1 - 2026-12-05

- **The net guard now pins the connection to the address it checked (DNS rebinding).** `safeFetch` used to resolve a
  host once to check it was public, then hand the URL to `fetch`, which resolves DNS again — a name under an
  attacker's DNS could pass the check with a public address and connect to `127.0.0.1` or a metadata address. When
  no test fetch is injected, the request now runs on the module's own http/https transport with a pinned `lookup`, so
  the connection can only go to the checked addresses (Host header, TLS SNI and certificate checks still name the
  site the caller asked for). Every redirect hop is still re-checked; `send_file`'s URL download follows the same
  path now instead of its own redirect loop.
- **A shell hook can no longer paste model-shaped values into the command line.** `{{summary}}`, `{{result}}`,
  `{{input}}` and the like in a hook's `command` are refused at load/save time — pasting them into a shell line is a
  command injection once a model or a web page shapes them. They are still there as `MIMI_*` environment variables
  and as the JSON on stdin; only server-made placeholders (`{{event}}`, `{{thread}}`, `{{chatId}}`, `{{sessionId}}`,
  `{{traceId}}`) may appear in a command.
- **The lent-browser extension checks refs itself.** `borrowClick`/`borrowType` accept only `e<digits>`, so a crafted
  ref can no longer turn the element selector into one that reaches a field the snapshot marked secret.
- **`POST /mcp` and `POST /app/<action>` count wrong tokens.** They go through the same address limiter as `/api` and
  the WebSocket (too many wrong ones and the address is refused for a while), and a `MIMI_MCP_TOKEN` shorter than 16
  characters is refused at startup instead of quietly opening a guessable endpoint.
- **A webhook's `?secret=` is only for GET.** On POST/PUT the per-workflow secret must come in the `x-mimi-secret`
  header; a query string is what proxies and access logs keep.
- **The chat CSV export marks formula-looking cells as text.** Cells starting with `=`, `+`, `-`, `@`, a tab or a
  carriage return get a leading apostrophe, so a message shaped like a formula cannot run when the export is opened
  in Excel.
- **Consent dialogs run on a stripped environment.** The PowerShell, osascript and zenity prompts get the same
  sanitized environment a user command gets (plus `MIMI_CONSENT_*`), never the agent's own `MIMI_TOKEN`.
- **Secret files on Windows get an owner-only ACL.** `secrets.json`, `auth.json`, the gateway's accounts database,
  the ChatGPT plan file and the browser-lending state file call `icacls` to drop inherited access when they are
  created — Unix mode 0600 does nothing there.
- **Smaller hardening.** The calendar push endpoint answers a plain “Bad request.” instead of the raw error; pack
  URLs and the remote pack catalog must be public addresses like every other untrusted URL; the browser-lending
  relay compares its token with `timingSafeEqual`.

- **A scheduled workflow can no longer send mail without a person.** Every mail send from a `tool`, `mcp` or
  `connector` node — Gmail/Outlook/SMTP/`send_email`-style names and connector operations such as
  `sendgrid_send_email` — now pauses the run as a stored approval instead of running on the node's allow tick. The
  question shows the real recipients, subject, body and other input fields (from the tool's own schema/summary), and
  waiting survives a restart. Approved sends run exactly once and the run continues; a rejection or an unanswered
  timeout fails the node with “ไม่ได้ส่งอีเมล” and sends nothing. One item means one confirmation; several items ask
  once per send. A run with no way to ask (a sub-workflow or node test) fails closed, and a tool set to `deny` is
  refused without asking. Other always-ask tools
  (`browser_fill_secret`, money/`confirmPhrase`) still refuse to run unattended, as before.
- **Model fallback can rest for the provider's own Retry-After.** When the failing error kept the response headers
  (the AI SDK's `APICallError.responseHeaders`, a `Headers` object, or a wrapped `cause`), the rest time uses
  `Retry-After` (seconds or HTTP date, capped at 24 h) instead of the fixed `fallback.cooldownSeconds`; without a
  header the old cooldown still applies.
- **Windows Hub → Team: “มอบหมายใหม่ / Reassign” works again.** The action now sends `assignee` (the core accepts
  `message.assignee`), not `owner`, so the core no longer answers “Choose a new assignee”. The button and its
  question were renamed (`team.reassign`, new key `team.new_assignee`; the unused `team.new_owner` was removed) in
  Thai and English. A unit test checks the frame carries `assignee` and leaves `owner` alone.
- **Lint cleanup from round 21.** Removed three unused bindings (`board.reconcile`'s `now`, `remote.ts`'s
  `socketUrl` import, `remote-cli.test.ts`'s `ServerMessage`); `npm run lint` is now 0 errors / 45 warnings.

- **Team board fixes (plan 2026-12-01, items 1 + 3).** An objection now really stops the work:
  `agent_messages` gets its own `objected` status (schema 31), the board node reads `awaiting_user`, and the user's
  Resume re-dispatches the original delegated task through the same path as `send_to` (the source stays in
  `agent_messages`, so no duplicate task columns). Reassign moves the doer (`assignee`), not the owner; a new node
  starts as `todo` and becomes `running` only when the assignee starts; tokens used are written back to the node;
  startup pauses nodes left `running` and marks their messages failed. Resume pre-charges tokens already spent, but
  not the old round/time budget.
- **Model fallback audit and safety.** `agent_runs` / `usage_log` now name the model that actually ran, including a
  switch made before the first call; image/PDF attachment support is read from that model, not the one that failed.
  If every configured model is resting, the turn stops with a clear `E-RATE: no backup model is available` instead
  of quietly retrying the resting one. `npm run chat` shows each switch (`from → to`, code, reason) like the remote
  client.
- **`npm run remote -- workflow …` is readable again.** Without `--json` it prints the workflow name, agent, status
  and a trimmed result line; `--json` still prints the raw `WorkflowResult` for scripts.
- **Team board in the web UI (`packages/ui`).** The new **ทีม** page lists delegated work as a tree (status, owner →
  assignee, result, evidence, tokens/budget) with pause/resume/cancel/reassign. A `team-objection` event rises in the
  chat as a card with its reason, evidence and the same actions; `model-switch` lines now appear in chat too. The
  display rules live in `packages/ui/team-view.js` and are unit-tested. The C# Windows app's board is unchanged this
  round.
- **Windows app: `/skill` autocomplete and packs by file or https link.** Typing `/` at the start of the composer
  offers the skills the chat's agents actually have (Tab/Enter/click fills it in), with a hint under the box; the
  list comes from each agent's `skills` in the `agents` frame, the same domain `use_skill` runs. Hub → Packs now
  installs or checks a pack from a picked `.json` file instead of a pasted JSON blob, and adds install/check/update
  by https link with an optional SHA-256 (the core downloads and verifies it). Both are covered by unit tests;
  neither was tried with the real UI yet.
- **Lifecycle hooks have a management screen.** `hooks-list` / `hooks-save` read and replace `user/hooks.json`
  as a whole (validated first; a wrong hook is refused and the file is left alone). The Windows app shows it in
  Hub → Hook as one card per hook with shell/http/mcp fields that follow the chosen kind, matching
  `docs/plugins.md` §9. The file is still re-read on change, so a hook applies without a restart. The screen and a
  real hook run (shell/http/mcp) have not been tried in the app yet.
- **OpenAPI and n8n/Make/Zapier imports pick a file.** The Hub no longer asks for a pasted JSON blob: the form
  asks the few options (key/label/replace, or source/agent/save) and then opens a `.json` file picker. The core
  still accepts JSON text only for these two imports, so there is no URL field.
- **Search snippets no longer cut a Thai syllable in half.** The core cuts at grapheme boundaries always and at
  Thai word boundaries when one is close, so a hit no longer starts with a lone vowel mark such as "…ั" and an
  emoji is never split. Both clients get the same snippet from the core.
- **NU1904 is gone.** The UI test project pins `System.Drawing.Common` 9.0.0 over the vulnerable 5.0.2 that FlaUI
  pulls in transitively; the UiTests project restores and builds with no warnings.
- **The Windows app's empty home shows a large orb above the four job cards**, with a short line inviting the
  person to pick a job or type their own words (the layout chosen by the owner). English chat/settings/permission
  strings were reviewed and two awkward sentences were rewritten; no Thai text is left in `en.json`.
- **Sparse-package and WNS groundwork (not registered or tried).** `apps/windows/package/` holds a manifest
  template and the Entra ID/certificate/end-to-end steps, and `scripts/windows-sparse-package.mjs` writes
  `AppxManifest.xml` and can pack (MakeAppx `/nv`) and sign it. The normal build still ships unpackaged and no
  Entra ID app or certificate has been used; WNS has not been tested end-to-end.
- **Microsoft Teams groundwork.** `teams` joins the outside chat channel data model (protocol type, schema 29,
  pairing/claim and the Windows Hub action), but there is deliberately no Teams transport yet: the hosted/billing
  model is still undecided, so a Teams link reports that no transport is listening. Pairing itself is
  transport-agnostic and covered by tests.
- **Browser lending (code, not yet tried in a real browser).** An MV3 extension for Chrome/Edge/Firefox lets the
  agent work in the browser the user is signed into. A native messaging host relays to a token-protected localhost
  relay in the PC agent; the user presses Lend in the popup and can stop at any time; lending ends on reconnect.
  The `browser_borrow_*` tools are always-ask, refuse password/OTP/card fields and cannot share an agent with a
  shell. Install and load-unpacked instructions are in `extension/README.md`. Both desktop apps register the native
  messaging host automatically on the first PC-agent connect, and retry after a failed registration. Enter in a
  field now submits its form when the page did not handle the key. Real-browser verification and store publication
  are still outstanding.
- **Firefox for the agent browser (geckodriver).** With `MIMI_BROWSER_ENGINE=firefox`, the same 15 `browser_*`
  tools drive Firefox through W3C WebDriver; geckodriver 0.37.1 is verified and bundled with the Windows apps.
  Real-browser tests cover open/snapshot/type/click/tabs/screenshot. Full-page and JPEG capture remain CDP-only.
- **ESLint in CI.** `npm run lint` (flat config, non-type-checked rules) runs on both CI platforms before the tests.
  The initial pass reports existing unused bindings as warnings rather than failing the build; these can be cleaned
  up incrementally.

- **API key is now the recommended way to connect a provider.** The setup wizard opens with the API key form;
  Claude / ChatGPT monthly plans are below a visible warning that their terms may not allow an external app and
  can change without notice. Removed the unused legacy OAuth presets (`providers/subscriptions.ts`) from the public
  repo. Monthly plans remain a personal-account-only choice; a shared/support inbox must use an API key.
- **Team work board (first slice of the back-to-back team).** Work handed from one assistant to another is kept
  as a durable tree: owner, assignee, status, result and evidence. The Windows app shows it in Hub → ทีม, where
  the user can pause, continue, cancel or reassign a node. A helper given a check can call `object_to_owner` with
  a reason and its source; the objection appears in the room at once and stops the work — the helper cannot cancel
  or send by itself.
- **Email is confirmed on every send.** Gmail, Outlook, SMTP and the usual connector tool names can no longer be
  approved with "always allow"; the confirmation card shows the real recipient, subject, body and attachments.
  An open team objection also blocks permission requests in that turn. A custom tool with another name or a shell
  command is not recognised by name and is **not** covered by this rule yet.
- **Model fallback (first slice).** Set an ordered list of backup models in Settings → General. When the chosen
  chat model hits a rate limit, quota, 5xx, timeout or network error, the same round is retried once on the next
  model in that list; nothing outside the list is used. A resting model returns after the configured cooldown.
  Every switch (and recovery) appears in chat with the reason and code, and Hub → โมเดล → ประวัติโมเดลที่ใช้ shows
  which model actually answered. A turn that already called a tool is never retried, so no side effect is repeated.
  A CLI/Claude-plan model keeps its own tool loop and does not switch mid-turn. Switching can lose the prompt cache
  and a different model may have a smaller context window.
- **A CLI that is only a client of a running core** (`npm run remote -- …`). It speaks the WebSocket protocol and
  never opens the database, creates a core or starts a scheduler, so a terminal on a PC cannot double-fire reminders
  or workflows that the server already runs. Commands: `chat` (REPL with `/agents`, `/agent`, `/triggers`), `ask`
  (one turn, `--json` for scripts), `status`, `workflow <agent> <name> --input JSON`. Connect with
  `--server https://pi:8787 --token …` (or `MIMI_SERVER` / `MIMI_TOKEN`); plain http is allowed only for a local core.
  Tool permission questions are prompted in the terminal; one-shot mode denies them unless `--approve` is given.
- Not yet tried against a real model or a running Windows app. The board, confirmation and fallback need a server
  built from this version. The remote CLI was tested against a local test core, not an actual Raspberry Pi.

## 0.10.0 - 2026-12-01

- **Fix:** an agent file the core cannot read (an unknown field, for one) no longer shuts the server down. Only
  that agent is left out until its file is right again; a notification names the file and why, and nothing
  saves over it.
- **Windows app, new look,** in the manner of current AI chat apps: white cards on a soft glow of sky, lilac and
  pink (deep navy on the dark theme), a vivid blue accent, capsule and round buttons, the chosen chip solid; a
  hello by the hour with the assistant's orb, job cards two by two with coloured icons, a floating menu with
  icons, a capsule message box; the caption is clear and the glow runs under it. The orb and glow are drawn by
  the app (new theme colours `Strong`, `StrongInk`, `Glow1`–`Glow3`; `themes/sunset.json` is a peach example).
  The text is set in Kanit (SIL Open Font License), shipped with the app; the chat page keeps Windows' own
  font for reading.
  **A new install now starts light**; a saved choice stays. The web app keeps its old look.
  - Fixed: in the character chat on the light theme, the time and the menu button under your own message
    were white on a pale background.
  - Fixed: a status label in the setup wizard stretched across the whole row.
- **Windows app, fixed:** the setup wizard opens a sign-in link from the server only when it is a web address.
- **Skills have versions.** Every change keeps a revision you can look at and put back; your copy of a built-in
  skill says when the app ships a newer one; "try it" opens a chat with an example request ready to send.
- **Skills from MCP servers** (`io.modelcontextprotocol/skills`). Nothing is used until you approve it; the
  approval covers the exact files (sha256, checked on every read) and ends when anything changes. A server's
  skill gets no tools and picks no model, and one from a server marked untrusted cannot be used by an agent
  with a shell. Tested against a stand-in server, not yet a real one.
- **Packs have releases.** Changelog, "update available", a preview of everything an update would do, and an
  apply that never overwrites or deletes what you changed. Try-it examples. A remote catalog can be signed
  (`MIMI_PACK_CATALOG_KEY`, `scripts/pack-catalog.mjs`); a bad or older signed catalog is not used.
- **A browser per agent.** New agents get their own browser profile (logins and cookies apart). **Agents you
  already have keep using the shared one** until you switch them. A PC agent from before this refuses such a
  call: update Mimi on that computer.
  - Fixed: opening the browser right after closing it could fail with "The browser connection closed".
- **Telegram and Slack as chat channels** (Hub → ช่องแชต). Pair with a one-time code in a private chat; the bot
  then hears only you there. Tool permissions are answered in the app only. Slack uses Socket Mode, no public
  address. Tested against stand-ins, not yet the real services. Text only.
- `SECURITY.md` and a draft `PRIVACY.md`.
- **Windows app: languages and themes.** Texts are in one catalog file per language (Thai, English) with tests for
  missing, unused and hardcoded ones; right-to-left layout when a catalog asks for it (none ships yet); colour
  themes from JSON files, with the reason when one is refused. Some pages need a restart to change language
  completely. The new English wording has not been reviewed, and this has not been tried in the running app.
- **Claude plan: the Anthropic component is no longer shipped with Mimi.** The Claude Agent SDK and its
  `claude` program are proprietary, so installers and the Docker image leave them out.
  - **One click installs and connects it** (setup wizard, providers page, web settings): from npm, about 300 MB on disk,
    pinned, into the user's data folder, only when you ask. When you are not signed in, the message gives the
    command with the full path of the program that was installed.
  - A reply that fails because the sign-in is missing or has expired is now `E-AUTH` with that command,
    not the CLI's "Please run /login".
  - **After updating, if you already use the Claude plan:** its next reply says the component is missing.
    Press "install and connect" once.
  - The Windows installer now carries npm beside `node.exe`, so installing works without Node.js on the
    computer (this also applies to the agent CLIs).
- **License: AGPL-3.0-only, or a commercial license** from Noobcyborg Studio (`LICENSE`, `LICENSING.md`).
  Third-party components keep their own licenses (`THIRD-PARTY-NOTICES.md`, `licenses/`); no license is
  granted for the background images and sounds. Packaged builds and the Docker image carry these files.
  - **Contributions need the CLA** (`CLA.md`, `CONTRIBUTING.md`). A workflow of ours
    (`.github/workflows/cla.yml`) sets the `CLA` status on pull requests and records acceptances on the
    `cla-signatures` branch.
  - **Source of the running version** (AGPL section 13): `/health` says `license` and `source`, and the
    web and Windows Credits link to it. Set `MIMI_SOURCE_URL` if you run a modified Mimi.
- **Security, Windows: a program file left in a folder could run instead of the real one.** Programs the
  core, the PC agent and the desktop apps start by name (the shell, git, `taskkill`, an MCP server started
  through `cmd`) could be taken from the folder they were started in. Mimi now looks on `PATH` only
  (`NoDefaultCurrentDirectoryInExePath`, set on its own processes; the Windows app and the Electron
  workspace terminal use full paths, and both update scripts set it for themselves).
  - Command lines you or an agent write (`run_shell`, custom shell tools, coding CLIs) get the same
    environment as before, so **inside** `cmd` a bare name is still looked up in the command's folder first.
  - An MCP server whose command is a script in its own folder must now be written `.\name.cmd`.
  - The Windows app starts `node` only from a full path found on `PATH`, and says so when there is none.
- **A folder of its own per agent** (`workspace: private`): Mimi's file tools then open only
  `mimi-workspaces/Agents/<agent>` under the first allowed folder, plus what is added to it:
  `shared_folder: read` (the shared folder, **read only**) and `folders:` (project folders, read only
  unless `access: write`). Only tools known never to write see the read-only ones. Git (except reading
  the working folder's repository, below), ffmpeg, the
  browser, computer control, MCP, CLI runtimes, workflow authoring and the Overseer powers are off.
  **It is not a sandbox:** it limits tools, not processes, and agents without a private folder still reach
  everything.
  - **Every new agent gets one.** All allowed folders only when the user chooses it, or when what creates
    the agent declares it (`privateWorkspace: false`; a pack agent with `"workspace": "shared"`). Mimi never
    decides it on its own: an agent that cannot be private (CLI model, Overseer powers) **is not created**,
    and the error says what to choose. Tools the settings turn off are listed on the agent, in a
    notification, and to the agent itself.
  - **Never silently "not found":** when a private agent finds nothing or is stopped at a folder boundary,
    the tool result (and a workflow node's error) says which folders it can reach and where to add one. A
    granted folder that cannot be used stops the call.
  - **Existing agents never move silently**: relative paths would change. The Windows app shows a preview
    (new working folder, tools lost, workflow paths, files it used, with the access you plan to add) and
    copies the chosen files; originals stay, nothing is overwritten, and a failed copy leaves the agent as
    it was.
  - **Starters that work on your files take the folder when the agent is made.** `coder` needs a git
    repository and `pc-helper` a folder to manage (`requiresFolder`). Without one they are not created:
    not as an empty folder, not on the first allowed folder, not on the shared one. This holds for the
    wizards, the starter list, packs, the Overseer, and an older app that copies a starter without saying
    which (told by its instructions). `secretary` and `researcher` still start with an empty folder.
  - **Working folder** (`working_folder`, any agent): relative paths start there and the agent may read and
    write it. It must be inside the allowed folders and not the one that holds `mimi-workspaces`. The PC
    checks it against its own `ALLOWED_DIRS`. If it cannot be used, the call fails; nothing is written
    somewhere else instead.
  - **An agent with its own folder only reads `.git`**: hooks and settings there run programs the next time
    you use git. (A shell, if you turn it on, is not limited by this.)
  - **Reading git works with a private folder** (`git_status`, `git_diff`, `git_log`), only on the repository
    that is the agent's working folder; `git_commit` stays off, and the shell is off until you turn it on.
    Because reading git still starts programs named in its settings, these calls name the repository
    outright (git never searches for one), start git by its full path, switch off fsmonitor, hooks,
    content filters, external diff and textconv, signature checks and network protocols, and refuse a
    repository that takes settings from a file the agent can write. With content filters off, files that use
    one (for example Git LFS) may show as changed; the result says so.
- **Shell policy per agent** (`shell_policy: off | ask | normal`; default `off` with a private folder, else
  `normal`). A folder does not hold a command in: with commands on, an agent can reach whatever the
  computer's account can. `ask` ignores earlier grants; tasks and workflows then run no commands.
- **PC agent confinement is narrow-only**: the PC works out the agent's own folder itself, and checks every
  granted folder against its own `ALLOWED_DIRS`; one it does not allow stops the call, so the core can never
  widen it. **A PC agent that predates this is refused confined work** — update Mimi on that computer.
- **Verified file hand-over** (`share_file`, `shared_files`, `receive_file`): owner, recipient, size and
  SHA-256 are kept in the database (schema 26); a file that changed in the shared folder is not copied, and
  every attempt is recorded.
- **Fix:** the Windows app showed the "Overseer powers" switch as off even when it was on, and switching it
  off did not take them away.
- **Fix:** `find_files` with `contains` read through links out of the allowed folders, and a link to a
  not-yet-existing target passed the path check.

- **Agent CLIs as models (ACP).** Claude Agent, Codex, Gemini CLI, opencode, Qwen Code, GitHub Copilot CLI
  and goose can be connected as providers (`gemini-cli/default`), so each agent picks its runtime in the
  same box as its model. Mimi's tools reach the CLI over MCP and pass the same permission gate. What the
  CLI asks to do with its own tools is rated by kind (`cli_edit`, `cli_execute`…); a mode switch always
  asks, and an agent that reads third-party content gets no shell. Mimi can install a pinned version from
  npm after a confirmation, or use `MIMI_*_PATH` or the copy on PATH. Windows app: Settings → providers.
  Tested against a stand-in ACP agent, **not yet against any of the real CLIs.**
- **Ollama and LM Studio are detected** on the core's machine, connected in one click (providers page, and
  the first-run wizard of the Windows app), with no API key.
- **The chat queue survives a restart.** Waiting messages are stored (schema 25). After a restart nothing
  runs by itself: resume or drop what is left, and a turn that was cut off is marked as such. The Windows
  app has a queue bar (hold, resume, drop). New frames: `queue-list`, `queue-pause`, `queue-resume`,
  `queue-cancel`, `queue`. The web client works as before but shows no queue controls.
- **Fix:** the 120-second "model went quiet" cut no longer runs while a CLI runtime (Claude plan included)
  waits for a tool or for the user's answer to a permission question.

## 0.9.1 - 2026-11-29

A bug-fix release for the native Windows app (`apps/windows`). The core and the web UI behave as in 0.9.0.

- **Safer files and prompts.** A file attached to a chat is opened directly only when its type is on an
  allow list (pictures, sound, video, PDF, text, Office documents); anything else goes to Save As.
  Files from a chat are marked as downloaded from the internet. The PC agent's question box now
  defaults to No and shows one question at a time.
- **Connection and chat.** Focusing the window no longer drops a healthy connection. Catching up after
  a reconnect applies the server's running turn, clears messages already stored, reads further pages,
  follows a new session and refreshes approval cards. Cards of other chats are no longer drawn in the
  open one, and a hidden window keeps notifying.
- **What was typed stays where it was typed.** The draft, attachments and failed messages are kept per
  chat, and an upload that finishes after a chat switch stays with its own chat. Leaving the workflow
  editor or a settings form with unsaved changes asks first, and a form the server refuses to save
  opens again with its contents.
- **Updating.** The updater works from folders with Thai or special characters in their path, and
  mirrors files only inside the app's own install folder.
- **Ease of use.** Background permission questions can be answered from the app, a recording is no
  longer lost on a chat switch, errors are shown where the action was taken, colors have more contrast,
  more of the chat screen is available in English, screen readers get proper names, and several layout
  problems are fixed (overlapping rows, a "Ctrl+K" tooltip following the pointer, the model preset
  form not opening, uppercase letters dropped from assistant ids).

## 0.9.0 - 2026-11-29

The "platform parity" release: everything the coding-agent comparison (`docs/parity-checklist.md`)
said Mimi lacked — slash commands, lifecycle hooks, project rules files, light code intelligence,
pack-by-URL, and Mimi as an MCP server — is in, plus the Windows settings screen fix.

- **Slash commands in the chat box (`/ชื่อสกิล`).** A message that is exactly `/name` (optionally
  with arguments) naming a skill of the agent that answers now runs that skill at once: the core
  (`chat/engine.ts` `slashCommand`) tells the run to call `use_skill` immediately, while the
  chat keeps the message exactly as typed. Only the answering agent's own skills count — an
  unknown name, a path like `/etc/hosts`, or a `/` in the middle of a message is plain text.
  The web composer pops the chat's skills while you type `/` (the same box as @mention; Tab or
  Enter completes) and the hint under the box says so. Other clients (Windows app, mobile) send
  the same frame, so the core side works everywhere today.
- **Lifecycle hooks (`user/hooks.json`) — the biggest platform gap, closed.** The user's own code
  run by the core at fixed moments of an agent's life: **PreToolUse** (evaluated *before* the
  permission gate — exit code 2 from a shell hook, HTTP 403, or an mcp hook answering `block: …`
  refuses the call outright, deterministic, no question asked), **PostToolUse** (after the tool
  ran, with its result: auto-format, log elsewhere), **SessionStart** and **TurnEnd**. Three
  kinds of target: `shell`, `http` and `mcp` (a tool of a connected MCP server). Shell hooks get
  a clean environment (PATH and friends plus `MIMI_*` variables — never Mimi's own keys) and the
  whole payload as JSON on stdin; `{{tool}} {{agent}} {{input}} {{result}} …` templates work in
  commands and HTTP bodies. The file re-reads on change (no restart); a broken file keeps the last
  good list and says so once; a failing hook is only noted in the chat — it never breaks a turn.
  Documented in `docs/plugins.md` §9.
- **Project rules files: AGENTS.md / CLAUDE.md / .mimi/rules.md.** Drop a rules file in a project
  root (or, without `MIMI_PROJECT_ROOTS`, the top of an allowed folder) and every agent follows it
  automatically: a `## Project rules` block in each prompt, cached per mtime, capped at 20 000
  chars per file and 40 000 for the whole block. `.mimi/rules.md` is the first piece of a
  per-project `.mimi/` folder. The user guide explains it as "กฎของโปรเจกต์".
- **`find_symbols` — light code intelligence next to `grep`.** The outline of one file or a whole
  folder: classes, interfaces, functions, methods and types with `file:line`, a small ctags in a
  tool. Regex-based on purpose (the parity checklist's "code intelligence เบา ๆ"), covering
  TypeScript/JavaScript/JSX, Python, C#, Go and Java; filters by name and kind; skips
  node_modules, dot folders and files over 512 KB.
- **`web_fetch` — read one URL as text.** The tool Claude Code calls WebFetch: give it a specific
  address, get the page with tags stripped (scripts, styles and comments removed, entities
  decoded) or the raw JSON, capped at 20 000 chars by default. It goes through the same
  `safeFetch` net guard as custom HTTP tools, so the local network and redirect tricks stay out
  — and while wiring it we made sure the guard cannot be silently off in production (a test
  fetch seam no longer disables it).
- **Packs install from a URL.** Hub → แพ็ก now has a link field: paste the address of a pack
  `.json` (https only, 5 s, ≤ 4 MB) and it goes through the same review-before-install as a file.
  `pack-install {url, sha256?}` accepts the pack's hash so you can pin exactly what you read —
  a mismatch is refused.
- **Mimi as an MCP server (`POST /mcp`).** Set `MIMI_MCP_TOKEN` and other MCP clients — opencode,
  Claude Code, anything speaking MCP `2025-06-18` over Streamable HTTP — can use Mimi's tools
  with that token. It is **read-only by construction**: only tools whose risk is `read` are
  listed (mail, calendar, memory, chat search, the gallery, `find_symbols`…); write, shell and
  delete tools are not even visible. Calls go through the same executor as the agents' own (PC
  tools reach the PC agent when one is online) and land on the cost report. Without the env var
  the endpoint stays closed.
- **The Windows settings screens no longer look dead.** Four causes, four fixes: a segmented
  control lost its selection when you clicked the chosen segment again (the handler never fired);
  the sound/language/theme switches were painted once at launch, so the server's real values
  arriving afterwards never showed (a new `MimiSession.UiChanged` event repaints them); a
  settings page with the socket offline was a silent no-op graveyard (every management page now
  carries a state banner — offline, reconnecting, token expired, app too old — and reloads when
  the connection returns); and while signed out the settings button did literally nothing (the
  page now opens — this machine's cards work without a server — other nav buttons toast instead
  of ignoring you, and Back leads to the sign-in screen).
- **Docs:** `parity-checklist.md` updated row by row with 2026-11-29 marks and a tools audit
  (what is genuinely still missing: LSP/go-to-definition, notebooks, embedding-based code index,
  and skills-from-MCP); `plugins.md` §9 hooks + the MCP-server paragraph; `packs.md` the URL
  section; `user-guide.md` gains "คำสั่งลัด /ชื่อสกิล", "กฎของโปรเจกต์" and the `find_symbols`
  bullet. `HANDOFF.md` records the round.

- **The situation gallery is now a collect-them-all game.** A picture that has never been laid over the chat is
  **locked**; the first show unlocks it (whoever asked for it — the agent's `gallery_show`, or the person's
  "แสดงในแชต"), later shows keep the original time, and hiding or deleting never relocks. `gallery-list` says
  how many are unlocked, the Windows gallery page marks locked pictures 🔒 and counts "ปลดล็อกแล้ว X/Y",
  `gallery_search` tells the agent which pictures are still locked and how many are left (so it can tease them
  without spoiling), and the first unlock is told back to the agent ("ปลดล็อกแล้ว") so it knows a moment
  mattered. A `status`-change listener on the server does the marking once for every path and broadcasts
  `gallery-changed` on the unlock. Additive: `GalleryItemView.unlockedAt`, `gallery { unlocked }`.
- **New built-in skill `storyteller`** — the "make it a mini-game" half of the visual-novel idea: scenes of a
  few short paragraphs, numbered choices at turning points (open play otherwise), one event picture at most
  per scene and only when the moment is earned, story state kept through `status_set`/`memo_save`, openings
  offered when the player says "เริ่มเรื่อง", and cliffhangers between sessions. Ships beside
  `workflow-builder`; a user skill of the same name overrides it.
- **`docs/situation-game.md`: how to actually play it.** The situation system mapped against ooc.ai's creator
  flow (character card → agent.md, scene table → title/tags/description, memories → memory+memos), a 5-step
  setup recipe, a ready-to-paste prompt that makes the **AI Overseer build the whole game** (character, 12 CG
  scenes drawn with `generate_image` and filed with `gallery_add`), and the honest gaps (one CG at a time,
  direct chats only, no marketplace, packs cannot carry pictures yet). The user guide's gallery section now
  points there.

- **A message sent while the answer streams: Enter interrupts, Ctrl+Enter queues (Windows app).** The core has
  always queued a `chat-send` behind the running turn of the same chat; the app now says so. Enter sends the
  message and then stops the current answer (the queued turn starts at once — "แทรก"), Ctrl+Enter just queues it
  (the pending bubble says "อยู่ในคิว รอคำตอบนี้จบ…"), and the composer hint documents both. An aborted answer now
  ends in the same quiet note the web shows ("ถูกสั่งหยุด", and round/budget stops get their Thai lines too)
  instead of a red "หยุด: aborted".
- **The sent message no longer vanishes (Windows app).** Three reducer defects could eat the optimistic bubble:
  the echo of a message dropped the pending even when the message was not merged into the on-screen session
  (frame `chat-message` is the only echo, and the end-of-turn batch carries only the assistant replies, so the
  user's message was gone for good); a full reload pruned pendings by bare text equality (a repeated "ok" from
  yesterday dropped today's pending, while a reply/attachment send — whose stored text is composed with the
  quote and file blocks — never matched and duplicated); and opening the chat again dropped every in-flight
  pending. The echo now replaces the pending only in the branch that shows it, the reload confirms by client id
  or by the same words stored at/after the moment they were typed (the web's `pruneConfirmed` rule), and a
  reload of the same chat keeps its pendings.
- **Setup wizard step 0 says its state.** The provider step shows a "ยังไม่ได้เชื่อมต่อผู้ให้บริการโมเดล" pill when
  nothing is connected yet (instead of only telling you when you try to continue), and the ChatGPT-plan path
  re-asks settings after a moment like the Claude path already did, so a missed settings broadcast cannot leave
  the wizard looking stuck.
- **Docs: plugin surfaces and the coding-agent parity checklist.** `docs/plugins.md` is the one place that
  explains every way to extend Mimi (custom tools http/code/shell with presets and secret templating, MCP
  servers incl. `runsOn: "pc"`, OpenAPI connectors, packs and the remote catalog, Claude-format skills, custom
  workflow nodes under `user/nodes`, the trigger pool, and the still-designed browser-lending plugin).
  `docs/parity-checklist.md` compares Mimi against opencode / Claude Code / Cursor (Nov 2026 features) and ends
  with a prioritized gap list (slash commands, lifecycle hooks, project profiles/AGENTS.md, light code
  intelligence, pack-by-URL install, Mimi as an MCP server). The user guide gains the interject/queue keys and a
  "แกลเลอรีภาพสถานการณ์" section.

- **A turn that fails keeps its error code in the chat.** The code (E-TIMEOUT, E-BUDGET…) used to live only in
  the live event's note, which the web's log merge deleted and a reload lost everywhere. The engine now also
  stores the failure as a message of the chat — `ผิดพลาด [E-TIMEOUT]: …` — so it stays after a reload on every
  client, and the agent sees it too and can explain it (the Windows app drops the transient note when the same
  text arrives as a stored message, toasts errors of chats that are not on screen, and shows the code in the
  composer banner and on a failed send). Tool failures now carry their code as well (`Tool failed: E-TIMEOUT: …`),
  and workflow agent-nodes and scheduled tasks report the code of the run they lost.
- **Errors are classified better.** A Graph/Google `400` is `E-CONFIG` (bad input, e.g. a date the model
  misformatted), not a blind `E-INTERNAL`; the request's status now rides on `Microsoft Graph error …` /
  `Google API error …` and "revoked" maps to `E-AUTH`. The Graph error message also keeps Graph's own
  `error.code` (InvalidRequest…) and the request id, so a 400 says more than "Invalid request".
- **Outlook calendar dates stop shifting a day.** `wallClock` used to strip a trailing `Z`/offset and relabel
  UTC as Bangkok wall-clock: a model writing the trained-default UTC form stored the event 7 hours early — a
  whole day for midnight/all-day ones, and To Do (whose due times come back in UTC) read back due one day
  early for every UTC+ user. Times are now read zone-aware (`parseDate`: date-only, wall-clock in the zone, or
  a Z/offset converted to the zone), the `calendarView` window is sent as an instant (Graph reads a no-offset
  time as UTC whatever the Prefer header says), To Do read-backs are converted to the zone's day,
  `outlook_calendar_create` grows `all_day` (midnight to midnight; an end on the start day means that one day),
  and unparseable or inverted times are refused with a readable message instead of a Graph 400. The Google
  calendar list reads its window the same zone-aware way (a date-only `2026-10-20` used to become UTC midnight,
  listing the wrong day for UTC+ users).
- **Any agent can be given the AI Overseer's powers.** A new agent frontmatter flag
  `overseer_powers: true` (a switch on the Windows agent page, or the Overseer's own `agent_save`) gives an
  agent the whole Overseer set: the 44 authoring tools, the machine tools (run_shell, browser_*, notify…) and
  any agent's workflows. Everything still asks for approval as before, and the untrusted-content-next-to-shell
  rule is enforced at save and at run: a powers agent cannot also carry a web reader. The reserved `overseer`
  name keeps its own protections (cannot be renamed, deleted or duplicated).
- **"Allow this once" now covers the PC's own question too.** The previous change skipped the PC agent's
  dialog for task/session/always grants but not for "once": a user who kept tapping "อนุญาตครั้งนี้" got the PC's
  dialog for the very call they had just approved. The gate keeps a one-shot approval (60 s, consumed by the
  call it was given for, never for always-ask tools) and hands it to the PC agent.
- **Skills: Claude metadata survives an edit; a zip import validates like the hub.** Frontmatter keys Mimi does
  not model (`metadata`, `license`…) ride along through load/save/rename instead of being stripped, a BOM'd
  `SKILL.md` parses (Windows editors write one; it used to poison the whole hub list), and importing a `.zip`
  drops the tools/model this server cannot run and says so (`droppedTools`, `droppedModel`) instead of importing
  something whose tools silently vanish at call time. `unzip` caps inflated size at 64 MB (zip bombs stop there).
- **Skills follow Anthropic's folder format, and the Windows skill hub imports and exports.** A skill is now
  `skills/<name>/SKILL.md` (YAML frontmatter `name` / `description` plus Mimi's `model` / `tools`) with whatever
  files it bundles beside it — `references/`, `scripts/`, `assets/` — the layout of Claude's Agent Skills
  (Claude's `allowed-tools` is read as the tool list, so a skill written for Claude loads as is). The legacy flat
  `skills/<name>.md` still loads; saving it moves it into the folder, a rename moves its bundled files, deleting
  takes the folder. `read_skill_file` is the tool half of the deal: `use_skill` / `load_skill` list the files under
  the instructions and the agent reads one only when it is referred to (progressive disclosure). Skills travel
  whole: `GET /api/skill-archive/<name>` answers the folder as a .zip, `POST /api/skill-archive` unpacks one (this
  app's zips and Claude-style zips alike); the Windows hub gets "นำเข้า" (.md / .json / .zip, many at once),
  "ส่งออก .md" per skill, "ส่งออก .zip" for one that bundles files and "ส่งออกทั้งหมด" — the same import/export the
  web client has, and a built-in skill can no longer be "deleted" without an error (the button is not offered).
  `skills` frames carry `files: []`; additive, no API bump.
- **"Allow always / for this session" now skips the PC's own question too.** The core's approval and the PC agent's
  on-screen question were two separate gates, and only the first one knew about the grant, so the PC kept asking
  every time. The core now tells the PC agent which chat approval already covers a call (`granted`: `task` /
  `session` / `always` on `tool-exec`); the PC agent skips its dialog for it. Tools that always ask (vault secret,
  money) never carry a grant. Needs the core **and** the PC agent (desktop apps) updated; either one alone changes
  nothing. Additive, no API bump. (The Tauri app's staged PC agent — checked in predating this — was refreshed.)
- **AI Overseer can read chats.** New read-only tools `chat_list` (sessions of any agent) and `chat_read` (a session's
  messages, or a search inside it), so it can see what an agent really said before editing its prompt.
- **Windows app: clicking the tray icon showed nothing.** `NOTIFYICON_VERSION_4` delivers one left click twice
  (`WM_LBUTTONUP` + `NIN_SELECT`); the second hid the window the first had just shown. Clicks within 400 ms are one
  click now, and a window saved off-screen is moved back before it is shown.
- **Windows app: typing Thai "ำ" could freeze the composer.** The composer's `x:Bind` TwoWay binding wrote
  `.Text` back on every keystroke with no equality guard; the write landed inside the Windows text services'
  composition of SARA AM (จำ คำ นำ — worst once the message had two lines) and killed further input. The draft is
  synced by hand now, never written back with the value the box already holds (the search box had the same latent
  bug and got the same fix).
- **Windows app: the status pill looks like the web's.** `Ui.Pill` is the web's `.pill` — a 14% tinted
  background of its colour (ok/todo/bad/warn classes), all-round corners, 11px text — and follows the theme,
  instead of an outlined box.
- **Windows app: the Workspace browser can be a real Firefox, Edge or Chrome window.** The browser pane's
  engine picker: the embedded WebView2 as before, or a real window of Firefox / Edge / Chrome with a profile of
  its own (`-profile`/`--user-data-dir`; Firefox runs `-no-remote` so it never mixes with the machine's profile),
  remembered in config.json. Gecko has no official embeddable WebView for WinUI, so the pane opens the window
  instead of embedding it — the human browses and logs in there; the agent keeps its own driven browser.
  The design for the next step (agent driving Firefox via Marionette, and a "borrow the user's real browser"
  extension for all three engines) is written up in `docs/browser-lending.md`.
- **Windows app: first i18n batch beyond the web's table.** `Loc.T` interpolates `{…}` placeholders (the six web
  entries that were skipped for lacking them are in), and a separate `Loc.EnglishApp` table carries the app's
  own strings the web never translated: the error notes with their codes, reply/delegation/task statuses, PC
  agent states and the machine's consent dialog. The full audit of what is still hardcoded (per file, ~1,600
  strings, with the wrap order) is in `apps/windows/I18N.md`.

## 0.8.5 - 2026-11-17

### The PC's own permission question reaches the phone, waits at most 5 minutes, and every chat shows what waits

- **Phone knows when the PC is waiting.** When an agent asks to touch the computer, the PC agent still asks on the
  PC's own screen (a phone cannot approve for it: the core may be on another machine). Until now nothing told the
  phone, and nobody ever answered meant waiting up to 15 minutes without a word. The PC agent now reports each
  question to the core (`consent-pending` / `consent-resolved`); the core tells every client (`pc-consent`,
  `pc-consent-done`, and `pcConsents` in `welcome` for a client that connects in the middle) and pushes an
  **approval notification** ("รออนุญาตบนเครื่อง PC: <agent>", naming the tool, the PC and the minutes left). Same
  rule as a chat approval: if someone is looking at that very chat the push waits 20 s. Additive, no API bump.
- **Timeout.** A question nobody answers at the PC is refused after 5 minutes (`MIMI_CONSENT_TIMEOUT_MS`), the
  dialog is taken down (`@@mimi-consent-cancel@@` to the desktop app: the C# app closes its box, the Tauri app closes
  its dialog on Windows) and the agent is told "nobody answered in time" instead of "the user denied". The inbox gets
  an info note. The dialog also names the agent that asked.
- **Every chat shows what waits.** The bar above the message box listed only the open chat's questions. It now lists
  every open permission question of every chat (agent · chat, tap to open that chat) plus the PC's questions with a
  countdown, in the web UI/Android (`packages/ui`) and in the WinUI app (a bar under the header on every page,
  `AttentionBoard`). The chat list shows the PC's questions too.
- **WinUI chat settings → ฉากหลัง tidied** to match the web: 2-column mode buttons, a 16:9 preview, a colour swatch
  that opens the picker in a flyout (the ring wheel no longer overflows the panel), start/end colour and angle on one
  row, preset and uploaded pictures in an even 2-column grid.

### Android app: approvals, send state, agent permission mode, glass, stop button

- **Permission card and bar are a solid amber**, in every layout (settled cards turn solid grey), so they cannot be
  mistaken for a chat bubble. **The first page shows the app version** (connect page and sign-in; Settings shows app
  and core versions). The Tauri app version is now 0.1.0 (`Cargo.toml`, `tauri.conf.json`).

- **Permission cards no longer vanish.** A card whose bubble was replaced by the stored message (the chat reloads
  when a turn ends or a notification arrives) was never drawn again. Cards are redrawn, text after a question now
  starts a new bubble below it, and the compact "bubbles" levels no longer hide the message that holds an open
  question. Every chat with an open question gets a **"!"** in the chat list, on the chat tabs, on the back button
  and as a bar above the message box ("! รออนุญาต — แตะเพื่อไปที่การ์ด"). The core tells each client which chat a
  question belongs to (`PermissionRequest.chatId`).
- **Approval notifications.** The Android shell now tells the page when the app leaves the screen
  (`__mimiSetVisible`); a WebView used to keep saying "visible", so the core thought the chat was being read and sent
  nothing. As a second net the core notifies after 20 s if a question is still unanswered although a client "watches"
  that chat. Tapping a notification opens its chat (`MimiAndroid.takePendingChat`).
- **Agent permission mode** (Agent → สิทธิ์และงบ, `permission_mode` in `agent.md`): `ask` (default), `allow` (do not
  ask; a tool that always asks still does), `deny` (never do anything with side effects; reads still work) and `plan`
  (say what you are about to do, then ask). A per-tool allow / ask / deny still wins.
- **Message send state.** Your message shows ◷ sending, ✓ received by the core (`chat-ack`) or ⚠ not sent with
  "ส่งใหม่ / ลบ". A send the core did not confirm within 12 s, or one on a connection that dropped, is marked as not
  sent. The core ignores a repeat of the same `clientId` (15 min), so resending cannot post twice.
- **Glass.** Controls on the character screen now blur and dim the backdrop (`backdrop-filter`) instead of painting a
  coloured fill over it; the dark wash behind the character is much lighter.
- **Stop beside send.** With text typed while a reply is coming, stop sits on the left of send instead of under it.

### Android is Tauri + Rust; the Kotlin app is removed

The Android app is the Tauri 2 + Rust shell in `apps/tauri` around `packages/ui`. The native Kotlin + Compose app in
`android/` is retired and removed from `main` (kept at git tag `kotlin-android-final`, commit `8a0f917`). New page
`docs/android.md` says what the Android app is, where to change what, and how to build the APK on Windows. The release
workflow no longer builds an Android APK (there is no Tauri job yet), `.gitignore` and the README / hosting / admin docs
no longer point at `android/`; the Kotlin-only `scripts/android-icons.mjs` is removed too. Older documents that mention `android/` (`docs/native/`, prompts, `HANDOFF.md`) stay as history, with a note.

### Delegated work happens in the receiver's own chat

When an agent hands work to another with `send_to` / `send_agents` (delegate), the exchange now looks like two
people messaging: the sender's task appears as a bubble from the sender in the receiver's one-to-one chat, the
receiver answers there as a bubble of its own, and the sender reports back to the user in its chat. Before, the
receiver worked in a hidden `mesh:<id>` thread the user could not open. The receiver sees the sender's message as
`[sender]: ...` plus a private note saying it is from an agent, not the user; the "new" mark and the chat list
update as for any new message. If the receiver's chat is in use at that moment (the sender's own chat, another
delegation to the same agent), that exchange keeps using a hidden thread so two runs never write into one
conversation. Turn it off with `mesh.in_chat: false`. Handoff mode is unchanged.
In a one-to-one chat shown with the character (solo look), the face and name were hidden for every speaker; an agent
other than the chat's own now keeps its avatar and name (`.gmsg.guest`), so it is clear who says what.

### Any agent can write a skill (`skill_create`)

Until now only the Overseer could create skill files (`skill_save`). A new tool, `skill_create`, lets any agent that
lists it write `skills/<name>.md` itself - for a procedure the user wants kept, or one the agent worked out.
Every agent is offered it automatically (like the plan / todo tools), so it does not have to be ticked in the agent
editor; an agent without it used to try `use_skill("skill_create")` and got "No skill ... Available: ..." - that error
now says a name with an underscore is a tool, called directly. A name the model writes in the user's language is
cleaned up for the file name (Thai title -> `skill-ab12cd`, kept in the description) instead of refused.
Kept narrow on purpose, because a skill is instructions another run follows as its own: plain instructions only
(no model or tools of its own; those are set in the skill hub), a built-in or hub-configured skill is never
overwritten, replacing an agent-written skill needs `replace: true`, and it is a `write` tool, so the user is asked
before every save. The new skill is added to the writing agent's own skill list (`use: false` skips that) and the skill
hub refreshes. Tests: `packages/core/src/test/skill-author.test.ts`.

### Mimiamp removed (client API 2)

The project owner decided to drop the built-in music player everywhere (answer to Q5 in
`docs/native/README.md`). To play music, an agent opens the computer's own music app with the PC tools.

- Server: `/mimiamp/*`, `/api/mimiamp/*` (state, uploads, YouTube search/prepare/audio, playlists,
  import/export), the `mimiamp` frame and the agent's `mimiamp` tool are gone (404 / not sent);
  `MIMI_MUSIC_DIR` is no longer read; `@distube/ytdl-core` is no longer a dependency. `API_VERSION` is 2,
  `MIN_CLIENT_API` stays 1 (an app built for api 1 still connects; only its music page fails).
  Widget / notification-poll types moved to `packages/shared/src/views.ts`.
- Web client: the Mimiamp page, `feature-mimiamp.js` and its styles are gone.
- Windows app: the player page, mini player, tray item, media keys / SMTC, EQ / spectrum and
  `windows.localTracks` etc. in `config.json` are gone; a `mimiamp` frame from an older core is skipped.
- Android app: `feature/mimiamp` (Media3 player service, EQ) and its route are gone; same skipping.
- Repository: the 285 MB demo songs (`mimiamp/`) are removed. Songs already uploaded to a volume
  (`<user>/mimiamp`) stay there unused (`docs/hosting.md`).

### Native clients, Phase 3: the Mac app (SwiftUI) — first cut

`apps/macos/`: a SwiftPM package that builds with the Command Line Tools only (no Xcode) and
`Support/build-app.sh` wraps into `Mimi.app` (ad hoc signed). MimiKit (protocol, HTTP + WebSocket,
chat reducer, view models; shared with a later iOS app), MimiDesktop (the PC agent built in — Q7 —, the
core on this computer through `native-host.ts`, config.json shared with the Electron app, the token in the
login keychain) and the app: sign-in (core token or gateway + 2FA), chat list, streaming chat with tool
rows, permission and approval cards, files, pins, reactions, mentions, menu bar item, notifications,
auto-lock. 28 tests, two of them against a real core and the real PC agent. Not yet: the management
pages, setup wizard, search, inbox, sessions, voice, the stage, Workspace, updater, APNs, VRM.

### Windows app: what the Electron app still had (round 6)

- Chat background: upload a picture from this computer for one chat (`POST /api/chat-background`),
  and time spans that switch the background (06:00–18:00 / 18:00–06:00…), as the web's panel does.
  A chat set to "no background" now shows none (it fell back to the agent's scene before).
- "เปิดเบราว์เซอร์ของ Mimi" (tray and settings): the agent's own browser profile in Edge / Chrome, with the
  PC agent's flags, so sites can be signed in to by hand and the agent takes the window over.
- Composer: `@name` suggestions in a group (Tab / Enter / click), Esc on an empty box stops the reply,
  Ctrl+V of a picture or files attaches them, and pictures (picked, dropped, pasted or sent from the
  Workspace) open a review where each can be left out and given a caption (`X-Mimi-Caption`).
- Push to Windows: WNS raw pushes (`MIMI_WNS_TENANT_ID` / `_CLIENT_ID` / `_CLIENT_SECRET`, channel URIs only on
  `*.notify.windows.com`); the app asks `GET /api/push/info`, registers its channel at each sign-in, and on a push
  fetches the text and shows the toast (started into the tray when it was not running). Falls back to the socket
  where Windows App SDK push is not supported. Not tried against the real WNS yet.
- Push relay (Q3): a core with `MIMI_PUSH_RELAY_URL` sends pushes it has no keys for to the gateway's
  `POST /push/relay`, authenticated by its own core token; the FCM / APNs / WNS keys can live on the gateway only.
- Windows widget: not possible yet — it needs a signed MSIX / sparse package (package identity).
- `.gitignore`: `data/` also hid `android/core/data/` (the Android data module); it is re-included.

### Native clients, Phase 1: the server side (client API 1)

The core and the gateway now serve apps that are not the web page they ship (Android, iOS, macOS,
Windows; specs in `docs/native/`). Nothing was removed: the web client, the Electron apps and the
Android WebView app keep working as before.

- Version check: `/health` and `welcome` say `api` (client API 1) and `minClientApi`; every HTTP
  answer carries `x-mimi-api`; an app sends `hello.client {platform, version, api}` and one built for
  an API the core no longer serves is closed with code 4426 ("update the app"). Policy:
  `docs/native/api-versioning.md`.
- Push to native apps: FCM (Android) and APNs (iOS / macOS) next to Web Push. Apps register their
  token with `native-push-register` or `POST /api/push/register`; the settings list shows them beside
  browsers and removes either. Credentials come from `MIMI_FCM_SERVICE_ACCOUNT` and `MIMI_APNS_KEY` /
  `_KEY_ID` / `_TEAM_ID` / `_TOPIC`. By default a push carries no message text (Google and Apple read
  what they deliver); the app fetches it. `MIMI_NATIVE_PUSH_CONTENT=full` sends the text. Dead tokens
  are dropped. Windows (WNS) and a relay through the gateway are still to come.
- Chat: a finished turn sends `chat-turn-messages` (its replies with their ids), so an app replaces the
  streamed bubble without opening the chat again; `chat-open {afterId}` returns only newer messages
  (catching up after a reconnect).
- Media: chat files (`/api/files/<id>`) and YouTube songs (`/api/mimiamp/youtube/<id>/audio`) answer
  Range requests (players can seek; AVPlayer needs it to play at all) and stream from disk.
- Gateway: `/mimiamp/*` with a session reaches that person's own core (their songs, cached YouTube
  audio); without one it serves its own files as before.
- Music is no longer baked into the Docker image: the songs live in `<user>/mimiamp` on the volume
  (the built-in demo plays until then). Upload with `POST /api/mimiamp/files?name=…` or the Railway
  CLI (`docs/hosting.md`). Behind the gateway the web player loads those songs with the session.
- `MIMI_SERVE_WEB=0` turns off the web pages and scripts on a core or gateway; the API, `/ws`, music,
  backdrops and icons stay.
- Notifications: `GET /api/notifications?afterId=` lists read and unread ones after an id;
  `POST /api/permissions/<id>` and `POST /api/approvals/<id>` answer from a notification button
  without a WebSocket.
- Errors over the WebSocket name the message they answer (`requestType`); an unknown message type is
  `E-PROTOCOL` instead of `E-INTERNAL`.
- Mimiamp, widget and notification-poll types moved to `@mimi/shared`.

### Native clients, Phase 5: the Windows app (WinUI 3)

A Windows app of its own in `apps/windows/` (C# / .NET 10, WinUI 3 with the Windows App SDK) to replace
the Electron window: no WebView, no Chromium. The Electron app still builds and ships; the release
workflow does not build the native one yet. Details and what is not done: `apps/windows/README.md`.

- Sign in to a single core (its token) or the accounts gateway (username, password, 2FA code), the
  version check of `/health`, "this device is not mine". The token is sealed with Windows DPAPI
  (`%APPDATA%\Mimi\session.dpapi`) and wiped on sign-out; `config.json` is the Electron app's file,
  read and written with the same fields.
- Chat list (direct / group, unread, typing, new chat with an agent) and a streaming chat: tool rows,
  sub-agent lines, handoffs, permission cards (once / task / session / always), workflow approvals,
  pictures and files (with the token), file attach and drag-and-drop, voice messages (WAV 16 kHz),
  stop, older messages, catching up after a reconnect (`chat-open {afterId}`).
- Mimiamp: library and playlists, YouTube (prepare, then play), shuffle / repeat, the web player's
  ten-band EQ and presets, volume, seek, media keys and the Windows media flyout (SMTC), the agent's
  `mimiamp` commands. Songs stream with Range requests and the token (core and gateway).
- Tray icon and menu (the Electron app's), a floating window at the bottom right that hides on close,
  open at sign-in, auto sign-out after idle time or when the screen locks, Windows notifications while
  the app sits in the tray (WNS is not there yet), one instance per Windows account.
- The PC agent stays a Node program: the app starts, stops and restarts it, gives it the token on
  stdin and asks the consent questions; it drives Edge or Chrome instead of the Electron browser.
- Updates from the GitHub release zip with the Electron updater's checks (SHA-256 sums, same
  Authenticode publisher). `node scripts/build-win-native.mjs` builds the folder, the zip and a
  per-user installer into `dist/win-native/`; `scripts/windows-icons.mjs` draws its icons.
- Tests: 52 unit tests (protocol, chat reducer, view models with a fake socket, HTTP Range stream, EQ,
  config, DPAPI vault, updater) and a UI Automation test that signs in, chats and plays a song on the
  real app against a core on the same computer.
- Builds for arm64 too (`--arch arm64`); not tried on an arm64 computer.

### Native clients, Phase 6 (Windows): the rest of the chat screen

- A menu on every message (right-click, or its ⋯ button): love, the six quick reactions, reply,
  forward to another chat, copy the text, pin / unpin, and on your own messages "go back and edit"
  (rewind, after a confirmation; the text returns to the composer and files the agents changed are
  put back). Reactions show as chips under the bubble (click one to take it back), quotes and
  "forwarded from" lines above it.
- The pin bar under the header (click: go to the pin and show the next; the list with unpin when
  there are several); a pin of an older session opens that session at the message.
- Search every chat and session (header button or Ctrl+K), matched words marked; a hit opens its
  session and scrolls to the message (loading older pages for it). An older session says so, and a
  new message goes to the newest one.
- The notification inbox behind a bell with the unread count: open one (marks it read, opens its chat)
  or read all; notifications about the chat on screen are marked read at once.
- Tests: 7 more unit tests (59) and the UI test now also pins, replies, searches, unpins and opens
  the inbox.

### Native clients, Phase 6 (Windows): every page of the web client

- The menu (☰) opens Agent, Hub (its ten tabs), Workflow, AI Overseer and Mimi's settings (profile,
  memory, app and system) inside the app. One generic screen runs them all: each list is a definition
  in `apps/windows/src/Mimi.Core/Hub/Catalog.cs` (the frame that asks, the reply, the form, save,
  delete, actions); an item opens in a form and its actions send a frame and show the answer, open a
  sign-in link in the browser, or upload / download / delete a file. Complex values are edited as JSON.
- Workflows can be drawn (a zoomable diagram of the trigger, the nodes and their links); editing the
  nodes is in the form. Packs preview, install and remove; OpenAPI and n8n / Make / Zapier imports;
  knowledge documents (text, URL, uploaded file), search and embeddings; agent pictures, VRM files and
  motions; the gateway's 2FA and password.
- Chat: task cards with pause / resume / cancel / undo, the session bar (title, context meter, older
  sessions, a new session), reading answers aloud with Windows voices (`mimi.autoSpeak`, shared with
  the other devices), the emoji panel, group chats (create, rename, members), chat CSV download and
  delete. Mimiamp playlists rename, export and import.
- Not there: the drag-and-drop workflow editor, node tests, the 2D stage and VRM view, per-chat looks,
  the Workspace, the step-by-step setup wizard, a light theme, WNS (`apps/windows/README.md`).
- Tests: 66 unit tests; a second UI test opens every page and tab, adds / edits / deletes a skill,
  installs a pack, draws its workflow and removes the pack.

### Native clients, Phase 6 (Windows): what the Electron app still had over it

Written on a Mac: compiled there (every C# file, with stubs for the XAML compiler's output —
`apps/windows/tests/tools/mac-typecheck/check.sh`) and unit-tested, but not yet run on Windows.

- Workflow editor: expressions preview their value for the last run's data, else the trigger's sample
  (`workflow-expr-preview`); paths are suggested after `$json.` / `$node[…]` inside `{{ }}`, and
  "{ } เลือกข้อมูล" lists every path (the input, earlier nodes, `$vars`, built-ins). Sticky notes can be
  added, moved, resized, recoloured, edited and removed. A connector node picks service → version →
  operation → connection and shows that operation's own fields (kept in `config.input`), with choices
  read from the service (`connector-operation-options`) once the fields they depend on are set;
  connector and pool triggers show their entry's fields. Undo / redo (Ctrl+Z / Ctrl+Y), copy / paste /
  duplicate / delete keys, auto-layout, and node presets shared through `mimi.nodePreset.*` as on the
  web. Workflow variables are name → value rows.
- VRM: Mixamo motions (.fbx retargeted to the VRM rig, as `feature-vrm.js`); the agent's idle motion
  loops on the chat stage; Agent → "ตัวละคร 3D" plays, stops and deletes motions and sets the idle one.
- The situation picture lies over the chat like an event picture (open, minimised to the corner, or
  closed to a button, remembered per agent until another picture comes), and the agent's gallery has
  its own manager: search, pages, many pictures at once (with 256 px previews), title / tags /
  description, show in the chat, delete.
- Sub-forms instead of JSON: a tool preset gets its tool's own settings, a connection its connector's
  credentials (blank = keep) and OAuth2 endpoints, the profile a card per field (label, value, who sees
  it, this computer only, key).
- Workspace: "ส่งเข้าแชต" attaches the drawing to the open chat, as the Electron app did.
- "ใช้เซิร์ฟเวอร์ในเครื่องนี้": the app starts the core on this computer itself
  (`packages/core/src/app/native-host.ts` with the bundled node, 127.0.0.1, the token in the app
  settings as `npm run app` keeps it), signs in to it and starts it with the app; quitting stops it,
  signing out stops it for good. A Mimi already running there is used and left alone. PC tools go
  through the app's PC agent (`localPcTools: false`). The Windows build carries the core
  (`scripts/pack-core.mjs`, about 240 MB of dependencies).
- Tests: 87 Windows unit tests (82 pass on macOS — the 5 others need Windows paths / DPAPI; one new test
  starts the real core), `native-host.test.ts` on the server.

### Native clients, Phase 6 (Windows): the Electron look, the editors and the Workspace

WebView2 is now allowed where nothing native does the job (the project rule changed): the Workspace
browser, the 3D character and the terminal emulator. Everything else stays WinUI.

- Look: the web app's dark and light palettes (`Services/Theme.cs` recolours the shared brushes in
  place, so a switch shows at once); the theme is the account's `mimi.theme`. The chat list is the
  web's side panel (search, + ใหม่, the direct / group tabs, the page nav, the PC agent line); pages
  have the narrow-window header (‹ back + title). Settings has the web's four tabs: โปรไฟล์ของฉัน
  (account card + sign-out first), หน้าตา (theme, text size, character, sounds), ความจำ, แอปและระบบ
  (this computer's choices, then the server's).
- Chat: the web's header (+ session, ตัวละคร, ข้อมูล, context meter) and composer box; a stage behind
  the messages with the chat's backdrop (its own colour / gradient / preset scene / upload, else the
  agent's Hub scene) and the character — the picture for the newest emoji (outfit, agent sprite,
  portrait, avatar, as `feature-stage.js` picks it) or the agent's VRM model in 3D (three-vrm in a
  WebView2: breathing, blinking, the emoji's mood, the mouth while a reply streams in). The ข้อมูล panel
  shows the chat and the agent's status (editable) and each chat's own look: theme, text size,
  character on/off, how much chat shows over it, its size and place, its background.
- Mimiamp: the web's "blue edition" skin (player LCD, transport, VOL / PAN, SHUF / REP, the equalizer
  with values, the playlist zone), a spectrum visualizer (FFT of what plays), left/right pan, and songs
  of this computer (open files or drop them; played from disk).
- Forms: objects inside an item get their own sub-form instead of JSON (a mailbox's incoming and
  outgoing server, fields shown per account kind); results are drawn readably instead of JSON — a
  pack's report (agents, connectors, workflows, what still needs setting up, warnings), a run node by
  node with its items, the run history — with the JSON one click away.
- Workflow editor: a canvas to drag nodes on, links drawn from a node's output dot onto another node,
  click a link to remove it, add nodes from the server's node types, each node's own fields from its
  spec (conditions as rows), on-error / retries, disable / duplicate / delete, test one node with typed
  input (`workflow-test-node`), save, run, run again from a node, history, delete. The draft rules
  (trigger as a node, sync on save, renameFrom) are in `Mimi.Core/Hub/WorkflowDraft.cs`.
- Setup wizard, step by step as on the web: provider (ChatGPT / Claude plans or an API key) and main
  model → a starter agent → allowed folders → the PC agent → a test chat. It opens by itself once when
  the server cannot chat yet and `mimi.setupDone` is not set; ☰ → ตัวช่วยตั้งค่า opens it again.
- Workspace (☰, the tray or the nav): a window with the folder's files (tree, filter, a text editor with
  save), a browser (WebView2, back / forward / reload, drawing on a picture of the page, copy or save
  it) and a terminal (PowerShell under ConPTY, drawn by xterm.js).
- A start that fails writes `start-error.txt` in the app's local folder.
- Still missing: expression preview in the workflow editor, sticky-note editing, Mixamo motions on the
  VRM, gallery / situation pictures over the chat, WNS. Not tried with a real `.vrm` file.
- Tests: 75 unit tests; UI tests 3/3 (a new one switches the theme, sets a chat's look and backdrop,
  opens Mimiamp, builds a workflow, adds a node and tests it, walks the wizard and opens the Workspace
  with a live terminal).

### 0.8.1-prototype

- PC agent: on the desktop app (Windows and macOS) it now starts by itself after sign-in, no longer waiting
  for the tray switch. Existing installs are switched on once; turning it off in the tray menu stays off.
  Commands and MCP (the "shell" switch) remain off until chosen.
- Release: the Mac build now ships for Intel as well (`Mimi-<version>-mac-x64.zip` beside `-mac-arm64.zip`);
  the updater picks the zip matching the computer.

### 0.8.0-prototype

- Hub: rebuilt for people who have never seen it. Every tab says in one line what it holds; lists are cards
  (or a table for the model pool) with search and filters; adding and editing happen in popups that ask before
  closing with unsaved changes; every delete asks for confirmation in the same popup; tabs that hold movable
  things have import / export. The Mail tab moved into บัญชี (as "กล่องเมล") and the MCP / CLI pointer tab is
  gone (MCP servers are a filter of Node & เครื่องมือ). Lists always follow the server, so a saved item shows
  up at once.
- Model pool: presets pick a provider first, then its model, and take numbers typed in (no sliders) for
  temperature, top_p, top_k, max tokens, min tokens, presence / frequency / repetition penalty. Each field says
  its default value and has a ↺ reset; "ทำสำเนา" copies a preset. Min tokens and repetition penalty go to the
  request body of OpenAI-compatible providers (`min_tokens`, `repetition_penalty`).
- Node & เครื่องมือ: one card grid for workflow nodes, tools, custom tools, MCP servers and connector services,
  with kind and group filters. Node presets are new: a node with its settings filled in, made here or with
  "★ preset" on a node in the workflow editor, listed under "Preset ของฉัน" in the canvas library and shared
  across the account's devices. Import / export covers node presets, custom tools and MCP servers (also the
  `mcpServers` file of Claude Desktop).
- Skill: cards with filters; SKILL.md files import (one opens in the editor, several save at once; Claude's
  `allowed-tools` is read as tools) and every skill exports as .md; the tools of a skill are picked as cards
  from a searchable picker instead of a long checkbox list.
- Trigger: one list for reminders, agent tasks and the trigger of every workflow (open / switch on-off from
  the card), with run, edit, copy and delete. Trigger types are cards too; custom ones can be edited. Google /
  Outlook calendar sync now lives inside the "ปฏิทินเปลี่ยน" type and the mailboxes inside "อีเมลใหม่".
- Group chat follows the design: ตัวต่อตัว / กลุ่ม tabs in the chat list with "+ สร้างกลุ่มใหม่", header
  pills, each reply labelled with who it answers, and a rail with members and their status (tap to @ them),
  who talked to whom in the latest question, and the group's rules. Groups can be renamed, members added,
  removed and reordered (the first answers when nobody is @-called).

- Chat: an agent's own emoji sprite now wins over an outfit's static picture, so uploaded sprites show while
  an outfit is worn; when nothing else is set, the small avatar is used instead of leaving the stage blank.
  An agent without an avatar also uses its first emoji sprite (else its portrait) as the chat-list picture.
- Chat: the character no longer vanishes when its picture cannot be shown. An agent set to 3D shows its 2D
  picture while the VRM loads and keeps it when the model fails to load (or there is no WebGL), instead of an
  empty canvas; a 2D picture that fails to load or decode is skipped for the next one (portrait → sprites →
  avatar) instead of leaving the stage blank.
- Chat (character on): message level 1 shows the two newest messages instead of one. The message box no
  longer sits on a plain band: the stage and its backdrop run on behind it (glass box on desktop), and only
  the log is cut above it.
- Android: the back button closes the topmost picture, popup, menu or side panel, or goes from a chat or
  page back to the list; with nothing left the app goes to the background instead of closing.
- Motion: new messages slide in (history renders do not replay it), screens fade in, popups and menus
  pop, toasts slide in, the mobile chat list slides in, and buttons give a small press. All off with the
  system's "reduce motion".
- Permissions: task and session approvals belong to the agent that asked. In a group chat or a handoff, another
  agent in the same turn/session asks on its own and no longer inherits the approval. Renaming an agent moves
  its forever approvals, and deleting one drops them so a later agent with the same name cannot inherit them.
  Removing an old "every agent" approval in Settings now clears only that list, not the same tool family from
  the individual agents.
- AI Overseer: the prompt now includes a workspace manual (Files, Browser and Terminal panes, the built-in
  Chromium browser, Mimiamp and the screens of the web client), and the mimiamp tool is available to it.
- Settings: a "start Mimi when the computer starts" switch in the desktop app (Windows/macOS), and the Windows
  build now writes Mimi's name, version and icon into the .exe instead of leaving Electron's identity, so Task
  Manager, Alt-Tab and the startup-app list say Mimi.
- Mimiamp: songs are read from `MIMI_MUSIC_DIR`, then `<user>/mimiamp`, then `<app>/mimiamp`, then the built-in
  demo folder (the first one with audio files); a folder at the project root is copied by the Docker build too.
- Workspace: a page that crashes or reloads no longer floods the log with "Render frame was disposed" while
  its shell keeps printing; the shell (and anything it runs) stops with the page, and a crashed page reloads
  itself once. Unsaved edits in the file preview are marked with ● and need a confirmation before another
  file, Close or another folder drops them. The file filter keeps a folder visible when something inside it
  matches. After the shell exits, Enter starts a new one.
- Packs: an installed pack can be removed. Hub > แพ็ก shows a preview of the agents, OpenAPI connectors and
  workflows the pack created and deletes only those; items another workflow or agent still uses are kept and
  listed. Reused agents and connectors are never removed. Packs installed before ownership tracking only lose
  their record, and their items stay.
- Accounts: two-step sign-in now issues 10 one-time recovery codes when it is enabled (80 random bits, stored
  hashed, shown once), accepts one in the code field, and can replace the unused set from Settings with the
  password. Settings also has a password change that signs out the other devices but keeps the current session.
  The other open devices of an account get a "new sign-in" alert when a session is created.
- Calendar: Microsoft Graph subscriptions now ask for lifecycle notifications. A removed subscription is
  recreated on the next pass, a missed notification triggers a delta pass, and an expired authorization shows
  in the Calendar sync panel until the Microsoft account is reconnected. Google and Microsoft accounts can
  also pick which calendar to watch (Hub > Trigger > Calendar sync > เลือกปฏิทิน; the list comes from the
  provider, or an id can be typed; Microsoft also offers "all calendars"). Switching stops the old push
  channel/subscription and starts a fresh baseline.
- Tunnel: a named Cloudflare tunnel can be configured beside the quick one (`MIMI_CLOUDFLARED_TUNNEL` with
  `MIMI_CLOUDFLARED_URL` or a hostname in `MIMI_CLOUDFLARED_CONFIG`). Its address stays the same across
  restarts and the core starts it by itself unless `MIMI_CLOUDFLARED_AUTOSTART=0`; the settings screen shows
  the mode and name.
- Connectors: OpenAPI import now infers pagination for common list endpoints (page + size parameter, or a
  cursor/page token with `nextPageToken`/`nextCursor`/`paging.next`/`links.next`) and reads an
  `x-mimi-rate-limit` extension as `{ requests, perMs, burst? }`. Triggers are still never derived.
- Desktop: the packaged apps flip Electron fuses before signing (`scripts/fuses.mjs`): RunAsNode stays on for
  the PC agent and Workspace terminal, while NODE_OPTIONS and CLI inspect arguments are disabled.
- Packs: `MIMI_PACK_CATALOG_URL` can add a remote catalog (an https JSON array or `{ "packs": [...] }`) to
  Hub > แพ็ก. Entries are validated like pack files, shown with a "remote" badge, and the fetch is capped at
  4 MB / 5 seconds. There is no signature; only use a source you trust.

## 0.7.9-prototype - 2026-11-01

- Packs: Hub > แพ็ก installs ready-made sets of agents, OpenAPI connectors and workflows in one go, with a
  credential checklist (model provider, connector connections, Google / Microsoft accounts and vault secrets the
  workflows use) that is checked live and kept for installed packs (`user/packs/<id>.json`). Three packs ship with
  the app: morning weather brief (Open-Meteo), USD/THB rates (Frankfurter), both without keys, and an evening Gmail
  digest. Pack files (`format: 1`, JSON) can be installed too. Preview changes nothing; install never overwrites
  (existing agents and connectors are reused, taken workflow names get a suffix), saves every workflow switched off,
  imports connectors through the OpenAPI import rules, and refuses unknown tools, unknown triggers, a built-in pack
  id and agents that would mix outside content with the shell. See `docs/packs.md`.
- First run: a setup wizard opens over the app when nothing can chat yet: provider (Claude plan, ChatGPT plan or an
  API key, plus the default chat model), a starter agent (secretary, researcher, PC helper or coder, from the new
  `agent-presets` message), allowed folders, the PC agent and a test chat. Finishing or skipping is remembered across
  devices; Settings has "ตัวช่วยตั้งค่า" to open it again. Presets that read the web or mail have no shell tool.
- Desktop releases: every release carries `SHA256SUMS.txt`, and the desktop updater refuses a zip whose size or
  SHA-256 differs (or a release without the file). When the installed app is publisher-signed, the update must carry
  a valid signature from the same publisher (Authenticode subject on Windows, Team ID on macOS), and a notarized Mac
  app keeps its quarantine flag. The builds sign when certificates are configured (`scripts/signing.mjs`:
  `WIN_CSC_*` for Authenticode with signtool, `APPLE_SIGN_IDENTITY` for Developer ID with the hardened runtime,
  `APPLE_ID` / `APPLE_APP_PASSWORD` / `APPLE_TEAM_ID` for notarization), and release.yml passes them from secrets;
  without them the builds stay unsigned / ad hoc as before.
- Tunnel: Settings > แอปและระบบ can open a Cloudflare quick tunnel (`cloudflared tunnel --url`, found on PATH, the
  usual install folders or `MIMI_CLOUDFLARED`) and shows its https://….trycloudflare.com address. Webhook URLs in the
  app switch to it and calendar push subscribes to it when no calendar address is configured. It is refused on a
  core that already has a public address or a `MIMI_TOKEN` shorter than 16 characters, ChatGPT plan sign-in is
  refused while it runs, the sign-in limiter counts tunnel callers by `cf-connecting-ip`, and cloudflared gets no
  secrets in its environment.
- Accounts gateway: sessions now also end `MIMI_SESSION_MAX_DAYS` (default 90) after sign-in, however often they are
  used. Each account can turn on two-step sign-in (TOTP, any authenticator app) in Settings with its password and a
  first code; sign-in then asks for a code, each code works once, wrong codes count toward the sign-in limits, and
  `accounts 2fa-reset <user>` removes it (and signs out every device) when a phone is lost.
- Connectors: OpenAPI import is usable from the app. Hub > Node & Tools > "+ นำเข้า OpenAPI" previews an OpenAPI
  3.x JSON document (operations with risk, tool names, unsupported parts, warnings) and on confirm stores it in
  `user/connectors/imported/<key>.json` and adds its tools without a restart; imports load again at start-up and can
  be replaced or removed. Imports are JSON only (2 MB), https and non-local servers only, may not reuse a native key
  or an existing tool name, and are capped at 50 connectors / 200 operations. Every imported operation is
  `untrustedInput` (so it cannot share an agent with the shell), risk follows the method (GET read, DELETE delete,
  others write), and a hand-edited file cannot relax that, add triggers, use absolute URLs or borrow Google tokens.
  A broken file is skipped with a log line; the 50 native connectors are unchanged. New messages
  `connector-import-preview` / `connector-import-save` / `connector-import-delete` → `connector-import-report`.
- Providers: `claude-subscription` lets a Claude Pro/Max user chat through their own plan by driving the installed
  Claude Code CLI (or `CLAUDE_CODE_OAUTH_TOKEN` on a server). Its built-in tools, claude.ai connectors and settings
  files are off, so the prompt is Mimi's alone; Mimi's tools reach the CLI over an in-process MCP bridge and still go
  through the permission gate.
- Providers: `chatgpt-plan` lets a ChatGPT Plus/Pro user sign in with ChatGPT (OAuth with PKCE on a loopback port)
  instead of pasting an API key; requests go to the Responses API with the access token. Tokens are kept in
  `chatgpt-plan.json` beside `auth.json` and revoked when the provider is removed. A core served from a public
  address refuses to connect, since the sign-in program covers local apps only. Settings show a connect box that
  updates itself when sign-in completes.
- Notifications: opening a chat marks its notifications read, and a notification for the chat on screen is not
  counted as new, so the bell no longer counts replies already seen.
- Desktop: the Workspace browser keeps its sign-ins across restarts (until sign-out) and flushes cookies after each
  page load. The Workspace terminal shows UTF-8 output (Thai file names), sends Thai commands intact, Ctrl+C stops
  only the running command, and Restart kills the whole process tree.
- Web UI: the empty chat view explains what to do, Mimiamp has a back button on narrow screens, the floating chat
  settings panel has a close button, and the Settings header counts its real tabs.
- Dependencies: `undici` updated to 7.30.1 (`npm audit` clean).

## 0.7.8-prototype - 2026-10-31

- MCP: the legacy HTTP+SSE transport is supported next to stdio and Streamable HTTP; a refresh also records the
  server's health latency. A dropped transport reconnects at once, then backs off (1 s doubling to 60 s, five
  tries), and an SSE stream that ends closes the session so the next call starts a fresh one. Agents still see
  tools as `mcp_<server>_<tool>` with risk and `{{secret.NAME}}`.
- Permissions: each agent can carry its own `permissions` map (allow / ask / deny per tool or preset), enforced in
  chat, task gates and workflow tool nodes; the agent editor shows a searchable allow/ask/deny matrix. Approval
  cards offer once / task / session / always; forever grants are stored per agent (old global grants still apply as
  `*`) and removable in Settings.
- Coding tools: `grep`, multi-file `apply_patch`, `git_status` / `git_diff` / `git_log` / `git_commit`, and background
  `run_shell` with `shell_output` / `shell_stop`; rewind now restores `apply_patch` changes too. A separate project
  allowlist narrows `run_shell` to approved folders inside the allowed folders; the PC agent intersects the list with
  its own folders, so the core can narrow but never widen what runs.
- Agents: `lazy_tools` plus `tool_search` keep large tool lists out of the prompt until the model asks for them;
  `send_to` can cap a sub-agent's rounds/tokens; `send_agents` runs up to 8 sub-agents in parallel; `plan_set` /
  `plan_read` and `todo_write` / `todo_read` track long work, with the checklist shown open in the chat.
- Custom workflow nodes are first-class node types (`custom:<name>`) as well as the older plugin node, and may declare
  several outputs; an item's `$output` chooses one.
- Workflow nodes: `assert`, `debug`, `json_schema`, `agent_call`, `mcp` and `notify`; `$secret.NAME` works in every
  expression (and in the code node) without writing the value into the workflow. The notify node posts to the agent's
  chat and raises one inbox notification, with vault values redacted.
- AI Overseer: `agent_test` (alias of `agent_message`), `secret_audit`, `config_diff` / `config_rollback` (agents,
  tools, presets, skills and workflows; writes are snapshotted first), and `run_log` (tool call counts, failures
  and duration, backed by migration 023; chat tools plus workflow `tool`, `mcp`, `connector` and `sheets` nodes are
  logged, and `tool_test` records the tool it tested).
- AI Overseer, layer 1: it can read files, run shell commands (`run_shell` / `shell_output` / `shell_stop`), use the
  built-in browser and take screenshots, notify the user, send mail, schedule reminders or recurring tasks for itself,
  write secrets through `secret_set` (the value is hidden from cards and history), start Google/Microsoft sign-in with
  `oauth_start`, enable or disable a reviewed workflow with `workflow_enable` / `workflow_disable`, and update its own
  agent (never rename or duplicate it).
- Secrets: workflow run history, debug output, errors and the run result redact the actual vault values, not just
  credential-shaped text; a tool may hide its own input with `redactInput`. `git_commit` refuses `.env`, key and
  credential files unless `allow_secrets` is set.
- Calendar, contacts and files: Google Calendar events can be updated and deleted next to list/create; Google
  Contacts and Outlook Contacts can be searched, created and updated; Google Drive gains `drive_share` and
  `drive_update_metadata` next to `drive_upload` (multipart, up to 50 MB), and the `google_drive` connector gains
  `upload_file` (base64), `rename_file`, `share_file` and `share_anyone`; OneDrive gains `onedrive_upload`
  (Files.ReadWrite, up to 50 MB). `media_trim` cuts video/audio to a new file without touching the original.
  Google and Microsoft accounts must be reconnected once to grant the contacts / file-write scopes.
- Media editing: `pdf_merge`, `pdf_split`, `pdf_delete_pages` and `pdf_rotate` (pdf-lib), `image_crop` /
  `image_rotate`, `video_merge` and `media_subtitle` (soft SRT track) all write new files and never change the
  originals. MCP servers get a quiet 15-minute health check over the existing connection.
- Layer 2 editing: `pdf_delete_pages` / `pdf_rotate`, `image_crop` / `image_rotate`, `media_trim` and
  `media_subtitle` accept `in_place: true` and replace the source only after the write succeeded; the previous
  version is kept as `<name>.mimi-backup<ext>` unless `backup: false`. `media_subtitle` can burn the subtitles into
  the picture (`mode: "burn"`, MP4/MKV/MOV), and `media_extract_audio` writes MP3/M4A/WAV/OGG audio from any media.
  Without `in_place` the tools still write a new file and leave the source alone.
- Apps: `install_app` installs or updates a package through winget, Homebrew, Chocolatey, Scoop or apt. It accepts
  only a package id (no flags or command text) and runs the manager with fixed arguments and no shell; the PC's
  local consent and the agent permission gate both apply, and the Overseer can use it.
- Statements and payments: `statement_read` parses CSV/TSV, OFX/QFX and QIF bank or card statements (Thai and
  English headers) into normalized transactions with money-in, money-out and net totals; it is read-only, never
  contacts a bank and never changes the file. Stripe's `create_payment_link` and `refund_payment` now require the
  exact `confirm` phrase and always ask the user, even if a grant exists; every call is recorded in `tool_calls`
  for `run_log`. Direct bank transfers are not implemented.
- Browser secrets: `browser_fill_secret` fills a password or card field on the current page from a named vault
  secret. The model passes only the secret name and never sees the value; the PC-side tool only accepts password /
  payment fields, snapshots hide their contents, and every call needs a fresh "this once" approval (task, session and
  forever grants do not cover it). Unattended workflows and `tool_test` refuse it.
- Chat: room settings sync across devices, a go-to-bottom button, and permission notifications.
- Triggers: schedule times are shown in the local time zone, not UTC.
- Chat: the message action bar (love, react, reply, forward, copy, pin) sits under the bubble and is no longer
  clipped by the message's paint containment.
- Chat: the character stage keeps its last picture when an emoji has no picture yet, and falls back to another
  sprite when an agent has no portrait, instead of going blank.
- Chat: changing text size or the message level keeps the reader's place (and the chat settings panel no longer
  jumps to the top after every change).
- Errors in the chat and in toasts now carry a stable code such as `E-AUTH-401`, `E-RATE-429`, `E-NETWORK`,
  `E-CONTEXT`, `E-CONFIG` or `E-BUDGET`. The AI Overseer can explain any code with `error_codes`; the same
  catalog is in `docs/error-codes.md`.
- AI Overseer: `trigger_list` / `trigger_get`, `agent_message` (test a prompt, rate-limited), `workflow_runs`,
  `tool_test`, `config_validate`, and `agent_history` / `agent_restore` plus `tool_history` / `tool_restore`
  (the last 10 versions, snapshotted before every write).
- Tasks: a first-class task model and deterministic runner with steps, gates, verification, receipts and undo;
  SQLite migration 022; `task_run` / `task_undo` offered to every agent.
- File organizer: `organize_files` / `undo_organize` with a dry-run plan, journal, rename/skip/safe-overwrite
  conflict policy, no deletion, and path-guard enforcement.
- Permissions: session-scoped "allow for this task" grants by trace + tool family, 15-minute assist timeout,
  and a plain-language permission card with the raw input behind details.
- Local consent: the PC agent asks on the user's machine before non-read actions, through the desktop dialog
  or an OS dialog; a task approval is cached for that task and tool family.
- Workspace / developer task: `workspace_*` tools with a cross-platform command runner, sanitized env, command
  policy, git checkpoints (`refs/mimi/checkpoints/*`), diff and backup-safe undo; a developer recipe that
  reproduces a failing test, fixes it with an agent, reruns the tests and shows the diff without commit/push.
- Desktop: packaged builds now run the PC agent outside `node_modules`; Node 24 no longer refuses to strip
  TypeScript types, so the PC agent connects after the tray switch is enabled.
- Media: `photo_scan`, `photo_apply`, `photo_undo`, `photo_verify`, `media_contact_sheet` and `media_transform`
  with ffmpeg/ffprobe detection, exact and perceptual duplicate grouping, blur scores, EXIF, a sampled vision
  budget (`max_cost_usd`), read-only originals and backup-safe undo; `photo-cull` task recipe.
- Browser: `browser_upload` (CDP file inputs, allowed folders), `browser_wait`, `browser_focus` and
  `browser_check`; login/OTP/CAPTCHA become a handoff instead of being bypassed.
- YouTube: `youtube-upload` task recipe with optional audio+cover mux, metadata, a second confirmation for a
  public publish, URL verification and a receipt; passwords are never typed.
- Native desktop: `computer_observe` / `click` / `type` / `key` / `scroll` / `app` / `menu` / `wait` /
  `screenshot` / `highlight` with Windows UI Automation and macOS System Events, ref-based actions, an app
  allowlist, active-app checks and secure-field refusal.
- Mail: `mail-pop3` guided recipe for Apple Mail, Outlook and Thunderbird; it fills non-secret fields, hands the
  password to the user, tests the connection and sends one test mail after a separate confirmation.
- Autonomy: background tasks are opt-in (`MIMI_ALLOW_BACKGROUND_TASKS=1`), unfinished tasks pause after a
  restart, `task_resume` restarts resumable recipes, `task_list` / `task_audit` expose JSONL records, task results
  notify the inbox and `task_kill` stops every running task.
- Realtime calendar sync: Google `events.watch` channels and Microsoft Graph `/me/events` subscriptions push
  changes to `/api/calendar/push/<token>` (Graph `validationToken` handshake, Google channel token and Graph
  `clientState` checks, `syncToken` / `/me/events/delta` incremental reads, per-account state, three-day
  subscription renewal and dedupe). A 15-minute delta poll runs as the safety net, so a local install without a
  public HTTPS tunnel still works; the new calendar workflow trigger turns created/updated/deleted events into
  items on Google or Outlook accounts.

## 0.7.7-prototype - 2026-10-30

- Themes: a warm rose / plum palette with light and dark modes (Settings → หน้าตา), and
  each chat can keep its own theme. The status chip is centred, the composer's blurred
  glass is back on Android, and the message box no longer shows a scrollbar.
- Desktop: a separate Mimi Workspace window with the built-in browser, a project file
  tree and text editor, and a PowerShell terminal. Open it from the tray or Settings.
- Browser tools may share an agent with a shell tool (the user watches that window; shell
  calls still ask for permission), and the PC-offline message says how to connect the PC
  agent. chat_1 is 20 % quieter.
- Voice messages and `read_document` recordings get the app's language as a system
  instruction, not only in the question, so MiMo and other Chinese-biased models keep the
  transcript in Thai/English. The web client also remembers the language it guessed on the
  first load and hands it to the server, which is what was missing on existing installs.
- Typing Thai on a phone is smoother: the character stops drawing (and drops its shadow)
  while the message box has focus, the glass buttons stop blurring over it, the box stays at
  16px so Android no longer zooms on focus, the Thai line-break rule is set at load, and
  messages far off screen are only laid out when they scroll into view.

## 0.7.6-prototype - 2026-10-30

- Sounds: every app sound plays at 30 % volume. On Android the three chat sounds are bundled
  in the app and loaded once, so they start at once instead of being fetched per tap; on the
  web they are fetched at load and decoded on the first gesture.
- Reasoning effort / temperature / top_p belong to the model preset only; the per-agent
  `effort` field is gone (old agent files with it still load) and the presets' parameters now
  also reach summaries and attachment reading.
- Audio transcription: models that put the transcript in the reasoning channel (MiMo v2.6
  Flash via OpenAI-compatible gateways) no longer give an empty transcript.
- A sent message no longer disappears when its stored echo arrives (it was wrongly kept
  marked as pending).

## 0.7.5-prototype - 2026-10-30

- Mail: besides Gmail / Outlook, any IMAP or POP3 mailbox can be watched, with optional SMTP
  sending; passwords are typed in Hub → Mail but kept only in the machine's vault.
- Workflows: custom nodes (defined from files) appear in the editor; trigger pool, sandbox
  and runner updates.
- Notifications remember which agent raised them, so Settings can mute chosen agents.
- The app's time zone is a setting that takes effect on the next message, no restart.
- Desktop: a built-in browser window with its own profile, driven by the PC agent.
- Android: notification icon and push-service / widget fixes.

## 0.7.4-prototype - 2026-10-30

- The header and the chat list say "กำลังตอบ…" (was "กำลังพิมพ์…") while an agent answers.
- Voice messages: the transcript is written in the language of the app (Thai or
  English) instead of whatever the model guesses (it had answered in Chinese), and
  while a recording is being turned into text the header and chat list show
  "กำลังถอดเสียง…".
- The night scene (moon and stars) behind the one-to-one chat is gone: a plain
  background until backdrops come back.
- Typing Thai on a phone: the message box no longer lays its whole text out again
  on every key (it measures its height after a pause), breaks Thai lines without the
  browser's word dictionary, and the 3D character holds still for a moment after each key.
- Switching chats and coming back from the background is lighter: a chat opens with
  its newest 40 messages ("ดูข้อความก่อนหน้า" loads more), and the catch-up after the
  app wakes only adds what is new.
- Android: the widget is dark and headed "ข้อความที่ยังไม่ได้อ่าน" with the total of
  unread replies. A small foreground service (silent status-bar entry "รอข้อความใหม่จาก
  agent") asks the server every 30 seconds, so a reply arrives as a notification with
  its text even while the app is folded away.
- The mail-watch screen script (feature-mail.js) is served again (it returned 404).
- Sounds: chat_1 when you send, chat_2 when an agent finishes answering, chat_3 when
  an agent asks for permission (same on/off switch and quiet hours as before).

## 0.7.3-prototype - 2026-10-30

- Auto-update works again: the apps look at GitHub's "latest release", which skips
  pre-releases, and v0.7.1 / v0.7.2 had been published as pre-releases. Tags like
  `v0.7.3-prototype` are now normal releases (only `-rc` / `-beta` are held back).
- Sessions roll over by length too: once a conversation passes `session.max_tokens`
  (default 200 000, 0 = off) the next message opens a new session with the old
  one summarized, besides the silence rule. Both numbers are editable in
  Settings → แอปและระบบ → Session อัตโนมัติ.
- Context meter from the first design: a percentage at the top of the chat and a
  "Context ของ session" panel in the chat settings (tokens used / window,
  cache hit, cost of the session, summary threshold, session-length limit).
- Storage is split: chat media (removed after 7 days) and the user's own media
  (agent pictures, backdrops, outfits, gallery, VRM; kept until deleted), each
  with its own quota.
- Google / Microsoft accounts and the search / weather keys live only in
  Hub → บัญชี; the duplicate forms in Settings are gone.
- A voice recording with no sound is read as "(no speech)" without a model call,
  and a model that answers a transcription with nothing is asked once more.
- Typing on a phone: no blur behind the message box, and the character redraws at
  ~15 fps while a text field has focus. The chat-settings card scrolls as a whole.

## 0.7.2-prototype - 2026-10-29

- Each picture in a batch can carry its own caption ("คำบรรยายรูปนี้"): it shows
  over the picture in the chat and reaches the model with the file, apart from
  the AI's description (database schema 19, upload header `X-Mimi-Caption`).
- Staged files are uploaded when the message is sent, so captions can be
  written first.
- Smoother typing: the chat box redraws once per frame instead of on every key.
- The language buttons are only in Settings, no longer repeated in each chat's
  settings.
- Android: a reply now posts a notification with its text even when the WebView
  still reports itself visible; the fallback body is "มีข้อความใหม่".
- The chat list marks unread replies with "ใหม่" (and so does the home-screen
  widget, from the same read state); opening a chat clears the mark everywhere.
- The header says which agent is typing, and names the agent taking over on a
  handoff or when one agent delegates part of a turn to another; on a phone with
  the character on, a floating chip shows the same.
- Staged pictures have a clear per-picture caption box, and videos can carry a
  caption too.
- Settings and the other pages scroll properly on phones (dynamic viewport,
  safe areas, and the keyboard resizing the page).

## 0.7.1-prototype - 2026-10-29

- "Push mail": watches the connected Google and Microsoft accounts and any IMAP /
  POP3 mailbox for new unread mail and raises a notification for each.
- Subscription ("รายเดือน") logins for providers, as an alternative to an API key.
- Export tools: files such as PDF are made by the agent (a Thai font ships with the app).
- PC agent: a screen tool.
- Conversations remember when they were last read, so new ones are marked "ใหม่"
  (database schema 18).
- Android app: sync and widget fixes.

## 0.7.0-prototype - 2026-10-29

- Chat sounds: a short "pop" when a message goes out and two notes when the
  agent finishes its reply (made in code, per device; Settings has a switch and
  buttons to hear them; quiet hours mute them).
- Screen settings follow the user to every device: character position (per
  mobile / desktop layout), chat over the character, the character on/off,
  chat and notification sounds, read-aloud and language are kept on the
  server (`ui` in app-settings.json) and sent to the other open devices at
  once; the first device to connect hands up what it had.
- Character position has no limit: the sliders reach further (zoom 0.1-10×,
  ±300 %) and a number box beside each takes any value.
- Android app: its own WebView instead of a Chrome Trusted Web Activity, so the
  microphone and camera are the app's permissions (asked at the first start and
  when the page needs them; the camera button opens the camera app). Files the
  page saves go to Download. Web Push does not reach a WebView: the app checks
  for new replies about every 15 minutes and notifies instead.
- Android home-screen widget "แชต Mimi": the newest chats with picture, name,
  time, last message and a badge of unseen replies; a row opens its chat. The
  server answers it at `GET /api/widget?since=<iso>` (Bearer token).

### Fixes

- OAuth like n8n's credential form. Microsoft accounts take a client secret
  (an Azure app under the "Web" platform, such as one made for n8n); it goes
  with the code exchange and every refresh, never into the browser link. The
  account form and OAuth2 connections show the OAuth Redirect URL to register
  (with a copy button), the Authorization and Access Token URLs, and, for
  connections, editable endpoints and scopes per connection (https only; the
  token URL still goes through the net guard). "บันทึกและเชื่อมต่อ OAuth2"
  saves and opens the sign-in in one step. Settings take
  `MICROSOFT_CLIENT_SECRET`.
- Windows desktop app: the sign-in is remembered until sign-out. Emptying
  Chromium's folder at start also removed "Local State", which holds the key
  that seals `session.bin` on Windows, so every start asked again.
- The sign-in page of a one-person core asks for a password (the core's
  `MIMI_TOKEN`) instead of a "token"; settings say "ออกจากระบบ".
- Windows: `npm run build:win` also makes `Mimi-<version>-win-x64-setup.exe`, a
  per-user NSIS installer (Start menu + Desktop shortcuts, uninstall entry).

- A base URL (`api`) set for a provider in the settings file now replaces
  per-model endpoints the models.dev catalog pinned, so a gateway change takes
  effect everywhere; a per-model `provider.api` in the settings file still wins
  over the provider-level one.
- Read tools (`read_file`, `list_dir`, `file_info`, `find_files`) reword ENOENT/
  ENOTDIR errors to show the resolved path and the working folder, so agents
  (especially sub-agents) no longer retry with doubled relative paths.
- Startup now reports reminders/memory restored from the `triggers/` and
  `memory/` mirrors into a database that did not have them, instead of silently
  reviving state after a database loss or on a fresh install from a synced
  folder.

### Connector platform

- 50 native connectors (214 operations) with Quick Work families, connection
  and OAuth account resolution, poll/webhook triggers, pagination, rate limits,
  retries and version pinning.
- One generic `connector` workflow node; n8n, Make and Zapier imports become
  disabled workflows with native connector nodes, unsupported-step
  placeholders, redacted credentials and a report. OpenAPI import produces a
  draft and report only (no persistence/registration yet).
- Connector versioning: latest semver is used by default, workflow nodes can
  pin a version, and deprecated versions are reported in the run trace.

### Reliability and observability

- Workflow run queue with global/per-agent/per-workflow limits, cancellation,
  optional node/run timeouts, webhook deduplication and persisted idempotency.
- Run history keeps the newest 50 runs per workflow with capped node input/
  output, attempts, connector traces, error codes and redaction on write/read.

### Security

- Guarded outbound HTTP for connector runtime, workflow HTTP/poll, OAuth token
  endpoints and custom tools: private/link-local/metadata destinations are
  refused, redirects are re-checked, and credential headers are stripped on
  cross-origin redirects.
- Custom HTTP tools need an explicit local-network opt-in; concurrent OAuth
  refreshes share one request. Residual risks are documented in
  `docs/connectors/security-review.md`.

### Tests and docs

- E2E coverage for connector workflows, error workflows and imported workflows;
  performance/stress coverage for 50 connectors, 1,000 items and queue/rate
  limits. The runner caps executions at 1,000 nodes and now fails explicitly
  instead of silently truncating a long or cyclic workflow.
- Connector authoring, release checklist and performance docs added under
  `docs/connectors/`; full suite 528 tests passing.

## 0.5.0 — 2026-10-20

- **Native app.** The window is Electron (`packages/desktop`) instead of an Edge `--app` window: closing it hides it (nothing resets; the chat, scroll and recording state stay), it can be resized and maximized, remembers its size and place, has no browser menu, zoom or page context menu (right-click only on text), and lives in the tray (open chat / Agent / Hub / settings, hide when clicking elsewhere, always on top, quit). The core still runs as its own Node process (so better-sqlite3 needs no Electron rebuild, and Docker/VPS keeps working); the launcher and the window talk over node IPC. Without Electron installed the app opens in the default browser. `tray.ps1` and all the Edge code are gone.
- **Mobile first.** The app is designed for mobile mode - a window up to 820px wide, one pane at a time; the native window opens at 410x820. Agent, Hub and Settings now open inside the same window (before, they opened a second desktop-sized window); every Hub tab was checked at phone width and the screens that spilled out (model pool, tool list) were fixed. Wider windows are desktop mode (chat list beside the chat). `?ui=compact` and the `.compact` styles are gone: one rule, the width of the window.
- Text in more than one language: `i18n.js` with Thai and English (`t('key')`), the language is switched in Chat setting. The chat actions, the voice button, Chat setting and the character placement use it; the older screens are being moved over (see docs/tech-review.md).
- The mic code moved out of app.js into `feature-voice.js`; the app looks like an app (no text selection outside messages, thin scrollbars, default cursor, no image dragging).
- Review of the stack, the engine and what to split next: `docs/tech-review.md`.
- The window sizes: the native window defaults to mobile size (410x820) and is free to resize; crossing 820px switches to desktop mode by itself. The right-hand info panel stays closed until opened (it opens by itself only from 1480px) and the choice is remembered.
- The character stage (night scene, the figure in the middle, newest messages over the lower half) now works in desktop mode too; before, the desktop chat laid the bubbles over the figure. A button in the chat header (🧍 in mobile mode) switches the character off for the plain chat (names and times visible, no backdrop); each mode remembers its own choice.
- Mobile mode with the character on is a clean screen: the character and the newest messages, glass (blurred, see-through) buttons - ≡ (chat list) and "Chat setting" at the top; talk, attach and the message box with send / stop inside it at the bottom. "Chat setting" unfolds the settings as a card under the button and folds back with "ย่อ", by tapping the chat, or with Esc; the things the clean screen leaves out (character on/off, search, new session, "แสดง prompt") are in it. The same panel, when it floats over the chat in a narrow desktop window (up to 1180px), now has the "ย่อ" button too - before, it covered the button that opened it and could not be closed.
- Chat setting got three things. **Where the character stands**: with a 3D model the camera - turn (-180° to 180°), tilt, zoom, slide left/right and up/down; with a 2D picture only size and slide; "รีเซ็ตตำแหน่ง" puts it back. Remembered per agent, per kind and per mode, and the panel fades while a slider is held so the character shows behind it. **Message level** (direct chats with the character on): 0 no chat bubbles, 1 only the newest message, 2 all of them (the usual); a pending permission card always shows. **The button itself** is an icon (sliders) in the clean mobile screen and turns into a back arrow while the panel is open.
- The mic button in mobile mode: **press and hold** to talk (the button grows and glows, rings spread from it, the bar beside it shows the time and a waveform that follows your voice); **release** sends the voice message at once; **slide left or up** and the bar turns red ("ปล่อยเพื่อยกเลิก") - releasing there cancels. A **quick tap** talks hands-free: tap the mic again to stop (the clip waits in the box), ✕ or Esc cancels. A hold shorter than 0.7 s is treated as a slip and dropped.
- The attach button with a finger: a **tap opens the camera**, a **long press** opens the list (camera, picture, file, sound, video). With a mouse a click opens the list as before.
- Every message shows its time under the bubble (also in the character stage and for the reply that is still streaming in).
- Message buttons: love, other reactions, reply, forward, copy and pin appear when the pointer is on a message (tap on touch screens); the same actions are in the context menu. Pinned messages are listed in a bar under the chat header (click to jump, "ทั้งหมด" to see them all). Marks are stored in the message log (schema v15) and shared by every client.
- The stop button takes the place of mic / send while a reply is coming (and Esc stops it when the box is empty). A finished reply is reloaded from the log so its bubbles can be pinned, reacted to and replied to right away.
- Providers: the model list is only fetched, never typed. The form lost the model box; editing a provider shows what was fetched, and a new URL or key fetches again.
- Placeholder "ทัก<name>…" in every direct chat.
- The portable macOS app: `npm run build:mac` writes `dist/mac/Mimi.app` (Node runtime and production dependencies inside) and `dist/Mimi-<version>-mac-<arch>.zip`. On an Intel Mac this is an x64 build.
- Model pickers follow the input: the agent editor and Settings group models by what they read (text, image/PDF/video, audio), background work (summary/memory) and what they make (image, speech, video), and each list offers only models whose models.dev type and modalities fit (an embedding model is not offered as a chat or vision model). A model without metadata stays offered, and saving a model the catalog says cannot do the job is refused.

## 0.4.0 — 2026-10-20

- User data moved out of the app: everything the user owns now lives in `Documents/Mimi` (backups in `Documents/Mimi/backups`). The desktop app moves an old `<app>/user` folder there on its next start, while nothing runs. The browser profiles of the app windows go to `%LOCALAPPDATA%/Mimi` instead (machine-local caches). `MIMI_USER` still picks any folder; `MIMI_ROOT` (servers, tests) keeps `<root>/user`.
- Tray window looks like the approved mobile design (`design/screens/11-mobile-direct.png`): character stage with a default night scene, status chips, light/dark bubbles over the figure, older messages fading out above the face, a "แสดง prompt" switch that shows tool calls, camera button, round mic/send button, "ทัก<name>…" placeholder. It opens straight into the last chat or the main agent's chat.
- The tray window behaves like a tray panel: in the corner above the taskbar, above other windows, not on the taskbar, hides when it loses focus, the tray icon toggles it.
- No translate / sign-in prompts in the app windows.
- The figure on the stage retries when its picture failed to load.
- VRoid on the chat stage: an agent set to "โมเดล 3D (VRM)" is drawn live in the chat (relaxed standing pose instead of the T-pose, breathing, blinking, eyes on the viewer, spring bones, the mood of the last emoji as an expression, the mouth moving while a reply streams in).
- Outfits can carry their own `.vrm` (Hub → ตู้เสื้อผ้า): when the agent's "ชุด" status is that outfit, the stage swaps to its model with a short fade. Agents with `status_set` change clothes themselves.
- The agent editor's 3D preview faces the camera (it showed the model's back) and shows the expression buttons once the model has loaded.

## 0.3.0 — 2026-10-19

- Tray app (Windows): `npm run app` / the Mimi shortcut puts an icon in the notification area. A click pops up a phone-sized chat window above the taskbar; Agent, Hub and Settings open in a normal desktop-sized window (also from the tray menu). `MIMI_TRAY=0` keeps the old single window. While no window is on screen, notifications show as Windows notifications from the tray icon.
- Notifications for other chats: each client tells the core which chat it shows; an agent reply or workflow message in a chat nobody is looking at becomes a "message" notification (inbox, toast that opens the chat, push).
- New agent tool `notify_user`: an agent posts in its own chat with the user and raises a notification, also from delegated or scheduled work.
- `web_search` and `map_search` work without a Serper key (DuckDuckGo and OpenStreetMap as fallbacks).
- Memory writer accepts the tool-call variations of small models instead of dropping the fact.
- A scheduled agent task that already notified the user does not raise a second notification.
- Group chats: agents are told to talk to members in the chat, not through send_to.
- Model ids typed into a provider's list by hand are known models even when the catalog has no entry for them.
- A model that ends its turn with an empty answer is asked once more instead of leaving a blank reply.

## 0.2.0 — 2026-10-19

- VRoid / VRM characters: upload a `.vrm` per agent, preview it in the agent editor, Mixamo `.fbx` motions retargeted to the VRM rig, expressions and a lip-sync test (three.js + @pixiv/three-vrm, served locally from `node_modules`).
- Version number shown in Settings and returned by `/health`.

## 0.1.0

- Core, web client, workflow engine, memory, scheduler, PC agent, media in/out, wardrobe, sprites, backgrounds, gallery, machine control, browser control, MCP.
