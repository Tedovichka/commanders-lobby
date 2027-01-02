using System.Text.Json;
using Lobby.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

/// <summary>A game of games.json: the Community Patch, Zero Hour 1.04 or a mod. See GameInfo for what the page gets of it.</summary>
public sealed class GameEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>The text of its tag in the rows of rooms and matches, as "Contra 009".</summary>
    public string Tag { get; set; } = "";

    /// <summary>The letters on its tile in the list of mods, as "CP".</summary>
    public string Short { get; set; } = "";

    public string Tagline { get; set; } = "";
    public string Version { get; set; } = "";
    public string Byline { get; set; } = "";

    /// <summary>A description we write ourselves, not the one of its page elsewhere.</summary>
    public string Description { get; set; } = "";

    /// <summary>A GameAvailability: builtin, folder, download or soon.</summary>
    public string Status { get; set; } = GameAvailability.Download;

    /// <summary>The bytes that the browser downloads for it; 0 for none.</summary>
    public long Size { get; set; }

    /// <summary>The checksum of the data that its engine reports (TheGlobalData's INI CRC), in 8 hex digits.</summary>
    public string DataChecksum { get; set; } = "";

    /// <summary>The address of the index of its archives that the engine page loads with ?mod=; empty for none, as 1.04.</summary>
    public string Index { get; set; } = "";

    /// <summary>
    /// The folder of the version of its archives on the site, as the index there names it ("version"): a mod's
    /// site/mods/{id}/{version}/, the patch's site/patch/{version}/ (kits of after 10 Nov 2026). A match keeps the index of
    /// that folder through a deploy (MatchManager.PinnedIndex). Empty when the index names none. Not of games.json.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DataVersion { get; set; } = "";

    /// <summary>
    /// The -mod folder of its game servers, relative to the folder of the game server of the kit (run-game-server.sh) or
    /// absolute; empty for none, as 1.04.
    /// </summary>
    public string ServerMod { get; set; } = "";

    /// <summary>
    /// The engine of its own that the browser runs it on, as "zhr": the engine page at site/engine/{build}-{engine}/ of the
    /// kit (MatchManager.EnginePathOf). Its game servers are those of every game. Empty for the engine of the others.
    /// </summary>
    public string Engine { get; set; } = "";

    /// <summary>The game of new rooms that name none: one game of the catalog.</summary>
    public bool Default { get; set; }

    /// <summary>Its matches move the ratings. Rooms of the other games are not rated.</summary>
    public bool Ladder { get; set; }

    /// <summary>Offered only by a lobby with TestGames, as a stand: a mod whose authors have not let us host it yet.</summary>
    public bool TestOnly { get; set; }

    /// <summary>The year of its last release, for the list sorted by the newest.</summary>
    public int Year { get; set; }

    public List<GameAuthor> Authors { get; set; } = new();
    public string CreditsNote { get; set; } = "";
    public List<GameLink> Links { get; set; } = new();
    public GameLink? Source { get; set; }

    /// <summary>What a player needs for it, as the card of the mod says.</summary>
    public string Needs { get; set; } = "";

    /// <summary>Under whose permission we host it, for a mod.</summary>
    public string Permission { get; set; } = "";

    public GameColors? Colors { get; set; }

    /// <summary>Its picture among those of the web lobby (web/src/assets/games), as "contra.png"; empty for its initials.</summary>
    public string Icon { get; set; } = "";

    /// <summary>
    /// Loose files or folders of the Zero Hour folder that its game servers must not see, as Data/Scripts, whose
    /// skirmish scripts of Zero Hour would beat those in the archives of a mod. run-game-server.sh hides them in its sandbox.
    /// </summary>
    public List<string> Hide { get; set; } = new();

    /// <summary>Its armies by their index in its PlayerTemplate.ini; null for those of Zero Hour.</summary>
    public List<ArmyInfo>? Armies { get; set; }

    /// <summary>
    /// The colors of its players in the order of its Multiplayer.ini, "#RRGGBB" and a name, as its mod has them (mod.json
    /// "colors", GameCatalog.ReadBuild): the game takes the color of a slot by its place in that list. Null or empty for
    /// those of Zero Hour.
    /// </summary>
    public List<PlayerColor>? PlayerColors { get; set; }

    /// <summary>The ids of its maps in maps.json; null for every map there that names no games, or names this one.</summary>
    public List<string>? Maps { get; set; }

    /// <summary>
    /// A file of its own maps, in the form of maps.json, relative to the content root: a mod with maps of its own, or of
    /// other sizes than Zero Hour's. Its maps are of this game alone, and the game plays those only. The manifest of the
    /// build that the site gives out names another (GameCatalog.ReadBuild).
    /// </summary>
    public string MapsFile { get; set; } = "";

    /// <summary>Its recording of the BENCHMARK of the settings (BenchmarkFiles.For); null without one. Not of games.json.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public BenchmarkInfo? Benchmark { get; set; }

    public bool Playable => Status != GameAvailability.Soon;

    /// <summary>The armies of the game: its own, or those of Zero Hour.</summary>
    public IReadOnlyList<ArmyInfo> ArmyList => Armies is { Count: > 0 } ? Armies : GameCatalog.ZeroHourArmies;

    public bool HasArmy(Army army) => army == Army.Random || ArmyList.Any(a => a.Template == (int)army);

    /// <summary>
    /// The colors that a slot of its rooms takes, by their place: its own and those that the engine adds after them
    /// (GameCatalog.ColorsOf); null for those of Zero Hour, which the page knows.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<PlayerColor>? ColorList => GameCatalog.ColorsOf(PlayerColors);

    /// <summary>How many colors its slots may take: 0 to ColorCount - 1, or -1 for a random one.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int ColorCount => ColorList?.Count ?? GameCatalog.ZeroHourColors.Count;

    /// <summary>What a game server needs to run it: the id, the -mod folder and what it must not see.</summary>
    public GameServerData ServerData => new(Id, ServerMod, string.Join('\n', Hide));
}

/// <summary>
/// What a game server needs of its game: its id, the -mod folder of games.json (GameEntry.ServerMod), empty for none, and
/// the loose paths of the Zero Hour folder it must not see (GameEntry.Hide), one on each line.
/// </summary>
public sealed record GameServerData(string Id, string Mod, string Hide = "")
{
    /// <summary>The Community Patch of the kit, game/patch: the game of the lobby before the catalog.</summary>
    public static readonly GameServerData Default = new(GameIds.Default, "patch");
}

/// <summary>The index of the archives of a mod that the site gives out (tools/mods/make-mod-index.py), as far as the lobby reads it.</summary>
public sealed class ModIndex
{
    public string Version { get; set; } = "";
    public long Size { get; set; }
}

/// <summary>The manifest of a build of a mod (mod.json beside its archives on the site), as far as the lobby reads it.</summary>
public sealed class ModManifest
{
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public string DataChecksum { get; set; } = "";
    public List<string>? Hide { get; set; }
    public List<ArmyInfo>? Armies { get; set; }
    /// <summary>The colors of its players in the game's order; empty when it keeps those of Zero Hour, null in a manifest of before.</summary>
    public List<PlayerColor>? Colors { get; set; }
    /// <summary>Its maps, in the form of maps.json, beside the manifest.</summary>
    public string MapsFile { get; set; } = "";
}

/// <summary>The games of the lobby, from games.json (LobbyOptions.GamesFile).</summary>
public sealed class GameCatalog
{
    /// <summary>The armies of Zero Hour, by their index in its PlayerTemplate.ini.</summary>
    public static readonly IReadOnlyList<ArmyInfo> ZeroHourArmies = new ArmyInfo[]
    {
        new((int)Army.Usa, "USA"),
        new((int)Army.China, "China"),
        new((int)Army.Gla, "GLA"),
        new((int)Army.UsaSuperweapon, "USA · Superweapon"),
        new((int)Army.UsaLaser, "USA · Laser"),
        new((int)Army.UsaAirForce, "USA · Air Force"),
        new((int)Army.ChinaTank, "China · Tank"),
        new((int)Army.ChinaInfantry, "China · Infantry"),
        new((int)Army.ChinaNuke, "China · Nuke"),
        new((int)Army.GlaToxin, "GLA · Toxin"),
        new((int)Army.GlaDemolition, "GLA · Demolition"),
        new((int)Army.GlaStealth, "GLA · Stealth"),
    };

    /// <summary>How many colors Zero Hour's Multiplayer.ini has: the engine adds its own after as many as a mod has, from 8.</summary>
    public const int IniColors = 8;

    /// <summary>
    /// The colors of the players of Zero Hour: the 8 of its Multiplayer.ini, then the 24 that the engine adds for games of
    /// up to 32 players (MultiplayerSettings::addLargeGameColors), as the page has them (web/src/text.ts colorHex).
    /// </summary>
    public static readonly IReadOnlyList<string> ZeroHourColors = new[]
    {
        "#DDE20D", "#FF0000", "#4368FE", "#3ED12E", "#FFA019", "#32D7E6", "#9600C8", "#FF96FF",
        "#F0F0F0", "#8C8C8C", "#8B5A2B", "#8B0000", "#23308C", "#1E7B1E", "#808000", "#008B8B",
        "#B4FF3C", "#FF00C8", "#B4A0FF", "#FFC896", "#FF6F61", "#98FFB4", "#C8F0FF", "#3C1E78",
        "#C8506E", "#C8AA6E", "#B48C1E", "#00A86B", "#8E4585", "#5A6E2D", "#4682B4", "#2D2D2D",
    };

    /// <summary>
    /// The colors of a game whose mod has its own, as its engine has them: the mod's, then for each place from their count
    /// to the last of 32 players the color that the engine adds there, ZeroHourColors of that place (it adds them only after
    /// 8 or more of the mod's). Null for none, and for Zero Hour's 8 as they are: the page names those in its language.
    /// </summary>
    public static IReadOnlyList<PlayerColor>? ColorsOf(IReadOnlyList<PlayerColor>? own)
    {
        if (own is not { Count: > 0 })
            return null;
        if (own.Count == IniColors && own.Select(c => c.Hex).SequenceEqual(ZeroHourColors.Take(IniColors), StringComparer.OrdinalIgnoreCase))
            return null;
        var list = own.Take(ZeroHourColors.Count).ToList();
        if (list.Count >= IniColors)
            for (int place = list.Count; place < ZeroHourColors.Count; ++place)
                list.Add(new PlayerColor(ZeroHourColors[place], ""));
        return list;
    }

    private static readonly GameColors PlainColors = new("#1A2029", "#3A4452", "#C4CCD6", "#8A95A3", "#2A323D", "#E9EDF2");

    private readonly List<GameEntry> _games;

    public GameCatalog(IOptions<LobbyOptions> options, IHostEnvironment environment, ILogger<GameCatalog> log)
    {
        string path = Path.IsPathRooted(options.Value.GamesFile)
            ? options.Value.GamesFile
            : Path.Combine(environment.ContentRootPath, options.Value.GamesFile);
        List<GameEntry> listed = File.Exists(path)
            ? JsonSerializer.Deserialize<List<GameEntry>>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new()
            : new();
        if (!File.Exists(path))
            log.LogWarning("No {File}: the lobby plays the Community Patch alone", path);
        _games = new List<GameEntry>();
        foreach (GameEntry game in listed)
        {
            if (game.TestOnly && !options.Value.TestGames)
                continue;
            // A mod that the site of this lobby cannot give out, as in a kit made without its files, is not offered; one
            // that it can is what its build there says it is.
            if (game.Status == GameAvailability.Download && options.Value.SiteDirectory.Length > 0 && game.Index.StartsWith('/'))
            {
                string index = Path.Combine(Path.GetFullPath(options.Value.SiteDirectory), game.Index.TrimStart('/'));
                if (!File.Exists(index))
                {
                    log.LogWarning("Game {Id} is left out: the site has not its index {Index}", game.Id, game.Index);
                    continue;
                }
                ReadBuild(game, index, log);
            }
            // The Community Patch of the site, whose index names the folder of its version (kits of after 10 Nov 2026).
            else if (options.Value.SiteDirectory.Length > 0 && game.Index.StartsWith('/') && game.Index.EndsWith("/index.json", StringComparison.Ordinal))
            {
                string index = Path.Combine(Path.GetFullPath(options.Value.SiteDirectory), game.Index.TrimStart('/'));
                if (File.Exists(index))
                    ReadBuild(game, index, log);
            }
            string? wrong = WrongHide(game.Hide)
                    ? "paths to hide under the Zero Hour folder"
                : game.Id.Length is 0 or > 40 || !game.Id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') ? "an id of small letters, digits and dashes"
                : _games.Any(g => g.Id == game.Id) ? "an id of its own"
                : game.Name.Length == 0 ? "a name"
                : !GameAvailability.IsKnown(game.Status) ? "a status of builtin, folder, download or soon"
                : game.Armies is not null && WrongArmies(game.Armies) ? "armies of indexes of its own"
                : game.PlayerColors is not null && WrongColors(game.PlayerColors) ? "colors of the players as #RRGGBB, each with a name"
                : null;
            if (wrong is not null)
            {
                log.LogWarning("Game {Id} of {File} is left out: it needs {What}", game.Id, path, wrong);
                continue;
            }
            if (game.PlayerColors is not null)
                game.PlayerColors = CleanColors(game.PlayerColors);
            if (game.Tag.Length == 0)
                game.Tag = game.Name;
            if (game.Short.Length == 0)
                game.Short = game.Tag.Length <= 4 ? game.Tag : game.Tag[..2].ToUpperInvariant();
            game.Colors ??= PlainColors;
            _games.Add(game);
        }
        if (_games.Count == 0)
            _games.Add(new GameEntry
            {
                Id = GameIds.Default, Name = "Community Patch", Tag = "Community Patch", Short = "CP", Status = GameAvailability.BuiltIn,
                ServerMod = GameServerData.Default.Mod, Index = "/patch/index.json", Default = true, Ladder = true, Colors = PlainColors,
            });
        // One default game: the first that says so and can be played, else the first that can.
        GameEntry first = _games.FirstOrDefault(g => g.Default && g.Playable) ?? _games.FirstOrDefault(g => g.Playable) ?? _games[0];
        foreach (GameEntry game in _games)
            game.Default = game == first;
        Default = first;
        IReadOnlyList<BenchmarkRecording> recordings = BenchmarkFiles.Read(options.Value.SiteDirectory, log);
        foreach (GameEntry game in _games)
            game.Benchmark = BenchmarkFiles.For(game, recordings);
    }

    private static bool WrongHide(List<string> hide) =>
        hide.Any(h => h.Length == 0 || Path.IsPathRooted(h) || h.Split('/', '\\').Contains("..") || h.Any(char.IsControl));

    private static bool WrongArmies(List<ArmyInfo> armies) =>
        armies.Count == 0 || armies.Any(a => a.Template < 0 || string.IsNullOrWhiteSpace(a.Name)) || armies.DistinctBy(a => a.Template).Count() != armies.Count;

    private static bool WrongColors(List<PlayerColor> colors) =>
        colors.Any(c => c is null || c.Hex is not { Length: 7 } || c.Hex[0] != '#' || !c.Hex.Skip(1).All(char.IsAsciiHexDigit) || c.Name is null || c.Name.Length > 64);

    /// <summary>The colors of a list that WrongColors passed, as the lobby keeps them: upper-case hex, trimmed names; null for none.</summary>
    private static List<PlayerColor>? CleanColors(List<PlayerColor> colors) =>
        colors.Count == 0 ? null : colors.Select(c => new PlayerColor(c.Hex.ToUpperInvariant(), c.Name.Trim())).ToList();

    /// <summary>
    /// What the build of a mod that the site gives out says of itself, over games.json: its size from the index of its
    /// archives, and from its manifest (mod.json beside the archives, as the kit puts it) its data checksum, the paths its
    /// servers must not see, its armies and its maps. So a new build of the mod needs no change of games.json. Without the
    /// manifest, or with one of another build, games.json says it.
    /// </summary>
    private static void ReadBuild(GameEntry game, string indexPath, ILogger log)
    {
        var json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        ModIndex? index;
        try
        {
            index = JsonSerializer.Deserialize<ModIndex>(File.ReadAllText(indexPath), json);
        }
        catch (JsonException e)
        {
            log.LogWarning("Game {Game}: its index {File} cannot be read ({Error})", game.Id, indexPath, e.Message);
            return;
        }
        if (index is null)
            return;
        if (index.Size > 0)
            game.Size = index.Size;
        if (index.Version.Length == 0 || index.Version.StartsWith('.') || index.Version.IndexOfAny(new[] { '/', '\\' }) >= 0)
            return;
        string folder = Path.Combine(Path.GetDirectoryName(indexPath)!, index.Version);
        if (Directory.Exists(folder))
            game.DataVersion = index.Version;
        string path = Path.Combine(folder, "mod.json");
        if (!File.Exists(path))
        {
            log.LogInformation("Game {Game}: build {Version}, without a manifest", game.Id, index.Version);
            return;
        }
        ModManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ModManifest>(File.ReadAllText(path), json);
        }
        catch (JsonException e)
        {
            log.LogWarning("Game {Game}: its manifest {File} cannot be read ({Error})", game.Id, path, e.Message);
            return;
        }
        if (manifest is null || manifest.Id != game.Id || manifest.Version != index.Version)
        {
            log.LogWarning("Game {Game}: {File} is the manifest of {Id} {Version}, not of this build", game.Id, path, manifest?.Id, manifest?.Version);
            return;
        }
        if (manifest.DataChecksum.Length == 8 && manifest.DataChecksum.All(char.IsAsciiHexDigit))
            game.DataChecksum = manifest.DataChecksum.ToUpperInvariant();
        if (manifest.Hide is not null && !WrongHide(manifest.Hide))
            game.Hide = manifest.Hide;
        if (manifest.Armies is not null && !WrongArmies(manifest.Armies))
            game.Armies = manifest.Armies.Select(a => new ArmyInfo(a.Template, a.Name)).ToList();
        // The colors of the build: its own, or none for Zero Hour's (an empty list). A manifest of before names none.
        if (manifest.Colors is not null && WrongColors(manifest.Colors))
            log.LogWarning("Game {Game}: the colors of {File} are not #RRGGBB with a name: the lobby offers those of games.json", game.Id, path);
        else if (manifest.Colors is not null)
            game.PlayerColors = manifest.Colors;
        if (manifest.MapsFile.Length > 0 && Path.GetFileName(manifest.MapsFile) == manifest.MapsFile && File.Exists(Path.Combine(folder, manifest.MapsFile)))
            game.MapsFile = Path.Combine(folder, manifest.MapsFile);
        log.LogInformation("Game {Game}: build {Version} of {File}", game.Id, index.Version, path);
    }

    public IReadOnlyList<GameEntry> All => _games;

    /// <summary>The game of new rooms that name none.</summary>
    public GameEntry Default { get; }

    /// <summary>A game by its id; the default one for none.</summary>
    public GameEntry? Find(string? id) => string.IsNullOrEmpty(id) ? Default : _games.FirstOrDefault(g => g.Id == id);

    /// <summary>The game of a new room: one of the catalog that can be played.</summary>
    public GameEntry ForRoom(string? id)
    {
        GameEntry game = Find(id) ?? throw new LobbyException("unknown_game", "There is no such game.");
        if (!game.Playable)
            throw new LobbyException("game_unavailable", $"{game.Name} cannot be played here yet.");
        return game;
    }

    /// <summary>What the page gets of a game, with how many play it now and played it this week.</summary>
    public static GameInfo InfoOf(GameEntry game, IReadOnlyList<string> maps, int playingNow, int rooms, int thisWeek, string enginePath = "") =>
        new(game.Id, game.Name, game.Tag, game.Short, game.Tagline, game.Version, game.Byline, game.Description, game.Status, game.Size,
            game.DataChecksum, game.Index, game.Default, game.Ladder, game.Year, game.Authors, game.CreditsNote, game.Links, game.Source,
            game.Needs, game.Permission, game.Colors!, game.ArmyList, maps, playingNow, rooms, thisWeek,
            Icon: game.Icon.Length > 0 && game.Icon.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && !game.Icon.StartsWith('.') ? game.Icon : "",
            PlayerColors: game.ColorList,
            // Only an engine of its own: the page knows that of the others.
            EnginePath: game.Engine.Length > 0 ? enginePath : "",
            Benchmark: game.Benchmark);
}

/// <summary>The games for the page (LobbyRoutes.Games), with how many play each now and played it this week.</summary>
public static class GameCounts
{
    public static async Task<List<GameInfo>> ListAsync(GameCatalog games, Catalog maps, RoomManager rooms, MatchManager matches, LobbyDb db, TimeProvider time)
    {
        // The people of the rooms of a game, and of its matches that are on.
        var inRooms = rooms.List().GroupBy(r => r.Game)
            .ToDictionary(g => g.Key, g => (Players: g.Sum(r => r.Slots.Count(s => s.State == SlotState.Player)), Rooms: g.Count()));
        Dictionary<string, (int Players, int Matches)> inMatches = matches.PlayingByGame();
        DateTime since = time.GetUtcNow().UtcDateTime - TimeSpan.FromDays(7);
        var played = await (from player in db.MatchPlayers
                            join match in db.Matches on player.MatchId equals match.Id
                            where match.CreatedAt >= since
                            select new { match.Game, player.UserId }).Distinct().ToListAsync();
        // A match of before the games played the default one.
        var week = played.GroupBy(p => p.Game.Length > 0 ? p.Game : games.Default.Id).ToDictionary(g => g.Key, g => g.Select(p => p.UserId).Distinct().Count());
        return games.All.Select(game =>
        {
            var (roomPlayers, roomCount) = inRooms.GetValueOrDefault(game.Id);
            var (matchPlayers, matchCount) = inMatches.GetValueOrDefault(game.Id);
            return GameCatalog.InfoOf(game, maps.MapsOf(game), roomPlayers + matchPlayers, roomCount + matchCount, week.GetValueOrDefault(game.Id), matches.EnginePathOf(game));
        }).ToList();
    }
}
