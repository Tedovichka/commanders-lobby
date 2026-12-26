#!/usr/bin/env bash
# Sets up a game node that takes the deploys of its lobby while its games run, as root:
#   sudo ./install-node-colors.sh <folder of the node> [<user>]
# The folder holds:
#   data/              the key of the lobby (data/node-key) and the folders of the games of each color
#   node.env           the settings of the node, as run-node.sh takes them, one NAME=value on each line: GAME_DIR,
#                      NODE_NAME, MAX_GAMES, LOBBY_URL, NODE_REGION, COUNTRY, Node__FirstPort, Node__LastPort, ...
#   releases/<kit>/    a server kit each, unpacked
#   blue, green        links to the release that each color runs
# It installs commanders-node@.service of the system: commanders-node@blue and commanders-node@green run
# <folder>/<color>/run-node.sh as the user (the owner of the folder by default) with NODE_COLOR and LOBBY_DATA, so each
# runs from the release it started with and the links can change under it. A deploy (tools/buildhost/deploy.sh) unpacks
# the next kit into releases/, points the color that is not running at it and starts it; the lobby, restarted with that
# kit, gives the new games to it, and the other color finishes its games and stops by itself (run-node.sh). A color
# restarts after a failure, not after it stopped by itself. Output: journalctl -u commanders-node@blue -f
# NODE_UNIT names the services otherwise, for a second node on the same machine, as a small node beside its lobby:
#   sudo NODE_UNIT=commanders-local-node ./install-node-colors.sh /srv/commanders-local-node
set -euo pipefail
NAME="${NODE_UNIT:-commanders-node}"
case "$NAME" in *[!a-z0-9-]*|"") echo "NODE_UNIT: lowercase letters, digits and dashes" >&2; exit 1 ;; esac
ROOT="${1:?sudo ./install-node-colors.sh <folder of the node> [<user>]}"
ROOT="$(cd "$ROOT" && pwd -P)"
OWNER="${2:-$(stat -c %U "$ROOT")}"
GROUP="$(id -gn "$OWNER")"
UNIT="/etc/systemd/system/$NAME@.service"
[ "$(id -u)" = 0 ] || { echo "Run it as root: it installs a service of the system." >&2; exit 1; }
[ -s "$ROOT/data/node-key" ] || { echo "$ROOT/data/node-key is missing: the node needs the key of the lobby there." >&2; exit 1; }
mkdir -p "$ROOT/releases"
chown "$OWNER:$GROUP" "$ROOT/releases"
[ -f "$ROOT/node.env" ] || install -o "$OWNER" -g "$GROUP" -m 644 /dev/null "$ROOT/node.env"

# The service may not see the homes, unless the node or its game lives there.
GAME_DIR_SET="$(sed -n 's/^GAME_DIR=//p' "$ROOT/node.env" | tail -1 | tr -d '"')"
PROTECT_HOME=yes
case "$ROOT $GAME_DIR_SET" in */home/*|/home*|*/root/*|/root*) PROTECT_HOME=no ;; esac

# systemd reads % as the start of a specifier and wants quotes around paths with spaces.
unit_value() { printf '"%s"' "$(printf '%s' "$1" | sed 's/%/%%/g')"; }
{
	echo "[Unit]"
	echo "Description=Commanders Online game node (%i)"
	echo "After=network-online.target"
	echo "Wants=network-online.target"
	echo
	echo "[Service]"
	echo "User=$OWNER"
	echo "Group=$GROUP"
	# A path as it is: systemd takes no quotes here (v245: "WorkingDirectory= path is not absolute", and
	# the service did not start).
	echo "WorkingDirectory=$(printf '%s' "$ROOT" | sed 's/%/%%/g')"
	echo "EnvironmentFile=-$(printf '%s' "$ROOT/node.env" | sed 's/%/%%/g')"
	echo "Environment=NODE_COLOR=%i $(unit_value "LOBBY_DATA=$ROOT/data")"
	printf 'ExecStart="%s/%%i/run-node.sh"\n' "$(printf '%s' "$ROOT" | sed 's/%/%%/g')"
	# The games run on through a restart of their color, which follows them again by their status files.
	echo "KillMode=process"
	# When the memory runs out the kernel ends one process, a playback first: the service and the other games go on.
	echo "OOMPolicy=continue"
	echo "Restart=on-failure"
	echo "RestartSec=5"
	echo "TimeoutStopFailureMode=abort"
	echo "ProtectHome=$PROTECT_HOME"
	echo "PrivateTmp=yes"
	echo
	echo "[Install]"
	echo "WantedBy=multi-user.target"
} > "$UNIT"
systemctl daemon-reload
# A setting that systemd does not take leaves the unit unable to start: said here, not at the first start of a color. A
# color whose link is not made yet is no fault of the unit.
if systemd-analyze verify "$NAME@blue.service" 2>&1 | grep -i "$NAME@" | grep -v "is not executable" >&2; then
	echo "systemd does not take $UNIT, see above" >&2
	exit 1
fi
echo "Installed $UNIT for $ROOT, as $OWNER. Start a color: systemctl enable --now $NAME@blue"
