# Lobby service

The lobby of the authoritative game server for Zero Hour: accounts, rooms, chat, game start,
spectators and rejoining. Games run on game servers from the `feature/authoritative-server`
branch of GeneralsGameCode; this service starts them and follows them.

## Projects

| Project | What it is |
|---|---|
| `src/Lobby.Contracts` | The messages between the service and its clients. The interface inside the game will use it too. |
| `src/Lobby.Server` | ASP.NET Core: HTTP for accounts, a SignalR hub for everything live, game servers as child processes. |
| `src/Lobby.Cli` | A console client to try the whole flow before the interface inside the game exists. |
| `tests/Lobby.Tests` | The service in memory with a fake game server launcher. |

## How a game goes

1. Players log in over HTTP and get a session token. Passwords are stored as Argon2id hashes, logins are
   rate limited per address, and an account locks for a few minutes after five wrong passwords.
2. Over the hub they make or join a room, pick army, color, team and start, and say they are ready.
   The client picks the region with the lowest ping: the service answers UDP pings with `PING`.
3. The host starts. The service resolves every random choice, writes the game server's config with a
   join token per player and a few spectator tokens, starts the game server through
   `GameServer.Command`, and sends every player a ticket: address, port, token, slot, game options.
4. The game server writes `server.status.json` once per second. The service follows the game from it:
   running, paused for a lost player, over. At the end it records the result and moves the Elo ratings.
5. A player whose game closed asks for `Rejoin` and gets the same ticket. Anyone else may `Spectate`:
   the ticket puts them into a free slot as an observer, and the server shows them the game with a delay.

## Running

```bash
dotnet run --project src/Lobby.Server
dotnet run --project src/Lobby.Cli -- --server http://127.0.0.1:5080 --game ./run-game-client.sh
dotnet test
```

The settings are in `src/Lobby.Server/appsettings.json` under `Lobby`. SQLite is the default
database; set `Lobby:Database:Provider` to `Postgres` and a connection string for production.
The schema is created on the first start; migrations come once the schema starts to change.

Linux test kit: `make-lobby-kit.sh` of the tools repository builds `test-kits/lobby-kit-v<N>-<commit>.zip`,
see `deploy/linux/README-lobby.txt`.

## What the game servers need

Game servers are the Windows build of the game, so on Linux they run under Wine or Proton:
`deploy/game/run-game-server.sh`. They need no GPU and no display: in headless mode the game
creates neither a window nor a Direct3D device. They do need the game's data files from a copy
of the game that the operator owns.

## Custom maps

Maps that are not part of the game, such as the 32 player maps, are built from the maps of the
game, so the repository has only the scripts:

```bash
python3 tools/maps/build_custom_maps.py <Zero Hour folder> <custom maps folder>
```

`tools/maps/tile_map.py` tiles an 8 player map 2×2 into one for 32 players, with start positions
`Player_1_Start` to `Player_32_Start`.

The Casino maps for 16, 24 and 32 players are made from the 6 player Casino - Resurrection Six v14 by Haubibban
& cetx (their pack Casino-ResurrectionPackv6.zip), islands, casinos, prizes, scripts and all, in two layouts:
Casino Resurrection, a ring of islands around a large middle, and Casino Clover, four flowers of islands each around
its own middle casino, joined by causeways to the source's middle with a fifth:

```bash
python3 tools/maps/casino_ring.py "<folder of Casino - Resurrection Six v14>" <custom maps folder> --ai "<Zero Hour folder>/Data/Scripts/SkirmishScripts.scb" 16 24 32
python3 tools/maps/casino_ring.py "<folder of Casino - Resurrection Six v14>" <custom maps folder> --layout clover --ai "<Zero Hour folder>/Data/Scripts/SkirmishScripts.scb" 16 24 32
```

The source map has no skirmish sides, so computer players on it do nothing. With `--ai` the maps carry the game's
skirmish AI, its scripts and teams from the given file, with what that AI needs of a map (perimeters, a combat zone,
approach paths) and teams that go into the casinos and take the oil derricks (`tools/maps/casino_ai.py`). Every
computer player takes up to 18 of the engine's script counters and flags, 4096 of each for a whole game (256 before
engine a97a91ee2, which held all the scripts of only three or four computer players); the map's own come first, so
the casinos keep working whatever the count.

It checks first that its script templates make the source's own scripts back, and every map it writes with
`tools/maps/mapcheck.py` (every name a script uses exists, the counters and players fit the engine).
`tools/maps/mapmodel.py` reads and writes a whole map file, scripts included, byte for byte.

Our own maps for 16, 24 and 32 players are made from nothing by `tools/maps/own_maps.py`, with nothing of another
map in them: Warfronts (two armies on two plateaus, 2, 3 or 4 separate fronts between them), Four Fortresses (four
snowy fortresses in the corners with gates into the valleys between them, a mountain in the middle) and Canyons (a
base on every mesa of a desert, canyons with tech buildings at their junctions):

```bash
python3 tools/maps/own_maps.py <custom maps folder> [--png <folder for pictures>] [warfronts fortresses canyons] [16 24 32]
```

`tools/maps/ground.py` makes the ground (heights, cliffs, water, textures) and `tools/maps/scaffold.py` the rest
of the file, with the players of the game's multiplayer maps, so that computer players play them with the game's
skirmish scripts. Every map is checked before it is written: mapcheck; every start, object and AI path reachable
by ground; the parts of the layout joined only by its ramps, passes and fords. The same command writes the same
files.

A custom map in `maps.json` has `"custom": true` and the name of its
folder. The service serves the folder's files from `Lobby:CustomMapsDirectory` with their sizes and
SHA-256 hashes; clients download what they miss into the `Maps` folder of their game, and before a game
the service copies the map into the `Maps` folder of `Lobby:GameServer:GameDirectory` for the game servers.

A map pack goes into the custom maps with `tools/maps/import_pack.py` (each `.map` its own folder, only the files the
game reads, maps the game or the lobby has already left out), and `tools/maps/aod_bots.py` then writes the `"bot"` of
the maps played against one scripted computer player (AOD and the like), which the lobby puts into its slot and locks.
`tools/maps/map_facts.py` writes what the choice of a map shows and the lobby cannot read itself: the size of each
map's field, and the section of the co-op maps (Catalog sees the others: the game's, defense, ours, community):

```bash
python3 tools/maps/import_pack.py <Maps folder of the pack> <custom maps folder> src/Lobby.Server/maps.json <Zero Hour folder>
python3 tools/maps/aod_bots.py <custom maps folder> src/Lobby.Server/maps.json
python3 tools/maps/map_facts.py <custom maps folder> <Zero Hour folder> src/Lobby.Server/maps.json
```
