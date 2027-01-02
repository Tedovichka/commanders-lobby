Commanders Online server for Linux: the lobby service and the game servers of its games
====================================================================================

What is inside
  lobby-server/        the lobby service for Linux x64, no .NET to install
  game/                the game server, commanders-server, a Linux program, and its script
  custom-maps/         maps that the lobby gives to clients and to its game servers
  run-lobby.sh         runs the lobby in this terminal
  run-node.sh          runs this kit as a game node of a lobby elsewhere, see Game nodes
  install-service.sh   runs the lobby, or with --node the game node, as a service that starts by itself
  install-node-colors.sh  runs a game node as two services that take turns at each kit, see Game nodes
  find-zero-hour.sh    finds the Zero Hour folder in the Steam libraries, for both
  VERSION.txt          the build

What it needs
  Linux x86_64 with the C library glibc 2.38 or later: Debian 13, Ubuntu 24.04, Fedora 39 and
  later. No Wine and no Proton: the game servers are Linux programs, without a window.
  The files of Zero Hour: from Steam on this machine, which the lobby finds by itself, or a copy
  of the folder of Zero Hour 1.04 named by GAME_DIR. The game servers only read them: nothing goes
  into the Zero Hour folder.

Start
  Unpack this archive into a folder of its own, for example ~/commanders-server:
    mkdir -p ~/commanders-server && tar xf commanders-online-server-*.tar.xz -C ~/commanders-server
    cd ~/commanders-server
  Try it in the terminal first; Ctrl+C stops it:
    ./run-lobby.sh
  Then keep it running as a service, which starts with your session and again after a crash:
    ./install-service.sh
  With --boot it also starts when the machine boots, before anyone logs in:
    ./install-service.sh --boot
  Its output:   journalctl --user -u commanders-lobby -f
  Stop it:      systemctl --user stop commanders-lobby
  Remove it:    ./install-service.sh --remove

Update
  Unpack the new kit over the old one with -U, which removes each file before it writes it: the
  programs that run keep their old files, which writing over would crash. data/ with the accounts
  and the games stays. Then restart the lobby; the games that run go on, and the lobby follows them
  again:
    tar -xUf commanders-online-server-*.tar.xz -C ~/commanders-server
    systemctl --user restart commanders-lobby
  tar says "Cannot unlink: Directory not empty" for the folders that are there already and ends
  with an error: that is all, the files in them are new.
  Kits before this one ran the game servers under Wine or Proton; this one needs neither, and the
  WINE setting of an installed service has no use any more.

Game nodes
  The games need not run where the lobby runs: any number of machines with this kit, a PC at home
  too, can run them as game nodes. A node connects to the lobby by itself, at the address of the
  players, and keeps the connection; the lobby picks a node with room for each new game. The games
  of the players and the broadcasts for the spectators go through the lobby to the node, so a node
  needs no open port, no address of its own and no tunnel. The node takes the custom maps from the
  lobby. A node must have the game server of the lobby's kit, the one for the game of the clients:
  a node of another game server keeps the games it has until they end and gets no new one, and
  says so in its output. A kit that changes only the site or the client keeps the game server, and
  the nodes need no update for it.
  1. On the lobby: the key of its nodes is in data/node-key, made at the first start.
  2. On the node, a Linux x86_64 machine with Zero Hour (Steam or GAME_DIR), this kit unpacked into
     a folder of its own:
       NODE_KEY=<the key> ./run-node.sh
     It keeps the key in data/node-key. As a service, which also starts with the machine:
       NODE_KEY=<the key> ./install-service.sh --node --boot
     Its output:  journalctl --user -u commanders-node -f
     Remove it:   ./install-service.sh --node --remove
  LOBBY_URL names the lobby, https://play.commanders-online.net by default; NODE_NAME the node in
  the lobby, the name of the machine by default; MAX_GAMES the games at once, one for each
  processor but one by default, as a game server takes one processor; NODE_REGION a region of the
  lobby whose games it takes first; COUNTRY its country on the site, an ISO code like DE, by
  default the one Cloudflare finds for its address. The game servers of a node use UDP 8200-8299 and TCP 5091 on
  the loopback address, which only the node talks to.
  The lobby runs a game itself when no node has room. With LOCAL_GAMES=0 it runs none: it is then
  only the site and the way to its nodes, and needs no Zero Hour folder. When no node has room,
  the players see at the top of the client that the servers are overloaded, and a new game does
  not start.
  Update the nodes with the lobby: tar -xUf as below, then systemctl --user restart commanders-node.
  The games of a node run on through its restart too.
  A node can also take a new kit while its games run, as two services of the system, two colors:
    sudo ./install-node-colors.sh <folder of the node>
  The folder holds data/ (data/node-key), node.env (the settings above, one NAME=value on each
  line), releases/<kit>/ with a kit unpacked in each, and the links blue and green to the release
  of each color. A new kit goes into releases/; the color that is not running is pointed at it and
  started (rm -f data/node-games-green/drain; systemctl enable --now commanders-node@green), then
  the lobby is restarted with the same kit, and the old color is told to drain:
    touch data/node-games-blue/drain; systemctl disable commanders-node@blue
  The lobby gives the new games to the new color; the old one finishes its games, gets no new one,
  and stops by itself 5 minutes after its last (DRAIN_EXIT_MINUTES). Any node drains so with a file
  drain in the folder of its games: the way to update or stop it once its games are over. A node of
  another game server than the lobby's drains by itself. Each color is <NODE_NAME>-<color> in the
  lobby, has half of the node's UDP ports (blue the lower), TCP 5091 or 5092 for its broadcasts and
  its games in data/node-games-<color>. Output: journalctl -u commanders-node@green -f
  The game servers of a node take its own settings, one Lobby__GameServer__Settings__<key>=<value>
  in its environment (node.env for the colors) for each: Lobby__GameServer__Settings__pathSearch=classic,
  pathFollow=exact and groupSpots=point are the paths and moves of the original game. They reach the
  games that start after the node started with them.
  A node and a lobby start their games in forks of one host of game servers, which loads the game
  and the models of all things once, in a second or two, and holds about 500 MB for all its games:
  a game starts at once and keeps less than 60 MB of its own. GAME_HOST=0 starts each game as a
  program of its own instead. The host writes into host.log in the folder of the games.
  Each other game or mod has a host of its own, host-<game>.log: it starts with a game of it and ends
  after 10 minutes without one (Lobby__GameServer__HostIdleMinutes; 0: it stays). When the memory of
  the machine or of the service runs out, the kernel ends the hosts before the games.

Replays
  Every game on a node writes its replay, server.cfg.rep in the folder of its game. When the node
  lets the game go it sends the replay to the lobby, which keeps it in data/replays and lists it on
  the REPLAYS tab of the site. The replays that games left on a node before its kit did so go to the
  lobby with one run of the kit on the node, its key and the folders of its games:
    lobby-server/Lobby.Server --upload-replays --lobby https://play.commanders-online.net \
      --key-file data/node-key data/node-games*
  It leaves out the folders without a replay or with an empty one and the games that still run, and
  says what it did with each. The lobby keeps the better of two replays of a game, the complete one
  or else the larger, so a second run changes nothing.
  WATCH on the REPLAYS tab has a game server play a replay for its spectator, as a game without
  players: a node of the build that played it fetches the replay and its notes (server.cfg.rep.notes,
  which game servers write beside their replays from this kit on) and plays it once the spectator
  watches. A node that runs from releases/<kit> plays the replays of the builds of the releases beside it
  on their own game servers; node-release.sh gc keeps the releases of the builds that the lobby's
  replays need (GET /node/replay-builds): by default those of every kept replay, or of the replays of the
  last Lobby__Replays__WatchDays days only. The replays outside that window, those without notes and
  those whose build no node has download only. Node__PlaysReplays=false keeps a node out of it; Lobby__Replays__MaxPlaybacks (4) bounds
  the playbacks at once.
  REPLAY_HIDDEN_LOGINS, a regular expression of logins (the whole login, case ignored), leaves out the
  replays of test games: a replay whose people all match it is neither kept, from a node or from
  --upload-replays, nor listed. install-service.sh puts it into the service.

The name of the server: Cloudflare
  The client connects to https://play.commanders-online.net, and the games of the players go
  through the lobby too, over the same address: nothing but the lobby needs to be reached from the
  internet, and the router needs no open ports. A tunnel of Cloudflare brings that name to the
  lobby, with https and without the address of this machine in the open:
  1. cloudflared on this machine: brew install cloudflared (where Homebrew is installed), or the cloudflared
     of Cloudflare for Linux put into this folder.
  2. In the Cloudflare dashboard: Zero Trust, Networks, Tunnels, Create a tunnel, cloudflared.
     Copy its token, the long text after --token in the command it shows.
  3. Public hostname of the tunnel: play.commanders-online.net, service HTTP, localhost:5080.
  4. Here: CLOUDFLARE_TUNNEL_TOKEN=<token> ./install-service.sh
     The lobby and cloudflared then run as services: commanders-lobby and commanders-tunnel.
  Or without the dashboard, as on the server of commanders-online.net: cloudflared tunnel login
  prints a link, which opens the dashboard to pick the domain; then
    cloudflared tunnel create commanders
    cloudflared tunnel route dns commanders play.commanders-online.net
  and ~/.cloudflared/config.yml with the id of the tunnel, its credentials file and the ingress
  play.commanders-online.net to http://localhost:5080, which cloudflared tunnel run serves.
  The client always connects to https://play.commanders-online.net; for tests it takes another
  server from COMMANDERS_SERVER, for example COMMANDERS_SERVER=http://<address of this machine>:5080.

Ports
  TCP 5080 for the lobby, on this machine and the home network. The game servers listen on UDP
  8100-8199 and the lobby on UDP 8087 for pings, which the tunnel does not need: with
  GAME_TUNNEL=0 the clients send their games there, and these ports then have to reach them.

Settings
  GAME_DIR      the Zero Hour folder, when it is not found in the Steam libraries
  LOCAL_GAMES   0: the lobby runs no game servers, only its game nodes do
  MAX_GAMES     the games the lobby runs itself at once, one for each processor by default
  GAME_HOST     0: each game in a program of its own, not in a fork of the host of game servers
  COUNTRY       the country of this machine on the site, an ISO code like NL
  CLOUDFLARE_TUNNEL_TOKEN  the token of the tunnel of Cloudflare, for install-service.sh
  GAME_TUNNEL   0 sends the games of the players to the UDP ports of the game servers
  PUBLIC_HOST   with GAME_TUNNEL=0: the address or the name that clients send their games to, by
                default this machine's address in its network
  LOBBY_PORT    the port of the lobby, 5080 by default
  LOBBY_LISTEN  the address the lobby port listens on, every one by default; 127.0.0.1 for a lobby that
                only the tunnel of Cloudflare on this machine reaches
  REGION_NAME   the name of the server region in the client, Home by default
  LOBBY_DATA    where the database and the folders of the games stay, data/ by default
  Give them to run-lobby.sh or to install-service.sh, which keeps them for the service. The settings
  of a node are in Game nodes.

Status on the site
  The site shows the players online, the games that are on, the games the servers can run at
  once and the servers by country, from /api/status: never the names or the addresses of the
  machines.

Logs
  The lobby: in the terminal, or journalctl --user -u commanders-lobby.
  Each game: data/matches/<game>/server.cfg.log, with the load of the server every 10 seconds; on
  a node data/node-games/<game>/server.cfg.log.
  A node: in the terminal, or journalctl --user -u commanders-node.

Reports of the players
  Settings, Send report in the client sends the logs of the client and the game, the last crash
  and a listing of the Zero Hour folder to the lobby, which keeps them in data/reports: a zip and
  a .json each, <time in UTC>-<login or anon>-<8 hex>, the name that the player sees. The .json
  tells who sent it, from which address, the version of the client and what the player wrote.
  The folder keeps 1 GB at most, the oldest go first. A player sends one a minute and 20 a day,
  an address without a sign-in 3 an hour. To fetch them:
    scp '<server>:commanders-server/data/reports/*' .
