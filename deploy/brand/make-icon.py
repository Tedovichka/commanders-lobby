#!/usr/bin/env python3
# The icon of Commanders Online: the two chevrons of the mark on a square of the ground color.
#   python3 make-icon.py   (needs Pillow)
# Writes CommandersOnline.ico for the Windows client, with the sizes that Windows picks from, and
# CommandersOnline.png, which the Linux client gives to the menu of the desktop.
import os
from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
ASSETS = os.path.join(HERE, "..", "..", "src", "Lobby.Client", "Assets")

GROUND = (0x0D, 0x10, 0x15, 255)
TEXT = (0xE9, 0xED, 0xF2, 255)
ACCENT = (0xF0, 0xA6, 0x41, 255)

SIZE = 256
SUPER = 4          # drawn this much bigger and scaled down, for smooth edges
BIG = SIZE * SUPER

image = Image.new("RGBA", (BIG, BIG), (0, 0, 0, 0))
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((0, 0, BIG - 1, BIG - 1), radius=int(BIG * 0.18), fill=GROUND)

# The mark is 44 units square at the sign-in, with the chevrons inside 6..38 across, 12..36 down:
# here it fills the icon with a margin, in the middle of its height, and a bit thicker, so that it
# stays clear at 16 pixels.
SCALE = BIG / 44 * 0.98
OFFSET_X = (BIG - 44 * SCALE) / 2
OFFSET_Y = (BIG - 44 * SCALE) / 2 - 2 * SCALE

def chevron(points, color, stroke):
    pts = [(OFFSET_X + x * SCALE, OFFSET_Y + y * SCALE) for x, y in points]
    draw.line(pts, fill=color, width=int(stroke * SCALE), joint="curve")

chevron([(6, 30), (22, 12), (38, 30)], ACCENT, 5)
chevron([(12, 36), (22, 25), (32, 36)], TEXT, 5)

icon = image.resize((SIZE, SIZE), Image.LANCZOS)
png = os.path.join(ASSETS, "CommandersOnline.png")
ico = os.path.join(ASSETS, "CommandersOnline.ico")
icon.save(png)
icon.save(ico, sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
print(png, ico)
