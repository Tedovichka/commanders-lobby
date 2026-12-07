"""Casino maps for 16, 24 and 32 players, made from Casino - Resurrection Six v14 by Haubibban & cetx.

    python3 casino_ring.py <folder of Casino - Resurrection Six v14> <custom maps folder> [--layout clover]
                           [--ai <the game's Data/Scripts/SkirmishScripts.scb>] [16 24 32]

The folder of the source holds "Casino - Resurrection Six v14.map" and its map.str (the author's pack
Casino-ResurrectionPackv6.zip). Each map goes to <custom maps folder>/<its name>/ with its .map, map.str and
preview .tga, as the lobby serves custom maps. Only this script is in the repository, not the maps. With --ai the
maps carry the game's skirmish AI, which the source lacks, and teams that use the casinos (casino_ai). Two layouts:
- ring (Casino Resurrection <n>): a ring of islands around a central plateau with a plaza for every middle casino
  (3, 4 and 5 of them), casino_terrain.Layout;
- clover (Casino Clover <n>): four flowers of n/4 islands, each around its own middle casino, joined by causeways
  to the source's middle with the fifth, casino_clover.CloverLayout.

The larger maps keep the source's islands, casinos, prizes, middle casino, oil cycle, balance and intros, but not its
easter eggs (the four corners and the scripts that serve them):
- the ground: casino_terrain, from the layout;
- objects, waypoints and areas: casino_objects;
- scripts: casino_scripts (every island's and player's scripts made for n, the island's player found at the start,
  several middle casinos), checked against the source by casino_scripts.self_check;
- sides: the source's neutral, PlyrCivilian and CasinoP0 (the intros' actor), and CasinoStage, through which an
  island's casino gives what it makes to the island's player. CasinoP1..5 are gone: see casino_scripts.
Every map is checked by mapcheck before it is written.
"""

import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import blendtiles  # noqa: E402
import casino_ai  # noqa: E402
import casino_clover  # noqa: E402
import casino_objects  # noqa: E402
import casino_scripts  # noqa: E402
import casino_terrain  # noqa: E402
import mapcheck  # noqa: E402
import mapimage  # noqa: E402
import mapmodel  # noqa: E402
from mapfile import Chunk  # noqa: E402
from mapmodel import ScriptList, Side, dict_set  # noqa: E402

SOURCE_MAP = 'Casino - Resurrection Six v14.map'
SIZES = (16, 24, 32)
# The teams of the corners' easter eggs (the docks, the toxin facility), which the maps leave out.
EGG_TEAMS = {'teamDocks', 'teamToxicRebels', 'teamToxin Facility'}
DICT_BOOL, DICT_INT, DICT_ASCIISTRING, DICT_UNICODESTRING = 0, 1, 3, 4
# layout: its class, the map's name (its folder and files) and its title in the game
LAYOUTS = {
    'ring': (casino_terrain.Layout, 'Casino Resurrection {n}', 'Resurrection {n} - Casino by Haubibban & cetx'),
    'clover': (casino_clover.CloverLayout, 'Casino Clover {n}', 'Clover {n} - Casino by Haubibban & cetx'),
}


def folder_name(n, kind='ring'):
    return LAYOUTS[kind][1].format(n=n)


def title(n, kind='ring'):
    return LAYOUTS[kind][2].format(n=n)


# ---------------------------------------------------------------------- sides and teams
def sides_and_teams(src, n):
    by_name = {s.get('playerName'): s for s in src.sides}
    neutral, civ, actor = by_name[''], by_name['PlyrCivilian'], by_name['CasinoP0']
    civ = Side([list(e) for e in civ.dict], [])
    dict_set(civ.dict, 'playerEnemies', DICT_ASCIISTRING, 'CasinoP0')
    stage = Side([list(e) for e in actor.dict], [])
    dict_set(stage.dict, 'playerName', DICT_ASCIISTRING, casino_scripts.STAGE_SIDE)
    dict_set(stage.dict, 'playerDisplayName', DICT_UNICODESTRING, casino_scripts.STAGE_SIDE)
    dict_set(stage.dict, 'playerEnemies', DICT_ASCIISTRING, '')
    # A computer player, unlike the source's CasinoP sides. In a network game a side marked human takes a copy of the
    # first civilian side's scripts and puts it on the side whose index is its player's, deleting that side's own; the
    # neutral side moves to the end of the list while the neutral player stays first, so that is the next side
    # (Player::initFromDict, SidesList::validateSides). With --ai CasinoStage comes just before PlyrCivilian: as a
    # human it put its empty list over all of the map's scripts. mapcheck looks for this (network_script_copy).
    dict_set(stage.dict, 'playerIsHuman', DICT_BOOL, False)
    sides = [Side([list(e) for e in neutral.dict], []), civ, Side([list(e) for e in actor.dict], []), stage]

    teams = []
    by_team = {mapmodel.dict_get(t, 'teamName'): t for t in src.teams}
    for t in src.teams:
        name = mapmodel.dict_get(t, 'teamName')
        if re.match(r'^teamCasinoP[1-9]\d*$', name) or re.match(r'^teamplayer\d+$', name) or name in EGG_TEAMS:
            continue
        teams.append([list(e) for e in t])
        if name == 'teamCasinoP0':
            stage_team = [list(e) for e in by_team['teamCasinoP1']]
            dict_set(stage_team, 'teamName', DICT_ASCIISTRING, casino_scripts.STAGE_TEAM)
            dict_set(stage_team, 'teamOwner', DICT_ASCIISTRING, casino_scripts.STAGE_SIDE)
            teams.append(stage_team)
    for p in range(n):
        t = [list(e) for e in by_team['teamplayer0']]
        dict_set(t, 'teamName', DICT_ASCIISTRING, f'teamplayer{p}')
        teams.append(t)
    return sides, teams


# ---------------------------------------------------------------------- map.str
def read_str(path):
    """The entries of a map.str: [label, [value lines]] in order (an entry may lack its END)."""
    text = open(path, encoding='latin-1').read().replace('\r\n', '\n')
    entries, cur = [], None
    for line in text.split('\n'):
        s = line.strip()
        if not s:
            continue
        if s == 'END':
            cur = None
        elif s.startswith('"'):
            if cur is None:
                raise ValueError(f'{path}: a string without a label: {line}')
            cur[1].append(line.strip())
        else:
            cur = [s, []]
            entries.append(cur)
    return entries


def make_str(src_path, n, mids, kind='ring'):
    entries = read_str(src_path)
    out = []
    drops_done = set()
    for label, value in entries:
        m = re.match(r'^SCRIPT:CasinoDrop(.+?)Player(\d+)$', label)
        if m:
            prize = m.group(1)
            if prize in drops_done:
                continue
            drops_done.add(prize)
            first = [v for lab, v in entries if lab == f'SCRIPT:CasinoDrop{prize}Player0'][0]
            for k in range(n):
                text = re.sub(r'(?i)\b(player) 1\b', lambda mm: f'{mm.group(1)} {k + 1}', first[0], count=1)
                out.append((f'SCRIPT:CasinoDrop{prize}Player{k}', [text]))
            continue
        if label == 'Resurrection Six - Casino by Haubibban & cetx':
            out.append((title(n, kind), [f'"{title(n, kind)}"']))
        elif label.startswith('Secondary Economy is available only when'):
            t = "Secondary Economy is available only when there're Oil Derricks in the middle!"
            out.append((t, [f'"{t}"']))
        elif label == 'SCRIPT:CasinoMiddle':
            for j in range(mids):
                out.append((f'SCRIPT:CasinoMiddle{j + 1}', [f'"Middle Casino {j + 1}: "']))
        elif label == 'SCRIPT:Observer_Check_Failed':
            out.append((label, [f'"Observer detected on player slot 1-{n}. \\n Please make sure you don\'t have any observers in these slots. \\n Otherwise the map will not work correctly."']))
        else:
            out.append((label, value))
    text = ''.join(f'{label}\r\n' + ''.join(v + '\r\n' for v in value) + 'END\r\n\r\n' for label, value in out)
    return text, {label for label, _ in out}


# ---------------------------------------------------------------------- preview
def preview(terrain, path, size=128):
    rgb = mapimage.terrain_colors(terrain.heights, terrain.width, terrain.height, casino_terrain.WATER_Z)
    small = mapimage.downscale(rgb, terrain.width, terrain.height, size)
    mapimage.write_tga(path, size, size, small)
    return rgb


# ---------------------------------------------------------------------- one map
def build(source_folder, out_folder, n, kind='ring', ai=None, log=print, png=None):
    """ai: the game's SkirmishScripts.scb, to give the map the game's skirmish AI and the casino teams."""
    src_path = os.path.join(source_folder, SOURCE_MAP)
    src = mapmodel.load(src_path)
    sbt = blendtiles.load_from_model(src)
    layout = LAYOUTS[kind][0](src, n)
    log(layout.describe())
    terrain = casino_terrain.Terrain(src, sbt, layout)
    placer = casino_objects.Placer(src, layout, terrain).place()
    builder = casino_scripts.ScriptBuilder(src, n, layout.mids, title=title(n, kind), dropped=placer.dropped)
    civ_items = builder.build()

    model = mapmodel.load(src_path)
    model.width, model.height, model.border = layout.width, layout.height, layout.border
    playable = int(round(2 * layout.half / casino_terrain.XY))
    model.boundaries = [(playable, playable)]
    model.heights = terrain.heights
    model.raw['BlendTileData'] = Chunk('BlendTileData', 8, terrain.bt.to_bytes())
    model.objects, model.areas, model.links = placer.objects, placer.areas, placer.links
    model.sides, model.teams = sides_and_teams(src, n)
    actor_scripts = src.script_lists[[s.get('playerName') for s in src.sides].index('CasinoP0')]
    civ_list = ScriptList(src.script_lists[1].version)
    civ_list.items = civ_items
    model.script_lists = [ScriptList(src.script_lists[0].version), civ_list, actor_scripts, ScriptList(src.script_lists[0].version)]
    if ai:
        log('  computer players: ' + ', '.join(f'{k} {v}' for k, v in casino_ai.add(model, layout, ai).items()))

    str_text, labels = make_str(os.path.join(source_folder, 'map.str'), n, layout.mids, kind)
    # What the source map has wrong as well is the author's, and only a warning here.
    src_labels = {label for label, _ in read_str(os.path.join(source_folder, 'map.str'))}
    _, _, src_stats = mapcheck.check(src, 6, src_labels)
    problems, warnings, stats = mapcheck.check(model, n, labels, inherited=src_stats['found'])
    stats.pop('found')
    problems += mapcheck.check_blend_tiles(terrain.bt)
    stats.update({'objects': len(model.objects), 'waypoint links': len(model.links), 'areas': len(model.areas),
                  'blended tiles': len(terrain.bt.blended)})
    if problems:
        raise SystemExit(f'{n} players: the map does not check:\n  ' + '\n  '.join(problems))

    name = folder_name(n, kind)
    folder = os.path.join(out_folder, name)
    os.makedirs(folder, exist_ok=True)
    size = model.save(os.path.join(folder, name + '.map'))
    with open(os.path.join(folder, 'map.str'), 'w', encoding='latin-1', newline='') as f:
        f.write(str_text)
    rgb = preview(terrain, os.path.join(folder, name + '.tga'))
    if png:
        mapimage.write_png(png, terrain.width, terrain.height, rgb)
    stats['file bytes'] = size
    log(f'{name}: ' + ', '.join(f'{k} {v}' for k, v in stats.items()))
    log(f'  {len(warnings)} warnings: as in the source (teams a network game drops, units deleted before made)'
        + (', and how many computer players the counters hold' if ai else ''))
    for w in warnings:
        if 'computer players' in w:
            log(f'  {w}')
    for note in sorted(set(builder.notes)):
        log(f'  {note}')
    # The written file reads back as written.
    again = mapmodel.load(os.path.join(folder, name + '.map'))
    assert again.to_bytes() == model.to_bytes()
    return stats, warnings


def main(argv):
    args = list(argv[1:])

    def option(name, default):
        if name not in args:
            return default
        i = args.index(name)
        value = args[i + 1] if i + 1 < len(args) else ''
        del args[i:i + 2]
        return value
    kind = option('--layout', 'ring')
    ai = option('--ai', None)
    if len(args) < 2 or kind not in LAYOUTS or ai == '':
        print(__doc__)
        return 2
    source_folder, out_folder = args[0], args[1]
    sizes = [int(a) for a in args[2:]] or list(SIZES)
    src = mapmodel.load(os.path.join(source_folder, SOURCE_MAP))
    count, diffs = casino_scripts.self_check(src)
    expected = ('EnterTheCasino', 'EnableEnterCasino', 'SpawnCasinoTeam', 'ShowTimerP', 'P6R', 'P7R')
    other = [d for d in diffs if not d[0].startswith(expected)]
    print(f'self check: {count - len(diffs)} of {count} source scripts made back exactly from the templates; '
          f'{len(diffs) - len(other)} are by pairs of island and player or for observer slots, written anew; '
          f'{len(other)} differ in order or where the source is not the same on every island:')
    for name, d in other:
        print(f'  {name}: {d[:160]}')
    for n in sizes:
        build(source_folder, out_folder, n, kind, ai)
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
