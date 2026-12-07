"""The whole of a Zero Hour map file as Python values: height map, objects, polygon areas, waypoint links, and the
SidesList with its players, build lists, teams and scripts. Written back byte for byte (see roundtrip()).

mapfile.py reads the chunk table, dictionaries and RefPack; this module reads what is inside the chunks the way the
engine does (WorldHeightMap.cpp, SidesList.cpp, Scripts.cpp, PolygonTrigger.cpp, MapObject.cpp). Chunks a tool does
not change (BlendTileData, GlobalLighting, WorldInfo) stay raw bytes in `raw`.

    model = mapmodel.load(path); ...; model.save(path)
"""

import os
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mapfile import MapFile, Reader, Writer, refpack_decode  # noqa: E402

MAP_XY_FACTOR = 10.0
MAP_HEIGHT_SCALE = MAP_XY_FACTOR / 16.0

# Parameter types (Scripts.h, enum ParameterType), in order.
PARAM_TYPES = [
    'INT', 'REAL', 'SCRIPT', 'TEAM', 'COUNTER', 'FLAG', 'COMPARISON', 'WAYPOINT', 'BOOLEAN', 'TRIGGER_AREA',
    'TEXT_STRING', 'SIDE', 'SOUND', 'SCRIPT_SUBROUTINE', 'UNIT', 'OBJECT_TYPE', 'COORD3D', 'ANGLE', 'TEAM_STATE',
    'RELATION', 'AI_MOOD', 'DIALOG', 'MUSIC', 'MOVIE', 'WAYPOINT_PATH', 'LOCALIZED_TEXT', 'BRIDGE', 'KIND_OF_PARAM',
    'ATTACK_PRIORITY_SET', 'RADAR_EVENT_TYPE', 'SPECIAL_POWER', 'SCIENCE', 'UPGRADE', 'COMMANDBUTTON_ABILITY',
    'BOUNDARY', 'BUILDABLE', 'SURFACES_ALLOWED', 'SHAKE_INTENSITY', 'COMMAND_BUTTON', 'FONT_NAME', 'OBJECT_STATUS',
    'COMMANDBUTTON_ALL_ABILITIES', 'SKIRMISH_WAYPOINT_PATH', 'COLOR', 'EMOTICON', 'OBJECT_PANEL_FLAG',
    'FACTION_NAME', 'OBJECT_TYPE_LIST', 'REVEALNAME', 'SCIENCE_AVAILABILITY', 'LEFT_OR_RIGHT', 'PERCENT',
]
PT = {name: i for i, name in enumerate(PARAM_TYPES)}
COORD3D = PT['COORD3D']

# Script actions and conditions that a tool may add although a map does not use them yet: (type number, version).
# The numbers are the positions in ScriptActionType and ConditionType of Scripts.h; the engine also matches them
# by the name stored next to them.
KNOWN_ACTIONS = {
    'SET_FLAG': 1, 'SET_COUNTER': 2, 'NO_OP': 5, 'ENABLE_SCRIPT': 8, 'DISABLE_SCRIPT': 9, 'CALL_SUBROUTINE': 10,
    'SET_MILLISECOND_TIMER': 20, 'CREATE_NAMED_ON_TEAM_AT_WAYPOINT': 40, 'CREATE_UNNAMED_ON_TEAM_AT_WAYPOINT': 41,
    'NAMED_DELETE': 71, 'PLAYER_TRANSFER_OWNERSHIP_PLAYER': 84, 'NAMED_TRANSFER_OWNERSHIP_PLAYER': 85,
    'TEAM_TRANSFER_TO_PLAYER': 153, 'DISPLAY_COUNTDOWN_TIMER': 160, 'HIDE_COUNTDOWN_TIMER': 161,
}
KNOWN_CONDITIONS = {
    'CONDITION_FALSE': 0, 'COUNTER': 1, 'FLAG': 2, 'CONDITION_TRUE': 3, 'TIMER_EXPIRED': 4,
    'BUILDING_ENTERED_BY_PLAYER': 50, 'START_POSITION_IS': 107,
}


class Param:
    __slots__ = ('type', 'int', 'real', 'string', 'coord')

    def __init__(self, type, int=0, real=0.0, string='', coord=None):
        self.type, self.int, self.real, self.string, self.coord = type, int, real, string, coord

    @staticmethod
    def of(type_name, value=None):
        """A parameter of a type by name: a string for the string types, a number for the others."""
        t = PT[type_name]
        if isinstance(value, str):
            return Param(t, string=value)
        if isinstance(value, float) and type_name in ('REAL', 'ANGLE', 'PERCENT'):
            return Param(t, real=value)
        return Param(t, int=int(value or 0))

    @property
    def type_name(self):
        return PARAM_TYPES[self.type] if 0 <= self.type < len(PARAM_TYPES) else f'T{self.type}'

    def copy(self):
        return Param(self.type, self.int, self.real, self.string, None if self.coord is None else tuple(self.coord))

    def key(self):
        return (self.type, self.int, self.real, self.string, self.coord)

    def text(self):
        if self.type == COORD3D:
            return f'({self.coord[0]:.1f},{self.coord[1]:.1f},{self.coord[2]:.1f})'
        kind = self.type_name
        if kind in ('INT', 'COMPARISON', 'BOOLEAN', 'RELATION', 'AI_MOOD', 'KIND_OF_PARAM', 'RADAR_EVENT_TYPE',
                    'COMMANDBUTTON_ABILITY', 'BOUNDARY', 'BUILDABLE', 'SURFACES_ALLOWED', 'SHAKE_INTENSITY', 'COLOR',
                    'LEFT_OR_RIGHT'):
            return f'{kind}:{self.int}' + (f'/{self.string}' if self.string else '')
        if kind in ('REAL', 'ANGLE', 'PERCENT'):
            return f'{kind}:{self.real:g}'
        return f'{kind}:"{self.string}"' + (f'#{self.int}' if self.int else '')


class Op:
    """A condition or an action: the chunk it is written in, its version, type number, internal name, parameters."""
    __slots__ = ('chunk', 'version', 'type', 'name', 'params')

    def __init__(self, chunk, version, type, name, params):
        self.chunk, self.version, self.type, self.name, self.params = chunk, version, type, name, params

    @staticmethod
    def action(name, *params, false=False):
        return Op('ScriptActionFalse' if false else 'ScriptAction', 2, KNOWN_ACTIONS[name], name, list(params))

    @staticmethod
    def condition(name, *params):
        return Op('Condition', 4, KNOWN_CONDITIONS[name], name, list(params))

    def copy(self):
        return Op(self.chunk, self.version, self.type, self.name, [p.copy() for p in self.params])

    def key(self):
        return (self.chunk, self.version, self.type, self.name, tuple(p.key() for p in self.params))

    def text(self):
        return f'{self.name}(' + ', '.join(p.text() for p in self.params) + ')'


class Script:
    __slots__ = ('version', 'name', 'comment', 'condition_comment', 'action_comment', 'active', 'one_shot', 'easy',
                 'normal', 'hard', 'subroutine', 'delay', 'ors', 'actions', 'false_actions', 'order')

    def __init__(self, name='', active=1, one_shot=1, subroutine=0, comment=''):
        self.version = 2
        self.name, self.comment, self.condition_comment, self.action_comment = name, comment, '', ''
        self.active, self.one_shot, self.easy, self.normal, self.hard, self.subroutine = active, one_shot, 1, 1, 1, subroutine
        self.delay = 0
        self.ors = []            # OR of AND lists of conditions
        self.actions = []
        self.false_actions = []
        self.order = None        # the order of the nested chunks as read; None writes conditions, actions, false ones

    def copy(self):
        s = Script()
        for k in ('version', 'name', 'comment', 'condition_comment', 'action_comment', 'active', 'one_shot', 'easy',
                  'normal', 'hard', 'subroutine', 'delay'):
            setattr(s, k, getattr(self, k))
        s.ors = [[c.copy() for c in group] for group in self.ors]
        s.actions = [a.copy() for a in self.actions]
        s.false_actions = [a.copy() for a in self.false_actions]
        s.order = None if self.order is None else list(self.order)
        return s

    def all_ops(self):
        for group in self.ors:
            yield from group
        yield from self.actions
        yield from self.false_actions

    def key(self):
        return ((self.version, self.name, self.comment, self.condition_comment, self.action_comment, self.active,
                 self.one_shot, self.easy, self.normal, self.hard, self.subroutine, self.delay),
                tuple(tuple(c.key() for c in g) for g in self.ors), tuple(a.key() for a in self.actions),
                tuple(a.key() for a in self.false_actions))

    def chunk_order(self):
        """The nested chunks in the order to write them."""
        if self.order is not None and [k for k, _ in self.order].count('or') == len(self.ors) \
                and [k for k, _ in self.order].count('action') == len(self.actions) \
                and [k for k, _ in self.order].count('false') == len(self.false_actions):
            return self.order
        return [('or', 1)] * len(self.ors) + [('action', None)] * len(self.actions) + [('false', None)] * len(self.false_actions)


class Group:
    __slots__ = ('version', 'name', 'active', 'subroutine', 'scripts')

    def __init__(self, name, active=1, subroutine=0, version=2):
        self.version, self.name, self.active, self.subroutine = version, name, active, subroutine
        self.scripts = []

    def copy(self):
        g = Group(self.name, self.active, self.subroutine, self.version)
        g.scripts = [s.copy() for s in self.scripts]
        return g


class ScriptList:
    """The scripts of one side: scripts and groups in file order."""
    __slots__ = ('version', 'items')

    def __init__(self, version=1):
        self.version = version
        self.items = []


class Side:
    __slots__ = ('dict', 'build_list')

    def __init__(self, d, build_list):
        self.dict, self.build_list = d, build_list

    def get(self, key, default=None):
        for k, _, v in self.dict:
            if k == key:
                return v
        return default


def dict_get(d, key, default=None):
    for k, _, v in d:
        if k == key:
            return v
    return default


def dict_set(d, key, kind, value):
    for e in d:
        if e[0] == key:
            e[1], e[2] = kind, value
            return
    d.append([key, kind, value])


class MapObject:
    __slots__ = ('version', 'x', 'y', 'z', 'angle', 'flags', 'name', 'dict')

    def __init__(self, version, x, y, z, angle, flags, name, d):
        self.version, self.x, self.y, self.z, self.angle, self.flags, self.name, self.dict = \
            version, x, y, z, angle, flags, name, d

    def get(self, key, default=None):
        return dict_get(self.dict, key, default)

    def set(self, key, kind, value):
        dict_set(self.dict, key, kind, value)

    def copy(self):
        return MapObject(self.version, self.x, self.y, self.z, self.angle, self.flags, self.name,
                         [list(e) for e in self.dict])

    @property
    def is_waypoint(self):
        return self.name == '*Waypoints/Waypoint'


class Area:
    __slots__ = ('name', 'layer', 'id', 'water', 'river', 'river_start', 'points')

    def __init__(self, name, layer, id, water, river, river_start, points):
        self.name, self.layer, self.id, self.water, self.river, self.river_start, self.points = \
            name, layer, id, water, river, river_start, points

    def copy(self):
        return Area(self.name, self.layer, self.id, self.water, self.river, self.river_start, [tuple(p) for p in self.points])


class MapModel:
    def __init__(self, mapfile):
        self.mf = mapfile
        self.order = [c.name for c in mapfile.chunks]
        self.versions = {c.name: c.version for c in mapfile.chunks}
        self.raw = {c.name: c for c in mapfile.chunks}
        self.parse_height_map()
        self.parse_objects()
        self.parse_triggers()
        self.parse_waypoint_links()
        self.parse_sides()

    # ------------------------------------------------------------------ height map
    def parse_height_map(self):
        r = Reader(self.raw['HeightMapData'].data)
        self.width, self.height, self.border = r.int(), r.int(), r.int()
        self.boundaries = [(r.int(), r.int()) for _ in range(r.int())]
        size = r.int()
        self.heights = bytearray(r.take(size))
        assert r.at_end()

    def height_map_bytes(self):
        w = Writer()
        w.int(self.width)
        w.int(self.height)
        w.int(self.border)
        w.int(len(self.boundaries))
        for bx, by in self.boundaries:
            w.int(bx)
            w.int(by)
        assert len(self.heights) == self.width * self.height
        w.int(len(self.heights))
        w.bytes(bytes(self.heights))
        return bytes(w.out)

    # ------------------------------------------------------------------ objects
    def parse_objects(self):
        chunk = self.raw['ObjectsList']
        self.objects = []
        for child in MapFile.read_chunks(chunk.data, 0, len(chunk.data), self.mf.names):
            assert child.name == 'Object', child.name
            r = Reader(child.data)
            x, y, z, angle = struct.unpack('<4f', r.take(16))
            flags = r.int()
            name = r.string()
            d = self.mf.read_dict(r) if child.version >= 2 else []
            assert r.at_end()
            self.objects.append(MapObject(child.version, x, y, z, angle, flags, name, d))

    def objects_bytes(self):
        body = Writer()
        for o in self.objects:
            w = Writer()
            w.bytes(struct.pack('<4f', o.x, o.y, o.z, o.angle))
            w.int(o.flags)
            w.string(o.name)
            if o.version >= 2:
                self.mf.write_dict(w, o.dict)
            self.chunk(body, 'Object', o.version, bytes(w.out))
        return bytes(body.out)

    # ------------------------------------------------------------------ polygon areas
    def parse_triggers(self):
        chunk = self.raw['PolygonTriggers']
        assert chunk.version >= 4
        r = Reader(chunk.data)
        self.areas = []
        for _ in range(r.int()):
            name = r.string()
            layer = r.string()
            area_id = r.int()
            water = r.byte()
            river = r.byte()
            river_start = r.int()
            points = [(r.int(), r.int(), r.int()) for _ in range(r.int())]
            self.areas.append(Area(name, layer, area_id, water, river, river_start, points))
        assert r.at_end()

    def triggers_bytes(self):
        w = Writer()
        w.int(len(self.areas))
        for a in self.areas:
            w.string(a.name)
            w.string(a.layer)
            w.int(a.id)
            w.byte(a.water)
            w.byte(a.river)
            w.int(a.river_start)
            w.int(len(a.points))
            for p in a.points:
                w.int(p[0])
                w.int(p[1])
                w.int(p[2])
        return bytes(w.out)

    # ------------------------------------------------------------------ waypoint links
    def parse_waypoint_links(self):
        r = Reader(self.raw['WaypointsList'].data)
        self.links = [(r.int(), r.int()) for _ in range(r.int())]
        assert r.at_end()

    def links_bytes(self):
        w = Writer()
        w.int(len(self.links))
        for a, b in self.links:
            w.int(a)
            w.int(b)
        return bytes(w.out)

    # ------------------------------------------------------------------ sides, teams, scripts
    def parse_sides(self):
        chunk = self.raw['SidesList']
        assert chunk.version == 3, chunk.version
        r = Reader(chunk.data)
        self.sides = []
        for _ in range(r.int()):
            d = self.mf.read_dict(r)
            build = []
            for _ in range(r.int()):
                b = {'building': r.string(), 'template': r.string()}
                b['loc'] = (r.real(), r.real(), r.real())
                b['angle'] = r.real()
                b['built'] = r.byte()
                b['rebuilds'] = r.int()
                b['script'] = r.string()
                b['health'] = r.int()
                b['whiner'] = r.byte()
                b['unsellable'] = r.byte()
                b['repairable'] = r.byte()
                build.append(b)
            self.sides.append(Side(d, build))
        self.teams = [self.mf.read_dict(r) for _ in range(r.int())]
        nested = MapFile.read_chunks(r.data, r.pos, r.end, self.mf.names)
        assert len(nested) == 1 and nested[0].name == 'PlayerScriptsList', [c.name for c in nested]
        self.scripts_version = nested[0].version
        self.script_lists = [self.parse_script_list(sl)
                             for sl in MapFile.read_chunks(nested[0].data, 0, len(nested[0].data), self.mf.names)]

    def parse_script_list(self, sl):
        assert sl.name == 'ScriptList'
        lst = ScriptList(sl.version)
        for item in MapFile.read_chunks(sl.data, 0, len(sl.data), self.mf.names):
            if item.name == 'Script':
                lst.items.append(self.parse_script(item))
            elif item.name == 'ScriptGroup':
                gr = Reader(item.data)
                name = gr.string()
                active = gr.byte()
                sub = gr.byte() if item.version == 2 else 0
                g = Group(name, active, sub, item.version)
                for s in MapFile.read_chunks(item.data, gr.pos, gr.end, self.mf.names):
                    assert s.name == 'Script'
                    g.scripts.append(self.parse_script(s))
                lst.items.append(g)
            else:
                raise ValueError(item.name)
        return lst

    def parse_script(self, chunk):
        r = Reader(chunk.data)
        s = Script()
        s.version = chunk.version
        s.name = r.string()
        s.comment = r.string()
        s.condition_comment = r.string()
        s.action_comment = r.string()
        s.active, s.one_shot, s.easy, s.normal, s.hard, s.subroutine = (r.byte() for _ in range(6))
        s.delay = r.int() if chunk.version >= 2 else 0
        s.order = []
        for child in MapFile.read_chunks(chunk.data, r.pos, r.end, self.mf.names):
            if child.name == 'OrCondition':
                group = [self.parse_op(c) for c in MapFile.read_chunks(child.data, 0, len(child.data), self.mf.names)]
                s.ors.append(group)
                s.order.append(('or', child.version))
            elif child.name == 'ScriptAction':
                s.actions.append(self.parse_op(child))
                s.order.append(('action', None))
            elif child.name == 'ScriptActionFalse':
                s.false_actions.append(self.parse_op(child))
                s.order.append(('false', None))
            else:
                raise ValueError(child.name)
        return s

    def parse_op(self, chunk):
        r = Reader(chunk.data)
        op_type = r.int()
        has_key = (chunk.name == 'Condition' and chunk.version >= 4) or (chunk.name != 'Condition' and chunk.version >= 2)
        name = self.mf.names[r.int() >> 8] if has_key else None
        params = []
        for _ in range(r.int()):
            ptype = r.int()
            if ptype == COORD3D:
                params.append(Param(ptype, coord=(r.real(), r.real(), r.real())))
            else:
                params.append(Param(ptype, r.int(), r.real(), r.string()))
        assert r.at_end(), chunk.name
        return Op(chunk.name, chunk.version, op_type, name, params)

    def op_bytes(self, op):
        w = Writer()
        w.int(op.type)
        has_key = (op.chunk == 'Condition' and op.version >= 4) or (op.chunk != 'Condition' and op.version >= 2)
        if has_key:
            w.int((self.mf.id_of(op.name) << 8) | 3)
        w.int(len(op.params))
        for p in op.params:
            w.int(p.type)
            if p.type == COORD3D:
                w.real(p.coord[0])
                w.real(p.coord[1])
                w.real(p.coord[2])
            else:
                w.int(p.int)
                w.real(p.real)
                w.string(p.string)
        return bytes(w.out)

    def chunk(self, w, name, version, data):
        w.uint(self.mf.id_of(name))
        w.short(version)
        w.int(len(data))
        w.bytes(data)

    def script_bytes(self, s):
        w = Writer()
        w.string(s.name)
        w.string(s.comment)
        w.string(s.condition_comment)
        w.string(s.action_comment)
        for v in (s.active, s.one_shot, s.easy, s.normal, s.hard, s.subroutine):
            w.byte(v)
        if s.version >= 2:
            w.int(s.delay)
        ors, actions, falses = iter(s.ors), iter(s.actions), iter(s.false_actions)
        for kind, version in s.chunk_order():
            if kind == 'or':
                inner = Writer()
                for c in next(ors):
                    self.chunk(inner, c.chunk, c.version, self.op_bytes(c))
                self.chunk(w, 'OrCondition', version, bytes(inner.out))
            elif kind == 'action':
                a = next(actions)
                self.chunk(w, a.chunk, a.version, self.op_bytes(a))
            else:
                a = next(falses)
                self.chunk(w, a.chunk, a.version, self.op_bytes(a))
        return bytes(w.out)

    def sides_bytes(self):
        w = Writer()
        w.int(len(self.sides))
        for side in self.sides:
            self.mf.write_dict(w, side.dict)
            w.int(len(side.build_list))
            for b in side.build_list:
                w.string(b['building'])
                w.string(b['template'])
                for v in b['loc']:
                    w.real(v)
                w.real(b['angle'])
                w.byte(b['built'])
                w.int(b['rebuilds'])
                w.string(b['script'])
                w.int(b['health'])
                w.byte(b['whiner'])
                w.byte(b['unsellable'])
                w.byte(b['repairable'])
        w.int(len(self.teams))
        for t in self.teams:
            self.mf.write_dict(w, t)
        lists = Writer()
        for lst in self.script_lists:
            body = Writer()
            for item in lst.items:
                if isinstance(item, Script):
                    self.chunk(body, 'Script', item.version, self.script_bytes(item))
                else:
                    g = Writer()
                    g.string(item.name)
                    g.byte(item.active)
                    if item.version == 2:
                        g.byte(item.subroutine)
                    for s in item.scripts:
                        self.chunk(g, 'Script', s.version, self.script_bytes(s))
                    self.chunk(body, 'ScriptGroup', item.version, bytes(g.out))
            self.chunk(lists, 'ScriptList', lst.version, bytes(body.out))
        self.chunk(w, 'PlayerScriptsList', self.scripts_version, bytes(lists.out))
        return bytes(w.out)

    # ------------------------------------------------------------------ whole file
    def chunk_data(self, name):
        if name == 'HeightMapData':
            return self.height_map_bytes()
        if name == 'ObjectsList':
            return self.objects_bytes()
        if name == 'PolygonTriggers':
            return self.triggers_bytes()
        if name == 'WaypointsList':
            return self.links_bytes()
        if name == 'SidesList':
            return self.sides_bytes()
        return self.raw[name].data

    def to_bytes(self):
        body = Writer()
        for name in self.order:
            self.chunk(body, name, self.versions[name], self.chunk_data(name))
        w = Writer()
        w.bytes(b'CkMp')
        w.int(len(self.mf.names))
        for chunk_id, name in self.mf.names.items():
            b = name.encode('latin-1')
            if len(b) > 255:
                raise ValueError(f'name too long for the chunk table: {name}')
            w.byte(len(b))
            w.bytes(b)
            w.uint(chunk_id)
        w.bytes(body.out)
        return bytes(w.out)

    def save(self, path):
        data = self.to_bytes()
        with open(path, 'wb') as f:
            f.write(data)
        return len(data)

    # ------------------------------------------------------------------ helpers
    def side_name(self, i):
        return self.sides[i].get('playerName')

    def iter_scripts(self):
        """(side index, group name or None, script) of every script."""
        for i, lst in enumerate(self.script_lists):
            for item in lst.items:
                if isinstance(item, Script):
                    yield i, None, item
                else:
                    for s in item.scripts:
                        yield i, item.name, s


def load(path):
    return MapModel(MapFile.load(path))


def decompressed(path):
    raw = open(path, 'rb').read()
    return refpack_decode(raw[8:]) if raw[:4] == b'EAR\0' else raw


def roundtrip(path):
    """Whether the model writes the file back as it was (decompressed)."""
    return load(path).to_bytes() == decompressed(path)


if __name__ == '__main__':
    for p in sys.argv[1:]:
        print(os.path.basename(p), 'round trip', 'OK' if roundtrip(p) else 'DIFFERS')
