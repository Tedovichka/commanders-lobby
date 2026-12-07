"""Pictures of maps without libraries: PNG for looking at a map, uncompressed TGA for the preview the game and the
lobby show next to a map (128x128, 32 bit, like the previews WorldBuilder writes)."""

import math
import struct
import zlib

MAP_HEIGHT_SCALE = 10.0 / 16.0


def write_png(path, width, height, rgb):
    """rgb: width*height*3 bytes, rows from the top."""
    raw = bytearray()
    stride = width * 3
    for y in range(height):
        raw.append(0)
        raw += rgb[y * stride:(y + 1) * stride]

    def chunk(tag, data):
        c = struct.pack('>I', len(data)) + tag + data
        return c + struct.pack('>I', zlib.crc32(tag + data) & 0xffffffff)
    png = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0))
    png += chunk(b'IDAT', zlib.compress(bytes(raw), 9)) + chunk(b'IEND', b'')
    with open(path, 'wb') as f:
        f.write(png)


def write_tga(path, width, height, rgb):
    """An uncompressed 32 bit TGA, rows from the bottom (descriptor 8: eight alpha bits)."""
    out = bytearray(struct.pack('<BBBHHBHHHHBB', 0, 0, 2, 0, 0, 0, 0, 0, width, height, 32, 8))
    for y in range(height - 1, -1, -1):
        for x in range(width):
            o = (y * width + x) * 3
            r, g, b = rgb[o], rgb[o + 1], rgb[o + 2]
            out += bytes((b, g, r, 255))
    with open(path, 'wb') as f:
        f.write(out)


def terrain_colors(heights, width, height, water_z, classes_rgb=None, cls=None):
    """Colors of the samples of a height map, rows from the top: water by depth, land by height and slope."""
    rgb = bytearray(width * height * 3)
    for y in range(height):
        row = (height - 1 - y) * width
        for x in range(width):
            h = heights[y * width + x]
            z = h * MAP_HEIGHT_SCALE
            if z < water_z:
                depth = water_z - z
                c = (18, 52 + int(min(30, depth)), 110 + int(min(60, depth * 2)))
            else:
                hx = heights[y * width + min(width - 1, x + 1)] - heights[y * width + max(0, x - 1)]
                hy = heights[min(height - 1, y + 1) * width + x] - heights[max(0, y - 1) * width + x]
                shade = max(0.55, min(1.25, 1.0 - (hx - hy) * 0.03))
                if classes_rgb and cls is not None:
                    base = classes_rgb[cls[y * width + x]]
                else:
                    base = (150 + min(60, h // 2), 140 + min(60, h // 2), 100 + min(40, h // 3))
                c = tuple(max(0, min(255, int(v * shade))) for v in base)
            o = (row + x) * 3
            rgb[o:o + 3] = bytes(c)
    return rgb


def downscale(rgb, width, height, size):
    """A square size x size picture of the whole map, averaged."""
    out = bytearray(size * size * 3)
    for ty in range(size):
        y0, y1 = ty * height // size, max(ty * height // size + 1, (ty + 1) * height // size)
        for tx in range(size):
            x0, x1 = tx * width // size, max(tx * width // size + 1, (tx + 1) * width // size)
            acc = [0, 0, 0]
            n = 0
            for y in range(y0, y1):
                for x in range(x0, x1):
                    o = (y * width + x) * 3
                    acc[0] += rgb[o]
                    acc[1] += rgb[o + 1]
                    acc[2] += rgb[o + 2]
                    n += 1
            o = (ty * size + tx) * 3
            out[o:o + 3] = bytes(v // n for v in acc)
    return out


def dot(rgb, width, height, x, y, radius, color):
    for j in range(int(y - radius) - 1, int(y + radius) + 2):
        for i in range(int(x - radius) - 1, int(x + radius) + 2):
            if 0 <= i < width and 0 <= j < height and (i - x) ** 2 + (j - y) ** 2 <= radius * radius:
                o = (j * width + i) * 3
                rgb[o:o + 3] = bytes(color)


def ring(rgb, width, height, x, y, radius, color):
    for k in range(int(2 * math.pi * radius) + 8):
        a = 2 * math.pi * k / (2 * math.pi * radius + 8)
        i, j = int(round(x + radius * math.cos(a))), int(round(y + radius * math.sin(a)))
        if 0 <= i < width and 0 <= j < height:
            o = (j * width + i) * 3
            rgb[o:o + 3] = bytes(color)
