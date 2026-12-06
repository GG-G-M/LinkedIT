# LinkedIT — Protocol v1

The wire contract between the PC and the phone. Versioned separately from the
app: `protocolVersion` lives here, `appVersion` lives in the app.

## Versioning

Every handshake carries both versions:

```json
{ "appVersion": "0.1.0", "protocolVersion": 1, "role": "pc" }
```

- **Same `protocolVersion`** → connect, regardless of `appVersion`.
- **Different `protocolVersion`** → refuse to connect and say so, in plain
  language. Never hang, never partially work.

## Transports

| Use | Transport |
|---|---|
| Control, file push/pull, input, screenshots | `adb` |
| Streams (video, audio), events | LAN TCP |

`adb` is the bootstrap: it is how the PC finds the phone, pushes the camera or
mirror server, and injects input. The TCP channel carries the things adb cannot.

## Message envelope

Every TCP message is one JSON object:

```json
{
  "id": "c1f4…",
  "type": "stream.video",
  "payload": { }
}
```

| Field | Meaning |
|---|---|
| `id` | Unique per request; the response echoes it |
| `type` | `handshake` · `stream.video` · `stream.audio` · `rpc.command` · `event.*` |
| `payload` | Type-specific body |

## Capabilities

```
screen · camera · mic · speaker · input · storage
clipboard · notifications · sensors · power
```

## Handshake

1. PC connects to the phone's TCP port.
2. Phone sends `handshake` with its `appVersion`, `protocolVersion`, `role: phone`.
3. PC compares `protocolVersion`; on mismatch it closes with a readable reason.
4. PC replies `handshake` with `role: pc`.
5. The capability list is exchanged; the bus wires the modules.

## Schemas

- [`schema/handshake.schema.json`](schema/handshake.schema.json)
- [`schema/module-manifest.schema.json`](schema/module-manifest.schema.json)

## Rules

- **Unknown `type` is ignored, not fatal.** Forward compatibility.
- **One owner per stream.** Two modules cannot silently share a camera.
- **Binary frames are length-prefixed**, never base64 inside JSON.
