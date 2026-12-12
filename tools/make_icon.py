"""Genera el ícono de ClamAV Sentinel (PNG, ICO, ICNS) a partir de una sola geometría en un lienzo de 1024."""
import math
import sys
from pathlib import Path
from PIL import Image, ImageDraw

repo = Path(sys.argv[1])
assets = repo / "src" / "ClamAVSentinel.App" / "Assets"
design = repo / "docs" / "diseno" / "icono"
design.mkdir(parents=True, exist_ok=True)

TOP = (0x4F, 0x7B, 0xFF)
BOTTOM = (0x00, 0x2A, 0x8C)
DEEP = (0x00, 0x37, 0xB0)
TINT = (0xDC, 0xE4, 0xFF)


def bezier(p0, p1, p2, p3, n=48):
    pts = []
    for i in range(n + 1):
        t = i / n
        a = (1 - t) ** 3
        b = 3 * (1 - t) ** 2 * t
        c = 3 * (1 - t) * t ** 2
        d = t ** 3
        pts.append((a * p0[0] + b * p1[0] + c * p2[0] + d * p3[0], a * p0[1] + b * p1[1] + c * p2[1] + d * p3[1]))
    return pts


def shield():
    # M512 196 L772 290 V500 C772 660 660 780 512 840 C364 780 252 660 252 500 V290 Z
    pts = [(512, 196), (772, 290), (772, 500)]
    pts += bezier((772, 500), (772, 660), (660, 780), (512, 840))[1:]
    pts += bezier((512, 840), (364, 780), (252, 660), (252, 500))[1:]
    pts += [(252, 290)]
    return pts


def right_half():
    pts = [(512, 196), (772, 290), (772, 500)]
    pts += bezier((772, 500), (772, 660), (660, 780), (512, 840))[1:]
    return pts


def render(size, simple=False):
    ss = 4
    s = size * ss / 1024
    big = size * ss
    img = Image.new("RGBA", (big, big), (0, 0, 0, 0))

    # Fondo: cuadrado redondeado con degradado diagonal.
    grad = Image.new("RGBA", (big, big))
    gp = grad.load()
    for y in range(big):
        for x in range(big):
            t = (x + y) / (2 * big)
            gp[x, y] = tuple(int(TOP[i] + (BOTTOM[i] - TOP[i]) * t) for i in range(3)) + (255,)
    mask = Image.new("L", (big, big), 0)
    ImageDraw.Draw(mask).rounded_rectangle([64 * s, 64 * s, 960 * s, 960 * s], radius=200 * s, fill=255)
    img.paste(grad, (0, 0), mask)

    d = ImageDraw.Draw(img)
    sc = lambda pts: [(x * s, y * s) for x, y in pts]

    if not simple:
        # Arco de radar sobre el escudo (el "centinela").
        layer = Image.new("RGBA", (big, big), (0, 0, 0, 0))
        ld = ImageDraw.Draw(layer)
        for r, a, w0, start, end in ((404, 120, 30, 222, 318), (470, 60, 22, 232, 308)):
            box = [(512 - r) * s, (560 - r) * s, (512 + r) * s, (560 + r) * s]
            ld.arc(box, start=start, end=end, fill=(255, 255, 255, a), width=int(w0 * s))
        img.alpha_composite(layer)
        d = ImageDraw.Draw(img)

    d.polygon(sc(shield()), fill=(255, 255, 255, 255))
    d.polygon(sc(right_half() + [(512, 840)]), fill=TINT + (255,))

    # Visto.
    w = int((80 if simple else 64) * s)
    check = [(392, 520), (478, 606), (640, 444)]
    d.line(sc(check), fill=DEEP + (255,), width=w, joint="curve")
    for x, y in (check[0], check[-1]):
        d.ellipse([(x * s - w / 2), (y * s - w / 2), (x * s + w / 2), (y * s + w / 2)], fill=DEEP + (255,))

    return img.resize((size, size), Image.LANCZOS)


master = render(1024)
master.save(design / "AppIcon-1024.png")
render(512).save(design / "AppIcon-512.png")
render(256).save(assets / "AppIcon.png")

# ICO: tamaños pequeños sin el arco (a 16-32 px solo estorba).
sizes = [16, 24, 32, 48, 64, 128, 256]
frames = [render(n, simple=n <= 32) for n in sizes]
frames[-1].save(assets / "AppIcon.ico", sizes=[(n, n) for n in sizes], append_images=frames[:-1])
master.save(assets / "AppIcon.icns")
for n in (16, 32, 48):
    render(n, simple=True).save(design / f"preview-{n}.png")
print("ok")
