using System.Collections.Concurrent;
using System.Net;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Lobby.Tests;

/// <summary>
/// A small node beside the lobby takes the games first, by its priority, until its games or its people are at their bound;
/// the next games go to the other nodes.
/// </summary>
public sealed class NodePriorityTests : IClassFixture<GoneNodeLobbyFactory>
{
    private readonly GoneNodeLobbyFactory _factory;

    public NodePriorityTests(GoneNodeLobbyFactory factory)
    {
        _factory = factory;
    }

    /// <summary>A node in memory that takes every game it is given and notes its own name for each.</summary>
    private async Task<HubConnection> NodeAsync(string name, int maxGames, int priority, int maxPlayers, ConcurrentQueue<string> started,
        bool replays = false)
    {
        HubConnection node = new TestNodeConnector(_factory).Hub(new Uri(_factory.Server.BaseAddress, NodeRoutes.Hub), NodeLobbyFactory.Key);
        node.On<NodeGame, string?>(NodeMethods.StartGame, _ =>
        {
            started.Enqueue(name);
            return Task.FromResult<string?>(null);
        });
        await node.StartAsync();
        NodeWelcome welcome = await node.InvokeAsync<NodeWelcome>(NodeMethods.Hello,
            new NodeHello(name, "", maxGames, NodeLobbyFactory.Build, Array.Empty<Guid>(), Priority: priority, MaxPlayers: maxPlayers,
                Replays: replays));
        Assert.Null(welcome.Refused);
        return node;
    }

    /// <summary>A match of a host against a bot, on whatever node the lobby gives it.</summary>
    private async Task<HubConnection> MatchAsync(string host)
    {
        AuthResponse account = await _factory.RegisterAsync(host);
        HubConnection hub = await _factory.ConnectAsync(account.Token);
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest(host, "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        return hub;
    }

    // A playback takes the memory of several matches: it goes to the main node, not to the small one that takes the matches
    // first, which it filled up (2026-12-26).
    [Fact]
    public async Task APlaybackGoesToTheNodeOfTheLowerPriority()
    {
        Guid replayId = Guid.NewGuid();
        string checksum = _factory.Services.GetRequiredService<GameCatalog>().Default.DataChecksum;
        byte[] replay = TestReplays.Make(TestReplays.Options(), frames: 2700, end: 1_766_000_090,
            dataChecksum: checksum.Length == 8 ? uint.Parse(checksum, System.Globalization.NumberStyles.HexNumber) : 0x5678,
            start: (int)DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds());
        using (var upload = new HttpRequestMessage(HttpMethod.Post, NodeRoutes.ReplayUrl(replayId))
            { Content = TestReplays.Form(replay, notes: TestReplays.Notes(NodeLobbyFactory.Build), build: "") })
        {
            upload.Headers.Add(NodeRoutes.KeyHeader, NodeLobbyFactory.Key);
            Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient().SendAsync(upload)).StatusCode);
        }
        var started = new ConcurrentQueue<string>();
        await using HubConnection near = await NodeAsync("playnear", 10, 1, 0, started, replays: true);
        await using HubConnection main = await NodeAsync("playmain", 10, 0, 0, started, replays: true);
        AuthResponse viewer = await _factory.RegisterAsync("PlaybackViewer");
        await using HubConnection hub = await _factory.ConnectAsync(viewer.Token);

        await hub.InvokeAsync<GameTicket>(LobbyMethods.WatchReplay, replayId);
        Assert.Equal(new[] { "playmain" }, started);
    }

    private static async Task<Dictionary<string, int>> CountAsync(ConcurrentQueue<string> started, int games)
    {
        for (int i = 0; i < 100 && started.Count < games; i++)
            await Task.Delay(50);
        return started.GroupBy(n => n).ToDictionary(g => g.Key, g => g.Count());
    }

    // The node of a higher priority takes the games until its games are at their bound, though the other
    // node comes first by its name and is as free.
    [Fact]
    public async Task ANodeOfAHigherPriorityTakesTheGamesUntilItIsFull()
    {
        var started = new ConcurrentQueue<string>();
        await using HubConnection main = await NodeAsync("gamesmain", 10, 0, 0, started);
        await using HubConnection near = await NodeAsync("gamesnear", 2, 1, 0, started);

        await using HubConnection first = await MatchAsync("GamesFirst");
        await using HubConnection second = await MatchAsync("GamesSecond");
        await using HubConnection third = await MatchAsync("GamesThird");

        Dictionary<string, int> games = await CountAsync(started, 3);
        Assert.Equal(2, games.GetValueOrDefault("gamesnear"));
        Assert.Equal(1, games.GetValueOrDefault("gamesmain"));
    }

    // A node with room for more games takes none that would pass the bound of its people.
    [Fact]
    public async Task ANodeTakesNoGameThatWouldPassItsBoundOfPeople()
    {
        var started = new ConcurrentQueue<string>();
        await using HubConnection main = await NodeAsync("peoplemain", 10, 0, 0, started);
        await using HubConnection near = await NodeAsync("peoplenear", 10, 1, 1, started);

        await using HubConnection first = await MatchAsync("PeopleFirst");
        await using HubConnection second = await MatchAsync("PeopleSecond");

        Dictionary<string, int> games = await CountAsync(started, 2);
        Assert.Equal(1, games.GetValueOrDefault("peoplenear"));
        Assert.Equal(1, games.GetValueOrDefault("peoplemain"));
    }
}
