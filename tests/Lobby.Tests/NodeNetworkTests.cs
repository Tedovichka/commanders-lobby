using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Lobby.Tests;

/// <summary>
/// The node program as the kit runs it, against a lobby on the sockets of this machine: the hub and the
/// WebSockets of the tunnels and the broadcast over TCP, as through a proxy, the UDP of the game server,
/// and the request with its broadcast to the node. The game server is a stand-in in this process.
/// </summary>
public sealed class NodeNetworkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lobby-tests", "net-" + Guid.NewGuid().ToString("N"));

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

    [Fact]
    public async Task TheNodeProgramRunsAGameOverTheNetwork()
    {
        using var factory = new NodeLobbyFactory();
        factory.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        factory.StartServer();
        var lobby = new Uri(factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        using var http = new HttpClient { BaseAddress = lobby };

        var servers = new StandInLauncher();
        using var stopNode = new CancellationTokenSource();
        int relayPort = FreeTcpPort();
        Task node = GameNode.RunAsync(new[]
        {
            "--Node:LobbyUrl=" + lobby, "--Node:Key=" + NodeLobbyFactory.Key, "--Node:Name=network-node", "--Node:MaxGames=1",
            "--Node:FirstPort=38400", "--Node:LastPort=38409", "--Node:RelayPort=" + relayPort, "--Lobby:Build=" + NodeLobbyFactory.Build,
            "--Lobby:GameServer:MatchesDirectory=" + Path.Combine(_root, "matches"), "--Lobby:GameServer:GameDirectory=" + Path.Combine(_root, "game"),
        }, services => services.AddSingleton<IGameServerLauncher>(servers), stopNode.Token);
        try
        {
            AuthResponse host = await RegisterAsync(http, "NetHost");
            await using HubConnection hub = await ConnectAsync(lobby, host.Token);
            for (int i = 0; i < 100 && (await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Servers!.Full; ++i)
                await Task.Delay(100);
            Assert.False((await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Servers!.Full);

            TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
            await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Over the network", "tournament-tundra", "local", null, new RoomSettings()));
            await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
            TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Running);
            Guid matchId = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
            GameTicket game = await Wait.ForAsync(ticket);
            StandIn server = await Wait.ForAsync(servers.Started);
            await Wait.ForAsync(running);

            // The spectator gets the broadcast that the game server sent to the node.
            AuthResponse watcher = await RegisterAsync(http, "NetWatcher");
            GameTicket watch;
            await using (HubConnection watcherHub = await ConnectAsync(lobby, watcher.Token))
                watch = await watcherHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId);
            Assert.Equal(new byte[] { 2, 3, 5 }, await WatchAsync(http, watch));

            // The player's datagrams go through the lobby and the node to the game server and back.
            using var socket = new ClientWebSocket();
            var play = new UriBuilder(new Uri(lobby, LobbyRoutes.GameTunnelUrl(game.MatchId, game.Token))) { Scheme = "ws" };
            await socket.ConnectAsync(play.Uri, CancellationToken.None);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var buffer = new byte[Datagrams.MaxDatagram];
            await socket.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, endOfMessage: true, timeout.Token);
            Assert.Equal(3, await Datagrams.ReceiveAsync(socket, buffer, timeout.Token));
            Assert.Equal(new byte[] { 3, 2, 1 }, buffer[..3]);

            // The game server ends the game when a player says so; the lobby has the result.
            TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
            await socket.SendAsync("END"u8.ToArray(), WebSocketMessageType.Binary, endOfMessage: true, timeout.Token);
            MatchResult result = await Wait.ForAsync(ended);
            Assert.Equal(MatchState.Finished, result.State);
            Assert.Equal(1, server.Datagrams);
        }
        finally
        {
            await stopNode.CancelAsync();
            await node;
        }
    }

    private static int FreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<AuthResponse> RegisterAsync(HttpClient http, string login)
    {
        HttpResponseMessage response = await http.PostAsJsonAsync(LobbyRoutes.Register, new RegisterRequest(login, "correct horse"));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    private static async Task<HubConnection> ConnectAsync(Uri lobby, string token)
    {
        HubConnection connection = new HubConnectionBuilder()
            .WithUrl(new Uri(lobby, LobbyRoutes.Hub), options => options.AccessTokenProvider = () => Task.FromResult<string?>(token))
            .Build();
        await connection.StartAsync();
        return connection;
    }

    /// <summary>The kinds of the records of the game that a spectator gets, until the end.</summary>
    private static async Task<byte[]> WatchAsync(HttpClient http, GameTicket ticket)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ticket.RelayPath);
        request.Headers.Add(BroadcastRelay.TicketHeader, ticket.Token);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        byte[] stream = await response.Content.ReadAsByteArrayAsync(timeout.Token);
        var kinds = new List<byte>();
        for (int at = 0; at + 5 <= stream.Length; at += 4 + BinaryPrimitives.ReadInt32LittleEndian(stream.AsSpan(at)))
        {
            if (stream[at + 4] is 2 or 3 or 5)
                kinds.Add(stream[at + 4]);
        }
        return kinds.ToArray();
    }

    private sealed class StandInLauncher : IGameServerLauncher
    {
        public TaskCompletionSource<StandIn> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IGameServerProcess Launch(string configPath, string directory, GameServerData game)
        {
            var server = new StandIn(File.ReadAllLines(configPath));
            Started.TrySetResult(server);
            return server;
        }
    }

    /// <summary>
    /// A game server in this process: it answers each datagram with its bytes the other way round, writes its
    /// status twice a second, sends its broadcast to the node as one request, and ends the game at "END".
    /// </summary>
    private sealed class StandIn : IGameServerProcess
    {
        private readonly Dictionary<string, string> _config;
        private readonly CancellationTokenSource _stop = new();
        private volatile string _state = "running";

        public StandIn(string[] lines)
        {
            _config = lines.Where(l => l.Contains('=') && !l.StartsWith('#')).ToDictionary(l => l[..l.IndexOf('=')], l => l[(l.IndexOf('=') + 1)..]);
            _ = EchoAsync();
            _ = StatusAsync();
            _ = BroadcastAsync();
        }

        public int Datagrams { get; private set; }

        public bool HasExited => _stop.IsCancellationRequested;

        public void Kill() => _stop.Cancel();

        private async Task EchoAsync()
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, int.Parse(_config["port"])));
            while (!_stop.IsCancellationRequested)
            {
                UdpReceiveResult datagram = await udp.ReceiveAsync(_stop.Token);
                if (datagram.Buffer.AsSpan().SequenceEqual("END"u8))
                {
                    _state = "finished";
                    continue;
                }
                ++Datagrams;
                await udp.SendAsync(datagram.Buffer.Reverse().ToArray(), datagram.RemoteEndPoint, _stop.Token);
            }
        }

        private async Task StatusAsync()
        {
            string path = _config["statusFile"];
            while (!_stop.IsCancellationRequested)
            {
                string status = _state == "finished"
                    ? "{\"state\":\"finished\",\"gameOver\":true,\"slots\":[{\"slot\":0,\"victorious\":true},{\"slot\":1,\"defeated\":true}]}"
                    : "{\"state\":\"running\",\"gameOver\":false,\"slots\":[{\"slot\":0,\"connected\":true,\"inGame\":true}]}";
                await File.WriteAllTextAsync(path + ".tmp", status);
                File.Move(path + ".tmp", path, overwrite: true);
                await Task.Delay(500);
            }
        }

        private async Task BroadcastAsync()
        {
            using var http = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, _config["broadcast"])
            {
                Content = new ByteArrayContent(Record(1, 1, 30, 0).Concat(Record(2, 1)).Concat(Record(3, 2)).Concat(Record(5, 1)).ToArray()),
            };
            request.Headers.Add(BroadcastRelay.TokenHeader, _config["broadcastToken"]);
            using HttpResponseMessage response = await http.SendAsync(request);
        }

        private static byte[] Record(byte kind, params byte[] body)
        {
            var record = new byte[5 + body.Length];
            BinaryPrimitives.WriteInt32LittleEndian(record, body.Length + 1);
            record[4] = kind;
            body.CopyTo(record, 5);
            return record;
        }
    }
}
