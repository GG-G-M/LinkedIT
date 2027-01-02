# LinkedIT — Architecture

The shape of the product, in the repo rather than in a chat log.

## The one strategic decision

**LinkedIT owns the console. It uses an engine only where writing one is absurd.**

| Layer | Owner | Examples |
|---|---|---|
| Console — tray, module host, device list, settings | us (C#) | LinkedIT itself |
| Features that need no engine | us (C# / Kotlin) | files, clipboard, record, webcam, locate |
| Video / streaming engines | vendored or driven, never merged | scrcpy's Android capture server (Apache-2.0) |

## Capability bus

Modules never talk to a device directly. They ask the core for **capabilities**,
and the core wires them to whichever device can serve them.

```
Capabilities
  screen        video out
  camera        video out
  mic           audio out
  speaker       audio in
  input         pointer + keyboard events
  storage       files
  clipboard     text
  notifications events
  sensors       battery, proximity, light, orientation
  power         lock, sleep
```

A module declares what it `requires` and what it `provides` in `manifest.json`.
Modules run as **separate processes**, never loaded as DLLs: crash isolation,
language freedom, and uninstall = delete a folder.

## Versions

```json
{ "appVersion": "0.5.0", "protocolVersion": 2 }
```

The protocol is versioned separately from the app. A mismatch fails loudly with
a readable message instead of hanging.

## Trust layer (protocol v2)

There is no account and no LinkedIT server. Each PC and phone owns a P-256
identity key (DPAPI-protected on Windows, Android Keystore on the phone). A
one-time QR link (two-minute token) plus a 6-digit code derived from both
public keys pairs a phone; the PC stores the phone with per-device `files` and
`clipboard` permissions, and the phone stores the PC's key, host and port.
Sessions verify the phone's signature against the stored key, do a one-time
P-256 ECDH exchange and carry AES-256-GCM frames. The full wire contract is in
[`protocol/README.md`](../protocol/README.md).

## Modules in Phase 1

| Module | Capabilities |
|---|---|
| files | `storage` |
| clipboard | `clipboard` |
| notifications | `notifications` |
| camera | `camera` |
| record | `screen`, `storage` |
| mirror | `screen`, `input` |

## Platform limits

Not planned, because they cannot be built without platform privileges:
call-audio handoff · app continuity · system-wide virtual camera on Android ·
programmatic hotspot · Windows virtual audio device · unlocking Windows from a
custom app.

The phone camera as a PC webcam **is** possible, through the user-mode
`MFCreateVirtualCamera` API (Windows build 22000+).
