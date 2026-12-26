using Lobby.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;

namespace Lobby.Tests;

/// <summary>The host removes a player from his room, and bans him from all of his rooms, his matches and his chat (BanList).</summary>
public sealed class BanTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public BanTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    private static async Task<string> RefusalAsync(Func<Task> call) => (await Assert.ThrowsAsync<HubException>(call)).Message;

    private static CreateRoomRequest NewRoom(string name) => new(name, "tournament-tundra", "local", null, null);

    private static TaskCompletionSource<(string Room, bool Banned)> Removed(HubConnection hub)
    {
        var source = new TaskCompletionSource<(string, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<string, bool>(nameof(ILobbyClient.RemovedFromRoom), (room, banned) => source.TrySetResult((room, banned)));
        return source;
    }

    private static List<string> Texts(HubConnection hub)
    {
        var texts = new List<string>();
        hub.On<ChatMessage>(nameof(ILobbyClient.Chat), m =>
        {
            lock (texts)
                texts.Add(m.Text);
        });
        return texts;
    }

    /// <summary>What a client heard once the last text came, which is sent after all the others.</summary>
    private static async Task<List<string>> UntilAsync(List<string> texts, string last)
    {
        for (int i = 0; i < 200; ++i)
        {
            lock (texts)
            {
                if (texts.Contains(last))
                    return texts.ToList();
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Did not hear: " + last);
    }

    [Fact]
    public async Task TheHostRemovesAPlayerWhoMayComeAgain()
    {
        AuthResponse host = await _factory.RegisterAsync("KickHost");
        AuthResponse guest = await _factory.RegisterAsync("KickGuest");
        AuthResponse other = await _factory.RegisterAsync("KickOther");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        await using HubConnection otherHub = await _factory.ConnectAsync(other.Token);
        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, NewRoom("Kick"));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await otherHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);

        // Only the host does, and not himself.
        Assert.Contains("not_host", await RefusalAsync(() => guestHub.InvokeAsync<bool>(LobbyMethods.KickPlayer, other.User.Id)));
        Assert.Contains("own_kick", await RefusalAsync(() => hostHub.InvokeAsync<bool>(LobbyMethods.KickPlayer, host.User.Id)));

        TaskCompletionSource<Guid> closed = Wait.On<Guid>(guestHub, nameof(ILobbyClient.RoomClosed));
        TaskCompletionSource<(string Room, bool Banned)> removed = Removed(guestHub);
        TaskCompletionSource<RoomInfo> changed = Wait.On<RoomInfo>(otherHub, nameof(ILobbyClient.RoomChanged));
        List<string> heard = Texts(guestHub);
        Assert.True(await hostHub.InvokeAsync<bool>(LobbyMethods.KickPlayer, guest.User.Id));
        Assert.Equal(room.Id, await Wait.ForAsync(closed));
        Assert.Equal(("Kick", false), await Wait.ForAsync(removed));
        RoomInfo after = await Wait.ForAsync(changed);
        Assert.Equal(new Guid?[] { host.User.Id, null, other.User.Id }, after.Slots.Take(3).Select(s => s.UserId));
        Assert.Equal(SlotState.Open, after.Slots[1].State);
        Assert.Null((await guestHub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).MyRoom);

        // The room's chat is no longer his.
        await hostHub.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.ForRoom(room.Id), "in the room");
        await hostHub.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.Global, "to all");
        Assert.Equal(new[] { "to all" }, await UntilAsync(heard, "to all"));

        // One who is gone already is no error; and he comes again.
        Assert.False(await hostHub.InvokeAsync<bool>(LobbyMethods.KickPlayer, guest.User.Id));
        RoomInfo again = await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        Assert.Equal(3, again.Players);
    }

    [Fact]
    public async Task ABannedPlayerComesIntoNoRoomOfTheHostUntilTheBanGoes()
    {
        AuthResponse host = await _factory.RegisterAsync("BanHost");
        AuthResponse guest = await _factory.RegisterAsync("BanGuest");
        AuthResponse third = await _factory.RegisterAsync("BanThird");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        await using HubConnection thirdHub = await _factory.ConnectAsync(third.Token);
        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, NewRoom("Ban"));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);

        TaskCompletionSource<(string Room, bool Banned)> removed = Removed(guestHub);
        var bans = await hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.BanPlayer, guest.User.Id);
        Assert.Equal((guest.User.Id, "BanGuest"), (Assert.Single(bans).UserId, bans[0].Login));
        Assert.Equal(("Ban", true), await Wait.ForAsync(removed));
        Assert.Contains("banned: ", await RefusalAsync(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null)));

        // The next room of the host as well; pressed again it stays one ban.
        await hostHub.InvokeAsync<bool>(LobbyMethods.LeaveRoom);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, NewRoom("Ban 2"));
        Assert.Contains("banned: ", await RefusalAsync(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null)));
        Assert.Single(await hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.BanPlayer, guest.User.Id));

        // The ban is the host's own: a room of another one takes both, and the banned one has none himself.
        await hostHub.InvokeAsync<bool>(LobbyMethods.LeaveRoom);
        RoomInfo others = await thirdHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, NewRoom("Third"));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, others.Id, null);
        Assert.Equal(3, (await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, others.Id, null)).Players);
        Assert.Empty(await guestHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.GetBans));
        // Banned where the one who bans is not the host, a player stays in the room.
        Assert.Single(await hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.BanPlayer, guest.User.Id));
        Assert.Equal(others.Id, (await guestHub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).MyRoom?.Id);

        Assert.Contains("own_ban", await RefusalAsync(() => hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.BanPlayer, host.User.Id)));
        Assert.Contains("unknown_player", await RefusalAsync(() => hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.BanPlayer, Guid.NewGuid())));

        // The ban taken away.
        await hostHub.InvokeAsync<bool>(LobbyMethods.LeaveRoom);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, NewRoom("Ban 3"));
        Assert.Empty(await hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.UnbanPlayer, guest.User.Id));
        Assert.Equal(room.Id, (await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null)).Id);
    }

    [Fact]
    public async Task WhatABannedPlayerWritesDoesNotReachTheOneWhoBannedHim()
    {
        AuthResponse host = await _factory.RegisterAsync("MuteHost");
        AuthResponse pest = await _factory.RegisterAsync("MutePest");
        AuthResponse third = await _factory.RegisterAsync("MuteThird");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection pestHub = await _factory.ConnectAsync(pest.Token);
        await using HubConnection thirdHub = await _factory.ConnectAsync(third.Token);
        await hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.BanPlayer, pest.User.Id);
        RoomInfo room = await thirdHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, NewRoom("Mute"));
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await pestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);

        List<string> inHost = Texts(hostHub), inThird = Texts(thirdHub), inPest = Texts(pestHub);
        string polish = ChatChannels.ForLanguage("pl");
        await pestHub.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.Global, "pest global");
        await pestHub.InvokeAsync<bool>(LobbyMethods.SendChat, polish, "pest polish");
        await pestHub.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.ForRoom(room.Id), "pest room");

        // In a match of the third one the same.
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        await pestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        Guid matchId = await thirdHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        await pestHub.InvokeAsync<bool>(LobbyMethods.SendChat, ChatChannels.ForMatch(matchId), "pest match");
        await hostHub.InvokeAsync<bool>(LobbyMethods.SendChat, polish, "host polish");

        Assert.Equal(new[] { "host polish" }, await UntilAsync(inHost, "host polish"));
        string[] all = { "pest global", "pest polish", "pest room", "pest match", "host polish" };
        Assert.Equal(all, await UntilAsync(inThird, "host polish"));
        Assert.Equal(all, await UntilAsync(inPest, "host polish"));

        // Nor from the talk of before, until the ban goes.
        async Task<string[]> HistoryAsync(HubConnection hub) =>
            (await hub.InvokeAsync<IReadOnlyList<ChatMessage>>(LobbyMethods.GetChatHistory, polish)).Select(m => m.Text).ToArray();
        Assert.Equal(new[] { "host polish" }, await HistoryAsync(hostHub));
        Assert.Equal(new[] { "pest polish", "host polish" }, await HistoryAsync(thirdHub));
        await hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.UnbanPlayer, pest.User.Id);
        Assert.Equal(new[] { "pest polish", "host polish" }, await HistoryAsync(hostHub));
    }

    [Fact]
    public async Task ABannedPlayerWatchesNoMatchOfTheHost()
    {
        AuthResponse host = await _factory.RegisterAsync("WatchHost");
        AuthResponse guest = await _factory.RegisterAsync("WatchGuest");
        AuthResponse pest = await _factory.RegisterAsync("WatchPest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        await using HubConnection pestHub = await _factory.ConnectAsync(pest.Token);
        await hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.BanPlayer, pest.User.Id);
        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, NewRoom("Watch"));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        Guid matchId = await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);

        Assert.Contains("banned: ", await RefusalAsync(() => pestHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId)));
        await hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.UnbanPlayer, pest.User.Id);
        Assert.True((await pestHub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, matchId)).Spectator);
    }

    /// <summary>A lobby that starts again has the bans, also on a database of before them, which has no table for them.</summary>
    [Fact]
    public async Task TheBansOutliveARestartAndComeToAnOldDatabase()
    {
        string root = Path.Combine(Path.GetTempPath(), "lobby-tests", Guid.NewGuid().ToString("N"));
        AuthResponse host, guest;
        await using (var first = new RestartedLobbyFactory(root, keep: true))
        {
            host = await first.RegisterAsync("KeepHost");
            guest = await first.RegisterAsync("KeepGuest");
        }
        SqliteConnection.ClearAllPools();
        await using (var old = new SqliteConnection("Data Source=" + Path.Combine(root, "lobby.db")))
        {
            await old.OpenAsync();
            SqliteCommand drop = old.CreateCommand();
            drop.CommandText = """DROP TABLE "Bans"; ALTER TABLE "Matches" DROP COLUMN "Host";""";
            await drop.ExecuteNonQueryAsync();
        }
        await using (var second = new RestartedLobbyFactory(root, keep: true))
        {
            await using HubConnection hub = await second.ConnectAsync(host.Token);
            Assert.Single(await hub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.BanPlayer, guest.User.Id));
        }
        await using (var third = new RestartedLobbyFactory(root, keep: false))
        {
            await using HubConnection hostHub = await third.ConnectAsync(host.Token);
            await using HubConnection guestHub = await third.ConnectAsync(guest.Token);
            Assert.Equal("KeepGuest", Assert.Single(await hostHub.InvokeAsync<IReadOnlyList<BannedPlayer>>(LobbyMethods.GetBans)).Login);
            RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, NewRoom("Keep"));
            Assert.Contains("banned: ", await RefusalAsync(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null)));
        }
    }
}
