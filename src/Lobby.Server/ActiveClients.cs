using Lobby.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace Lobby.Server;

/// <summary>What becomes of the hub connection of a client that came (ActiveClients.Join).</summary>
public enum ClientJoin
{
    /// <summary>It is the account's active client now.</summary>
    Active,
    /// <summary>It came back after its link went, and another client of the account is the active one: SignedInElsewhere.</summary>
    Elsewhere,
    /// <summary>It opened during a live match of the account, which another client plays: PlayingElsewhere.</summary>
    PlayingElsewhere,
}

/// <summary>
/// One client of an account at a time: a page of the lobby in a browser, or in a native app, which shows the same page.
/// Two clients of one account each started an engine with the same ticket, and the two engines took the slot of the
/// match from each other every second or two (game 6867f42f).
///
/// A client names itself in the query of its hub connection (HubQuery): the id of its page, which a reload of the page
/// keeps, and how it connects. The client that opened last is the account's active one: it alone hears of the account's
/// matches, the tickets, the endings and the chat of a match (ConnectionOf). The active client before it is told
/// SignedInElsewhere, its connection closed, and it connects no more by itself. Nothing is taken over by itself otherwise:
/// a client whose link came back (HubQuery.Resume) takes nothing from one that became active meanwhile; and during a live
/// match of the account a client that opens is told PlayingElsewhere, until its player takes the match over (HubQuery.Take).
/// The active client of an account is kept while the lobby runs, also when its connection has gone, so that a client that
/// opens while the playing one is offline for a moment still waits.
/// </summary>
public sealed class ActiveClients
{
    private sealed class Client
    {
        public required string Page { get; set; }

        /// <summary>Its connection to the hub, null while it has none.</summary>
        public HubCallerContext? Connection { get; set; }
    }

    private readonly object _lock = new();
    private readonly Dictionary<Guid, Client> _byUser = new();

    /// <summary>
    /// A connection of a client of the user came. page: the id of the client's page ("" for a client that names none, as
    /// the desktop client and the tests: all one page); how: HubQuery.Open, Take or Resume (Open for anything else);
    /// inMatch: whether the user is in a live match. replaced: when the connection is the active one now, the connection
    /// of the active client before it, to be told and closed; the same page's own connection of before, too, which a page
    /// that loaded again or a copy of its tab left.
    /// </summary>
    public ClientJoin Join(Guid userId, string page, string how, bool inMatch, HubCallerContext connection, out HubCallerContext? replaced)
    {
        replaced = null;
        lock (_lock)
        {
            if (_byUser.TryGetValue(userId, out Client? active) && active.Page != page)
            {
                if (how == HubQuery.Resume)
                    return ClientJoin.Elsewhere;
                if (how != HubQuery.Take && inMatch)
                    return ClientJoin.PlayingElsewhere;
            }
            if (active is null)
            {
                active = new Client { Page = page };
                _byUser[userId] = active;
            }
            if (active.Connection is not null && active.Connection.ConnectionId != connection.ConnectionId)
                replaced = active.Connection;
            active.Page = page;
            active.Connection = connection;
            return ClientJoin.Active;
        }
    }

    /// <summary>A connection went: the user's active client stays his without it, until another client takes over.</summary>
    public void Left(Guid userId, string connectionId)
    {
        lock (_lock)
        {
            if (_byUser.TryGetValue(userId, out Client? active) && active.Connection?.ConnectionId == connectionId)
                active.Connection = null;
        }
    }

    /// <summary>The connection of the user's active client, the one that hears of his matches; null while he has none.</summary>
    public string? ConnectionOf(Guid userId)
    {
        lock (_lock)
            return _byUser.TryGetValue(userId, out Client? active) ? active.Connection?.ConnectionId : null;
    }

    /// <summary>The connections of the active clients of the users who have one, each once.</summary>
    public IReadOnlyList<string> ConnectionsOf(IEnumerable<Guid> userIds)
    {
        lock (_lock)
        {
            var connections = new List<string>();
            foreach (Guid userId in userIds.Distinct())
            {
                if (_byUser.TryGetValue(userId, out Client? active) && active.Connection is not null)
                    connections.Add(active.Connection.ConnectionId);
            }
            return connections;
        }
    }

    /// <summary>Whether the connection is that of the user's active client.</summary>
    public bool IsActive(Guid userId, string connectionId) => ConnectionOf(userId) == connectionId;
}
