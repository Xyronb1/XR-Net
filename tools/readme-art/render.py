"""README gorsellerini HTML kaynaklarindan PNG'ye cevirir (Chrome headless + Pillow).

Kullanim: python tools/readme-art/render.py [--chrome <chrome.exe yolu>]
Cikti: assets/readme/<ad>.png (2x cozunurluk, alttaki bos arka plan kirpilir).
"""
import argparse
import pathlib
import shutil
import subprocess
import sys
import tempfile

from PIL import Image

HERE = pathlib.Path(__file__).resolve().parent
OUT = HERE.parent.parent / "assets" / "readme"
PAGES = {"banner": 400, "nasil-calisir": 1100, "akis": 900, "mimari": 1100}
CHROME_GUESSES = [
    r"C:\Program Files\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    "google-chrome", "chromium", "chromium-browser",
]
PAD = 44 * 2  # alt bosluk (2x piksel)


def find_chrome(given):
    for c in ([given] if given else CHROME_GUESSES):
        p = shutil.which(c) or (c if pathlib.Path(c).is_file() else None)
        if p:
            return p
    sys.exit("Chrome/Chromium bulunamadi; --chrome ile yolunu ver.")


def trim_bottom(png: pathlib.Path) -> None:
    """Alttaki tek renk arka plani kirpar, sabit bir bosluk birakir."""
    im = Image.open(png).convert("RGB")
    bg = im.getpixel((im.width - 2, im.height - 2))
    y = im.height - 1
    while y > 0:
        row = im.crop((0, y, im.width, y + 1)).getcolors(im.width)
        if not (row and len(row) == 1 and row[0][1] == bg):
            break
        y -= 1
    im.crop((0, 0, im.width, min(im.height, y + PAD))).save(png, optimize=True)


def render(chrome: str, name: str, height: int) -> pathlib.Path:
    OUT.mkdir(parents=True, exist_ok=True)
    out = OUT / (name + ".png")
    with tempfile.TemporaryDirectory() as prof:
        subprocess.run([chrome, "--headless=new", "--disable-gpu", "--hide-scrollbars",
                        "--force-device-scale-factor=2", "--user-data-dir=" + prof,
                        "--window-size=1200,%d" % height, "--screenshot=" + str(out),
                        (HERE / (name + ".html")).as_uri()],
                       check=True, capture_output=True, timeout=120)
    if name != "banner":
        trim_bottom(out)
    return out


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--chrome", help="Chrome/Chromium/Edge yolu")
    ap.add_argument("pages", nargs="*", help="sadece bu sayfalar (varsayilan: hepsi)")
    a = ap.parse_args()
    chrome = find_chrome(a.chrome)
    for name in a.pages or PAGES:
        if name not in PAGES:
            print("bilinmeyen sayfa: %s" % name, file=sys.stderr)
            return 2
        out = render(chrome, name, PAGES[name])
        w, h = Image.open(out).size
        print("%s -> %s (%dx%d)" % (name, out.name, w, h))
    return 0


if __name__ == "__main__":
    sys.exit(main())
