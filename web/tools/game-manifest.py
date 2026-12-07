#!/usr/bin/env python3
# The archives of the game that the web lobby checks before the engine starts: their sizes and their
# hashes, as src/gameFiles.ts checks them in the browser. The hash of a file is the SHA-256 of the
# SHA-256 of each 16 MiB of it, one after another: the browser hashes the pieces natively without
# holding a whole archive of half a gigabyte in memory.
#   web/tools/game-manifest.py <Zero Hour folder> <folder of the base game>    prints JSON
import hashlib, json, os, sys

PIECE = 16 * 1024 * 1024

def piece_hash(path):
    whole = hashlib.sha256()
    with open(path, 'rb') as f:
        while True:
            piece = f.read(PIECE)
            if not piece:
                break
            whole.update(hashlib.sha256(piece).digest())
    return whole.hexdigest()

def archives(folder):
    return {n: os.path.join(folder, n) for n in sorted(os.listdir(folder)) if n.lower().endswith('.big')}

zh, base = sys.argv[1:3]
out = {'zh': {}, 'generals': {}}
for key, folder in (('zh', zh), ('generals', base)):
    for name, path in archives(folder).items():
        out[key][name] = {'size': os.path.getsize(path), 'hash': piece_hash(path)}
print(json.dumps(out, indent=1, sort_keys=True))
