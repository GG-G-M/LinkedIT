# LinkedIT — Protocol v2

The wire contract between the PC and the phone. Versioned separately from the
app: `protocolVersion` lives here, `appVersion` lives in the app.

Protocol v2 adds the trust layer: **one-time QR pairing with a 6-digit
confirmation derived from both keys**, local paired-device lists with
per-device permissions, and **authenticated, encrypted sessions** over the
same Wi-Fi.

## Versioning

Every message that negotiates a connection carries both versions:

```json
{ "appVersion": "0.5.0", "protocolVersion": 2 }
```

- **Same `protocolVersion`** → connect, regardless of `appVersion`.
- **Different `protocolVersion`** → refuse to connect and say so, in plain
  language. Never hang, never partially work.

`protocolVersion` 2 is spoken by the pairing and session listener on TCP port
**47321** (the PC falls back to any free port if that one is taken; the port is
always carried in the pairing link).

## Transports

| Use | Transport |
|---|---|
| Device discovery, file push/pull, shell bootstrap | `adb` |
| Trusted pairing and authenticated sessions | LAN TCP (port 47321 by default) |
| Streams (video, audio), events | LAN TCP |

`adb` is the bootstrap: it is how the PC finds the phone, pushes the camera or
mirror server, and injects input. The TCP channel carries the things adb cannot,
and the v2 trust listener is the gate for paired-device traffic.

## Trust model (v2)

- **No account, no LinkedIT server.** Each side keeps its own trust list
  locally (`%APPDATA%\LinkedIT\devices.json` on the PC; app-private
  SharedPreferences on the phone).
- **Identity keys.** Each device owns a long-lived P-256 ECDSA key pair. The
  PC protects its private key with Windows DPAPI; the phone keeps its private
  key in Android Keystore. The public key travels as an X.509 SPKI in standard
  Base64.
- **Fingerprint.** Lowercase hex SHA-256 of the SPKI bytes.
- **Device id.** `pc-<first 16 hex of fingerprint>` or
  `phone-<first 16 hex of fingerprint>`.
- **Signatures.** `SHA256withECDSA` in DER form (`Rfc3279DerSequence`),
  Base64-encoded on the wire.
- **Permissions.** `files` and `clipboard`; granted by the PC per device and
  carried (sorted, comma-separated) in the session transcript. A permission
  change or unpair takes effect on the next session.
- **App-level only.** Pairing proves possession of both identity keys and
  user presence (the matching 6-digit code on both screens). It does not rely
  on a carrier or the local network being trusted.

### Pairing link

The PC shows a QR code (and a copyable link) for a **single-use token** that
expires after **2 minutes**:

```
linkedit://pair?v=2&h=<host>&p=<port>&t=<32 hex token>&k=<base64url SPKI>&n=<PC name>
```

- `h` is the address the phone should dial (e.g. `192.168.1.4` on the same
  Wi-Fi, `10.0.2.2` from the Android emulator).
- `k` is the PC's public identity key, Base64url without padding. The phone
  verifies the PC's later signatures against this key.
- A failed pairing attempt does not consume the token; a completed or rejected
  pairing clears it. Only one pending pairing request is accepted at a time.

### 6-digit confirmation code

Both screens show the same six digits, derived from the token and both public
keys:

```
pc    = fingerprint(pcSpki)
phone = fingerprint(phoneSpki)
(first, second) = sorted(pc, phone)
value = first 4 bytes, big-endian, of SHA-256("linkedit-pair-v2|<token>|<first>|<second>")
code  = value mod 1,000,000, zero-padded to 6 digits
```

The wire `code` field is the six raw digits (`"042731"`); the displays show
`"042 731"`.

## Pairing messages

One JSON object per line, UTF-8, newline-terminated. Every message has a
`type` string.

| `type` | Direction | Fields |
|---|---|---|
| `pair.hello` | phone → PC | `protocolVersion`, `appVersion`, `token`, `deviceId`, `name`, `model`, `platform`, `publicKey` |
| `pair.waiting` | PC → phone | `protocolVersion`, `pcName`, `pcDeviceId`, `pcPublicKey`, `code`, `expiresAt` |
| `pair.confirm` | phone → PC | `token`, `code`, `signature` |
| `pair.accepted` | PC → phone | `protocolVersion`, `pcName`, `pcDeviceId`, `pcPublicKey`, `code`, `grantedPermissions`, `signature` |
| `pair.rejected` | PC → phone | `reason` |
| `pair.cancel` | phone → PC | — |

### Flow

1. The phone reads the link (QR or pasted), validates `v=2`, the host/port,
   the 32-hex token and the PC's P-256 key, then opens TCP and sends
   `pair.hello`.
2. The PC checks the protocol version, token validity and expiry, that the
   phone's key is a valid P-256 SPKI, and that `deviceId` is
   `phone-<first 16 hex of the phone key's fingerprint>`. It replies `pair.waiting` with the PC
   identity, the confirmation `code`, and the expiry; the PC's settings window
   shows the same code.
3. The phone recomputes the code locally and refuses to show a code the PC
   sent if it does not match its own computation or if `pcPublicKey` differs
   from the key in the QR.
4. After the user confirms the digits match on the phone, the phone sends
   `pair.confirm` with a signature over
   `pair-confirm-v2|<token>|<code>|<pcFingerprint>|<phoneFingerprint>`.
5. The PC verifies the code and signature, marks the phone confirmed, and
   enables **APPROVE & TRUST** for its own user. The phone's confirmation
   alone never trusts a device.
6. On PC approval the PC stores (or updates) the phone in its trust store and
   sends `pair.accepted`, signed over
   `pair-accept-v2|<token>|<code>|<pcFingerprint>|<phoneFingerprint>`, with the
   granted permission list. The phone verifies the signature against the key
   from the QR and stores the PC (name, key, host, port, permissions).
7. `pair.rejected` carries a plain-language `reason`. `pair.cancel` from the
   phone aborts the pending request.

Re-pairing a known phone keeps the permissions already granted to it. The
token is single-use and expires after two minutes; the PC listener keeps
running for later sessions after pairing ends.

## Session messages

Authenticated sessions do not carry a pairing token. The phone proves it holds
a trusted identity key, the PC proves it is the same PC the phone paired with,
and both sides derive a one-time AES-256-GCM key.

| `type` | Direction | Fields |
|---|---|---|
| `session.hello` | phone → PC | `protocolVersion`, `appVersion`, `deviceId`, `nonce`, `ephPublicKey`, `signature` |
| `session.accepted` | PC → phone | `protocolVersion`, `deviceId`, `pcName`, `pcNonce`, `ephPublicKey`, `grantedPermissions`, `signature` |
| `session.denied` | PC → phone | `reason` |
| `session.enc` | both | `iv`, `data` (Base64) |
| `session.goodbye` | either | — (phone ends a clean session) |

### Handshake

1. The phone generates a 16-byte `nonce` and a one-time P-256 ECDH key pair,
   then sends `session.hello` with `signature` over
   `session-hello-v2|<deviceId>|<nonce>|<ephPublicKey>|<protocolVersion>|<appVersion>`.
2. The PC looks up `deviceId` in its trust store. An unknown device gets
   `session.denied` (`This device is not trusted…`). It checks the protocol
   version, verifies the signature against the stored phone key, validates
   `ephPublicKey`, creates its own one-time P-256 ECDH key and 16-byte
   `pcNonce`, and sends `session.accepted` with `signature` over
   `session-accept-v2|<deviceId>|<phoneNonce>|<pcNonce>|<phoneEph>|<pcEph>|<protocolVersion>|<granted>`
   where `<granted>` is the device's current permissions, lowercased and
   sorted, joined by commas.
3. The phone verifies the PC signature against the saved PC key and computes
   the same transcript.

### Key derivation and encrypted frames

```
sharedSecret    = SHA-256(raw P-256 ECDH agreement value)
sessionTranscript = "session-v2|<deviceId>|<phoneNonce>|<pcNonce>|<phoneEph>|<pcEph>|<protocolVersion>|<granted>"
sessionKey      = HMAC-SHA256(key = sharedSecret, data = SHA-256(sessionTranscript))
AAD             = SHA-256(sessionTranscript)
```

- `session.enc` carries `iv` (Base64 of a fresh 12-byte nonce) and `data`
  (Base64 of `ciphertext || 16-byte GCM tag`) for AES-256-GCM with the
  transcript hash as associated data.
- Inside the ciphertext is a JSON object. `{"type":"ping","seq":n}` is
  answered with an encrypted `{"type":"pong","seq":n}`. The PC raises its
  authenticated-session event on the first valid encrypted ping.
- An inner `{"type":"goodbye"}` or an outer `session.goodbye` ends the session.
- A tampered ciphertext closes the connection silently. The session read has
  a 30-second idle timeout. The trust list is checked on every handshake, so
  unpairing or turning off a permission takes effect on the next session.

## Baseline envelope (v1 compatibility)

The original bootstrap envelope and handshake remain documented for existing
module traffic:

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

Capabilities:

```
screen · camera · mic · speaker · input · storage
clipboard · notifications · sensors · power
```

## Schemas

- [`schema/pairing.schema.json`](schema/pairing.schema.json) — v2 pairing messages
- [`schema/session.schema.json`](schema/session.schema.json) — v2 session messages
- [`schema/handshake.schema.json`](schema/handshake.schema.json) — baseline handshake
- [`schema/module-manifest.schema.json`](schema/module-manifest.schema.json) — module manifests

## Rules

- **Unknown `type` is ignored, not fatal.** Forward compatibility.
- **One owner per stream.** Two modules cannot silently share a camera.
- **Binary frames are length-prefixed**, never base64 inside JSON.
- **Never lower the protocol or app version.** A protocol change bumps
  `protocolVersion` and updates both implementations and these schemas.
