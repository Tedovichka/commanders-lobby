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

    /// <summary>"", "won", "lost".</summary>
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
        // The game of each match came later too, and what it runs on (MatchRecord.Build and after).
        foreach (string column in new[] { "Game", "Build", "EnginePath", "GameIndex", "GameVersion", "DataChecksum" })
            AddTextColumn("Matches", column);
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
    }
}
