#!/usr/bin/env python3
"""生成银狼主题的 Windows 图标（多帧 ICO）。

源图：Mar-7th/StarRailRes 官方角色立绘裁切（1006 = 银狼）
输出：aether.ico（16/24/32/48/64/128/256）+ 预览 PNG
"""
import os
import sys

from PIL import Image, ImageDraw, ImageFilter

SRC = r"D:\deepseekproject\P1\build\icon-src\sw-char.png"
OUT_DIR = r"D:\deepseekproject\P1\build\icon-out"
SIZES = [16, 24, 32, 48, 64, 128, 256]
CANVAS = 1024

# 主题色（与 Aether 设计令牌一致）
PURPLE = (168, 85, 247)
DEEP_PURPLE = (109, 40, 217)
CYAN = (34, 211, 238)


def rounded_mask(size, radius):
    mask = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(mask)
    d.rounded_rectangle([0, 0, size - 1, size - 1], radius=radius, fill=255)
    return mask


def make_background(size):
    """紫→深紫对角渐变 + 圆角"""
    grad = Image.new("RGB", (size, size))
    px = grad.load()
    for y in range(size):
        for x in range(size):
            t = (x + y) / (2 * (size - 1))
            r = int(PURPLE[0] + (DEEP_PURPLE[0] - PURPLE[0]) * t)
            g = int(PURPLE[1] + (DEEP_PURPLE[1] - PURPLE[1]) * t)
            b = int(PURPLE[2] + (DEEP_PURPLE[2] - PURPLE[2]) * t)
            px[x, y] = (r, g, b)
    out = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    out.paste(grad, (0, 0), rounded_mask(size, int(size * 0.22)))
    return out


def build_master():
    base = Image.open(SRC).convert("RGBA")
    # 裁掉透明边，让主体尽量占满
    bbox = base.getbbox()
    if bbox:
        base = base.crop(bbox)

    canvas = make_background(CANVAS)

    # 头像占 84%，垂直略上移，底部被圆角底板裁掉
    target = int(CANVAS * 0.84)
    ratio = target / max(base.width, base.height)
    art = base.resize(
        (max(1, int(base.width * ratio)), max(1, int(base.height * ratio))),
        Image.LANCZOS,
    )

    layer = Image.new("RGBA", (CANVAS, CANVAS), (0, 0, 0, 0))
    ax = (CANVAS - art.width) // 2
    ay = int(CANVAS * 0.10)
    layer.paste(art, (ax, ay), art)

    # 青色高光描边，提升小尺寸辨识度
    glow = Image.new("RGBA", (CANVAS, CANVAS), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gd.rounded_rectangle(
        [int(CANVAS * 0.02), int(CANVAS * 0.02), int(CANVAS * 0.98), int(CANVAS * 0.98)],
        radius=int(CANVAS * 0.21),
        outline=(*CYAN, 150),
        width=int(CANVAS * 0.018),
    )
    glow = glow.filter(ImageFilter.GaussianBlur(CANVAS * 0.006))

    canvas.alpha_composite(layer)
    canvas.alpha_composite(glow)
    return canvas


def main():
    os.makedirs(OUT_DIR, exist_ok=True)
    master = build_master()
    master.save(os.path.join(OUT_DIR, "aether-master.png"))

    frames = [master.resize((s, s), Image.LANCZOS) for s in SIZES]
    ico_path = os.path.join(OUT_DIR, "aether.ico")
    frames[-1].save(
        ico_path,
        format="ICO",
        sizes=[(s, s) for s in SIZES],
        append_images=frames[:-1],
    )
    print(f"ico: {ico_path}  {os.path.getsize(ico_path) / 1024:.1f} KB")

    # 预览：各尺寸并排（放大 4 倍便于肉眼检查）
    pad = 16
    scale = 4
    width = sum(s * scale for s in SIZES) + pad * (len(SIZES) + 1)
    height = max(SIZES) * scale + pad * 2
    sheet = Image.new("RGBA", (width, height), (10, 10, 16, 255))
    x = pad
    for s, fr in zip(SIZES, frames):
        big = fr.resize((s * scale, s * scale), Image.NEAREST)
        sheet.alpha_composite(big, (x, (height - big.height) // 2))
        x += s * scale + pad
    sheet.save(os.path.join(OUT_DIR, "aether-preview.png"))
    print("preview written")
    return 0


if __name__ == "__main__":
    sys.exit(main())
