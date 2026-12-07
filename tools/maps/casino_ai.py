"""The game's skirmish AI on the Casino maps, and what it does about the casinos.

A computer player takes the scripts and teams of the map's skirmish side of its faction (SidesList::
prepareForMP_or_Skirmish, Player::initFromDict). Casino - Resurrection Six v14 has no skirmish sides, so on it and on
the maps made from it computer players do nothing at all. The engine reads the game's Data\\Scripts\\SkirmishScripts.scb
only when no skirmish side of the map has scripts of its own; so that computer players do something about the casinos,
the maps carry the game's twelve skirmish sides with the game's own scripts and teams, read from the player's
SkirmishScripts.scb when the map is made, and every side gets four teams of its basic infantry (the unit of its tech
capture team), each built while its job is there and one at a time:
- Casino Island, one: goes into its island's casino while that stands (CasinoStage's casino in its inner perimeter);
- Casino Middle and Casino Far, one each: go into the middle casino that a walk from its island reaches first, or
  second (on the clover: its flower's and the hub's), while that stands;
- Casino Oil, two: while unowned oil derricks stand on its island or by its first middle casino, get the capture
  upgrade and take them, as the game's tech capture team takes tech buildings.
They use no counters or flags: every computer player has its own copy of its side's (about 15 counters and 17 flags),
and the engine holds 4096 of each for the whole game (256 before engine a97a91ee2), the map's own scripts included
(mapcheck counts how many computer players fit). The engine gives a counter or flag its place when a script first uses it, and a computer
player's scripts run after PlyrCivilian's; so PlyrCivilian's first script asks after every counter and flag of the
map in the first frame, and then turns itself off: the casinos keep theirs however many computer players play, and
computer players beyond what the rest holds lose some of their own (ScriptEngine::allocateCounter).

What the game's AI needs of a map, and the maps get: InnerPerimeter<k> and OuterPerimeter<k> around every start,
CombatZone (all of the map), and the approach paths Center<k>, Flank<k> and Backdoor<k> into every start, here one
path with all three labels: an island has one way in.

The first human player takes a copy of the scripts of the map's first civilian side (Player::initFromDict); with
skirmish scripts in the map, PlyrCivilian's casino scripts would run twice. CasinoStage, which has none, goes first.
It is no human player (casino_ring.sides_and_teams): the copy goes on the side after the taker's own, which for
CasinoStage is PlyrCivilian, and the map's scripts were gone in every network game until it changed.
That copy is how a game gets its music: with the standard file, the first human takes its civilian scripts, which
play every player's faction's music; with skirmish scripts in the map, the file is not read. So PlyrCivilian gets
those scripts itself, their names qualified as the engine would (" Music" after them), and runs them once.

The source's toxin facility corner (which the maps now leave out) has two tunnel networks on teamToxicRebels, which a
network game drops (only the civilian sides' default teams stay), so they go to the neutral player, which has no tunnel
system: their TunnelContain has no list of riders, and the first hunt with a command button that scans past them (the
game's tech capture teams, the Casino Oil team) crashes the game (PartitionFilterStealthedAndUndetected::allow; engine
fix 84a083d34). With computer players the maps put every tunnel network on a team a network game keeps: its side's
default team, or PlyrCivilian's.
"""

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import mapmodel  # noqa: E402
from mapfile import DICT_ASCIISTRING, DICT_BOOL, DICT_INT, DICT_UNICODESTRING, MapFile, Reader  # noqa: E402
from mapmodel import Area, Group, Script, Side, dict_get, dict_set  # noqa: E402

GREATER_EQUAL = 3          # Parameter::GREATER_EQUAL
CASINO = 'AsianNightClub'
DERRICK = 'TechOilDerrick'
STAGE_SIDE = 'CasinoStage'
INNER = 500.0              # the inner perimeter: round the start (the island, its casino and its derrick)
OUTER = (-600.0, 100.0, 500.0)    # the outer one: this far round the island's axis between these points of it (from
#                                   its start, outwards): its island, its neck, the plateau before it, and not the
#                                   islands beside it, else every unit of a neighbour would be in its base
PLAZA = 420.0              # a middle casino's area: the casino and its six derricks
APPROACH_LABELS = ('Center', 'Flank', 'Backdoor')
PRIORITY = {'Island': 900, 'Oil': 800, 'Middle': 700, 'Far': 500}
TEAM_SCRIPT_KEYS = ('teamOnIdleScript', 'teamOnDestroyedScript', 'teamOnUnitDestroyedScript', 'teamEnemySightedScript',
                    'teamAllClearScript')


class SkirmishFile:
    """The game's skirmish AI file: its sides in order, their script lists and teams."""

    def __init__(self, path):
        mf = MapFile.load(path)
        by = {c.name: c for c in mf.chunks}
        parser = mapmodel.MapModel.__new__(mapmodel.MapModel)
        parser.mf = mf
        r = Reader(by['ScriptsPlayers'].data)
        with_dicts = r.int() if by['ScriptsPlayers'].version >= 2 else 0
        self.names = []
        for _ in range(r.int()):
            self.names.append(r.string())
            if with_dicts:
                mf.read_dict(r)
        chunks = MapFile.read_chunks(by['PlayerScriptsList'].data, 0, len(by['PlayerScriptsList'].data), mf.names)
        self.lists = {name: parser.parse_script_list(c) for name, c in zip(self.names, chunks)}
        self.teams = {}
        r = Reader(by['ScriptTeams'].data)
        while not r.at_end():
            t = mf.read_dict(r)
            self.teams.setdefault(dict_get(t, 'teamOwner'), []).append(t)
        self.sides = [n for n in self.names if n.startswith('Skirmish')]
        # One of every condition and action the file uses, to make new ones of the right kind.
        self.conditions, self.actions = {}, {}
        for lst in self.lists.values():
            for s in scripts_of(lst.items):
                self.version = s.version
                for group in s.ors:
                    for c in group:
                        self.conditions.setdefault(c.name, c)
                for a in s.actions:
                    self.actions.setdefault(a.name, a)

    def op(self, kind, name, *values):
        o = (self.conditions if kind == 'if' else self.actions)[name].copy()
        assert len(values) == len(o.params), (name, values, [p.type_name for p in o.params])
        for p, v in zip(o.params, values):
            p.int, p.real, p.string = 0, 0.0, ''
            if isinstance(v, str):
                p.string = v
            elif isinstance(v, float):
                p.real = v
            else:
                p.int = int(v)
        return o


def scripts_of(items):
    for item in items:
        if isinstance(item, Group):
            yield from item.scripts
        else:
            yield item


def polygon(cx, cy, r, sides=16):
    return [(int(round(cx + r * math.cos(2 * math.pi * j / sides))), int(round(cy + r * math.sin(2 * math.pi * j / sides))), 0)
            for j in range(sides)]


def capsule(sx, sy, axis, u0, u1, r, steps=8):
    """The points within r of the segment of the axis through (sx, sy) from u0 to u1 along it."""
    a = math.radians(axis)
    ux, uy = math.cos(a), math.sin(a)
    ends = ((sx + u1 * ux, sy + u1 * uy, a + math.pi / 2), (sx + u0 * ux, sy + u0 * uy, a - math.pi / 2))
    return [(int(round(x + r * math.cos(t - math.pi * j / steps))), int(round(y + r * math.sin(t - math.pi * j / steps))), 0)
            for x, y, t in ends for j in range(steps + 1)]


# ---------------------------------------------------------------------- what a side does about the casinos
class SideCasinoAI:
    def __init__(self, sk, side, layout):
        self.sk, self.side, self.L = sk, side, layout
        lst = sk.lists[side]
        teams = sk.teams.get(side, [])
        # Its tech capture team: of one kind of infantry (not the big one with tanks), the smallest.
        tech = sorted((t for t in teams if (dict_get(t, 'teamOnCreateScript') or '').endswith(' Tech Capture Sequential')
                       and not dict_get(t, 'teamUnitType2')), key=lambda t: dict_get(t, 'teamUnitMaxCount1') or 0)
        if not tech:
            raise ValueError(f'{side}: no tech capture team')
        self.template = tech[0]
        self.prefix = dict_get(tech[0], 'teamOnCreateScript')[:-len(' Tech Capture Sequential')]
        self.unit = dict_get(tech[0], 'teamUnitType1')
        self.button = self.upgrade = None
        for s in scripts_of(lst.items):
            for a in s.actions:
                if a.name == 'TEAM_HUNT_WITH_COMMAND_BUTTON' and 'CaptureBuilding' in a.params[1].string and not self.button:
                    self.button = a.params[1].string
                if a.name == 'AI_PLAYER_BUILD_UPGRADE' and 'Capture' in a.params[1].string and not self.upgrade:
                    self.upgrade = a.params[1].string
        if not self.button or not self.upgrade:
            raise ValueError(f'{side}: no capture button or upgrade')

    def name(self, *words):
        return ' '.join((self.prefix, 'Casino') + words)

    def script(self, name, ors, actions, subroutine=1, one_shot=0):
        s = Script(name, active=1, one_shot=one_shot, subroutine=subroutine)
        s.version = self.sk.version
        s.ors = ors
        s.actions = actions
        return s

    def team(self, job, count, condition, on_create):
        t = [list(e) for e in self.template if not e[0].startswith(('teamUnitType', 'teamUnitMinCount', 'teamUnitMaxCount',
                                                                     'teamGenericScriptHook')) and e[0] not in TEAM_SCRIPT_KEYS]
        dict_set(t, 'teamName', DICT_ASCIISTRING, self.name(job, 'Team'))
        dict_set(t, 'teamUnitType1', DICT_ASCIISTRING, self.unit)
        dict_set(t, 'teamUnitMinCount1', DICT_INT, count)
        dict_set(t, 'teamUnitMaxCount1', DICT_INT, count)
        dict_set(t, 'teamProductionPriority', DICT_INT, PRIORITY[job])
        dict_set(t, 'teamProductionPrioritySuccessIncrease', DICT_INT, 0)
        dict_set(t, 'teamProductionPriorityFailureDecrease', DICT_INT, 10)
        dict_set(t, 'teamInitialIdleFrames', DICT_INT, 0)
        dict_set(t, 'teamMaxInstances', DICT_INT, 1)
        dict_set(t, 'teamIsAIRecruitable', DICT_BOOL, False)
        dict_set(t, 'teamProductionCondition', DICT_ASCIISTRING, condition)
        dict_set(t, 'teamOnCreateScript', DICT_ASCIISTRING, on_create)
        return t

    def has(self, owner, thing, area):
        return self.sk.op('if', 'PLAYER_HAS_COMPARISON_UNIT_TYPE_IN_TRIGGER_AREA', owner, GREATER_EQUAL, 1, thing, area)

    def at_start(self, k):
        return self.sk.op('if', 'START_POSITION_IS', '<This Player>', k)

    def build(self):
        """The new script items and teams of the side."""
        op, L, n = self.sk.op, self.L, self.L.n
        team = '<This Team>'
        firsts = [L.plazas_by_ground(i)[0] for i in range(n)]
        seconds = [L.plazas_by_ground(i)[1] for i in range(n)]
        group = Group(self.name('Jobs'), 1, 0)
        items, teams = [group], []

        def steps(name, thing, area, last):
            return self.script(name, [[op('if', 'CONDITION_TRUE')]], [
                op('do', 'TEAM_MOVE_TOWARDS_NEAREST_OBJECT_TYPE', team, thing, area), last])

        # Its island's casino.
        group.scripts.append(self.script(self.name('Island Build'), [[self.has(STAGE_SIDE, CASINO, '[Skirmish]MyInnerPerimeter')]],
                                         [op('do', 'NO_OP')]))
        group.scripts.append(self.script(self.name('Island Orders'), [[op('if', 'CONDITION_TRUE')]], [
            op('do', 'TEAM_EXECUTE_SEQUENTIAL_SCRIPT', team, self.name('Island Steps'))]))
        group.scripts.append(steps(self.name('Island Steps'), CASINO, '[Skirmish]MyInnerPerimeter',
                                   op('do', 'TEAM_GARRISON_NEAREST_BUILDING', team)))
        teams.append(self.team('Island', 1, self.name('Island Build'), self.name('Island Orders')))
        # The middle casinos a walk reaches first and second.
        for m in sorted(set(firsts) | set(seconds)):
            group.scripts.append(steps(self.name('Middle', str(m + 1), 'Steps'), CASINO, f'CasinoMiddle{m + 1}',
                                       op('do', 'TEAM_GARRISON_NEAREST_BUILDING', team)))
        for job, which in (('Middle', firsts), ('Far', seconds)):
            group.scripts.append(self.script(self.name(job, 'Build'), [
                [self.at_start(i + 1), self.has('PlyrCivilian', CASINO, f'CasinoMiddle{which[i] + 1}')] for i in range(n)],
                [op('do', 'NO_OP')]))
            ways = Group(self.name(job, 'Ways'), 1, 1)
            for i in range(n):
                ways.scripts.append(self.script(self.name(job, 'From Start', str(i + 1), 'Way'), [[self.at_start(i + 1)]], [
                    op('do', 'TEAM_EXECUTE_SEQUENTIAL_SCRIPT', team, self.name('Middle', str(which[i] + 1), 'Steps'))],
                    subroutine=0))
            items.append(ways)
            teams.append(self.team(job, 1, self.name(job, 'Build'), ways.name))
        # Unowned oil derricks on its island or by its first middle casino.
        group.scripts.append(self.script(self.name('Oil Build'), [[self.has('PlyrCivilian', DERRICK, '[Skirmish]MyInnerPerimeter')]] + [
            [self.at_start(i + 1), self.has('PlyrCivilian', DERRICK, f'CasinoMiddle{firsts[i] + 1}')] for i in range(n)],
            [op('do', 'NO_OP')]))
        group.scripts.append(self.script(self.name('Oil Orders'), [[op('if', 'CONDITION_TRUE')]], [
            op('do', 'AI_PLAYER_BUILD_UPGRADE', '<This Player>', self.upgrade),
            op('do', 'TEAM_EXECUTE_SEQUENTIAL_SCRIPT', team, self.name('Oil Steps'))]))
        group.scripts.append(steps(self.name('Oil Steps'), DERRICK, 'CombatZone',
                                   op('do', 'TEAM_HUNT_WITH_COMMAND_BUTTON', team, self.button)))
        teams.append(self.team('Oil', 2, self.name('Oil Build'), self.name('Oil Orders')))
        return items, teams


# ---------------------------------------------------------------------- the map
def side_dict(name):
    return [['playerName', DICT_ASCIISTRING, name], ['playerIsHuman', DICT_BOOL, False],
            ['playerDisplayName', DICT_UNICODESTRING, name], ['playerFaction', DICT_ASCIISTRING, 'Faction' + name[len('Skirmish'):]],
            ['playerAllies', DICT_ASCIISTRING, ''], ['playerEnemies', DICT_ASCIISTRING, '']]


def areas(layout, first_id):
    """The perimeters of every start, the combat zone and the middle casinos' areas."""
    out = []
    for i, (sx, sy) in enumerate(layout.starts):
        out.append(Area(f'InnerPerimeter{i + 1}', '', 0, 0, 0, 0, polygon(sx, sy, INNER)))
        out.append(Area(f'OuterPerimeter{i + 1}', '', 0, 0, 0, 0, capsule(sx, sy, layout.angles[i], *OUTER)))
    h2 = int(round(2 * layout.half))
    out.append(Area('CombatZone', '', 0, 0, 0, 0, [(0, 0, 0), (h2, 0, 0), (h2, h2, 0), (0, h2, 0)]))
    for m, (px, py) in enumerate(layout.plazas):
        out.append(Area(f'CasinoMiddle{m + 1}', '', 0, 0, 0, 0, polygon(px, py, PLAZA)))
    for j, area in enumerate(out):
        area.id = first_id + j
    return out


def approach_paths(model, layout):
    """Waypoints and links of the way into every start, with the three labels of the game's approach paths."""
    template = next((o for o in model.objects if o.is_waypoint and o.get('waypointPathLabel1') is not None),
                    next(o for o in model.objects if o.is_waypoint and o.get('waypointName') == 'Player_1_Start'))
    next_id = max(o.get('waypointID') for o in model.objects if o.is_waypoint) + 1
    objects, links = [], []
    for i in range(layout.n):
        previous = None
        for j, (x, y) in enumerate(layout.approach(i)):
            w = template.copy()
            w.x, w.y, w.z = x, y, 0.0
            name = f'AI Approach {i + 1} {j + 1}'
            w.set('waypointName', DICT_ASCIISTRING, name)
            w.set('uniqueID', DICT_ASCIISTRING, name)
            w.set('waypointID', DICT_INT, next_id)
            for k, label in enumerate(APPROACH_LABELS):
                w.set(f'waypointPathLabel{k + 1}', DICT_ASCIISTRING, f'{label}{i + 1}')
            objects.append(w)
            if previous is not None:
                links.append((previous, next_id))
            previous = next_id
            next_id += 1
    return objects, links


def qualified(items, suffix):
    """Copies of script items with the suffix after the names that the engine qualifies (Parameter::qualify)."""
    out = []
    for item in items:
        c = item.copy()
        if isinstance(c, Group):
            c.name += suffix
        for s in (c.scripts if isinstance(c, Group) else [c]):
            s.name += suffix
            for op in s.all_ops():
                for p in op.params:
                    if p.type_name in ('SCRIPT', 'SCRIPT_SUBROUTINE', 'COUNTER', 'FLAG') or \
                            (p.type_name == 'TEAM' and p.string != '<This Team>'):
                        p.string += suffix
        out.append(c)
    return out


def reserve(sk, model, civ_index):
    """The script that gives the map's own counters and flags their places before any computer player's: every one
    asked after in an OR of its own, all false in the first frame, then the script turns itself off."""
    counters, flags = [], []
    for lst in model.script_lists:
        for s in scripts_of(lst.items):
            for op in s.all_ops():
                for p in op.params:
                    if p.type_name == 'COUNTER' and p.string not in counters:
                        counters.append(p.string)
                    elif p.type_name == 'FLAG' and p.string not in flags:
                        flags.append(p.string)
    name = 'Reserve The Map Counters And Flags'
    s = Script(name, active=1, one_shot=0, subroutine=0)
    s.version = sk.version
    s.ors = [[sk.op('if', 'COUNTER', c, 2, -1)] for c in counters] + [[sk.op('if', 'FLAG', f, 1)] for f in flags]
    off = sk.op('do', 'DISABLE_SCRIPT', name)
    s.false_actions = [mapmodel.Op('ScriptActionFalse', off.version, off.type, off.name, off.params)]
    model.script_lists[civ_index].items.insert(0, s)
    return len(counters), len(flags)


def tunnels_kept_owned(model):
    """Every tunnel network on a team that a network game drops goes to a team it keeps, so that a player with a
    tunnel system owns it."""
    civilian = {s.get('playerName') for s in model.sides if s.get('playerFaction') == 'FactionCivilian'}
    kept = {'team' + side for side in civilian}
    owner = {dict_get(t, 'teamName'): dict_get(t, 'teamOwner') for t in model.teams}
    moved = 0
    for o in model.objects:
        if 'TunnelNetwork' not in o.name or o.get('originalOwner') in kept:
            continue
        side = owner.get(o.get('originalOwner'))
        o.set('originalOwner', DICT_ASCIISTRING, 'team' + side if side in civilian else 'teamPlyrCivilian')
        moved += 1
    return moved


def add(model, layout, skirmish_path):
    """Give the map the game's skirmish AI with the casino teams, and what the AI needs of a map."""
    sk = SkirmishFile(skirmish_path)
    names = [s.get('playerName') for s in model.sides]
    civ = names.index('PlyrCivilian')
    music = qualified(sk.lists['PlyrCivilian'].items, ' Music')
    model.script_lists[civ].items += music
    reserved = reserve(sk, model, civ)
    # CasinoStage, without scripts, goes before the other civilian sides: the first human takes a copy of the first's.
    order = [names.index('')] + [names.index(STAGE_SIDE)] + [k for k, n in enumerate(names) if n not in ('', STAGE_SIDE)]
    model.sides = [model.sides[k] for k in order]
    model.script_lists = [model.script_lists[k] for k in order]
    added_scripts = 0
    for side in sk.sides:
        lst = mapmodel.ScriptList(sk.lists[side].version)
        lst.items = [item.copy() for item in sk.lists[side].items]
        items, teams = SideCasinoAI(sk, side, layout).build()
        lst.items += items
        added_scripts += sum(1 for _ in scripts_of(items))
        model.sides.append(Side(side_dict(side), []))
        model.script_lists.append(lst)
        model.teams += [[list(e) for e in t] for t in sk.teams.get(side, [])] + teams
    first_id = max((a.id for a in model.areas), default=0) + 1
    model.areas += areas(layout, first_id)
    objects, links = approach_paths(model, layout)
    model.objects += objects
    model.links += links
    tunnels = tunnels_kept_owned(model)
    return {'skirmish sides': len(sk.sides), 'casino AI scripts per side': added_scripts // len(sk.sides),
            'approach waypoints': len(objects), 'music scripts': sum(1 for _ in scripts_of(music)),
            'tunnel networks moved off dropped teams': tunnels,
            'map counters and flags reserved first': '%d and %d' % reserved}
