#!/usr/bin/env bash
# The console client of the lobby. Each copy needs its own folder for its session:
#   GAME_DIR=/path/to/Zero\ Hour ./run-lobby-cli.sh first
#   GAME_DIR=/path/to/Zero\ Hour ./run-lobby-cli.sh second
set -euo pipefail
cd "$(dirname "$0")"
HERE="$(pwd -P)"
NAME="${1:-default}"
if [ -z "${GAME_DIR:-}" ] || [ ! -x "$GAME_DIR/run-game-client.sh" ]; then
	echo "Set GAME_DIR to the Zero Hour folder that holds CommandersOnlineGame.exe and run-game-client.sh." >&2
	exit 1
fi
exec "$HERE/lobby-cli/Lobby.Cli" --server "${LOBBY_URL:-http://127.0.0.1:5080}" \
	--game "$GAME_DIR/run-game-client.sh" --dir "$HERE/cli-$NAME"
