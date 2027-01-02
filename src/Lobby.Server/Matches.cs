using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lobby.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

/// <summary>One player of a game, with every random choice already made by the lobby.</summary>
public sealed record PlayerSetup(Guid UserId, string Login, int Slot, Army Army, int Color, int Team, int StartPosition, BotDifficulty? Bot = null)
{
    public bool IsBot => Bot is not null;
}

/// <summary>
/// Builds the game options string of Zero Hour (GameInfoToAsciiString in the engine). The lobby
/// resolves every random army, color and start position itself: the game would resolve them
/// on each machine, and a spectator, who has one more slot, could get other results.
/// </summary>
public static class GameOptionsBuilder
{
    /// <summary>The slots of the options, MAX_SLOTS of the game: 32 players and room for an observer.</summary>
    public const int MaxSlots = 40;

    /// <summary>The most players, people and bots, in one game.</summary>
    public const int MaxPlayers = 32;
    public const int ObserverTemplate = -2;

    public static List<PlayerSetup> Resolve(Room room, Random random)
    {
        // A random army is one of the armies of the room's game.
        Army[] playable = room.Game.ArmyList.Select(a => (Army)a.Template).ToArray();
        var players = room.Participants.ToList();
        // A random color is one of the colors of the room's game: its own for a mod with them, else Zero Hour's.
        int colorCount = room.Game.ColorCount;
        var usedColors = players.Where(p => p.Color >= 0).Select(p => p.Color).ToList();
        var freeStarts = Enumerable.Range(0, room.Map.MaxPlayers).Except(players.Where(p => p.StartPosition >= 0).Select(p => p.StartPosition)).ToList();
        var result = new List<PlayerSetup>();
        for (int index = 0; index < room.Slots.Length; ++index)
        {
            SlotData slot = room.Slots[index];
            if (slot.State is not (SlotState.Player or SlotState.Bot))
                continue;
            int color = slot.Color;
            if (color < 0)
            {
                // The first free one; with all taken, as by more players than a mod has colors, one of those the fewest have.
                color = Enumerable.Range(0, colorCount).FirstOrDefault(c => !usedColors.Contains(c), -1);
                if (color < 0)
                    color = Enumerable.Range(0, colorCount).MinBy(c => usedColors.Count(u => u == c));
                usedColors.Add(color);
            }
            int start = slot.StartPosition;
            if (start < 0)
            {
                int pick = random.Next(freeStarts.Count);
                start = freeStarts[pick];
                freeStarts.RemoveAt(pick);
            }
            Army army = slot.Army == Army.Random ? playable[random.Next(playable.Length)] : slot.Army;
            result.Add(slot.State == SlotState.Bot
                ? new PlayerSetup(Guid.Empty, "", index, army, color, slot.Team, start, slot.Bot)
                : new PlayerSetup(slot.UserId!.Value, slot.Login!, index, army, color, slot.Team, start));
        }
        return result;
    }

    public static string Build(GameMap map, RoomSettings settings, int seed, IReadOnlyList<PlayerSetup> players)
    {
        var entries = new string[MaxSlots];
        for (int i = 0; i < MaxSlots; ++i)
            entries[i] = "X";
        foreach (PlayerSetup p in players)
            entries[p.Slot] = p.Bot is BotDifficulty bot ? Computer(bot, p.Color, (int)p.Army, p.StartPosition, p.Team) : Human(p.Login, p.Color, (int)p.Army, p.StartPosition, p.Team);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"US=0;M=00{map.Path};MC=0;MS={map.Size};SD={seed};C=100;");
        // Money that never runs out starts at a million (IM=1, Money::withdraw of the engine); the fog of war of the room (FW)
        // goes only when it is not the game's own, so the options of a usual match stay as they were.
        bool unlimited = settings.StartingCash == RoomSettings.UnlimitedCash;
        text.Append(CultureInfo.InvariantCulture, $"SR={(settings.LimitSuperweapons ? 1 : 0)};SC={(unlimited ? 1000000 : settings.StartingCash)};O=N;");
        if (settings.Vision != RoomVision.Normal)
            text.Append(CultureInfo.InvariantCulture, $"FW={settings.Vision};");
        if (unlimited)
            text.Append("IM=1;");
        text.Append("S=");
        foreach (string entry in entries)
            text.Append(entry).Append(':');
        text.Append(';');
        return text.ToString();
    }

    /// <summary>The first slot that no player takes, for spectators, or -1.</summary>
    public static int FreeSlot(IReadOnlyList<PlayerSetup> players)
    {
        for (int i = 0; i < MaxSlots; ++i)
        {
            if (players.All(p => p.Slot != i))
                return i;
        }
        return -1;
    }

    /// <summary>The spectator's own copy of the options: an observer in the free slot.</summary>
    public static string WithObserver(string options, int slot, string name)
    {
        // ";S=" and not "S=": the options start with "US=".
        int start = options.IndexOf(";S=", StringComparison.Ordinal);
        if (start < 0 || slot < 0 || slot >= MaxSlots)
            throw new ArgumentException("No slot list in the game options.");
        string head = options[..(start + 3)];
        string[] entries = options[(start + 3)..].TrimEnd(';').TrimEnd(':').Split(':');
        if (entries.Length != MaxSlots || entries[slot] != "X")
            throw new ArgumentException("The observer slot is not free.");
        entries[slot] = Human(name, -1, ObserverTemplate, -1, -1);
        return head + string.Join(':', entries) + ":;";
    }

    private static string Human(string name, int color, int template, int start, int team) =>
        string.Create(CultureInfo.InvariantCulture, $"H{name},0,8088,TT,{color},{template},{start},{team},1");

    /// <summary>A skirmish AI: the game runs it on the server like in a replay.</summary>
    private static string Computer(BotDifficulty bot, int color, int template, int start, int team) =>
        string.Create(CultureInfo.InvariantCulture, $"C{bot switch { BotDifficulty.Easy => 'E', BotDifficulty.Medium => 'M', _ => 'H' }},{color},{template},{start},{team}");

    /// <summary>A player as the options describe it: a person by name, or a bot by difficulty.</summary>
    public sealed record SlotEntry(int Slot, string Name, BotDifficulty? Bot, Army Army, int Color, int Team = -1);

    /// <summary>The people and bots in the options, without observers and closed slots.</summary>
    public static List<SlotEntry> ReadSlots(string options)
    {
        var result = new List<SlotEntry>();
        int start = options.IndexOf(";S=", StringComparison.Ordinal);
        if (start < 0)
            return result;
        string[] entries = options[(start + 3)..].TrimEnd(';').TrimEnd(':').Split(':');
        for (int slot = 0; slot < entries.Length && slot < MaxSlots; ++slot)
        {
            string entry = entries[slot];
            if (entry.Length < 2)
                continue;
            string[] fields = entry[1..].Split(',');
            // H<name>,<ip>,<port>,TT,<color>,<template>,... and C<difficulty>,<color>,<template>,...
            (int colorAt, BotDifficulty? bot) = entry[0] switch
            {
                'H' => (4, (BotDifficulty?)null),
                'C' => (1, fields[0] switch { "E" => BotDifficulty.Easy, "M" => BotDifficulty.Medium, _ => BotDifficulty.Hard }),
                _ => (-1, null),
            };
            if (colorAt < 0 || fields.Length < colorAt + 2
                || !int.TryParse(fields[colorAt], CultureInfo.InvariantCulture, out int color)
                || !int.TryParse(fields[colorAt + 1], CultureInfo.InvariantCulture, out int template)
                || template == ObserverTemplate)
                continue;
            int team = fields.Length > colorAt + 3 && int.TryParse(fields[colorAt + 3], CultureInfo.InvariantCulture, out int value) ? value : -1;
            // The template of a mod's army may be none of Zero Hour's.
            result.Add(new SlotEntry(slot, bot is null ? fields[0] : "", bot, template >= 0 ? (Army)template : Army.Random, color, team));
        }
        return result;
    }

    /// <summary>Whether the options hold a computer player, whose games are not rated.</summary>
    public static bool HasBots(string options)
    {
        int start = options.IndexOf(";S=", StringComparison.Ordinal);
        return start >= 0 && options[(start + 3)..].Split(':').Any(entry => entry.StartsWith('C'));
    }
}

/// <summary>The state file that the game server writes once per second.</summary>
public sealed class GameStatus
{
    public string State { get; set; } = "";
    public long LogicFrame { get; set; }
    /// <summary>The frames of the logic a second of the server, which servers from protocol 15 on write; 0 from older
    /// ones, which step 60.</summary>
    public int LogicFramesPerSecond { get; set; }
    public bool GameOver { get; set; }
    public int PauseSecondsLeft { get; set; }
    public int Spectators { get; set; }
    public List<GameSlotStatus> Slots { get; set; } = new();
    /// <summary>Every player in the game, bots too, with the numbers of the score screen.</summary>
    public List<GamePlayerStatus> Players { get; set; } = new();
    /// <summary>How the server kept up since its last status; null before the game runs and from servers before engine b7be8061.</summary>
    public GamePerf? Perf { get; set; }
    /// <summary>TheSuperHackers @feature tedovichka 21/12/2026 The saves of the game so far (SavedGames); null from servers before them.</summary>
    public List<GameSaveStatus>? Saves { get; set; }
    /// <summary>The logic frame of the save that the game went on from, 0 for a game from its start.</summary>
    public long LoadedFrame { get; set; }
    /// <summary>Every player agreed to save and exit: the save the match ended in, which ends it as saved; null otherwise.</summary>
    public string? SavedExit { get; set; }
    /// <summary>How the playback of a replay plays (ServerReplay::statusJson); null for a match, and from servers before it.</summary>
    public GamePlaybackStatus? Playback { get; set; }

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// When the game server wrote its status file; null while there is none. By one look at the file: the game server removes
    /// it a moment before it puts the next one in its place, and File.GetLastWriteTimeUtc tells the year 1601 of a file that
    /// went after File.Exists saw it. A match that ran well was stopped for its silence so.
    /// </summary>
    public static DateTime? WrittenAt(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? file.LastWriteTimeUtc : null;
    }

    /// <summary>
    /// The status and when it was written, for one look that decides on a game: looked at again for a moment, as the game
    /// server may be replacing the file. Both are null without a file.
    /// </summary>
    public static GameStatus? ReadSettled(string path, out DateTime? written)
    {
        for (int look = 1; ; ++look)
        {
            written = WrittenAt(path);
            GameStatus? status = TryRead(path);
            if ((written is not null && status is not null) || look == 5)
                return status;
            Thread.Sleep(20);
        }
    }

    public static GameStatus? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<GameStatus>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null; // Caught while it was replaced, read it next time.
        }
    }

    /// <summary>A status file that a game node sent.</summary>
    public static GameStatus? TryParse(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<GameStatus>(text, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>The playback of a replay: where it is, how it plays, and whether it goes back, which it does with snapshots.</summary>
public sealed class GamePlaybackStatus
{
    public long Frame { get; set; }
    public long Length { get; set; }
    public int Speed { get; set; }
    public bool Paused { get; set; }
    public bool Ended { get; set; }
    public bool Seeking { get; set; }
    public bool Back { get; set; }
}

/// <summary>A game server since its last status: the real seconds, the logic frames stepped in them, the work of its frames.</summary>
public sealed class GamePerf
{
    public double Seconds { get; set; }
    public long LogicFrames { get; set; }
    public double FramesPerSecond { get; set; }
    public double TargetFramesPerSecond { get; set; }
    public double WorkAvgMs { get; set; }
    public double WorkMaxMs { get; set; }
}

public sealed class GameSlotStatus
{
    public int Slot { get; set; }
    public bool Connected { get; set; }
    public bool Lost { get; set; }
    public bool Waiting { get; set; }
    public bool InGame { get; set; }
    public bool Defeated { get; set; }
    public bool Victorious { get; set; }
    /// <summary>The connection of the player, from servers of 03/11/2026 on, which write the silence: null from older ones.
    /// The round trip and its jitter are -1 while the server measured none in the last seconds.</summary>
    public int? PingMs { get; set; }
    public int? JitterMs { get; set; }
    public int SnapshotsKnown { get; set; }
    public int SnapshotsLost { get; set; }
    public int? SilentMs { get; set; }

    public MatchConnection? ToConnection() => SilentMs is not int silent ? null
        : new(PingMs >= 0 ? PingMs : null, PingMs >= 0 && JitterMs >= 0 ? JitterMs : null,
            SnapshotsKnown > 0 ? Math.Round(100.0 * Math.Min(SnapshotsLost, SnapshotsKnown) / SnapshotsKnown, 1) : 0, silent);
}

public sealed class GamePlayerStatus
{
    public int Slot { get; set; }
    public bool Defeated { get; set; }
    public bool Victorious { get; set; }
    public int Score { get; set; }
    public int MoneyEarned { get; set; }
    public int MoneySpent { get; set; }
    public int UnitsBuilt { get; set; }
    public int UnitsLost { get; set; }
    public int UnitsDestroyed { get; set; }
    public int BuildingsBuilt { get; set; }
    public int BuildingsLost { get; set; }
    public int BuildingsDestroyed { get; set; }

    public PlayerStats ToStats() => new(Score, MoneyEarned, MoneySpent, UnitsBuilt, UnitsLost, UnitsDestroyed, BuildingsBuilt, BuildingsLost, BuildingsDestroyed);
}

public interface IGameServerProcess
{
    bool HasExited { get; }
    void Kill();

    /// <summary>Its number on this machine; 0 for one elsewhere.</summary>
    int ProcessId => 0;
}

public interface IGameServerLauncher
{
    /// <summary>Starts the game server of a game with its config.</summary>
    IGameServerProcess Launch(string configPath, string directory, GameServerData game);

    /// <summary>Whether the game servers here have the files of the game: its -mod folder, or none for one without.</summary>
    bool Has(GameServerData game) => true;
}

/// <summary>Starts the command from GameServer options, with its output in launcher.log of the game's folder.</summary>
public sealed class ProcessGameServerLauncher : IGameServerLauncher
{
    private readonly GameServerOptions _options;
    private readonly ILogger _log;

    public ProcessGameServerLauncher(IOptions<LobbyOptions> options, ILogger<ProcessGameServerLauncher> log)
    {
        _options = options.Value.GameServer;
        _log = log;
    }

    /// <summary>The game servers of these options, as those of an older release of a node (GameServerOptions.WithCommand).</summary>
    public ProcessGameServerLauncher(GameServerOptions options, ILogger log)
    {
        _options = options;
        _log = log;
    }

    public bool Has(GameServerData game) => GameServerLaunchers.HasMod(_options, game);

    public IGameServerProcess Launch(string configPath, string directory, GameServerData game)
    {
        var start = new ProcessStartInfo(_options.Command)
        {
            WorkingDirectory = string.IsNullOrEmpty(_options.WorkingDirectory) ? directory : _options.WorkingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in _options.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            start.ArgumentList.Add(argument.Replace("{config}", configPath).Replace("{dir}", directory));
        GameServerLaunchers.RemoveSecrets(start.Environment);
        GameServerLaunchers.SetGame(start.Environment, game);
        Process process = Process.Start(start) ?? throw new InvalidOperationException("The game server did not start.");
        var output = new StreamWriter(Path.Combine(directory, "launcher.log")) { AutoFlush = true };
        // The log closes once both streams ended, not when the process exits: Wine and the children of the game
        // may write after it, and a line written to a closed log threw on a thread of the pool, which ended the
        // whole service. Nothing that writing does may throw there.
        int open = 2;
        void Line(string? data)
        {
            lock (output)
            {
                if (open == 0)
                    return;
                try
                {
                    if (data is not null)
                        output.WriteLine(data);
                    else if (--open == 0)
                        output.Dispose();
                }
                catch (IOException)
                {
                    // A full disk: the lines of the game go, the game goes on.
                }
            }
        }
        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _log.LogInformation("Started game server {Pid} of {Game} with {Config}", process.Id, game.Id, configPath);
        ServerProcesses.Note(Path.Combine(directory, ServerProcesses.NoteFile), process.Id);
        return new Handle(process);
    }

    private sealed class Handle : IGameServerProcess
    {
        private readonly Process _process;

        public Handle(Process process)
        {
            _process = process;
        }

        public bool HasExited => _process.HasExited;

        public int ProcessId => _process.Id;

        public void Kill()
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
    }
}

public static class Ratings
{
    public const int K = 32;
    public const int Floor = 100;

    /// <summary>Elo between the winning and the losing side, each side by its average rating.</summary>
    public static int Delta(double winners, double losers)
    {
        double expected = 1.0 / (1.0 + Math.Pow(10.0, (losers - winners) / 400.0));
        return Math.Max(1, (int)Math.Round(K * (1.0 - expected)));
    }
}

/// <summary>Starts games on game servers, here or on game nodes, follows them through their status files, and records their results.</summary>
public sealed partial class MatchManager
{
    private sealed class ActiveMatch
    {
        public required Guid Id { get; init; }
        public required string Name { get; init; }
        public required string MapName { get; init; }
        public required string MapId { get; init; }
        /// <summary>The id of the game it plays, of games.json.</summary>
        public required string Game { get; init; }
        public required RegionOptions Region { get; init; }
        /// <summary>The UDP port of the game server here; 0 for a game on a node, which picks its own.</summary>
        public required int Port { get; init; }
        /// <summary>The game node that runs the game, or null when this service does.</summary>
        public string? Node { get; set; }
        public required string Directory { get; init; }
        public required string GameOptions { get; init; }
        public required int ObserverSlot { get; init; }
        /// <summary>The host of its room; empty for a match of before the bans.</summary>
        public Guid HostId { get; init; }
        /// <summary>What it runs on, which its tickets carry: see MatchRecord.Build and after. Empty for a match of before them.</summary>
        public string Build { get; init; } = "";
        public string EnginePath { get; init; } = "";
        public string GameIndex { get; init; } = "";
        public string GameVersion { get; init; } = "";
        public string DataChecksum { get; init; } = "";
        public bool HasBots => GameOptionsBuilder.HasBots(GameOptions);
        /// <summary>The host made the match a rated one. A match of the lobby before its restart counts as rated.</summary>
        public bool Rated { get; init; } = true;
        /// <summary>The players who gave the match up in the lobby: no way back to it for them.</summary>
        public HashSet<Guid> Abandoned { get; } = new();

        /// <summary>The people who are out of the match while others play on, who were given their own ending.</summary>
        public HashSet<Guid> Out { get; } = new();
        /// <summary>The results show as soon as the game ends (RoomSettings.QuickEnd).</summary>
        public bool QuickEnd { get; init; }
        /// <summary>When the lobby first saw the game end, whose end shows on to the people who watch it (EndShowSeconds).</summary>
        public DateTime? EndSeenAt { get; set; }
        /// <summary>The status in which the lobby first saw the game end: the result of the match, whatever comes after it.</summary>
        public GameStatus? EndStatus { get; set; }
        /// <summary>When the lobby first saw each person out of the game while others play on, before his own ending.</summary>
        public Dictionary<Guid, DateTime> OutSeenAt { get; } = new();
        /// <summary>The numbers of the score screen of every slot through the game, for the charts of the results.</summary>
        public Dictionary<int, List<PlayerStats>> Timeline { get; } = new();
        public long NextSampleFrame { get; set; }
        /// <summary>How the game server kept up, a sample for each of its statuses, the last ServerSamplesKept.</summary>
        public List<MatchServerSample> ServerSamples { get; } = new();
        public double ServerTarget { get; set; }
        /// <summary>The status of the last sample, so that one read twice counts once.</summary>
        public (long Frame, double Seconds) LastServerSample { get; set; }
        /// <summary>The replay it plays for its spectator (Playbacks.cs); null for a match of players.</summary>
        public Guid? ReplayId { get; init; }
        public bool IsPlayback => ReplayId is not null;
        /// <summary>The game server of the playback was told that its spectator watches.</summary>
        public bool Watched { get; set; }
        /// <summary>When the relay last had a spectator of the playback.</summary>
        public DateTime? LastWatchedAt { get; set; }
        public required List<(Guid UserId, string Login, int Slot, string Token)> Players { get; init; }
        /// <summary>The token of the broadcast for spectators. Null: the host lets nobody watch.</summary>
        public required string? BroadcastToken { get; init; }
        public bool CanSpectate => ObserverSlot >= 0 && BroadcastToken is not null;
        public required int SpectatorDelaySeconds { get; init; }
        /// <summary>The users who asked to watch: they chat with each other and learn the result.</summary>
        public HashSet<Guid> Spectators { get; } = new();
        public IGameServerProcess? Process { get; set; }
        public DateTime LaunchedAt { get; set; }
        public DateTime? StartedAt { get; set; }
        public MatchState State { get; set; } = MatchState.Starting;
        public GameStatus? LastStatus { get; set; }
        /// <summary>TheSuperHackers @feature tedovichka 21/12/2026 The save it goes on from (SavedResume.RelativePath), or null.</summary>
        public string? ResumeFrom { get; init; }
        /// <summary>The logic frame of its newest save that a player asked for, 0 for none: the menu of the match shows it.</summary>
        public long LastSaveFrame { get; set; }
        /// <summary>The saves of the last status that went into the database, so that the same ones are not read twice.</summary>
        public string SavesNoted { get; set; } = "";

        public string StatusPath => Path.Combine(Directory, "server.status.json");

        private DateTime? _statusSeenAt;

        /// <summary>When the game server here wrote its status, by the last look that found the file (GameStatus.WrittenAt).</summary>
        public DateTime StatusSeenAt(DateTime now) => (_statusSeenAt = GameStatus.WrittenAt(StatusPath) ?? _statusSeenAt ?? now).Value;
    }

    private readonly object _lock = new();
    private readonly Dictionary<Guid, ActiveMatch> _active = new();
    /// <summary>Games on nodes that ended, whose game servers run on while the players read the result.</summary>
    /// <summary>The games that ended on a node whose server runs on for a while, with their node: they hold a place on it.</summary>
    private readonly Dictionary<Guid, string> _ending = new();
    /// <summary>The games of this service that ended, whose game servers run on for a while: they keep their UDP port.</summary>
    private readonly Dictionary<Guid, (string Region, int Port, IGameServerProcess Process)> _endingHere = new();
    /// <summary>
    /// The last ending each player was sent, for a while: a page that was offline when it came, as one kicked while its
    /// network was gone, gets it with the state of the lobby, until the player closed it.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (MatchResult Result, DateTime At)> _recentResults = new();
    private static readonly TimeSpan RecentResultTime = TimeSpan.FromMinutes(10);
    private ServerCapacity? _capacity;
    /// <summary>A client read room for new games other than the last that all were told (Capacity): the next look tells all.</summary>
    private bool _capacityToldOtherwise;
    private readonly IServiceScopeFactory _scopes;
    private readonly Catalog _catalog;
    private readonly GameCatalog _games;
    private readonly IGameServerLauncher _launcher;
    private readonly NodeRegistry _nodes;
    private readonly IHubContext<LobbyHub, ILobbyClient> _hub;
    private readonly ActiveClients _clients;
    private readonly BroadcastRelay _relay;
    private readonly LobbyOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<MatchManager> _log;

    private readonly DirectEndpoint _direct;
    /// <summary>The replays that WATCH plays (Playbacks.cs).</summary>
    private readonly ReplayStore? _replays;
    /// <summary>The lines of the settings of a stand, the same for each server.cfg.</summary>
    private readonly string _settingLines;

    public MatchManager(IServiceScopeFactory scopes, IGameServerLauncher launcher, IHubContext<LobbyHub, ILobbyClient> hub,
        IOptions<LobbyOptions> options, TimeProvider time, ILogger<MatchManager> log, Catalog catalog, GameCatalog games, BroadcastRelay relay,
        NodeRegistry nodes, ActiveClients clients, DirectEndpoint? direct = null, ReplayStore? replays = null)
    {
        _replays = replays;
        _clients = clients;
        _direct = direct ?? DirectEndpoint.None;
        _catalog = catalog;
        _games = games;
        _nodes = nodes;
        _relay = relay;
        _scopes = scopes;
        _launcher = launcher;
        _hub = hub;
        _options = options.Value;
        _time = time;
        _log = log;
        _settingLines = SettingLines(_options.GameServer.Settings, log);
        if (_options.GameServer.TimeScale != 1 && !_options.TestGames)
            log.LogWarning("GameServer:TimeScale {Scale} is for test stands only (TestGames): the games run in real time", _options.GameServer.TimeScale);
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>A person's active client, the only one that hears of his matches (ActiveClients); null while he has none.</summary>
    private ILobbyClient? ClientOf(Guid userId) => _clients.ConnectionOf(userId) is string connection ? _hub.Clients.Client(connection) : null;

    /// <summary>The ending a player was last sent, and since when; the endings of before RecentResultTime go.</summary>
    private void KeepResult(Guid userId, MatchResult result)
    {
        DateTime now = Now;
        foreach (var (user, recent) in _recentResults)
            if (now - recent.At >= RecentResultTime)
                _recentResults.TryRemove(user, out _);
        _recentResults[userId] = (result, now);
    }

    /// <summary>The ending this player was last sent, while it is recent and he did not close it; null otherwise.</summary>
    public MatchResult? RecentResult(Guid userId) =>
        _recentResults.TryGetValue(userId, out var recent) && Now - recent.At < RecentResultTime ? recent.Result : null;

    /// <summary>The player closed the ending of this match: it does not come with the state again.</summary>
    public void ResultSeen(Guid userId, Guid matchId)
    {
        if (_recentResults.TryGetValue(userId, out var recent) && recent.Result.MatchId == matchId)
            _recentResults.TryRemove(new KeyValuePair<Guid, (MatchResult, DateTime)>(userId, recent));
    }

    /// <summary>The keys that the lobby and the nodes write themselves, which a setting of a stand cannot give.</summary>
    internal static readonly HashSet<string> OwnKeys = new(StringComparer.Ordinal)
    {
        "port", "bindAddress", "gameOptions", "broadcast", "broadcastToken", "spectatorDelaySeconds", "rejoinWindowSeconds",
        "waitForPlayersSeconds", "logicFramesPerSecond", "statusFile", "fakeLatencyMinMs", "fakeLatencyMaxMs", "node", "scenario", "replay",
        "voteWaitSeconds", "pauseSeconds", "soloPauseSeconds", "pauseRequestSeconds", "lostAfterSeconds", "timeoutSeconds", "timeScale",
        "loadGame", "saveDir", "saveAtFrame",
        "playReplay",
    };

    /// <summary>The times faster than the real time that the games of a test stand run (GameServerOptions.TimeScale); 1
    /// on the lobby of the players, which has no TestGames.</summary>
    private int TimeScale => _options.TestGames ? Math.Clamp(_options.GameServer.TimeScale, 1, GameServerOptions.MaxTimeScale) : 1;

    /// <summary>The lines of GameServerOptions.Settings for each server.cfg; a setting that cannot be one is left out, with a warning.</summary>
    /// <summary>The lines of server.cfg for GameServerOptions.Settings of a lobby, or of a node for its own games (NodeAgent).</summary>
    internal static string SettingLines(Dictionary<string, string> settings, ILogger log, string service = "lobby")
    {
        var lines = new StringBuilder();
        foreach ((string key, string value) in settings.OrderBy(setting => setting.Key, StringComparer.Ordinal))
        {
            bool slot = key.Length > 4 && key.StartsWith("slot", StringComparison.Ordinal) && key[4..].All(char.IsAsciiDigit);
            if (key.Length == 0 || !char.IsAsciiLetter(key[0]) || !key.All(char.IsAsciiLetterOrDigit) || OwnKeys.Contains(key) || slot
                || value.Any(char.IsControl))
            {
                log.LogWarning("The setting {Key} of the game servers is left out: the lobby writes it, or it is no key of letters and digits with a value on one line", key);
                continue;
            }
            lines.Append(key).Append('=').Append(value).Append('\n');
            log.LogInformation("Each game server of this {Service} gets {Key}={Value}", service, key, value);
        }
        return lines.ToString();
    }

    /// <summary>The game servers of this lobby need a custom map in their game folder before a game on it.</summary>
    private void InstallCustomMap(GameMap map)
    {
        if (!map.Custom || string.IsNullOrEmpty(_options.GameServer.GameDirectory))
            return;
        string folder = Path.Combine(_options.GameServer.GameDirectory, "Maps", map.Folder);
        Directory.CreateDirectory(folder);
        foreach (CustomMapFile file in _catalog.FilesOf(map.Id))
        {
            string target = Path.Combine(folder, file.Name);
            if (!File.Exists(target) || new FileInfo(target).Length != file.Size)
            {
                File.Copy(file.Path, target, overwrite: true);
                _log.LogInformation("Installed {File} of map {Map} for the game servers", file.Name, map.Id);
            }
        }
    }

    private static string NewToken()
    {
        ulong value;
        do
        {
            value = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
        } while (value == 0);
        return value.ToString("X16", CultureInfo.InvariantCulture);
    }

    /// <summary>Picks up games that were running when the service stopped. Their servers kept running.</summary>
    public async Task LoadAsync(Catalog catalog)
    {
        using IServiceScope scope = _scopes.CreateScope();
        LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
        List<MatchRecord> running = await db.Matches.Include(m => m.Players)
            .Where(m => m.State == MatchState.Starting || m.State == MatchState.Running || m.State == MatchState.Paused).ToListAsync();
        lock (_lock)
        {
            foreach (MatchRecord match in running)
            {
                RegionOptions region = catalog.FindRegion(match.Region) ?? new RegionOptions { Id = match.Region, PublicHost = match.ServerHost };
                string? node = ReadConfigValue(match.Directory, "node");
                // A match of before the games played the default one.
                string game = string.IsNullOrEmpty(match.Game) ? _games.Default.Id : match.Game;
                var active = new ActiveMatch
                {
                    Id = match.Id,
                    Name = match.Name,
                    MapName = match.MapName,
                    MapId = match.MapId,
                    Game = game,
                    // Only a game of the ladder moves the ratings.
                    Rated = _games.Find(game)?.Ladder ?? false,
                    Region = region,
                    Port = match.ServerPort,
                    Directory = match.Directory,
                    GameOptions = match.GameOptions,
                    ObserverSlot = match.ObserverSlot,
                    HostId = Guid.TryParse(match.Host, out Guid host) ? host : Guid.Empty,
                    Build = match.Build,
                    EnginePath = match.EnginePath,
                    GameIndex = match.GameIndex,
                    GameVersion = match.GameVersion,
                    DataChecksum = match.DataChecksum,
                    Players = match.Players.Select(p => (p.UserId, p.Login, p.Slot, p.Token)).ToList(),
                    BroadcastToken = ReadConfigValue(match.Directory, "broadcastToken"),
                    SpectatorDelaySeconds = int.TryParse(ReadConfigValue(match.Directory, "spectatorDelaySeconds"), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out int delay) ? delay : _options.SpectatorDelaySeconds,
                    LaunchedAt = match.CreatedAt,
                    StartedAt = match.StartedAt,
                    State = match.State,
                    // The node connects again and reports the game; until then the lobby waits as for a game that starts.
                    Node = node,
                    Process = node is null ? null : new NodeProcess(_nodes, node, match.Id, Now),
                };
                // The game server connects again with its broadcast, and spectators ask again.
                if (active.BroadcastToken is not null)
                    _relay.Open(active.Id, active.BroadcastToken, active.SpectatorDelaySeconds);
                _active[match.Id] = active;
            }
        }
    }

    public async Task<IReadOnlyList<(Guid UserId, GameTicket Ticket)>> StartAsync(Room room, RegionOptions region)
    {
        var random = new Random(RandomNumberGenerator.GetInt32(int.MaxValue));
        // TheSuperHackers @feature tedovichka 21/12/2026 A room of a saved game plays on with the players and the game options of
        // its match as they were: the save holds the world of that game.
        SavedResume? resume = room.Resume;
        List<PlayerSetup> players = resume is not null ? resume.Players.ToList() : GameOptionsBuilder.Resolve(room, random);
        int seed = RandomNumberGenerator.GetInt32(1, int.MaxValue);
        string options = resume is not null ? resume.GameOptions : GameOptionsBuilder.Build(room.Map, room.Settings, seed, players);
        int observerSlot = GameOptionsBuilder.FreeSlot(players);

        Guid matchId = Guid.NewGuid();
        var playerTokens = players.Where(p => !p.IsBot).Select(p => (p.UserId, p.Login, p.Slot, NewToken())).ToList();

        // A person whose match against bots holds him while he is away (a solo pause keeps it up to a day, a lost
        // connection its rejoin window) starts anew: that match ends first, as saved, and frees its server.
        foreach (var player in playerTokens)
            await EndHeldSoloAsync(player.UserId);

        int port = 0;
        string? node;
        ActiveMatch match;
        lock (_lock)
        {
            // One match at a time for each player, so that one account cannot fill the game servers with games it starts one after another.
            if (InMatch(room.HostId))
                throw new LobbyException("in_match", "You are still in a match: go back to it or abandon it first.");
            if (playerTokens.Any(p => InMatch(p.UserId)))
                throw new LobbyException("player_in_match", "A player of the room is still in another match.");
            // A game node with the game if one has room, else a game server of this service that has it. A saved game plays on
            // where its file is.
            node = resume is null ? NodeChoices(region, room.Game.Id, playerTokens.Count).FirstOrDefault()
                : resume.Node.Length == 0 ? null
                : NodeChoices(region, room.Game.Id, playerTokens.Count).Contains(resume.Node) ? resume.Node
                : throw new LobbyException("save_away", "The game server of the saved game is not here now.");
            if (node is null && resume is not null && resume.Node.Length == 0
                && !File.Exists(Path.Combine(_options.GameServer.MatchesDirectory, resume.RelativePath)))
                throw new LobbyException("save_away", "The game server of the saved game is not here now.");
            if (node is null)
            {
                bool here = _options.GameServer.Local && _launcher.Has(room.Game.ServerData);
                port = here ? FreePort(region) : 0;
                if (port == 0)
                    throw CarriedAnywhere(room.Game.Id)
                        ? new LobbyException("no_server", "All game servers are busy.")
                        : new LobbyException("no_server_for_game", $"No game server has {room.Game.Name} now.");
            }
            // Spectators watch the broadcast of the game server through the relay of this service.
            string? broadcastToken = observerSlot >= 0 && room.Settings.AllowSpectators && (node is not null || _relay.UploadUrl(matchId) is not null)
                ? NewToken()
                : null;
            match = new ActiveMatch
            {
                Id = matchId,
                Name = room.Name,
                MapName = room.Map.Name,
                MapId = room.Map.Id,
                Game = room.Game.Id,
                Region = region,
                Port = port,
                Directory = Path.GetFullPath(Path.Combine(_options.GameServer.MatchesDirectory, matchId.ToString("N"))),
                GameOptions = options,
                ObserverSlot = observerSlot,
                HostId = room.HostId,
                Build = _options.Build,
                EnginePath = EnginePathOf(room.Game),
                GameIndex = PinnedIndex(room.Game),
                GameVersion = room.Game.Version,
                DataChecksum = room.Game.DataChecksum,
                Players = playerTokens,
                BroadcastToken = broadcastToken,
                SpectatorDelaySeconds = room.Settings.SpectatorDelay ? _options.SpectatorDelaySeconds : 0,
                Rated = room.Settings.Rated && room.Game.Ladder && resume is null,
                QuickEnd = room.Settings.QuickEnd,
                LaunchedAt = Now,
                Node = node,
                ResumeFrom = resume?.RelativePath,
            };
            _active[matchId] = match;
        }

        try
        {
            Directory.CreateDirectory(match.Directory);
            if (match.BroadcastToken is not null)
                _relay.Open(match.Id, match.BroadcastToken, match.SpectatorDelaySeconds);

            using (IServiceScope scope = _scopes.CreateScope())
            {
                LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
                List<Guid> people = players.Where(p => !p.IsBot).Select(p => p.UserId).ToList();
                Dictionary<Guid, UserAccount> users = await db.Users.Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
                var record = new MatchRecord
                {
                    Id = match.Id, Name = room.Name, MapId = room.Map.Id, MapName = room.Map.Name, Game = room.Game.Id, Region = region.Id,
                    State = MatchState.Starting, CreatedAt = Now, ServerHost = region.PublicHost, ServerPort = port,
                    GameOptions = options, Directory = match.Directory, ObserverSlot = observerSlot,
                    Build = match.Build, EnginePath = match.EnginePath, GameIndex = match.GameIndex, GameVersion = match.GameVersion,
                    DataChecksum = match.DataChecksum, ResumedFrom = resume?.MatchId.ToString("N") ?? "", Host = room.HostId.ToString("N"),
                };
                foreach (PlayerSetup p in players.Where(p => !p.IsBot))
                {
                    record.Players.Add(new MatchPlayerRecord
                    {
                        Id = Guid.NewGuid(), MatchId = match.Id, UserId = p.UserId, Login = p.Login, Slot = p.Slot, Army = p.Army,
                        Color = p.Color, Team = p.Team, StartPosition = p.StartPosition,
                        Token = match.Players.First(m => m.UserId == p.UserId).Token,
                        RatingBefore = users.TryGetValue(p.UserId, out UserAccount? u) ? u.Rating : _options.StartingRating,
                    });
                }
                db.Matches.Add(record);
                await db.SaveChangesAsync();
            }

            if (match.Node is null)
            {
                string configPath = Path.Combine(match.Directory, "server.cfg");
                string config = BuildServerConfig(match);
                // The scenario of the next game, as on a node (NodeAgent.NextGameScenario): for tests of a lobby with
                // game servers of its own, like the one of deploy/mac.
                string scenario = Path.Combine(_options.GameServer.MatchesDirectory, NodeAgent.NextGameScenario);
                if (File.Exists(scenario))
                {
                    string copy = Path.Combine(match.Directory, "scenario.txt");
                    File.Move(scenario, copy, overwrite: true);
                    config += "scenario=" + copy + "\n";
                    _log.LogInformation("Game {Match} starts from the scenario of the lobby", match.Id);
                }
                await File.WriteAllTextAsync(configPath, config);
                InstallCustomMap(room.Map);
                match.Process = _launcher.Launch(configPath, match.Directory, room.Game.ServerData);
            }
            else
            {
                await StartOnNodeAsync(match, room.Map);
            }
        }
        catch (Exception exception) when (exception is not LobbyException)
        {
            _log.LogError(exception, "Could not start game {Match}", match.Id);
            lock (_lock)
                _active.Remove(match.Id);
            await MarkAsync(match.Id, MatchState.Abandoned);
            throw new LobbyException("server_failed", "The game server did not start.");
        }

        _log.LogInformation("Game {Match} of {Game} on {Server} for {Players}", match.Id, match.Game, match.Node is string on ? "node " + on : "port " + port,
            string.Join(", ", players.Select(p => p.IsBot ? "bot" : p.Login)));
        await _hub.Clients.All.MatchesChanged(List());
        return match.Players.Select(p => (p.UserId, Ticket(match, p.Token, p.Slot, options, spectator: false))).ToList();
    }

    /// <summary>
    /// Has a node start the game, and another node when that one cannot. The lobby keeps the config with
    /// the name of the node in the game's folder, for its next start.
    /// </summary>
    private async Task StartOnNodeAsync(ActiveMatch match, GameMap map)
    {
        MapInfo? custom = map.Custom ? _catalog.InfoOf(map) : null;
        var tried = new HashSet<string>();
        while (match.Node is string node)
        {
            tried.Add(node);
            match.Process = new NodeProcess(_nodes, node, match.Id, Now);
            string config = BuildServerConfig(match);
            try
            {
                await _nodes.StartAsync(node, new NodeGame(match.Id, config, custom, match.Game, match.ResumeFrom), CancellationToken.None);
                await File.WriteAllTextAsync(Path.Combine(match.Directory, "server.cfg"), config + "node=" + node + "\n");
                return;
            }
            catch (Exception exception) when (exception is not LobbyException)
            {
                _log.LogWarning("Node {Node} did not start game {Match}: {Error}", node, match.Id, exception.Message);
                lock (_lock)
                    match.Node = NodeChoices(match.Region, match.Game, match.Players.Count).FirstOrDefault(n => !tried.Contains(n));
            }
        }
        throw new InvalidOperationException("No node started the game.");
    }

    /// <summary>
    /// The nodes that have the game and room for one more with its people: those of the region first, then those of the
    /// highest priority, then the least busy. Under the lock.
    /// </summary>
    /// <param name="players">The people of the game, against the bound of a node (NodeRegistry.Node.MaxPlayers).</param>
    private List<string> NodeChoices(RegionOptions region, string game, int players)
    {
        Dictionary<string, int> games = GamesOfNodes();
        Dictionary<string, int> people = _active.Values.Where(m => m.Node is not null)
            .GroupBy(m => m.Node!).ToDictionary(g => g.Key, g => g.Sum(m => m.Players.Count));
        // A node of another build only keeps the games it has (NodeRegistry.Add).
        return _nodes.All()
            .Where(n => n.Current && n.Carries(game, _games.Default.Id) && games.GetValueOrDefault(n.Name) < n.MaxGames)
            .Where(n => n.MaxPlayers == 0 || people.GetValueOrDefault(n.Name) + players <= n.MaxPlayers)
            .OrderBy(n => n.Region == region.Id ? 0 : 1)
            .ThenByDescending(n => n.Priority)
            .ThenBy(n => (double)games.GetValueOrDefault(n.Name) / n.MaxGames)
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .Select(n => n.Name)
            .ToList();
    }

    /// <summary>Whether a node or the game servers of this service have the game, busy or not.</summary>
    private bool CarriedAnywhere(string game) =>
        _nodes.All().Any(n => n.Current && n.Carries(game, _games.Default.Id))
        || (_options.GameServer.Local && _games.Find(game) is GameEntry entry && _launcher.Has(entry.ServerData));

    /// <summary>The games on each node: those that run, and those that ended and whose server runs on for a while.</summary>
    private Dictionary<string, int> GamesOfNodes() =>
        _active.Values.Where(m => m.Node is not null).Select(m => m.Node!).Concat(_ending.Values)
            .GroupBy(node => node).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>The games that this service runs at once.</summary>
    private int LocalMaxGames => _options.GameServer.MaxGames > 0 ? _options.GameServer.MaxGames : Environment.ProcessorCount;

    private int LocalGames => LocalPorts().Count;

    /// <summary>
    /// The UDP ports of the game servers of this service: of the games that run, and of those that ended and whose
    /// server has yet to go, as it plays the ending and sends the rest of its broadcast. Under the lock.
    /// </summary>
    private List<(string Region, int Port)> LocalPorts()
    {
        foreach (Guid matchId in _endingHere.Where(e => e.Value.Process.HasExited).Select(e => e.Key).ToList())
            _endingHere.Remove(matchId);
        return _active.Values.Where(m => m.Node is null).Select(m => (m.Region.Id, m.Port))
            .Concat(_endingHere.Values.Select(e => (e.Region, e.Port))).ToList();
    }

    /// <summary>A UDP port of the region for a game server of this service, or 0 when it runs as many as it may. Under the lock.</summary>
    private int FreePort(RegionOptions region)
    {
        List<(string Region, int Port)> ports = LocalPorts();
        if (ports.Count >= LocalMaxGames)
            return 0;
        // Each game of a region takes its own UDP port, also one whose server still ends its game: a new server could
        // not open it. Nor one that something else holds, as a server of before a restart of this service.
        var used = ports.Where(p => p.Region == region.Id).Select(p => p.Port).ToHashSet();
        return Enumerable.Range(region.FirstPort, Math.Max(0, region.LastPort - region.FirstPort + 1)).FirstOrDefault(p => !used.Contains(p) && CanOpen(p));
    }

    private static bool CanOpen(int port)
    {
        try
        {
            using var probe = new UdpClient(new IPEndPoint(IPAddress.Any, port));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>How many more games the game servers take now, here and on the nodes, for the state of the lobby of a client.
    /// One told other than all were told last gets the next look's, though it is theirs (PollAsync).</summary>
    public ServerCapacity Capacity()
    {
        lock (_lock)
        {
            ServerCapacity capacity = CapacityUnderLock();
            if (capacity != _capacity)
                _capacityToldOtherwise = true;
            return capacity;
        }
    }

    private ServerCapacity CapacityUnderLock()
    {
        Dictionary<string, int> games = GamesOfNodes();
        // The nodes that take new games: not those of another build, which only finish theirs.
        IReadOnlyList<NodeRegistry.Node> nodes = _nodes.All().Where(n => n.Current).ToList();
        int free = nodes.Sum(n => Math.Max(0, n.MaxGames - games.GetValueOrDefault(n.Name)));
        int servers = nodes.Count;
        if (_options.GameServer.Local)
        {
            ++servers;
            List<(string Region, int Port)> used = LocalPorts();
            int ports = _catalog.Regions.Sum(r => Math.Max(0, r.LastPort - r.FirstPort + 1 - used.Count(p => p.Region == r.Id)));
            free += Math.Max(0, Math.Min(LocalMaxGames - used.Count, ports));
        }
        return new ServerCapacity(free, servers);
    }

    /// <summary>The status for the site: the games, and the game servers by country, without their names or addresses.</summary>
    public ServiceStatus Status(int online)
    {
        lock (_lock)
        {
            List<ActiveMatch> playing = _active.Values.Where(m => IsPlayable(m) && !m.IsPlayback).ToList();
            Dictionary<string, int> games = GamesOfNodes();
            // A node of another build runs its games and takes no more: as many places as games.
            var servers = _nodes.All().Select(n => (n.Country, Games: games.GetValueOrDefault(n.Name),
                MaxGames: n.Current ? n.MaxGames : games.GetValueOrDefault(n.Name))).ToList();
            if (_options.GameServer.Local)
            {
                int ports = _catalog.Regions.Sum(r => Math.Max(0, r.LastPort - r.FirstPort + 1));
                servers.Add((Countries.Code(_options.Country), LocalGames, Math.Min(LocalMaxGames, ports)));
            }
            List<CountryServers> countries = servers
                .GroupBy(s => s.Country)
                .Select(g => new CountryServers(g.Key, g.Count(), g.Sum(s => s.Games), g.Sum(s => s.MaxGames)))
                .OrderByDescending(c => c.MaxGames)
                .ThenBy(c => c.Country, StringComparer.Ordinal)
                .ToList();
            return new ServiceStatus(online, playing.Sum(m => m.Players.Count), playing.Count, countries.Sum(c => c.MaxGames),
                CapacityUnderLock().FreeGames, countries);
        }
    }

    /// <summary>
    /// A node connected, maybe again: of the games it holds, those the lobby follows on it are its again, the
    /// others it lets go (the list that comes back). Games of the lobby on it that it does not hold are gone.
    /// </summary>
    public IReadOnlyList<Guid> NodeConnected(string node, IReadOnlyList<Guid> games)
    {
        lock (_lock)
        {
            var held = games.ToHashSet();
            foreach (ActiveMatch match in _active.Values.Where(m => m.Node == node))
            {
                if (match.Process is not NodeProcess process)
                    continue;
                if (held.Contains(match.Id))
                {
                    // Back after up to NodeGraceSeconds, longer than a game may stay silent (StatusTimeoutSeconds): the
                    // silence counts from here until its next report, which comes within a second with the true age.
                    if (process.NodeGoneAt is not null)
                        process.StatusWrittenAt = Now;
                    process.NodeGoneAt = null;
                }
                else
                    process.HasExited = true;
            }
            ForgetEnded(node, held);
            return games.Where(id => !IsOnNode(id, node)).ToList();
        }
    }

    /// <summary>
    /// A node went away. Its games end as their servers failed unless it comes back within NodeGraceSeconds and holds
    /// them still (PollAsync): its reports, and so their status, stop with it, and their players get nothing more.
    /// </summary>
    public void NodeGone(string node)
    {
        lock (_lock)
        {
            // The node's new connection may have said hello between the end of the old one and this: it is back, and
            // NodeConnected took its games on. NodeConnected runs after the node is in the registry, under this lock,
            // so a node not found here comes back after, and clears what this marks.
            if (_nodes.ByName(node) is not null)
                return;
            foreach (ActiveMatch match in _active.Values.Where(m => m.Node == node))
            {
                if (match.Process is NodeProcess process)
                    process.NodeGoneAt ??= Now;
            }
        }
    }

    /// <summary>
    /// A node said it stops to start again, as on a deploy: its game servers play on meanwhile (they outlive the node's
    /// process), and its games wait for it NodeGraceSeconds once it is gone, as for any node that went away.
    /// </summary>
    public void NodeRestarting(string node) =>
        _log.LogInformation("Node {Node} restarts: its games wait {Seconds} seconds for it", node, _options.GameServer.NodeGraceSeconds);

    /// <summary>No status of a game is three years old: an age beyond that is none.</summary>
    private const double OldestStatusSeconds = 1e8;

    /// <summary>The status of the games of a node, once a second. Comes back with the games the node should let go of.</summary>
    public IReadOnlyList<Guid> NodeReport(string node, IReadOnlyList<NodeGameStatus> games)
    {
        var forget = new List<Guid>();
        DateTime now = Now;
        lock (_lock)
        {
            // An ended game holds its place on the node until its server is gone.
            ForgetEnded(node, games.Where(g => !g.Exited).Select(g => g.MatchId).ToHashSet());
            foreach (NodeGameStatus game in games)
            {
                if (!_active.TryGetValue(game.MatchId, out ActiveMatch? match) || match.Node != node || match.Process is not NodeProcess process)
                {
                    if (!IsOnNode(game.MatchId, node))
                        forget.Add(game.MatchId);
                    continue;
                }
                if (game.Status is not null && GameStatus.TryParse(game.Status) is GameStatus status)
                    process.Status = status;
                // A node of before GameStatus.WrittenAt may tell an age since the year 1601, of a file it did not find.
                if (game.StatusAgeSeconds is >= 0 and < OldestStatusSeconds)
                    process.StatusWrittenAt = now - TimeSpan.FromSeconds(game.StatusAgeSeconds);
                process.HasExited = game.Exited;
            }
        }
        return forget;
    }

    /// <summary>The ended games of a node whose servers are gone from it: their places are free. Under the lock.</summary>
    private void ForgetEnded(string node, HashSet<Guid> running)
    {
        foreach (Guid matchId in _ending.Where(e => e.Value == node && !running.Contains(e.Key)).Select(e => e.Key).ToList())
            _ending.Remove(matchId);
    }

    /// <summary>A game that the lobby follows on the node, or one that ended there and whose server runs on for a while. Under the lock.</summary>
    private bool IsOnNode(Guid matchId, string node) =>
        _active.TryGetValue(matchId, out ActiveMatch? match) ? match.Node == node : _ending.TryGetValue(matchId, out string? endedOn) && endedOn == node;

    /// <summary>The config of the game server. On a node the node adds its port, status file and the address of its broadcast.</summary>
    private string BuildServerConfig(ActiveMatch match)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"# Written by the lobby service for game {match.Id:N}");
        if (match.Node is null)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"port={match.Port}");
            // Through the tunnel the players reach the game server only from this service, over the loopback address.
            if (_options.GameServer.Tunnel)
                text.AppendLine("bindAddress=127.0.0.1");
        }
        text.AppendLine("gameOptions=" + match.GameOptions);
        foreach (var player in match.Players)
            text.AppendLine(CultureInfo.InvariantCulture, $"slot{player.Slot}={player.Token}");
        // A saved game of a game server of this service goes on from its file; a node writes the line of its own copy.
        if (match.ResumeFrom is string resumeFrom && match.Node is null)
            text.AppendLine("loadGame=" + Path.GetFullPath(Path.Combine(_options.GameServer.MatchesDirectory, resumeFrom)));
        if (match.BroadcastToken is not null && (match.Node is not null || _relay.UploadUrl(match.Id) is not null))
        {
            if (match.Node is null)
                text.AppendLine("broadcast=" + _relay.UploadUrl(match.Id));
            text.AppendLine("broadcastToken=" + match.BroadcastToken);
        }
        // The relay holds the broadcast back; the line tells this service the delay after a restart.
        text.AppendLine(CultureInfo.InvariantCulture, $"spectatorDelaySeconds={match.SpectatorDelaySeconds}");
        text.AppendLine(CultureInfo.InvariantCulture, $"rejoinWindowSeconds={_options.RejoinWindowSeconds}");
        text.AppendLine(CultureInfo.InvariantCulture, $"waitForPlayersSeconds={_options.WaitForPlayersSeconds}");
        foreach ((string key, int? seconds) in new[] { ("voteWaitSeconds", _options.VoteWaitSeconds), ("pauseSeconds", _options.PauseSeconds),
            ("soloPauseSeconds", _options.SoloPauseSeconds), ("pauseRequestSeconds", _options.PauseRequestSeconds), ("lostAfterSeconds", _options.LostAfterSeconds),
            ("timeoutSeconds", _options.TimeoutSeconds) })
        {
            if (seconds is int value)
                text.AppendLine(CultureInfo.InvariantCulture, $"{key}={value}");
        }
        if (_options.GameServer.LogicRate is int rate)
            text.AppendLine(CultureInfo.InvariantCulture, $"logicFramesPerSecond={rate}");
        if (TimeScale > 1)
            text.AppendLine(CultureInfo.InvariantCulture, $"timeScale={TimeScale}");
        if (match.Node is null)
            text.AppendLine("statusFile=" + match.StatusPath);
        if (_options.GameServer.FakeLatencyMaxMs > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"fakeLatencyMinMs={_options.GameServer.FakeLatencyMinMs}");
            text.AppendLine(CultureInfo.InvariantCulture, $"fakeLatencyMaxMs={_options.GameServer.FakeLatencyMaxMs}");
        }
        // The settings of a stand, as movement=modern, after the lobby's own lines.
        text.Append(_settingLines);
        return text.ToString();
    }

    private GameTicket Ticket(ActiveMatch match, string token, int slot, string options, bool spectator) =>
        new(match.Id, match.Region.PublicHost, match.Port, token, slot, options, spectator, match.MapId, spectator ? match.SpectatorDelaySeconds : 0,
            Tunnel: _options.GameServer.Tunnel, DirectUrl: _options.GameServer.Tunnel ? _direct.Url : "",
            DirectCertificate: _options.GameServer.Tunnel ? _direct.Hash : "", LogicFramesPerSecond: _options.GameServer.LogicRate ?? 0,
            RejoinWindowSeconds: _options.RejoinWindowSeconds, VoteWaitSeconds: _options.VoteWaitSecondsInGame, Game: match.Game,
            Build: match.Build, EnginePath: match.EnginePath, GameIndex: TicketIndex(match), GameVersion: match.GameVersion, DataChecksum: match.DataChecksum);

    /// <summary>
    /// The index of a match's game for a ticket: the game's own index while the site's names the version that the match
    /// plays, else the index of that version (PinnedIndex). The engine of a page runs the game's own index, which it loaded
    /// with the page: a ticket with the address of the same version would have it start again for the same files before
    /// each match. The file is read for each ticket, so a lobby whose site a deploy has just changed gives the version's
    /// own address at once.
    /// </summary>
    private string TicketIndex(ActiveMatch match)
    {
        if (match.GameIndex.Length == 0 || _options.SiteDirectory.Length == 0)
            return match.GameIndex;
        GameEntry? game = _games.Find(string.IsNullOrEmpty(match.Game) ? null : match.Game);
        if (game is null || game.Index == match.GameIndex || !game.Index.StartsWith('/') || !game.Index.EndsWith("/index.json", StringComparison.Ordinal))
            return match.GameIndex;
        try
        {
            string file = Path.Combine(Path.GetFullPath(_options.SiteDirectory), game.Index.TrimStart('/'));
            using JsonDocument index = JsonDocument.Parse(File.ReadAllText(file));
            if (index.RootElement.ValueKind == JsonValueKind.Object && index.RootElement.TryGetProperty("version", out JsonElement version)
                && version.ValueKind == JsonValueKind.String && game.Index[..^"index.json".Length] + version.GetString() + "/index.json" == match.GameIndex)
                return game.Index;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return match.GameIndex;
    }

    /// <summary>
    /// The engine page of the browser for a new match: LobbyOptions.EnginePath, else that of the lobby's build where the site
    /// has it (the kits put the engine page of the game's commit at site/engine/{commit}), else none. A game with an engine of
    /// its own (GameEntry.Engine) has it at site/engine/{commit}-{engine}, with the names of what that game server numbers.
    /// </summary>
    public string EnginePathOf(GameEntry game) => EnginePathOf(_options, game);

    public static string EnginePathOf(LobbyOptions options, GameEntry game)
    {
        if (options.EnginePath.Length > 0 && game.Engine.Length == 0)
            return options.EnginePath;
        if (options.Build.Length == 0 || options.SiteDirectory.Length == 0 || options.Build.IndexOfAny(new[] { '/', '\\', '.' }) >= 0)
            return "";
        string folder = game.Engine.Length > 0 ? $"{options.Build}-{game.Engine}" : options.Build;
        string page = Path.Combine(Path.GetFullPath(options.SiteDirectory), "engine", folder, "index.html");
        return File.Exists(page) ? $"/engine/{folder}/index.html" : "";
    }

    /// <summary>
    /// The index of the archives of a game at the version a new match plays: that of the game's version folder where the site
    /// has one (site/mods/{id}/{version}/index.json, site/patch/{version}/index.json; GameEntry.DataVersion), which a deploy
    /// leaves in place, else the game's own index, which a deploy replaces with the next version's.
    /// </summary>
    private string PinnedIndex(GameEntry game)
    {
        string version = game.DataVersion;
        if (game.Index.Length == 0 || version.Length == 0 || _options.SiteDirectory.Length == 0 || !game.Index.StartsWith('/')
            || !game.Index.EndsWith("/index.json", StringComparison.Ordinal) || version.StartsWith('.') || version.IndexOfAny(new[] { '/', '\\' }) >= 0)
            return game.Index;
        string folder = game.Index[..^"index.json".Length];
        string versioned = folder + version + "/index.json";
        string file = Path.Combine(Path.GetFullPath(_options.SiteDirectory), versioned.TrimStart('/'));
        return File.Exists(file) ? versioned : game.Index;
    }

    /// <summary>Where the tunnel of a player of a game that is on goes, for the player's join token.</summary>
    public TunnelTarget? FindTunnel(Guid matchId, string token)
    {
        if (!_options.GameServer.Tunnel || string.IsNullOrEmpty(token))
            return null;
        lock (_lock)
        {
            if (!_active.TryGetValue(matchId, out ActiveMatch? match) || !IsPlayable(match))
                return null;
            byte[] given = Encoding.ASCII.GetBytes(token.ToUpperInvariant());
            foreach (var player in match.Players)
            {
                if (CryptographicOperations.FixedTimeEquals(given, Encoding.ASCII.GetBytes(player.Token.ToUpperInvariant())))
                    return new TunnelTarget(match.Port, match.Node);
            }
            return null;
        }
    }

    /// <summary>A value of the config of a game from before a restart, like the delay of its spectators.</summary>
    private static string? ReadConfigValue(string directory, string key)
    {
        try
        {
            string? line = File.ReadLines(Path.Combine(directory, "server.cfg")).FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.Ordinal));
            return line?[(key.Length + 1)..].Trim();
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>The game of a player who is still in one, to start the game client again after a crash.</summary>
    public GameTicket? ActiveTicket(Guid userId) => ActiveTicket(userId, out _);

    /// <summary>Whether the player is still in a match: one he did not give up, lose or leave, as ActiveTicket finds it.</summary>
    public bool InMatch(Guid userId) => ActiveTicket(userId) is not null;

    /// <summary>
    /// The game of a player who is still in one: not after he surrendered, left or lost, which the status of
    /// the game tells. rejoinSeconds: how long the game still waits for him, while it waits; 0 otherwise.
    /// </summary>
    public GameTicket? ActiveTicket(Guid userId, out int rejoinSeconds)
    {
        rejoinSeconds = 0;
        lock (_lock)
        {
            foreach (ActiveMatch match in _active.Values)
            {
                foreach (var player in match.Players)
                {
                    if (player.UserId != userId || !IsPlayable(match) || match.Abandoned.Contains(userId))
                        continue;
                    GameSlotStatus? slot = match.LastStatus?.Slots.FirstOrDefault(s => s.Slot == player.Slot);
                    bool started = match.LastStatus?.State is "running" or "paused";
                    if (started && slot is not null && (!slot.InGame || slot.Defeated))
                        continue;
                    if (slot is { Waiting: true })
                        rejoinSeconds = match.LastStatus!.PauseSecondsLeft;
                    return Ticket(match, player.Token, player.Slot, match.GameOptions, spectator: false);
                }
            }
            return null;
        }
    }

    /// <summary>
    /// The player gives up the match he is still in while his game is closed: a surrender, which the game server
    /// reads from server.cfg.leave in the folder of the game, here or on its node. False: he is in none.
    /// </summary>
    public Task<bool> AbandonAsync(Guid userId) => AbandonAsync(userId, null);

    /// <summary>AbandonAsync of the match with this id only, when it is given; with save, that match ends as saved.</summary>
    private async Task<bool> AbandonAsync(Guid userId, Guid? onlyMatch, bool save = false)
    {
        string? node;
        string directory;
        int slot;
        Guid matchId;
        lock (_lock)
        {
            ActiveMatch? match = _active.Values.FirstOrDefault(m => IsPlayable(m) && !m.Abandoned.Contains(userId) && m.Players.Any(p => p.UserId == userId)
                && (onlyMatch is null || m.Id == onlyMatch));
            if (match is null)
                return false;
            match.Abandoned.Add(userId);
            (node, directory, slot, matchId) = (match.Node, match.Directory, match.Players.First(p => p.UserId == userId).Slot, match.Id);
        }
        if (!save)
            _log.LogInformation("Player {User} gave game {Match} up in the lobby", userId, matchId);
        if (node is not null)
            await _nodes.LeaveAsync(node, matchId, slot, save);
        else
            WriteLeave(directory, slot, save);
        return true;
    }

    /// <summary>
    /// The match of one person against bots that holds him while he is away: it runs or is paused (not one that starts,
    /// whose game may still load), and the last status has his game not connected. The game server keeps a solo pause up
    /// to a day, and a new match of his ends it (StartAsync) instead of refusing him; a match of more people, or one whose
    /// game is still connected, keeps refusing him (in_match, player_in_match). Under the lock.
    /// </summary>
    private ActiveMatch? HeldSoloMatch(Guid userId) =>
        _active.Values.FirstOrDefault(m => m.State is MatchState.Running or MatchState.Paused && m.HasBots && m.Players.Count == 1
            && m.Players[0].UserId == userId && !m.Abandoned.Contains(userId) && !m.Out.Contains(userId)
            && m.LastStatus?.Slots.FirstOrDefault(s => s.Slot == m.Players[0].Slot) is { Connected: false, InGame: true, Defeated: false });

    /// <summary>The player is held only by a match of his alone against bots while his game is closed: he may take a
    /// room, and the start of his next match ends that one.</summary>
    public bool InHeldSoloMatch(Guid userId)
    {
        lock (_lock)
            return HeldSoloMatch(userId) is not null;
    }

    /// <summary>The held match of the player alone against bots ends as saved: he goes on with it from his saves, and its game
    /// server stops. A match of less than a minute, or a game server of before this, ends as if he gave it up. False: he has none.</summary>
    private async Task<bool> EndHeldSoloAsync(Guid userId)
    {
        Guid matchId;
        lock (_lock)
        {
            if (HeldSoloMatch(userId) is not ActiveMatch held)
                return false;
            matchId = held.Id;
        }
        _log.LogInformation("Player {User} starts a new match: his match {Match} against bots, which waited for him, ends as saved", userId, matchId);
        return await AbandonAsync(userId, matchId, save: true);
    }

    /// <summary>The slot of a player who gave the game up, for its game server, which reads server.cfg.leave every second. With
    /// save, the match against bots ends as saved; a game server of before this reads the slot alone.</summary>
    public static void WriteLeave(string directory, int slot, bool save = false)
    {
        try
        {
            File.AppendAllText(Path.Combine(directory, "server.cfg.leave"), slot.ToString(CultureInfo.InvariantCulture) + (save ? " save\n" : "\n"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    // The game runs 60 logic frames a second; a paused game does not move on, and takes no points.
    /// <summary>The rate of the logic of servers that do not say theirs in the status, those before protocol 15.</summary>
    private const int OlderServersLogicFramesPerSecond = 60;
    private const int MaxTimelinePoints = 2000;

    private static void Sample(ActiveMatch match, GameStatus status)
    {
        if (status.State is not ("running" or "paused") || status.LogicFrame < match.NextSampleFrame)
            return;
        int rate = status.LogicFramesPerSecond > 0 ? status.LogicFramesPerSecond : OlderServersLogicFramesPerSecond;
        match.NextSampleFrame = status.LogicFrame + MatchResult.DefaultTimelineSeconds * rate;
        foreach (GamePlayerStatus player in status.Players)
        {
            if (!match.Timeline.TryGetValue(player.Slot, out List<PlayerStats>? points))
                match.Timeline[player.Slot] = points = new List<PlayerStats>();
            if (points.Count < MaxTimelinePoints)
                points.Add(player.ToStats());
        }
    }

    /// <summary>Ten minutes of statuses, a second apart.</summary>
    private const int ServerSamplesKept = 600;
    /// <summary>What the players page shows of them: the last three minutes.</summary>
    private const int ServerSamplesShown = 180;

    /// <summary>How the game server kept up since its last status, for the graph of the players page: each status once.</summary>
    private static void SampleServer(ActiveMatch match, GameStatus status)
    {
        if (status.Perf is not GamePerf perf || perf.Seconds <= 0 || status.State is not ("running" or "paused"))
            return;
        if (match.LastServerSample == (status.LogicFrame, perf.Seconds))
            return;
        match.LastServerSample = (status.LogicFrame, perf.Seconds);
        if (perf.TargetFramesPerSecond > 0)
            match.ServerTarget = perf.TargetFramesPerSecond;
        if (match.ServerSamples.Count >= ServerSamplesKept)
            match.ServerSamples.RemoveAt(0);
        match.ServerSamples.Add(new MatchServerSample(Math.Round(perf.FramesPerSecond, 2), Math.Round(perf.WorkAvgMs, 2),
            Math.Round(perf.WorkMaxMs, 2), status.State == "paused"));
    }

    /// <summary>How the game server of a running match kept up over the last minutes, for the players page over the game.</summary>
    public MatchServerStatus Server(Guid matchId)
    {
        lock (_lock)
        {
            ActiveMatch match = _active.GetValueOrDefault(matchId) ?? throw new LobbyException("unknown_match", "There is no such game.");
            int skip = Math.Max(0, match.ServerSamples.Count - ServerSamplesShown);
            return new MatchServerStatus(match.ServerTarget, match.ServerSamples.Skip(skip).ToList());
        }
    }

    private static List<PlayerStats>? TimelineOf(ActiveMatch match, int slot, PlayerStats? last)
    {
        if (!match.Timeline.TryGetValue(slot, out List<PlayerStats>? points))
            return null;
        var timeline = new List<PlayerStats>(points);
        if (last is not null && (timeline.Count == 0 || timeline[^1] != last))
            timeline.Add(last);
        return timeline;
    }

    private static bool IsPlayable(ActiveMatch match) => match.State is MatchState.Starting or MatchState.Running or MatchState.Paused;

    public GameTicket Spectate(Guid userId, string login, Guid matchId, Func<Guid, bool>? bannedBy = null)
    {
        lock (_lock)
        {
            ActiveMatch match = _active.GetValueOrDefault(matchId) is { IsPlayback: false } found ? found
                : throw new LobbyException("unknown_match", "There is no such game.");
            if (!IsPlayable(match))
                throw new LobbyException("match_over", "This game is over.");
            // One who is out of the match, by surrender, defeat or leaving, may watch it to its end, as the original game
            // lets a defeated player observe. One who still plays has his own way back into it.
            if (match.Players.Any(p => p.UserId == userId && !IsOutOf(match, p.UserId, p.Slot)))
                throw new LobbyException("own_match", "You play in this game.");
            // One who played in it watches its end, whether the host banned him since or not.
            if (match.Players.All(p => p.UserId != userId) && bannedBy?.Invoke(match.HostId) == true)
                throw new LobbyException("banned", "The host banned you.");
            if (match.ObserverSlot < 0)
                throw new LobbyException("no_spectators", "This game has no room for spectators.");
            string? ticket = match.CanSpectate ? _relay.TicketFor(matchId, userId) : null;
            if (ticket is null)
                throw new LobbyException("spectators_off", "The host does not let anyone watch this game.");
            // Any number may watch: the relay gives every spectator the same broadcast.
            match.Spectators.Add(userId);
            string options = GameOptionsBuilder.WithObserver(match.GameOptions, match.ObserverSlot, login);
            return Ticket(match, ticket, match.ObserverSlot, options, spectator: true) with { RelayPath = $"/relay/{match.Id:N}/watch/{userId:N}" };
        }
    }

    /// <summary>Who reads a message of the user in the chat of a match: everybody, or the team of the writer.
    /// Spectators write to spectators only.</summary>
    public IReadOnlyList<Guid> ChatRecipients(Guid userId, Guid matchId, bool team)
    {
        lock (_lock)
        {
            ActiveMatch match = _active.GetValueOrDefault(matchId) ?? throw new LobbyException("unknown_match", "There is no such game.");
            var player = match.Players.FirstOrDefault(p => p.UserId == userId);
            if (player.UserId == Guid.Empty)
            {
                if (!match.Spectators.Contains(userId))
                    throw new LobbyException("not_in_match", "You are not in this game.");
                return match.Spectators.ToList();
            }
            if (!team)
                return match.Players.Select(p => p.UserId).Concat(match.Spectators).Distinct().ToList();
            var teams = GameOptionsBuilder.ReadSlots(match.GameOptions).ToDictionary(s => s.Slot, s => s.Team);
            int myTeam = teams.GetValueOrDefault(player.Slot, -1);
            // Without a team the writer has no allies, only themselves.
            return match.Players.Where(p => p.UserId == userId || (myTeam >= 0 && teams.GetValueOrDefault(p.Slot, -1) == myTeam))
                .Select(p => p.UserId).ToList();
        }
    }

    /// <summary>The people and bots of a running match with how they are doing, for the players page over the game.</summary>
    public IReadOnlyList<MatchPlayerStatus> Players(Guid matchId)
    {
        lock (_lock)
        {
            ActiveMatch match = _active.GetValueOrDefault(matchId) ?? throw new LobbyException("unknown_match", "There is no such game.");
            GameStatus? status = match.LastStatus;
            MatchPlayerState StateOf(GameOptionsBuilder.SlotEntry entry)
            {
                if (status?.Players.FirstOrDefault(p => p.Slot == entry.Slot) is { Defeated: true }
                    || status?.Slots.FirstOrDefault(s => s.Slot == entry.Slot) is { Defeated: true })
                    return MatchPlayerState.Defeated;
                if (entry.Bot is not null || status?.Slots.FirstOrDefault(s => s.Slot == entry.Slot) is not GameSlotStatus slot)
                    return MatchPlayerState.Playing;
                if (slot.Lost || slot.Waiting)
                    return MatchPlayerState.Lost;
                return slot.Connected || slot.InGame ? MatchPlayerState.Playing : MatchPlayerState.Left;
            }
            MatchConnection? ConnectionOf(GameOptionsBuilder.SlotEntry entry) =>
                entry.Bot is null ? status?.Slots.FirstOrDefault(s => s.Slot == entry.Slot)?.ToConnection() : null;
            return GameOptionsBuilder.ReadSlots(match.GameOptions)
                .Select(e => new MatchPlayerStatus(e.Name, e.Bot, e.Army, e.Color, e.Team, StateOf(e), ConnectionOf(e)))
                .ToList();
        }
    }

    public IReadOnlyList<MatchInfo> List()
    {
        lock (_lock)
        {
            return _active.Values.Where(m => IsPlayable(m) && !m.IsPlayback).OrderBy(m => m.LaunchedAt).Select(ToInfo).ToList();
        }
    }

    /// <summary>For each game, the people in its matches that are on, and those matches.</summary>
    public Dictionary<string, (int Players, int Matches)> PlayingByGame()
    {
        lock (_lock)
        {
            return _active.Values.Where(m => IsPlayable(m) && !m.IsPlayback).GroupBy(m => m.Game)
                .ToDictionary(g => g.Key, g => (g.Sum(m => m.Players.Count), g.Count()));
        }
    }

    private MatchInfo ToInfo(ActiveMatch match) =>
        new(match.Id, match.Name, match.MapName, match.Region.Id, match.State, match.Players.Select(p => p.Login).ToList(),
            _relay.WatcherCount(match.Id) + (match.LastStatus?.Spectators ?? 0), match.StartedAt is DateTime started ? new DateTimeOffset(started, TimeSpan.Zero) : null, match.CanSpectate,
            match.Game, match.LastSaveFrame);

    /// <summary>The saves of the status into the database (SavedGames): true when a save that a player asked for came.</summary>
    private async Task<bool> NoteSavesAsync(ActiveMatch match, List<GameSaveStatus> saves)
    {
        string noted = string.Join(';', saves.Select(s => s.File + "@" + s.SavedAt.ToString(CultureInfo.InvariantCulture)));
        if (noted == match.SavesNoted)
            return false;
        long lastManual;
        try
        {
            using IServiceScope scope = _scopes.CreateScope();
            lastManual = await SavedGames.NoteAsync(scope.ServiceProvider.GetRequiredService<LobbyDb>(), match.Id, match.Node, saves);
        }
        catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException)
        {
            _log.LogWarning("The saves of game {Match} did not go into the database: {Error}", match.Id, exception.Message);
            return false;
        }
        match.SavesNoted = noted;
        if (lastManual == match.LastSaveFrame)
            return false;
        match.LastSaveFrame = lastManual;
        return true;
    }

    /// <summary>The matches that run now: their saves are not offered to play on from.</summary>
    public HashSet<Guid> RunningMatches()
    {
        lock (_lock)
            return _active.Keys.ToHashSet();
    }

    /// <summary>Reads every game's status file. Called once per second.</summary>
    public async Task PollAsync()
    {
        List<ActiveMatch> matches;
        lock (_lock)
            matches = _active.Values.ToList();

        bool listChanged = false;
        foreach (ActiveMatch match in matches)
        {
            // The status of a game on a node comes with the reports of the node.
            NodeProcess? remote = match.Process as NodeProcess;
            // A node that went away and did not come back within its grace took its game server with it. While it is away
            // within its grace, its games are only silent: their reports come with it.
            int grace = _options.GameServer.NodeGraceSeconds;
            bool nodeAway = remote?.NodeGoneAt is not null;
            bool nodeGone = remote?.NodeGoneAt is DateTime gone && Now - gone > TimeSpan.FromSeconds(grace);
            // Asked before the status is read, so that the last status of a server that ended is seen.
            bool exited = match.Process?.HasExited == true || nodeGone;
            GameStatus? status = remote is null ? GameStatus.TryRead(match.StatusPath) : remote.Status;
            if (status is null)
            {
                bool tooLate = Now - (remote?.Since ?? match.LaunchedAt) > TimeSpan.FromSeconds(_options.GameServer.StartTimeoutSeconds);
                if (match.LastStatus is null && (exited || tooLate))
                {
                    _log.LogWarning("Game {Match} never reported a status, giving it up", match.Id);
                    await FinishAsync(match, null);
                    listChanged = true;
                }
                continue;
            }

            match.LastStatus = status;
            if (status.Saves is { Count: > 0 } saves && await NoteSavesAsync(match, saves))
            {
                await _hub.Clients.All.MatchChanged(ToInfo(match));
                listChanged = true;
            }
            Sample(match, status);
            SampleServer(match, status);
            // The playback of a replay has its own course (Playbacks.cs).
            if (match.IsPlayback)
            {
                DateTime statusAt = remote?.StatusWrittenAt ?? match.StatusSeenAt(Now);
                bool quiet = !(nodeAway && !nodeGone) && Now - statusAt > TimeSpan.FromSeconds(_options.GameServer.StatusTimeoutSeconds);
                await TendPlaybackAsync(match, status, exited, quiet);
                continue;
            }
            MatchState state = status.State switch
            {
                "waiting" => MatchState.Starting,
                "running" => MatchState.Running,
                "paused" => MatchState.Paused,
                _ => match.State,
            };
            // People who all surrendered or lost against bots end the game: the bots would only play on, and the
            // server would end it once the people left and a grace after.
            bool peopleOut = match.HasBots && match.Players.Count > 0 && match.Players.All(p => IsOut(status, p.Slot));
            // TheSuperHackers @feature tedovichka 21/12/2026 The end of the game shows on before the results, as the original
            // game shows it, to the people who still watch it; one who left it, as by surrender, ends it for himself.
            if ((status.GameOver || peopleOut) && status.State is not ("finished" or "abandoned"))
            {
                match.EndSeenAt ??= Now;
                // The result is that of the end. One who leaves the game while its end shows, as his engine does once it has
                // shown, is defeated by the server for leaving: that is no surrender of a match already decided.
                match.EndStatus ??= status;
                if (EndShowsOn(match, status, match.EndSeenAt.Value, match.Players))
                    continue;
            }
            if (status.GameOver || status.State is "finished" or "abandoned")
            {
                await FinishAsync(match, match.EndStatus ?? status);
                listChanged = true;
                continue;
            }
            // They get their result now.
            if (peopleOut)
            {
                await FinishAsync(match, match.EndStatus ?? status);
                Stop(match.Process);
                listChanged = true;
                continue;
            }
            // One who is out while others play on gets his own ending now, not when the match ends.
            await TellOutAsync(match, status);
            // A server that crashed leaves its last status behind, one that hangs stops writing it. A node that is
            // gone stops reporting it.
            DateTime written = remote?.StatusWrittenAt ?? match.StatusSeenAt(Now);
            bool silent = !(nodeAway && !nodeGone) && Now - written > TimeSpan.FromSeconds(_options.GameServer.StatusTimeoutSeconds);
            if (exited || silent)
            {
                if (nodeGone)
                    _log.LogWarning("The node of game {Match} went away and did not come back within {Seconds} seconds", match.Id, grace);
                else if (exited)
                    _log.LogWarning("The server of game {Match} ended without an ending", match.Id);
                else
                {
                    _log.LogWarning("The server of game {Match} wrote no status for {Seconds} seconds, stopping it", match.Id, _options.GameServer.StatusTimeoutSeconds);
                    Stop(match.Process);
                }
                await FinishAsync(match, status, serverFailed: true);
                listChanged = true;
                continue;
            }
            if (state != match.State)
            {
                if (state == MatchState.Running && match.StartedAt is null)
                    match.StartedAt = Now;
                match.State = state;
                await MarkAsync(match.Id, state, match.StartedAt);
                await _hub.Clients.All.MatchChanged(ToInfo(match));
                listChanged = true;
            }
        }
        if (listChanged)
            await _hub.Clients.All.MatchesChanged(List());
        // Nodes that come and go, and games that start and end, change the room for new games. A client that read the lobby
        // between two looks, as a node went and another came, was told what the others were not: all are told again.
        ServerCapacity capacity;
        bool tell;
        lock (_lock)
        {
            capacity = CapacityUnderLock();
            tell = capacity != _capacity || _capacityToldOtherwise;
            _capacity = capacity;
            _capacityToldOtherwise = false;
        }
        if (tell)
            await _hub.Clients.All.ServersChanged(capacity);
    }

    private async Task MarkAsync(Guid matchId, MatchState state, DateTime? startedAt = null)
    {
        using IServiceScope scope = _scopes.CreateScope();
        LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
        MatchRecord? record = await db.Matches.FirstOrDefaultAsync(m => m.Id == matchId);
        if (record is null)
            return;
        record.State = state;
        record.StartedAt ??= startedAt;
        if (state is MatchState.Finished or MatchState.Abandoned or MatchState.Saved)
            record.EndedAt = Now;
        await db.SaveChangesAsync();
    }

    private static bool IsOut(GameStatus status, int slot) =>
        status.Slots.Any(s => s.Slot == slot && s.Defeated) || status.Players.Any(p => p.Slot == slot && p.Defeated);

    /// <summary>
    /// The end of the game, seen first at since, still shows to one of these people: one who is in the game and connected
    /// to it, and did not give the match up in the lobby, for EndShowSeconds, unless the room ends quickly.
    /// </summary>
    private bool EndShowsOn(ActiveMatch match, GameStatus status, DateTime since, IEnumerable<(Guid UserId, string Login, int Slot, string Token)> people) =>
        !match.QuickEnd && status.State == "running" && Now - since < TimeSpan.FromSeconds(_options.GameServer.EndShowSeconds)
        && people.Any(p => !match.Abandoned.Contains(p.UserId) && status.Slots.Any(s => s.Slot == p.Slot && s.Connected && s.InGame));

    /// <summary>The player is out of the match and the others play on: he got his own ending, the last status has him
    /// defeated or no longer in the game, or he gave the match up in the lobby. Under the lock.</summary>
    private static bool IsOutOf(ActiveMatch match, Guid userId, int slot) =>
        match.Out.Contains(userId) || match.Abandoned.Contains(userId)
        || (match.LastStatus is GameStatus status && (IsOut(status, slot)
            || (status.State is "running" or "paused" && status.Slots.Any(s => s.Slot == slot && !s.InGame && !s.Connected))));

    /// <summary>
    /// The ending of each person who surrendered or lost while others play on: DEFEAT with his own numbers, in a
    /// result of a match that still runs. The result of the whole match follows when it ends.
    /// </summary>
    private async Task TellOutAsync(ActiveMatch match, GameStatus status)
    {
        var slots = GameOptionsBuilder.ReadSlots(match.GameOptions).ToDictionary(s => s.Slot);
        foreach (var player in match.Players)
        {
            if (!IsOut(status, player.Slot) || match.Out.Contains(player.UserId))
                continue;
            if (!match.OutSeenAt.TryGetValue(player.UserId, out DateTime since))
                match.OutSeenAt[player.UserId] = since = Now;
            if (EndShowsOn(match, status, since, [player]) || !match.Out.Add(player.UserId))
                continue;
            slots.TryGetValue(player.Slot, out var entry);
            PlayerStats? stats = status.Players.FirstOrDefault(p => p.Slot == player.Slot)?.ToStats();
            var mine = new MatchPlayerResult(player.Login, false, 0, 0, stats, null, entry?.Army ?? Army.Random, entry?.Color ?? -1,
                TimelineOf(match, player.Slot, stats));
            _log.LogInformation("Player {Player} is out of game {Match}, which goes on", player.UserId, match.Id);
            var own = new MatchResult(match.Id, MatchState.Running, [mine], false, false, Game: match.Game);
            KeepResult(player.UserId, own);
            if (ClientOf(player.UserId) is ILobbyClient client)
                await client.MatchEnded(own);
        }
    }

    private async Task FinishAsync(ActiveMatch match, GameStatus? status, bool serverFailed = false)
    {
        if (match.IsPlayback)
        {
            await FinishPlaybackAsync(match, status, serverFailed);
            return;
        }
        lock (_lock)
            _active.Remove(match.Id);

        bool gameOver = status?.GameOver == true;
        // The slots of the status are those of people; bots, which win against people, are among its players only.
        var winners = gameOver
            ? status!.Slots.Where(s => s.Victorious).Select(s => s.Slot).Union(status.Players.Where(p => p.Victorious).Select(p => p.Slot)).ToHashSet()
            : new HashSet<int>();
        // One who went out, by surrender, defeat or leaving (the server blows his base up, a defeat), has lost, as the
        // DEFEAT he was shown said, also when his allies win after him: the engine marks the whole winning alliance
        // victorious, its defeated players too (VictoryConditions::markAllianceVictorious).
        if (status is not null)
        {
            foreach (var player in match.Players)
            {
                if (match.Out.Contains(player.UserId) || IsOut(status, player.Slot))
                    winners.Remove(player.Slot);
            }
        }
        // Against bots every ending counts, even when the bots won. Ratings move only between people, in a rated match.
        bool rated = !match.HasBots && match.Rated;
        // People who surrender or lose to bots end the game for themselves: the bots would only play on.
        bool peopleBeaten = !rated && status is not null && match.Players.All(p => status.Slots.Any(s => s.Slot == p.Slot && s.Defeated));
        // TheSuperHackers @feature tedovichka 21/12/2026 Every player agreed to save and exit: nobody won or lost, the rating
        // stays, and the match plays on from its save.
        bool saved = !serverFailed && !string.IsNullOrEmpty(status?.SavedExit);
        bool decided = !saved && !serverFailed && (gameOver || peopleBeaten) && (!rated || (winners.Count > 0 && winners.Count < match.Players.Count));
        MatchState final = saved ? MatchState.Saved : decided ? MatchState.Finished : MatchState.Abandoned;
        if (peopleBeaten && !gameOver)
            winners = status!.Players.Where(p => !p.Defeated).Select(p => p.Slot).ToHashSet();
        var slots = GameOptionsBuilder.ReadSlots(match.GameOptions).ToDictionary(s => s.Slot);
        PlayerStats? StatsOf(int slot) => status?.Players.FirstOrDefault(p => p.Slot == slot)?.ToStats();
        Army ArmyOf(int slot) => slots.TryGetValue(slot, out var entry) ? entry.Army : Army.Random;
        int ColorOf(int slot) => slots.TryGetValue(slot, out var entry) ? entry.Color : -1;

        var results = new List<MatchPlayerResult>();
        using (IServiceScope scope = _scopes.CreateScope())
        {
            LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
            MatchRecord? record = await db.Matches.Include(m => m.Players).FirstOrDefaultAsync(m => m.Id == match.Id);
            if (record is not null)
            {
                Dictionary<Guid, UserAccount> users = await db.Users.Where(u => record.Players.Select(p => p.UserId).Contains(u.Id)).ToDictionaryAsync(u => u.Id);
                int delta = 0;
                if (decided && rated)
                {
                    double winnerRating = record.Players.Where(p => winners.Contains(p.Slot)).Average(p => users[p.UserId].Rating);
                    double loserRating = record.Players.Where(p => !winners.Contains(p.Slot)).Average(p => users[p.UserId].Rating);
                    delta = Ratings.Delta(winnerRating, loserRating);
                }
                foreach (MatchPlayerRecord player in record.Players)
                {
                    UserAccount user = users[player.UserId];
                    player.RatingBefore = user.Rating;
                    if (saved)
                        player.Result = "saved";
                    else if (decided)
                    {
                        bool won = winners.Contains(player.Slot);
                        player.Result = won ? "won" : "lost";
                        if (rated)
                        {
                            user.Rating = Math.Max(Ratings.Floor, user.Rating + (won ? delta : -delta));
                            if (won)
                                user.Wins++;
                            else
                                user.Losses++;
                        }
                    }
                    player.RatingAfter = user.Rating;
                    results.Add(new MatchPlayerResult(player.Login, player.Result == "won", player.RatingBefore, player.RatingAfter,
                        StatsOf(player.Slot), null, ArmyOf(player.Slot), ColorOf(player.Slot), TimelineOf(match, player.Slot, StatsOf(player.Slot))));
                }
                record.State = final;
                record.EndedAt = Now;
                await db.SaveChangesAsync();
            }
            // The saves of a match that ended with a result go, with those of the matches it went on from; a game server that
            // went down keeps them, its autosave the way back, and Save and exit keeps the save of its end.
            await SavedGames.MatchEndedAsync(db, match.Id, serverFailed, saved);
        }

        foreach (var bot in slots.Values.Where(s => s.Bot is not null))
            results.Add(new MatchPlayerResult("", decided && winners.Contains(bot.Slot), 0, 0, StatsOf(bot.Slot), bot.Bot, bot.Army, bot.Color,
                TimelineOf(match, bot.Slot, StatsOf(bot.Slot))));

        _log.LogInformation("Game {Match} ended: {State}", match.Id, final);
        var result = new MatchResult(match.Id, final, results, rated, serverFailed, Game: match.Game);
        foreach (var player in match.Players)
        {
            // One who got his own ending when he went out gets no second one: the page showed him his, and he went on.
            // If he watches the rest, the end comes to him below as to any spectator.
            if (match.Out.Contains(player.UserId))
                continue;
            KeepResult(player.UserId, result);
            if (ClientOf(player.UserId) is ILobbyClient client)
                await client.MatchEnded(result);
        }
        foreach (Guid spectator in match.Spectators)
        {
            if (ClientOf(spectator) is ILobbyClient client)
                await client.MatchEnded(result with { Watched = true });
        }
        // The spectators see the rest of the broadcast, as late as the rest of the game.
        _relay.Close(match.Id);

        Release(match, serverFailed);
    }

    /// <summary>
    /// A finished server ends by itself once the players left. One that hangs is stopped. One that failed is stopped
    /// now, and the lobby does not keep it on its node: a node that comes back is told to forget it.
    /// </summary>
    private void Release(ActiveMatch match, bool serverFailed)
    {
        if (match.Process is IGameServerProcess process)
        {
            // A game server of this service keeps its port until it is gone, even one that failed and is being stopped.
            if (process is not NodeProcess && match.Node is null && match.Port > 0)
            {
                lock (_lock)
                    _endingHere[match.Id] = (match.Region.Id, match.Port, process);
            }
            if (serverFailed)
            {
                if (!process.HasExited)
                    Stop(process);
                return;
            }
            if (process is NodeProcess && match.Node is string node)
            {
                lock (_lock)
                    _ending[match.Id] = node;
            }
            _ = StopLaterAsync(match.Id, process);
        }
    }

    private async Task StopLaterAsync(Guid matchId, IGameServerProcess process)
    {
        await Task.Delay(TimeSpan.FromMinutes(2));
        Stop(process);
        lock (_lock)
        {
            _ending.Remove(matchId);
            _endingHere.Remove(matchId);
        }
    }

    private static void Stop(IGameServerProcess? process)
    {
        try
        {
            process?.Kill();
        }
        catch (InvalidOperationException)
        {
        }
    }
}

public sealed class MatchMonitor : BackgroundService
{
    private readonly MatchManager _matches;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<MatchMonitor> _log;

    public MatchMonitor(MatchManager matches, IHostApplicationLifetime lifetime, ILogger<MatchMonitor> log)
    {
        _matches = matches;
        _lifetime = lifetime;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The games are followed no more once this service stops, though the web server still lets its requests end:
        // the nodes went away with the stop, and their games would look silent and be ended before the service that
        // starts again picks them up.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _lifetime.ApplicationStopping);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                try
                {
                    await _matches.PollAsync();
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _log.LogError(exception, "Polling the games failed");
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }
}
