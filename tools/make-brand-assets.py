# -*- coding: utf-8 -*-
"""
银狼 · 以太工坊 —— 品牌位图生成

从 build/brand-src/ 下的原图生成界面用的衍生位图，输出到
src/Aether.Shell/Assets/brand/，由 Aether.Shell.csproj 以 Resource 打包进 exe。

为什么要有这个脚本，而不是手工存几张图：
  1. 可复现 —— 换一张原图，重跑一遍，所有衍生图一起更新，不会漏
  2. 体积可控 —— 硬约束是「单张 ≤ 300 KB」，靠脚本统一压，不靠手感
  3. 裁切可调 —— 每个用途的取景框写死在下面的 SPECS 里，改一处就够

硬约束（docs/12 §2.4 / §7）：
  · 单张位图 ≤ 300 KB
  · 开屏图不超过 1920×1080
  · 必须能被打包成 Resource（PNG，无外部依赖）
  · Win7 + 4 GB RAM + 核显：解码开销要小，所以尺寸按用途给，不搞一刀切

用法：
    python tools/make-brand-assets.py
    python tools/make-brand-assets.py --dry-run     # 只报尺寸不写盘
"""

import argparse
import os
import sys

from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC_DIR = os.path.join(ROOT, "build", "brand-src")
OUT_DIR = os.path.join(ROOT, "src", "Aether.Shell", "Assets", "brand")

MAX_BYTES = 300 * 1024

# ---------------------------------------------------------------------------
# 取景与目标尺寸
#
# box 用「相对裁切框」表示：(left, top, right, bottom)，取值 0..1，
# 相对于原图去掉透明边距之后的实际内容框。None 表示用整个内容框。
#
# 这样换原图（哪怕分辨率不同）也不用重新量像素。
# ---------------------------------------------------------------------------
SPECS = [
    # 开屏主图：正面半身，竖构图，给启动动画用。
    #
    # 尺寸 460×592 是实测出来的临界点，不是拍脑袋：
    #   560 宽 → 369 KB   （超 300 KB，会被兜底量化成 255 色，头发出现色阶断层）
    #   480 宽 → 292 KB   （贴着上限，Pillow 版本一变就可能越界）
    #   460 宽 → 274 KB   （留 33 KB 余量，选这个）
    # 开屏窗口本身按 480×640 设计，460 宽由 WPF 的 Uniform 拉伸补足，肉眼无差。
    #
    # box 取 0..1 全内容框：源图 R5 的肩膀本来就画到图片边缘，
    # 早先收窄到 0.02..0.99 反而把左右毛领各切掉 20px。
    dict(name="splash.png",       src="sw-r5-previews.png", box=(0.0, 0.0, 1.0, 1.0),
         size=(460, 592),  desc="开屏动画主图（正面半身）"),

    # 导航栏 logo：取整个头部（狼耳 → 护目镜 → 眼睛 → 泡泡糖 → 下巴），方形画布居中。
    # box 上边取 0.00（狼耳尖就是内容框顶），下边 0.67 要盖住下巴，否则 128px 下会切到脖子。
    dict(name="logo-nav.png",     src="sw-r5-previews.png", box=(0.13, 0.00, 0.87, 0.67),
         size=(128, 128),  square=True, desc="导航栏 logo（头部方形）"),

    # 空状态插图：列表为空 / 断网时显示，尺寸适中不喧宾夺主。
    dict(name="empty-state.png",  src="sw-r5-previews.png", box=(0.10, 0.03, 0.92, 0.80),
         size=(360, 360),  desc="空状态插图"),

    # 关于页立绘：竖版半身。压到 420×546 同理，避免被量化。
    dict(name="about-portrait.png", src="sw-r5-previews.png", box=(0.04, 0.00, 0.98, 0.96),
         size=(420, 546),  desc="关于页立绘"),

    # 等待态装饰：侧脸持设备那张，横构图，给「执行中」的角落用。
    dict(name="working-side.png", src="sw-r4-previews.png", box=(0.02, 0.06, 0.98, 0.92),
         size=(480, 420),  desc="执行中装饰（侧脸持设备）"),
]


def content_bbox(im):
    """返回不透明内容的外接框，去掉四周多余透明边距。"""
    bbox = im.getbbox()
    return bbox if bbox else (0, 0, im.width, im.height)


def crop_by_ratio(im, box):
    """按「内容框内的相对比例」裁切。"""
    cl, ct, cr, cb = content_bbox(im)
    cw, ch = cr - cl, cb - ct
    l = cl + int(cw * box[0])
    t = ct + int(ch * box[1])
    r = cl + int(cw * box[2])
    b = ct + int(ch * box[3])
    return im.crop((max(0, l), max(0, t), min(im.width, r), min(im.height, b)))


def fit_into(im, size):
    """等比缩放塞进 size 框，不拉伸。"""
    w, h = size
    scale = min(w / im.width, h / im.height)
    nw, nh = max(1, int(im.width * scale)), max(1, int(im.height * scale))
    return im.resize((nw, nh), Image.LANCZOS)


def save_png(im, path):
    """
    写 PNG。优先级：24 位无损 > 256 色抖动量化。

    量化是**兜底**，不是常规路径 —— 一旦走到量化，头发和外套会出现色阶断层
    （W2b 素材审查实测过：662×900 的 RGBA 被量化成 255 色后肉眼可见色块）。
    正确做法是把目标尺寸压到「24 位也塞得进 300 KB」，而不是靠降色深硬塞。
    真走到兜底时开抖动，让断层变成噪点，观感比硬色块好。
    """
    os.makedirs(os.path.dirname(path), exist_ok=True)

    im.save(path, "PNG", optimize=True, compress_level=9)
    if os.path.getsize(path) <= MAX_BYTES:
        return os.path.getsize(path)

    # 兜底：256 色 + Floyd-Steinberg 抖动，尽量掩盖断层
    quant = im.quantize(colors=256, method=Image.FASTOCTREE, dither=Image.FLOYDSTEINBERG)
    quant.save(path, "PNG", optimize=True, compress_level=9)
    if os.path.getsize(path) <= MAX_BYTES:
        return os.path.getsize(path)

    # 还超：降到 128 色
    quant = im.quantize(colors=128, method=Image.FASTOCTREE, dither=Image.FLOYDSTEINBERG)
    quant.save(path, "PNG", optimize=True, compress_level=9)
    return os.path.getsize(path)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dry-run", action="store_true", help="只报尺寸，不写盘")
    args = ap.parse_args()

    if not os.path.isdir(SRC_DIR):
        print(f"原图目录不存在：{SRC_DIR}")
        print("先下载原图到 build/brand-src/ 再跑。")
        return 1

    cache = {}
    failures = []
    rows = []

    for spec in SPECS:
        src_path = os.path.join(SRC_DIR, spec["src"])
        if not os.path.isfile(src_path):
            failures.append(f"{spec['name']}: 缺原图 {spec['src']}")
            continue

        if src_path not in cache:
            cache[src_path] = Image.open(src_path).convert("RGBA")
        src = cache[src_path]

        piece = crop_by_ratio(src, spec["box"])
        piece = fit_into(piece, spec["size"])

        # 需要方形画布的（导航 logo 这类）：内容等比缩进，居中贴到透明画布上，
        # 不做拉伸，也不裁掉脸。
        if spec.get("square"):
            canvas = Image.new("RGBA", spec["size"], (0, 0, 0, 0))
            canvas.paste(piece,
                         ((spec["size"][0] - piece.width) // 2,
                          (spec["size"][1] - piece.height) // 2),
                         piece)
            piece = canvas

        out_path = os.path.join(OUT_DIR, spec["name"])
        if args.dry_run:
            rows.append((spec["name"], piece.size, None, "-", spec["desc"]))
            continue

        nbytes = save_png(piece, out_path)

        # 回读检查：mode 变成 P 说明触发了降色深兜底，必须显式报出来。
        # 静默量化过一批图，是靠素材审查才发现头发有断层的。
        back = Image.open(out_path)
        colors = len(back.convert("RGB").getcolors(maxcolors=1 << 24) or [])
        depth = f"{back.mode}/{colors}色"
        flag = ""
        if nbytes > MAX_BYTES:
            flag = "  ⚠ 超限"
        elif back.mode == "P":
            flag = "  ⚠ 已量化"
        rows.append((spec["name"], piece.size, nbytes, depth, spec["desc"] + flag))

    print()
    print(f"{'文件':<22}{'尺寸':<13}{'体积':<11}{'色深':<18}说明")
    print("-" * 92)
    for name, size, nbytes, depth, desc in rows:
        vol = "—" if nbytes is None else f"{nbytes / 1024:.1f} KB"
        print(f"{name:<22}{size[0]}×{size[1]:<8}{vol:<11}{depth:<18}{desc}")

    if failures:
        print()
        for f in failures:
            print("✘ " + f)
        return 1

    if not args.dry_run:
        print()
        print(f"输出目录：{OUT_DIR}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
