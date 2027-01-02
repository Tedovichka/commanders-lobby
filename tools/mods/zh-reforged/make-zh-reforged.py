#!/usr/bin/env python3
"""The input of the kits for Zero Hour Reforged, whose rules lie over the player's own Zero Hour files:

    make-zh-reforged.py <mod folder> <inputs folder> <version> <data checksum>
    e.g. make-zh-reforged.py /tmp/zh-reforged ~/commanders-kits/inputs/mods/zh-reforged r1 F228BDC1

<mod folder>: what make-mod.py of the tools' zh-reforged/ wrote (mod.ini, ZHReforgedData.big, CREDITS.txt, LICENSE.txt).
It is copied to <inputs>/<version>/ with mod.json beside it, what the lobby reads of a build (Games.cs ReadBuild): id,
version, data checksum (what the server reports with the mod) and the archive. The armies, the colors and the maps are
Zero Hour's, so it names none. <inputs>/VERSION then names the version. An existing version folder is never overwritten,
as build-mod.sh does.
"""
import importlib.util
import os
import shutil
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(1, os.path.join(os.path.dirname(os.path.dirname(HERE)), "maps"))

spec = importlib.util.spec_from_file_location("mod_manifest", os.path.join(os.path.dirname(HERE), "mod-manifest.py"))
mod_manifest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mod_manifest)

ID = "zh-reforged"


def main():
    if len(sys.argv) != 5:
        sys.exit(__doc__)
    mod, inputs, version, checksum = sys.argv[1:]
    if not version or "/" in version or version.startswith("."):
        sys.exit("the version names a folder: no slashes")
    if len(checksum) != 8 or any(c not in "0123456789abcdefABCDEF" for c in checksum):
        sys.exit("the data checksum is 8 hex digits, as the server reports it")
    out = os.path.join(inputs, version)
    if os.path.exists(out):
        sys.exit(f"{out} exists: give the build a new version")
    os.makedirs(inputs, exist_ok=True)
    work = out + ".part"
    if os.path.exists(work):
        shutil.rmtree(work)
    shutil.copytree(mod, work)
    archives = []
    for name in sorted(n for n in os.listdir(work) if n.lower().endswith(".big")):
        sha, piece = mod_manifest.hashes(os.path.join(work, name))
        archives.append({"name": name, "size": os.path.getsize(os.path.join(work, name)), "sha256": sha, "hash": piece})
    if not archives:
        sys.exit(f"no archive in {mod}")
    mod_manifest.write_manifest(work, {
        "id": ID,
        "version": version,
        "title": "Zero Hour Reforged",
        "release": "6.0.1",
        "dataChecksum": checksum.upper(),
        "base": {"game": "zh104", "communityPatch": False},
        "hide": [],
        "archives": archives,
        "size": sum(a["size"] for a in archives),
        "colors": [],
        "mapsFile": "",
        "maps": 0,
        "source": {"repository": "https://github.com/olcayseygan/CnCGeneralsZH-Reforged"},
        "credits": [],
    })
    os.rename(work, out)
    with open(os.path.join(inputs, "VERSION"), "w") as f:
        f.write(version + "\n")
    print(f"{out}: {ID} {version}, {len(archives)} archive, {sum(a['size'] for a in archives)} bytes, checksum {checksum.upper()}")


if __name__ == "__main__":
    main()
