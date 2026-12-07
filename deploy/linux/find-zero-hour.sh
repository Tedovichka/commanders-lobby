# The Zero Hour folder in the Steam libraries of this user, for run-lobby.sh and run-node.sh:
#   . find-zero-hour.sh; GAME_DIR="${GAME_DIR:-$(find_game_dir || true)}"

steam_libraries() {
	local root
	for root in "$HOME/.local/share/Steam" "$HOME/.steam/steam" "$HOME/.steam/root" \
		"$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"; do
		[ -d "$root/steamapps" ] || continue
		echo "$root"
		[ -f "$root/steamapps/libraryfolders.vdf" ] &&
			sed -n 's/^[[:space:]]*"path"[[:space:]]*"\(.*\)"[[:space:]]*$/\1/p' "$root/steamapps/libraryfolders.vdf"
	done
}

# The Zero Hour folder: the one with INIZH.big, which only Zero Hour has.
find_game_dir() {
	local library dir
	while IFS= read -r library; do
		for dir in "$library"/steamapps/common/*; do
			if [ -f "$dir/INIZH.big" ]; then
				(cd "$dir" && pwd -P)
				return
			fi
		done
	done < <(steam_libraries)
}

# The build of the game server of this kit, its commit from VERSION.txt: the lobby takes only nodes with the
# game server of its own kit, the one for the game of the clients, whatever else changed in their kits.
kit_build() {
	sed -n 's/^Game server: commit \([0-9a-f][0-9a-f]*\).*/\1/p' "$1/VERSION.txt" 2>/dev/null | head -n 1 || true
}
