"""The ground of a map made from nothing: heights, water, cliffs and textures, in pure Python.

Positions are in cells of the playable area (a cell is 10 world units; (0, 0) is its lower left corner, as the
game's world coordinates divided by 10). The height map has a sample at every cell corner of the playable area and
of a border around it; a height is a byte, z = byte * 10 / 16 world units (MAP_HEIGHT_SCALE).

A layout carves its ground out of a starting height with shapes (Disc, Box, Capsule), from the first to the last:
every carve pulls the heights inside a shape to its height over the shape's soft edge. A linear edge as steep as
CLIFF_EDGE makes a wall that the game's pathfinder treats as a cliff; a ramp is a capsule whose height runs from one
end to the other. Water is a polygon with its surface height, as the game has it (PolygonTrigger with water set).

After the heights, every sample gets a texture class (a zone of the layout and its slope decide it), and the classes
blend where they meet (blendtiles.auto_blend). The cliff bits follow the heights as WorldBuilder sets them.
"""

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import blendtiles  # noqa: E402

XY = 10.0
HSCALE = 10.0 / 16.0
CLIFF_STEP = blendtiles.PATHFIND_CLIFF_SLOPE_LIMIT_F / HSCALE    # height steps across a cell that make a cliff


def smooth(t):
    if t <= 0.0:
        return 0.0
    if t >= 1.0:
        return 1.0
    return t * t * (3.0 - 2.0 * t)


def hash01(i, j, seed):
    v = (i * 73856093) ^ (j * 19349663) ^ (seed * 83492791)
    v = ((v ^ (v >> 13)) * 1274126177) & 0xffffffff
    v ^= v >> 16
    return (v & 0xffff) / 65535.0


class Noise:
    """Smooth value noise in 0..1 with features about `scale` cells apart; the same for the same seed."""

    def __init__(self, scale, seed):
        self.scale, self.seed = float(scale), seed
        self.cache = {}

    def lattice(self, i, j):
        key = (i, j)
        v = self.cache.get(key)
        if v is None:
            v = self.cache[key] = hash01(i, j, self.seed)
        return v

    def __call__(self, x, y):
        gx, gy = x / self.scale, y / self.scale
        i, j = math.floor(gx), math.floor(gy)
        fx, fy = gx - i, gy - j
        sx, sy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
        a, b = self.lattice(i, j), self.lattice(i + 1, j)
        c, d = self.lattice(i, j + 1), self.lattice(i + 1, j + 1)
        top = a + (b - a) * sx
        return top + (c + (d - c) * sx - top) * sy


# ---------------------------------------------------------------------- shapes: signed distances, negative inside
class Disc:
    def __init__(self, x, y, r):
        self.x, self.y, self.r = x, y, r
        self.bbox = (x - r, y - r, x + r, y + r)

    def sdf(self, x, y):
        return math.hypot(x - self.x, y - self.y) - self.r


class Blob:
    """A round shape whose radius changes with the direction: r + damp(angle) * the sum of a * cos(k * angle + phase)
    over (k, a, phase) waves. Its distance is the radial one, which never falls faster than a true distance: cliffs
    stay as steep."""

    def __init__(self, x, y, r, waves, damp=None):
        self.x, self.y, self.r, self.waves, self.damp = x, y, r, waves, damp
        reach = r + sum(abs(a) for _, a, _ in waves)
        self.bbox = (x - reach, y - reach, x + reach, y + reach)

    def radius(self, angle):
        v = sum(a * math.cos(k * angle + ph) for k, a, ph in self.waves)
        return self.r + (v if self.damp is None else v * self.damp(angle))

    def sdf(self, x, y):
        return math.hypot(x - self.x, y - self.y) - self.radius(math.atan2(y - self.y, x - self.x))


class Box:
    """A rectangle with rounded corners of radius r."""

    def __init__(self, x0, y0, x1, y1, r=0.0):
        self.cx, self.cy = (x0 + x1) / 2.0, (y0 + y1) / 2.0
        self.hx, self.hy = (x1 - x0) / 2.0 - r, (y1 - y0) / 2.0 - r
        self.r = r
        self.bbox = (min(x0, x1), min(y0, y1), max(x0, x1), max(y0, y1))

    def sdf(self, x, y):
        dx = abs(x - self.cx) - self.hx
        dy = abs(y - self.cy) - self.hy
        if dx > 0 or dy > 0:
            return math.hypot(max(dx, 0.0), max(dy, 0.0)) - self.r
        return max(dx, dy) - self.r


class Capsule:
    """The points within r of the segment a-b; along() is where a point lies along it, 0 at a and 1 at b."""

    def __init__(self, a, b, r):
        self.a, self.b, self.r = a, b, r
        self.dx, self.dy = b[0] - a[0], b[1] - a[1]
        self.l2 = self.dx * self.dx + self.dy * self.dy
        self.bbox = (min(a[0], b[0]) - r, min(a[1], b[1]) - r, max(a[0], b[0]) + r, max(a[1], b[1]) + r)

    def along(self, x, y):
        t = ((x - self.a[0]) * self.dx + (y - self.a[1]) * self.dy) / self.l2
        return 0.0 if t < 0.0 else 1.0 if t > 1.0 else t

    def sdf(self, x, y):
        t = self.along(x, y)
        return math.hypot(x - self.a[0] - t * self.dx, y - self.a[1] - t * self.dy) - self.r


class Path:
    """A chain of capsules: a river or a road through several points."""

    def __init__(self, points, r):
        self.parts = [Capsule(points[k], points[k + 1], r) for k in range(len(points) - 1)]
        self.bbox = (min(p.bbox[0] for p in self.parts), min(p.bbox[1] for p in self.parts),
                     max(p.bbox[2] for p in self.parts), max(p.bbox[3] for p in self.parts))

    def sdf(self, x, y):
        return min(p.sdf(x, y) for p in self.parts)


def point_in_polygon(x, y, points):
    inside = False
    n = len(points)
    for k in range(n):
        x1, y1 = points[k]
        x2, y2 = points[(k + 1) % n]
        if (y1 > y) != (y2 > y) and x < (x2 - x1) * (y - y1) / (y2 - y1) + x1:
            inside = not inside
    return inside


class Ground:
    """Heights (floats while carving), the zone of every sample, and water."""

    def __init__(self, width, height, border, base, seed):
        self.pw, self.ph, self.border, self.seed = width, height, border, seed
        self.W, self.H = width + 2 * border, height + 2 * border
        self.h = [float(base)] * (self.W * self.H)
        self.zone = bytearray(self.W * self.H)
        self.waters = []                 # (points in cells, surface z in world units)
        # edges meander slowly: the noise's slope (0.067 a cell for each cell of `rough`) has to stay well under
        # the slope of a distance (1), or a cliff's edge would flatten where the two cancel
        self.edge_noise = Noise(70.0, seed + 101)
        self.edge_noise2 = Noise(18.0, seed + 102)

    # ------------------------------------------------------------------ positions
    def rows(self, y0, y1):
        B = self.border
        return range(max(0, int(math.floor(y0)) + B), min(self.H - 1, int(math.ceil(y1)) + B) + 1)

    def cols(self, x0, x1):
        B = self.border
        return range(max(0, int(math.floor(x0)) + B), min(self.W - 1, int(math.ceil(x1)) + B) + 1)

    def rough(self, x, y):
        """Edge noise in -1..1, for natural edges."""
        return 1.6 * (self.edge_noise(x, y) - 0.5) + 0.4 * (self.edge_noise2(x, y) - 0.5)

    # ------------------------------------------------------------------ carving
    def carve(self, shape, height, soft, rough=0.0, zone=None, linear=True, keep=None, region=None, zone_min=0.5):
        """Pulls the heights inside the shape to `height` (a number, or a function of x, y) over `soft` cells
        inside its edge; the edge is moved by up to `rough` cells of noise. zone marks the samples more than half
        inside (zone_min: from how far inside); region, an (array, value) pair, marks those wholly inside. keep: zones
        that this carve does not touch."""
        B, W = self.border, self.W
        x0, y0, x1, y1 = shape.bbox
        pad = rough + 1.0
        fixed = height if not callable(height) else None
        for j in self.rows(y0 - pad, y1 + pad):
            y = j - B
            row = j * W
            for i in self.cols(x0 - pad, x1 + pad):
                x = i - B
                d = shape.sdf(x, y)
                if rough:
                    if d >= rough:
                        continue
                    if d > -soft - rough:
                        d += rough * self.rough(x, y)
                if d >= 0.0:
                    continue
                k = row + i
                if keep is not None and self.zone[k] in keep:
                    continue
                t = -d / soft
                w = 1.0 if t >= 1.0 else (t if linear else smooth(t))
                target = fixed if fixed is not None else height(x, y)
                self.h[k] += (target - self.h[k]) * w
                if w >= zone_min and zone is not None:
                    self.zone[k] = zone
                if region is not None:
                    # wholly inside: this part; on its edge: no part (the ground there is neither the old part's
                    # nor yet this one's)
                    if w >= 0.95:
                        region[0][k] = region[1]
                    elif w > 0.02:
                        region[0][k] = 0

    def label(self, shape, zone, zones, rough=0.0):
        """Marks the samples inside a shape whose zone is one of `zones` with another zone; heights stay."""
        B, W = self.border, self.W
        x0, y0, x1, y1 = shape.bbox
        for j in self.rows(y0 - rough, y1 + rough):
            for i in self.cols(x0 - rough, x1 + rough):
                k = j * W + i
                if self.zone[k] in zones:
                    d = shape.sdf(i - B, j - B)
                    if rough:
                        d += rough * self.rough(i - B, j - B)
                    if d < 0.0:
                        self.zone[k] = zone

    def ramp(self, a, b, ha, hb, half_width, soft=2.0, zone=None):
        """A ramp from a (height ha) to b (height hb), half_width cells to either side of its axis. Its length
        should keep the slope well under a cliff."""
        cap = Capsule(a, b, half_width)
        # its zone takes in the whole soft edge, the shoulders a unit can walk too
        self.carve(cap, lambda x, y: ha + (hb - ha) * cap.along(x, y), soft, 0.0, zone, linear=True, zone_min=0.01)

    def bumps(self, amplitude, scale, zones, seed):
        """Gentle noise on the samples of some zones (flat ground that is not quite flat)."""
        n1 = Noise(scale, seed)
        B, W = self.border, self.W
        for j in range(self.H):
            row = j * W
            for i in range(W):
                k = row + i
                if self.zone[k] in zones:
                    self.h[k] += amplitude * (n1(i - B, j - B) - 0.5)

    def fill_noise(self, base, amplitude, scale, seed, octaves=2):
        """Sets every height to base plus noise: the start of mountains."""
        ns = [Noise(scale / (2 ** o), seed + o) for o in range(octaves)]
        B, W = self.border, self.W
        for j in range(self.H):
            row = j * W
            for i in range(W):
                v = 0.0
                a = 1.0
                for n in ns:
                    v += a * (n(i - B, j - B) - 0.5)
                    a *= 0.5
                self.h[row + i] = base + amplitude * v

    def water(self, points, z):
        """A body of water: a polygon (cells) with its surface z in world units."""
        self.waters.append(([tuple(p) for p in points], z))

    # ------------------------------------------------------------------ results
    def heights_bytes(self):
        return bytearray(max(0, min(255, int(round(v)))) for v in self.h)

    def z_at(self, x, y, heights=None):
        """The ground's z (world units) at a point in cells, as the game interpolates."""
        hs = heights if heights is not None else self.h
        B, W, H = self.border, self.W, self.H
        fx, fy = x + B, y + B
        i, j = int(math.floor(fx)), int(math.floor(fy))
        tx, ty = fx - i, fy - j
        i0, j0 = min(max(i, 0), W - 1), min(max(j, 0), H - 1)
        i1, j1 = min(max(i + 1, 0), W - 1), min(max(j + 1, 0), H - 1)
        a, b = hs[j0 * W + i0], hs[j0 * W + i1]
        c, d = hs[j1 * W + i0], hs[j1 * W + i1]
        return ((1 - tx) * (1 - ty) * a + tx * (1 - ty) * b + (1 - tx) * ty * c + tx * ty * d) * HSCALE

    def underwater(self, x, y, heights=None):
        z = self.z_at(x, y, heights)
        for points, wz in self.waters:
            if z < wz and point_in_polygon(x, y, points):
                return True
        return False

    def wet(self, heights):
        """Samples under water, for textures and passing."""
        B, W = self.border, self.W
        out = bytearray(self.W * self.H)
        for points, wz in self.waters:
            xs = [p[0] for p in points]
            ys = [p[1] for p in points]
            for j in self.rows(min(ys), max(ys)):
                for i in self.cols(min(xs), max(xs)):
                    k = j * W + i
                    if heights[k] * HSCALE < wz and point_in_polygon(i - B, j - B, points):
                        out[k] = 1
        return out


def cliff_cells(heights, W, H):
    """Cells (by their lower left sample) whose corners differ by more than the pathfinder's cliff limit."""
    out = bytearray(W * H)
    for j in range(H - 1):
        row, up = j * W, (j + 1) * W
        for i in range(W - 1):
            a, b, c, d = heights[row + i], heights[row + i + 1], heights[up + i], heights[up + i + 1]
            if max(a, b, c, d) - min(a, b, c, d) > CLIFF_STEP:
                out[row + i] = 1
    return out


def passable_from(ground, heights, cliffs, wet, start):
    """The cells a ground unit reaches from a start (cells), within the playable area: a flood fill over cells
    that are no cliff and not under water."""
    B, W = ground.border, ground.W
    seen = bytearray(ground.W * ground.H)
    i0, j0 = int(start[0]) + B, int(start[1]) + B
    stack = [j0 * W + i0]
    seen[stack[0]] = 1
    lo_i, hi_i, lo_j, hi_j = B, B + ground.pw - 1, B, B + ground.ph - 1
    while stack:
        k = stack.pop()
        j, i = divmod(k, W)
        for di, dj in ((1, 0), (-1, 0), (0, 1), (0, -1)):
            ni, nj = i + di, j + dj
            if ni < lo_i or ni > hi_i or nj < lo_j or nj > hi_j:
                continue
            nk = nj * W + ni
            if seen[nk] or cliffs[nk] or wet[nk]:
                continue
            seen[nk] = 1
            stack.append(nk)
    return seen


# ---------------------------------------------------------------------- textures
class Palette:
    """Texture classes of a map: (Terrain.ini name, tiles, tiles a row) in the order of the BlendTileData table, with
    an average color of each for pictures."""

    def __init__(self, classes):
        self.classes = classes                      # name -> (tiles, width, (r, g, b), blend priority)
        self.names = list(classes)

    def index(self, name):
        return self.names.index(name)

    def blend_tiles(self, W, H):
        bt = blendtiles.BlendTiles(None, W, H, 8)
        n = W * H
        bt.tiles, bt.blends, bt.extra, bt.cliffs = [0] * n, [0] * n, [0] * n, [0] * n
        bt.cliff_bits = bytearray(bt.stride * H)
        bt.classes = []
        first = 0
        for name in self.names:
            tiles, width = self.classes[name][0], self.classes[name][1]
            bt.classes.append({'first': first, 'num': tiles, 'width': width, 'legacy': 0, 'name': name})
            first += tiles
        if first > 1024:
            raise ValueError(f'{first} source tiles, the engine holds 1024')
        bt.num_bitmap_tiles = first
        bt.num_edge_tiles = 0
        bt.edge_classes = []
        bt.blended = [None]
        bt.cliff_info = [None]
        bt._index_blends()
        return bt

    def colors(self):
        return [self.classes[n][2] for n in self.names]

    def priorities(self):
        return {i: self.classes[n][3] for i, n in enumerate(self.names)}


def paint(ground, heights, palette, choose):
    """The blend tiles of a ground: choose(i, j, zone, cliff, wet, slope) gives a class name for a sample."""
    W, H = ground.W, ground.H
    cliffs = cliff_cells(heights, W, H)
    wet = ground.wet(heights)
    bt = palette.blend_tiles(W, H)
    bt.set_cliff_bits_from_heights(heights)
    index = {n: k for k, n in enumerate(palette.names)}
    cls = [0] * (W * H)
    for j in range(H):
        row = j * W
        for i in range(W):
            k = row + i
            ii, jj = min(i + 1, W - 1), min(j + 1, H - 1)
            slope = max(abs(heights[k] - heights[row + ii]), abs(heights[k] - heights[jj * W + i]))
            cliff = cliffs[k] or (i > 0 and cliffs[k - 1]) or (j > 0 and cliffs[k - W])
            cls[k] = index[choose(i - ground.border, j - ground.border, ground.zone[k], cliff, wet[k], slope)]
    made = bt.auto_blend(cls, bytearray(W * H), palette.priorities())
    return bt, cls, cliffs, wet, made
