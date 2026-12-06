# LinkedIT — Roadmap

Part-time estimate, mixed with other work.

## Phase 1 — the six modules (the product)

| Step | Work | Estimate |
|---|---|---|
| 0 | Walking skeleton: tray + adb list + send a file | 2–3 evenings |
| 1 | Capability bus, module host, protocol handshake, APK shell | 1–2 weeks |
| 2 | files | 3–5 days |
| 3 | clipboard | 2–3 days |
| 4 | notifications | 3–5 days |
| 5 | camera (`MFCreateVirtualCamera`) | 1–2 weeks |
| 6 | record (Windows Graphics Capture) | 3–5 days |
| 7 | mirror (scrcpy server + native client) | 2–4 weeks |

Phase 1 total: **~3–4 months**.

## Phase 2 — cheap wins

locate (BeaconDB) · find-my-devices · lock · presence keep-alive. ~3 weeks.

## Phase 3 — showpieces

gesture (MediaPipe) · **CamIT** repo extraction · **VoiceIT** (voice assistant
with a tool registry). ~2–3 months.

## Phase 4 — deferred

Second screen and game streaming through Apollo/Sunshine + Moonlight. No display
driver, ever.
