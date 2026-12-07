#!/usr/bin/env python3
# The picture that the game window shows while the game loads, before the lobby appears in it:
# the mark of the lobby and the name, in the colors and the font of the lobby client.
#   python3 make-splash.py   (needs Pillow; writes CommandersOnline.bmp next to this script)
# The game draws it in the middle of a window in the color of the ground, scaled to the window:
# it is twice the size it has on a screen 1080 pixels high, to stay sharp on bigger ones.
# A BMP, because the game loads it with LoadImage before anything else of it runs.
import os
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
FONTS = os.path.join(HERE, "..", "..", "src", "Lobby.Client", "Assets", "Fonts")

GROUND = (0x0D, 0x10, 0x15)
TEXT = (0xE9, 0xED, 0xF2)
ACCENT = (0xF0, 0xA6, 0x41)
FAINT = (0x8A, 0x95, 0xA3)

SCALE = 2          # twice the size on a 1080 screen
SUPER = 4          # drawn this much bigger and scaled down, for smooth edges
UNIT = SCALE * SUPER

def font(name, size):
    return ImageFont.truetype(os.path.join(FONTS, name), size * UNIT)

name_font = font("PlexCondensed/IBMPlexSansCondensed-Bold.ttf", 72)
site_font = font("PlexCondensed/IBMPlexSansCondensed-SemiBold.ttf", 24)

def spaced_width(text, f, spacing):
    return sum(f.getlength(c) for c in text) + spacing * (len(text) - 1)

def draw_spaced(draw, x, y, text, f, spacing, fill):
    for c in text:
        draw.text((x, y), c, font=f, fill=fill)
        x += f.getlength(c) + spacing
    return x

# The mark: the two chevrons of the lobby, 44 units square at the sign-in, here 3.3 times that.
MARK = 3.3
mark_size = 44 * MARK
name_spacing = 0.10 * 72 * UNIT
site_spacing = 0.18 * 24 * UNIT
words = [("COMMANDERS", TEXT), ("ONLINE", ACCENT)]
gap_word = 0.32 * 72 * UNIT
name_width = sum(spaced_width(w, name_font, name_spacing) for w, _ in words) + gap_word
site = "COMMANDERS-ONLINE.NET"
site_width = spaced_width(site, site_font, site_spacing)

gap = 40 * UNIT
pad = 24 * UNIT
width = int(pad * 2 + mark_size * UNIT + gap + max(name_width, site_width))
height = int(pad * 2 + mark_size * UNIT)
image = Image.new("RGB", (width, height), GROUND)
draw = ImageDraw.Draw(image)

def chevron(points, color, stroke):
    pts = [(pad + x * MARK * UNIT, pad + y * MARK * UNIT) for x, y in points]
    draw.line(pts, fill=color, width=int(stroke * MARK * UNIT), joint="curve")

chevron([(6, 30), (22, 12), (38, 30)], ACCENT, 4)
chevron([(12, 36), (22, 25), (32, 36)], TEXT, 4)

# The name in the middle of the mark's height, the address of the site under it.
left = pad + mark_size * UNIT + gap
ascent, descent = name_font.getmetrics()
site_ascent, site_descent = site_font.getmetrics()
block = ascent + 14 * UNIT + site_ascent
top = pad + (mark_size * UNIT - block) / 2 - 6 * UNIT
x = left
for i, (word, color) in enumerate(words):
    if i > 0:
        x += gap_word
    x = draw_spaced(draw, x, top, word, name_font, name_spacing, color) - name_spacing
draw_spaced(draw, left + 4 * UNIT, top + ascent + 14 * UNIT, site, site_font, site_spacing, FAINT)

image = image.resize((width // SUPER, height // SUPER), Image.LANCZOS)
out = os.path.join(HERE, "CommandersOnline.bmp")
image.save(out)
print(out, image.size)
