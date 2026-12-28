using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lobby.Tests;

/// <summary>A lobby that runs no game servers itself, only on its game nodes.</summary>
public sealed class NodeLobbyFactory : LobbyFactory
{
    public const string Key = "the-key-of-the-test-nodes";
    /// <summary>The key of the nodes of another owner.</summary>
    public const string OtherKey = "the-key-of-other-test-nodes";
    public const string Build = "v99";

    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Lobby:GameServer:Local", "false");
        // The key in a file, as run-lobby.sh gives it.
        string keyFile = Path.Combine(Root, "node-key");
        File.WriteAllText(keyFile, Key + "\n");
        builder.UseSetting("Lobby:NodeKeyFile", keyFile);
        builder.UseSetting("Lobby:NodeKeys:0", OtherKey);
        builder.UseSetting("Lobby:Build", Build);
    }
}

/// <summary>The connections of a node to the lobby in memory.</summary>
public sealed class TestNodeConnector : INodeConnector
{
    private readonly LobbyFactory _factory;

    public TestNodeConnector(LobbyFactory factory)
    {
        _factory = factory;
        Http = factory.CreateClient();
    }

    public HttpClient Http { get; }

    public HubConnection Hub(Uri url, string key) => new HubConnectionBuilder()
        .WithUrl(url, options =>
        {
            options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            options.Transports = HttpTransportType.LongPolling;
            options.Headers[NodeRoutes.KeyHeader] = key;
        })
        .WithAutomaticReconnect(new NodeConnector.Forever())
        .Build();

    public Task<WebSocket> ConnectAsync(Uri url, IReadOnlyDictionary<string, string> headers, CancellationToken stop)
    {
        var client = _factory.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            foreach ((string name, string value) in headers)
                request.Headers[name] = value;
        };
        return client.ConnectAsync(url, stop);
    }

    // The test server has no TLS port: the direct way goes where the usual one does.
    public Task<WebSocket> ConnectDirectAsync(Uri url, string certificate, IReadOnlyDictionary<string, string> headers, CancellationToken stop) =>
        ConnectAsync(url, headers, stop);
}

/// <summary>Game nodes: machines elsewhere that run the games of the lobby, with all their traffic through the lobby.</summary>
public sealed class NodeTests : IClassFixture<NodeLobbyFactory>, IDisposable
{
    private const byte Hello = 1;
    private const byte Keyframe = 2;
    private const byte Frame = 3;
    private const byte End = 5;

    private readonly NodeLobbyFactory _factory;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lobby-tests", "node-" + Guid.NewGuid().ToString("N"));

    public NodeTests(NodeLobbyFactory factory)
    {
        _factory = factory;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string NodeGameDirectory => Path.Combine(_root, "game");

    private NodeAgent Agent(FakeLauncher launcher, string name, int firstPort, string build = NodeLobbyFactory.Build, double drainExitMinutes = 0,
        IHostApplicationLifetime? lifetime = null, string drainFile = "", Dictionary<string, string>? settings = null, string releases = "",
        Func<string, IGameServerLauncher>? releaseLaunchers = null)
    {
        // The key in a file, as run-node.sh gives it.
        Directory.CreateDirectory(_root);
        string keyFile = Path.Combine(_root, "node-key");
        File.WriteAllText(keyFile, NodeLobbyFactory.Key + "\n");
        var node = new NodeOptions
        {
            LobbyUrl = _factory.Server.BaseAddress.ToString(),
            KeyFile = keyFile,
            Name = name,
            Country = "nl",
            MaxGames = 1,
            FirstPort = firstPort,
            LastPort = firstPort + 9,
            RelayPort = 5191,
            DrainExitMinutes = drainExitMinutes,
            DrainFile = drainFile,
            ReleasesDirectory = releases,
        };
        var lobby = new LobbyOptions
        {
            Build = build,
            GameServer = new GameServerOptions { GameDirectory = NodeGameDirectory, MatchesDirectory = Path.Combine(_root, "matches"),
                Settings = settings ?? new() },
        };
        return new NodeAgent(Options.Create(node), Options.Create(lobby), launcher, new TestNodeConnector(_factory), NullLogger<NodeAgent>.Instance,
            lifetime: lifetime, releaseLaunchers: releaseLaunchers);
    }

    /// <summary>The service of a node, as far as the node stops it.</summary>
    private sealed class TestLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public bool StopRequested { get; private set; }
        public void StopApplication() => StopRequested = true;
    }

    // The color of a node that a deploy replaced, of the lobby's game server (a kit that changed the lobby alone): its drain
    // file has it take no new game, and once it has none it stops by itself.
    [Fact]
    public async Task ANodeWhoseDrainFileIsThereTakesNoNewGameAndStopsWhenItHasNone()
    {
        NodeRegistry registry = _factory.Services.GetRequiredService<NodeRegistry>();
        var lifetime = new TestLifetime();
        Directory.CreateDirectory(_root);
        string drain = Path.Combine(_root, "drain-blue");
        NodeAgent agent = Agent(new FakeLauncher(), "asked-blue", 38460, drainExitMinutes: 0.02, lifetime: lifetime, drainFile: drain);
        await agent.StartAsync(CancellationToken.None);
        try
        {
            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (registry.ByName("asked-blue") is not { Current: true })
            {
                Assert.True(DateTime.UtcNow < until, "The node did not connect.");
                await Task.Delay(100);
            }
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.False(agent.ExecuteTask!.IsCompleted);
            File.WriteAllText(drain, "");
            while (registry.ByName("asked-blue") is { Current: true })
            {
                Assert.True(DateTime.UtcNow < until, "The lobby still gives new games to the node that drains.");
                await Task.Delay(100);
            }
            while (!agent.ExecuteTask!.IsCompleted)
            {
                Assert.True(DateTime.UtcNow < until, "The node that drains did not stop when it had no game.");
                await Task.Delay(100);
            }
            Assert.True(lifetime.StopRequested);
        }
        finally
        {
            await agent.StopAsync(CancellationToken.None);
        }
    }

    // The color of a node that a deploy replaced (run-node.sh NODE_COLOR): once the lobby runs another game server and the
    // node has no game left, it stops by itself after its drain time, and its service stays stopped. A node of the lobby's
    // game server takes games and stays, with the same drain time.
    [Fact]
    public async Task ANodeOfAnotherBuildWithNoGameLeftStopsAfterItsDrainTime()
    {
        NodeRegistry registry = _factory.Services.GetRequiredService<NodeRegistry>();
        var oldLifetime = new TestLifetime();
        var currentLifetime = new TestLifetime();
        NodeAgent old = Agent(new FakeLauncher(), "drains-blue", 38420, build: "v98", drainExitMinutes: 0.02, lifetime: oldLifetime);
        NodeAgent current = Agent(new FakeLauncher(), "drains-green", 38440, drainExitMinutes: 0.02, lifetime: currentLifetime);
        await old.StartAsync(CancellationToken.None);
        await current.StartAsync(CancellationToken.None);
        try
        {
            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (!old.ExecuteTask!.IsCompleted)
            {
                Assert.True(DateTime.UtcNow < until, "The node of another build did not stop after its drain time.");
                await Task.Delay(100);
            }
            Assert.True(oldLifetime.StopRequested);
            while (registry.ByName("drains-blue") is not null)
            {
                Assert.True(DateTime.UtcNow < until, "The lobby still has the node that stopped.");
                await Task.Delay(100);
            }
            Assert.False(current.ExecuteTask!.IsCompleted);
            Assert.False(currentLifetime.StopRequested);
            Assert.NotNull(registry.ByName("drains-green"));
        }
        finally
        {
            await old.StopAsync(CancellationToken.None);
            await current.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task AGameRunsOnANodeWithItsTunnelsBroadcastAndStatusThroughTheLobby()
    {
        AuthResponse host = await _factory.RegisterAsync("NodeHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        LobbyState state = await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        // No node yet, and the lobby runs no game servers itself: the players see that the servers are full.
        Assert.True(state.Servers!.Full);
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("On a node", LobbyFactory.CustomMapId, "local", null, new RoomSettings()));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<int>(LobbyMethods.SetMapProgress, 100);
        HubException busy = await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync<Guid>(LobbyMethods.StartGame));
        Assert.Contains("no_server", busy.Message);

        // A node connects, and there is room for a game.
        TaskCompletionSource<ServerCapacity> free = Wait.On<ServerCapacity>(hub, nameof(ILobbyClient.ServersChanged), c => !c.Full);
        var launcher = new FakeLauncher();
        NodeAgent agent = Agent(launcher, "home-pc", 38300);
        await agent.StartAsync(CancellationToken.None);
        try
        {
            Assert.Equal(new ServerCapacity(1, 1), await Wait.ForAsync(free));

            // The owner of the node left a scenario for the next game.
            string matches = Path.Combine(_root, "matches");
            Directory.CreateDirectory(matches);
            await File.WriteAllTextAsync(Path.Combine(matches, NodeAgent.NextGameScenario), "money 1000\n");

            TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
            TaskCompletionSource<ServerCapacity> full = Wait.On<ServerCapacity>(hub, nameof(ILobbyClient.ServersChanged), c => c.Full);
            Guid matchId = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
            GameTicket game = await Wait.ForAsync(ticket);
            Assert.True(game.Tunnel);
            await Wait.ForAsync(full);

            // The node gave the game server its own port, status file and broadcast, and took the custom map from the lobby.
            (string configPath, string directory) = launcher.Launches.Single();
            string config = await File.ReadAllTextAsync(configPath);
            int port = int.Parse(Line(config, "port="));
            Assert.InRange(port, 38300, 38309);
            Assert.Equal("127.0.0.1", Line(config, "bindAddress="));
            Assert.Equal("1", Line(config, "replay="));
            Assert.Equal(Path.Combine(directory, "server.status.json"), Line(config, "statusFile="));
            // The game took the scenario, and the next one will not.
            Assert.Equal("money 1000\n", await File.ReadAllTextAsync(Line(config, "scenario=")));
            Assert.False(File.Exists(Path.Combine(matches, NodeAgent.NextGameScenario)));
            Assert.Equal($"http://127.0.0.1:5191/relay/{matchId:N}", Line(config, "broadcast="));
            Assert.Contains($"slot0={game.Token}", config);
            Assert.Equal(LobbyFactory.CustomMapBytes,
                await File.ReadAllBytesAsync(Path.Combine(NodeGameDirectory, "Maps", LobbyFactory.CustomMapFolder, LobbyFactory.CustomMapFolder + ".map")));

            // The site sees the game and the node by its country, not by its name.
            string json = await _factory.CreateClient().GetStringAsync(LobbyRoutes.Status);
            Assert.DoesNotContain("home-pc", json);
            ServiceStatus status = JsonSerializer.Deserialize<ServiceStatus>(json, JsonSerializerOptions.Web)!;
            Assert.Equal((1, 1, 1, 0), (status.Games, status.Playing, status.MaxGames, status.FreeGames));
            Assert.True(status.Online >= 1);
            Assert.Equal(new CountryServers("NL", 1, 1, 1), status.Servers.Single());

            // The status file of the game server reaches the lobby through the node.
            TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.Id == matchId && m.State == MatchState.Running);
            await WriteStatusAsync(directory, "{\"state\":\"running\",\"logicFrame\":30,\"gameOver\":false,\"slots\":[{\"slot\":0,\"connected\":true,\"inGame\":true}]}");
            await Wait.ForAsync(running);

            // The tunnel of a player goes through the lobby and the node to the UDP port of the game server.
            using (var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, port)))
            {
                using WebSocket socket = await _factory.Server.CreateWebSocketClient()
                    .ConnectAsync(new Uri(_factory.Server.BaseAddress, LobbyRoutes.GameTunnelUrl(game.MatchId, game.Token)), CancellationToken.None);
                byte[] hello = { 1, 2, 3, 250 };
                await socket.SendAsync(hello, WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                UdpReceiveResult received = await server.ReceiveAsync(timeout.Token);
                Assert.Equal(hello, received.Buffer);
                byte[] answer = Enumerable.Range(0, 3000).Select(i => (byte)i).ToArray();
                await server.SendAsync(answer, received.RemoteEndPoint, timeout.Token);
                var buffer = new byte[Datagrams.MaxDatagram];
                Assert.Equal(answer.Length, await Datagrams.ReceiveAsync(socket, buffer, timeout.Token));
                Assert.Equal(answer, buffer[..answer.Length]);

                // A second tunnel opens while the first lasts, as for the second player of a game.
                using WebSocket second = await _factory.Server.CreateWebSocketClient()
                    .ConnectAsync(new Uri(_factory.Server.BaseAddress, LobbyRoutes.GameTunnelUrl(game.MatchId, game.Token)), timeout.Token);
                byte[] secondHello = { 4, 5, 6 };
                await second.SendAsync(secondHello, WebSocketMessageType.Binary, endOfMessage: true, timeout.Token);
                Assert.Equal(secondHello, (await server.ReceiveAsync(timeout.Token)).Buffer);
            }

            // The broadcast of the game server goes through the node to the relay of the lobby, and on to a spectator.
            AuthResponse watcher = await _factory.RegisterAsync("NodeWatcher");
            GameTicket watch;
            await using (HubConnection watcherHub = await _factory.ConnectAsync(watcher.Token))
                watch = await watcherHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId);
            var body = new Pipe();
            var upload = new DefaultHttpContext();
            upload.Request.Method = "POST";
            upload.Request.Headers[BroadcastRelay.TokenHeader] = Line(config, "broadcastToken=");
            upload.Request.Body = body.Reader.AsStream();
            Task relaying = agent.RelayAsync(matchId, upload);
            await body.Writer.WriteAsync(Concat(Record(Hello, 1, 30, 0), Record(Keyframe, 1), Record(Frame, 2), Record(End, 1)));
            await body.Writer.CompleteAsync();
            await relaying;
            Assert.Equal(StatusCodes.Status200OK, upload.Response.StatusCode);
            List<(byte Kind, int First)> watched = await WatchAsync(watch.RelayPath, watch.Token);
            Assert.Equal(new[] { (Keyframe, 1), (Frame, 2), (End, 1) }, watched.Where(r => r.Kind is Keyframe or Frame or End));

            // The game ends on the node, and the lobby has the result.
            TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
            TaskCompletionSource<ServerCapacity> freeAgain = Wait.On<ServerCapacity>(hub, nameof(ILobbyClient.ServersChanged), c => !c.Full);
            await WriteStatusAsync(directory,
                "{\"state\":\"finished\",\"logicFrame\":900,\"gameOver\":true,\"slots\":[{\"slot\":0,\"victorious\":true},{\"slot\":1,\"defeated\":true}]}");
            MatchResult result = await Wait.ForAsync(ended);
            Assert.Equal(MatchState.Finished, result.State);
            Assert.True(result.Players.Single(p => p.Login == "NodeHost").Won);
            // The ended game holds its place on the node until its server is gone, as when its players leave.
            Assert.False(freeAgain.Task.IsCompleted);
            launcher.Processes.Single().HasExited = true;
            await Wait.ForAsync(freeAgain);
        }
        finally
        {
            TaskCompletionSource<ServerCapacity> gone = Wait.On<ServerCapacity>(hub, nameof(ILobbyClient.ServersChanged), c => c.Servers == 0);
            await agent.StopAsync(CancellationToken.None);
            // The node went away: no servers again.
            await Wait.ForAsync(gone);
        }
    }

    // The lobby looks at its game servers once a second and tells everybody of a change. One who read the lobby between two
    // looks, as a node went and another came, gets the room of the next look, though it is what the others were told last.
    [Fact]
    public async Task APlayerWhoReadsTheLobbyWhileItsNodesChangeGetsTheRoomThatComesAfter()
    {
        NodeRegistry registry = _factory.Services.GetRequiredService<NodeRegistry>();
        AuthResponse player = await _factory.RegisterAsync("NodeChanges");
        await using HubConnection hub = await _factory.ConnectAsync(player.Token);
        Assert.Equal(0, (await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Servers!.Servers);
        TaskCompletionSource<ServerCapacity> first = Wait.On<ServerCapacity>(hub, nameof(ILobbyClient.ServersChanged), c => c.Servers == 1);
        NodeAgent goes = Agent(new FakeLauncher(), "goes-first", 38470);
        NodeAgent? comes = null;
        await goes.StartAsync(CancellationToken.None);
        try
        {
            Assert.Equal(new ServerCapacity(1, 1), await Wait.ForAsync(first));

            // Right after a look: the node goes, the player reads the lobby, another node comes, all before the next look.
            await goes.StopAsync(CancellationToken.None);
            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (registry.ByName("goes-first") is not null)
            {
                Assert.True(DateTime.UtcNow < until, "The lobby still has the node that went.");
                await Task.Delay(10);
            }
            TaskCompletionSource<ServerCapacity> free = Wait.On<ServerCapacity>(hub, nameof(ILobbyClient.ServersChanged), c => !c.Full);
            Assert.True((await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Servers!.Full);
            comes = Agent(new FakeLauncher(), "comes-next", 38480);
            await comes.StartAsync(CancellationToken.None);
            Assert.Equal(new ServerCapacity(1, 1), await Wait.ForAsync(free));
        }
        finally
        {
            TaskCompletionSource<ServerCapacity> gone = Wait.On<ServerCapacity>(hub, nameof(ILobbyClient.ServersChanged), c => c.Servers == 0);
            await goes.StopAsync(CancellationToken.None);
            if (comes is not null)
            {
                await comes.StopAsync(CancellationToken.None);
                await Wait.ForAsync(gone);
            }
        }
    }

    // The replay of a game goes to the lobby once the node lets the game go and its game server is gone, with the status of
    // its end, which tells how long a cut replay ran; the list of the site has it then, on the lobby's map.
    [Fact]
    public async Task ANodeSendsTheReplayOfAGameItLetsGoToTheLobby()
    {
        var launcher = new FakeLauncher();
        NodeAgent agent = Agent(launcher, "replay-pc", 38350);
        Guid matchId = Guid.NewGuid();
        Assert.Null(await agent.StartGameAsync(new NodeGame(matchId, "gameOptions=" + TestReplays.Options() + "\n", null)));
        (_, string directory) = launcher.Launches.Single();
        byte[] replay = TestReplays.Make(TestReplays.Options(), frames: 0, end: 0);
        await File.WriteAllBytesAsync(Path.Combine(directory, ReplayFolder.ReplayFile), replay);
        // The keys of the replay beside it, and what a save that was stopped left.
        string keys = Path.Combine(directory, ReplayFolder.KeysFolder);
        Directory.CreateDirectory(keys);
        await File.WriteAllBytesAsync(Path.Combine(keys, "0000000900-0000000120.key"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(keys, "0000001800-0000000240.key"), [4, 5]);
        await File.WriteAllBytesAsync(Path.Combine(keys, "0000002700-0000000360.key.part"), [6]);
        await WriteStatusAsync(directory,
            "{\"state\":\"finished\",\"logicFrame\":2700,\"logicFramesPerSecond\":30,\"gameOver\":true,\"players\":[{\"slot\":0,\"victorious\":true},{\"slot\":1,\"defeated\":true}]}");

        agent.Forget(matchId);
        Assert.True(launcher.Processes.Single().Killed);
        ReplayInfo? sent = null;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (sent is null && waited.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(100);
            sent = (await _factory.CreateClient().GetFromJsonAsync<ReplayPage>(LobbyRoutes.Replays + "?limit=100"))!.Replays.FirstOrDefault(r => r.MatchId == matchId);
        }
        Assert.NotNull(sent);
        Assert.Equal((90, "alpine-assault", "Alpine Assault", false), (sent.Seconds, sent.MapId, sent.MapName, sent.Complete));
        Assert.Equal(new[] { "won", "lost" }, sent.Players.Select(p => p.Result));
        Assert.Equal(replay, await _factory.CreateClient().GetByteArrayAsync(LobbyRoutes.ReplayFileUrl(matchId)));
        // The keys follow it, and go from the node once the lobby has them.
        DateTime by = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (Directory.Exists(keys))
        {
            Assert.True(DateTime.UtcNow < by, "The keys of the replay did not go to the lobby.");
            await Task.Delay(50);
        }
        ReplayStore store = _factory.Services.GetRequiredService<ReplayStore>();
        Assert.Equal(["0000000900-0000000120.key", "0000001800-0000000240.key"], store.KeysOf(matchId));
        Assert.Equal([4, 5], await File.ReadAllBytesAsync(store.KeyPathOf(matchId, "0000001800-0000000240.key")!));
    }

    // WATCH of a replay: a node of its build fetches it with its notes, its game server stands at the start until the relay
    // has the spectator, then plays; the spectator gets the results at the end, and nothing of it counts as a match.
    [Fact]
    public async Task AReplayPlaysOnANodeOfItsBuildForItsSpectator()
    {
        Guid replayId = Guid.NewGuid();
        // Played with the data of the game as the lobby has it.
        string checksum = _factory.Services.GetRequiredService<GameCatalog>().Default.DataChecksum;
        byte[] replay = TestReplays.Make(TestReplays.Options(), frames: 2700, end: 1_766_000_090,
            dataChecksum: checksum.Length == 8 ? uint.Parse(checksum, System.Globalization.NumberStyles.HexNumber) : 0x5678,
            start: (int)DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds());
        string notes = TestReplays.Notes(NodeLobbyFactory.Build);
        using (var upload = new HttpRequestMessage(HttpMethod.Post, NodeRoutes.ReplayUrl(replayId))
            { Content = TestReplays.Form(replay, notes: notes, build: "") })
        {
            upload.Headers.Add(NodeRoutes.KeyHeader, NodeLobbyFactory.Key);
            Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient().SendAsync(upload)).StatusCode);
        }
        ReplayStore store = _factory.Services.GetRequiredService<ReplayStore>();
        foreach (string name in new[] { "0000000900-0000000120.key", "0000001800-0000000240.key" })
            Assert.True(await store.SaveKeyAsync(replayId, name, new MemoryStream(Encoding.UTF8.GetBytes(name)), CancellationToken.None));
        // Its notes name the build that played it; until a node of that build comes, nobody can watch it.
        async Task<bool> CanWatchAsync() => (await _factory.CreateClient().GetFromJsonAsync<ReplayPage>(LobbyRoutes.Replays + "?limit=100"))!
            .Replays.Single(r => r.MatchId == replayId).CanWatch;
        Assert.False(await CanWatchAsync());

        AuthResponse viewer = await _factory.RegisterAsync("ReplayViewer");
        await using HubConnection hub = await _factory.ConnectAsync(viewer.Token);
        var launcher = new FakeLauncher();
        NodeAgent agent = Agent(launcher, "replay-node", 38360);
        await agent.StartAsync(CancellationToken.None);
        try
        {
            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (!await CanWatchAsync())
            {
                Assert.True(DateTime.UtcNow < until, "The replay did not become one to watch once a node of its build came.");
                await Task.Delay(100);
            }

            GameTicket ticket = await hub.InvokeAsync<GameTicket>(LobbyMethods.WatchReplay, replayId);
            Assert.True(ticket.Spectator);
            Assert.Equal((2, 0), (ticket.Slot, ticket.SpectatorDelaySeconds));
            Assert.Contains("HReplayViewer,", ticket.GameOptions);
            Assert.StartsWith($"/relay/{ticket.MatchId:N}/watch/", ticket.RelayPath);

            // The node has the replay and its notes, and plays them with the settings of the notes, after its own; no players.
            (string configPath, string directory) = launcher.Launches.Single();
            string config = await File.ReadAllTextAsync(configPath);
            string played = Path.Combine(directory, NodeAgent.PlayedReplayFile);
            Assert.Equal(played, Line(config, "playReplay="));
            Assert.Equal(replay, await File.ReadAllBytesAsync(played));
            Assert.Equal(notes, await File.ReadAllTextAsync(played + ".notes"));
            Assert.EndsWith("logicFramesPerSecond=30\npathSearch=fast\ndeterministic=0\n", config);
            Assert.Equal("0", Line(config, "spectatorDelaySeconds="));
            Assert.DoesNotContain(config.Split('\n'), l => l.StartsWith("slot", StringComparison.Ordinal));

            // The keys of the replay come beside it, whole.
            string keys = played + ReplayKeys.FolderSuffix;
            until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (ReplayKeys.NamesIn(keys).Count < 2)
            {
                Assert.True(DateTime.UtcNow < until, "The keys of the replay did not come to the playback.");
                await Task.Delay(50);
            }
            Assert.Equal("0000001800-0000000240.key", await File.ReadAllTextAsync(Path.Combine(keys, "0000001800-0000000240.key")));

            // The playback is no match of the lists, and stands until its spectator watches.
            LobbyState state = await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
            Assert.DoesNotContain(state.Matches, m => m.Id == ticket.MatchId);
            string watched = Path.Combine(directory, MatchManager.WatchedFile);
            await WriteStatusAsync(directory, "{\"state\":\"waiting\",\"logicFrame\":1,\"gameOver\":false,\"slots\":[]}");
            await Task.Delay(1500);
            Assert.False(File.Exists(watched));

            // The broadcast of the playback goes to the relay; the spectator watches, and the game server plays.
            var body = new Pipe();
            var broadcast = new DefaultHttpContext();
            broadcast.Request.Method = "POST";
            broadcast.Request.Headers[BroadcastRelay.TokenHeader] = Line(config, "broadcastToken=");
            broadcast.Request.Body = body.Reader.AsStream();
            Task relaying = agent.RelayAsync(ticket.MatchId, broadcast);
            await body.Writer.WriteAsync(Concat(Record(Hello, 1, 30, 0), Record(Keyframe, 1)));
            Task<List<(byte Kind, int First)>> watching = WatchAsync(ticket.RelayPath, ticket.Token);
            until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (!File.Exists(watched))
            {
                Assert.True(DateTime.UtcNow < until, "The game server of the playback was not told that its spectator watches.");
                await Task.Delay(100);
            }

            // The spectator pauses it, plays it faster and goes to a moment of it, with the ticket of its relay: the node writes
            // the whole state for the game server each time, a new seek counting one more.
            string controlPath = ticket.RelayPath.Replace("/watch/", "/control/");
            async Task<HttpStatusCode> OrderAsync(string query, string? token)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, controlPath + query);
                if (token is not null)
                    request.Headers.Add(BroadcastRelay.TicketHeader, token);
                return (await _factory.CreateClient().SendAsync(request)).StatusCode;
            }
            string control = Path.Combine(directory, MatchManager.ControlFile);
            async Task ControlIsAsync(string expected)
            {
                DateTime by = DateTime.UtcNow + TimeSpan.FromSeconds(10);
                while (!File.Exists(control) || await File.ReadAllTextAsync(control) != expected)
                {
                    Assert.True(DateTime.UtcNow < by, $"The node did not write \"{expected}\" for the game server.");
                    await Task.Delay(50);
                }
            }
            Assert.Equal(HttpStatusCode.NoContent, await OrderAsync("?paused=1&speed=4", ticket.Token));
            await ControlIsAsync("paused 1\nspeed 4\nseek 0 0\n");
            Assert.Equal(HttpStatusCode.NoContent, await OrderAsync("?paused=0&speed=4&seek=900", ticket.Token));
            await ControlIsAsync("paused 0\nspeed 4\nseek 900 1\n");
            Assert.Equal(HttpStatusCode.NoContent, await OrderAsync("?paused=0&speed=2&seek=900", ticket.Token));
            await ControlIsAsync("paused 0\nspeed 2\nseek 900 2\n");
            // Another ticket, a speed it has not and an order without its state change nothing.
            Assert.Equal(HttpStatusCode.Forbidden, await OrderAsync("?paused=1&speed=1", "0123456789ABCDEF"));
            Assert.Equal(HttpStatusCode.Forbidden, await OrderAsync("?paused=1&speed=1", null));
            Assert.Equal(HttpStatusCode.BadRequest, await OrderAsync("?paused=1&speed=3", ticket.Token));
            Assert.Equal(HttpStatusCode.BadRequest, await OrderAsync("?speed=1", ticket.Token));
            Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateClient().GetAsync($"/relay/{Guid.NewGuid():N}/control/{viewer.User.Id:N}?paused=0&speed=1")).StatusCode);
            await Task.Delay(300);
            Assert.Equal("paused 0\nspeed 2\nseek 900 2\n", await File.ReadAllTextAsync(control));

            // A playback that goes back stands at the end of the game, and ends only with its game server or its spectator.
            TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
            await WriteStatusAsync(directory, "{\"state\":\"running\",\"logicFrame\":2700,\"gameOver\":true,\"slots\":[],"
                + "\"playback\":{\"frame\":2700,\"length\":2700,\"speed\":1,\"paused\":false,\"ended\":true,\"seeking\":false,\"back\":true}}");
            await Task.Delay(2500);
            Assert.False(ended.Task.IsCompleted);

            // The replay ends: the spectator sees its end and gets the results it played.
            await WriteStatusAsync(directory, "{\"state\":\"finished\",\"logicFrame\":2700,\"gameOver\":true,\"slots\":[],"
                + "\"players\":[{\"slot\":0,\"victorious\":true,\"score\":500},{\"slot\":1,\"defeated\":true,\"score\":20}]}");
            MatchResult result = await Wait.ForAsync(ended);
            Assert.Equal((ticket.MatchId, MatchState.Finished, true, false), (result.MatchId, result.State, result.Watched, result.Rated));
            Assert.Equal(new[] { (TestReplays.HostLogin, true), ("", false) }, result.Players.Select(p => (p.Login, p.Won)));
            await body.Writer.WriteAsync(Record(End, 1));
            await body.Writer.CompleteAsync();
            await relaying;
            Assert.Contains((Keyframe, 1), await watching);

            // The node sends no replay of a playback when it lets it go, and the keys that came for it go; the lobby keeps its own.
            agent.Forget(ticket.MatchId);
            await Task.Delay(500);
            Assert.False(Directory.Exists(keys));
            Assert.Equal(2, store.KeysOf(replayId)!.Count);
            Assert.DoesNotContain((await _factory.CreateClient().GetFromJsonAsync<ReplayPage>(LobbyRoutes.Replays + "?limit=100"))!.Replays,
                r => r.MatchId == ticket.MatchId);
            using IServiceScope scope = _factory.Services.CreateScope();
            Assert.False(await scope.ServiceProvider.GetRequiredService<LobbyDb>().Matches.AnyAsync(m => m.Id == ticket.MatchId));
        }
        finally
        {
            await agent.StopAsync(CancellationToken.None);
        }
    }

    // A replay of an older build plays on the game server of the release of that build that the node keeps beside its own
    // (node-release.sh), which the node names in its hello; the lobby says which builds its replays need.
    [Fact]
    public async Task AReplayOfAnOlderBuildPlaysOnTheGameServerOfItsRelease()
    {
        const string old = "0a1b2c3d";
        string releases = Path.Combine(_root, "releases");
        string release = Path.Combine(releases, "commanders-online-server-beta-v10-" + old);
        Directory.CreateDirectory(Path.Combine(release, "game"));
        File.WriteAllText(Path.Combine(release, "VERSION.txt"), $"Commanders Online server kit v10\nGame server: commit {old}, 2026-12-01\n");
        File.WriteAllText(Path.Combine(release, "game", "run-game-server.sh"), "");
        // Neither a release on its way nor a folder without a game server counts.
        Directory.CreateDirectory(Path.Combine(releases, ".commanders-online-server-beta-v11-1b2c3d4e.part", "game"));
        Directory.CreateDirectory(Path.Combine(releases, "notes"));

        Guid replayId = Guid.NewGuid();
        using (var upload = new HttpRequestMessage(HttpMethod.Post, NodeRoutes.ReplayUrl(replayId))
            { Content = TestReplays.Form(TestReplays.Make(TestReplays.Options(), frames: 900, end: 1_766_000_030,
                start: (int)DateTimeOffset.UtcNow.AddDays(-3).ToUnixTimeSeconds()), notes: TestReplays.Notes(old)) })
        {
            upload.Headers.Add(NodeRoutes.KeyHeader, NodeLobbyFactory.Key);
            Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient().SendAsync(upload)).StatusCode);
        }
        using (var builds = new HttpRequestMessage(HttpMethod.Get, NodeRoutes.ReplayBuilds))
        {
            builds.Headers.Add(NodeRoutes.KeyHeader, NodeLobbyFactory.Key);
            Assert.Contains(old, (await (await _factory.CreateClient().SendAsync(builds)).Content.ReadAsStringAsync()).Split('\n'));
        }

        var launcher = new FakeLauncher();
        var olds = new FakeLauncher();
        var commands = new List<string>();
        NodeAgent agent = Agent(launcher, "release-node", 38370, releases: releases, releaseLaunchers: command =>
        {
            lock (commands)
                commands.Add(command);
            return olds;
        });
        Assert.Equal(new[] { old }, agent.ReleaseCommands().Keys);
        // A build the node has no release of does not play there.
        Assert.Contains("no release", await agent.StartGameAsync(new NodeGame(Guid.NewGuid(), "gameOptions=" + TestReplays.Options() + "\n", null,
            Replay: replayId, Build: "9f8e7d6c")) ?? "");
        AuthResponse viewer = await _factory.RegisterAsync("OldReplayViewer");
        await using HubConnection hub = await _factory.ConnectAsync(viewer.Token);
        await agent.StartAsync(CancellationToken.None);
        try
        {
            NodeRegistry registry = _factory.Services.GetRequiredService<NodeRegistry>();
            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (registry.ByName("release-node") is not NodeRegistry.Node node || node.ReplayBuilds?.Contains(old) != true)
            {
                Assert.True(DateTime.UtcNow < until, "The node did not name the build of its older release.");
                await Task.Delay(100);
            }
            Assert.True((await _factory.CreateClient().GetFromJsonAsync<ReplayPage>(LobbyRoutes.Replays + "?limit=100"))!
                .Replays.Single(r => r.MatchId == replayId).CanWatch);

            GameTicket ticket = await hub.InvokeAsync<GameTicket>(LobbyMethods.WatchReplay, replayId);
            Assert.Equal(new[] { Path.Combine(release, "game", "run-game-server.sh") }, commands);
            (string configPath, string directory) = olds.Launches.Single();
            Assert.Empty(launcher.Launches);
            Assert.Equal(Path.Combine(directory, NodeAgent.PlayedReplayFile), Line(await File.ReadAllTextAsync(configPath), "playReplay="));
            Assert.Equal(old, ticket.Build);
        }
        finally
        {
            await agent.StopAsync(CancellationToken.None);
        }
    }

    // A name that another node holds may come free: the node tries again within seconds, not after the minute of a node
    // refused for good.
    [Fact]
    public async Task ANodeRefusedForANameThatAnotherNodeHoldsTriesAgainSoon()
    {
        NodeRegistry registry = _factory.Services.GetRequiredService<NodeRegistry>();
        HubConnection holder = new TestNodeConnector(_factory).Hub(new Uri(_factory.Server.BaseAddress, NodeRoutes.Hub), NodeLobbyFactory.OtherKey);
        await holder.StartAsync();
        NodeWelcome welcome = await holder.InvokeAsync<NodeWelcome>(NodeMethods.Hello, new NodeHello("taken", "", 1, NodeLobbyFactory.Build, Array.Empty<Guid>()));
        Assert.Null(welcome.Refused);
        string holderId = registry.ByName("taken")!.ConnectionId;
        NodeAgent agent = Agent(new FakeLauncher(), "taken", 38400);
        await agent.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.Equal(holderId, registry.ByName("taken")?.ConnectionId);
            await holder.DisposeAsync();
            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (registry.ByName("taken") is not NodeRegistry.Node node || node.ConnectionId == holderId)
            {
                Assert.True(DateTime.UtcNow < until, "The node did not try again soon after the name came free.");
                await Task.Delay(100);
            }
        }
        finally
        {
            await agent.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task TheNodeTakesOnlyTheLinesOfTheLobbyFromItsConfig()
    {
        var launcher = new FakeLauncher();
        NodeAgent agent = Agent(launcher, "strict-node", 38310);
        const string options = "US=0;M=00maps/tournament tundra;MC=0;MS=1;SD=1;C=100;SR=0;SC=10000;O=N;S=X:;";

        // Lines that the lobby does not write, as a port or a status file of its own, are left out; the node writes its own.
        var matchId = Guid.NewGuid();
        Assert.Null(await agent.StartGameAsync(new NodeGame(matchId,
            $"gameOptions={options}\r\nslot0=AB12\nlogicFramesPerSecond=30\nport=1\n statusFile=/tmp/elsewhere\nbroadcast=http://example.com/\nbindAddress=0.0.0.0\n", null)));
        string[] lines = (await File.ReadAllTextAsync(launcher.Launches.Single().Config)).Split('\n');
        Assert.Contains("gameOptions=" + options, lines);
        Assert.Contains("slot0=AB12", lines);
        Assert.Contains("logicFramesPerSecond=30", lines);
        Assert.Single(lines, l => l.TrimStart().StartsWith("port=", StringComparison.Ordinal));
        Assert.Single(lines, l => l.TrimStart().StartsWith("statusFile=", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("example.com") || l.Contains("0.0.0.0") || l.Contains('\r'));
        agent.Forget(matchId);

        // A control character, a map outside a folder of its own under Maps, or another map than the custom one: no game at all.
        var custom = new MapInfo("custom", "Custom", 2, "Custom Map", new[] { new MapFileInfo("Custom Map.map", 1, "00") });
        foreach ((string config, MapInfo? map) in new[]
        {
            ($"gameOptions={options}\rport=1\n", null),
            ("gameOptions=US=0;M=00maps/../../../etc;MC=0;\n", null),
            ("gameOptions=US=0;M=00/etc/passwd;MC=0;\n", null),
            ("gameOptions=US=0;M=00maps/a/b;MC=0;\n", null),
            ("gameOptions=US=0;M=00maps/other map;MC=0;\n", custom),
        })
            Assert.NotNull(await agent.StartGameAsync(new NodeGame(Guid.NewGuid(), config, map)));
        Assert.Single(launcher.Launches);
    }

    // The owner of a node chooses settings of its game servers, as the classic paths of before: they go into
    // the config of each game after the lobby's lines, but for keys that the lobby or the node write themselves.
    [Fact]
    public async Task TheNodeAddsItsOwnSettingsToTheConfigOfItsGames()
    {
        var launcher = new FakeLauncher();
        NodeAgent agent = Agent(launcher, "settings-node", 38330, settings: new Dictionary<string, string>
        {
            ["pathSearch"] = "classic", ["pathFollow"] = "exact", ["groupSpots"] = "point", ["port"] = "1", ["bad key"] = "x",
        });
        var matchId = Guid.NewGuid();
        Assert.Null(await agent.StartGameAsync(new NodeGame(matchId,
            "gameOptions=US=0;M=00maps/tournament tundra;MC=0;MS=1;SD=1;C=100;SR=0;SC=10000;O=N;S=X:;\nslot0=AB12\npathSearch=fast\n", null)));
        string[] lines = (await File.ReadAllTextAsync(launcher.Launches.Single().Config)).Split('\n');
        Assert.Contains("pathSearch=classic", lines);
        Assert.Contains("pathFollow=exact", lines);
        Assert.Contains("groupSpots=point", lines);
        Assert.DoesNotContain("pathSearch=fast", lines);
        Assert.Single(lines, l => l.StartsWith("port=", StringComparison.Ordinal));
        Assert.DoesNotContain("port=1", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("bad key", StringComparison.Ordinal));
        agent.Forget(matchId);
    }

    private static async Task WriteStatusAsync(string directory, string json)
    {
        string path = Path.Combine(directory, "server.status.json");
        await File.WriteAllTextAsync(path + ".tmp", json);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>The records a spectator gets, by kind and first byte of the body, until the end.</summary>
    private async Task<List<(byte Kind, int First)>> WatchAsync(string path, string ticket)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(BroadcastRelay.TicketHeader, ticket);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using HttpResponseMessage response = await _factory.CreateClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var records = new List<(byte, int)>();
        var pending = new List<byte>();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
        {
            pending.AddRange(buffer.AsSpan(0, read).ToArray());
            while (pending.Count >= 5)
            {
                int size = BinaryPrimitives.ReadInt32LittleEndian(pending.Take(4).ToArray());
                if (pending.Count < 4 + size)
                    break;
                records.Add((pending[4], size > 1 ? pending[5] : -1));
                pending.RemoveRange(0, 4 + size);
            }
        }
        return records;
    }

    private static string Line(string config, string key) =>
        config.Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith(key, StringComparison.Ordinal))[key.Length..];

    private static byte[] Record(byte kind, params byte[] body)
    {
        var record = new byte[5 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(record, body.Length + 1);
        record[4] = kind;
        body.CopyTo(record, 5);
        return record;
    }

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}

/// <summary>Who the lobby takes as a node. A lobby of its own: these nodes would change the room for games of the other tests.</summary>
public sealed class NodeAccessTests : IClassFixture<NodeLobbyFactory>
{
    private readonly NodeLobbyFactory _factory;

    public NodeAccessTests(NodeLobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task OnlyNodesWithTheKeyOfTheLobbyAndItsBuildAreTaken()
    {
        var connector = new TestNodeConnector(_factory);
        var hubUrl = new Uri(_factory.Server.BaseAddress, NodeRoutes.Hub);
        await using (HubConnection stranger = connector.Hub(hubUrl, "not-the-key"))
        {
            HttpRequestException refused = await Assert.ThrowsAsync<HttpRequestException>(() => stranger.StartAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Get, NodeRoutes.TunnelUrl(Guid.NewGuid())))
            Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().SendAsync(request)).StatusCode);

        // A node that does not say its country gets the one Cloudflare gives for its address.
        await using HubConnection first = new HubConnectionBuilder()
            .WithUrl(hubUrl, options =>
            {
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.Headers[NodeRoutes.KeyHeader] = NodeLobbyFactory.Key;
                options.Headers[NodeRoutes.CountryHeader] = "de";
            })
            .Build();
        await first.StartAsync();
        // A node of another game server, as that of the kit before a deploy, is taken to finish its games: it gets no new one.
        NodeWelcome old = await first.InvokeAsync<NodeWelcome>(NodeMethods.Hello, new NodeHello("old-kit", "", 2, "v98", Array.Empty<Guid>()));
        Assert.Null(old.Refused);
        Assert.True(old.Draining);
        // The same game server, but a node that talks to its lobby in another way.
        NodeWelcome other = await first.InvokeAsync<NodeWelcome>(NodeMethods.Hello,
            new NodeHello("other-talk", "", 2, NodeLobbyFactory.Build, Array.Empty<Guid>(), "", NodeProtocol.Version + 1));
        Assert.NotNull(other.Refused);
        NodeWelcome welcome = await first.InvokeAsync<NodeWelcome>(NodeMethods.Hello, new NodeHello("twin", "", 2, NodeLobbyFactory.Build, new[] { Guid.NewGuid() }));
        Assert.Null(welcome.Refused);
        // A game the lobby does not know is let go.
        Assert.Single(welcome.Forget);

        // Two nodes with one name would get each other's games: a node with another key does not get the name, until it is free.
        await using HubConnection second = connector.Hub(hubUrl, NodeLobbyFactory.OtherKey);
        await second.StartAsync();
        NodeWelcome twin = await second.InvokeAsync<NodeWelcome>(NodeMethods.Hello, new NodeHello("TWIN", "", 2, NodeLobbyFactory.Build, Array.Empty<Guid>()));
        Assert.NotNull(twin.Refused);
        Assert.True(twin.Transient);
        Assert.False(old.Transient);
        Assert.False(other.Transient);

        ServiceStatus status = (await _factory.CreateClient().GetFromJsonAsync<ServiceStatus>(LobbyRoutes.Status))!;
        Assert.Equal(new CountryServers("DE", 1, 0, 2), status.Servers.Single());
        Assert.Equal((2, 2), (status.MaxGames, status.FreeGames));
    }
}

/// <summary>A lobby that runs one game at once itself, in the Netherlands.</summary>
public sealed class OneGameLobbyFactory : LobbyFactory
{
    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Lobby:GameServer:MaxGames", "1");
        builder.UseSetting("Lobby:Country", "NL");
    }
}

/// <summary>The games that the lobby runs itself: no more than it may, and the site sees them.</summary>
public sealed class LocalGamesTests : IClassFixture<OneGameLobbyFactory>
{
    private readonly OneGameLobbyFactory _factory;

    public LocalGamesTests(OneGameLobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TheLobbyRunsNoMoreGamesThanItMay()
    {
        HttpClient http = _factory.CreateClient();
        ServiceStatus before = (await http.GetFromJsonAsync<ServiceStatus>(LobbyRoutes.Status))!;
        Assert.Equal(new CountryServers("NL", 1, 0, 1), before.Servers.Single());
        Assert.Equal((0, 1, 1), (before.Games, before.MaxGames, before.FreeGames));

        AuthResponse first = await _factory.RegisterAsync("OneGameFirst");
        await using HubConnection firstHub = await _factory.ConnectAsync(first.Token);
        await firstHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("First", "tournament-tundra", "local", null, null));
        await firstHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await firstHub.InvokeAsync<Guid>(LobbyMethods.StartGame);

        AuthResponse second = await _factory.RegisterAsync("OneGameSecond");
        await using HubConnection secondHub = await _factory.ConnectAsync(second.Token);
        await secondHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Second", "tournament-tundra", "local", null, null));
        await secondHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        HubException busy = await Assert.ThrowsAsync<HubException>(() => secondHub.InvokeAsync<Guid>(LobbyMethods.StartGame));
        Assert.Contains("no_server", busy.Message);

        ServiceStatus after = (await http.GetFromJsonAsync<ServiceStatus>(LobbyRoutes.Status))!;
        Assert.Equal(new CountryServers("NL", 1, 1, 1), after.Servers.Single());
        Assert.Equal((1, 1, 1, 0), (after.Games, after.Playing, after.MaxGames, after.FreeGames));
        Assert.True((await secondHub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Servers!.Full);
    }
}

/// <summary>A lobby of nodes on a clock that its tests move ahead, past the grace of a node that went away (180 s).</summary>
public sealed class GoneNodeLobbyFactory : LobbyFactory
{
    public MovableClock Clock { get; } = new();

    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Lobby:GameServer:Local", "false");
        string keyFile = Path.Combine(Root, "node-key");
        File.WriteAllText(keyFile, NodeLobbyFactory.Key + "\n");
        builder.UseSetting("Lobby:NodeKeyFile", keyFile);
        builder.UseSetting("Lobby:Build", NodeLobbyFactory.Build);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }
}

public sealed class GoneNodeTests : IClassFixture<GoneNodeLobbyFactory>
{
    private const string Running = "{\"state\":\"running\",\"logicFrame\":30,\"gameOver\":false,\"slots\":[{\"slot\":0,\"connected\":true,\"inGame\":true}]}";

    /// <summary>The lobby follows its games once a second.</summary>
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1.5);

    private readonly GoneNodeLobbyFactory _factory;

    public GoneNodeTests(GoneNodeLobbyFactory factory)
    {
        _factory = factory;
    }

    /// <summary>A node in memory of that name that takes every game it is given and holds the games it names.</summary>
    private Task<HubConnection> NodeAsync(string name, params Guid[] holds) => NodeAsync(name, NodeLobbyFactory.Build, holds);

    private async Task<HubConnection> NodeAsync(string name, string build, params Guid[] holds)
    {
        HubConnection node = new TestNodeConnector(_factory).Hub(new Uri(_factory.Server.BaseAddress, NodeRoutes.Hub), NodeLobbyFactory.Key);
        node.On<NodeGame, string?>(NodeMethods.StartGame, _ => Task.FromResult<string?>(null));
        await node.StartAsync();
        NodeWelcome welcome = await node.InvokeAsync<NodeWelcome>(NodeMethods.Hello, new NodeHello(name, "", 1, build, holds));
        Assert.Null(welcome.Refused);
        Assert.Equal(build != NodeLobbyFactory.Build, welcome.Draining);
        return node;
    }

    /// <summary>A match of a host against a bot on whatever node takes it, with its ticket and a wait for its end.</summary>
    private async Task<(HubConnection Hub, Guid MatchId, GameTicket Ticket, TaskCompletionSource<MatchResult> Ended)> MatchAsync(string host, string room)
    {
        AuthResponse account = await _factory.RegisterAsync(host);
        HubConnection hub = await _factory.ConnectAsync(account.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest(room, "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        Guid matchId = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        return (hub, matchId, await Wait.ForAsync(ticket), ended);
    }

    /// <summary>The clock moves on by steps shorter than the silence of a game (30 s), the node reporting its game after each.</summary>
    private async Task PlayOnAsync(HubConnection node, Guid matchId, TimeSpan span)
    {
        for (TimeSpan moved = TimeSpan.Zero; moved < span; moved += TimeSpan.FromSeconds(20))
        {
            _factory.Clock.Advance(TimeSpan.FromSeconds(20));
            await node.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });
        }
    }

    /// <summary>Waits until the lobby took the node out of its registry: from then on the node is away.</summary>
    private async Task GoneAsync(string name)
    {
        NodeRegistry registry = _factory.Services.GetRequiredService<NodeRegistry>();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (registry.All().Any(n => n.Name == name))
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10), "the lobby still holds the node");
            await Task.Delay(50);
        }
    }

    /// <summary>A node in memory that also opens the tunnels the lobby asks for: the node's ends of them come out of Tunnels.</summary>
    private async Task<(HubConnection Hub, Channel<WebSocket> Tunnels)> TunnelNodeAsync(string name)
    {
        var connector = new TestNodeConnector(_factory);
        HubConnection node = connector.Hub(new Uri(_factory.Server.BaseAddress, NodeRoutes.Hub), NodeLobbyFactory.Key);
        node.On<NodeGame, string?>(NodeMethods.StartGame, _ => Task.FromResult<string?>(null));
        Channel<WebSocket> tunnels = Channel.CreateUnbounded<WebSocket>();
        node.On<Guid, Guid>(NodeMethods.OpenTunnel, async (tunnelId, _) => await tunnels.Writer.WriteAsync(await connector.ConnectAsync(
            new Uri(_factory.Server.BaseAddress, NodeRoutes.TunnelUrl(tunnelId)), new Dictionary<string, string> { [NodeRoutes.KeyHeader] = NodeLobbyFactory.Key },
            CancellationToken.None)));
        await node.StartAsync();
        NodeWelcome welcome = await node.InvokeAsync<NodeWelcome>(NodeMethods.Hello, new NodeHello(name, "", 1, NodeLobbyFactory.Build, Array.Empty<Guid>()));
        Assert.Null(welcome.Refused);
        return (node, tunnels);
    }

    /// <summary>A datagram of the game server, from the node through the lobby to the player.</summary>
    private static async Task FromNodeAsync(WebSocket node, WebSocket player)
    {
        await node.SendAsync(new byte[] { 7, 7, 7 }, WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
        WebSocketReceiveResult got = await player.ReceiveAsync(new byte[16], CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, got.Count);
    }

    // node-link (2026-12-20): the link of a node to the lobby broke while its game server played on and the tunnel of its
    // player, a WebSocket of its own, still carried the game. The tunnel stays open and carries it while the game waits for
    // the node.
    [Fact]
    public async Task TheTunnelsOfAGameCarryItWhileItWaitsForItsNode()
    {
        var (node, tunnels) = await TunnelNodeAsync("link");
        var (hub, matchId, ticket, ended) = await MatchAsync("LinkHost", "Link");
        await using HubConnection disposeHost = hub;
        await node.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });
        using WebSocket player = await _factory.Server.CreateWebSocketClient()
            .ConnectAsync(new Uri(_factory.Server.BaseAddress, LobbyRoutes.GameTunnelUrl(ticket.MatchId, ticket.Token)), CancellationToken.None);
        using WebSocket nodeEnd = await tunnels.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await FromNodeAsync(nodeEnd, player);

        await node.DisposeAsync();
        await GoneAsync("link");
        _factory.Clock.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);
        await FromNodeAsync(nodeEnd, player);
        await player.SendAsync(new byte[] { 1, 2 }, WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
        WebSocketReceiveResult got = await nodeEnd.ReceiveAsync(new byte[16], CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, got.Count);

        _factory.Clock.Advance(TimeSpan.FromSeconds(151));
        MatchResult result = await Wait.ForAsync(ended, 5);
        Assert.Equal(MatchState.Abandoned, result.State);
        Assert.True(result.ServerFailed);
    }

    // status-gap (2026-12-26): a node that looked at the status file of a game in the moment its game server replaced it told
    // an age since the year 1601, and the lobby stopped a match that ran well for its silence. Such an age is none: the match
    // goes on, and ends for silence only once its last status is that old.
    [Fact]
    public async Task AnAgeOfCenturiesIsNoSilence()
    {
        await using HubConnection node = await NodeAsync("gap");
        var (hub, matchId, _, ended) = await MatchAsync("GapHost", "Gap");
        await using HubConnection disposeHost = hub;
        await node.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });
        double since1601 = (DateTime.UtcNow - DateTime.FromFileTimeUtc(0)).TotalSeconds;

        _factory.Clock.Advance(TimeSpan.FromSeconds(20));
        await node.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, null, since1601, false) });
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);

        _factory.Clock.Advance(TimeSpan.FromSeconds(20));
        await node.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, null, since1601, false) });
        Assert.True((await Wait.ForAsync(ended, 5)).ServerFailed);
    }

    // hot-restart: a node that stops to start again, as for a deploy, says so (NodeMethods.Restarting): its game waits for it
    // NodeGraceSeconds (180 s) once it is gone, past the silence of a game (30 s), and goes on when it is back with it.
    [Fact]
    public async Task ANodeThatSaysItRestartsKeepsItsGamesForTheGrace()
    {
        HubConnection node = await NodeAsync("restarting");
        var (hub, matchId, _, ended) = await MatchAsync("RestartHost", "Restart");
        await using HubConnection disposeHost = hub;
        await node.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });

        await node.InvokeAsync(NodeMethods.Restarting);
        await node.DisposeAsync();
        _factory.Clock.Advance(TimeSpan.FromSeconds(175));
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);
        HubConnection back = await NodeAsync("restarting", matchId);
        await back.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);

        await back.DisposeAsync();
        _factory.Clock.Advance(TimeSpan.FromSeconds(181));
        MatchResult result = await Wait.ForAsync(ended, 5);
        Assert.Equal(MatchState.Abandoned, result.State);
        Assert.True(result.ServerFailed);
    }

    // drain: on a deploy the lobby runs the new build while the node of the kit before still runs a match. That node, back
    // with it as one of another build, keeps it going on its reports, and no new match goes to it. The ticket of a match names
    // the build it runs on.
    [Fact]
    public async Task ANodeOfAnotherBuildKeepsItsGamesAndGetsNoNewOne()
    {
        HubConnection node = await NodeAsync("before");
        var (hub, matchId, ticket, ended) = await MatchAsync("BeforeHost", "Before");
        await using HubConnection disposeHost = hub;
        Assert.Equal(NodeLobbyFactory.Build, ticket.Build);
        await node.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });

        await node.DisposeAsync();
        HubConnection before = await NodeAsync("before", "v98", matchId);
        await before.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });
        _factory.Clock.Advance(TimeSpan.FromSeconds(8));
        await before.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);
        Assert.Contains((await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Matches, m => m.Id == matchId);

        AuthResponse other = await _factory.RegisterAsync("AfterHost");
        await using HubConnection otherHub = await _factory.ConnectAsync(other.Token);
        await otherHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("After", "tournament-tundra", "local", null, null));
        await otherHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        HubException none = await Assert.ThrowsAsync<HubException>(() => otherHub.InvokeAsync<Guid>(LobbyMethods.StartGame));
        Assert.Contains("no_server", none.Message);
        await before.DisposeAsync();
    }

    // node-away: the game of a node that went away ends with NO RESULT once NodeGraceSeconds (180 s) are over, not before,
    // and not at all when the node comes back with it in time: its game server played on, maybe with only the node's link to
    // the lobby broken (2026-12-20, ended after 7 s then). The clock moves past the grace, nothing waits it out.
    [Fact]
    public async Task TheGamesOfANodeThatWentAwayEndAfterTheGraceUnlessItComesBackWithThem()
    {
        HubConnection node = await NodeAsync("brief");
        AuthResponse host = await _factory.RegisterAsync("GoneHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Gone", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        Guid matchId = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        await node.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });

        // Gone for most of the grace, and back with the game: it goes on. Its last status is older than the silence of a
        // game (30 s), and the polls before the node's next report take its return for it.
        await node.DisposeAsync();
        await GoneAsync("brief");
        _factory.Clock.Advance(TimeSpan.FromSeconds(175));
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);
        HubConnection back = await NodeAsync("brief", matchId);
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);
        await back.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);

        // Gone for good: 175 s on (and the real time of a poll), it still waits for the node; at 181 s the game ends as its
        // server failed.
        await back.DisposeAsync();
        await GoneAsync("brief");
        _factory.Clock.Advance(TimeSpan.FromSeconds(175));
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _factory.Clock.Advance(TimeSpan.FromSeconds(6));
        MatchResult result = await Wait.ForAsync(ended, 5);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, Poll.TotalSeconds);
        Assert.Equal(MatchState.Abandoned, result.State);
        Assert.True(result.ServerFailed);
    }

    // The race of NodeHub.OnDisconnectedAsync, made to happen: the end of the node's old connection takes it out of the
    // registry, its new connection says hello with the game, and only then comes NodeGone of the old one. The node is
    // back: its game stays past the grace.
    [Fact]
    public async Task ANodeBackBeforeItsDepartureIsHeardKeepsItsGames()
    {
        HubConnection node = await NodeAsync("late");
        AuthResponse host = await _factory.RegisterAsync("LateHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Late", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        Guid matchId = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        await node.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });

        NodeRegistry registry = _factory.Services.GetRequiredService<NodeRegistry>();
        MatchManager matches = _factory.Services.GetRequiredService<MatchManager>();
        Assert.NotNull(registry.Remove(registry.All().Single(n => n.Name == "late").ConnectionId));
        HubConnection back = await NodeAsync("late", matchId);
        await back.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });
        matches.NodeGone("late");

        await PlayOnAsync(back, matchId, TimeSpan.FromSeconds(200));
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);
        Assert.Contains((await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Matches, m => m.Id == matchId);

        // The old connection ends for good with nothing more to say: it is no longer the node's.
        await node.DisposeAsync();
        await back.DisposeAsync();
    }

    // The live match of 2026-11-04: the internet of a node broke for a moment, and its new connection said hello while
    // the lobby still held the old one. The old one's end came after. The new connection takes the place of the old one,
    // the end of the old one means nothing, and the game stays past the grace.
    [Fact]
    public async Task ANodeThatConnectsAgainWhileItsOldConnectionIsStillThereKeepsItsGames()
    {
        HubConnection old = await NodeAsync("again");
        AuthResponse host = await _factory.RegisterAsync("AgainHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Again", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        Guid matchId = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        await old.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });

        NodeRegistry registry = _factory.Services.GetRequiredService<NodeRegistry>();
        HubConnection back = await NodeAsync("again", matchId);
        Assert.Equal(back.ConnectionId, registry.ByName("again")?.ConnectionId);
        await back.InvokeAsync<IReadOnlyList<Guid>>(NodeMethods.ReportStatus, new[] { new NodeGameStatus(matchId, Running, 0, false) });
        await old.DisposeAsync();

        await PlayOnAsync(back, matchId, TimeSpan.FromSeconds(200));
        await Task.Delay(Poll);
        Assert.False(ended.Task.IsCompleted);
        Assert.Equal(back.ConnectionId, registry.ByName("again")?.ConnectionId);
        Assert.Contains((await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Matches, m => m.Id == matchId);
        await back.DisposeAsync();
    }
}

/// <summary>A lobby of nodes whose site holds the Community Patch at the folder of its version, as kits of after 10 Nov 2026.</summary>
public sealed class PinnedSiteLobbyFactory : LobbyFactory
{
    public string Site => Path.Combine(Root, "site");

    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Lobby:GameServer:Local", "false");
        string keyFile = Path.Combine(Root, "node-key");
        File.WriteAllText(keyFile, NodeLobbyFactory.Key + "\n");
        builder.UseSetting("Lobby:NodeKeyFile", keyFile);
        builder.UseSetting("Lobby:Build", NodeLobbyFactory.Build);
        Directory.CreateDirectory(Path.Combine(Site, "app"));
        File.WriteAllText(Path.Combine(Site, "app", "index.html"), "<div id=\"root\"></div>");
        Deploy("v1");
        builder.UseSetting("Lobby:SiteDirectory", Site);
    }

    /// <summary>The patch of a deploy: the folder of its version, and the patch's index naming it.</summary>
    public void Deploy(string version)
    {
        string index = "{ \"version\": \"" + version + "\", \"archives\": [] }";
        Directory.CreateDirectory(Path.Combine(Site, "patch", version));
        File.WriteAllText(Path.Combine(Site, "patch", version, "index.json"), index);
        File.WriteAllText(Path.Combine(Site, "patch", "index.json"), index);
    }

    /// <summary>The web lobby's page of a deploy, naming the script of its build; null: a page that names none, as the
    /// fixture's own, which every page passes (SiteBuild).</summary>
    public void PutApp(string? script)
    {
        string page = Path.Combine(Site, "app", "index.html");
        File.WriteAllText(page, script is null ? "<div id=\"root\"></div>" : $"<script type=\"module\" crossorigin src=\"{script}\"></script>");
        // Another time than the page before, whatever the steps of the clock: the lobby reads the page again by it.
        File.SetLastWriteTimeUtc(page, DateTime.UtcNow.AddMinutes(script is null ? 2 : 1));
    }
}

public sealed class PinnedSiteTests : IClassFixture<PinnedSiteLobbyFactory>
{
    private readonly PinnedSiteLobbyFactory _factory;

    public PinnedSiteTests(PinnedSiteLobbyFactory factory)
    {
        _factory = factory;
    }

    // hot-update: a match keeps the version of the patch it started on. Its tickets name the patch's own index while the
    // site's names that version, which the pages run (an address of the version would have their engine start again for
    // the same files); after a deploy of the next version, the folder of its own.
    [Fact]
    public async Task AMatchKeepsTheVersionOfThePatchItStartedOnThroughADeploy()
    {
        HubConnection node = new TestNodeConnector(_factory).Hub(new Uri(_factory.Server.BaseAddress, NodeRoutes.Hub), NodeLobbyFactory.Key);
        node.On<NodeGame, string?>(NodeMethods.StartGame, _ => Task.FromResult<string?>(null));
        await node.StartAsync();
        await using HubConnection disposeNode = node;
        NodeWelcome welcome = await node.InvokeAsync<NodeWelcome>(NodeMethods.Hello, new NodeHello("pinned", "", 1, NodeLobbyFactory.Build, Array.Empty<Guid>()));
        Assert.Null(welcome.Refused);

        AuthResponse account = await _factory.RegisterAsync("PinHost");
        HubConnection hub = await _factory.ConnectAsync(account.Token);
        await using HubConnection disposeHost = hub;
        TaskCompletionSource<GameTicket> starting = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Pinned", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket ticket = await Wait.ForAsync(starting);
        Assert.Equal("/patch/index.json", ticket.GameIndex);

        _factory.Deploy("v2");
        GameTicket again = await hub.InvokeAsync<GameTicket>(LobbyMethods.Rejoin);
        Assert.Equal("/patch/v1/index.json", again.GameIndex);
        Assert.Equal(ticket.EnginePath, again.EnginePath);
    }

    // deploy-start: a deploy puts the next site in place while a match starts. The page of before, which connects again as
    // across the restart of the lobby, is told that the site was updated and keeps the lobby, with its way back into the
    // match, which it plays before it loads again; a page of before whose player has no match is sent away.
    [Fact]
    public async Task APageOfBeforeADeployKeepsTheLobbyWhileItsMatchStarts()
    {
        HubConnection node = new TestNodeConnector(_factory).Hub(new Uri(_factory.Server.BaseAddress, NodeRoutes.Hub), NodeLobbyFactory.Key);
        node.On<NodeGame, string?>(NodeMethods.StartGame, _ => Task.FromResult<string?>(null));
        await node.StartAsync();
        await using HubConnection disposeNode = node;
        NodeWelcome welcome = await node.InvokeAsync<NodeWelcome>(NodeMethods.Hello, new NodeHello("deploying", "", 1, NodeLobbyFactory.Build, Array.Empty<Guid>()));
        Assert.Null(welcome.Refused);

        AuthResponse account = await _factory.RegisterAsync("DeployHost");
        AuthResponse idle = await _factory.RegisterAsync("DeployIdle");
        HubConnection hub = await _factory.ConnectAsync(account.Token);
        await using HubConnection disposeHost = hub;
        TaskCompletionSource<GameTicket> starting = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Deploying", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket ticket = await Wait.ForAsync(starting);

        const string before = "/app/assets/index-Before1.js";
        _factory.PutApp("/app/assets/index-After1.js");
        try
        {
            await using HubConnection again = _factory.Connection(account.Token, "", HubQuery.Resume, before);
            TaskCompletionSource<bool> updated = Wait.Told(again, nameof(ILobbyClient.SiteUpdated));
            await again.StartAsync();
            await Wait.ForAsync(updated);
            LobbyState state = await again.InvokeAsync<LobbyState>(LobbyMethods.GetState);
            Assert.NotNull(state.ActiveGame);
            Assert.Equal(ticket.MatchId, state.ActiveGame.MatchId);
            Assert.Equal(HubConnectionState.Connected, again.State);

            await using HubConnection away = _factory.Connection(idle.Token, "", HubQuery.Open, before);
            TaskCompletionSource<bool> sentAway = Wait.Told(away, nameof(ILobbyClient.SiteUpdated));
            await Wait.StartRefusedAsync(away);
            await Wait.ForAsync(sentAway);
            for (int i = 0; i < 100 && away.State != HubConnectionState.Disconnected; i++)
                await Task.Delay(100);
            Assert.Equal(HubConnectionState.Disconnected, away.State);
        }
        finally
        {
            _factory.PutApp(null);
        }
    }
}
