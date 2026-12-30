"""Draws the app and file-type icons for Windows and macOS. Run from the repository root."""
import io, math
from PIL import Image, ImageDraw
S = 1024
def canvas():
    im = Image.new("RGBA", (S, S), (0, 0, 0, 0)); return im, ImageDraw.Draw(im)
def app():
    """The app mark: a page with an arrow leaving it. Keep in sync with Canvas.Mark in windows/Sources/Ui.cs."""
    im, d = canvas(); u = S / 64; W, K, w = "#f5f6f8", "#17181b", 6
    d.rounded_rectangle((0, 0, S - 1, S - 1), 20 * u, fill=W)
    def dot(x, y): d.ellipse(((x - w / 2) * u, (y - w / 2) * u, (x + w / 2) * u, (y + w / 2) * u), fill=K)
    def line(*points):
        for (x0, y0), (x1, y1) in zip(points, points[1:]):
            for i in range(401): dot(x0 + (x1 - x0) * i / 400, y0 + (y1 - y0) * i / 400)
    def corner(cx, cy, start):
        for i in range(361): a = math.radians(start + i / 4); dot(cx + 5 * math.cos(a), cy + 5 * math.sin(a))
    line((30, 19), (21, 19)); corner(21, 24, 180); line((16, 24), (16, 43)); corner(21, 43, 90)
    line((21, 48), (40, 48)); corner(40, 43, 0); line((45, 43), (45, 34))
    line((31, 33), (49, 15)); line((39, 15), (49, 15), (49, 25))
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
    open("windows/Resources/" + name, "wb").write(head + body)
all_ = {"app.ico": app(), "sheet.ico": tile("#16a34a", "sheet"), "doc.ico": tile("#4f6df5", "doc"), "slides.ico": tile("#ea7a17", "slides")}
for n, im in all_.items():
    save(im, n)

# macOS: the same pictures as .icns. The app icon follows Apple's grid, an 824 px tile with rounder corners in 1024 px.
def mac(im):
    tile = im.resize((824, 824), Image.LANCZOS)
    shape = Image.new("L", (824 * 4, 824 * 4)); ImageDraw.Draw(shape).rounded_rectangle((0, 0, 824 * 4 - 1, 824 * 4 - 1), 185 * 4, fill=255)
    icon = Image.new("RGBA", (S, S), (0, 0, 0, 0)); full = Image.new("RGBA", tile.size, "#f5f6f8"); full.alpha_composite(tile)
    icon.paste(full, (100, 100), shape.resize(tile.size, Image.LANCZOS))
    return icon
mac(all_["app.ico"]).save("macos/Resources/AppIcon.icns")
all_["app.ico"].save("macos/Resources/mark.icns")
for name in ("sheet", "doc", "slides"): all_[name + ".ico"].save(f"macos/Resources/{name}.icns")
