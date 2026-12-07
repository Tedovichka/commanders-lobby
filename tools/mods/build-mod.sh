#!/usr/bin/env bash
# The input of the kits for a mod, built from its downloads as its source.json describes it:
#   build-mod.sh <source.json> <folder of the downloads> <inputs folder of the mod>
# e.g. build-mod.sh tools/mods/contra/source.json ~/commanders-kits/inputs/mods/contra/downloads ~/commanders-kits/inputs/mods/contra
# It writes <inputs>/<version>/ and then names that version in <inputs>/VERSION (first line):
#   <id>-NN.big          the archives of source.json "archives" (lowest priority first) merged: each path from the
#                        archive that wins it, byte for byte, in archives of at most 500,000,000 bytes that share no path
#                        (bigtool.py merge). The mod is not changed, only its container; bigtool.py verify checks each
#                        file against the winner it finds again from the sources' names, as the game orders them.
#   manifest.tsv         each file: archive, path, size, SHA-1, source archive
#   mod.json, maps-<id>.json, mod.ini   mod-manifest.py (mod.ini: what the engine started on the folder hides)
#   labels.tsv           labels.py: the labels of the INI and windows against the string tables, with ZH_DIR
# A version folder that exists is left alone: a change of the data needs a new "version" in source.json, so that the
# players' copies update.
#   ZH_DIR=<Zero Hour folder>        for the labels and the checksum
#   CP_DIR=<Community Patch folder>  its English CSF, for the labels
#   SERVER=<commanders-server>       starts it on the result with -mod and checks the data checksum against source.json
# The downloads are untrusted data: only their archives and readme are extracted, nothing of them runs, and the Python
# scripts run isolated (-I).
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd -P)"
SOURCE="$(cd "$(dirname "$1")" && pwd -P)/$(basename "$1")"
DOWNLOADS="$(cd "$2" && pwd -P)"
INPUTS="$3"
field() { python3 -I -c 'import json, sys; v = json.load(open(sys.argv[1]))[sys.argv[2]]; print(v if isinstance(v, str) else json.dumps(v))' "$SOURCE" "$1"; }
ID="$(field id)"
VERSION="$(field version)"
LIMIT="${LIMIT:-500000000}"
case "$VERSION" in ""|*/*|.*) echo "bad version '$VERSION'" >&2; exit 1 ;; esac
OUT="$INPUTS/$VERSION"
[ -e "$OUT" ] && { echo "$OUT exists: give source.json a new version for new data" >&2; exit 1; }
mkdir -p "$INPUTS"
WORK="$(mktemp -d "$INPUTS/.build.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

# The downloads: size and MD5 as their pages give them.
python3 -I - "$SOURCE" "$DOWNLOADS" <<'PY'
import hashlib, json, os, sys
source, folder = json.load(open(sys.argv[1])), sys.argv[2]
for d in source["downloads"]:
    path = os.path.join(folder, d["file"])
    h = hashlib.md5()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    if os.path.getsize(path) != d["bytes"] or h.hexdigest() != d["md5"]:
        sys.exit(f"{d['file']}: {os.path.getsize(path)} bytes, md5 {h.hexdigest()}; expected {d['bytes']}, {d['md5']}")
    print(f"{d['file']}: {d['bytes']} bytes, md5 ok")
PY

# Their archives and readme, each download over the ones before, in the order of source.json, flattened: only the
# archives that source.json names are used, so others of subfolders (Contra's contra/vpn/zt-*.ctr) do no harm. The
# kinds of archives are those of source.json's names (.big, .ctr, ShockWave's .gib...); the readme is source.json's
# "readme" (Readme*.txt by default). An installer (.exe) is only opened by 7z, never run. A download that is an installer
# 7z cannot open says its kind ("installer"): "sim", Smart Install Maker, read whole by simtool.py into $WORK/l/<file>
# (the loose files below take it from there) and its archives taken from the top of its install folder; "clickteam",
# Clickteam Install Creator, whose archives clickteam.py reads. A download's "folder" is the folder of the installed tree
# whose top holds its archives (C&C World War II's GenLauncher folder, GLM/World War 2/0.28), the install folder by default.
# unrar ends with 10 when a download has none of the names asked for, unzip with 11.
mapfile -t ARCHIVES < <(field archives | python3 -I -c 'import json, sys; print("\n".join(json.load(sys.stdin)))')
mapfile -t KINDS < <(printf '%s\n' "${ARCHIVES[@]}" | sed -n 's/.*\(\.[^.]*\)$/*\1/p' | sort -u)
# "readme": null for a mod whose downloads have none worth reading (C&C World War II's setup has only EA's and its launcher's).
README_NAME="$(python3 -I -c 'import json, sys; print(json.load(open(sys.argv[1])).get("readme", "Readme*.txt") or "")' "$SOURCE")"
README_ARGS=()
[ -z "$README_NAME" ] || README_ARGS=("$README_NAME")
mkdir -p "$WORK/x"
while IFS='|' read -r file installer folder; do
	case "$installer" in
		sim)
			mkdir -p "$WORK/l"
			python3 -I "$HERE/simtool.py" extract "$DOWNLOADS/$file" "$WORK/l/$file" > "$WORK/sim-$file.txt"
			for kind in "${KINDS[@]}" ${README_ARGS[@]+"${README_ARGS[@]}"}; do
				find "$WORK/l/$file/$folder" -maxdepth 1 -type f -iname "$kind" -exec cp -f {} "$WORK/x/" \;
			done
			continue ;;
		clickteam)
			python3 -I "$HERE/clickteam.py" extract "$DOWNLOADS/$file" "$WORK/x" "${KINDS[@]}" ${README_ARGS[@]+"${README_ARGS[@]}"} > /dev/null
			continue ;;
		"") ;;
		*) echo "$file: installer kind '$installer' unknown" >&2; exit 1 ;;
	esac
	case "$file" in
		*.rar) unrar e -o+ -idq "$DOWNLOADS/$file" "${KINDS[@]}" ${README_ARGS[@]+"${README_ARGS[@]}"} "$WORK/x/" || [ $? -eq 10 ] ;;
		*.zip) unzip -qo -j "$DOWNLOADS/$file" "${KINDS[@]}" ${README_ARGS[@]+"${README_ARGS[@]}"} -d "$WORK/x/" || [ $? -eq 11 ] ;;
		*.7z|*.exe) 7z e -y -r -bso0 -bsp0 -o"$WORK/x" "$DOWNLOADS/$file" "${KINDS[@]}" ${README_ARGS[@]+"${README_ARGS[@]}"} ;;
		*) echo "$file: neither rar, zip, 7z nor exe" >&2; exit 1 ;;
	esac
done < <(field downloads | python3 -I -c 'import json, sys; print("\n".join(d["file"] + "|" + d.get("installer", "") + "|" + d.get("folder", "") for d in json.load(sys.stdin)))')
# Installers inside a download ("installers" of source.json: download, from, entries): the installer is taken out of
# the download and opened by 7z as the archive it is, never run, and each of its entries named there (an installer may
# keep its files under numbers, as Light of Five Stars' does) is saved under the name of the file it installs. A Clickteam
# Install Creator installer ("kind": "clickteam", ShockWave's), which 7z cannot open, is read by clickteam.py.
mapfile -t INSTALLER_ENTRIES < <(python3 -I -c 'import json, sys
for i in json.load(open(sys.argv[1])).get("installers", []):
    for entry, name in i["entries"].items():
        print(i["download"], i["from"], entry, name, i.get("kind", "7z"), sep="\t")' "$SOURCE")
for line in "${INSTALLER_ENTRIES[@]}"; do
	IFS=$'\t' read -r download from entry name kind <<< "$line"
	case "$name" in */*|..*|"") echo "installer entry $entry: bad name '$name'" >&2; exit 1 ;; esac
	installer="$WORK/i/$(basename "$from")"
	if [ ! -f "$installer" ]; then
		mkdir -p "$WORK/i"
		case "$download" in
			*.rar) unrar p -inul "$DOWNLOADS/$download" "$from" > "$installer" ;;
			*.zip) unzip -p "$DOWNLOADS/$download" "$from" > "$installer" ;;
			*.7z) 7z e -so "$DOWNLOADS/$download" "$from" > "$installer" ;;
			*) echo "$download: neither rar, zip nor 7z" >&2; exit 1 ;;
		esac
		[ -s "$installer" ] || { echo "$from is not in $download" >&2; exit 1; }
	fi
	if [ "$kind" = clickteam ]; then
		rm -rf "$WORK/c" && mkdir -p "$WORK/c"
		python3 -I "$HERE/clickteam.py" extract "$installer" "$WORK/c" "$entry" > /dev/null
		find "$WORK/c" -type f -exec mv {} "$WORK/x/$name" \;
	else
		7z e -so "$installer" "$entry" > "$WORK/x/$name"
	fi
	[ -s "$WORK/x/$name" ] || { echo "entry $entry is not in $from" >&2; exit 1; }
	echo "installer $download:$from entry $entry -> $name"
done
for a in "${ARCHIVES[@]}"; do
	[ -f "$WORK/x/$a" ] || { echo "$a is in none of the downloads" >&2; exit 1; }
done

# Loose files ("loose" of source.json: download, from, path): the engine reads a mod's data only from archives, and a
# loose file of the game folder wins over every archive. They are packed as they are into one archive of ours, merged
# last so that it wins, and checked as winning first (bigtool.py verify --loose). Each download that has some is
# extracted whole, with its folders.
LOOSE=()
mapfile -t LOOSE_DOWNLOADS < <(python3 -I -c 'import json, sys; print("\n".join(sorted({e["download"] for e in json.load(open(sys.argv[1])).get("loose", [])})))' "$SOURCE")
if [ -n "${LOOSE_DOWNLOADS[*]}" ]; then
	for file in "${LOOSE_DOWNLOADS[@]}"; do
		d="$WORK/l/$file"
		[ -d "$d" ] && continue  # an installer simtool.py read whole above
		mkdir -p "$d"
		case "$file" in
			*.rar) unrar x -o+ -idq "$DOWNLOADS/$file" "$d/" ;;
			*.zip) unzip -qo "$DOWNLOADS/$file" -d "$d" ;;
			*.7z|*.exe) 7z x -y -bso0 -bsp0 -o"$d" "$DOWNLOADS/$file" ;;
		esac
	done
	python3 -I - "$SOURCE" "$WORK/l" "$WORK/loose" <<'PY'
import json, os, shutil, sys
source, base, out = json.load(open(sys.argv[1])), sys.argv[2], sys.argv[3]
for e in source["loose"]:
    root = os.path.realpath(os.path.join(base, e["download"]))
    src = os.path.realpath(os.path.join(root, e["from"]))
    dest = os.path.join(out, e["path"])
    if not src.startswith(root + os.sep) or ".." in e["path"].replace("\\", "/").split("/"):
        sys.exit(f"loose {e}: outside the download or the game folder")
    if os.path.isdir(src):
        shutil.copytree(src, dest, symlinks=True, dirs_exist_ok=True)
    elif os.path.isfile(src):
        os.makedirs(os.path.dirname(dest), exist_ok=True)
        shutil.copyfile(src, dest)
    else:
        sys.exit(f"loose {e['from']}: not in {e['download']}")
    print(f"loose {e['download']}:{e['from']} -> {e['path']}")
PY
	python3 -I "$HERE/bigtool.py" pack-dir "$WORK/x/loose.big" "$WORK/loose"
	LOOSE=("$WORK/x/loose.big")
fi
python3 -I "$HERE/bigtool.py" merge "$WORK/out" "$LIMIT" "$ID-" "${ARCHIVES[@]/#/$WORK/x/}" "${LOOSE[@]}"
python3 -I "$HERE/bigtool.py" verify "$WORK/out" ${LOOSE:+--loose "${LOOSE[0]}"} "${ARCHIVES[@]/#/$WORK/x/}"

if [ -n "${ZH_DIR:-}" ]; then
	python3 -I "$HERE/labels.py" "$ZH_DIR" "$WORK/out" ${CP_DIR:+"$CP_DIR"} > "$WORK/out/labels.tsv" 2> "$WORK/labels.txt"
	cat "$WORK/labels.txt"
fi
README=""
[ -z "$README_NAME" ] || README="$(ls "$WORK"/x/$README_NAME 2>/dev/null | head -1 || true)"
python3 -I "$HERE/mod-manifest.py" "$SOURCE" "$WORK/out" "${README:-}" ${ZH_DIR:+"$WORK/labels.txt"}

if [ -n "${SERVER:-}" ]; then
	# A test game of computer players, 30 frames, only for the checksum of the data the server reports: on source.json's
	# "checkMap" (a map of the mod's, as "maps/berlin", for a mod without Zero Hour's), random armies, which the
	# checksum of the data does not depend on and which every mod has.
	C="$WORK/check"; mkdir -p "$C"
	CHECK_MAP="$(python3 -I -c 'import json, sys; print(json.load(open(sys.argv[1])).get("checkMap", "maps/tournament desert"))' "$SOURCE")"
	cat > "$C/server.cfg" <<CFG
port=${CHECK_PORT:-8969}
bindAddress=127.0.0.1
gameOptions=US=0;M=00$CHECK_MAP;MC=0;MS=0;SD=1;C=100;SR=0;SC=10000;O=N;S=HTest,0,8088,TT,0,-1,0,-1,1:CH,1,-1,1,-1:X:X:X:X:X:X:;
slot0=1111111111111111
waitForPlayersSeconds=1
statusFile=$C/server.status.json
testFrames=30
testSpeed=0
CFG
	( cd "${ZH_DIR:?SERVER needs ZH_DIR}" && HOME="$C" timeout 300 "$SERVER" -setCwd "$ZH_DIR" -mod "$WORK/out" -authoritativeServer "$C/server.cfg" > "$C/out.txt" 2>&1 ) || true
	GOT="$(grep -o 'the data of the game have the checksum [0-9A-F]*' "$C/server.cfg.log" | awk '{print $NF}' || true)"
	WANT="$(field dataChecksum)"
	echo "data checksum: $GOT (source.json: $WANT)"
	[ "$GOT" = "$WANT" ] || { echo "the checksum differs: set dataChecksum in source.json after checking why" >&2; exit 1; }
fi

cp "$SOURCE" "$WORK/out/source.json"
mv "$WORK/out" "$OUT"
echo "$VERSION" > "$INPUTS/VERSION.new" && mv "$INPUTS/VERSION.new" "$INPUTS/VERSION"
ls -la "$OUT"
