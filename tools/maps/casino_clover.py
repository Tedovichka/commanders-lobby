"""The clover layout of the Casino maps: four flowers of islands around the source's middle.

A flower is n/4 rigid copies of island 0 of Casino - Resurrection Six v14 around a copy of the source's middle with a
middle casino, as the source has its six islands around its own middle. Where one more island would be, a causeway as
wide as an island's neck runs to the hub: the source's middle itself, with its casino, in the middle of the map. The
flowers sit in the corners of a square around the hub. Five middle casinos: one in every flower, the fifth in the hub.

The flowers keep the source's distances: neighbouring starts at least as far apart as the source's (1120 units on
average) and no nearer their middle than the source's, the plateau's shore 374 units inside the starts, and between
an island and any other island, or a plateau or causeway it does not join, at least the least water the source has
between two neighbouring islands, measured the same way on the source (source_water, about 430 units). The gap a
causeway takes between two islands and how far the flowers stand from the hub are the smallest that keep it.

Islands are numbered flower by flower, the flowers clockwise from the top left and the islands of a flower clockwise
from its causeway, so the first half of the starts is the two upper flowers: one side of a team game.
"""

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import blendtiles  # noqa: E402
from casino_terrain import (SRC_CENTER, TEMPLATE_HALF_ANGLE, TEMPLATE_MAX_R, TEMPLATE_MIN_R, WATER_Z, XY,  # noqa: E402
                            Causeway, Disc, IslandLayout, angle_diff, seg_dist)

FLOWER_ANGLES = (135.0, 45.0, 315.0, 225.0)    # from the hub: top left, top right, bottom right, bottom left
HUB_DISC = 750.0           # the hub is the source's middle plateau
CAUSEWAY_HALF = 150.0      # a causeway is as wide as an island's neck
TIP = 470.0                # an island's ground ends this far beyond its start
NECK = -400.0              # and this far inside it (along its axis), where it joins its plateau
JOIN = 100.0               # coasts this near a plateau they join are where the channels between islands end
NEAR = 2600.0              # islands further apart than this are not measured
SLOT_STEP = 0.05


# ---------------------------------------------------------------------- the source, measured
def island_coast(src, L, k):
    """The coast of the source's island k beyond its neck, in its own frame: (u, v) with u from its start away from
    the source's centre and v to its left. The island is its sector of the source, as the ground copies island 0."""
    W, H, B = src.width, src.height, src.border
    cells = set()
    for j in range(H):
        y = (j - B) * XY
        for i in range(W):
            x = (i - B) * XY
            r = math.hypot(x - SRC_CENTER[0], y - SRC_CENTER[1])
            if not TEMPLATE_MIN_R <= r <= TEMPLATE_MAX_R:
                continue
            a = math.degrees(math.atan2(y - SRC_CENTER[1], x - SRC_CENTER[0]))
            if abs(angle_diff(a, L.src_axes[k])) > TEMPLATE_HALF_ANGLE:
                continue
            if src.heights[j * W + i] * blendtiles.MAP_HEIGHT_SCALE >= WATER_Z:
                cells.add((i, j))
    a = math.radians(L.src_axes[k])
    ux, uy = math.cos(a), math.sin(a)
    sx, sy = L.src_starts[k]

    def local(i, j):
        dx, dy = (i - B) * XY - sx, (j - B) * XY - sy
        return dx * ux + dy * uy, -dx * uy + dy * ux
    keep = {c for c in cells if local(*c)[0] >= NECK}
    return sorted(local(i, j) for (i, j) in keep
                  if any((i + di, j + dj) not in keep for di, dj in ((1, 0), (-1, 0), (0, 1), (0, -1))))


def source_shore(src, L):
    """How far from the source's centre its plateau ends between two islands (between islands 0 and 5)."""
    a5 = L.src_axes[5]
    a = math.radians((L.src_axes[0] + a5 + 360.0) / 2.0 if a5 < 0 else (L.src_axes[0] + a5) / 2.0)
    shore = 600.0
    for r in range(600, 910, 10):
        x, y = SRC_CENTER[0] + r * math.cos(a), SRC_CENTER[1] + r * math.sin(a)
        i, j = int(round(x / XY)) + src.border, int(round(y / XY)) + src.border
        if src.heights[j * src.width + i] * blendtiles.MAP_HEIGHT_SCALE >= WATER_Z:
            shore = float(r)
    return shore


class Placed:
    """An island placed for measuring: its coast, without the part where it joins its plateau."""

    def __init__(self, coast, x, y, axis, flower, plateau, r_land):
        self.x, self.y, self.flower = x, y, flower
        a = math.radians(axis)
        c, s = math.cos(a), math.sin(a)
        self.coast = []
        for u, v in coast:
            p = (x + u * c - v * s, y + u * s + v * c)
            if math.hypot(p[0] - plateau[0], p[1] - plateau[1]) >= r_land + JOIN:
                self.coast.append(p)


def least(islands, discs, causeways, cross_only):
    """The least distance between starts and the least water: between two islands (of different flowers only, if
    cross_only), and between an island and a plateau or causeway it does not join.
    discs: (x, y, r_land, flower or None); causeways: the parts of them in the water, (end, end)."""
    start = water = 1e9
    for ia, A in enumerate(islands):
        for B in islands[ia + 1:]:
            if cross_only and A.flower == B.flower:
                continue
            d = math.hypot(A.x - B.x, A.y - B.y)
            start = min(start, d)
            if d > NEAR:
                continue
            vx, vy = B.x - A.x, B.y - A.y
            pa = [p for p in A.coast if (p[0] - A.x) * vx + (p[1] - A.y) * vy > 0]
            pb = [q for q in B.coast if (q[0] - B.x) * vx + (q[1] - B.y) * vy < 0]
            best = min(((p[0] - q[0]) ** 2 + (p[1] - q[1]) ** 2 for p in pa for q in pb), default=1e18)
            water = min(water, math.sqrt(best))
        for x, y, r_land, flower in discs:
            if flower == A.flower or math.hypot(A.x - x, A.y - y) > r_land + NEAR:
                continue
            water = min(water, min(math.hypot(p[0] - x, p[1] - y) for p in A.coast) - r_land)
        for m0, m1 in causeways:
            if seg_dist(A.x, A.y, *m0, *m1) > NEAR:
                continue
            water = min(water, min(seg_dist(p[0], p[1], *m0, *m1) for p in A.coast) - CAUSEWAY_HALF)
    return start, water


def source_water(src, L, shore):
    """The least water between two neighbouring islands of the source, measured as the layouts are measured."""
    islands = [Placed(island_coast(src, L, k), *L.src_starts[k], L.src_axes[k], k, SRC_CENTER, shore)
               for k in range(6)]
    return least(islands, [], [], False)[1]


# ---------------------------------------------------------------------- the layout
def flower_geometry(L, per, slot):
    """The angle between neighbouring islands of a flower whose causeway takes slot steps, and the radius of its
    starts: neighbouring starts at least the source's spacing apart, and no nearer the middle than the source's."""
    step = 360.0 / (per - 1 + slot)
    r = max(L.src_r_start, L.spacing / 2 / math.sin(math.radians(step / 2)))
    return step, math.ceil(r / XY) * XY


def place(L, coast, per, slot, dist, shore, flowers=FLOWER_ANGLES):
    """Islands, plateaus and the causeways' parts in the water of flowers dist from a hub at (0, 0)."""
    step, r = flower_geometry(L, per, slot)
    r_land = r - (L.src_r_start - 750.0) + shore - 750.0
    hub_land = HUB_DISC + shore - 750.0
    islands, discs, causeways = [], [(0.0, 0.0, hub_land, None)], []
    for g, theta in enumerate(flowers):
        t = math.radians(theta)
        fx, fy = dist * math.cos(t), dist * math.sin(t)
        discs.append((fx, fy, r_land, g))
        for j in range(per):
            a = theta + 180.0 - slot * step / 2.0 - step * j
            islands.append(Placed(coast, fx + r * math.cos(math.radians(a)), fy + r * math.sin(math.radians(a)),
                                  a, g, (fx, fy), r_land))
        t0, t1 = r_land + JOIN, dist - hub_land - JOIN
        if t1 > t0:
            ux, uy = -math.cos(t), -math.sin(t)
            causeways.append(((fx + ux * t0, fy + uy * t0), (fx + ux * t1, fy + uy * t1)))
    return islands, discs, causeways


def smallest(lo, hi, good):
    """The smallest multiple of 10 in [lo, hi] for which good, good being monotonic."""
    if not good(hi):
        raise ValueError(f'nothing up to {hi} will do')
    while hi - lo > XY:
        mid = (lo + hi) / 2.0
        if good(mid):
            hi = mid
        else:
            lo = mid
    return math.ceil(hi / XY) * XY


class CloverLayout(IslandLayout):
    """Four flowers of n/4 islands around the hub: where everything of the larger map goes."""

    def __init__(self, src, n):
        super().__init__(src, n)
        if n % 4:
            raise ValueError(f'four flowers do not hold {n} players')
        self.per = per = n // 4
        self.mids = 5
        self.shore = source_shore(src, self)
        coast = island_coast(src, self, 0)
        self.water_min = source_water(src, self, self.shore)

        def keeps(start, water, spacing=self.spacing):
            return start >= spacing - 1.0 and water >= self.water_min
        # The gap of the causeway in a flower, then the flowers' distance from the hub.
        self.slot = 1.0
        while not keeps(*least(*place(self, coast, per, self.slot, 20000.0, self.shore, (90.0,)), False)):
            self.slot = round(self.slot + SLOT_STEP, 2)
            if self.slot > 3.0:
                raise ValueError('no gap is wide enough for a causeway')
        self.step, self.r_start = flower_geometry(self, per, self.slot)
        self.dist = smallest(self.r_start, 4 * self.r_start + 4000.0,
                             lambda d: keeps(*least(*place(self, coast, per, self.slot, d, self.shore), True)))
        self.least_start, self.least_water = least(*place(self, coast, per, self.slot, self.dist, self.shore), False)
        self.r_disc = self.r_start - (self.src_r_start - 750.0)
        self.r_outer = self.r_start + TIP
        self.half = self._half_size()
        self.cx = self.cy = self.half
        self.width = self.height = int(round(2 * self.half / XY)) + 2 * self.border
        self.flowers = [(self.cx + self.dist * math.cos(math.radians(t)), self.cy + self.dist * math.sin(math.radians(t)))
                        for t in FLOWER_ANGLES]
        self.angles, self.starts = [], []
        for g, (fx, fy) in enumerate(self.flowers):
            for j in range(per):
                a = FLOWER_ANGLES[g] + 180.0 - self.slot * self.step / 2.0 - self.step * j
                self.angles.append(a)
                self.starts.append((fx + self.r_start * math.cos(math.radians(a)),
                                    fy + self.r_start * math.sin(math.radians(a))))
        self.landmark = (self.cx, self.cy)
        self.plazas = [(round(fx / XY) * XY, round(fy / XY) * XY) for fx, fy in self.flowers] + [self.landmark]
        self.pieces = ([Disc(fx, fy, self.r_disc) for fx, fy in self.flowers] + [Disc(self.cx, self.cy, HUB_DISC)] +
                       [Causeway((fx, fy), (self.cx, self.cy), self.shore, CAUSEWAY_HALF) for fx, fy in self.flowers])

    def _half_size(self):
        """The smallest half size (a multiple of 10) that holds the flowers with the source's border of water."""
        centres = [(self.dist * math.cos(math.radians(t)), self.dist * math.sin(math.radians(t))) for t in FLOWER_ANGLES]
        return math.ceil((max(max(abs(x), abs(y)) for x, y in centres) + self.r_outer + 200.0) / XY) * XY

    def island_near(self, x, y):
        """The island of the nearest flower that faces the point most nearly, if the point is near that flower."""
        g, best = None, None
        for k, (fx, fy) in enumerate(self.flowers):
            r = math.hypot(x - fx, y - fy)
            if self.r_disc - 600.0 <= r <= self.r_outer + 200.0 and (best is None or r < best):
                g, best = k, r
        if g is None:
            return None
        fx, fy = self.flowers[g]
        a = math.degrees(math.atan2(y - fy, x - fx))
        return min(range(g * self.per, (g + 1) * self.per), key=lambda i: abs(angle_diff(a, self.angles[i])))

    # ------------------------------------------------------------------ for the computer players (casino_ai)
    def plazas_by_ground(self, i):
        """The plazas in the order a walk from island i reaches them: its flower's, the hub's, then the other
        flowers' (through the hub)."""
        g = i // self.per
        hub = len(self.plazas) - 1
        others = sorted((m for m in range(len(self.flowers)) if m != g),
                        key=lambda m: math.dist(self.flowers[g], self.flowers[m]))
        return [g, hub] + others

    def approach(self, i):
        """The way into island i: from the hub along its flower's causeway, over the flower's plateau, to its start."""
        g = i // self.per
        fx, fy = self.flowers[g]
        L = math.dist((fx, fy), (self.cx, self.cy))
        dx, dy = (fx - self.cx) / L, (fy - self.cy) / L
        a = math.radians(self.angles[i])
        ux, uy = math.cos(a), math.sin(a)
        sx, sy = self.starts[i]
        return [(self.cx + 650.0 * dx, self.cy + 650.0 * dy), (self.cx + L / 2 * dx, self.cy + L / 2 * dy),
                (fx - 650.0 * dx, fy - 650.0 * dy),
                (fx + (self.r_start - 650.0) * ux, fy + (self.r_start - 650.0) * uy),
                (sx - 400.0 * ux, sy - 400.0 * uy), (sx, sy)]

    def describe(self):
        return (f'{self.n} players: {self.width}x{self.height} samples ({2 * self.half / XY:.0f} playable cells), '
                f'4 flowers of {self.per} at {self.dist:.0f} from the hub, starts {self.r_start:.0f} from their middle '
                f'(plateau {self.r_disc:.0f}), the causeway in a gap of {self.slot:.2f} steps; starts at least '
                f'{self.least_start:.0f} apart, at least {self.least_water:.0f} of water between islands '
                f'(the source {self.water_min:.0f})')
