#!/usr/bin/env python3
"""The input of the kits for C&C Generals, which plays as a mod of the Zero Hour engine on the player's own files:

    make-generals.py <mod folder> <Zero Hour folder> <inputs folder> <version> <data checksum>
    e.g. make-generals.py /tmp/generals-mod ~/.steam/.../Command and Conquer Generals Zero Hour \\
         ~/commanders-kits/inputs/mods/generals g1 E2A11336

<mod folder>: what make-mod.py of the tools' generals-mod/ wrote (mod.ini, generals-edits.ini,
generals-death-sounds.ini, GeneralsOnZH.big). It is copied to <inputs>/<version>/ with, beside it, what the lobby reads of a build (Games.cs ReadBuild):

    mod.json              id, version, data checksum (what the server reports with the mod), hide (the Hide lines of
                          mod.ini), archives (ours), armies, colors, maps file, string table
    maps-generals.json    the multiplayer maps of Generals in the form of src/Lobby.Server/maps.json, ids generals-<slug>

The armies, colors and maps come from Generals' own archives in the Zero Hour folder (ZH_Generals of Steam: INI.big,
English.big, maps.big), read and never copied: the players have them. <inputs>/VERSION then names the version. An
existing version folder is never overwritten, as build-mod.sh does.
"""
import json
import os
import shutil
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(1, os.path.join(os.path.dirname(os.path.dirname(HERE)), "maps"))
import importlib.util  # noqa: E402

from bigtool import entries, key  # noqa: E402

spec = importlib.util.spec_from_file_location("mod_manifest", os.path.join(os.path.dirname(HERE), "mod-manifest.py"))
mod_manifest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mod_manifest)

ID = "generals"
# Generals' archives that the lobby reads for its metadata: the INI (PlayerTemplate.ini, Multiplayer.ini), the string
# table (Data\English\generals.csf), the maps (Maps\MapCache.ini and each map).
GENERALS_ARCHIVES = ("INI.big", "English.big", "maps.big")


def generals_folder(zero_hour):
    """The folder of Generals' archives, as the engine finds it: ZH_Generals of Steam, else a Generals folder beside."""
    for folder in (os.path.join(zero_hour, "ZH_Generals"),
                   os.path.join(os.path.dirname(os.path.abspath(zero_hour)), "Command and Conquer Generals")):
        if os.path.isfile(os.path.join(folder, "INI.big")):
            return folder
    sys.exit(f"no archives of Generals (INI.big) in {zero_hour}/ZH_Generals or beside it")


def read_files(paths):
    """path key -> (entry, archive, offset, size), the first archive given winning a path (the mod's ours first)."""
    files = {}
    for path in paths:
        for entry, off, size in entries(path):
            files.setdefault(key(entry), (entry, path, off, size))
    return files


def hide_of(mod_ini):
    out = []
    for raw in open(mod_ini, encoding="ascii").read().splitlines():
        line = raw.strip()
        if line and line[0] not in ";#" and "=" in line:
            k, v = (p.strip() for p in line.split("=", 1))
            if k.lower() == "hide" and v:
                out.append(v)
    return out


def main():
    if len(sys.argv) != 6:
        sys.exit(__doc__)
    mod, zero_hour, inputs, version, checksum = sys.argv[1:]
    if not version or "/" in version or version.startswith("."):
        sys.exit("the version names a folder: no slashes")
    if len(checksum) != 8 or any(c not in "0123456789abcdefABCDEF" for c in checksum):
        sys.exit("the data checksum is 8 hex digits, as the server reports it")
    out = os.path.join(inputs, version)
    if os.path.exists(out):
        sys.exit(f"{out} exists: give the build a new version")
    generals = generals_folder(zero_hour)
    ours = sorted(n for n in os.listdir(mod) if n.lower().endswith(".big"))
    theirs = [os.path.join(generals, n) for n in GENERALS_ARCHIVES]
    for path in theirs:
        if not os.path.isfile(path):
            sys.exit(f"{path} is missing")
    files = read_files([os.path.join(mod, n) for n in ours] + theirs)
    strings = mod_manifest.csf_table(mod_manifest.read(files, "data\\english\\generals.csf"))

    os.makedirs(inputs, exist_ok=True)
    work = out + ".part"
    if os.path.exists(work):
        shutil.rmtree(work)
    shutil.copytree(mod, work)
    archives = []
    for name in ours:
        sha, piece = mod_manifest.hashes(os.path.join(work, name))
        archives.append({"name": name, "size": os.path.getsize(os.path.join(work, name)), "sha256": sha, "hash": piece})
    map_list, problems = mod_manifest.maps(files, strings, ID)
    # The pictures of the maps are in the player's maps.big of Generals, not in our archive: the lobby must not look for
    # them in the mod's archives (web/src/mapArt.ts reads those of a map with "preview").
    for item in map_list:
        item["preview"] = False
    maps_file = mod_manifest.write_maps(work, map_list, ID)
    color_list, color_problems = mod_manifest.colors(files, strings)
    army_list = mod_manifest.armies(files, strings)
    manifest = {
        "id": ID,
        "version": version,
        "title": "Command & Conquer Generals",
        "release": "1.08",
        "dataChecksum": checksum.upper(),
        "base": {"game": "generals", "communityPatch": False},
        "hide": hide_of(os.path.join(work, "mod.ini")),
        "archives": archives,
        "size": sum(a["size"] for a in archives),
        "armies": army_list,
        "colors": color_list,
        "mapsFile": maps_file if map_list else "",
        "maps": len(map_list),
        "strings": {"file": "Data\\English\\generals.csf of Generals", "labels": len(strings)},
        "source": {"generals": [os.path.basename(p) for p in theirs], "mod": sorted(os.listdir(mod))},
        "credits": [],
    }
    mod_manifest.write_manifest(work, manifest)
    os.rename(work, out)
    with open(os.path.join(inputs, "VERSION"), "w") as f:
        f.write(version + "\n")
    print(f"{out}: mod.json {ID} {version}, {len(archives)} archives of ours, {len(army_list)} armies "
          f"({', '.join(a['name'] for a in army_list)}), {len(color_list)} colors, {len(map_list)} maps, "
          f"{sum(1 for m in map_list if 'field' in m)} with a field")
    for p in problems:
        print("map: " + p)
    for p in color_problems:
        print("colors: " + p)


if __name__ == "__main__":
    main()
