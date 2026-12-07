"""A whole multiplayer map file made from parts, without a source map.

The chunks, their order and versions are those of the game's own multiplayer maps (HeightMapData 4, BlendTileData 8,
WorldInfo 1, SidesList 3, ObjectsList 3, PolygonTriggers 4, GlobalLighting 3, WaypointsList 1), and so are the
players: Neutral, PlyrCivilian and the twelve skirmish sides with no scripts of their own, so that the game gives
computer players its standard Data\\Scripts\\SkirmishScripts.scb (SidesList::prepareForMP_or_Skirmish) and a
computer player of any faction finds its skirmish side (Player::initFromDict). Objects carry the properties
WorldBuilder writes.

    b = MapBuilder()
    b.waypoint('Player_1_Start', x, y); b.thing('SupplyDock', x, y, angle); b.path('Center1', points); ...
    model = b.model(width, height, border, heights, blend_tiles, 'MAP:Name', lighting)
    model.save(path)
"""

import math
import os
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mapfile import Chunk, MapFile, Writer  # noqa: E402
from mapmodel import Area, MapModel, MapObject, ScriptList, Side  # noqa: E402

DICT_BOOL, DICT_INT, DICT_REAL, DICT_ASCII, DICT_UNICODE = 0, 1, 2, 3, 4
XY = 10.0
CHUNK_ORDER = ['HeightMapData', 'BlendTileData', 'WorldInfo', 'SidesList', 'ObjectsList', 'PolygonTriggers',
               'GlobalLighting', 'WaypointsList']
CHUNK_VERSIONS = {'HeightMapData': 4, 'BlendTileData': 8, 'WorldInfo': 1, 'SidesList': 3, 'ObjectsList': 3,
                  'PolygonTriggers': 4, 'GlobalLighting': 3, 'WaypointsList': 1}
# The skirmish sides of the game's multiplayer maps: Skirmish<faction> of Faction<faction>.
SKIRMISH = ['America', 'China', 'GLA', 'AmericaAirForceGeneral', 'AmericaLaserGeneral', 'AmericaSuperWeaponGeneral',
            'ChinaTankGeneral', 'ChinaNukeGeneral', 'ChinaInfantryGeneral', 'GLADemolitionGeneral', 'GLAToxinGeneral',
            'GLAStealthGeneral']
NEUTRAL_TEAM = 'team'
CIVILIAN_TEAM = 'teamPlyrCivilian'


def side(name, display, faction):
    return Side([['playerName', DICT_ASCII, name], ['playerIsHuman', DICT_BOOL, False],
                 ['playerDisplayName', DICT_UNICODE, display], ['playerFaction', DICT_ASCII, faction],
                 ['playerAllies', DICT_ASCII, ''], ['playerEnemies', DICT_ASCII, '']], [])


def team(name, owner):
    return [['teamName', DICT_ASCII, name], ['teamOwner', DICT_ASCII, owner], ['teamIsSingleton', DICT_BOOL, True]]


def sides_and_teams():
    sides = [side('', 'Neutral', ''), side('PlyrCivilian', 'PlyrCivilian', 'FactionCivilian')]
    teams = [team(NEUTRAL_TEAM, ''), team(CIVILIAN_TEAM, 'PlyrCivilian')]
    for f in SKIRMISH:
        sides.append(side('Skirmish' + f, 'Skirmish' + f, 'Faction' + f))
        teams.append(team('teamSkirmish' + f, 'Skirmish' + f))
    return sides, teams


# ---------------------------------------------------------------------- lighting
class Light:
    def __init__(self, ambient, diffuse, direction):
        self.ambient, self.diffuse = ambient, diffuse
        n = math.sqrt(sum(c * c for c in direction))
        self.direction = tuple(c / n for c in direction)

    def values(self):
        return list(self.ambient) + list(self.diffuse) + list(self.direction)


OFF = Light((0.0, 0.0, 0.0), (0.0, 0.0, 0.0), (0.0, 0.0, -1.0))


class Lighting:
    """The GlobalLighting chunk: the time of day the map plays at (1 morning, 2 afternoon, 3 evening, 4 night), for
    each time a light of the terrain and one of the objects (the extra lights off), and the color of shadows."""

    def __init__(self, time_of_day, times, shadow):
        self.time_of_day, self.times, self.shadow = time_of_day, times, shadow   # times: 4 x (terrain, objects)

    def to_bytes(self):
        w = Writer()
        w.int(self.time_of_day)
        for terrain, objects in self.times:
            for light in (terrain, objects, OFF, OFF, OFF, OFF):
                for v in light.values():
                    w.real(v)
        w.uint(self.shadow)
        return bytes(w.out)


# ---------------------------------------------------------------------- objects
def base_dict(owner, unique):
    return [['objectInitialHealth', DICT_INT, 100], ['objectEnabled', DICT_BOOL, True],
            ['objectIndestructible', DICT_BOOL, False], ['objectUnsellable', DICT_BOOL, False],
            ['objectPowered', DICT_BOOL, True], ['objectRecruitableAI', DICT_BOOL, True],
            ['objectTargetable', DICT_BOOL, False], ['originalOwner', DICT_ASCII, owner],
            ['uniqueID', DICT_ASCII, unique], ['objectLayer', DICT_ASCII, '']]


class MapBuilder:
    """Objects, waypoints, paths and areas of a map in cells; written in world units."""

    def __init__(self):
        self.objects = []
        self.areas = []
        self.links = []
        self.next_id = 1           # waypoint ids
        self.next_unique = 1       # the number in every uniqueID
        self.next_area = 1
        self.waypoints = {}        # name -> (id, x, y)

    def _unique(self, template):
        u = f'{template} {self.next_unique}'
        self.next_unique += 1
        return u

    def thing(self, template, x, y, angle=0.0, owner=CIVILIAN_TEAM, selectable=None):
        d = base_dict(owner, self._unique(template))
        if selectable is not None:
            d.append(['objectSelectable', DICT_BOOL, selectable])
        o = MapObject(3, x * XY, y * XY, 0.0, angle, 0, template, d)
        self.objects.append(o)
        return o

    def waypoint(self, name, x, y, labels=()):
        wid = self.next_id
        self.next_id += 1
        if name is None:
            name = f'Waypoint {wid}'
        if name in self.waypoints:
            raise ValueError(f'two waypoints named {name}')
        d = base_dict(NEUTRAL_TEAM, name)
        d.append(['waypointID', DICT_INT, wid])
        d.append(['waypointName', DICT_ASCII, name])
        if labels:
            ls = list(labels) + [''] * (3 - len(labels))
            for k in range(3):
                d.append([f'waypointPathLabel{k + 1}', DICT_ASCII, ls[k]])
        d.append(['objectSelectable', DICT_BOOL, False])
        self.objects.append(MapObject(3, x * XY, y * XY, 0.0, 0.0, 0, '*Waypoints/Waypoint', d))
        self.waypoints[name] = (wid, x, y)
        return wid

    def path(self, label, points):
        """A waypoint path of the skirmish AI: its waypoints linked from the first point to the last."""
        ids = [self.waypoint(None, x, y, (label,)) for x, y in points]
        for a, b in zip(ids, ids[1:]):
            self.links.append((a, b))
        return ids

    def area(self, name, points, water_z=None):
        """A polygon area (cells); with water_z (world units) a body of water."""
        z = 0 if water_z is None else int(round(water_z))
        pts = [(int(round(x * XY)), int(round(y * XY)), z) for x, y in points]
        self.areas.append(Area(name, '', self.next_area, 1 if water_z is not None else 0, 0, 0, pts))
        self.next_area += 1

    # ------------------------------------------------------------------ the map
    def model(self, width, height, border, heights, blend_tiles, map_name, lighting):
        m = MapModel.__new__(MapModel)
        m.mf = MapFile({}, [])
        m.order = list(CHUNK_ORDER)
        m.versions = dict(CHUNK_VERSIONS)
        m.width, m.height, m.border = width + 2 * border, height + 2 * border, border
        m.boundaries = [(width, height)]
        m.heights = bytearray(heights)
        assert len(m.heights) == m.width * m.height
        world = Writer()
        m.mf.write_dict(world, [['weather', DICT_INT, 0], ['compression', DICT_INT, 1],
                                ['mapName', DICT_ASCII, map_name]])
        m.raw = {
            'BlendTileData': Chunk('BlendTileData', 8, blend_tiles.to_bytes()),
            'WorldInfo': Chunk('WorldInfo', 1, bytes(world.out)),
            'GlobalLighting': Chunk('GlobalLighting', 3, lighting.to_bytes()),
        }
        m.objects, m.areas, m.links = list(self.objects), list(self.areas), list(self.links)
        m.sides, m.teams = sides_and_teams()
        m.scripts_version = 5
        m.script_lists = [ScriptList(1) for _ in m.sides]
        return m


def write_str(path, entries):
    """A map.str: label, the quoted text, END."""
    text = ''.join(f'{label}\r\n"{value}"\r\nEND\r\n\r\n' for label, value in entries)
    with open(path, 'w', encoding='latin-1', newline='') as f:
        f.write(text)
