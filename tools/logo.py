from PIL import Image, ImageDraw, ImageFont, ImageFilter
S = 2
W, H = 1280 * S, 720 * S
img = Image.new("RGBA", (W, H), (0, 0, 0, 255))
d = ImageDraw.Draw(img)
# background: deep navy to near-black vertical gradient
for y in range(H):
    t = y / H
    c = (int(18 + 6 * (1 - t)), int(20 + 8 * (1 - t)), int(38 + 20 * (1 - t)))
    d.line([(0, y), (W, y)], fill=c)

# TV icon
cx, cy = W // 2, int(H * 0.40)
tw, th = 420 * S, 270 * S
x0, y0 = cx - tw // 2, cy - th // 2
# antennae
d.line([(cx, y0 - 10 * S), (cx - 95 * S, y0 - 110 * S)], fill=(235, 235, 240), width=16 * S)
d.line([(cx, y0 - 10 * S), (cx + 95 * S, y0 - 110 * S)], fill=(235, 235, 240), width=16 * S)
d.ellipse([cx - 22 * S, y0 - 36 * S, cx + 22 * S, y0 + 8 * S], fill=(235, 235, 240))
# body
d.rounded_rectangle([x0, y0, x0 + tw, y0 + th], radius=48 * S, fill=(235, 235, 240))
# screen
m = 26 * S
d.rounded_rectangle([x0 + m, y0 + m, x0 + tw - m, y0 + th - m], radius=30 * S, fill=(26, 28, 48))
# play triangle
ps = 70 * S
d.polygon([(cx - ps * 0.55, cy - ps), (cx - ps * 0.55, cy + ps), (cx + ps, cy)], fill=(235, 235, 240))
# stand
d.rounded_rectangle([cx - 110 * S, y0 + th + 14 * S, cx + 110 * S, y0 + th + 34 * S], radius=10 * S, fill=(235, 235, 240))
# LIVE badge
bw, bh = 170 * S, 64 * S
bx, by = x0 + tw - bw // 2 - 10 * S, y0 - bh // 2 + 10 * S
d.rounded_rectangle([bx, by, bx + bw, by + bh], radius=16 * S, fill=(230, 40, 50))
fb = ImageFont.truetype("/usr/share/fonts/opentype/inter/Inter-Bold.otf", 40 * S)
d.ellipse([bx + 20 * S, by + bh // 2 - 10 * S, bx + 40 * S, by + bh // 2 + 10 * S], fill=(255, 255, 255))
d.text((bx + 52 * S, by + bh // 2), "LIVE", font=fb, fill=(255, 255, 255), anchor="lm")
# title
ft = ImageFont.truetype("/usr/share/fonts/opentype/inter/InterDisplay-Bold.otf", 96 * S)
d.text((cx, int(H * 0.82)), "BBC Live TV", font=ft, fill=(245, 245, 250), anchor="mm")
fs = ImageFont.truetype("/usr/share/fonts/opentype/inter/Inter-Medium.otf", 38 * S)
d.text((cx, int(H * 0.92)), "for Jellyfin Live TV", font=fs, fill=(150, 160, 200), anchor="mm")
img.resize((1280, 720), Image.LANCZOS).convert("RGB").save("images/logo.png", optimize=True)
