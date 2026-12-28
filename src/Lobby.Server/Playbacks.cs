using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Lobby.Contracts;

namespace Lobby.Server;

// WATCH of a replay: a game server plays the replay for the spectator who asked, as a match without players
// (playReplay= of the engine, ServerReplay.h). Its broadcast goes through the relay of the lobby as that of any match,
// without the delay of the spectators. The game stands at its start until the relay has the spectator, then the lobby
// tells its game server (NodeMethods.WatchedGame, or <config>.watched here) and it plays. It ends with the replay, or
// when its spectator is gone for ReplayOptions.IdleSeconds. A playback holds a place of its node, as a match does, and
// counts nowhere else: not in the list of the matches, the status of the site or the ratings.
// The spectator pauses it, plays it faster and goes to another moment of it from the bar of the engine, which asks the relay
// (GET /relay/{match}/control/{user} with his ticket): the lobby writes the whole state into <config>.control, here or on
// the node (NodeMethods.PlaybackControl), which the game server reads ten times a second (NetAuthority/PlaybackControl.h).
public sealed partial class MatchManager
{
    /// <summary>The file of the game server here that its playback reads once a spectator watches.</summary>
    public const string WatchedFile = "server.cfg.watched";

    /// <summary>The spectator of a playback watches: its game server plays it (ServerReplay::isHeld of the engine).</summary>
    public static void WriteWatched(string directory) => File.WriteAllText(Path.Combine(directory, WatchedFile), "1\n");

    /// <summary>The file of the game server with the orders of the spectator of its playback.</summary>
    public const string ControlFile = "server.cfg.control";

    /// <summary>The speeds a playback plays at.</summary>
    public static readonly int[] PlaybackSpeeds = [1, 2, 4, 8];

    /// <summary>What the spectator of a playback asked so far: a new seek counts one more.</summary>
    private sealed record PlaybackOrder(bool Paused, int Speed, long SeekFrame, int SeekCount);

    private readonly ConcurrentDictionary<Guid, PlaybackOrder> _playbackOrders = new();

    /// <summary>The whole state for the game server, as NetAuthority::PlaybackControl reads it.</summary>
    private static string ControlText(PlaybackOrder order) =>
        string.Create(CultureInfo.InvariantCulture, $"paused {(order.Paused ? 1 : 0)}\nspeed {order.Speed}\nseek {order.SeekFrame} {order.SeekCount}\n");

    /// <summary>Writes the orders beside the config of a game server, whole: it never reads half of them.</summary>
    public static void WriteControl(string directory, string text)
    {
        string path = Path.Combine(directory, ControlFile);
        string part = path + "." + Guid.NewGuid().ToString("N") + ".part";
        File.WriteAllText(part, text);
        File.Move(part, path, overwrite: true);
    }

    /// <summary>
    /// An order of the spectator of a playback, with the ticket of its relay: to pause or play it at a speed, and to go to a
    /// logic frame. Comes back with the status of HTTP: 204 once it went to the game server.
    /// </summary>
    public async Task<int> ControlPlaybackAsync(Guid matchId, Guid userId, string ticket, bool paused, int speed, long? seekFrame)
    {
        if (!PlaybackSpeeds.Contains(speed) || seekFrame is < 0 or > uint.MaxValue)
            return StatusCodes.Status400BadRequest;
        ActiveMatch? match;
        lock (_lock)
            match = _active.GetValueOrDefault(matchId);
        if (match is null || !match.IsPlayback)
            return StatusCodes.Status404NotFound;
        if (!_relay.IsTicket(matchId, userId, ticket))
            return StatusCodes.Status403Forbidden;
        PlaybackOrder order = _playbackOrders.AddOrUpdate(matchId,
            _ => new PlaybackOrder(paused, speed, seekFrame ?? 0, seekFrame is null ? 0 : 1),
            (_, before) => new PlaybackOrder(paused, speed, seekFrame ?? before.SeekFrame, before.SeekCount + (seekFrame is null ? 0 : 1)));
        string text = ControlText(order);
        match.LastWatchedAt = Now;
        try
        {
            if (match.Node is string node)
                await _nodes.ControlPlaybackAsync(node, matchId, text);
            else if (match.Directory.Length > 0)
                WriteControl(match.Directory, text);
        }
        catch (IOException exception)
        {
            _log.LogWarning("The orders of the playback {Match} did not go to its game server: {Error}", matchId, exception.Message);
            return StatusCodes.Status503ServiceUnavailable;
        }
        return StatusCodes.Status204NoContent;
    }

    /// <summary>The same build: the same name, or one commit given as far as the shorter of the two, at least 7 hex digits.</summary>
    public static bool SameBuild(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
            return false;
        int shorter = Math.Min(a.Length, b.Length);
        return a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || (shorter >= 7 && string.Compare(a, 0, b, 0, shorter, StringComparison.OrdinalIgnoreCase) == 0);
    }

    private int PlaybackCount => _active.Values.Count(m => m.IsPlayback);

    /// <summary>The game of a replay, as games.json has it; null for a game this lobby has not.</summary>
    private GameEntry? GameOfReplay(ReplayRecord record) => _games.Find(record.Game.Length > 0 ? record.Game : _games.Default.Id);

    /// <summary>
    /// Whether a game server can play the replay now: one of its build that plays replays and has its game, on a node that
    /// does not drain or here, with the data the replay was played with. Its notes are the store's to check.
    /// </summary>
    public bool CanPlay(ReplayRecord record)
    {
        if (record.Build.Length == 0 || GameOfReplay(record) is not GameEntry game || !InWatchWindow(record))
            return false;
        // The lobby's build runs the data of its kit; an older release has that of its own, which its game server checks.
        if (SameBuild(record.Build, _options.Build) && record.DataChecksum.Length > 0 && game.DataChecksum.Length > 0
            && !record.DataChecksum.Equals(game.DataChecksum, StringComparison.OrdinalIgnoreCase))
            return false;
        lock (_lock)
            return PlaybackNodes(record.Build, game.Id, roomOnly: false).Count > 0 || PlaysHere(record.Build, game, roomOnly: false);
    }

    /// <summary>WATCH plays the replays of the last ReplayOptions.WatchDays days, or all of them with 0.</summary>
    private bool InWatchWindow(ReplayRecord record) =>
        _options.Replays.WatchDays <= 0 || record.PlayedAt >= Now - TimeSpan.FromDays(_options.Replays.WatchDays);

    /// <summary>
    /// The nodes that play replays of the build and carry the game: those whose own build it is first, then those that keep
    /// an older release of it. A node of a higher priority comes last: it is the small one that takes the matches first
    /// (NodeHello.Priority), and a playback takes the memory of several. The least busy first among those of a priority.
    /// Under the lock.
    /// </summary>
    private List<string> PlaybackNodes(string build, string game, bool roomOnly)
    {
        Dictionary<string, int> games = GamesOfNodes();
        return _nodes.All()
            .Where(n => n.Replays && !n.Draining && n.Carries(game, _games.Default.Id)
                && (SameBuild(n.Build, build) || n.ReplayBuilds?.Any(b => SameBuild(b, build)) == true))
            .Where(n => !roomOnly || games.GetValueOrDefault(n.Name) < n.MaxGames)
            .OrderBy(n => SameBuild(n.Build, build) ? 0 : 1)
            .ThenBy(n => n.Priority)
            .ThenBy(n => (double)games.GetValueOrDefault(n.Name) / Math.Max(1, n.MaxGames))
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .Select(n => n.Name)
            .ToList();
    }

    /// <summary>Whether the game servers of this service play the replay: of its build, with its game. Under the lock.</summary>
    private bool PlaysHere(string build, GameEntry game, bool roomOnly) =>
        _options.GameServer.Local && _options.Build.Length > 0 && SameBuild(_options.Build, build) && _launcher.Has(game.ServerData)
        && (!roomOnly || FreePort(_catalog.Regions[0]) > 0);

    /// <summary>The first free slot of game options, X in their list of slots, for the observer; -1 for none.</summary>
    private static int ObserverSlotOf(string options)
    {
        int start = options.IndexOf(";S=", StringComparison.Ordinal);
        if (start < 0)
            return -1;
        string[] entries = options[(start + 3)..].TrimEnd(';').TrimEnd(':').Split(':');
        return entries.Length == GameOptionsBuilder.MaxSlots ? Array.IndexOf(entries, "X") : -1;
    }

    /// <summary>
    /// WATCH: a game server plays the replay for this person, who gets the ticket of its spectator. His playback of before
    /// ends. Throws LobbyException where it cannot play.
    /// </summary>
    public async Task<GameTicket> WatchReplayAsync(Guid userId, string login, Guid replayId)
    {
        if (_replays is null || await _replays.FindAsync(replayId, CancellationToken.None) is not (ReplayRecord record, string replayPath)
            || !_replays.HasNotes(replayId))
            throw new LobbyException("unknown_replay", "There is no such replay to watch.");
        if (GameOfReplay(record) is not GameEntry game)
            throw new LobbyException("no_server_for_game", "No game server has the game of this replay now.");
        byte[] head = new byte[ReplayHeader.MaxBytes];
        int headLength;
        await using (var file = new FileStream(replayPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            headLength = await file.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false);
        string options = ReplayHeader.TryRead(head.AsSpan(0, headLength))?.GameOptions ?? "";
        int observerSlot = ObserverSlotOf(options);
        if (observerSlot < 0)
            throw new LobbyException("no_spectators", "This replay has no room for a spectator.");

        foreach (ActiveMatch before in ActivePlaybacksOf(userId))
            await EndPlaybackAsync(before, "its spectator watches another replay");

        RegionOptions region = _catalog.Regions[0];
        Guid matchId = Guid.NewGuid();
        int port = 0;
        ActiveMatch match;
        lock (_lock)
        {
            if (PlaybackCount >= Math.Max(0, _options.Replays.MaxPlaybacks))
                throw new LobbyException("no_server", "All game servers for replays are busy.");
            string? node = PlaybackNodes(record.Build, game.Id, roomOnly: true).FirstOrDefault();
            if (node is null)
            {
                port = PlaysHere(record.Build, game, roomOnly: true) ? FreePort(region) : 0;
                if (port == 0)
                    throw PlaybackNodes(record.Build, game.Id, roomOnly: false).Count > 0 || PlaysHere(record.Build, game, roomOnly: false)
                        ? new LobbyException("no_server", "All game servers are busy.")
                        : new LobbyException("replay_build_gone", "No game server of the build of this replay runs now.");
            }
            match = new ActiveMatch
            {
                Id = matchId,
                Name = "",
                MapName = record.MapName,
                MapId = record.MapId,
                Game = game.Id,
                Region = region,
                Port = port,
                Node = node,
                Directory = Path.GetFullPath(Path.Combine(_options.GameServer.MatchesDirectory, matchId.ToString("N"))),
                GameOptions = options,
                ObserverSlot = observerSlot,
                // What its spectator joins with: what the match ran on, else what this lobby runs, which is its build.
                Build = record.Build,
                EnginePath = record.EnginePath.Length > 0 ? record.EnginePath : CurrentEnginePath(),
                GameIndex = record.GameIndex.Length > 0 ? record.GameIndex : PinnedIndex(game),
                GameVersion = record.GameVersion.Length > 0 ? record.GameVersion : game.Version,
                DataChecksum = record.DataChecksum.Length > 0 ? record.DataChecksum : game.DataChecksum,
                Players = new(),
                BroadcastToken = NewToken(),
                SpectatorDelaySeconds = 0,
                Rated = false,
                LaunchedAt = Now,
                ReplayId = replayId,
            };
            _active[matchId] = match;
        }

        try
        {
            Directory.CreateDirectory(match.Directory);
            _relay.Open(match.Id, match.BroadcastToken!, 0);
            MapInfo? custom = _catalog.FindMap(record.MapId) is GameMap map && map.Custom ? _catalog.InfoOf(map) : null;
            if (match.Node is null)
            {
                string played = Path.Combine(match.Directory, NodeAgent.PlayedReplayFile);
                File.Copy(replayPath, played, overwrite: true);
                File.Copy(_replays.NotesPathOf(replayId), played + ".notes", overwrite: true);
                string keys = played + ReplayKeys.FolderSuffix;
                foreach (string name in _replays.KeysOf(replayId) ?? [])
                {
                    Directory.CreateDirectory(keys);
                    File.Copy(Path.Combine(_replays.KeyFolderOf(replayId), name), Path.Combine(keys, name), overwrite: true);
                }
                string notes = await File.ReadAllTextAsync(played + ".notes");
                string configPath = Path.Combine(match.Directory, "server.cfg");
                await File.WriteAllTextAsync(configPath, PlaybackConfig(match) + NodeGameConfig.ReplayLines(played, notes));
                if (_catalog.FindMap(record.MapId) is GameMap own)
                    InstallCustomMap(own);
                match.Process = _launcher.Launch(configPath, match.Directory, game.ServerData);
            }
            else
            {
                await StartPlaybackOnNodeAsync(match, record.Build, custom);
            }
        }
        catch (Exception exception) when (exception is not LobbyException)
        {
            _log.LogError(exception, "Could not play replay {Replay}", replayId);
            lock (_lock)
                _active.Remove(match.Id);
            _relay.Close(match.Id);
            throw new LobbyException("server_failed", "The game server did not start.");
        }

        _log.LogInformation("Replay {Replay} plays as game {Match} on {Server} for {User}", replayId, match.Id,
            match.Node is string on ? "node " + on : "port " + port, userId);
        lock (_lock)
        {
            match.Spectators.Add(userId);
            string ticket = _relay.TicketFor(match.Id, userId) ?? throw new LobbyException("server_failed", "The game server did not start.");
            string observed = GameOptionsBuilder.WithObserver(options, observerSlot, login);
            return Ticket(match, ticket, observerSlot, observed, spectator: true) with { RelayPath = $"/relay/{match.Id:N}/watch/{userId:N}" };
        }
    }

    private List<ActiveMatch> ActivePlaybacksOf(Guid userId)
    {
        lock (_lock)
            return _active.Values.Where(m => m.IsPlayback && m.Spectators.Contains(userId)).ToList();
    }

    /// <summary>The config of a playback: no players, the broadcast without a delay, and how long it stands for its spectator.
    /// The replay and the settings of its notes follow, from the node or from WatchReplayAsync.</summary>
    private string PlaybackConfig(ActiveMatch match)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"# Written by the lobby service for the playback {match.Id:N} of replay {match.ReplayId:N}");
        if (match.Node is null)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"port={match.Port}");
            if (_options.GameServer.Tunnel)
                text.AppendLine("bindAddress=127.0.0.1");
            if (_relay.UploadUrl(match.Id) is string relay)
                text.AppendLine("broadcast=" + relay);
            text.AppendLine("statusFile=" + match.StatusPath);
        }
        text.AppendLine("gameOptions=" + match.GameOptions);
        text.AppendLine("broadcastToken=" + match.BroadcastToken);
        text.AppendLine("spectatorDelaySeconds=0");
        text.AppendLine(CultureInfo.InvariantCulture, $"waitForPlayersSeconds={Math.Max(10, _options.Replays.WaitSeconds)}");
        if (match.Node is null)
            text.Append(_settingLines);
        return text.ToString();
    }

    /// <summary>Has a node of the build play the replay, and another one when that one cannot.</summary>
    private async Task StartPlaybackOnNodeAsync(ActiveMatch match, string build, MapInfo? custom)
    {
        var tried = new HashSet<string>();
        while (match.Node is string node)
        {
            tried.Add(node);
            match.Process = new NodeProcess(_nodes, node, match.Id, Now);
            string config = PlaybackConfig(match);
            try
            {
                await _nodes.StartAsync(node, new NodeGame(match.Id, config, custom, match.Game, Replay: match.ReplayId, Build: build), CancellationToken.None);
                await File.WriteAllTextAsync(Path.Combine(match.Directory, "server.cfg"), config + "node=" + node + "\n");
                return;
            }
            catch (Exception exception) when (exception is not LobbyException)
            {
                _log.LogWarning("Node {Node} did not play replay {Replay}: {Error}", node, match.ReplayId, exception.Message);
                lock (_lock)
                    match.Node = PlaybackNodes(build, match.Game, roomOnly: true).FirstOrDefault(n => !tried.Contains(n));
            }
        }
        throw new InvalidOperationException("No node played the replay.");
    }

    /// <summary>
    /// A playback, once a second with its status: its game server plays once the relay has its spectator; the end of the
    /// game shows to him for EndShowSeconds, then the results; a playback whose spectator is gone ends.
    /// </summary>
    private async Task TendPlaybackAsync(ActiveMatch match, GameStatus status, bool exited, bool silent)
    {
        if (_relay.WatcherCount(match.Id) > 0)
        {
            match.LastWatchedAt = Now;
            if (!match.Watched)
            {
                match.Watched = true;
                if (match.Node is string node)
                    await _nodes.WatchedAsync(node, match.Id);
                else
                    WriteWatched(match.Directory);
            }
        }
        // A playback that goes back stands at its end for its spectator, who may go back from there: it ends when he goes.
        bool goesBack = status.Playback?.Back == true;
        if (!goesBack && status.GameOver && status.State == "running" && match.LastWatchedAt is DateTime seen && Now - seen < TimeSpan.FromSeconds(5))
        {
            match.EndSeenAt ??= Now;
            if (!match.QuickEnd && Now - match.EndSeenAt.Value < TimeSpan.FromSeconds(_options.GameServer.EndShowSeconds))
                return;
        }
        if ((status.GameOver && !goesBack) || status.State is "finished" or "abandoned")
        {
            await FinishPlaybackAsync(match, status, serverFailed: false);
            return;
        }
        if (exited || silent)
        {
            if (!exited)
                Stop(match.Process);
            await FinishPlaybackAsync(match, status, serverFailed: true);
            return;
        }
        if (match.Watched && Now - (match.LastWatchedAt ?? match.LaunchedAt) > TimeSpan.FromSeconds(Math.Max(5, _options.Replays.IdleSeconds)))
            await EndPlaybackAsync(match, "its spectator is gone");
    }

    /// <summary>
    /// The builds that WATCH needs, which the nodes keep the releases of: those of the replays with notes of the last
    /// WatchDays days, or of all of them with 0.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReplayBuildsAsync(CancellationToken cancel)
    {
        if (_replays is null)
            return [];
        DateTime? since = _options.Replays.WatchDays > 0 ? Now - TimeSpan.FromDays(_options.Replays.WatchDays) : null;
        return await _replays.BuildsAsync(since, cancel);
    }

    /// <summary>A playback that nobody watches any more ends now, without results.</summary>
    private async Task EndPlaybackAsync(ActiveMatch match, string why)
    {
        _log.LogInformation("The playback {Match} of replay {Replay} ends: {Why}", match.Id, match.ReplayId, why);
        Stop(match.Process);
        match.Spectators.Clear();
        await FinishPlaybackAsync(match, match.LastStatus, serverFailed: true);
    }

    /// <summary>
    /// The end of a playback: its spectator, while he watches, gets the results of the game as the replay played them, the
    /// numbers of each player and who won. Nothing goes to the database: the match was counted when it was played.
    /// </summary>
    private async Task FinishPlaybackAsync(ActiveMatch match, GameStatus? status, bool serverFailed)
    {
        lock (_lock)
        {
            if (!_active.Remove(match.Id))
                return;
        }
        _playbackOrders.TryRemove(match.Id, out _);
        bool gameOver = status?.GameOver == true;
        var results = new List<MatchPlayerResult>();
        foreach (GameOptionsBuilder.SlotEntry slot in GameOptionsBuilder.ReadSlots(match.GameOptions))
        {
            PlayerStats? stats = status?.Players.FirstOrDefault(p => p.Slot == slot.Slot)?.ToStats();
            bool won = gameOver && status!.Players.Any(p => p.Slot == slot.Slot && p.Victorious && !p.Defeated);
            results.Add(new MatchPlayerResult(slot.Bot is null ? slot.Name : "", won, 0, 0, stats, slot.Bot, slot.Army, slot.Color,
                TimelineOf(match, slot.Slot, stats)));
        }
        MatchState final = gameOver && !serverFailed ? MatchState.Finished : MatchState.Abandoned;
        _log.LogInformation("The playback {Match} of replay {Replay} ended: {State}", match.Id, match.ReplayId, final);
        var result = new MatchResult(match.Id, final, results, false, serverFailed, Game: match.Game, Watched: true);
        // Only to one who still watches, or still waits for a playback that never began: one who left it is in the lobby, or
        // in another game.
        bool watching = (match.LastWatchedAt is DateTime seen && Now - seen < TimeSpan.FromSeconds(10)) || !match.Watched;
        foreach (Guid spectator in watching ? match.Spectators : [])
        {
            if (ClientOf(spectator) is ILobbyClient client)
                await client.MatchEnded(result);
        }
        _relay.Close(match.Id);
        Release(match, serverFailed);
    }
}
