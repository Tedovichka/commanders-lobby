using System.Globalization;
using System.Net.Http.Json;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lobby.Tests;

/// <summary>Records game server starts instead of starting processes. Tests write the status files themselves.</summary>
public sealed class FakeLauncher : IGameServerLauncher
{
    private readonly object _lock = new();
    private readonly List<(string Config, string Directory)> _launches = new();
    private readonly List<GameServerData> _games = new();
    private readonly List<FakeProcess> _processes = new();

    public IReadOnlyList<(string Config, string Directory)> Launches
    {
        get
        {
            lock (_lock)
                return _launches.ToList();
        }
    }

    /// <summary>The game of each launch, in their order.</summary>
    public IReadOnlyList<GameServerData> Games
    {
        get
        {
            lock (_lock)
                return _games.ToList();
        }
    }

    /// <summary>The games whose files the game servers lack: the lobby starts none of them here.</summary>
    public HashSet<string> Lacking { get; } = new();

    public bool Has(GameServerData game) => !Lacking.Contains(game.Id);

    /// <summary>The game servers in the order of their launches.</summary>
    public IReadOnlyList<FakeProcess> Processes
    {
        get
        {
            lock (_lock)
                return _processes.ToList();
        }
    }

    public IGameServerProcess Launch(string configPath, string directory, GameServerData game)
    {
        var process = new FakeProcess();
        lock (_lock)
        {
            _launches.Add((configPath, directory));
            _games.Add(game);
            _processes.Add(process);
        }
        return process;
    }

    public sealed class FakeProcess : IGameServerProcess
    {
        public bool HasExited { get; set; }

        public bool Killed { get; private set; }

        public void Kill()
        {
            Killed = true;
            HasExited = true;
        }
    }
}

/// <summary>The real clock, which a test moves ahead at once instead of waiting for it.</summary>
public sealed class MovableClock : TimeProvider
{
    private long _aheadTicks;

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _aheadTicks));

    public void Advance(TimeSpan by) => Interlocked.Add(ref _aheadTicks, by.Ticks);
}

/// <summary>A lobby on the folder of one before it, as the lobby service started again.</summary>
public sealed class RestartedLobbyFactory : LobbyFactory
{
    public RestartedLobbyFactory(string root, bool keep)
        : base(root, keep)
    {
    }
}

/// <summary>The lobby service in memory, with its own database file and game folder.</summary>
public class LobbyFactory : WebApplicationFactory<Program>
{
    private readonly string _root;
    private readonly bool _keep;

    public LobbyFactory()
        : this(Path.Combine(Path.GetTempPath(), "lobby-tests", Guid.NewGuid().ToString("N")), keep: false)
    {
    }

    /// <summary>A lobby on a folder of its own, or on that of a lobby before it, as the service started again: its
    /// database and the folders of its games. keep: the folder stays when this lobby goes, for the one after it.
    /// Protected: xUnit takes a fixture of one public constructor (RestartedLobbyFactory has this one).</summary>
    protected LobbyFactory(string root, bool keep)
    {
        _root = root;
        _keep = keep;
    }

    public string RootFolder => _root;

    // Each lobby of the tests, one a test class, which xUnit runs at once, takes 100 UDP ports of its own for its game
    // servers, as many as its MaxGames. A lobby keeps a game off a port that something else holds (FreePort of
    // Matches.cs): with one range for all of them, a test of the tunnel that held its game's port, or another lobby
    // that tried the same port at the same moment, moved the game of a third lobby to the next port, and the test of
    // the ports, which counts on its own lobby alone, failed now and then. From 40000, away from the nodes' 38300 on.
    private static int s_lobbies;
    private readonly int _firstPort = 40000 + 100 * (Interlocked.Increment(ref s_lobbies) - 1);

    public FakeLauncher Launcher { get; } = new();

    /// <summary>The folder of this lobby, which goes when the tests are done with it.</summary>
    protected string Root => _root;

    public string MatchesDirectory => Path.Combine(_root, "matches");

    public string ReportsDirectory => Path.Combine(_root, "reports");

    public string ReplaysDirectory => Path.Combine(_root, "replays");

    /// <summary>The custom map of maps.json, with small stand-in files.</summary>
    public const string CustomMapId = "destruction-station-32";
    public const string CustomMapFolder = "Destruction Station 32";

    public string CustomMapsDirectory => Path.Combine(_root, "custom-maps");

    /// <summary>The game folder of the game servers, which gets custom maps before a game.</summary>
    public string GameDirectory => Path.Combine(_root, "game");

    public static readonly byte[] CustomMapBytes = Enumerable.Range(0, 50000).Select(i => (byte)(i % 7)).ToArray();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_root);
        string customMap = Path.Combine(CustomMapsDirectory, CustomMapFolder);
        Directory.CreateDirectory(customMap);
        File.WriteAllBytes(Path.Combine(customMap, CustomMapFolder + ".map"), CustomMapBytes);
        File.WriteAllText(Path.Combine(customMap, CustomMapFolder + ".tga"), "preview");
        builder.UseSetting("Lobby:CustomMapsDirectory", CustomMapsDirectory);
        builder.UseSetting("Lobby:GameServer:GameDirectory", GameDirectory);
        builder.UseSetting("Lobby:Database:ConnectionString", "Data Source=" + Path.Combine(_root, "lobby.db"));
        builder.UseSetting("Lobby:GameServer:MatchesDirectory", MatchesDirectory);
        builder.UseSetting("Lobby:Reports:Directory", ReportsDirectory);
        builder.UseSetting("Lobby:Replays:Directory", ReplaysDirectory);
        // The tests of the list see the replays that no game server plays too; ListOnlyWatchable checks the default.
        builder.UseSetting("Lobby:Replays:ListAll", "true");
        builder.UseSetting("Lobby:AuthRequestsPerMinute", "100000");
        builder.UseSetting("Lobby:PingListenPort", "0");
        // Away from the ports of the game servers of a lobby that runs on this machine, for the tests of the tunnel, and
        // from those of the other lobbies of the tests.
        builder.UseSetting("Lobby:Regions:0:FirstPort", _firstPort.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("Lobby:Regions:0:LastPort", (_firstPort + 99).ToString(CultureInfo.InvariantCulture));
        // As many games at once as the tests start, whatever the processors of this machine.
        builder.UseSetting("Lobby:GameServer:MaxGames", "100");
        // Spectators see a second late, so the tests of the relay need not wait long.
        builder.UseSetting("Lobby:SpectatorDelaySeconds", "1");
        // The results come as soon as a game ends; EndShowTests keep the end that the game shows first.
        builder.UseSetting("Lobby:GameServer:EndShowSeconds", "0");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IGameServerLauncher>();
            services.AddSingleton<IGameServerLauncher>(Launcher);
        });
        Configure(builder);
    }

    /// <summary>More settings of a lobby for some of the tests.</summary>
    protected virtual void Configure(IWebHostBuilder builder)
    {
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (_keep)
            return;
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    public async Task<AuthResponse> RegisterAsync(string login, string password = "correct horse")
    {
        HttpResponseMessage response = await CreateClient().PostAsJsonAsync(LobbyRoutes.Register, new RegisterRequest(login, password));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    public async Task<HubConnection> ConnectAsync(string token)
    {
        HubConnection connection = HubAt(token, LobbyRoutes.Hub);
        await connection.StartAsync();
        return connection;
    }

    /// <summary>
    /// A connection of a client that names its page and how it connects (HubQuery), not started yet: the test gives it its
    /// handlers first, for the messages that come at once, as PlayingElsewhere. build: the script of the web lobby's build
    /// that the page runs, as the pages of the site name it (SiteBuild).
    /// </summary>
    public HubConnection Connection(string token, string page, string how = HubQuery.Open, string? build = null) =>
        HubAt(token, $"{LobbyRoutes.Hub}?{HubQuery.Client}={Uri.EscapeDataString(page)}&{HubQuery.Connect}={how}"
            + (build is null ? "" : $"&build={Uri.EscapeDataString(build)}"));

    private HubConnection HubAt(string token, string path) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(Server.BaseAddress, path), options =>
            {
                options.HttpMessageHandlerFactory = _ => Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
}

public static class Wait
{
    public static async Task<T> ForAsync<T>(TaskCompletionSource<T> source, int seconds = 10)
    {
        Task finished = await Task.WhenAny(source.Task, Task.Delay(TimeSpan.FromSeconds(seconds)));
        Assert.True(finished == source.Task, "The expected event did not arrive.");
        return await source.Task;
    }

    public static TaskCompletionSource<T> On<T>(HubConnection connection, string method, Func<T, bool>? match = null)
    {
        var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<T>(method, value =>
        {
            if (match is null || match(value))
                source.TrySetResult(value);
        });
        return source;
    }

    /// <summary>A message of the hub that has no arguments, as SignedInElsewhere, once it comes.</summary>
    public static TaskCompletionSource<bool> Told(HubConnection connection, string method)
    {
        var source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On(method, () => source.TrySetResult(true));
        return source;
    }

    /// <summary>Starts a connection that the hub may close at once, as that of a client told PlayingElsewhere: what it was
    /// told is what the test looks at.</summary>
    public static async Task StartRefusedAsync(HubConnection connection)
    {
        try
        {
            await connection.StartAsync();
        }
        catch (Exception)
        {
            // Closed before its start was over: the message came before, or the test says that it did not.
        }
    }
}
