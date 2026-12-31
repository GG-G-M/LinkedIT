"""WCAG 2.x contrast gate for the LinkedIT Neo-Brutalist token set.

Usage:
    python check_contrast.py
Exits non-zero when a required pair drops below its threshold, or when a
forbidden pair (cyan as text on paper) would pass and invite misuse.
"""
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent
TOKENS = json.loads((ROOT / "tokens.json").read_text(encoding="utf-8"))


def srgb_channel(value: int) -> float:
    c = value / 255.0
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def luminance(hex_color: str) -> float:
    h = hex_color.lstrip("#")
    r, g, b = (int(h[i : i + 2], 16) for i in (0, 2, 4))
    return 0.2126 * srgb_channel(r) + 0.7152 * srgb_channel(g) + 0.0722 * srgb_channel(b)


def ratio(fg: str, bg: str) -> float:
    a, b = luminance(fg), luminance(bg)
    hi, lo = max(a, b), min(a, b)
    return (hi + 0.05) / (lo + 0.05)


def main() -> int:
    colors = TOKENS["colors"]
    failures = 0

    print(f"{TOKENS['name']} - WCAG contrast audit")
    print("-" * 74)
    for fg_name, bg_name, threshold, note in TOKENS["requiredContrastPairs"]:
        fg, bg = colors[fg_name], colors[bg_name]
        value = ratio(fg, bg)
        ok = value >= threshold
        if not ok:
            failures += 1
        print(f"{'PASS' if ok else 'FAIL'}  {value:5.2f}:1  (min {threshold})  {fg_name} on {bg_name}  [{fg} / {bg}]  {note}")

    print("-" * 74)
    for fg_name, bg_name, reason in TOKENS["forbiddenContrastPairs"]:
        fg, bg = colors[fg_name], colors[bg_name]
        value = ratio(fg, bg)
        ok = value < 3.0
        if not ok:
            failures += 1
        print(f"{'PASS' if ok else 'FAIL'}  {value:5.2f}:1 (must stay < 3)  forbidden: {fg_name} on {bg_name} - {reason}")

    print("-" * 74)
    print("RESULT:", "ALL TOKEN PAIRS PASS" if failures == 0 else f"{failures} FAILURE(S)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
