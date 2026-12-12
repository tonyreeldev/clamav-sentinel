"""Genera los íconos de ClamAV Sentinel a partir del diseño del usuario (docs/diseno/icono/icono-original.jpeg).

Recorta el contenedor (cuadrado redondeado, radio 22 %) y deja transparente lo de afuera, según
docs/diseno/icono/especificaciones_del_icono_clamav_sentinel.md:
- Assets/app.ico: 16, 24, 32, 48, 64 y 256 px (exe, barra de tareas, ventana).
- Assets/logo-sentinel.png: 512 px (logo del panel).
- Assets/app.icns: para macOS.
Uso: python tools/make_icon.py <raíz del repo>
"""
import sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

repo = Path(sys.argv[1])
source = repo / "docs" / "diseno" / "icono" / "icono-original.jpeg"
assets = repo / "src" / "ClamAVSentinel.App" / "Assets"

# Borde del contenedor medido en la imagen de 2048 px (fila central: 212 a 1838; el contenedor está centrado).
LEFT, RIGHT = 210, 1840
RADIUS = 0.22

img = Image.open(source).convert("RGBA")
scale = img.width / 2048
box = [round(LEFT * scale), round(LEFT * scale), round(RIGHT * scale), round(RIGHT * scale)]
icon = img.crop(box)
side = icon.width

# Máscara suavizada (dibujada a 4x y reducida) para que el borde no quede dentado.
ss = 4
mask = Image.new("L", (side * ss, side * ss), 0)
ImageDraw.Draw(mask).rounded_rectangle([0, 0, side * ss - 1, side * ss - 1], radius=RADIUS * side * ss, fill=255)
icon.putalpha(mask.resize((side, side), Image.LANCZOS))


def sized(n: int) -> Image.Image:
    out = icon.resize((n, n), Image.LANCZOS)
    # A tamaños chicos el detalle se empasta: un poco de nitidez ayuda a que el escudo se lea.
    return out.filter(ImageFilter.UnsharpMask(radius=1, percent=60, threshold=2)) if n <= 64 else out


sized(512).save(assets / "logo-sentinel.png")
sizes = [16, 24, 32, 48, 64, 256]
frames = [sized(n) for n in sizes]
frames[-1].save(assets / "app.ico", sizes=[(n, n) for n in sizes], append_images=frames[:-1])
sized(1024).save(assets / "app.icns")
for n in (16, 32, 48):
    sized(n).save(repo / "docs" / "diseno" / "icono" / f"preview-{n}.png")
print("ok", side)
