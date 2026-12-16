"""Writes into maps.json what the choice of a map shows of each map and the lobby cannot read itself:

    python3 map_facts.py <custom maps folder> <Zero Hour folder> <maps.json>            # writes them
    python3 map_facts.py <custom maps folder> <Zero Hour folder> <maps.json> --check    # only says where it differs

- "field": the width and height of the map's playable area in cells, its first border (HeightMapData), from the
  map itself: a custom one in its folder, one of the game in MapsZH.big. A map found in neither (a mod's) gets none
  here: tools/mods/mod-manifest.py writes a mod's into its maps-<id>.json.
- "kind": the section of the choice, for the maps whose kind the lobby does not see by itself (Catalog: a map of the
  game is official, one with a bot of its own is defense, one with two sides ours, any other custom one community).
  KINDS names them: the maps played together against an enemy that the map's own scripts lead (a player of the
  civilian faction, which the game keeps in a multiplayer match), and a defense map whose attacker is such a player.

Both lines go right after "maxPlayers" in each entry; the other lines stay as they are.
"""

import json
import os
import re
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mapfile import MapFile, Reader, refpack_decode  # noqa: E402

COOP = [
    'CO-OP_GC_AirF_Brutal_v1', 'CO-OP_GC_AirF_Easy_v1', 'CO-OP_GC_AirF_Hard_v1', 'CO-OP_GC_AirF_Medium_v1',
    'CO-OP_GC_Demo_Easy_v1', 'CO-OP_GC_Demo_Hard_v1', 'CO-OP_GC_Demo_Medium_v1',
    'CO-OP_GC_Infa_Easy_v1', 'CO-OP_GC_Infa_Hard_v1', 'CO-OP_GC_Infa_Medium_v1',
    'CO-OP_GC_Slth_Brutal_v1', 'CO-OP_GC_Slth_Easy_v1', 'CO-OP_GC_Slth_Hard_v1', 'CO-OP_GC_Slth_Medium_v1',
    'CO-OP_GC_SupW_Easy_v2', 'CO-OP_GC_SupW_Hard_v1', 'CO-OP_GC_SupW_Hard_v2', 'CO-OP_GC_SupW_Medium_v2',
    'Generals Challenge Battle', 'Hold The Line Battle', 'MD_ShellMap Battle(ScriptedAttackVersion)',
    'Ramps&Bridges Battle(ScriptedSkirmishVersion)', 'Rebel Uprise 2 [v3]', 'USA Coop Campaign 01- North-Korea Conflict',
    # cnclabs.com (17 Nov): the generals challenges for two, and Rebel Uprise
    'CO-OP_GC_Lazr_Brutal_v1', 'CO-OP_GC_Lazr_Easy_v1', 'CO-OP_GC_Lazr_Hard_v1', 'CO-OP_GC_Lazr_Medium_v1',
    'CO-OP_GC_Tank_Brutal_v1', 'CO-OP_GC_Tank_Easy_v1', 'CO-OP_GC_Tank_Hard_v1', 'CO-OP_GC_Tank_Medium_v1',
    'CO-OP_GC_USABoss_Brutal_v1', 'CO-OP_GC_USABoss_Easy_v1', 'CO-OP_GC_USABoss_Hard_v1', 'CO-OP_GC_USABoss_Medium_v1',
    'CO-OP_GC_USABoss_Brutal_v2', 'CO-OP_GC_USABoss_Easy_v2', 'CO-OP_GC_USABoss_Hard_v2', 'CO-OP_GC_USABoss_Medium_v2',
    'Rebel Uprise 0-1', 'Rebel Uprise 2 [v10]',
    # Missions for one or two people against one scripted computer player: their bot is locked (aod_bots.py), and
    # they are co-op rather than defense.
    'COOP - GLA vs AirF - Iranian Counterstrike ZH', 'COOP USA vs GLA - Cliffs of Dover ZH', 'COOP GLA vs CHI - Call of Dragon ZH',
    'Black Ops Agents - Operation Antidote', '[Mission] Operation Spring Shield',
]
KINDS = {**{folder: 'coop' for folder in COOP}, '! aod defend the dam final v2': 'defense'}


def big_files(path):
    data = open(path, 'rb').read()
    count = struct.unpack('>I', data[8:12])[0]
    pos, files = 16, {}
    for _ in range(count):
        offset, size = struct.unpack('>II', data[pos:pos + 8])
        end = data.index(b'\0', pos + 8)
        files[data[pos + 8:end].decode('latin-1').lower()] = (offset, size)
        pos = end + 1
    return data, files


def field_of(raw):
    """The first border of a map: its playable area, width and height in cells."""
    if raw[:4] == b'EAR\0':
        raw = refpack_decode(raw[8:])
    if raw[:4] != b'CkMp':
        raise ValueError('not a map file')
    r = Reader(raw, 4)
    names = {}
    for _ in range(r.int()):
        name = r.take(r.byte()).decode('latin-1')
        names[r.uint()] = name
    chunk = next(c for c in MapFile.read_chunks(raw, r.pos, len(raw), names) if c.name == 'HeightMapData')
    r = Reader(chunk.data)
    r.int(), r.int(), r.int()
    if r.int() < 1:
        raise ValueError('no border')
    return [r.int(), r.int()]


def facts(maps, custom, game):
    data, files = big_files(os.path.join(game, 'MapsZH.big'))
    out = {}
    for entry in maps:
        raw = None
        if entry.get('custom'):
            path = os.path.join(custom, entry['folder'], entry['folder'] + '.map')
            if os.path.isfile(path):
                raw = open(path, 'rb').read()
        else:
            name = entry['path'].lower().replace('/', '\\')
            key = f'{name}\\{name.split(chr(92))[-1]}.map'
            if key in files:
                offset, size = files[key]
                raw = data[offset:offset + size]
        lines = []
        if entry.get('folder') in KINDS:
            lines.append(f'"kind": "{KINDS[entry["folder"]]}"')
        if raw is not None:
            w, h = field_of(raw)
            lines.append(f'"field": [{w}, {h}]')
        out[entry['id']] = lines
    return out


def with_facts(text, facts_of):
    """maps.json with the lines of each entry's facts right after its "maxPlayers", old ones of them taken out."""
    out, entry = [], None
    for line in text.split('\n'):
        if line == '  {':
            entry = []
            out.append(line)
            continue
        if entry is None or line not in ('  }', '  },'):
            if entry is None:
                out.append(line)
            elif not re.fullmatch(r'    "(kind|field)": .*', line):
                entry.append(line)
            continue
        ident = next(json.loads(m.group(1)) for m in (re.fullmatch(r'    "id": (".*"),', l) for l in entry) if m)
        at = next(i for i, l in enumerate(entry) if re.fullmatch(r'    "maxPlayers": \d+,?', l))
        more = at < len(entry) - 1
        extra = facts_of.get(ident, [])
        entry[at] = entry[at].rstrip(',') + (',' if more or extra else '')
        entry[at + 1:at + 1] = ['    ' + fact + (',' if more or i < len(extra) - 1 else '') for i, fact in enumerate(extra)]
        out += entry + [line]
        entry = None
    return '\n'.join(out)


def main(argv):
    args = [a for a in argv[1:] if not a.startswith('--')]
    if len(args) != 3:
        print(__doc__)
        return 2
    custom, game, catalog = args
    text = open(catalog, encoding='utf-8').read()
    maps = json.loads(text)
    missing = [k for k in KINDS if k not in {m.get('folder') for m in maps}]
    if missing:
        print('not in maps.json:', missing)
        return 1
    found = facts(maps, custom, game)
    result = with_facts(text, found)
    assert json.loads(result) is not None
    print(f'{sum(1 for v in found.values() if any(l.startswith(chr(34) + "field") for l in v))} of {len(maps)} with a field, '
          f'{len(KINDS)} with a kind; none: ' + ', '.join(m['id'] for m in maps if not any(l.startswith('"field') for l in found[m['id']])))
    if '--check' in argv:
        if result != text:
            print(f'{catalog} differs: run without --check')
            return 1
        return 0
    if result != text:
        open(catalog, 'w', encoding='utf-8').write(result)
        print(f'{catalog}: written')
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
