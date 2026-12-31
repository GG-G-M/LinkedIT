# LinkedIT — Home Dashboard Directions

Five distinct layout / aesthetic directions for the LinkedIT Home dashboard,
each rendered as a desktop (1440×900) and mobile (390×844) sample with the same
realistic data: Redmi Turbo 5 Max connected over USB 3.2, Android 17 / HyperOS 4,
76% battery, 3 transfers done, and two offline saved devices.

| # | Direction | File | Character |
|---|-----------|------|-----------|
| 1 | Industry Standard | `style-1-industry.html/.css` | Classic admin console — top bar, white sidebar, stat cards, two-panel dashboard. |
| 2 | Modern Bento | `style-2-modern.html/.css` | Icon rail + asymmetric bento tiles, navy hero, cyan pill CTA, rounded 22px. |
| 3 | Dark Command Center | `style-3-command.html/.css` | Dark slate console, mono data, telemetry gauges, event log, module table. |
| 4 | Friendly Consumer | `style-4-friendly.html/.css` | Warm cream, Nunito, big rounded cards, coral CTA, battery ring, "Good afternoon". |
| 5 | Neo-Brutalist Editorial | `style-5-brutalist.html/.css` | Newspaper masthead, thick navy borders, hard offset shadows, cyan highlight, numbered index. |

## Files

- `base.css` — shared reset, image/icon sizing, desktop/mobile shell toggle at ≤760px.
- `icons.js` — inline SVG icon set (`data-icon`) and B2 logo renderer (`data-brand`).
- `render_directions.py` — runs `render_directions.js` (Puppeteer viewports) then builds the contact sheets.
- `render_directions.js` — screenshots all five directions at true 1440×900 and 390×844.
- `png/desktop/*.png`, `png/mobile/*.png` — sample pictures.
- `contact-sheet-desktop.png`, `contact-sheet-mobile.png` — all five at a glance.

## Re-render

```powershell
cd design\directions
python render_directions.py
```

Puppeteer is resolved from the IT23 Qualifying Exam tools' `node_modules`
(same engine used for the earlier mockups); Chrome is at
`C:\Program Files\Google\Chrome\Application\chrome.exe`.

## Notes

- Mobile shells use a fixed bottom action bar; every sample fits its viewport at 390×844.
- Headless Chrome's `--window-size` clamps wide mobile widths (min 500px), so mobile
  screenshots go through Puppeteer's `setViewport` instead.
- Shared brand tokens across directions: navy `#0B1F3A`, cyan `#38BDF8` (direction 4
  substitutes warm coral `#EC6A3A` as its accent), Inter for UI, IBM Plex Mono for data.
- Direction 1/2/3/5 use the real B2 logo mark; direction 4 keeps it as the app mark.
