using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lobby.Contracts;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

/// <summary>A map as the game needs it in the game options: its folder and file size. A custom map is not
/// part of the game: its files lie in Folder under the custom maps directory, and clients download them.</summary>
/// <param name="Sides">The start positions (from 0) of each half of the map, for a battle of two sides.</param>
/// <param name="Games">The games that have the map, as a map of a mod; null for those that play the maps of Zero Hour (GameEntry.Maps).</param>
/// <param name="Title">The name that the game shows for it, where its maps file has one: the name of its folder otherwise.</param>
/// <param name="Bot">The computer player that the map's scripts need, which a room on it has locked in its slot (an AOD map's
/// attacker, see tools/maps/aod_bots.py); null for none.</param>
public sealed record GameMap(string Id, string Name, string Path, int Size, int MaxPlayers, bool Custom = false, string Folder = "", int[][]? Sides = null,
    string[]? Games = null, string? Title = null, MapBot? Bot = null, string? Kind = null, int[]? Field = null, int Order = 0);

/// <summary>A file of a custom map on the lobby's disk.</summary>
public sealed record CustomMapFile(string Name, string Path, long Size, string Sha256)
{
    public MapFileInfo ToInfo() => new(Name, Size, Sha256);
}

public sealed class Catalog
{
    private readonly Dictionary<string, GameMap> _maps;
    private readonly Dictionary<string, List<CustomMapFile>> _files = new();
    private readonly List<RegionOptions> _regions;

    public Catalog(IOptions<LobbyOptions> options, IHostEnvironment environment, ILogger<Catalog> log, GameCatalog? games = null)
    {
        string Rooted(string file) => Path.IsPathRooted(file) ? file : Path.Combine(environment.ContentRootPath, file);
        var json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var maps = JsonSerializer.Deserialize<List<GameMap>>(File.ReadAllText(Rooted(options.Value.MapsFile)), json) ?? new List<GameMap>();
        // The maps of a game of their own: of that game alone, and the only ones it plays.
        foreach (GameEntry game in games?.All.Where(g => g.MapsFile.Length > 0) ?? Enumerable.Empty<GameEntry>())
        {
            string file = Rooted(game.MapsFile);
            if (!File.Exists(file))
            {
                log.LogWarning("Game {Game} has no maps: {File} is missing", game.Id, file);
                game.Maps = new List<string>();
                continue;
            }
            // Its file is the whole list: maps of maps.json for it alone, as those before the file came, give way.
            maps.RemoveAll(m => m.Games is { Length: 1 } only && only[0] == game.Id);
            List<GameMap> listed = JsonSerializer.Deserialize<List<GameMap>>(File.ReadAllText(file), json) ?? new List<GameMap>();
            // Named by its title where no other of its maps has that title, else by its folder.
            HashSet<string> titles = listed.Where(m => !string.IsNullOrWhiteSpace(m.Title)).GroupBy(m => m.Title!.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(same => same.Count() == 1).Select(same => same.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<GameMap> own = listed
                .Where(m => maps.All(other => other.Id != m.Id))
                .Select(m => m with { Name = m.Title is not null && titles.Contains(m.Title.Trim()) ? m.Title.Trim() : m.Name, Games = new[] { game.Id } })
                .ToList();
            maps.AddRange(own);
            game.Maps = own.Select(m => m.Id).ToList();
            log.LogInformation("Game {Game}: {Count} maps of its own from {File}", game.Id, own.Count, file);
        }
        string customDirectory = Rooted(options.Value.CustomMapsDirectory);
        _maps = new Dictionary<string, GameMap>();
        foreach ((GameMap listed, int order) in maps.Select((m, i) => (m, i)).Where(p => p.m.MaxPlayers >= 1 && p.m.MaxPlayers <= GameOptionsBuilder.MaxPlayers))
        {
            GameMap map = listed with { Order = order };
            if (map.Sides is not null && !AreSides(map.Sides, map.MaxPlayers))
            {
                log.LogWarning("Map {Map} has sides that are not two halves of its start positions, it gets none", map.Id);
                map = map with { Sides = null };
            }
            if (map.Bot is not null && !IsBot(map.Bot, map.MaxPlayers))
            {
                log.LogWarning("Map {Map} has a bot that is not of its slots, starts and teams, it gets none", map.Id);
                map = map with { Bot = null };
            }
            if (map.Field is not null && (map.Field.Length != 2 || map.Field.Any(cells => cells is < 1 or > 10000)))
                map = map with { Field = null };
            map = map with { Kind = KindOf(map) };
            if (!map.Custom)
            {
                _maps[map.Id] = map;
                continue;
            }
            // The game options carry the size of the map file, so it comes from the file itself.
            List<CustomMapFile> files = ReadCustomMap(Path.Combine(customDirectory, map.Folder));
            CustomMapFile? mapFile = files.FirstOrDefault(f => string.Equals(f.Name, map.Folder + ".map", StringComparison.OrdinalIgnoreCase));
            if (mapFile is null)
            {
                log.LogWarning("Custom map {Map} has no {File} in {Directory}, it is left out", map.Id, map.Folder + ".map", customDirectory);
                continue;
            }
            _maps[map.Id] = map with { Size = (int)mapFile.Size };
            _files[map.Id] = files;
        }
        _regions = options.Value.Regions.Count > 0 ? options.Value.Regions : new List<RegionOptions> { new() };
    }

    /// <summary>
    /// The section of the choice a map is in: the one maps.json names, else of the game for a map of the game, defense
    /// for one with a bot of its own, ours for one with two sides (made for this lobby), community for any other.
    /// </summary>
    private static string KindOf(GameMap map) =>
        map.Kind is not null && MapKinds.All.Contains(map.Kind) ? map.Kind
        : !map.Custom ? MapKinds.Official
        : map.Bot is not null ? MapKinds.Defense
        : map.Sides is not null ? MapKinds.Own
        : MapKinds.Community;

    /// <summary>Two sides that hold every start position of the map once.</summary>
    private static bool AreSides(int[][] sides, int maxPlayers)
    {
        if (sides.Length != 2 || sides.Any(side => side is null || side.Length == 0))
            return false;
        int[] all = sides.SelectMany(side => side).ToArray();
        return all.Length == maxPlayers && all.All(start => start >= 0 && start < maxPlayers) && all.Distinct().Count() == all.Length;
    }

    /// <summary>A bot in a slot and at a start of the map, beside at least one person, of an army and a team of the lobby.</summary>
    private static bool IsBot(MapBot bot, int maxPlayers) =>
        maxPlayers >= 2 && bot.Slot >= 0 && bot.Slot < maxPlayers && bot.StartPosition >= 0 && bot.StartPosition < maxPlayers &&
        bot.Army != Army.Random && bot.Team >= -1 && bot.Team <= RoomManager.MaxTeam;

    private static List<CustomMapFile> ReadCustomMap(string folder)
    {
        var files = new List<CustomMapFile>();
        if (!Directory.Exists(folder))
            return files;
        foreach (string file in Directory.EnumerateFiles(folder).OrderBy(f => f, StringComparer.Ordinal))
        {
            using FileStream stream = File.OpenRead(file);
            string hash = Convert.ToHexStringLower(SHA256.HashData(stream));
            files.Add(new CustomMapFile(Path.GetFileName(file), file, stream.Length, hash));
        }
        return files;
    }

    public IReadOnlyCollection<GameMap> Maps => _maps.Values;

    public MapInfo InfoOf(GameMap map) =>
        new(map.Id, map.Name, map.MaxPlayers, map.Folder, map.Custom ? FilesOf(map.Id).Select(f => f.ToInfo()).ToList() : null, map.Sides, map.Games, map.Bot,
            map.Kind ?? MapKinds.Official, map.Field, 0, map.Order);

    /// <summary>The files of a custom map; none for a map of the game.</summary>
    public IReadOnlyList<CustomMapFile> FilesOf(string mapId) => _files.GetValueOrDefault(mapId) ?? new List<CustomMapFile>();

    public IReadOnlyList<RegionOptions> Regions => _regions;

    public GameMap? FindMap(string id) => _maps.GetValueOrDefault(id);

    /// <summary>Whether the game has the map: one of its list, or else one that names no games or names it.</summary>
    public static bool IsMapOf(GameMap map, GameEntry game) =>
        game.Maps is not null ? game.Maps.Contains(map.Id) : map.Games is null || map.Games.Contains(game.Id);

    /// <summary>The ids of the maps of a game.</summary>
    public IReadOnlyList<string> MapsOf(GameEntry game) =>
        _maps.Values.Where(m => IsMapOf(m, game)).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Select(m => m.Id).ToList();

    public RegionOptions? FindRegion(string id) => _regions.FirstOrDefault(r => r.Id == id);
}

public sealed class LobbyException : Exception
{
    public LobbyException(string code, string message) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed class SlotData
{
    public SlotState State { get; set; }
    public Guid? UserId { get; set; }
    public string? Login { get; set; }
    public Army Army { get; set; } = Army.Random;
    public int Color { get; set; } = -1;
    public int Team { get; set; } = -1;
    public int StartPosition { get; set; } = -1;
    public bool Ready { get; set; }
    public BotDifficulty Bot { get; set; } = BotDifficulty.Hard;
    /// <summary>How much of a custom map the player has, in percent, while it downloads: the others see it.</summary>
    public int MapProgress { get; set; } = 100;

    /// <summary>Why the player's browser cannot play, from the checks of his page; null when it can or did not say.</summary>
    public string? Problem { get; set; }

    /// <summary>The round trip of his page to this service through the way of the game, in milliseconds; -1 unknown.</summary>
    public int RoundTripMs { get; set; } = -1;

    /// <summary>How far the player's browser has the game of the room, in percent: 100 once its engine runs it, less while a
    /// mod downloads or the engine starts again with it. The others see it.</summary>
    public int GameProgress { get; set; } = 100;

    /// <summary>The bot of the room's map (GameMap.Bot): it stays, and its army, team and start are the map's.</summary>
    public bool Locked { get; set; }

    /// <summary>TheSuperHackers @feature tedovichka 21/12/2026 The person of the saved game whose place this is, in a room of a
    /// saved game (Room.Resume): only he takes it.</summary>
    public Guid? ReservedFor { get; set; }

    public void Clear(SlotState state)
    {
        MapProgress = 100;
        GameProgress = 100;
        Problem = null;
        RoundTripMs = -1;
        State = state;
        Bot = BotDifficulty.Hard;
        UserId = null;
        Login = null;
        Army = Army.Random;
        Color = -1;
        Team = -1;
        StartPosition = -1;
        Ready = false;
        Locked = false;
        ReservedFor = null;
    }
}

public sealed class Room
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public GameMap Map { get; set; } = null!;
    /// <summary>The game the room plays: the Community Patch, Zero Hour 1.04 or a mod.</summary>
    public GameEntry Game { get; init; } = null!;
    public string Region { get; init; } = "";
    public byte[]? PasswordHash { get; init; }
    public RoomSettings Settings { get; set; } = new();
    public Guid HostId { get; set; }
    public SlotData[] Slots { get; } = Enumerable.Range(0, GameOptionsBuilder.MaxPlayers).Select(_ => new SlotData()).ToArray();
    public bool Starting { get; set; }

    /// <summary>TheSuperHackers @feature tedovichka 21/12/2026 The saved game the room plays on from, or null: its slots are those
    /// of the saved game, which nothing in the room changes.</summary>
    public SavedResume? Resume { get; init; }

    /// <summary>The people in the room.</summary>
    public IEnumerable<SlotData> Players => Slots.Where(s => s.State == SlotState.Player);

    /// <summary>Everyone who plays: people and bots.</summary>
    public IEnumerable<SlotData> Participants => Slots.Where(s => s.State is SlotState.Player or SlotState.Bot);
}

/// <summary>Rooms live in memory: a restart of the service closes them, games keep running.</summary>
public sealed class RoomManager
{
    /// <summary>
    /// The last color of Zero Hour: 8 from Multiplayer.ini and 24 that the engine adds, for 32 players. A game whose mod has
    /// colors of its own has those in their place (GameEntry.ColorCount).
    /// </summary>
    public const int MaxColor = 31;
    public const int MaxTeam = 3;

    private readonly object _lock = new();
    private readonly Dictionary<Guid, Room> _rooms = new();
    private readonly Dictionary<Guid, Guid> _roomOfUser = new();
    /// <summary>The game that the engine of each player's page runs, as the page last said (SetGame); the default one when it did not.</summary>
    private readonly Dictionary<Guid, string> _gameOfUser = new();
    private readonly Catalog _catalog;
    private readonly GameCatalog _games;

    public RoomManager(Catalog catalog, GameCatalog games)
    {
        _catalog = catalog;
        _games = games;
    }

    private static byte[] HashPassword(string password) => SHA256.HashData(Encoding.UTF8.GetBytes(password));

    public RoomInfo Create(Guid userId, string login, CreateRoomRequest request)
    {
        string name = (request.Name ?? "").Trim();
        if (name.Length is < 1 or > 40)
            throw new LobbyException("invalid_name", "A room name has 1 to 40 characters.");
        GameEntry game = _games.ForRoom(request.Game);
        GameMap map = _catalog.FindMap(request.MapId) ?? throw new LobbyException("unknown_map", "There is no such map.");
        if (!Catalog.IsMapOf(map, game))
            throw new LobbyException("map_not_in_game", $"{game.Name} has no such map.");
        if (_catalog.FindRegion(request.Region) is null)
            throw new LobbyException("unknown_region", "There is no such region.");
        RoomSettings settings = request.Settings ?? new RoomSettings();
        if (settings.Invalid() is string wrong)
            throw new LobbyException("invalid_settings", wrong);
        if (!Enum.IsDefined(request.Preset))
            throw new LobbyException("invalid_preset", "There is no such way to fill a room.");
        if (request.Preset == RoomPreset.TwoSides && map.Sides is null)
            throw new LobbyException("no_sides", "This map has no two halves for a battle of two sides.");
        // A battle of two sides is full of bots, and a match with bots is never rated; nor one of a game off the ladder.
        if (request.Preset == RoomPreset.TwoSides || !game.Ladder || !settings.Ratable)
            settings = settings with { Rated = false };

        lock (_lock)
        {
            if (_roomOfUser.ContainsKey(userId))
                throw new LobbyException("already_in_room", "Leave your room first.");
            var room = new Room
            {
                Id = Guid.NewGuid(),
                Name = name,
                Map = map,
                Game = game,
                Region = request.Region,
                PasswordHash = string.IsNullOrEmpty(request.Password) ? null : HashPassword(request.Password),
                Settings = settings,
                HostId = userId,
            };
            for (int i = 0; i < room.Slots.Length; ++i)
                room.Slots[i].Clear(i < map.MaxPlayers ? SlotState.Open : SlotState.Closed);
            Seat(room, map.Bot?.Slot == 0 ? 1 : 0, userId, login);
            if (request.Preset == RoomPreset.TwoSides)
                FillTwoSides(room);
            PlaceMapBot(room);
            _rooms[room.Id] = room;
            return ToInfo(room);
        }
    }

    /// <summary>
    /// TheSuperHackers @feature tedovichka 21/12/2026 A room of a saved game: the map, the game and the slots of its match, the
    /// bots ready, the place of each person kept for him, and the one who opens it in his own place as its host.
    /// </summary>
    public RoomInfo CreateResume(Guid userId, string login, string name, GameEntry game, GameMap map, string region, SavedResume resume)
    {
        lock (_lock)
        {
            if (_roomOfUser.ContainsKey(userId))
                throw new LobbyException("already_in_room", "Leave your room first.");
            if (_rooms.Values.Any(r => r.Resume?.MatchId == resume.MatchId))
                throw new LobbyException("resume_open", "A room plays on from a save of this match already: join it.");
            var room = new Room
            {
                Id = Guid.NewGuid(),
                Name = name,
                Map = map,
                Game = game,
                Region = region,
                Settings = resume.Settings,
                HostId = userId,
                Resume = resume,
            };
            for (int i = 0; i < room.Slots.Length; ++i)
                room.Slots[i].Clear(SlotState.Closed);
            foreach (PlayerSetup player in resume.Players)
            {
                if (player.Slot < 0 || player.Slot >= room.Slots.Length)
                    continue;
                SlotData slot = room.Slots[player.Slot];
                slot.Clear(player.IsBot ? SlotState.Bot : SlotState.Open);
                (slot.Army, slot.Color, slot.Team, slot.StartPosition, slot.Locked) = (player.Army, player.Color, player.Team, player.StartPosition, true);
                if (player.Bot is BotDifficulty bot)
                {
                    slot.Bot = bot;
                    slot.Ready = true;
                }
                else
                {
                    slot.ReservedFor = player.UserId;
                    slot.Login = player.Login;
                }
            }
            int own = Array.FindIndex(room.Slots, s => s.ReservedFor == userId);
            if (own < 0)
                throw new LobbyException("not_your_save", "Only the players of its match play on from a saved game.");
            SeatReserved(room, own, userId, login);
            _rooms[room.Id] = room;
            return ToInfo(room);
        }
    }

    /// <summary>A person of the saved game into his place, which keeps what the match had. Under the lock.</summary>
    private void SeatReserved(Room room, int index, Guid userId, string login)
    {
        SlotData slot = room.Slots[index];
        slot.State = SlotState.Player;
        slot.UserId = userId;
        slot.Login = login;
        slot.Ready = false;
        slot.MapProgress = room.Map.Custom ? 0 : 100;
        slot.GameProgress = GameOf(userId) == room.Game.Id ? 100 : 0;
        _roomOfUser[userId] = room.Id;
    }

    /// <summary>A room of a saved game changes nothing of the saved game. Under the lock.</summary>
    private static void RefuseInResume(Room room)
    {
        if (room.Resume is not null)
            throw new LobbyException("resume_fixed", "A saved game plays on as it was saved.");
    }

    /// <summary>
    /// Hard bots in every other slot, ready to start. The players of a side are a team and start on
    /// its half of the map: the host and the first bots on the first side, the other bots on the second.
    /// </summary>
    private static void FillTwoSides(Room room)
    {
        int[][] sides = room.Map.Sides!;
        int[] firstSide = sides[0];
        int[] secondSide = sides[1];
        for (int index = 0; index < room.Map.MaxPlayers; ++index)
        {
            SlotData slot = room.Slots[index];
            if (index > 0)
            {
                slot.Clear(SlotState.Bot);
                slot.Bot = BotDifficulty.Hard;
                slot.Ready = true;
            }
            bool first = index < firstSide.Length;
            slot.Team = first ? 0 : 1;
            slot.StartPosition = first ? firstSide[index] : secondSide[index - firstSide.Length];
        }
    }

    /// <summary>
    /// The bot that the room's map needs (GameMap.Bot) into its slot, locked: the map's army, start and team, hard and
    /// ready. A person in that slot moves to the first free place. Under the lock, with a free place for him.
    /// </summary>
    private static void PlaceMapBot(Room room)
    {
        if (room.Map.Bot is not MapBot bot)
            return;
        SlotData slot = room.Slots[bot.Slot];
        if (slot.State == SlotState.Player)
            Move(slot, room.Slots[FreePlace(room)]);
        slot.Clear(SlotState.Bot);
        (slot.Locked, slot.Army, slot.StartPosition, slot.Team, slot.Ready) = (true, bot.Army, bot.StartPosition, bot.Team, true);
        foreach (SlotData other in room.Slots.Where(s => s != slot && s.StartPosition == bot.StartPosition))
            other.StartPosition = -1;
        // A bot in the room: the match is not rated.
        room.Settings = room.Settings with { Rated = false };
    }

    /// <summary>The first open or closed place of the room's map that is not its bot's; -1 for none.</summary>
    private static int FreePlace(Room room) =>
        Enumerable.Range(0, room.Map.MaxPlayers).FirstOrDefault(i => room.Slots[i].State is SlotState.Open or SlotState.Closed && i != room.Map.Bot?.Slot, -1);

    /// <summary>A person or a bot into another place, which was free; its old place is closed.</summary>
    private static void Move(SlotData moving, SlotData target)
    {
        (target.State, target.UserId, target.Login, target.Army, target.Color, target.Team, target.Bot, target.GameProgress) =
            (moving.State, moving.UserId, moving.Login, moving.Army, moving.Color, moving.Team, moving.Bot, moving.GameProgress);
        moving.Clear(SlotState.Closed);
    }

    /// <param name="bannedBy">Whether a player, the host of the room, banned the one who comes (BanList).</param>
    public RoomInfo Join(Guid userId, string login, Guid roomId, string? password, Func<Guid, bool>? bannedBy = null)
    {
        lock (_lock)
        {
            // A player who comes into the room they are in gets it again, as after the client lost its page.
            if (_roomOfUser.TryGetValue(userId, out Guid current) && current == roomId && _rooms.TryGetValue(roomId, out Room? own))
                return ToInfo(own);
            if (_roomOfUser.ContainsKey(userId))
                throw new LobbyException("already_in_room", "Leave your room first.");
            Room room = _rooms.GetValueOrDefault(roomId) ?? throw new LobbyException("unknown_room", "There is no such room.");
            if (bannedBy?.Invoke(room.HostId) == true)
                throw new LobbyException("banned", "The host banned you.");
            if (room.Starting)
                throw new LobbyException("room_starting", "The game in this room is starting.");
            if (room.PasswordHash is not null &&
                (password is null || !CryptographicOperations.FixedTimeEquals(room.PasswordHash, HashPassword(password))))
                throw new LobbyException("wrong_password", "Wrong room password.");
            // A room of a saved game is for the people of the saved game, each in his own place.
            if (room.Resume is not null)
            {
                int reserved = Array.FindIndex(room.Slots, s => s.ReservedFor == userId && s.State == SlotState.Open);
                if (reserved < 0)
                    throw new LobbyException("resume_reserved", "This room plays on from a saved game of other players.");
                SeatReserved(room, reserved, userId, login);
                return ToInfo(room);
            }
            int free = Array.FindIndex(room.Slots, s => s.State == SlotState.Open);
            if (free < 0)
                throw new LobbyException("room_full", "The room is full.");
            Seat(room, free, userId, login);
            return ToInfo(room);
        }
    }

    private void Seat(Room room, int index, Guid userId, string login)
    {
        SlotData slot = room.Slots[index];
        slot.Clear(SlotState.Player);
        slot.UserId = userId;
        slot.Login = login;
        // A custom map is missing until the player's page says that its game has it.
        slot.MapProgress = room.Map.Custom ? 0 : 100;
        // The game of the room is there once the engine of his page runs it; a page that never said runs the default one.
        slot.GameProgress = GameOf(userId) == room.Game.Id ? 100 : 0;
        _roomOfUser[userId] = room.Id;
    }

    /// <summary>The game the engine of the player's page runs, as it last said. Under the lock.</summary>
    private string GameOf(Guid userId) => _gameOfUser.GetValueOrDefault(userId) ?? _games.Default.Id;

    /// <summary>
    /// The page says which game its engine runs now, and how far it has the game of its room (0 to 100) while it gets it:
    /// a mod that downloads, an engine that starts again with it. The slot has the game once the engine runs it. Comes
    /// back with the room when the slot changed, else null.
    /// </summary>
    public RoomInfo? SetGame(Guid userId, string running, int progress)
    {
        if (_games.Find(running) is null)
            throw new LobbyException("unknown_game", "There is no such game.");
        lock (_lock)
        {
            _gameOfUser[userId] = running;
            if (!_roomOfUser.TryGetValue(userId, out Guid id) || !_rooms.TryGetValue(id, out Room? room) || room.Starting)
                return null;
            SlotData slot = room.Slots.First(s => s.UserId == userId);
            int percent = running == room.Game.Id ? 100 : Math.Clamp(progress, 0, 99);
            if (slot.GameProgress == percent)
                return null;
            slot.GameProgress = percent;
            // Ready only with the game.
            if (percent < 100)
                slot.Ready = false;
            return ToInfo(room);
        }
    }

    /// <summary>The player went offline: a page that comes again says its game again.</summary>
    public void Forget(Guid userId)
    {
        lock (_lock)
            _gameOfUser.Remove(userId);
    }

    /// <summary>Returns the room after the user left, or null when it closed. roomId is the room the user was in.</summary>
    public RoomInfo? Leave(Guid userId, out Guid? roomId)
    {
        lock (_lock)
        {
            roomId = null;
            if (!_roomOfUser.Remove(userId, out Guid id) || !_rooms.TryGetValue(id, out Room? room))
                return null;
            roomId = id;
            Vacate(room, userId);
            SlotData? next = room.Players.FirstOrDefault();
            if (next is null)
            {
                _rooms.Remove(id);
                return null;
            }
            if (room.HostId == userId)
                room.HostId = next.UserId!.Value;
            return ToInfo(room);
        }
    }

    /// <summary>The place of a person who goes, open again. Under the lock.</summary>
    private static void Vacate(Room room, Guid userId)
    {
        SlotData slot = room.Slots.First(s => s.UserId == userId);
        // In a room of a saved game the place stays his, as the match had it.
        if (slot.ReservedFor is not null)
            (slot.State, slot.UserId, slot.Ready) = (SlotState.Open, null, false);
        else
            slot.Clear(SlotState.Open);
    }

    /// <summary>
    /// TheSuperHackers @feature tedovichka 26/12/2026 The host removes a person from his room. The room after it; null when that
    /// person is not in it, as one who just left by himself.
    /// </summary>
    public RoomInfo? Kick(Guid hostId, Guid userId)
    {
        lock (_lock)
        {
            Room room = RoomOfLocked(hostId);
            if (room.HostId != hostId)
                throw new LobbyException("not_host", "Only the host removes a player.");
            if (userId == hostId)
                throw new LobbyException("own_kick", "The host leaves the room instead.");
            if (!_roomOfUser.TryGetValue(userId, out Guid id) || id != room.Id)
                return null;
            _roomOfUser.Remove(userId);
            Vacate(room, userId);
            return ToInfo(room);
        }
    }

    /// <summary>The same for a person whom a player banned, from wherever he did it: null as well when that one is not in a
    /// room of which he is the host, or its match starts already.</summary>
    public RoomInfo? KickBanned(Guid ownerId, Guid userId)
    {
        lock (_lock)
        {
            return _roomOfUser.TryGetValue(ownerId, out Guid id) && _rooms.TryGetValue(id, out Room? room) && room.HostId == ownerId && !room.Starting
                ? Kick(ownerId, userId) : null;
        }
    }

    public RoomInfo ChangeSlot(Guid userId, SlotChange change)
    {
        lock (_lock)
        {
            Room room = RoomOfLocked(userId);
            RefuseInResume(room);
            return ApplyChange(room, room.Slots.First(s => s.UserId == userId), change);
        }
    }

    private static RoomInfo ApplyChange(Room room, SlotData slot, SlotChange change)
    {
        if (slot.Locked && room.Map.Bot is MapBot fixedBot && ((change.Army is Army wanted && wanted != fixedBot.Army) ||
            (change.Team is int newTeam && newTeam != fixedBot.Team) || (change.StartPosition is int newStart && newStart != fixedBot.StartPosition)))
            throw new LobbyException("bot_locked", "The map has this bot's army, team and start.");
        if (change.Army is Army army)
        {
            if (!room.Game.HasArmy(army))
                throw new LobbyException("invalid_army", $"{room.Game.Name} has no such army.");
            slot.Army = army;
        }
        if (change.Color is int color)
        {
            // A color is a place in the list of the room's game, which a mod may have of its own.
            int colors = room.Game.ColorCount;
            if (color < -1 || color >= colors)
                throw new LobbyException("invalid_color", $"Colors are -1 for random or 0 to {colors - 1}.");
            if (color >= 0 && room.Participants.Any(p => p != slot && p.Color == color))
                throw new LobbyException("color_taken", "Another player has this color.");
            slot.Color = color;
        }
        if (change.Team is int team)
        {
            if (team < -1 || team > MaxTeam)
                throw new LobbyException("invalid_team", "Teams are -1 for none or 0 to 3.");
            slot.Team = team;
        }
        if (change.StartPosition is int start)
        {
            if (start < -1 || start >= room.Map.MaxPlayers)
                throw new LobbyException("invalid_start", "There is no such start position on this map.");
            if (start >= 0 && room.Participants.Any(p => p != slot && p.StartPosition == start))
                throw new LobbyException("start_taken", "Another player starts there.");
            slot.StartPosition = start;
        }
        return ToInfo(room);
    }

    /// <summary>The host puts a bot into an open slot, changes its difficulty, or takes it out with null.</summary>
    public RoomInfo SetBot(Guid userId, int index, BotDifficulty? difficulty)
    {
        lock (_lock)
        {
            Room room = HostRoomLocked(userId);
            RefuseInResume(room);
            if (index < 0 || index >= room.Map.MaxPlayers)
                throw new LobbyException("invalid_slot", "There is no such slot on this map.");
            SlotData slot = room.Slots[index];
            // The map's own bot stays, and keeps its difficulty unless the map's scripts depend on it.
            if (slot.Locked && (difficulty is null || (difficulty != slot.Bot && room.Map.Bot?.Difficulty != true)))
                throw new LobbyException("bot_locked", difficulty is null ? "The map needs this bot." : "The map has this bot's difficulty.");
            if (difficulty is null)
            {
                if (slot.State != SlotState.Bot)
                    throw new LobbyException("not_bot", "There is no bot in this slot.");
                slot.Clear(SlotState.Open);
                return ToInfo(room);
            }
            if (!Enum.IsDefined(difficulty.Value))
                throw new LobbyException("invalid_bot", "There is no such difficulty.");
            if (slot.State == SlotState.Open)
            {
                slot.Clear(SlotState.Bot);
                slot.Ready = true;
                // A bot in the room: the match is not rated.
                room.Settings = room.Settings with { Rated = false };
            }
            else if (slot.State != SlotState.Bot)
                throw new LobbyException("slot_taken", "This slot is not free.");
            slot.Bot = difficulty.Value;
            return ToInfo(room);
        }
    }

    /// <summary>
    /// The host changes the map of the room, as in the lobby of the game. Everybody keeps their place in the
    /// list while the new map has room for it, starts go back to random, and the players confirm again. A map with a bot
    /// of its own (an AOD map) has it in its slot, locked, and the one in its place moves; on another map that slot is free.
    /// </summary>
    public RoomInfo SetMap(Guid userId, string mapId)
    {
        GameMap map = _catalog.FindMap(mapId) ?? throw new LobbyException("unknown_map", "There is no such map.");
        lock (_lock)
        {
            Room room = RoomOfLocked(userId);
            if (room.HostId != userId)
                throw new LobbyException("not_host", "Only the host changes the map.");
            RefuseInResume(room);
            if (!Catalog.IsMapOf(map, room.Game))
                throw new LobbyException("map_not_in_game", $"{room.Game.Name} has no such map.");
            // The bot of the old map goes with it, and a bot in the place of the new map's own gives way to that one.
            bool Goes(SlotData slot, int index) => slot.Locked || (index == map.Bot?.Slot && slot.State == SlotState.Bot);
            int staying = room.Slots.Where((s, i) => s.State is SlotState.Player or SlotState.Bot && !Goes(s, i)).Count();
            if (staying + (map.Bot is null ? 0 : 1) > map.MaxPlayers)
                throw new LobbyException("map_too_small", $"This map has room for {map.MaxPlayers}; there are more in the room.");
            for (int index = 0; index < room.Slots.Length; ++index)
            {
                if (Goes(room.Slots[index], index))
                    room.Slots[index].Clear(SlotState.Open);
            }
            int oldMax = room.Map.MaxPlayers;
            room.Map = map;
            // Those beyond the places of the new map, and a person in the place of its bot, move up into its free places.
            for (int index = 0; index < room.Slots.Length; ++index)
            {
                SlotData moving = room.Slots[index];
                if (moving.State is not (SlotState.Player or SlotState.Bot) || (index < map.MaxPlayers && index != map.Bot?.Slot))
                    continue;
                Move(moving, room.Slots[FreePlace(room)]);
            }
            for (int index = 0; index < room.Slots.Length; ++index)
            {
                SlotData slot = room.Slots[index];
                if (index >= map.MaxPlayers)
                    slot.Clear(SlotState.Closed);
                else if (slot.State == SlotState.Closed && index >= oldMax)
                    slot.Clear(SlotState.Open);
                slot.StartPosition = -1;
                if (slot.State == SlotState.Player)
                {
                    slot.Ready = slot.UserId == room.HostId && slot.Ready;
                    // Each page says again that its game has the new map, the host's too.
                    slot.MapProgress = map.Custom ? 0 : 100;
                }
            }
            PlaceMapBot(room);
            return ToInfo(room);
        }
    }

    /// <summary>The host changes the settings of the match in the room: starting cash, superweapons, spectators. The players confirm again.</summary>
    public RoomInfo SetSettings(Guid userId, RoomSettings settings)
    {
        if (settings.Invalid() is string wrong)
            throw new LobbyException("invalid_settings", wrong);
        lock (_lock)
        {
            Room room = RoomOfLocked(userId);
            if (room.HostId != userId)
                throw new LobbyException("not_host", "Only the host changes the settings.");
            RefuseInResume(room);
            if (settings.Rated && (room.Slots.Any(s => s.State == SlotState.Bot) || !room.Game.Ladder || !settings.Ratable))
                settings = settings with { Rated = false };
            if (room.Settings == settings)
                return ToInfo(room);
            room.Settings = settings;
            foreach (SlotData slot in room.Slots.Where(s => s.State == SlotState.Player && s.UserId != room.HostId))
                slot.Ready = false;
            return ToInfo(room);
        }
    }

    /// <summary>The host picks army, color, team and start of a bot.</summary>
    public RoomInfo ChangeBot(Guid userId, int index, SlotChange change)
    {
        lock (_lock)
        {
            Room room = HostRoomLocked(userId);
            RefuseInResume(room);
            if (index < 0 || index >= room.Slots.Length || room.Slots[index].State != SlotState.Bot)
                throw new LobbyException("not_bot", "There is no bot in this slot.");
            return ApplyChange(room, room.Slots[index], change);
        }
    }

    private Room HostRoomLocked(Guid userId)
    {
        Room room = RoomOfLocked(userId);
        if (room.HostId != userId)
            throw new LobbyException("not_host", "Only the host manages bots.");
        return room;
    }

    /// <summary>How far the player's download of the map of the room is, 0 to 100. Null: nothing changed.</summary>
    public RoomInfo? SetMapProgress(Guid userId, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        lock (_lock)
        {
            Room room = RoomOfLocked(userId);
            SlotData slot = room.Slots.First(s => s.UserId == userId);
            if (slot.MapProgress == percent)
                return null;
            slot.MapProgress = percent;
            // Ready only with the map.
            if (percent < 100)
                slot.Ready = false;
            return ToInfo(room);
        }
    }

    /// <summary>What the checks of the player's page found: why it cannot play, or null, and its round trip. Null: nothing changed.</summary>
    public RoomInfo? SetChecks(Guid userId, string? problem, int roundTripMs)
    {
        problem = string.IsNullOrWhiteSpace(problem) ? null : problem.Length > 200 ? problem[..200] : problem;
        roundTripMs = Math.Clamp(roundTripMs, -1, 60000);
        lock (_lock)
        {
            Room room = RoomOfLocked(userId);
            SlotData slot = room.Slots.First(s => s.UserId == userId);
            // A round trip that moved by less than 20 ms is not worth telling the room again; a first one always is.
            bool known = slot.RoundTripMs >= 0, nowKnown = roundTripMs >= 0;
            if (slot.Problem == problem && known == nowKnown && Math.Abs(slot.RoundTripMs - roundTripMs) < 20)
                return null;
            slot.Problem = problem;
            slot.RoundTripMs = roundTripMs;
            // Ready only with a browser that can play.
            if (problem is not null)
                slot.Ready = false;
            return ToInfo(room);
        }
    }

    public RoomInfo SetReady(Guid userId, bool ready)
    {
        lock (_lock)
        {
            Room room = RoomOfLocked(userId);
            SlotData slot = room.Slots.First(s => s.UserId == userId);
            if (ready && slot.MapProgress < 100)
                throw new LobbyException("map_downloading", "Download the map first.");
            if (ready && slot.GameProgress < 100)
                throw new LobbyException("game_downloading", $"Get {room.Game.Name} first.");
            if (ready && slot.Problem is not null)
                throw new LobbyException("cannot_play", "This browser cannot play yet: " + slot.Problem);
            slot.Ready = ready;
            return ToInfo(room);
        }
    }

    /// <summary>Checks that the host may start, and locks the room against changes while the game starts.</summary>
    public Room BeginStart(Guid userId, bool allowSolo)
    {
        lock (_lock)
        {
            Room room = RoomOfLocked(userId);
            if (room.HostId != userId)
                throw new LobbyException("not_host", "Only the host starts the game.");
            if (room.Starting)
                throw new LobbyException("room_starting", "The game is already starting.");
            List<SlotData> players = room.Players.ToList();
            // A saved game plays on with all of its people.
            if (room.Slots.FirstOrDefault(s => s.ReservedFor is not null && s.State != SlotState.Player) is SlotData away)
                throw new LobbyException("resume_missing", $"{away.Login} is not in the room yet.");
            if (room.Participants.Count() < 2 && !allowSolo && room.Resume is null)
                throw new LobbyException("not_enough_players", "A game needs at least two players.");
            if (players.Any(p => p.UserId != room.HostId && !p.Ready))
                throw new LobbyException("not_ready", "Every player must be ready.");
            // A match on a map that a player's game lacks shows him an empty world: nobody starts without it, the host neither.
            if (players.FirstOrDefault(p => p.MapProgress < 100) is SlotData lacking)
                throw new LobbyException("map_missing", $"{lacking.Login} does not have the map in the game yet.");
            // Nor with a player whose engine runs another game: the server would refuse his data.
            if (players.FirstOrDefault(p => p.GameProgress < 100) is SlotData without)
                throw new LobbyException("game_missing", $"{without.Login} does not have {room.Game.Name} in the browser yet.");
            // A player whose browser cannot play would hold the match up at its start, waiting for him.
            if (players.FirstOrDefault(p => p.Problem is not null) is SlotData stuck)
                throw new LobbyException("cannot_play", $"{stuck.Login} cannot play: {stuck.Problem}");
            room.Starting = true;
            return room;
        }
    }

    public void CancelStart(Guid roomId)
    {
        lock (_lock)
        {
            if (_rooms.TryGetValue(roomId, out Room? room))
                room.Starting = false;
        }
    }

    /// <summary>The game started: the room closes and its players are in the game now.</summary>
    public void Close(Guid roomId)
    {
        lock (_lock)
        {
            if (!_rooms.Remove(roomId, out Room? room))
                return;
            foreach (SlotData slot in room.Players)
                _roomOfUser.Remove(slot.UserId!.Value);
        }
    }

    public RoomInfo? RoomOf(Guid userId)
    {
        lock (_lock)
        {
            return _roomOfUser.TryGetValue(userId, out Guid id) && _rooms.TryGetValue(id, out Room? room) ? ToInfo(room) : null;
        }
    }

    public IReadOnlyList<RoomInfo> List()
    {
        lock (_lock)
        {
            return _rooms.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(ToInfo).ToList();
        }
    }

    private Room RoomOfLocked(Guid userId)
    {
        if (_roomOfUser.TryGetValue(userId, out Guid id) && _rooms.TryGetValue(id, out Room? room))
        {
            if (room.Starting)
                throw new LobbyException("room_starting", "The game in this room is starting.");
            return room;
        }
        throw new LobbyException("not_in_room", "You are not in a room.");
    }

    private static RoomInfo ToInfo(Room room)
    {
        string host = room.Players.First(p => p.UserId == room.HostId).Login!;
        var slots = room.Slots.Select((s, i) => new SlotInfo(i, s.State, s.UserId, s.Login, s.Army, s.Color, s.Team, s.StartPosition,
            s.Ready, s.State == SlotState.Player && s.UserId == room.HostId, s.Bot, s.MapProgress, s.Problem, s.RoundTripMs, s.GameProgress, s.Locked)).ToList();
        return new RoomInfo(room.Id, room.Name, room.Map.Id, room.Map.Name, room.Region, host, room.Participants.Count(), room.Map.MaxPlayers,
            room.PasswordHash is not null, room.Starting, room.Settings, slots, room.Game.Id, room.Resume?.SavedGameId);
    }
}

/// <summary>Who is online, by their hub connections. A user may be connected more than once.</summary>
public sealed class PresenceTracker
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, (string Login, HashSet<string> Connections)> _users = new();

    /// <summary>Returns true when the user just came online.</summary>
    public bool Add(Guid userId, string login, string connectionId)
    {
        lock (_lock)
        {
            if (!_users.TryGetValue(userId, out var entry))
            {
                entry = (login, new HashSet<string>());
                _users[userId] = entry;
            }
            entry.Connections.Add(connectionId);
            return entry.Connections.Count == 1;
        }
    }

    /// <summary>Returns true when the user went offline.</summary>
    public bool Remove(Guid userId, string connectionId)
    {
        lock (_lock)
        {
            if (!_users.TryGetValue(userId, out var entry))
                return false;
            entry.Connections.Remove(connectionId);
            if (entry.Connections.Count > 0)
                return false;
            _users.Remove(userId);
            return true;
        }
    }

    public IReadOnlyList<string> Online()
    {
        lock (_lock)
        {
            return _users.Values.Select(u => u.Login).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
