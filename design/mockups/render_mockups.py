"""Render the LinkedIT UI mockups (desktop 1440x900 + mobile 390x844) and two contact sheets.

Requires Chrome (or Edge) and Pillow. Run from this folder:
    python render_mockups.py
"""
from pathlib import Path
import subprocess
import sys

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parent
PAGES = [
    ("home", "Home"),
    ("connect", "Connect a device"),
    ("files", "Files"),
    ("clipboard", "Clipboard"),
    ("notifications", "Notifications"),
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
        try:
            result = subprocess.run([candidate, "--version"], capture_output=True, text=True)
            if result.returncode == 0:
                return candidate
        except OSError:
            pass
    sys.exit("Chrome/Edge not found; set CHROME_CANDIDATES in this script.")


def screenshot(chrome: str, page: str, out: Path, width: int, height: int) -> None:
    out.parent.mkdir(parents=True, exist_ok=True)
    url = "file:///" + str((ROOT / f"{page}.html")).replace("\\", "/")
    subprocess.run(
        [
            chrome,
            "--headless=new",
            "--disable-gpu",
            "--hide-scrollbars",
            "--force-device-scale-factor=1",
            f"--window-size={width},{height}",
            "--virtual-time-budget=3000",
            f"--screenshot={out}",
            url,
        ],
        check=True,
        capture_output=True,
    )


def font(size: int):
    for name in ("segoeuib.ttf", "arialbd.ttf"):
        path = Path(r"C:\Windows\Fonts") / name
        if path.exists():
            return ImageFont.truetype(str(path), size)
    return ImageFont.load_default()


def make_sheet(item_paths, size, cols, tile_w, label_h, gap, margin, out, title=None):
    tile_h = round(tile_w * size[1] / size[0])
    rows = (len(item_paths) + cols - 1) // cols
    label_font = font(19)
    title_font = font(24)
    title_h = 56 if title else 0
    width = margin * 2 + cols * tile_w + (cols - 1) * gap
    height = margin * 2 + title_h + rows * (tile_h + label_h) + (rows - 1) * gap
    sheet = Image.new("RGB", (width, height), "#EEF2F7")
    draw = ImageDraw.Draw(sheet)
    if title:
        draw.text((margin, margin), title, fill="#0B1F3A", font=title_font)
    y0 = margin + title_h
    for i, (path, label) in enumerate(item_paths):
        row, col = divmod(i, cols)
        x = margin + col * (tile_w + gap)
        y = y0 + row * (tile_h + label_h + gap)
        img = Image.open(path).convert("RGB").resize((tile_w, tile_h), Image.LANCZOS)
        sheet.paste(img, (x, y))
        draw.rectangle([x, y, x + tile_w - 1, y + tile_h - 1], outline="#CBD5E1", width=2)
        draw.text((x + 4, y + tile_h + 6), label, fill="#0B1F3A", font=label_font)
    sheet.save(out, "PNG")
    print(f"sheet: {out} ({width}x{height})")


def main() -> None:
    chrome = find_chrome()
    print("chrome:", chrome)
    for page, _ in PAGES:
        screenshot(chrome, page, OUT_DESKTOP / f"{page}.png", 1440, 900)
        screenshot(chrome, page, OUT_MOBILE / f"{page}.png", 390, 844)
        print("rendered:", page)

    desktop_items = [
        (OUT_DESKTOP / f"{page}.png", f"{title}  -  desktop 1440x900") for page, title in PAGES
    ]
    mobile_items = [
        (OUT_MOBILE / f"{page}.png", f"{title}  -  mobile 390x844") for page, title in PAGES
    ]
    make_sheet(
        desktop_items, (1440, 900), cols=2, tile_w=720, label_h=34, gap=28, margin=30,
        out=ROOT / "contact-sheet-desktop.png", title="LinkedIT UI concepts  -  Desktop 1440 x 900",
    )
    make_sheet(
        mobile_items, (390, 844), cols=5, tile_w=300, label_h=34, gap=22, margin=30,
        out=ROOT / "contact-sheet-mobile.png", title="LinkedIT UI concepts  -  Mobile 390 x 844",
    )


if __name__ == "__main__":
    main()
