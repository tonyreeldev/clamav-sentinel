"""Íconos de la bandeja: el logo con un punto de estado (ninguno, ámbar o rojo) abajo a la derecha.

Uso: python tools/make_tray_icons.py  (lee y escribe en src/ClamAVSentinel.App/Assets)
"""
from pathlib import Path
from PIL import Image, ImageDraw

ASSETS = Path(__file__).resolve().parent.parent / "src" / "ClamAVSentinel.App" / "Assets"
SIZE = 64
SCALE = 4  # se dibuja a 4x y se reduce, para bordes suaves

def make(name: str, color: tuple[int, int, int] | None) -> None:
    big = SIZE * SCALE
    logo = Image.open(ASSETS / "logo-sentinel.png").convert("RGBA").resize((big, big), Image.LANCZOS)
    if color is not None:
        draw = ImageDraw.Draw(logo)
        r = int(big * 0.22)
        cx, cy = big - r - 2, big - r - 2
        ring = int(big * 0.05)
        draw.ellipse((cx - r - ring, cy - r - ring, cx + r + ring, cy + r + ring), fill=(255, 255, 255, 255))
        draw.ellipse((cx - r, cy - r, cx + r, cy + r), fill=(*color, 255))
    logo.resize((SIZE, SIZE), Image.LANCZOS).save(ASSETS / name)
    print("ok", name)

make("tray-ok.png", None)
make("tray-warning.png", (245, 158, 11))
make("tray-error.png", (220, 38, 38))
