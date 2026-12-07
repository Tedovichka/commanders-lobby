using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;

namespace Lobby.Client.ViewModels;

/// <summary>A player whom the paused match waits for: his time, and the votes to kick him or to wait for him.</summary>
public sealed partial class WaitingRow : ViewModelBase
{
    private readonly MatchWaitingViewModel _page;

    public WaitingRow(MatchWaitingViewModel page, WaitingPlayer player, bool canVote)
    {
        _page = page;
        Player = player;
        CanVote = canVote;
    }

    public WaitingPlayer Player { get; }

    public bool CanVote { get; }

    public string Name => Player.Name;

    public string Color => Player.Color;

    public string TimeText => Loc.F("Waiting.Left", Clock(Player.SecondsLeft));

    /// <summary>How long the match waited for him, over every time he was lost.</summary>
    public string WaitedText => Loc.F("Waiting.Waited", Clock(Player.Waited));

    private static string Clock(int seconds) => $"{seconds / 60}:{seconds % 60:00}";

    public string KickText => Loc.F("Waiting.Kick", Player.KickVotes, Player.VotesNeeded);

    // The desktop client knows only the servers of a minute a vote.
    public string WaitText => Loc.F("Waiting.Wait", Player.WaitVotes, Player.WaitNeeded, 60);

    public bool CanKick => CanVote && !Player.MyKick && Player.VotesNeeded > 0;

    /// <summary>The vote to wait another minute comes when a minute or less is left, every time.</summary>
    public bool WaitOffered => CanVote && Player.SecondsLeft <= 60;

    public bool CanWait => WaitOffered && !Player.MyWait && Player.WaitNeeded > 0;

    [RelayCommand(CanExecute = nameof(CanKick))]
    private void Kick() => _page.Vote(kick: true, Player.Index);

    [RelayCommand(CanExecute = nameof(CanWait))]
    private void Wait() => _page.Vote(kick: false, Player.Index);
}

/// <summary>
/// The page over a match that waits for players who lost the connection, in place of a line of text over
/// the game: who is gone, how long the match still waits for each, and the votes of the players, to kick
/// one or to wait another minute for him. It comes by itself and stays while the match is frozen,
/// with the chat beside it, and the settings and the surrender to open from it.
/// </summary>
public sealed partial class MatchWaitingViewModel : ViewModelBase, IDisposable
{
    private readonly ShellViewModel _shell;

    public MatchWaitingViewModel(ShellViewModel shell, Guid matchId, string mapName, bool spectator, WaitingState state)
    {
        _shell = shell;
        MapName = mapName;
        Chat = new MatchChatViewModel(shell, matchId, spectator, toAllies: false, shell.MatchChat, backToGame: false);
        Update(state);
    }

    public MatchChatViewModel Chat { get; }

    public void Dispose() => Chat.Dispose();

    public string MapName { get; }

    public ObservableCollection<WaitingRow> Rows { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note), nameof(LeaveText), nameof(ConfirmQuestion))]
    private bool _canVote;

    public string Note => _paused is PauseVote paused ? Loc.F("Waiting.Paused", paused.Name, $"{paused.SecondsLeft / 60}:{paused.SecondsLeft % 60:00}")
        : CanVote ? Loc.T("Waiting.Text") : Loc.T("Waiting.Spectator");

    // The pause the players agreed to: all of them together go on before its end.
    private PauseVote? _paused;

    [ObservableProperty]
    private bool _showResume;

    /// <summary>A pause the players agreed to, without players who lost the connection: no list of them.</summary>
    public bool HasRows => Rows.Count > 0;

    public string TitleText => Rows.Count == 0 && _paused is not null ? Loc.T("Waiting.PauseTitle") : Loc.T("Waiting.Title");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    private bool _canResume;

    [ObservableProperty]
    private string _resumeText = "";

    [RelayCommand(CanExecute = nameof(CanResume))]
    private void Resume() => _shell.Launcher.Frontend?.VoteResume();

    // A spectator stops watching, a player surrenders, as from the menu of the match.
    public string LeaveText => CanVote ? Loc.T("MatchMenu.Surrender") : Loc.T("MatchMenu.StopWatching");

    public string ConfirmQuestion => CanVote ? Loc.T("MatchMenu.ConfirmSurrender") : Loc.T("MatchMenu.ConfirmStopWatching");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowButtons))]
    private bool _isConfirming;

    public bool ShowButtons => !IsConfirming;

    /// <summary>The state of every second; the rows are made again, the page stays.</summary>
    public void Update(WaitingState state)
    {
        _paused = state.Paused;
        ShowResume = state.Paused is not null && state.CanVote;
        CanResume = ShowResume && state.Paused?.Mine != true;
        ResumeText = state.Paused is PauseVote paused ? Loc.F("Waiting.Resume", paused.Votes, paused.Needed) : "";
        OnPropertyChanged(nameof(Note));
        CanVote = state.CanVote;
        Rows.Clear();
        foreach (WaitingPlayer player in state.Players)
            Rows.Add(new WaitingRow(this, player, state.CanVote));
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(TitleText));
    }

    public void Vote(bool kick, int playerIndex) => _shell.Launcher.Frontend?.Vote(kick, playerIndex);

    [RelayCommand]
    private void Settings() => _shell.OnGamePageRequested(GamePage.Settings);

    [RelayCommand]
    private void Leave() => IsConfirming = true;

    [RelayCommand]
    private void Cancel() => IsConfirming = false;

    [RelayCommand]
    private void Confirm() => _shell.SurrenderMatch();
}
