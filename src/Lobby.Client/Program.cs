using System.Diagnostics;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Platform;
using Avalonia.Threading;
using Lobby.Client.Services;
using Lobby.Client.ViewModels;
using Lobby.Client.Views;

namespace Lobby.Client;

public static class Program
{
    /// <summary>The client starts again with it after the game window crashed, see RunCrashWindow.</summary>
    public const string CrashSwitch = "--crashed";

    [STAThread]
    public static int Main(string[] args)
    {
        int selfTest = Array.IndexOf(args, "--self-test");
        if (selfTest >= 0)
            return SelfTest.Run(selfTest + 1 < args.Length ? args[selfTest + 1] : null);

        int profile = Array.IndexOf(args, "--profile");
        if (profile >= 0 && profile + 1 < args.Length)
            AppSettings.Profile = args[profile + 1];
        AppSettings.MoveOldFolder();
        bool crashed = args.Contains(CrashSwitch);
        ClientLog.Start(args, anew: !crashed);
        if (crashed)
            return RunCrashWindow(args);

        // The client shows in the game window once the game is found. --window keeps a window of its
        // own, which also comes up to point to the game folder.
        if (!args.Contains("--window"))
        {
            AppSettings settings = AppSettings.Load();
            Loc.Instance.SetLanguage(UiLanguage.English); // Only English for now, whatever the settings keep
            var launcher = new GameLauncher(settings);
            if (launcher.FindGameDirectory() is { } gameDirectory)
            {
                KitSetup.Run(gameDirectory);
                // Zero Hour not from Steam: the player chooses Proton or Wine once, in a window of its own.
                if (OperatingSystem.IsLinux() && LinuxRunner.Probe(gameDirectory) is { } probe
                    && (args.Contains("--choose-runner") || !LinuxRunner.IsReady(probe, settings.LinuxRunner)))
                    return RunRunnerSetup(gameDirectory, settings, probe, args);
                return RunInGameWindow(settings, launcher, args);
            }
            Console.WriteLine("No game folder in the settings or in Steam, the client opens in a window of its own.");
        }
        BuildAvaloniaApp().AfterSetup(_ => ClientLog.WatchInterface()).StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();

    /// <summary>The window of Proton or Wine; once the choice is set up, the client starts again into the game window.</summary>
    private static int RunRunnerSetup(string gameDirectory, AppSettings settings, RunnerProbe probe, string[] args)
    {
        ClientLog.Write($"No Zero Hour from Steam: the player chooses what runs the game (Proton {probe.Proton ?? "none"}, umu {probe.Umu ?? "none"}, Wine {probe.Wine ?? "none"})");
        var setup = new RunnerSetupViewModel(gameDirectory, settings, probe);
        App.RunnerSetup = setup;
        BuildAvaloniaApp().AfterSetup(_ => ClientLog.WatchInterface()).StartWithClassicDesktopLifetime(args);
        if (!setup.Done)
            return 0;
        StartAgain(args.Where(argument => argument != "--choose-runner").ToArray());
        return 0;
    }

    /// <summary>
    /// The game window crashed and took the lobby with it, maybe before it showed: a window of its own says so, sends a
    /// report with one button, and starts the game window again if the player wants.
    /// </summary>
    private static int RunCrashWindow(string[] args)
    {
        AppSettings settings = AppSettings.Load();
        var crash = new CrashViewModel(settings, new GameLauncher(settings).FindGameDirectory());
        App.Crash = crash;
        BuildAvaloniaApp().AfterSetup(_ => ClientLog.WatchInterface()).StartWithClassicDesktopLifetime(args);
        if (crash.StartAgain)
            StartAgain(args.Where(argument => argument != CrashSwitch).ToArray());
        return 0;
    }

    /// <summary>Starts the client once more with the arguments it had: a new game window with the new settings.</summary>
    private static void StartAgain(string[] args)
    {
        string? host = Environment.ProcessPath;
        if (host is null)
            return;
        var start = new ProcessStartInfo(host) { UseShellExecute = false };
        // A client that the dotnet host runs names its assembly first.
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (string argument in args)
            start.ArgumentList.Add(argument);
        try
        {
            Process.Start(start);
            ClientLog.Write("Started again for a new game window");
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ClientLog.Write("Could not start again: " + exception.Message);
        }
    }

    /// <summary>Starts the game and draws the lobby into its window until the game closes.</summary>
    private static int RunInGameWindow(AppSettings settings, GameLauncher launcher, string[] args)
    {
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false, FrameBufferFormat = PixelFormat.Bgra8888 })
            .SetupWithoutStarting();

        using var frontend = new GameFrontend();
        GameRun run;
        try
        {
            run = launcher.StartFrontend(frontend.Port);
            Console.WriteLine($"Commanders Online shows in the game window, the game connects to port {frontend.Port}.");
            ClientLog.Write($"Started the game window, it connects to port {frontend.Port}");
        }
        catch (LobbyApiException exception)
        {
            Console.Error.WriteLine(exception.Message);
            ClientLog.Write("Could not start the game window: " + exception.Message);
            return 1;
        }
        ClientLog.WatchInterface();
        Process game = run.Process;

        using var done = new CancellationTokenSource();
        int exitCode = 0;
        bool restart = false;
        Dispatcher.UIThread.Post(async () =>
        {
            if (!await frontend.AcceptAsync(TimeSpan.FromMinutes(3), () => !game.HasExited))
            {
                Console.Error.WriteLine("The game did not connect to the client. Its log: " + Path.Combine(AppSettings.Folder, "game-window.log"));
                ClientLog.Write("The game did not connect to the client, see game-window.log");
                exitCode = 1;
                done.Cancel();
                return;
            }
            launcher.Frontend = frontend;
            var shell = new ShellViewModel(new LobbyApi(settings), launcher, settings) { InGameWindow = true };
            frontend.DataRejected += shell.OnDataRejected;
            frontend.MatchEnded += _ => launcher.OnFrontendMatchEnded();
            frontend.PageRequested += shell.OnGamePageRequested;
            frontend.WaitingChanged += shell.OnGameWaiting;
            frontend.LoadProgress += shell.OnGameLoadProgress;
            frontend.SettingsChanged += () => shell.OnGameSettingsChanged(frontend.GameSettings);
            frontend.Closed += done.Cancel;
            shell.QuitRequested += () =>
            {
                frontend.Quit();
                // The game closes the connection when it quits. A game that hangs does not keep the lobby.
                DispatcherTimer.RunOnce(done.Cancel, TimeSpan.FromSeconds(5));
            };
            shell.RestartRequested += () =>
            {
                restart = true;
                frontend.Quit();
                DispatcherTimer.RunOnce(done.Cancel, TimeSpan.FromSeconds(5));
            };
            var window = new MainWindow { DataContext = shell };
            window.Show();
            frontend.Attach(window);
            await shell.StartAsync();
        });
        Dispatcher.UIThread.MainLoop(done.Token);

        bool stopped = false;
        if (!game.WaitForExit(TimeSpan.FromSeconds(5)))
        {
            game.Kill();
            game.WaitForExit(TimeSpan.FromSeconds(5));
            stopped = true;
        }
        bool crashed = run.Ended(stopped);
        if (restart)
            StartAgain(args);
        else if (crashed)
            StartAgain(args.Append(CrashSwitch).ToArray());
        return exitCode;
    }
}
