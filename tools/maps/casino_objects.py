"""Objects, waypoints, paths and polygon areas of a Casino map, placed from Casino - Resurrection Six v14.

- island 0's things are copied onto every island, turned with it, and indexed names get the island's number
  (casino_names); other names stay on island 1 and get " i<n>" on island n;
- things of the other source islands are left out, except waypoints the scripts name that are not indexed: those go
  to the same island of the larger map;
- the middle goes to the landmark (the centre of the ring, the hub of the clover), and its unnamed props to every
  other plaza as well; each plaza gets the waypoints of its middle casino and of its six oil derricks;
- the source's easter eggs are left out: its four corners (GPS station, docks, toxin facility, WTF area), the
  waypoints and props elsewhere of the scripts that serve only the eggs (EGG_NAMES, EGG_PATHS) and the area that
  removed the corners (EGG_AREAS); the intros' King Raptor waypoints, named by island, go with their island;
- things beyond the edges stay, and the few waypoints elsewhere keep their angle and their share of the way to the
  edge;
- the per island and per player machinery off the map (particle cannons, upgrade traps) is made for every island
  and player.
"""

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import casino_names as cn  # noqa: E402
import casino_terrain as ct  # noqa: E402
from mapmodel import Area, MapObject  # noqa: E402

FLAG_ROAD_POINT1, FLAG_ROAD_POINT2 = 0x02, 0x04
FLAG_BRIDGE_POINT1, FLAG_BRIDGE_POINT2 = 0x10, 0x20
NAME_KEYS = ('waypointName', 'objectName', 'waypointPathLabel1', 'waypointPathLabel2', 'waypointPathLabel3')
DICT_ASCIISTRING, DICT_INT = 3, 1
# Six oil derricks around each plaza, where the source's six stand around its middle (relative to it).
SRC_OIL_AMONG = 'WaypointSpawnOilAmong{j}'
# The easter eggs' things outside the corners: the spawns of the four heroes of 'Chaos - Part 1' and the car of the
# GPS station (off the map); the plane of 'Chaos - Part 2', the docks' Chinook and the car drive these paths.
EGG_NAMES = {'Waypoint 258', 'Waypoint 259', 'Waypoint 260', 'Waypoint 261', 'EbanutiyEzdun1'}
EGG_PATHS = {'PlanePath', 'ChinookPath', 'EzdunPath1'}
EGG_AREAS = {'Restricted Area'}


def referenced_names(src):
    """Waypoints, paths, units and areas the scripts name."""
    names = set()
    for _, _, s in src.iter_scripts():
        for op in s.all_ops():
            for p in op.params:
                if p.type_name in ('WAYPOINT', 'WAYPOINT_PATH', 'UNIT', 'TRIGGER_AREA') and p.string:
                    names.add(p.string)
    return names


def is_egg(o):
    """Whether a thing of the source serves only its easter eggs (the corners aside)."""
    if (o.get('waypointName') or o.get('objectName')) in EGG_NAMES:
        return True
    return any(o.get(key) in EGG_PATHS for key in NAME_KEYS[2:])


def island_ref(o):
    for key in ('waypointName', 'objectName'):
        r = cn.decode(o.get(key))
        if r is not None:
            return r
    return None


class Placer:
    def __init__(self, src, layout, terrain):
        self.src, self.L, self.T = src, layout, terrain
        self.n = layout.n
        self.refs = referenced_names(src)
        self.objects = []
        self.areas = []
        self.links = []
        self.next_waypoint = 1
        self.waypoint_ids = {}          # (context, source id) -> new id
        self.unique_ids = set()
        self.report = {}
        self.by_name = {}               # source waypoint name -> source object
        self.dropped = set()            # names of the source's things left out (the easter eggs)

    # ------------------------------------------------------------------ helpers
    def emit(self, o, context, x, y, angle=None, rename=None):
        c = o.copy()
        c.x, c.y = x, y
        if angle is not None:
            c.angle = angle
        if rename is not None:
            for key in NAME_KEYS:
                v = c.get(key)
                if v:
                    c.set(key, DICT_ASCIISTRING, rename(key, v))
        uid = c.get('uniqueID')
        if uid is not None:
            base, k = uid, 2
            while uid in self.unique_ids:
                uid = f'{base} {k}'
                k += 1
            self.unique_ids.add(uid)
            c.set('uniqueID', DICT_ASCIISTRING, uid)
        if c.is_waypoint:
            new_id = self.next_waypoint
            self.next_waypoint += 1
            self.waypoint_ids[(context, o.get('waypointID'))] = new_id
            c.set('waypointID', DICT_INT, new_id)
        self.objects.append(c)
        self.report[context.split(':')[0]] = self.report.get(context.split(':')[0], 0) + 1
        return c

    def island_rename(self, i):
        def rename(key, v):
            r = cn.decode(v)
            if r is not None and r.island and r.k == 0:
                return cn.encode(cn.moved(r, k=i), self.n)
            return v if i == 0 else f'{v} i{i + 1}'
        return rename

    def groups(self):
        """Objects in groups that move together: a road or bridge is two objects in a row."""
        objs = self.src.objects
        out, i = [], 0
        while i < len(objs):
            f = objs[i].flags
            pair = i + 1 < len(objs) and (
                (f & FLAG_ROAD_POINT1 and objs[i + 1].flags & FLAG_ROAD_POINT2) or
                (f & FLAG_BRIDGE_POINT1 and objs[i + 1].flags & FLAG_BRIDGE_POINT2))
            out.append(objs[i:i + 2] if pair else objs[i:i + 1])
            i += 2 if pair else 1
        return out

    def region(self, group):
        for o in group:
            r = island_ref(o)
            if r is not None:
                if r.family in ('Cannon{n}',):
                    return 'offmap-island'
                if r.player:
                    return 'offmap-player'
                if r.island:
                    return f'island{r.k}'
                if r.c is not None:
                    return 'center'
        regions = [ct.source_region(o.x, o.y) for o in group]
        if len(set(regions)) > 1 and 'island0' in regions and set(regions) <= {'island0', 'center'}:
            return 'island0'
        return regions[0]

    # ------------------------------------------------------------------ placing
    def place(self):
        L = self.L
        for o in self.src.objects:
            if o.is_waypoint:
                self.by_name[o.get('waypointName')] = o
        lm_dx, lm_dy = L.landmark[0] - ct.SRC_COPY_CENTER[0], L.landmark[1] - ct.SRC_COPY_CENTER[1]
        straddling = 0
        for group in self.groups():
            reg = self.region(group)
            if len({ct.source_region(o.x, o.y) for o in group}) > 1:
                straddling += 1
            if reg.startswith('corner') or any(is_egg(o) for o in group):
                for o in group:
                    self.report['easter eggs left out'] = self.report.get('easter eggs left out', 0) + 1
                    self.dropped.update(o.get(key) for key in NAME_KEYS if o.get(key))
                continue
            if reg == 'island0':
                for i in range(self.n):
                    for o in group:
                        x, y = L.island_point(i, o.x, o.y)
                        self.emit(o, f'island:{i}', x, y, L.island_angle(i, o.angle), self.island_rename(i))
            elif reg.startswith('island'):
                k = int(reg[6:])
                for o in group:
                    name = o.get('waypointName') or o.get('objectName')
                    if island_ref(o) is None and name in self.refs and k < self.n:
                        x, y = L.island_point(k, o.x, o.y, k=k)
                        self.emit(o, f'island{k}-kept:{k}', x, y, L.island_angle(k, o.angle, k=k))
            elif reg == 'center':
                for o in group:
                    self.emit(o, 'landmark:0', o.x + lm_dx, o.y + lm_dy)
                for m, (px, py) in enumerate(L.plazas):
                    if (px, py) == tuple(L.landmark):
                        continue        # a plaza at the landmark has its props already
                    if all(not o.is_waypoint and not o.get('objectName') and
                           math.hypot(o.x - ct.SRC_COPY_CENTER[0], o.y - ct.SRC_COPY_CENTER[1]) <= ct.PLAZA_RADIUS
                           for o in group):
                        dx, dy = px - ct.SRC_COPY_CENTER[0], py - ct.SRC_COPY_CENTER[1]
                        for o in group:
                            self.emit(o, f'plaza:{m}', o.x + dx, o.y + dy)
            elif reg == 'offmap':
                for o in group:
                    self.emit(o, 'offmap:0', o.x, o.y)
            elif reg in ('offmap-island', 'offmap-player'):
                continue
            else:   # global: waypoints keep their angle and share of the way to the edge
                for o in group:
                    if o.is_waypoint:
                        x, y = L.scaled(o.x, o.y)
                        self.emit(o, 'global:0', x, y)
        self.report['straddling groups'] = straddling
        self.offmap_machinery()
        self.plaza_waypoints()
        self.place_links()
        self.place_areas()
        return self

    def offmap_machinery(self):
        """The particle cannons (two for each island) and the upgrade traps (one for each player) off the map."""
        src = {o.get('objectName'): o for o in self.src.objects if o.get('objectName')}
        cannon, trap = src['Cannon1'], src['UpgradeP0']
        for k in range(self.n):
            for j in range(2):
                idx = 2 * k + j
                x, y = -300.0 - 160.0 * (idx % 8), 150.0 + 170.0 * (idx // 8)
                c = self.emit(cannon, 'offmap-island:0', x, y)
                c.set('objectName', DICT_ASCIISTRING, f'Cannon{idx + 1}')
        for p in range(self.n):
            x, y = -2000.0 - 150.0 * (p % 8), 1100.0 + 150.0 * (p // 8)
            c = self.emit(trap, 'offmap-player:0', x, y)
            c.set('objectName', DICT_ASCIISTRING, f'UpgradeP{p}')
            c.set('originalOwner', DICT_ASCIISTRING, f'teamplayer{p}')

    def plaza_waypoints(self):
        """The spot of each middle casino and the six oil derricks around it."""
        template = self.by_name['WaypointSpawnZenter']
        for m, (px, py) in enumerate(self.L.plazas):
            w = self.emit(template, f'plaza-waypoint:{m}', px, py)
            for key, value in (('waypointName', f'WaypointSpawnMiddleCasino{m + 1}'), ('waypointPathLabel1', ''),
                               ('waypointPathLabel2', ''), ('waypointPathLabel3', '')):
                w.set(key, DICT_ASCIISTRING, value)
            for j in range(6):
                s = self.by_name[SRC_OIL_AMONG.format(j=j)]
                dx, dy = s.x - ct.SRC_COPY_CENTER[0], s.y - ct.SRC_COPY_CENTER[1]
                w = self.emit(s, f'plaza-oil:{m}:{j}', px + dx, py + dy)
                w.set('waypointName', DICT_ASCIISTRING, f'WaypointSpawnOilMiddle{m + 1}_{j}')

    def place_links(self):
        contexts = {}
        for (context, old), new in self.waypoint_ids.items():
            contexts.setdefault(context, {})[old] = new
        for context, ids in contexts.items():
            for a, b in self.src.links:
                if a in ids and b in ids:
                    self.links.append((ids[a], ids[b]))

    def place_areas(self):
        L = self.L
        next_id = 1

        def add(a, points, name=None):
            nonlocal next_id
            c = a.copy()
            c.points = [(int(round(x)), int(round(y)), z) for x, y, z in points]
            c.id = next_id
            next_id += 1
            if name is not None:
                c.name = name
            self.areas.append(c)

        h2 = 2 * L.half
        for a in self.src.areas:
            if a.name in EGG_AREAS:
                self.dropped.add(a.name)
                continue
            r = cn.decode(a.name)
            if r is not None and r.island:
                if r.k == 0:
                    for i in range(self.n):
                        add(a, [(*L.island_point(i, x, y), z) for x, y, z in a.points], cn.encode(cn.moved(r, k=i), self.n))
                continue
            if a.name == 'MiddleArea':
                dx, dy = L.landmark[0] - ct.SRC_COPY_CENTER[0], L.landmark[1] - ct.SRC_COPY_CENTER[1]
                add(a, [(x + dx, y + dy, z) for x, y, z in a.points])
            elif a.water:
                add(a, [(-255, h2 + 194, a.points[0][2]), (h2 + 140, h2 + 213, a.points[1][2]),
                        (h2 + 146, -150, a.points[2][2]), (-144, -118, a.points[3][2])])
            elif a.name == 'SkirmishArea':
                add(a, [(-80, h2 + 166, 0), (-246, -199, 0), (h2 + 113, -149, 0), (h2 + 139, h2 + 206, 0)])
            else:
                add(a, [(*L.scaled(x, y), z) for x, y, z in a.points])
        return self
