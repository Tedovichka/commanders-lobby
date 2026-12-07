"""The ground of a Casino map: N copies of island 0 of Casino - Resurrection Six v14 around plateaus.

The ring layout (Layout, here), in world units (10 a cell):
- the islands sit on a ring, start 1 at the top and the others clockwise, each a rigid copy of the source's island 0
  (the one of Player_1_Start) turned to face the middle; neighbouring starts are as far apart as in the source
  (1120 units on average, with the source's 430 to 460 units of water between neighbouring islands);
- the central plateau reaches the islands where the source's middle reached them (its shore 374 units inside the
  starts), with the source's shore profile; it holds the source's middle at its centre (the landmark) and one plaza,
  an exact copy of that middle, for every middle casino on a ring around it;
- the four interactive corners of the source (GPS station, docks, toxin facility, WTF area) are its easter eggs and
  are left out: sea where they were;
- the map is as large as the ring needs, with the source's border.
The clover layout (casino_clover) puts the islands in four flowers around the source's middle instead.

Copies of the middle keep the source's tiles and blends; the islands, sampled turned, the
plateaus and the causeways get tiles of their texture classes and blends where classes meet (blendtiles.auto_blend).
"""

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import blendtiles  # noqa: E402

XY = 10.0
WATER_Z = 23.0
SEA_HEIGHT = 20
LAND_HEIGHT = 50
SRC_CENTER = (1735.0, 1748.0)        # where the source's six islands are centred
SRC_COPY_CENTER = (1730.0, 1750.0)   # the same on a sample, for exact copies of the middle
PLAZA_RADIUS = 450.0                 # the source's raised middle and a rim of its ground
CENTER_OBJECT_RADIUS = 600.0         # objects of the source's middle (the landmark keeps them all)
TEMPLATE_MIN_R, TEMPLATE_MAX_R, TEMPLATE_HALF_ANGLE = 600.0, 1760.0, 30.0
CORNER_MIN_R = 1700.0
# The corners of the source, left out of the larger maps: rectangles in world units.
CORNERS = {
    'BL': (-150.0, -150.0, 1150.0, 1150.0),
    'BR': (2350.0, -150.0, 3650.0, 1150.0),
    'TL': (-150.0, 2350.0, 1150.0, 3650.0),
    'TR': (2350.0, 1950.0, 3650.0, 3650.0),
}
MIDDLE_CASINOS = {16: 3, 24: 4, 32: 5}


def angle_diff(a, b):
    """a - b in degrees, in -180..180."""
    return (a - b + 180.0) % 360.0 - 180.0


def seg_dist(px, py, ax, ay, bx, by):
    """The distance from a point to a segment."""
    dx, dy = bx - ax, by - ay
    l2 = dx * dx + dy * dy
    t = 0.0 if l2 == 0 else max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy) / l2))
    return math.hypot(px - ax - t * dx, py - ay - t * dy)


class Disc:
    """A plateau round a point: the source's middle plateau with its shore r_disc - 750 units further out."""

    def __init__(self, x, y, r_disc):
        self.x, self.y, self.r_disc = x, y, r_disc

    def src_r(self, x, y):
        """How far from the source's centre the point lies on the source's plateau."""
        return math.hypot(x - self.x, y - self.y) - self.r_disc + 750.0


class Causeway:
    """Ground along a segment, with the source's plateau shore half_width units to either side."""

    def __init__(self, a, b, shore, half_width):
        self.a, self.b, self.shore, self.half_width = a, b, shore, half_width

    def src_r(self, x, y):
        return self.shore - self.half_width + seg_dist(x, y, *self.a, *self.b)


class IslandLayout:
    """What every layout of copies of the source's island 0 has: the source's starts and the transforms from the
    source.

    A layout sets n, mids, half, cx, cy, width, height, starts and angles (island i's start and the direction it faces,
    away from its middle), plazas (where the middle casinos stand), landmark (where the whole of the source's middle
    goes), pieces (the plateaus and causeways of the ground: Disc, Causeway) and island_near (which island a point of
    the ground may belong to)."""

    def __init__(self, src, n):
        self.n = n
        self.border = src.border
        starts = {}
        for o in src.objects:
            if o.is_waypoint and (o.get('waypointName') or '').startswith('Player_'):
                starts[o.get('waypointName')] = (o.x, o.y)
        self.src_starts = [starts[f'Player_{k + 1}_Start'] for k in range(6)]
        self.src_axes = [math.degrees(math.atan2(s[1] - SRC_CENTER[1], s[0] - SRC_CENTER[0])) for s in self.src_starts]
        self.src_r_start = math.hypot(self.src_starts[0][0] - SRC_CENTER[0], self.src_starts[0][1] - SRC_CENTER[1])
        # The source's distance between neighbouring starts, which the layouts keep.
        self.spacing = sum(math.dist(self.src_starts[k], self.src_starts[(k + 1) % 6]) for k in range(6)) / 6

    # ------------------------------------------------------------------ transforms
    def island_point(self, i, x, y, k=0):
        """A point of the source's island k as it lies on island i of the larger map."""
        rot = math.radians(self.angles[i] - self.src_axes[k])
        sx, sy = self.src_starts[k]
        dx, dy = x - sx, y - sy
        c, s = math.cos(rot), math.sin(rot)
        return self.starts[i][0] + c * dx - s * dy, self.starts[i][1] + s * dx + c * dy

    def island_angle(self, i, angle, k=0):
        """An object's angle (radians) turned with island k onto island i."""
        return angle + math.radians(self.angles[i] - self.src_axes[k])

    def source_island_point(self, i, x, y):
        """The point of the source's island 0 that lies at (x, y) of island i of the larger map."""
        rot = math.radians(self.src_axes[0] - self.angles[i])
        dx, dy = x - self.starts[i][0], y - self.starts[i][1]
        c, s = math.cos(rot), math.sin(rot)
        sx, sy = self.src_starts[0]
        return sx + c * dx - s * dy, sy + s * dx + c * dy

    def scaled(self, x, y):
        """A point of the source outside the islands and the middle, at the same angle and the same share of the
        way to the edge."""
        f = self.half / 1750.0
        return self.cx + (x - SRC_CENTER[0]) * f, self.cy + (y - SRC_CENTER[1]) * f


class Layout(IslandLayout):
    """The ring: where everything of the larger map goes."""

    def __init__(self, src, n, mids=None):
        super().__init__(src, n)
        self.mids = mids or MIDDLE_CASINOS.get(n, max(1, round(n / 6)))
        self.r_start = max(self.src_r_start, round(self.spacing / 2 / math.sin(math.pi / n) / XY) * XY)
        self.r_disc = self.r_start - (self.src_r_start - 750.0)
        self.r_outer = self.r_start + 470.0
        self.r_mid = max(1000.0, 0.55 * self.r_disc)
        self.half = math.ceil((self.r_outer + 200.0) / XY) * XY
        self.cx = self.cy = self.half
        self.width = self.height = int(round(2 * self.half / XY)) + 2 * self.border
        self.angles = [90.0 - 360.0 * i / n for i in range(n)]
        self.starts = [(self.cx + self.r_start * math.cos(math.radians(a)), self.cy + self.r_start * math.sin(math.radians(a)))
                       for a in self.angles]
        self.plazas = []
        for m in range(self.mids):
            a = math.radians(90.0 - (m + 0.5) * 360.0 / self.mids)
            self.plazas.append((round((self.cx + self.r_mid * math.cos(a)) / XY) * XY,
                                round((self.cy + self.r_mid * math.sin(a)) / XY) * XY))
        self.landmark = (self.cx, self.cy)
        self.pieces = [Disc(self.cx, self.cy, self.r_disc)]

    def nearest_island(self, x, y):
        a = math.degrees(math.atan2(y - self.cy, x - self.cx))
        step = 360.0 / self.n
        return int(round(((90.0 - a) % 360.0) / step)) % self.n

    def island_near(self, x, y):
        r = math.hypot(x - self.cx, y - self.cy)
        if r >= self.r_disc - 600.0 and r <= self.r_outer + 200.0:
            return self.nearest_island(x, y)
        return None

    # ------------------------------------------------------------------ for the computer players (casino_ai)
    def plazas_by_ground(self, i):
        """The plazas in the order a walk from island i reaches them: on the open plateau, the nearest first."""
        sx, sy = self.starts[i]
        return sorted(range(len(self.plazas)), key=lambda m: math.dist((sx, sy), self.plazas[m]))

    def approach(self, i):
        """The way into island i from the far side of the plateau: points from the middle to its start."""
        a = math.radians(self.angles[i])
        ux, uy = math.cos(a), math.sin(a)
        sx, sy = self.starts[i]
        return [(self.cx + 700.0 * ux, self.cy + 700.0 * uy),
                (self.cx + (self.r_disc - 300.0) * ux, self.cy + (self.r_disc - 300.0) * uy),
                (sx - 400.0 * ux, sy - 400.0 * uy), (sx, sy)]

    def describe(self):
        return (f'{self.n} players: {self.width}x{self.height} samples ({2 * self.half / XY:.0f} playable cells), '
                f'starts at {self.r_start:.0f}, plateau {self.r_disc:.0f}, {self.mids} middle casinos at {self.r_mid:.0f}')


def source_region(x, y):
    """Where a point of the source lies: 'island<k>', 'center', 'corner<Q>', 'offmap' or 'global'."""
    if x < -150 or y < -150 or x > 3650 or y > 3650:
        return 'offmap'
    r = math.hypot(x - SRC_CENTER[0], y - SRC_CENTER[1])
    for q, (x0, y0, x1, y1) in CORNERS.items():
        if x0 <= x <= x1 and y0 <= y <= y1 and r >= CORNER_MIN_R:
            return 'corner' + q
    if r < CENTER_OBJECT_RADIUS:
        return 'center'
    if r <= 1800.0:
        a = math.degrees(math.atan2(y - SRC_CENTER[1], x - SRC_CENTER[0]))
        for k in range(6):
            axis = 90.0 - 60.0 * k
            if abs(angle_diff(a, axis)) <= 30.0:
                return f'island{k}'
    return 'global'


def _noise(x, y, scale, seed):
    gx, gy = x / scale, y / scale
    x0, y0 = math.floor(gx), math.floor(gy)
    fx, fy = gx - x0, gy - y0

    def h(i, j):
        v = (i * 73856093) ^ (j * 19349663) ^ (seed * 83492791)
        v = (v ^ (v >> 13)) * 1274126177 & 0xffffffff
        return (v & 0xffff) / 65535.0
    sx, sy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
    a = h(x0, y0) + (h(x0 + 1, y0) - h(x0, y0)) * sx
    b = h(x0, y0 + 1) + (h(x0 + 1, y0 + 1) - h(x0, y0 + 1)) * sx
    return a + (b - a) * sy


class Terrain:
    """The height map and textures of the larger map."""

    def __init__(self, src, src_bt, layout):
        self.src, self.sbt, self.L = src, src_bt, layout
        self.class_table = src_bt.class_table()
        L = layout
        W, H, B = L.width, L.height, L.border
        self.width, self.height = W, H
        self.heights = bytearray(W * H)
        self.bt = blendtiles.BlendTiles.empty_like(src_bt, W, H)
        self.cls = [0] * (W * H)
        self.fixed = bytearray(W * H)
        self.wet = src_bt.class_named('SandType3wet')
        self.land_classes = [src_bt.class_named(n) for n in ('DirtMediumType12', 'SandMediumType9', 'SandType3')]
        self._shore_profile()
        self._build()

    # ------------------------------------------------------------------ source sampling
    def src_height(self, x, y):
        s = self.src
        fx, fy = x / XY + s.border, y / XY + s.border
        x0, y0 = int(math.floor(fx)), int(math.floor(fy))
        tx, ty = fx - x0, fy - y0
        W, H = s.width, s.height

        def at(i, j):
            return s.heights[min(max(j, 0), H - 1) * W + min(max(i, 0), W - 1)]
        return ((1 - tx) * (1 - ty) * at(x0, y0) + tx * (1 - ty) * at(x0 + 1, y0)
                + (1 - tx) * ty * at(x0, y0 + 1) + tx * ty * at(x0 + 1, y0 + 1))

    def src_class(self, x, y):
        s = self.src
        i = min(max(int(round(x / XY)) + s.border, 0), s.width - 1)
        j = min(max(int(round(y / XY)) + s.border, 0), s.height - 1)
        return self.class_table[self.sbt.tiles[j * s.width + i]]

    def _shore_profile(self):
        """Heights and classes of the source along a ray between two islands, from 600 to 900 units out."""
        a = math.radians((self.L.src_axes[0] + self.L.src_axes[5] + 360.0) / 2.0 if self.L.src_axes[5] < 0 else
                         (self.L.src_axes[0] + self.L.src_axes[5]) / 2.0)
        self.profile = []
        for r in range(600, 910, 10):
            x, y = SRC_CENTER[0] + r * math.cos(a), SRC_CENTER[1] + r * math.sin(a)
            self.profile.append((r, self.src_height(x, y), self.src_class(x, y)))

    def plateau(self, x, y, src_r):
        """The ground where the source's plateau is src_r from its centre: (height, class), or None beyond its
        shore."""
        if src_r > 900.0:
            return None
        if src_r <= 600.0:
            n1 = _noise(x, y, 260.0, 1)
            n2 = _noise(x, y, 120.0, 2)
            if n1 > 0.64:
                c = self.land_classes[1]
            elif n2 > 0.66:
                c = self.land_classes[2]
            else:
                c = self.land_classes[0]
            return float(LAND_HEIGHT), c
        k = min(len(self.profile) - 1, int((src_r - 600.0) / 10.0))
        r0, h0, c0 = self.profile[k]
        h1 = self.profile[min(len(self.profile) - 1, k + 1)][1]
        t = (src_r - r0) / 10.0
        return h0 + (h1 - h0) * t, c0

    # ------------------------------------------------------------------ building
    def _copy(self, i, sx, sy):
        s, sb = self.src, self.sbt
        j = sy * s.width + sx
        self.heights[i] = s.heights[j]
        self.bt.tiles[i] = sb.tiles[j]
        self.bt.blends[i] = sb.blends[j]
        self.bt.extra[i] = sb.extra[j]
        self.bt.cliffs[i] = sb.cliffs[j]
        self.cls[i] = self.class_table[sb.tiles[j]]
        self.fixed[i] = 1

    def _build(self):
        L, s = self.L, self.src
        W, H, B = self.width, self.height, L.border
        sB = s.border
        centres = [L.landmark] + [p for p in L.plazas if p != L.landmark]
        r2 = PLAZA_RADIUS * PLAZA_RADIUS
        for cy in range(H):
            y = (cy - B) * XY
            for cx in range(W):
                x = (cx - B) * XY
                i = cy * W + cx
                # The middle and the plazas: exact copies of the source's middle.
                done = False
                for px, py in centres:
                    dx, dy = x - px, y - py
                    if dx * dx + dy * dy <= r2:
                        sx = int(round((SRC_COPY_CENTER[0] + dx) / XY)) + sB
                        sy = int(round((SRC_COPY_CENTER[1] + dy) / XY)) + sB
                        self._copy(i, sx, sy)
                        done = True
                        break
                if done:
                    continue
                # The plateaus and causeways, then the island this may be ground of, whichever is higher.
                best = None
                for piece in L.pieces:
                    plate = self.plateau(x, y, piece.src_r(x, y))
                    if plate is not None and (best is None or plate[0] > best[0]):
                        best = plate
                k = L.island_near(x, y)
                if k is not None:
                    qx, qy = L.source_island_point(k, x, y)
                    qr = math.hypot(qx - SRC_CENTER[0], qy - SRC_CENTER[1])
                    qa = math.degrees(math.atan2(qy - SRC_CENTER[1], qx - SRC_CENTER[0]))
                    if TEMPLATE_MIN_R <= qr <= TEMPLATE_MAX_R and abs(angle_diff(qa, L.src_axes[0])) <= TEMPLATE_HALF_ANGLE:
                        hp, cp = self.src_height(qx, qy), self.src_class(qx, qy)
                        if best is None or hp >= best[0] - 1.0:
                            best = (max(hp, best[0]) if best else hp, cp)
                if best is None:
                    best = (float(SEA_HEIGHT), self.wet)
                self.heights[i] = max(0, min(255, int(round(best[0]))))
                self.cls[i] = best[1]
        # Cliffs follow the heights as WorldBuilder sets them.
        self.bt.set_cliff_bits_from_heights(self.heights)
        # Tiles and blends of everything that is not an exact copy.
        counts = {}
        for c in self.class_table:
            pass
        for t in self.sbt.tiles:
            c = self.class_table[t]
            counts[c] = counts.get(c, 0) + 1
        priority = {c: -counts.get(c, 0) for c in range(len(self.sbt.classes))}
        self.blends_made = self.bt.auto_blend(self.cls, self.fixed, priority)

    def land(self, x, y):
        """Whether a world point is above the water."""
        L = self.L
        i = min(max(int(round(y / XY)) + L.border, 0), self.height - 1) * self.width + \
            min(max(int(round(x / XY)) + L.border, 0), self.width - 1)
        return self.heights[i] * blendtiles.MAP_HEIGHT_SCALE >= WATER_Z

    def ground_z(self, x, y):
        L = self.L
        fx, fy = x / XY + L.border, y / XY + L.border
        x0, y0 = int(math.floor(fx)), int(math.floor(fy))
        tx, ty = fx - x0, fy - y0
        W, H = self.width, self.height

        def at(i, j):
            return self.heights[min(max(j, 0), H - 1) * W + min(max(i, 0), W - 1)]
        h = ((1 - tx) * (1 - ty) * at(x0, y0) + tx * (1 - ty) * at(x0 + 1, y0)
             + (1 - tx) * ty * at(x0, y0 + 1) + tx * ty * at(x0 + 1, y0 + 1))
        return h * blendtiles.MAP_HEIGHT_SCALE
