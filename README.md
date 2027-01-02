<p align="center">
  <img src="assets/brand/linkedit-logo.png" alt="LinkedIT logo" width="160">
</p>

# LinkedIT

One app for your laptop and one for your phone. Install once, and get the
interconnectivity that normally costs six tools and six setup flows: screen
mirroring, file transfer, clipboard, notifications, phone-as-webcam, screen
recording, lock, presence, and device location.

Everything runs over **adb** and plain LAN sockets — no vendor SDK, no DLL
injection, no Xiaomi PC Manager.

| | |
|---|---|
| **Platforms** | Windows (C# / .NET 10) · Android (Kotlin) |
| **Status** | v0.5.0 — trusted pairing, verified on emulator |
| **Protocol** | `protocolVersion` 2 (see [`protocol/README.md`](protocol/README.md)) |

## Repository layout

```
pc/         .NET solution — tray, capability bus, modules
phone/      Gradle project — the APK
protocol/   wire spec + JSON schemas
modules/    module manifests
docs/       architecture and roadmap
.github/    CI workflows
```

## Build

```powershell
dotnet build pc/LinkedIT.sln
```

## License

Not chosen yet. Copyright © 2026 GG-G-M. **All rights reserved** until a
license is added.
