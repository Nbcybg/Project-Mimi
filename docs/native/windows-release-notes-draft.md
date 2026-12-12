# Mimi for Windows `<version>` — release notes (draft)

> ร่างสำหรับ GitHub release · เติม `<version>` ตอน tag · ข้อจำกัดด้านล่างเป็นจริง ณ 2026-12-12
> (ที่มา: `docs/native/windows-release-checklist.md`, HANDOFF รอบ 42, `apps/windows/README.md`)

Mimi for Windows is now the **native WinUI 3 app** (Windows App SDK + C#/.NET 10; WebView2 only for
the workspace browser, the terminal and the 3D character). The Electron shell is no longer used on
Windows.

## Install / upgrade

- Download `Mimi-<version>-win-x64.zip` or `Mimi-<version>-win-x64-setup.exe`.
- The installer is per user (no admin) and uses `%LOCALAPPDATA%\Programs\Mimi` — the same folder,
  registry entry and uninstaller name as the Electron app, so it installs over it.
- **You will need to sign in once after upgrading from the Electron app**: its session token is
  encrypted with Chromium's key and cannot be read. Settings in `%APPDATA%\Mimi` are kept.
- The updater uses the same zip layout (`Mimi/Mimi.exe`) and `SHA256SUMS.txt` as before.

## Highlights

- **Chat**: streaming, tool rows, approvals, attachments and voice messages, search across chats,
  pins, reactions, reply / forward / rewind, group chats, task cards and sessions.
- **Agents and Hub**: agents, skills, hooks, MCP, connectors, triggers, accounts, secrets, knowledge,
  wardrobe, backgrounds and packs; the workflow editor; the AI Overseer; settings.
- **Workspace**: files, Firefox browser, terminal, changes, and code sessions.
- **Desktop**: tray menu, Windows toast notifications, auto-start, auto-lock, and the in-app guide
  (14 topics) with themed tooltips.
- **Self-contained**: .NET, the Windows App SDK, the PC agent and the core for "server on this
  computer" are included.

## Known limitations

- **Push while the app is closed is not available yet (WNS).** Toast notifications work while the
  app runs in the tray; the Windows 11 widget is not available either (both need a package identity
  and a signing certificate).
- **The build is unsigned** until a code-signing certificate is configured: SmartScreen warns on
  the first run ("More info" → "Run anyway").
- **Windows 10 and arm64 have not been verified** on real hardware; Windows 11 x64 is what has been
  tested.
- Thai text in search snippets may start mid-syllable (the snippet is cut at the core).
- The first launch after the Electron app asks you to sign in again.

## Requirements

- Windows 10 1809+ or Windows 11 · x64 (an arm64 build exists but has not been run on arm64 hardware)
