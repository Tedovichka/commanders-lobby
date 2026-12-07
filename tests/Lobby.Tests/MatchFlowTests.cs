using Lobby.Contracts;
using Microsoft.AspNetCore.SignalR.Client;

namespace Lobby.Tests;

/// <summary>
/// The lobby's side of the browser cases of a match's way from start to end (two-surrender, rematch, stale-end,
/// guest-reloading, one-client, server-dies, spectator, host-leaves), through the hub, with the fake game servers of the factory:
/// what the status of a server tells, the lobby passes on, and the cases need no browser to check it.
/// </summary>
public sealed class MatchFlowTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public MatchFlowTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    internal const string Playing = "\"connected\":true,\"lost\":false,\"waiting\":false,\"inGame\":true";
    internal const string Beaten = "\"connected\":true,\"lost\":false,\"waiting\":false,\"inGame\":true,\"defeated\":true";
    internal const string Won = Playing + ",\"victorious\":true";

    /// <summary>The status of a game of two people, the host on slot 0 and the guest on slot 1.</summary>
    internal static string Status(bool gameOver, string host, string guest) =>
        $"{{\"state\":\"running\",\"logicFrame\":900,\"gameOver\":{(gameOver ? "true" : "false")},\"pauseSecondsLeft\":0,\"spectators\":0," +
        $"\"slots\":[{{\"slot\":0,{host}}},{{\"slot\":1,{guest}}}],\"players\":[]}}";

    /// <summary>Two people in a match (the guest ready), started by the host; the status file of its game server.</summary>
    internal static async Task<(Guid MatchId, GameTicket Host, GameTicket Guest, string Status, FakeLauncher.FakeProcess Server)> TwoPlayAsync(
        LobbyFactory factory, HubConnection hostHub, HubConnection guestHub, string name, int bots = 0)
    {
        TaskCompletionSource<GameTicket> hostTicket = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<GameTicket> guestTicket = Wait.On<GameTicket>(guestHub, nameof(ILobbyClient.GameStarting));
        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest(name, "tournament-tundra", "local", null, null));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        for (int i = 0; i < bots; i++)
            await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 2 + i, BotDifficulty.Easy);
        Guid matchId = await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket host = await Wait.ForAsync(hostTicket);
        GameTicket guest = await Wait.ForAsync(guestTicket);
        string status = Path.Combine(factory.Launcher.Launches.Last().Directory, "server.status.json");
        return (matchId, host, guest, status, factory.Launcher.Processes.Last());
    }

    // two-surrender: of two, one surrenders. The server ends the game for both at once, so the lobby gives both their
    // result on the poll of that status: DEFEAT to the one who surrendered, VICTORY to the other, ratings and all.
    [Fact]
    public async Task OfTwoOneSurrendersAndBothHaveTheirResultsAtOnce()
    {
        AuthResponse host = await _factory.RegisterAsync("SurrHost");
        AuthResponse guest = await _factory.RegisterAsync("SurrGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        TaskCompletionSource<MatchResult> hostEnd = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded));
        TaskCompletionSource<MatchResult> guestEnd = Wait.On<MatchResult>(guestHub, nameof(ILobbyClient.MatchEnded));
        var (_, _, _, status, _) = await TwoPlayAsync(_factory, hostHub, guestHub, "Surrender");
        File.WriteAllText(status, Status(false, Playing, Playing));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        File.WriteAllText(status, Status(true, Won, Beaten));
        MatchResult guestResult = await Wait.ForAsync(guestEnd, 5);
        MatchResult hostResult = await Wait.ForAsync(hostEnd, 5);
        // One poll a second: both within it and the next.
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 2.5);
        Assert.Equal(MatchState.Finished, guestResult.State);
        // The same result for both, the ratings moved.
        foreach (MatchResult result in new[] { hostResult, guestResult })
        {
            Assert.Equal(MatchState.Finished, result.State);
            MatchPlayerResult winner = result.Players.Single(p => p.Login == "SurrHost");
            MatchPlayerResult loser = result.Players.Single(p => p.Login == "SurrGuest");
            Assert.True(winner.Won && winner.RatingAfter > winner.RatingBefore);
            Assert.False(loser.Won);
            Assert.True(loser.RatingAfter < loser.RatingBefore);
        }
    }

    // rematch: four matches in a row, each started as soon as the one before ended; and one that another player starts,
    // with the first among his players, as the first one's ends (failure H): no "still in a match" for either.
    [Fact]
    public async Task MatchesFollowOneAnotherAtOnce()
    {
        AuthResponse first = await _factory.RegisterAsync("RematchA");
        AuthResponse second = await _factory.RegisterAsync("RematchB");
        await using HubConnection hubA = await _factory.ConnectAsync(first.Token);
        await using HubConnection hubB = await _factory.ConnectAsync(second.Token);
        var matches = new HashSet<Guid>();
        for (int round = 0; round < 4; round++)
        {
            // A hosts the even ones, B the odd ones: the other joins.
            (HubConnection host, HubConnection guest) = round % 2 == 0 ? (hubA, hubB) : (hubB, hubA);
            var (matchId, _, _, status, _) = await TwoPlayAsync(_factory, host, guest, "Rematch " + round);
            Assert.True(matches.Add(matchId));
            // The ending of this match: the one of the match before may still be on its way to the host of then.
            TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(guest, nameof(ILobbyClient.MatchEnded), r => r.MatchId == matchId);
            File.WriteAllText(status, Status(true, Won, Beaten));
            Assert.Equal(matchId, (await Wait.ForAsync(ended, 5)).MatchId);
            // The next one starts at once, while this one's server still plays its ending.
        }
        LobbyState state = await hubA.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Null(state.ActiveGame);
        Assert.Equal(4, matches.Count);
    }

    // stale-end: one who surrendered starts his next match while the others still play the old one; when the old one
    // ends, its ending neither reaches him nor takes the place of his new match.
    [Fact]
    public async Task TheEndOfAnOldMatchLeavesTheNewOneAlone()
    {
        AuthResponse host = await _factory.RegisterAsync("StaleHost");
        AuthResponse guest = await _factory.RegisterAsync("StaleGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        var hostEndings = new List<MatchResult>();
        hostHub.On<MatchResult>(nameof(ILobbyClient.MatchEnded), r => { lock (hostEndings) hostEndings.Add(r); });
        TaskCompletionSource<MatchResult> hostOut = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded));
        var (oldMatch, _, _, oldStatus, _) = await TwoPlayAsync(_factory, hostHub, guestHub, "Stale old", bots: 1);
        File.WriteAllText(oldStatus, BotsStatus(false, Beaten, Playing));
        Assert.Equal(MatchState.Running, (await Wait.ForAsync(hostOut, 5)).State);

        // The host starts a new match with a bot while the guest plays on.
        TaskCompletionSource<GameTicket> next = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Stale new", "tournament-tundra", "local", null, null));
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        Guid newMatch = await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket newTicket = await Wait.ForAsync(next);
        Assert.Equal(newMatch, newTicket.MatchId);

        // The old one ends for the guest.
        TaskCompletionSource<MatchResult> guestEnd = Wait.On<MatchResult>(guestHub, nameof(ILobbyClient.MatchEnded), r => r.MatchId == oldMatch);
        File.WriteAllText(oldStatus, BotsStatus(true, Beaten, Beaten));
        Assert.Equal(oldMatch, (await Wait.ForAsync(guestEnd, 5)).MatchId);
        await Task.Delay(1500);
        LobbyState state = await hostHub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Equal(newTicket, state.ActiveGame);
        lock (hostEndings)
            Assert.Equal(MatchState.Running, Assert.Single(hostEndings).State);
    }

    /// <summary>A running game of two people and a bot on slot 2.</summary>
    private static string BotsStatus(bool gameOver, string host, string guest) =>
        $"{{\"state\":\"running\",\"logicFrame\":900,\"gameOver\":{(gameOver ? "true" : "false")},\"pauseSecondsLeft\":0,\"spectators\":0," +
        $"\"slots\":[{{\"slot\":0,{host}}},{{\"slot\":1,{guest}}}]," +
        $"\"players\":[{{\"slot\":0,{(host.Contains("defeated") ? "\"defeated\":true" : "\"defeated\":false")}}}," +
        $"{{\"slot\":1,{(guest.Contains("defeated") ? "\"defeated\":true" : "\"defeated\":false")}}},{{\"slot\":2,\"defeated\":false,\"victorious\":{(gameOver ? "true" : "false")}}}]}}";

    // guest-reloading: the guest's page loads again just as the host starts: its new connection to the lobby has his
    // ticket with the state, and asking for it again gives the same.
    [Fact]
    public async Task AGuestWhosePageLoadsAgainAtTheStartHasHisTicket()
    {
        AuthResponse host = await _factory.RegisterAsync("ReloadHost");
        AuthResponse guest = await _factory.RegisterAsync("ReloadGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        var (matchId, _, guestTicket, _, _) = await TwoPlayAsync(_factory, hostHub, guestHub, "Reload");
        await guestHub.DisposeAsync();

        await using HubConnection again = await _factory.ConnectAsync(guest.Token);
        LobbyState state = await again.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Equal(guestTicket, state.ActiveGame);
        Assert.Equal(guestTicket, await again.InvokeAsync<GameTicket>(LobbyMethods.Rejoin));
        Assert.Contains(state.Matches, m => m.Id == matchId);
    }

    // one-client: the account's lobby opens in a second client outside a match: the newest takes it over at once, and the
    // one before is told SignedInElsewhere and closed. That one's link coming back takes nothing back; its player does.
    [Fact]
    public async Task TheNewestClientTakesTheLobbyOverAndTheOneBeforeOnlyByItsPlayer()
    {
        AuthResponse player = await _factory.RegisterAsync("TwoClients");
        await using HubConnection browser = _factory.Connection(player.Token, "browser");
        TaskCompletionSource<bool> browserOut = Wait.Told(browser, nameof(ILobbyClient.SignedInElsewhere));
        await browser.StartAsync();

        await using HubConnection app = _factory.Connection(player.Token, "app");
        TaskCompletionSource<bool> appOut = Wait.Told(app, nameof(ILobbyClient.SignedInElsewhere));
        await app.StartAsync();
        await Wait.ForAsync(browserOut);
        Assert.Contains("TwoClients", (await app.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Online);

        // The browser's link comes back by itself: the app keeps the lobby.
        await using HubConnection back = _factory.Connection(player.Token, "browser", HubQuery.Resume);
        TaskCompletionSource<bool> backOut = Wait.Told(back, nameof(ILobbyClient.SignedInElsewhere));
        await Wait.StartRefusedAsync(back);
        await Wait.ForAsync(backOut);
        await app.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.False(appOut.Task.IsCompleted, "the app was told to let the lobby go");

        // USE HERE in the browser: the app is told, and the browser has the lobby.
        await using HubConnection taken = _factory.Connection(player.Token, "browser", HubQuery.Take);
        await taken.StartAsync();
        await Wait.ForAsync(appOut);
        Assert.Contains("TwoClients", (await taken.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Online);
    }

    // one-client: during a match, a client that opens takes nothing over: it is told PlayingElsewhere, and the playing one
    // keeps the match. CONTINUE HERE takes it over: the playing one is told SignedInElsewhere, and the new one has the
    // ticket and the ending of the match.
    [Fact]
    public async Task DuringAMatchANewClientWaitsUntilItsPlayerContinuesThere()
    {
        AuthResponse host = await _factory.RegisterAsync("OneClientHost");
        AuthResponse guest = await _factory.RegisterAsync("OneClientGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection playing = _factory.Connection(guest.Token, "browser");
        TaskCompletionSource<bool> playingOut = Wait.Told(playing, nameof(ILobbyClient.SignedInElsewhere));
        await playing.StartAsync();
        var (matchId, _, guestTicket, status, _) = await TwoPlayAsync(_factory, hostHub, playing, "One client");
        File.WriteAllText(status, Status(false, Playing, Playing));

        await using HubConnection opened = _factory.Connection(guest.Token, "app");
        TaskCompletionSource<bool> waits = Wait.Told(opened, nameof(ILobbyClient.PlayingElsewhere));
        await Wait.StartRefusedAsync(opened);
        await Wait.ForAsync(waits);
        Assert.Equal(guestTicket, (await playing.InvokeAsync<LobbyState>(LobbyMethods.GetState)).ActiveGame);
        Assert.False(playingOut.Task.IsCompleted, "the playing client was told to let the lobby go");

        await using HubConnection app = _factory.Connection(guest.Token, "app", HubQuery.Take);
        TaskCompletionSource<MatchResult> appEnd = Wait.On<MatchResult>(app, nameof(ILobbyClient.MatchEnded));
        await app.StartAsync();
        await Wait.ForAsync(playingOut);
        Assert.Equal(guestTicket, (await app.InvokeAsync<LobbyState>(LobbyMethods.GetState)).ActiveGame);
        Assert.Equal(guestTicket, await app.InvokeAsync<GameTicket>(LobbyMethods.Rejoin));

        File.WriteAllText(status, Status(true, Won, Beaten));
        Assert.Equal(matchId, (await Wait.ForAsync(appEnd, 5)).MatchId);
    }

    // server-dies: the game server crashed with the match on: NO RESULT for both, and each starts a new match at once.
    [Fact]
    public async Task AfterAServerDiedTheNextMatchStartsAtOnce()
    {
        AuthResponse host = await _factory.RegisterAsync("DiesHost");
        AuthResponse guest = await _factory.RegisterAsync("DiesGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        TaskCompletionSource<MatchResult> hostEnd = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded));
        var (_, _, _, status, server) = await TwoPlayAsync(_factory, hostHub, guestHub, "Dies");
        File.WriteAllText(status, Status(false, Playing, Playing));
        server.HasExited = true;
        MatchResult result = await Wait.ForAsync(hostEnd, 5);
        Assert.Equal(MatchState.Abandoned, result.State);
        Assert.True(result.ServerFailed);
        Assert.All(result.Players, p => Assert.False(p.Won));

        var (next, _, _, _, _) = await TwoPlayAsync(_factory, hostHub, guestHub, "Dies again");
        Assert.Equal(next, (await hostHub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).ActiveGame?.MatchId);
    }

    // spectator: one watches, stops (his page leaves the relay), watches again with a new ticket of the same seat, and
    // gets the end once, as a spectator's.
    [Fact]
    public async Task ASpectatorWatchesAgainAndGetsTheEndOnce()
    {
        AuthResponse host = await _factory.RegisterAsync("WatchedHost");
        AuthResponse guest = await _factory.RegisterAsync("WatchedGuest");
        AuthResponse watcher = await _factory.RegisterAsync("Watcher");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        await using HubConnection watcherHub = await _factory.ConnectAsync(watcher.Token);
        var endings = new List<MatchResult>();
        watcherHub.On<MatchResult>(nameof(ILobbyClient.MatchEnded), r => { lock (endings) endings.Add(r); });
        var (matchId, _, _, status, _) = await TwoPlayAsync(_factory, hostHub, guestHub, "Watched");
        File.WriteAllText(status, Status(false, Playing, Playing));

        GameTicket first = await watcherHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId);
        GameTicket again = await watcherHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId);
        Assert.True(first.Spectator && again.Spectator);
        Assert.Equal(first.Slot, again.Slot);
        Assert.Equal(first.RelayPath, again.RelayPath);

        TaskCompletionSource<MatchResult> watchedEnd = Wait.On<MatchResult>(watcherHub, nameof(ILobbyClient.MatchEnded));
        File.WriteAllText(status, Status(true, Won, Beaten));
        MatchResult end = await Wait.ForAsync(watchedEnd, 5);
        Assert.True(end.Watched);
        Assert.Equal(matchId, end.MatchId);
        await Task.Delay(1500);
        lock (endings)
            Assert.Single(endings);
    }

    // host-leaves: the host leaves his room before the start; the guest hosts it and can start a match at once.
    [Fact]
    public async Task WhenTheHostLeavesBeforeTheStartTheGuestHostsAndPlays()
    {
        AuthResponse host = await _factory.RegisterAsync("LeavingHost");
        AuthResponse guest = await _factory.RegisterAsync("StayingGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Left", "tournament-tundra", "local", null, null));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        TaskCompletionSource<RoomInfo> hosted = Wait.On<RoomInfo>(guestHub, nameof(ILobbyClient.RoomChanged), r => r.Id == room.Id && r.Host == "StayingGuest");
        Assert.True(await hostHub.InvokeAsync<bool>(LobbyMethods.LeaveRoom));
        RoomInfo now = await Wait.ForAsync(hosted, 5);
        Assert.Equal(1, now.Players);

        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(guestHub, nameof(ILobbyClient.GameStarting));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, now.Slots.First(s => s.State == SlotState.Open).Index, BotDifficulty.Easy);
        Guid matchId = await guestHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        Assert.Equal(matchId, (await Wait.ForAsync(ticket)).MatchId);
        Assert.Null((await hostHub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).ActiveGame);
    }
}

/// <summary>
/// lobby-restart, lobby-restart-ended: the lobby service starts again (a second lobby on the folder of the first: its
/// database and the folders of its games) while a match runs, or just after one ended. The game servers ran on.
/// </summary>
public sealed class LobbyRestartTests
{
    // lobby-restart: the match runs on through the restart: the player has his ticket again, the lobby follows the game
    // and gives the result at its end, and a new match starts after it.
    [Fact]
    public async Task AMatchRunsOnThroughARestartOfTheLobby()
    {
        string root = Path.Combine(Path.GetTempPath(), "lobby-tests", Guid.NewGuid().ToString("N"));
        AuthResponse host;
        AuthResponse guest;
        Guid matchId;
        GameTicket hostTicket;
        string status;
        await using (var before = new RestartedLobbyFactory(root, keep: true))
        {
            host = await before.RegisterAsync("RestartHost");
            guest = await before.RegisterAsync("RestartGuest");
            await using HubConnection hostHub = await before.ConnectAsync(host.Token);
            await using HubConnection guestHub = await before.ConnectAsync(guest.Token);
            TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(hostHub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Running);
            (matchId, hostTicket, _, status, _) = await MatchFlowTests.TwoPlayAsync(before, hostHub, guestHub, "Restart");
            File.WriteAllText(status, MatchFlowTests.Status(false, MatchFlowTests.Playing, MatchFlowTests.Playing));
            await Wait.ForAsync(running);
        }

        await using var after = new RestartedLobbyFactory(root, keep: false);
        await using HubConnection hostAgain = await after.ConnectAsync(host.Token);
        await using HubConnection guestAgain = await after.ConnectAsync(guest.Token);
        LobbyState state = await hostAgain.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Equal(hostTicket.Token, state.ActiveGame?.Token);
        Assert.Contains(state.Matches, m => m.Id == matchId);

        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hostAgain, nameof(ILobbyClient.MatchEnded));
        File.WriteAllText(status, MatchFlowTests.Status(true, MatchFlowTests.Won, MatchFlowTests.Beaten));
        MatchResult result = await Wait.ForAsync(ended, 5);
        Assert.Equal(MatchState.Finished, result.State);
        Assert.True(result.Players.Single(p => p.Login == "RestartHost").Won);

        var (next, _, _, _, _) = await MatchFlowTests.TwoPlayAsync(after, hostAgain, guestAgain, "After the restart");
        Assert.NotEqual(matchId, next);
    }

    // lobby-restart-ended: the lobby starts again just after a match ended: nobody is held in it, and a new match starts
    // at once.
    [Fact]
    public async Task AfterARestartJustAfterAnEndANewMatchStartsAtOnce()
    {
        string root = Path.Combine(Path.GetTempPath(), "lobby-tests", Guid.NewGuid().ToString("N"));
        AuthResponse host;
        AuthResponse guest;
        Guid matchId;
        await using (var before = new RestartedLobbyFactory(root, keep: true))
        {
            host = await before.RegisterAsync("EndedHost");
            guest = await before.RegisterAsync("EndedGuest");
            await using HubConnection hostHub = await before.ConnectAsync(host.Token);
            await using HubConnection guestHub = await before.ConnectAsync(guest.Token);
            TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded));
            string status;
            (matchId, _, _, status, _) = await MatchFlowTests.TwoPlayAsync(before, hostHub, guestHub, "Ended");
            File.WriteAllText(status, MatchFlowTests.Status(true, MatchFlowTests.Won, MatchFlowTests.Beaten));
            Assert.Equal(MatchState.Finished, (await Wait.ForAsync(ended, 5)).State);
        }

        await using var after = new RestartedLobbyFactory(root, keep: false);
        await using HubConnection hostAgain = await after.ConnectAsync(host.Token);
        await using HubConnection guestAgain = await after.ConnectAsync(guest.Token);
        LobbyState state = await hostAgain.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Null(state.ActiveGame);
        Assert.DoesNotContain(state.Matches, m => m.Id == matchId);
        var (next, _, _, _, _) = await MatchFlowTests.TwoPlayAsync(after, hostAgain, guestAgain, "Right after");
        Assert.NotEqual(matchId, next);
    }
}
