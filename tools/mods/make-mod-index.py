#!/usr/bin/env python3
"""The index of the archives of a mod for the browser, as the site serves it:

    site/mods/<id>/index.json            this index, asked for again on each visit
    site/mods/<id>/<version>/<name>.big  the archives, kept by the browsers for good (SiteCache)

    make-mod-index.py <folder of the archives> <id> <version> <site/mods/<id>>

copies the .big archives of the folder to <site/mods/<id>>/<version>/ and writes index.json beside it, and so the files
of ours that go with them (FILES: mod.ini, what the engine started on the folder hides, and the files of edits that it
names, as C&C Generals' generals-edits.ini), listed apart as "files" so that
the browser's handling of the archives stays as it is; the native client downloads them too. The page keeps
each archive once, in the player's game folder or in the browser, and checks it by its size and its hash: the SHA-256
of the SHA-256 of each 16 MiB, as web/src/gameCheck.ts hashes the archives of the game. Cloudflare keeps files of up to
512 MB: a larger archive must be split first (bigtool.py merge of the mods prototype writes archives of 500,000,000
bytes at most, each path in one of them).
"""
import hashlib
import json
import os
import shutil
import sys

PIECE = 16 * 1024 * 1024
LIMIT = 512 * 1000 * 1000
# Files of ours beside a mod's archives that the engines read with them (tools/mods/mod-manifest.py writes mod.ini).
FILES = ('mod.ini',)


def edits_of(folder):
    """The files of edits that the folder's mod.ini names (Edits = <file>: the engine's edits of the INI files of the data
    of another game, C&C Generals' generals-edits.ini): ours too, read with mod.ini."""
    path = os.path.join(folder, 'mod.ini')
    names = []
    if os.path.isfile(path):
        for raw in open(path, encoding='ascii').read().splitlines():
            line = raw.strip()
            if line and line[0] not in ';#' and '=' in line:
                k, v = (p.strip() for p in line.split('=', 1))
                if k.lower() == 'edits' and v and '/' not in v and '\\' not in v:
                    names.append(v.lower())
    return names


def piece_hash(path):
    digests = hashlib.sha256()
    with open(path, 'rb') as f:
        while True:
            piece = f.read(PIECE)
            if not piece:
                break
            digests.update(hashlib.sha256(piece).digest())
    return digests.hexdigest()


def main():
    if len(sys.argv) != 5:
        sys.exit(__doc__)
    source, mod_id, version, target = sys.argv[1:]
    if not version or '/' in version or version.startswith('.'):
        sys.exit('the version names a folder: no slashes')
    names = sorted(n for n in os.listdir(source) if n.lower().endswith('.big'))
    if not names:
        sys.exit('no .big archives in ' + source)
    archives = []
    os.makedirs(os.path.join(target, version), exist_ok=True)
    for name in names:
        path = os.path.join(source, name)
        size = os.path.getsize(path)
        if size > LIMIT:
            sys.exit(f'{name} has {size} bytes: Cloudflare keeps files of 512 MB at most, split it first')
        copy = os.path.join(target, version, name)
        if not os.path.exists(copy) or os.path.getsize(copy) != size:
            shutil.copyfile(path, copy)
        archives.append({'name': name, 'url': f'{version}/{name}', 'size': size, 'hash': piece_hash(copy)})
        print(f'{name}: {size} bytes, {archives[-1]["hash"]}')
    files = []
    ours = set(FILES) | set(edits_of(source))
    for name in sorted(n for n in os.listdir(source) if n.lower() in ours):
        path = os.path.join(source, name)
        copy = os.path.join(target, version, name)
        shutil.copyfile(path, copy)
        files.append({'name': name, 'url': f'{version}/{name}', 'size': os.path.getsize(copy), 'hash': piece_hash(copy)})
        print(f'{name}: {files[-1]["size"]} bytes, {files[-1]["hash"]}')
    index = {'id': mod_id, 'version': version, 'size': sum(a['size'] for a in archives), 'archives': archives}
    if files:
        index['files'] = files
    with open(os.path.join(target, 'index.json'), 'w') as f:
        json.dump(index, f, indent=2)
        f.write('\n')
    print(f'{os.path.join(target, "index.json")}: {len(archives)} archives, {index["size"]} bytes')


if __name__ == '__main__':
    main()
