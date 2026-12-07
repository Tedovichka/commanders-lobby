using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;
using Lobby.Contracts;

namespace Lobby.Client.ViewModels;

public sealed record MatchPlayerRow(string Name, string Army, string Color, string Team, string State, bool Out, bool Lost);

/// <summary>
/// The players of the running match, in place of the game's diplomacy window: who plays which army in
/// which team, and who was defeated, left or lost the connection. It follows the match while it shows.
/// </summary>
public sealed partial class MatchPlayersViewModel : ViewModelBase, IDisposable
{
    private readonly ShellViewModel _shell;
    private readonly Guid _matchId;
    private readonly DispatcherTimer _refresh;

    public MatchPlayersViewModel(ShellViewModel shell, Guid matchId, string mapName)
    {
        _shell = shell;
        _matchId = matchId;
        MapName = mapName;
        _refresh = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => _ = RefreshAsync());
        _refresh.Start();
        _ = RefreshAsync();
    }

    public string MapName { get; }

    [ObservableProperty]
    private IReadOnlyList<MatchPlayerRow> _rows = Array.Empty<MatchPlayerRow>();

    [ObservableProperty]
    private string _summary = "";

    private async Task RefreshAsync()
    {
        try
        {
            IReadOnlyList<MatchPlayerStatus> players = await _shell.Api.GetMatchPlayersAsync(_matchId);
            Rows = players
                .OrderBy(p => p.Team < 0 ? int.MaxValue : p.Team)
                .ThenBy(p => p.State == MatchPlayerState.Defeated || p.State == MatchPlayerState.Left)
                .Select(p => new MatchPlayerRow(
                    p.Bot is BotDifficulty bot ? GameText.BotName(bot) : p.Name,
                    p.Army == Army.Random ? Loc.T("Common.Random") : GameText.ArmyName(p.Army),
                    GameText.ColorOf(p.Color),
                    p.Team < 0 ? Loc.T("MatchPlayers.NoTeam") : Loc.F("MatchPlayers.Team", p.Team + 1),
                    p.State switch
                    {
                        MatchPlayerState.Defeated => Loc.T("MatchPlayers.Defeated"),
                        MatchPlayerState.Lost => Loc.T("MatchPlayers.Lost"),
                        MatchPlayerState.Left => Loc.T("MatchPlayers.Left"),
                        _ => Loc.T("MatchPlayers.Playing"),
                    },
                    p.State is MatchPlayerState.Defeated or MatchPlayerState.Left,
                    p.State == MatchPlayerState.Lost))
                .ToList();
            int playing = players.Count(p => p.State is MatchPlayerState.Playing or MatchPlayerState.Lost);
            Summary = Loc.F("MatchPlayers.Summary", playing, players.Count);
        }
        catch (LobbyApiException exception)
        {
            Summary = exception.Message;
        }
    }

    [RelayCommand]
    private void Back() => _shell.CloseOverlay();

    public void Dispose() => _refresh.Stop();
}
