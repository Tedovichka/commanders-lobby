using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using Lobby.Contracts;
using Microsoft.AspNetCore.SignalR.Client;

namespace Lobby.Tests;

/// <summary>The tunnel of the games through the lobby: datagrams over a WebSocket to the UDP port of the game server.</summary>
public sealed class TunnelTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public TunnelTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DatagramsGoBothWaysForAPlayerOfTheGameOnly()
    {
        AuthResponse host = await _factory.RegisterAsync("TunnelHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Tunnel", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket game = await Wait.ForAsync(ticket);
        Assert.True(game.Tunnel);
        Assert.StartsWith("server=127.0.0.1:4567", GameClientConfig.Build(game, new Uri("https://play.example.net"), localPort: 4567));

        // The game server of the game, on its port of this machine.
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, game.Port));
        var client = _factory.Server.CreateWebSocketClient();
        using WebSocket socket = await client.ConnectAsync(new Uri(_factory.Server.BaseAddress, LobbyRoutes.GameTunnelUrl(game.MatchId, game.Token)), CancellationToken.None);

        byte[] hello = { 1, 2, 3, 250 };
        await socket.SendAsync(hello, WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        UdpReceiveResult received = await server.ReceiveAsync(timeout.Token);
        Assert.Equal(hello, received.Buffer);
        Assert.True(IPAddress.IsLoopback(received.RemoteEndPoint.Address));

        byte[] answer = Enumerable.Range(0, 3000).Select(i => (byte)i).ToArray();
        await server.SendAsync(answer, received.RemoteEndPoint, timeout.Token);
        var buffer = new byte[65536];
        int length = 0;
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), timeout.Token);
            length += result.Count;
        }
        while (!result.EndOfMessage);
        Assert.Equal(WebSocketMessageType.Binary, result.MessageType);
        Assert.Equal(answer, buffer[..length]);

        // Without the token of a player the lobby lets nobody to the port.
        await Assert.ThrowsAnyAsync<Exception>(() =>
            client.ConnectAsync(new Uri(_factory.Server.BaseAddress, LobbyRoutes.GameTunnelUrl(game.MatchId, "0000000000000000")), CancellationToken.None));
        await Assert.ThrowsAnyAsync<Exception>(() =>
            client.ConnectAsync(new Uri(_factory.Server.BaseAddress, LobbyRoutes.GameTunnelUrl(Guid.NewGuid(), game.Token)), CancellationToken.None));
    }

    [Fact]
    public async Task ClientsPingTheRegionsThroughTheLobby()
    {
        HttpClient http = _factory.CreateClient();
        List<RegionInfo> regions = (await http.GetFromJsonAsync<List<RegionInfo>>(LobbyRoutes.Regions))!;
        Assert.All(regions, r => Assert.Equal(LobbyRoutes.Ping, r.PingPath));
        Assert.Equal(HttpStatusCode.NoContent, (await http.GetAsync(LobbyRoutes.Ping)).StatusCode);
    }
}
