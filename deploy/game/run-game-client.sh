#!/usr/bin/env bash
# Starts the game on Linux under the Proton of Zero Hour. CommandersOnline starts it to show itself in
# the game window, connecting back to a port of the client:
#   ./run-game-client.sh --frontend <port> <log file>
# or with a ticket of a match, as the console client writes it:
#   ./run-game-client.sh /path/to/client-<game>.cfg
# Extra game arguments come from CLIENT_ARGS: by default a 1024x768 window for a ticket and a
# 1600x900 window for the client. CLIENT_ARGS="-fullscreen" runs either full screen. GAME_MOD names
# the folder of the Community Patch as the game sees it, Z:\..., which CommandersOnline prepares.
# Without Zero Hour from Steam, CommandersOnline asks what runs the game (see proton-env.sh) with
#   ./run-game-client.sh --runners    what there is, a line of key=value each
#   ./run-game-client.sh --prepare    makes the prefix of the choice in COMMANDERS_RUNNER, and for
#                                     Proton downloads the Steam runtime, once
set -uo pipefail
if [ "${1:-}" = "--runners" ]; then
	cd "$(dirname "$0")"
	PROTON_ENV_PROBE=1
	. ./proton-env.sh
	has_python && PYTHON=1 || PYTHON=0
	[ -n "$STEAM_PROTON" ] && [ -n "$COMPAT_DATA" ] && [ -n "$STEAM_ROOT" ] && STEAM=1 || STEAM=0
	printf 'runner=%s\nsteam=%s\nproton=%s\ndownloaded=%s\numu=%s\npython=%s\nwine=%s\n' \
		"$RUNNER" "$STEAM" "$UMU_PROTON" "$(downloaded_proton)" "$UMU_RUN" "$PYTHON" "$SYSTEM_WINE"
	exit 0
fi
if [ "${1:-}" = "--prepare" ]; then
	cd "$(dirname "$0")"
	. ./proton-env.sh
	case "$RUNNER" in
		proton) exec "${RUN[@]}" "" ;;
		wine) exec "${RUN[@]}" wineboot -i ;;
		*) exit 0 ;;
	esac
fi
if [ "${1:-}" = "--frontend" ] || [ "${1:-}" = "--lobby" ]; then
	PORT="$2"
	LOG="${3:-/tmp/commanders-online-game.log}"
	cd "$(dirname "$0")"
	. ./proton-env.sh
	MOD=()
	[ -n "${GAME_MOD:-}" ] && MOD=(-mod "$GAME_MOD")
	# shellcheck disable=SC2086
	exec "${RUN[@]}" CommandersOnlineGame.exe -lobbyFrontend "$PORT" ${CLIENT_ARGS:--win -xres 1600 -yres 900} ${MOD[@]+"${MOD[@]}"} > "$LOG" 2>&1
fi
CONFIG="$(cd "$(dirname "$1")" && pwd -P)/$(basename "$1")"
cd "$(dirname "$0")"
. ./proton-env.sh
MOD=()
[ -n "${GAME_MOD:-}" ] && MOD=(-mod "$GAME_MOD")
# shellcheck disable=SC2086
exec "${RUN[@]}" CommandersOnlineGame.exe -authoritativeClient "$CONFIG" ${CLIENT_ARGS:--win -xres 1024 -yres 768} ${MOD[@]+"${MOD[@]}"} > "$CONFIG.stdout.log" 2>&1
