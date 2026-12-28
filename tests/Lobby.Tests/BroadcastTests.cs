using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Lobby.Tests;

/// <summary>The relay of the broadcasts: a game server sends one stream, every spectator gets it late.</summary>
public sealed class BroadcastTests : IClassFixture<LobbyFactory>
{
    private const byte Hello = 1;
    private const byte Keyframe = 2;
    private const byte Frame = 3;
    private const byte Countdown = 4;
    private const byte End = 5;

    private readonly LobbyFactory _factory;

    public BroadcastTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SpectatorsGetTheBroadcastLateFromTheNewestKeyframe()
    {
        (Guid matchId, string config) = await StartAsync("RelayHost");
        string upload = new Uri(Line(config, "broadcast=")).AbsolutePath;
        string token = Line(config, "broadcastToken=");
        (AuthResponse early, GameTicket earlyTicket) = await SpectateAsync("RelayEarly", matchId);
        (AuthResponse late, GameTicket lateTicket) = await SpectateAsync("RelayLate", matchId);

        // Strangers and wrong tokens get nothing.
        Assert.Equal(HttpStatusCode.Forbidden, (await WatchAsync(earlyTicket.RelayPath, "0123456789ABCDEF")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await WatchAsync($"/relay/{Guid.NewGuid():N}/watch/{early.User.Id:N}", earlyTicket.Token)).Status);
        using (var wrong = new HttpRequestMessage(HttpMethod.Post, upload) { Content = new ByteArrayContent(Record(Hello, 1, 30, 0)) })
        {
            wrong.Headers.Add(BroadcastRelay.TokenHeader, "0123456789ABCDEF");
            Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClient().SendAsync(wrong)).StatusCode);
        }

        // The early spectator waits for the delay before anything shows.
        Task<Watched> earlyWatch = WatchAsync(earlyTicket.RelayPath, earlyTicket.Token);
        await Task.Delay(TimeSpan.FromMilliseconds(1300));

        // The game server sends in two parts, more than the delay apart. Frames before the first
        // keyframe of a connection mean nothing to the relay. The test server would hand the body
        // over in one piece, so the stream goes to the relay directly.
        BroadcastRelay relay = _factory.Services.GetRequiredService<BroadcastRelay>();
        (Task first, PipeWriter firstBody) = Upload(relay, matchId, token.ToLowerInvariant());
        await firstBody.WriteAsync(Concat(Record(Hello, 1, 30, 0), Record(Frame, 0), Record(Keyframe, 1), Record(Frame, 2), Record(Frame, 3)));
        await Task.Delay(TimeSpan.FromMilliseconds(1600));
        await firstBody.WriteAsync(Concat(Record(Keyframe, 3), Record(Frame, 4)));
        // The connection breaks; the game server connects again and starts a new chain with a keyframe. Its events before
        // that go on, a frame of no snapshot and one event.
        await firstBody.CompleteAsync();
        await first;
        (Task second, PipeWriter secondBody) = Upload(relay, matchId, token);
        await secondBody.WriteAsync(Concat(Record(Hello, 1, 30, 0), Record(Frame, 9), Record(Frame, 8, 0, 1, 1, 7), Record(Frame, 9, 2, 1, 0, 0), Record(Keyframe, 5), Record(Frame, 6), Record(End, 1)));
        await secondBody.CompleteAsync();
        await second;

        Watched watched = await earlyWatch;
        Assert.Equal(HttpStatusCode.OK, watched.Status);
        Assert.Equal(Hello, watched.Records[0].Kind);
        Assert.Equal(new byte[] { 1, 60, 1 }, watched.Records[0].Body); // version, 60 logic frames a second, delay
        // While the delay fills, the relay counts down once a second.
        Assert.Contains(watched.Records, r => r.Kind == Countdown);
        // A spectator in the stream skips the keyframes after the first, but not one that starts a new chain.
        var shown = watched.Records.Where(r => r.Kind is Keyframe or Frame or End).ToList();
        Assert.Equal(new[] { (Keyframe, 1), (Frame, 2), (Frame, 3), (Frame, 4), (Frame, 8), (Keyframe, 5), (Frame, 6), (End, 1) },
            shown.Select(r => (r.Kind, (int)r.Body[0])));
        // The keyframe went out 1.3 seconds after the spectator came, and showed a second later, not before.
        Assert.True(shown[0].At >= TimeSpan.FromMilliseconds(2200), $"the keyframe came after {shown[0].At}");

        // A spectator who comes later starts with the newest keyframe.
        Watched later = await WatchAsync(lateTicket.RelayPath, lateTicket.Token);
        Assert.Equal(new[] { (Keyframe, 5), (Frame, 6), (End, 1) },
            later.Records.Where(r => r.Kind is Keyframe or Frame or End).Select(r => (r.Kind, (int)r.Body[0])));
    }

    [Fact]
    public async Task AHelloOfVersionTwoGoesToTheSpectatorsWithItsRateAndDataChecksum()
    {
        (Guid matchId, string config) = await StartAsync("RelayV2Host");
        string token = Line(config, "broadcastToken=");
        (_, GameTicket ticket) = await SpectateAsync("RelayV2Watcher", matchId);
        // The spectator comes before the game server's hello, and waits for it.
        Task<Watched> watch = WatchAsync(ticket.RelayPath, ticket.Token);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        BroadcastRelay relay = _factory.Services.GetRequiredService<BroadcastRelay>();
        (Task done, PipeWriter body) = Upload(relay, matchId, token);
        byte[] checksum = Varint(0xB649B667);
        await body.WriteAsync(Concat(Record(Hello, [2, 30, 0, .. checksum]), Record(Keyframe, 1), Record(Frame, 2), Record(End, 1)));
        await body.CompleteAsync();
        await done;
        Watched watched = await watch;
        Assert.Equal(Hello, watched.Records[0].Kind);
        // Version 2, the game's 30 logic frames a second, the relay's delay, and the checksum of the server's data.
        byte[] expected = [2, 30, 1, .. checksum];
        Assert.Equal(expected, watched.Records[0].Body);
        Assert.Equal(new[] { Keyframe, Frame, End }, watched.Records.Where(r => r.Kind is Keyframe or Frame or End).Select(r => r.Kind));
    }

    [Fact]
    public async Task AGameThatEndsTellsItsSpectators()
    {
        (Guid matchId, string config) = await StartAsync("RelayEndHost");
        (_, GameTicket ticket) = await SpectateAsync("RelayEndWatcher", matchId);
        Task<Watched> watch = WatchAsync(ticket.RelayPath, ticket.Token);

        // The game server crashed: the lobby gives the game up, and the spectators see the end once the delay passed.
        (string serverConfig, string directory) = _factory.Launcher.Launches.Single(l => l.Config.Contains(matchId.ToString("N"), StringComparison.Ordinal));
        Assert.Equal(config, await File.ReadAllTextAsync(serverConfig));
        await File.WriteAllTextAsync(Path.Combine(directory, "server.status.json"),
            "{\"state\":\"abandoned\",\"logicFrame\":10,\"gameOver\":false,\"pauseSecondsLeft\":0,\"spectators\":0,\"slots\":[]}");
        Watched watched = await watch;
        Assert.Equal(End, watched.Records[^1].Kind);
    }

    private sealed record Received(byte Kind, byte[] Body, TimeSpan At);

    /// <summary>A request of the game server with its broadcast, whose body the test writes as it goes.</summary>
    private static (Task Done, PipeWriter Body) Upload(BroadcastRelay relay, Guid matchId, string token)
    {
        var body = new Pipe();
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Headers[BroadcastRelay.TokenHeader] = token;
        context.Request.Body = body.Reader.AsStream();
        return (relay.UploadAsync(matchId, context), body.Writer);
    }

    private sealed record Watched(HttpStatusCode Status, List<Received> Records);

    private async Task<Watched> WatchAsync(string path, string ticket)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(BroadcastRelay.TicketHeader, ticket);
        var clock = Stopwatch.StartNew();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using HttpResponseMessage response = await _factory.CreateClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        var records = new List<Received>();
        if (response.StatusCode != HttpStatusCode.OK)
            return new Watched(response.StatusCode, records);
        Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token);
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
                records.Add(new Received(pending[4], pending.Skip(5).Take(size - 1).ToArray(), clock.Elapsed));
                pending.RemoveRange(0, 4 + size);
            }
        }
        return new Watched(response.StatusCode, records);
    }

    private async Task<(Guid MatchId, string Config)> StartAsync(string login)
    {
        AuthResponse host = await _factory.RegisterAsync(login);
        HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest(login, "tournament-tundra", "local", null, new RoomSettings()));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Hard);
        Guid matchId = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        return (matchId, await File.ReadAllTextAsync(_factory.Launcher.Launches.Last().Config));
    }

    private async Task<(AuthResponse User, GameTicket Ticket)> SpectateAsync(string login, Guid matchId)
    {
        AuthResponse user = await _factory.RegisterAsync(login);
        await using HubConnection hub = await _factory.ConnectAsync(user.Token);
        return (user, await hub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId));
    }

    private static string Line(string config, string key) =>
        config.Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith(key, StringComparison.Ordinal))[key.Length..];

    /// <summary>A record of the stream; the relay reads only its size and kind, so any body will do.</summary>
    /// <summary>A number as the records write it: seven bits a byte, the lowest first.</summary>
    private static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            bytes.Add(value != 0 ? (byte)(b | 0x80) : b);
        }
        while (value != 0);
        return bytes.ToArray();
    }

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

public sealed class GameClientConfigTests
{
    [Fact]
    public void PlayersFromOutsideReachTheGameServerAtTheLobby()
    {
        var outside = new Uri("http://198.51.100.35:5080");
        // A lobby without its public address hands out the one of its home network.
        Assert.Equal("198.51.100.35", GameClientConfig.HostFor("192.168.1.20", outside));
        Assert.Equal("100.101.102.103", GameClientConfig.HostFor("10.0.0.5", new Uri("http://100.101.102.103:5080")));
        // At home the address of the home network works, and a public one stays as it is.
        Assert.Equal("192.168.1.20", GameClientConfig.HostFor("192.168.1.20", new Uri("http://192.168.1.20:5080")));
        Assert.Equal("192.168.1.30", GameClientConfig.HostFor("192.168.1.30", new Uri("http://localhost:5080")));
        Assert.Equal("203.0.113.7", GameClientConfig.HostFor("203.0.113.7", outside));
        // A name becomes its address, for the game, which takes addresses only.
        Assert.Equal("127.0.0.1", GameClientConfig.HostFor("localhost", outside));

        var ticket = new GameTicket(Guid.NewGuid(), "192.168.1.20", 8100, "00AB0000000000CD", 0, "options", false);
        Assert.StartsWith("server=198.51.100.35:8100", GameClientConfig.Build(ticket, outside));
    }

    [Fact]
    public void OnlySettingsThatAreNotTheDefaultGoIntoTheConfig()
    {
        var lobby = new Uri("http://192.168.1.20:5080");
        var ticket = new GameTicket(Guid.NewGuid(), "192.168.1.20", 8100, "00AB0000000000CD", 0, "options", false);
        string plain = GameClientConfig.Build(ticket, lobby);
        Assert.DoesNotContain("cameraHeight=", plain);
        Assert.DoesNotContain("smoothMotion=", plain);
        Assert.DoesNotContain("maxFps=", plain);
        string custom = GameClientConfig.Build(ticket, lobby, cameraHeight: 150, smoothMotion: false, maxFps: 144);
        Assert.Contains("maxFps=144\n", custom.Replace("\r\n", "\n"));
        Assert.Contains("cameraHeight=150\n", custom.Replace("\r\n", "\n"));
        Assert.Contains("smoothMotion=0\n", custom.Replace("\r\n", "\n"));
    }
}
