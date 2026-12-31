"""Render the five LinkedIT Home-dashboard directions (1440x900 + 390x844) and contact sheets.
Requires Chrome/Edge and Pillow. Run from this folder:
    python render_directions.py
"""
from pathlib import Path
import subprocess
import sys

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parent
DIRECTIONS = [
    ("style-1-industry", "1 - Industry Standard", "1 - Industry Standard"),
    ("style-2-modern", "2 - Modern Bento", "2 - Modern Bento"),
    ("style-3-command", "3 - Dark Command Center", "3 - Dark Command"),
    ("style-4-friendly", "4 - Friendly Consumer", "4 - Friendly Consumer"),
    ("style-5-brutalist", "5 - Neo-Brutalist Editorial", "5 - Neo-Brutalist"),
]
OUT_DESKTOP = ROOT / "png" / "desktop"
OUT_MOBILE = ROOT / "png" / "mobile"
CHROME_CANDIDATES = [
    r"C:\Program Files\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    "google-chrome",
    "chromium",
]


def find_chrome() -> str:
    for candidate in CHROME_CANDIDATES:
        if Path(candidate).exists():
            return candidate
    sys.exit("Chrome/Edge not found; edit CHROME_CANDIDATES in this script.")


def screenshot(chrome: str, page: str, out: Path, width: int, height: int) -> None:
    out.parent.mkdir(parents=True, exist_ok=True)
    url = "file:///" + str((ROOT / f"{page}.html")).replace("\\", "/")
    subprocess.run(
        [
            chrome, "--headless=new", "--disable-gpu", "--hide-scrollbars",
            "--force-device-scale-factor=1", f"--window-size={width},{height}",
            "--virtual-time-budget=3500", f"--screenshot={out}", url,
        ],
        check=True, capture_output=True,
    )


def font(size: int):
    for name in ("segoeuib.ttf", "arialbd.ttf"):
        path = Path(r"C:\Windows\Fonts") / name
        if path.exists():
            return ImageFont.truetype(str(path), size)
    return ImageFont.load_default()


def make_sheet(items, size, cols, tile_w, label_h, gap, margin, out, title=None):
    tile_h = round(tile_w * size[1] / size[0])
    rows = (len(items) + cols - 1) // cols
    label_font = font(19)
    title_font = font(26)
    title_h = 60 if title else 0
    width = margin * 2 + cols * tile_w + (cols - 1) * gap
    height = margin * 2 + title_h + rows * (tile_h + label_h) + (rows - 1) * gap
    sheet = Image.new("RGB", (width, height), "#E8EDF3")
    draw = ImageDraw.Draw(sheet)
    if title:
        draw.text((margin, margin), title, fill="#0B1F3A", font=title_font)
    y0 = margin + title_h
    for i, (path, label) in enumerate(items):
        row, col = divmod(i, cols)
        x = margin + col * (tile_w + gap)
        y = y0 + row * (tile_h + label_h + gap)
        img = Image.open(path).convert("RGB").resize((tile_w, tile_h), Image.LANCZOS)
        sheet.paste(img, (x, y))
        draw.rectangle([x, y, x + tile_w - 1, y + tile_h - 1], outline="#94A3B8", width=2)
        draw.text((x + 4, y + tile_h + 7), label, fill="#0B1F3A", font=label_font)
    sheet.save(out, "PNG")
    print(f"sheet: {out} ({width}x{height})")


def main() -> None:
    # Screenshots use Puppeteer viewports: headless Chrome's --window-size clamps mobile
    # widths to 500px, which clipped the 390px mobile shells.
    subprocess.run(["node", str(ROOT / "render_directions.js")], check=True)
    for page, _, _ in DIRECTIONS:
        print("rendered:", page)

    desktop_items = [
        (OUT_DESKTOP / f"{page}.png", f"{label_d}  -  desktop 1440x900") for page, label_d, _ in DIRECTIONS
    ]
    mobile_items = [
        (OUT_MOBILE / f"{page}.png", f"{label_m}  -  390x844") for page, _, label_m in DIRECTIONS
    ]
    make_sheet(
        desktop_items, (1440, 900), cols=2, tile_w=760, label_h=36, gap=26, margin=30,
        out=ROOT / "contact-sheet-desktop.png",
        title="LinkedIT Home dashboard  -  five layout directions  -  Desktop 1440 x 900",
    )
    make_sheet(
        mobile_items, (390, 844), cols=5, tile_w=300, label_h=34, gap=20, margin=28,
        out=ROOT / "contact-sheet-mobile.png",
        title="LinkedIT Home dashboard  -  five layout directions  -  Mobile 390 x 844",
    )


if __name__ == "__main__":
    main()
