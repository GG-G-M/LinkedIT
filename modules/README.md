# Modules

Every module is a folder with a `manifest.json` and an entry point. Modules run
as separate processes — never as DLLs loaded into the host.

```
modules/<id>/
├── manifest.json
└── src/
```

## Manifest

Validated against [`protocol/schema/module-manifest.schema.json`](../protocol/schema/module-manifest.schema.json).

```json
{
  "id": "files",
  "name": "Files",
  "apiVersion": 1,
  "requires": ["storage"],
  "provides": ["rpc.command:files.send"],
  "entry": "files.exe"
}
```

## Rules

- `id` is lowercase and unique.
- `apiVersion` must match the host's capability-bus API version.
- `requires` names capabilities the host must provide.
- `provides` names capabilities the module adds to the bus.
- A downloaded module must carry a `sha256`. A bundled one may omit it.
- Uninstall is deleting the folder.

## Host ↔ module protocol

The host launches the manifest's `entry` with the working directory set to the
module folder and talks to it over stdin/stdout, one JSON object per line:

```json
{"id":"8f3c…","method":"files.push","params":{"serial":"…","localPath":"C:\\…","remotePath":"/sdcard/Download/"}}
{"id":"8f3c…","result":{"ok":true}}
{"id":"8f3c…","error":"local file not found: C:\\…"}
```

- Requests are matched to responses by `id`. Lines without an `id` are events
  and are ignored by the current host.
- An `error` response rejects that request only; the module keeps running.
- If the module process exits, every pending request fails and the next request
  starts a fresh process.
- The host closes stdin to stop a module cleanly.

The **files** module ships with the app under `modules/files/`. Its methods:

| Method | Params | Result |
|---|---|---|
| `ping` | — | `{ module, apiVersion, protocolVersion }` |
| `files.push` | `serial`, `localPath`, `remotePath` | `{ ok, remotePath }` |
| `files.pull` | `serial`, `remotePath`, `localPath` | `{ ok, localPath }` |
| `files.list` | `serial`, `path` | `{ path, entries: [{ name, isDirectory }] }` |

The **clipboard** module ships under `modules/clipboard/` with
`clipboard-bridge.dex` embedded in the module executable (source in
`tools/clipboard-helper/ClipboardBridge.java`, rebuilt with its `build.ps1`).
Its methods:

| Method | Params | Result |
|---|---|---|
| `ping` | — | `{ module, apiVersion, protocolVersion }` |
| `clipboard.set` | `serial`, `text` | `{ ok }` — writes UTF-8 text to the phone clipboard as the adb shell user; Gboard stays the keyboard |
| `clipboard.get` | `serial` | `{ ok, text }`, or an error when Android blocks background reads (Android 10+; Android 17 answers `DENIED` unless the phone app is in the foreground) |
