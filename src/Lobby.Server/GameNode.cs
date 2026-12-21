using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Lobby.Contracts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

/// <summary>The "Node" section of the config of a game node; its game servers come from the GameServer part of "Lobby".</summary>
public sealed class NodeOptions
{
    public const string Section = "Node";

    /// <summary>The lobby that this node runs games for, at the address of its players.</summary>
    public string LobbyUrl { get; set; } = "https://play.commanders-online.net";

    /// <summary>One of the node keys of the lobby (LobbyOptions.NodeKeys).</summary>
    public string Key { get; set; } = "";

    /// <summary>A file with the key, when Key is empty, as run-node.sh names data/node-key: a key in the environment of
    /// the node could be read by its game servers, which run as the same user.</summary>
    public string KeyFile { get; set; } = "";

    /// <summary>The name of the node in the lobby. Empty: the name of the machine.</summary>
    public string Name { get; set; } = "";

    /// <summary>A region of the lobby whose games this node takes first. Empty: any.</summary>
    public string Region { get; set; } = "";

    /// <summary>The country of this machine, an ISO 3166 code like DE, for the status on the site. Empty: the lobby
    /// takes the one that Cloudflare gives for the address of the node.</summary>
    public string Country { get; set; } = "";

    /// <summary>The games at once. 0: one for each processor but one, at least one; a game server takes one processor.</summary>
    public int MaxGames { get; set; }

    /// <summary>The people in the games of this node at once: a game that would pass it goes to another node. 0: no bound.</summary>
    public int MaxPlayers { get; set; }

    /// <summary>The lobby gives a new game to the nodes of the highest priority first, as long as they have room, then to the
    /// others: a small node beside the lobby takes the games before a larger one elsewhere. 0 by default.</summary>
    public int Priority { get; set; }

    /// <summary>UDP ports of this machine for the game servers. Only the node talks to them, so they need not be open.
    /// Not those of a lobby's own game servers, 8100 to 8199, for a node beside its lobby.</summary>
    public int FirstPort { get; set; } = 8200;

    public int LastPort { get; set; } = 8299;

    /// <summary>The TCP port on the loopback address where the game servers of this node send their broadcasts.</summary>
    public int RelayPort { get; set; } = 5091;

    /// <summary>
    /// Minutes after which the node stops by itself once it drains, as its lobby runs another game server
    /// (NodeWelcome.Draining) or its drain file is there (DrainFile), and it has no game left: one color of a node that takes
    /// deploys while its games run (run-node.sh NODE_COLOR), whose next color took its place. Its service restarts it only
    /// after a failure, so it stays stopped. 0: it stays connected, for its own update.
    /// </summary>
    public double DrainExitMinutes { get; set; }

    /// <summary>
    /// A file whose presence has the node take no new game and keep its games until they end (NodeMethods.Drain), as a deploy
    /// makes for the color of a node that the next color replaced (run-node.sh: data/node-games-&lt;color&gt;/drain). Empty: none.
    /// </summary>
    public string DrainFile { get; set; } = "";
}

/// <summary>The server kit as a game node: Lobby.Server --node.</summary>
public static class GameNode
{
    public const string Switch = "--node";

    /// <param name="services">More services, as the tests give their own game servers.</param>
    public static async Task RunAsync(string[] args, Action<IServiceCollection>? services = null, CancellationToken stop = default)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.Services.Configure<LobbyOptions>(builder.Configuration.GetSection(LobbyOptions.Section));
        // A node carries every game whose files it has, one only for stands (testOnly) too: the lobby decides what it offers.
        builder.Services.PostConfigure<LobbyOptions>(options => options.TestGames = true);
        builder.Services.Configure<NodeOptions>(builder.Configuration.GetSection(NodeOptions.Section));
        builder.Services.AddSingleton<GameCatalog>();
        builder.Services.AddGameServerLauncher(builder.Configuration);
        builder.Services.AddSingleton<INodeConnector, NodeConnector>();
        builder.Services.AddSingleton<NodeAgent>();
        builder.Services.AddHostedService(services => services.GetRequiredService<NodeAgent>());
        // Only the game servers of this machine come here, with their broadcasts.
        int relayPort = builder.Configuration.GetSection(NodeOptions.Section).Get<NodeOptions>()?.RelayPort ?? new NodeOptions().RelayPort;
        // In place of the address of the lobby from appsettings.json.
        builder.WebHost.UseUrls(FormattableString.Invariant($"http://127.0.0.1:{relayPort}"));
        services?.Invoke(builder.Services);

        WebApplication app = builder.Build();
        app.MapPost("/relay/{matchId:guid}", (Guid matchId, HttpContext context, NodeAgent agent) => agent.RelayAsync(matchId, context));
        app.MapGet("/", () => "Commanders Online game node");
        await app.RunAsync(stop);
    }
}

/// <summary>The connections of a node to its lobby; the tests put the lobby in memory instead.</summary>
public interface INodeConnector
{
    /// <summary>The hub of the nodes, which connects again by itself when the connection breaks.</summary>
    HubConnection Hub(Uri url, string key);

    Task<WebSocket> ConnectAsync(Uri url, IReadOnlyDictionary<string, string> headers, CancellationToken stop);

    /// <summary>A WebSocket of the direct way of the lobby, whose certificate has this hash (DirectWay).</summary>
    Task<WebSocket> ConnectDirectAsync(Uri url, string certificate, IReadOnlyDictionary<string, string> headers, CancellationToken stop);

    /// <summary>For the files of custom maps.</summary>
    HttpClient Http { get; }
}

public sealed class NodeConnector : INodeConnector
{
    public HttpClient Http { get; } = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromMinutes(5),
    };

    public HubConnection Hub(Uri url, string key) => new HubConnectionBuilder()
        .WithUrl(url, options => options.Headers[NodeRoutes.KeyHeader] = key)
        .WithAutomaticReconnect(new Forever())
        .Build();

    public Task<WebSocket> ConnectAsync(Uri url, IReadOnlyDictionary<string, string> headers, CancellationToken stop) =>
        ConnectAsync(url, null, headers, stop);

    public Task<WebSocket> ConnectDirectAsync(Uri url, string certificate, IReadOnlyDictionary<string, string> headers, CancellationToken stop) =>
        ConnectAsync(url, certificate, headers, stop);

    private static async Task<WebSocket> ConnectAsync(Uri url, string? certificate, IReadOnlyDictionary<string, string> headers, CancellationToken stop)
    {
        var socket = new ClientWebSocket();
        if (certificate is not null)
            socket.Options.RemoteCertificateValidationCallback = DirectWay.Pin(certificate);
        // A ping now and then keeps a proxy from closing a quiet tunnel.
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        foreach ((string name, string value) in headers)
            socket.Options.SetRequestHeader(name, value);
        try
        {
            await socket.ConnectAsync(url, stop);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>A node tries again and again, also after the lobby was away for long, as for an update.</summary>
    public sealed class Forever : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext context) => TimeSpan.FromSeconds(Math.Min(10, 1 + context.PreviousRetryCount));
    }
}

/// <summary>
/// The config of a game as a node takes it from its lobby: only the lines that the lobby writes (MatchManager), and a map
/// in a folder of its own under Maps. The game server takes the last value of a key, and keys with spaces around them
/// too: a lobby that sent a port, a status file or the address of a broadcast would move the game elsewhere on this
/// machine. The node writes those itself, after the lines of the lobby.
/// </summary>
public static class NodeGameConfig
{
    private static readonly HashSet<string> LobbyKeys = new(StringComparer.Ordinal)
    {
        "gameOptions", "broadcastToken", "spectatorDelaySeconds", "rejoinWindowSeconds", "waitForPlayersSeconds", "fakeLatencyMinMs", "fakeLatencyMaxMs",
        "logicFramesPerSecond", "voteWaitSeconds", "pauseSeconds", "soloPauseSeconds", "pauseRequestSeconds", "lostAfterSeconds", "timeoutSeconds",
        "timeScale",
    };

    /// <summary>The lines of the lobby that the node keeps; dropped gets the keys of the others. Throws InvalidOperationException
    /// for a config that the node does not take: a line with a control character, or game options with an odd map.</summary>
    public static string Filter(string config, MapInfo? customMap, List<string> dropped)
    {
        var kept = new StringBuilder();
        foreach (string text in config.Split('\n'))
        {
            // A line may end with \r\n; a \r anywhere else could be the end of a line to the game server.
            string line = text.EndsWith('\r') ? text[..^1] : text;
            if (line.Any(char.IsControl))
                throw new InvalidOperationException("The config of the lobby has a line with a control character.");
            int equals = line.IndexOf('=');
            string key = equals > 0 ? line[..equals] : "";
            if (!LobbyKeys.Contains(key) && !IsSlotKey(key))
            {
                if (line.Length > 0 && !line.StartsWith('#'))
                    dropped.Add(key.Length > 0 ? key : "a line without a key");
                continue;
            }
            if (key == "gameOptions")
                CheckMap(line[(equals + 1)..], customMap);
            kept.Append(line).Append('\n');
        }
        return kept.ToString();
    }

    /// <summary>slot0 to slot39, the tokens of the players.</summary>
    private static bool IsSlotKey(string key) =>
        key.StartsWith("slot", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out int slot)
        && slot < GameOptionsBuilder.MaxSlots && key == "slot" + slot.ToString(CultureInfo.InvariantCulture);

    /// <summary>The map of the game options, M= with two hex digits and maps/ and its folder, as GameOptionsBuilder writes
    /// it: one folder under Maps, that of the custom map when the game is on one.</summary>
    private static void CheckMap(string options, MapInfo? customMap)
    {
        foreach (string entry in options.Split(';').Where(e => e.StartsWith("M=", StringComparison.Ordinal)))
        {
            string path = entry.Length > 4 && Uri.IsHexDigit(entry[2]) && Uri.IsHexDigit(entry[3]) ? entry[4..] : "";
            string folder = path.StartsWith("maps/", StringComparison.OrdinalIgnoreCase) ? path["maps/".Length..] : "";
            if (!MapFolders.IsPlainName(folder) || (customMap is not null && !folder.Equals(customMap.Folder, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"The game options of the lobby name an odd map: {path}.");
        }
    }
}

/// <summary>
/// A game node: keeps the hub of the nodes of its lobby connected, starts the games the lobby sends,
/// reports their status files once a second, opens a WebSocket to the lobby for each tunnel of a player
/// and brings the broadcasts of its game servers to the relay of the lobby.
/// </summary>
public sealed class NodeAgent : BackgroundService
{
    private sealed class Game
    {
        public required Guid Id { get; init; }
        public required int Port { get; init; }
        public required string Directory { get; init; }
        /// <summary>Null for a game server that ran before this node started: only its status file tells of it.</summary>
        public IGameServerProcess? Process { get; init; }
        /// <summary>The time of the status file that the lobby has; a newer one goes out with the next report.</summary>
        public DateTime Reported { get; set; } = DateTime.MinValue;

        public string StatusPath => Path.Combine(Directory, "server.status.json");
    }

    private readonly object _lock = new();
    private readonly Dictionary<Guid, Game> _games = new();
    private readonly NodeOptions _options;
    private readonly GameServerOptions _servers;
    private readonly string _build;
    private readonly IGameServerLauncher _launcher;
    private readonly INodeConnector _connector;
    private readonly ILogger<NodeAgent> _log;
    private readonly Uri _lobby;
    private readonly string _key;
    private readonly GameCatalog? _catalog;
    private readonly IHostApplicationLifetime? _lifetime;
    /// <summary>The node's own settings of its game servers (GameServerOptions.Settings), lines of server.cfg.</summary>
    private readonly string _settingLines;

    /// <param name="games">The games of the kit; without them the node runs the default game alone, as before the games.</param>
    /// <param name="lifetime">The service of the node, which stops when the node drained (NodeOptions.DrainExitMinutes).</param>
    public NodeAgent(IOptions<NodeOptions> options, IOptions<LobbyOptions> lobby, IGameServerLauncher launcher, INodeConnector connector,
        ILogger<NodeAgent> log, GameCatalog? games = null, IHostApplicationLifetime? lifetime = null)
    {
        _catalog = games;
        _lifetime = lifetime;
        _options = options.Value;
        _servers = lobby.Value.GameServer;
        _settingLines = MatchManager.SettingLines(_servers.Settings, log, "node");
        _build = lobby.Value.Build;
        _launcher = launcher;
        _connector = connector;
        _log = log;
        _lobby = new Uri(_options.LobbyUrl.TrimEnd('/') + "/");
        _key = NodeKeys.Read(_options.Key, _options.KeyFile);
        Name = _options.Name.Trim().Length > 0 ? _options.Name.Trim() : Environment.MachineName;
        MaxGames = _options.MaxGames > 0 ? _options.MaxGames : Math.Max(1, Environment.ProcessorCount - 1);
    }

    public string Name { get; }

    public int MaxGames { get; }

    /// <summary>The games whose files the game servers of this node have, as the lobby is told; null without a catalog.</summary>
    public IReadOnlyList<string>? Carries =>
        _catalog?.All.Where(g => g.Playable && _launcher.Has(g.ServerData)).Select(g => g.Id).ToList();

    /// <summary>What the game servers of this node need of a game it carries; null for one it does not.</summary>
    private GameServerData? ServerDataOf(string game)
    {
        if (_catalog is null)
            return game == GameIds.Default ? GameServerData.Default : null;
        return _catalog.Find(game) is GameEntry entry && entry.Playable && _launcher.Has(entry.ServerData) ? entry.ServerData : null;
    }

    public int Games
    {
        get
        {
            lock (_lock)
                return _games.Count;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (_key.Length == 0)
        {
            _log.LogError("The node has no key: Node:KeyFile names a file with one of the node keys of the lobby, or Node:Key gives it");
            return;
        }
        Adopt();
        _log.LogInformation("Node {Node} for the lobby {Lobby}: {Games} games at once on UDP ports {First} to {Last}", Name, _lobby, MaxGames,
            _options.FirstPort, _options.LastPort);
        while (!stop.IsCancellationRequested)
        {
            var refused = new TaskCompletionSource<NodeWelcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using (HubConnection connection = _connector.Hub(new Uri(_lobby, NodeRoutes.Hub.TrimStart('/')), _key))
            {
                connection.On<NodeGame, string?>(NodeMethods.StartGame, StartGameAsync);
                connection.On<Guid>(NodeMethods.StopGame, Forget);
                connection.On<Guid, int>(NodeMethods.LeaveGame, Leave);
                // A tunnel lasts the whole game. The connection takes the next message of the lobby only once a handler is done,
                // so the handler starts the tunnel and is done: as "=> _ = TunnelAsync(...)" it returned the task of the tunnel,
                // which the connection awaited, and the second player of a game waited for the first to leave.
                connection.On<Guid, Guid>(NodeMethods.OpenTunnel, (tunnelId, matchId) => { _ = TunnelAsync(tunnelId, matchId, stop); });
                // The lobby may have started again and knows nothing of this node: it says hello again.
                connection.Reconnected += async _ =>
                {
                    try
                    {
                        if (await HelloAsync(connection, stop) is NodeWelcome refusal)
                            refused.TrySetResult(refusal);
                        else
                            _log.LogInformation("Connected to the lobby again");
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        _log.LogWarning("The lobby did not hear the hello of the node: {Error}", exception.Message);
                    }
                };
                try
                {
                    await connection.StartAsync(stop);
                    if (await HelloAsync(connection, stop) is NodeWelcome refusal)
                        refused.TrySetResult(refusal);
                    else
                        _log.LogInformation("Connected to the lobby");
                    while (!stop.IsCancellationRequested && !refused.Task.IsCompleted && connection.State != HubConnectionState.Disconnected)
                    {
                        if (connection.State == HubConnectionState.Connected)
                        {
                            await ReportAsync(connection, stop);
                            await AskedToDrainAsync(connection, stop);
                            if (Drained())
                                break;
                        }
                        await Task.WhenAny(refused.Task, Task.Delay(TimeSpan.FromSeconds(1), stop));
                    }
                }
                catch (Exception exception) when (!stop.IsCancellationRequested)
                {
                    _log.LogWarning("The lobby {Lobby} is out of reach: {Error}", _lobby, exception.Message);
                }
                finally
                {
                    // TheSuperHackers @feature tedovichka 10/11/2026 The node stops, as for a deploy: its game servers play on,
                    // and the lobby waits for it to come back with them longer than for a node that went away (NodeRestartGraceSeconds).
                    if (stop.IsCancellationRequested && connection.State == HubConnectionState.Connected)
                        await SayRestartingAsync(connection);
                }
            }
            // TheSuperHackers @feature tedovichka 10/11/2026 The color of a node that a deploy replaced stops once its games are
            // done (NodeOptions.DrainExitMinutes): a clean exit, which its service does not restart.
            if (_drainedSince is not null && !stop.IsCancellationRequested)
            {
                _log.LogInformation("The node drains and has had no game for {Minutes} minutes: it stops", _options.DrainExitMinutes);
                _lifetime?.StopApplication();
                return;
            }
            TimeSpan wait = TimeSpan.FromSeconds(5);
            if (refused.Task.IsCompleted)
            {
                NodeWelcome refusal = await refused.Task;
                // A refusal that may pass by itself, as for a name that another connection holds, is tried again soon. A node
                // refused for good waits for an update of the lobby or of itself.
                wait = refusal.Transient ? TransientRefusalWait : TimeSpan.FromMinutes(1);
                if (refusal.Transient)
                    _log.LogWarning("The lobby does not take this node for now, it tries again in {Seconds} seconds: {Reason}", wait.TotalSeconds, refusal.Refused);
                else
                    _log.LogError("The lobby does not take this node: {Reason}", refusal.Refused);
            }
            try
            {
                await Task.Delay(wait, stop);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>How soon a node tries again after a refusal that may pass by itself (NodeWelcome.Transient).</summary>
    public static readonly TimeSpan TransientRefusalWait = TimeSpan.FromSeconds(2);

    /// <summary>Tells the lobby that the node stops to start again. A lobby of before NodeMethods.Restarting has no such method:
    /// the node stops all the same, and its games get the lobby's NodeGraceSeconds.</summary>
    private async Task SayRestartingAsync(HubConnection connection)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await connection.InvokeAsync(NodeMethods.Restarting, timeout.Token);
            _log.LogInformation("Told the lobby that the node restarts: its games wait for it");
        }
        catch (Exception exception) when (exception is Microsoft.AspNetCore.SignalR.HubException or OperationCanceledException or InvalidOperationException or IOException)
        {
            _log.LogWarning("The lobby did not hear that the node restarts: {Error}", exception.Message);
        }
    }

    /// <summary>Tells the lobby who this node is and which games it holds. Comes back with the welcome when the lobby refuses it.</summary>
    private async Task<NodeWelcome?> HelloAsync(HubConnection connection, CancellationToken stop)
    {
        List<Guid> games;
        lock (_lock)
        {
            // The lobby gets every status file anew: it may have started again.
            foreach (Game game in _games.Values)
                game.Reported = DateTime.MinValue;
            games = _games.Keys.ToList();
        }
        NodeWelcome welcome = await connection.InvokeAsync<NodeWelcome>(NodeMethods.Hello,
            new NodeHello(Name, _options.Region, MaxGames, _build, games, _options.Country, NodeProtocol.Version, Carries, _drainRequested,
                _options.Priority, Math.Max(0, _options.MaxPlayers)), stop);
        if (welcome.Refused is not null)
            return welcome;
        foreach (Guid matchId in welcome.Forget)
            Forget(matchId);
        bool draining = welcome.Draining || _drainRequested;
        if (draining != _draining && !_drainRequested)
            _log.LogInformation(draining
                ? "The lobby runs another game server: this node keeps its games until they end and gets no new one"
                : "The lobby runs the game server of this node: it takes new games");
        _draining = draining;
        // A node beside its lobby, at a loopback address, is there already: the direct way would go out to the public
        // address of the machine and back in.
        string directUrl = _lobby.IsLoopback ? "" : welcome.DirectUrl;
        if (directUrl != _directUrl)
            _log.LogInformation(directUrl.Length > 0 ? "Tunnels go the direct way of the lobby, {Url}" : "Tunnels go through the address of the lobby", directUrl);
        _directUrl = directUrl;
        _directCertificate = welcome.DirectCertificate;
        return null;
    }

    /// <summary>The last report listed games: the next one goes out even empty, so that the lobby sees them gone.</summary>
    private bool _reportedGames;

    /// <summary>The lobby gives this node no new game: it runs another build (NodeWelcome.Draining), or the node drains.</summary>
    private bool _draining;

    /// <summary>The drain file is there (NodeOptions.DrainFile): the node takes no new game, also after it connected again.</summary>
    private bool _drainRequested;

    /// <summary>Tells the lobby that the node drains, once its drain file is there.</summary>
    private async Task AskedToDrainAsync(HubConnection connection, CancellationToken stop)
    {
        if (_drainRequested || _options.DrainFile.Length == 0 || !File.Exists(_options.DrainFile))
            return;
        _drainRequested = true;
        _draining = true;
        _log.LogInformation("{File} is there: the node takes no new game and keeps its games until they end", _options.DrainFile);
        try
        {
            await connection.InvokeAsync(NodeMethods.Drain, stop);
        }
        catch (Exception exception) when (exception is Microsoft.AspNetCore.SignalR.HubException or InvalidOperationException or IOException)
        {
            _log.LogWarning("The lobby did not hear that the node drains: {Error}", exception.Message);
        }
    }

    /// <summary>Since when the node drains with no game, while connected; null while it takes games or holds some.</summary>
    private DateTime? _idleSince;

    /// <summary>When the node drained for NodeOptions.DrainExitMinutes and stops; null before.</summary>
    private DateTime? _drainedSince;

    /// <summary>Whether the node has drained: its lobby gives it no new game, it has none left, and so for DrainExitMinutes.</summary>
    private bool Drained()
    {
        if (_options.DrainExitMinutes <= 0 || !_draining || Games > 0)
        {
            _idleSince = null;
            return false;
        }
        DateTime now = DateTime.UtcNow;
        _idleSince ??= now;
        if (now - _idleSince.Value < TimeSpan.FromMinutes(_options.DrainExitMinutes))
            return false;
        _drainedSince = now;
        return true;
    }

    private async Task ReportAsync(HubConnection connection, CancellationToken stop)
    {
        List<Game> games;
        lock (_lock)
            games = _games.Values.ToList();
        // Nothing to say, but once after the last game went: the lobby frees its place on this node by it.
        if (games.Count == 0 && !_reportedGames)
            return;
        _reportedGames = games.Count > 0;
        var report = new List<NodeGameStatus>();
        DateTime now = DateTime.UtcNow;
        foreach (Game game in games)
        {
            // Asked before the status is read, so that the last status of a server that ended goes out.
            bool exited = game.Process?.HasExited == true;
            DateTime written = File.Exists(game.StatusPath) ? File.GetLastWriteTimeUtc(game.StatusPath) : DateTime.MinValue;
            string? status = null;
            if (written != DateTime.MinValue && written != game.Reported)
            {
                try
                {
                    status = await File.ReadAllTextAsync(game.StatusPath, stop);
                    game.Reported = written;
                }
                catch (IOException)
                {
                    // Caught while it was replaced: the next report has it.
                }
            }
            report.Add(new NodeGameStatus(game.Id, status, written == DateTime.MinValue ? -1 : Math.Max(0, (now - written).TotalSeconds), exited));
        }
        try
        {
            IReadOnlyList<Guid> forget = await connection.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, report, stop);
            foreach (Guid matchId in forget)
                Forget(matchId);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The connection broke and comes back by itself; the status files go out again then.
            lock (_lock)
            {
                foreach (Game game in games)
                    game.Reported = DateTime.MinValue;
            }
        }
    }

    /// <summary>The file in the folder of the games that the next game starts from, see the game server's scenario=.</summary>
    public const string NextGameScenario = "next-game-scenario.txt";

    /// <summary>Starts a game the lobby sent. Comes back with null, or with what went wrong.</summary>
    public async Task<string?> StartGameAsync(NodeGame game)
    {
        lock (_lock)
        {
            if (_games.ContainsKey(game.MatchId))
                return null;   // Asked again after the connection broke.
            if (_games.Count >= MaxGames)
                return "The node runs as many games as it may.";
        }
        if (ServerDataOf(game.Game) is not GameServerData data)
            return $"The node does not have the game {game.Game}.";
        try
        {
            var dropped = new List<string>();
            string lobbyLines = NodeGameConfig.Filter(game.Config, game.CustomMap, dropped);
            if (dropped.Count > 0)
                _log.LogWarning("The node left out lines of the config of game {Match} that the lobby does not write: {Keys}", game.MatchId,
                    string.Join(", ", dropped));
            if (game.CustomMap is MapInfo map)
                await InstallMapAsync(map);
            string directory = Path.GetFullPath(Path.Combine(_servers.MatchesDirectory, game.MatchId.ToString("N")));
            Directory.CreateDirectory(directory);
            int port;
            lock (_lock)
            {
                if (_games.ContainsKey(game.MatchId))
                    return null;
                if (_games.Count >= MaxGames)
                    return "The node runs as many games as it may.";
                port = FreePort();
                if (port == 0)
                    return $"No UDP port of {_options.FirstPort} to {_options.LastPort} is free.";
                var config = new StringBuilder(FormattableString.Invariant($"# The lines of the lobby for game {game.MatchId:N}, then those of the node\n"));
                config.Append(lobbyLines);
                config.Append(FormattableString.Invariant($"port={port}\n"));
                // The players reach the game server only through the tunnels of this node, from the loopback address.
                config.Append("bindAddress=127.0.0.1\n");
                // The orders of the game in server.cfg.rep: a game server that crashed plays its game again from them.
                config.Append("replay=1\n");
                config.Append("statusFile=").Append(Path.Combine(directory, "server.status.json")).Append('\n');
                // TheSuperHackers @feature tedovichka 11/11/2026 The node's own settings of its game servers, as
                // Lobby__GameServer__Settings__pathSearch=classic in its environment (node.env of its colors): the lobby's are
                // left out above, the owner of the node chooses how its games run.
                config.Append(_settingLines);
                // A scenario that the owner of the node left for a test: the next game starts with the army and the
                // base of a player of an earlier game, for the player of the first slot. One game takes it.
                string scenario = Path.Combine(_servers.MatchesDirectory, NextGameScenario);
                if (File.Exists(scenario))
                {
                    string copy = Path.Combine(directory, "scenario.txt");
                    File.Move(scenario, copy, overwrite: true);
                    config.Append("scenario=").Append(copy).Append('\n');
                    _log.LogInformation("Game {Match} starts from the scenario of the node", game.MatchId);
                }
                if (lobbyLines.Split('\n').Any(line => line.StartsWith("broadcastToken=", StringComparison.Ordinal)))
                    config.Append(FormattableString.Invariant($"broadcast=http://127.0.0.1:{_options.RelayPort}/relay/{game.MatchId:N}\n"));
                string configPath = Path.Combine(directory, "server.cfg");
                File.WriteAllText(configPath, config.ToString());
                IGameServerProcess process = _launcher.Launch(configPath, directory, data);
                _games[game.MatchId] = new Game { Id = game.MatchId, Port = port, Directory = directory, Process = process };
            }
            _log.LogInformation("Game {Match} of {Game} on UDP port {Port}", game.MatchId, game.Game, port);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
            or HttpRequestException or TaskCanceledException or System.ComponentModel.Win32Exception)
        {
            _log.LogError(exception, "Could not start game {Match}", game.MatchId);
            return exception.Message;
        }
    }

    /// <summary>A UDP port of the range that no game of this node has and nothing else on this machine holds. Under the lock.</summary>
    private int FreePort()
    {
        var used = _games.Values.Select(g => g.Port).ToHashSet();
        for (int port = _options.FirstPort; port <= _options.LastPort; ++port)
        {
            if (used.Contains(port))
                continue;
            try
            {
                using var probe = new UdpClient(new IPEndPoint(IPAddress.Any, port));
                return port;
            }
            catch (SocketException)
            {
            }
        }
        return 0;
    }

    /// <summary>Puts the files of a custom map into the Maps folder of the game, from the lobby, unless they are there.</summary>
    private async Task InstallMapAsync(MapInfo map)
    {
        if (string.IsNullOrEmpty(_servers.GameDirectory))
            throw new InvalidOperationException("The node has no Zero Hour folder for custom maps (Lobby:GameServer:GameDirectory).");
        string folder = MapFolders.Inside(Path.Combine(_servers.GameDirectory, "Maps"), map.Folder)
            ?? throw new InvalidOperationException($"Map {map.Id} has an odd folder.");
        Directory.CreateDirectory(folder);
        foreach (MapFileInfo file in map.Files ?? Array.Empty<MapFileInfo>())
        {
            string target = MapFolders.Inside(folder, file.Name) ?? throw new InvalidOperationException($"Map {map.Id} has a file with an odd name.");
            if (File.Exists(target) && new FileInfo(target).Length == file.Size && HashOf(await File.ReadAllBytesAsync(target)) == file.Sha256)
                continue;
            byte[] bytes = await _connector.Http.GetByteArrayAsync(new Uri(_lobby, LobbyRoutes.MapFileUrl(map.Id, file.Name).TrimStart('/')));
            if (bytes.Length != file.Size || HashOf(bytes) != file.Sha256)
                throw new InvalidOperationException($"The file {file.Name} of map {map.Id} came broken.");
            string part = target + ".part";
            await File.WriteAllBytesAsync(part, bytes);
            File.Move(part, target, overwrite: true);
            _log.LogInformation("Installed {File} of map {Map}", file.Name, map.Id);
        }
    }

    private static string HashOf(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Stops a game, if its server still runs, and lets it go.</summary>
    /// <summary>A player gave the match up in the lobby: its game server reads the slot from server.cfg.leave.</summary>
    public void Leave(Guid matchId, int slot)
    {
        Game? game;
        lock (_lock)
            game = _games.GetValueOrDefault(matchId);
        if (game is not null)
            MatchManager.WriteLeave(game.Directory, slot);
    }

    public void Forget(Guid matchId)
    {
        Game? game;
        lock (_lock)
        {
            if (!_games.Remove(matchId, out game))
                return;
        }
        try
        {
            if (game.Process is { HasExited: false } process)
                process.Kill();
        }
        catch (InvalidOperationException)
        {
        }
        _log.LogInformation("Game {Match} let go", matchId);
    }

    private Dictionary<string, string> KeyHeaders() => new() { [NodeRoutes.KeyHeader] = _key };

    /// <summary>The address of a WebSocket of the lobby: ws or wss, as the lobby is http or https.</summary>
    private Uri WebSocketUrl(string path)
    {
        var url = new UriBuilder(new Uri(_lobby, path.TrimStart('/')));
        url.Scheme = url.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";
        url.Port = _lobby.IsDefaultPort ? -1 : _lobby.Port;
        return url.Uri;
    }

    /// <summary>A tunnel that the lobby asked for: a WebSocket to the lobby, to the UDP port of the game server here.</summary>
    private async Task TunnelAsync(Guid tunnelId, Guid matchId, CancellationToken stop)
    {
        Game? game;
        lock (_lock)
            game = _games.GetValueOrDefault(matchId);
        if (game is null)
        {
            _log.LogWarning("The lobby asked for a tunnel to game {Match}, which this node does not have", matchId);
            return;
        }
        try
        {
            using WebSocket socket = await TunnelSocketAsync(tunnelId, matchId, stop);
            using var udp = DirectWay.LoopbackUdp();
            udp.Connect(IPAddress.Loopback, game.Port);
            await Datagrams.BridgeAsync(socket, udp, stop);
        }
        catch (Exception exception) when (exception is WebSocketException or SocketException or HttpRequestException or OperationCanceledException)
        {
            _log.LogWarning("A tunnel of game {Match} failed: {Error}", matchId, exception.Message);
        }
    }

    // The direct way of the lobby from its welcome, past its proxy (DirectWay); empty for none.
    private volatile string _directUrl = "";
    private volatile string _directCertificate = "";

    /// <summary>The WebSocket of a tunnel: the direct way of the lobby first, its usual address when that does not open.</summary>
    private async Task<WebSocket> TunnelSocketAsync(Guid tunnelId, Guid matchId, CancellationToken stop)
    {
        Uri usual = WebSocketUrl(NodeRoutes.TunnelUrl(tunnelId));
        string direct = _directUrl;
        string certificate = _directCertificate;
        if (direct.Length > 0 && certificate.Length > 0)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(DirectWay.ConnectTimeout);
            try
            {
                return await _connector.ConnectDirectAsync(DirectWay.Url(direct, usual), certificate, KeyHeaders(), timeout.Token);
            }
            catch (Exception exception) when (!stop.IsCancellationRequested && exception is WebSocketException or HttpRequestException
                or OperationCanceledException or IOException or System.Security.Authentication.AuthenticationException)
            {
                _log.LogWarning("The direct way of the lobby did not open for a tunnel of game {Match}, it goes through its address: {Error}", matchId, exception.Message);
            }
        }
        return await _connector.ConnectAsync(usual, KeyHeaders(), stop);
    }

    /// <summary>The broadcast of a game server of this node, as one request for the whole game: it goes on to the relay of the lobby.</summary>
    public async Task RelayAsync(Guid matchId, HttpContext context)
    {
        // The body lasts the whole game and is quiet while it waits for a player.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            size.MaxRequestBodySize = null;
        if (context.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { } rate)
            rate.MinDataRate = null;
        Dictionary<string, string> headers = KeyHeaders();
        headers[BroadcastRelay.TokenHeader] = context.Request.Headers[BroadcastRelay.TokenHeader].ToString();
        WebSocket socket;
        try
        {
            socket = await _connector.ConnectAsync(WebSocketUrl(NodeRoutes.BroadcastUrl(matchId)), headers, context.RequestAborted);
        }
        catch (Exception exception) when (exception is WebSocketException or HttpRequestException or OperationCanceledException)
        {
            _log.LogWarning("The relay of the lobby did not take the broadcast of game {Match}: {Error}", matchId, exception.Message);
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }
        using (socket)
            await ForwardAsync(context.Request.Body, socket, context.RequestAborted);
        if (!context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
            context.Response.StatusCode = StatusCodes.Status200OK;
    }

    /// <summary>A stream as messages of a WebSocket, until the stream or the WebSocket ends.</summary>
    public static async Task ForwardAsync(Stream body, WebSocket socket, CancellationToken stop)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            int read;
            while ((read = await body.ReadAsync(buffer, stop)) > 0)
                await socket.SendAsync(buffer.AsMemory(0, read), WebSocketMessageType.Binary, endOfMessage: true, stop);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or WebSocketException or BadHttpRequestException)
        {
            // The game server or the lobby went away; the game server connects again.
        }
        await Datagrams.CloseAsync(socket);
    }

    /// <summary>
    /// Game servers that ran on through a restart of the node, as the service of the node lets them: the
    /// folders of games with a config and a fresh status of a game that is on. The lobby hears of them
    /// with the hello, and lets go of those it does not follow.
    /// </summary>
    private void Adopt()
    {
        if (!Directory.Exists(_servers.MatchesDirectory))
            return;
        foreach (string directory in Directory.EnumerateDirectories(_servers.MatchesDirectory))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid matchId))
                continue;
            string statusPath = Path.Combine(directory, "server.status.json");
            if (!File.Exists(statusPath) || DateTime.UtcNow - File.GetLastWriteTimeUtc(statusPath) > TimeSpan.FromSeconds(_servers.StatusTimeoutSeconds))
                continue;
            if (GameStatus.TryRead(statusPath) is not GameStatus status || status.GameOver || status.State is "finished" or "abandoned")
                continue;
            int port = 0;
            try
            {
                string? line = File.ReadLines(Path.Combine(directory, "server.cfg")).FirstOrDefault(l => l.StartsWith("port=", StringComparison.Ordinal));
                int.TryParse(line?[5..], System.Globalization.CultureInfo.InvariantCulture, out port);
            }
            catch (IOException)
            {
            }
            if (port == 0)
                continue;
            lock (_lock)
                _games[matchId] = new Game { Id = matchId, Port = port, Directory = Path.GetFullPath(directory) };
            _log.LogInformation("Game {Match} on UDP port {Port} ran on through the restart of the node", matchId, port);
        }
    }
}
