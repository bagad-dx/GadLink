from PIL import Image, ImageDraw
import math

S = 1024
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

# Diagonal gradient teal -> blue -> indigo
grad = Image.new("RGB", (S, S))
px = grad.load()
stops = [(0.0, (13, 148, 136)), (0.55, (8, 145, 178)), (1.0, (37, 99, 235))]
for y in range(S):
    for x in range(0, S, 4):
        t = (x + y) / (2 * S)
        for i in range(len(stops) - 1):
            t0, c0 = stops[i]; t1, c1 = stops[i + 1]
            if t0 <= t <= t1:
                f = (t - t0) / (t1 - t0)
                c = tuple(int(c0[j] + (c1[j] - c0[j]) * f) for j in range(3))
                break
        for dx in range(4):
            if x + dx < S:
                px[x + dx, y] = c
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle([8, 8, S - 8, S - 8], radius=225, fill=255)
img.paste(grad, (0, 0), mask)

d = ImageDraw.Draw(img)
white = (255, 255, 255, 255)

# Left screen (outline) and right screen (filled)
d.rounded_rectangle([130, 360, 445, 665], radius=42, outline=white, width=46)
d.rounded_rectangle([580, 360, 895, 665], radius=42, fill=white)
d.rounded_rectangle([632, 412, 843, 613], radius=26, fill=(13, 148, 136, 255))
# Stands
d.line([287, 690, 287, 760], fill=white, width=42)
d.line([200, 770, 375, 770], fill=white, width=42)
d.line([737, 690, 737, 760], fill=white, width=42)
d.line([650, 770, 825, 770], fill=white, width=42)

# Crossing arc with arrowhead (the "leap" between screens)
d.arc([235, 120, 790, 560], start=180, end=352, fill=white, width=48)
# Arrowhead at arc end (right side, pointing right-down)
ax, ay = 782, 300
d.polygon([(ax + 78, ay + 62), (ax - 62, ay + 52), (ax - 8, ay - 78)], fill=white)
# Cursor dot on the right screen
d.ellipse([700, 475, 775, 550], fill=white)

img.save("/home/hatch/workspace/gadlink/src/GadLink.App/assets/gadlink-logo.png")
img.save("/home/hatch/workspace/gadlink/src/GadLink.App/assets/gadlink.ico",
         sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
img.resize((256, 256), Image.LANCZOS).save("/home/hatch/workspace/gadlink/design/logo-preview.png")
print("logo done")
