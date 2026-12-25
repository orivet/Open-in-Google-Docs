"""Draws the app and file-type icons into res/. Run from the repository root."""
import io
from PIL import Image, ImageDraw
S = 1024
def canvas():
    im = Image.new("RGBA", (S, S), (0, 0, 0, 0)); return im, ImageDraw.Draw(im)
def app():
    im, d = canvas(); u = S / 64; W, K = "#f5f6f8", "#17181b"
    d.rounded_rectangle((0, 0, S - 1, S - 1), 20 * u, fill=W)
    cx, cy, r, w = 32 * u, 37 * u, 13 * u, 6 * u
    import math
    for a in range(-44 * 4, 224 * 4 + 1):
        t = math.radians(a / 4); x, y = cx + r * math.cos(t), cy + r * math.sin(t); d.ellipse((x - w / 2, y - w / 2, x + w / 2, y + w / 2), fill=K)
    def line(*p):
        d.line(p, fill=K, width=int(w))
        for x, y in p: d.ellipse((x - w / 2, y - w / 2, x + w / 2, y + w / 2), fill=K)
    top = 11 * u
    line((cx, cy), (cx, top)); line((cx - 7 * u, top + 7 * u), (cx, top)); line((cx, top), (cx + 7 * u, top + 7 * u))
    return im
def tile(color, kind):
    """The orivet tile with a coloured glyph: grid, lines or frame."""
    im, d = canvas(); u = S / 64
    d.rounded_rectangle((0, 0, S - 1, S - 1), 20 * u, fill="#f5f6f8")
    box = lambda x0, y0, x1, y1, r: d.rounded_rectangle((x0 * u, y0 * u, x1 * u, y1 * u), r * u, fill=color)
    if kind == "sheet":
        for x in (15, 33.5):
            for y in (15, 33.5): box(x, y, x + 15.5, y + 15.5, 4)
    elif kind == "doc":
        for y, x1 in ((15, 49), (28.75, 49), (42.5, 37)): box(15, y, x1, y + 6.5, 3.25)
    else:
        box(13, 16, 51, 41, 6); d.rounded_rectangle((19 * u, 22 * u, 45 * u, 35 * u), 1.5 * u, fill="#f5f6f8"); box(23, 45, 41, 50, 2.5)
    return im
def save(im, name):
    """BMP entries for small sizes (every Windows API reads them), PNG for 256."""
    import struct
    entries = []
    for n in (16, 20, 24, 32, 40, 48, 64, 256):
        small = im.resize((n, n), Image.LANCZOS); b = io.BytesIO()
        if n == 256: small.save(b, "PNG"); entries.append((n, b.getvalue())); continue
        small.save(b, "ICO", sizes=[(n, n)], bitmap_format="bmp"); raw = b.getvalue()
        dib = raw[struct.unpack_from("<I", raw, 18)[0]:]
        full = 40 + n * n * 4 + (n + 31) // 32 * 4 * n  # header, pixels, 1-bit mask (Pillow omits it)
        entries.append((n, dib.ljust(full, b"\0")))
    head, body, offset = struct.pack("<HHH", 0, 1, len(entries)), b"", 6 + 16 * len(entries)
    for n, data in entries:
        head += struct.pack("<BBBBHHII", n % 256, n % 256, 0, 0, 1, 32, len(data), offset + len(body)); body += data
    open("res/" + name, "wb").write(head + body)
all_ = {"app.ico": app(), "sheet.ico": tile("#16a34a", "sheet"), "doc.ico": tile("#4f6df5", "doc"), "slides.ico": tile("#ea7a17", "slides")}
for n, im in all_.items():
    save(im, n)
