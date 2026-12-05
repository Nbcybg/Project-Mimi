# Mimi — Lend Browser (MV3)

An extension that lets the Mimi PC agent work in the browser you are **already signed into**.
It is not the agent's own browser and not a Workspace panel: every call is a fresh "allow once",
lending stops when you press Stop or close the browser, and password/OTP/card fields are refused.

## Layout

- `manifest.chrome.json`, `manifest.edge.json`, `manifest.firefox.json` — one shared codebase;
  Chrome and Edge use the same key (and therefore the same extension id), Firefox has
  `browser-lending@mimi.app`.
- `background.js` — connects to native host `app.mimi.browser`, owns the in-memory lend switch,
  routes commands to the active tab, and answers the popup.
- `content.js` — the snapshot: refs like `e12`, labels and values, never a secret value.
  Sensitive fields are marked `data-mimi-secret` so click/type can refuse them.
- `popup.html` / `popup.js` — shows "Mimi is lending this browser" and a Stop button.

## Install (unpacked, for now)

1. The Mimi desktop app registers the native host automatically the first time it connects the PC
   agent (a marker file at `~/.mimi/browser-lending/app.mimi.browser.cmd` prevents repeats). To do it
   by hand instead: `node packages/pc-agent/src/browser-lending/install.ts` (writes per-browser host
   manifests under `~/.mimi/browser-lending/` and HKCU registry keys; `--uninstall` removes them).
   In an installed app use the copy of this script beside it.
2. In Chrome/Edge: `chrome://extensions` → Developer mode → Load unpacked → choose the
   `extension/` folder with the matching manifest. In Firefox: `about:debugging` →
   Load Temporary Add-on → choose `manifest.firefox.json`.
3. Open the extension popup and press **Lend**. If the PC agent is not connected, the button
   stays disabled and the popup says why.

The extension id is pinned by the `key` field, so it stays the same on every machine when
loaded unpacked. Store publication is a separate step (each store has its own review).

## Security rules

- `browser_borrow_*` tools are always-ask, read third-party content, and may not share an agent
  with a shell tool (`docs/browser-lending.md`, `registry.ts`).
- No password, OTP, verification code or payment field is ever typed by the agent; the user
  completes those in the browser window. Content asking for them returns a handoff note.
- The native host is a localhost relay with a per-run token in a user-only state file; only
  the three registered extensions may start it.
- Lending is memory-only. Reloading the extension, restarting the browser or restarting the PC
  agent all require a new press of Lend.
- `browser_borrow_press` sends a synthetic key: for Enter in a field the extension calls
  `form.requestSubmit()` if the page did not handle the key itself. Sites using custom key
  handling may still need the user to press the key in the window.
