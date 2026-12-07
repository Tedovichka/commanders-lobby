using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Lobby.Contracts;

namespace Lobby.Client.Services;

/// <summary>Finds the game and starts it with a ticket from the lobby.</summary>
public sealed partial class GameLauncher
{
    public const string ExeName = "CommandersOnlineGame.exe";
    public const string LinuxScript = "run-game-client.sh";

    private readonly AppSettings _settings;
    private Process? _game;
    /// <summary>The tunnel of the game of the ticket to its server, or the way of a spectator to the relay.</summary>
    private IDisposable? _link;

    public GameLauncher(AppSettings settings)
    {
        _settings = settings;
    }

    /// <summary>Raised on a thread pool thread when the game the client started closes, with whether it crashed.</summary>
    public event Action<bool>? GameExited;

    public bool IsRunning => Frontend?.InMatch ?? _game is { HasExited: false };

    /// <summary>Set when the lobby runs in the game window: matches then start in that game.</summary>
    public GameFrontend? Frontend { get; set; }

    /// <summary>The game of the lobby window ended a match and shows the lobby again.</summary>
    public void OnFrontendMatchEnded()
    {
        CloseLink();
        GameExited?.Invoke(false);
    }

    /// <summary>The server of the match failed. The game in the lobby window leaves the match at once;
    /// a game in its own window notices the silent server by itself.</summary>
    public void AbandonMatch()
    {
        Frontend?.LeaveMatch();
        CloseLink();
    }

    private void CloseLink() => Interlocked.Exchange(ref _link, null)?.Dispose();

    public static bool IsGameDirectory(string? directory) =>
        !string.IsNullOrEmpty(directory) && File.Exists(Path.Combine(directory, ExeName))
        && (OperatingSystem.IsWindows() || File.Exists(Path.Combine(directory, LinuxScript)));

    /// <summary>The folder from the settings, the folder that holds this client, or the first Steam library folder that holds the game.</summary>
    public string? FindGameDirectory()
    {
        if (IsGameDirectory(_settings.GameDirectory))
            return _settings.GameDirectory;
        // The kit unpacks into the Zero Hour folder, with the client next to the game: so the game is
        // found wherever it is installed, by Steam, the EA app or from a disc. A client of a folder of
        // its own there, as a build of the client is, finds the game one folder up.
        string here = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (IsGameDirectory(here))
            return here;
        string? kit = Path.GetDirectoryName(here);
        if (IsGameDirectory(kit))
            return kit;
        foreach (string library in SteamLibraries())
        {
            string common = Path.Combine(library, "steamapps", "common");
            if (!Directory.Exists(common))
                continue;
            foreach (string folder in Directory.EnumerateDirectories(common))
            {
                if (IsGameDirectory(folder))
                    return folder;
            }
        }
        return null;
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex LibraryPath();

    private static IEnumerable<string> SteamLibraries()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = OperatingSystem.IsWindows()
            ? new[] { @"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam" }
            : new[]
            {
                Path.Combine(home, ".local", "share", "Steam"),
                Path.Combine(home, ".steam", "steam"),
                Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
            };
        var seen = new HashSet<string>();
        foreach (string root in roots)
        {
            string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (seen.Add(root))
                yield return root;
            if (!File.Exists(vdf))
                continue;
            string text;
            try
            {
                text = File.ReadAllText(vdf);
            }
            catch (IOException)
            {
                continue;
            }
            foreach (Match match in LibraryPath().Matches(text))
            {
                string library = match.Groups[1].Value.Replace(@"\\", @"\");
                if (seen.Add(library))
                    yield return library;
            }
        }
    }

    /// <summary>Writes the game client's config for the ticket and starts the game with it.</summary>
    public void Launch(GameTicket ticket)
    {
        string directory = FindGameDirectory() ?? throw new LobbyApiException("no_game_folder", Loc.T("Error.NoGameFolderSignIn"));
        string tickets = Path.Combine(AppSettings.Folder, "tickets");
        Directory.CreateDirectory(tickets);
        string config = Path.Combine(tickets, $"client-{ticket.MatchId:N}{(ticket.Spectator ? "-spectator" : "")}.cfg");
        CloseLink();
        try
        {
            var lobby = new Uri(_settings.ServerUrl);
            // Through the lobby, the game talks to a port of this client, which carries it on.
            int localPort = 0;
            if (ticket.Tunnel && ticket.Spectator && ticket.RelayPath.Length > 0)
            {
                var watch = new WatchForwarder(lobby);
                _link = watch;
                localPort = watch.Port;
            }
            else if (ticket.Tunnel)
            {
                var tunnel = new GameTunnel(lobby, ticket.MatchId, ticket.Token, ticket.DirectUrl, ticket.DirectCertificate);
                _link = tunnel;
                localPort = tunnel.Port;
            }
            File.WriteAllText(config, GameClientConfig.Build(ticket, lobby, _settings.CameraHeight, _settings.SmoothMotion, _settings.MatchFps, localPort));
        }
        catch (Exception exception) when (exception is InvalidOperationException or UriFormatException or System.Net.Sockets.SocketException)
        {
            CloseLink();
            throw new LobbyApiException("launch_failed", Loc.F("Error.LaunchFailed", exception.Message));
        }

        if (Frontend is not null)
        {
            ClientLog.Write($"The match {ticket.MatchId} starts in the game window, with {config}");
            Frontend.StartMatch(config);
            return;
        }

        ProcessStartInfo start;
        string? patch = CommunityPatch.Prepare(directory);
        if (OperatingSystem.IsWindows())
        {
            start = new ProcessStartInfo(Path.Combine(directory, ExeName)) { WorkingDirectory = directory };
            start.ArgumentList.Add("-authoritativeClient");
            start.ArgumentList.Add(config);
            foreach (string argument in DisplayArguments())
                start.ArgumentList.Add(argument);
            AddPatch(start, patch);
        }
        else if (OperatingSystem.IsLinux())
        {
            // The script finds Proton and the game's prefix, the way Steam runs the game.
            start = LinuxScriptStart(directory, _settings);
            start.ArgumentList.Add(config);
            start.Environment["CLIENT_ARGS"] = string.Join(' ', DisplayArguments());
            AddPatch(start, patch);
        }
        else
        {
            throw new LobbyApiException("unsupported", Loc.T("Error.Unsupported"));
        }
        start.UseShellExecute = false;
        GameRun run;
        try
        {
            run = GameRun.Start(start, directory, patch);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new LobbyApiException("launch_failed", Loc.F("Error.LaunchFailed", exception.Message));
        }
        _game = run.Process;
        _game.EnableRaisingEvents = true;
        _game.Exited += (_, _) =>
        {
            bool crashed = run.Ended();
            CloseLink();
            GameExited?.Invoke(crashed);
        };
    }

    /// <summary>Starts the game as the window of the lobby, connecting back to the given local port.</summary>
    /// <remarks>LOBBY_GAME_COMMAND replaces the way the game starts, for tests: it gets the port and the log path.</remarks>
    public GameRun StartFrontend(int port)
    {
        string directory = FindGameDirectory() ?? throw new LobbyApiException("no_game_folder", Loc.T("Error.NoGameFolder"));
        Directory.CreateDirectory(AppSettings.Folder);
        string log = Path.Combine(AppSettings.Folder, "game-window.log");
        // The log of the game that ran before stays one more start: after a crash the lobby starts
        // the game again, and the trace of the crash would be gone.
        try
        {
            if (File.Exists(log))
                File.Move(log, Path.Combine(AppSettings.Folder, "game-window.prev.log"), overwrite: true);
        }
        catch (IOException)
        {
        }
        string? command = Environment.GetEnvironmentVariable("LOBBY_GAME_COMMAND");
        ProcessStartInfo start;
        string? patch = null;
        if (!string.IsNullOrEmpty(command))
        {
            start = new ProcessStartInfo(command) { WorkingDirectory = directory };
            start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(log);
        }
        else if (OperatingSystem.IsWindows())
        {
            // The game prints its log, which run-game-client.sh keeps on Linux. Here the lobby keeps it.
            start = new ProcessStartInfo(Path.Combine(directory, ExeName))
            {
                WorkingDirectory = directory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("-lobbyFrontend");
            start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
            foreach (string argument in DisplayArguments())
                start.ArgumentList.Add(argument);
            patch = CommunityPatch.Prepare(directory);
            AddPatch(start, patch);
        }
        else if (OperatingSystem.IsLinux())
        {
            start = LinuxScriptStart(directory, _settings);
            start.ArgumentList.Add("--frontend");
            start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(log);
            start.Environment["CLIENT_ARGS"] = string.Join(' ', DisplayArguments());
            patch = CommunityPatch.Prepare(directory);
            AddPatch(start, patch);
        }
        else
        {
            throw new LobbyApiException("unsupported", Loc.T("Error.Unsupported"));
        }
        start.UseShellExecute = false;
        GameRun run;
        try
        {
            run = GameRun.Start(start, directory, patch);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new LobbyApiException("launch_failed", Loc.F("Error.LaunchFailed", exception.Message));
        }
        if (start.RedirectStandardOutput)
            WriteOutput(run.Process, log);
        return run;
    }

    /// <summary>The script that starts the game on Linux, through bash: an archive may lose the right to run it.
    /// It runs the game with what the player chose when Zero Hour is not from Steam.</summary>
    private static ProcessStartInfo LinuxScriptStart(string directory, AppSettings settings)
    {
        var start = new ProcessStartInfo("bash") { WorkingDirectory = directory };
        start.ArgumentList.Add(Path.Combine(directory, LinuxScript));
        start.Environment["COMMANDERS_RUNNER"] = settings.LinuxRunner ?? "";
        return start;
    }

    /// <summary>The game loads the Community Patch, as the servers do: on Linux through run-game-client.sh.</summary>
    private static void AddPatch(ProcessStartInfo start, string? patch)
    {
        if (patch is null)
            return;
        if (OperatingSystem.IsWindows())
        {
            start.ArgumentList.Add("-mod");
            start.ArgumentList.Add(patch);
        }
        else
        {
            start.Environment["GAME_MOD"] = CommunityPatch.ForGame(patch);
        }
    }

    /// <summary>The game arguments from CLIENT_ARGS, or the window or the full screen of the settings.</summary>
    private IEnumerable<string> DisplayArguments()
    {
        string? custom = Environment.GetEnvironmentVariable("CLIENT_ARGS");
        if (!string.IsNullOrWhiteSpace(custom))
            return custom.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        DisplayMode mode = DisplayMode.Parse(_settings.Resolution);
        return new[]
        {
            _settings.FullScreen ? "-fullscreen" : "-win",
            "-xres", mode.Width.ToString(CultureInfo.InvariantCulture),
            "-yres", mode.Height.ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>Writes what the game prints into the log. The output is read even when the log cannot
    /// be written, or the game would stop once the pipe is full.</summary>
    private static void WriteOutput(Process game, string log)
    {
        TextWriter writer;
        try
        {
            writer = new StreamWriter(log, append: false) { AutoFlush = true };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            writer = TextWriter.Null;
        }
        int open = 2;
        void Write(object? sender, DataReceivedEventArgs line)
        {
            lock (writer)
            {
                try
                {
                    if (line.Data is not null)
                        writer.WriteLine(line.Data);
                    else if (--open == 0)
                        writer.Dispose(); // Both streams ended: the game is gone.
                }
                catch (IOException)
                {
                }
            }
        }
        game.OutputDataReceived += Write;
        game.ErrorDataReceived += Write;
        game.BeginOutputReadLine();
        game.BeginErrorReadLine();
    }
}

public static class Pinger
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    /// <summary>The latency to a region: through the lobby when its games go through the lobby, else on UDP.</summary>
    public static Task<double?> PingRegionAsync(Lobby.Contracts.RegionInfo region, Uri lobby) =>
        region.PingPath.Length > 0
            ? PingHttpAsync(new Uri(lobby, region.PingPath))
            : PingAsync(GameClientConfig.HostFor(region.PingHost, lobby), region.PingPort);

    /// <summary>The best of three requests after the first, which opens the connection, or null without an answer.</summary>
    public static async Task<double?> PingHttpAsync(Uri url)
    {
        double? best = null;
        for (int attempt = 0; attempt < 4; ++attempt)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                using HttpResponseMessage response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode)
                    return null;
                double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (attempt > 0)
                    best = best is null ? ms : Math.Min(best.Value, ms);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
            }
        }
        return best;
    }

    /// <summary>The best of three round trips to the region's ping port, or null without an answer.</summary>
    public static async Task<double?> PingAsync(string host, int port)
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
}

/// <summary>Names and colors of the game, as the player sees them.</summary>
public static class GameText
{
    public static readonly Army[] Armies = Enum.GetValues<Army>();

    public static string Spectators(RoomSettings settings) =>
        !settings.AllowSpectators ? Loc.T("Common.SpectatorsOff") : settings.SpectatorDelay ? Loc.T("Common.SpectatorsLate") : Loc.T("Common.SpectatorsLive");

    public static string ArmyName(Army army) => army switch
    {
        Army.Random => Loc.T("Common.Random"),
        Army.Usa => Loc.T("Army.Usa"),
        Army.China => Loc.T("Army.China"),
        Army.Gla => Loc.T("Army.Gla"),
        Army.UsaSuperweapon => Loc.T("Army.UsaSuperweapon"),
        Army.UsaLaser => Loc.T("Army.UsaLaser"),
        Army.UsaAirForce => Loc.T("Army.UsaAirForce"),
        Army.ChinaTank => Loc.T("Army.ChinaTank"),
        Army.ChinaInfantry => Loc.T("Army.ChinaInfantry"),
        Army.ChinaNuke => Loc.T("Army.ChinaNuke"),
        Army.GlaToxin => Loc.T("Army.GlaToxin"),
        Army.GlaDemolition => Loc.T("Army.GlaDemolition"),
        Army.GlaStealth => Loc.T("Army.GlaStealth"),
        _ => army.ToString(),
    };

    /// <summary>The colors of MultiplayerColor in the game's multiplayer.ini, by index, then the 24 the game adds for 32 players.</summary>
    public static readonly string[] ColorHex =
    {
        "#DDE20D", "#FF0000", "#4368FE", "#3ED12E", "#FFA019", "#32D7E6", "#9600C8", "#FF96FF",
        "#F0F0F0", "#8C8C8C", "#8B5A2B", "#8B0000", "#23308C", "#1E7B1E", "#808000", "#008B8B",
        "#B4FF3C", "#FF00C8", "#B4A0FF", "#FFC896", "#FF6F61", "#98FFB4", "#C8F0FF", "#3C1E78",
        "#C8506E", "#C8AA6E", "#B48C1E", "#00A86B", "#8E4585", "#5A6E2D", "#4682B4", "#2D2D2D",
    };

    /// <summary>The name of a color of <see cref="ColorHex"/>.</summary>
    public static string ColorName(int color) => Loc.T("Color." + color.ToString(CultureInfo.InvariantCulture));

    public static string BotName(BotDifficulty bot) => bot switch
    {
        BotDifficulty.Easy => Loc.T("Bot.Easy"),
        BotDifficulty.Medium => Loc.T("Bot.Medium"),
        _ => Loc.T("Bot.Hard"),
    };

    /// <summary>A number with spaces between thousands: 21 000.</summary>
    public static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture).Replace(',', '\u00A0');

    public static string ColorOf(int color) => color >= 0 && color < ColorHex.Length ? ColorHex[color] : "#4A5563";

    public static string Players(int count) => Loc.Count("Common.Players", count);
}

/// <summary>A size of the game window, or of the screen in full screen.</summary>
public sealed record DisplayMode(int Width, int Height)
{
    public static readonly DisplayMode Default = new(1600, 900);

    /// <summary>The sizes to choose from; the lobby scales itself to any of them.</summary>
    public static IReadOnlyList<DisplayMode> Common { get; } = new DisplayMode[]
    {
        new(1280, 720), new(1366, 768), new(1600, 900), new(1920, 1080), new(2560, 1080), new(2560, 1440), new(3440, 1440), new(3840, 2160),
    };

    public string Name => string.Create(CultureInfo.InvariantCulture, $"{Width} × {Height}");

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Width}x{Height}");

    public static DisplayMode Parse(string? text)
    {
        string[] parts = (text ?? "").Split('x');
        return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int width)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int height) && width >= 640 && height >= 480
            ? new DisplayMode(width, height)
            : Default;
    }
}
