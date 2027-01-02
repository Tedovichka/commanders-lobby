using System.Net.Http.Json;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lobby.Tests;

/// <summary>The content root of the service as the tests build it: the folder of the tests, which has games.json and maps.json.</summary>
public sealed class TestEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Development";
    public string ApplicationName { get; set; } = "Lobby.Tests";
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>The catalog of games.json on its own.</summary>
public sealed class GameCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lobby-tests", "games-" + Guid.NewGuid().ToString("N")[..8]);

    public GameCatalogTests()
    {
        Directory.CreateDirectory(_root);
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

    private GameCatalog Catalog(string json, bool testGames = false)
    {
        string path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        var options = Options.Create(new LobbyOptions { GamesFile = path, TestGames = testGames });
        return new GameCatalog(options, new TestEnvironment(), NullLogger<GameCatalog>.Instance);
    }

    [Fact]
    public void TheCatalogOfTheKitHasTheCommunityPatchFirstAndOnTheLadder()
    {
        var catalog = new GameCatalog(Options.Create(new LobbyOptions()), new TestEnvironment(), NullLogger<GameCatalog>.Instance);
        Assert.Equal(GameIds.Default, catalog.Default.Id);
        Assert.True(catalog.Default.Ladder);
        Assert.Equal("patch", catalog.Default.ServerMod);
        GameEntry vanilla = catalog.Find(GameIds.ZeroHour)!;
        Assert.False(vanilla.Ladder);
        // Zero Hour 1.04 runs without a mod, in the browser and on the servers.
        Assert.Equal(("", ""), (vanilla.ServerMod, vanilla.Index));
        Assert.Equal(12, vanilla.ArmyList.Count);
        Assert.All(catalog.All, game => Assert.NotNull(game.Colors));
        Assert.Single(catalog.All, game => game.Default);
    }

    [Fact]
    public void GamesOfTestStandsShowOnlyOnStands()
    {
        const string json = """
            [
              { "id": "community-patch", "name": "Community Patch", "status": "builtin", "default": true, "ladder": true, "serverMod": "patch" },
              { "id": "contra", "name": "Contra 009 Final", "status": "download", "testOnly": true, "serverMod": "/mods/contra", "hide": [ "Data/Scripts" ],
                "armies": [ { "template": 5, "name": "Cyber" }, { "template": 9, "name": "Flame" } ] },
              { "id": "Bad Id", "name": "Broken" },
              { "id": "twice", "name": "Twice", "status": "folder" },
              { "id": "twice", "name": "Twice again", "status": "folder" },
              { "id": "no-armies", "name": "No armies", "status": "folder", "armies": [] },
              { "id": "escapes", "name": "Hides beyond the folder", "status": "folder", "hide": [ "../Documents" ] }
            ]
            """;
        Assert.Equal(new[] { "community-patch", "twice" }, Catalog(json).All.Select(g => g.Id));
        GameCatalog stand = Catalog(json, testGames: true);
        Assert.Equal(new[] { "community-patch", "contra", "twice" }, stand.All.Select(g => g.Id));
        GameEntry contra = stand.Find("contra")!;
        // A mod's armies are its own: a template of Zero Hour that it lacks is none of its armies.
        Assert.True(contra.HasArmy((Army)9));
        Assert.True(contra.HasArmy(Army.Random));
        Assert.False(contra.HasArmy(Army.Usa));
        Assert.Equal(new GameServerData("contra", "/mods/contra", "Data/Scripts"), contra.ServerData);
    }

    [Fact]
    public void AModWithMapsOfItsOwnPlaysThoseAlone()
    {
        File.WriteAllText(Path.Combine(_root, "maps-contra.json"), """
            [
              { "id": "contra-desert", "name": "Tournament Desert", "path": "maps/tournament desert", "size": 155287, "maxPlayers": 2 },
              { "id": "tournament-desert", "name": "Taken", "path": "maps/taken", "size": 1, "maxPlayers": 2 }
            ]
            """);
        GameCatalog games = Catalog($$"""
            [
              { "id": "community-patch", "name": "Community Patch", "status": "builtin", "default": true, "ladder": true },
              { "id": "contra", "name": "Contra", "status": "download", "mapsFile": "{{Path.Combine(_root, "maps-contra.json").Replace("\\", "/")}}" }
            ]
            """);
        var maps = new Catalog(Options.Create(new LobbyOptions { CustomMapsDirectory = Path.Combine(_root, "custom") }), new TestEnvironment(),
            NullLogger<Catalog>.Instance, games);
        GameEntry contra = games.Find("contra")!;
        // Its own map, of its size; one with the id of a map of Zero Hour is left out.
        Assert.Equal(new[] { "contra-desert" }, maps.MapsOf(contra));
        Assert.Equal(155287, maps.FindMap("contra-desert")!.Size);
        Assert.Equal(144534, maps.FindMap("tournament-desert")!.Size);
        // Zero Hour's maps are not its, and its are not the patch's.
        Assert.DoesNotContain("tournament-desert", maps.MapsOf(contra));
        Assert.DoesNotContain("contra-desert", maps.MapsOf(games.Default));
        Assert.Equal(new[] { "contra" }, maps.InfoOf(maps.FindMap("contra-desert")!).Games);
    }

    [Fact]
    public void AModWhoseFilesTheSiteLacksIsNotOffered()
    {
        const string json = """
            [
              { "id": "community-patch", "name": "Community Patch", "status": "builtin", "default": true },
              { "id": "contra", "name": "Contra", "status": "download", "index": "/mods/contra/index.json" }
            ]
            """;
        string path = Path.Combine(_root, "games-site.json");
        File.WriteAllText(path, json);
        string site = Path.Combine(_root, "site");
        Directory.CreateDirectory(site);
        GameCatalog Load() => new(Options.Create(new LobbyOptions { GamesFile = path, SiteDirectory = site }), new TestEnvironment(),
            NullLogger<GameCatalog>.Instance);
        Assert.Null(Load().Find("contra"));
        Directory.CreateDirectory(Path.Combine(site, "mods", "contra"));
        File.WriteAllText(Path.Combine(site, "mods", "contra", "index.json"), "{}");
        Assert.NotNull(Load().Find("contra"));
    }

    // hot-update: the patch and each mod at the folder of their version on the site, whose index a match keeps through a
    // deploy (MatchManager.PinnedIndex): the version that the index names, where the site has its folder.
    [Fact]
    public void TheGamesOfTheSiteKnowTheFoldersOfTheirVersions()
    {
        string path = Path.Combine(_root, "games-versions.json");
        File.WriteAllText(path, """
            [
              { "id": "community-patch", "name": "Community Patch", "status": "builtin", "index": "/patch/index.json", "version": "main 6c7f40d6", "default": true },
              { "id": "contra", "name": "Contra", "status": "download", "index": "/mods/contra/index.json", "version": "X Beta 2 Patch 1" },
              { "id": "zh104", "name": "Zero Hour 1.04", "status": "folder" }
            ]
            """);
        string site = Path.Combine(_root, "site-versions");
        Directory.CreateDirectory(Path.Combine(site, "patch", "0123456789abcdef"));
        Directory.CreateDirectory(Path.Combine(site, "mods", "contra", "r2"));
        File.WriteAllText(Path.Combine(site, "patch", "index.json"), """{ "version": "0123456789abcdef", "archives": [] }""");
        File.WriteAllText(Path.Combine(site, "mods", "contra", "index.json"), """{ "id": "contra", "version": "r2", "size": 1, "archives": [] }""");
        GameCatalog Load() => new(Options.Create(new LobbyOptions { GamesFile = path, SiteDirectory = site }), new TestEnvironment(),
            NullLogger<GameCatalog>.Instance);
        GameCatalog games = Load();
        Assert.Equal("0123456789abcdef", games.Find("community-patch")!.DataVersion);
        Assert.Equal("r2", games.Find("contra")!.DataVersion);
        Assert.Equal("", games.Find("zh104")!.DataVersion);
        // The names of games.json stay theirs.
        Assert.Equal("main 6c7f40d6", games.Find("community-patch")!.Version);

        // An index of before, without a version, or one whose folder the site lacks, keeps a match on the index itself.
        File.WriteAllText(Path.Combine(site, "patch", "index.json"), """{ "archives": [] }""");
        File.WriteAllText(Path.Combine(site, "mods", "contra", "index.json"), """{ "id": "contra", "version": "r3", "size": 1, "archives": [] }""");
        games = Load();
        Assert.Equal("", games.Find("community-patch")!.DataVersion);
        Assert.Equal("", games.Find("contra")!.DataVersion);
    }

    // A mod that the browser runs on an engine of its own: its engine page beside that of the other games, of the same build.
    [Fact]
    public void AGameMayHaveAnEngineOfItsOwn()
    {
        string site = Path.Combine(_root, "site-engines");
        foreach (string folder in new[] { "39cde3a2", "39cde3a2-zhr" })
        {
            Directory.CreateDirectory(Path.Combine(site, "engine", folder));
            File.WriteAllText(Path.Combine(site, "engine", folder, "index.html"), "");
        }
        var options = new LobbyOptions { SiteDirectory = site, Build = "39cde3a2" };
        var patch = new GameEntry { Id = "community-patch" };
        var mod = new GameEntry { Id = "zh-reforged", Engine = "zhr" };
        Assert.Equal("/engine/39cde3a2/index.html", MatchManager.EnginePathOf(options, patch));
        Assert.Equal("/engine/39cde3a2-zhr/index.html", MatchManager.EnginePathOf(options, mod));
        // The page hears of an engine of its own only.
        Assert.Equal("", GameCatalog.InfoOf(patch, [], 0, 0, 0, MatchManager.EnginePathOf(options, patch)).EnginePath);
        Assert.Equal("/engine/39cde3a2-zhr/index.html", GameCatalog.InfoOf(mod, [], 0, 0, 0, MatchManager.EnginePathOf(options, mod)).EnginePath);
        // A kit without that engine page: the mod runs on the engine of the others.
        Assert.Equal("", MatchManager.EnginePathOf(options, new GameEntry { Id = "zh-reforged", Engine = "other" }));
    }

    [Fact]
    public void AModIsWhatItsBuildOnTheSiteSays()
    {
        string path = Path.Combine(_root, "games-build.json");
        File.WriteAllText(path, """
            [
              { "id": "community-patch", "name": "Community Patch", "status": "builtin", "default": true },
              { "id": "contra", "name": "Contra", "status": "download", "index": "/mods/contra/index.json", "size": 5, "dataChecksum": "A8EBCFA4",
                "hide": [ "Data/Scripts" ], "armies": [ { "template": 2, "name": "Old" } ], "maps": [ "contra-tournament-desert" ] }
            ]
            """);
        string site = Path.Combine(_root, "site-build");
        string mod = Path.Combine(site, "mods", "contra");
        Directory.CreateDirectory(Path.Combine(mod, "r2"));
        File.WriteAllText(Path.Combine(mod, "index.json"), """{ "id": "contra", "version": "r2", "size": 1410575283, "archives": [] }""");
        GameCatalog Load() => new(Options.Create(new LobbyOptions { GamesFile = path, SiteDirectory = site }), new TestEnvironment(),
            NullLogger<GameCatalog>.Instance);
        // Without a manifest the size is the index's, the rest games.json's.
        GameEntry before = Load().Find("contra")!;
        Assert.Equal(1410575283, before.Size);
        Assert.Equal("Old", before.ArmyList.Single().Name);

        File.WriteAllText(Path.Combine(mod, "r2", "mod.json"), """
            { "id": "contra", "version": "r2", "title": "Contra 009 Final", "dataChecksum": "0badf00d", "hide": [ "Data/Scripts", "Data/INI/Extra" ],
              "archives": [ { "name": "contra-00.big", "size": 1 } ],
              "armies": [ { "template": 2, "name": "USA Super Weapon General", "faction": "FactionAmericaSuperWeaponGeneral", "side": "USA" },
                          { "template": 13, "name": "GLA Assault General", "side": "GLA" } ],
              "mapsFile": "maps-contra.json" }
            """);
        File.WriteAllText(Path.Combine(mod, "r2", "maps-contra.json"), """
            [
              { "id": "contra-tournament-desert", "name": "Tournament Desert", "path": "maps/tournament desert", "size": 155287, "maxPlayers": 2,
                "title": "Tournament Desert (Contra)", "preview": true },
              { "id": "contra-lone-pine", "name": "Lone Pine", "path": "maps/lone pine", "size": 9, "maxPlayers": 4 }
            ]
            """);
        GameCatalog games = Load();
        GameEntry contra = games.Find("contra")!;
        Assert.Equal("0BADF00D", contra.DataChecksum);
        Assert.Equal(new[] { "Data/Scripts", "Data/INI/Extra" }, contra.Hide);
        Assert.Equal(new[] { 2, 13 }, contra.ArmyList.Select(a => a.Template));
        Assert.Equal("GLA Assault General", contra.ArmyList[1].Name);
        Assert.Equal("Data/Scripts\nData/INI/Extra", contra.ServerData.Hide);
        // Its maps are those of its maps file, by their titles where they have one; the interim ones of maps.json give way.
        var maps = new Catalog(Options.Create(new LobbyOptions { CustomMapsDirectory = Path.Combine(_root, "custom") }), new TestEnvironment(),
            NullLogger<Catalog>.Instance, games);
        Assert.Equal(new[] { "contra-lone-pine", "contra-tournament-desert" }, maps.MapsOf(contra));
        Assert.Equal("Tournament Desert (Contra)", maps.FindMap("contra-tournament-desert")!.Name);
        Assert.Equal(155287, maps.FindMap("contra-tournament-desert")!.Size);
        Assert.Null(maps.FindMap("contra-defcon6"));

        // A manifest of another build counts for nothing.
        File.WriteAllText(Path.Combine(mod, "index.json"), """{ "id": "contra", "version": "r3", "size": 7 }""");
        Directory.CreateDirectory(Path.Combine(mod, "r3"));
        File.WriteAllText(Path.Combine(mod, "r3", "mod.json"), """{ "id": "contra", "version": "r2", "dataChecksum": "12345678" }""");
        Assert.Equal("A8EBCFA4", Load().Find("contra")!.DataChecksum);
    }

    [Fact]
    public void AModHasTheColorsOfItsBuildInItsOrderAndTheEnginesAfterThem()
    {
        string path = Path.Combine(_root, "games-colors.json");
        File.WriteAllText(path, """
            [
              { "id": "community-patch", "name": "Community Patch", "status": "builtin", "default": true },
              { "id": "contra", "name": "Contra", "status": "download", "index": "/mods/contra/index.json" }
            ]
            """);
        string site = Path.Combine(_root, "site-colors");
        string mod = Path.Combine(site, "mods", "contra");
        Directory.CreateDirectory(Path.Combine(mod, "r1"));
        File.WriteAllText(Path.Combine(mod, "index.json"), """{ "id": "contra", "version": "r1", "size": 1 }""");
        void Manifest(string colors) => File.WriteAllText(Path.Combine(mod, "r1", "mod.json"),
            $$"""{ "id": "contra", "version": "r1", "dataChecksum": "0BADF00D"{{colors}} }""");
        GameEntry Load() => new GameCatalog(Options.Create(new LobbyOptions { GamesFile = path, SiteDirectory = site }), new TestEnvironment(),
            NullLogger<GameCatalog>.Instance).Find("contra")!;

        // Nine of its own, Blue first: the engine adds its colors after them up to 32 players, each the one of Zero Hour's
        // list of the same place.
        Manifest("""
            , "colors": [ { "hex": "#4368fe", "name": "Blue" }, { "hex": "#A67340", "name": "Brown " }, { "hex": "#32D7E6", "name": "Cyan" },
              { "hex": "#3ED12E", "name": "Green" }, { "hex": "#DDE20D", "name": "Gold" }, { "hex": "#FFA019", "name": "Orange" },
              { "hex": "#FF96FF", "name": "Pink" }, { "hex": "#9600C8", "name": "Purple" }, { "hex": "#FF0000", "name": "Red" } ]
            """);
        GameEntry contra = Load();
        Assert.Equal(32, contra.ColorCount);
        IReadOnlyList<PlayerColor> list = contra.ColorList!;
        Assert.Equal(new PlayerColor("#4368FE", "Blue"), list[0]);
        Assert.Equal(new PlayerColor("#A67340", "Brown"), list[1]);
        Assert.Equal(new PlayerColor("#FF0000", "Red"), list[8]);
        Assert.Equal(new PlayerColor(GameCatalog.ZeroHourColors[9], ""), list[9]);
        Assert.Equal(GameCatalog.ZeroHourColors.Skip(9), list.Skip(9).Select(c => c.Hex));
        // The page gets the whole list.
        Assert.Equal(list, GameCatalog.InfoOf(contra, [], 0, 0, 0).PlayerColors!);

        // Fewer than 8 of its own: the engine adds none, and the slots take those alone.
        Manifest("""
            , "colors": [ { "hex": "#FF0000", "name": "Red" }, { "hex": "#00FF00", "name": "Green" }, { "hex": "#0000FF", "name": "Blue" } ]
            """);
        Assert.Equal(3, Load().ColorCount);

        // Zero Hour's 8 as they are, none of its own (an empty list) and a manifest of before: the colors of Zero Hour,
        // which the page names in its language.
        Manifest(", \"colors\": [ " + string.Join(", ", GameCatalog.ZeroHourColors.Take(8).Select(h => $$"""{ "hex": "{{h}}", "name": "x" }""")) + " ]");
        Assert.Null(Load().ColorList);
        Manifest(""", "colors": [] """);
        Assert.Null(Load().ColorList);
        Assert.Equal(32, Load().ColorCount);
        Manifest("");
        Assert.Null(Load().ColorList);
        // Colors that are not #RRGGBB count for nothing.
        Manifest(""", "colors": [ { "hex": "red", "name": "Red" } ] """);
        Assert.Null(Load().ColorList);
        Assert.Null(GameCatalog.InfoOf(Load(), [], 0, 0, 0).PlayerColors);
    }

    [Fact]
    public void OneGameIsTheDefaultAndItCanBePlayed()
    {
        GameCatalog catalog = Catalog("""
            [
              { "id": "soon", "name": "Soon", "status": "soon", "default": true },
              { "id": "zh104", "name": "Zero Hour 1.04", "status": "folder" },
              { "id": "other", "name": "Other", "status": "folder", "default": true }
            ]
            """);
        Assert.Equal("other", catalog.Default.Id);
        Assert.Single(catalog.All, game => game.Default);
        Assert.Equal("other", catalog.Find(null)!.Id);
        Assert.Equal("game_unavailable", Assert.Throws<LobbyException>(() => catalog.ForRoom("soon")).Code);
        Assert.Equal("unknown_game", Assert.Throws<LobbyException>(() => catalog.ForRoom("nothing")).Code);
        // Without a catalog the lobby plays the Community Patch, as before the games.
        GameCatalog none = new(Options.Create(new LobbyOptions { GamesFile = Path.Combine(_root, "none.json") }), new TestEnvironment(),
            NullLogger<GameCatalog>.Instance);
        Assert.Equal(GameIds.Default, none.Default.Id);
        Assert.Equal(GameServerData.Default, none.Default.ServerData);
    }
}

/// <summary>Rooms and matches of the games of the lobby.</summary>
public sealed class RoomGameTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public RoomGameTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    private async Task<HubConnection> SignInAsync(string login) => await _factory.ConnectAsync((await _factory.RegisterAsync(login)).Token);

    private static CreateRoomRequest Request(string name, string? game, bool rated = true) =>
        new(name, "tournament-desert", "local", null, new RoomSettings(Rated: rated), Game: game);

    private static async Task<string> ErrorOf(Func<Task> call) => (await Assert.ThrowsAsync<HubException>(call)).Message;

    [Fact]
    public async Task TheLobbyListsItsGamesWithWhoPlaysThem()
    {
        await using HubConnection first = await SignInAsync("GamesOne");
        await using HubConnection second = await SignInAsync("GamesTwo");
        RoomInfo patch = await first.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, Request("Patch room", null));
        RoomInfo vanilla = await second.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, Request("Vanilla room", GameIds.ZeroHour));
        // A room plays the default game unless it names another; only the ladder's game is rated.
        Assert.Equal(GameIds.Default, patch.Game);
        Assert.True(patch.Settings.Rated);
        Assert.Equal(GameIds.ZeroHour, vanilla.Game);
        Assert.False(vanilla.Settings.Rated);
        Assert.False((await second.InvokeAsync<RoomInfo>(LobbyMethods.SetSettings, new RoomSettings(Rated: true))).Settings.Rated);

        List<GameInfo> games = (await _factory.CreateClient().GetFromJsonAsync<List<GameInfo>>(LobbyRoutes.Games))!;
        GameInfo cp = games.Single(g => g.Id == GameIds.Default);
        GameInfo zh = games.Single(g => g.Id == GameIds.ZeroHour);
        Assert.True(cp.IsDefault && cp.Ladder && !zh.Ladder);
        Assert.Equal("/patch/index.json", cp.Index);
        Assert.Contains("tournament-desert", zh.Maps);
        Assert.Equal(12, zh.Armies.Count);
        Assert.True(zh.PlayingNow >= 1 && zh.Rooms >= 1);
        Assert.True(cp.PlayingNow >= 1 && cp.Rooms >= 1);
        // The catalog of the kit offers no game that is only coming.
        Assert.DoesNotContain(games, g => g.Status == GameAvailability.Soon);
        // Contra plays its own maps alone, and the patch none of them; its armies are its generals.
        GameInfo contra = games.Single(g => g.Id == "contra");
        Assert.Equal(GameAvailability.Download, contra.Status);
        Assert.NotEmpty(contra.Maps);
        Assert.All(contra.Maps, m => Assert.StartsWith("contra-", m));
        Assert.DoesNotContain(cp.Maps, m => m.StartsWith("contra-", StringComparison.Ordinal));
        Assert.Contains(contra.Armies, a => a.Template == 5 && a.Name == "USA Cybernetic General");
        Assert.False(contra.Ladder);
        // The picture of each, by its file name among the web lobby's.
        Assert.Equal("contra.png", contra.Icon);
        Assert.Equal("community-patch.png", cp.Icon);
        Assert.Equal("generals.png", games.Single(g => g.Id == "generals").Icon);
        await first.InvokeAsync<bool>(LobbyMethods.LeaveRoom);
        await second.InvokeAsync<bool>(LobbyMethods.LeaveRoom);
    }

    [Fact]
    public async Task NoRoomPlaysAGameThatIsNotThereOrNotYet()
    {
        await using HubConnection hub = await SignInAsync("GamesNone");
        Assert.Contains("unknown_game", await ErrorOf(() => hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, Request("Nothing", "no-such-game"))));
        Assert.Contains("unknown_game", await ErrorOf(() => hub.InvokeAsync<int>(LobbyMethods.SetGame, "no-such-game", 100)));
    }

    [Fact]
    public async Task AnArmyIsOneOfTheGame()
    {
        await using HubConnection hub = await SignInAsync("GamesArmy");
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, Request("Armies", null));
        Assert.Contains("invalid_army", await ErrorOf(() => hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Army: (Army)99))));
        RoomInfo room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Army: Army.GlaStealth));
        Assert.Equal(Army.GlaStealth, room.Slots[0].Army);
        await hub.InvokeAsync<bool>(LobbyMethods.LeaveRoom);
    }

    [Fact]
    public async Task NoMatchStartsWhileABrowserLacksTheGameOfTheRoom()
    {
        await using HubConnection host = await SignInAsync("GamesHost");
        await using HubConnection guest = await SignInAsync("GamesGuest");
        // The host's page runs the Community Patch, as every page that did not say otherwise.
        RoomInfo room = await host.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, Request("Old school", GameIds.ZeroHour));
        Assert.Equal(0, room.Slots[0].GameProgress);
        // The guest's engine runs 1.04 already when he comes in.
        await guest.InvokeAsync<int>(LobbyMethods.SetGame, GameIds.ZeroHour, 100);
        room = await guest.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, room.Id, null);
        Assert.Equal(100, room.Slots[1].GameProgress);
        await guest.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);

        // The host lacks the game: no match.
        Assert.Contains("game_missing", await ErrorOf(() => host.InvokeAsync<Guid>(LobbyMethods.StartGame)));

        // The guest's engine goes back to the Community Patch: he is no longer ready, and cannot be.
        TaskCompletionSource<RoomInfo> notReady = Wait.On<RoomInfo>(host, nameof(ILobbyClient.RoomChanged), r => r.Slots[1].GameProgress == 40);
        await guest.InvokeAsync<int>(LobbyMethods.SetGame, GameIds.Default, 40);
        Assert.False((await Wait.ForAsync(notReady)).Slots[1].Ready);
        Assert.Contains("game_downloading", await ErrorOf(() => guest.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true)));

        // Both engines run 1.04: the match starts, on a game server of 1.04.
        TaskCompletionSource<RoomInfo> both = Wait.On<RoomInfo>(host, nameof(ILobbyClient.RoomChanged), r => r.Slots.Take(2).All(s => s.GameProgress == 100));
        await host.InvokeAsync<int>(LobbyMethods.SetGame, GameIds.ZeroHour, 100);
        await guest.InvokeAsync<int>(LobbyMethods.SetGame, GameIds.ZeroHour, 100);
        await Wait.ForAsync(both);
        await guest.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, true);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(guest, nameof(ILobbyClient.GameStarting));
        int launches = _factory.Launcher.Games.Count;
        Guid matchId = await host.InvokeAsync<Guid>(LobbyMethods.StartGame);
        Assert.Equal(GameIds.ZeroHour, (await Wait.ForAsync(ticket)).Game);
        Assert.Equal(new GameServerData(GameIds.ZeroHour, ""), _factory.Launcher.Games[launches]);
        LobbyState state = await host.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Equal(GameIds.ZeroHour, state.Matches.Single(m => m.Id == matchId).Game);
        Assert.Equal(GameIds.ZeroHour, state.ActiveGame!.Game);
        await host.InvokeAsync<bool>(LobbyMethods.AbandonMatch);
        await guest.InvokeAsync<bool>(LobbyMethods.AbandonMatch);
    }

    [Fact]
    public async Task AGameThatNoServerHasStartsNowhere()
    {
        await using HubConnection host = await SignInAsync("GamesLacking");
        await host.InvokeAsync<int>(LobbyMethods.SetGame, GameIds.ZeroHour, 100);
        await host.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, Request("Nowhere", GameIds.ZeroHour));
        await host.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
        _factory.Launcher.Lacking.Add(GameIds.ZeroHour);
        try
        {
            Assert.Contains("no_server_for_game", await ErrorOf(() => host.InvokeAsync<Guid>(LobbyMethods.StartGame)));
        }
        finally
        {
            _factory.Launcher.Lacking.Remove(GameIds.ZeroHour);
        }
        await host.InvokeAsync<bool>(LobbyMethods.LeaveRoom);
    }
}

/// <summary>The games go to the nodes that have them.</summary>
public sealed class GameNodeTests : IClassFixture<NodeLobbyFactory>, IDisposable
{
    private readonly NodeLobbyFactory _factory;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lobby-tests", "game-node-" + Guid.NewGuid().ToString("N")[..8]);

    public GameNodeTests(NodeLobbyFactory factory)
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
        string folder = Path.Combine(_root, name);
        Directory.CreateDirectory(folder);
        string keyFile = Path.Combine(folder, "node-key");
        File.WriteAllText(keyFile, NodeLobbyFactory.Key + "\n");
        var node = new NodeOptions
        {
            LobbyUrl = _factory.Server.BaseAddress.ToString(), KeyFile = keyFile, Name = name, MaxGames = 1,
            FirstPort = firstPort, LastPort = firstPort + 9, RelayPort = 5192,
        };
        var lobby = new LobbyOptions
        {
            Build = NodeLobbyFactory.Build,
            GameServer = new GameServerOptions { GameDirectory = Path.Combine(folder, "game"), MatchesDirectory = Path.Combine(folder, "matches") },
        };
        var games = new GameCatalog(Options.Create(lobby), new TestEnvironment(), NullLogger<GameCatalog>.Instance);
        return new NodeAgent(Options.Create(node), Options.Create(lobby), launcher, new TestNodeConnector(_factory), NullLogger<NodeAgent>.Instance, games);
    }

    [Fact]
    public async Task EachGameGoesToANodeThatHasIt()
    {
        AuthResponse first = await _factory.RegisterAsync("NodeGamesOne");
        AuthResponse second = await _factory.RegisterAsync("NodeGamesTwo");
        await using HubConnection vanillaHub = await _factory.ConnectAsync(first.Token);
        await using HubConnection patchHub = await _factory.ConnectAsync(second.Token);
        // One node has the Community Patch only, the other 1.04 as well: each lacks every other game of the catalog, whose
        // mods are as many as the site offers.
        var catalog = new GameCatalog(Options.Create(new LobbyOptions()), new TestEnvironment(), NullLogger<GameCatalog>.Instance);
        var patchOnly = new FakeLauncher();
        var both = new FakeLauncher();
        foreach (string id in catalog.All.Select(g => g.Id).Where(id => id != GameIds.Default))
        {
            patchOnly.Lacking.Add(id);
            if (id != GameIds.ZeroHour)
                both.Lacking.Add(id);
        }
        NodeAgent patchNode = Agent(patchOnly, "patch-only", 38400);
        NodeAgent bothNode = Agent(both, "both-games", 38420);
        Assert.Equal(new[] { GameIds.Default }, patchNode.Carries);
        Assert.Equal(new[] { GameIds.Default, GameIds.ZeroHour }, bothNode.Carries);
        TaskCompletionSource<ServerCapacity> two = Wait.On<ServerCapacity>(vanillaHub, nameof(ILobbyClient.ServersChanged), c => c.Servers == 2);
        await patchNode.StartAsync(CancellationToken.None);
        await bothNode.StartAsync(CancellationToken.None);
        try
        {
            await Wait.ForAsync(two);
            await vanillaHub.InvokeAsync<int>(LobbyMethods.SetGame, GameIds.ZeroHour, 100);
            await vanillaHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom,
                new CreateRoomRequest("Vanilla on a node", "tournament-desert", "local", null, new RoomSettings(), Game: GameIds.ZeroHour));
            await vanillaHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
            await vanillaHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
            Assert.Equal(new GameServerData(GameIds.ZeroHour, ""), both.Games.Single());
            Assert.Empty(patchOnly.Games);

            // The node of both games is busy: a game of the patch goes to the other.
            await patchHub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom,
                new CreateRoomRequest("Patch on a node", "tournament-desert", "local", null, new RoomSettings()));
            await patchHub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Easy);
            await patchHub.InvokeAsync<Guid>(LobbyMethods.StartGame);
            Assert.Equal(GameServerData.Default, patchOnly.Games.Single());
            await vanillaHub.InvokeAsync<bool>(LobbyMethods.AbandonMatch);
            await patchHub.InvokeAsync<bool>(LobbyMethods.AbandonMatch);
        }
        finally
        {
            await patchNode.StopAsync(CancellationToken.None);
            await bothNode.StopAsync(CancellationToken.None);
        }
    }
}

/// <summary>A lobby whose catalog has a game with three colors of its own, fewer than the engine adds its colors after.</summary>
public sealed class PaintedGameLobbyFactory : LobbyFactory
{
    protected override void Configure(IWebHostBuilder builder)
    {
        string games = Path.Combine(Root, "games-painted.json");
        File.WriteAllText(games, """
            [
              { "id": "community-patch", "name": "Community Patch", "status": "builtin", "default": true, "ladder": true, "serverMod": "patch" },
              { "id": "painted", "name": "Painted", "status": "folder",
                "playerColors": [ { "hex": "#FF0000", "name": "Red" }, { "hex": "#8B4727", "name": "Brown" }, { "hex": "#4368FE", "name": "Blue" } ] }
            ]
            """);
        builder.UseSetting("Lobby:GamesFile", games);
    }
}

/// <summary>A slot takes a color of its room's game: a mod's own list where it has one, Zero Hour's 32 otherwise.</summary>
public sealed class GameColorTests : IClassFixture<PaintedGameLobbyFactory>
{
    private readonly PaintedGameLobbyFactory _factory;

    public GameColorTests(PaintedGameLobbyFactory factory)
    {
        _factory = factory;
    }

    private static async Task<string> ErrorOf(Func<Task> call) => (await Assert.ThrowsAsync<HubException>(call)).Message;

    [Fact]
    public async Task AColorIsOneOfTheGame()
    {
        List<GameInfo> games = (await _factory.CreateClient().GetFromJsonAsync<List<GameInfo>>(LobbyRoutes.Games))!;
        Assert.Null(games.Single(g => g.Id == GameIds.Default).PlayerColors);
        Assert.Equal(new[] { "Red", "Brown", "Blue" }, games.Single(g => g.Id == "painted").PlayerColors!.Select(c => c.Name));

        await using HubConnection hub = await _factory.ConnectAsync((await _factory.RegisterAsync("ColorsPainted")).Token);
        var request = new CreateRoomRequest("Painted", "tournament-desert", "local", null, new RoomSettings(Rated: false), Game: "painted");
        Assert.Equal("painted", (await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, request)).Game);
        Assert.Contains("invalid_color", await ErrorOf(() => hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Color: 3))));
        Assert.Contains("invalid_color", await ErrorOf(() => hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Color: 31))));
        Assert.Equal(2, (await hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Color: 2))).Slots[0].Color);
        await hub.InvokeAsync<bool>(LobbyMethods.LeaveRoom);

        // The Community Patch has Zero Hour's 8 and the engine's 24.
        var patch = new CreateRoomRequest("Patch", "tournament-desert", "local", null, new RoomSettings(Rated: false), Game: null);
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, patch);
        Assert.Equal(31, (await hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Color: 31))).Slots[0].Color);
        Assert.Contains("invalid_color", await ErrorOf(() => hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Color: 32))));
        await hub.InvokeAsync<bool>(LobbyMethods.LeaveRoom);
    }

    [Fact]
    public void RandomColorsAndBotsTakeThoseOfTheGame()
    {
        var game = new GameEntry
        {
            Id = "painted",
            PlayerColors = [new("#FF0000", "Red"), new("#8B4727", "Brown"), new("#4368FE", "Blue")],
        };
        var map = new GameMap("tournament-desert", "Tournament Desert", "maps/tournament desert", 144534, 4);
        var room = new Room { Id = Guid.NewGuid(), Name = "Painted", Map = map, Game = game, Region = "local" };
        for (int i = 0; i < room.Slots.Length; ++i)
            room.Slots[i].Clear(i < 4 ? SlotState.Bot : SlotState.Closed);
        room.Slots[0].Color = 1;

        List<PlayerSetup> players = GameOptionsBuilder.Resolve(room, new Random(7));
        // Each a color of the three; once all are taken, one of those the fewest have.
        Assert.Equal(new[] { 1, 0, 2 }, players.Take(3).Select(p => p.Color));
        Assert.InRange(players[3].Color, 0, 2);

        // Nine of its own: the engine's colors after them make 32, so 32 players never share one.
        game.PlayerColors = Enumerable.Range(0, 9).Select(i => new PlayerColor($"#0000{i:X2}", $"C{i}")).ToList();
        Assert.Equal(32, game.ColorCount);
        room.Slots[0].Color = -1;
        Assert.Equal(new[] { 0, 1, 2, 3 }, GameOptionsBuilder.Resolve(room, new Random(7)).Select(p => p.Color));
    }
}

/// <summary>A lobby whose catalog has a game that is only coming.</summary>
public sealed class ComingGameLobbyFactory : LobbyFactory
{
    protected override void Configure(IWebHostBuilder builder)
    {
        string games = Path.Combine(Root, "games-coming.json");
        File.WriteAllText(games, """
            [
              { "id": "community-patch", "name": "Community Patch", "status": "builtin", "default": true, "ladder": true, "serverMod": "patch" },
              { "id": "coming", "name": "Coming", "status": "soon" }
            ]
            """);
        builder.UseSetting("Lobby:GamesFile", games);
    }
}

public sealed class ComingGameTests : IClassFixture<ComingGameLobbyFactory>
{
    private readonly ComingGameLobbyFactory _factory;

    public ComingGameTests(ComingGameLobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NoRoomPlaysAGameThatIsOnlyComing()
    {
        await using HubConnection hub = await _factory.ConnectAsync((await _factory.RegisterAsync("GamesComing")).Token);
        var request = new CreateRoomRequest("Coming", "tournament-desert", "local", null, new RoomSettings(), Game: "coming");
        Assert.Contains("game_unavailable", (await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, request))).Message);
    }
}

/// <summary>A lobby whose catalog has a game for stands alone (testOnly), with maps of its own; TestGames as given.</summary>
public abstract class TestOnlyGameLobbyFactory : LobbyFactory
{
    protected abstract bool TestGames { get; }

    protected override void Configure(IWebHostBuilder builder)
    {
        string maps = Path.Combine(Root, "maps-trial.json");
        File.WriteAllText(maps, """
            [ { "id": "trial-ridge", "name": "Trial Ridge", "path": "maps/trial ridge", "size": 1234, "maxPlayers": 2 } ]
            """);
        string games = Path.Combine(Root, "games-trial.json");
        File.WriteAllText(games, $$"""
            [
              { "id": "community-patch", "name": "Community Patch", "status": "builtin", "default": true, "ladder": true, "serverMod": "patch" },
              { "id": "trial", "name": "Trial", "status": "folder", "testOnly": true, "mapsFile": "{{maps.Replace("\\", "/")}}" }
            ]
            """);
        builder.UseSetting("Lobby:GamesFile", games);
        builder.UseSetting("Lobby:TestGames", TestGames ? "true" : "false");
    }
}

public sealed class LiveLobbyFactory : TestOnlyGameLobbyFactory
{
    protected override bool TestGames => false;
}

public sealed class StandLobbyFactory : TestOnlyGameLobbyFactory
{
    protected override bool TestGames => true;
}

/// <summary>A game for stands alone is offered only by a lobby with TestGames: its catalog, its maps and its rooms.</summary>
public sealed class TestOnlyGameTests : IClassFixture<LiveLobbyFactory>, IClassFixture<StandLobbyFactory>
{
    private readonly LiveLobbyFactory _live;
    private readonly StandLobbyFactory _stand;

    public TestOnlyGameTests(LiveLobbyFactory live, StandLobbyFactory stand)
    {
        _live = live;
        _stand = stand;
    }

    private static async Task<(List<GameInfo> Games, List<MapInfo> Maps, string Created)> Look(LobbyFactory factory, string login)
    {
        HttpClient http = factory.CreateClient();
        List<GameInfo> games = (await http.GetFromJsonAsync<List<GameInfo>>(LobbyRoutes.Games))!;
        List<MapInfo> maps = (await http.GetFromJsonAsync<List<MapInfo>>(LobbyRoutes.Maps))!;
        await using HubConnection hub = await factory.ConnectAsync((await factory.RegisterAsync(login)).Token);
        var request = new CreateRoomRequest("Trial", "trial-ridge", "local", null, new RoomSettings(Rated: false), Game: "trial");
        string created;
        try
        {
            created = (await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, request)).Game;
        }
        catch (HubException error)
        {
            created = error.Message;
        }
        return (games, maps, created);
    }

    [Fact]
    public async Task TheLiveLobbyOffersNoneOfItNorItsMaps()
    {
        (List<GameInfo> games, List<MapInfo> maps, string created) = await Look(_live, "TrialLive");
        Assert.DoesNotContain(games, g => g.Id == "trial");
        Assert.DoesNotContain(maps, m => m.Id == "trial-ridge");
        Assert.Contains("unknown_game", created);
    }

    [Fact]
    public async Task AStandOffersItWithItsMapsAndItsRooms()
    {
        (List<GameInfo> games, List<MapInfo> maps, string created) = await Look(_stand, "TrialStand");
        Assert.Contains(games, g => g.Id == "trial");
        Assert.Contains(maps, m => m.Id == "trial-ridge" && m.Games is { Count: 1 } && m.Games[0] == "trial");
        Assert.Equal("trial", created);
    }
}

