#!/usr/bin/env bash
# Runs this server kit as a game node of a lobby elsewhere: it connects to the lobby and runs the
# games that the lobby gives it. Everything goes through the lobby, the players' games and the
# broadcasts for the spectators too, so this machine needs no open port and no address of its own;
# a PC at home will do. Once, with the key of the lobby, from data/node-key in the lobby's folder:
#   NODE_KEY=<key> ./run-node.sh
# It keeps the key in data/node-key, and needs it no more after that. LOBBY_URL names the lobby,
# https://play.commanders-online.net by default; NODE_NAME the node in the lobby, the name of this
# machine by default; MAX_GAMES the games at once, one for each processor but one by default;
# NODE_REGION a region of the lobby whose games it takes first; COUNTRY the country of the node on
# the site, an ISO code like DE, by default the one of its address; MAX_PLAYERS the people in its
# games at once, no bound by default; NODE_PRIORITY a number, 0 by default: the lobby gives a new
# game to the nodes of the highest one first while they have room, as a small node beside the lobby
# before a larger one elsewhere. It finds the Zero Hour folder in
# the Steam libraries by itself, or takes GAME_DIR. The folders of the games stay in
# data/node-games (LOBBY_DATA). The game servers take UDP ports 8200 to 8299 of this machine, which
# only the node talks to. install-service.sh --node runs it as a service of the user.
# NODE_COLOR=blue or green runs it as one of the two services of a node that takes the deploys of its
# lobby while its games run (install-node-colors.sh): a deploy starts the next kit as the color that
# is not running, beside the other, which finishes its games and then stops by itself. Each color
# has a name of its own in the lobby, NODE_NAME-<color>, half of the UDP ports (blue the lower,
# green the upper), its own TCP port for the broadcasts (5091, 5092) and its own folder of games,
# data/node-games-<color>; the key in data/ is shared (LOBBY_DATA names the folder of the node).
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd -P)"
DATA="${LOBBY_DATA:-$HERE/data}"
COLOR="${NODE_COLOR:-}"
case "$COLOR" in
	""|blue|green) ;;
	*) echo "NODE_COLOR is blue or green, or not set." >&2; exit 1 ;;
esac
GAMES="$DATA/node-games${COLOR:+-$COLOR}"

. "$HERE/find-zero-hour.sh"

GAME_DIR="${GAME_DIR:-$(find_game_dir || true)}"
if [ -z "$GAME_DIR" ] || [ ! -f "$GAME_DIR/INIZH.big" ]; then
	echo "No Zero Hour folder was found in the Steam libraries. Set GAME_DIR to the folder of Zero Hour." >&2
	exit 1
fi
if [ ! -f "$HERE/game/commanders-server" ]; then
	echo "game/commanders-server is missing: unpack the whole server kit here." >&2
	exit 1
fi
mkdir -p "$GAMES"
# NODE_KEY, or the Node__Key of an older setup, goes into data/node-key and out of the environment of
# the node: there the game servers, which run as the same user, could read it.
NODE_KEY="${NODE_KEY:-${Node__Key:-}}"
if [ -n "$NODE_KEY" ]; then
	(umask 077 && printf '%s\n' "$NODE_KEY" > "$DATA/node-key")
fi
unset NODE_KEY Node__Key
if [ ! -s "$DATA/node-key" ]; then
	echo "The node needs the key of the lobby, from data/node-key in the folder of the lobby: NODE_KEY=<key> ./run-node.sh" >&2
	exit 1
fi
# An archive may lose the right to run them on the way.
chmod +x "$HERE/game/run-game-server.sh" "$HERE/game/commanders-server" "$HERE/lobby-server/Lobby.Server"
export GAME_DIR

export Node__LobbyUrl="${LOBBY_URL:-https://play.commanders-online.net}"
export Node__KeyFile="$DATA/node-key"
# The game servers see nothing of data/, the key in it and the games of the other color, but for their own games.
export GAME_PRIVATE="$DATA"
if [ -n "$COLOR" ]; then
	# The ports of the node, Node__FirstPort to Node__LastPort (8200 to 8299 by default), in two halves.
	FIRST="${Node__FirstPort:-8200}"
	LAST="${Node__LastPort:-8299}"
	HALF=$(( (LAST - FIRST + 1) / 2 ))
	RELAY="${Node__RelayPort:-5091}"
	if [ "$COLOR" = blue ]; then
		export Node__FirstPort="$FIRST" Node__LastPort=$((FIRST + HALF - 1)) Node__RelayPort="$RELAY"
	else
		export Node__FirstPort=$((FIRST + HALF)) Node__LastPort="$LAST" Node__RelayPort=$((RELAY + 1))
	fi
	# A game server takes a port: no more games than the color has.
	[ -n "${MAX_GAMES:-}" ] && [ "$MAX_GAMES" -gt "$HALF" ] && MAX_GAMES="$HALF"
	NODE_NAME="${NODE_NAME:-$(hostname)}-$COLOR"
	# Once it drains, as the lobby runs another game server or its drain file is there, and it has had no game for that
	# long, it stops (NodeOptions.DrainExitMinutes), and its service does not start it again.
	export Node__DrainExitMinutes="${DRAIN_EXIT_MINUTES:-5}"
fi
# A node of one service stops once it drained only when DRAIN_EXIT_MINUTES says after how long.
[ -z "$COLOR" ] && [ -n "${DRAIN_EXIT_MINUTES:-}" ] && export Node__DrainExitMinutes="$DRAIN_EXIT_MINUTES"
[ -n "${NODE_NAME:-}" ] && export Node__Name="$NODE_NAME"
[ -n "${MAX_GAMES:-}" ] && export Node__MaxGames="$MAX_GAMES"
[ -n "${MAX_PLAYERS:-}" ] && export Node__MaxPlayers="$MAX_PLAYERS"
[ -n "${NODE_PRIORITY:-}" ] && export Node__Priority="$NODE_PRIORITY"
[ -n "${NODE_REGION:-}" ] && export Node__Region="$NODE_REGION"
[ -n "${COUNTRY:-}" ] && export Node__Country="$COUNTRY"
export Lobby__Build="$(kit_build "$HERE")"
export Lobby__GameServer__Command="$HERE/game/run-game-server.sh"
# The games start in forks of one host of game servers, which has loaded the game; GAME_HOST=0: each on its own.
[ "${GAME_HOST:-1}" = 0 ] || export Lobby__GameServer__Host=true
# Custom maps go into the Maps folder of the game, from the lobby, before a game on them.
export Lobby__GameServer__GameDirectory="$GAME_DIR"
export Lobby__GameServer__MatchesDirectory="$GAMES"
# A file drain there has the node take no new game and keep its games until they end (a deploy makes it for the color
# it replaced, and removes it before it starts a color); a color then stops once it has had none for DRAIN_EXIT_MINUTES.
export Node__DrainFile="$GAMES/drain"
# A node that runs from releases/<kit> (node-release.sh) plays the replays of the builds of the releases beside it on their
# own game servers, which node-release.sh gc keeps while the lobby's replays need them.
[ "$(basename "$(dirname "$HERE")")" = releases ] && export Node__ReleasesDirectory="$(dirname "$HERE")"
echo "Game node ${Node__Name:-$(hostname)} for $Node__LobbyUrl, game servers in $GAME_DIR, games in $GAMES"
exec "$HERE/lobby-server/Lobby.Server" --node --contentRoot "$HERE/lobby-server"
