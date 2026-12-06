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
