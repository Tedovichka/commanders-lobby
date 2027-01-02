using System.Diagnostics;
using System.Text;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lobby.Tests;

/// <summary>
/// The games in forks of the host of game servers, with a stand-in host in Python that speaks its protocol
/// over the Unix socket: a game of the host writes "in the host", one on its own "on its own", each with the
/// -mod folder of its game (GAME_MOD) in brackets.
/// </summary>
public sealed class HostTests : IDisposable
{
    private const string StandIn = """
        import os, signal, socket, sys, time
        if sys.argv[1] == "--broken":
            print("no host here")
            sys.exit(3)
        if sys.argv[1] != "--host":
            with open(os.path.join(os.path.dirname(sys.argv[1]), "launcher.log"), "a") as out:
                out.write("on its own [%s]\n" % os.environ.get("GAME_MOD", "unset"))
            time.sleep(60)
            sys.exit(0)
        path = sys.argv[2]
        if sys.argv[1] == "--host" and "slow" in sys.argv:
            # As the host of game servers while it loads: it does not look whether the one that started it is there.
            open(path + ".loading-%d" % os.getpid(), "w").close()
            time.sleep(60)
            sys.exit(0)
        signal.signal(signal.SIGCHLD, signal.SIG_IGN)
        if os.path.exists(path):
            os.unlink(path)
        listener = socket.socket(socket.AF_UNIX)
        listener.bind(path)
        listener.listen(8)
        games = set()
        print("[host] ready on " + path, flush=True)
        while True:
            client, _ = listener.accept()
            line = client.makefile().readline().rstrip("\n")
            if line.startswith("start "):
                config, output = line[6:].split("\t")
                pid = os.fork()
                if pid == 0:
                    os.setsid()
                    with open(output, "a") as out:
                        out.write("in the host [%s]\n" % os.environ.get("GAME_MOD", "unset"))
                    time.sleep(60)
                    os._exit(0)
                games.add(pid)
                client.sendall(("ok %d\n" % pid).encode())
            elif line == "list":
                client.sendall(("ok " + " ".join(str(p) for p in games) + "\n").encode())
            else:
                client.sendall(b"error unknown command\n")
            client.close()
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "lobby-tests", "host-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<int> _games = new();

    public HostTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "standin.py"), StandIn);
    }

    public void Dispose()
    {
        foreach (int pid in _games)
        {
            try
            {
                Process.GetProcessById(pid).Kill();
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
            }
        }
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private HostGameServerLauncher Launcher(string hostArguments, bool shell = false, double idleMinutes = 10)
    {
        var options = Options.Create(new LobbyOptions());
        options.Value.GameServer.HostIdleMinutes = idleMinutes;
        options.Value.GameServer.Command = "python3";
        options.Value.GameServer.Arguments = Path.Combine(_root, "standin.py") + " {config}";
        options.Value.GameServer.HostArguments = Path.Combine(_root, "standin.py") + " " + hostArguments;
        options.Value.GameServer.MatchesDirectory = Path.Combine(_root, "matches");
        if (shell)
        {
            // The host under another process, as under bubblewrap.
            string script = Path.Combine(_root, "under.sh");
            File.WriteAllText(script, "python3 \"$@\" &\nwait\n");
            options.Value.GameServer.Command = "bash";
            options.Value.GameServer.HostArguments = script + " " + options.Value.GameServer.HostArguments;
        }
        var processes = new ProcessGameServerLauncher(options, NullLogger<ProcessGameServerLauncher>.Instance);
        return new HostGameServerLauncher(options, processes, NullLogger<HostGameServerLauncher>.Instance);
    }

    private (string Config, string Directory) NewGame()
    {
        string directory = Path.Combine(_root, "matches", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string config = Path.Combine(directory, "server.cfg");
        File.WriteAllText(config, "port=8200\n");
        return (config, directory);
    }

    private static async Task Until(Func<bool> condition, string what, int seconds = 15)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(seconds))
                throw new TimeoutException(what + ", host.log: " + string.Join(" | ", Directory.GetFiles(Path.Combine(Path.GetTempPath(), "lobby-tests"), "*.log", SearchOption.AllDirectories).Where(f => f.Contains("host-")).Select(File.ReadAllText)));
            await Task.Delay(50);
        }
    }

    private static string Log(string directory)
    {
        string path = Path.Combine(directory, "launcher.log");
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    [Fact]
    public async Task TheGamesStartInForksOfTheHost()
    {
        using HostGameServerLauncher launcher = Launcher("--host {socket}");
        await launcher.StartAsync(CancellationToken.None);
        await Until(() => launcher.IsReady, "the host is ready");

        (string config, string directory) = NewGame();
        IGameServerProcess game = launcher.Launch(config, directory);
        string pids = launcher.Ask("list");
        _games.AddRange(pids.Split(' ').Skip(1).Select(int.Parse));
        await Until(() => Log(directory).Contains("in the host"), "the game writes its log");
        Assert.False(game.HasExited);
        Assert.Single(_games);

        game.Kill();
        await Until(() => game.HasExited, "the game ends");
        await launcher.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task EachGameHasAHostOfItsOwn()
    {
        using HostGameServerLauncher launcher = Launcher("--host {socket}");
        var vanilla = new GameServerData(GameIds.ZeroHour, "");
        var mod = new GameServerData("contra", "/mods/contra");
        await launcher.StartAsync(CancellationToken.None);
        // The host of the default game comes up with the service, the others do not.
        await Until(() => launcher.IsReady, "the host of the default game is ready");
        Assert.Equal(new[] { "patch" }, launcher.Hosts);

        // The first game of 1.04 starts its host, and runs on its own meanwhile, without a mod.
        (string config, string directory) = NewGame();
        IGameServerProcess first = launcher.Launch(config, directory, vanilla);
        await Until(() => Log(directory).Contains("on its own []"), "the first game of 1.04 writes its log");
        await Until(() => launcher.IsReadyFor(vanilla), "the host of 1.04 is ready");
        Assert.NotEqual(launcher.HostProcessId, launcher.HostProcessIdOf(vanilla));
        Assert.True(File.Exists(Path.Combine(_root, "matches", "host-zh104.log")));

        // The next games go into the host of their own game.
        (string second, string secondDirectory) = NewGame();
        (string patch, string patchDirectory) = NewGame();
        launcher.Launch(second, secondDirectory, vanilla);
        launcher.Launch(patch, patchDirectory, GameServerData.Default);
        _games.AddRange(launcher.Ask("list").Split(' ').Skip(1).Select(int.Parse));
        _games.AddRange(launcher.Ask(vanilla, "list").Split(' ').Skip(1).Select(int.Parse));
        await Until(() => Log(secondDirectory).Contains("in the host []"), "the second game of 1.04 runs in its host");
        await Until(() => Log(patchDirectory).Contains("in the host [patch]"), "the game of the patch runs in its host");
        Assert.Equal(2, _games.Count);
        Assert.False(launcher.IsReadyFor(mod));
        first.Kill();
        await launcher.StopAsync(CancellationToken.None);
        Assert.Equal(0, launcher.HostProcessIdOf(vanilla));
    }

    /// <summary>A game server of run-game-server.sh as a host: its games read their config and say where they run.</summary>
    private const string HostStandIn = """
        import os, signal, socket, sys, time
        path = sys.argv[sys.argv.index("-authoritativeServerHost") + 1]
        signal.signal(signal.SIGCHLD, signal.SIG_IGN)
        if os.path.exists(path):
            os.unlink(path)
        listener = socket.socket(socket.AF_UNIX)
        listener.bind(path)
        listener.listen(8)
        games = set()
        print("[host] ready on " + path, flush=True)
        while True:
            client, _ = listener.accept()
            line = client.makefile().readline().rstrip("\n")
            if line.startswith("start "):
                config, output = line[6:].split("\t")
                pid = os.fork()
                if pid == 0:
                    os.setsid()
                    with open(config) as f:
                        text = f.read().strip()
                    with open(output, "a") as out:
                        out.write("read %s, home %s\n" % (text, os.environ.get("HOME", "")))
                    time.sleep(60)
                    os._exit(0)
                games.add(pid)
                client.sendall(("ok %d\n" % pid).encode())
            elif line == "list":
                client.sendall(("ok " + " ".join(str(p) for p in games) + "\n").encode())
            else:
                client.sendall(b"error unknown command\n")
            client.close()
        """;

    /// <summary>run-game-server.sh of this tree, above the folder of the tests.</summary>
    private static string RunGameServer()
    {
        for (string? folder = AppContext.BaseDirectory; folder is not null; folder = Path.GetDirectoryName(folder))
        {
            string script = Path.Combine(folder, "deploy", "game", "run-game-server.sh");
            if (File.Exists(script))
                return script;
        }
        throw new FileNotFoundException("deploy/game/run-game-server.sh above " + AppContext.BaseDirectory);
    }

    [Fact]
    public async Task AHostOfALongDataPathReadsAndWritesItsGames()
    {
        if (OperatingSystem.IsWindows())
            return;
        // The folder of the matches of a stand whose path is too long for a socket, outside /tmp, where the sandbox of the
        // game servers sees only what it is given.
        string data = Path.Combine(AppContext.BaseDirectory, "host-tests", Guid.NewGuid().ToString("N")[..8]);
        string matches = Path.Combine(data, new string('m', 100), "matches");
        Assert.True(Encoding.UTF8.GetByteCount(Path.Combine(matches, "host.sock")) >= 108);
        // A kit: run-game-server.sh, a stand-in of its game server, the Community Patch's folder; and a Zero Hour folder.
        string kit = Path.Combine(_root, "kit");
        string zeroHour = Path.Combine(_root, "zero-hour");
        Directory.CreateDirectory(Path.Combine(kit, "patch"));
        Directory.CreateDirectory(zeroHour);
        File.Copy(RunGameServer(), Path.Combine(kit, "run-game-server.sh"));
        File.WriteAllText(Path.Combine(kit, "server.py"), HostStandIn);
        string server = Path.Combine(kit, "commanders-server");
        File.WriteAllText(server, "#!/bin/sh\n# -authoritativeServerHost\nexec python3 \"$(dirname \"$0\")/server.py\" \"$@\"\n");
        File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var options = Options.Create(new LobbyOptions());
            options.Value.GameServer.Command = "env";
            options.Value.GameServer.Arguments = $"GAME_DIR={zeroHour} bash {kit}/run-game-server.sh {{config}}";
            options.Value.GameServer.HostArguments = $"GAME_DIR={zeroHour} bash {kit}/run-game-server.sh --host {{socket}}";
            options.Value.GameServer.MatchesDirectory = matches;
            var processes = new ProcessGameServerLauncher(options, NullLogger<ProcessGameServerLauncher>.Instance);
            using var launcher = new HostGameServerLauncher(options, processes, NullLogger<HostGameServerLauncher>.Instance);
            // The socket goes into a folder of this service under the temporary folder.
            Assert.Equal(Path.Combine(Path.GetTempPath(), $"commanders-{Environment.ProcessId}", "host.sock"), launcher.SocketPath);

            string HostLog() => File.Exists(Path.Combine(matches, "host.log")) ? File.ReadAllText(Path.Combine(matches, "host.log")) : "";
            await launcher.StartAsync(CancellationToken.None);
            await Until(() => launcher.IsReady, "the host is ready");

            // A game of the host reads its config in the folder of the matches, and writes its log there.
            string directory = Path.Combine(matches, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string config = Path.Combine(directory, "server.cfg");
            File.WriteAllText(config, "port=8200\n");
            IGameServerProcess game = launcher.Launch(config, directory);
            _games.AddRange(launcher.Ask("list").Split(' ').Skip(1).Select(int.Parse));
            var watch = Stopwatch.StartNew();
            while (!Log(directory).Contains("read port=8200") && watch.Elapsed < TimeSpan.FromSeconds(15))
                await Task.Delay(50);
            Assert.True(Log(directory).Contains("read port=8200"), "the game did not read its config; host.log: " + HostLog());
            Assert.False(game.HasExited);
            // In a sandbox where there is bubblewrap, whose home is the folder of the matches (its path with no links).
            if (File.Exists("/usr/bin/bwrap") && !HostLog().Contains("sandbox"))
                Assert.EndsWith("/" + new string('m', 100) + "/matches", Log(directory).Split("home ")[1].Trim());

            game.Kill();
            await launcher.StopAsync(CancellationToken.None);
        }
        finally
        {
            try
            {
                Directory.Delete(data, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task TheGameServersGetNoSecrets()
    {
        Assert.True(GameServerLaunchers.IsSecret("Node__Key"));
        Assert.True(GameServerLaunchers.IsSecret("Lobby__NodeKeys__0"));
        Assert.True(GameServerLaunchers.IsSecret("CLOUDFLARE_TUNNEL_TOKEN"));
        Assert.True(GameServerLaunchers.IsSecret("Lobby__Database__ConnectionString"));
        Assert.True(GameServerLaunchers.IsSecret("aws_secret_access_key"));
        Assert.False(GameServerLaunchers.IsSecret("PATH"));
        Assert.False(GameServerLaunchers.IsSecret("GAME_DIR"));
        Assert.False(GameServerLaunchers.IsSecret("WINEPREFIX"));

        // A game server on its own writes the names of its environment.
        File.WriteAllText(Path.Combine(_root, "environment.py"), """
            import os, sys, time
            with open(os.path.join(os.path.dirname(sys.argv[1]), "environment.txt"), "w") as out:
                out.write("\n".join(sorted(os.environ)) + "\n")
            time.sleep(60)
            """);
        Environment.SetEnvironmentVariable("COMMANDERS_TEST_TOKEN", "not for the game servers");
        var options = Options.Create(new LobbyOptions());
        options.Value.GameServer.Command = "python3";
        options.Value.GameServer.Arguments = Path.Combine(_root, "environment.py") + " {config}";
        var launcher = new ProcessGameServerLauncher(options, NullLogger<ProcessGameServerLauncher>.Instance);
        (string config, string directory) = NewGame();
        IGameServerProcess game = launcher.Launch(config, directory, GameServerData.Default);
        string written = Path.Combine(directory, "environment.txt");
        await Until(() => File.Exists(written) && File.ReadAllText(written).EndsWith('\n'), "the game server writes its environment");
        string[] names = File.ReadAllLines(written);
        game.Kill();
        Assert.Contains("PATH", names);
        Assert.DoesNotContain("COMMANDERS_TEST_TOKEN", names);
    }

    [Fact]
    public async Task TheGamesStartOnTheirOwnWhenTheHostDoesNotStart()
    {
        using HostGameServerLauncher launcher = Launcher("--broken");
        await launcher.StartAsync(CancellationToken.None);
        await Until(() => File.Exists(Path.Combine(_root, "matches", "host.log"))
            && File.ReadAllText(Path.Combine(_root, "matches", "host.log")).Contains("no host here"), "the host goes");
        Assert.False(launcher.IsReady);

        (string config, string directory) = NewGame();
        IGameServerProcess game = launcher.Launch(config, directory);
        await Until(() => Log(directory).Contains("on its own"), "the game writes its log");
        Assert.False(game.HasExited);
        game.Kill();
        await Until(() => game.HasExited, "the game ends");
        await launcher.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TheHostComesBackAndItsGamesRunOn()
    {
        using HostGameServerLauncher launcher = Launcher("--host {socket}");
        await launcher.StartAsync(CancellationToken.None);
        await Until(() => launcher.IsReady, "the host is ready");
        (string config, string directory) = NewGame();
        IGameServerProcess game = launcher.Launch(config, directory);
        _games.AddRange(launcher.Ask("list").Split(' ').Skip(1).Select(int.Parse));
        await Until(() => Log(directory).Contains("in the host"), "the game writes its log");

        // The host goes, as a crash would take it.
        Process.GetProcessById(launcher.HostProcessId).Kill();
        await Until(() => !launcher.IsReady, "the launcher sees the host go");
        Assert.False(game.HasExited);

        await Until(() => launcher.IsReady, "the host comes back", seconds: 20);
        (string second, string secondDirectory) = NewGame();
        launcher.Launch(second, secondDirectory);
        _games.AddRange(launcher.Ask("list").Split(' ').Skip(1).Select(int.Parse));
        await Until(() => Log(secondDirectory).Contains("in the host"), "the second game writes its log");
        Assert.False(game.HasExited);
        await launcher.StopAsync(CancellationToken.None);
    }

    // Each game that was played on a node left a host with half a gigabyte and more: seven of them filled the memory of the
    // node, and the kernel ended the last one again and again.
    [Fact]
    public async Task AHostWithoutGamesEndsUntilTheNextOne()
    {
        using HostGameServerLauncher launcher = Launcher("--host {socket}", idleMinutes: 0.02);
        var mod = new GameServerData("contra", "/mods/contra");
        await launcher.StartAsync(CancellationToken.None);
        await Until(() => launcher.IsReady, "the host of the default game is ready");

        // The first game runs on its own, and keeps the host that it started for the next one.
        (string config, string directory) = NewGame();
        IGameServerProcess first = launcher.Launch(config, directory, mod);
        await Until(() => launcher.IsReadyFor(mod), "the host of the mod is ready");
        int before = launcher.HostProcessIdOf(mod);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.True(launcher.IsReadyFor(mod));
        (string second, string secondDirectory) = NewGame();
        IGameServerProcess fork = launcher.Launch(second, secondDirectory, mod);
        await Until(() => Log(secondDirectory).Contains("in the host [/mods/contra]"), "the second game runs in the host");

        // So does a game in the host alone.
        first.Kill();
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.True(launcher.IsReadyFor(mod));
        Assert.False(fork.HasExited);

        fork.Kill();
        await Until(() => launcher.Hosts.Count == 1, "the host ends without games");
        Assert.False(launcher.IsReadyFor(mod));
        Assert.Equal(0, launcher.HostProcessIdOf(mod));
        Assert.False(Runs(before));
        Assert.Equal(new[] { "patch" }, launcher.Hosts);
        Assert.True(launcher.IsReady);

        // The next game starts it again.
        (string third, string thirdDirectory) = NewGame();
        IGameServerProcess next = launcher.Launch(third, thirdDirectory, mod);
        await Until(() => Log(thirdDirectory).Contains("on its own [/mods/contra]"), "the next game runs on its own");
        await Until(() => launcher.IsReadyFor(mod), "the host of the mod is ready again");
        (string fourth, string fourthDirectory) = NewGame();
        IGameServerProcess last = launcher.Launch(fourth, fourthDirectory, mod);
        await Until(() => Log(fourthDirectory).Contains("in the host [/mods/contra]"), "the game after it runs in the host");
        next.Kill();
        last.Kill();
        var watch = Stopwatch.StartNew();
        await launcher.StopAsync(CancellationToken.None);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal(0, launcher.HostProcessIdOf(mod));
    }

    [Fact]
    public async Task AHostOfAModThatGoesWaitsForTheNextGame()
    {
        using HostGameServerLauncher launcher = Launcher("--host {socket}");
        var mod = new GameServerData("contra", "/mods/contra");
        await launcher.StartAsync(CancellationToken.None);
        await Until(() => launcher.IsReady, "the host of the default game is ready");
        (string config, string directory) = NewGame();
        IGameServerProcess first = launcher.Launch(config, directory, mod);
        await Until(() => launcher.IsReadyFor(mod), "the host of the mod is ready");
        (string second, string secondDirectory) = NewGame();
        IGameServerProcess fork = launcher.Launch(second, secondDirectory, mod);
        _games.Add(fork.ProcessId);

        // As the kernel ends it when the memory runs out: its game runs on, and nothing starts it again and again.
        Process.GetProcessById(launcher.HostProcessIdOf(mod)).Kill();
        await Until(() => launcher.Hosts.Count == 1, "the launcher sees the host go");
        await Task.Delay(TimeSpan.FromSeconds(11));
        Assert.Single(launcher.Hosts);
        Assert.False(fork.HasExited);

        (string third, string thirdDirectory) = NewGame();
        IGameServerProcess next = launcher.Launch(third, thirdDirectory, mod);
        await Until(() => launcher.IsReadyFor(mod), "the next game starts the host again");
        first.Kill();
        fork.Kill();
        next.Kill();
        await launcher.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AHostGoesBeforeItsGamesWhenTheMemoryRunsOut()
    {
        if (!OperatingSystem.IsLinux())
            return;
        static int Score(string process) => int.Parse(File.ReadAllText($"/proc/{process}/oom_score_adj"));
        int own = Score("self");
        if (own >= 1000)
            return;
        // The host under another process, as under bubblewrap: both have the score.
        using HostGameServerLauncher launcher = Launcher("--host {socket}", shell: true);
        await launcher.StartAsync(CancellationToken.None);
        await Until(() => launcher.IsReady, "the host is ready");
        (string config, string directory) = NewGame();
        IGameServerProcess game = launcher.Launch(config, directory);
        _games.Add(game.ProcessId);
        int host = int.Parse(File.ReadAllText($"/proc/{launcher.HostProcessId}/task/{launcher.HostProcessId}/children").Split(' ')[0]);
        _games.Add(host);
        Assert.Equal((own + 1000) / 2, Score(launcher.HostProcessId.ToString()));
        Assert.Equal((own + 1000) / 2, Score(host.ToString()));
        Assert.Equal(own, Score(game.ProcessId.ToString()));
        await launcher.StopAsync(CancellationToken.None);
    }

    private static bool Runs(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // A host that a node left while it loaded stayed for good, with half a gigabyte each: a node that was started again and
    // again filled its memory with them.
    [Fact]
    public async Task AHostThatStillLoadsEndsWithTheService()
    {
        using HostGameServerLauncher launcher = Launcher("--host {socket} slow", shell: true);
        await launcher.StartAsync(CancellationToken.None);
        string matches = Path.Combine(_root, "matches");
        string[] Loading() => Directory.Exists(matches) ? Directory.GetFiles(matches, "host.sock.loading-*") : [];
        await Until(() => Loading().Length == 1, "the host loads");
        int host = int.Parse(Loading()[0].Split('-')[^1]);
        _games.Add(host);
        Assert.True(Runs(host));

        await launcher.StopAsync(CancellationToken.None);
        await Until(() => !Runs(host), "the host ends with the service that started it");
    }

    [Fact]
    public async Task AHostLeftBehindEndsAndItsGameIsFoundAgain()
    {
        // The processes are found by /proc.
        if (!OperatingSystem.IsLinux())
            return;
        // The service of before, which the kernel stopped: it told its host nothing.
        HostGameServerLauncher before = Launcher("--host {socket}", shell: true);
        await before.StartAsync(CancellationToken.None);
        await Until(() => before.IsReady, "the host is ready");
        (string config, string directory) = NewGame();
        before.Launch(config, directory);
        int[] games = before.Ask("list").Split(' ').Skip(1).Select(int.Parse).ToArray();
        _games.AddRange(games);
        int left = before.HostProcessId;
        _games.Add(left);
        await Until(() => Log(directory).Contains("in the host"), "the game writes its log");

        using HostGameServerLauncher after = Launcher("--host {socket}", shell: true);
        await after.StartAsync(CancellationToken.None);
        await Until(() => !Runs(left), "the host of before ends");
        IGameServerProcess? game = ServerProcesses.OfGame(directory);
        Assert.NotNull(game);
        Assert.Equal(games.Single(), game.ProcessId);
        Assert.False(game.HasExited);
        game.Kill();
        await Until(() => game.HasExited, "the game of before ends");
        await before.StopAsync(CancellationToken.None);
        await after.StopAsync(CancellationToken.None);
        before.Dispose();
    }
}
