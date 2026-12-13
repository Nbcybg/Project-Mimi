# Mimi for Windows `<version>` — release notes (draft)

> ร่างสำหรับ GitHub release · เติม `<version>` ตอน tag · body จริงบน GitHub สร้างโดย job `release`
> ใน `.github/workflows/release.yml` (ตาราง SHA-256 เติมอัตโนมัติจากไฟล์จริงทุกชิ้น + provenance attestation)
> ข้อจำกัดด้านล่างเป็นจริง ณ 2026-12-13: **prototype แบบ unsigned, ไม่รวม sparse MSIX/WNS ในรอบนี้**

## Mimi (prototype release)

Open-source prototype build. The Windows app is now the native WinUI 3 app; the Electron shell
is no longer used on Windows. This build is **unsigned** (see below).

### Install — Windows

- Easiest: download `Mimi-<version>-win-x64-setup.exe` and run it. Per-user install (no admin), to
  `%LOCALAPPDATA%\Programs\Mimi` — the same folder as before, so it installs over an existing install.
- Or download `Mimi-<version>-win-x64.zip`, extract it to a permanent folder (for example
  `%LOCALAPPDATA%\Programs\Mimi`), and run `Mimi.exe`.
- Upgrading from the Electron app: you will need to sign in once more on first launch (the old
  session token cannot be read). Settings in `%APPDATA%\Mimi` are kept.

### "Windows protected your PC" — SmartScreen (unsigned build)

This prototype is not code-signed, so SmartScreen shows a blue warning on first run:

1. Click **More info**.
2. Click **Run anyway**.

Then the installer/app starts as normal. If you want to be sure the file is the one published here,
verify its SHA-256 against the table below (or its build provenance) before running it.

### Install — macOS

Download the zip for your chip, unpack it, move `Mimi.app` to Applications, and open it. If
Gatekeeper blocks it, right-click the app and choose **Open**.

### SHA-256 checksums

Every installer file in this release (the same list is in the `SHA256SUMS.txt` asset, which the
in-app updater uses):

| File | SHA-256 |
| --- | --- |
| `<เติมอัตโนมัติทุกไฟล์>` | `<จาก SHA256SUMS.txt>` |

Verify a download in PowerShell: `Get-FileHash .\<file> -Algorithm SHA256` and compare with the table.

### Build provenance

Every asset in this release (including `SHA256SUMS.txt`) carries a GitHub Actions build-provenance
attestation from the workflow run that built it. Verify any file with the GitHub CLI:

`gh attestation verify <file> --repo Nbcybg/Project-Mimi`

### Known limitations of this prototype

- **Unsigned**: SmartScreen warns on first run (steps above). The in-app updater accepts unsigned
  updates for this prototype as long as the zip matches `SHA256SUMS.txt`.
- **No Windows push while the app is closed, no Windows widget** in this release: the sparse MSIX
  package needs a trusted signing certificate and is deliberately not shipped here.
- **Windows 10 and arm64 have not been verified** on real hardware; Windows 11 x64 is the tested target.
- Thai text in search snippets may start mid-syllable.
- First launch after the Electron app asks you to sign in again (see Install above).

### Requirements

- Windows 10 1809+ or Windows 11 · x64 (an arm64 build exists but has not been run on arm64 hardware)
- macOS: the zip for your chip (arm64 or x64)
