using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lobby.Tests;

/// <summary>
/// The saved games of the matches (SavedGames): the saves that the status of a game server names, the list of a player, a room
/// that plays on from a save with each person of its match in his place, and the autosave of a match whose server went down.
/// </summary>
public sealed class SavedGameTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public SavedGameTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    internal static string Save(string file, string kind, long frame, long savedAt, int slot = -1) =>
        $"{{\"file\":\"{file}\",\"kind\":\"{kind}\",\"logicFrame\":{frame},\"seconds\":{frame / 30},\"bytes\":600000,\"savedAt\":{savedAt},\"slot\":{slot},\"defeated\":[]}}";

    private static string StatusWith(bool gameOver, string saves) =>
        $"{{\"state\":\"running\",\"logicFrame\":900,\"gameOver\":{(gameOver ? "true" : "false")},\"pauseSecondsLeft\":0,\"spectators\":0," +
        $"\"slots\":[{{\"slot\":0,{MatchFlowTests.Playing}}},{{\"slot\":1,{MatchFlowTests.Playing}}}],\"players\":[],\"saves\":[{saves}]}}";

    private static async Task<IReadOnlyList<SavedGameInfo>> SavedAsync(HubConnection hub, Func<IReadOnlyList<SavedGameInfo>, bool> until)
    {
        DateTime end = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (true)
        {
            IReadOnlyList<SavedGameInfo> list = await hub.InvokeAsync<IReadOnlyList<SavedGameInfo>>(LobbyMethods.GetSavedGames);
            if (until(list))
                return list;
            Assert.True(DateTime.UtcNow < end, "The saved games did not come.");
            await Task.Delay(200);
        }
    }

    // Two people and a bot play; one of them saves, then they save and exit. Both have the save, nobody else; each takes his
    // place in the room of the save, which changes nothing, and the match goes on from the file with the options of the first.
    [Fact]
    public async Task ASaveIsListedForThePlayersOfItsMatchAndPlaysOnWithThemInTheirPlaces()
    {
        AuthResponse host = await _factory.RegisterAsync("SaveHost");
        AuthResponse guest = await _factory.RegisterAsync("SaveGuest");
        AuthResponse other = await _factory.RegisterAsync("SaveOther");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        await using HubConnection otherHub = await _factory.ConnectAsync(other.Token);
        TaskCompletionSource<MatchInfo> saved = Wait.On<MatchInfo>(hostHub, nameof(ILobbyClient.MatchChanged), m => m.LastSaveFrame == 900);
        var (matchId, _, _, status, _) = await MatchFlowTests.TwoPlayAsync(_factory, hostHub, guestHub, "Saved", bots: 1);
        string directory = Path.GetDirectoryName(status)!;
        string options = File.ReadAllLines(Path.Combine(directory, "server.cfg")).Single(l => l.StartsWith("gameOptions=", StringComparison.Ordinal));

        File.WriteAllText(status, StatusWith(false, Save("save-900.sav", "manual", 900, 1766300000, slot: 0) + "," + Save("autosave.sav", "auto", 900, 1766300001)));
        await Wait.ForAsync(saved);
        // The match runs: its saves wait for its end.
        Assert.Empty(await hostHub.InvokeAsync<IReadOnlyList<SavedGameInfo>>(LobbyMethods.GetSavedGames));

        // The players save and exit: the match ends as saved.
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded));
        File.WriteAllText(status, StatusWith(false, Save("save-900.sav", "manual", 900, 1766300000, slot: 0) + "," + Save("autosave.sav", "auto", 900, 1766300001))
            .Replace("\"state\":\"running\"", "\"state\":\"finished\"").Replace("}]}", "}],\"savedExit\":\"save-900\"}"));
        Assert.Equal(MatchState.Saved, (await Wait.ForAsync(ended)).State);

        // The save of the player, and not the autosave of a match that ended.
        SavedGameInfo save = (await SavedAsync(hostHub, l => l.Count == 1)).Single();
        Assert.False(save.Autosave);
        Assert.Equal(matchId, save.MatchId);
        Assert.Equal(30, save.Seconds);
        Assert.Equal(new[] { "SaveHost", "SaveGuest", "" }, save.Players.OrderBy(p => p.Slot).Select(p => p.Name));
        Assert.Equal(BotDifficulty.Easy, save.Players.Single(p => p.Slot == 2).Bot);
        Assert.Equal(save.Id, (await SavedAsync(guestHub, l => l.Count == 1)).Single().Id);
        Assert.Empty(await otherHub.InvokeAsync<IReadOnlyList<SavedGameInfo>>(LobbyMethods.GetSavedGames));

        // The file of the save is where the game server wrote it, beside its game.
        Directory.CreateDirectory(Path.Combine(directory, "saves"));
        File.WriteAllText(Path.Combine(directory, "saves", "save-900.sav"), "the world");

        HubException notTheirs = await Assert.ThrowsAsync<HubException>(() => otherHub.InvokeAsync<RoomInfo>(LobbyMethods.ResumeSavedGame, save.Id));
        Assert.Contains("not_your_save", notTheirs.Message);
        RoomInfo room = await hostHub.InvokeAsync<RoomInfo>(LobbyMethods.ResumeSavedGame, save.Id);
        Assert.Equal(save.Id, room.Resume);
        Assert.Equal("SaveHost", room.Slots[0].Login);
        Assert.Equal(SlotState.Player, room.Slots[0].State);
        Assert.Equal((SlotState.Open, "SaveGuest"), (room.Slots[1].State, room.Slots[1].Login));
        Assert.Equal(SlotState.Bot, room.Slots[2].State);
        Assert.All(room.Slots.Take(3), slot => Assert.True(slot.Locked));

        // Another player has no place in it, and nothing of the save changes.
        HubException reserved = await Assert.ThrowsAsync<HubException>(() => otherHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null));
        Assert.Contains("resume_reserved", reserved.Message);
        HubException fixedSlot = await Assert.ThrowsAsync<HubException>(() => hostHub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Team: 3)));
        Assert.Contains("resume_fixed", fixedSlot.Message);
        HubException missing = await Assert.ThrowsAsync<HubException>(() => hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame));
        Assert.Contains("resume_missing", missing.Message);

        RoomInfo joined = await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        Assert.Equal((SlotState.Player, "SaveGuest"), (joined.Slots[1].State, joined.Slots[1].Login));
        await guestHub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hostHub, nameof(ILobbyClient.GameStarting));
        Guid resumed = await hostHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        Assert.NotEqual(matchId, resumed);
        string[] config = File.ReadAllLines(_factory.Launcher.Launches.Last().Config);
        Assert.Contains(options, config);
        Assert.Equal(Path.GetFullPath(Path.Combine(directory, "saves", "save-900.sav")),
            config.Single(l => l.StartsWith("loadGame=", StringComparison.Ordinal))["loadGame=".Length..]);
    }

    // Every player agreed to save and exit: the match ends as saved, nobody wins or loses, the ratings stay, and the save
    // of its end is listed to play on from.
    [Fact]
    public async Task AMatchThatThePlayersSavedAndExitedEndsAsSaved()
    {
        AuthResponse host = await _factory.RegisterAsync("ExitHost");
        AuthResponse guest = await _factory.RegisterAsync("ExitGuest");
        await using HubConnection hostHub = await _factory.ConnectAsync(host.Token);
        await using HubConnection guestHub = await _factory.ConnectAsync(guest.Token);
        var (matchId, _, _, status, _) = await MatchFlowTests.TwoPlayAsync(_factory, hostHub, guestHub, "SaveExit");

        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hostHub, nameof(ILobbyClient.MatchEnded));
        string finished = StatusWith(false, Save("save-1800.sav", "manual", 1800, 1766300200, slot: 1))
            .Replace("\"state\":\"running\"", "\"state\":\"finished\"").Replace("}]}", "}],\"savedExit\":\"save-1800\"}");
        Assert.Contains("\"savedExit\":\"save-1800\"", finished);
        File.WriteAllText(status, finished);
        MatchResult result = await Wait.ForAsync(ended);

        Assert.Equal(MatchState.Saved, result.State);
        Assert.False(result.ServerFailed);
        Assert.All(result.Players, p => Assert.False(p.Won));
        Assert.All(result.Players, p => Assert.Equal(p.RatingBefore, p.RatingAfter));
        SavedGameInfo save = (await SavedAsync(hostHub, l => l.Count == 1)).Single();
        Assert.Equal(matchId, save.MatchId);
        Assert.False(save.Autosave);
        Assert.Equal(60, save.Seconds);
        Assert.Equal(save.Id, (await SavedAsync(guestHub, l => l.Count == 1)).Single().Id);

        using IServiceScope scope = _factory.Services.CreateScope();
        LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
        MatchRecord record = db.Matches.Include(m => m.Players).Single(m => m.Id == matchId);
        Assert.Equal(MatchState.Saved, record.State);
        Assert.All(record.Players, p => Assert.Equal("saved", p.Result));
    }

    // The game server of a match went down: its autosave is the way back to it. A match that ended keeps none.
    [Fact]
    public async Task TheAutosaveOfAMatchWhoseServerWentDownIsListed()
    {
        AuthResponse host = await _factory.RegisterAsync("CrashSaver");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Running);
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("CrashSaver", "tournament-tundra", "local", null, null));
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        string directory = _factory.Launcher.Launches.Last().Directory;
        FakeLauncher.FakeProcess process = _factory.Launcher.Processes.Last();
        File.WriteAllText(Path.Combine(directory, "server.status.json"), "{\"state\":\"running\",\"logicFrame\":900,\"gameOver\":false," +
            "\"slots\":[{\"slot\":0,\"connected\":true,\"inGame\":true}],\"saves\":[" + Save("autosave.sav", "auto", 900, 1766300100) + "]}");
        await Wait.ForAsync(running);
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        process.HasExited = true;
        Assert.True((await Wait.ForAsync(ended)).ServerFailed);
        SavedGameInfo save = (await SavedAsync(hub, l => l.Count == 1)).Single();
        Assert.True(save.Autosave);
        Assert.Equal("CrashSaver", save.Name);

        // The player lets it go.
        Assert.True(await hub.InvokeAsync<bool>(LobbyMethods.DeleteSavedGame, save.Id));
        Assert.Empty(await hub.InvokeAsync<IReadOnlyList<SavedGameInfo>>(LobbyMethods.GetSavedGames));
    }

    private const string SoloSlots = "\"slots\":[{\"slot\":0," + MatchFlowTests.Playing + "}],\"players\":[]";

    /// <summary>A match of one person against a bot, from its start or from a save: its id, its folder and its game server.</summary>
    private async Task<(Guid Match, string Directory, FakeLauncher.FakeProcess Process)> SoloAsync(HubConnection hub, string name, Guid? save = null)
    {
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Running);
        if (save is Guid id)
            await hub.InvokeAsync<RoomInfo>(LobbyMethods.ResumeSavedGame, id);
        else
        {
            await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest(name, "tournament-tundra", "local", null, null));
            await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        }
        Guid match = await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        string directory = _factory.Launcher.Launches.Last().Directory;
        FakeLauncher.FakeProcess process = _factory.Launcher.Processes.Last();
        WriteStatus(directory, "running", false, "");
        await Wait.ForAsync(running);
        return (match, directory, process);
    }

    private static void WriteStatus(string directory, string state, bool gameOver, string saves, string? savedExit = null) =>
        File.WriteAllText(Path.Combine(directory, "server.status.json"),
            $"{{\"state\":\"{state}\",\"logicFrame\":1800,\"gameOver\":{(gameOver ? "true" : "false")},{SoloSlots},\"saves\":[{saves}]" +
            (savedExit is null ? "" : $",\"savedExit\":\"{savedExit}\"") + "}");

    /// <summary>The game server of the match writes its last status, and the match ends with it.</summary>
    private static async Task<MatchResult> EndAsync(HubConnection hub, string directory, bool gameOver, string saves, string? savedExit = null)
    {
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
        WriteStatus(directory, "finished", gameOver, saves, savedExit);
        return await Wait.ForAsync(ended);
    }

    /// <summary>The file of a save where the game server of the match wrote it, which a room of the save plays on from.</summary>
    private static void WriteSaveFile(string directory, string file)
    {
        Directory.CreateDirectory(Path.Combine(directory, "saves"));
        File.WriteAllText(Path.Combine(directory, "saves", file), "the world");
    }

    /// <summary>A match against a bot that its player saved and exited at frame 900, and its save.</summary>
    private async Task<(Guid Match, SavedGameInfo Save)> SavedAndExitedAsync(HubConnection hub, string name)
    {
        var (match, directory, _) = await SoloAsync(hub, name);
        MatchResult result = await EndAsync(hub, directory, false, Save("save-900.sav", "manual", 900, 1766300300, slot: 0), "save-900");
        Assert.Equal(MatchState.Saved, result.State);
        WriteSaveFile(directory, "save-900.sav");
        SavedGameInfo save = (await SavedAsync(hub, l => l.Count == 1)).Single();
        Assert.Equal(match, save.MatchId);
        return (match, save);
    }

    private List<SavedGameRecord> SavesOf(params Guid[] matches)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
        return db.SavedGames.Where(g => matches.Contains(g.MatchId)).ToList();
    }

    // Save game and Save and exit within one second: the later save is listed first all the same.
    [Fact]
    public async Task SavesOfOneSecondAreListedByTheirFrame()
    {
        AuthResponse host = await _factory.RegisterAsync("SameSecond");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        var (_, directory, _) = await SoloAsync(hub, "SameSecond");
        await EndAsync(hub, directory, false,
            Save("save-395.sav", "manual", 395, 1766300400, slot: 0) + "," + Save("save-431.sav", "manual", 431, 1766300400, slot: 0), "save-431");
        IReadOnlyList<SavedGameInfo> saves = await SavedAsync(hub, l => l.Count == 2);
        long[] frames = saves.Select(s => SavesOf(s.MatchId).Single(r => r.Id == s.Id).LogicFrame).ToArray();
        Assert.Equal(new[] { 431L, 395L }, frames);
    }

    // A match saved and exited, played on from its save to a result: no save of it stays, nor of the one played on, manual or auto.
    [Fact]
    public async Task AResumedMatchThatEndsWithAResultTakesTheSavesOfItsChain()
    {
        AuthResponse me = await _factory.RegisterAsync("ChainEnd");
        await using HubConnection hub = await _factory.ConnectAsync(me.Token);
        var (first, save) = await SavedAndExitedAsync(hub, "ChainEnd");

        var (second, directory, _) = await SoloAsync(hub, "", save.Id);
        MatchResult result = await EndAsync(hub, directory, true,
            Save("save-1500.sav", "manual", 1500, 1766300400, slot: 0) + "," + Save("autosave.sav", "auto", 1800, 1766300401));
        Assert.Equal(MatchState.Finished, result.State);
        Assert.Empty(await SavedAsync(hub, l => l.Count == 0));
        Assert.Empty(SavesOf(first, second));

        using IServiceScope scope = _factory.Services.CreateScope();
        LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
        Assert.Equal(first.ToString("N"), db.Matches.Single(m => m.Id == second).ResumedFrom);
        Assert.Equal("", db.Matches.Single(m => m.Id == first).ResumedFrom);
    }

    // The match played on from a save went down: the save stays, and the autosave of the one that went down comes beside it.
    // Played on from that autosave to a result, the saves of all three go.
    [Fact]
    public async Task AResumedMatchWhoseServerWentDownKeepsTheSavesOfItsChain()
    {
        AuthResponse me = await _factory.RegisterAsync("ChainCrash");
        await using HubConnection hub = await _factory.ConnectAsync(me.Token);
        var (first, save) = await SavedAndExitedAsync(hub, "ChainCrash");

        var (second, directory, process) = await SoloAsync(hub, "", save.Id);
        TaskCompletionSource<MatchResult> crashed = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
        WriteStatus(directory, "running", false, Save("autosave.sav", "auto", 1200, 1766300500));
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        process.HasExited = true;
        Assert.True((await Wait.ForAsync(crashed)).ServerFailed);
        IReadOnlyList<SavedGameInfo> kept = await SavedAsync(hub, l => l.Count == 2);
        Assert.Equal(save.Id, kept.Single(s => !s.Autosave).Id);
        SavedGameInfo autosave = kept.Single(s => s.Autosave);
        Assert.Equal(second, autosave.MatchId);
        WriteSaveFile(directory, "autosave.sav");

        var (third, thirdDirectory, _) = await SoloAsync(hub, "", autosave.Id);
        Assert.Equal(MatchState.Finished, (await EndAsync(hub, thirdDirectory, true, "")).State);
        Assert.Empty(await SavedAsync(hub, l => l.Count == 0));
        Assert.Empty(SavesOf(first, second, third));
    }

    // A match played on from a save is saved and exited again: both saves stay, its autosave goes. Played on from the second
    // to a result, the saves of all three go.
    [Fact]
    public async Task ASaveAndExitOfAResumedMatchKeepsItsSave()
    {
        AuthResponse me = await _factory.RegisterAsync("ChainExit");
        await using HubConnection hub = await _factory.ConnectAsync(me.Token);
        var (first, save) = await SavedAndExitedAsync(hub, "ChainExit");

        var (second, directory, _) = await SoloAsync(hub, "", save.Id);
        MatchResult result = await EndAsync(hub, directory, false,
            Save("save-1800.sav", "manual", 1800, 1766300600, slot: 0) + "," + Save("autosave.sav", "auto", 1800, 1766300601), "save-1800");
        Assert.Equal(MatchState.Saved, result.State);
        IReadOnlyList<SavedGameInfo> kept = await SavedAsync(hub, l => l.Count == 2);
        Assert.All(kept, s => Assert.False(s.Autosave));
        Assert.Equal(save.Id, kept.Single(s => s.MatchId == first).Id);
        SavedGameInfo again = kept.Single(s => s.MatchId == second);
        Assert.Equal(60, again.Seconds);
        WriteSaveFile(directory, "save-1800.sav");

        var (third, thirdDirectory, _) = await SoloAsync(hub, "", again.Id);
        Assert.Equal(MatchState.Finished, (await EndAsync(hub, thirdDirectory, true, "")).State);
        Assert.Empty(await SavedAsync(hub, l => l.Count == 0));
        Assert.Empty(SavesOf(first, second, third));
    }

    [Fact]
    public void TheStartsAndThePathsOfSavesAreRead()
    {
        string options = "US=0;M=00maps/x/x.map;MC=0;MS=1;SD=5;C=100;SR=0;SC=10000;O=N;S=HOne,0,8088,TT,3,6,2,1,1:CH,1,3,5,0:X:;";
        Assert.Equal(new Dictionary<int, int> { [0] = 2, [1] = 5 }, SavedGames.StartsOf(options));
        Guid match = Guid.NewGuid();
        Assert.True(SavedGames.IsRelativePath(SavedGames.RelativePath(match, "save-1234.sav")));
        Assert.True(SavedGames.IsRelativePath(match.ToString("N") + "/saves/autosave.sav"));
        Assert.False(SavedGames.IsRelativePath(match.ToString("N") + "/saves/../../x.sav"));
        Assert.False(SavedGames.IsRelativePath("../" + match.ToString("N") + "/saves/autosave.sav"));
        Assert.False(SavedGames.IsRelativePath(match.ToString("N") + "/server.cfg"));
        Assert.False(SavedGames.IsSaveFile("save-1.sav.part"));
    }
}

/// <summary>A game server on a node that crashed starts again from its autosave, and the lobby goes on with the match.</summary>
public sealed class SavedGameNodeTests : IClassFixture<NodeLobbyFactory>, IDisposable
{
    private readonly NodeLobbyFactory _factory;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lobby-save-node-tests", Guid.NewGuid().ToString("N"));

    public SavedGameNodeTests(NodeLobbyFactory factory)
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

    private NodeAgent Agent(FakeLauncher launcher, string name, int firstPort)
    {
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
            RelayPort = 5192,
        };
        var lobby = new LobbyOptions
        {
            Build = NodeLobbyFactory.Build,
            GameServer = new GameServerOptions { GameDirectory = Path.Combine(_root, "game"), MatchesDirectory = Path.Combine(_root, "matches") },
        };
        return new NodeAgent(Options.Create(node), Options.Create(lobby), launcher, new TestNodeConnector(_factory), NullLogger<NodeAgent>.Instance);
    }

    [Fact]
    public async Task AGameServerThatCrashedStartsAgainFromItsAutosave()
    {
        AuthResponse host = await _factory.RegisterAsync("RestartHost");
        await using HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<ServerCapacity> free = Wait.On<ServerCapacity>(hub, nameof(ILobbyClient.ServersChanged), c => !c.Full);
        var launcher = new FakeLauncher();
        NodeAgent agent = Agent(launcher, "restart-pc", 38500);
        await agent.StartAsync(CancellationToken.None);
        try
        {
            await Wait.ForAsync(free);
            await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest("Restart", "tournament-tundra", "local", null, null));
            await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
            TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
            TaskCompletionSource<MatchInfo> running = Wait.On<MatchInfo>(hub, nameof(ILobbyClient.MatchChanged), m => m.State == MatchState.Running);
            TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
            await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
            await Wait.ForAsync(ticket);
            (string configPath, string directory) = launcher.Launches.Single();
            string status = Path.Combine(directory, "server.status.json");
            File.WriteAllText(status, "{\"state\":\"running\",\"logicFrame\":900,\"gameOver\":false,\"slots\":[{\"slot\":0,\"connected\":true,\"inGame\":true}]," +
                "\"saves\":[" + SavedGameTests.Save("autosave.sav", "auto", 900, 1766300200) + "]}");
            await Wait.ForAsync(running);
            Directory.CreateDirectory(Path.Combine(directory, "saves"));
            File.WriteAllText(Path.Combine(directory, "saves", "autosave.sav"), "the world of frame 900");

            launcher.Processes.Single().HasExited = true;
            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (launcher.Launches.Count < 2)
            {
                Assert.True(DateTime.UtcNow < until, "The node did not start the game again.");
                await Task.Delay(100);
            }
            Assert.Equal((configPath, directory), launcher.Launches[1]);
            string[] config = File.ReadAllLines(configPath);
            Assert.Equal(Path.Combine(directory, "saves", "autosave.sav"), config.Single(l => l.StartsWith("loadGame=", StringComparison.Ordinal))["loadGame=".Length..]);
            Assert.Single(config, l => l.StartsWith("port=", StringComparison.Ordinal));
            // The lobby heard of no end: the match goes on.
            await Task.Delay(TimeSpan.FromSeconds(3));
            Assert.False(ended.Task.IsCompleted);

            // A server that crashes again before it wrote a status of its own runs out of starts at last, and the match ends.
            for (int restart = 1; restart <= NodeAgent.MaxRestarts; ++restart)
            {
                while (launcher.Processes.Count <= restart)
                    await Task.Delay(100);
                launcher.Processes[restart].HasExited = true;
            }
            Assert.True((await Wait.ForAsync(ended)).ServerFailed);
            Assert.Equal(NodeAgent.MaxRestarts + 1, launcher.Launches.Count);
        }
        finally
        {
            await agent.StopAsync(CancellationToken.None);
        }
    }
}
