using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Lobby.Client.Services;
using Lobby.Client.ViewModels;
using Lobby.Client.Views;

namespace Lobby.Client;

public partial class App : Application
{
    /// <summary>On Linux, the choice of Proton or Wine, which the window of the first start shows instead of the client.</summary>
    public static RunnerSetupViewModel? RunnerSetup { get; set; }

    /// <summary>After a crash of the game window, the window that says so instead of the client.</summary>
    public static CrashViewModel? Crash { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime runner && RunnerSetup is { } setup)
        {
            var window = new RunnerWindow { DataContext = setup };
            setup.Finished += window.Close;
            runner.MainWindow = window;
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime after && Crash is { } crash)
        {
            var window = new CrashWindow { DataContext = crash };
            crash.Finished += window.Close;
            after.MainWindow = window;
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AppSettings settings = AppSettings.Load();
            Loc.Instance.SetLanguage(Loc.FromCode(settings.Language));
            var shell = new ShellViewModel(new LobbyApi(settings), new GameLauncher(settings), settings);
            var window = new MainWindow { DataContext = shell };
            shell.PickFolder = window.PickFolderAsync;
            desktop.MainWindow = window;
            _ = shell.StartAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
