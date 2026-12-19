using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Lobby.Tests;

public sealed class AuthTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public AuthTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RegisterThenLoginAndReadProfile()
    {
        AuthResponse registered = await _factory.RegisterAsync("Viper");
        Assert.Equal("Viper", registered.User.Login);
        Assert.Equal(1200, registered.User.Rating);

        HttpClient client = _factory.CreateClient();
        HttpResponseMessage login = await client.PostAsJsonAsync(LobbyRoutes.Login, new LoginRequest("viper", "correct horse"));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        AuthResponse session = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        UserProfile me = (await client.GetFromJsonAsync<UserProfile>(LobbyRoutes.Me))!;
        Assert.Equal(registered.User.Id, me.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync(LobbyRoutes.Logout, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(LobbyRoutes.Me)).StatusCode);
    }

    [Fact]
    public async Task RejectsBadLoginsTakenLoginsAndWrongPasswords()
    {
        HttpClient client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(LobbyRoutes.Register, new RegisterRequest("a,b", "correct horse"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(LobbyRoutes.Register, new RegisterRequest("Short", "1234"))).StatusCode);

        await _factory.RegisterAsync("Kodiak");
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(LobbyRoutes.Register, new RegisterRequest("KODIAK", "another one"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(LobbyRoutes.Login, new LoginRequest("Kodiak", "wrong password"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(LobbyRoutes.Login, new LoginRequest("Nobody", "wrong password"))).StatusCode);
    }

    [Fact]
    public async Task LocksAnAccountAfterTooManyWrongPasswords()
    {
        await _factory.RegisterAsync("Mirage");
        HttpClient client = _factory.CreateClient();
        for (int i = 0; i < 5; ++i)
            await client.PostAsJsonAsync(LobbyRoutes.Login, new LoginRequest("Mirage", "wrong password"));
        HttpResponseMessage locked = await client.PostAsJsonAsync(LobbyRoutes.Login, new LoginRequest("Mirage", "correct horse"));
        Assert.Equal((HttpStatusCode)423, locked.StatusCode);
    }

    private async Task<int> LoginFromAsync(string address, string login, string password)
    {
        byte[] body = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new LoginRequest(login, password), System.Text.Json.JsonSerializerOptions.Web);
        Microsoft.AspNetCore.Http.HttpContext context = await _factory.Server.SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(address);
            http.Request.Method = "POST";
            http.Request.Path = LobbyRoutes.Login;
            http.Request.Host = new Microsoft.AspNetCore.Http.HostString("localhost");
            http.Request.ContentType = "application/json";
            http.Request.ContentLength = body.Length;
            http.Request.Body = new MemoryStream(body);
            http.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>(new WithBody());
        });
        return context.Response.StatusCode;
    }

    private sealed class WithBody : Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    [Fact]
    public async Task NobodyLocksAnotherPlayerOutFromElsewhere()
    {
        await _factory.RegisterAsync("Bastion");
        for (int i = 0; i < 5; ++i)
            Assert.Equal(401, await LoginFromAsync("203.0.113.7", "Bastion", "wrong password"));
        // Locked from that address only.
        Assert.Equal(423, await LoginFromAsync("203.0.113.7", "Bastion", "correct horse"));
        Assert.Equal(200, await LoginFromAsync("198.51.100.9", "Bastion", "correct horse"));
        // A login that does not exist gets locked the same way.
        for (int i = 0; i < 5; ++i)
            Assert.Equal(401, await LoginFromAsync("203.0.113.8", "Nobody", "wrong password"));
        Assert.Equal(423, await LoginFromAsync("203.0.113.8", "Nobody", "wrong password"));

        // An IPv6 client counts by its /64 network.
        for (int i = 0; i < 5; ++i)
            Assert.Equal(401, await LoginFromAsync("2001:db8:1:2::" + (i + 1), "Bastion", "wrong password"));
        Assert.Equal(423, await LoginFromAsync("2001:db8:1:2:aaaa::77", "Bastion", "correct horse"));
        Assert.Equal(200, await LoginFromAsync("2001:db8:1:3::1", "Bastion", "correct horse"));
        Assert.Equal("2001:db8:1:2::/64", ClientAddress.Group(IPAddress.Parse("2001:db8:1:2:aaaa:bbbb:cccc:dddd")));
        Assert.Equal("192.0.2.1", ClientAddress.Group(IPAddress.Parse("::ffff:192.0.2.1")));
    }

    [Fact]
    public async Task HubNeedsASession()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => _factory.ConnectAsync("not a token"));
    }

    [Fact]
    public async Task ListsRegionsAndRealMaps()
    {
        HttpClient client = _factory.CreateClient();
        List<RegionInfo> regions = (await client.GetFromJsonAsync<List<RegionInfo>>(LobbyRoutes.Regions))!;
        Assert.Contains(regions, r => r.Id == "local");
        List<MapInfo> maps = (await client.GetFromJsonAsync<List<MapInfo>>(LobbyRoutes.Maps))!;
        Assert.Contains(maps, m => m.Id == "tournament-desert" && m.MaxPlayers == 2);
        Assert.Contains(maps, m => m.Id == "twilight-flame" && m.MaxPlayers == 8);
    }
}

public sealed class GameOptionsTests
{
    private static readonly GameMap Desert = new("tournament-desert", "Tournament Desert", "maps/tournament desert", 144534, 2);

    [Fact]
    public void BuildsTheEngineFormat()
    {
        var players = new List<PlayerSetup>
        {
            new(Guid.NewGuid(), "Viper", 0, Army.Usa, 0, -1, 0),
            new(Guid.NewGuid(), "Kodiak", 1, Army.GlaToxin, 3, -1, 1),
        };
        string options = GameOptionsBuilder.Build(Desert, new RoomSettings(10000, false), 144534, players);
        Assert.Equal("US=0;M=00maps/tournament desert;MC=0;MS=144534;SD=144534;C=100;SR=0;SC=10000;O=N;" +
            "S=HViper,0,8088,TT,0,2,0,-1,1:HKodiak,0,8088,TT,3,11,1,-1,1:" + Closed(38) + ";", options);
        Assert.Equal(2, GameOptionsBuilder.FreeSlot(players));

        string spectator = GameOptionsBuilder.WithObserver(options, 2, "Watcher");
        Assert.EndsWith("S=HViper,0,8088,TT,0,2,0,-1,1:HKodiak,0,8088,TT,3,11,1,-1,1:HWatcher,0,8088,TT,-1,-2,-1,-1,1:" + Closed(37) + ";", spectator);
        Assert.Throws<ArgumentException>(() => GameOptionsBuilder.WithObserver(options, 1, "Watcher"));
    }

    private static string Closed(int count) => string.Concat(Enumerable.Repeat("X:", count));

    [Fact]
    public void ResolvesEveryRandomChoice()
    {
        var room = new Room { Id = Guid.NewGuid(), Name = "Test", Map = Desert, Game = new GameEntry { Id = GameIds.Default }, Region = "local" };
        for (int i = 0; i < room.Slots.Length; ++i)
            room.Slots[i].Clear(i < 2 ? SlotState.Player : SlotState.Closed);
        room.Slots[0].UserId = Guid.NewGuid();
        room.Slots[0].Login = "Viper";
        room.Slots[0].Color = 1;
        room.Slots[1].UserId = Guid.NewGuid();
        room.Slots[1].Login = "Kodiak";

        List<PlayerSetup> players = GameOptionsBuilder.Resolve(room, new Random(7));
        Assert.Equal(2, players.Count);
        Assert.All(players, p => Assert.NotEqual(Army.Random, p.Army));
        Assert.Equal(1, players[0].Color);
        Assert.Equal(0, players[1].Color);
        Assert.Equal(new[] { 0, 1 }, players.Select(p => p.StartPosition).OrderBy(s => s));
    }

    [Fact]
    public void RatingsMoveByEloBetweenTheSides()
    {
        Assert.Equal(16, Ratings.Delta(1200, 1200));
        Assert.True(Ratings.Delta(1000, 1400) > 16);
        Assert.True(Ratings.Delta(1400, 1000) < 16);
    }
}

public sealed class LobbyFlowTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public LobbyFlowTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    private static void WriteStatus(string directory, string state, bool gameOver, int victoriousSlot = -1)
    {
        string slots = string.Join(",", new[] { 0, 1 }.Select(slot =>
            $"{{\"slot\":{slot},\"connected\":true,\"lost\":false,\"waiting\":false,\"inGame\":true," +
            $"\"defeated\":{(gameOver && slot != victoriousSlot ? "true" : "false")},\"victorious\":{(slot == victoriousSlot ? "true" : "false")}}}"));
        File.WriteAllText(Path.Combine(directory, "server.status.json"),
            $"{{\"state\":\"{state}\",\"logicFrame\":100,\"gameOver\":{(gameOver ? "true" : "false")},\"pauseSecondsLeft\":0,\"spectators\":1,\"slots\":[{slots}]}}");
    }

    [Fact]
    public async Task PlayersStartAGameSpectateRejoinAndGetTheirRatings()
    {
        AuthResponse host = await _factory.RegisterAsync("HostOne");
        AuthResponse guest = await _factory.RegisterAsync("GuestTwo");
        AuthResponse watcher = await _factory.RegisterAsync("WatcherThree");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        await using HubConnection watcherHub = await _factory.ConnectAsync(watcher.Token);

        TaskCompletionSource<GameTicket> hostTicket = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<GameTicket> guestTicket = Wait.On<GameTicket>(guestHub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> hostResult = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded));
        TaskCompletionSource<MatchResult> guestResult = Wait.On<MatchResult>(guestHub, nameof(ILobbyClient.MatchEnded));
        TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(watcherHub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Running);
        TaskCompletionSource<ChatMessage> chat = Wait.On<ChatMessage>(guestHub, nameof(ILobbyClient.Chat));

        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom,
            new CreateRoomRequest("Test 1v1", "tournament-desert", "local", null, new RoomSettings(10000, false)));
        Assert.Equal(2, room.MaxPlayers);
        room = await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        Assert.Equal(2, room.Players);

        await hostHub.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.ForRoom(room.Id), "gl hf");
        Assert.Equal("gl hf", (await Wait.ForAsync(chat)).Text);

        // A guest who is not ready keeps the game from starting.
        HubException notReady = await Assert.ThrowsAsync<HubException>(() => hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame));
        Assert.Contains("not_ready", notReady.Message);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Army.China, 3, null, null));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        Guid matchId = await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);

        GameTicket hostGame = await Wait.ForAsync(hostTicket);
        GameTicket guestGame = await Wait.ForAsync(guestTicket);
        Assert.Equal(matchId, hostGame.MatchId);
        Assert.Equal(hostGame.GameOptions, guestGame.GameOptions);
        Assert.NotEqual(hostGame.Token, guestGame.Token);
        Assert.Equal((0, 1), (hostGame.Slot, guestGame.Slot));
        Assert.Contains("HGuestTwo,0,8088,TT,3,3,", guestGame.GameOptions);
        Assert.False(hostGame.Spectator);

        // The server config holds the tokens of both players and where the broadcast for spectators goes.
        (string config, string directory) = Assert.Single(_factory.Launcher.Launches);
        string text = await File.ReadAllTextAsync(config);
        Assert.Contains("slot0=" + hostGame.Token, text);
        Assert.Contains("slot1=" + guestGame.Token, text);
        Assert.Contains("port=" + hostGame.Port, text);
        Assert.Contains("bindAddress=127.0.0.1", text);
        Assert.Contains($"broadcast=http://127.0.0.1:5080/relay/{matchId:N}", text);
        Assert.Contains("broadcastToken=", text);
        Assert.Contains("statusFile=" + Path.Combine(directory, "server.status.json"), text);
        // Without a rate of the lobby the servers keep their own, and their config has no line a server could refuse.
        Assert.DoesNotContain("logicFramesPerSecond", text);
        Assert.Equal(0, hostGame.LogicFramesPerSecond);

        // A player whose game closed gets the same ticket back.
        GameTicket again = await guestHub.InvokeAsync<GameTicket>(LobbyMethods.Rejoin);
        Assert.Equal(guestGame.Token, again.Token);

        // A spectator takes the free slot as an observer in their own copy of the options.
        GameTicket spectator = await watcherHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId);
        Assert.True(spectator.Spectator);
        Assert.Equal(2, spectator.Slot);
        Assert.Contains("HWatcherThree,0,8088,TT,-1,-2,-1,-1,1", spectator.GameOptions);
        // They watch through the relay of the lobby, with a ticket of their own.
        Assert.Equal($"/relay/{matchId:N}/watch/{watcher.User.Id:N}", spectator.RelayPath);
        Assert.Matches("^[0-9A-F]{16}$", spectator.Token);
        Assert.Contains("watch=http://127.0.0.1:80" + spectator.RelayPath, GameClientConfig.Build(spectator, new Uri("http://localhost")));
        HubException own = await Assert.ThrowsAsync<HubException>(() => hostHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId));
        Assert.Contains("own_match", own.Message);

        WriteStatus(directory, "running", gameOver: false);
        Assert.Equal(matchId, (await Wait.ForAsync(running)).Id);

        WriteStatus(directory, "running", gameOver: true, victoriousSlot: 0);
        MatchResult result = await Wait.ForAsync(hostResult);
        await Wait.ForAsync(guestResult);
        Assert.Equal(MatchState.Finished, result.State);
        MatchPlayerResult winner = result.Players.Single(p => p.Won);
        MatchPlayerResult loser = result.Players.Single(p => !p.Won);
        Assert.Equal(("HostOne", 1200, 1216), (winner.Login, winner.RatingBefore, winner.RatingAfter));
        Assert.Equal(("GuestTwo", 1200, 1184), (loser.Login, loser.RatingBefore, loser.RatingAfter));

        LobbyState state = await guestHub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Null(state.ActiveGame);
        Assert.Equal((1184, 0, 1), (state.Me.Rating, state.Me.Wins, state.Me.Losses));
        HubException noGame = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<GameTicket>(LobbyMethods.Rejoin));
        Assert.Contains("no_game", noGame.Message);
    }

    [Fact]
    public async Task RoomsCheckPasswordsColorsAndHosts()
    {
        AuthResponse host = await _factory.RegisterAsync("RoomHost");
        AuthResponse guest = await _factory.RegisterAsync("RoomGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);

        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom,
            new CreateRoomRequest("Locked", "twilight-flame", "local", "secret", null));
        Assert.True(room.HasPassword);
        Assert.Equal(8, room.MaxPlayers);

        HubException wrong = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, "guess"));
        Assert.Contains("wrong_password", wrong.Message);
        room = await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, "secret");

        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(null, 5, null, 2));
        HubException color = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(null, 5, null, null)));
        Assert.Contains("color_taken", color.Message);
        HubException start = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(null, null, null, 2)));
        Assert.Contains("start_taken", start.Message);
        HubException notHost = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<Guid>(LobbyMethods.StartGame));
        Assert.Contains("not_host", notHost.Message);

        // The host leaves: the guest hosts the room now.
        TaskCompletionSource<RoomInfo> changed = Wait.On<RoomInfo>(guestHub, nameof(ILobbyClient.RoomChanged), r => r.Host == "RoomGuest");
        await hostHub.InvokeAsync<bool>(LobbyMethods.LeaveRoom);
        Assert.Equal(1, (await Wait.ForAsync(changed)).Players);
    }
}

public sealed class BotTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public BotTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AHostWhoLostThePageOfTheRoomGetsBackIntoItOrOpensANewOne()
    {
        AuthResponse host = await _factory.RegisterAsync("LostHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        RoomInfo room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Lost", "dark-night", "local", null, null));

        // The room is in the list of the main screen: a click on it is the room again.
        RoomInfo again = await hub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        Assert.Equal(room.Id, again.Id);
        Assert.Single(again.Slots, s => s.State == SlotState.Player);

        // A new room is instead of the old one, which had nobody else and goes.
        RoomInfo second = await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Second", "dark-night", "local", null, null));
        LobbyState state = await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Equal(second.Id, state.MyRoom!.Id);
        Assert.DoesNotContain(state.Rooms, r => r.Id == room.Id);
    }

    [Fact]
    public async Task TheHostChangesTheMapInTheRoom()
    {
        AuthResponse host = await _factory.RegisterAsync("MapHost");
        AuthResponse guest = await _factory.RegisterAsync("MapGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);

        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Maps", "dark-night", "local", null, null));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(StartPosition: 3));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        Assert.True(room.Settings.Rated);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 3, BotDifficulty.Easy);
        // A bot in the room: the match is not rated, and the host cannot make it so.
        Assert.False(room.Settings.Rated);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetSettings, room.Settings with { Rated = true });
        Assert.False(room.Settings.Rated);

        HubException notHost = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, "alpine-assault"));
        Assert.Contains("not_host", notHost.Message);
        HubException small = await Assert.ThrowsAsync<HubException>(() => hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, "alpine-assault"));
        Assert.Contains("map_too_small", small.Message);

        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, "cairo-commandos");
        Assert.Equal(("cairo-commandos", 3, 3), (room.MapId, room.MaxPlayers, room.Players));
        // The bot of the fourth place moves into the free third one, every start is random again, and
        // the guest confirms again.
        Assert.Equal(SlotState.Bot, room.Slots[2].State);
        Assert.Equal(SlotState.Closed, room.Slots[3].State);
        Assert.All(room.Slots, slot => Assert.Equal(-1, slot.StartPosition));
        Assert.False(room.Slots.Single(s => s.Login == "MapGuest").Ready);

        // A custom map: every player lacks it until his page says his game has it, and the guest cannot be ready before.
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, LobbyFactory.CustomMapId);
        Assert.All(room.Slots.Where(s => s.State == SlotState.Player), slot => Assert.Equal(0, slot.MapProgress));
        HubException noMap = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true));
        Assert.Contains("map_downloading", noMap.Message);
        // A map of the game again: everybody has it.
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, "cairo-commandos");
        Assert.All(room.Slots.Where(s => s.State == SlotState.Player), slot => Assert.Equal(100, slot.MapProgress));
    }

    [Fact]
    public async Task TheHostChangesTheSettingsAndADownloadingPlayerIsNotReady()
    {
        AuthResponse host = await _factory.RegisterAsync("SettingsHost");
        AuthResponse guest = await _factory.RegisterAsync("SettingsGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Settings", "tournament-tundra", "local", null, null));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);

        HubException notHost = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetSettings, new RoomSettings(20000, true)));
        Assert.Contains("not_host", notHost.Message);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetSettings, new RoomSettings(20000, true, false, false));
        Assert.Equal(new RoomSettings(20000, true, false, false), room.Settings);
        // The guest confirms the new settings again.
        Assert.False(room.Slots.Single(s => s.Login == "SettingsGuest").Ready);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);

        // While the guest downloads the map, everybody sees it, and he is not ready, nor can be.
        await guestHub.InvokeAsync<int>(LobbyMethods.SetMapProgress, 40);
        room = (await hostHub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).MyRoom!;
        SlotInfo downloading = room.Slots.Single(s => s.Login == "SettingsGuest");
        Assert.Equal((40, false), (downloading.MapProgress, downloading.Ready));
        HubException notReady = await Assert.ThrowsAsync<HubException>(() => hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame));
        Assert.Contains("not_ready", notReady.Message);
        HubException noMap = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true));
        Assert.Contains("map_downloading", noMap.Message);
        await guestHub.InvokeAsync<int>(LobbyMethods.SetMapProgress, 100);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
    }

    [Fact]
    public async Task APlayerGivesTheMatchUpInTheLobby()
    {
        AuthResponse host = await _factory.RegisterAsync("Abandoner");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Abandon", "tournament-tundra", "local", null, null));
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket game = await Wait.ForAsync(ticket);
        (_, string directory) = _factory.Launcher.Launches.Last();
        Assert.Equal(game.MatchId, (await hostHub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).ActiveGame?.MatchId);

        // The game server reads the slot from server.cfg.leave, and the lobby offers no way back.
        Assert.True(await hostHub.InvokeAsync<bool>(LobbyMethods.AbandonMatch));
        Assert.Equal(game.Slot.ToString(System.Globalization.CultureInfo.InvariantCulture), File.ReadAllText(Path.Combine(directory, "server.cfg.leave")).Trim());
        Assert.Null((await hostHub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).ActiveGame);
        Assert.False(await hostHub.InvokeAsync<bool>(LobbyMethods.AbandonMatch));
    }

    [Fact]
    public async Task APlayerPlaysOneMatchAtATime()
    {
        AuthResponse player = await _factory.RegisterAsync("OneAtATime");
        AuthResponse other = await _factory.RegisterAsync("OtherRoomHost");
        await using HubConnection hub = await _factory.ConnectAsync(player.Token);
        await using HubConnection otherHub = await _factory.ConnectAsync(other.Token);
        RoomInfo otherRoom = await otherHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Other", "tournament-tundra", "local", null, null));
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("First", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);

        // While the match is on, the player neither opens a room for the next one nor joins one.
        HubException create = await Assert.ThrowsAsync<HubException>(() =>
            hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Second", "tournament-tundra", "local", null, null)));
        Assert.Contains("in_match", create.Message);
        HubException join = await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, otherRoom.Id, null));
        Assert.Contains("in_match", join.Message);

        // Once he gave it up, the next one may come.
        Assert.True(await hub.InvokeAsync<bool>(LobbyMethods.AbandonMatch));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, otherRoom.Id, null);
    }

    /// <summary>The status of a match of the player in slot 0 against the bot in slot 1, or with a second person in slot 1.</summary>
    private static string HeldStatus(string state, int pauseSecondsLeft, bool connected, bool waiting, bool secondPerson = false) =>
        $"{{\"state\":\"{state}\",\"logicFrame\":900,\"gameOver\":false,\"pauseSecondsLeft\":{pauseSecondsLeft},\"spectators\":0," +
        $"\"slots\":[{{\"slot\":0,\"connected\":{(connected ? "true" : "false")},\"lost\":false,\"waiting\":{(waiting ? "true" : "false")},\"inGame\":true}}" +
        (secondPerson ? ",{\"slot\":1,\"connected\":true,\"lost\":false,\"waiting\":false,\"inGame\":true}" : "") +
        "],\"players\":[{\"slot\":0},{\"slot\":1}]}";

    // The game server keeps the solo pause of a match of one person against bots up to a day, and waits for him while
    // his game is closed. A new match of his ends it, as if he gave it up, instead of keeping him out for that day.
    [Fact]
    public async Task ANewMatchOfThePlayerEndsHisMatchAgainstBotsThatWaitsForHim()
    {
        AuthResponse player = await _factory.RegisterAsync("HeldSolo");
        await using HubConnection hub = await _factory.ConnectAsync(player.Token);
        TaskCompletionSource<GameTicket> first = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Held", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket held = await Wait.ForAsync(first);
        Assert.Equal(0, held.Slot);
        (_, string directory) = _factory.Launcher.Launches.Last();

        // While his game is connected, the match holds him.
        TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.Id == held.MatchId && m.State == MatchState.Running);
        File.WriteAllText(Path.Combine(directory, "server.status.json"), HeldStatus("running", 0, connected: true, waiting: false));
        await Wait.ForAsync(running);
        HubException playing = await Assert.ThrowsAsync<HubException>(() =>
            hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Early", "tournament-tundra", "local", null, null)));
        Assert.Contains("in_match", playing.Message);

        // He closed his game during the solo pause: the match waits for him the rest of the day, and he may go back.
        TaskCompletionSource<MatchInfo> paused = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.Id == held.MatchId && m.State == MatchState.Paused);
        File.WriteAllText(Path.Combine(directory, "server.status.json"), HeldStatus("paused", 86000, connected: false, waiting: true));
        await Wait.ForAsync(paused);
        LobbyState state = await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Equal(held.MatchId, state.ActiveGame?.MatchId);
        Assert.Equal(86000, state.RejoinSeconds);
        Assert.False(File.Exists(Path.Combine(directory, "server.cfg.leave")));

        // He opens a room for a new match instead, and starts it: the held one ends as if he gave it up in the lobby.
        TaskCompletionSource<GameTicket> second = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Anew", "tournament-tundra", "local", null, null));
        Assert.False(File.Exists(Path.Combine(directory, "server.cfg.leave")));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket next = await Wait.ForAsync(second);
        Assert.NotEqual(held.MatchId, next.MatchId);
        Assert.Equal("0", File.ReadAllText(Path.Combine(directory, "server.cfg.leave")).Trim());
        Assert.Equal(next.MatchId, (await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).ActiveGame?.MatchId);
    }

    // A match of two people waits for the one whose game closed, as before: he goes back to it or gives it up himself.
    [Fact]
    public async Task AMatchOfTwoPeopleThatWaitsForOneStillHoldsHim()
    {
        AuthResponse host = await _factory.RegisterAsync("HeldHost");
        AuthResponse guest = await _factory.RegisterAsync("HeldGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("HeldTwo", "tournament-tundra", "local", null, null));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));
        await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket game = await Wait.ForAsync(ticket);
        Assert.Equal(0, game.Slot);
        (_, string directory) = _factory.Launcher.Launches.Last();

        TaskCompletionSource<MatchInfo> paused = Wait.On<MatchInfo>(hostHub, nameof(ILobbyClient.MatchChanged), m => m.Id == game.MatchId && m.State == MatchState.Paused);
        File.WriteAllText(Path.Combine(directory, "server.status.json"), HeldStatus("paused", 150, connected: false, waiting: true, secondPerson: true));
        await Wait.ForAsync(paused);
        HubException create = await Assert.ThrowsAsync<HubException>(() =>
            hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Elsewhere", "tournament-tundra", "local", null, null)));
        Assert.Contains("in_match", create.Message);
        Assert.False(File.Exists(Path.Combine(directory, "server.cfg.leave")));
    }

    [Fact]
    public async Task BotsPlayButLeaveRatingsAlone()
    {
        AuthResponse host = await _factory.RegisterAsync("BotHost");
        AuthResponse guest = await _factory.RegisterAsync("BotGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded));

        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Bots", "tournament-tundra", "local", null, null));
        HubException alone = await Assert.ThrowsAsync<HubException>(() => hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame));
        Assert.Contains("not_enough_players", alone.Message);

        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Hard);
        Assert.Equal(SlotState.Bot, room.Slots[1].State);
        Assert.Equal(BotDifficulty.Hard, room.Slots[1].Bot);
        Assert.Equal(2, room.Players);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeBot, 1, new SlotChange(Army.GlaToxin, 4, 1, 2));
        Assert.Equal((Army.GlaToxin, 4, 1, 2), (room.Slots[1].Army, room.Slots[1].Color, room.Slots[1].Team, room.Slots[1].StartPosition));

        // Only the host manages bots, and a guest cannot take the bot's slot.
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        HubException notHost = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 3, BotDifficulty.Easy));
        Assert.Contains("not_host", notHost.Message);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 3, BotDifficulty.Easy);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 3, null);
        Assert.Equal(SlotState.Open, room.Slots[3].State);
        await guestHub.InvokeAsync<bool>(LobbyMethods.LeaveRoom);

        Guid matchId = await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket game = await Wait.ForAsync(ticket);
        Assert.Equal(matchId, game.MatchId);
        Assert.Contains(":CH,4,11,2,1:", game.GameOptions);
        (string config, string directory) = _factory.Launcher.Launches.Last();
        string text = await File.ReadAllTextAsync(config);
        Assert.Contains("slot0=" + game.Token, text);
        Assert.DoesNotContain("slot1=", text);

        // The person surrenders: the bot plays on, but the game is over for people.
        File.WriteAllText(Path.Combine(directory, "server.status.json"),
            "{\"state\":\"finished\",\"logicFrame\":900,\"gameOver\":false,\"pauseSecondsLeft\":0,\"spectators\":0," +
            "\"slots\":[{\"slot\":0,\"connected\":false,\"lost\":false,\"waiting\":false,\"inGame\":false,\"defeated\":true,\"victorious\":false}]," +
            "\"players\":[{\"slot\":0,\"defeated\":true,\"victorious\":false,\"score\":3100,\"moneyEarned\":21000,\"moneySpent\":19500," +
            "\"unitsBuilt\":31,\"unitsLost\":17,\"unitsDestroyed\":9,\"buildingsBuilt\":11,\"buildingsLost\":4,\"buildingsDestroyed\":2}," +
            "{\"slot\":1,\"defeated\":false,\"victorious\":false,\"score\":5200,\"moneyEarned\":30000,\"moneySpent\":28000," +
            "\"unitsBuilt\":44,\"unitsLost\":9,\"unitsDestroyed\":17,\"buildingsBuilt\":14,\"buildingsLost\":2,\"buildingsDestroyed\":4}]}");
        MatchResult result = await Wait.ForAsync(ended);
        Assert.False(result.Rated);
        Assert.Equal(MatchState.Finished, result.State);
        Assert.Equal(2, result.Players.Count);
        MatchPlayerResult mine = Assert.Single(result.Players, p => p.Bot is null);
        Assert.False(mine.Won);
        Assert.Equal((1200, 1200), (mine.RatingBefore, mine.RatingAfter));
        Assert.Equal(new PlayerStats(3100, 21000, 19500, 31, 17, 9, 11, 4, 2), mine.Stats);
        MatchPlayerResult bot = Assert.Single(result.Players, p => p.Bot is not null);
        Assert.True(bot.Won);
        Assert.Equal((BotDifficulty.Hard, Army.GlaToxin, 4), (bot.Bot!.Value, bot.Army, bot.Color));
        Assert.Equal(44, bot.Stats!.UnitsBuilt);
    }

    [Fact]
    public async Task APersonBeatenByABotSeesDefeat()
    {
        AuthResponse host = await _factory.RegisterAsync("BeatenHost");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded));
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Beaten", "tournament-tundra", "local", null, null));
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Hard);
        await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        (string _, string directory) = _factory.Launcher.Launches.Last();

        // As the game server writes it: its slots are the people's, and the bot that won is among its players only.
        File.WriteAllText(Path.Combine(directory, "server.status.json"),
            "{\"state\":\"finished\",\"logicFrame\":784,\"gameOver\":true,\"pauseSecondsLeft\":0,\"spectators\":0," +
            "\"slots\":[{\"slot\":0,\"connected\":false,\"lost\":false,\"waiting\":false,\"inGame\":false,\"defeated\":true,\"victorious\":false}]," +
            "\"players\":[{\"slot\":0,\"defeated\":true,\"victorious\":false,\"score\":100,\"moneyEarned\":0,\"moneySpent\":2000," +
            "\"unitsBuilt\":0,\"unitsLost\":0,\"unitsDestroyed\":0,\"buildingsBuilt\":1,\"buildingsLost\":0,\"buildingsDestroyed\":0}," +
            "{\"slot\":1,\"defeated\":false,\"victorious\":true,\"score\":200,\"moneyEarned\":0,\"moneySpent\":4000," +
            "\"unitsBuilt\":1,\"unitsLost\":0,\"unitsDestroyed\":0,\"buildingsBuilt\":1,\"buildingsLost\":0,\"buildingsDestroyed\":0}]}");
        MatchResult result = await Wait.ForAsync(ended);
        Assert.Equal(MatchState.Finished, result.State);
        Assert.True(Assert.Single(result.Players, p => p.Bot is not null).Won);
        Assert.False(Assert.Single(result.Players, p => p.Bot is null).Won);
    }

    [Fact]
    public async Task APlayerWhoseBrowserCannotPlayHoldsTheStartWithItsReason()
    {
        AuthResponse host = await _factory.RegisterAsync("CheckHost");
        AuthResponse guest = await _factory.RegisterAsync("CheckGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Checks", "tournament-tundra", "local", null, null));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);

        // The guest's page finds that its game's connection does not get through: he is no longer ready, the others
        // see why, he cannot be ready again, and the host cannot start.
        TaskCompletionSource<RoomInfo> seen = Wait.On<RoomInfo>(hostHub, nameof(ILobbyClient.RoomChanged), r => r.Slots.Any(s => s.Problem is not null));
        await guestHub.InvokeAsync<int>(LobbyMethods.SetChecks, "the connection of the game does not get through", -1);
        SlotInfo slot = (await Wait.ForAsync(seen)).Slots.Single(s => s.Login == "CheckGuest");
        Assert.Equal(("the connection of the game does not get through", false), (slot.Problem, slot.Ready));
        HubException notReady = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true));
        Assert.Contains("cannot_play", notReady.Message);

        // Once the checks pass, with a round trip the others see, the match can start.
        TaskCompletionSource<RoomInfo> fine = Wait.On<RoomInfo>(hostHub, nameof(ILobbyClient.RoomChanged), r => r.Slots.Any(s => s.Login == "CheckGuest" && s.RoundTripMs == 48));
        await guestHub.InvokeAsync<int>(LobbyMethods.SetChecks, null, 48);
        Assert.Null((await Wait.ForAsync(fine)).Slots.Single(s => s.Login == "CheckGuest").Problem);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);

        // A first round trip shows even when it is short.
        TaskCompletionSource<RoomInfo> quick = Wait.On<RoomInfo>(guestHub, nameof(ILobbyClient.RoomChanged), r => r.Slots.Any(s => s.Login == "CheckHost" && s.RoundTripMs == 2));
        await hostHub.InvokeAsync<int>(LobbyMethods.SetChecks, null, 2);
        await Wait.ForAsync(quick);

        // The host's own browser cannot play: the start says who and why.
        await hostHub.InvokeAsync<int>(LobbyMethods.SetChecks, "the game does not draw in this browser", 30);
        HubException stuck = await Assert.ThrowsAsync<HubException>(() => hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame));
        Assert.Contains("CheckHost cannot play: the game does not draw in this browser", stuck.Message);
    }

    [Fact]
    public async Task TheProbeOfTheGameConnectionAnswersWhatItGets()
    {
        WebSocketClient client = _factory.Server.CreateWebSocketClient();
        using WebSocket socket = await client.ConnectAsync(new Uri(_factory.Server.BaseAddress, LobbyRoutes.ConnectionProbe), CancellationToken.None);
        var buffer = new byte[64];
        for (int i = 0; i < 3; i++)
        {
            await socket.SendAsync(Encoding.ASCII.GetBytes("probe"), WebSocketMessageType.Text, true, CancellationToken.None);
            WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, CancellationToken.None);
            Assert.Equal("probe", Encoding.ASCII.GetString(buffer, 0, received.Count));
        }
    }

    /// <summary>The status of a running game whose slots 0 and 1 are people, with slot 0 or both out, and a bot.</summary>
    private static string RunningStatus(bool firstOut, bool secondOut) =>
        "{\"state\":\"running\",\"logicFrame\":900,\"gameOver\":false,\"pauseSecondsLeft\":0,\"spectators\":0,\"slots\":[" +
        $"{{\"slot\":0,\"connected\":true,\"lost\":false,\"waiting\":false,\"inGame\":true,\"defeated\":{(firstOut ? "true" : "false")},\"victorious\":false}}," +
        $"{{\"slot\":1,\"connected\":true,\"lost\":false,\"waiting\":false,\"inGame\":true,\"defeated\":{(secondOut ? "true" : "false")},\"victorious\":false}}]," +
        "\"players\":[" +
        $"{{\"slot\":0,\"defeated\":{(firstOut ? "true" : "false")},\"victorious\":false,\"score\":700,\"moneyEarned\":5000,\"moneySpent\":4000," +
        "\"unitsBuilt\":7,\"unitsLost\":7,\"unitsDestroyed\":1,\"buildingsBuilt\":3,\"buildingsLost\":3,\"buildingsDestroyed\":0}," +
        $"{{\"slot\":1,\"defeated\":{(secondOut ? "true" : "false")},\"victorious\":false,\"score\":900,\"moneyEarned\":6000,\"moneySpent\":5000," +
        "\"unitsBuilt\":9,\"unitsLost\":2,\"unitsDestroyed\":3,\"buildingsBuilt\":4,\"buildingsLost\":0,\"buildingsDestroyed\":1}," +
        "{\"slot\":2,\"defeated\":false,\"victorious\":false,\"score\":1500,\"moneyEarned\":9000,\"moneySpent\":8000," +
        "\"unitsBuilt\":20,\"unitsLost\":4,\"unitsDestroyed\":9,\"buildingsBuilt\":8,\"buildingsLost\":0,\"buildingsDestroyed\":3}]}";

    /// <summary>Two people and a bot in a match; the host goes out while the guest plays on, and gets his own DEFEAT.</summary>
    private async Task<(HubConnection Host, HubConnection Guest, Guid MatchId, string Status, FakeLauncher.FakeProcess Server, List<MatchResult> HostEndings)>
        HostOutAsync(string name)
    {
        AuthResponse host = await _factory.RegisterAsync(name + "Host");
        AuthResponse guest = await _factory.RegisterAsync(name + "Guest");
        HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        var hostEndings = new List<MatchResult>();
        hostHub.On<MatchResult>(nameof(ILobbyClient.MatchEnded), r => { lock (hostEndings) hostEndings.Add(r); });
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> hostOut = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded), r => r.State == MatchState.Running);

        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest(name, "tournament-tundra", "local", null, null));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 2, BotDifficulty.Easy);
        Guid matchId = await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        (string _, string directory) = _factory.Launcher.Launches.Last();
        FakeLauncher.FakeProcess server = _factory.Launcher.Processes.Last();
        string status = Path.Combine(directory, "server.status.json");

        // The host surrenders while the guest plays on against the bot: the host gets his own DEFEAT now.
        File.WriteAllText(status, RunningStatus(firstOut: true, secondOut: false));
        MatchResult own = await Wait.ForAsync(hostOut, 5);
        MatchPlayerResult mine = Assert.Single(own.Players);
        Assert.Equal(($"{name}Host", false, 7), (mine.Login, mine.Won, mine.Stats!.UnitsBuilt));
        Assert.False(own.Watched);
        Assert.False(server.Killed);
        return (hostHub, guestHub, matchId, status, server, hostEndings);
    }

    [Fact]
    public async Task PeopleOutAgainstBotsGetTheirEndingAtOnceAndNoSecond()
    {
        var (hostHub, guestHub, _, status, server, hostEndings) = await HostOutAsync("Out");
        await using HubConnection hostConnection = hostHub;
        await using HubConnection guestConnection = guestHub;
        TaskCompletionSource<MatchResult> guestEnd = Wait.On<MatchResult>(guestHub, nameof(ILobbyClient.MatchEnded));

        // The guest is out too: the bot would only play on, so the match ends at once, and its server stops. The guest
        // gets the result; the host, who had his own ending, gets no second.
        File.WriteAllText(status, RunningStatus(firstOut: true, secondOut: true));
        MatchResult end = await Wait.ForAsync(guestEnd, 5);
        Assert.Equal(MatchState.Finished, end.State);
        Assert.False(end.Watched);
        Assert.Contains(end.Players, p => p.Bot is not null && p.Won);
        Assert.All(end.Players.Where(p => p.Bot is null), p => Assert.False(p.Won));
        // Its server stops just after the result went out (MatchManager: FinishAsync, then Stop).
        for (int i = 0; i < 100 && !server.Killed; i++)
            await Task.Delay(50);
        Assert.True(server.Killed);
        await Task.Delay(1500);
        lock (hostEndings)
            Assert.Equal(MatchState.Running, Assert.Single(hostEndings).State);
    }

    /// <summary>A status of three people: each slot defeated or not, victorious or not.</summary>
    private static string ThreeStatus(bool gameOver, (bool Defeated, bool Victorious) a, (bool Defeated, bool Victorious) b, (bool Defeated, bool Victorious) c)
    {
        string flags((bool Defeated, bool Victorious) x) => $"\"defeated\":{(x.Defeated ? "true" : "false")},\"victorious\":{(x.Victorious ? "true" : "false")}";
        string slot(int i, (bool Defeated, bool Victorious) x) => $"{{\"slot\":{i},\"connected\":true,\"lost\":false,\"waiting\":false,\"inGame\":true,{flags(x)}}}";
        string player(int i, (bool Defeated, bool Victorious) x) => $"{{\"slot\":{i},{flags(x)},\"score\":100,\"moneyEarned\":1000,\"moneySpent\":900," +
            "\"unitsBuilt\":1,\"unitsLost\":1,\"unitsDestroyed\":1,\"buildingsBuilt\":1,\"buildingsLost\":0,\"buildingsDestroyed\":0}";
        return $"{{\"state\":\"running\",\"logicFrame\":900,\"gameOver\":{(gameOver ? "true" : "false")},\"pauseSecondsLeft\":0,\"spectators\":0," +
            $"\"slots\":[{slot(0, a)},{slot(1, b)},{slot(2, c)}],\"players\":[{player(0, a)},{player(1, b)},{player(2, c)}]}}";
    }

    [Fact]
    public async Task OneOutOfAWinningTeamHasLostAsHeWasShown()
    {
        AuthResponse a = await _factory.RegisterAsync("AllyA");
        AuthResponse b = await _factory.RegisterAsync("EnemyB");
        AuthResponse c = await _factory.RegisterAsync("AllyC");
        await using HubConnection hubA = await _factory.ConnectAsync(a.Token);
        await using HubConnection hubB = await _factory.ConnectAsync(b.Token);
        await using HubConnection hubC = await _factory.ConnectAsync(c.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hubA, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> cOut = Wait.On<MatchResult>(hubC, nameof(ILobbyClient.MatchEnded), r => r.State == MatchState.Running);
        TaskCompletionSource<MatchResult> aEnd = Wait.On<MatchResult>(hubA, nameof(ILobbyClient.MatchEnded), r => r.State == MatchState.Finished);

        // A and C against B, rated.
        RoomInfo room = await hubA.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Allies", "tournament-tundra", "local", null, null));
        await hubB.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await hubC.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await hubA.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Team: 0));
        await hubB.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Team: 1));
        await hubC.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Team: 0));
        await hubB.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        await hubC.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        await hubA.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        string status = Path.Combine(_factory.Launcher.Launches.Last().Directory, "server.status.json");

        // C surrenders while A and B play on: his own DEFEAT.
        File.WriteAllText(status, ThreeStatus(false, (false, false), (false, false), (true, false)));
        Assert.False(Assert.Single((await Wait.ForAsync(cOut, 5)).Players).Won);

        // A beats B. The engine marks the whole alliance victorious, C too; C has lost all the same, rating and all.
        File.WriteAllText(status, ThreeStatus(true, (false, true), (true, false), (true, true)));
        MatchResult end = await Wait.ForAsync(aEnd, 5);
        Assert.True(end.Rated);
        MatchPlayerResult allyA = end.Players.Single(p => p.Login == "AllyA");
        MatchPlayerResult enemyB = end.Players.Single(p => p.Login == "EnemyB");
        MatchPlayerResult allyC = end.Players.Single(p => p.Login == "AllyC");
        Assert.True(allyA.Won);
        Assert.True(allyA.RatingAfter > allyA.RatingBefore);
        Assert.False(enemyB.Won);
        Assert.True(enemyB.RatingAfter < enemyB.RatingBefore);
        Assert.False(allyC.Won);
        Assert.True(allyC.RatingAfter < allyC.RatingBefore);
    }

    [Fact]
    public async Task OneOutOfTheMatchWatchesItToItsEnd()
    {
        var (hostHub, guestHub, matchId, status, _, hostEndings) = await HostOutAsync("Watch");
        await using HubConnection hostConnection = hostHub;
        await using HubConnection guestConnection = guestHub;
        TaskCompletionSource<MatchResult> guestEnd = Wait.On<MatchResult>(guestHub, nameof(ILobbyClient.MatchEnded));
        TaskCompletionSource<MatchResult> watchedEnd = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded), r => r.State != MatchState.Running);

        // The guest still plays: he goes back to his match, he does not watch it. The host, who is out, watches it.
        HubException playing = await Assert.ThrowsAsync<HubException>(() => guestHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId));
        Assert.Contains("own_match", playing.Message);
        GameTicket watch = await hostHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId);
        Assert.True(watch.Spectator);
        Assert.Equal(matchId, watch.MatchId);

        // The end comes to the host as to a spectator, not as a second result of his own.
        File.WriteAllText(status, RunningStatus(firstOut: true, secondOut: true));
        Assert.False((await Wait.ForAsync(guestEnd, 5)).Watched);
        MatchResult watched = await Wait.ForAsync(watchedEnd, 5);
        Assert.True(watched.Watched);
        Assert.Equal(MatchState.Finished, watched.State);
        lock (hostEndings)
            Assert.Equal(new[] { false, true }, hostEndings.Select(r => r.Watched).ToArray());
    }
}

public sealed class HubLimitTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public HubLimitTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    private static async Task<string?> RefusalAsync(Func<Task> call)
    {
        try
        {
            await call();
            return null;
        }
        catch (HubException exception)
        {
            return exception.Message;
        }
    }

    [Fact]
    public async Task OnePlayerCannotFloodTheLobby()
    {
        AuthResponse player = await _factory.RegisterAsync("Flooder");
        await using HubConnection hub = await _factory.ConnectAsync(player.Token);

        // Five messages to everybody at once, then one a second.
        var chat = new List<string?>();
        for (int i = 0; i < 7; ++i)
            chat.Add(await RefusalAsync(() => hub.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.Global, "hello " + i)));
        Assert.All(chat.Take(5), Assert.Null);
        Assert.Contains("too_many_requests", chat[^1]);

        // A few starts at once, and no more: each one takes a game server.
        var starts = new List<string?>();
        for (int i = 0; i < 4; ++i)
            starts.Add(await RefusalAsync(() => hub.InvokeAsync<Guid>(LobbyMethods.StartGame)));
        Assert.All(starts.Take(3), refusal => Assert.Contains("not_in_room", refusal));
        Assert.Contains("too_many_requests", starts[^1]);

        // The end of a map download always comes through, so the player can be ready.
        string?[] progress = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => RefusalAsync(() => hub.InvokeAsync<int>(LobbyMethods.SetMapProgress, 50))));
        Assert.Contains(progress, refusal => refusal?.Contains("too_many_requests") == true);
        Assert.Contains("not_in_room", await RefusalAsync(() => hub.InvokeAsync<int>(LobbyMethods.SetMapProgress, 100)));

        // A flood of calls.
        string?[] calls = await Task.WhenAll(Enumerable.Range(0, 150).Select(_ => RefusalAsync(() => hub.InvokeAsync<LobbyState>(LobbyMethods.GetState))));
        Assert.Contains(calls, refusal => refusal is null);
        Assert.Contains(calls, refusal => refusal?.Contains("too_many_requests") == true);
    }
}

public class GameOptionsSlotTests
{
    [Fact]
    public void ReadsPeopleAndBotsButNotObservers()
    {
        const string options = "US=0;M=00maps/fortress avalanche;MC=0;MS=218664;SD=1;C=100;SR=0;SC=10000;O=N;" +
            "S=HViper,0,8088,TT,2,7,1,0,1:CH,1,9,6,-1:HWatcher,0,8088,TT,-1,-2,-1,-1,1:X:CE,5,4,3,1:X:X:X:;";
        var slots = GameOptionsBuilder.ReadSlots(options);
        Assert.Equal(new[] { 0, 1, 4 }, slots.Select(s => s.Slot));
        Assert.Equal(new GameOptionsBuilder.SlotEntry(0, "Viper", null, Army.UsaAirForce, 2, 0), slots[0]);
        Assert.Equal(new GameOptionsBuilder.SlotEntry(1, "", BotDifficulty.Hard, Army.ChinaInfantry, 1, -1), slots[1]);
        Assert.Equal(new GameOptionsBuilder.SlotEntry(4, "", BotDifficulty.Easy, Army.Gla, 5, 1), slots[2]);
    }
}

public sealed class CustomMapTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public CustomMapTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ClientsDownloadCustomMapsAndServersGetThem()
    {
        HttpClient http = _factory.CreateClient();
        List<MapInfo> maps = (await http.GetFromJsonAsync<List<MapInfo>>(LobbyRoutes.Maps))!;
        MapInfo map = Assert.Single(maps, m => m.Id == LobbyFactory.CustomMapId);
        Assert.True(map.IsCustom);
        Assert.Equal((32, LobbyFactory.CustomMapFolder), (map.MaxPlayers, map.Folder));
        MapFileInfo mapFile = Assert.Single(map.Files!, f => f.Name == LobbyFactory.CustomMapFolder + ".map");
        Assert.Equal(LobbyFactory.CustomMapBytes.Length, mapFile.Size);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(LobbyFactory.CustomMapBytes)), mapFile.Sha256);
        Assert.False(Assert.Single(maps, m => m.Id == "tournament-tundra").IsCustom);

        // The file goes out gzipped to clients that take it so.
        var request = new HttpRequestMessage(HttpMethod.Get, LobbyRoutes.MapFileUrl(map.Id, mapFile.Name));
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        HttpResponseMessage response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
        await using (var gzip = new System.IO.Compression.GZipStream(await response.Content.ReadAsStreamAsync(), System.IO.Compression.CompressionMode.Decompress))
        {
            var unpacked = new MemoryStream();
            await gzip.CopyToAsync(unpacked);
            Assert.Equal(LobbyFactory.CustomMapBytes, unpacked.ToArray());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(LobbyRoutes.MapFileUrl(map.Id, "../maps.json"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(LobbyRoutes.MapFileUrl("tournament-tundra", "x.map"))).StatusCode);

        // A game on the map puts it into the game folder of the servers, and the ticket names it.
        AuthResponse host = await _factory.RegisterAsync("MapHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        RoomInfo room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Big", map.Id, "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 9, BotDifficulty.Easy);
        // A custom map is missing until the page says its game has it, the host's too: no match starts on no map.
        Assert.Equal(0, room.Slots[0].MapProgress);
        HubException noMap = await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync<Guid>(LobbyMethods.StartGame));
        Assert.Contains("map_missing", noMap.Message);
        await hub.InvokeAsync<int>(LobbyMethods.SetMapProgress, 100);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket game = await Wait.ForAsync(ticket);
        Assert.Equal(map.Id, game.MapId);
        Assert.Contains($"M=00maps/destruction station 32;MC=0;MS={LobbyFactory.CustomMapBytes.Length};", game.GameOptions);
        string installed = Path.Combine(_factory.GameDirectory, "Maps", LobbyFactory.CustomMapFolder, LobbyFactory.CustomMapFolder + ".map");
        Assert.Equal(LobbyFactory.CustomMapBytes, await File.ReadAllBytesAsync(installed));
    }
}

public sealed class MapFolderTests
{
    [Fact]
    public void TheFilesOfAMapStayInItsFolder()
    {
        string maps = Path.Combine(Path.GetTempPath(), "lobby-tests", "Maps");
        Assert.Equal(Path.Combine(Path.GetFullPath(maps), "AOD - General's Powers! by Twinsen"), MapFolders.Inside(maps, "AOD - General's Powers! by Twinsen"));
        Assert.True(MapFolders.IsPlainName("Destruction Station 32.map"));
        foreach (string odd in new[] { "", " ", ".", "..", "../Data", "..\\Data", "a/b", "a\\b", "/etc", "C:\\Windows", "C:", "map\0", "line\nbreak", "what?" })
        {
            Assert.False(MapFolders.IsPlainName(odd), odd);
            Assert.Null(MapFolders.Inside(maps, odd));
        }
        Assert.Null(MapFolders.Inside(maps, null));
    }
}

public sealed class ServerFailureTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public ServerFailureTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GamesOfCrashedAndHungServersEnd()
    {
        // A server that crashed left its last status behind.
        (MatchResult crashed, FakeLauncher.FakeProcess first) = await PlayUntilTheServerFailsAsync("CrashHost", (process, status) => process.HasExited = true);
        Assert.True(crashed.ServerFailed);
        Assert.Equal(MatchState.Abandoned, crashed.State);
        Assert.DoesNotContain(crashed.Players, p => p.Won);
        Assert.False(first.Killed);

        // A server that hangs stopped writing its status, and is stopped.
        (MatchResult hung, FakeLauncher.FakeProcess second) = await PlayUntilTheServerFailsAsync("HangHost",
            (process, status) => File.SetLastWriteTimeUtc(status, DateTime.UtcNow.AddMinutes(-1)));
        Assert.True(hung.ServerFailed);
        Assert.Equal(MatchState.Abandoned, hung.State);
        Assert.True(second.Killed);
    }

    private async Task<(MatchResult Result, FakeLauncher.FakeProcess Process)> PlayUntilTheServerFailsAsync(
        string login, Action<FakeLauncher.FakeProcess, string> fail)
    {
        AuthResponse host = await _factory.RegisterAsync(login);
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Running);
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest(login, "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        string directory = _factory.Launcher.Launches.Last().Directory;
        FakeLauncher.FakeProcess process = _factory.Launcher.Processes.Last();

        string status = Path.Combine(directory, "server.status.json");
        File.WriteAllText(status, "{\"state\":\"running\",\"logicFrame\":100,\"gameOver\":false,\"pauseSecondsLeft\":0,\"spectators\":0," +
            "\"slots\":[{\"slot\":0,\"connected\":true,\"inGame\":true},{\"slot\":1,\"inGame\":true}]}");
        await Wait.ForAsync(running);
        Assert.False(ended.Task.IsCompleted);

        fail(process, status);
        return (await Wait.ForAsync(ended), process);
    }
}

public sealed class PortTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public PortTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AGameThatEndedKeepsItsPortUntilItsServerIsGone()
    {
        AuthResponse host = await _factory.RegisterAsync("PortHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);

        (GameTicket first, FakeLauncher.FakeProcess firstServer) = await PlayToTheEndAsync(hub);
        // The server of the first game plays its ending and sends the rest of its broadcast: a game that starts
        // meanwhile takes another port, which its server can open.
        Assert.False(firstServer.HasExited);
        (GameTicket second, FakeLauncher.FakeProcess secondServer) = await PlayToTheEndAsync(hub);
        Assert.NotEqual(first.Port, second.Port);

        // Once a server is gone, its port is free again.
        firstServer.HasExited = true;
        secondServer.HasExited = true;
        (GameTicket third, _) = await PlayToTheEndAsync(hub);
        Assert.Equal(first.Port, third.Port);
    }

    [Fact]
    public async Task APageThatWasOfflineGetsTheEndingWithTheStateUntilThePlayerClosesIt()
    {
        AuthResponse host = await _factory.RegisterAsync("ResultHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        (GameTicket game, FakeLauncher.FakeProcess server) = await PlayToTheEndAsync(hub);
        server.HasExited = true;
        // A page that missed MatchEnded, as one kicked while its network was gone, gets it with the state.
        LobbyState state = await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Equal(game.MatchId, state.Result?.MatchId);
        // Once the player closed it, it no longer comes.
        await hub.InvokeAsync<int>(LobbyMethods.ResultSeen, game.MatchId);
        Assert.Null((await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Result);
    }

    private async Task<(GameTicket Ticket, FakeLauncher.FakeProcess Server)> PlayToTheEndAsync(HubConnection hub)
    {
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("PortHost", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket game = await Wait.ForAsync(ticket);
        string directory = _factory.Launcher.Launches.Last().Directory;
        FakeLauncher.FakeProcess server = _factory.Launcher.Processes.Last();
        File.WriteAllText(Path.Combine(directory, "server.status.json"), "{\"state\":\"finished\",\"logicFrame\":600,\"gameOver\":true," +
            "\"pauseSecondsLeft\":0,\"spectators\":0,\"slots\":[{\"slot\":0,\"connected\":true,\"inGame\":true,\"victorious\":true}," +
            "{\"slot\":1,\"inGame\":true,\"defeated\":true}]}");
        await Wait.ForAsync(ended);
        return (game, server);
    }
}

public sealed class SpectatorSettingsTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public SpectatorSettingsTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HostsDecideWhoWatchesAndWithWhatDelay()
    {
        AuthResponse watcher = await _factory.RegisterAsync("SettingsWatcher");
        await using HubConnection watcherHub = await _factory.ConnectAsync(watcher.Token);

        // Nobody may watch: the server broadcasts nothing, and the list says so.
        (Guid closed, string closedConfig) = await StartAsync("ClosedHost", new RoomSettings(AllowSpectators: false));
        Assert.DoesNotContain("broadcast", closedConfig);
        Assert.False((await watcherHub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Matches.Single(m => m.Id == closed).CanSpectate);
        HubException off = await Assert.ThrowsAsync<HubException>(() => watcherHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, closed));
        Assert.Contains("spectators_off", off.Message);

        // Spectators without delay.
        (Guid open, string openConfig) = await StartAsync("OpenHost", new RoomSettings(SpectatorDelay: false));
        Assert.Contains("broadcastToken=", openConfig);
        Assert.Contains("spectatorDelaySeconds=0", openConfig);
        GameTicket ticket = await watcherHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, open);
        Assert.True(ticket.Spectator);
        Assert.Equal(0, ticket.SpectatorDelaySeconds);

        // By default they watch with the delay, a second in these tests.
        (Guid delayed, string delayedConfig) = await StartAsync("DelayHost", new RoomSettings());
        Assert.Contains("spectatorDelaySeconds=1", delayedConfig);
        Assert.Equal(1, (await watcherHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, delayed)).SpectatorDelaySeconds);
    }

    private async Task<(Guid MatchId, string Config)> StartAsync(string login, RoomSettings settings)
    {
        AuthResponse host = await _factory.RegisterAsync(login);
        HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest(login, "tournament-tundra", "local", null, settings));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Hard);
        Guid matchId = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        return (matchId, await File.ReadAllTextAsync(_factory.Launcher.Launches.Last().Config));
    }
}

public sealed class MatchPlayersTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public MatchPlayersTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ThePlayersPageFollowsTheMatch()
    {
        AuthResponse host = await _factory.RegisterAsync("PageHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Running);
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Page", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Army.UsaAirForce, 2, 0, -1));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Hard);
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeBot, 1, new SlotChange(Army.GlaToxin, 4, 1, -1));
        Guid matchId = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);

        // Before the first status everybody plays.
        IReadOnlyList<MatchPlayerStatus> players = await hub.InvokeAsync<IReadOnlyList<MatchPlayerStatus>>(LobbyMethods.GetMatchPlayers, matchId);
        Assert.Equal(new MatchPlayerStatus("PageHost", null, Army.UsaAirForce, 2, 0, MatchPlayerState.Playing), players[0]);
        Assert.Equal(new MatchPlayerStatus("", BotDifficulty.Hard, Army.GlaToxin, 4, 1, MatchPlayerState.Playing), players[1]);

        // The person lost the connection, the bot was defeated.
        string directory = _factory.Launcher.Launches.Last().Directory;
        File.WriteAllText(Path.Combine(directory, "server.status.json"),
            "{\"state\":\"paused\",\"logicFrame\":100,\"gameOver\":false,\"pauseSecondsLeft\":60,\"spectators\":0," +
            "\"slots\":[{\"slot\":0,\"connected\":true,\"lost\":true,\"waiting\":true,\"inGame\":true," +
            "\"pingMs\":-1,\"jitterMs\":-1,\"snapshotsKnown\":0,\"snapshotsLost\":0,\"silentMs\":12400}]," +
            "\"players\":[{\"slot\":0},{\"slot\":1,\"defeated\":true}]}");
        TaskCompletionSource<MatchInfo> paused = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Paused);
        await Wait.ForAsync(paused);
        players = await hub.InvokeAsync<IReadOnlyList<MatchPlayerStatus>>(LobbyMethods.GetMatchPlayers, matchId);
        Assert.Equal(MatchPlayerState.Lost, players[0].State);
        Assert.Equal(new MatchConnection(null, null, 0, 12400), players[0].Connection);
        Assert.Equal(MatchPlayerState.Defeated, players[1].State);
        Assert.Null(players[1].Connection);

        // Back, with the numbers of the last seconds; a bot has none.
        File.WriteAllText(Path.Combine(directory, "server.status.json"),
            "{\"state\":\"running\",\"logicFrame\":200,\"gameOver\":false,\"pauseSecondsLeft\":0,\"spectators\":0," +
            "\"slots\":[{\"slot\":0,\"connected\":true,\"lost\":false,\"waiting\":false,\"inGame\":true," +
            "\"pingMs\":84,\"jitterMs\":6,\"snapshotsKnown\":150,\"snapshotsLost\":3,\"silentMs\":20}]," +
            "\"players\":[{\"slot\":0},{\"slot\":1}]}");
        TaskCompletionSource<MatchInfo> running2 = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Running);
        await Wait.ForAsync(running2);
        players = await hub.InvokeAsync<IReadOnlyList<MatchPlayerStatus>>(LobbyMethods.GetMatchPlayers, matchId);
        Assert.Equal(MatchPlayerState.Playing, players[0].State);
        Assert.Equal(new MatchConnection(84, 6, 2, 20), players[0].Connection);
        Assert.Null(players[1].Connection);

        HubException unknown = await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync<IReadOnlyList<MatchPlayerStatus>>(LobbyMethods.GetMatchPlayers, Guid.NewGuid()));
        Assert.Contains("unknown_match", unknown.Message);
    }

    [Fact]
    public async Task ThePlayersPageGraphsTheServerOfTheMatch()
    {
        AuthResponse host = await _factory.RegisterAsync("GraphHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Graph", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Hard);
        Guid matchId = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);

        // Before a status that tells, and from servers before engine b7be8061: no samples.
        MatchServerStatus server = await hub.InvokeAsync<MatchServerStatus>(LobbyMethods.GetMatchServer, matchId);
        Assert.Empty(server.Samples);

        string directory = _factory.Launcher.Launches.Last().Directory;
        static string Status(long frame, double seconds, double fps, double work, double worst) =>
            "{\"state\":\"running\",\"logicFrame\":" + frame + ",\"gameOver\":false,\"pauseSecondsLeft\":0,\"spectators\":0," +
            "\"slots\":[{\"slot\":0,\"connected\":true,\"lost\":false,\"waiting\":false,\"inGame\":true}],\"players\":[{\"slot\":0},{\"slot\":1}]," +
            "\"perf\":{\"seconds\":" + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"logicFrames\":30,\"framesPerSecond\":" +
            fps.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"targetFramesPerSecond\":30,\"workAvgMs\":" +
            work.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"workMaxMs\":" + worst.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}}";
        async Task<MatchServerStatus> SamplesAsync(int count)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(15);
            MatchServerStatus status;
            while ((status = await hub.InvokeAsync<MatchServerStatus>(LobbyMethods.GetMatchServer, matchId)).Samples.Count < count && DateTime.UtcNow < until)
                await Task.Delay(100);
            return status;
        }

        File.WriteAllText(Path.Combine(directory, "server.status.json"), Status(300, 1.0, 30, 21.5, 40.25));
        server = await SamplesAsync(1);
        Assert.Equal(30, server.TargetFramesPerSecond);
        Assert.Equal(new MatchServerSample(30, 21.5, 40.25, false), Assert.Single(server.Samples));

        // The lobby reads the same status again while the server writes no other: it counts once.
        await Task.Delay(2500);
        File.WriteAllText(Path.Combine(directory, "server.status.json"), Status(324, 1.02, 23.53, 41.07, 96.5));
        server = await SamplesAsync(2);
        Assert.Equal(new[] { new MatchServerSample(30, 21.5, 40.25, false), new MatchServerSample(23.53, 41.07, 96.5, false) }, server.Samples);

        HubException unknown = await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync<MatchServerStatus>(LobbyMethods.GetMatchServer, Guid.NewGuid()));
        Assert.Contains("unknown_match", unknown.Message);
    }
}

public sealed class MatchChatTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public MatchChatTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    private static List<ChatMessage> Collect(HubConnection hub)
    {
        var messages = new List<ChatMessage>();
        hub.On<ChatMessage>(nameof(ILobbyClient.Chat), m =>
        {
            lock (messages)
                messages.Add(m);
        });
        return messages;
    }

    private static async Task<List<string>> TextsAsync(List<ChatMessage> messages, int count)
    {
        for (int i = 0; i < 100; ++i)
        {
            lock (messages)
            {
                if (messages.Count >= count)
                    return messages.Select(m => m.Text).ToList();
            }
            await Task.Delay(50);
        }
        lock (messages)
            return messages.Select(m => m.Text).ToList();
    }

    [Fact]
    public async Task ChatReachesTheMatchTheTeamOrTheSpectators()
    {
        AuthResponse a = await _factory.RegisterAsync("ChatA");
        AuthResponse b = await _factory.RegisterAsync("ChatB");
        AuthResponse c = await _factory.RegisterAsync("ChatC");
        AuthResponse watcher = await _factory.RegisterAsync("ChatWatch");
        AuthResponse outsider = await _factory.RegisterAsync("ChatOut");
        await using HubConnection hubA = await _factory.ConnectAsync(a.Token);
        await using HubConnection hubB = await _factory.ConnectAsync(b.Token);
        await using HubConnection hubC = await _factory.ConnectAsync(c.Token);
        await using HubConnection hubWatch = await _factory.ConnectAsync(watcher.Token);
        await using HubConnection hubOut = await _factory.ConnectAsync(outsider.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hubA, nameof(ILobbyClient.GameStarting));

        // A and C play against B.
        RoomInfo room = await hubA.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Chat", "tournament-tundra", "local", null, null));
        await hubB.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await hubC.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await hubA.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Team: 0));
        await hubB.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Team: 1));
        await hubC.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Team: 0));
        await hubB.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        await hubC.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        Guid matchId = await hubA.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        await hubWatch.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId);

        List<ChatMessage> inA = Collect(hubA), inB = Collect(hubB), inC = Collect(hubC), inWatch = Collect(hubWatch);
        await hubA.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.ForTeam(matchId), "team only");
        await hubWatch.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.ForMatch(matchId), "from the stands");
        await hubB.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.ForMatch(matchId), "gl hf");

        Assert.Equal(new[] { "team only", "gl hf" }, await TextsAsync(inA, 2));
        Assert.Equal(new[] { "gl hf" }, await TextsAsync(inB, 1));
        Assert.Equal(new[] { "team only", "gl hf" }, await TextsAsync(inC, 2));
        Assert.Equal(new[] { "from the stands", "gl hf" }, await TextsAsync(inWatch, 2));
        Assert.All(inC, m => Assert.True(ChatChannels.TryParseMatch(m.Channel, out Guid id, out _) && id == matchId));

        HubException notIn = await Assert.ThrowsAsync<HubException>(() => hubOut.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.ForMatch(matchId), "hi"));
        Assert.Contains("not_in_match", notIn.Message);
    }
}


public sealed class TwoSidesTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public TwoSidesTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task OneClickFillsTheMapWithTwoTeamsOnItsHalves()
    {
        HttpClient http = _factory.CreateClient();
        List<MapInfo> maps = (await http.GetFromJsonAsync<List<MapInfo>>(LobbyRoutes.Maps))!;
        MapInfo map = Assert.Single(maps, m => m.Sides is not null);
        Assert.Equal(LobbyFactory.CustomMapId, map.Id);
        int[] left = Enumerable.Range(0, 8).Concat(Enumerable.Range(16, 8)).ToArray();
        int[] right = Enumerable.Range(8, 8).Concat(Enumerable.Range(24, 8)).ToArray();
        Assert.Equal(left, map.Sides![0]);
        Assert.Equal(right, map.Sides[1]);

        AuthResponse host = await _factory.RegisterAsync("SidesHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);

        // A map of the game has no halves.
        HubException none = await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom,
            new CreateRoomRequest("No sides", "tournament-tundra", "local", null, null, RoomPreset.TwoSides)));
        Assert.Contains("no_sides", none.Message);

        RoomInfo room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom,
            new CreateRoomRequest("Battle 16 vs 16", map.Id, "local", null, null, RoomPreset.TwoSides));
        SlotInfo me = room.Slots[0];
        Assert.Equal((SlotState.Player, "SidesHost", 0, 0), (me.State, me.Login, me.Team, me.StartPosition));
        List<SlotInfo> bots = room.Slots.Skip(1).ToList();
        Assert.Equal(31, bots.Count);
        Assert.All(bots, bot => Assert.Equal((SlotState.Bot, BotDifficulty.Hard, true), (bot.State, bot.Bot, bot.Ready)));
        Assert.Equal(left, room.Slots.Where(s => s.Team == 0).Select(s => s.StartPosition));
        Assert.Equal(right, room.Slots.Where(s => s.Team == 1).Select(s => s.StartPosition));

        // It starts as it is, once the host's game has the map.
        await hub.InvokeAsync<int>(LobbyMethods.SetMapProgress, 100);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket game = await Wait.ForAsync(ticket);
        Assert.Equal(31, game.GameOptions.Split(':').Count(slot => slot.StartsWith("CH,", StringComparison.Ordinal)));
    }
}

/// <summary>A stand that gives its game servers keys of their own, and some that it may not.</summary>
public sealed class SettingsFactory : LobbyFactory
{
    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Lobby:GameServer:Settings:movement", "modern");
        builder.UseSetting("Lobby:GameServer:Settings:localAvoidance", "1");
        builder.UseSetting("Lobby:GameServer:Settings:port", "1");
        builder.UseSetting("Lobby:GameServer:Settings:slot0", "AB12");
        builder.UseSetting("Lobby:GameServer:Settings:bad key", "x");
        builder.UseSetting("Lobby:GameServer:Settings:pauseSeconds", "1");
        // The short waits of a test stand.
        builder.UseSetting("Lobby:RejoinWindowSeconds", "20");
        builder.UseSetting("Lobby:VoteWaitSeconds", "10");
        builder.UseSetting("Lobby:LostAfterSeconds", "3");
        builder.UseSetting("Lobby:TimeoutSeconds", "6");
        builder.UseSetting("Lobby:SoloPauseSeconds", "30");
        // A time scale without TestGames, as by mistake on the lobby of the players: the games stay in real time.
        builder.UseSetting("Lobby:GameServer:TimeScale", "4");
    }
}

public sealed class SettingsTests : IClassFixture<SettingsFactory>
{
    private readonly SettingsFactory _factory;

    public SettingsTests(SettingsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TheSettingsOfAStandGoIntoEachServerConfigAfterTheLinesOfTheLobby()
    {
        AuthResponse host = await _factory.RegisterAsync("SettingsHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("SettingsHost", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket game = await Wait.ForAsync(ticket);

        string[] lines = (await File.ReadAllTextAsync(_factory.Launcher.Launches.Last().Config)).Split('\n');
        Assert.Contains("localAvoidance=1", lines);
        Assert.Contains("movement=modern", lines);
        Assert.True(Array.IndexOf(lines, "movement=modern") > Array.FindIndex(lines, l => l.StartsWith("gameOptions=", StringComparison.Ordinal)));
        // A setting takes the place of no line of the lobby's own, nor gives a slot.
        Assert.Equal("port=" + game.Port, Assert.Single(lines, l => l.StartsWith("port=", StringComparison.Ordinal)));
        Assert.DoesNotContain("slot0=AB12", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("bad key", StringComparison.Ordinal));
        // The times of the waits that the stand sets go in, the others stay the server's; the players learn theirs.
        Assert.Contains("rejoinWindowSeconds=20", lines);
        Assert.Contains("voteWaitSeconds=10", lines);
        Assert.Contains("lostAfterSeconds=3", lines);
        Assert.Contains("timeoutSeconds=6", lines);
        Assert.Contains("soloPauseSeconds=30", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("pauseSeconds=", StringComparison.Ordinal) || l.StartsWith("pauseRequestSeconds=", StringComparison.Ordinal));
        Assert.Equal(20, game.RejoinWindowSeconds);
        Assert.Equal(10, game.VoteWaitSeconds);
        Assert.DoesNotContain(lines, l => l.StartsWith("timeScale=", StringComparison.Ordinal));
    }
}

public sealed class AccountSettingsTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public AccountSettingsTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ThePlayerKeepsHisSettingsInHisAccount()
    {
        AuthResponse player = await _factory.RegisterAsync("KeepsSettings");
        await using HubConnection hub = await _factory.ConnectAsync(player.Token);
        // None yet: the page gives the account what its browser has.
        Assert.Null(await hub.InvokeAsync<Dictionary<string, int>?>(LobbyMethods.GetSettings));
        var settings = new Dictionary<string, int> { ["MusicVolume"] = 38, ["CameraHeight"] = 150, ["Renderer"] = 1 };
        Assert.Equal(3, await hub.InvokeAsync<int>(LobbyMethods.SaveSettings, settings));
        settings["MusicVolume"] = 12;
        await hub.InvokeAsync<int>(LobbyMethods.SaveSettings, settings);

        // Another browser of the same player, another session, gets them. It takes the account's lobby over, one client of
        // an account at a time (ActiveClients): the first is closed, and the rest goes through this one.
        HttpResponseMessage login = await _factory.CreateClient().PostAsJsonAsync(LobbyRoutes.Login, new LoginRequest("KeepsSettings", "correct horse"));
        AuthResponse again = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        await using HubConnection other = await _factory.ConnectAsync(again.Token);
        Assert.Equal(settings, await other.InvokeAsync<Dictionary<string, int>?>(LobbyMethods.GetSettings));

        // What is no setting is refused, and the kept ones stay.
        foreach (var bad in new[] { new Dictionary<string, int> { ["bad key"] = 1 }, new Dictionary<string, int> { [""] = 1 },
            Enumerable.Range(0, LobbyHub.MaxSettings + 1).ToDictionary(i => "Key" + i, i => i) })
            Assert.Contains("invalid_settings", (await Assert.ThrowsAsync<HubException>(() => other.InvokeAsync<int>(LobbyMethods.SaveSettings, bad))).Message);
        Assert.Equal(settings, await other.InvokeAsync<Dictionary<string, int>?>(LobbyMethods.GetSettings));
    }
}

/// <summary>
/// The lobby's side of a match that waits for a player who lost the connection (the browser cases wait-early, wait-kick
/// and wait-timeout; the rules of the waits are the game server's, tested in MatchWaits of NetAuthority): from the status
/// of the server the lobby shows the lost player and his time to come back, and when the server ended him, VICTORY for
/// the one who stayed and DEFEAT, kept until he closes it, for the one who did not come back.
/// </summary>
public sealed class WaitOutcomeTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public WaitOutcomeTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    private static string Status(string state, int pauseSecondsLeft, bool gameOver, string stayer, string gone) =>
        $"{{\"state\":\"{state}\",\"logicFrame\":900,\"gameOver\":{(gameOver ? "true" : "false")},\"pauseSecondsLeft\":{pauseSecondsLeft},\"spectators\":0," +
        $"\"slots\":[{{\"slot\":0,{stayer}}},{{\"slot\":1,{gone}}}],\"players\":[]}}";

    [Fact]
    public async Task ALostPlayerHasHisTimeToComeBackAndLosesWhenItRunsOut()
    {
        AuthResponse stayer = await _factory.RegisterAsync("Stayer");
        AuthResponse gone = await _factory.RegisterAsync("GoneAway");
        await using HubConnection stayerHub = await _factory.ConnectAsync(stayer.Token);
        await using HubConnection goneHub = await _factory.ConnectAsync(gone.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(stayerHub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(stayerHub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Running);
        TaskCompletionSource<MatchInfo> paused = Wait.On<MatchInfo>(stayerHub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Paused);
        TaskCompletionSource<MatchResult> stayerEnd = Wait.On<MatchResult>(stayerHub, nameof(ILobbyClient.MatchEnded));
        RoomInfo room = await stayerHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Waits", "tournament-tundra", "local", null, null));
        await goneHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await goneHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        Guid matchId = await stayerHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        string status = Path.Combine(_factory.Launcher.Launches.Last().Directory, "server.status.json");

        const string playing = "\"connected\":true,\"lost\":false,\"waiting\":false,\"inGame\":true";
        File.WriteAllText(status, Status("running", 0, false, playing, playing));
        await Wait.ForAsync(running);

        // He lost the connection: the server waits for him, 20 s left. The others see him lost; he has his match to go
        // back to, and the seconds he has for it.
        File.WriteAllText(status, Status("paused", 20, false, playing, "\"connected\":false,\"lost\":false,\"waiting\":true,\"inGame\":true"));
        await Wait.ForAsync(paused);
        IReadOnlyList<MatchPlayerStatus> players = await stayerHub.InvokeAsync<IReadOnlyList<MatchPlayerStatus>>(LobbyMethods.GetMatchPlayers, matchId);
        Assert.Equal(MatchPlayerState.Playing, players.Single(p => p.Name == "Stayer").State);
        Assert.Equal(MatchPlayerState.Lost, players.Single(p => p.Name == "GoneAway").State);
        LobbyState waiting = await goneHub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Equal(matchId, waiting.ActiveGame?.MatchId);
        Assert.Equal(20, waiting.RejoinSeconds);

        // His time ran out, or the stayer voted him out: the server blew his base up, and the stayer won.
        File.WriteAllText(status, Status("running", 0, true, playing + ",\"victorious\":true",
            "\"connected\":false,\"lost\":false,\"waiting\":false,\"inGame\":false,\"defeated\":true"));
        MatchResult end = await Wait.ForAsync(stayerEnd, 5);
        Assert.Equal(MatchState.Finished, end.State);
        MatchPlayerResult won = end.Players.Single(p => p.Login == "Stayer");
        MatchPlayerResult lost = end.Players.Single(p => p.Login == "GoneAway");
        Assert.True(won.Won);
        Assert.True(won.RatingAfter > won.RatingBefore);
        Assert.False(lost.Won);
        Assert.True(lost.RatingAfter < lost.RatingBefore);

        // Back in the lobby, he finds his ending with the state, and no match to go back to.
        LobbyState after = await goneHub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Null(after.ActiveGame);
        Assert.Equal(matchId, after.Result?.MatchId);
        Assert.False(after.Result!.Players.Single(p => p.Login == "GoneAway").Won);
    }
}

/// <summary>A test stand whose games run four times as fast as the real time.</summary>
public sealed class FastStandFactory : LobbyFactory
{
    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Lobby:TestGames", "true");
        builder.UseSetting("Lobby:GameServer:TimeScale", "4");
    }
}

public sealed class TimeScaleTests : IClassFixture<FastStandFactory>
{
    private readonly FastStandFactory _factory;

    public TimeScaleTests(FastStandFactory factory)
    {
        _factory = factory;
    }

    // A stand (TestGames) runs its games faster than the real time when asked; the lobby of the players never does
    // (SettingsTests: the same setting without TestGames writes no line).
    [Fact]
    public async Task AStandRunsItsGamesFasterThanTheRealTime()
    {
        AuthResponse host = await _factory.RegisterAsync("FastHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Fast", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        string[] lines = (await File.ReadAllTextAsync(_factory.Launcher.Launches.Last().Config)).Split('\n');
        Assert.Contains("timeScale=4", lines);
    }
}

public sealed class OpenChannelTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public OpenChannelTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    private static async Task<string?> RefusalAsync(Func<Task> call)
    {
        try
        {
            await call();
            return null;
        }
        catch (HubException exception)
        {
            return exception.Message;
        }
    }

    [Fact]
    public async Task ALanguageAndAGameHaveChannelsThatEverybodyReadsAndThatKeepTheirTalk()
    {
        AuthResponse writer = await _factory.RegisterAsync("OpenWriter");
        AuthResponse reader = await _factory.RegisterAsync("OpenReader");
        await using HubConnection writerHub = await _factory.ConnectAsync(writer.Token);
        await using HubConnection readerHub = await _factory.ConnectAsync(reader.Token);
        var heard = new List<ChatMessage>();
        readerHub.On<ChatMessage>(nameof(ILobbyClient.Chat), m =>
        {
            lock (heard)
                heard.Add(m);
        });

        string russian = ChatChannels.ForLanguage("ru");
        string game = ChatChannels.ForGame(GameIds.Default);
        Assert.True(await writerHub.InvokeAsync<bool>(LobbyMethods.SendChat, russian, "\u043f\u0440\u0438\u0432\u0435\u0442"));
        Assert.True(await writerHub.InvokeAsync<bool>(LobbyMethods.SendChat, game, "gg"));
        for (int i = 0; i < 100; ++i)
        {
            lock (heard)
                if (heard.Count >= 2)
                    break;
            await Task.Delay(50);
        }
        lock (heard)
        {
            Assert.Contains(heard, m => m.Channel == russian && m.Text == "\u043f\u0440\u0438\u0432\u0435\u0442" && m.From == "OpenWriter");
            Assert.Contains(heard, m => m.Channel == game && m.Text == "gg");
        }

        // Whoever opens a channel later reads its talk.
        IReadOnlyList<ChatMessage> kept = await readerHub.InvokeAsync<IReadOnlyList<ChatMessage>>(LobbyMethods.GetChatHistory, russian);
        Assert.Equal("\u043f\u0440\u0438\u0432\u0435\u0442", kept[^1].Text);
        Assert.DoesNotContain(kept, m => m.Channel != russian);

        // A language or a game the lobby has not, and a room's channel, are no open channels.
        Assert.Contains("unknown_channel", await RefusalAsync(() => writerHub.InvokeAsync<bool>(LobbyMethods.SendChat, "lang:xx", "hi")));
        Assert.Contains("unknown_channel", await RefusalAsync(() => writerHub.InvokeAsync<bool>(LobbyMethods.SendChat, "game:nope", "hi")));
        Assert.Contains("unknown_channel", await RefusalAsync(() => readerHub.InvokeAsync<IReadOnlyList<ChatMessage>>(LobbyMethods.GetChatHistory,
            ChatChannels.ForRoom(Guid.NewGuid()))));
    }

    [Fact]
    public async Task RecentPlayNamesTheLastMatchesOneAMapTheLatestFirst()
    {
        AuthResponse player = await _factory.RegisterAsync("RecentPlayer");
        await using HubConnection hub = await _factory.ConnectAsync(player.Token);
        Assert.Empty((await hub.InvokeAsync<RecentPlay>(LobbyMethods.GetRecentPlay)).Matches);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
            DateTime now = DateTime.UtcNow;
            void Played(string game, string map, Army army, int color, int minutesAgo, bool started = true)
            {
                var id = Guid.NewGuid();
                db.Matches.Add(new MatchRecord
                {
                    Id = id, MapId = map, Game = game, CreatedAt = now.AddMinutes(-minutesAgo - 1),
                    StartedAt = started ? now.AddMinutes(-minutesAgo) : null,
                    Players = { new MatchPlayerRecord { Id = Guid.NewGuid(), MatchId = id, UserId = player.User.Id, Login = player.User.Login, Army = army, Color = color, Team = -1 } },
                });
            }
            Played(GameIds.Default, "tournament-desert", Army.China, 1, 60);
            Played(GameIds.Default, "tournament-tundra", Army.Usa, 2, 30);
            Played(GameIds.Default, "tournament-desert", Army.Gla, 3, 10);
            Played(GameIds.ZeroHour, "tournament-desert", Army.Usa, 4, 5);
            // A match that never started is no play.
            Played(GameIds.Default, "never-started", Army.Usa, 5, 1, started: false);
            await db.SaveChangesAsync();
        }

        RecentPlay recent = await hub.InvokeAsync<RecentPlay>(LobbyMethods.GetRecentPlay);
        Assert.Equal(
            new[] { (GameIds.ZeroHour, "tournament-desert"), (GameIds.Default, "tournament-desert"), (GameIds.Default, "tournament-tundra") },
            recent.Matches.Select(m => (m.Game, m.MapId)).ToArray());
        // A map played twice keeps its latest army and color.
        Assert.Equal((Army.Gla, 3), (recent.Matches[1].Army, recent.Matches[1].Color));
    }
}
