"""Writes a small Blu-ray style (PGS) subtitle file, since ffmpeg cannot make one."""
import struct, sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

CUES = [(1, 3, "Hello there!"), (4, 9, "- I'll fill the whole screen.\n- Who asked you to?"), (10, 12, "[MUSIC PLAYING]")]
W, H = 1920, 1080
font = ImageFont.truetype(str(Path(__file__).parent / "../Core/RobotoFlex.ttf"), 60)


def segment(t, kind, data):
    return b"PG" + struct.pack(">IIBH", int(t * 90000), 0, kind, len(data)) + data


def rle(row):
    out, i = bytearray(), 0
    while i < len(row):
        n = 1
        while i + n < len(row) and row[i + n] == row[i] and n < 16383: n += 1
        c = row[i]
        if n < 3 and c: out += bytes([c]) * n
        else:
            flag = 0x80 if c else 0
            out += bytes([0, flag | n]) if n < 64 else bytes([0, flag | 0x40 | n >> 8, n & 255])
            if c: out.append(c)
        i += n
    return bytes(out + b"\0\0")


def picture(text):
    """0 is clear, 1 to 15 run from black outline to white letter."""
    probe = ImageDraw.Draw(Image.new("L", (1, 1)))
    x0, y0, x1, y1 = probe.multiline_textbbox((0, 0), text, font=font, stroke_width=4, align="center")
    size, at = (int(x1 - x0) + 4, int(y1 - y0) + 4), (2 - x0, 2 - y0)
    edge, fill = Image.new("L", size), Image.new("L", size)
    ImageDraw.Draw(edge).multiline_text(at, text, 255, font=font, stroke_width=4, align="center")
    ImageDraw.Draw(fill).multiline_text(at, text, 255, font=font, align="center")
    return size, bytes(0 if e < 128 else 1 + f * 14 // 255 for e, f in zip(edge.tobytes(), fill.tobytes()))


out = b""
for n, (start, end, text) in enumerate(CUES):
    (w, h), px = picture(text)
    data = b"".join(rle(px[y * w:y * w + w]) for y in range(h))
    out += segment(start, 0x16, struct.pack(">HHBHBBBB", W, H, 0x10, 2 * n, 0x80, 0, 0, 1) + struct.pack(">HBBHH", 0, 0, 0, (W - w) // 2, H - h - 60))
    out += segment(start, 0x17, struct.pack(">BBHHHH", 1, 0, (W - w) // 2, H - h - 60, w, h))
    out += segment(start, 0x14, bytes([0, 0]) + b"".join(bytes([i, 16 + (i - 1) * 219 // 14, 128, 128, 255]) for i in range(1, 16)))
    out += segment(start, 0x15, struct.pack(">HBB", 0, 0, 0xC0) + (len(data) + 4).to_bytes(3, "big") + struct.pack(">HH", w, h) + data)
    out += segment(start, 0x80, b"")
    out += segment(end, 0x16, struct.pack(">HHBHBBBB", W, H, 0x10, 2 * n + 1, 0, 0, 0, 0)) + segment(end, 0x80, b"")
Path(sys.argv[1]).write_bytes(out)
