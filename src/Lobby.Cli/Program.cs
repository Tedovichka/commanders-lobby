// A console client of the lobby service, to try the whole flow before the interface inside the
// game exists: log in, make or join a room, start, watch a game, come back to a game.
//
//   lobby-cli --server http://127.0.0.1:5080 --game ./run-game-client.sh
//
// The game program gets the path of the client config that the ticket became as its only argument.

using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using Lobby.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using RegionInfo = Lobby.Contracts.RegionInfo;

var settings = new Dictionary<string, string>
{
    ["server"] = "http://127.0.0.1:5080",
    ["game"] = "./run-game-client.sh",
    ["dir"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "lobby-cli"),
};
for (int i = 0; i + 1 < args.Length; i += 2)
{
    if (args[i].StartsWith("--", StringComparison.Ordinal))
        settings[args[i][2..]] = args[i + 1];
}
Directory.CreateDirectory(settings["dir"]);

var cli = new LobbyCli(settings["server"], settings["game"], settings["dir"]);
await cli.RunAsync();

internal sealed class LobbyCli
{
    private readonly HttpClient _http;
    private readonly string _gameCommand;
    private readonly string _directory;
    private HubConnection? _hub;
    private string? _token;
    private UserProfile? _me;
    private RoomInfo? _room;
    private List<RoomInfo> _rooms = new();
    private List<MatchInfo> _matches = new();
    private string? _region;

    public LobbyCli(string server, string gameCommand, string directory)
    {
        _http = new HttpClient { BaseAddress = new Uri(server) };
        _gameCommand = gameCommand;
        _directory = directory;
    }

    private string SessionFile => Path.Combine(_directory, "session.txt");

    public async Task RunAsync()
    {
        Console.WriteLine("Lobby console. Type 'help' for the commands.");
        if (File.Exists(SessionFile))
        {
            _token = File.ReadAllText(SessionFile).Trim();
            if (!await TryConnectAsync())
                _token = null;
        }

        while (true)
        {
            Console.Write(_me is null ? "> " : $"{_me.Login}> ");
            string? line = Console.ReadLine();
            if (line is null)
                break;
            string[] words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
                continue;
            try
            {
                if (!await HandleAsync(words[0].ToLowerInvariant(), words[1..], line))
                    break;
            }
            catch (HubException exception)
            {
                Console.WriteLine("! " + exception.Message.Split("HubException: ").Last());
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or FormatException)
            {
                Console.WriteLine("! " + exception.Message);
            }
        }
        if (_hub is not null)
            await _hub.DisposeAsync();
    }

    private async Task<bool> HandleAsync(string command, string[] words, string line)
    {
        string Rest(int skip) => string.Join(' ', words.Skip(skip));
        switch (command)
        {
            case "help":
                Console.WriteLine("""
                    register <login> <password>   login <login> <password>   logout
                    regions   maps   rooms   games   state
                    create <map id> <room name>    join <number> [password]   leave
                    army <usa|china|gla|usa-superweapon|usa-laser|usa-airforce|china-tank|china-infantry|china-nuke|gla-toxin|gla-demolition|gla-stealth|random>
                    color <-1..7>   team <-1..3>   start-at <-1..>   ready   unready   start
                    watch <number>   rejoin   say <text>   quit
                    """);
                return true;
            case "quit":
            case "exit":
                return false;
            case "register":
            case "login":
            {
                if (words.Length < 2)
                    throw new FormatException($"{command} <login> <password>");
                string route = command == "register" ? LobbyRoutes.Register : LobbyRoutes.Login;
                object body = command == "register" ? new RegisterRequest(words[0], Rest(1)) : new LoginRequest(words[0], Rest(1));
                HttpResponseMessage response = await _http.PostAsJsonAsync(route, body);
                if (!response.IsSuccessStatusCode)
                {
                    ErrorResponse? error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
                    Console.WriteLine("! " + (error?.Message ?? response.StatusCode.ToString()));
                    return true;
                }
                AuthResponse auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
                _token = auth.Token;
                File.WriteAllText(SessionFile, _token);
                await TryConnectAsync();
                return true;
            }
            case "logout":
                if (_token is not null)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, LobbyRoutes.Logout);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                    await _http.SendAsync(request);
                }
                File.Delete(SessionFile);
                if (_hub is not null)
                    await _hub.DisposeAsync();
                (_hub, _token, _me, _room) = (null, null, null, null);
                Console.WriteLine("Logged out.");
                return true;
            case "regions":
                await PickRegionAsync(verbose: true);
                return true;
            case "maps":
                foreach (MapInfo map in (await _http.GetFromJsonAsync<List<MapInfo>>(LobbyRoutes.Maps))!)
                    Console.WriteLine($"  {map.Id,-24} {map.Name,-24} up to {map.MaxPlayers}");
                return true;
        }

        HubConnection hub = _hub ?? throw new InvalidOperationException("Log in first.");
        switch (command)
        {
            case "state":
            {
                LobbyState state = await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
                _me = state.Me;
                Console.WriteLine($"{state.Me.Login}: rating {state.Me.Rating}, {state.Me.Wins} won, {state.Me.Losses} lost. Online: {string.Join(", ", state.Online)}");
                if (state.ActiveGame is not null)
                    Console.WriteLine("You are in a game. 'rejoin' starts the game again.");
                return true;
            }
            case "rooms":
                _rooms = (await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Rooms.ToList();
                PrintRooms();
                return true;
            case "games":
                _matches = (await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Matches.ToList();
                for (int i = 0; i < _matches.Count; ++i)
                    Console.WriteLine($"  {i + 1}. {_matches[i].Name} on {_matches[i].MapName}: {string.Join(" vs ", _matches[i].Players)}, {_matches[i].State}, {_matches[i].Spectators} watching");
                if (_matches.Count == 0)
                    Console.WriteLine("  No games are running.");
                return true;
            case "create":
            {
                if (words.Length < 2)
                    throw new FormatException("create <map id> <room name>");
                string region = _region ?? await PickRegionAsync(verbose: false);
                _room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom, new CreateRoomRequest(Rest(1), words[0], region, null, new RoomSettings()));
                PrintRoom(_room);
                return true;
            }
            case "join":
            {
                if (_rooms.Count == 0)
                    _rooms = (await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Rooms.ToList();
                RoomInfo target = _rooms[int.Parse(words[0], CultureInfo.InvariantCulture) - 1];
                _room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.JoinRoom, target.Id, words.Length > 1 ? words[1] : null);
                PrintRoom(_room);
                return true;
            }
            case "leave":
                await hub.InvokeAsync<bool>(LobbyMethods.LeaveRoom);
                _room = null;
                return true;
            case "army":
                _room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Army: ParseArmy(words[0])));
                return true;
            case "color":
                _room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Color: int.Parse(words[0], CultureInfo.InvariantCulture)));
                return true;
            case "team":
                _room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(Team: int.Parse(words[0], CultureInfo.InvariantCulture)));
                return true;
            case "start-at":
                _room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.ChangeSlot, new SlotChange(StartPosition: int.Parse(words[0], CultureInfo.InvariantCulture)));
                return true;
            case "ready":
            case "unready":
                _room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetReady, command == "ready");
                return true;
            case "start":
                await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
                return true;
            case "watch":
            {
                if (_matches.Count == 0)
                    _matches = (await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState)).Matches.ToList();
                MatchInfo match = _matches[int.Parse(words[0], CultureInfo.InvariantCulture) - 1];
                LaunchGame(await hub.InvokeAsync<GameTicket>(LobbyMethods.Spectate, match.Id));
                return true;
            }
            case "rejoin":
                LaunchGame(await hub.InvokeAsync<GameTicket>(LobbyMethods.Rejoin));
                return true;
            case "say":
            {
                string channel = _room is null ? ChatChannels.Global : ChatChannels.ForRoom(_room.Id);
                await hub.InvokeAsync<bool>(LobbyMethods.SendChat, channel, line[(line.IndexOf(' ') + 1)..]);
                return true;
            }
            default:
                Console.WriteLine("Unknown command. Type 'help'.");
                return true;
        }
    }

    private async Task<bool> TryConnectAsync()
    {
        HubConnection hub = new HubConnectionBuilder()
            .WithUrl(new Uri(_http.BaseAddress!, LobbyRoutes.Hub), options => options.AccessTokenProvider = () => Task.FromResult(_token))
            .WithAutomaticReconnect()
            .Build();
        hub.On<ChatMessage>(nameof(ILobbyClient.Chat), m => Console.WriteLine($"\n[{(m.Channel == ChatChannels.Global ? "all" : "room")}] {m.From}: {m.Text}"));
        hub.On<RoomInfo>(nameof(ILobbyClient.RoomChanged), room =>
        {
            _room = room;
            PrintRoom(room);
        });
        hub.On<Guid>(nameof(ILobbyClient.RoomClosed), _ => _room = null);
        hub.On<IReadOnlyList<RoomInfo>>(nameof(ILobbyClient.RoomsChanged), rooms => _rooms = rooms.ToList());
        hub.On<IReadOnlyList<MatchInfo>>(nameof(ILobbyClient.MatchesChanged), matches => _matches = matches.ToList());
        hub.On<MatchInfo>(nameof(ILobbyClient.MatchChanged), match => Console.WriteLine($"\nGame {match.Name}: {match.State}"));
        hub.On<GameTicket>(nameof(ILobbyClient.GameStarting), ticket =>
        {
            Console.WriteLine($"\nThe game starts on {ticket.Host}:{ticket.Port}.");
            LaunchGame(ticket);
        });
        hub.On<MatchResult>(nameof(ILobbyClient.MatchEnded), result =>
        {
            Console.WriteLine($"\nGame over ({result.State}):");
            foreach (MatchPlayerResult player in result.Players)
                Console.WriteLine($"  {player.Login}: {(result.State != MatchState.Finished ? "no result" : player.Won ? "won" : "lost")}, rating {player.RatingBefore} -> {player.RatingAfter}");
        });
        try
        {
            await hub.StartAsync();
        }
        catch (HttpRequestException)
        {
            Console.WriteLine("The saved session expired. Log in again.");
            await hub.DisposeAsync();
            return false;
        }
        if (_hub is not null)
            await _hub.DisposeAsync();
        _hub = hub;
        LobbyState state = await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        (_me, _room, _rooms, _matches) = (state.Me, state.MyRoom, state.Rooms.ToList(), state.Matches.ToList());
        Console.WriteLine($"Logged in as {state.Me.Login}, rating {state.Me.Rating}. {state.Online.Count} online, {state.Rooms.Count} rooms, {state.Matches.Count} games.");
        if (state.ActiveGame is not null)
            Console.WriteLine("You are still in a game. 'rejoin' starts the game again.");
        return true;
    }

    /// <summary>Measures the ping to every region and keeps the lowest.</summary>
    private async Task<string> PickRegionAsync(bool verbose)
    {
        List<RegionInfo> regions = (await _http.GetFromJsonAsync<List<RegionInfo>>(LobbyRoutes.Regions))!;
        (string Id, double Ms) best = (regions[0].Id, double.MaxValue);
        foreach (RegionInfo region in regions)
        {
            double? ms = await PingAsync(GameClientConfig.HostFor(region.PingHost, _http.BaseAddress!), region.PingPort);
            if (verbose)
                Console.WriteLine($"  {region.Id,-10} {region.Name,-20} {(ms is null ? "no answer" : $"{ms:0} ms")}");
            if (ms is double value && value < best.Ms)
                best = (region.Id, value);
        }
        _region = best.Id;
        if (verbose)
            Console.WriteLine($"Region: {best.Id}");
        return best.Id;
    }

    private static async Task<double?> PingAsync(string host, int port)
    {
        using var udp = new UdpClient();
        double? best = null;
        for (int attempt = 0; attempt < 3; ++attempt)
        {
            byte[] probe = Encoding.ASCII.GetBytes("PING" + attempt.ToString(CultureInfo.InvariantCulture));
            long started = Stopwatch.GetTimestamp();
            try
            {
                await udp.SendAsync(probe, host, port);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await udp.ReceiveAsync(timeout.Token);
                double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                best = best is null ? ms : Math.Min(best.Value, ms);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException)
            {
            }
        }
        return best;
    }

    private static Army ParseArmy(string name) => name.ToLowerInvariant() switch
    {
        "usa" => Army.Usa,
        "china" => Army.China,
        "gla" => Army.Gla,
        "usa-superweapon" => Army.UsaSuperweapon,
        "usa-laser" => Army.UsaLaser,
        "usa-airforce" => Army.UsaAirForce,
        "china-tank" => Army.ChinaTank,
        "china-infantry" => Army.ChinaInfantry,
        "china-nuke" => Army.ChinaNuke,
        "gla-toxin" => Army.GlaToxin,
        "gla-demolition" => Army.GlaDemolition,
        "gla-stealth" => Army.GlaStealth,
        "random" => Army.Random,
        _ => throw new FormatException("Unknown army. Type 'help'."),
    };

    private void PrintRooms()
    {
        for (int i = 0; i < _rooms.Count; ++i)
        {
            RoomInfo room = _rooms[i];
            Console.WriteLine($"  {i + 1}. {room.Name} on {room.MapName}, host {room.Host}, {room.Players}/{room.MaxPlayers}{(room.HasPassword ? ", password" : "")}{(room.InGame ? ", starting" : "")}");
        }
        if (_rooms.Count == 0)
            Console.WriteLine("  No rooms. 'create <map id> <name>' makes one, 'maps' lists the maps.");
    }

    private static void PrintRoom(RoomInfo room)
    {
        Console.WriteLine($"\nRoom {room.Name} on {room.MapName} ({room.Region}), host {room.Host}:");
        foreach (SlotInfo slot in room.Slots.Where(s => s.State == SlotState.Player))
            Console.WriteLine($"  {slot.Index}. {slot.Login,-16} {slot.Army,-15} color {slot.Color,2} team {slot.Team,2} start {slot.StartPosition,2} {(slot.Ready || slot.IsHost ? "ready" : "not ready")}");
    }

    /// <summary>Writes the game client's config and starts the game with it.</summary>
    private void LaunchGame(GameTicket ticket)
    {
        string config = Path.Combine(_directory, $"client-{ticket.MatchId:N}{(ticket.Spectator ? "-spectator" : "")}.cfg");
        File.WriteAllText(config, GameClientConfig.Build(ticket, _http.BaseAddress!));

        var start = new ProcessStartInfo(_gameCommand) { UseShellExecute = false };
        start.ArgumentList.Add(config);
        try
        {
            Process.Start(start);
            Console.WriteLine($"Started the game with {config}.");
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Console.WriteLine($"! Could not start the game ({exception.Message}). Start it yourself with {config}.");
        }
    }
}
