using System.Net;
using System.Net.Sockets;
using Lobby.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

/// <summary>The real time part of the lobby: presence, chat, rooms, starting games, spectating and rejoining.</summary>
[Authorize]
public sealed class LobbyHub : Hub<ILobbyClient>
{
    public const int MaxChatLength = 300;

    private readonly RoomManager _rooms;
    private readonly PresenceTracker _presence;
    private readonly MatchManager _matches;
    private readonly Catalog _catalog;
    private readonly LobbyOptions _options;
    private readonly LobbyDb _db;
    private readonly TimeProvider _time;
    private readonly SiteBuild _site;
    private readonly GameCatalog _games;
    private readonly ChatHistory _history;
    private readonly ActiveClients _clients;
    private readonly BanList _bans;

    public LobbyHub(RoomManager rooms, PresenceTracker presence, MatchManager matches, Catalog catalog, IOptions<LobbyOptions> options,
        LobbyDb db, TimeProvider time, SiteBuild site, GameCatalog games, ChatHistory history, ActiveClients clients, BanList bans)
    {
        _bans = bans;
        _clients = clients;
        _site = site;
        _games = games;
        _history = history;
        _rooms = rooms;
        _presence = presence;
        _matches = matches;
        _catalog = catalog;
        _options = options.Value;
        _db = db;
        _time = time;
    }

    private Guid Me => Context.User!.UserId();

    private string MyLogin => Context.User!.Login();

    private static string Group(Guid roomId) => ChatChannels.ForRoom(roomId);

    /// <summary>Lobby errors reach the client as "code: message".</summary>
    private static async Task<T> Guard<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (LobbyException exception)
        {
            throw new HubException(exception.Code + ": " + exception.Message);
        }
    }

    public override async Task OnConnectedAsync()
    {
        HttpContext? http = Context.GetHttpContext();
        // A page of before an update of the site: its engine would join matches that never see it. It is told to
        // load again, and goes. Pages from before this check send no build and go as well. A player whose match starts
        // or runs keeps the lobby on such a page until it is over, as across the restart of a deploy: the page plays the
        // match on its engine page (GameTicket.EnginePath) and loads again after it, and its way back into the match
        // goes through the hub.
        bool inMatch = _matches.InMatch(Me);
        if (!_site.Takes(http?.Request.Query["build"].ToString()))
        {
            await Clients.Caller.SiteUpdated();
            if (!inMatch)
            {
                Context.Abort();
                return;
            }
        }
        // One client of an account at a time (ActiveClients): a client that may not take the lobby over is told why, and
        // goes, before it is anywhere: in the players online, in its room, or given a ticket.
        ClientJoin join = _clients.Join(Me, http?.Request.Query[HubQuery.Client].ToString() ?? "", http?.Request.Query[HubQuery.Connect].ToString() ?? "",
            inMatch, Context, out HubCallerContext? replaced);
        if (join != ClientJoin.Active)
        {
            if (join == ClientJoin.PlayingElsewhere)
                await Clients.Caller.PlayingElsewhere();
            else
                await Clients.Caller.SignedInElsewhere();
            Context.Abort();
            return;
        }
        if (_presence.Add(Me, MyLogin, Context.ConnectionId))
            await Clients.All.PresenceChanged(_presence.Online());
        RoomInfo? room = _rooms.RoomOf(Me);
        if (room is not null)
            await Groups.AddToGroupAsync(Context.ConnectionId, Group(room.Id));
        // The client before this one lets the lobby go: it stops the engine of its match, and connects no more by itself.
        // The player stays online and in his room, with this connection.
        if (replaced is not null)
        {
            await Clients.Client(replaced.ConnectionId).SignedInElsewhere();
            replaced.Abort();
        }
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _clients.Left(Me, Context.ConnectionId);
        if (_presence.Remove(Me, Context.ConnectionId))
        {
            await LeaveRoomInternal();
            _rooms.Forget(Me);
            await Clients.All.PresenceChanged(_presence.Online());
        }
        await base.OnDisconnectedAsync(exception);
    }

    public async Task<LobbyState> GetState()
    {
        UserAccount user = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == Me);
        // The way back into a match is the active client's alone (ActiveClients).
        int rejoinSeconds = 0;
        GameTicket? ticket = _clients.IsActive(Me, Context.ConnectionId) ? _matches.ActiveTicket(Me, out rejoinSeconds) : null;
        return new LobbyState(user.ToProfile(), _presence.Online(), _rooms.List(), _matches.List(), _rooms.RoomOf(Me), ticket,
            _matches.Capacity(), rejoinSeconds, _matches.RecentResult(Me));
    }

    /// <summary>The player closed the ending of a match: it no longer comes with the state of the lobby.</summary>
    public Task<int> ResultSeen(Guid matchId) => Guard(() =>
    {
        _matches.ResultSeen(Me, matchId);
        return Task.FromResult(0);
    });

    /// <summary>The settings the player keeps in his account, or null while he has none.</summary>
    public Task<Dictionary<string, int>?> GetSettings() => Guard(async () =>
    {
        UserSettingsRecord? record = await _db.UserSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == Me);
        return record is null ? null : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(record.Text);
    });

    /// <summary>The most settings an account keeps, and the longest key: the settings page has some 40.</summary>
    public const int MaxSettings = 100;
    public const int MaxSettingKey = 40;

    /// <summary>The player's settings into his account, the whole dictionary of the settings page; the number kept.</summary>
    public Task<int> SaveSettings(Dictionary<string, int> settings) => Guard(async () =>
    {
        if (settings is null || settings.Count > MaxSettings
            || settings.Keys.Any(key => key.Length is 0 or > MaxSettingKey || !char.IsAsciiLetter(key[0]) || !key.All(char.IsAsciiLetterOrDigit)))
            throw new LobbyException("invalid_settings", "These settings cannot be kept.");
        string text = System.Text.Json.JsonSerializer.Serialize(settings);
        UserSettingsRecord? record = await _db.UserSettings.FirstOrDefaultAsync(s => s.UserId == Me);
        if (record is null)
            _db.UserSettings.Add(new UserSettingsRecord { UserId = Me, Text = text, UpdatedAt = DateTime.UtcNow });
        else
            (record.Text, record.UpdatedAt) = (text, DateTime.UtcNow);
        await _db.SaveChangesAsync();
        return settings.Count;
    });

    /// <summary>The player's own hotkeys (UserHotkeysRecord), "" while he has none.</summary>
    public Task<string> GetHotkeys() => Guard(async () =>
        (await _db.UserHotkeys.AsNoTracking().FirstOrDefaultAsync(h => h.UserId == Me))?.Text ?? "");

    /// <summary>The longest text of hotkeys: some 900 labels of the control bar with their keys.</summary>
    public const int MaxHotkeysText = 32768;

    /// <summary>
    /// The player's own hotkeys into his account, as the game takes them: a scheme, then label=key parts, of letters,
    /// digits, '_', ':', '.' and '-' only; "" takes them away. The length kept.
    /// </summary>
    public Task<int> SaveHotkeys(string text) => Guard(async () =>
    {
        text ??= "";
        if (text.Length > MaxHotkeysText || !text.All(c => char.IsAsciiLetterOrDigit(c) || c is ';' or '=' or '_' or ':' or '.' or '-'))
            throw new LobbyException("invalid_hotkeys", "These hotkeys cannot be kept.");
        UserHotkeysRecord? record = await _db.UserHotkeys.FirstOrDefaultAsync(h => h.UserId == Me);
        if (record is null)
            _db.UserHotkeys.Add(new UserHotkeysRecord { UserId = Me, Text = text, UpdatedAt = DateTime.UtcNow });
        else
            (record.Text, record.UpdatedAt) = (text, DateTime.UtcNow);
        await _db.SaveChangesAsync();
        return text.Length;
    });

    /// <summary>The most maps a player marks in the choice of a map.</summary>
    public const int MaxFavoriteMaps = 200;

    /// <summary>The maps the player marked in the choice of a map, the latest last; those the catalog no longer has left out.</summary>
    public Task<List<string>> GetFavoriteMaps() => Guard(async () =>
        (await FavoriteMapsOf(Me)).Where(id => _catalog.FindMap(id) is not null).ToList());

    /// <summary>Marks a map of the catalog for the player, or takes the mark away; the marked maps after it.</summary>
    public Task<List<string>> SetFavoriteMap(string mapId, bool favorite) => Guard(async () =>
    {
        mapId ??= "";
        if (favorite && _catalog.FindMap(mapId) is null)
            throw new LobbyException("unknown_map", "There is no such map.");
        List<string> kept = await FavoriteMapsOf(Me);
        kept.Remove(mapId);
        if (favorite)
        {
            if (kept.Count >= MaxFavoriteMaps)
                throw new LobbyException("too_many_favorites", "A player marks 200 maps at most.");
            kept.Add(mapId);
        }
        string text = System.Text.Json.JsonSerializer.Serialize(kept);
        UserFavoriteMapsRecord? record = await _db.UserFavoriteMaps.FirstOrDefaultAsync(f => f.UserId == Me);
        if (record is null)
            _db.UserFavoriteMaps.Add(new UserFavoriteMapsRecord { UserId = Me, Text = text, UpdatedAt = DateTime.UtcNow });
        else
            (record.Text, record.UpdatedAt) = (text, DateTime.UtcNow);
        await _db.SaveChangesAsync();
        return kept.Where(id => _catalog.FindMap(id) is not null).ToList();
    });

    private async Task<List<string>> FavoriteMapsOf(Guid user)
    {
        UserFavoriteMapsRecord? record = await _db.UserFavoriteMaps.AsNoTracking().FirstOrDefaultAsync(f => f.UserId == user);
        return record is null ? new List<string>() : System.Text.Json.JsonSerializer.Deserialize<List<string>>(record.Text) ?? new List<string>();
    }

    public Task<bool> SendChat(string channel, string text) => Guard(async () =>
    {
        text = (text ?? "").Trim();
        if (text.Length is < 1 or > MaxChatLength)
            throw new LobbyException("invalid_message", "A message has 1 to 300 characters.");
        var message = new ChatMessage(channel, MyLogin, text, _time.GetUtcNow());
        // Nothing that the writer says reaches a player who banned him.
        IReadOnlyList<Guid> deaf = _bans.OwnersOf(Me);
        // The global channel, a language's and a game's reach everybody: each client shows the ones it has open.
        if (ChatChannels.IsOpen(channel))
        {
            if (!IsKnownOpenChannel(channel))
                throw new LobbyException("unknown_channel", "There is no such channel.");
            _history.Add(message);
            await Clients.AllExcept(_clients.ConnectionsOf(deaf)).Chat(message);
            return true;
        }
        if (ChatChannels.TryParseMatch(channel, out Guid matchId, out bool team))
        {
            IReadOnlyList<Guid> readers = _matches.ChatRecipients(Me, matchId, team);
            // The chat of a match is the active clients' of its readers, as its tickets.
            await Clients.Clients(_clients.ConnectionsOf(readers.Except(deaf))).Chat(message);
            return true;
        }
        RoomInfo? room = _rooms.RoomOf(Me);
        if (room is null || Group(room.Id) != channel)
            throw new LobbyException("not_in_room", "You are not in this room.");
        await Clients.GroupExcept(channel, _clients.ConnectionsOf(deaf)).Chat(message);
        return true;
    });

    /// <summary>The last messages of an open channel, the oldest first, for a player who opens it.</summary>
    public Task<IReadOnlyList<ChatMessage>> GetChatHistory(string channel) => Guard(() =>
    {
        if (channel is null || !ChatChannels.IsOpen(channel) || !IsKnownOpenChannel(channel))
            throw new LobbyException("unknown_channel", "There is no such channel.");
        var banned = _bans.Of(Me).Select(b => b.Login).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<ChatMessage> kept = _history.Of(channel);
        return Task.FromResult(banned.Count == 0 ? kept : kept.Where(m => !banned.Contains(m.From)).ToList());
    });

    /// <summary>The global channel, the channel of a language of the lobby, or of one of its games.</summary>
    private bool IsKnownOpenChannel(string channel)
    {
        if (channel == ChatChannels.Global)
            return true;
        string name = channel[(channel.IndexOf(':') + 1)..];
        return channel.StartsWith("lang:", StringComparison.Ordinal)
            ? ChatChannels.Languages.Contains(name)
            : name.Length > 0 && _games.All.Any(g => g.Id == name);
    }

    /// <summary>
    /// What the player played last, the latest first: the game, the map, the army, the color and the team of his last
    /// matches, one a map of a game. The lobby offers them first: the map of his last match in a new room, his army in it.
    /// </summary>
    public Task<RecentPlay> GetRecentPlay() => Guard(async () =>
    {
        var played = await _db.MatchPlayers.AsNoTracking()
            .Where(p => p.UserId == Me)
            .Join(_db.Matches.AsNoTracking().Where(m => m.StartedAt != null), p => p.MatchId, m => m.Id,
                (p, m) => new { m.Game, m.MapId, m.StartedAt, p.Army, p.Color, p.Team })
            .OrderByDescending(r => r.StartedAt)
            .Take(200)
            .ToListAsync();
        string fallback = _games.Default.Id;
        List<RecentMatch> matches = played
            .Select(r => new RecentMatch(r.Game.Length > 0 ? r.Game : fallback, r.MapId, r.Army, r.Color, r.Team))
            .DistinctBy(r => (r.Game, r.MapId))
            .Take(RecentPlay.Kept)
            .ToList();
        return new RecentPlay(matches);
    });

    /// <summary>
    /// The tickets of an account go to its active client alone (ActiveClients): two engines with one ticket take the slot
    /// of the match from each other. A client that was told SignedInElsewhere is closed already; this is for its calls on
    /// their way meanwhile.
    /// </summary>
    private void RefuseUnlessActive()
    {
        if (!_clients.IsActive(Me, Context.ConnectionId))
            throw new LobbyException("elsewhere", "Your lobby is open in another window or app.");
    }

    /// <summary>A player who is still in a match goes back to it or gives it up before he takes a room for the next one.
    /// A match of his alone against bots that waits for him while his game is closed does not hold him: the start of his
    /// next match ends it (Matches.StartAsync).</summary>
    private void RefuseWhileInMatch()
    {
        if (_matches.InMatch(Me) && !_matches.InHeldSoloMatch(Me))
            throw new LobbyException("in_match", "You are still in a match: go back to it or abandon it first.");
    }

    public Task<RoomInfo> CreateRoom(CreateRoomRequest request) => Guard(async () =>
    {
        RefuseWhileInMatch();
        // A new room is instead of the old one.
        await LeaveRoomInternal();
        RoomInfo room = _rooms.Create(Me, MyLogin, request);
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(room.Id));
        await Clients.All.RoomsChanged(_rooms.List());
        return room;
    });

    /// <summary>TheSuperHackers @feature tedovichka 21/12/2026 The saved games of the matches the player played (SavedGames).</summary>
    public Task<IReadOnlyList<SavedGameInfo>> GetSavedGames() => Guard(() => SavedGames.ListAsync(_db, Me, _matches.RunningMatches()));

    /// <summary>A room of a saved game, with the player in his place of its match: the others of the match join it.</summary>
    public Task<RoomInfo> ResumeSavedGame(Guid savedGameId) => Guard(async () =>
    {
        RefuseWhileInMatch();
        (SavedResume resume, MatchRecord match) = await SavedGames.ResumeOfAsync(_db, Me, savedGameId);
        if (_matches.RunningMatches().Contains(match.Id))
            throw new LobbyException("match_running", "The match of this save still runs: go back to it.");
        GameEntry game = _games.ForRoom(string.IsNullOrEmpty(match.Game) ? null : match.Game);
        GameMap map = _catalog.FindMap(match.MapId) ?? throw new LobbyException("unknown_map", "The map of this saved game is not here now.");
        string region = _catalog.FindRegion(match.Region) is not null ? match.Region : _options.Regions.FirstOrDefault()?.Id ?? match.Region;
        await LeaveRoomInternal();
        RoomInfo room = _rooms.CreateResume(Me, MyLogin, match.Name, game, map, region, resume);
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(room.Id));
        await Clients.All.RoomsChanged(_rooms.List());
        return room;
    });

    /// <summary>The player lets a saved game go: the lobby lists it no more.</summary>
    public Task<bool> DeleteSavedGame(Guid savedGameId) => Guard(async () =>
    {
        await SavedGames.DeleteAsync(_db, Me, savedGameId);
        return true;
    });

    public Task<RoomInfo> JoinRoom(Guid roomId, string? password) => Guard(async () =>
    {
        RefuseWhileInMatch();
        // Another room is instead of the one the player is in; their own room opens again.
        if (_rooms.RoomOf(Me) is RoomInfo current && current.Id != roomId)
            await LeaveRoomInternal();
        RoomInfo room = _rooms.Join(Me, MyLogin, roomId, password, host => _bans.Has(host, Me));
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(room.Id));
        await Clients.Group(Group(room.Id)).RoomChanged(room);
        await Clients.All.RoomsChanged(_rooms.List());
        return room;
    });

    /// <summary>TheSuperHackers @feature tedovichka 26/12/2026 The host removes a player from his room; the player may come again.</summary>
    public Task<bool> KickPlayer(Guid userId) => Guard(async () =>
    {
        if (_rooms.Kick(Me, userId) is not RoomInfo room)
            return false;
        await TellRemovedAsync(room, userId, banned: false);
        return true;
    });

    /// <summary>The player bans another one (BanList), who goes from the player's room at once; the player's bans after it.</summary>
    public Task<IReadOnlyList<BannedPlayer>> BanPlayer(Guid userId) => Guard(async () =>
    {
        // In the list first: one who comes in again meanwhile is refused.
        await _bans.AddAsync(_db, Me, userId, _time.GetUtcNow().UtcDateTime);
        if (_rooms.KickBanned(Me, userId) is RoomInfo room)
            await TellRemovedAsync(room, userId, banned: true);
        return _bans.Of(Me);
    });

    /// <summary>The player takes a ban away; his bans after it.</summary>
    public Task<IReadOnlyList<BannedPlayer>> UnbanPlayer(Guid userId) => Guard(async () =>
    {
        await _bans.RemoveAsync(_db, Me, userId);
        return _bans.Of(Me);
    });

    /// <summary>The players whom the player banned, the latest first.</summary>
    public Task<IReadOnlyList<BannedPlayer>> GetBans() => Guard(() => Task.FromResult(_bans.Of(Me)));

    /// <summary>A player was removed from a room: his client leaves it and says why, and the others see his place free.</summary>
    private async Task TellRemovedAsync(RoomInfo room, Guid userId, bool banned)
    {
        if (_clients.ConnectionOf(userId) is string connection)
        {
            await Groups.RemoveFromGroupAsync(connection, Group(room.Id));
            await Clients.Client(connection).RoomClosed(room.Id);
            await Clients.Client(connection).RemovedFromRoom(room.Name, banned);
        }
        await Clients.Group(Group(room.Id)).RoomChanged(room);
        await Clients.All.RoomsChanged(_rooms.List());
    }

    public Task<bool> LeaveRoom() => Guard(async () =>
    {
        await LeaveRoomInternal();
        return true;
    });

    private async Task LeaveRoomInternal()
    {
        RoomInfo? room = _rooms.Leave(Me, out Guid? roomId);
        if (roomId is null)
            return;
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(roomId.Value));
        if (room is null)
            await Clients.Group(Group(roomId.Value)).RoomClosed(roomId.Value);
        else
            await Clients.Group(Group(roomId.Value)).RoomChanged(room);
        await Clients.All.RoomsChanged(_rooms.List());
    }

    public Task<RoomInfo> ChangeSlot(SlotChange change) => Guard(async () =>
    {
        RoomInfo room = _rooms.ChangeSlot(Me, change);
        await Clients.Group(Group(room.Id)).RoomChanged(room);
        return room;
    });

    public Task<RoomInfo> SetReady(bool ready) => Guard(async () =>
    {
        RoomInfo room = _rooms.SetReady(Me, ready);
        await Clients.Group(Group(room.Id)).RoomChanged(room);
        return room;
    });

    /// <summary>The host starts the game: the lobby starts a game server and sends every player a ticket for it.</summary>
    public Task<Guid> StartGame() => Guard(async () =>
    {
        Room room = _rooms.BeginStart(Me, _options.AllowSoloGames);
        RegionOptions region = _catalog.FindRegion(room.Region) ?? throw new LobbyException("unknown_region", "There is no such region.");
        IReadOnlyList<(Guid UserId, GameTicket Ticket)> tickets;
        try
        {
            tickets = await _matches.StartAsync(room, region);
        }
        catch
        {
            _rooms.CancelStart(room.Id);
            throw;
        }
        // Each ticket to its player's active client alone (ActiveClients), not to every window of his account.
        foreach ((Guid userId, GameTicket ticket) in tickets)
        {
            if (_clients.ConnectionOf(userId) is string connection)
                await Clients.Client(connection).GameStarting(ticket);
        }
        _rooms.Close(room.Id);
        await Clients.Group(Group(room.Id)).RoomClosed(room.Id);
        await Clients.All.RoomsChanged(_rooms.List());
        return tickets[0].Ticket.MatchId;
    });

    public Task<RoomInfo> SetBot(int slot, BotDifficulty? difficulty) => Guard(async () =>
    {
        RoomInfo room = _rooms.SetBot(Me, slot, difficulty);
        await Clients.Group(Group(room.Id)).RoomChanged(room);
        await Clients.All.RoomsChanged(_rooms.List());
        return room;
    });

    /// <summary>The player gives up the match he is still in, from the lobby, while his game is closed.</summary>
    public Task<bool> AbandonMatch() => Guard(() => _matches.AbandonAsync(Me));

    /// <summary>
    /// Which game the engine of the player's page runs now, and how far the page has the game of its room while it gets it:
    /// a mod that downloads, an engine that starts again with it. The page says it once it is connected and at each change.
    /// </summary>
    public Task<int> SetGame(string running, int progress) => Guard(async () =>
    {
        if (_rooms.SetGame(Me, running ?? "", progress) is RoomInfo room)
            await Clients.Group(Group(room.Id)).RoomChanged(room);
        return 0;
    });

    public Task<int> SetMapProgress(int percent) => Guard(async () =>
    {
        if (_rooms.SetMapProgress(Me, percent) is RoomInfo room)
            await Clients.Group(Group(room.Id)).RoomChanged(room);
        return 0;
    });

    /// <summary>What the checks of the player's page found in his room: why it cannot play, or null, and its round trip.</summary>
    public Task<int> SetChecks(string? problem, int roundTripMs) => Guard(async () =>
    {
        if (_rooms.SetChecks(Me, problem, roundTripMs) is RoomInfo room)
            await Clients.Group(Group(room.Id)).RoomChanged(room);
        return 0;
    });

    public Task<RoomInfo> SetSettings(RoomSettings settings) => Guard(async () =>
    {
        RoomInfo room = _rooms.SetSettings(Me, settings);
        await Clients.Group(Group(room.Id)).RoomChanged(room);
        await Clients.All.RoomsChanged(_rooms.List());
        return room;
    });

    public Task<RoomInfo> SetMap(string mapId) => Guard(async () =>
    {
        RoomInfo room = _rooms.SetMap(Me, mapId);
        await Clients.Group(Group(room.Id)).RoomChanged(room);
        await Clients.All.RoomsChanged(_rooms.List());
        return room;
    });

    public Task<RoomInfo> ChangeBot(int slot, SlotChange change) => Guard(async () =>
    {
        RoomInfo room = _rooms.ChangeBot(Me, slot, change);
        await Clients.Group(Group(room.Id)).RoomChanged(room);
        return room;
    });

    public Task<GameTicket> Spectate(Guid matchId) => Guard(() =>
    {
        RefuseUnlessActive();
        return Task.FromResult(_matches.Spectate(Me, MyLogin, matchId, host => _bans.Has(host, Me)));
    });

    /// <summary>WATCH of a replay: a game server plays it for this person, who gets the ticket of its spectator.</summary>
    public Task<GameTicket> WatchReplay(Guid replayId) => Guard(async () =>
    {
        RefuseUnlessActive();
        return await _matches.WatchReplayAsync(Me, MyLogin, replayId);
    });

    public Task<IReadOnlyList<MatchPlayerStatus>> GetMatchPlayers(Guid matchId) => Guard(() => Task.FromResult(_matches.Players(matchId)));

    public Task<MatchServerStatus> GetMatchServer(Guid matchId) => Guard(() => Task.FromResult(_matches.Server(matchId)));

    /// <summary>The ticket of the game this player is in, to start the game client again after it closed or crashed.</summary>
    public Task<GameTicket> Rejoin() => Guard(() =>
    {
        RefuseUnlessActive();
        return Task.FromResult(_matches.ActiveTicket(Me) ?? throw new LobbyException("no_game", "You are not in a game."));
    });
}

/// <summary>Answers pings on UDP, so clients can measure their latency to a region's game servers.</summary>
public sealed class PingService : BackgroundService
{
    private static readonly byte[] Magic = "PING"u8.ToArray();

    private readonly LobbyOptions _options;
    private readonly ILogger<PingService> _log;

    public PingService(IOptions<LobbyOptions> options, ILogger<PingService> log)
    {
        _options = options.Value;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.PingListenPort <= 0)
            return;
        UdpClient socket;
        try
        {
            socket = new UdpClient(new IPEndPoint(IPAddress.Any, _options.PingListenPort));
        }
        catch (SocketException exception)
        {
            // Without pings clients still work, they only cannot pick a region by latency.
            _log.LogWarning("Cannot answer pings on UDP port {Port}: {Error}", _options.PingListenPort, exception.Message);
            return;
        }
        using var owned = socket;
        _log.LogInformation("Answering pings on UDP port {Port}", _options.PingListenPort);
        while (!stoppingToken.IsCancellationRequested)
        {
            UdpReceiveResult received = await socket.ReceiveAsync(stoppingToken);
            // Only short pings with the magic are answered, so the port cannot amplify traffic.
            if (received.Buffer.Length is >= 4 and <= 64 && received.Buffer.AsSpan(0, 4).SequenceEqual(Magic))
                await socket.SendAsync(received.Buffer, received.RemoteEndPoint, stoppingToken);
        }
    }
}
