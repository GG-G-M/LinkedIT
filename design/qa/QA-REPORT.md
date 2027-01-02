# LinkedIT — v0.5.0 QA Report (2027-01-02)

Scope: **Trusted pairing** shipped as v0.5.0 across the Windows WPF app, the
Android app and the protocol v2 wire layer: a settings window, one-time QR /
link pairing with a 6-digit code derived from both keys, per-device
permissions and unpair, and authenticated encrypted sessions over same-Wi-Fi
TCP — with no account and no LinkedIT server.

## Build and test gates

| Gate | Result |
|---|---|
| PC Debug build (`dotnet build pc\LinkedIT.sln -c Debug`) | **0 warnings, 0 errors** |
| PC tests (`dotnet test pc\LinkedIT.sln -c Debug --no-build`) | **57 passed, 0 failed** (previous 44 + 13 in `TrustTests.cs`: crypto transcripts/codes, ECDH/AEAD, pairing server accept/reject/expiry/signatures, session handshake, trust store) |
| Android debug build (`gradlew assembleDebug -PversionName=0.5.0 -PversionCode=500`) | **BUILD SUCCESSFUL**; emulator reports `versionName=0.5.0`, `versionCode=500` |
| Protocol JSON schemas | `pairing.schema.json`, `session.schema.json`, `handshake.schema.json`, `module-manifest.schema.json` parse as valid JSON |
| Contrast tokens (`design\system\check_contrast.py`) | unchanged system, `RESULT: ALL TOKEN PAIRS PASS` |
| PC version stamping | `pc/Directory.Build.props` sets `Version` 0.5.0; release workflow passes the tag version so the masthead reads `Issue 0.5.0` |

## Screenshots (this folder)

| File | What it shows |
|---|---|
| `desktop-pairing-offer.png` | Settings window at 1020 DIP width: QR code, copyable `linkedit://pair?v=2…` link, one-time token, 2-minute expiry, `COPY LINK` / `NEW CODE` / `CANCEL` on one row; `LISTENING · PORT 47321` |
| `desktop-pairing-pending.png` | Phone connected with the code: PC shows the matching 6-digit code (`810 775`), phone details, and `APPROVE & TRUST` disabled until the phone confirms |
| `desktop-pairing-confirmed.png` | After the phone confirms the same digits: PC `APPROVE & TRUST` enabled, ready for the user's approval |
| `desktop-pairing-paired.png` | Trusted devices list: `1 PAIRED`, `sdk_gphone64_x86_64 · Android 14`, key fingerprint, paired time, `FILES` / `CLIPBOARD` checkboxes and `UNPAIR`; sessions card says no session yet |
| `desktop-pairing-session.png` | After the phone runs `TEST SESSION`: `Last session · sdk_gphone64_x86_64 · 20:15 · clipboard + files`, footer `… opened an authenticated session` |
| `desktop-pairing-permission.png` | `CLIPBOARD` unchecked on the PC; device line changes to `Files only`, footer `Clipboard turned off … Next session: Files only` |
| `desktop-pairing-unpaired.png` | After `UNPAIR`: `0 PAIRED`, no trusted phones, footer `… was unpaired and can no longer start a session.` |
| `desktop-wire-trust-events.png` | Main dashboard The Wire after pairing: `TRUST` row `Paired with sdk_gphone64_x86_64` and session summary |
| `phone-home-trust.png` | Android home screen (emulator, Android 14): app `v0.5.0 build 500`, new `TRUSTED PAIRING · PROTOCOL v2` card with `PAIRING & TRUST` button |
| `phone-pairing-link.png` | Pairing screen with a pasted `linkedit://pair?v=2&h=10.0.2.2&p=47321&…` link prefilled and `0 PAIRED` |
| `phone-pairing-code.png` | Phone displays the matching 6-digit code (`810 775`) with `CONFIRM CODE` |
| `phone-pairing-paired.png` | Phone paired list: `1 PAIRED`, PC `GILGWE`, host `10.0.2.2:47321`, key fingerprint, `PERMISSIONS · CLIPBOARD + FILES`, `TEST SESSION` / `REMOVE` |
| `phone-pairing-session.png` | Phone after the encrypted ping/pong: `OK · Encrypted session authenticated · clipboard + files` |
| `phone-pairing-files-only.png` | After PC turned off clipboard: phone `PERMISSIONS · FILES`, next session says `Encrypted session authenticated · files` |
| `phone-pairing-denied.png` | After PC `UNPAIR`: phone `TEST SESSION` fails with `This device is not trusted. Pair it from LinkedIT Settings on the PC first.` |
| `phone-pairing-removed.png` | After phone `REMOVE`: `0 PAIRED`, `Removed GILGWE from this phone. The PC still trusts this phone until you unpair it in PC Settings.` (honest per-side trust) |
| `phone-pairing-scanner.png` | `SCAN QR` opens the camera scanner activity (`CaptureActivity`) with prompt `Scan the pairing QR code on the PC`; no crash |

Phone captures are from the debug build installed on the Android 14 emulator; the
published v0.5.0 release is signed and reports `0.5.0` / `500`.

## Verified behaviour (2027-01-02)

### Pairing (PC ↔ Android emulator, same-host TCP via `10.0.2.2:47321`)
- Opened `PAIRING & TRUST` from the main window. Settings shows the PC identity
  key (`GILGWE`, `pc-72ca382fe80398ce`, fingerprint `72CA 382F … 8879 B979`) and
  `LISTENING · PORT 47321`.
- Created a one-time code: QR rendered from the `QRCoder` library; link, token,
  countdown (`Expires in 2:00` → 1 s ticks) and host/port shown. `CANCEL` clears
  the offer and stops the pending token.
- Phone pairing screen opened with a prefilled link (intent extra / deep link)
  and the manual paste path. Pressing `PAIR WITH CODE` opened TCP and sent
  `pair.hello`; both screens computed and displayed the **same** 6-digit code
  (`810 775` in the final run; also `549 245` and `787 059` in earlier runs).
- PC `APPROVE & TRUST` stayed disabled until the phone pressed `CONFIRM CODE`;
  the phone signing `pair-confirm-v2|…` enabled it. PC approval stored the phone
  and sent `pair.accepted`; both sides then showed `1 PAIRED`, each other's
  keys, and permissions `clipboard + files`. `UNPAIR` is visible on the PC,
  `REMOVE` on the phone.
- Re-pairing a previously approved phone with a fresh code (code `590 068`)
  updated the paired entry's timestamp and kept its existing permissions
  (`Files + Clipboard`) without creating a duplicate (`1 PAIRED` on both sides).

### Authenticated session
- Phone `TEST SESSION` performs the v2 handshake (`session.hello` signed with
  the Keystore P-256 key, PC ephemeral ECDH reply `session.accepted`, one-time
  AES-256-GCM key) and exchanges an encrypted `ping` / `pong`.
- PC sessions card recorded `Last session · sdk_gphone64_x86_64 · 20:15 ·
  clipboard + files`; footer confirmed `opened an authenticated session
  (clipboard + files)`. Phone showed `OK · Encrypted session authenticated`.
- Toggling `CLIPBOARD` off on the PC for the trusted device changed the row to
  `Files only`; the next phone session was accepted with only `files` and the
  phone displayed `PERMISSIONS · FILES` / `authenticated · files`.
- PC `UNPAIR` removed the device; the next phone `TEST SESSION` was rejected by
  the PC with `This device is not trusted. Pair it from LinkedIT Settings on
  the PC first.`
- Phone `REMOVE` cleared the phone-side list (`0 PAIRED`) and stated that the PC
  still trusts the phone until it is unpaired there — per-side trust is honest,
  not silently synchronised.

### Protocol v2
- `protocol/README.md` documents the pairing link, 6-digit derivation, pairing
  messages and flows, session messages, handshake, key schedule, encrypted
  frames and the baseline v1 envelope.
- `protocol/schema/pairing.schema.json` and `session.schema.json` were added;
  field names and required sets mirror `PairingServer.cs` and the phone clients.
- Crypto: P-256 ECDSA identity keys (PC private key DPAPI-protected, phone key
  in Android Keystore); ECDSA SHA-256 DER signatures; ephemeral P-256 ECDH +
  AES-256-GCM with a 12-byte random nonce per frame; SHA-256 transcript binding.
- Expiring single-use tokens, one pending request at a time, unknown-device
  denial, and silent close on tampered ciphertext are covered by the unit tests
  and/or exercised on the emulator.

## Real-data and honesty checks

- Pairing/session screens show only real values: actual host/port, actual
  device model/name, generated key fingerprints, actual granted permissions,
  actual last-session time, actual countdown, and the PC's live listener port.
- No account, cloud, QR decode simulation, fake device, fake transfer, or fake
  battery data is shown. The phone's debug build displays `v0.5.0 build 500`
  because it was installed with those Gradle properties.
- The phone scanner screen explicitly says no camera is on the emulator scene
  (`Scan the pairing QR code on the PC`); the manual link path was used for the
  functional pairing checks.

## Known limitations

- **Real QR decode from a camera scene was not verified on the emulator.** The
  scanner activity opens and shows the prompt, but the virtual camera scene has
  no QR code; actual scanning stays a real-device check.
- **Real Redmi phone is not attached** (by user decision, emulator-only until
  all features are built). All phone captures are Android 14 AVD `ctrlfix`.
- **Trust is per side.** Unpairing on the PC revokes access; removing on the
  phone only forgets the PC locally and tells the user to unpair on the PC too.
- **Only `files` and `clipboard` permissions exist in v0.5.0**; guest access,
  Quick Share, Tailscale transport and later features are not built yet.
- **Windows self-update** still not built; PC zip is manual download/replace.
- **No licence file yet** (D-07).

## Release checklist for v0.5.0 (never reuse v0.4.0)

1. Commit logically (protocol/docs, Core trust, PC settings UI, phone pairing,
   QA captures/report) and push `main`.
2. Push a **new** annotated tag `v0.5.0`; confirm the workflow publishes
   `LinkedIT-0.5.0.apk`, `LinkedIT-0.5.0-win-x64.zip` and `SHA256SUMS.txt`
   (non-draft, non-prerelease).
3. Verify asset sizes/checksums from the GitHub API against the downloaded files.
4. On the emulator, run in-app OTA from the published v0.4.0 release to v0.5.0
   and confirm it reopens as `0.5.0` (build 500).
