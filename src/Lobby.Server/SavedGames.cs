using System.Globalization;
using System.Text.RegularExpressions;
using Lobby.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Lobby.Server;

/// <summary>A save as the status file of a game server names it (the SaveWriter of the engine's AuthoritativeServer).</summary>
public sealed class GameSaveStatus
{
    public string File { get; set; } = "";
    /// <summary>"auto" or "manual".</summary>
    public string Kind { get; set; } = "";
    public long LogicFrame { get; set; }
    public int Seconds { get; set; }
    public long Bytes { get; set; }
    /// <summary>Unix seconds.</summary>
    public long SavedAt { get; set; }
    public int Slot { get; set; } = -1;
    public List<int> Defeated { get; set; } = new();
}

/// <summary>
/// What a room of a saved game plays on from: the match and the file of the save, its node, and the players and game options
/// of the match, which the resumed match takes as they were.
/// </summary>
public sealed record SavedResume(Guid SavedGameId, Guid MatchId, string Node, string File, string GameOptions, IReadOnlyList<PlayerSetup> Players,
    RoomSettings Settings)
{
    /// <summary>The save in the folder of the games of its node or of this service: &lt;match&gt;/saves/&lt;file&gt;.</summary>
    public string RelativePath => SavedGames.RelativePath(MatchId, File);
}

/// <summary>
/// TheSuperHackers @feature tedovichka 21/12/2026 The saved games of the matches: their game servers save themselves (an
/// autosave every 30 seconds of the game, and the saves the players ask for in the menu of the match), and the status of the
/// server names the saves. The lobby lists the saves that the players asked for, and the autosave of a match whose game
/// server went down; a player of the match resumes one in a room where each person of the match takes his own place.
/// </summary>
public static class SavedGames
{
    /// <summary>The saves a player sees, newest first.</summary>
    public const int Listed = 30;

    /// <summary>The saves of the players that a match keeps, as its game server keeps them (maxSaves of server.cfg, 10).</summary>
    public const int ManualKept = 10;

    /// <summary>A file that a game server names in its folder of saves.</summary>
    private static readonly Regex SaveFile = new("^(autosave|save-[0-9]{1,10})\\.sav$", RegexOptions.CultureInvariant);

    public static bool IsSaveFile(string name) => SaveFile.IsMatch(name);

    public static string RelativePath(Guid matchId, string file) => Path.Combine(matchId.ToString("N"), "saves", file);

    /// <summary>A path of RelativePath: the match, saves/ and a file of a save, nothing else.</summary>
    public static bool IsRelativePath(string path)
    {
        string[] parts = path.Replace('\\', '/').Split('/');
        return parts.Length == 3 && Guid.TryParseExact(parts[0], "N", out _) && parts[1] == "saves" && IsSaveFile(parts[2]);
    }

    /// <summary>
    /// The saves that the status of the match's game server names: new ones and those it wrote again (the autosave) go into
    /// the database. Comes back with the frame of its newest save that a player asked for, 0 for none.
    /// </summary>
    public static async Task<long> NoteAsync(LobbyDb db, Guid matchId, string? node, IReadOnlyList<GameSaveStatus> saves)
    {
        List<SavedGameRecord> known = await db.SavedGames.Where(g => g.MatchId == matchId).ToListAsync();
        bool changed = false;
        foreach (GameSaveStatus save in saves)
        {
            if (!IsSaveFile(save.File) || save.Kind is not ("auto" or "manual"))
                continue;
            DateTime savedAt = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(save.SavedAt, 0, 253402300799)).UtcDateTime;
            SavedGameRecord? record = known.FirstOrDefault(g => g.File == save.File);
            if (record is not null && record.LogicFrame == save.LogicFrame && record.SavedAt == savedAt)
                continue;
            if (record is null)
            {
                record = new SavedGameRecord { Id = Guid.NewGuid(), MatchId = matchId, File = save.File };
                db.SavedGames.Add(record);
                known.Add(record);
            }
            record.Node = node ?? "";
            record.Kind = save.Kind;
            record.LogicFrame = save.LogicFrame;
            record.Seconds = Math.Max(0, save.Seconds);
            record.Bytes = Math.Max(0, save.Bytes);
            record.SavedAt = savedAt;
            record.Slot = save.Slot;
            record.Defeated = string.Join(',', save.Defeated.Select(d => d.ToString(CultureInfo.InvariantCulture)));
            changed = true;
        }
        // The folder of a match keeps its newest saves of the players, as its game server does (maxSaves): a server that started
        // again from its autosave names only its own, and those before stay.
        foreach (SavedGameRecord gone in known.Where(g => g.Kind == "manual").OrderByDescending(g => g.LogicFrame).Skip(ManualKept).ToList())
        {
            db.SavedGames.Remove(gone);
            known.Remove(gone);
            changed = true;
        }
        if (changed)
            await db.SaveChangesAsync();
        return known.Where(g => g.Kind == "manual").Select(g => g.LogicFrame).DefaultIfEmpty(0).Max();
    }

    /// <summary>
    /// The match ended. A game server that went down keeps every save of it, its autosave the way back to the game. Save and
    /// exit keeps the saves of the players, the one of its end with them, and lets the autosave go. A match that ended any
    /// other way, with its result, lets go every save of its own and of the matches it went on from, through every resume.
    /// </summary>
    public static async Task MatchEndedAsync(LobbyDb db, Guid matchId, bool serverFailed, bool savedExit)
    {
        if (serverFailed)
            return;
        List<Guid> matches = savedExit ? new List<Guid> { matchId } : await ResumeChainAsync(db, matchId);
        List<SavedGameRecord> gone = await db.SavedGames.Where(g => matches.Contains(g.MatchId) && (!savedExit || g.Kind == "auto")).ToListAsync();
        if (gone.Count == 0)
            return;
        db.SavedGames.RemoveRange(gone);
        await db.SaveChangesAsync();
    }

    /// <summary>The match, the one whose save it went on from (MatchRecord.ResumedFrom), the one before that, and so on.</summary>
    public static async Task<List<Guid>> ResumeChainAsync(LobbyDb db, Guid matchId)
    {
        var chain = new List<Guid> { matchId };
        for (Guid at = matchId; ;)
        {
            string? from = await db.Matches.Where(m => m.Id == at).Select(m => m.ResumedFrom).FirstOrDefaultAsync();
            if (!Guid.TryParseExact(from, "N", out Guid before) || chain.Contains(before))
                return chain;
            chain.Add(before);
            at = before;
        }
    }

    /// <summary>The saved games of the matches that the person played, newest first; those of the matches that run go out.</summary>
    public static async Task<IReadOnlyList<SavedGameInfo>> ListAsync(LobbyDb db, Guid userId, ISet<Guid> running)
    {
        List<Guid> matches = await db.MatchPlayers.Where(p => p.UserId == userId).Select(p => p.MatchId).ToListAsync();
        List<SavedGameRecord> saves = (await db.SavedGames.Where(g => matches.Contains(g.MatchId)).ToListAsync())
            .Where(g => !running.Contains(g.MatchId)).OrderByDescending(g => g.SavedAt).ThenByDescending(g => g.LogicFrame).Take(Listed).ToList();
        var ids = saves.Select(g => g.MatchId).Distinct().ToList();
        Dictionary<Guid, MatchRecord> records = await db.Matches.Include(m => m.Players).Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id);
        var list = new List<SavedGameInfo>();
        foreach (SavedGameRecord save in saves)
        {
            if (records.TryGetValue(save.MatchId, out MatchRecord? match))
                list.Add(InfoOf(save, match));
        }
        return list;
    }

    public static SavedGameInfo InfoOf(SavedGameRecord save, MatchRecord match)
    {
        HashSet<int> defeated = save.Defeated.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(d => int.TryParse(d, CultureInfo.InvariantCulture, out int slot) ? slot : -1).ToHashSet();
        var players = GameOptionsBuilder.ReadSlots(match.GameOptions).Select(s =>
            new SavedGamePlayer(s.Slot, s.Bot is null ? match.Players.FirstOrDefault(p => p.Slot == s.Slot)?.Login ?? s.Name : "", s.Bot, s.Army, s.Color, s.Team,
                defeated.Contains(s.Slot))).ToList();
        return new SavedGameInfo(save.Id, save.MatchId, match.Name, match.MapId, match.MapName, string.IsNullOrEmpty(match.Game) ? GameIds.Default : match.Game,
            save.Kind == "auto", save.Seconds, new DateTimeOffset(DateTime.SpecifyKind(save.SavedAt, DateTimeKind.Utc)), players);
    }

    /// <summary>
    /// What a room of the saved game needs, for a person of its match: the players of the match as they played, with their
    /// starts from its game options, and its settings.
    /// </summary>
    public static async Task<(SavedResume Resume, MatchRecord Match)> ResumeOfAsync(LobbyDb db, Guid userId, Guid savedGameId)
    {
        SavedGameRecord save = await db.SavedGames.FirstOrDefaultAsync(g => g.Id == savedGameId)
            ?? throw new LobbyException("unknown_save", "There is no such saved game.");
        MatchRecord match = await db.Matches.Include(m => m.Players).FirstOrDefaultAsync(m => m.Id == save.MatchId)
            ?? throw new LobbyException("unknown_save", "There is no such saved game.");
        if (match.Players.All(p => p.UserId != userId))
            throw new LobbyException("not_your_save", "Only the players of its match play on from a saved game.");
        Dictionary<int, int> starts = StartsOf(match.GameOptions);
        var players = new List<PlayerSetup>();
        foreach (GameOptionsBuilder.SlotEntry slot in GameOptionsBuilder.ReadSlots(match.GameOptions))
        {
            int start = starts.GetValueOrDefault(slot.Slot, -1);
            if (slot.Bot is BotDifficulty bot)
            {
                players.Add(new PlayerSetup(Guid.Empty, "", slot.Slot, slot.Army, slot.Color, slot.Team, start, bot));
                continue;
            }
            MatchPlayerRecord? person = match.Players.FirstOrDefault(p => p.Slot == slot.Slot);
            if (person is null)
                continue;
            players.Add(new PlayerSetup(person.UserId, person.Login, slot.Slot, slot.Army, slot.Color, slot.Team, start));
        }
        if (players.All(p => p.IsBot))
            throw new LobbyException("unknown_save", "The saved game has no players.");
        var settings = new RoomSettings(Rated: false);
        return (new SavedResume(save.Id, save.MatchId, save.Node, save.File, match.GameOptions, players, settings), match);
    }

    /// <summary>A player of the match lets a save of it go: the lobby lists it no more. The file stays on its node.</summary>
    public static async Task DeleteAsync(LobbyDb db, Guid userId, Guid savedGameId)
    {
        SavedGameRecord save = await db.SavedGames.FirstOrDefaultAsync(g => g.Id == savedGameId)
            ?? throw new LobbyException("unknown_save", "There is no such saved game.");
        if (!await db.MatchPlayers.AnyAsync(p => p.MatchId == save.MatchId && p.UserId == userId))
            throw new LobbyException("not_your_save", "Only the players of its match play on from a saved game.");
        db.SavedGames.Remove(save);
        await db.SaveChangesAsync();
    }

    /// <summary>The start position of each slot of the game options, which ReadSlots leaves out: field 7 of a person, 4 of a bot.</summary>
    public static Dictionary<int, int> StartsOf(string options)
    {
        var starts = new Dictionary<int, int>();
        int at = options.IndexOf(";S=", StringComparison.Ordinal);
        if (at < 0)
            return starts;
        string[] entries = options[(at + 3)..].TrimEnd(';').TrimEnd(':').Split(':');
        for (int slot = 0; slot < entries.Length && slot < GameOptionsBuilder.MaxSlots; ++slot)
        {
            string entry = entries[slot];
            if (entry.Length < 2 || entry[0] is not ('H' or 'C'))
                continue;
            string[] fields = entry[1..].Split(',');
            int index = entry[0] == 'H' ? 6 : 3;
            if (fields.Length > index && int.TryParse(fields[index], CultureInfo.InvariantCulture, out int start))
                starts[slot] = start;
        }
        return starts;
    }
}
