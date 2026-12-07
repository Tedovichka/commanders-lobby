using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;

namespace Lobby.Client.ViewModels;

/// <summary>The menu of a running match in place of the game's own: back to the game, settings,
/// players, the pause, and surrender or, for a spectator, stop watching; the chat beside it.</summary>
public sealed partial class MatchMenuViewModel : ViewModelBase, IDisposable
{
    private readonly ShellViewModel _shell;

    public MatchMenuViewModel(ShellViewModel shell, Guid matchId, string mapName, bool spectator)
    {
        _shell = shell;
        MapName = mapName;
        IsSpectator = spectator;
        Chat = new MatchChatViewModel(shell, matchId, spectator, toAllies: false, shell.MatchChat, backToGame: false);
        Update(shell.Pause);
    }

    public MatchChatViewModel Chat { get; }

    public void Dispose() => Chat.Dispose();

    // The pause of a minute: asked for here, agreed to in the strip on top; two thirds of the players make it.
    private PauseVote? _request;

    [ObservableProperty]
    private bool _showPause;

    [ObservableProperty]
    private bool _showRequest;

    [ObservableProperty]
    private string _requestText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AgreeCommand))]
    private bool _canAgree;

    /// <summary>The pause asked for or agreed to, every second while there is one.</summary>
    public void Update(WaitingState? state)
    {
        _request = state?.IsPaused == true ? null : state?.Request;
        ShowPause = !IsSpectator && _request is null && state?.Paused is null;
        ShowRequest = _request is not null;
        RequestText = _request is null ? ""
            : _request.Mine ? Loc.F("MatchMenu.PauseAsked", _request.Votes, _request.Needed, _request.SecondsLeft)
            : Loc.F("MatchMenu.PauseAsks", _request.Name, _request.Votes, _request.Needed, _request.SecondsLeft);
        CanAgree = !IsSpectator && _request is { Mine: false };
    }

    // Asked or agreed, the menu closes: back to the game, or to the page of the pause once it begins.
    [RelayCommand]
    private void Pause()
    {
        _shell.Launcher.Frontend?.VotePause();
        _shell.CloseOverlay();
    }

    [RelayCommand(CanExecute = nameof(CanAgree))]
    private void Agree()
    {
        _shell.Launcher.Frontend?.VotePause();
        _shell.CloseOverlay();
    }

    public string MapName { get; }

    public bool IsSpectator { get; }

    public string LeaveText => IsSpectator ? Loc.T("MatchMenu.StopWatching") : Loc.T("MatchMenu.Surrender");

    public string ConfirmQuestion => IsSpectator ? Loc.T("MatchMenu.ConfirmStopWatching") : Loc.T("MatchMenu.ConfirmSurrender");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowButtons))]
    private bool _isConfirming;

    public bool ShowButtons => !IsConfirming;

    [RelayCommand]
    private void Continue() => _shell.CloseOverlay();

    [RelayCommand]
    private void Settings() => _shell.OnGamePageRequested(GamePage.Settings);

    [RelayCommand]
    private void Players() => _shell.OnGamePageRequested(GamePage.Players);

    [RelayCommand]
    private void Leave() => IsConfirming = true;

    [RelayCommand]
    private void Cancel() => IsConfirming = false;

    [RelayCommand]
    private void Confirm() => _shell.SurrenderMatch();
}
