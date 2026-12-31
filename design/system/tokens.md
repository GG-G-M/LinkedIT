# LinkedIT Neo-Brutalist Design System — Tokens & Component Spec

Source direction: `design/directions/style-5-brutalist.*` (chosen 2026-12-31).
Both the Windows WPF app and the Android app consume these same tokens and
component rules. Customisation (themes) comes later, after the base ships.

Machine-readable source of truth: `design/system/tokens.json`.
Contrast gate: `python check_contrast.py`.

## Colour

| Token | Hex | Use |
|---|---|---|
| `paper` | `#F1ECDF` | Window / screen background |
| `card` | `#FBF8F1` | Cards, panels, inputs |
| `paperAlt` | `#E9E2D2` | Chips, quick links, subtle fills, disabled |
| `ink` | `#0B1F3A` | Text, borders, hard shadows, primary buttons, masthead bars |
| `inkSoft` | `#46566C` | Secondary / muted text, mono labels |
| `cyan` | `#38BDF8` | Highlight blocks, accent fills, primary CTA shadow, focus ring |
| `cyanSoft` | `#D7F1FC` | Info status strip, selected highlight fill |
| `success` | `#166534` | Success text/state |
| `successSoft` | `#D6F5E3` | Success status box background |
| `danger` | `#B42318` | Error text/state |
| `dangerSoft` | `#FEE4E2` | Error status box background |

Rules:
- **Cyan is never text on paper or card** (contrast 1.9:1). Use ink text on cyan
  fills, or cyan only on ink backgrounds. The brand wordmark is the one logo
  exemption.
- No gradients, no rounded corners, no blurred shadows, no glass effects.
- Semantic colours keep meaning: green success, red danger, amber only if a
  warning state is added later; chrome is paper / ink / cyan.

## Type

| Role | Family | Size / weight |
|---|---|---|
| Display / masthead wordmark | Inter 900 | 21–30px, uppercase, tracking -0.03em |
| Screen headline | Inter 900 | 32–58px desktop, 30–36px mobile, uppercase, line-height 0.95–1.08 |
| Section title | Inter 700 | 14–18px |
| Body | Inter 400–600 | 13–15.5px |
| Labels / data / chips / tags | IBM Plex Mono 500–600 | 9.5–12px, uppercase, letter-spacing 0.06–0.11em |

Fonts are bundled offline (OFL): Inter static 400/600/700/800/900 and
IBM Plex Mono static 400/500/600. WPF: `Assets/Fonts` as Resource.
Android: `res/font`. Licence texts live beside the fonts.

## Shape & depth

- Border: **2.5px** ink on cards, buttons, spec strips, masthead bars;
  **2px** ink on internal dividers and compact controls.
- Radius: **0** everywhere.
- Hard shadow: **5–7px** offset ink block (WPF: `DropShadowEffect`
  BlurRadius 0, ShadowDepth 5–6, Direction 315; Android: `layer-list`
  offset shape). Buttons use cyan shadow; cards use ink shadow.
- Spacing: 4 / 8 / 12 / 16 / 20 / 24 / 32 / 36 px.
- Desktop window: default 1440×900, minimum 1020×660; mobile target 390×844
  (360dp safe).

## Components

| Component | Spec | States |
|---|---|---|
| Card | card bg, 2.5px ink border, 0 radius, hard ink shadow, 14–28px padding | default |
| Panel header | ink bar, paper/cyan mono uppercase text | default |
| Primary/block button | ink bg, paper text, 2.5px ink border, cyan hard shadow (5–6px), uppercase 700–800, min-height 44px | hover: cyan bg/ink text; pressed: translate by shadow (2px); focus: cyan ring + ink outer; disabled: 55% opacity, no shadow |
| Ghost button | card bg, ink text, 2.5px ink border, ink hard shadow | hover: cyanSoft bg; pressed: translate; focus ring |
| Chips / tags | paperAlt or cyan fill, 1.5–2px ink border, mono uppercase | selected: cyan fill; hover: cyanSoft |
| Inputs | card bg, 2px ink border, 0 radius, 10px padding; focus: cyan inner + ink outer | invalid/error: danger border |
| Status box | 2px ink border; info = cyanSoft, success = successSoft, error = dangerSoft; 12px text, 12px padding | info / success / error |
| Module index tile | card/paper bg, 2px ink border, mono number (01…), Inter 900 uppercase title, small note | hover: cyanSoft; pressed: cyan; selected: cyan |
| File row | transparent until hover; hover = paperAlt; selected = cyan with ink text; 1.5px dashed bottom divider optional | hover / selected / focus |
| Progress bar | 8px tall, 2px ink border, card track, ink or cyan fill; busy state indeterminate | idle hidden / busy / complete |
| Nav tab | mono uppercase 11px, 2px bottom border transparent; active = ink border + cyan highlight block | hover: paperAlt |
| Masthead | paper bg, 3px bottom ink border; logo mark + 900 uppercase wordmark with cyan "IT"; issue meta in mono; live stamp = cyan bg, 2.5px ink border, hard ink shadow, rotated -2° | desktop + mobile |
| Mobile bottom bar | fixed paper bar, 3px top ink border; primary block button (flex) + 50px square ghost button | always visible on mobile |

## Accessibility contract

- Text contrast ≥ 4.5:1 (all pairs in `tokens.json` pass; cyan-on-paper forbidden).
- Focus visible: keyboard focus gets a 3px cyan ring with an ink outer outline
  (or ink ring on cyan/ink surfaces) — never removed without replacement.
- Touch targets on Android ≥ 48dp; primary mobile actions ≥ 50dp tall.
- Icon-only buttons carry content descriptions / `AutomationProperties.Name`.
- Fonts scale: Android layout must not clip at font scale 1.3×; WPF text wraps.
- State is never communicated by colour alone — pair with text (e.g. "Offline",
  "Connected", "FAIL").

## Real-data rule

Screens show only data the app actually has. No placeholder battery %,
throughput figures, transfer counts or timestamps that are not backed by a real
source. When a value or module is not available yet it is labelled honestly
("coming soon", "no device", "not available yet").
