# LinkedIT — Neo-Brutalist Rollout QA Report (2026-12-31)

Scope: Phases 0–6 of the Direction 5 (Neo-Brutalist Editorial) rollout across the
Windows WPF app and the Android app, baseline captures, and release readiness for v0.3.0.

## Build and test gates

| Gate | Result |
|---|---|
| WCAG contrast audit (`python design/system/check_contrast.py`) | **ALL TOKEN PAIRS PASS** (14 required, 2 forbidden kept < 3:1) |
| PC Debug build (`dotnet build pc\LinkedIT.sln --configuration Debug`) | **0 warnings, 0 errors** |
| PC tests (`dotnet test pc\LinkedIT.sln --configuration Debug`) | **25 passed, 0 failed** |
| Android debug build (`gradlew assembleDebug`) | **BUILD SUCCESSFUL** |
| Android signed release build (`gradlew assembleRelease -PversionName=0.3.0 -PversionCode=300`) | **BUILD SUCCESSFUL** — 3.5 MB APK signed with cert `7c36c000…ea1116`, installed on the Android 14 emulator, shows v0.3.0 (build 300) and the green "You're on the latest version (v0.3.0)." state |

## Baseline screenshots (this folder)

| File | What it shows |
|---|---|
| `desktop-dashboard.png` | Desktop 1440×900 (1800×1102 physical at 125% DPI) with the Android 14 emulator attached: masthead, B2 logo, issue meta, live stamp, numbered top nav, real device spec strip, tool index, The Wire activity, On File list |
| `desktop-files.png` | Files view: ink panel headers for This PC / Phone, path inputs, quick links, styled device combo box, SEND / PULL actions, cyan status strip |
| `desktop-clipboard.png` | Clipboard view: ink panel headers for PC → Phone / Phone → PC, styled inputs and buttons, cyan/red status boxes |
| `phone-home.png` | Phone 390dp layout (1080×2340 at 2.75×) on Android 14 (API 34): masthead, device report, 2×2 real spec grid, 6-tile tool index, sticky bottom bar |
| `phone-home-font-1.3x.png` | Same screen at system font scale 1.3× — no clipped text, buttons and tiles still fit |
| `phone-up-to-date.png` | Signed local v0.3.0 release build on the emulator: software update card in its green success state ("You're on the latest version (v0.3.0).") |

## Desktop checks

- Matches Direction 5: paper `#F1ECDF`, card `#FBF8F1`, ink `#0B1F3A`, cyan `#38BDF8`,
  2.5px ink borders, radius 0, hard offset shadows, Inter 900 uppercase headings,
  IBM Plex Mono labels. Fonts are bundled OFL files in `pc/src/LinkedIT.App/Assets/Fonts`.
- Masthead: B2 "LIT Squircle Badge" vector from `assets/brand/linkedit-logo.svg`,
  `LINKED` ink + `IT` cyan (logo exemption), issue line, date line, rotated cyan live stamp.
- Navigation: `01 Dashboard · 02 Files · 03 Clipboard` as a horizontal numbered top nav;
  the selected tab is cyan with ink border; the earlier 236px sidebar is gone.
- Dashboard data is real: connected device model/serial/state from adb, device count,
  live/failed module counts from the module host, app version, and The Wire activity
  written by real events (start, device attach/detach/error, files send/pull, clipboard send/read/copy).
- Tool index: 01 Files and 02 Clipboard open the real views; 03 Mirror and 04 Camera are
  non-interactive paperAlt tiles labelled "COMING SOON".
- Files / Clipboard keep their existing view-model bindings, drag-and-drop handlers and
  named lists (`PcList`, `PhoneList`); only the presentation layer changed. The emulator
  `/sdcard` listing rendered inside the new Phone pane during capture.
- Keyboard focus uses `BrutalFocusVisual` (3px cyan ring + ink outer outline); disabled
  states drop the shadow and use 55% opacity.
- Minimum size 1020×660 verified in an earlier Phase 2 resize capture with no clipping.

## Phone checks

- Theme `Theme.LinkedIT` (`Theme.AppCompat.Light.NoActionBar`): paper window, paper status
  and navigation bars with dark icons, bundled Inter / IBM Plex Mono via `res/font`.
- Layout is XML (`res/layout/activity_main.xml`) with shape/layer-list/selector drawables;
  UI is still AppCompat Views (no Compose migration).
- Real data only: device model/manufacturer, Android release and API level, ABI, app
  version and build number all come from `Build.*` and `BuildConfig`; nothing is faked.
- Tool index states are honest: `01 UPDATE · LIVE`, `02 FILES · ON PC`, `03 CLIPBOARD ·
  ON PC`, and `04 MIRROR`, `05 CAMERA`, `06 ALERTS` marked `SOON` / "Not built yet".
- Update card shows the installed build, a status box (cyan info / green success / red
  error with matching text colour), the latest release's real notes and APK size, and a
  bordered progress bar during download/verification.
- Sticky bottom bar: with no update the primary button is `CHECK FOR UPDATES`; when an
  update exists it becomes `DOWNLOAD & INSTALL` (or `INSTALL UPDATE` once downloaded);
  during work it is disabled as `WORKING…`; the square ghost refresh button is 52×52dp
  with content description "Check for updates again".
- Touch targets: primary button 52dp tall, refresh 52dp square, live tile ≥ 96dp tall —
  all above the 48dp minimum.
- On the Android 14 emulator with the debug build (versionCode 1), the update check
  resolved GitHub release v0.2.2 (versionCode 202) and the card displayed
  "Update available: v0.2.2" and "Download size: 2.4 MB" without errors.
- Font scale 1.3× verified: headline, cyan block, spec strip, tiles and bottom bar all
  remain legible with wrapping or ellipsis; no text is cut off.

## Real-data and honesty checks

- The Wire (desktop) and the update status (phone) contain only events and values the app
  actually observed. Missing capabilities are labelled `COMING SOON`, `ON PC` or `SOON`,
  never as working tools.
- No invented battery, transfer-speed, mirroring or notification data appears in either app.

## Known limitations (unchanged or deliberate)

- **Phone → PC clipboard read** on Android 17 still requires the phone app in the
  foreground; the desktop panel continues to show the honest refusal message.
- **Windows self-update** is not built yet; the PC zip is a manual download/replace.
  The zip currently ships single-file `LinkedIT.exe` plus framework-dependent `modules/`.
- **OTA install across versions** cannot be proven with a debug build or a locally built
  release that is not yet the published latest. The success state and signature were verified
  with the locally signed v0.3.0 APK; the real v0.2.2 → v0.3.0 OTA must be verified after the
  v0.3.0 tag publishes the signed release.
- **Vault docs** for LinkedIT were synced on 2026-12-31 (Runtime, Tasks, Decision Log
  D-19 and D-20).

## Release checklist for v0.3.0

1. Commit the design system, PC rollout and Android rollout (see the three suggested
   commit messages delivered with this report).
2. Tag and push: `git tag -a v0.3.0 -m "v0.3.0" && git push origin v0.3.0` (never reuse a tag).
3. Let `.github/workflows/release.yml` publish the signed APK, Windows zip and
   `SHA256SUMS.txt`.
4. On the emulator/phone with signed v0.2.2 installed, launch LinkedIT → wait for
   "Update available: v0.3.0" → `DOWNLOAD & INSTALL` → verify it reopens as v0.3.0.
