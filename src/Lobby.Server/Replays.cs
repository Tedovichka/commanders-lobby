using System.Buffers.Binary;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lobby.Contracts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

// The replays of the games. Every game on a node writes one, server.cfg.rep in the folder of its game: the orders of all
// players in the layout of a Zero Hour replay. When the node lets a game go it sends the replay to the lobby with the files
// beside it (ReplayUploader); the lobby keeps it by the id of its match (ReplayStore) and lists it for the site
// (ReplayEndpoints). Lobby.Server --upload-replays sends the replays of folders that games left before, the same way.

/// <summary>
/// What the header of a replay tells (RecorderClass::startLiveRecording of the engine). The game server writes the end and
/// the frames only as the game ends: a replay of a server that was stopped before has 0 there, and one cut early may lack
/// the rest of its header too, its options and its frames a second then empty and 0.
/// </summary>
/// <param name="DataChecksum">The checksum of the INI files of the game that played it, as 8 hex digits like GameEntry.DataChecksum;
/// "" where the header does not read that far.</param>
public sealed record ReplayHeader(long StartTime, long EndTime, uint Frames, int FramesPerSecond, string GameOptions, string DataChecksum = "")
{
    /// <summary>The bytes of a replay that hold its header, and more: its strings are short, its game options a few KB.</summary>
    public const int MaxBytes = 64 * 1024;

    private const int StartAt = 6;
    private const int EndAt = 10;
    private const int FramesAt = 14;
    /// <summary>The flags of a desync and of a game left early, then one for each slot.</summary>
    private const int FlagsAt = 18;
    /// <summary>The slots of the game server's build, and of the retail game's.</summary>
    private static readonly int[] SlotCounts = [40, 8];

    /// <summary>The game ended by itself, and the server wrote its end into the header.</summary>
    public bool Complete => EndTime != 0 && Frames != 0;

    /// <summary>The header at the start of a replay; null for bytes that are no replay.</summary>
    public static ReplayHeader? TryRead(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < FlagsAt || !bytes[..6].SequenceEqual("GENREP"u8))
            return null;
        long start = BinaryPrimitives.ReadInt32LittleEndian(bytes[StartAt..]);
        long end = BinaryPrimitives.ReadInt32LittleEndian(bytes[EndAt..]);
        uint frames = BinaryPrimitives.ReadUInt32LittleEndian(bytes[FramesAt..]);
        foreach (int slots in SlotCounts)
        {
            if (TryReadRest(bytes, FlagsAt + 2 + slots, out string options, out int framesPerSecond, out string checksum))
                return new ReplayHeader(start, end, frames, framesPerSecond, options, checksum);
        }
        return new ReplayHeader(start, end, frames, 0, "");
    }

    /// <summary>The header after the flags of the slots: the name of the replay, the time, the version, the game options and
    /// the frames a second of the logic. False where it does not read as one, or ends before it does.</summary>
    private static bool TryReadRest(ReadOnlySpan<byte> bytes, int at, out string options, out int framesPerSecond, out string checksum)
    {
        options = "";
        framesPerSecond = 0;
        checksum = "";
        // The name of the replay is never empty: the flags of the slots, all 0 or 1, do not read as one.
        if (!TryWide(bytes, ref at, out string name) || name.Length == 0 || name.Any(char.IsControl))
            return false;
        at += 16; // SYSTEMTIME
        if (!TryWide(bytes, ref at, out _) || !TryWide(bytes, ref at, out _))
            return false;
        at += 12; // the version number, and the CRCs of the exe and of the INI files
        if (at > bytes.Length)
            return false;
        uint iniCrc = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at - 4)..]);
        if (!TryAscii(bytes, ref at, out string gameOptions) || !gameOptions.Contains("M=", StringComparison.Ordinal) || !TryAscii(bytes, ref at, out _))
            return false;
        at += 12; // the difficulty, the game mode and the rank points
        if (at + 4 > bytes.Length)
            return false;
        options = gameOptions;
        framesPerSecond = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]));
        checksum = iniCrc.ToString("X8", CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>A string of UTF-16 characters that ends with a 0, of 256 characters at most.</summary>
    private static bool TryWide(ReadOnlySpan<byte> bytes, ref int at, out string text)
    {
        var chars = new StringBuilder();
        for (int i = at; i + 1 < bytes.Length && chars.Length <= 256; i += 2)
        {
            char c = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes[i..]);
            if (c == '\0')
            {
                at = i + 2;
                text = chars.ToString();
                return true;
            }
            chars.Append(c);
        }
        text = "";
        return false;
    }

    /// <summary>A string of bytes that ends with a 0.</summary>
    private static bool TryAscii(ReadOnlySpan<byte> bytes, ref int at, out string text)
    {
        int length = at < bytes.Length ? bytes[at..].IndexOf((byte)0) : -1;
        if (length < 0)
        {
            text = "";
            return false;
        }
        text = Encoding.Latin1.GetString(bytes.Slice(at, length));
        at += length + 1;
        return true;
    }
}

/// <summary>The files beside the replay of a game, which tell of it where its header does not.</summary>
/// <param name="Status">server.status.json of the game server, as it last wrote it; null without one.</param>
/// <param name="GameOptions">The game options of server.cfg; null without them.</param>
/// <param name="LogSeconds">How far the game got, in seconds of the game, by the last logic frame of server.cfg.log; 0 when it does not tell.</param>
/// <param name="Build">The build of the game server that played it, as the first line of its log names it; null when it does not.</param>
public sealed record ReplayExtras(string? Status, string? GameOptions, int LogSeconds, string? Build = null);

/// <summary>The replay of the folder of a game, of Size bytes, with the files beside it.</summary>
/// <param name="NotesPath">The notes beside the replay, which its playback needs (ReplayNotes of the engine); null without them.</param>
public sealed record ReplayFiles(string ReplayPath, long Size, ReplayExtras Extras, string? NotesPath = null);

/// <summary>The folder of a game of a game server: server.cfg, its replay, its status file and its log.</summary>
public static partial class ReplayFolder
{
    public const string ReplayFile = "server.cfg.rep";
    public const string NotesFile = "server.cfg.rep.notes";
    public const string KeysFolder = ReplayFile + ReplayKeys.FolderSuffix;
    public const string StatusFile = "server.status.json";
    public const string ConfigFile = "server.cfg";
    public const string LogFile = "server.cfg.log";

    /// <summary>The logic frames a second of the game servers that did not say theirs (MatchManager).</summary>
    public const int OlderServersLogicFramesPerSecond = 60;

    /// <summary>The replay of the folder; null where it has none, or an empty one.</summary>
    public static ReplayFiles? TryRead(string directory)
    {
        var replay = new FileInfo(Path.Combine(directory, ReplayFile));
        if (!replay.Exists || replay.Length == 0)
            return null;
        string? status = ReadText(Path.Combine(directory, StatusFile), 1 << 20);
        string? options = ReadText(Path.Combine(directory, ConfigFile), 1 << 20)?.Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .FirstOrDefault(line => line.StartsWith("gameOptions=", StringComparison.Ordinal))?["gameOptions=".Length..];
        string log = Path.Combine(directory, LogFile);
        var notes = new FileInfo(Path.Combine(directory, NotesFile));
        return new ReplayFiles(replay.FullName, replay.Length, new ReplayExtras(status, options, LogSeconds(log), LogBuild(log)),
            notes.Exists && notes.Length > 0 ? notes.FullName : null);
    }

    /// <summary>
    /// A game whose server still writes its status: its replay is not done yet. A game over, or a status of the last
    /// minutes that its server stopped writing, is done.
    /// </summary>
    public static bool StillRunning(string directory, TimeSpan statusTimeout)
    {
        string path = Path.Combine(directory, StatusFile);
        GameStatus? status = GameStatus.ReadSettled(path, out DateTime? written);
        return written is not null && DateTime.UtcNow - written <= statusTimeout
            && status is { GameOver: false } && status.State is not ("finished" or "abandoned");
    }

    [GeneratedRegex(@"the game logic steps (\d+) frames a second")]
    private static partial Regex StepsLine();

    [GeneratedRegex(@"logic frame (\d+), \d+ of \d+ players connected")]
    private static partial Regex FrameLine();

    [GeneratedRegex(@"\bbuild ([0-9a-f]{7,40})\b")]
    private static partial Regex BuildLine();

    /// <summary>The build of the game server of a log, as its first line names it; null when it does not.</summary>
    public static string? LogBuild(string log)
    {
        try
        {
            if (!File.Exists(log))
                return null;
            using var file = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            string first = ReadAt(file, 0, 1024).Split('\n')[0];
            Match build = BuildLine().Match(first);
            return build.Success ? build.Groups[1].Value : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The build that notes name (their line "build &lt;commit&gt;"); null when they name none.</summary>
    public static string? NotesBuild(string notes)
    {
        foreach (string line in notes.Split('\n').Take(16))
        {
            string text = line.TrimEnd('\r');
            if (text.StartsWith("build ", StringComparison.Ordinal) && text.Length > 6)
                return text[6..].Trim();
        }
        return null;
    }

    /// <summary>How far the game of a log got: its last report of a logic frame, by the frames a second it said at its start.</summary>
    public static int LogSeconds(string log)
    {
        try
        {
            if (!File.Exists(log))
                return 0;
            using var file = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            string head = ReadAt(file, 0, 64 * 1024);
            string tail = ReadAt(file, Math.Max(0, file.Length - 256 * 1024), 256 * 1024);
            Match? last = FrameLine().Matches(tail).LastOrDefault();
            if (last is null || !long.TryParse(last.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long frame))
                return 0;
            Match steps = StepsLine().Match(head);
            int rate = steps.Success && int.TryParse(steps.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int r) && r > 0
                ? r : OlderServersLogicFramesPerSecond;
            return (int)Math.Min(int.MaxValue, frame / rate);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static string ReadAt(FileStream file, long offset, int count)
    {
        file.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[(int)Math.Min(count, Math.Max(0, file.Length - offset))];
        int read = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    private static string? ReadText(string path, int maxBytes)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > maxBytes)
                return null;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            return reader.ReadToEnd();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>The form in which a node sends the replay of a game to its lobby (NodeRoutes.Replay).</summary>
public static class ReplayUpload
{
    public const string FileField = "replay";
    public const string StatusField = "status";
    public const string OptionsField = "options";
    public const string LogSecondsField = "logSeconds";
    public const string NotesField = "notes";
    public const string BuildField = "build";
}

/// <summary>The lobby's answer to a replay a node sent: it keeps this one, or the one it had, which was as good.</summary>
public sealed record ReplayReceipt(bool Stored);

/// <summary>What the lobby keeps of a replay, from the match of the lobby where it has one, else from the replay and the files beside it.</summary>
public static class ReplayRecords
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <param name="options">The game options of the game: of its match, of the header of the replay, or of its server.cfg.</param>
    /// <param name="match">The match of the lobby, with its players; null for a game it has no match of.</param>
    /// <param name="accounts">The accounts of the people of a game without a match, by their logins in lower case.</param>
    /// <param name="mapOf">The map of the lobby at a path of the game options, as maps/alpine assault.</param>
    /// <param name="notesBuild">The build that the notes of the replay name; null without notes.</param>
    public static ReplayRecord Build(Guid matchId, ReplayHeader header, ReplayExtras extras, string options, MatchRecord? match,
        IReadOnlyDictionary<string, Guid> accounts, Func<string, GameMap?> mapOf, long size, DateTime now, string? notesBuild = null)
    {
        GameStatus? status = extras.Status is { Length: > 0 } text ? GameStatus.TryParse(text) : null;
        var players = new List<ReplayPlayer>();
        var people = new List<Guid>();
        foreach (GameOptionsBuilder.SlotEntry slot in GameOptionsBuilder.ReadSlots(options))
        {
            MatchPlayerRecord? person = slot.Bot is null ? match?.Players.FirstOrDefault(p => p.Slot == slot.Slot) : null;
            Guid account = person?.UserId
                ?? (slot.Bot is null && accounts.TryGetValue(slot.Name.ToLowerInvariant(), out Guid id) ? id : Guid.Empty);
            if (account != Guid.Empty && !people.Contains(account))
                people.Add(account);
            string result = person?.Result is { Length: > 0 } decided ? decided : ResultOf(status, slot.Slot);
            players.Add(new ReplayPlayer(person?.Login ?? slot.Name, slot.Bot, slot.Army, slot.Color, slot.Team, result));
        }
        string path = MapPathOf(options);
        GameMap? map = path.Length > 0 ? mapOf(path) : null;
        DateTime playedAt = match?.StartedAt ?? match?.CreatedAt
            ?? (header.StartTime > 0 ? DateTimeOffset.FromUnixTimeSeconds(header.StartTime).UtcDateTime : now);
        return new ReplayRecord
        {
            MatchId = matchId,
            PlayedAt = DateTime.SpecifyKind(playedAt, DateTimeKind.Utc),
            Seconds = SecondsOf(header, status, extras, match),
            Complete = header.Complete,
            MapId = match?.MapId is { Length: > 0 } mapId ? mapId : map?.Id ?? "",
            MapName = match?.MapName is { Length: > 0 } mapName ? mapName : map?.Name ?? MapFolderOf(path),
            Game = match?.Game is { Length: > 0 } game ? game : GameIds.Default,
            PlayerCount = players.Count,
            Players = JsonSerializer.Serialize(players, Json),
            Accounts = people.Count > 0 ? " " + string.Join(' ', people.Select(p => p.ToString("N"))) + " " : "",
            Size = size,
            StoredAt = DateTime.SpecifyKind(now, DateTimeKind.Utc),
            // What it played on, which its playback needs: the build of its match, else the one its log or notes name.
            Build = match?.Build is { Length: > 0 } build ? build : extras.Build is { Length: > 0 } logged ? logged : notesBuild ?? "",
            DataChecksum = header.DataChecksum.Length > 0 ? header.DataChecksum : match?.DataChecksum ?? "",
            EnginePath = match?.EnginePath ?? "",
            GameIndex = match?.GameIndex ?? "",
            GameVersion = match?.GameVersion ?? "",
        };
    }

    /// <summary>
    /// The length of the game in seconds of the game: the frames of the header, which a cut replay has not; the last logic
    /// frame of the status, else of the log; the time between the start and the end of its match; else 0.
    /// </summary>
    public static int SecondsOf(ReplayHeader header, GameStatus? status, ReplayExtras extras, MatchRecord? match)
    {
        int rate = header.FramesPerSecond > 0 ? header.FramesPerSecond
            : status is { LogicFramesPerSecond: > 0 } said ? said.LogicFramesPerSecond : ReplayFolder.OlderServersLogicFramesPerSecond;
        if (header.Frames > 0)
            return (int)(header.Frames / (uint)rate);
        if (status is { LogicFrame: > 0 } last)
            return (int)Math.Min(int.MaxValue, last.LogicFrame / (last.LogicFramesPerSecond > 0 ? last.LogicFramesPerSecond : rate));
        if (extras.LogSeconds > 0)
            return extras.LogSeconds;
        if (match?.StartedAt is DateTime started && match.EndedAt is DateTime ended && ended > started)
            return (int)Math.Min(int.MaxValue, (ended - started).TotalSeconds);
        return 0;
    }

    /// <summary>"won" or "lost" as the last status had the slot, else "".</summary>
    private static string ResultOf(GameStatus? status, int slot)
    {
        if (status is null)
            return "";
        bool won = status.Slots.Any(s => s.Slot == slot && s.Victorious) || status.Players.Any(p => p.Slot == slot && p.Victorious);
        bool lost = status.Slots.Any(s => s.Slot == slot && s.Defeated) || status.Players.Any(p => p.Slot == slot && p.Defeated);
        return won && !lost ? "won" : lost ? "lost" : "";
    }

    /// <summary>The map of the game options, M= with two hex digits before its path, as GameOptionsBuilder writes it; "" for none.</summary>
    public static string MapPathOf(string options)
    {
        string? entry = options.Split(';').FirstOrDefault(e => e.StartsWith("M=", StringComparison.Ordinal));
        return entry is { Length: > 4 } ? entry[4..] : "";
    }

    /// <summary>The folder of a map's path, its name where the lobby does not know the map.</summary>
    private static string MapFolderOf(string path)
    {
        string trimmed = path.TrimEnd('/', '\\');
        int slash = trimmed.LastIndexOfAny(['/', '\\']);
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    /// <summary>The players of a replay as its record keeps them; none where the record has them broken.</summary>
    public static List<ReplayPlayer> PlayersOf(string players)
    {
        try
        {
            return JsonSerializer.Deserialize<List<ReplayPlayer>>(players, Json) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public static ReplayInfo ToInfo(ReplayRecord record, bool canWatch = false)
    {
        List<ReplayPlayer> players = PlayersOf(record.Players);
        return new ReplayInfo(record.MatchId, new DateTimeOffset(DateTime.SpecifyKind(record.PlayedAt, DateTimeKind.Utc)), record.Seconds,
            record.MapId, record.MapName, record.Game, players, record.Complete, record.Size, canWatch);
    }
}

/// <summary>
/// The replays the lobby keeps: &lt;id of the match in its N form&gt;.rep in ReplayOptions.Directory, and a ReplayRecord of each
/// in the database. A replay that comes again for a game, as from the command after the node sent it, takes the place of
/// the one there only when it is better: complete where that one was cut, else larger.
/// </summary>
public sealed class ReplayStore
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly IServiceScopeFactory _scopes;
    private readonly Dictionary<string, GameMap> _maps;
    private readonly TimeProvider _time;
    private readonly ILogger<ReplayStore> _log;
    private readonly IOptions<LobbyOptions> _options;
    private sealed record HiddenPattern(string Pattern, Regex? Regex);
    private volatile HiddenPattern _hidden = new("", null);

    public ReplayStore(IOptions<LobbyOptions> options, IServiceScopeFactory scopes, Catalog catalog, TimeProvider time, ILogger<ReplayStore> log)
    {
        Folder = Path.GetFullPath(options.Value.Replays.Directory);
        MaxBytes = options.Value.Replays.MaxBytes;
        _scopes = scopes;
        _time = time;
        _log = log;
        _maps = new Dictionary<string, GameMap>(StringComparer.OrdinalIgnoreCase);
        foreach (GameMap map in catalog.Maps)
            _maps.TryAdd(map.Path, map);
        _options = options;
    }

    /// <summary>The expression of ReplayOptions.HiddenLogins; null for none, or one that is no regular expression.</summary>
    private Regex? HiddenLogins()
    {
        string pattern = _options.Value.Replays.HiddenLogins;
        HiddenPattern hidden = _hidden;
        if (hidden.Pattern == pattern)
            return hidden.Regex;
        Regex? regex = null;
        if (pattern.Length > 0)
        {
            try
            {
                regex = new Regex("^(?:" + pattern + ")$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException exception)
            {
                _log.LogError("Replays:HiddenLogins is no regular expression, every replay is kept: {Error}", exception.Message);
            }
        }
        _hidden = new HiddenPattern(pattern, regex);
        return regex;
    }

    /// <summary>
    /// Whether the people of a replay, its players that are no bots, are all of the logins of ReplayOptions.HiddenLogins. A
    /// replay of bots alone is not.
    /// </summary>
    public bool IsHidden(IReadOnlyCollection<ReplayPlayer> players)
    {
        Regex? hidden = HiddenLogins();
        if (hidden is null)
            return false;
        int people = 0;
        foreach (ReplayPlayer player in players)
        {
            if (player.Bot is not null)
                continue;
            ++people;
            try
            {
                if (!hidden.IsMatch(player.Name))
                    return false;
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
        return people > 0;
    }

    private bool IsHidden(string players) => HiddenLogins() is not null && IsHidden(ReplayRecords.PlayersOf(players));

    public string Folder { get; }

    public long MaxBytes { get; }

    private string PathOf(Guid matchId) => Path.Combine(Folder, matchId.ToString("N") + ".rep");

    /// <summary>The notes beside a replay, which its playback needs.</summary>
    public string NotesPathOf(Guid matchId) => Path.Combine(Folder, matchId.ToString("N") + ".notes");

    /// <summary>The most the notes of a replay take: a line for each frame where the time stopped the path searches.</summary>
    public const long MaxNotesBytes = 16 << 20;

    public bool HasNotes(Guid matchId) => File.Exists(NotesPathOf(matchId));

    /// <summary>The folder of the keys beside a replay (ReplayKeys).</summary>
    public string KeyFolderOf(Guid matchId) => Path.Combine(Folder, matchId.ToString("N") + ReplayKeys.FolderSuffix);

    /// <summary>The names of the keys of a replay; null for a replay this lobby does not keep, or keeps no keys of.</summary>
    public IReadOnlyList<string>? KeysOf(Guid matchId) =>
        _options.Value.Replays.KeysMaxBytes > 0 && File.Exists(PathOf(matchId)) ? ReplayKeys.NamesIn(KeyFolderOf(matchId)) : null;

    /// <summary>The file of a key of a replay; null when it has none of the name.</summary>
    public string? KeyPathOf(Guid matchId, string name)
    {
        string path = Path.Combine(KeyFolderOf(matchId), name);
        return ReplayKeys.IsName(name) && File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Keeps a key of a replay that the lobby keeps. False for another one. Throws InvalidDataException for a name that is
    /// none of a key, for an empty or a too large one, and for one too many.
    /// </summary>
    public async Task<bool> SaveKeyAsync(Guid matchId, string name, Stream key, CancellationToken cancel)
    {
        if (!ReplayKeys.IsName(name))
            throw new InvalidDataException("That is no name of a key.");
        if (KeysOf(matchId) is not IReadOnlyList<string> there)
            return false;
        if (there.Count >= ReplayKeys.MaxKeys && !there.Contains(name))
            throw new InvalidDataException($"A replay has {ReplayKeys.MaxKeys} keys at most.");
        string folder = KeyFolderOf(matchId);
        if (there.Count == 0)
            PruneKeys(matchId);
        Directory.CreateDirectory(folder);
        string part = Path.Combine(folder, $"{name}.{Guid.NewGuid():N}.part");
        try
        {
            await using (var target = new FileStream(part, FileMode.CreateNew, FileAccess.Write))
            {
                await key.CopyToAsync(target, cancel);
                if (target.Length is 0 or > ReplayKeys.MaxKeyBytes)
                    throw new InvalidDataException($"A key has 1 to {ReplayKeys.MaxKeyBytes} bytes.");
            }
            File.Move(part, Path.Combine(folder, name), overwrite: true);
            return true;
        }
        finally
        {
            File.Delete(part);
        }
    }

    /// <summary>Makes room for the keys of a replay: those of the oldest replays go while all take more than KeysMaxBytes.</summary>
    private void PruneKeys(Guid coming)
    {
        try
        {
            var folders = new DirectoryInfo(Folder).EnumerateDirectories("*" + ReplayKeys.FolderSuffix)
                .Where(d => Guid.TryParseExact(Path.GetFileNameWithoutExtension(d.Name), "N", out Guid id) && id != coming)
                .Select(d => (d.FullName, Time: d.LastWriteTimeUtc, Bytes: d.EnumerateFiles().Sum(f => f.Length)))
                .OrderBy(d => d.Time).ToList();
            long bytes = folders.Sum(f => f.Bytes);
            foreach (var folder in folders)
            {
                if (bytes <= _options.Value.Replays.KeysMaxBytes)
                    break;
                ReplayKeys.Drop(folder.FullName);
                bytes -= folder.Bytes;
                _log.LogInformation("The keys of the replay {Replay} went, to make room: {Bytes} bytes", Path.GetFileNameWithoutExtension(folder.FullName), folder.Bytes);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning("Could not make room for the keys of the replays: {Error}", exception.Message);
        }
    }

    /// <summary>
    /// Keeps the replay of a game, with its notes, unless the one it has is as good. Throws InvalidDataException for bytes that
    /// are no replay, or more than MaxBytes, or notes of more than MaxNotesBytes.
    /// </summary>
    public async Task<bool> SaveAsync(Guid matchId, Stream replay, ReplayExtras extras, CancellationToken cancel, Stream? notes = null)
    {
        Directory.CreateDirectory(Folder);
        string part = Path.Combine(Folder, $"{matchId:N}.{Guid.NewGuid():N}.part");
        try
        {
            long size;
            byte[] head = new byte[ReplayHeader.MaxBytes];
            int headLength;
            await using (var target = new FileStream(part, FileMode.CreateNew, FileAccess.Write))
            {
                await replay.CopyToAsync(target, cancel);
                size = target.Length;
            }
            if (size == 0 || size > MaxBytes)
                throw new InvalidDataException($"A replay has 1 to {MaxBytes} bytes.");
            await using (var written = new FileStream(part, FileMode.Open, FileAccess.Read))
                headLength = await written.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancel);
            ReplayHeader header = ReplayHeader.TryRead(head.AsSpan(0, headLength)) ?? throw new InvalidDataException("That is no replay.");
            string? notesText = null;
            if (notes is not null)
            {
                using var copy = new MemoryStream();
                byte[] buffer = new byte[64 * 1024];
                int read;
                while ((read = await notes.ReadAsync(buffer, cancel)) > 0)
                {
                    if (copy.Length + read > MaxNotesBytes)
                        throw new InvalidDataException($"The notes of a replay have {MaxNotesBytes} bytes at most.");
                    copy.Write(buffer, 0, read);
                }
                notesText = copy.Length > 0 ? Encoding.UTF8.GetString(copy.GetBuffer(), 0, (int)copy.Length) : null;
            }

            using IServiceScope scope = _scopes.CreateScope();
            LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
            MatchRecord? match = await db.Matches.AsNoTracking().Include(m => m.Players).FirstOrDefaultAsync(m => m.Id == matchId, cancel);
            string options = match?.GameOptions is { Length: > 0 } own ? own
                : header.GameOptions.Length > 0 ? header.GameOptions : extras.GameOptions ?? "";
            var accounts = new Dictionary<string, Guid>();
            if (match is null)
            {
                List<string> logins = GameOptionsBuilder.ReadSlots(options).Where(s => s.Bot is null && s.Name.Length > 0)
                    .Select(s => s.Name.ToLowerInvariant()).Distinct().ToList();
                if (logins.Count > 0)
                    accounts = await db.Users.AsNoTracking().Where(u => logins.Contains(u.LoginKey)).ToDictionaryAsync(u => u.LoginKey, u => u.Id, cancel);
            }
            ReplayRecord record = ReplayRecords.Build(matchId, header, extras, options, match, accounts,
                path => _maps.GetValueOrDefault(path), size, _time.GetUtcNow().UtcDateTime, notesText is null ? null : ReplayFolder.NotesBuild(notesText));
            if (IsHidden(record.Players))
            {
                _log.LogInformation("Replay of game {Match} not kept: all its people are of Replays:HiddenLogins", matchId);
                return false;
            }

            await _lock.WaitAsync(cancel);
            try
            {
                ReplayRecord? old = await db.Replays.FirstOrDefaultAsync(r => r.MatchId == matchId, cancel);
                if (old is not null && File.Exists(PathOf(matchId)) && !Better(record, old))
                    return false;
                File.Move(part, PathOf(matchId), overwrite: true);
                // The notes are those of this replay, or none: those of the one before do not fit it.
                if (notesText is not null)
                    await File.WriteAllTextAsync(NotesPathOf(matchId), notesText, CancellationToken.None);
                else
                    File.Delete(NotesPathOf(matchId));
                if (old is null)
                    db.Replays.Add(record);
                else
                    db.Entry(old).CurrentValues.SetValues(record);
                await db.SaveChangesAsync(CancellationToken.None);
            }
            finally
            {
                _lock.Release();
            }
            _log.LogInformation("Replay of game {Match}: {Size} bytes, {Seconds} s on {Map}, {Players} players, {Kind}, build {Build}, {Notes}", matchId, size,
                record.Seconds, record.MapName, record.PlayerCount, record.Complete ? "complete" : "cut", record.Build.Length > 0 ? record.Build : "unknown",
                notesText is null ? "no notes" : "with notes");
            return true;
        }
        finally
        {
            try
            {
                File.Delete(part);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("Could not remove {File}: {Error}", part, exception.Message);
            }
        }
    }

    /// <summary>A complete replay is better than a cut one; of two alike the larger, which got further.</summary>
    private static bool Better(ReplayRecord now, ReplayRecord before) =>
        now.Complete != before.Complete ? now.Complete : now.Size > before.Size;

    /// <summary>The builds of the replays with notes, played since then or all of them: those a playback may need.</summary>
    public async Task<IReadOnlyList<string>> BuildsAsync(DateTime? since, CancellationToken cancel)
    {
        using IServiceScope scope = _scopes.CreateScope();
        LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
        IQueryable<ReplayRecord> query = db.Replays.AsNoTracking().Where(r => r.Build != "");
        if (since is DateTime from)
            query = query.Where(r => r.PlayedAt >= from);
        var rows = await query.Select(r => new { r.MatchId, r.Build }).ToListAsync(cancel);
        return rows.Where(r => HasNotes(r.MatchId)).Select(r => r.Build.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>The replay of a game and its file; null for a game without one.</summary>
    public async Task<(ReplayRecord Record, string Path)?> FindAsync(Guid matchId, CancellationToken cancel)
    {
        using IServiceScope scope = _scopes.CreateScope();
        LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
        ReplayRecord? record = await db.Replays.AsNoTracking().FirstOrDefaultAsync(r => r.MatchId == matchId, cancel);
        string path = PathOf(matchId);
        return record is not null && File.Exists(path) ? (record, path) : null;
    }

    /// <summary>A page of the replays in an order of ReplaySort, the newest first among those alike; only those of an account when mine is given.</summary>
    /// <param name="canWatch">Whether a replay can be watched now (MatchManager.CanPlay); none can without it. With it, only those
    /// that can are listed, unless ReplayOptions.ListAll.</param>
    public async Task<ReplayPage> ListAsync(string sort, bool ascending, int offset, int limit, Guid? mine, CancellationToken cancel,
        Func<ReplayRecord, bool>? canWatch = null)
    {
        using IServiceScope scope = _scopes.CreateScope();
        LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
        IQueryable<ReplayRecord> query = db.Replays.AsNoTracking();
        if (HiddenLogins() is not null)
        {
            // Those kept before the logins were hidden. The pattern is no SQL: the players of every replay are read here.
            var people = await query.Select(r => new { r.MatchId, r.Players }).ToListAsync(cancel);
            List<Guid> hidden = people.Where(r => IsHidden(r.Players))
                .Select(r => r.MatchId).ToList();
            if (hidden.Count > 0)
                query = query.Where(r => !hidden.Contains(r.MatchId));
        }
        if (mine is Guid account)
        {
            string key = " " + account.ToString("N") + " ";
            query = query.Where(r => r.Accounts.Contains(key));
        }
        if (canWatch is not null && !_options.Value.Replays.ListAll)
        {
            // Only the replays that WATCH plays now: those of a build that no game server plays, or without notes, are not
            // listed. That is no SQL either: the nodes and the notes are read here.
            List<ReplayRecord> all = await query.ToListAsync(cancel);
            List<Guid> watchable = all.Where(r => HasNotes(r.MatchId) && canWatch(r)).Select(r => r.MatchId).ToList();
            query = query.Where(r => watchable.Contains(r.MatchId));
        }
        int total = await query.CountAsync(cancel);
        IOrderedQueryable<ReplayRecord> ordered = (sort, ascending) switch
        {
            (ReplaySort.Length, true) => query.OrderBy(r => r.Seconds),
            (ReplaySort.Length, false) => query.OrderByDescending(r => r.Seconds),
            (ReplaySort.Map, true) => query.OrderBy(r => r.MapName.ToLower()),
            (ReplaySort.Map, false) => query.OrderByDescending(r => r.MapName.ToLower()),
            (ReplaySort.Players, true) => query.OrderBy(r => r.PlayerCount),
            (ReplaySort.Players, false) => query.OrderByDescending(r => r.PlayerCount),
            (_, true) => query.OrderBy(r => r.PlayedAt),
            _ => query.OrderByDescending(r => r.PlayedAt),
        };
        if (sort is ReplaySort.Length or ReplaySort.Map or ReplaySort.Players)
            ordered = ordered.ThenByDescending(r => r.PlayedAt);
        List<ReplayRecord> rows = await ordered.ThenBy(r => r.MatchId).Skip(offset).Take(limit).ToListAsync(cancel);
        return new ReplayPage(rows.Select(r => ReplayRecords.ToInfo(r, canWatch is not null && HasNotes(r.MatchId) && canWatch(r))).ToList(), total);
    }
}

/// <summary>The replays for the site: their list, the download of one, and the replays that the nodes send.</summary>
public static class ReplayEndpoints
{
    // The form around the replay: its boundaries, the status file and the game options.
    private const long FormBytes = 2 << 20;

    public static void MapReplays(this WebApplication app)
    {
        app.MapGet(LobbyRoutes.Replays, ListAsync);
        app.MapGet(LobbyRoutes.ReplayFile, DownloadAsync);
        // Under /node, which only nodes with a key of the lobby reach (NodeKeys): what they send, and what they play.
        app.MapPost(NodeRoutes.Replay, ReceiveAsync);
        app.MapGet(NodeRoutes.Replay, async (Guid matchId, ReplayStore store, HttpContext context) =>
            await store.FindAsync(matchId, context.RequestAborted) is (_, string path) ? Results.File(path, "application/octet-stream") : Results.NotFound());
        app.MapGet(NodeRoutes.ReplayNotes, (Guid matchId, ReplayStore store) =>
            store.HasNotes(matchId) ? Results.File(store.NotesPathOf(matchId), "text/plain") : Results.NotFound());
        app.MapGet(NodeRoutes.ReplayKeys, (Guid matchId, ReplayStore store) =>
            store.KeysOf(matchId) is IReadOnlyList<string> names ? Results.Ok(names) : Results.StatusCode(StatusCodes.Status410Gone));
        app.MapGet(NodeRoutes.ReplayKey, (Guid matchId, string name, ReplayStore store) =>
            store.KeyPathOf(matchId, name) is string path ? Results.File(path, "application/octet-stream") : Results.NotFound());
        app.MapPost(NodeRoutes.ReplayKey, ReceiveKeyAsync);
        app.MapGet(NodeRoutes.ReplayBuilds, async (MatchManager matches, HttpContext context) =>
            Results.Text(string.Concat((await matches.ReplayBuildsAsync(context.RequestAborted)).Select(b => b + "\n")), "text/plain"));
    }

    private static IResult Error(int status, string code, string message) => Results.Json(new ErrorResponse(code, message), statusCode: status);

    private static async Task<IResult> ListAsync(HttpContext context, ReplayStore store, MatchManager matches, string? sort, string? order, int? offset,
        int? limit, string? mine)
    {
        Guid? account = null;
        if (mine is "true" or "1")
        {
            if (context.User.Identity?.IsAuthenticated != true)
                return Error(StatusCodes.Status401Unauthorized, "unauthorized", "Sign in to see your own replays.");
            account = context.User.UserId();
        }
        string by = sort is not null && ReplaySort.All.Contains(sort) ? sort : ReplaySort.Date;
        // The maps from A, the rest the newest, the longest and the most first.
        bool ascending = order switch
        {
            "asc" => true,
            "desc" => false,
            _ => by == ReplaySort.Map,
        };
        int take = Math.Clamp(limit ?? ReplaySort.DefaultLimit, 1, ReplaySort.MaxLimit);
        return Results.Ok(await store.ListAsync(by, ascending, Math.Max(0, offset ?? 0), take, account, context.RequestAborted, matches.CanPlay));
    }

    private static async Task<IResult> DownloadAsync(Guid matchId, ReplayStore store, HttpContext context)
    {
        if (await store.FindAsync(matchId, context.RequestAborted) is not (ReplayRecord record, string path))
            return Results.NotFound();
        return Results.File(path, "application/octet-stream", FileNameOf(record));
    }

    /// <summary>The name a replay is saved under: the date and the time of its game, and its map.</summary>
    public static string FileNameOf(ReplayRecord record)
    {
        string map = new(record.MapName.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray());
        string name = string.Create(CultureInfo.InvariantCulture, $"{record.PlayedAt:yyyy-MM-dd HH-mm}") + (map.Trim().Length > 0 ? " " + map.Trim() : "");
        return name + ".rep";
    }

    private static async Task<IResult> ReceiveKeyAsync(Guid matchId, string name, HttpContext context, ReplayStore store)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = ReplayKeys.MaxKeyBytes;
        try
        {
            return await store.SaveKeyAsync(matchId, name, context.Request.Body, context.RequestAborted)
                ? Results.NoContent() : Results.StatusCode(StatusCodes.Status410Gone);
        }
        catch (InvalidDataException exception)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_key", exception.Message);
        }
        catch (BadHttpRequestException exception)
        {
            return Error(exception.StatusCode, "invalid_key", "The key is too large, or did not come whole.");
        }
    }

    private static async Task<IResult> ReceiveAsync(Guid matchId, HttpContext context, ReplayStore store)
    {
        // A larger body ends while it comes, not after it filled the disk of the lobby.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = store.MaxBytes + FormBytes;
        if (context.Request.ContentLength > store.MaxBytes + FormBytes)
            return Error(StatusCodes.Status413PayloadTooLarge, "replay_too_large", "The replay is too large.");
        if (!context.Request.HasFormContentType)
            return Error(StatusCodes.Status400BadRequest, "invalid_replay", "A replay comes in a form.");
        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(context.RequestAborted);
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, "replay_too_large", "The replay is too large.");
        }
        catch (Exception exception) when (exception is BadHttpRequestException or InvalidDataException or IOException)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_replay", "A replay comes in a form.");
        }
        IFormFile? file = form.Files.GetFile(ReplayUpload.FileField);
        if (file is null || file.Length == 0)
            return Error(StatusCodes.Status400BadRequest, "invalid_replay", "The form has no replay.");
        if (file.Length > store.MaxBytes)
            return Error(StatusCodes.Status413PayloadTooLarge, "replay_too_large", "The replay is too large.");
        int.TryParse(form[ReplayUpload.LogSecondsField].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out int logSeconds);
        string status = form[ReplayUpload.StatusField].ToString();
        string options = form[ReplayUpload.OptionsField].ToString();
        string build = form[ReplayUpload.BuildField].ToString();
        var extras = new ReplayExtras(status.Length > 0 ? status : null, options.Length > 0 ? options : null, Math.Max(0, logSeconds),
            build.Length is > 0 and <= 40 && build.All(char.IsAsciiHexDigit) ? build.ToLowerInvariant() : null);
        IFormFile? notes = form.Files.GetFile(ReplayUpload.NotesField);
        if (notes is not null && notes.Length > ReplayStore.MaxNotesBytes)
            return Error(StatusCodes.Status413PayloadTooLarge, "replay_too_large", "The notes of the replay are too large.");
        try
        {
            await using Stream stream = file.OpenReadStream();
            await using Stream? notesStream = notes is { Length: > 0 } ? notes.OpenReadStream() : null;
            return Results.Ok(new ReplayReceipt(await store.SaveAsync(matchId, stream, extras, context.RequestAborted, notesStream)));
        }
        catch (InvalidDataException exception)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_replay", exception.Message);
        }
    }
}

/// <summary>
/// Sends the replay of the folder of a game to the lobby, with the node key: a node for each game that it lets go
/// (NodeAgent.Forget), and Lobby.Server --upload-replays for the folders of games of before.
/// </summary>
public static class ReplayUploader
{
    public const string Switch = "--upload-replays";

    public enum Outcome
    {
        /// <summary>The lobby keeps this replay.</summary>
        Stored,
        /// <summary>The lobby had one as good.</summary>
        Kept,
        /// <summary>The lobby does not take it, and will not: a lobby of before the replays, or bytes that are no replay.</summary>
        Refused,
        /// <summary>It did not get there; another try may.</summary>
        Failed,
    }

    /// <summary>The waits of a node before each try to send a replay.</summary>
    public static readonly IReadOnlyList<TimeSpan> Tries =
        [TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30)];

    public static async Task<Outcome> UploadAsync(HttpClient http, Uri lobby, string key, Guid matchId, ReplayFiles files, CancellationToken stop)
    {
        byte[] bytes;
        try
        {
            // The bytes as they are now: a replay that its game server still closes may grow while it goes.
            await using var file = new FileStream(files.ReplayPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length == 0 || file.Length > int.MaxValue)
                return Outcome.Refused;
            bytes = new byte[file.Length];
            int read = await file.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, stop);
            if (read < bytes.Length)
                Array.Resize(ref bytes, read);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Outcome.Failed;
        }
        using var form = new MultipartFormDataContent();
        var replay = new ByteArrayContent(bytes);
        replay.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        form.Add(replay, ReplayUpload.FileField, ReplayFolder.ReplayFile);
        if (files.Extras.Status is string status)
            form.Add(new StringContent(status), ReplayUpload.StatusField);
        if (files.Extras.GameOptions is string options)
            form.Add(new StringContent(options), ReplayUpload.OptionsField);
        if (files.Extras.LogSeconds > 0)
            form.Add(new StringContent(files.Extras.LogSeconds.ToString(CultureInfo.InvariantCulture)), ReplayUpload.LogSecondsField);
        if (files.Extras.Build is string build)
            form.Add(new StringContent(build), ReplayUpload.BuildField);
        if (files.NotesPath is string notesPath)
        {
            try
            {
                var notes = new ByteArrayContent(await File.ReadAllBytesAsync(notesPath, stop));
                notes.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
                form.Add(notes, ReplayUpload.NotesField, ReplayFolder.NotesFile);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The replay goes without them: it can be downloaded, not watched.
            }
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(lobby, NodeRoutes.ReplayUrl(matchId).TrimStart('/'))) { Content = form };
        request.Headers.Add(NodeRoutes.KeyHeader, key);
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, stop);
            if (response.IsSuccessStatusCode)
                return (await response.Content.ReadFromJsonAsync<ReplayReceipt>(stop))?.Stored == false ? Outcome.Kept : Outcome.Stored;
            // A lobby of before the replays has no such address; one that is starting or too busy may take it later.
            int code = (int)response.StatusCode;
            return code is >= 400 and < 500 and not (408 or 429) ? Outcome.Refused : Outcome.Failed;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
            || (exception is TaskCanceledException && !stop.IsCancellationRequested))
        {
            return Outcome.Failed;
        }
    }

    /// <summary>
    /// Lobby.Server --upload-replays --lobby &lt;url&gt; --key-file &lt;file&gt; &lt;folder&gt;...: the replays of the folders of games of a
    /// node, each named by the id of its match, or of the folders that hold them, as data/node-games-blue. A folder without a
    /// replay or with an empty one is left out, and so is a game that still runs. Ends with 1 when any did not get there.
    /// </summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, HttpClient? client = null)
    {
        string lobbyUrl = "";
        string keyFile = "";
        var folders = new List<string>();
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == Switch)
                continue;
            if (args[i] == "--lobby" && i + 1 < args.Length)
                lobbyUrl = args[++i];
            else if (args[i] == "--key-file" && i + 1 < args.Length)
                keyFile = args[++i];
            else
                folders.Add(args[i]);
        }
        string key = NodeKeys.Read("", keyFile);
        if (!Uri.TryCreate(lobbyUrl.TrimEnd('/') + "/", UriKind.Absolute, out Uri? lobby) || key.Length == 0 || folders.Count == 0)
        {
            output.WriteLine($"Usage: Lobby.Server {Switch} --lobby <url of the lobby> --key-file <file with a node key> <folder>...");
            return 2;
        }
        using HttpClient own = new() { Timeout = TimeSpan.FromMinutes(5) };
        HttpClient http = client ?? own;
        var counts = new Dictionary<string, int>();
        void Count(string what) => counts[what] = counts.GetValueOrDefault(what) + 1;
        foreach (string directory in folders.SelectMany(GameFolders))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid matchId))
                continue;
            if (ReplayFolder.TryRead(directory) is not ReplayFiles files)
            {
                Count("without a replay");
                continue;
            }
            if (ReplayFolder.StillRunning(directory, TimeSpan.FromMinutes(2)))
            {
                Count("still running");
                output.WriteLine($"{matchId:N}: still running, left out");
                continue;
            }
            Outcome outcome = await UploadAsync(http, lobby, key, matchId, files, CancellationToken.None);
            Count(outcome.ToString().ToLowerInvariant());
            string keyFolder = Path.Combine(directory, ReplayFolder.KeysFolder);
            string keys = "";
            if (outcome is Outcome.Stored or Outcome.Kept && ReplayKeys.NamesIn(keyFolder).Count is > 0 and int count)
            {
                Outcome sent = await ReplayKeys.UploadAsync(http, lobby, key, matchId, keyFolder, 0, CancellationToken.None);
                keys = $", {count} keys {sent.ToString().ToLowerInvariant()}";
                if (sent == Outcome.Failed)
                    Count("failed");
            }
            output.WriteLine($"{matchId:N}: {outcome.ToString().ToLowerInvariant()}, {files.Size} bytes{keys}");
        }
        output.WriteLine(string.Join(", ", counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Value} {c.Key}")));
        return counts.ContainsKey("failed") ? 1 : 0;
    }

    /// <summary>The folder of a game itself, or the folders of games in it.</summary>
    private static IEnumerable<string> GameFolders(string folder)
    {
        if (!Directory.Exists(folder))
            return [];
        if (Guid.TryParseExact(Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))), "N", out _))
            return [Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))];
        return Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal);
    }
}
