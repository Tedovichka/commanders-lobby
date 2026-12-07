"""Brings the maps of a map pack into the lobby's custom maps and into maps.json:

    python3 import_pack.py <Maps folder of the pack> <custom maps folder> <maps.json> <Zero Hour folder> [--dry-run]
                           [--skip-same-name] [--report <file.json>]

Every .map of the pack becomes a custom map of its own, in a folder named after the file (the game reads
Maps/<name>/<name>.map), with only the files the game reads from such a folder: the .map, its .tga picture, map.ini,
map.str and solo.ini (readmes, documents, .wak and the like stay out). The names of map.ini, map.str and solo.ini are
written in lower case, and the picture gets the name of the map, as the game on Linux opens them so. A name with
letters beyond ASCII loses their accents.

Left out: a map whose bytes the game has (MapsZH.big) or the lobby has already, and all but one of the maps of the pack
with the same bytes: the one whose file is named as its folder, else the one with the most words in its name. A map named as a map of the game, or as another map of the pack with other bytes, gets " (2)"
and on after its name: the game finds maps by the name of their folder. With --skip-same-name such a map is left out
instead, as one the lobby has already: a name equal to that of a map of the game or of the lobby, or of a map before it
in the pack, letters and digits alone compared (another version of the same map, most of the time).

--report writes what became of each .map of the pack: its path in the pack, and the folder it went into or why not.

The entry of each map goes to the end of maps.json: its id from its name, its name, its players from the start positions
of the map (Player_1_Start and on, as the game counts them), the folder. The size comes from the file when the lobby
reads its catalog. The computer player that a map's scripts need comes after, from aod_bots.py.
"""

import hashlib
import json
import os
import re
import shutil
import struct
import sys
import unicodedata

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import mapmodel  # noqa: E402

# The files of a map folder that the game reads besides <name>.map and <name>.tga (FileTransfer.cpp, MapUtil.cpp).
EXTRA = ('map.ini', 'map.str', 'solo.ini')
FORBIDDEN = set('/\\:*?"<>|')


def big_maps(path):
    """The .map files of a BIG archive: SHA-256 of the bytes and the folder names of the maps (lower case)."""
    data = open(path, 'rb').read()
    count = struct.unpack('>I', data[8:12])[0]
    pos, hashes, folders = 16, set(), set()
    for _ in range(count):
        offset, size = struct.unpack('>II', data[pos:pos + 8])
        end = data.index(b'\0', pos + 8)
        name = data[pos + 8:end].decode('latin-1').lower().replace('\\', '/')
        pos = end + 1
        if name.endswith('.map'):
            hashes.add(hashlib.sha256(data[offset:offset + size]).hexdigest())
            folders.add(name.split('/')[-2])
    return hashes, folders


def players(path):
    """The players of a map: its start positions Player_1_Start, Player_2_Start and on, until one is missing."""
    model = mapmodel.MapModel.__new__(mapmodel.MapModel)
    model.mf = mapmodel.MapFile.load(path)
    model.raw = {c.name: c for c in model.mf.chunks}
    model.parse_objects()  # only the objects: older maps have chunks that the rest of MapModel does not read
    starts = set()
    for o in model.objects:
        found = re.fullmatch(r'Player_(\d+)_Start', o.get('waypointName') or '') if o.is_waypoint else None
        if found:
            starts.add(int(found.group(1)))
    n = 0
    while n + 1 in starts:
        n += 1
    return n


def plain(name):
    """A name that Windows and Linux both take for a folder and a file, as the lobby checks (MapFolders.IsPlainName)."""
    return (name.strip() == name and not name.endswith('.') and '..' not in name and len(name) <= 120
            and not any(c in FORBIDDEN or ord(c) < 32 for c in name))


def slug(name):
    return re.sub(r'[^a-z0-9]+', '-', name.lower().replace('&', ' and ').replace("'", '')).strip('-') or 'map'


def entry_lines(entry):
    return ['  {',
            f'    "id": {json.dumps(entry["id"], ensure_ascii=False)},',
            f'    "name": {json.dumps(entry["name"], ensure_ascii=False)},',
            f'    "path": {json.dumps(entry["path"], ensure_ascii=False)},',
            '    "size": 0,',
            f'    "maxPlayers": {entry["maxPlayers"]},',
            '    "custom": true,',
            f'    "folder": {json.dumps(entry["folder"], ensure_ascii=False)}',
            '  }']


def same(name):
    """A name as --skip-same-name compares it: its letters and digits in lower case."""
    return re.sub(r'[^a-z0-9]', '', name.lower())


def main(argv):
    dry = '--dry-run' in argv
    skip_same_name = '--skip-same-name' in argv
    report_path = None
    if '--report' in argv:
        at = argv.index('--report')
        report_path = argv[at + 1]
        argv = argv[:at] + argv[at + 2:]
    argv = [a for a in argv if a not in ('--dry-run', '--skip-same-name')]
    if len(argv) != 5:
        print(__doc__)
        return 2
    pack, custom, catalog, game = argv[1:]
    text = open(catalog, encoding='utf-8').read()
    listed = json.loads(text)
    official_hashes, official_folders = big_maps(os.path.join(game, 'MapsZH.big'))
    have = set()
    for folder in os.listdir(custom):
        for file in os.listdir(os.path.join(custom, folder)) if os.path.isdir(os.path.join(custom, folder)) else []:
            if file.lower().endswith('.map'):
                have.add(hashlib.sha256(open(os.path.join(custom, folder, file), 'rb').read()).hexdigest())
    taken_folders = official_folders | {m['folder'].lower() for m in listed if m.get('folder')} \
        | {m['path'].split('/')[-1] for m in listed} | {f.lower() for f in os.listdir(custom)}
    taken_ids = {m['id'] for m in listed}
    taken_names = {same(n) for n in taken_folders} | {same(m['name']) for m in listed}
    report = []

    sources = sorted((d, f) for d, _, files in os.walk(pack) for f in files if f.lower().endswith('.map'))
    digests = {s: hashlib.sha256(open(os.path.join(*s), 'rb').read()).hexdigest() for s in sources}
    best = {}
    for directory, file in sources:
        score = (file[:-4].lower() == os.path.basename(directory).lower(), file.count(' '), len(file))
        digest = digests[(directory, file)]
        if digest not in best or score > best[digest][0]:
            best[digest] = (score, (directory, file))
    added, skipped, renamed = [], [], []
    for directory, file in sources:
        source = os.path.join(directory, file)
        digest = digests[(directory, file)]
        stem = file[:-4]
        where = os.path.relpath(source, pack)
        if digest in official_hashes:
            skipped.append((stem, 'a map of the game'))
            report.append({'source': where, 'skipped': 'a map of the game'})
            continue
        if digest in have:
            skipped.append((stem, 'the lobby has it'))
            report.append({'source': where, 'skipped': 'the lobby has it'})
            continue
        if best[digest][1] != (directory, file):
            skipped.append((stem, 'the same as ' + best[digest][1][1][:-4]))
            report.append({'source': where, 'skipped': 'the same as ' + best[digest][1][1][:-4]})
            continue
        name = re.sub(r'\s+', ' ', stem).strip().rstrip('.')
        # The game reads the folder of a map as bytes of its code page, and the options of a match carry it: plain
        # ASCII is the same everywhere, so a letter with an accent loses it.
        if not name.isascii():
            name = unicodedata.normalize('NFKD', name).encode('ascii', 'ignore').decode().strip() or slug(stem)
        if skip_same_name and same(name) in taken_names:
            skipped.append((stem, 'a map of that name'))
            report.append({'source': where, 'skipped': 'a map of that name'})
            continue
        if not plain(name):
            name = ''.join('_' if c in FORBIDDEN or ord(c) < 32 else c for c in name).replace('..', '.')[:120].strip()
        folder, n = name, 1
        while folder.lower() in taken_folders:
            n += 1
            folder = f'{name} ({n})'
        if folder != stem:
            renamed.append((os.path.relpath(source, pack), folder))
        try:
            count = players(source)
        except Exception as error:  # not a map the tools can read
            skipped.append((stem, f'unreadable: {error!r}'[:120]))
            report.append({'source': where, 'skipped': f'unreadable: {error!r}'[:200]})
            continue
        if count < 2:
            skipped.append((stem, f'{count} start positions'))
            report.append({'source': where, 'skipped': f'{count} start positions'})
            continue
        ident, k = slug(folder), 1
        while ident in taken_ids:
            k += 1
            ident = f'{slug(folder)}-{k}'
        taken_folders.add(folder.lower())
        taken_names.add(same(folder))
        taken_ids.add(ident)
        report.append({'source': where, 'folder': folder, 'id': ident, 'maxPlayers': count})
        files = {f.lower(): f for f in os.listdir(directory)}
        copies = {folder + '.map': source}
        picture = files.get(stem.lower() + '.tga')
        if not picture:
            pictures = [f for f in files if f.endswith('.tga')]
            picture = files[pictures[0]] if len(pictures) == 1 else None
        if picture:
            copies[folder + '.tga'] = os.path.join(directory, picture)
        for extra in EXTRA:
            if extra in files:
                copies[extra] = os.path.join(directory, files[extra])
        added.append({'id': ident, 'name': folder, 'path': 'maps/' + folder.lower(), 'maxPlayers': count,
                      'folder': folder, 'sha': digest, 'copies': copies})

    if not dry:
        for map in added:
            target = os.path.join(custom, map['folder'])
            os.makedirs(target, exist_ok=False)
            for name, source in map['copies'].items():
                shutil.copyfile(source, os.path.join(target, name))
        body = text.rstrip()
        assert body.endswith('}\n]') or body.endswith('}]') or body.endswith('  }\n]'), 'maps.json does not end in a list'
        head = body[:body.rindex(']')].rstrip()
        joined = ',\n'.join('\n'.join(entry_lines(map)) for map in added)
        open(catalog, 'w', encoding='utf-8').write(head + (',\n' + joined if added else '') + '\n]\n')
        assert len(json.loads(open(catalog, encoding='utf-8').read())) == len(listed) + len(added)

    if report_path:
        json.dump(report, open(report_path, 'w', encoding='utf-8'), indent=1, ensure_ascii=False)
    print(f'added {len(added)}, left out {len(skipped)}, renamed {len(renamed)}')
    for stem, why in skipped:
        print(f'  left out: {stem} ({why})')
    for source, folder in renamed:
        print(f'  renamed: {source} -> {folder}')
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
