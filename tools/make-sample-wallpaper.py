"""生成示例壁纸（16:9 / 3840x2160），用于验证裁切与预览，不包含任何个人素材。"""

import os

from PIL import Image, ImageDraw, ImageFilter

W, H = 3840, 2160
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "samples", "sample-wallpaper-16x9.png")


def lerp(a, b, t):
    return int(round(a + (b - a) * t))


base = Image.new("RGB", (W, H))
draw = ImageDraw.Draw(base)
for y in range(H):
    t = y / (H - 1)
    draw.line([(0, y), (W, y)], fill=(lerp(9, 26, t), lerp(20, 50, t), lerp(46, 92, t)))

glow = Image.new("RGB", (W, H), (0, 0, 0))
g = ImageDraw.Draw(glow)
g.ellipse([W * 0.48, H * 0.10, W * 1.02, H * 0.92], fill=(64, 122, 240))
g.ellipse([-W * 0.10, H * 0.38, W * 0.52, H * 1.10], fill=(132, 62, 210))
g.ellipse([W * 0.18, H * 0.55, W * 0.62, H * 0.95], fill=(24, 176, 168))
glow = glow.filter(ImageFilter.GaussianBlur(300))

image = Image.blend(base, glow, 0.55)

rings = Image.new("RGBA", (W, H), (0, 0, 0, 0))
r = ImageDraw.Draw(rings)
cx, cy = int(W * 0.72), int(H * 0.44)
for i, radius in enumerate(range(180, 1500, 110)):
    alpha = max(12, 60 - i * 4)
    r.ellipse([cx - radius, cy - radius, cx + radius, cy + radius], outline=(220, 235, 255, alpha), width=3)
image = Image.alpha_composite(image.convert("RGBA"), rings)

grid = Image.new("RGBA", (W, H), (0, 0, 0, 0))
gd = ImageDraw.Draw(grid)
step = 120
for x in range(0, W, step):
    gd.line([(x, 0), (x, H)], fill=(255, 255, 255, 6))
for y in range(0, H, step):
    gd.line([(0, y), (W, y)], fill=(255, 255, 255, 6))
# 边缘标尺：便于确认居中裁切后左右各被裁掉多少
gd.rectangle([0, 0, 70, H], fill=(255, 255, 255, 10))
gd.rectangle([W - 70, 0, W, H], fill=(255, 255, 255, 10))
image = Image.alpha_composite(image, grid)

label = Image.new("RGBA", (W, H), (0, 0, 0, 0))
ld = ImageDraw.Draw(label)
ld.text((72, H - 96), "SAMPLE 3840x2160 16:9", fill=(255, 255, 255, 110))
image = Image.alpha_composite(image, label)

image = image.convert("RGB")
os.makedirs(os.path.dirname(OUT), exist_ok=True)
image.save(OUT, "PNG", optimize=True)
print(OUT, os.path.getsize(OUT), "bytes")
