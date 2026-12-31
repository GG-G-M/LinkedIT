# LinkedIT UI mockups — spec + screens

Five core LinkedIT screens designed with one system, each rendered at **desktop 1440×900** and **mobile 390×844**. Stored as real HTML/CSS so the next implementation can reuse the tokens.

## Filled design brief

- **Role:** Senior Product Designer & Front-End UI Architect.
- **Product & users:** LinkedIT — a laptop ↔ phone interconnectivity suite for personal Android + Windows users who want files, clipboard, notifications, mirroring and webcam without vendor lock-in.
- **Scope:** Five screens — Home, Connect a device, Files, Clipboard, Notifications — each with one primary action:
  - Home → **Send a file**
  - Connect a device → **Connect Redmi Turbo 5 Max**
  - Files → **Send to phone**
  - Clipboard → **Send to phone**
  - Notifications → **Open on phone**
- **Breakpoints & grids:**
  - Mobile (390px): single-column stack; sticky bottom action bar with one 50px primary CTA; ≥44px tap targets; top bar + scrollable chips.
  - Desktop (1440px): persistent 240px navy sidebar; 12-column grid with 20px gutters, two-column content areas, 1px borders.
- **Design system & tokens:**
  - Palette: navy `#0B1F3A`, cyan `#38BDF8`, neutrals `#F4F7FB` / `#FFFFFF` / `#DFE6EF`, text `#0F172A`. Semantic green/amber/red only for status.
  - Typography: Inter (500/600/700/800), H1 26px desktop / 16px mobile top bar, body 14px, meta 12–13px.
  - Spacing & radii: 8px base unit, 12px cards, 10px buttons, 999px pills, light 1px borders, no heavy shadows.
- **Content & states (real sample data):**
  - Devices: Redmi Turbo 5 Max (Android 17, HyperOS 4, USB), Huawei MatePad offline, Tecno Spark 10 C offline.
  - Files: `Project-Brief.pdf` (1.8 MB, selected), `LinkedIT-0.2.2.apk` (2.4 MB, sending 64%), `IMG_20261230_1731.jpg` (4.2 MB), `LinkedIT-0.2.2-win-x64.zip` (70.1 MB).
  - Clipboard: “Standup notes: ship v0.2.2, then phone clipboard reader. Standup at 3:30 PM.”
  - Notifications: Gmail PR review request from Alex Rivera, Messages from Maya, HyperOS battery saver, Calendar standup.
  - States covered:
    - **Focus-visible** — Home primary CTA (desktop white outer focus ring on navy; mobile navy outer ring).
    - **Error** — Connect: Wi-Fi debugging disconnected + re-pair; Clipboard: Android 17 background clipboard read blocked.
    - **Loading** — Files: active transfer at 64% with progress bar.
    - **Empty** — Notifications: “You're all caught up” with 0 unread.
- **Negative constraints honored:** no purple/indigo gradients, no glassmorphism, no emoji icons (all icons are inline line SVGs), flat surfaces, AA-friendly navy-on-cyan buttons.

## Files

| Screen | Desktop PNG | Mobile PNG | HTML |
|---|---|---|---|
| Home | `png/desktop/home.png` | `png/mobile/home.png` | `home.html` |
| Connect | `png/desktop/connect.png` | `png/mobile/connect.png` | `connect.html` |
| Files | `png/desktop/files.png` | `png/mobile/files.png` | `files.html` |
| Clipboard | `png/desktop/clipboard.png` | `png/mobile/clipboard.png` | `clipboard.html` |
| Notifications | `png/desktop/notifications.png` | `png/mobile/notifications.png` | `notifications.html` |

Contact sheets: `contact-sheet-desktop.png`, `contact-sheet-mobile.png`.

Shared assets: `shared.css` (tokens + layout), `icons.js` (inline SVG icons + brand mark).

## Re-render

```powershell
python render_mockups.py
```

Uses headless Chrome (or Edge) and Pillow. No web server needed; the HTML files open directly in a browser and are responsive at ≤760px (mobile shell) vs desktop.
