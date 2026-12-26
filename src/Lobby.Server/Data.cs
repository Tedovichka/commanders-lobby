using Lobby.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Lobby.Server;

public sealed class UserAccount
{
    public Guid Id { get; set; }
    public string Login { get; set; } = "";

    /// <summary>The login in lower case. Logins are unique regardless of case.</summary>
    public string LoginKey { get; set; } = "";

    public string PasswordHash { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public int Rating { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    /// <summary>No longer used: wrong passwords count in memory for each login and client address (LoginAttempts). The
    /// columns stay for the databases that have them.</summary>
    public int FailedLogins { get; set; }
    public DateTime? LockedUntil { get; set; }

    public UserProfile ToProfile() => new(Id, Login, Rating, Wins, Losses);
}

public sealed class SessionRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }

    /// <summary>SHA-256 of the token. The token itself is only known to the client.</summary>
    public string TokenHash { get; set; } = "";

    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}

public sealed class MatchRecord
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string MapId { get; set; } = "";
    public string MapName { get; set; } = "";

    /// <summary>The id of the game it played, of games.json; empty for a match of before the games, which played the default one.</summary>
    public string Game { get; set; } = "";

    public string Region { get; set; } = "";
    public MatchState State { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public string ServerHost { get; set; } = "";
    public int ServerPort { get; set; }
    public string GameOptions { get; set; } = "";
    public string Directory { get; set; } = "";

    /// <summary>A free game slot that spectators take as observers in their own copy of the options, or -1.</summary>
    public int ObserverSlot { get; set; } = -1;

    // TheSuperHackers @feature tedovichka 10/11/2026 What the match runs on, kept so that a player who comes back to it after
    // a deploy joins with its own versions (GameTicket): the build of its game server, the engine page of the browser, the
    // index of the archives of its game and the game's version and data checksum. Empty for a match of before them.
    public string Build { get; set; } = "";
    public string EnginePath { get; set; } = "";
    public string GameIndex { get; set; } = "";
    public string GameVersion { get; set; } = "";
    public string DataChecksum { get; set; } = "";

    /// <summary>TheSuperHackers @feature tedovichka 21/12/2026 The match whose save it went on from (its id, "N"), empty for a
    /// game from its start: the saves of the whole chain of resumes go once one of them ends with a result.</summary>
    public string ResumedFrom { get; set; } = "";

    /// <summary>TheSuperHackers @feature tedovichka 26/12/2026 The host of its room (his id, "N"), who lets no one he banned watch
    /// it (BanList); empty for a match of before the bans.</summary>
    public string Host { get; set; } = "";

    public List<MatchPlayerRecord> Players { get; set; } = new();
}

public sealed class MatchPlayerRecord
{
    public Guid Id { get; set; }
    public Guid MatchId { get; set; }
    public Guid UserId { get; set; }
    public string Login { get; set; } = "";
    public int Slot { get; set; }
    public Army Army { get; set; }
    public int Color { get; set; }
    public int Team { get; set; }
    public int StartPosition { get; set; }
    public string Token { get; set; } = "";

    /// <summary>"", "won", "lost", "saved" (every player agreed to save and exit).</summary>
    public string Result { get; set; } = "";

    public int RatingBefore { get; set; }
    public int RatingAfter { get; set; }
}

/// <summary>
/// The settings a player keeps in his account, the whole dictionary of the settings page of the lobby as JSON: those of the
/// game and the lobby's own. A browser that forgot its own, or another one, takes them from here.
/// </summary>
public sealed class UserSettingsRecord
{
    public Guid UserId { get; set; }
    public string Text { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

/// <summary>The maps a player marked in the choice of a map, as a JSON list of their ids, the latest last.</summary>
public sealed class UserFavoriteMapsRecord
{
    public Guid UserId { get; set; }
    public string Text { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// The player's own hotkeys (the custom scheme of the settings page): the scheme they go over and a key by label, as the
/// game takes them (HotkeyCustom, "&lt;scheme&gt;;&lt;label&gt;=&lt;key&gt;;..."). Too many for the dictionary of the settings.
/// </summary>
public sealed class UserHotkeysRecord
{
    public Guid UserId { get; set; }
    public string Text { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// TheSuperHackers @feature tedovichka 21/12/2026 A saved game of a match, as the status of its game server named it: the file
/// lies on the node of the match (or in this service's folder of games), in saves/ of the match's folder. The players, the
/// map and the game options are those of the match.
/// </summary>
public sealed class SavedGameRecord
{
    public Guid Id { get; set; }
    public Guid MatchId { get; set; }
    /// <summary>The node of the match, empty for a game server of this service.</summary>
    public string Node { get; set; } = "";
    /// <summary>The file in saves/ of the match's folder.</summary>
    public string File { get; set; } = "";
    /// <summary>"auto" or "manual".</summary>
    public string Kind { get; set; } = "";
    public long LogicFrame { get; set; }
    public int Seconds { get; set; }
    public long Bytes { get; set; }
    public DateTime SavedAt { get; set; }
    /// <summary>The slot of the player who asked for it, -1 for the autosave.</summary>
    public int Slot { get; set; } = -1;
    /// <summary>The slots that were defeated at the save, comma separated.</summary>
    public string Defeated { get; set; } = "";
}

/// <summary>TheSuperHackers @feature tedovichka 26/12/2026 A ban of the player UserId: BannedId, whose login Login is (BanList).</summary>
public sealed class BanRecord
{
    public Guid UserId { get; set; }
    public Guid BannedId { get; set; }
    public string Login { get; set; } = "";
    public DateTime At { get; set; }
}

/// <summary>
/// The replay of a game (ReplayStore), its .rep file in the folder of the replays: what the list of the replays shows and
/// sorts by, taken from the match of the lobby where it has one, else from the replay's own header and the files beside it.
/// </summary>
public sealed class ReplayRecord
{
    public Guid MatchId { get; set; }

    /// <summary>When the game started, in UTC.</summary>
    public DateTime PlayedAt { get; set; }

    /// <summary>How long it ran, in seconds of the game.</summary>
    public int Seconds { get; set; }

    /// <summary>The game server closed the replay at the end of the game: its header has the end and the frames.</summary>
    public bool Complete { get; set; }

    public string MapId { get; set; } = "";
    public string MapName { get; set; } = "";

    /// <summary>The id of the game of games.json; empty when nothing tells, for the default one.</summary>
    public string Game { get; set; } = "";

    /// <summary>The people and the bots of the game.</summary>
    public int PlayerCount { get; set; }

    /// <summary>The players as a JSON list of ReplayPlayer, in the order of their slots.</summary>
    public string Players { get; set; } = "";

    /// <summary>The accounts of the people of the game, each id in its N form between spaces: " id id ", for the
    /// player's own replays.</summary>
    public string Accounts { get; set; } = "";

    public long Size { get; set; }
    public DateTime StoredAt { get; set; }

    /// <summary>The build of the game server that played it (LobbyOptions.Build); empty when nothing tells. Its playback
    /// runs only on that build.</summary>
    public string Build { get; set; } = "";

    /// <summary>The checksum of the data of the game that played it, of the header of the replay (GameEntry.DataChecksum).</summary>
    public string DataChecksum { get; set; } = "";

    /// <summary>What a spectator of its playback joins with, from its match: see MatchRecord.EnginePath and after. Empty without one.</summary>
    public string EnginePath { get; set; } = "";
    public string GameIndex { get; set; } = "";
    public string GameVersion { get; set; } = "";
}

public sealed class LobbyDb : DbContext
{
    public LobbyDb(DbContextOptions<LobbyDb> options) : base(options)
    {
    }

    public DbSet<UserAccount> Users => Set<UserAccount>();
    public DbSet<SessionRecord> Sessions => Set<SessionRecord>();
    public DbSet<MatchRecord> Matches => Set<MatchRecord>();
    public DbSet<MatchPlayerRecord> MatchPlayers => Set<MatchPlayerRecord>();
    public DbSet<UserSettingsRecord> UserSettings => Set<UserSettingsRecord>();
    public DbSet<UserFavoriteMapsRecord> UserFavoriteMaps => Set<UserFavoriteMapsRecord>();
    public DbSet<UserHotkeysRecord> UserHotkeys => Set<UserHotkeysRecord>();
    public DbSet<SavedGameRecord> SavedGames => Set<SavedGameRecord>();
    public DbSet<ReplayRecord> Replays => Set<ReplayRecord>();
    public DbSet<BanRecord> Bans => Set<BanRecord>();

    /// <summary>
    /// The tables that came after the first start of a database, which EnsureCreated does not make in one that exists:
    /// each is made if it is not there, with the columns EnsureCreated gives it in a new one.
    /// </summary>
    public void AddLaterTables()
    {
        Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "UserSettings" (
                "UserId" TEXT NOT NULL CONSTRAINT "PK_UserSettings" PRIMARY KEY,
                "Text" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL)
            """);
        Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "UserFavoriteMaps" (
                "UserId" TEXT NOT NULL CONSTRAINT "PK_UserFavoriteMaps" PRIMARY KEY,
                "Text" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL)
            """);
        Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "UserHotkeys" (
                "UserId" TEXT NOT NULL CONSTRAINT "PK_UserHotkeys" PRIMARY KEY,
                "Text" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL)
            """);
        Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SavedGames" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_SavedGames" PRIMARY KEY,
                "MatchId" TEXT NOT NULL,
                "Node" TEXT NOT NULL,
                "File" TEXT NOT NULL,
                "Kind" TEXT NOT NULL,
                "LogicFrame" INTEGER NOT NULL,
                "Seconds" INTEGER NOT NULL,
                "Bytes" INTEGER NOT NULL,
                "SavedAt" TEXT NOT NULL,
                "Slot" INTEGER NOT NULL,
                "Defeated" TEXT NOT NULL)
            """);
        Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_SavedGames_MatchId" ON "SavedGames" ("MatchId")""");
        AddReplaysTable();
        AddBansTable();
        // The game of each match came later too, what it runs on (MatchRecord.Build and after), the match it went on from and its host.
        foreach (string column in new[] { "Game", "Build", "EnginePath", "GameIndex", "GameVersion", "DataChecksum", "ResumedFrom", "Host" })
            AddTextColumn("Matches", column);
    }

    /// <summary>The table of the replays, with the types that EnsureCreated gives its columns in a new database.</summary>
    private void AddReplaysTable()
    {
        bool postgres = Database.ProviderName?.Contains("Npgsql", StringComparison.Ordinal) == true;
        (string id, string time, string number, string flag, string big) = postgres
            ? ("uuid", "timestamp with time zone", "integer", "boolean", "bigint")
            : ("TEXT", "TEXT", "INTEGER", "INTEGER", "INTEGER");
        string create = $"""
            CREATE TABLE IF NOT EXISTS "Replays" (
                "MatchId" {id} NOT NULL CONSTRAINT "PK_Replays" PRIMARY KEY,
                "PlayedAt" {time} NOT NULL,
                "Seconds" {number} NOT NULL,
                "Complete" {flag} NOT NULL,
                "MapId" TEXT NOT NULL,
                "MapName" TEXT NOT NULL,
                "Game" TEXT NOT NULL,
                "PlayerCount" {number} NOT NULL,
                "Players" TEXT NOT NULL,
                "Accounts" TEXT NOT NULL,
                "Size" {big} NOT NULL,
                "StoredAt" {time} NOT NULL,
                "Build" TEXT NOT NULL DEFAULT '',
                "DataChecksum" TEXT NOT NULL DEFAULT '',
                "EnginePath" TEXT NOT NULL DEFAULT '',
                "GameIndex" TEXT NOT NULL DEFAULT '',
                "GameVersion" TEXT NOT NULL DEFAULT '')
            """;
        Database.ExecuteSqlRaw(create);
        Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_Replays_PlayedAt" ON "Replays" ("PlayedAt")""");
        // What its playback runs on came after the first replays.
        foreach (string column in new[] { "Build", "DataChecksum", "EnginePath", "GameIndex", "GameVersion" })
            AddTextColumn("Replays", column);
    }

    /// <summary>The table of the bans, with the types that EnsureCreated gives its columns in a new database.</summary>
    private void AddBansTable()
    {
        bool postgres = Database.ProviderName?.Contains("Npgsql", StringComparison.Ordinal) == true;
        (string id, string time) = postgres ? ("uuid", "timestamp with time zone") : ("TEXT", "TEXT");
        string create = $"""
            CREATE TABLE IF NOT EXISTS "Bans" (
                "UserId" {id} NOT NULL,
                "BannedId" {id} NOT NULL,
                "Login" TEXT NOT NULL,
                "At" {time} NOT NULL,
                CONSTRAINT "PK_Bans" PRIMARY KEY ("UserId", "BannedId"))
            """;
        Database.ExecuteSqlRaw(create);
    }

    /// <summary>A text column, empty in the rows there are, unless the table has it. The names are the code's own.</summary>
    private void AddTextColumn(string table, string column)
    {
        if (Database.ProviderName?.Contains("Npgsql", StringComparison.Ordinal) == true)
        {
            string add = $"""ALTER TABLE "{table}" ADD COLUMN IF NOT EXISTS "{column}" text NOT NULL DEFAULT ''""";
            Database.ExecuteSqlRaw(add);
            return;
        }
        string has = $"""SELECT COUNT(*) AS "Value" FROM pragma_table_info('{table}') WHERE name = '{column}'""";
        if (!Database.SqlQueryRaw<int>(has).AsEnumerable().Any(n => n > 0))
        {
            string add = $"""ALTER TABLE "{table}" ADD COLUMN "{column}" TEXT NOT NULL DEFAULT ''""";
            Database.ExecuteSqlRaw(add);
        }
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<UserAccount>(user =>
        {
            user.HasIndex(u => u.LoginKey).IsUnique();
            user.Property(u => u.Login).HasMaxLength(16);
            user.Property(u => u.LoginKey).HasMaxLength(16);
        });
        model.Entity<SessionRecord>(session =>
        {
            session.HasIndex(s => s.TokenHash).IsUnique();
            session.HasIndex(s => s.UserId);
        });
        model.Entity<MatchRecord>(match =>
        {
            match.HasMany(m => m.Players).WithOne().HasForeignKey(p => p.MatchId);
            match.HasIndex(m => m.State);
        });
        model.Entity<MatchPlayerRecord>().HasIndex(p => p.UserId);
        model.Entity<UserSettingsRecord>().HasKey(s => s.UserId);
        model.Entity<UserFavoriteMapsRecord>().HasKey(f => f.UserId);
        model.Entity<UserHotkeysRecord>().HasKey(h => h.UserId);
        model.Entity<SavedGameRecord>().HasIndex(g => g.MatchId);
        model.Entity<BanRecord>().HasKey(b => new { b.UserId, b.BannedId });
        model.Entity<ReplayRecord>(replay =>
        {
            replay.HasKey(r => r.MatchId);
            replay.HasIndex(r => r.PlayedAt);
        });
    }
}
