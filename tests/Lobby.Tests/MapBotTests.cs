using System.Net.Http.Json;
using Lobby.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace Lobby.Tests;

/// <summary>A lobby with stand-ins of three AOD maps, whose entries in maps.json name the bot that each needs.</summary>
public sealed class AodLobbyFactory : LobbyFactory
{
    /// <summary>Five places, a GLA bot at the fifth start, of a difficulty that its scripts do not read.</summary>
    public const string Retreat = "aod-enemy-retreat-v3";
    /// <summary>Five places, a GLA bot whose difficulty sets the goal of the scripts.</summary>
    public const string Massacre = "aod-massacre-final";
    /// <summary>Four places, the bot in the fourth.</summary>
    public const string Retaliation = "aod-the-gla-retaliation-final-v5-gla-ai";

    protected override void Configure(IWebHostBuilder builder)
    {
        foreach (string folder in new[] { "AOD Enemy Retreat v3 by Twinsen", "AOD - Massacre Final! By Twinsen", "AOD - The GLA Retaliation Final v5 (GLA AI) By Twinsen" })
        {
            string directory = Path.Combine(CustomMapsDirectory, folder);
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, folder + ".map"), CustomMapBytes);
        }
    }
}

/// <summary>
/// An AOD map is played against the one bot that its scripts are written for: a room on it has that bot in its slot by
/// itself, of the map's army, start and team, and keeps it there. Only its color changes, and its difficulty where the
/// map's scripts read it. On another map its slot is free again.
/// </summary>
public sealed class MapBotTests : IClassFixture<AodLobbyFactory>
{
    private readonly AodLobbyFactory _factory;

    public MapBotTests(AodLobbyFactory factory)
    {
        _factory = factory;
    }

    private static async Task<string> ErrorOf(Func<Task> call) => (await Assert.ThrowsAsync<HubException>(call)).Message;

    [Fact]
    public async Task TheMapsTellTheirBots()
    {
        List<MapInfo> maps = (await _factory.CreateClient().GetFromJsonAsync<List<MapInfo>>(LobbyRoutes.Maps))!;
        Assert.Equal(new MapBot(4, Army.Gla, 4, -1, false), maps.Single(m => m.Id == AodLobbyFactory.Retreat).Bot);
        Assert.Equal(new MapBot(4, Army.Gla, 4, -1, true), maps.Single(m => m.Id == AodLobbyFactory.Massacre).Bot);
        Assert.Equal(new MapBot(3, Army.Gla, 3, -1, false), maps.Single(m => m.Id == AodLobbyFactory.Retaliation).Bot);
        Assert.Null(maps.Single(m => m.Id == "tournament-desert").Bot);
    }

    [Fact]
    public async Task TheRoomHasTheMapsBotLockedInItsSlot()
    {
        AuthResponse host = await _factory.RegisterAsync("AodHost");
        AuthResponse guest = await _factory.RegisterAsync("AodGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);

        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Defense", AodLobbyFactory.Retreat, "local", null, null));
        Assert.Equal(("AodHost", SlotState.Player), (room.Slots[0].Login, room.Slots[0].State));
        SlotInfo bot = room.Slots[4];
        Assert.Equal((SlotState.Bot, true, Army.Gla, 4, -1, true, BotDifficulty.Hard), (bot.State, bot.Locked, bot.Army, bot.StartPosition, bot.Team, bot.Ready, bot.Bot));
        Assert.Single(room.Slots, s => s.Locked);
        Assert.False(room.Settings.Rated);

        // It stays, with the map's army, team and start, and the difficulty that its scripts do not read.
        Assert.Contains("bot_locked", await ErrorOf(() => hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 4, null)));
        Assert.Contains("bot_locked", await ErrorOf(() => hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 4, BotDifficulty.Easy)));
        Assert.Contains("bot_locked", await ErrorOf(() => hostHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeBot, 4, new SlotChange(Army: Army.GlaToxin))));
        Assert.Contains("bot_locked", await ErrorOf(() => hostHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeBot, 4, new SlotChange(Team: 1))));
        Assert.Contains("bot_locked", await ErrorOf(() => hostHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeBot, 4, new SlotChange(StartPosition: 0))));
        // Its color is the host's choice; what it has already is no change.
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeBot, 4, new SlotChange(Army.Gla, 5, -1, 4));
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 4, BotDifficulty.Hard);
        Assert.Equal((5, Army.Gla, true), (room.Slots[4].Color, room.Slots[4].Army, room.Slots[4].Locked));

        // A guest comes into a free place, not the bot's, and cannot start where it starts.
        room = await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        Assert.Equal("AodGuest", room.Slots[1].Login);
        Assert.Contains("start_taken", await ErrorOf(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(StartPosition: 4))));
        Assert.Contains("not_host", await ErrorOf(() => guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 4, null)));

        // Another AOD map: its bot, whose difficulty the host picks, as its scripts read it.
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, AodLobbyFactory.Massacre);
        Assert.Equal((SlotState.Bot, true, -1), (room.Slots[4].State, room.Slots[4].Locked, room.Slots[4].Color));
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 4, BotDifficulty.Easy);
        Assert.Equal(BotDifficulty.Easy, room.Slots[4].Bot);
        Assert.Contains("bot_locked", await ErrorOf(() => hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 4, null)));

        // A map with four places has its bot in the fourth.
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, AodLobbyFactory.Retaliation);
        Assert.Equal((SlotState.Bot, true, 3), (room.Slots[3].State, room.Slots[3].Locked, room.Slots[3].StartPosition));
        Assert.Equal(SlotState.Closed, room.Slots[4].State);
        Assert.Equal(3, room.Players);

        // On a map of the game the bot goes, and its place is open.
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, "twilight-flame");
        Assert.Equal(SlotState.Open, room.Slots[3].State);
        Assert.DoesNotContain(room.Slots, s => s.Locked || s.State == SlotState.Bot);
        Assert.Equal(2, room.Players);
    }

    [Fact]
    public async Task WhoeverIsInTheBotsPlaceGivesWay()
    {
        AuthResponse host = await _factory.RegisterAsync("PlaceHost");
        AuthResponse guest = await _factory.RegisterAsync("PlaceGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);

        // Bots in the second to the fourth place, the guest in the fifth.
        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Places", "twilight-flame", "local", null, null));
        for (int slot = 1; slot <= 3; ++slot)
            await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, slot, BotDifficulty.Easy);
        room = await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        Assert.Equal("PlaceGuest", room.Slots[4].Login);

        // Five in the room and the map's bot would be six on a map of five.
        Assert.Contains("map_too_small", await ErrorOf(() => hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, AodLobbyFactory.Retreat)));
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 3, null);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, AodLobbyFactory.Retreat);
        // The guest moves into the free fourth place, and the map's bot takes the fifth.
        Assert.Equal(("PlaceGuest", 0), (room.Slots[3].Login, room.Slots[3].MapProgress));
        Assert.Equal((SlotState.Bot, true, Army.Gla), (room.Slots[4].State, room.Slots[4].Locked, room.Slots[4].Army));
        Assert.Equal(5, room.Players);

        // A bot of the host in that place gives way to the map's.
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, "twilight-flame");
        Assert.Equal(SlotState.Open, room.Slots[4].State);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 4, BotDifficulty.Easy);
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeBot, 4, new SlotChange(Army.China, 6, 2, 0));
        room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.SetMap, AodLobbyFactory.Retreat);
        SlotInfo bot = room.Slots[4];
        Assert.Equal((true, Army.Gla, -1, 4, BotDifficulty.Hard), (bot.Locked, bot.Army, bot.Team, bot.StartPosition, bot.Bot));
        Assert.Equal(5, room.Players);
    }

    [Fact]
    public async Task TheMatchHasTheBotOfTheMap()
    {
        AuthResponse host = await _factory.RegisterAsync("AodMatchHost");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));

        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Alone", AodLobbyFactory.Retreat, "local", null, null));
        await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeBot, 4, new SlotChange(Color: 5));
        await hostHub.InvokeAsync<int>(LobbyMethods.SetMapProgress, 100);
        await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        GameTicket game = await Wait.ForAsync(ticket);
        // The fifth slot: a hard GLA at the fifth start, of no team.
        string[] slots = game.GameOptions[(game.GameOptions.IndexOf(";S=", StringComparison.Ordinal) + 3)..].Split(':');
        Assert.Equal("CH,5,4,4,-1", slots[4]);
    }
}
