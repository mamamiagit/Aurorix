#!/usr/bin/env python3
"""Creates the BC3 hardware test images (issue #28). Needs Pillow: pip install pillow"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

OUT = Path(__file__).resolve().parent / "images"
RED, GREEN, BLUE, WHITE, BLACK = (255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 255), (0, 0, 0)


def font(size):
    return ImageFont.load_default(size=size)


def frame(img, name):
    """Corner swatches with labels and a 1px border: exposes channel swaps, flips and cropping."""
    d = ImageDraw.Draw(img)
    w, h = img.size
    s = max(12, min(w, h) // 8)
    for (x, y), colour, label in (((0, 0), RED, "R"), ((w - s, 0), GREEN, "G"),
                                  ((0, h - s), BLUE, "B"), ((w - s, h - s), WHITE, "W")):
        d.rectangle([x, y, x + s - 1, y + s - 1], fill=colour + (255,))
        d.text((x + s / 2, y + s / 2), label, fill=BLACK + (255,) if label in "GW" else WHITE + (255,),
               font=font(int(s * 0.6)), anchor="mm")
    d.rectangle([0, 0, w - 1, h - 1], outline=(255, 255, 0, 255))
    d.text((w / 2, h - s / 2), name, fill=WHITE + (255,), font=font(max(10, s // 3)), anchor="mm",
           stroke_width=2, stroke_fill=BLACK + (255,))


def ramp(img, box, left, right):
    d = ImageDraw.Draw(img)
    x0, y0, x1, y1 = box
    for x in range(x0, x1):
        t = (x - x0) / (x1 - x0 - 1)
        d.line([(x, y0), (x, y1 - 1)], fill=tuple(round(a + (b - a) * t) for a, b in zip(left, right)))


def gradients():
    img = Image.new("RGBA", (900, 600), (40, 40, 40, 255))
    pairs = [(BLACK, WHITE), (BLACK, RED), (BLACK, GREEN), (BLACK, BLUE),
             (RED, GREEN), ((255, 255, 0), (0, 160, 0)), ((20, 20, 30), (60, 60, 90))]
    for i, (a, b) in enumerate(pairs):
        ramp(img, (90, 80 + i * 62, 810, 134 + i * 62), a + (255,), b + (255,))
    return img


def edges():
    img = Image.new("RGBA", (900, 600), (40, 40, 40, 255))
    d = ImageDraw.Draw(img)
    pairs = [(RED, GREEN), (BLUE, (255, 255, 0)), ((255, 0, 255), (0, 255, 255)), ((90, 0, 0), GREEN)]
    for i, (a, b) in enumerate(pairs):
        y = 80 + i * 110
        for n, x in enumerate(range(91, 450, 13)):  # 13px stripes never line up with 4px blocks
            d.rectangle([x, y, x + 12, y + 99], fill=(a if n % 2 else b) + (255,))
        cell = 2 + i
        for cy in range(y, y + 100, cell):
            for cx in range(470, 810, cell):
                odd = ((cx - 470) // cell + (cy - y) // cell) % 2
                d.rectangle([cx, cy, cx + cell - 1, min(cy + cell, y + 100) - 1], fill=(a if odd else b) + (255,))
    d.line([(90, 525), (810, 555)], fill=WHITE + (255,), width=1)
    d.line([(90, 555), (810, 525)], fill=RED + (255,), width=3)
    return img


def text():
    img = Image.new("RGBA", (900, 600), (18, 24, 48, 255))
    d = ImageDraw.Draw(img)
    y = 80
    for size in (48, 36, 24, 18, 14, 11):
        d.text((100, y), f"{size}px Aurorix 0123456789 Il1 O0", fill=WHITE + (255,), font=font(size))
        y += size + 14
    for colour, back in ((RED, BLACK), (GREEN, (90, 0, 90)), (BLUE, WHITE), (BLACK, (255, 200, 0))):
        d.rectangle([100, y, 800, y + 34], fill=back + (255,))
        d.text((110, y + 4), "Coloured text on coloured background", fill=colour + (255,), font=font(22))
        y += 40
    return img


def transparency():
    img = Image.new("RGBA", (900, 600), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    ramp(img, (90, 80, 810, 170), (255, 255, 255, 0), (255, 255, 255, 255))
    ramp(img, (90, 190, 810, 280), (255, 0, 0, 255), (255, 0, 0, 0))
    for i, alpha in enumerate((0, 32, 64, 128, 192, 254, 255)):
        x = 90 + i * 104
        d.rectangle([x, 300, x + 90, 390], fill=(0, 200, 255, alpha))
    d.ellipse([90, 410, 250, 530], fill=(255, 180, 0, 255))
    for x in range(290, 810, 14):  # hard 0/255 cutouts
        d.rectangle([x, 410, x + 6, 530], fill=WHITE + (255,))
    return img


def background():
    img = Image.new("RGBA", (1280, 720), (30, 30, 40, 255))
    ramp(img, (0, 120, 1280, 360), (10, 10, 20, 255), (80, 90, 160, 255))
    ramp(img, (0, 360, 1280, 600), (200, 60, 20, 255), (20, 160, 90, 255))
    ImageDraw.Draw(img).text((640, 360), "Aurorix background 1280x720", fill=WHITE + (255,),
                             font=font(48), anchor="mm")
    return img


def icon():
    img = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.ellipse([10, 10, 53, 53], fill=(255, 140, 0, 255))
    d.text((32, 32), "A", fill=WHITE + (255,), font=font(28), anchor="mm")
    return img


if __name__ == "__main__":
    OUT.mkdir(exist_ok=True)
    for name, make in {"1-cover-gradients": gradients, "2-cover-edges": edges, "3-cover-text": text,
                       "4-cover-transparency": transparency, "5-background": background, "6-icon": icon}.items():
        img = make()
        frame(img, name)
        img.save(OUT / f"{name}.png")
        print(name, img.size)
