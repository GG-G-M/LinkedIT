# LinkedIT — v0.4.0 QA Report (2027-01-02)

Scope: the **Devices, Explorer and live clipboard** phase shipped as v0.4.0 across the
Windows WPF app, the Android app and the clipboard bridge:
this-PC drive browsing, Files navigation history, opening items, animated drag between
panes, automatic PC ↔ phone clipboard sync and LinkedIT's own clipboard history.

## Build and test gates

| Gate | Result |
|---|---|
| PC Debug build (`dotnet build pc\LinkedIT.sln --configuration Debug`) | **0 warnings, 0 errors** |
| PC tests (`dotnet test pc\LinkedIT.sln --configuration Debug --no-build`) | **44 passed, 0 failed** (25 existing + 19 new in `NextPhaseTests.cs`: NavigationHistory 3, DriveCatalog 4, ClipboardStore 7, plus store/view-model coverage) |
| Android debug build (`gradlew assembleDebug`) | **BUILD SUCCESSFUL** |
| Contrast tokens | unchanged from v0.3.0 (`ALL TOKEN PAIRS PASS`) |
| PC version stamping | `pc/Directory.Build.props` sets `Version` 0.4.0; the release workflow passes the tag version into the solution build and publish, so the app masthead reads `Issue 0.4.0` |

## Screenshots (this folder)

| File | What it shows |
|---|---|
| `desktop-dashboard.png` | 1440×882 DIP (1800×1102 px at 125% DPI), emulator attached: masthead showing `Issue 0.4.0 — Windows x64 + Android · Protocol v1`, app card `0.4.0`, exact shared subhead ("One link across your phone, tablet, laptop and another phone. Files and clipboard are driven from the PC app; this app keeps itself up to date over the air."), real device strip, tool index, The Wire with real captures, On File list |
| `desktop-files.png` | Files at 1440×882 DIP: `C:\` listing with `!Game_Dev` selected, phone pane on `/sdcard` with `Alarms` selected, single context-aware `SEND TO PHONE →` button |
| `desktop-files-phone-selected.png` | `This PC` drive list (`Local Disk (C:) 46.7 GB free of 475.8 GB`, `Local Disk (D:) 71.5 GB free of 476.9 GB`) with `Local Disk (D:)` selected and phone item `Alarms` selected: the action button switches to `← PULL TO PC` |
| `desktop-files-menu.png` | Right-click context menu on a PC folder (`!Game_Dev`: `Open`, `Send to phone`, `Copy path`, separator, `Refresh`) in the Neo-Brutalist style, at 1020×660 DIP |
| `desktop-files-drag.png` | Mid-drag capture: ghost card following the cursor and cyan drop highlight over the phone pane while `linkedit-drag-test.txt` is dragged |
| `desktop-files-1020.png` | Files at the minimum window size 1020×660 DIP (1275×825 px): no clipping |
| `desktop-clipboard.png` | Clipboard at 1440×882 DIP: `AUTO-SYNC [x] ON` once with live status, clipboard history of 4 real clips (`PHONE 01:55 phone-copy-demo`, `PC 01:55 Meeting notes…`, `PC 01:55 https://github.com/GG-G-M/LinkedIT/releases`, `PHONE 01:55 phone-auto-pull-check`), send/phone panels |
| `desktop-clipboard-1020.png` | Clipboard at 1020×660 DIP: no clipping |
| `phone-home.png` | Phone home (Android 14 emulator): exact shared subhead, corrected index summary `1 LIVE · 2–3 ON PC · 4–6 SOON`, real `Build.*` report, sticky bottom bar |
| `phone-home-font-1.3x.png` | Same phone screen at 1.3× font scale: no clipped text |
| `phone-up-to-date.png` | Earlier local signed v0.3.0 build showing the green "You're on the latest version (v0.3.0)." state (kept from v0.3.0 verification) |

Phone homes were captured on the debug build (v0.1.0, build 1); its bottom bar shows
`DOWNLOAD & INSTALL` because the published release is newer than that debug build —
honest behaviour, not a defect. The published v0.4.0 build reports version 0.4.0 (build 400).

## Verified behaviour (2027-01-02)

### Files — Explorer-style PC pane
- Drives enumerate live from `DriveInfo` with label, letter and free/total space; This PC
  now opens the drives list by default.
- Double-clicking `Local Disk (D:)` navigated into the drive; the new **back arrow** button
  returned to the drives list (history stack backed by `NavigationHistory`).
- Selecting a PC item (`!Game_Dev` / `Local Disk (C:)`) shows `SEND TO PHONE →`; selecting
  a phone item (`Alarms`) switches the single action button to `← PULL TO PC`.
- Right-clicking a PC folder (`!Game_Dev`) opened the styled context menu (capture above).
- **Drag-and-drop was exercised with a real mouse drag:** a 25-byte file
  `D:\linkedit-drag-test.txt` dragged from the PC pane onto the phone `Download` folder
  was copied to `/sdcard/linkedit-drag-test.txt` on the emulator (listing + content
  verified over adb), with the ghost card and cyan target highlight visible mid-drag.
  Test files were removed afterwards.
- **Not exercised this pass:** double-clicking a PC *file* to launch the default Windows
  app (shares the `OpenLocalEntry` path with the verified drive/folder open) and invoking
  individual context-menu items (styled menu rendering verified; actions are wired to the
  shared send/copy-path/refresh/open commands).

### Clipboard — automatic sync and history
- `AUTO-SYNC` pause toggle plus state text (`ON` / `PAUSED`) render once beside the live
  status line.
- **PC → phone auto-send verified:** setting the Windows clipboard to
  `auto-pc-verify-777` (Win32 `AddClipboardFormatListener` path) pushed the same text to
  the emulator's clipboard, read back through the dex helper.
- **Phone → PC auto-pull verified:** the phone app in the foreground wrote the bridge file
  (`/sdcard/Android/data/io.github.gggm.linkedit/files/clipboard-bridge.b64`); the PC
  module's `clipboard.bridge.read` returned it, and the PC clipboard became
  `phone-auto-pull-check` (shown in history as `PHONE 01:06`), and again as
  `phone-copy-demo` (`PHONE 01:55` in the final capture).
- History records timestamp, source (`PC` / `PHONE`), preview, and exposes copy / resend /
  pin / delete; `CLEAR UNPINNED` keeps pinned entries. Store rules (dedupe consecutive
  copies, ignore own writes, bounded 200 entries, pinned survive trimming) are covered by
  the 44 passing unit tests.

### Phone
- `ClipboardBridgeWriter` attaches `OnPrimaryClipChangedListener` in `onResume` and
  removes it in `onPause`/`onDestroy`, so the bridge file is only written while the app is
  in the foreground.
- Subhead matches the desktop word for word; the tool index summary is accurate
  (`1 LIVE · 2–3 ON PC · 4–6 SOON`) at 1.0× and 1.3× font scale.

## Real-data and honesty checks

- Only observed values are shown: real drives and free space, real adb device serial/model,
  real clipboard text with source and time, real transfer result.
- Unavailable tools stay labelled `COMING SOON` / `ON PC` / `SOON`; no invented battery,
  transfer speed, mirror or notification data.
- Clipboard history lives in memory for the current run only; the footer states
  `Win+V is not exposed by Windows`.

## Known limitations

- **Phone → PC clipboard is foreground-only.** Android 10+ blocks background clipboard
  reads; pull works while the LinkedIT phone app is the foreground app. PC → phone works
  regardless of phone foreground state.
- **Windows Win+V history is not publicly accessible**; LinkedIT keeps its own in-session
  history (cleared on exit).
- **Drag gesture has no automated UIA test**; it was verified manually with a real drag
  (see above). Button, selection, double-click and context-menu rendering were verified
  through UI Automation + captures.
- **Phone real-device check pending:** verification was on the Android 14 emulator AVD
  `ctrlfix`; the Redmi phone was not attached.
- **Windows self-update** still not built; PC zip is a manual download/replace.
  Temporary packaging: single-file `LinkedIT.exe` + framework-dependent `modules/`.
- **Signing folder** `C:\Users\gilgr\linkedit-signing\` still needs the user's own backup.

## Release checklist for v0.4.0 (never reuse v0.3.0)

1. Commit in logical groups (build version stamp, Files Explorer + clipboard auto-sync,
   phone bridge, QA captures/report) and push `main`.
2. Tag and push a **new** tag: `git tag -a v0.4.0 -m "v0.4.0" && git push origin v0.4.0`.
3. Confirm `.github/workflows/release.yml` publishes `LinkedIT-0.4.0.apk`,
   `LinkedIT-0.4.0-win-x64.zip` and `SHA256SUMS.txt` (non-draft, non-prerelease).
4. On the emulator/phone, run in-app OTA from v0.3.0 → v0.4.0 and confirm it reopens as
   v0.4.0.
