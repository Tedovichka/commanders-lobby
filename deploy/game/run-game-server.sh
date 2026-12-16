#!/usr/bin/env bash
# Starts one headless game server with the config that the lobby service wrote:
#   GAME_DIR=/path/to/zero/hour ./run-game-server.sh /path/to/matches/<game>/server.cfg
# The lobby service runs it. The game server is a Linux program, commanders-server, and stays here,
# in the server kit; it takes the files of the game from the Zero Hour folder, GAME_DIR, and puts
# nothing there. It writes its log next to the config, as server.cfg.log.
#   GAME_DIR=/path/to/zero/hour GAME_MATCHES=/path/to/matches ./run-game-server.sh --host /path/to/host.sock
# starts the host of game servers instead: it loads the game once and starts each game that the lobby
# service asks for on that Unix socket in a fork of itself (GameServer.Host). The games are in GAME_MATCHES,
# the folder of the socket without it.
# GAME_MOD names the -mod folder of the game (games.json): under this folder of the kit or absolute; empty for
# none, as Zero Hour 1.04. GAME_HIDE names loose paths of the Zero Hour folder, one on each line, that the game
# server of the game must not see, as Data/Scripts for a mod whose own scripts the loose ones would beat. The lobby
# service sets both for each game and each host of its own.
set -uo pipefail
HERE="$(cd "$(dirname "$0")" && pwd -P)"
GAME_DIR="$(cd "${GAME_DIR:?GAME_DIR names the Zero Hour folder}" && pwd -P)"
# The data of the game, which the clients load too: a client of other data cannot join. Without GAME_MOD, as from a
# lobby of before the games, the Community Patch of the kit.
MOD=()
MOD_DIR=""
if [ -z "${GAME_MOD+set}" ]; then
	[ -d "$HERE/patch" ] && MOD_DIR="$HERE/patch"
elif [ -n "$GAME_MOD" ]; then
	case "$GAME_MOD" in /*) MOD_DIR="$GAME_MOD" ;; *) MOD_DIR="$HERE/$GAME_MOD" ;; esac
	if [ ! -d "$MOD_DIR" ]; then
		echo "The folder of the game, $MOD_DIR, is missing." >&2
		exit 2
	fi
	MOD_DIR="$(cd "$MOD_DIR" && pwd -P)"
fi
[ -n "$MOD_DIR" ] && MOD=(-mod "$MOD_DIR")

# The game servers take what the players send, so each runs in a sandbox of bubblewrap where there is
# one, as on a PC at home: it sees the system, this kit and the files of the game read only, writes only
# into the folder of its games, and sees nothing else of the home folder, nor the key of the node or any
# other variable of the environment. GAME_SANDBOX=0 runs it as it is. Without --die-with-parent: Linux
# takes the thread that started a process for its parent, and the node starts it from a thread of its
# pool, which ends after 20 seconds without work and took the host of game servers with it.
# sandbox <folder it writes> [more folders it writes]: the first is its home.
sandbox() {
	local writable="$1" folder
	SANDBOX=()
	if [ "${GAME_SANDBOX:-1}" = 0 ]; then
		return
	fi
	if ! command -v bwrap > /dev/null 2>&1; then
		echo "No bubblewrap (bwrap) on this machine: the game server runs without a sandbox." >&2
		return
	fi
	# A system may forbid the namespaces of users that bubblewrap needs.
	if ! bwrap --unshare-user --ro-bind / / --dev /dev true > /dev/null 2>&1; then
		echo "Bubblewrap (bwrap) cannot make a sandbox on this machine: the game server runs without one." >&2
		return
	fi
	# /tmp is its own, but for the folders it writes there.
	local temporary=(--tmpfs /tmp) binds=()
	for folder in "$@"; do
		[ "$folder" = /tmp ] && temporary=(--bind /tmp /tmp)
		binds+=(--bind "$folder" "$folder")
	done
	# A mod outside the kit, as one of a stand under the home folder, is seen read only too.
	local mod=()
	[ -n "$MOD_DIR" ] && mod=(--ro-bind "$MOD_DIR" "$MOD_DIR")
	# The folders that the game must not see are empty in the sandbox.
	local hidden=() path
	while IFS= read -r path; do
		[ -n "$path" ] && [ -d "$GAME_DIR/$path" ] && hidden+=(--tmpfs "$GAME_DIR/$path")
	done <<< "${GAME_HIDE:-}"
	# The private folders of the service that starts the game server (GAME_PRIVATE, one on each line: its data folder,
	# with the key of the nodes, the certificate and the database) are empty in the sandbox, also where they lie outside
	# the home folder, as /srv for a node. The folders the game server writes, which may lie inside one, come back on top.
	# A folder under the home folder is hidden with it already; one that holds the kit or the game is left as it is.
	local private=() inside
	while IFS= read -r path; do
		[ -n "$path" ] && [ -d "$path" ] || continue
		path="$(cd "$path" && pwd -P)"
		case "$path/" in "$HOME"/*) continue ;; esac
		inside=0
		for folder in "$HERE" "$GAME_DIR" ${MOD_DIR:+"$MOD_DIR"}; do
			case "$folder/" in "$path"/*) inside=1 ;; esac
		done
		[ "$inside" = 0 ] && private+=(--tmpfs "$path")
	done <<< "${GAME_PRIVATE:-}"
	SANDBOX=(bwrap --new-session --unshare-user --unshare-ipc --unshare-uts --unshare-cgroup-try
		--ro-bind / / --dev /dev --proc /proc "${temporary[@]}" --tmpfs "$HOME"
		--ro-bind "$HERE" "$HERE" --ro-bind "$GAME_DIR" "$GAME_DIR" ${hidden[@]+"${hidden[@]}"} ${mod[@]+"${mod[@]}"}
		${private[@]+"${private[@]}"} "${binds[@]}"
		--clearenv --setenv PATH /usr/bin:/bin --setenv HOME "$writable" --setenv LANG C.UTF-8 --cap-drop ALL
		--chdir "$GAME_DIR" --)
}

# Without a sandbox the paths of GAME_HIDE are left out of a view of the Zero Hour folder: a folder of links to all the
# rest of it, made once beside the games (in <base>/.game-view-<sum>), which the game then runs in as its GAME_DIR.
# mirror <from> <to> <hidden paths, relative, one on each line>
# Nothing of it is written through a link: a folder of the view that is a link already (another process at work in the
# same place) stops it, and ln -n makes no link inside the folder that an existing link names. The Zero Hour folder is
# only read.
mirror() {
	local from="$1" to="$2" hidden="$3" entry name rest
	if [ -L "$to" ]; then
		echo "The view $to is a link: not built through it." >&2
		return 1
	fi
	mkdir -p "$to"
	shopt -s nullglob dotglob
	for entry in "$from"/*; do
		name="$(basename "$entry")"
		# The paths under this entry that are hidden: none, the entry itself, or some inside it.
		rest="$(printf '%s\n' "$hidden" | sed -n "s|^$(printf '%s' "$name" | sed 's/[][\.*^$|]/\\&/g')\(/\(.*\)\)\{0,1\}$|.\2|p")"
		if printf '%s\n' "$rest" | grep -qx '\.'; then
			continue
		elif [ -n "$rest" ] && [ -d "$entry" ]; then
			mirror "$entry" "$to/$name" "$(printf '%s\n' "$rest" | sed 's|^\.||')" || return 1
		else
			ln -sn "$entry" "$to/$name" || return 1
		fi
	done
	shopt -u nullglob dotglob
}
hide_without_sandbox() {
	local base="$1" view
	[ -n "${GAME_HIDE:-}" ] && [ ${#SANDBOX[@]} -eq 0 ] || return 0
	view="$base/.game-view-$(printf '%s\n%s' "$GAME_DIR" "$GAME_HIDE" | cksum | cut -d' ' -f1)"
	# Built apart by each that finds none, as a host and its first game at once: the first rename wins.
	if [ ! -d "$view" ]; then
		rm -rf "$view.new.$$"
		if ! mirror "$GAME_DIR" "$view.new.$$" "$GAME_HIDE"; then
			rm -rf "$view.new.$$"
			echo "The view of the Zero Hour folder could not be made: the game does not start." >&2
			exit 2
		fi
		mv -T "$view.new.$$" "$view" 2>/dev/null || rm -rf "$view.new.$$"
	fi
	echo "No sandbox: the game runs in $view, the Zero Hour folder without $(printf '%s' "$GAME_HIDE" | tr '\n' ' ')." \
		"Without a sandbox the engine runs one game server at a time for each user: a second stops at its start." >&2
	GAME_DIR="$view"
}

if [ "${1:-}" = --host ]; then
	if ! grep -qa -- -authoritativeServerHost "$HERE/commanders-server"; then
		echo "This game server has no host of game servers; the games start each on its own."
		exit 3
	fi
	# The games of the host are in the folder of the matches, and its socket next to them, or, where their path is too
	# long for a socket, in a folder of the lobby service under /tmp: it writes both.
	SOCKET_DIR="$(cd "$(dirname "$2")" && pwd -P)"
	MATCHES="$(cd "${GAME_MATCHES:-$SOCKET_DIR}" && pwd -P)"
	if [ "$SOCKET_DIR" = "$MATCHES" ]; then sandbox "$MATCHES"; else sandbox "$MATCHES" "$SOCKET_DIR"; fi
	hide_without_sandbox "$MATCHES"
	cd "$GAME_DIR"
	exec ${SANDBOX[@]+"${SANDBOX[@]}"} "$HERE/commanders-server" -setCwd "$GAME_DIR" ${MOD[@]+"${MOD[@]}"} -authoritativeServerHost "$2"
fi
CONFIG="$(cd "$(dirname "$1")" && pwd -P)/$(basename "$1")"
sandbox "$(dirname "$CONFIG")"
hide_without_sandbox "$(dirname "$(dirname "$CONFIG")")"
cd "$GAME_DIR"
# The game would take the folder of the program for its files: -setCwd names the Zero Hour folder.
exec ${SANDBOX[@]+"${SANDBOX[@]}"} "$HERE/commanders-server" -setCwd "$GAME_DIR" ${MOD[@]+"${MOD[@]}"} -authoritativeServer "$CONFIG"
