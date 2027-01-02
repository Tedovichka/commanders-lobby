// The messages between the lobby service and its clients: the console client now, the
// interface inside the game later. Everything here travels as JSON.

namespace Lobby.Contracts;

/// <summary>
/// Player templates of Zero Hour, by their index in the game's PlayerTemplate.ini. A mod has templates of its own: an army
/// is then any index that its game lists (GameInfo.Armies), named or not here.
/// </summary>
public enum Army
{
    Random = -1,
    Usa = 2,
    China = 3,
    Gla = 4,
    UsaSuperweapon = 5,
    UsaLaser = 6,
    UsaAirForce = 7,
    ChinaTank = 8,
    ChinaInfantry = 9,
    ChinaNuke = 10,
    GlaToxin = 11,
    GlaDemolition = 12,
    GlaStealth = 13,
}

public enum SlotState
{
    Open,
    Closed,
    Player,
    Bot,
}

/// <summary>The skirmish AI of the game: E, M and H in the game options.</summary>
public enum BotDifficulty
{
    Easy,
    Medium,
    Hard,
}

public enum MatchState
{
    Starting,
    Running,
    Paused,
    Finished,
    Abandoned,
    /// <summary>Every player agreed to save and exit: no winner, the rating stays, the match plays on from its save.</summary>
    Saved,
}

public sealed record RegisterRequest(string Login, string Password);

public sealed record LoginRequest(string Login, string Password, bool Remember = true);

public sealed record AuthResponse(string Token, DateTimeOffset ExpiresAt, UserProfile User);

public sealed record UserProfile(Guid Id, string Login, int Rating, int Wins, int Losses);

public sealed record ErrorResponse(string Code, string Message);

/// <summary>The answer to a report of a problem, see ReportUpload: the name it has on the server, for the player to tell us.</summary>
public sealed record ReportResponse(string Id);

/// <summary>
/// A report of a problem that a player sends from the client to LobbyRoutes.Reports: multipart/form-data with a zip of the
/// logs of the client and the game as "report" and what the player wrote as "note".
/// </summary>
public static class ReportUpload
{
    public const long MaxBytes = 16 * 1024 * 1024;
    public const int MaxNoteLength = 1000;
    public const string FileField = "report";
    public const string NoteField = "note";

    /// <summary>The version of the client that sends the report.</summary>
    public const string VersionHeader = "X-Client-Version";
}

/// <summary>A region with its game servers. The client measures the ping itself and picks the lowest.</summary>
/// <param name="PingPath">Set when the games of the region go through the lobby: the client measures its latency with
/// requests to this path of the lobby, not with UDP to the ping port.</param>
public sealed record RegionInfo(string Id, string Name, string PingHost, int PingPort, string PingPath = "");

/// <summary>A file of a map that the game does not ship. The client downloads it from the lobby.</summary>
public sealed record MapFileInfo(string Name, long Size, string Sha256);

/// <summary>
/// The computer player that a map's scripts are written for, as the attacker of an AOD map: a room on the map has it in
/// Slot by itself, with this army, start (from 0) and team (-1 for none), and nobody changes them. Its color may change,
/// and its difficulty only where Difficulty says that the map's scripts depend on it.
/// </summary>
public sealed record MapBot(int Slot, Army Army, int StartPosition, int Team = -1, bool Difficulty = false);

/// <summary>A map. A custom one names its folder under Maps of the game and the files it needs there.</summary>
/// <param name="Sides">The start positions of each half of the map, for a battle of two sides; null if the map has none.</param>
/// <param name="Games">The games that have it alone, as the maps of a mod; null for a map of Zero Hour.</param>
/// <param name="Bot">The computer player that the map's scripts need, locked in its slot; null for none.</param>
/// <param name="Kind">The section of the choice of a map it is in: one of <see cref="MapKinds"/>.</param>
/// <param name="Field">The width and height of its playable area in cells; null when not known.</param>
/// <param name="Plays">The matches played on it in the last 30 days, in the list of the maps; 0 elsewhere.</param>
/// <param name="Order">Its place in the catalog: a map that came later has a higher one.</param>
public sealed record MapInfo(string Id, string Name, int MaxPlayers, string Folder = "", IReadOnlyList<MapFileInfo>? Files = null, int[][]? Sides = null,
    IReadOnlyList<string>? Games = null, MapBot? Bot = null, string Kind = MapKinds.Official, int[]? Field = null, int Plays = 0, int Order = 0)
{
    public bool IsCustom => Files is { Count: > 0 };
}

/// <summary>
/// The sections of the choice of a map: the game's own maps, ours (made for this lobby), those played against a computer
/// player or an enemy that the map's scripts lead (defense), those played together against the map's own enemy (coop),
/// and the other custom maps.
/// </summary>
public static class MapKinds
{
    public const string Official = "official";
    public const string Own = "own";
    public const string Defense = "defense";
    public const string Coop = "coop";
    public const string Community = "community";

    public static readonly IReadOnlyList<string> All = [Official, Own, Defense, Coop, Community];
}

/// <summary>The games of the catalog that every lobby knows. Rooms and matches without a game play the default one.</summary>
public static class GameIds
{
    /// <summary>Zero Hour 1.04 with the Community Patch: the game of the ladder, which rooms play unless they say otherwise.</summary>
    public const string Default = "community-patch";

    /// <summary>Zero Hour 1.04 as Electronic Arts last patched it: no mod at all.</summary>
    public const string ZeroHour = "zh104";
}

/// <summary>How a game gets into the player's browser, and whether it can be played yet.</summary>
public static class GameAvailability
{
    /// <summary>Comes with the site, as the Community Patch.</summary>
    public const string BuiltIn = "builtin";
    /// <summary>Plays from the player's own folder of Zero Hour 1.04.</summary>
    public const string Folder = "folder";
    /// <summary>A mod that the browser downloads once and keeps.</summary>
    public const string Download = "download";
    /// <summary>Listed, but not on our servers yet: no rooms of it.</summary>
    public const string Soon = "soon";

    public static bool IsKnown(string status) => status is BuiltIn or Folder or Download or Soon;
}

/// <summary>An army of a game: its index in the game's PlayerTemplate.ini and its name.</summary>
public sealed record ArmyInfo(int Template, string Name);

public sealed record GameAuthor(string Name, string Role, string Url);

public sealed record GameLink(string Label, string Url);

/// <summary>
/// A color of the players of a game, by its place in the game's list (the color of a slot): "#RRGGBB" and its name. A mod's
/// own colors are named as the mod names them; those that the engine adds after them, for games of up to 32 players, have
/// no name: the page names them as the colors of Zero Hour of the same place.
/// </summary>
public sealed record PlayerColor(string Hex, string Name);

/// <summary>The colors of the tag of a game, and of its tile in the list of mods: CSS colors.</summary>
public sealed record GameColors(string Background, string Border, string Text, string Swatch, string Tile, string TileText);

/// <summary>
/// A game of the lobby: the Community Patch, Zero Hour 1.04 or a mod, with what the page shows of it and what the browser
/// needs to play it. Index is the address of the index of its archives for the engine page (?mod=), empty for none;
/// DataChecksum the checksum of the data that its engine reports, and its servers check. PlayingNow counts the people in
/// its rooms and running matches, Rooms its rooms and running matches, ThisWeek the players of its matches of the last
/// seven days. Icon names its picture among those of the web lobby (web/src/assets/games), empty for none: its initials
/// show instead. PlayerColors are the colors of its players in the game's order, for a mod with colors of its own; null for
/// those of Zero Hour, which the page knows. EnginePath is the engine page of a game that the browser runs on an engine of
/// its own; empty for the page's. Benchmark is the recording of the BENCHMARK of the settings for its data; null without one.
/// </summary>
public sealed record GameInfo(
    string Id,
    string Name,
    string Tag,
    string Short,
    string Tagline,
    string Version,
    string Byline,
    string Description,
    string Status,
    long Size,
    string DataChecksum,
    string Index,
    bool IsDefault,
    bool Ladder,
    int Year,
    IReadOnlyList<GameAuthor> Authors,
    string CreditsNote,
    IReadOnlyList<GameLink> Links,
    GameLink? Source,
    string Needs,
    string Permission,
    GameColors Colors,
    IReadOnlyList<ArmyInfo> Armies,
    IReadOnlyList<string> Maps,
    int PlayingNow = 0,
    int Rooms = 0,
    int ThisWeek = 0,
    string Icon = "",
    IReadOnlyList<PlayerColor>? PlayerColors = null,
    string EnginePath = "",
    BenchmarkInfo? Benchmark = null);

/// <summary>
/// A recording of the BENCHMARK of the settings: its files are /benchmark/{Name}-p{protocol of the engine}-v2.bin of the
/// site, and Map is the name of the map that it was played on.
/// </summary>
public sealed record BenchmarkInfo(string Name, string Map);

/// <param name="AllowSpectators">Others may watch the game.</param>
/// <param name="SpectatorDelay">Spectators see the game some time late, so they cannot help the players.</param>
/// <param name="StartingCash">The money of each player at the start, 0 to 250000; UnlimitedCash for money that never runs out.</param>
/// <param name="Rated">The match moves the ratings; only between people, never with a bot in the room.</param>
/// <param name="Vision">What the players see of the map: RoomVision.</param>
/// <param name="QuickEnd">The results show as soon as the game ends, not after the end that the game shows (GameServerOptions.EndShowSeconds).</param>
public sealed record RoomSettings(int StartingCash = 10000, bool LimitSuperweapons = false, bool AllowSpectators = true, bool SpectatorDelay = true, bool Rated = true,
    int Vision = RoomVision.Normal, bool QuickEnd = false)
{
    /// <summary>The starting cash of money that never runs out.</summary>
    public const int UnlimitedCash = -1;

    /// <summary>The most starting cash a room may give.</summary>
    public const int MostCash = 250000;

    /// <summary>The most starting cash of a rated match: more, and money that never runs out, are for unrated ones.</summary>
    public const int MostRatedCash = 100000;

    /// <summary>Whether these settings may be rated at all: the fog of war of the game and money that runs out.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Ratable => Vision == RoomVision.Normal && StartingCash is >= 0 and <= MostRatedCash;

    /// <summary>Why the settings are wrong, or null.</summary>
    public string? Invalid() =>
        StartingCash != UnlimitedCash && StartingCash is < 0 or > MostCash ? $"Starting cash is 0 to {MostCash}, or unlimited."
        : Vision is not (RoomVision.Normal or RoomVision.All) ? "There is no such fog of war."
        : null;
}

/// <summary>What the players of a room see of the map (key FW of the options of the game).</summary>
public static class RoomVision
{
    /// <summary>The fog of war and the shroud of the game.</summary>
    public const int Normal = 0;
    /// <summary>Everything on the map, as a spectator sees it. (1, the map explored with its fog of war, the engine knows,
    /// and rooms do not offer.)</summary>
    public const int All = 2;
}

/// <param name="Locked">The map's own bot (MapInfo.Bot): its army, team and start are the map's, and it stays.</param>
public sealed record SlotInfo(
    int Index,
    SlotState State,
    Guid? UserId,
    string? Login,
    Army Army,
    int Color,
    int Team,
    int StartPosition,
    bool Ready,
    bool IsHost,
    BotDifficulty Bot = BotDifficulty.Hard,
    int MapProgress = 100,
    string? Problem = null,
    int RoundTripMs = -1,
    int GameProgress = 100,
    bool Locked = false);

public sealed record RoomInfo(
    Guid Id,
    string Name,
    string MapId,
    string MapName,
    string Region,
    string Host,
    int Players,
    int MaxPlayers,
    bool HasPassword,
    bool InGame,
    RoomSettings Settings,
    IReadOnlyList<SlotInfo> Slots,
    string Game = GameIds.Default,
    Guid? Resume = null);

/// <summary>How a new room is filled.</summary>
public enum RoomPreset
{
    /// <summary>The host alone, the others join or the host adds bots.</summary>
    None,
    /// <summary>Hard bots in every other slot, in two teams on the two halves of the map, the host on the first.</summary>
    TwoSides,
}

public sealed record CreateRoomRequest(
    string Name,
    string MapId,
    string Region,
    string? Password = null,
    RoomSettings? Settings = null,
    RoomPreset Preset = RoomPreset.None,
    string? Game = null);

/// <summary>Changes of the player's own slot. Null keeps a value.</summary>
public sealed record SlotChange(Army? Army = null, int? Color = null, int? Team = null, int? StartPosition = null);

/// <summary>TheSuperHackers @feature tedovichka 26/12/2026 A player whom the player banned from his rooms and from his chat.</summary>
public sealed record BannedPlayer(Guid UserId, string Login, DateTimeOffset At);

public sealed record ChatMessage(string Channel, string From, string Text, DateTimeOffset At);

/// <summary>A match the player played: its game and map, and the army, color and team he played it with.</summary>
public sealed record RecentMatch(string Game, string MapId, Army Army, int Color, int Team);

/// <summary>What the player played last, the latest first: one match a map of a game, at most RecentPlay.Kept.</summary>
public sealed record RecentPlay(IReadOnlyList<RecentMatch> Matches)
{
    public const int Kept = 12;
}

/// <summary>Everything the game client needs to join a game on its server. A spectator watches through the
/// relay of the lobby instead: at RelayPath of the lobby's own address, with the token as the ticket.
/// With Tunnel the game does not send its UDP to Host and Port: the client carries it to the lobby over
/// the WebSocket at LobbyRoutes.GameTunnelUrl, and the spectator's game reads the relay through the client.
/// With DirectUrl the client takes that WebSocket at the direct address of the lobby first, which has the
/// certificate of the hash DirectCertificate (see DirectWay). LogicFramesPerSecond is the rate of the logic of the
/// game server, which the client plays its frames at, or 0 when the server tells it; the client itself draws at the
/// rate of its screen. RejoinWindowSeconds is how long the game waits in all for a player who lost the connection, and
/// VoteWaitSeconds what a vote to wait for him adds; 0 from a lobby before them. Build, EnginePath, GameIndex, GameVersion and
/// DataChecksum are what the match runs on, which a client joins it with, also after a deploy brought newer ones: the
/// build of its game server, the engine page of the browser, the index of the archives of its game, the game's version and
/// its data checksum; empty from a lobby before them or for a match of before them, where the client uses its own.</summary>
public sealed record GameTicket(
    Guid MatchId,
    string Host,
    int Port,
    string Token,
    int Slot,
    string GameOptions,
    bool Spectator,
    string MapId = "",
    int SpectatorDelaySeconds = 0,
    string RelayPath = "",
    bool Tunnel = false,
    string DirectUrl = "",
    string DirectCertificate = "",
    int LogicFramesPerSecond = 0,
    int RejoinWindowSeconds = 0,
    int VoteWaitSeconds = 0,
    string Game = GameIds.Default,
    string Build = "",
    string EnginePath = "",
    string GameIndex = "",
    string GameVersion = "",
    string DataChecksum = "");

public sealed record MatchInfo(
    Guid Id,
    string Name,
    string MapName,
    string Region,
    MatchState State,
    IReadOnlyList<string> Players,
    int Spectators,
    DateTimeOffset? StartedAt,
    bool CanSpectate = true,
    string Game = GameIds.Default,
    long LastSaveFrame = 0);

public enum MatchPlayerState
{
    Playing,
    Defeated,
    /// <summary>Lost the connection, the game waits for them.</summary>
    Lost,
    Left,
}

/// <summary>A player of a running match, as the players page over the game shows it.</summary>
/// <param name="Connection">How the person's connection to the game server does; null for bots and before the server tells.</param>
public sealed record MatchPlayerStatus(string Name, BotDifficulty? Bot, Army Army, int Color, int Team, MatchPlayerState State,
    MatchConnection? Connection = null);

/// <summary>A person's connection to the game server over the last seconds, as the game server measures it.</summary>
/// <param name="PingMs">The round trip from the server's snapshots to their acknowledgements; null while none came in the last seconds.</param>
/// <param name="JitterMs">How much the round trip changes from one to the next, on average; null with the round trip.</param>
/// <param name="LossPercent">The share of the server's snapshots that the player did not get.</param>
/// <param name="SilentMs">Since the server last heard from the player.</param>
public sealed record MatchConnection(int? PingMs, int? JitterMs, double LossPercent, int SilentMs);

/// <summary>How the game server of a running match kept up over the last minutes, for the graph of the players page.</summary>
/// <param name="TargetFramesPerSecond">The logic frames a second that keep the game at full speed; 0 before the server tells.</param>
/// <param name="Samples">Oldest first, one for each status of the game server, about a second apart; empty from servers before
/// engine b7be8061, whose status does not tell.</param>
public sealed record MatchServerStatus(double TargetFramesPerSecond, IReadOnlyList<MatchServerSample> Samples);

/// <summary>A second or so of a game server.</summary>
/// <param name="FramesPerSecond">The logic frames that the server stepped a second of real time.</param>
/// <param name="WorkMs">The work of its frames on average, in ms.</param>
/// <param name="WorstMs">The work of the slowest of its frames, in ms.</param>
/// <param name="Paused">The game was paused, and stepped no frames on purpose.</param>
public sealed record MatchServerSample(double FramesPerSecond, double WorkMs, double WorstMs, bool Paused);

/// <summary>What the score screen of the game shows for one player.</summary>
public sealed record PlayerStats(
    int Score, int MoneyEarned, int MoneySpent,
    int UnitsBuilt, int UnitsLost, int UnitsDestroyed,
    int BuildingsBuilt, int BuildingsLost, int BuildingsDestroyed);

/// <summary>One player of a finished game. Bots have no login and keep no rating.</summary>
/// <param name="Timeline">The numbers of the score screen through the game, one every TimelineSeconds of
/// MatchResult from its start, the last one at its end.</param>
public sealed record MatchPlayerResult(
    string Login, bool Won, int RatingBefore, int RatingAfter,
    PlayerStats? Stats = null, BotDifficulty? Bot = null, Army Army = Army.Random, int Color = -1,
    IReadOnlyList<PlayerStats>? Timeline = null);

/// <summary>Games with bots are not rated: Rated is false and the ratings stay.</summary>
/// <param name="ServerFailed">The game server crashed or hung, so the game ended without a result.</param>
/// <param name="Watched">The end of a match that this person watched, as a spectator: not his own result, even when he
/// played in it before he went out.</param>
public sealed record MatchResult(Guid MatchId, MatchState State, IReadOnlyList<MatchPlayerResult> Players, bool Rated = true, bool ServerFailed = false,
    int TimelineSeconds = MatchResult.DefaultTimelineSeconds, bool Watched = false, string Game = GameIds.Default)
{
    /// <summary>The seconds of the game between two points of the timelines of the players.</summary>
    public const int DefaultTimelineSeconds = 10;
}

/// <summary>A player of a game with a replay: a person by name, or a bot by difficulty.</summary>
/// <param name="Team">The team of the game options, -1 for none.</param>
/// <param name="Result">"won", "lost", or "" when the game did not say.</param>
public sealed record ReplayPlayer(string Name, BotDifficulty? Bot, Army Army, int Color, int Team, string Result);

/// <summary>The replay of a game, as the list of the replays shows it.</summary>
/// <param name="PlayedAt">When the game started.</param>
/// <param name="Seconds">How long the game ran, in seconds of the game.</param>
/// <param name="Complete">The game server closed the replay at the end of the game; a replay that it was stopped before is cut.</param>
/// <param name="Size">The bytes of the .rep file.</param>
/// <param name="CanWatch">A game server can play it now for a spectator (LobbyHub.WatchReplay): one of its build has the game,
/// and the replay has the notes that its playback needs.</param>
public sealed record ReplayInfo(Guid MatchId, DateTimeOffset PlayedAt, int Seconds, string MapId, string MapName, string Game,
    IReadOnlyList<ReplayPlayer> Players, bool Complete, long Size, bool CanWatch = false);

/// <summary>A page of the list of the replays, and how many the whole list has.</summary>
public sealed record ReplayPage(IReadOnlyList<ReplayInfo> Replays, int Total);

/// <summary>The orders of the list of the replays (?sort=), each the newest, longest or most first unless ?ascending=true.</summary>
public static class ReplaySort
{
    public const string Date = "date";
    public const string Length = "length";
    /// <summary>By the name of the map, A to Z first.</summary>
    public const string Map = "map";
    /// <summary>By the number of players, bots too.</summary>
    public const string Players = "players";

    public static readonly IReadOnlyList<string> All = [Date, Length, Map, Players];

    /// <summary>Replays of a page at most (?limit=), and by default.</summary>
    public const int MaxLimit = 100;
    public const int DefaultLimit = 50;
}

/// <summary>Room for new games on the game servers of the lobby: none free means the players wait.</summary>
/// <param name="FreeGames">New games the game servers take now.</param>
/// <param name="Servers">The machines that run game servers for the lobby.</param>
public sealed record ServerCapacity(int FreeGames, int Servers)
{
    public bool Full => FreeGames <= 0;
}

/// <summary>What the site shows of the service: how many play, and the game servers by country, without names or addresses.</summary>
/// <param name="Online">Players in the lobby.</param>
/// <param name="Playing">People in games that are on.</param>
/// <param name="Games">Games that are on.</param>
/// <param name="MaxGames">The games that the game servers can run at once.</param>
/// <param name="FreeGames">New games they take now.</param>
public sealed record ServiceStatus(int Online, int Playing, int Games, int MaxGames, int FreeGames, IReadOnlyList<CountryServers> Servers);

/// <summary>The game servers of one country, with the games they run. Country is an ISO 3166 code, or empty when unknown.</summary>
public sealed record CountryServers(string Country, int Servers, int Games, int MaxGames);

public sealed record LobbyState(
    UserProfile Me,
    IReadOnlyList<string> Online,
    IReadOnlyList<RoomInfo> Rooms,
    IReadOnlyList<MatchInfo> Matches,
    RoomInfo? MyRoom,
    GameTicket? ActiveGame,
    ServerCapacity? Servers = null,
    int RejoinSeconds = 0,
    MatchResult? Result = null);

/// <summary>What the lobby service calls on its clients.</summary>
/// <summary>
/// TheSuperHackers @feature tedovichka 21/12/2026 A saved game of a match the player played, which the players of the match can
/// play on from: a save that a player asked for in the match, or the autosave of a match whose game server went down. Resume
/// makes a room of the save (RoomInfo.Resume), in which each of its people takes his own place.
/// </summary>
/// <param name="Seconds">The time of the game at the save.</param>
public sealed record SavedGameInfo(Guid Id, Guid MatchId, string Name, string MapId, string MapName, string Game, bool Autosave, int Seconds,
    DateTimeOffset SavedAt, IReadOnlyList<SavedGamePlayer> Players);

/// <summary>A player of a saved game: a person by login, or a bot.</summary>
public sealed record SavedGamePlayer(int Slot, string Name, BotDifficulty? Bot, Army Army, int Color, int Team, bool Defeated);

public interface ILobbyClient
{
    Task RoomsChanged(IReadOnlyList<RoomInfo> rooms);
    Task RoomChanged(RoomInfo room);
    Task RoomClosed(Guid roomId);
    /// <summary>
    /// The host removed the player from the room, for good when he banned him. RoomClosed comes before it, by which a client
    /// that does not know this call leaves the room too.
    /// </summary>
    Task RemovedFromRoom(string roomName, bool banned);
    Task Chat(ChatMessage message);
    Task PresenceChanged(IReadOnlyList<string> online);
    Task MatchesChanged(IReadOnlyList<MatchInfo> matches);
    Task GameStarting(GameTicket ticket);
    Task MatchChanged(MatchInfo match);
    Task MatchEnded(MatchResult result);
    Task ServersChanged(ServerCapacity servers);
    /// <summary>The site has another build than the page: it loads again, and the hub closes its connection.</summary>
    Task SiteUpdated();
    /// <summary>
    /// The account's lobby is now in another client, a window of the browser or an app: this one stops its engine's match,
    /// and the hub closes its connection. It connects again only when its player takes the lobby back (HubQuery.Take).
    /// </summary>
    Task SignedInElsewhere();
    /// <summary>
    /// The account plays a match in another client: this one, just opened, takes nothing over, and the hub closes its
    /// connection. It connects again when its player continues the match here (HubQuery.Take).
    /// </summary>
    Task PlayingElsewhere();
}

/// <summary>
/// The query of a client's connection to the hub, ?client=…&amp;connect=…, by which the lobby keeps one client of an account
/// at a time (ActiveClients of the service). Client: the id of the client's page, which a reload of the page keeps.
/// Connect: Open, a client that opens; Take, its player takes the lobby over; Resume, its link came back after it went.
/// </summary>
public static class HubQuery
{
    public const string Client = "client";
    public const string Connect = "connect";
    public const string Open = "open";
    public const string Take = "take";
    public const string Resume = "resume";
}

public static class LobbyRoutes
{
    public const string Hub = "/hub/lobby";
    public const string Register = "/api/auth/register";
    public const string Login = "/api/auth/login";
    public const string Logout = "/api/auth/logout";
    public const string Me = "/api/me";
    public const string Regions = "/api/regions";
    public const string Maps = "/api/maps";
    /// <summary>The GameInfo of each game the lobby plays, with how many play it.</summary>
    public const string Games = "/api/games";
    public const string MapFile = "/api/maps/{id}/files/{name}";
    /// <summary>Answers at once, for the latency of a client to the lobby and the game servers beside it.</summary>
    public const string Ping = "/api/ping";
    /// <summary>The ServiceStatus, for the site; anyone may ask.</summary>
    public const string Status = "/api/status";
    /// <summary>Reports of problems from the clients, also without a sign-in, see ReportUpload.</summary>
    public const string Reports = "/api/reports";
    /// <summary>The WebSocket that carries the UDP of a player's game to its game server, see GameTicket.Tunnel.</summary>
    public const string GameTunnel = "/play/{matchId:guid}";
    /// <summary>The WebSocket that a page in a room opens the same way to see that its game would get through.</summary>
    public const string ConnectionProbe = "/play/probe";
    /// <summary>The ReplayPage of the replays of all games, anyone may ask; ?mine=true for the games of the player signed in.</summary>
    public const string Replays = "/api/replays";
    /// <summary>The .rep file of a game, anyone may download it.</summary>
    public const string ReplayFile = "/api/replays/{matchId:guid}/file";

    public static string MapFileUrl(string mapId, string name) => $"/api/maps/{Uri.EscapeDataString(mapId)}/files/{Uri.EscapeDataString(name)}";

    public static string ReplayFileUrl(Guid matchId) => $"/api/replays/{matchId:N}/file";

    public static string GameTunnelUrl(Guid matchId, string token) => $"/play/{matchId:N}?token={Uri.EscapeDataString(token)}";
}

/// <summary>The methods of the lobby hub that clients call.</summary>
public static class LobbyMethods
{
    public const string GetState = "GetState";
    public const string SendChat = "SendChat";
    public const string CreateRoom = "CreateRoom";
    public const string JoinRoom = "JoinRoom";
    public const string LeaveRoom = "LeaveRoom";
    public const string ChangeSlot = "ChangeSlot";
    public const string SetReady = "SetReady";
    public const string StartGame = "StartGame";
    public const string Spectate = "Spectate";
    public const string WatchReplay = "WatchReplay";
    public const string Rejoin = "Rejoin";
    public const string SetBot = "SetBot";
    public const string ChangeBot = "ChangeBot";
    public const string SetMap = "SetMap";
    public const string SetSettings = "SetSettings";
    public const string SetMapProgress = "SetMapProgress";
    public const string SetGame = "SetGame";
    public const string ResultSeen = "ResultSeen";
    public const string GetSettings = "GetSettings";
    public const string SaveSettings = "SaveSettings";
    public const string SetChecks = "SetChecks";
    public const string AbandonMatch = "AbandonMatch";
    public const string GetMatchPlayers = "GetMatchPlayers";
    public const string GetMatchServer = "GetMatchServer";
    public const string GetChatHistory = "GetChatHistory";
    public const string GetRecentPlay = "GetRecentPlay";
    public const string GetFavoriteMaps = "GetFavoriteMaps";
    public const string SetFavoriteMap = "SetFavoriteMap";
    public const string GetSavedGames = "GetSavedGames";
    public const string ResumeSavedGame = "ResumeSavedGame";
    public const string DeleteSavedGame = "DeleteSavedGame";
    public const string KickPlayer = "KickPlayer";
    public const string BanPlayer = "BanPlayer";
    public const string UnbanPlayer = "UnbanPlayer";
    public const string GetBans = "GetBans";
}

public static class ChatChannels
{
    public const string Global = "global";

    /// <summary>The languages of the lobby, which have a channel each: those of its texts.</summary>
    public static readonly IReadOnlyList<string> Languages = ["en", "uk", "ru", "es", "pt-BR", "de", "fr", "pl", "tr", "ar", "zh-Hans"];

    /// <summary>The players who speak a language of the lobby, by its code.</summary>
    public static string ForLanguage(string code) => "lang:" + code;

    /// <summary>The players of a game of the lobby: the Community Patch, Zero Hour 1.04 or a mod.</summary>
    public static string ForGame(string gameId) => "game:" + gameId;

    /// <summary>A channel that every player may read and write: the global one, a language's or a game's.</summary>
    public static bool IsOpen(string channel) =>
        channel == Global || channel.StartsWith("lang:", StringComparison.Ordinal) || channel.StartsWith("game:", StringComparison.Ordinal);

    public static string ForRoom(Guid roomId) => "room:" + roomId.ToString("N");

    /// <summary>Everybody in a match. Spectators write only to spectators, so they cannot help the players.</summary>
    public static string ForMatch(Guid matchId) => "match:" + matchId.ToString("N");

    /// <summary>The team of the writer in a match.</summary>
    public static string ForTeam(Guid matchId) => "team:" + matchId.ToString("N");

    public static bool TryParseMatch(string channel, out Guid matchId, out bool team)
    {
        team = channel.StartsWith("team:", StringComparison.Ordinal);
        matchId = Guid.Empty;
        return (team || channel.StartsWith("match:", StringComparison.Ordinal)) && Guid.TryParseExact(channel[(channel.IndexOf(':') + 1)..], "N", out matchId);
    }
}
