namespace Lobby.Server;

/// <summary>The "Lobby" section of appsettings.json.</summary>
public sealed class LobbyOptions
{
    public const string Section = "Lobby";

    public DatabaseOptions Database { get; set; } = new();

    /// <summary>Where game servers run. Clients ping each region and pick the lowest.</summary>
    public List<RegionOptions> Regions { get; set; } = new();

    public GameServerOptions GameServer { get; set; } = new();

    /// <summary>The direct way of the game traffic, past the proxy in front of the lobby (DirectEndpoint).</summary>
    public DirectOptions Direct { get; set; } = new();

    /// <summary>A JSON list of maps, see maps.json.</summary>
    public string MapsFile { get; set; } = "maps.json";

    /// <summary>A JSON list of the games that rooms play, see games.json and GameEntry.</summary>
    public string GamesFile { get; set; } = "games.json";

    /// <summary>The games of games.json for test stands only (TestOnly) are offered too: a stand, never the lobby of the players.</summary>
    public bool TestGames { get; set; }

    /// <summary>The site isolated from other origins (COOP and COEP on every response): the browser gives such a page a
    /// SharedArrayBuffer, which the engine with threads (commanders-mt.js) needs. False: a page without it, whose engine
    /// runs without threads as before.</summary>
    public bool CrossOriginIsolation { get; set; } = true;

    /// <summary>The site of Commanders Online, served at the root of every name of this service: index.html, its
    /// files, and download/ with the archive for the players. Empty or missing: no site.</summary>
    public string SiteDirectory { get; set; } = "";

    /// <summary>
    /// Clients that are no page of the site may sign in and use the hub: the desktop client of before the browser,
    /// Lobby.Cli and the native client of measurements. Off, they are told to play in the browser, as on the
    /// servers of the players: the desktop client has an engine of an old protocol that the game servers drop.
    /// Only where the service has a site (SiteBuild).
    /// </summary>
    public bool AllowDesktopClients { get; set; }

    /// <summary>The files of custom maps, a folder per map, which clients download. See "custom" in maps.json.</summary>
    public string CustomMapsDirectory { get; set; } = "custom-maps";

    public int SessionDays { get; set; } = 30;

    /// <summary>Requests to the login and registration endpoints per client address and minute.</summary>
    public int AuthRequestsPerMinute { get; set; } = 20;

    /// <summary>Wrong passwords for a login from one client address before that login is locked there for LockoutMinutes.</summary>
    public int MaxFailedLogins { get; set; } = 5;

    /// <summary>Wrong passwords from one client address, for any logins, before every login is locked there for LockoutMinutes.</summary>
    public int MaxFailedLoginsPerAddress { get; set; } = 20;

    public int LockoutMinutes { get; set; } = 5;

    public int SpectatorDelaySeconds { get; set; } = 30;

    /// <summary>Where game servers reach this service with the broadcasts for spectators, http://IPv4:port.
    /// Empty: the loopback address and the port this service listens on, for game servers beside it.</summary>
    public string RelayUrl { get; set; } = "";

    public int RejoinWindowSeconds { get; set; } = 180;

    // The times of the waits of a game, which tests set short; unset, the game server's own. The server takes them within
    // its bounds (clampWaitTimes of AuthoritativeServer.cpp): a silent player is lost after 2 s at least, his session ends
    // at least a second later and at most after 15 s; a vote to wait and a pause last 5 s at least, the time to agree 3 s.

    /// <summary>What a vote to wait adds for a player the game waits for; the server's 60 s when unset.</summary>
    public int? VoteWaitSeconds { get; set; }

    /// <summary>The pause that the players agreed to; the server's 60 s when unset.</summary>
    public int? PauseSeconds { get; set; }

    /// <summary>The longest pause of a match of one player against bots, which lasts until he goes on; then the server ends
    /// the match as one that every player left. The server's day (86400 s) when unset, 5 s to 7 days.</summary>
    public int? SoloPauseSeconds { get; set; }

    /// <summary>The time to agree to a pause that a player asked for; the server's 30 s when unset.</summary>
    public int? PauseRequestSeconds { get; set; }

    /// <summary>The silence after which the others hear of a player and the game waits for him; the server's 10 s when unset.</summary>
    public int? LostAfterSeconds { get; set; }

    /// <summary>The silence after which a player's session ends and he connects again; the server's 15 s when unset.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>What a vote to wait adds, as the game server takes it, for the button of the players.</summary>
    public int VoteWaitSecondsInGame => Math.Clamp(VoteWaitSeconds ?? 60, 5, 600);

    public int WaitForPlayersSeconds { get; set; } = 120;

    /// <summary>Lets a host start a game alone, for testing.</summary>
    public bool AllowSoloGames { get; set; }

    public int StartingRating { get; set; } = 1200;

    /// <summary>The UDP port this service answers pings on, for the regions it hosts itself. 0 turns it off.</summary>
    public int PingListenPort { get; set; } = 8087;

    /// <summary>The keys of the game nodes, the machines that run game servers for this lobby: a node with one of
    /// them connects and takes games. Empty: no nodes.</summary>
    public List<string> NodeKeys { get; set; } = new();

    /// <summary>A file with one more node key, as run-lobby.sh names data/node-key: a key in the environment of the lobby
    /// could be read by its game servers, which run as the same user. Empty: none.</summary>
    public string NodeKeyFile { get; set; } = "";

    /// <summary>The build of the game server of the server kit, its commit from VERSION.txt. A node runs the game server
    /// of its own kit, which must be the one for the game of the clients: the lobby takes only nodes with its own game
    /// server, whatever else changed in their kits. Empty: any build.</summary>
    public string Build { get; set; } = "";

    /// <summary>The engine page of the browser for the matches this lobby starts, as the site's app embeds it, like
    /// /engine/0975491a/index.html: a match keeps it, so that a page loaded again in it, after a deploy too, joins with the engine
    /// of the match. Empty: /engine/{Build}/index.html when the site has it, else none, and the page uses its own.</summary>
    public string EnginePath { get; set; } = "";

    /// <summary>The country of this machine, an ISO 3166 code like NL, for the status on the site. Its nodes say their own.</summary>
    public string Country { get; set; } = "";

    public ReportOptions Reports { get; set; } = new();

    public ReplayOptions Replays { get; set; } = new();
}

/// <summary>The replays of the games, which the nodes send when a game ends (ReplayStore).</summary>
public sealed class ReplayOptions
{
    /// <summary>Where the .rep files stay, one a game, named by the id of its match.</summary>
    public string Directory { get; set; } = "replays";

    /// <summary>The bytes of one replay at most; a node that sends more is refused.</summary>
    public long MaxBytes { get; set; } = 64L << 20;

    /// <summary>The keys of all replays (ReplayKeys), with which WATCH goes to another moment at once, take so many bytes at
    /// most: those of the oldest replays go first. About 30 MB for half an hour of a game. 0: none are kept.</summary>
    public long KeysMaxBytes { get; set; } = 40L << 30;

    /// <summary>The replays that game servers play for spectators at once (WATCH); each takes a game server as a match does.
    /// 0: none.</summary>
    public int MaxPlaybacks { get; set; } = 4;

    /// <summary>How long the game server of a playback waits at its start for its spectator, in seconds.</summary>
    public int WaitSeconds { get; set; } = 300;

    /// <summary>A playback whose spectator went away ends after so many seconds without him.</summary>
    public int IdleSeconds { get; set; } = 60;

    /// <summary>WATCH for the replays of the games of the last so many days: the nodes keep the releases of their builds
    /// (GET /node/replay-builds), older replays are not listed (ListAll). 0, the default: every kept replay, and every build that one
    /// needs, as long as a node has its files.</summary>
    public int WatchDays { get; set; }

    /// <summary>A regular expression of logins, matched against the whole login with case ignored: a replay whose people all
    /// match it is not kept, neither from a node (POST /node/replay) nor from --upload-replays, and one kept before is not
    /// listed. Empty, the default: every replay is kept.</summary>
    public string HiddenLogins { get; set; } = "";

    /// <summary>The list of the replays (GET /api/replays) has also those that cannot be watched now, which download only:
    /// no notes, or no game server of their build. False, the default: only those that WATCH plays.</summary>
    public bool ListAll { get; set; }
}

/// <summary>The reports of problems that players send from the client, see ReportEndpoints.</summary>
public sealed class ReportOptions
{
    /// <summary>Where the reports stay, a zip and a .json each.</summary>
    public string Directory { get; set; } = "reports";

    /// <summary>The folder keeps this many bytes at most: the oldest reports go first.</summary>
    public long MaxBytes { get; set; } = 1L << 30;

    /// <summary>Reports of a signed-in player per minute, and per day.</summary>
    public int PerMinute { get; set; } = 1;

    public int PerDay { get; set; } = 20;

    /// <summary>Reports without a sign-in from one client address per hour.</summary>
    public int AnonymousPerHour { get; set; } = 3;
}

public sealed class DatabaseOptions
{
    /// <summary>"Sqlite" or "Postgres".</summary>
    public string Provider { get; set; } = "Sqlite";

    public string ConnectionString { get; set; } = "Data Source=lobby.db";
}

public sealed class RegionOptions
{
    public string Id { get; set; } = "local";

    public string Name { get; set; } = "Local";

    /// <summary>The address that game clients connect to.</summary>
    public string PublicHost { get; set; } = "127.0.0.1";

    public string PingHost { get; set; } = "127.0.0.1";

    public int PingPort { get; set; } = 8087;

    /// <summary>UDP ports for game servers in this region.</summary>
    public int FirstPort { get; set; } = 8100;

    public int LastPort { get; set; } = 8199;
}

public sealed class GameServerOptions
{
    /// <summary>The same options with the game servers of another command, as the run-game-server.sh of an older release.</summary>
    public GameServerOptions WithCommand(string command)
    {
        var copy = (GameServerOptions)MemberwiseClone();
        copy.Command = command;
        return copy;
    }

    /// <summary>This service runs game servers itself, on the UDP ports of its regions. False: only its game nodes do.</summary>
    public bool Local { get; set; } = true;

    /// <summary>The games that this service runs at once. 0: one for each processor; a game server takes one at most.</summary>
    public int MaxGames { get; set; }

    /// <summary>The program that starts one game server, for example a script that runs the game under Wine or Proton.</summary>
    public string Command { get; set; } = "./run-game-server.sh";

    /// <summary>Its arguments. {config} becomes the absolute path of the server's config file, {dir} its folder.</summary>
    public string Arguments { get; set; } = "{config}";

    public string WorkingDirectory { get; set; } = "";

    /// <summary>
    /// The games start in forks of one host of game servers, which loads the game once, and not each in a process of
    /// its own: a game starts without loading the game, and the games share the memory of the loaded game. This
    /// service runs the host with Command and HostArguments. The Linux game server is such a host.
    /// </summary>
    public bool Host { get; set; }

    /// <summary>The arguments of Command for the host. {socket} becomes the path of its Unix socket.</summary>
    public string HostArguments { get; set; } = "--host {socket}";

    /// <summary>
    /// A host of game servers of another game than the default one ends after so many minutes without a game of its own, and
    /// the next one starts it again: each holds half a gigabyte and more. 0: it runs as long as this service.
    /// </summary>
    public double HostIdleMinutes { get; set; } = 10;

    /// <summary>
    /// Players reach the game servers through this service, over a WebSocket at /play/{match}, not at the UDP
    /// ports of the region: the address of the lobby is all they need, also behind the proxy or the tunnel of
    /// Cloudflare, and the game servers need no open ports. False: the games send their UDP to PublicHost.
    /// </summary>
    public bool Tunnel { get; set; } = true;

    /// <summary>The Zero Hour folder of the game servers. A custom map goes into its Maps folder before a game on it.</summary>
    public string GameDirectory { get; set; } = "";

    /// <summary>Each game gets a folder here with its config, status and logs.</summary>
    public string MatchesDirectory { get; set; } = "matches";

    /// <summary>A game whose server wrote no status file this long after its start is given up.</summary>
    public int StartTimeoutSeconds { get; set; } = 240;

    /// <summary>A game server writes its status every second. One that stopped this long ago hangs and is stopped.</summary>
    public int StatusTimeoutSeconds { get; set; } = 30;

    /// <summary>A node that went away has this long to come back with its games; then they end as their servers failed. Its
    /// game servers outlive its process and play on while only its link to the lobby is broken, and they wait as long for a
    /// player who lost the connection; its players' tunnels reconnect once it is back. A node that said it restarts, as on a
    /// deploy (NodeHub.Restarting), gets the same.</summary>
    public int NodeGraceSeconds { get; set; } = 180;

    /// <summary>The end of a game shows on this long before its results, to the people who still watch it: the music of the
    /// end, the voice, then the window of victory or defeat after 6 seconds, as the original game shows it, and the engine
    /// leaves the game after 10. A room with RoomSettings.QuickEnd shows the results at once. One who left the game, as
    /// one who surrendered, gets them at once too.</summary>
    public int EndShowSeconds { get; set; } = 10;

    /// <summary>For tests: each client gets a random round trip time in this range on the game server. 0 turns it off.</summary>
    public int FakeLatencyMinMs { get; set; }

    public int FakeLatencyMaxMs { get; set; }

    public const int MinLogicFramesPerSecond = 10;
    public const int MaxLogicFramesPerSecond = 60;

    /// <summary>
    /// The logic frames a second of the game servers: each server.cfg says it, and the tickets of the players. Only the
    /// logic of the server steps at it; the clients draw at the rate of their screens, between the frames of the server.
    /// 0 leaves each server its own rate and writes no line: a game server stops at a key of its config that it does
    /// not know, as those from before the setting do.
    /// </summary>
    public int LogicFramesPerSecond { get; set; }

    /// <summary>LogicFramesPerSecond within the rates that the game servers take; null for the servers' own.</summary>
    public int? LogicRate => LogicFramesPerSecond > 0 ? Math.Clamp(LogicFramesPerSecond, MinLogicFramesPerSecond, MaxLogicFramesPerSecond) : null;

    /// <summary>
    /// For the matches of test stands: the games run so many times as fast as the real time (timeScale of server.cfg, 1 to
    /// 8), the same frames sooner. Only a lobby with TestGames, a stand, takes it (MatchManager); the lobby of the players
    /// warns and plays in real time. 1 writes no line, for the game servers before the key, which stop at a key unknown.
    /// </summary>
    public int TimeScale { get; set; } = 1;

    public const int MaxTimeScale = 8;

    /// <summary>
    /// More keys of the game servers' config, for a stand: each goes into server.cfg after the lobby's own lines, as
    /// Lobby__GameServer__Settings__movement=modern. A key that the lobby or a node writes itself, a slot, or a line that is not
    /// one key of letters and digits with its value is left out. A game server stops at a key it does not know, so give only
    /// keys of its build. A node keeps only the lobby's own keys of the lobby's lines, and adds its own Settings: the
    /// settings reach the games of the service that has them, a node's as Lobby__GameServer__Settings__pathSearch=classic.
    /// </summary>
    public Dictionary<string, string> Settings { get; set; } = new();
}

public sealed class DirectOptions
{
    /// <summary>The TLS port of the tunnels of the players and the nodes at the lobby's own address; 0 for none.</summary>
    public int Port { get; set; }

    /// <summary>The port that the players and the nodes reach it at, as 443 that the machine redirects to Port; 0 for Port.</summary>
    public int PublicPort { get; set; }

    /// <summary>The address of this machine for the players and the nodes, which the proxy in front of the lobby does not show.</summary>
    public string PublicHost { get; set; } = "";

    /// <summary>Where the lobby keeps the certificate it made for the port.</summary>
    public string CertificateFile { get; set; } = "direct.pfx";
}
