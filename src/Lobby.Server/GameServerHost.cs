using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

public static class GameServerLaunchers
{
    /// <summary>
    /// The launcher of the GameServer options: with Host, the games start in forks of one host of game servers,
    /// which this service runs; else each in a process of its own.
    /// </summary>
    public static IServiceCollection AddGameServerLauncher(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ProcessGameServerLauncher>();
        if (configuration.GetValue<bool>($"{LobbyOptions.Section}:GameServer:Host"))
        {
            services.AddSingleton<HostGameServerLauncher>();
            services.AddSingleton<IGameServerLauncher>(s => s.GetRequiredService<HostGameServerLauncher>());
            services.AddHostedService(s => s.GetRequiredService<HostGameServerLauncher>());
        }
        else
        {
            services.AddSingleton<IGameServerLauncher>(s => s.GetRequiredService<ProcessGameServerLauncher>());
        }
        return services;
    }

    private static readonly string[] SecretWords = { "KEY", "TOKEN", "SECRET", "PASSWORD" };

    /// <summary>
    /// The game servers get the environment of this service without its secrets: the key of a node (Node__Key), the keys
    /// of the nodes of a lobby (Lobby__NodeKeys__0 and on), the token of the tunnel of Cloudflare (CLOUDFLARE_TUNNEL_TOKEN),
    /// the database of the lobby, and whatever else has a key, a token, a secret or a password in its name. A game server
    /// needs none of them, and one that someone broke into through a game finds none.
    /// </summary>
    public static void RemoveSecrets(IDictionary<string, string?> environment)
    {
        foreach (string name in environment.Keys.Where(IsSecret).ToList())
            environment.Remove(name);
    }

    public static bool IsSecret(string name) =>
        SecretWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase))
        || name.Replace(":", "__").StartsWith("Lobby__Database__", StringComparison.OrdinalIgnoreCase);

    /// <summary>The variable that tells run-game-server.sh the -mod folder of the game: empty for none, as Zero Hour 1.04.</summary>
    public const string ModVariable = "GAME_MOD";

    /// <summary>The variable that names the loose paths of the Zero Hour folder that the game server must not see, one on each line.</summary>
    public const string HideVariable = "GAME_HIDE";

    /// <summary>
    /// The variable that tells run-game-server.sh --host the folder of the matches, whose games the host reads and writes:
    /// its socket may lie elsewhere, where their path is too long for a socket.
    /// </summary>
    public const string MatchesVariable = "GAME_MATCHES";

    /// <summary>The game of a game server, or of a host of game servers, in its environment.</summary>
    public static void SetGame(IDictionary<string, string?> environment, GameServerData game)
    {
        environment[ModVariable] = game.Mod;
        environment[HideVariable] = game.Hide;
    }

    /// <summary>The -mod folder of a game on this machine: absolute, or under the folder of the game server's command.</summary>
    public static string ModFolder(GameServerOptions options, GameServerData game)
    {
        if (Path.IsPathRooted(game.Mod))
            return game.Mod;
        string command = Path.IsPathRooted(options.Command) || options.Command.Contains('/') ? Path.GetFullPath(options.Command) : "";
        string folder = command.Length > 0 ? Path.GetDirectoryName(command)! : string.IsNullOrEmpty(options.WorkingDirectory) ? "." : options.WorkingDirectory;
        return Path.GetFullPath(Path.Combine(folder, game.Mod));
    }

    /// <summary>Whether the game servers of this machine have the game: one without a mod, or one whose -mod folder is here.</summary>
    public static bool HasMod(GameServerOptions options, GameServerData game) => game.Mod.Length == 0 || Directory.Exists(ModFolder(options, game));
}

/// <summary>
/// Starts each game in a fork of a host of game servers (GameServer.Host) of its game, which loads that game once: a game
/// starts without loading it again, and shares the memory of the loaded game with the host and the other games. There is a
/// host for each -mod folder: the one of the default game runs as long as this service and comes back when it goes. The
/// others start with a game of theirs and end once they had none for a while (GameServerOptions.HostIdleMinutes), as each
/// holds the memory of its game: a node where many games were played filled its memory with them. One that goes before
/// stays away until the next game of its own. The games of a host run on without it. While it loads, or when it does not
/// start, the games start as processes of their own.
/// </summary>
public sealed class HostGameServerLauncher : BackgroundService, IGameServerLauncher
{
    /// <summary>A host that goes before it is ready this many times in a row is not started again.</summary>
    public const int Attempts = 3;

    /// <summary>The host of the default game that goes sooner than this after it was ready waits longer and longer to start again.</summary>
    private static readonly TimeSpan SteadyAfter = TimeSpan.FromMinutes(1);

    // The longest path of a Unix socket, with its end.
    private const int MaxSocketPath = 104;

    /// <summary>The host of game servers of one game, by its -mod folder.</summary>
    private sealed class Host
    {
        public required GameServerData Game { get; init; }
        public required string SocketPath { get; init; }
        public required string LogPath { get; init; }
        /// <summary>The note of its process (ServerProcesses).</summary>
        public string NotePath => Path.ChangeExtension(LogPath, ".pid");
        public volatile bool Ready;
        public volatile int ProcessId;
        /// <summary>Its runs, from its start on: done once this service stops, or once it gave up. Null while no game wants it.</summary>
        public Task? Running;
        /// <summary>Held while a game starts in it, and while it ends for want of games: no game starts in one that ends.</summary>
        public readonly object Gate = new();
        /// <summary>The games of its game that this service started, in it or as processes of their own: for a host that ends without any.</summary>
        public readonly List<Fork> Games = new();
        /// <summary>Environment.TickCount64 of when it was last ready, started a game or had one.</summary>
        public long LastUse;
    }

    private readonly GameServerOptions _options;
    private readonly ProcessGameServerLauncher _processes;
    private readonly ILogger<HostGameServerLauncher> _log;
    private readonly string _folder;
    private readonly GameServerData _boot;
    private readonly object _lock = new();
    private readonly Dictionary<string, Host> _hosts = new(StringComparer.Ordinal);
    private CancellationToken _stop;
    private bool _running;

    public HostGameServerLauncher(IOptions<LobbyOptions> options, ProcessGameServerLauncher processes, ILogger<HostGameServerLauncher> log,
        GameCatalog? games = null)
    {
        _options = options.Value.GameServer;
        _processes = processes;
        _log = log;
        _folder = Path.GetFullPath(_options.MatchesDirectory);
        _boot = games?.Default.ServerData ?? GameServerData.Default;
        SocketPath = HostOf(_boot).SocketPath;
    }

    /// <summary>The socket of the host of the default game.</summary>
    public string SocketPath { get; }

    /// <summary>The host of the default game is up and takes games.</summary>
    public bool IsReady => IsReadyFor(_boot);

    /// <summary>The process of the host of the default game, 0 while none runs.</summary>
    public int HostProcessId => HostProcessIdOf(_boot);

    /// <summary>The host of the game is up and takes games.</summary>
    public bool IsReadyFor(GameServerData game) => Existing(game)?.Ready == true;

    /// <summary>The process of the host of the game, 0 while none runs.</summary>
    public int HostProcessIdOf(GameServerData game) => Existing(game)?.ProcessId ?? 0;

    /// <summary>The games of these -mod folders have a host now, ready or not.</summary>
    public IReadOnlyList<string> Hosts
    {
        get
        {
            lock (_lock)
                return _hosts.Where(h => h.Value.Running is not null).Select(h => h.Key).ToList();
        }
    }

    public bool Has(GameServerData game) => _processes.Has(game);

    private Host? Existing(GameServerData game)
    {
        lock (_lock)
            return _hosts.GetValueOrDefault(game.Mod);
    }

    /// <summary>
    /// The host of the game's -mod folder, made if there is none: the default game's at host.sock, the others at host-id.sock,
    /// in the folder of the matches, or in a folder of this service under the temporary folder where that path is too long for
    /// a socket.
    /// </summary>
    private Host HostOf(GameServerData game)
    {
        lock (_lock)
        {
            if (_hosts.TryGetValue(game.Mod, out Host? host))
                return host;
            string name = game.Mod == _boot.Mod ? "host" : "host-" + game.Id;
            string socket = Path.Combine(_folder, name + ".sock");
            if (Encoding.UTF8.GetByteCount(socket) >= MaxSocketPath)
                socket = Path.Combine(Path.GetTempPath(), FormattableString.Invariant($"commanders-{Environment.ProcessId}"), name + ".sock");
            host = new Host { Game = game, SocketPath = socket, LogPath = Path.Combine(_folder, name + ".log") };
            _hosts[game.Mod] = host;
            return host;
        }
    }

    /// <summary>The host of the game, started now if it does not run yet; null before this service runs.</summary>
    private Host? StartedHost(GameServerData game)
    {
        Host host = HostOf(game);
        lock (_lock)
        {
            if (!_running)
                return null;
            // One that gave up stays so: its games start on their own.
            if (host.Running is null)
            {
                _log.LogInformation("A game of {Game} starts the host of its game servers", game.Id);
                host.Running = Task.Run(() => KeepHostAsync(host, _stop));
            }
            return host;
        }
    }

    public IGameServerProcess Launch(string configPath, string directory) => Launch(configPath, directory, _boot);

    public IGameServerProcess Launch(string configPath, string directory, GameServerData game)
    {
        if (StartedHost(game) is not Host host)
            return _processes.Launch(configPath, directory, game);
        lock (host.Gate)
        {
            IGameServerProcess started = LaunchIn(host, configPath, directory) ?? _processes.Launch(configPath, directory, game);
            if (EndsWithoutGames(host))
            {
                host.Games.RemoveAll(before => before.HasExited);
                host.Games.Add(new Fork(started.ProcessId));
                host.LastUse = Environment.TickCount64;
            }
            return started;
        }
    }

    /// <summary>Starts the game in a fork of its host; null when the host is not ready, or did not start it.</summary>
    private Fork? LaunchIn(Host host, string configPath, string directory)
    {
        if (!host.Ready)
            return null;
        try
        {
            string reply = Ask(host, $"start {configPath}\t{Path.Combine(directory, "launcher.log")}");
            if (reply.StartsWith("ok ", StringComparison.Ordinal) && int.TryParse(reply.AsSpan(3), out int pid))
            {
                _log.LogInformation("Started game server {Pid} of {Game} in its host with {Config}", pid, host.Game.Id, configPath);
                ServerProcesses.EndsAsThisOne(pid);
                ServerProcesses.Note(Path.Combine(directory, ServerProcesses.NoteFile), pid);
                return new Fork(pid);
            }
            _log.LogWarning("The host of {Game} did not start the game with {Config}: {Reply}", host.Game.Id, configPath, reply);
        }
        catch (Exception e) when (e is SocketException or IOException)
        {
            _log.LogWarning(e, "The host of {Game} did not answer; the game with {Config} starts on its own", host.Game.Id, configPath);
        }
        return null;
    }

    /// <summary>One line to the host of the default game and its answer.</summary>
    public string Ask(string line) => Ask(HostOf(_boot), line);

    /// <summary>One line to the host of the game and its answer.</summary>
    public string Ask(GameServerData game, string line) => Ask(HostOf(game), line);

    private static string Ask(Host host, string line)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.SendTimeout = 5000;
        socket.ReceiveTimeout = 5000;
        socket.Connect(new UnixDomainSocketEndPoint(host.SocketPath));
        socket.Send(Encoding.UTF8.GetBytes(line + "\n"));
        // To the end of the line: a fork may keep the connection open.
        var answer = new List<byte>();
        var buffer = new byte[256];
        int read;
        while (!answer.Contains((byte)'\n') && (read = socket.Receive(buffer)) > 0)
            answer.AddRange(buffer.AsSpan(0, read));
        string text = Encoding.UTF8.GetString(answer.ToArray());
        int end = text.IndexOf('\n');
        return (end < 0 ? text : text[..end]).Trim();
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        Directory.CreateDirectory(_folder);
        Host boot = HostOf(_boot);
        lock (_lock)
        {
            _stop = stop;
            _running = true;
            // The default game's host loads at once: most games are of it.
            boot.Running = Task.Run(() => KeepHostAsync(boot, stop));
        }
        try
        {
            await Task.Delay(Timeout.Infinite, stop);
        }
        catch (OperationCanceledException)
        {
        }
        Task[] hosts;
        lock (_lock)
        {
            _running = false;
            hosts = _hosts.Values.Select(h => h.Running ?? Task.CompletedTask).ToArray();
        }
        await Task.WhenAll(hosts);
    }

    /// <summary>
    /// Runs the host of a game until this service stops: the one of the default game again and again while it comes up,
    /// another until it was ready and went, for the next game of its own to start it anew.
    /// </summary>
    private async Task KeepHostAsync(Host host, CancellationToken stop)
    {
        int failures = 0;
        int shortRuns = 0;
        EndHostBefore(host);
        while (!stop.IsCancellationRequested)
        {
            TimeSpan? ready = await RunHostAsync(host, stop);
            if (stop.IsCancellationRequested)
                break;
            if (ready is not null && !IsBoot(host))
            {
                lock (_lock)
                    host.Running = null;
                return;
            }
            failures = ready is not null ? 0 : failures + 1;
            shortRuns = ready >= SteadyAfter ? 0 : Math.Min(shortRuns + 1, 6);
            if (failures >= Attempts)
            {
                _log.LogError("The host of game servers of {Game} did not start {Attempts} times, see {Log}; its games start as processes of their own",
                    host.Game.Id, Attempts, host.LogPath);
                return;
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5 << shortRuns), stop);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private bool IsBoot(Host host) => host.Game.Mod == _boot.Mod;

    /// <summary>A host ends once it had no game for long, but for the one of the default game: most games are of it.</summary>
    private bool EndsWithoutGames(Host host) => _options.HostIdleMinutes > 0 && !IsBoot(host);

    /// <summary>Whether the host had no game for GameServerOptions.HostIdleMinutes; it takes none from then on, for its end.</summary>
    private bool EndsIdle(Host host)
    {
        lock (host.Gate)
        {
            host.Games.RemoveAll(game => game.HasExited);
            if (host.Games.Count > 0)
                host.LastUse = Environment.TickCount64;
            if (!host.Ready || Environment.TickCount64 - host.LastUse < _options.HostIdleMinutes * 60_000)
                return false;
            host.Ready = false;
            return true;
        }
    }

    /// <summary>
    /// Ends the host that an earlier run of this service left behind, as one that the kernel stopped for its memory does: the
    /// host of a service that did not stop it runs for good, and each holds the memory of the game. Its games run on.
    /// </summary>
    private void EndHostBefore(Host host)
    {
        int pid = ServerProcesses.Noted(host.NotePath);
        if (pid == 0)
            return;
        var games = new HashSet<int>(Directory.EnumerateDirectories(_folder)
            .Select(folder => ServerProcesses.Noted(Path.Combine(folder, ServerProcesses.NoteFile))));
        int ended = ServerProcesses.EndTree(pid, games);
        _log.LogWarning("The host of game servers of {Game} before this service still ran, {Pid}: {Count} processes ended, its games run on",
            host.Game.Id, pid, ended);
    }

    /// <summary>Runs the host until it goes, has had no game for long, or this service stops; how long it was ready, null if never.</summary>
    private async Task<TimeSpan?> RunHostAsync(Host host, CancellationToken stop)
    {
        var start = new ProcessStartInfo(_options.Command)
        {
            WorkingDirectory = string.IsNullOrEmpty(_options.WorkingDirectory) ? _folder : _options.WorkingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in _options.HostArguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            start.ArgumentList.Add(argument.Replace("{socket}", host.SocketPath));
        // The games are forks of the host and take its environment, with its game. They read and write the folder of the
        // matches, wherever the socket lies.
        GameServerLaunchers.RemoveSecrets(start.Environment);
        GameServerLaunchers.SetGame(start.Environment, host.Game);
        start.Environment[GameServerLaunchers.MatchesVariable] = _folder;
        Directory.CreateDirectory(_folder);
        if (Path.GetDirectoryName(host.SocketPath) is { } socketFolder && !Directory.Exists(socketFolder))
        {
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(socketFolder);
            else
                Directory.CreateDirectory(socketFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        bool wasReady = false;
        long readyAt = 0;
        bool closed = false;
        using var output = new StreamWriter(host.LogPath, append: true) { AutoFlush = true };
        // Its output may come after it went, from a game that keeps it open.
        void Write(string? line)
        {
            if (line is null)
                return;
            lock (output)
            {
                if (closed)
                    return;
                output.WriteLine(line);
            }
            if (!wasReady && line.Contains("ready on", StringComparison.Ordinal))
            {
                readyAt = host.LastUse = Environment.TickCount64;
                wasReady = true;
                host.Ready = true;
                _log.LogInformation("The host of game servers of {Game} is ready on {Socket}", host.Game.Id, host.SocketPath);
            }
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("The host did not start.");
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            _log.LogWarning(e, "The host of game servers of {Game} did not start", host.Game.Id);
            return null;
        }
        using (process)
        {
            // Not WaitForExitAsync: that waits for the end of the output as well, which a game may keep open.
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.ProcessId = process.Id;
            ServerProcesses.EndsBeforeThisOne(process.Id);
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => exited.TrySetResult();
            process.OutputDataReceived += (_, e) => Write(e.Data);
            process.ErrorDataReceived += (_, e) => Write(e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (process.HasExited)
                exited.TrySetResult();
            ServerProcesses.Note(host.NotePath, process.Id);
            _log.LogInformation("Started the host of game servers of {Game}: {Pid}", host.Game.Id, process.Id);
            try
            {
                bool idle = false;
                while (EndsWithoutGames(host) && !idle && !exited.Task.IsCompleted)
                {
                    var look = TimeSpan.FromMilliseconds(Math.Clamp(_options.HostIdleMinutes * 60_000 / 4, 50, 30_000));
                    await Task.WhenAny(exited.Task, Task.Delay(look, stop));
                    stop.ThrowIfCancellationRequested();
                    idle = !exited.Task.IsCompleted && EndsIdle(host);
                    if (!idle)
                        continue;
                    _log.LogInformation("The host of game servers of {Game} had no game for {Minutes} minutes: it ends until the next one",
                        host.Game.Id, _options.HostIdleMinutes);
                    // As below: it sees that the process that started it went.
                    process.Kill();
                }
                await exited.Task.WaitAsync(stop);
                if (!idle)
                    _log.LogWarning("The host of game servers of {Game} went with code {Code}", host.Game.Id, process.ExitCode);
            }
            catch (OperationCanceledException)
            {
                // Its games run on without it: it sees that the process that started it went. One that still loads does not
                // look yet, has no games, and would stay for good with the memory of the game: all of it ends here.
                process.Kill(entireProcessTree: !wasReady);
            }
            finally
            {
                host.Ready = false;
                host.ProcessId = 0;
                lock (output)
                    closed = true;
            }
        }
        return wasReady ? TimeSpan.FromMilliseconds(Environment.TickCount64 - readyAt) : null;
    }

    /// <summary>A game in a fork of the host: a process of the host, not of this service.</summary>
    private sealed class Fork : IGameServerProcess
    {
        private readonly Process? _process;

        public Fork(int pid)
        {
            try
            {
                _process = Process.GetProcessById(pid);
            }
            catch (ArgumentException)
            {
                // It went already.
            }
        }

        public bool HasExited => _process is null || _process.HasExited;

        public int ProcessId => _process?.Id ?? 0;

        public void Kill()
        {
            try
            {
                if (_process is { HasExited: false })
                    _process.Kill();
            }
            catch (InvalidOperationException)
            {
            }
        }
    }
}
