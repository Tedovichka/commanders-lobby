#!/usr/bin/env bash
# Runs the lobby as a service of this user, which systemd starts with the session and again after
# a crash:
#   ./install-service.sh           installs and starts it
#   ./install-service.sh --boot    also starts it when the machine boots, before anyone logs in
#   ./install-service.sh --remove  stops and removes it
# GAME_DIR, PUBLIC_HOST, LOBBY_PORT, LOBBY_LISTEN, REGION_NAME, LOCAL_GAMES, MAX_GAMES and COUNTRY given here go
# into the service, as run-lobby.sh takes them. Its output: journalctl --user -u commanders-lobby -f
# With CLOUDFLARE_TUNNEL_TOKEN, the token of a tunnel of Cloudflare, it also runs cloudflared as a
# service, which brings the requests to the name of the server from Cloudflare to the lobby:
#   CLOUDFLARE_TUNNEL_TOKEN=<token> ./install-service.sh
# Its output: journalctl --user -u commanders-tunnel -f
# With --node first it runs this kit as a game node instead (run-node.sh), the service
# commanders-node, with GAME_DIR, LOBBY_URL, NODE_NAME, MAX_GAMES, NODE_REGION and COUNTRY:
#   NODE_KEY=<key of the lobby> ./install-service.sh --node --boot
# Its output: journalctl --user -u commanders-node -f
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd -P)"
DATA="${LOBBY_DATA:-$HERE/data}"
ROLE="lobby"
if [ "${1:-}" = "--node" ]; then
	ROLE="node"
	shift
fi
if [ "$ROLE" = "node" ]; then
	UNIT="commanders-node.service"
	SCRIPT="run-node.sh"
	DESCRIPTION="Commanders Online game node"
	SETTINGS="GAME_DIR LOBBY_URL NODE_NAME MAX_GAMES NODE_REGION COUNTRY LOBBY_DATA GAME_HOST"
else
	UNIT="commanders-lobby.service"
	SCRIPT="run-lobby.sh"
	DESCRIPTION="Commanders Online lobby and game servers"
	SETTINGS="GAME_DIR PUBLIC_HOST LOBBY_PORT LOBBY_LISTEN REGION_NAME LOBBY_DATA LOCAL_GAMES MAX_GAMES COUNTRY GAME_HOST REPLAY_HIDDEN_LOGINS"
fi
TUNNEL_UNIT="commanders-tunnel.service"
UNIT_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
TOKEN_FILE="$HERE/data/cloudflare-tunnel.env"

if [ "${1:-}" = "--remove" ]; then
	if [ "$ROLE" = "node" ]; then
		systemctl --user disable --now "$UNIT" 2>/dev/null || true
		rm -f "$UNIT_DIR/$UNIT"
		systemctl --user daemon-reload
		echo "The game node is stopped and removed."
		exit 0
	fi
	systemctl --user disable --now "$UNIT" "$TUNNEL_UNIT" 2>/dev/null || true
	rm -f "$UNIT_DIR/$UNIT" "$UNIT_DIR/$TUNNEL_UNIT"
	systemctl --user daemon-reload
	echo "The lobby service and its tunnel are stopped and removed."
	exit 0
fi

# The key of a node stays in data/, which only this user reads, not in the service.
if [ "$ROLE" = "node" ] && [ -n "${NODE_KEY:-}" ]; then
	mkdir -p "$DATA"
	(umask 077 && printf '%s\n' "$NODE_KEY" > "$DATA/node-key")
fi
if [ "$ROLE" = "node" ] && [ ! -s "$DATA/node-key" ]; then
	echo "The node needs the key of the lobby, from data/node-key in the folder of the lobby: NODE_KEY=<key> ./install-service.sh --node" >&2
	exit 1
fi

# systemd reads % as the start of a specifier and wants quotes around paths with spaces.
unit_value() { printf '"%s"' "$(printf '%s' "$1" | sed 's/%/%%/g')"; }

mkdir -p "$UNIT_DIR"
{
	echo "[Unit]"
	echo "Description=$DESCRIPTION"
	echo
	echo "[Service]"
	echo "ExecStart=$(unit_value "$HERE/$SCRIPT")"
	for name in $SETTINGS; do
		[ -n "${!name:-}" ] && echo "Environment=$(unit_value "$name=${!name}")"
	done
	# Games run on through a restart or an update of the lobby or the node, which follow them again by their status files.
	echo "KillMode=process"
	# When the memory runs out the kernel ends one process, a playback first: the service and the other games go on.
	echo "OOMPolicy=continue"
	echo "Restart=on-failure"
	echo "RestartSec=5"
	echo
	echo "[Install]"
	echo "WantedBy=default.target"
} > "$UNIT_DIR/$UNIT"
chmod +x "$HERE/$SCRIPT"

# The tunnel of Cloudflare: its token stays in data/, which only this user reads.
if [ "$ROLE" = "lobby" ] && [ -n "${CLOUDFLARE_TUNNEL_TOKEN:-}" ]; then
	CLOUDFLARED="$(command -v cloudflared || true)"
	[ -z "$CLOUDFLARED" ] && [ -x "$HERE/cloudflared" ] && CLOUDFLARED="$HERE/cloudflared"
	if [ -z "$CLOUDFLARED" ]; then
		echo "cloudflared was not found: brew install cloudflared, or put the cloudflared of Cloudflare here." >&2
		exit 1
	fi
	mkdir -p "$HERE/data"
	(umask 077 && printf 'TUNNEL_TOKEN=%s\n' "$CLOUDFLARE_TUNNEL_TOKEN" > "$TOKEN_FILE")
	{
		echo "[Unit]"
		echo "Description=Cloudflare Tunnel of Commanders Online"
		echo "After=network-online.target"
		echo
		echo "[Service]"
		# A path as it is, without the quotes of the other lines.
		echo "EnvironmentFile=$(printf '%s' "$TOKEN_FILE" | sed 's/%/%%/g')"
		echo "ExecStart=$(unit_value "$CLOUDFLARED") tunnel --no-autoupdate run"
		echo "Restart=on-failure"
		echo "RestartSec=5"
		echo
		echo "[Install]"
		echo "WantedBy=default.target"
	} > "$UNIT_DIR/$TUNNEL_UNIT"
fi

systemctl --user daemon-reload
systemctl --user enable "$UNIT"
systemctl --user restart "$UNIT"
if [ "$ROLE" = "lobby" ] && [ -f "$UNIT_DIR/$TUNNEL_UNIT" ]; then
	systemctl --user enable "$TUNNEL_UNIT"
	systemctl --user restart "$TUNNEL_UNIT"
fi
if [ "${1:-}" = "--boot" ]; then
	loginctl enable-linger "$USER"
fi
sleep 3
systemctl --user --no-pager status "$UNIT" | head -n 12
echo
if [ "$ROLE" = "node" ]; then
	echo "The game node runs as $UNIT. Its output: journalctl --user -u commanders-node -f"
	exit 0
fi
echo "The lobby runs as $UNIT. Its output: journalctl --user -u commanders-lobby -f"
if [ -f "$UNIT_DIR/$TUNNEL_UNIT" ]; then
	echo "Its tunnel of Cloudflare runs as $TUNNEL_UNIT. Its output: journalctl --user -u commanders-tunnel -f"
fi
