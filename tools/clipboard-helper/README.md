# Clipboard helper

`ClipboardBridge.java` is compiled into a small dex that the clipboard module
pushes to the phone and runs with `app_process` as the adb shell user. Running
under the shell package lets LinkedIT write the phone clipboard through adb
without installing an APK or replacing Gboard.

- `set <file>` — read a UTF-8 text file and set it as the phone clipboard.
- `get` — print `OK <base64>` with the clipboard text, or `DENIED` when
  Android blocks background clipboard reads (Android 10+, including the
  Redmi on Android 17). Phone -> PC reading will use the LinkedIT phone app
  while it is in the foreground.

The built dex lives at `../../modules/clipboard/clipboard-bridge.dex` and is
embedded into `LinkedIT.Modules.Clipboard.exe`. Rebuild it after editing the
Java source:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/clipboard-helper/build.ps1
```

Needs an Android SDK with a platform jar and `cmdline-tools` (for `d8.bat`),
plus a JDK on `PATH`.
