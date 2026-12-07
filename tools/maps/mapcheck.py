"""Static checks of a scripted map, without the game: every name a script uses exists, and the map stays within the
engine's limits for the number of players it is made for.

    problems, warnings, stats = check(model, players, map_str_labels)

A problem would break the map; a warning is what the map's author did too (a team that a network game does not keep,
a unit a script deletes before anything made it).
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mapmodel import Group, Script  # noqa: E402

MAX_COUNTERS = 4095         # ScriptEngine.h MAX_COUNTERS 4096 (256 before engine a97a91ee2), counter 0 means none
MAX_FLAGS = 4095
MAX_PLAYER_COUNT = 64       # GameCommon.h with the authoritative server
MAX_MAP_DIMENSION = 8192
MAX_MAP_AREA = 4096 * 4096
SPECIAL_SIDES = {'<This Player>', '<Local Player>', "<This Player's Enemy>", 'ThePlayer', ''}
SPECIAL_TEAMS = {'<This Team>', '<Any Team>', 'teamThePlayer'}
SPECIAL_UNITS = {'<This Object>', '<Any Object>', ''}
CREATES_UNIT = {'CREATE_NAMED_ON_TEAM_AT_WAYPOINT', 'UNIT_SPAWN_NAMED_LOCATION_ORIENTATION', 'CREATE_OBJECT'}


def is_skirmish(side):
    """A skirmish side: the scripts and teams the engine copies to every computer player of its faction."""
    return side.get('playerFaction') not in ('', 'FactionCivilian', None)


def list_scripts(i, lst):
    for item in lst.items:
        if isinstance(item, Script):
            yield i, None, item
        else:
            yield i, item, None
            for s in item.scripts:
                yield i, item, s


def all_scripts(model):
    """The map's own scripts: those of every side that is not a skirmish side."""
    for i, lst in enumerate(model.script_lists):
        if i < len(model.sides) and is_skirmish(model.sides[i]):
            continue
        yield from list_scripts(i, lst)


def network_script_copy(model):
    """The map's side whose scripts a network game replaces, and the side that replaces them, or None.

    A network game keeps the map's civilian sides in their order and adds the slots after them; the neutral side,
    which is not civilian, goes to the end (SidesList::prepareForMP_or_Skirmish, validateSides), while the neutral
    player stays first in the list of players. The first side marked human takes a copy of the first civilian side's
    scripts and puts it on the side whose index is its player's, deleting that side's own (Player::initFromDict).
    For a slot that is a slot's side; for a civilian side marked human it is the civilian side after it."""
    kept = [s for s in model.sides if s.get('playerFaction') == 'FactionCivilian']
    player = 1                                          # the neutral player is the first
    for s in kept:
        if not s.get('playerName'):
            continue                                    # a civilian neutral side would stay, and make no player
        if s.get('playerIsHuman'):
            return (s, kept[player]) if player < len(kept) else None
        player += 1
    return None


def check(model, players, str_labels, inherited=None):
    """inherited: the (kind, name) pairs that the source map has wrong as well; they are only warnings."""
    problems, warnings = [], []
    inherited = inherited or set()
    found = set()
    stats = {}
    side_names = [s.get('playerName') for s in model.sides]
    civilian = [s.get('playerName') for s in model.sides if s.get('playerFaction') == 'FactionCivilian']
    runtime_sides = len(civilian) + players + 2      # civilian sides, slots, ReplayObserver, neutral
    stats['players at run time'] = runtime_sides
    if runtime_sides > MAX_PLAYER_COUNT:
        problems.append(f'{runtime_sides} players at run time (civilian sides {len(civilian)} + {players} slots + 2), the engine holds {MAX_PLAYER_COUNT}')
    copy = network_script_copy(model)
    if copy is not None:
        taker, lost = copy
        lost_items = model.script_lists[model.sides.index(lost)].items
        if lost_items:
            problems.append(f'side {taker.get("playerName")!r} is marked human: in a network game it puts a copy of '
                            f'{civilian[0]!r}\'s scripts over those of {lost.get("playerName")!r}, which loses its '
                            f'{len(lost_items)} groups and scripts')
    if model.width > MAX_MAP_DIMENSION or model.height > MAX_MAP_DIMENSION or model.width * model.height > MAX_MAP_AREA:
        problems.append(f'map {model.width}x{model.height} beyond the engine limits')

    waypoints, labels, objects = set(), set(), set()
    for o in model.objects:
        if o.is_waypoint:
            name = o.get('waypointName')
            if name in waypoints:
                problems.append(f'two waypoints named {name!r}')
            waypoints.add(name)
            for k in ('waypointPathLabel1', 'waypointPathLabel2', 'waypointPathLabel3'):
                if o.get(k):
                    labels.add(o.get(k))
        elif o.get('objectName'):
            if o.get('objectName') in objects:
                problems.append(f'two objects named {o.get("objectName")!r}')
            objects.add(o.get('objectName'))
    for k in range(1, players + 1):
        if f'Player_{k}_Start' not in waypoints:
            problems.append(f'no Player_{k}_Start')
    if f'Player_{players + 1}_Start' in waypoints:
        problems.append(f'Player_{players + 1}_Start makes the map one for more players')
    areas = [a.name for a in model.areas]
    if len(set(areas)) != len(areas):
        problems.append('two areas with one name')
    areas = set(areas)

    scripts, groups = {}, set()
    for _, g, s in all_scripts(model):
        if s is None:
            groups.add(g.name)
        else:
            scripts[s.name] = scripts.get(s.name, 0) + 1
    for name, count in scripts.items():
        if count > 1:
            found.add(('two scripts named', name))
            (warnings if ('two scripts named', name) in inherited else problems).append(f'{count} scripts named {name!r}')
    subroutine_groups = {g.name for _, g, s in all_scripts(model) if s is None and g.subroutine}
    subroutine_scripts = {s.name for _, _, s in all_scripts(model) if s is not None and s.subroutine}

    teams = {d_get(t, 'teamName') for t in model.teams}
    runtime_teams = {'team' + n for n in civilian} | {f'teamplayer{p}' for p in range(players)} | {'team', 'teamReplayObserver'}
    sides = set(side_names) | {f'player{p}' for p in range(players)} | SPECIAL_SIDES | {'ReplayObserver'}

    created = set()
    counters, flags = set(), set()
    for _, _, s in all_scripts(model):
        if s is None:
            continue
        for op in s.all_ops():
            if op.name in CREATES_UNIT:
                for p in op.params:
                    if p.type_name == 'UNIT':
                        created.add(p.string)
            for p in op.params:
                if p.type_name == 'COUNTER':
                    counters.add(p.string)
                elif p.type_name == 'FLAG':
                    flags.add(p.string)
    stats['scripts'] = sum(scripts.values())
    stats['groups'] = len(groups)
    stats['counters'] = len(counters)
    stats['flags'] = len(flags)
    if len(counters) > MAX_COUNTERS:
        problems.append(f'{len(counters)} counters, the engine holds {MAX_COUNTERS}')
    if len(flags) > MAX_FLAGS:
        problems.append(f'{len(flags)} flags, the engine holds {MAX_FLAGS}')

    unknown = {}

    def miss(kind, value, where, problem=True):
        key = (kind, value)
        if key in unknown:
            return
        unknown[key] = where
        found.add(key)
        if key in inherited:
            problem = False
        (problems if problem else warnings).append(f'{kind} {value!r} unknown ({where})')

    for side_index, g, s in all_scripts(model):
        if s is None:
            continue
        where = f'{g.name + ": " if g else ""}{s.name}'
        for op in s.all_ops():
            if op.name == 'CALL_SUBROUTINE':
                v = op.params[0].string
                if v not in subroutine_groups and v not in subroutine_scripts:
                    miss('subroutine', v, where)
            for p in op.params:
                t, v = p.type_name, p.string
                if t in ('SCRIPT', 'SCRIPT_SUBROUTINE') and v not in scripts and v not in groups:
                    miss('script', v, where)
                elif t == 'WAYPOINT' and v not in waypoints:
                    miss('waypoint', v, where)
                elif t == 'WAYPOINT_PATH' and v not in labels:
                    miss('waypoint path', v, where)
                elif t == 'TRIGGER_AREA' and v not in areas:
                    miss('area', v, where)
                elif t == 'SIDE' and v not in sides:
                    miss('side', v, where)
                elif t == 'TEAM' and v not in SPECIAL_TEAMS:
                    if v not in teams and v not in runtime_teams:
                        miss('team', v, where)
                    elif v not in runtime_teams:
                        miss('team that a network game drops', v, where, problem=False)
                elif t == 'UNIT' and v not in SPECIAL_UNITS and v not in objects and v not in created:
                    miss('unit nothing makes', v, where)
                elif t == 'LOCALIZED_TEXT' or (t == 'TEXT_STRING' and v.startswith('SCRIPT:')):
                    if v.startswith('SCRIPT:') and str_labels is not None and v not in str_labels:
                        miss('text', v, where)
    check_skirmish(model, players, areas, waypoints, labels, runtime_teams, sides, len(counters), len(flags),
                   problems, warnings, stats)
    stats['found'] = found
    return problems, warnings, stats


SKIRMISH_AREAS = {'[Skirmish]MyInnerPerimeter', '[Skirmish]MyOuterPerimeter', '[Skirmish]EnemyInnerPerimeter',
                  '[Skirmish]EnemyOuterPerimeter'}


def check_skirmish(model, players, areas, waypoints, labels, runtime_teams, sides, map_counters, map_flags,
                   problems, warnings, stats):
    """The skirmish sides: every computer player gets a copy of its side's scripts and teams, their names with its
    start index, so names are a side's own. What the game's own scripts lack is only counted; the casino ones
    (casino_ai: ' Casino ' in their names) must be whole. Also how many computer players the counters and flags hold."""
    skirmish = [(i, s.get('playerName')) for i, s in enumerate(model.sides) if is_skirmish(s)]
    if not skirmish:
        return
    side_counters, side_flags, game_gaps = [], [], 0
    for i, side in skirmish:
        lst = model.script_lists[i]
        names, groups = {}, set()
        for _, g, s in list_scripts(i, lst):
            if s is None:
                groups.add(g.name)
            else:
                names[s.name] = names.get(s.name, 0) + 1
        for name, count in names.items():
            if count > 1 and ' Casino ' in name:
                problems.append(f'{side}: {count} scripts named {name!r}')
            elif count > 1:
                game_gaps += 1
        own_teams = {d_get(t, 'teamName') for t in model.teams if d_get(t, 'teamOwner') == side}
        for t in model.teams:
            if d_get(t, 'teamOwner') != side:
                continue
            for key in ('teamProductionCondition', 'teamOnCreateScript'):
                v = d_get(t, key)
                if v and v not in names and v not in groups:
                    if ' Casino ' in d_get(t, 'teamName'):
                        problems.append(f'{side}: team {d_get(t, "teamName")!r} names {key} {v!r}, which the side lacks')
                    else:
                        game_gaps += 1
        counters, flags = set(), set()
        for _, g, s in list_scripts(i, lst):
            if s is None:
                continue
            ours = ' Casino ' in s.name
            for op in s.all_ops():
                for p in op.params:
                    t, v = p.type_name, p.string
                    missing = None
                    if t == 'COUNTER':
                        counters.add(v)
                    elif t == 'FLAG':
                        flags.add(v)
                    elif t in ('SCRIPT', 'SCRIPT_SUBROUTINE') and v not in names and v not in groups:
                        missing = 'script'
                    elif t == 'TEAM' and v not in SPECIAL_TEAMS and v not in own_teams and v not in runtime_teams:
                        missing = 'team'
                    elif t == 'TRIGGER_AREA' and v not in areas and v not in SKIRMISH_AREAS:
                        missing = 'area'
                    elif t == 'WAYPOINT' and v not in waypoints:
                        missing = 'waypoint'
                    elif t == 'SIDE' and v not in sides and v != side:
                        missing = 'side'
                    if missing and ours:
                        problems.append(f'{side}: {s.name}: {missing} {v!r} unknown')
                    elif missing:
                        game_gaps += 1
        side_counters.append(len(counters))
        side_flags.append(len(flags))
    for k in range(1, players + 1):
        for need in (f'InnerPerimeter{k}', f'OuterPerimeter{k}'):
            if need not in areas:
                problems.append(f'no {need} for the computer players')
        for label in ('Center', 'Flank', 'Backdoor'):
            if f'{label}{k}' not in labels:
                problems.append(f'no approach path {label}{k} for the computer players')
    if 'CombatZone' not in areas:
        problems.append('no CombatZone for the computer players')
    # A tunnel network that a network game gives to the neutral player (no tunnel system, so no list of riders)
    # crashes the first hunt with a command button that scans past it (PartitionFilterStealthedAndUndetected).
    kept = {'team' + s.get('playerName') for s in model.sides if s.get('playerFaction') == 'FactionCivilian'}
    for o in model.objects:
        if 'TunnelNetwork' in o.name and o.get('originalOwner') not in kept:
            problems.append(f'tunnel network {o.get("objectName") or o.name!r} on {o.get("originalOwner")!r}, which a '
                            f'network game drops: the neutral player gets it and a computer player\'s hunt crashes on it')
    stats['skirmish sides'] = len(skirmish)
    if not max(side_counters) or not max(side_flags):
        stats['skirmish scripts'] = "the game's own, read when a game starts"
        return
    stats['names the game AI uses that the map lacks'] = game_gaps
    stats['counters of a computer player'] = f'{min(side_counters)}-{max(side_counters)}'
    stats['flags of a computer player'] = f'{min(side_flags)}-{max(side_flags)}'
    fit = min((MAX_COUNTERS - map_counters) // max(side_counters), (MAX_FLAGS - map_flags) // max(side_flags))
    stats['computer players the counters and flags hold'] = fit
    if fit < players - 1:
        warnings.append(f'the counters and flags hold whole scripts for {fit} computer players, not {players - 1}: '
                        f'the map uses {map_counters} of {MAX_COUNTERS} counters, a computer player up to {max(side_counters)}')


def d_get(d, key):
    for k, _, v in d:
        if k == key:
            return v
    return None


def check_blend_tiles(bt):
    """Tiles and blends point into the map's own tables."""
    problems = []
    top = max(c['first'] + c['num'] for c in bt.classes) * 4
    if any(t < 0 or t >= top for t in bt.tiles):
        problems.append('a tile outside the texture classes')
    nb = len(bt.blended)
    if any(b < 0 or b >= nb for b in bt.blends) or any(b < 0 or b >= nb for b in bt.extra):
        problems.append('a blend outside the table of blended tiles')
    if any(b is not None and not (0 <= b[0] < top) for b in bt.blended):
        problems.append('a blended tile outside the texture classes')
    if nb > 16192:
        problems.append(f'{nb} blended tiles, the engine holds 16192')
    return problems
