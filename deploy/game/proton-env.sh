#!/usr/bin/env bash
# Fills RUN with the command that starts a Windows program, and RUNNER with its kind. Source it with
# the Zero Hour folder as the current folder. In this order:
#   WINE, when set: that Wine, for example on a server without Steam: WINE=wine.
#   steam:  the Proton of the Steam version of Zero Hour and its prefix, the way Steam runs the game.
#   proton: without that, Proton through umu-launcher in the Steam runtime, the way Steam runs games,
#           with the Proton of Steam or the GE-Proton that CommandersOnline downloaded.
#   wine:   the Wine of the system.
# A Zero Hour from a disc or the EA app has no prefix of Steam: CommandersOnline asks the player
# for Proton or Wine and passes the choice in COMMANDERS_RUNNER. Both keep a prefix of their own in
# ~/.local/share/CommandersOnline. With PROTON_ENV_PROBE=1 it only finds what there is.

ZERO_HOUR_APP_ID=2732960
RUNNER_DATA="${XDG_DATA_HOME:-$HOME/.local/share}/CommandersOnline"

steam_roots() {
	local root
	for root in "$HOME/.local/share/Steam" "$HOME/.steam/steam" "$HOME/.steam/root" \
		"$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"; do
		[ -d "$root/steamapps" ] && (cd "$root" && pwd -P)
	done | sort -u
}

# The Steam library of the game, also for a folder of links to the files of the game.
GAME_LIBRARY=""
GAME_FOLDER="$PWD"
[ -L INIZH.big ] && GAME_FOLDER="$(dirname "$(readlink -f INIZH.big)")"
if [ "$(basename "$(dirname "$GAME_FOLDER")")" = "common" ]; then
	GAME_LIBRARY="$(cd "$GAME_FOLDER/../.." && pwd -P)"
fi

find_proton() {
	local libraries=() candidate
	[ -n "$GAME_LIBRARY" ] && libraries+=("$GAME_LIBRARY")
	while IFS= read -r root; do libraries+=("$root/steamapps"); done < <(steam_roots)
	for library in ${libraries[@]+"${libraries[@]}"}; do
		while IFS= read -r candidate; do
			[ -x "$candidate/proton" ] && { echo "$candidate"; return; }
		done < <(ls -d "$library/common/Proton "[0-9]* 2>/dev/null | sort -V -r)
		[ -x "$library/common/Proton - Experimental/proton" ] && { echo "$library/common/Proton - Experimental"; return; }
	done
	while IFS= read -r root; do
		for candidate in "$root/compatibilitytools.d/"*; do
			[ -x "$candidate/proton" ] && { echo "$candidate"; return; }
		done
	done < <(steam_roots)
}

find_compat_data() {
	[ -n "$GAME_LIBRARY" ] && [ -d "$GAME_LIBRARY/compatdata/$ZERO_HOUR_APP_ID/pfx" ] && { echo "$GAME_LIBRARY/compatdata/$ZERO_HOUR_APP_ID"; return; }
	while IFS= read -r root; do
		[ -d "$root/steamapps/compatdata/$ZERO_HOUR_APP_ID/pfx" ] && { echo "$root/steamapps/compatdata/$ZERO_HOUR_APP_ID"; return; }
	done < <(steam_roots)
}

# The newest GE-Proton that CommandersOnline downloaded.
downloaded_proton() {
	local candidate
	while IFS= read -r candidate; do
		[ -x "$candidate/proton" ] && { echo "$candidate"; return; }
	done < <(ls -d "$RUNNER_DATA/proton/"*/ 2>/dev/null | sed 's|/$||' | sort -V -r)
}

# umu-launcher of the system, or the one CommandersOnline downloaded, which needs Python 3.10.
find_umu() {
	if command -v umu-run > /dev/null 2>&1; then
		command -v umu-run
	elif [ -f "$RUNNER_DATA/umu/umu-run" ] && has_python; then
		echo "$RUNNER_DATA/umu/umu-run"
	fi
}

has_python() {
	python3 -c 'import sys; sys.exit(sys.version_info < (3, 10))' > /dev/null 2>&1
}

STEAM_PROTON="$(find_proton)"
COMPAT_DATA="$(find_compat_data)"
STEAM_ROOT="$(steam_roots | head -n 1)"
UMU_RUN="$(find_umu)"
UMU_PROTON="$(downloaded_proton)"
UMU_PROTON="${UMU_PROTON:-$STEAM_PROTON}"
SYSTEM_WINE="$(command -v wine 2>/dev/null)"

RUN=()
RUNNER=""
if [ -n "${WINE:-}" ]; then
	RUNNER=wine
	RUN=("$WINE")
elif [ -n "$STEAM_PROTON" ] && [ -n "$COMPAT_DATA" ] && [ -n "$STEAM_ROOT" ]; then
	RUNNER=steam
	export STEAM_COMPAT_DATA_PATH="$COMPAT_DATA"
	export STEAM_COMPAT_CLIENT_INSTALL_PATH="$STEAM_ROOT"
	export SteamAppId="$ZERO_HOUR_APP_ID"
	export SteamGameId="$ZERO_HOUR_APP_ID"
	RUN=("$STEAM_PROTON/proton" run)
elif [ "${COMMANDERS_RUNNER:-}" != wine ] && [ -n "$UMU_RUN" ] && [ -n "$UMU_PROTON" ]; then
	RUNNER=proton
	export WINEPREFIX="$RUNNER_DATA/proton-prefix"
	export PROTONPATH="$UMU_PROTON"
	export GAMEID=0
	export STORE=none
	RUN=("$UMU_RUN")
elif [ "${COMMANDERS_RUNNER:-}" != proton ] && [ -n "$SYSTEM_WINE" ]; then
	RUNNER=wine
	export WINEPREFIX="$RUNNER_DATA/wine-prefix"
	# No questions about Mono and Gecko in a new prefix: the game needs neither.
	export WINEDLLOVERRIDES="${WINEDLLOVERRIDES:+$WINEDLLOVERRIDES;}mscoree=;mshtml="
	export WINEDEBUG="${WINEDEBUG:--all}"
	RUN=("$SYSTEM_WINE")
fi

if [ -z "$RUNNER" ] && [ "${PROTON_ENV_PROBE:-}" != 1 ]; then
	echo "Neither the Proton of Zero Hour from Steam nor Proton or Wine for it was found. Start CommandersOnline to choose one, or set WINE." >&2
	exit 1
fi
[ -n "${WINEPREFIX:-}" ] && mkdir -p "$WINEPREFIX"
