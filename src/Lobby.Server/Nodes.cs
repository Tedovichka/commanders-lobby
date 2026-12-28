using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipelines;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Lobby.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

// Game nodes: machines anywhere, a home PC too, that run game servers for the lobby. A node needs no
// open port and no address of its own: it connects to the lobby, over the same address as the players,
// and keeps the connection. The lobby picks a node for each new game and sends it the game; the
// players' tunnels and the broadcast for the spectators go through the lobby to the node, each over a
// WebSocket that the node opens when the lobby asks. The node is the server kit itself, started with
// --node (GameNode.cs).

public static class NodeRoutes
{
    /// <summary>The hub that nodes keep connected: the lobby sends games, the node reports their status.</summary>
    public const string Hub = "/hub/node";
    /// <summary>The WebSocket of a node for one tunnel of a player, which the lobby asked for.</summary>
    public const string Tunnel = "/node/tunnel/{tunnelId:guid}";
    /// <summary>The WebSocket of a node with the broadcast of a game server, for the relay of the spectators.</summary>
    public const string Broadcast = "/node/broadcast/{matchId:guid}";
    /// <summary>The replay of a game that the node let go, with the files beside it (ReplayUploader); a GET is a replay that
    /// the lobby keeps, for a node that plays it.</summary>
    public const string Replay = "/node/replay/{matchId:guid}";
    /// <summary>The notes of a replay that the lobby keeps (ReplayNotes of the engine), for a node that plays it.</summary>
    public const string ReplayNotes = "/node/replay/{matchId:guid}/notes";
    /// <summary>The names of the keys of a replay that the lobby keeps (ReplayKeys), as a JSON list; 410 for a replay it does not keep.</summary>
    public const string ReplayKeys = "/node/replay/{matchId:guid}/keys";
    /// <summary>One key of a replay: a GET for a node that plays it, a POST from the node that ran its match.</summary>
    public const string ReplayKey = "/node/replay/{matchId:guid}/keys/{name}";
    /// <summary>The builds that the replays of WATCH need, a line each: a node keeps their releases (node-release.sh gc).</summary>
    public const string ReplayBuilds = "/node/replay-builds";
    /// <summary>Every request of a node carries one of the node keys of the lobby in this header.</summary>
    public const string KeyHeader = "X-Node-Key";
    /// <summary>The country of the address of a request, which Cloudflare adds on its way.</summary>
    public const string CountryHeader = "CF-IPCountry";

    public static string TunnelUrl(Guid tunnelId) => $"/node/tunnel/{tunnelId:N}";

    public static string BroadcastUrl(Guid matchId) => $"/node/broadcast/{matchId:N}";

    public static string ReplayUrl(Guid matchId) => $"/node/replay/{matchId:N}";

    public static string ReplayNotesUrl(Guid matchId) => $"/node/replay/{matchId:N}/notes";

    public static string ReplayKeysUrl(Guid matchId) => $"/node/replay/{matchId:N}/keys";

    public static string ReplayKeyUrl(Guid matchId, string name) => $"/node/replay/{matchId:N}/keys/{name}";
}

/// <summary>
/// The version of the talk between a lobby and its nodes. A lobby takes the nodes that talk as it does, and those back to
/// Oldest: on a deploy a node of the kit before keeps its games until they end (NodeRegistry.Add), and a lobby that goes
/// back to the kit before takes the nodes of the new one. What a version adds must leave the talk of Oldest working.
/// </summary>
public static class NodeProtocol
{
    public const int Version = 1;
    public const int Oldest = 1;
}

public static class NodeMethods
{
    // The node calls these on the lobby.
    public const string Hello = "Hello";
    public const string ReportStatus = "ReportStatus";
    /// <summary>The node stops, to start again as on a deploy: the lobby waits for it as for any node that went away (NodeGraceSeconds).
    /// A lobby of before this has no such method; the node goes on without its answer.</summary>
    public const string Restarting = "Restarting";
    /// <summary>The node takes no new game, as the color of a node that a deploy replaced (its drain file, NodeOptions.DrainFile):
    /// it keeps its games until they end. A lobby of before this has no such method.</summary>
    public const string Drain = "Drain";
    // The lobby calls these on the node.
    public const string StartGame = "StartGame";
    public const string StopGame = "StopGame";
    public const string OpenTunnel = "OpenTunnel";
    public const string LeaveGame = "LeaveGame";
    /// <summary>The player of a match alone against bots, who is away from it, starts another: his match ends as saved. Only a node
    /// that said it knows this (NodeHello.SavesOnLeave) gets it, another one gets LeaveGame.</summary>
    public const string SaveAndLeaveGame = "SaveAndLeaveGame";
    /// <summary>A spectator watches the playback of a replay: its game server, which stands at its start, plays it. Only a node
    /// that said it plays replays (NodeHello.Replays) gets it.</summary>
    public const string WatchedGame = "WatchedGame";
    /// <summary>The orders of the spectator of a playback, the whole state of its control file (MatchManager.ControlFile).</summary>
    public const string PlaybackControl = "PlaybackControl";
}

/// <summary>What a node says of itself when it connects, and again each time it connects again.</summary>
/// <param name="Region">The region of the node's players, or empty for any.</param>
/// <param name="MaxGames">The games it runs at once.</param>
/// <param name="Build">The build of its game server, see LobbyOptions.Build.</param>
/// <param name="Games">The games it holds, running or ended, that the lobby did not let go of yet.</param>
/// <param name="Country">The country of the node, as its owner gave it; empty for the one of its address.</param>
/// <param name="Protocol">The NodeProtocol.Version of the node.</param>
/// <param name="Carries">The games of games.json whose files its game servers have; null, from a node of before the games, for the default one only.</param>
/// <param name="Draining">The node takes no new game (NodeMethods.Drain), also after it connected again.</param>
/// <param name="Priority">The nodes of a higher priority take the new games first, until they are full (NodeOptions.Priority).</param>
/// <param name="MaxPlayers">The people in its games at once, or 0 for no bound (NodeOptions.MaxPlayers).</param>
/// <param name="Replays">Its game servers play replays for spectators (NodeGame.Replay, NodeMethods.WatchedGame).</param>
/// <param name="ReplayBuilds">The builds of the older releases beside its own whose game servers play replays (NodeGame.Build).</param>
/// <param name="SavesOnLeave">It takes NodeMethods.SaveAndLeaveGame.</param>
public sealed record NodeHello(string Name, string Region, int MaxGames, string Build, IReadOnlyList<Guid> Games, string Country = "",
    int Protocol = NodeProtocol.Version, IReadOnlyList<string>? Carries = null, bool Draining = false, int Priority = 0, int MaxPlayers = 0,
    bool Replays = false, IReadOnlyList<string>? ReplayBuilds = null, bool SavesOnLeave = false);

/// <param name="Refused">Why the lobby does not take the node, or null when it does.</param>
/// <param name="Forget">Games of the node that the lobby does not follow: the node stops them and lets them go.</param>
/// <param name="DirectUrl">The direct way of the lobby for the tunnels, past its proxy, or empty (DirectWay).</param>
/// <param name="DirectCertificate">The hash of the certificate of the direct way.</param>
/// <param name="Transient">The refusal may pass by itself, as when another node holds the name: the node says hello again in a few seconds.</param>
/// <param name="Draining">The node runs a game server of another build than the lobby's, or said it drains: it keeps its games
/// until they end, and gets no new one.</param>
public sealed record NodeWelcome(string? Refused, IReadOnlyList<Guid> Forget, string DirectUrl = "", string DirectCertificate = "", bool Transient = false,
    bool Draining = false);

/// <summary>A game for a node to start.</summary>
/// <param name="Config">The server.cfg of the game, without what the node gives it: port, statusFile and broadcast.</param>
/// <param name="CustomMap">A map that the game does not ship: the node takes its files from the lobby first.</param>
/// <param name="Game">The game of games.json that it plays: the node runs it with its own -mod folder of that game.</param>
/// <param name="LoadGame">TheSuperHackers @feature tedovichka 21/12/2026 The save the game goes on from, in the folder of the games
/// of the node: &lt;match&gt;/saves/&lt;file&gt; (SavedResume.RelativePath); null for a game from its start.</param>
/// <param name="Replay">The game plays this replay of the lobby for spectators: the node fetches it with its notes
/// (NodeRoutes.Replay, ReplayNotes) and names it in the config with the settings of its notes. Null for a match of players.</param>
/// <param name="Build">The build whose game server plays the replay: the node's own, or one of its older releases (NodeHello.ReplayBuilds).
/// Null or empty: its own.</param>
public sealed record NodeGame(Guid MatchId, string Config, MapInfo? CustomMap, string Game = GameIds.Default, string? LoadGame = null,
    Guid? Replay = null, string? Build = null);

/// <summary>A game of a node, as the node reports it once a second.</summary>
/// <param name="Status">The status file of the game server, when it changed since the last report; else null.</param>
/// <param name="StatusAgeSeconds">How long ago the game server wrote its status file; -1 before it did.</param>
/// <param name="Exited">The game server is gone.</param>
public sealed record NodeGameStatus(Guid MatchId, string? Status, double StatusAgeSeconds, bool Exited);

/// <summary>The node keys of the lobby, which every request of a node carries.</summary>
public static class NodeKeys
{
    public static bool Accept(IEnumerable<string> keys, string? given)
    {
        if (string.IsNullOrEmpty(given))
            return false;
        byte[] bytes = Encoding.UTF8.GetBytes(given);
        bool found = false;
        foreach (string key in keys.Where(k => !string.IsNullOrWhiteSpace(k)))
            found |= CryptographicOperations.FixedTimeEquals(bytes, Encoding.UTF8.GetBytes(key.Trim()));
        return found;
    }

    /// <summary>A key as it is given, or else the one in the file; empty when there is neither.</summary>
    public static string Read(string key, string file)
    {
        if (key.Trim().Length > 0 || file.Length == 0)
            return key.Trim();
        try
        {
            return File.ReadAllText(file).Trim();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>The node key of LobbyOptions.NodeKeyFile joins the others.</summary>
    public static void AddKeyFile(LobbyOptions options)
    {
        string key = Read("", options.NodeKeyFile);
        if (key.Length > 0 && !options.NodeKeys.Contains(key))
            options.NodeKeys.Add(key);
    }

    /// <summary>Lets only nodes with a key to the hub and the WebSockets of the nodes.</summary>
    public static IApplicationBuilder UseNodeKeys(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments(NodeRoutes.Hub) || context.Request.Path.StartsWithSegments("/node"))
        {
            LobbyOptions options = context.RequestServices.GetRequiredService<IOptions<LobbyOptions>>().Value;
            if (!Accept(options.NodeKeys, context.Request.Headers[NodeRoutes.KeyHeader].ToString()))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
        }
        await next(context);
    });
}

/// <summary>Countries as the status of the site shows them: ISO 3166 codes of two letters.</summary>
public static class Countries
{
    /// <summary>The code in capitals, or empty for anything else, also for the XX (unknown) and T1 (Tor) of Cloudflare.</summary>
    public static string Code(string? given)
    {
        string code = (given ?? "").Trim().ToUpperInvariant();
        return code.Length == 2 && code.All(c => c is >= 'A' and <= 'Z') && code is not ("XX" or "T1") ? code : "";
    }
}

/// <summary>The hub of the nodes. The key was checked before the connection came here (NodeKeys).</summary>
public sealed class NodeHub : Hub
{
    private readonly NodeRegistry _nodes;
    private readonly MatchManager _matches;
    private readonly DirectEndpoint _direct;

    public NodeHub(NodeRegistry nodes, MatchManager matches, DirectEndpoint? direct = null)
    {
        _nodes = nodes;
        _matches = matches;
        _direct = direct ?? DirectEndpoint.None;
    }

    public NodeWelcome Hello(NodeHello hello)
    {
        HttpRequest? request = Context.GetHttpContext()?.Request;
        string country = hello.Country.Length > 0 ? hello.Country : request?.Headers[NodeRoutes.CountryHeader].ToString() ?? "";
        NodeRegistry.Refusal? refused = _nodes.Add(Context.ConnectionId, hello, Countries.Code(country), request?.Headers[NodeRoutes.KeyHeader].ToString() ?? "");
        if (refused is not null)
            return new NodeWelcome(refused.Reason, Array.Empty<Guid>(), Transient: refused.Transient);
        bool draining = _nodes.ByConnection(Context.ConnectionId) is { Current: false };
        return new NodeWelcome(null, _matches.NodeConnected(hello.Name, hello.Games), _direct.Url, _direct.Hash, Draining: draining);
    }

    /// <summary>The node stops to start again: its games wait for it NodeGraceSeconds, as for a node that went away by accident.</summary>
    public void Restarting()
    {
        if (_nodes.ByConnection(Context.ConnectionId) is NodeRegistry.Node node)
            _matches.NodeRestarting(node.Name);
    }

    /// <summary>The node takes no new game: it keeps its games until they end.</summary>
    public void Drain() => _nodes.Drain(Context.ConnectionId);

    /// <summary>The status of the node's games. Comes back with the games the node should let go of.</summary>
    public IReadOnlyList<Guid> ReportStatus(IReadOnlyList<NodeGameStatus> games)
    {
        NodeRegistry.Node? node = _nodes.ByConnection(Context.ConnectionId);
        return node is null ? Array.Empty<Guid>() : _matches.NodeReport(node.Name, games);
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        // An old connection whose place a new one of the node took is not in the registry any more: its end means nothing.
        if (_nodes.Remove(Context.ConnectionId) is NodeRegistry.Node node)
            _matches.NodeGone(node.Name);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>The WebSocket of a node for the tunnel of one player. Disposing it lets the node's request end.</summary>
public sealed class NodeTunnel : IAsyncDisposable
{
    private readonly TaskCompletionSource _done;

    public NodeTunnel(WebSocket socket, TaskCompletionSource done)
    {
        Socket = socket;
        _done = done;
    }

    public WebSocket Socket { get; }

    public ValueTask DisposeAsync()
    {
        _done.TrySetResult();
        return ValueTask.CompletedTask;
    }
}

/// <summary>The nodes that are connected, and the calls of the lobby to them.</summary>
public sealed class NodeRegistry
{
    /// <summary>How long a node has to answer a tunnel that the lobby asked for.</summary>
    private static readonly TimeSpan TunnelTimeout = TimeSpan.FromSeconds(10);

    /// <summary>How long a node has to start a game, with the files of a custom map to fetch.</summary>
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(90);

    /// <param name="Games">The games it carries, as it said; null for the default game only.</param>
    /// <param name="KeyHash">The hash of the node key it connected with: who it is, as far as the lobby can tell.</param>
    /// <param name="Current">It runs the game server of the lobby's build, and takes new games; a node of another build, or one
    /// that drains (NodeMethods.Drain), only keeps the games it has (Add).</param>
    /// <param name="Priority">Nodes of a higher priority take new games first (NodeHello.Priority).</param>
    /// <param name="MaxPlayers">The people in its games at once, 0 for no bound (NodeHello.MaxPlayers).</param>
    /// <param name="Draining">It said it drains, or was told to: it goes once its games ended.</param>
    /// <param name="Replays">Its game servers play replays (NodeHello.Replays).</param>
    /// <param name="ReplayBuilds">The builds of its older releases that play replays (NodeHello.ReplayBuilds).</param>
    /// <param name="SavesOnLeave">It takes NodeMethods.SaveAndLeaveGame (NodeHello.SavesOnLeave).</param>
    public sealed record Node(string ConnectionId, string Name, string Region, int MaxGames, string Build, string Country, IReadOnlyList<string>? Games = null,
        string KeyHash = "", bool Current = true, int Priority = 0, int MaxPlayers = 0, bool Draining = false, bool Replays = false,
        IReadOnlyList<string>? ReplayBuilds = null, bool SavesOnLeave = false)
    {
        /// <summary>Whether its game servers have the game; a node that said nothing has the default one.</summary>
        public bool Carries(string game, string defaultGame) => Games is null ? game == defaultGame : Games.Contains(game);
    }

    /// <param name="Transient">It may pass by itself: the node tries again soon (NodeWelcome.Transient).</param>
    public sealed record Refusal(string Reason, bool Transient = false);

    private sealed record PendingTunnel(string Node, TaskCompletionSource<WebSocket> Socket, TaskCompletionSource Done);

    private readonly object _lock = new();
    private readonly Dictionary<string, Node> _nodes = new();
    private readonly ConcurrentDictionary<Guid, PendingTunnel> _tunnels = new();
    private readonly IHubContext<NodeHub> _hub;
    private readonly LobbyOptions _options;
    private readonly ILogger<NodeRegistry> _log;

    public NodeRegistry(IHubContext<NodeHub> hub, IOptions<LobbyOptions> options, ILogger<NodeRegistry> log)
    {
        _hub = hub;
        _options = options.Value;
        _log = log;
    }

    /// <summary>
    /// Takes a node that said hello, or says why not. A node of a name that is connected already, with the same key, is
    /// that node connected again before the lobby heard its old connection end, as after a short break of its internet:
    /// the new connection takes the place of the old one, whose end then means nothing. With another key it is another node.
    /// </summary>
    /// <param name="key">The node key it connected with.</param>
    public Refusal? Add(string connectionId, NodeHello hello, string country, string key)
    {
        string name = hello.Name.Trim();
        if (name.Length is < 1 or > 64)
            return new Refusal("A node needs a name of 1 to 64 characters.");
        if (!_options.GameServer.Tunnel)
            return new Refusal("This lobby sends the games of the players to UDP ports, not through itself: it has no use for nodes.");
        if (hello.Protocol < NodeProtocol.Oldest || hello.Protocol > NodeProtocol.Version)
            return new Refusal($"The node talks to its lobby in version {hello.Protocol}, the lobby in {NodeProtocol.Oldest} to {NodeProtocol.Version}. Install the server kit of the lobby on the node.");
        // TheSuperHackers @feature tedovichka 10/11/2026 A node of another game server than the lobby's, as the node of the kit
        // before a deploy, keeps the games it holds until they end and gets no new one: the clients of a new game run the
        // lobby's build, those of its games the build of theirs (GameTicket.Build). It was refused, and its games ended.
        bool current = (_options.Build.Length == 0 || hello.Build.Length == 0 || hello.Build == _options.Build) && !hello.Draining;
        string keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.Trim())));
        bool replaced = false;
        lock (_lock)
        {
            if (_nodes.Values.FirstOrDefault(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is Node other && other.ConnectionId != connectionId)
            {
                if (other.KeyHash != keyHash)
                    return new Refusal($"Another node is connected with the name {name}.", Transient: true);
                _nodes.Remove(other.ConnectionId);
                replaced = true;
            }
            _nodes[connectionId] = new Node(connectionId, name, hello.Region.Trim(), Math.Max(0, hello.MaxGames), hello.Build, country,
                hello.Carries?.Where(g => g.Length is > 0 and <= 40).Distinct().Take(64).ToList(), keyHash, current, hello.Priority,
                Math.Max(0, hello.MaxPlayers), hello.Draining, hello.Replays,
                hello.ReplayBuilds?.Where(b => b.Length is > 0 and <= 40 && b.All(char.IsAsciiLetterOrDigit)).Distinct().Take(64).ToList(), hello.SavesOnLeave);
        }
        if (replaced)
            _log.LogInformation("Node {Node} connected again before its old connection ended: the new one takes its place", name);
        if (hello.Draining)
            _log.LogInformation("Node {Node} drains: it keeps its {Games} games until they end and gets no new one", name, hello.Games.Count);
        else if (!current)
            _log.LogInformation("Node {Node} runs the game server {Build}, the lobby {LobbyBuild}: it keeps its {Games} games until they end and gets no new one",
                name, hello.Build, _options.Build, hello.Games.Count);
        _log.LogInformation("Node {Node} connected: {Games} games at once, {Players} players at most, priority {Priority}, region {Region}, build {Build}, country {Country}, carries {Carries}", name,
            hello.MaxGames, hello.MaxPlayers > 0 ? hello.MaxPlayers.ToString(CultureInfo.InvariantCulture) : "any", hello.Priority, hello.Region.Length > 0 ? hello.Region : "any",
            hello.Build.Length > 0 ? hello.Build : "unknown", country.Length > 0 ? country : "unknown",
            hello.Carries is null ? "the default game" : string.Join(", ", hello.Carries));
        return null;
    }

    /// <summary>A node takes no new game from now on (NodeMethods.Drain): it keeps the games it has until they end.</summary>
    public void Drain(string connectionId)
    {
        Node? node;
        lock (_lock)
        {
            if (!_nodes.TryGetValue(connectionId, out node) || !node.Current)
                return;
            _nodes[connectionId] = node with { Current = false, Draining = true };
        }
        _log.LogInformation("Node {Node} drains: it keeps its games until they end and gets no new one", node.Name);
    }

    /// <summary>The node of the connection that ended, if it was one.</summary>
    public Node? Remove(string connectionId)
    {
        Node? node;
        lock (_lock)
        {
            if (!_nodes.Remove(connectionId, out node))
                return null;
        }
        _log.LogInformation("Node {Node} went away", node.Name);
        return node;
    }

    public Node? ByConnection(string connectionId)
    {
        lock (_lock)
            return _nodes.GetValueOrDefault(connectionId);
    }

    public Node? ByName(string name)
    {
        lock (_lock)
            return _nodes.Values.FirstOrDefault(n => n.Name == name);
    }

    public IReadOnlyList<Node> All()
    {
        lock (_lock)
            return _nodes.Values.ToList();
    }

    /// <summary>Has a node start a game. Throws when the node is gone, says no, or does not answer.</summary>
    public async Task StartAsync(string nodeName, NodeGame game, CancellationToken stop)
    {
        Node node = ByName(nodeName) ?? throw new InvalidOperationException($"Node {nodeName} is not connected.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(StartTimeout);
        string? error = await _hub.Clients.Client(node.ConnectionId).InvokeAsync<string?>(NodeMethods.StartGame, game, timeout.Token);
        if (error is not null)
            throw new InvalidOperationException($"Node {nodeName} did not start the game: {error}");
    }

    /// <summary>A player gives the match up in the lobby while his game is closed: the node tells its game server. With save, the
    /// player of a match alone against bots starts another one, and this one ends as saved.</summary>
    public async Task LeaveAsync(string nodeName, Guid matchId, int slot, bool save = false)
    {
        if (ByName(nodeName) is not Node node)
            return;
        try
        {
            await _hub.Clients.Client(node.ConnectionId).SendAsync(save && node.SavesOnLeave ? NodeMethods.SaveAndLeaveGame : NodeMethods.LeaveGame, matchId, slot);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // The node went away; the game waits for the player as for anyone who lost the connection.
        }
    }

    /// <summary>The orders of the spectator of a playback on a node, for its game server. IOException when they did not go.</summary>
    public async Task ControlPlaybackAsync(string nodeName, Guid matchId, string text)
    {
        if (ByName(nodeName) is not Node node)
            throw new IOException("the node of the playback is gone");
        try
        {
            await _hub.Clients.Client(node.ConnectionId).SendAsync(NodeMethods.PlaybackControl, matchId, text);
        }
        catch (InvalidOperationException exception)
        {
            throw new IOException(exception.Message, exception);
        }
    }

    /// <summary>A spectator watches the playback of a replay on a node: its game server plays it now.</summary>
    public async Task WatchedAsync(string nodeName, Guid matchId)
    {
        if (ByName(nodeName) is not Node node)
            return;
        try
        {
            await _hub.Clients.Client(node.ConnectionId).SendAsync(NodeMethods.WatchedGame, matchId);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // The node went away; the playback ends with it.
        }
    }

    public async Task StopAsync(string nodeName, Guid matchId)
    {
        if (ByName(nodeName) is not Node node)
            return;
        try
        {
            await _hub.Clients.Client(node.ConnectionId).SendAsync(NodeMethods.StopGame, matchId);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // The node went away; it hears of the game when it connects again.
        }
    }

    /// <summary>Asks a node for a tunnel to the game server of a game, and waits for its WebSocket. Null: the node did not come.</summary>
    public async Task<NodeTunnel?> OpenTunnelAsync(string nodeName, Guid matchId, CancellationToken stop)
    {
        if (ByName(nodeName) is not Node node)
            return null;
        Guid tunnelId = Guid.NewGuid();
        var pending = new PendingTunnel(node.Name, new TaskCompletionSource<WebSocket>(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        _tunnels[tunnelId] = pending;
        try
        {
            await _hub.Clients.Client(node.ConnectionId).SendAsync(NodeMethods.OpenTunnel, tunnelId, matchId, stop);
            Task arrived = await Task.WhenAny(pending.Socket.Task, Task.Delay(TunnelTimeout, stop));
            if (arrived != pending.Socket.Task)
            {
                _log.LogWarning("Node {Node} did not open the tunnel for game {Match}", node.Name, matchId);
                return null;
            }
            return new NodeTunnel(await pending.Socket.Task, pending.Done);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            _tunnels.TryRemove(tunnelId, out _);
            // A WebSocket of the node that comes after the player gave up is let go at once.
            if (!pending.Socket.Task.IsCompletedSuccessfully)
                pending.Done.TrySetResult();
        }
    }

    /// <summary>The WebSocket of a node for a tunnel the lobby asked for: it stays until the player's side ends.</summary>
    public async Task AcceptTunnelAsync(Guid tunnelId, HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (!_tunnels.TryGetValue(tunnelId, out PendingTunnel? pending))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        if (!pending.Socket.TrySetResult(socket))
            return;
        try
        {
            await pending.Done.Task.WaitAsync(context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>The broadcast of a game server on a node, over a WebSocket of the node, for the relay of the spectators.</summary>
    public static async Task AcceptBroadcastAsync(Guid matchId, HttpContext context, BroadcastRelay relay)
    {
        int refusal = relay.Refusal(matchId, context.Request.Headers[BroadcastRelay.TokenHeader].ToString());
        if (refusal != 0 || !context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = refusal != 0 ? refusal : StatusCodes.Status400BadRequest;
            return;
        }
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var pipe = new Pipe();
        Task fill = FillAsync(socket, pipe.Writer, stop.Token);
        await relay.ReceiveAsync(matchId, pipe.Reader, context.RequestAborted);
        await pipe.Reader.CompleteAsync();
        // The relay is done with the stream, also when the node still sends: then the connection breaks.
        if (socket.State == WebSocketState.Open)
            stop.Cancel();
        await fill;
        await Datagrams.CloseAsync(socket);
    }

    /// <summary>The messages of a WebSocket as one stream, as the request of a game server would bring it.</summary>
    private static async Task FillAsync(WebSocket socket, PipeWriter writer, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                Memory<byte> memory = writer.GetMemory(64 * 1024);
                ValueWebSocketReceiveResult result = await socket.ReceiveAsync(memory, stop);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;
                writer.Advance(result.Count);
                FlushResult flushed = await writer.FlushAsync(stop);
                if (flushed.IsCompleted)
                    break;
            }
            await writer.CompleteAsync();
        }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException or IOException)
        {
            // The relay reads the break as a game server that went away.
            await writer.CompleteAsync(new IOException("The broadcast of the node broke.", exception));
        }
    }
}

/// <summary>A game server on a node, as the reports of the node describe it.</summary>
public sealed class NodeProcess : IGameServerProcess
{
    private readonly NodeRegistry _nodes;

    public NodeProcess(NodeRegistry nodes, string node, Guid matchId, DateTime since)
    {
        _nodes = nodes;
        Node = node;
        MatchId = matchId;
        Since = since;
    }

    public string Node { get; }

    public Guid MatchId { get; }

    /// <summary>When the lobby began to wait for this game server: at its start, or at the start of the lobby.</summary>
    public DateTime Since { get; }

    public GameStatus? Status { get; set; }

    /// <summary>When the game server wrote its last status, as far as the reports of the node tell.</summary>
    public DateTime StatusWrittenAt { get; set; }

    public bool HasExited { get; set; }

    /// <summary>When its node went away, while it may come back; null while the node is there.</summary>
    public DateTime? NodeGoneAt { get; set; }


    public void Kill() => _ = _nodes.StopAsync(Node, MatchId);
}
