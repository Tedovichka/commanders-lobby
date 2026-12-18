"""The manifest of a mod built for the kits, and the catalog of its maps for the lobby:

    mod-manifest.py <source.json> <folder of the merged archives> [<readme>] [<labels summary>]
    mod-manifest.py --maps <version folder>     # maps-<id>.json again from the archives and mod.json there, alone
    mod-manifest.py --colors <version folder>   # the colors of mod.json there again from its archives, alone

writes into the folder:
    mod.json          id, version, data checksum, base, files to hide, archives (size, SHA-256 and the piece hash of
                      web/src/gameCheck.ts), armies, colors of the players, maps file, string table, source and credits
    maps-<id>.json    the multiplayer maps in the form of src/Lobby.Server/maps.json, with ids "<id>-<slug>"
    mod.ini           what the engine started with -mod on the folder must do: "Hide = <path>" for each loose path of
                      the Zero Hour folder it must treat as absent (source.json "hide"). Ours, beside the archives,
                      never in them; the engine's -mod reads only the .big. Written again from source.json at will:
                      the mod's data do not change with it.

source.json describes the mod: id, version, title, release, dataChecksum, base, hide, downloads, archives, options
(tools/mods/contra/source.json). The armies come from the mod's Data\\INI\\PlayerTemplate.ini (an army's index is its
place in the file, as the engine counts the templates, and the mod's Default\\PlayerTemplate.ini defines none), named
by the mod's string table (its Data\\Generals.str, else its Data\\English\\generals.csf, as the engine reads them). The
colors are the MultiplayerColor blocks of the mod's Data\\INI\\Multiplayer.ini, in the order of the file: the game takes
the color of a player by its place in that list (the S= field of the options), so the lobby offers these, "#RRGGBB" with
the name of the block's TooltipName in the string table, else the block's name. None: the mod keeps Zero Hour's colors.
--colors writes them into mod.json of a version folder built before, the rest of it as it is. The maps are those of
Maps\\MapCache.ini marked multiplayer whose .map is in the archives:
size from the archive, players from the cache, the title from the cache's nameLookupTag, the field (the playable
area in cells, which the choice of a map filters by size and shows) from the .map itself, as map_facts.py writes it
for Zero Hour's maps. --maps writes the maps file of a version folder built before, the rest of it as it is. The
readme gives the credits: the "Credits" section of Contra's Readme_Contra.txt, a heading per role and a "-Name" per
line. The labels summary is the one line that labels.py prints on stderr.
"""
import hashlib
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(1, os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "maps"))
from bigtool import entries, key  # noqa: E402
from labels import csf_table, str_labels, str_table  # noqa: E402
from map_facts import field_of  # noqa: E402

PIECE = 16 * 1024 * 1024


def hashes(path):
    whole = hashlib.sha256()
    pieces = hashlib.sha256()
    with open(path, "rb") as f:
        while True:
            piece = f.read(PIECE)
            if not piece:
                break
            whole.update(piece)
            pieces.update(hashlib.sha256(piece).digest())
    return whole.hexdigest(), pieces.hexdigest()


def archive_files(folder):
    files = {}
    for name in sorted(n for n in os.listdir(folder) if n.lower().endswith(".big")):
        path = os.path.join(folder, name)
        for entry, off, size in entries(path):
            files[key(entry)] = (entry, path, off, size)
    return files


def read(files, k):
    _, path, off, size = files[k]
    with open(path, "rb") as f:
        f.seek(off)
        return f.read(size)


def parse_str(data):
    """label (lower case) -> text of a .str, as GameTextManager::parseStringFile reads it (labels.str_table)."""
    table = {}
    for label, text in str_table(data)[0]:
        table.setdefault(label.lower(), text or "")
    return table


def blocks(text, keyword):
    """The blocks "<keyword> <name> ... End" of an INI file, in order: (name, {field: value}) with the first value of
    each field."""
    out = []
    current = None
    for raw in text.splitlines():
        line = raw.split(";", 1)[0].split("//", 1)[0].strip()
        if not line:
            continue
        words = line.split(None, 1)
        if current is None and words[0] == keyword and len(words) > 1:
            current = (words[1].split()[0], {})
        elif current is not None and line.lower() == "end":
            out.append(current)
            current = None
        elif current is not None and "=" in line:
            field, value = (p.strip() for p in line.split("=", 1))
            current[1].setdefault(field, value)
    return out


def armies(files, strings):
    text = read(files, "data\\ini\\playertemplate.ini").decode("latin-1")
    out = []
    for index, (name, f) in enumerate(blocks(text, "PlayerTemplate")):
        # The observer's template is playable too (vanilla's and The End of Days'), but no army.
        if f.get("PlayableSide", "").lower() != "yes" or f.get("IsObserver", "").lower() == "yes":
            continue
        label = f.get("DisplayName", "")
        out.append({
            "template": index,
            "name": strings.get(label.lower(), label),
            "faction": name,
            "side": f.get("BaseSide", ""),
            "label": label,
            "images": {"flag": f.get("FlagWaterMark", ""), "sideIcon": f.get("SideIconImage", ""),
                       "general": f.get("GeneralImage", "")},
        })
    return out


def rgb_hex(value):
    """ "R:255 G:160 B:25" of an INI (INI::parseRGBColor) as "#FFA019"; a part it does not give is 0."""
    parts = {c.upper(): min(255, max(0, int(n))) for c, n in re.findall(r"([RGBrgb])\s*:\s*(-?\d+)", value)}
    return "#" + "".join(f"{parts.get(c, 0):02X}" for c in "RGB")


def multiplayer_files(files):
    """The mod's own files of Multiplayer settings in the order the engine loads them: Data\\INI\\Default\\Multiplayer,
    then Data\\INI\\Multiplayer, each the .ini and then the .ini of its folder, those of its subfolders last
    (INI::loadFileDirectory)."""
    out = []
    for base in ("data\\ini\\default\\multiplayer", "data\\ini\\multiplayer"):
        if base + ".ini" in files:
            out.append(base + ".ini")
        inside = sorted(k for k in files if k.startswith(base + "\\") and k.endswith(".ini"))
        out += [k for k in inside if "\\" not in k[len(base) + 1:]] + [k for k in inside if "\\" in k[len(base) + 1:]]
    return out


def colors(files, strings):
    """The colors of the players as the game has them, in its order: each MultiplayerColor block adds one, unless its
    name is the TooltipName of one before, which it then replaces (INI::parseMultiplayerColorDefinition looks the name
    up among the tooltips, so "ColorGold" never meets "Color:Gold"). "#RRGGBB" of RGBColor and the name of TooltipName
    in the string table, else the block's name. None when the mod has no file of its own: it plays with Zero Hour's
    colors."""
    out, tooltips, problems = [], [], []
    for k in multiplayer_files(files):
        for name, f in blocks(read(files, k).decode("latin-1"), "MultiplayerColor"):
            label = f.get("TooltipName", "")
            color = {"hex": rgb_hex(f.get("RGBColor", "")), "name": (strings.get(label.lower()) or "").strip() or name}
            if name in tooltips:
                out[tooltips.index(name)] = color
                tooltips[tooltips.index(name)] = label
            else:
                out.append(color)
                tooltips.append(label)
    if out and "data\\ini\\multiplayer.ini" not in files:
        problems.append("no Data\\INI\\Multiplayer.ini of its own: the colors of Zero Hour's would follow these")
    return out, problems


def unescape_cache_key(k):
    """MapCache.ini names a map by its path with _XX for each byte that is not a letter or digit."""
    return re.sub(r"_([0-9A-Fa-f]{2})", lambda m: chr(int(m.group(1), 16)), k)


def maps(files, strings, mod_id):
    if "maps\\mapcache.ini" not in files:
        return [], ["none of its own (no Maps\\MapCache.ini): it plays the maps of Zero Hour"]
    cache = {}
    text = read(files, "maps\\mapcache.ini").decode("latin-1")
    for name, f in blocks(text, "MapCache"):
        cache[unescape_cache_key(name).replace("/", "\\").lower()] = f
    out, seen = [], set()
    problems = []
    for k in sorted(files):
        parts = k.split("\\")
        if len(parts) != 3 or parts[0] != "maps" or not parts[2].endswith(".map"):
            continue
        entry = files[k][0]
        folder = entry.replace("/", "\\").split("\\")[1]
        c = cache.get(k)
        if c is None:
            problems.append(f"{folder}: not in MapCache.ini")
            continue
        if c.get("isMultiplayer", "").lower() != "yes":
            continue
        size = files[k][3]
        if str(size) != c.get("fileSize"):
            problems.append(f"{folder}: {size} bytes in the archives, {c.get('fileSize')} in MapCache.ini")
        slug = re.sub(r"[^a-z0-9]+", "-", folder.lower()).strip("-")
        base, n = slug, 2
        while slug in seen:
            slug, n = f"{base}-{n}", n + 1
        seen.add(slug)
        tag = c.get("nameLookupTag", "")
        map_strings = parse_str(read(files, f"maps\\{parts[1]}\\map.str")) if f"maps\\{parts[1]}\\map.str" in files else {}
        title = map_strings.get(tag.lower()) or strings.get(tag.lower()) or ""
        item = {"id": f"{mod_id}-{slug}", "name": folder, "path": "maps/" + folder.lower(), "size": size,
                "maxPlayers": int(c.get("numPlayers", "0"))}
        try:
            item["field"] = field_of(read(files, k))
        except Exception as e:  # a map the reader does not take keeps no field: no size in the choice
            problems.append(f"{folder}: no field ({e})")
        if title:
            item["title"] = title
        item["preview"] = f"maps\\{parts[1]}\\{parts[1]}.tga" in files
        out.append(item)
    return out, problems


def credits(readme):
    """The "Credits" section of Contra's readme: a heading per role ("Code by:"), a "-Name" per line."""
    text = open(readme, "rb").read().decode("cp1252", "replace").replace("\r", "")
    m = re.search(r"Credits\s*=+\s*-+\s*\n(.*?)\n\s*\d\)\s*-+", text, re.S)
    roles = []
    for line in (m.group(1) if m else "").splitlines():
        line = line.strip()
        if line.endswith(":"):
            roles.append({"role": line[:-1], "names": []})
        elif line.startswith("-") and roles:
            roles[-1]["names"].append(line[1:].strip())
    return roles


def write_config(folder, source):
    """mod.ini: ASCII, one "Key = Value" a line, "; comment" lines; the engine ignores keys it does not know."""
    lines = [f"; Commanders Online: how the engine runs mod {source['id']} {source['version']} (tools/mods/build-mod.sh;"
             " not the mod's data)"]
    lines += [f"Hide = {path}" for path in source.get("hide", [])]
    with open(os.path.join(folder, "mod.ini"), "w", encoding="ascii", newline="\n") as f:
        f.write("\n".join(lines) + "\n")


def string_table(files):
    """The table the engine reads, label -> text, and what mod.json says of it: the mod's Data\\Generals.str (Contra),
    else its Data\\English\\generals.csf (the Redux mods)."""
    if "data\\generals.str" in files:
        str_bytes = read(files, "data\\generals.str")
        return parse_str(str_bytes), {"file": "Data\\Generals.str", "lineEnds": "CRLF" if b"\r\n" in str_bytes else "LF",
                                      "labels": len(str_labels(str_bytes))}
    strings = csf_table(read(files, "data\\english\\generals.csf"))
    return strings, {"file": "Data\\English\\generals.csf", "labels": len(strings)}


def write_maps(folder, map_list, mod_id):
    maps_file = f"maps-{mod_id}.json"
    with open(os.path.join(folder, maps_file), "w") as f:
        json.dump(map_list, f, indent=2)
        f.write("\n")
    return maps_file


def write_manifest(folder, manifest):
    with open(os.path.join(folder, "mod.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2, ensure_ascii=False)
        f.write("\n")


def colors_only(folder):
    """The colors of mod.json of a version folder built before, from its archives; the rest of it stays as it is."""
    manifest = json.load(open(os.path.join(folder, "mod.json"), encoding="utf-8"))
    built = [(a["name"], a["size"]) for a in manifest.get("archives", [])]
    here = [(n, os.path.getsize(os.path.join(folder, n))) for n in sorted(os.listdir(folder)) if n.lower().endswith(".big")]
    if built != here:
        sys.exit(f"{folder}: the archives there are not those of its mod.json")
    files = archive_files(folder)
    strings, _ = string_table(files)
    color_list, problems = colors(files, strings)
    out = {}
    for k, v in manifest.items():
        if k != "colors":
            out[k] = v
        if k == "armies":
            out["colors"] = color_list
    out.setdefault("colors", color_list)
    write_manifest(folder, out)
    print(f"mod.json: {manifest['id']} {manifest['version']}, {len(color_list)} colors"
          + (": " + ", ".join(f"{c['name']} {c['hex']}" for c in color_list) if color_list else " (Zero Hour's)"))
    for p in problems:
        print("colors: " + p)


def maps_only(folder):
    """maps-<id>.json of a version folder built before, from its archives and its mod.json; nothing else changes."""
    manifest = json.load(open(os.path.join(folder, "mod.json")))
    mod_id = manifest["id"]
    files = archive_files(folder)
    strings, _ = string_table(files)
    map_list, problems = maps(files, strings, mod_id)
    if manifest.get("maps") != len(map_list):
        sys.exit(f"{folder}: {len(map_list)} maps now, {manifest.get('maps')} in mod.json: not this build's archives")
    maps_file = write_maps(folder, map_list, mod_id)
    print(f"{maps_file}: {mod_id} {manifest['version']}, {len(map_list)} maps, "
          f"{sum(1 for m in map_list if 'field' in m)} with a field")
    for p in problems:
        print("map: " + p)


def main():
    if len(sys.argv) == 3 and sys.argv[1] == "--maps":
        maps_only(sys.argv[2])
        return
    if len(sys.argv) == 3 and sys.argv[1] == "--colors":
        colors_only(sys.argv[2])
        return
    if len(sys.argv) < 3:
        sys.exit(__doc__)
    source = json.load(open(sys.argv[1]))
    folder = sys.argv[2]
    readme = sys.argv[3] if len(sys.argv) > 3 and sys.argv[3] else None
    labels_line = open(sys.argv[4]).read().strip() if len(sys.argv) > 4 else ""
    mod_id = source["id"]
    files = archive_files(folder)
    strings, table = string_table(files)
    archives = []
    for name in sorted(n for n in os.listdir(folder) if n.lower().endswith(".big")):
        path = os.path.join(folder, name)
        sha, piece = hashes(path)
        archives.append({"name": name, "size": os.path.getsize(path), "sha256": sha, "hash": piece})
    map_list, problems = maps(files, strings, mod_id)
    maps_file = write_maps(folder, map_list, mod_id)
    color_list, color_problems = colors(files, strings)
    manifest = {
        "id": mod_id,
        "version": source["version"],
        "title": source["title"],
        "release": source["release"],
        "dataChecksum": source["dataChecksum"],
        "base": source["base"],
        "hide": source["hide"],
        "archives": archives,
        "size": sum(a["size"] for a in archives),
        "armies": armies(files, strings),
        # The game takes a player's color by its place in this list (S= of the options); empty: Zero Hour's colors.
        "colors": color_list,
        # Without maps of its own, no file: the lobby gives it the maps of Zero Hour (Rooms.cs). maps-<id>.json is
        # written all the same, empty, for the kit.
        "mapsFile": maps_file if map_list else "",
        "maps": len(map_list),
        "strings": dict(table, audit=labels_line.splitlines()),
        "source": {k: source[k] for k in ("downloads", "archives", "options") if k in source},
        "credits": credits(readme) if readme else [],
    }
    if source.get("permission"):
        manifest["permission"] = source["permission"]
    write_manifest(folder, manifest)
    write_config(folder, source)
    print(f"mod.json: {mod_id} {source['version']}, {len(archives)} archives, {manifest['size']} bytes, "
          f"{len(manifest['armies'])} armies, {len(color_list)} colors, {len(map_list)} maps, {manifest['strings']['labels']} strings, "
          f"{len(manifest['credits'])} credit roles")
    for p in problems:
        print("map: " + p)
    for p in color_problems:
        print("colors: " + p)


if __name__ == "__main__":
    main()
