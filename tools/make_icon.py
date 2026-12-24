"""生成应用图标（app.ico、logo.png、logo-512.png），需要 Pillow。

图形：靛蓝到青色的圆角方块上，一条起伏的线逐渐归于平稳，对应“归常”——从异常回到正常。
用法：python make_icon.py 输出目录
"""
import math
import sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

OUT = Path(sys.argv[1] if len(sys.argv) > 1 else ".")
S = 1024   # 母版画布
K = 2      # 线条超采样
STOPS = (79, 70, 229), (59, 130, 246), (6, 182, 212)


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))


def gradient():
    n = 256
    g = Image.new("RGB", (n, n))
    px = g.load()
    for y in range(n):
        for x in range(n):
            t = (x * 0.55 + y * 0.45) / n
            px[x, y] = lerp(STOPS[0], STOPS[1], t / 0.55) if t < 0.55 else lerp(STOPS[1], STOPS[2], (t - 0.55) / 0.45)
    return g.resize((S, S), Image.BICUBIC).convert("RGBA")


def squircle(pad):
    n, r = 5.0, (S / 2 - pad) * K
    pts = []
    for i in range(1440):
        t = 2 * math.pi * i / 1440
        c, s = math.cos(t), math.sin(t)
        pts.append((S * K / 2 + r * math.copysign(abs(c) ** (2 / n), c), S * K / 2 + r * math.copysign(abs(s) ** (2 / n), s)))
    m = Image.new("L", (S * K, S * K), 0)
    ImageDraw.Draw(m).polygon(pts, fill=255)
    return m.resize((S, S), Image.LANCZOS)


def wave(x0, x1, height, damping, cycles, settle, width):
    """衰减振荡曲线，返回灰度蒙版；从 settle 处开始压平，末端是水平直线。竖直方向按实际高度居中。"""
    n = 1200

    def y_at(t):
        k = min(1, max(0, (t - settle) / (0.94 - settle)))
        return -math.exp(-damping * t) * math.sin(2 * math.pi * cycles * t) * (1 - k * k * (3 - 2 * k))

    ys = [y_at(i / n) for i in range(n + 1)]
    top, bottom = min(ys), max(ys)
    scale = height / (bottom - top)
    mid = 512 - (top + bottom) / 2 * scale
    w = width * K
    m = Image.new("L", (S * K, S * K), 0)
    d = ImageDraw.Draw(m)
    for i, y in enumerate(ys):   # 用密集的圆点描线，拐弯处没有折线接缝
        px, py = (x0 + (x1 - x0) * i / n) * K, (mid + y * scale) * K
        d.ellipse((px - w / 2, py - w / 2, px + w / 2, py + w / 2), fill=255)
    return m.resize((S, S), Image.LANCZOS)


def fade(start):
    """线条左端（异常）略淡，向右（正常）变实。"""
    g = Image.new("L", (S, 1))
    for x in range(S):
        t = min(1, max(0, (x - 180) / 420))
        g.putpixel((x, 0), int(255 * (start + (1 - start) * t)))
    return g.resize((S, S))


def build(size):
    small = size <= 32
    pad = 0 if small else S * 0.03
    mask = squircle(pad)
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    if not small:
        shadow = Image.new("RGBA", (S, S), (30, 27, 75, 0))
        shadow.putalpha(mask.filter(ImageFilter.GaussianBlur(S * 0.014)).point(lambda v: int(v * 0.30)))
        img.alpha_composite(shadow, (0, int(S * 0.010)))
    tile = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    tile.paste(gradient(), (0, 0), mask)
    img.alpha_composite(tile)

    if small:   # 托盘尺寸：波形更简单、线更粗、不做渐隐
        line = wave(166, 858, 470, 3.4, 1.62, 0.50, 116 if size > 20 else 132)
    else:
        line = wave(176, 848, 430, 3.6, 1.95, 0.52, 76)
        soft = Image.new("RGBA", (S, S), (30, 27, 75, 0))
        soft.putalpha(line.filter(ImageFilter.GaussianBlur(S * 0.016)).point(lambda v: int(v * 0.26)))
        img.alpha_composite(soft, (0, int(S * 0.014)))
        line = Image.composite(line, Image.new("L", (S, S), 0), fade(0.62))
    white = Image.new("RGBA", (S, S), (255, 255, 255, 0))
    white.putalpha(line)
    img.alpha_composite(white)
    return img


OUT.mkdir(parents=True, exist_ok=True)
sizes = [256, 128, 64, 48, 40, 32, 24, 20, 16]
frames = [build(s).resize((s, s), Image.LANCZOS) for s in sizes]
frames[0].save(OUT / "app.ico", format="ICO", sizes=[(s, s) for s in sizes], append_images=frames[1:])
build(512).resize((256, 256), Image.LANCZOS).save(OUT / "logo.png")
build(512).resize((512, 512), Image.LANCZOS).save(OUT / "logo-512.png")
print("ok", sizes)
