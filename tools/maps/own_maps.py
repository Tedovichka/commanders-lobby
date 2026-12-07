"""Our own multiplayer maps for 16, 24 and 32 players, made from nothing by this script (no other map is copied):

    python3 own_maps.py <custom maps folder> [--png <folder>] [warfronts fortresses canyons] [16 24 32]

- Warfronts <n>: two armies on two plateaus, west and east, n/2 bases each in two rows; between the plateaus n/8
  separate fronts (2, 3, 4), each a valley of its own between ridges with a ramp up to each plateau, two narrow
  passes through every ridge to the next front, and a character of its own: a field with a reinforcement pad, a
  river with two fords and hospitals, hills with artillery platforms, a forest with a hospital.
- Four Fortresses <n>: four snowy plateaus in the corners with n/4 bases each (2x2, 3x2, 3x3 round a courtyard),
  two gates each into the valleys between the fortresses; the valleys hold oil, supply docks, a hospital or a repair
  bay, an oil refinery and an artillery hill under the mountain that fills the middle.
- Canyons <n>: a desert of mesas, a base on each, in staggered rows; three ramps from every mesa down into canyons
  whose junctions hold oil derricks, supply docks and tech buildings.

The layouts are fair to both halves of the start positions (the lobby's battle of two sides): Warfronts and Four
Fortresses by mirror, Canyons by a half turn. Every map has the players the game's multiplayer maps have (computer
players play it with the game's skirmish scripts), a flat base with a supply dock at each start, the paths and areas
the skirmish AI looks for (Center<k>, Flank<k> and Backdoor<k> into base k, InnerPerimeter<k>, OuterPerimeter<k>,
CombatZone), and is checked before it is written: mapcheck; every start, object and path point reachable by ground
from the first start; the parts of the layout joined only by its ramps, passes and fords; the objects on dry ground
without cliffs, off ramps. The same arguments write the same files.
"""

import math
import os
import random
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ground as gr  # noqa: E402
import mapcheck  # noqa: E402
import mapimage  # noqa: E402
import mapmodel  # noqa: E402
from ground import Blob, Box, Disc, Ground, Palette, Path  # noqa: E402
from scaffold import CIVILIAN_TEAM, Light as Lamp, Lighting, MapBuilder, NEUTRAL_TEAM, write_str  # noqa: E402

SIZES = (16, 24, 32)
BORDER = 40
SPACING = 130               # cells between neighbouring starts
BASE_R = 46                 # the flat ground of a base
# Heights (bytes; z = byte * 0.625)
BED, FORD, LOW, MID, HIGH, RIDGE = 12, 29, 32, 112, 150, 205
WATER_Z = 15.0              # world units: under LOW (20), over a ford (18.1)
CLIFF_SOFT = 2.2            # cells of a cliff edge: (MID - LOW) / 2.2 = 36 steps a cell, a cliff from 15.7
EDGE = 7.0                  # cells the edges of plateaus and valleys meander (ground.Ground.rough)
RAMP_HALF = 22
# Zones
Z_MOUNT, Z_PLATEAU, Z_LOW, Z_RAMP, Z_PAD, Z_HILL, Z_BANK, Z_FORD, Z_FOREST, Z_PASS, Z_YARD, Z_SITE = range(12)
JOINS = (Z_RAMP, Z_PASS, Z_FORD)
# Footprints (cells) of what a layout places, for the checks
FOOT = {'SupplyDock': 8.0, 'SupplyPile': 4.5, 'SupplyPileSmall': 2.0, 'TechOilDerrick': 3.2, 'TechHospital': 7.0,
        'TechRepairbay': 4.0, 'TechArtilleryPlatform': 3.2, 'TechReinforcementPad': 6.4, 'TechOilRefinery': 5.5}


# ---------------------------------------------------------------------- biomes
class Biome:
    def __init__(self, seed):
        self.n1, self.n2 = gr.Noise(38.0, seed + 11), gr.Noise(14.0, seed + 12)


class Temperate(Biome):
    palette = Palette({
        # name: (tiles, tiles a row, average color, blend priority)
        'GrassMediumType10': (16, 4, (101, 106, 56), 1),
        'GrassMediumType30': (16, 4, (103, 107, 59), 1),
        'GrassMediumType13': (16, 4, (105, 118, 68), 2),
        'GrassMediumType7': (16, 4, (101, 121, 45), 2),
        'GrassMediumType31': (16, 4, (101, 128, 45), 2),
        'GrassMediumType27olive': (16, 4, (139, 138, 87), 5),
        'GrassMediumType37d': (16, 4, (94, 90, 47), 3),
        'GrassMediumType16': (16, 4, (130, 131, 102), 4),
        'DirtMediumType5': (16, 4, (138, 131, 114), 6),
        'SandMediumType12Grassy': (16, 4, (186, 166, 101), 5),
        'SandType3wet': (4, 2, (156, 122, 63), 6),
        'CliffMediumType5': (16, 4, (130, 130, 130), 8),
        'CliffLargeType8': (36, 6, (135, 138, 130), 8),
    })
    trees = ['TreeDogwood2', 'TreeDogwood3', 'TreeDogwood4', 'TreeDogwood5', 'TreeDogwood6', 'TreeDogwood7',
             'TreeDogwood8', 'TreeMaple1', 'TreeMaple2', 'TreeBirch01', 'TreeBirch03', 'TreeFir02', 'TreeFir04']
    lighting = Lighting(2, [
        (Lamp((0.36, 0.34, 0.32), (0.95, 0.82, 0.66), (-0.85, 0.25, -0.46)),
         Lamp((0.40, 0.38, 0.36), (0.92, 0.80, 0.66), (-0.85, 0.25, -0.46))),
        (Lamp((0.38, 0.38, 0.35), (0.95, 0.90, 0.80), (-0.62, 0.38, -0.69)),
         Lamp((0.42, 0.42, 0.40), (0.90, 0.86, 0.78), (-0.62, 0.38, -0.69))),
        (Lamp((0.33, 0.28, 0.28), (0.95, 0.70, 0.50), (0.85, 0.25, -0.46)),
         Lamp((0.36, 0.31, 0.31), (0.92, 0.70, 0.52), (0.85, 0.25, -0.46))),
        (Lamp((0.18, 0.20, 0.28), (0.30, 0.35, 0.55), (-0.40, 0.40, -0.82)),
         Lamp((0.22, 0.24, 0.32), (0.32, 0.36, 0.55), (-0.40, 0.40, -0.82))),
    ], 0xff80809e)

    def choose(self, x, y, zone, cliff, wet, slope):
        if wet:
            return 'SandType3wet'
        if cliff:
            return 'CliffLargeType8' if self.n1(x, y) > 0.55 else 'CliffMediumType5'
        if zone in (Z_RAMP, Z_PASS, Z_FORD):
            return 'DirtMediumType5'
        if zone == Z_BANK:
            return 'SandMediumType12Grassy'
        if zone == Z_SITE:
            return 'GrassMediumType27olive'
        if zone == Z_FOREST:
            return 'GrassMediumType37d'
        if zone in (Z_HILL, Z_MOUNT):
            return 'GrassMediumType16' if slope > 3 or (zone == Z_MOUNT and self.n2(x, y) > 0.4) else 'GrassMediumType13'
        a, b = self.n1(x, y), self.n2(x, y)
        if zone == Z_LOW:
            return 'GrassMediumType31' if a > 0.62 else 'GrassMediumType10' if b > 0.7 else 'GrassMediumType7'
        return 'GrassMediumType30' if a > 0.6 else 'GrassMediumType13' if b > 0.72 else 'GrassMediumType10'


class Alpine(Biome):
    palette = Palette({
        'SnowType6': (16, 4, (233, 233, 233), 1),
        'SnowType7c': (16, 4, (221, 221, 211), 2),
        'SnowType7': (16, 4, (187, 185, 148), 2),
        'SnowType7b': (16, 4, (211, 210, 191), 2),
        'SnowLargeType1': (36, 6, (240, 240, 240), 3),
        'DirtSnowType1': (16, 4, (192, 190, 185), 5),
        'DirtMediumType5': (16, 4, (138, 131, 114), 6),
        'CliffMediumType17bsnowy': (16, 4, (170, 165, 160), 8),
        'CliffMediumType15snow': (16, 4, (180, 182, 177), 8),
    })
    trees = ['TreeFir01snow', 'TreeSpruceSnow', 'TreePineSnow', 'TreePine3snow', 'TreePine5snow2', 'TreeSpruce04Snow',
             'TreeSpruce05Snow', 'TreeFir07Snow', 'TreeFir09Snow', 'TreeSpruce03Snow']
    lighting = Lighting(2, [
        (Lamp((0.40, 0.42, 0.48), (0.90, 0.84, 0.78), (-0.85, 0.25, -0.46)),
         Lamp((0.44, 0.46, 0.52), (0.88, 0.82, 0.78), (-0.85, 0.25, -0.46))),
        (Lamp((0.42, 0.45, 0.52), (0.85, 0.88, 0.95), (-0.55, 0.45, -0.70)),
         Lamp((0.46, 0.49, 0.56), (0.82, 0.85, 0.92), (-0.55, 0.45, -0.70))),
        (Lamp((0.36, 0.33, 0.40), (0.90, 0.72, 0.62), (0.85, 0.25, -0.46)),
         Lamp((0.40, 0.36, 0.44), (0.88, 0.72, 0.64), (0.85, 0.25, -0.46))),
        (Lamp((0.20, 0.22, 0.32), (0.32, 0.38, 0.60), (-0.40, 0.40, -0.82)),
         Lamp((0.24, 0.26, 0.36), (0.34, 0.40, 0.60), (-0.40, 0.40, -0.82))),
    ], 0xff8c90b4)

    def choose(self, x, y, zone, cliff, wet, slope):
        if cliff:
            return 'CliffMediumType17bsnowy' if self.n1(x, y) > 0.5 else 'CliffMediumType15snow'
        if zone in (Z_RAMP, Z_PASS):
            return 'DirtMediumType5'
        if zone in (Z_YARD, Z_SITE):
            return 'DirtSnowType1'
        if zone == Z_MOUNT:
            return 'SnowLargeType1'
        a, b = self.n1(x, y), self.n2(x, y)
        if zone in (Z_LOW, Z_HILL):
            return 'SnowType7' if a > 0.7 else 'SnowType7b' if b > 0.5 else 'SnowType7c'
        return 'SnowType7c' if a > 0.62 else 'SnowType6'


class Desert(Biome):
    palette = Palette({
        'SandMediumType9': (16, 4, (212, 166, 83), 1),
        'SandMediumType11': (16, 4, (208, 166, 77), 2),
        'SandMediumType5c': (16, 4, (238, 192, 95), 3),
        'DirtMediumType10': (16, 4, (192, 162, 107), 2),
        'SandLargeType3Rocky2': (36, 6, (219, 186, 127), 2),
        'DirtMediumType12': (16, 4, (199, 160, 92), 5),
        'DirtMediumType11': (16, 4, (204, 177, 125), 6),
        'SandType6': (16, 4, (183, 155, 71), 4),
        'CliffLargeType11': (100, 10, (188, 158, 100), 8),
        'CliffMediumType20': (16, 4, (189, 159, 114), 8),
    })
    trees = ['TreeCypress01', 'TreeCypress02', 'TreeOrangeTree01']
    lighting = Lighting(2, [
        (Lamp((0.38, 0.33, 0.28), (1.00, 0.84, 0.64), (-0.85, 0.25, -0.46)),
         Lamp((0.42, 0.37, 0.32), (0.96, 0.82, 0.64), (-0.85, 0.25, -0.46))),
        (Lamp((0.42, 0.37, 0.30), (1.00, 0.93, 0.78), (-0.70, 0.30, -0.65)),
         Lamp((0.46, 0.41, 0.34), (0.96, 0.90, 0.78), (-0.70, 0.30, -0.65))),
        (Lamp((0.36, 0.28, 0.24), (1.00, 0.70, 0.46), (0.85, 0.25, -0.46)),
         Lamp((0.40, 0.31, 0.27), (0.96, 0.70, 0.50), (0.85, 0.25, -0.46))),
        (Lamp((0.20, 0.20, 0.28), (0.34, 0.36, 0.55), (-0.40, 0.40, -0.82)),
         Lamp((0.24, 0.24, 0.32), (0.36, 0.38, 0.55), (-0.40, 0.40, -0.82))),
    ], 0xff8c8078)

    def choose(self, x, y, zone, cliff, wet, slope):
        if cliff:
            return 'CliffLargeType11' if self.n1(x, y) > 0.45 else 'CliffMediumType20'
        if zone in (Z_RAMP, Z_PASS):
            return 'DirtMediumType11'
        if zone == Z_SITE:
            return 'DirtMediumType12'
        if zone == Z_HILL:
            return 'SandType6'
        a, b = self.n1(x, y), self.n2(x, y)
        if zone in (Z_PLATEAU, Z_MOUNT, Z_PAD):
            return 'SandLargeType3Rocky2' if a > 0.55 else 'DirtMediumType10'
        return 'SandMediumType11' if a > 0.66 else 'SandMediumType5c' if b > 0.8 else 'SandMediumType9'


# ---------------------------------------------------------------------- a map being made
class Plan:
    """A layout's map: its ground and the part of the layout every sample belongs to, its starts, objects, AI paths
    and areas."""

    def __init__(self, name, n, width, height, biome, seed, base=RIDGE):
        self.name, self.n, self.width, self.height, self.seed = name, n, width, height, seed
        self.biome = biome
        self.g = Ground(width, height, BORDER, base, seed)
        self.region = bytearray(self.g.W * self.g.H)
        self.regions = {0: ''}
        self.b = MapBuilder()
        self.starts = [None] * n
        self.things = []            # (template, x, y, angle, owner)
        self.paths = []             # (label, points)
        self.sides = None
        self.waters = []
        self.forests = []
        self.oases = []
        self.problems = []

    def region_id(self, label):
        for k, v in self.regions.items():
            if v == label:
                return k
        k = len(self.regions)
        if k > 255:
            raise ValueError('too many parts')
        self.regions[k] = label
        return k

    def carve(self, shape, height, soft=CLIFF_SOFT, rough=0.0, zone=None, region=None, linear=True, keep=None):
        mark = (self.region, self.region_id(region)) if region is not None else None
        self.g.carve(shape, height, soft, rough, zone, linear, keep, mark, 0.01 if zone in JOINS else 0.5)

    def ramp(self, a, b, ha, hb, half=RAMP_HALF):
        self.g.ramp(a, b, ha, hb, half, 2.0, Z_RAMP)

    def start(self, k, x, y):
        self.starts[k] = (x, y)

    def thing(self, template, x, y, angle=0.0):
        owner = CIVILIAN_TEAM if template.startswith('Supply') else NEUTRAL_TEAM
        self.things.append((template, x, y, angle, owner))

    def path(self, label, points):
        self.paths.append((label, points))

    def flatten_sites(self):
        """Bases and the ground under every object flat, at the height around them; an object over a ramp, pass
        or ford is a problem (it would block it and stand askew)."""
        g = self.g
        B, W = g.border, g.W
        for x, y in self.starts:
            h = g.z_at(x, y) / gr.HSCALE
            g.carve(Disc(x, y, BASE_R), h, 6.0, 0.0, Z_PAD, linear=False, keep=JOINS)
            g.carve(Disc(x, y, 22), h, 4.0, 5.0, Z_SITE, linear=False, keep=JOINS)
        for template, x, y, _, _ in self.things:
            r = FOOT.get(template, 3.0)
            for j in range(-int(r) - 1, int(r) + 2):
                for i in range(-int(r) - 1, int(r) + 2):
                    if i * i + j * j <= r * r:
                        k = (int(round(y)) + j + B) * W + int(round(x)) + i + B
                        if g.zone[k] in JOINS:
                            self.problems.append(f'{template} at ({x:.0f}, {y:.0f}) stands on a ramp, pass or ford')
                            break
                else:
                    continue
                break
            h = g.z_at(x, y) / gr.HSCALE
            g.carve(Disc(x, y, r + 3.0), h, 3.0, 2.0, Z_SITE, linear=False, keep=(Z_PAD,) + JOINS)


# ---------------------------------------------------------------------- helpers
def mirror_x(W, p):
    return (W - p[0], p[1])


def square(x, y, r, W, H):
    x0, x1 = max(0.5, x - r), min(W - 0.5, x + r)
    y0, y1 = max(0.5, y - r), min(H - 0.5, y + r)
    return [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]


def perimeters(plan, k, x, y):
    plan.b.area(f'InnerPerimeter{k + 1}', square(x, y, 54, plan.width, plan.height))
    plan.b.area(f'OuterPerimeter{k + 1}', square(x, y, 92, plan.width, plan.height))


# ---------------------------------------------------------------------- Warfronts
WARFRONT_THEMES = {2: ['field', 'river'], 3: ['field', 'river', 'hills'], 4: ['field', 'river', 'hills', 'forest']}


def warfronts(n, seed=7101):
    k = n // 8
    S = SPACING
    xb, xf = 72, 72 + S                 # back and front rows of the west side
    P = xf + BASE_R + 36                # the west plateau's edge
    lane = 300
    W = int(2 * P + lane)
    Hs = 280
    H = k * Hs
    cx = W / 2.0
    plan = Plan(f'Warfronts {n}', n, W, H, Temperate(seed), seed)
    g = plan.g
    g.fill_noise(RIDGE, 80, 70, seed, octaves=3)
    plan.carve(Box(-BORDER - 10, -BORDER - 10, P, H + BORDER + 10, 30), MID, CLIFF_SOFT, EDGE, Z_PLATEAU, 'west')
    plan.carve(Box(W - P, -BORDER - 10, W + BORDER + 10, H + BORDER + 10, 30), MID, CLIFF_SOFT, EDGE, Z_PLATEAU, 'east')
    themes = WARFRONT_THEMES[k]
    gates, centres = [], []
    for j in range(k):
        y0 = j * Hs
        cy = y0 + Hs / 2.0
        theme = themes[j]
        plan.carve(Box(P - 2, y0 + 34, W - P + 2, y0 + Hs - 34, 28), LOW, CLIFF_SOFT, EDGE, Z_LOW, f'lane{j}')
        gates.append(cy)
        centres.append((cx, cy + 24))
        if theme == 'river':
            river_lane(plan, j, cx, cy, Hs)
            centres[-1] = (cx, cy - 54)          # on a ford
        elif theme == 'hills':
            for s in (-1, 1):
                hx = cx + s * 80
                plan.carve(Disc(hx, cy, 30), HIGH, 2.6, 2.0, Z_HILL, f'hill{j}{"we"[s > 0]}')
                for t in (-1, 1):
                    plan.ramp((hx, cy + t * 20), (hx, cy + t * 66), HIGH, LOW, 12)
                plan.thing('TechArtilleryPlatform', hx, cy)
            plan.thing('TechOilDerrick', cx, cy + 40)
            plan.thing('TechOilDerrick', cx, cy - 40)
            for s in (-1, 1):
                plan.thing('SupplyDock', cx + s * 120, cy + 70, math.pi / 2)
                plan.thing('SupplyDock', cx + s * 120, cy - 70, math.pi / 2)
        elif theme == 'forest':
            forest = Box(P + 40, y0 + 46, W - P - 40, y0 + Hs - 46, 20)
            plan.forests.append(forest)
            plan.g.label(forest, Z_FOREST, (Z_LOW,), 14.0)
            plan.thing('TechHospital', cx, cy)
            for s in (-1, 1):
                plan.thing('TechOilDerrick', cx + s * 42, cy + 78)
                plan.thing('TechOilDerrick', cx + s * 42, cy - 78)
                plan.thing('TechRepairbay', cx + s * 70, cy)
                plan.thing('SupplyDock', cx + s * 110, cy - 66, math.pi / 2)
        else:   # field
            plan.thing('TechReinforcementPad', cx, cy)
            for s in (-1, 1):
                plan.thing('TechOilDerrick', cx + s * 46, cy + 72)
                plan.thing('TechOilDerrick', cx + s * 46, cy - 72)
                plan.thing('SupplyDock', cx + s * 110, cy - 66, math.pi / 2)
                plan.thing('SupplyPile', cx + s * 72, cy + 38)
                plan.thing('SupplyPile', cx + s * 72, cy - 30)
    # passes through the ridges, two each
    for j in range(1, k):
        yb = j * Hs
        for s in (-1, 1):
            plan.carve(Box(cx + s * 96 - 11, yb - 44, cx + s * 96 + 11, yb + 44, 8), LOW, CLIFF_SOFT, 1.0, Z_PASS)
    # gates: a ramp up to each plateau in every lane
    for cy in gates:
        plan.ramp((P - 24, cy), (P + 26, cy), MID, LOW)
        plan.ramp((W - P + 24, cy), (W - P - 26, cy), MID, LOW)
    # bases: per sector and side the front pair first (the host's start is a front one), the east one mirrored
    half = n // 2
    for j in range(k):
        y0 = j * Hs
        rows = (y0 + 74, y0 + 74 + S)
        order = [(xf, rows[0]), (xf, rows[1]), (xb, rows[0]), (xb, rows[1])]
        for t, (x, y) in enumerate(order):
            plan.start(4 * j + t, x, y)
            plan.start(half + 4 * j + t, W - x, y)
    plan.sides = [list(range(half)), list(range(half, n))]
    # every base: a supply dock and a small pile behind it, away from the gate between its rows
    for x, y in plan.starts:
        back = -1 if x < cx else 1
        j = int(y // Hs)
        out = -1 if y < j * Hs + Hs / 2.0 else 1
        a = math.atan2(out * 0.55, back * 0.83)
        plan.thing('SupplyDock', x + 40 * math.cos(a), y + 40 * math.sin(a), a)
        b = a - back * out * 1.25
        plan.thing('SupplyPileSmall', x + 34 * math.cos(b), y + 34 * math.sin(b))
    # the skirmish AI: paths into every base and the areas around it
    for kk, (x, y) in enumerate(plan.starts):
        west = x < cx

        def sx(v, west=west):
            return v if west else W - v
        j = int(y // Hs)
        cy = gates[j]
        row0 = y < j * Hs + Hs / 2.0
        top, foot = sx(P - 22), sx(P + 34)
        plan.path(f'Center{kk + 1}', [centres[j], (foot, cy), (top, cy), (x, y)])
        lower = (row0 and j > 0) or j == k - 1          # the ridge below the lane is the nearer one
        yb = j * Hs if lower else (j + 1) * Hs
        pass_x = cx - 96 if west else cx + 96
        inside = yb + 56 if lower else yb - 56             # the pass's mouth in this lane
        plan.path(f'Flank{kk + 1}', [(pass_x, inside), (foot, cy), (top, cy), (x, y)])
        jn = j - 1 if lower else j + 1
        cn = gates[jn]
        plan.path(f'Backdoor{kk + 1}', [(sx(P + 60), cn), (foot, cn), (top, cn), (sx(P - 50), (cn + y) / 2.0), (x, y)])
        perimeters(plan, kk, x, y)
    plan.b.area('CombatZone', [(P - 6, 4), (W - P + 6, 4), (W - P + 6, H - 4), (P - 6, H - 4)])
    plan.bump_zones = (Z_PLATEAU, Z_LOW, Z_FOREST)
    plan.tree_plan = [((Z_PLATEAU,), 28, (5, 14)), ((Z_LOW,), 18, (4, 10)), ((Z_MOUNT,), 26, (3, 8))]
    return plan


def river_lane(plan, j, cx, cy, Hs):
    """A river down the middle of a lane, its east bank a part of its own; two fords cross it, two hospitals face
    each other over it."""
    y0, y1 = cy - Hs / 2.0 + 30, cy + Hs / 2.0 - 30
    pts = []
    steps = 14
    for s in range(steps + 1):
        y = y0 + (y1 - y0) * s / steps
        pts.append((cx + 9.0 * math.sin((y - cy) / 26.0), y))
    plan.carve(Path(pts, 17), BED, 7.0, 1.0, Z_BANK, None, linear=False)
    # the lane east of the river is a part of its own, which only the fords (and the east gate) join to the west
    east = Box(cx, cy - Hs / 2.0, plan.width, cy + Hs / 2.0, 0)
    rid = plan.region_id(f'lane{j}east')
    lane = plan.region_id(f'lane{j}')
    B, W = plan.g.border, plan.g.W
    x0, yy0, x1, yy1 = east.bbox
    for jj in plan.g.rows(yy0, yy1):
        for ii in plan.g.cols(x0, x1):
            k = jj * W + ii
            if plan.region[k] == lane and ii - B >= cx + 9.0 * math.sin(((jj - B) - cy) / 26.0):
                plan.region[k] = rid
    poly = [(cx - 30, y0 - 4), (cx + 30, y0 - 4), (cx + 30, y1 + 4), (cx - 30, y1 + 4)]
    plan.g.water(poly, WATER_Z)
    plan.waters.append(poly)
    for fy in (cy - 54, cy + 54):
        plan.carve(Box(cx - 28, fy - 11, cx + 28, fy + 11, 9), FORD, 4.0, 0.0, Z_FORD, linear=False)
    for s in (-1, 1):
        plan.thing('TechHospital', cx + s * 64, cy)
        plan.thing('TechOilDerrick', cx + s * 50, cy + 96)
        plan.thing('TechOilDerrick', cx + s * 50, cy - 96)
        plan.thing('SupplyDock', cx + s * 116, cy + 52, math.pi / 2)
        plan.thing('SupplyDock', cx + s * 116, cy - 52, math.pi / 2)


# ---------------------------------------------------------------------- Four Fortresses
FORTRESS_CELLS = {4: (2, 2, [(0, 0), (1, 0), (0, 1), (1, 1)]),
                  6: (3, 2, [(0, 0), (1, 0), (2, 0), (0, 1), (1, 1), (2, 1)]),
                  8: (3, 3, [(0, 0), (1, 0), (2, 0), (0, 1), (2, 1), (0, 2), (1, 2), (2, 2)])}
CORNERS = {'SW': (1, 1), 'SE': (-1, 1), 'NW': (1, -1), 'NE': (-1, -1)}


def fortresses(n, seed=7202):
    q = n // 4
    cols, rows, cells = FORTRESS_CELLS[q]
    S = SPACING
    o = 72
    Fx = o + (cols - 1) * S + BASE_R + 40
    Fy = o + (rows - 1) * S + BASE_R + 40
    V = {4: 204, 6: 214, 8: 224}[q]
    W, H = 2 * Fx + V, 2 * Fy + V
    plan = Plan(f'Four Fortresses {n}', n, W, H, Alpine(seed), seed)
    g = plan.g
    g.fill_noise(RIDGE, 80, 70, seed, octaves=3)

    def at(c, x, y):
        sx, sy = CORNERS[c]
        return (x if sx > 0 else W - x, y if sy > 0 else H - y)

    for c in CORNERS:
        x0, y0 = at(c, -BORDER - 10, -BORDER - 10)
        x1, y1 = at(c, Fx, Fy)
        plan.carve(Box(min(x0, x1), min(y0, y1), max(x0, x1), max(y0, y1), 34), MID, CLIFF_SOFT, EDGE, Z_PLATEAU, c)
    # the valleys between the fortresses
    valleys = {
        'S': Box(Fx - 2, -BORDER - 10, W - Fx + 2, Fy - 26, 30),
        'N': Box(Fx - 2, H - Fy + 26, W - Fx + 2, H + BORDER + 10, 30),
        'W': Box(-BORDER - 10, Fy - 2, Fx - 26, H - Fy + 2, 30),
        'E': Box(W - Fx + 26, Fy - 2, W + BORDER + 10, H - Fy + 2, 30),
    }
    for v, box in valleys.items():
        plan.carve(box, LOW, CLIFF_SOFT, EDGE, Z_LOW, 'valley' + v)
    cxm, cym = W / 2.0, H / 2.0

    def put(v, u, d):
        """A point of valley v: u across it from its middle, d from the map's edge inward."""
        if v == 'S':
            return (cxm + u, d)
        if v == 'N':
            return (cxm - u, H - d)
        if v == 'W':
            return (d, cym - u)
        return (W - d, cym + u)

    # the valleys' things, everything twice, mirrored across the valley's middle; an artillery hill under the
    # mountain with a ramp down toward the map's edge
    for v in 'SNWE':
        depth = Fy if v in 'SN' else Fx
        width = W - 2 * Fx if v in 'SN' else H - 2 * Fy
        mid = depth * 0.46
        plan.thing('TechRepairbay' if v in 'SN' else 'TechHospital', *put(v, 0, mid))
        plan.thing('TechOilRefinery', *put(v, 0, 40))
        for s in (-1, 1):
            plan.thing('TechOilDerrick', *put(v, s * width * 0.24, mid + 46))
            plan.thing('TechOilDerrick', *put(v, s * width * 0.24, mid - 46))
            plan.thing('SupplyDock', *put(v, s * (width / 2.0 - 40), 44))
        hill = put(v, 0, depth - 74)
        plan.carve(Disc(hill[0], hill[1], 24), HIGH, 2.6, 2.0, Z_HILL, 'hill' + v)
        for s in (-1, 1):     # a ramp toward each fortress of the valley
            plan.ramp(put(v, s * 16, depth - 74), put(v, s * 62, depth - 74), HIGH, LOW, 11)
        plan.thing('TechArtilleryPlatform', *hill)
    # gates: between the first two rows on the face to the south or north valley, between the first two
    # columns on the face to the west or east valley
    gy, gx = o + S / 2.0, o + S / 2.0
    gate_of = {}
    for c in CORNERS:
        a1, b1 = at(c, Fx - 24, gy), at(c, Fx + 30, gy)
        a2, b2 = at(c, gx, Fy - 24), at(c, gx, Fy + 30)
        plan.ramp(a1, b1, MID, LOW)
        plan.ramp(a2, b2, MID, LOW)
        gate_of[c] = ((a1, b1), (a2, b2))
    # bases, the row next to the west or east valley first (the fronts of a battle of the south against the north)
    order = sorted(cells, key=lambda ij: (-ij[1], ij[0]))
    names = ('SW', 'SE', 'NW', 'NE')
    for ci, c in enumerate(names):
        for t, (i, j) in enumerate(order):
            plan.start(ci * q + t, *at(c, o + i * S, o + j * S))
    plan.sides = [list(range(2 * q)), list(range(2 * q, 4 * q))]
    for kk, (x, y) in enumerate(plan.starts):
        sx, sy = CORNERS[names[kk // q]]
        a = math.atan2(-sy, -sx)                       # behind the base: toward the fortress's corner
        plan.thing('SupplyDock', x + 40 * math.cos(a), y + 40 * math.sin(a), a)
        b = a + (1.2 if kk % 2 else -1.2)
        plan.thing('SupplyPileSmall', x + 34 * math.cos(b), y + 34 * math.sin(b))
    # the courtyard of the 3x3, or the middle of the bases: a pile for the whole fortress
    for c in CORNERS:
        if q == 8:
            plan.carve(Disc(*at(c, o + S, o + S), 34), MID, 6.0, 5.0, Z_YARD, linear=False)
            plan.thing('SupplyPile', *at(c, o + S - 16, o + S - 16))
            plan.thing('TechHospital', *at(c, o + S + 12, o + S + 12))
        else:
            plan.thing('SupplyPile', *at(c, o + S / 2.0, o + S / 2.0))
    # the skirmish AI
    for kk, (x, y) in enumerate(plan.starts):
        c = names[kk // q]
        (a1, b1), (a2, b2) = gate_of[c]
        sv, wv = c[0], c[1]
        # the main way in is from the west or east valley, the front of a battle of the south against the north
        plan.path(f'Center{kk + 1}', [put(wv, 0, Fx * 0.30), b2, a2, (x, y)])
        plan.path(f'Flank{kk + 1}', [put(sv, 0, Fy * 0.30), b1, a1, (x, y)])
        plan.path(f'Backdoor{kk + 1}', [put(wv, 0, 14), b2, a2, (x, y)])
        perimeters(plan, kk, x, y)
    plan.b.area('CombatZone', [(Fx - 4, 4), (W - Fx + 4, 4), (W - Fx + 4, Fy - 4), (W - 4, Fy - 4),
                               (W - 4, H - Fy + 4), (W - Fx + 4, H - Fy + 4), (W - Fx + 4, H - 4), (Fx - 4, H - 4),
                               (Fx - 4, H - Fy + 4), (4, H - Fy + 4), (4, Fy - 4), (Fx - 4, Fy - 4)])
    plan.bump_zones = (Z_PLATEAU, Z_LOW)
    plan.tree_plan = [((Z_PLATEAU,), 30, (5, 14)), ((Z_LOW,), 16, (4, 10)), ((Z_MOUNT,), 40, (4, 10))]
    return plan


# ---------------------------------------------------------------------- Canyons
def canyons(n, seed=7303):
    cols = 4
    rows = n // cols
    S = 180
    R = 66
    E = R + 32
    dy = S * math.sqrt(3) / 2.0
    W = int(round(3.5 * S + 2 * E))
    H = int(round((rows - 1) * dy + 2 * E))
    plan = Plan(f'Canyons {n}', n, W, H, Desert(seed), seed, base=LOW)
    g = plan.g
    g.fill_noise(LOW + 2, 10, 46, seed, octaves=2)
    canyon = plan.region_id('canyon')
    for k in range(len(g.zone)):
        g.zone[k] = Z_LOW
        plan.region[k] = canyon
    mesas = []
    for r in range(rows):
        for c in range(cols):
            mesas.append((E + c * S + (S / 2.0 if r % 2 else 0.0), E + r * dy, r))
    # junctions: the middles of the triangles of neighbouring mesas
    junctions = []
    for a in range(len(mesas)):
        for b in range(a + 1, len(mesas)):
            for c in range(b + 1, len(mesas)):
                pa, pb, pc = mesas[a][:2], mesas[b][:2], mesas[c][:2]
                if max(math.dist(pa, pb), math.dist(pb, pc), math.dist(pa, pc)) < S * 1.05:
                    junctions.append(((pa[0] + pb[0] + pc[0]) / 3.0, (pa[1] + pb[1] + pc[1]) / 3.0))
    cxm, cym = W / 2.0, H / 2.0
    twin = {m: min(range(len(mesas)), key=lambda t: math.dist(mesas[t][:2], (W - mesas[m][0], H - mesas[m][1])))
            for m in range(len(mesas))}
    rng = random.Random(seed + 1)
    waves = {}
    for m in range(len(mesas)):
        if m in waves:
            continue
        w = [(1, rng.uniform(2.0, 4.0), rng.uniform(0, 2 * math.pi)), (2, rng.uniform(2.5, 4.5), rng.uniform(0, 2 * math.pi)),
             (3, rng.uniform(1.5, 3.0), rng.uniform(0, 2 * math.pi))]
        waves[m] = w
        # turned by half a turn: an odd wave changes its sign
        waves[twin[m]] = [(k, a if k % 2 == 0 else -a, ph) for k, a, ph in w]
    ramps_of = []
    feet = {p: [] for p in junctions}
    def damp(angle):
        # none toward the six junctions round a mesa (ramps and the junctions' things), full toward the neighbours
        return abs(math.sin(3.0 * (angle - math.pi / 6.0)))
    for m, (x, y, r) in enumerate(mesas):
        blob = Blob(x, y, R, waves[m], damp)
        plan.carve(blob, MID, CLIFF_SOFT, 2.0, Z_PLATEAU, f'mesa{m}')
        dirs = (30.0, 150.0, 270.0) if r % 2 == 0 else (90.0, 210.0, 330.0)
        ramps = []
        for d in dirs:
            a = math.radians(d)
            edge = blob.radius(a)
            top = (x + (edge - 18) * math.cos(a), y + (edge - 18) * math.sin(a))
            foot = (x + (edge + 22) * math.cos(a), y + (edge + 22) * math.sin(a))
            plan.ramp(top, foot, MID, LOW, 15)
            ramps.append((top, foot, a))
            near = min(junctions, key=lambda p: math.dist(p, foot))
            if math.dist(near, foot) < 30:
                feet[near].append(foot)
        ramps_of.append(ramps)
    # starts: the left half by its distance to the middle line, each right one the left one turned by half a turn
    left = sorted([m for m in range(len(mesas)) if mesas[m][0] < cxm],
                  key=lambda m: (abs(mesas[m][0] - cxm), abs(mesas[m][1] - cym), mesas[m][1]))
    half = n // 2
    order = left + [twin[m] for m in left]
    for kk, m in enumerate(order):
        plan.start(kk, mesas[m][0], mesas[m][1])
    plan.sides = [list(range(half)), list(range(half, n))]
    for m in order:
        x, y, r = mesas[m]
        free = 90.0 if r % 2 == 0 else 270.0               # between two ramps
        a = math.radians(free)
        plan.thing('SupplyDock', x + 36 * math.cos(a), y + 36 * math.sin(a), a)
        b = math.radians(free + 120.0)
        plan.thing('SupplyPileSmall', x + 33 * math.cos(b), y + 33 * math.sin(b))
    # what a junction holds, the same as its twin; tech buildings on the two columns next to the middle line.
    # The things stand off the junction's middle, away from the ramps that come down into it.
    near_kinds = ['TechArtilleryPlatform', 'TechReinforcementPad', 'TechOilRefinery', 'TechHospital', 'TechRepairbay']
    far_kinds = ['TechOilDerrick', 'SupplyDock', 'oil2', 'TechHospital', 'TechOilDerrick', 'SupplyDock', 'oil2',
                 'TechRepairbay']
    kind_of = {}
    t_near = t_far = 0
    for p in sorted(junctions, key=lambda p: (round(abs(p[0] - cxm)), round(abs(p[1] - cym)), p[1], p[0])):
        if p in kind_of:
            continue
        tw = min(junctions, key=lambda q2: math.dist(q2, (W - p[0], H - p[1])))
        if abs(p[0] - cxm) < S * 0.6:
            kind = near_kinds[t_near % len(near_kinds)]
            t_near += 1
        else:
            kind = far_kinds[t_far % len(far_kinds)]
            t_far += 1
        kind_of[p] = kind_of[tw] = kind
    for (x, y), kind in kind_of.items():
        fs = feet[(x, y)]
        if fs:
            mx, my = sum(f[0] for f in fs) / len(fs), sum(f[1] for f in fs) / len(fs)
            a = math.atan2(y - my, x - mx)
        else:
            a = math.atan2(y - cym, x - cxm)
        ox, oy = x + 18 * math.cos(a), y + 18 * math.sin(a)
        if kind == 'oil2':
            px, py = -math.sin(a), math.cos(a)
            plan.thing('TechOilDerrick', ox + 12 * px, oy + 12 * py)
            plan.thing('TechOilDerrick', ox - 12 * px, oy - 12 * py)
        else:
            plan.thing(kind, ox, oy, a)
        if kind in ('TechHospital', 'TechRepairbay', 'TechReinforcementPad'):
            plan.oases.append((ox, oy))
    # the skirmish AI: the three ramps, the one nearest the middle line first
    for kk, m in enumerate(order):
        x, y, _ = mesas[m]
        ramps = sorted(ramps_of[m], key=lambda rp: (abs(rp[1][0] - cxm), rp[1][1]))
        for label, (top, foot, a) in zip(('Center', 'Flank', 'Backdoor'), ramps):
            out = (foot[0] + 10 * math.cos(a), foot[1] + 10 * math.sin(a))
            out = (min(max(out[0], 6), W - 6), min(max(out[1], 6), H - 6))
            plan.path(f'{label}{kk + 1}', [out, foot, top, (x, y)])
        perimeters(plan, kk, x, y)
    plan.b.area('CombatZone', [(4, 4), (W - 4, 4), (W - 4, H - 4), (4, H - 4)])
    plan.bump_zones = (Z_PLATEAU,)
    plan.tree_plan = [((Z_PLATEAU,), 10, (2, 5))]
    return plan


LAYOUTS = {'warfronts': warfronts, 'fortresses': fortresses, 'canyons': canyons}


# ---------------------------------------------------------------------- making the map
def plant(plan, heights, cliffs, wet):
    """Trees (the game's optimized trees, which only the clients draw) in groves where a layout wants them."""
    g = plan.g
    B, W = g.border, g.W
    rng = random.Random(plan.seed + 5)
    taken = [(x, y, BASE_R + 6) for x, y in plan.starts]
    taken += [(x, y, FOOT.get(t, 3) + 7) for t, x, y, _, _ in plan.things]
    for _, pts in plan.paths:
        for x, y in pts[:-1]:
            taken.append((x, y, 6))
    bad_zones = (Z_RAMP, Z_PASS, Z_FORD, Z_PAD, Z_SITE, Z_YARD)

    def free(x, y):
        if x < 2 or y < 2 or x > plan.width - 2 or y > plan.height - 2:
            return False
        k = (int(round(y)) + B) * W + int(round(x)) + B
        if cliffs[k] or wet[k] or cliffs[k - 1] or cliffs[k - W] or g.zone[k] in bad_zones:
            return False
        return all((x - tx) ** 2 + (y - ty) ** 2 > tr * tr for tx, ty, tr in taken)
    trees = []
    for zones, groves, (lo, hi) in plan.tree_plan:
        cells = [k for k in range(len(g.zone)) if g.zone[k] in zones]
        if not cells:
            continue
        for _ in range(groves * plan.width * plan.height // 500000):
            j, i = divmod(cells[rng.randrange(len(cells))], W)
            gx, gy = i - B, j - B
            for _ in range(rng.randint(lo, hi)):
                x, y = gx + rng.uniform(-9, 9), gy + rng.uniform(-9, 9)
                if free(x, y) and g.zone[(int(round(y)) + B) * W + int(round(x)) + B] in zones:
                    trees.append((x, y))
    for box in plan.forests:
        x0, y0, x1, y1 = box.bbox
        cy = (y0 + y1) / 2.0
        for _ in range(int((x1 - x0) * (y1 - y0) * 0.011)):
            x, y = rng.uniform(x0, x1), rng.uniform(y0, y1)
            # clearings round the middle and along the lane's axis, where the armies pass
            if box.sdf(x, y) < 0 and abs(y - cy) > 14 and math.hypot(x - plan.width / 2.0, y - cy) > 30 and free(x, y):
                trees.append((x, y))
    for ox, oy in plan.oases:
        for _ in range(10):
            a, r = rng.uniform(0, 2 * math.pi), rng.uniform(13, 28)
            x, y = ox + r * math.cos(a), oy + r * math.sin(a)
            if free(x, y):
                trees.append((x, y))
    trees = trees[:3000]
    names = plan.biome.trees
    for x, y in trees:
        plan.b.thing(names[rng.randrange(len(names))], x, y, rng.uniform(0, 2 * math.pi), CIVILIAN_TEAM, False)
    return len(trees)


def check(plan, heights, cliffs, wet):
    """The layout's own checks, what mapcheck cannot see. Returns the problems."""
    g = plan.g
    B, W = g.border, g.W
    problems = list(plan.problems)
    reach = gr.passable_from(g, heights, cliffs, wet, plan.starts[0])

    def cell(x, y):
        return (int(math.floor(y)) + B) * W + int(math.floor(x)) + B
    for k, (x, y) in enumerate(plan.starts):
        if not reach[cell(x, y)]:
            problems.append(f'Player_{k + 1}_Start cannot be reached from Player_1_Start')
        bad = [(i, j) for j in range(-BASE_R + 4, BASE_R - 3) for i in range(-BASE_R + 4, BASE_R - 3)
               if i * i + j * j < (BASE_R - 4) ** 2 and (cliffs[cell(x + i, y + j)] or wet[cell(x + i, y + j)])]
        if bad:
            problems.append(f'Player_{k + 1}_Start has a cliff or water in its base, {len(bad)} cells')
    for template, x, y, _, _ in plan.things:
        r = FOOT.get(template, 3.0)
        if not reach[cell(x, y)]:
            problems.append(f'{template} at ({x:.0f}, {y:.0f}) cannot be reached')
        if any(cliffs[cell(x + i, y + j)] or wet[cell(x + i, y + j)]
               for j in range(-int(r) - 1, int(r) + 2) for i in range(-int(r) - 1, int(r) + 2) if i * i + j * j <= (r + 1) ** 2):
            problems.append(f'{template} at ({x:.0f}, {y:.0f}) stands on a cliff or in water')
    for label, pts in plan.paths:
        for x, y in pts:
            if not reach[cell(x, y)]:
                problems.append(f'{label} point ({x:.0f}, {y:.0f}) cannot be reached')
    # the parts are joined only by ramps, passes and fords: fill with those blocked and see which parts meet
    blocked = bytearray(cliffs)
    for k in range(len(blocked)):
        if wet[k] or g.zone[k] in JOINS:
            blocked[k] = 1
    seen = bytearray(len(blocked))
    lo_i, hi_i, lo_j, hi_j = B, B + plan.width - 1, B, B + plan.height - 1
    meets = set()
    for j0 in range(lo_j, hi_j + 1):
        for i0 in range(lo_i, hi_i + 1):
            k0 = j0 * W + i0
            if seen[k0] or blocked[k0]:
                continue
            labels = set()
            stack = [k0]
            seen[k0] = 1
            while stack:
                k = stack.pop()
                if plan.region[k]:
                    labels.add(plan.region[k])
                j, i = divmod(k, W)
                for nk in (k + 1, k - 1, k + W, k - W):
                    nj, ni = divmod(nk, W)
                    if ni < lo_i or ni > hi_i or nj < lo_j or nj > hi_j:
                        continue
                    if not seen[nk] and not blocked[nk]:
                        seen[nk] = 1
                        stack.append(nk)
            if len(labels) > 1:
                meets.add(tuple(sorted(plan.regions[r] for r in labels)))
    for pair in sorted(meets):
        problems.append('these parts meet without a ramp, pass or ford: ' + ', '.join(pair))
    reached = {}
    for k in range(len(plan.region)):
        r = plan.region[k]
        if r and not blocked[k]:
            reached[r] = reached.get(r, False) or bool(reach[k])
    for r, ok in sorted(reached.items()):
        if not ok:
            problems.append(f'part {plan.regions[r]} cannot be reached')
    return problems


def preview_rgb(plan, heights, cls, wet):
    """Colors of the playable area, rows from the top, from the textures' average colors and the slopes."""
    g = plan.g
    B, W = g.border, g.W
    colors = plan.biome.palette.colors()
    pw, ph = plan.width + 1, plan.height + 1
    rgb = bytearray(pw * ph * 3)
    for y in range(ph):
        j = y + B
        row = (ph - 1 - y) * pw
        for x in range(pw):
            k = j * W + x + B
            if wet[k]:
                c = (40, 84, 150)
            else:
                hx = heights[k + 1] - heights[k - 1]
                hy = heights[k + W] - heights[k - W]
                shade = max(0.55, min(1.3, 1.0 - (hx - hy) * 0.012))
                c = tuple(max(0, min(255, int(v * shade))) for v in colors[cls[k]])
            o = (row + x) * 3
            rgb[o:o + 3] = bytes(c)
    return rgb, pw, ph


MARK = {'SupplyDock': (250, 210, 40), 'SupplyPile': (250, 230, 120), 'SupplyPileSmall': (250, 240, 170),
        'TechOilDerrick': (20, 20, 20), 'TechHospital': (245, 245, 245), 'TechRepairbay': (90, 205, 225),
        'TechArtilleryPlatform': (215, 90, 40), 'TechReinforcementPad': (170, 70, 210), 'TechOilRefinery': (250, 150, 30)}


def picture(plan, rgb, pw, ph, path):
    """A PNG of the playable area with the starts and objects marked, for people to look at."""
    out = bytearray(rgb)
    trees = set(plan.biome.trees)
    for o in plan.b.objects:
        if o.name in trees:
            mapimage.dot(out, pw, ph, o.x / 10.0, ph - 1 - o.y / 10.0, 1.6, (30, 70, 30))
    for template, x, y, _, _ in plan.things:
        col = MARK.get(template)
        if col:
            mapimage.dot(out, pw, ph, x, ph - 1 - y, 4 if template.startswith('Supply') else 5, col)
    colors = {'Center': (255, 255, 255), 'Flank': (60, 230, 230), 'Backdoor': (240, 60, 240)}
    half = plan.n // 2
    for label, pts in plan.paths:
        kind = label.rstrip('0123456789')
        k = int(label[len(kind):]) - 1
        if k in (0, half):
            for (x0, y0), (x1, y1) in zip(pts, pts[1:]):
                steps = int(max(abs(x1 - x0), abs(y1 - y0))) + 1
                for t in range(steps + 1):
                    x, y = x0 + (x1 - x0) * t / steps, y0 + (y1 - y0) * t / steps
                    mapimage.dot(out, pw, ph, x, ph - 1 - y, 0.8, colors[kind])
    team = [(225, 55, 45), (45, 105, 235)]
    for k, (x, y) in enumerate(plan.starts):
        side = 0 if k in plan.sides[0] else 1
        for r in (BASE_R - 1, BASE_R, BASE_R + 1):
            mapimage.ring(out, pw, ph, x, ph - 1 - y, r, team[side])
        mapimage.dot(out, pw, ph, x, ph - 1 - y, 6, team[side])
    mapimage.write_png(path, pw, ph, out)


def scaled(rgb, w, h, tw, th):
    """rgb (w x h, rows from the top) averaged down to tw x th."""
    out = bytearray(tw * th * 3)
    for ty in range(th):
        y0, y1 = ty * h // th, max(ty * h // th + 1, (ty + 1) * h // th)
        for tx in range(tw):
            x0, x1 = tx * w // tw, max(tx * w // tw + 1, (tx + 1) * w // tw)
            acc = [0, 0, 0]
            cnt = 0
            for y in range(y0, y1):
                for x in range(x0, x1):
                    o = (y * w + x) * 3
                    acc[0] += rgb[o]
                    acc[1] += rgb[o + 1]
                    acc[2] += rgb[o + 2]
                    cnt += 1
            o = (ty * tw + tx) * 3
            out[o:o + 3] = bytes(v // cnt for v in acc)
    return out


def build(kind, n, out_folder, png_folder=None, log=print):
    plan = LAYOUTS[kind](n)
    g = plan.g
    g.bumps(5.0, 22.0, plan.bump_zones, plan.seed + 3)
    plan.flatten_sites()
    heights = g.heights_bytes()
    bt, cls, cliffs, wet, _ = gr.paint(g, heights, plan.biome.palette, plan.biome.choose)
    problems = check(plan, heights, cliffs, wet)
    for k, (x, y) in enumerate(plan.starts):
        plan.b.waypoint(f'Player_{k + 1}_Start', x, y)
    for template, x, y, angle, owner in plan.things:
        plan.b.thing(template, x, y, angle, owner, True if template.startswith('Tech') else None)
    for label, pts in plan.paths:
        plan.b.path(label, pts)
    for poly in plan.waters:
        plan.b.area(f'Water {len(plan.b.areas) + 1}', poly, WATER_Z)
    trees = plant(plan, heights, cliffs, wet)
    name = plan.name
    label = 'MAP:' + name.replace(' ', '')
    model = plan.b.model(plan.width, plan.height, BORDER, heights, bt, label, plan.biome.lighting)
    problems += mapcheck.check(model, n, {label})[0]
    problems += mapcheck.check_blend_tiles(bt)
    if problems:
        raise SystemExit(f'{name}: the map does not check:\n  ' + '\n  '.join(problems[:60]))
    folder = os.path.join(out_folder, name)
    os.makedirs(folder, exist_ok=True)
    size = model.save(os.path.join(folder, name + '.map'))
    write_str(os.path.join(folder, 'map.str'), [(label, name)])
    rgb, pw, ph = preview_rgb(plan, heights, cls, wet)
    mapimage.write_tga(os.path.join(folder, name + '.tga'), 128, 128, scaled(rgb, pw, ph, 128, 128))
    if png_folder:
        os.makedirs(png_folder, exist_ok=True)
        picture(plan, rgb, pw, ph, os.path.join(png_folder, name + '.png'))
    again = mapmodel.load(os.path.join(folder, name + '.map'))
    assert again.to_bytes() == model.to_bytes()
    counts = {}
    for template, *_ in plan.things:
        counts[template] = counts.get(template, 0) + 1
    dists = [math.dist(a, b) for i, a in enumerate(plan.starts) for b in plan.starts[i + 1:]]
    log(f'{name}: {plan.width}x{plan.height} cells ({g.W}x{g.H} samples), starts at least {min(dists) * 10:.0f} units '
        f'apart, {len(model.objects)} objects ({trees} trees), {len(model.areas)} areas, {len(model.links)} links, '
        f'{len(bt.blended)} blended tiles, {size / 1e6:.1f} MB')
    log('  ' + ', '.join(f'{t} {c}' for t, c in sorted(counts.items())))
    return plan


def main(argv):
    args = list(argv[1:])
    png = None
    if '--png' in args:
        i = args.index('--png')
        png = args[i + 1] if i + 1 < len(args) else None
        del args[i:i + 2]
    if not args:
        print(__doc__)
        return 2
    out = args[0]
    kinds = [a for a in args[1:] if a in LAYOUTS] or list(LAYOUTS)
    sizes = [int(a) for a in args[1:] if a.isdigit()] or list(SIZES)
    for kind in kinds:
        for n in sizes:
            build(kind, n, out, png)
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
