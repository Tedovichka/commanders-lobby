using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;

namespace Lobby.Client.ViewModels;

/// <summary>
/// The window after the game window crashed, which took the lobby with it: a report with one button, then the game window
/// again or nothing.
/// </summary>
public sealed partial class CrashViewModel : ViewModelBase
{
    public CrashViewModel(AppSettings settings, string? gameDirectory)
    {
        Report = new ReportForm(new LobbyApi(settings), settings, () => gameDirectory);
    }

    public ReportForm Report { get; }

    /// <summary>The player wants the game window again.</summary>
    public bool StartAgain { get; private set; }

    public event Action? Finished;

    [RelayCommand]
    private void Restart()
    {
        StartAgain = true;
        Finished?.Invoke();
    }

    [RelayCommand]
    private void Quit() => Finished?.Invoke();
}
