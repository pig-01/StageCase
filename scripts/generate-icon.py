#!/usr/bin/env python3
"""產生 StageCase 應用程式圖示（多尺寸 PNG + Windows .ico）。

設計來源：src/StageCase.Gui/Assets/icon.svg（深藍舞台底座 + 勾選清單卡 + 播放鈕）。
二進位圖示不進 git 時，建置前執行此腳本即可產生（比照 scripts/download-fonts.sh）：
    python3 scripts/generate-icon.py
優先使用 Pillow 繪製；沒有 Pillow 時用純標準函式庫像素繪製。
"""
import math
import os
import struct
import zlib

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
ASSETS = os.path.join(ROOT, "src", "StageCase.Gui", "Assets")
SIZES = [16, 24, 32, 48, 64, 128, 256]

NAVY_TOP = (36, 54, 94)
NAVY_BOTTOM = (19, 30, 51)
ORANGE = (249, 115, 22)
WHITE = (255, 255, 255)
GREEN = (22, 163, 74)
GRAY = (148, 163, 184)
LIGHT = (203, 213, 225)
BLUE = (37, 99, 235)


def draw_with_pillow(size):
    from PIL import Image, ImageDraw

    ss = 4
    s = size * ss
    k = s / 256.0
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    # 深藍漸層圓角底座（逐行漸層 + 圓角遮罩）
    grad = Image.new("RGBA", (s, s))
    gd = ImageDraw.Draw(grad)
    for y in range(s):
        t = y / max(1, s - 1)
        gd.line([(0, y), (s, y)], fill=tuple(
            int(NAVY_TOP[i] + (NAVY_BOTTOM[i] - NAVY_TOP[i]) * t) for i in range(3)) + (255,))
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([8 * k, 8 * k, 248 * k, 248 * k], radius=52 * k, fill=255)
    img.paste(grad, (0, 0), mask)
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([8 * k, 8 * k, 248 * k, 248 * k], radius=52 * k, outline=ORANGE, width=max(1, int(6 * k)))
    # 清單卡 + 橘色標題列
    d.rounded_rectangle([62 * k, 42 * k, 180 * k, 214 * k], radius=14 * k, fill=WHITE)
    d.rounded_rectangle([62 * k, 42 * k, 180 * k, 78 * k], radius=14 * k, fill=ORANGE)
    d.rectangle([62 * k, 64 * k, 180 * k, 78 * k], fill=ORANGE)
    # 勾選 + 文字線
    for cy in (108, 148):
        d.line([(80 * k, cy * k), (92 * k, (cy + 12) * k), (112 * k, (cy - 12) * k)],
               fill=GREEN, width=max(1, int(11 * k)), joint="curve")
        d.line([(124 * k, cy * k), (164 * k, cy * k)], fill=GRAY, width=max(1, int(10 * k)))
    d.line([(80 * k, 188 * k), (140 * k, 188 * k)], fill=LIGHT, width=max(1, int(10 * k)))
    # 播放鈕
    d.ellipse([142 * k, 146 * k, 222 * k, 226 * k], fill=BLUE, outline=WHITE, width=max(1, int(7 * k)))
    d.polygon([(170 * k, 166 * k), (170 * k, 206 * k), (204 * k, 186 * k)], fill=WHITE)
    return img.resize((size, size), Image.LANCZOS)


def _seg_dist(px, py, x1, y1, x2, y2):
    dx, dy = x2 - x1, y2 - y1
    t = max(0.0, min(1.0, ((px - x1) * dx + (py - y1) * dy) / (dx * dx + dy * dy)))
    return math.hypot(px - (x1 + t * dx), py - (y1 + t * dy))


def _in_rounded(x, y, x1, y1, x2, y2, r):
    cx = max(x1 + r, min(x, x2 - r))
    cy = max(y1 + r, min(y, y2 - r))
    return (x - cx) ** 2 + (y - cy) ** 2 <= r * r if (x < x1 + r or x > x2 - r or y < y1 + r or y > y2 - r) \
        else (x1 <= x <= x2 and y1 <= y <= y2)


def draw_pure(size):
    """純標準函式庫後備繪製，回傳 RGBA bytes。"""
    ss = 2
    s = size * ss
    rows = []
    for yy in range(s):
        row = bytearray()
        for xx in range(s):
            x, y = (xx + 0.5) * 256 / s, (yy + 0.5) * 256 / s
            r = g = b = a = 0
            if _in_rounded(x, y, 8, 8, 248, 248, 52):
                t = y / 256
                r, g, b, a = (int(NAVY_TOP[i] + (NAVY_BOTTOM[i] - NAVY_TOP[i]) * t) for i in range(3)), 255
                r, g, b = r[0], r[1], r[2]
                if not _in_rounded(x, y, 14, 14, 242, 242, 47):
                    r, g, b = ORANGE
            if _in_rounded(x, y, 62, 42, 180, 214, 14):
                r, g, b, a = (*WHITE, 255)
                if y < 78:
                    r, g, b = ORANGE
            for cy in (108, 148):
                if min(_seg_dist(x, y, 80, cy, 92, cy + 12), _seg_dist(x, y, 92, cy + 12, 112, cy - 12)) <= 5.5:
                    r, g, b, a = (*GREEN, 255)
                if _seg_dist(x, y, 124, cy, 164, cy) <= 5:
                    r, g, b, a = (*GRAY, 255)
            if _seg_dist(x, y, 80, 188, 140, 188) <= 5:
                r, g, b, a = (*LIGHT, 255)
            dist = math.hypot(x - 182, y - 186)
            if dist <= 40:
                r, g, b, a = (*(WHITE if dist > 33 else BLUE), 255)
                # 播放三角形（重心座標）
                (ax, ay), (bx, by), (cx2, cy2) = (170, 166), (170, 206), (204, 186)
                den = (by - cy2) * (ax - cx2) + (cx2 - bx) * (ay - cy2)
                w1 = ((by - cy2) * (x - cx2) + (cx2 - bx) * (y - cy2)) / den
                w2 = ((cy2 - ay) * (x - cx2) + (ax - cx2) * (y - cy2)) / den
                if w1 >= 0 and w2 >= 0 and w1 + w2 <= 1:
                    r, g, b = WHITE
            row += bytes((r, g, b, a))
        rows.append(bytes(row))
    # 盒式縮小 ss 倍
    out = bytearray()
    for y in range(size):
        for x in range(size):
            acc = [0, 0, 0, 0]
            for dy in range(ss):
                for dx in range(ss):
                    i = ((y * ss + dy) * s + x * ss + dx) * 4
                    px = rows[y * ss + dy][(x * ss + dx) * 4:(x * ss + dx) * 4 + 4]
                    for c in range(4):
                        acc[c] += px[c]
            out += bytes(v // (ss * ss) for v in acc)
    return bytes(out)


def png_bytes(size, rgba):
    def chunk(tag, data):
        c = struct.pack(">I", len(data)) + tag + data
        return c + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    raw = b"".join(b"\x00" + rgba[y * size * 4:(y + 1) * size * 4] for y in range(size))
    return (b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9))
            + chunk(b"IEND", b""))


def main():
    os.makedirs(ASSETS, exist_ok=True)
    try:
        import PIL  # noqa: F401
        use_pillow = True
    except ImportError:
        use_pillow = False
    pngs = {}
    for size in SIZES:
        if use_pillow:
            import io
            buf = io.BytesIO()
            draw_with_pillow(size).save(buf, "PNG")
            pngs[size] = buf.getvalue()
        else:
            pngs[size] = png_bytes(size, draw_pure(size))
        path = os.path.join(ASSETS, f"stagecase-{size}.png")
        with open(path, "wb") as f:
            f.write(pngs[size])
        print(f"{path} {len(pngs[size])} bytes")
    # .ico：多尺寸 PNG 內嵌
    header = struct.pack("<HHH", 0, 1, len(SIZES))
    offset = 6 + 16 * len(SIZES)
    entries, blobs = b"", b""
    for size in SIZES:
        data = pngs[size]
        entries += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), offset)
        blobs += data
        offset += len(data)
    ico_path = os.path.join(ASSETS, "stagecase.ico")
    with open(ico_path, "wb") as f:
        f.write(header + entries + blobs)
    print(f"{ico_path} {6 + len(entries) + len(blobs)} bytes (pillow={use_pillow})")


if __name__ == "__main__":
    main()
