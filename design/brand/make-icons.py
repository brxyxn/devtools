"""Builds every app icon from design/brand/logo-source.png (the logo; a transparent or white background).

Run from the repo root after changing the logo:  pip install pillow && python design/brand/make-icons.py
Outputs are checked in, so the build and release.yml never need Python.
"""
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "design/brand/logo-source.png"
DESKTOP = ROOT / "src/DevTools.Desktop/icons"
WEB = ROOT / "src/DevTools.UI/wwwroot/img"


def white_to_alpha(img: Image.Image) -> Image.Image:
    """'Colour to alpha' against white: keeps the anti-aliased edges instead of leaving a white fringe."""
    img = img.convert("RGB")
    out = Image.new("RGBA", img.size)
    px, po = img.load(), out.load()
    for y in range(img.height):
        for x in range(img.width):
            r, g, b = px[x, y]
            a = max(255 - r, 255 - g, 255 - b)
            if a == 0:
                po[x, y] = (0, 0, 0, 0)
                continue
            f = 255 / a
            po[x, y] = tuple(max(0, min(255, round(255 - (255 - c) * f))) for c in (r, g, b)) + (a,)
    return out


def square(glyph: Image.Image, size: int, fill: float) -> Image.Image:
    """The glyph centred on a transparent square, its longer side `fill` of the square."""
    scale = size * fill / max(glyph.size)
    g = glyph.resize((round(glyph.width * scale), round(glyph.height * scale)), Image.LANCZOS)
    canvas = Image.new("RGBA", (size, size))
    canvas.alpha_composite(g, ((size - g.width) // 2, (size - g.height) // 2))
    return canvas


def tile(glyph: Image.Image, size: int = 1024) -> Image.Image:
    """macOS style: a white rounded square (824/1024 of the canvas, Apple's icon grid) with the glyph inside."""
    canvas = Image.new("RGBA", (size, size))
    inset, radius = round(size * 100 / 1024), round(size * 185 / 1024)
    shadow = Image.new("RGBA", (size, size))
    ImageDraw.Draw(shadow).rounded_rectangle((inset, inset + size // 100, size - inset, size - inset + size // 100), radius, fill=(0, 0, 0, 40))
    canvas.alpha_composite(shadow)
    ImageDraw.Draw(canvas).rounded_rectangle((inset, inset, size - inset, size - inset), radius, fill=(255, 255, 255, 255))
    canvas.alpha_composite(square(glyph, size, 0.62))
    return canvas


def load_glyph() -> Image.Image:
    src = Image.open(SRC)
    glyph = src.convert("RGBA") if "A" in src.getbands() else white_to_alpha(src)
    # Crop to the logo itself; faint stray pixels (alpha < 24) left by the export do not count.
    solid = glyph.getchannel("A").point(lambda a: 255 if a >= 24 else 0)
    return glyph.crop(solid.getbbox())


glyph = load_glyph()
DESKTOP.mkdir(parents=True, exist_ok=True)
WEB.mkdir(parents=True, exist_ok=True)

flat = square(glyph, 1024, 0.94)
flat.save(ROOT / "design/brand/logo.png")
# Windows: exe, taskbar, Start menu and installer icon. Transparent, as Windows icons are.
flat.save(DESKTOP / "DevTools.ico", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
# macOS: the .app bundle icon (Dock, Finder, Launchpad, Spotlight).
mac = tile(glyph)
mac.save(DESKTOP / "DevTools.icns")
# Web: browser tab icon, sidebar mark, and the icon iOS/macOS use for a home-screen/dock shortcut.
flat.resize((64, 64), Image.LANCZOS).save(WEB / "favicon.png")
flat.resize((96, 96), Image.LANCZOS).save(WEB / "logo.png")
touch = Image.new("RGBA", (180, 180), (255, 255, 255, 255))
touch.alpha_composite(square(glyph, 180, 0.72))
touch.convert("RGB").save(WEB / "apple-touch-icon.png")
print("icons written")
