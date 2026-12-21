#!/usr/bin/env bash
# Runs the lobby service of Commanders Online on this Linux machine, with the game servers of its
# games, the Linux program game/commanders-server, which takes the files of the game from the Zero
# Hour folder:
#   ./run-lobby.sh
# It finds the Zero Hour folder in the Steam libraries by itself; GAME_DIR names another one, for
# example a copy of the folder of Zero Hour on a server without Steam. The games of the
# players go through the lobby, over its address: a tunnel of Cloudflare to the lobby port is all
# the internet needs (install-service.sh). GAME_TUNNEL=0 sends them to the UDP ports of the game
# servers instead, at this machine's address or at PUBLIC_HOST, an address or a name.
#   GAME_DIR=/path/to/zero/hour ./run-lobby.sh
# The service listens on TCP 5080 (LOBBY_PORT), answers pings on UDP 8087 and gives games the
# UDP ports 8100 to 8199. Its database and the folders of the games stay in data/ next to this
# script (LOBBY_DATA). install-service.sh runs it as a service of the user.
# Game nodes, machines anywhere with this kit (run-node.sh), connect to the lobby with the key in
# data/node-key and run its games, which then go through the lobby to them. The lobby picks a
# node with room for each new game, and runs it here when no node has room. LOCAL_GAMES=0 leaves
# all games to the nodes: the lobby is then only the site and the way to the nodes, and needs no
# Zero Hour folder.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd -P)"
DATA="${LOBBY_DATA:-$HERE/data}"

. "$HERE/find-zero-hour.sh"

LOCAL_GAMES="${LOCAL_GAMES:-1}"
GAME_DIR="${GAME_DIR:-$(find_game_dir || true)}"
if [ "$LOCAL_GAMES" != 0 ]; then
	if [ -z "$GAME_DIR" ] || [ ! -f "$GAME_DIR/INIZH.big" ]; then
		echo "No Zero Hour folder was found in the Steam libraries. Set GAME_DIR to the folder of Zero Hour," >&2
		echo "or LOCAL_GAMES=0 for a lobby whose games run on game nodes only." >&2
		exit 1
	fi
	if [ ! -f "$HERE/game/commanders-server" ]; then
		echo "game/commanders-server is missing: unpack the whole server kit here." >&2
		exit 1
	fi
	# An archive may lose the right to run them on the way.
	chmod +x "$HERE/game/run-game-server.sh" "$HERE/game/commanders-server"
fi
chmod +x "$HERE/lobby-server/Lobby.Server"
export GAME_DIR

ADDRESS="${PUBLIC_HOST:-$(ip -4 route get 1.1.1.1 2>/dev/null | sed -n 's/.* src \([0-9.]*\).*/\1/p' || true)}"
ADDRESS="${ADDRESS:-$(hostname -I 2>/dev/null | awk '{print $1}' || true)}"
ADDRESS="${ADDRESS:-127.0.0.1}"
PORT="${LOBBY_PORT:-5080}"
mkdir -p "$DATA/matches"

# The key of the game nodes, made once and kept in data/, which only this user reads: a node
# (run-node.sh) gives it with NODE_KEY. The lobby reads it from the file: in its environment the
# game servers, which run as the same user, could read it.
if [ ! -s "$DATA/node-key" ]; then
	(umask 077 && head -c 24 /dev/urandom | base64 | tr -d '/+=\n' > "$DATA/node-key")
fi
export Lobby__NodeKeyFile="$DATA/node-key"
# The game servers see nothing of data/ (the key, the certificate, the database, the reports), but for their games.
export GAME_PRIVATE="$DATA"
unset NODE_KEY CLOUDFLARE_TUNNEL_TOKEN
export Lobby__Build="$(kit_build "$HERE")"
[ "$LOCAL_GAMES" = 0 ] && export Lobby__GameServer__Local=false
# The games at once, one for each processor by default, and the country of this machine for the site.
[ -n "${MAX_GAMES:-}" ] && export Lobby__GameServer__MaxGames="$MAX_GAMES"
[ -n "${COUNTRY:-}" ] && export Lobby__Country="$COUNTRY"

export Lobby__GameServer__Command="$HERE/game/run-game-server.sh"
# The games start in forks of one host of game servers, which has loaded the game; GAME_HOST=0: each on its own.
# A lobby that runs no games of its own needs no host.
[ "${GAME_HOST:-1}" = 0 ] || [ "$LOCAL_GAMES" = 0 ] || export Lobby__GameServer__Host=true
[ "${GAME_TUNNEL:-1}" = "0" ] && export Lobby__GameServer__Tunnel=false
# Custom maps for the clients to download; the game servers get them in the Maps folder of the game.
export Lobby__GameServer__GameDirectory="$GAME_DIR"
export Lobby__GameServer__MatchesDirectory="$DATA/matches"
# The reports that players send from the client, a zip and a .json each, 1 GB at most.
export Lobby__Reports__Directory="$DATA/reports"
# The replays of the games, which the nodes send when a game ends, a .rep each.
export Lobby__Replays__Directory="$DATA/replays"
# REPLAY_HIDDEN_LOGINS: a regular expression of logins, as of test accounts; a replay whose people all match it is neither kept nor listed.
[ -n "${REPLAY_HIDDEN_LOGINS:-}" ] && export Lobby__Replays__HiddenLogins="$REPLAY_HIDDEN_LOGINS"
export Lobby__CustomMapsDirectory="$HERE/custom-maps"
# The site of commanders-online.net, with the archive for the players in site/download.
export Lobby__SiteDirectory="$HERE/site"
export Lobby__Database__ConnectionString="Data Source=$DATA/lobby.db"
export Lobby__Regions__0__Id="home"
export Lobby__Regions__0__Name="${REGION_NAME:-Home}"
export Lobby__Regions__0__PublicHost="$ADDRESS"
export Lobby__Regions__0__PingHost="$ADDRESS"
# LOBBY_LISTEN: the address the lobby port listens on, every one by default. A lobby that only the tunnel of Cloudflare on
# this machine reaches takes 127.0.0.1: then nothing else comes to it past the tunnel, whatever the firewall lets in.
export Urls="http://${LOBBY_LISTEN:-0.0.0.0}:$PORT"
# The direct way of the tunnels of the games past the proxy or the tunnel in front of the lobby, as
# Cloudflare: DIRECT_PORT at DIRECT_HOST, the address of this machine that players and nodes reach, at
# DIRECT_PUBLIC_PORT when the machine redirects another port to it, as 443 to 8443 for a user service.
# Its certificate is made once.
if [ -n "${DIRECT_PORT:-}" ] && [ -n "${DIRECT_HOST:-}" ]; then
	export Lobby__Direct__Port="$DIRECT_PORT"
	export Lobby__Direct__PublicPort="${DIRECT_PUBLIC_PORT:-$DIRECT_PORT}"
	export Lobby__Direct__PublicHost="$DIRECT_HOST"
	export Lobby__Direct__CertificateFile="$DATA/direct.pfx"
fi
if [ "$LOCAL_GAMES" = 0 ]; then
	echo "Lobby on http://$ADDRESS:$PORT, data in $DATA; its games run on game nodes only, with the key in $DATA/node-key"
else
	echo "Lobby on http://$ADDRESS:$PORT, game servers in $GAME_DIR, data in $DATA; the key of game nodes is in $DATA/node-key"
fi
exec "$HERE/lobby-server/Lobby.Server" --contentRoot "$HERE/lobby-server"
