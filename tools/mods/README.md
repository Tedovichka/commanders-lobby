# Mods for the kits

A mod reaches the kits in two steps.

1. **`build-mod.sh`**, once per version of the mod's data, on the build host. It reads the mod's `source.json`
   (`contra/source.json`) and its downloads and writes `~/commanders-kits/inputs/mods/<id>/<version>/`, then names that
   version in `inputs/mods/<id>/VERSION`:

   ```
   ZH_DIR=<Zero Hour folder> CP_DIR=~/commanders-kits/inputs/community-patch/current SERVER=<kit>/game/commanders-server \
     run-slot.sh tools/mods/build-mod.sh tools/mods/contra/source.json ~/commanders-kits/inputs/mods/contra/downloads ~/commanders-kits/inputs/mods/contra
   ```

   - It checks each download's size and MD5, and extracts only the archives and the readme (rar, zip, 7z; an installer
     .exe only as 7z opens it, or a Clickteam Install Creator or Smart Install Maker one as `clickteam.py` or
     `simtool.py` reads it, never run).
   - It merges the archives of `source.json` lowest priority first (`bigtool.py merge`). Each path keeps the copy of the
     archive that wins it, byte for byte, in archives of at most 500,000,000 bytes that share no path, so `-mod`'s order
     does not matter and Cloudflare keeps them. Nothing of the mod is changed, only its container.
   - It checks the merge (`bigtool.py verify`): the winner of each path found again from the sources' names alone, as
     the game orders its folder (lowercased, and Windows' uppercase order agreeing), and each merged file's SHA-1
     against it.
   - It audits the labels of the INI and windows against the string tables (`labels.py`).
   - It writes `mod.json`, `maps-<id>.json` and `mod.ini` (`mod-manifest.py`).
   - With `SERVER`, it starts the game server on the result and checks the data checksum against `source.json`.

   An existing version folder is never overwritten. New data needs a new `version` in `source.json`, so that the
   players' copies update.

2. **The kit** (`make-kit.sh` of `tools/buildhost/remote`):
   - `game/mods/<id>/`: the archives, `mod.json` and `mod.ini`, for the game servers (`serverMod`);
   - `site/mods/<id>/index.json` and `<version>/`: made by `make-mod-index.py`, the archives as hard links to
     `game/`'s, plus `mod.json` and `maps-<id>.json`.

## `source.json`

One per mod, `tools/mods/<id>/source.json` (`contra/source.json` is the example):

| Field | What |
|---|---|
| `id` | the game's id in `games.json`, the folders and the map ids (`[a-z0-9-]`) |
| `version` | the version folder's name: new data, new version |
| `title`, `release` | the mod's name and the release its downloads make |
| `dataChecksum` | what the server reports with the mod (`SERVER=` checks it; a first build prints it) |
| `base` | `{ "game": "zh104", "communityPatch": false }` |
| `hide` | loose folders of the Zero Hour folder the servers must not see (`Data/Scripts` when the mod has its own scripts), and archives of it that the mod replaces (`INIZH.big`): the engine then loads the mod's archives with the game's, before GameData.ini |
| `permission` | the permission line, only for a mod we may host (Contra); none for `testOnly` mods |
| `downloads` | `file`, `bytes`, `md5`, `page` (its ModDB page), in the order a player installs them; `url` where the file was fetched when not from ModDB (the authors' own mirror); `installer` for a download that is an installer 7z cannot open: `"sim"` (Smart Install Maker, read whole by `simtool.py`: its archives from the top of its install folder, or of its `folder` under it, its loose files for `loose`) or `"clickteam"` (Clickteam Install Creator, `clickteam.py`) |
| `archives` | the archives to merge, lowest priority first: the order the game's folder gives them, which `verify` checks (`.ctr`, `.gib` read as `.big`) |
| `readme` | the readme's name in the downloads, for the credits (`Readme*.txt` by default; `null` for none) |
| `loose` | loose files the player puts into the game folder: `{ "download", "from" (its path in the download, a file or a folder), "path" (in the game folder, `Data/Generals.str`) }`. Packed as they are into an archive of ours that wins over every archive, as a loose file does (`verify --loose`). Only data the engine reads through its file system: no movies, no cursors (they are read only loose from the mod's folder, and only on Windows) |
| `installers` | archives inside an installer inside a download: `{ "download", "from" (the installer's path in the download), "entries": { "<entry>": "<file name>" } }`. 7z opens the installer as an archive (never runs it) and saves each entry under the name of the file it installs (Light of Five Stars keeps them under numbers); `"kind": "clickteam"` for a Clickteam Install Creator installer, which `clickteam.py` reads (ShockWave's) |
| `checkMap` | the map of the server's check (`maps/berlin`), for a mod without Zero Hour's `maps/tournament desert` |
| `options` | free notes of the build (the CP, the language) |

## A new mod, step by step

1. Its downloads into `~/commanders-kits/inputs/mods/<id>/downloads/` on the build host, their size and MD5 into `source.json`.
2. `bigtool.py list` on each archive, to order `archives` and to see that it is data only: no `.exe`, `.dll` or
   `game.dat` it needs (otherwise the mod is out). Loose data files (`Data/INI`, `Data/Generals.str`) go into `loose`;
   movies and cursors stay out, said in the report.
3. `build-mod.sh` as above, first without `SERVER` if the checksum is not known: then with `SERVER` and the checksum
   it reports in `source.json`.
4. Its entry in `src/Lobby.Server/games.json` (one block, `"testOnly": true` unless we may host it) and its icon
   `web/src/assets/games/<id>.png`, 128×128.
5. A kit with `MODS="… <id>"` (the coordinator), then `suite.sh full --kit <kit> --mods --cases mod-<id>`.

## `mod.json`

| Field | What |
|---|---|
| `id`, `version`, `title`, `release` | the mod and the version folder's name |
| `dataChecksum` | the engine's INI checksum with the mod (`A8EBCFA4` for Contra), checked by `SERVER` |
| `base` | `{ "game": "zh104", "communityPatch": false }`: what the mod goes over |
| `hide` | loose folders of the Zero Hour folder the servers must not see (`Data/Scripts`) |
| `archives` | name, size, SHA-256, `hash` (piece hash of `web/src/gameCheck.ts`) |
| `armies` | the playable templates of `PlayerTemplate.ini`: `template` (index), `name` (the mod's text), `faction`, `side` (`BaseSide`), `label`, `images` |
| `colors` | the players' colors of the mod's `Data\INI\Multiplayer.ini` in the game's order: `hex` (`#RRGGBB` of `RGBColor`) and `name` (the `TooltipName` in the mod's string table, else the block's name). The game takes a slot's color by its place in this list (`S=` of the options), and the engine adds its own colors after it up to 32 players, so the lobby offers these in a room of the mod (`GameCatalog.ColorsOf`). Empty: the mod keeps Zero Hour's. `mod-manifest.py --colors <version folder>` writes them into `mod.json` of a version built before, and nothing else |
| `mapsFile`, `maps` | `maps-<id>.json`: the multiplayer maps of `Maps\MapCache.ini` in the form of `maps.json`, ids `<id>-<slug>`, `size` from the archives, `maxPlayers` from the cache, `field` (the playable area in cells, from the `.map`'s HeightMapData, as `tools/maps/map_facts.py` gives Zero Hour's maps; the choice of a map filters by it and shows it), plus `title` and `preview`. `mod-manifest.py --maps <version folder>` writes `maps-<id>.json` of a version built before again from its archives, and nothing else. A mod without a `Maps\MapCache.ini` has none of its own: `mapsFile` is empty, so the lobby gives it the maps of Zero Hour, and `maps-<id>.json` is an empty list for the kit |
| `strings` | the string table the engine reads (the mod's `Data\Generals.str`, else its `Data\English\generals.csf`): file, labels, line ends of a .str, the label audit |
| `source` | the downloads (file, bytes, MD5, page), the archives in order, the options |
| `credits`, `permission` | the readme's credits by role; the permission line |

A map's id is `<id>-` and its folder name in lower case, each run of other characters than letters and digits made one
`-`. So it stays the same from build to build while the folder keeps its name; rooms and history name maps by it. A
renamed folder gets a new id. Two folders whose slugs meet get `-2`, `-3` in path order (none in Contra 009 r3).

## The engine's own labels

`labels.py --code <labels> <substitutes>` also checks the labels that the engine's code fetches by name:

```
git grep -h -o -E 'fetch\w*\(\s*"[A-Za-z][A-Za-z0-9_]*:[^"]+"|FETCH_OR_SUBSTITUTE(_FORMAT)?\(\s*"[A-Za-z][A-Za-z0-9_]*:[^"]+"' -- Core GeneralsMD/Code/GameEngine web | sed -E 's/.*"([^"]+)"$/\1/' | grep -v '^Autorun:' | sort -u > labels.txt
git grep -h -o -E 'FETCH_OR_SUBSTITUTE(_FORMAT)?\(\s*"[^"]+"' -- Core GeneralsMD | sed -E 's/.*"([^"]+)"$/\1/' | sort -u > substitutes.txt
```

## `mod.ini`

Ours, beside the archives, never in them: what the engine started with `-mod <folder>` must do. ASCII, one
`Key = Value` a line, `; comment` lines and blank lines ignored, keys case-insensitive, unknown keys ignored. Today one
key:

| Key | What |
|---|---|
| `Hide` (repeatable) | a loose path of the Zero Hour folder, `/` between its parts, compared case-insensitively, that the engine treats as absent; a folder hides all under it. Contra: `Hide = Data/Scripts`, as a Steam install's `Scripts.ini` and two `.scb` would beat Contra's |

`mod-manifest.py` writes it from `source.json`'s `hide` (so again at will: the mod's data do not change with it).
`make-mod-index.py` copies it with the archives and lists it as `files` in the index, which the native client downloads.
The game servers hide those paths themselves too, through their sandbox (`GAME_HIDE`).

## A game of the player's own data: C&C Generals

`generals/make-generals.py` makes the input of the kits for C&C Generals, which the Zero Hour engine plays as a mod on
the Generals files of the player's folder (ZH_Generals on Steam). Its mod is ours only: mod.ini, the edits of
Generals' INI files that the engine applies as it reads them (`generals-edits.ini`, mod.ini `Edits`), and an archive of
a few INI files, written by `generals-mod/make-mod.py` of commanders-tools: our own text, and Generals' death sounds and
launch messages in Zero Hour's form, which it makes from the Generals files of the build host's Zero Hour folder. make-generals.py copies that
folder into `<inputs>/<version>/` and writes mod.json and `maps-generals.json` beside it, from Generals' archives of the
Zero Hour folder of the build host (armies, colors, maps), which it reads and never copies:

```
python3 -I generals-mod/make-mod.py /tmp/generals-mod <Zero Hour folder>
python3 -I tools/mods/generals/make-generals.py /tmp/generals-mod <Zero Hour folder> ~/commanders-kits/inputs/mods/generals <version> <data checksum>
```

The data checksum is the one the server reports with the mod. `make-mod-index.py` lists the files of edits that mod.ini
names with it, so the browser and the native shell download them.

## Rules over the player's own files: Zero Hour Reforged

`zh-reforged/make-zh-reforged.py` makes the input of the kits for Zero Hour Reforged: rules, strings and pictures of its own that
the engine reads after the game's files (mod.ini `Patch`, `Add` and `Strings`), 4 MB in all, written by `zh-reforged/make-mod.py`
of commanders-tools from the project's repository. The armies, colors and maps stay Zero Hour's, so its mod.json names none:

```
python3 -I zh-reforged/make-mod.py /tmp/zh-reforged <clone of the project> <Zero Hour folder>
python3 -I tools/mods/zh-reforged/make-zh-reforged.py /tmp/zh-reforged ~/commanders-kits/inputs/mods/zh-reforged <version> <data checksum>
```

## A new picture for the same rules: Zero Hour Remastered

Its rules are those of the Community Patch, so its game servers read the archives of the patch alone. The browser runs an
engine of its own (games.json: `engine`), and downloads those archives with one of the pictures and models that the engine
draws. `zh-remastered/input.sh` of commanders-tools makes both, the page and the mod.
