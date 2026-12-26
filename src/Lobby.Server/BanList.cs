using Lobby.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Lobby.Server;

/// <summary>
/// TheSuperHackers @feature tedovichka 26/12/2026 The players whom a player banned, each player's own list, kept in his
/// account until he takes a ban away. One he banned comes into no room of his and watches no match that he started, and what
/// the banned one writes, in any chat, does not reach him; everybody else meets and reads the banned one as before.
/// The lists are in the database and, for the questions of each join and each line of chat, in memory.
/// </summary>
public sealed class BanList
{
    /// <summary>The most players one player bans.</summary>
    public const int Max = 500;

    private readonly object _lock = new();
    private readonly Dictionary<Guid, Dictionary<Guid, BannedPlayer>> _byOwner = new();
    /// <summary>Those who banned a player, by the banned one.</summary>
    private readonly Dictionary<Guid, HashSet<Guid>> _owners = new();

    /// <summary>The lists of the database, as the service starts.</summary>
    public void Load(LobbyDb db)
    {
        List<BanRecord> records = db.Bans.AsNoTracking().ToList();
        lock (_lock)
        {
            foreach (BanRecord record in records)
                Put(record);
        }
    }

    private void Put(BanRecord record)
    {
        if (!_byOwner.TryGetValue(record.UserId, out Dictionary<Guid, BannedPlayer>? banned))
            _byOwner[record.UserId] = banned = new Dictionary<Guid, BannedPlayer>();
        banned[record.BannedId] = new BannedPlayer(record.BannedId, record.Login, new DateTimeOffset(DateTime.SpecifyKind(record.At, DateTimeKind.Utc)));
        if (!_owners.TryGetValue(record.BannedId, out HashSet<Guid>? owners))
            _owners[record.BannedId] = owners = new HashSet<Guid>();
        owners.Add(record.UserId);
    }

    /// <summary>Whether the owner of the list banned the player.</summary>
    public bool Has(Guid owner, Guid player)
    {
        lock (_lock)
            return _owners.TryGetValue(player, out HashSet<Guid>? owners) && owners.Contains(owner);
    }

    /// <summary>The players who banned this one: what he writes does not reach them.</summary>
    public IReadOnlyList<Guid> OwnersOf(Guid player)
    {
        lock (_lock)
            return _owners.TryGetValue(player, out HashSet<Guid>? owners) ? owners.ToList() : [];
    }

    /// <summary>The players whom the owner banned, the latest first.</summary>
    public IReadOnlyList<BannedPlayer> Of(Guid owner)
    {
        lock (_lock)
            return _byOwner.TryGetValue(owner, out Dictionary<Guid, BannedPlayer>? banned) ? banned.Values.OrderByDescending(b => b.At).ToList() : [];
    }

    /// <summary>The owner bans the player; one he banned already stays banned.</summary>
    public async Task AddAsync(LobbyDb db, Guid owner, Guid player, DateTime now)
    {
        if (owner == player)
            throw new LobbyException("own_ban", "You cannot ban yourself.");
        if (Has(owner, player))
            return;
        if (Of(owner).Count >= Max)
            throw new LobbyException("too_many_bans", "A player bans 500 players at most.");
        UserAccount account = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == player)
            ?? throw new LobbyException("unknown_player", "There is no such player.");
        var record = new BanRecord { UserId = owner, BannedId = player, Login = account.Login, At = now };
        db.Bans.Add(record);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException) when (db.Bans.AsNoTracking().Any(b => b.UserId == owner && b.BannedId == player))
        {
            // Pressed twice: the other call kept it.
        }
        lock (_lock)
            Put(record);
    }

    /// <summary>The owner takes his ban of the player away.</summary>
    public async Task RemoveAsync(LobbyDb db, Guid owner, Guid player)
    {
        await db.Bans.Where(b => b.UserId == owner && b.BannedId == player).ExecuteDeleteAsync();
        lock (_lock)
        {
            if (_byOwner.TryGetValue(owner, out Dictionary<Guid, BannedPlayer>? banned) && banned.Remove(player) && banned.Count == 0)
                _byOwner.Remove(owner);
            if (_owners.TryGetValue(player, out HashSet<Guid>? owners) && owners.Remove(owner) && owners.Count == 0)
                _owners.Remove(player);
        }
    }
}
