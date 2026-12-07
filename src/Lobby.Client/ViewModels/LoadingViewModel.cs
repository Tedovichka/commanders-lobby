using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;
using Lobby.Contracts;

namespace Lobby.Client.ViewModels;

public sealed partial class PlayerCard : ObservableObject
{
    public PlayerCard(string name, string army, string color, string team, bool isBot = false)
    {
        Name = name;
        Army = army;
        Color = color;
        Team = team;
        IsBot = isBot;
    }

    public string Name { get; }
    public string Army { get; }
    public string Color { get; }
    public string Team { get; }
    public bool IsBot { get; }

    public Avalonia.Media.IBrush Brush => Avalonia.Media.Brush.Parse(Color);

    /// <summary>While the match starts: whether the player is in the game yet.</summary>
    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    private bool _isIn;
}

/// <summary>Reads the players out of the game options of a ticket, as the game will see them.</summary>
public static class TicketPlayers
{
    public static IReadOnlyList<PlayerCard> Read(string gameOptions)
    {
        var players = new List<PlayerCard>();
        // ";S=" and not "S=": the options start with "US=".
        int start = gameOptions.IndexOf(";S=", StringComparison.Ordinal);
        if (start < 0)
            return players;
        foreach (string entry in gameOptions[(start + 3)..].TrimEnd(';').Split(':'))
        {
            if (entry.StartsWith('C'))
            {
                // A bot: C<difficulty>,<color>,<army>,<start>,<team>
                string[] bot = entry[1..].Split(',');
                if (bot.Length >= 5 && int.TryParse(bot[1], CultureInfo.InvariantCulture, out int botColor)
                    && int.TryParse(bot[2], CultureInfo.InvariantCulture, out int botArmy) && int.TryParse(bot[4], CultureInfo.InvariantCulture, out int botTeam))
                {
                    BotDifficulty difficulty = bot[0] switch { "E" => BotDifficulty.Easy, "M" => BotDifficulty.Medium, _ => BotDifficulty.Hard };
                    string botArmyName = Enum.IsDefined(typeof(Army), botArmy) ? GameText.ArmyName((Army)botArmy) : "?";
                    players.Add(new PlayerCard(GameText.BotName(difficulty), botArmyName, GameText.ColorOf(botColor), botTeam >= 0 ? Loc.F("Room.Team", botTeam + 1) : "", isBot: true));
                }
                continue;
            }
            if (!entry.StartsWith('H'))
                continue;
            string[] fields = entry[1..].Split(',');
            if (fields.Length < 8 || !int.TryParse(fields[4], CultureInfo.InvariantCulture, out int color)
                || !int.TryParse(fields[5], CultureInfo.InvariantCulture, out int template)
                || !int.TryParse(fields[7], CultureInfo.InvariantCulture, out int team))
                continue;
            if (template == -2)
                continue; // the observer of a spectator ticket
            string army = Enum.IsDefined(typeof(Army), template) ? GameText.ArmyName((Army)template) : "?";
            players.Add(new PlayerCard(fields[0], army, GameText.ColorOf(color), team >= 0 ? Loc.F("Room.Team", team + 1) : ""));
        }
        return players;
    }

    public static string MapName(string gameOptions)
    {
        int start = gameOptions.IndexOf(";M=", StringComparison.Ordinal);
        if (start < 0)
            return "";
        string path = gameOptions[(start + 5)..];
        path = path[..Math.Max(0, path.IndexOf(';'))];
        string name = path.Split('/').Last();
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name);
    }
}

/// <summary>Between the start in the lobby and the end of the game: the game runs in its own window.</summary>
public sealed partial class LoadingViewModel : ViewModelBase, IDisposable
{
    private readonly ShellViewModel _shell;
    private readonly GameTicket _ticket;
    private readonly string? _roomName;
    private readonly DispatcherTimer _whoIsIn;

    public LoadingViewModel(ShellViewModel shell, GameTicket ticket, RoomInfo? room)
    {
        _shell = shell;
        _ticket = ticket;
        Players = TicketPlayers.Read(ticket.GameOptions);
        MapName = room?.MapName ?? TicketPlayers.MapName(ticket.GameOptions);
        _roomName = room?.Name;
        Report = new ReportForm(shell.Api, shell.Settings, shell.Launcher.FindGameDirectory);
        // While the game starts the match, the cards tell who is in already.
        _whoIsIn = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => _ = ShowWhoIsInAsync());
    }

    private async Task ShowWhoIsInAsync()
    {
        // Until the match shows; a game of an older kit never says so, and the server waits two minutes at most.
        if (_matchShows || !_gameOpen || DateTime.UtcNow - _gameStartedAt > TimeSpan.FromMinutes(5))
        {
            _whoIsIn.Stop();
            return;
        }
        IReadOnlyList<MatchPlayerStatus> statuses;
        try
        {
            statuses = await _shell.Api.GetMatchPlayersAsync(MatchId);
        }
        catch (LobbyApiException)
        {
            return; // a lobby without the list, or a hiccup: the next time
        }
        bool starting = _state == MatchState.Starting;
        foreach (PlayerCard card in Players)
        {
            if (card.IsBot)
                continue;
            MatchPlayerStatus? status = statuses.FirstOrDefault(s => s.Bot is null && s.Name == card.Name);
            if (status is null)
                continue;
            // Until the server starts the match, a player who is not connected is still coming.
            card.IsIn = status.State is MatchPlayerState.Playing;
            card.Status = status.State switch
            {
                MatchPlayerState.Playing => Loc.T("Loading.PlayerIn"),
                MatchPlayerState.Lost => Loc.T("MatchPlayers.Lost"),
                MatchPlayerState.Defeated => Loc.T("MatchPlayers.Defeated"),
                _ => starting ? Loc.T("Loading.PlayerComing") : Loc.T("MatchPlayers.Left"),
            };
        }
    }

    public void Dispose() => _whoIsIn.Stop();

    public IReadOnlyList<PlayerCard> Players { get; private set; }

    /// <summary>More players than the big cards hold: they get small ones, in more columns.</summary>
    public bool ManyPlayers => Players.Count > 8;

    public bool FewPlayers => !ManyPlayers;

    public string MapName { get; }

    public string Title => _ticket.Spectator ? Loc.T("Loading.Spectator") : Loc.T("Loading.Starting");

    public string Subtitle => !_ticket.Spectator ? _roomName ?? Loc.T("Loading.Rejoin")
        : _ticket.SpectatorDelaySeconds > 0 ? Loc.F("Loading.SpectatorDelay", _ticket.SpectatorDelaySeconds) : Loc.T("Loading.SpectatorNoDelay");

    public bool IsSpectator => _ticket.Spectator;

    public override void OnLanguageChanged()
    {
        Players = TicketPlayers.Read(_ticket.GameOptions);
        base.OnLanguageChanged();
    }

    public Guid MatchId => _ticket.MatchId;

    private bool _gameOpen;

    private MatchState _state = MatchState.Starting;

    private Func<string> _status = () => Loc.T("Loading.Launching");

    /// <summary>How the game goes, kept as how to say it, to say it again in another language.</summary>
    public string Status => _status();

    private void ShowStatus(Func<string> text)
    {
        _status = text;
        OnPropertyChanged(nameof(Status));
    }

    /// <summary>How far the game loaded the match, once it says.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressUnknown))]
    private double? _loadPercent;

    public bool ProgressUnknown => LoadPercent is null;

    [ObservableProperty]
    private bool _canRejoin;

    [ObservableProperty]
    private bool _canLeave;

    /// <summary>The game crashed: the page offers to send a report of it.</summary>
    [ObservableProperty]
    private bool _crashed;

    public ReportForm Report { get; }

    public void GameStarted()
    {
        _gameOpen = true;
        Crashed = false;
        _gameStartedAt = DateTime.UtcNow;
        _matchShows = false;
        ShowState();
        _whoIsIn.Start();
        _ = ShowWhoIsInAsync();
    }

    private bool _matchShows;
    private bool _loaded;
    private DateTime _gameStartedAt;

    /// <summary>The lobby reports how the game on the server goes.</summary>
    public void SetState(MatchState state)
    {
        _state = state;
        if (_gameOpen)
            ShowState();
    }

    private void ShowState()
    {
        MatchState state = _state;
        // The game keeps this screen a few seconds after the match began, while its first pictures settle.
        bool beginning = _loaded && !_matchShows && state == MatchState.Running && !IsSpectator;
        ShowStatus(() => state switch
        {
            MatchState.Running when beginning => Loc.T("Loading.Beginning"),
            MatchState.Running => IsSpectator ? Loc.T("Loading.Watching") : Loc.T("Loading.Running"),
            MatchState.Paused => Loc.T("Loading.Paused"),
            _ => IsSpectator ? Loc.T("Loading.SpectatorConnecting") : Loc.T("Loading.WaitingForPlayers"),
        });
    }

    public void GameClosed(bool crashed)
    {
        _gameOpen = false;
        _whoIsIn.Stop();
        Crashed = crashed;
        if (IsSpectator)
        {
            ShowStatus(() => crashed ? Loc.T("Loading.CrashedSpectator") : Loc.T("Loading.ClosedSpectator"));
            CanLeave = true;
            return;
        }
        ShowStatus(() => crashed ? Loc.T("Loading.Crashed") : Loc.T("Loading.Closed"));
        CanRejoin = true;
        CanLeave = true;
    }

    /// <summary>The server refused the game for other data: no way back into the match with this game.</summary>
    public void GameRejected(string problem)
    {
        _gameOpen = false;
        _whoIsIn.Stop();
        ShowStatus(() => problem);
        CanRejoin = false;
        CanLeave = true;
    }

    /// <summary>The player surrendered or stopped watching: the match goes on without them.</summary>
    public void GameLeft()
    {
        _gameOpen = false;
        _whoIsIn.Stop();
        ShowStatus(() => IsSpectator ? Loc.T("Loading.ClosedSpectator") : Loc.T("Loading.Surrendered"));
        CanRejoin = false;
        CanLeave = true;
    }

    /// <summary>The map comes from the lobby before the game starts.</summary>
    public void ShowDownload(double share) => ShowStatus(() => Loc.F("Loading.MapProgress", Math.Clamp(share, 0, 1) * 100));

    /// <summary>
    /// The game loads the match: the page stays on its screen until the match shows. 100 is the end of
    /// the load, while the server may still wait for the others, 101 that the game shows the match.
    /// </summary>
    public void ShowLoad(int percent)
    {
        if (percent >= 100)
        {
            _loaded = true;
            if (percent > 100)
            {
                _matchShows = true;
                _whoIsIn.Stop();
            }
            // The load is over: the bar stays full rather than running. A running bar is a new picture
            // for the game every frame, just while the game is busy with the first moments of the match.
            LoadPercent = 100;
            ShowState();
            return;
        }
        LoadPercent = percent;
        ShowStatus(() => Loc.T("Loading.Progress"));
    }

    public void Failed(string message)
    {
        ShowStatus(() => message);
        CanRejoin = !IsSpectator;
        CanLeave = true;
    }

    [RelayCommand]
    private void Rejoin()
    {
        CanRejoin = false;
        try
        {
            _shell.Launcher.Launch(_ticket);
            GameStarted();
        }
        catch (LobbyApiException exception)
        {
            Failed(exception.Message);
        }
    }

    [RelayCommand]
    private void Leave() => _shell.ShowGames();
}

/// <summary>A chart of one number of the score screen of a player through the match.</summary>
public sealed record StatChartItem(string Title, IReadOnlyList<double> Values, string Total, double Minutes, string Color);

/// <summary>A player in the results; a click on the row shows his numbers through the match as charts.</summary>
public sealed partial class ResultRow : ObservableObject
{
    public ResultRow(string name, string army, string color, string result, bool won, bool me,
        string score, string earned, string spent, string units, string buildings, string rating, string change, IReadOnlyList<StatChartItem> charts)
    {
        (Name, Army, Color, Result, Won, Me, Score, Earned, Spent, Units, Buildings, Rating, Change, Charts) =
            (name, army, color, result, won, me, score, earned, spent, units, buildings, rating, change, charts);
    }

    public string Name { get; }
    public string Army { get; }
    public string Color { get; }
    public string Result { get; }
    public bool Won { get; }
    public bool Me { get; }
    public string Score { get; }
    public string Earned { get; }
    public string Spent { get; }
    public string Units { get; }
    public string Buildings { get; }
    public string Rating { get; }
    public string Change { get; }

    public IReadOnlyList<StatChartItem> Charts { get; }

    public bool HasCharts => Charts.Count > 0;

    [ObservableProperty]
    private bool _isExpanded;

    [RelayCommand]
    private void Toggle()
    {
        if (HasCharts)
            IsExpanded = !IsExpanded;
    }

    /// <summary>
    /// The charts of a player from the points of his timeline, every given seconds: the money that came in and
    /// went out per minute, and the running counts of the score screen.
    /// </summary>
    public static IReadOnlyList<StatChartItem> ChartsOf(IReadOnlyList<PlayerStats>? timeline, int seconds, string color)
    {
        if (timeline is null || timeline.Count < 2)
            return Array.Empty<StatChartItem>();
        double minutes = (timeline.Count - 1) * seconds / 60.0;
        int window = Math.Max(1, 60 / Math.Max(1, seconds));
        IReadOnlyList<double> PerMinute(Func<PlayerStats, int> of) => timeline.Select((_, i) =>
        {
            int from = Math.Max(0, i - window);
            return i == 0 ? 0 : (of(timeline[i]) - of(timeline[from])) * 60.0 / ((i - from) * seconds);
        }).ToList();
        IReadOnlyList<double> Running(Func<PlayerStats, int> of) => timeline.Select(p => (double)of(p)).ToList();
        PlayerStats last = timeline[^1];
        return new[]
        {
            new StatChartItem(Loc.T("Chart.Income"), PerMinute(p => p.MoneyEarned), "$" + GameText.Number(last.MoneyEarned), minutes, "#5CC98A"),
            new StatChartItem(Loc.T("Chart.Spending"), PerMinute(p => p.MoneySpent), "$" + GameText.Number(last.MoneySpent), minutes, "#F0A641"),
            new StatChartItem(Loc.T("Chart.Score"), Running(p => p.Score), GameText.Number(last.Score), minutes, color),
            new StatChartItem(Loc.T("Chart.UnitsBuilt"), Running(p => p.UnitsBuilt), GameText.Number(last.UnitsBuilt), minutes, "#7FD3F0"),
            new StatChartItem(Loc.T("Chart.UnitsLost"), Running(p => p.UnitsLost), GameText.Number(last.UnitsLost), minutes, "#F08A80"),
            new StatChartItem(Loc.T("Chart.UnitsDestroyed"), Running(p => p.UnitsDestroyed), GameText.Number(last.UnitsDestroyed), minutes, "#E9EDF2"),
            new StatChartItem(Loc.T("Chart.BuildingsBuilt"), Running(p => p.BuildingsBuilt), GameText.Number(last.BuildingsBuilt), minutes, "#7FD3F0"),
            new StatChartItem(Loc.T("Chart.BuildingsDestroyed"), Running(p => p.BuildingsDestroyed), GameText.Number(last.BuildingsDestroyed), minutes, "#E9EDF2"),
        };
    }
}

public sealed partial class ResultsViewModel : ViewModelBase
{
    private readonly ShellViewModel _shell;
    private readonly MatchResult _result;
    private readonly string _me;
    private readonly bool _decided;
    private readonly MatchPlayerResult? _mine;

    public ResultsViewModel(ShellViewModel shell, MatchResult result, string me)
    {
        _shell = shell;
        _result = result;
        _me = me;
        _decided = result.State == MatchState.Finished;
        _mine = result.Players.FirstOrDefault(IsMe);
        IsWin = _decided && _mine?.Won == true;
        if (_mine is not null && result.Rated)
        {
            int change = _mine.RatingAfter - _mine.RatingBefore;
            RatingText = $"{(change >= 0 ? "+" : "−")}{Math.Abs(change)} · {_mine.RatingAfter}";
            RatingGood = change >= 0;
        }
        Rows = BuildRows();
        HasStats = result.Players.Any(p => p.Stats is not null);
    }

    private bool IsMe(MatchPlayerResult p) => p.Bot is null && string.Equals(p.Login, _me, StringComparison.OrdinalIgnoreCase);

    private List<ResultRow> BuildRows() => _result.Players
        .OrderByDescending(p => _decided && p.Won).ThenByDescending(p => p.Stats?.Score ?? 0)
        .Select(p =>
        {
            int change = p.RatingAfter - p.RatingBefore;
            PlayerStats? s = p.Stats;
            bool rated = _result.Rated && p.Bot is null;
            return new ResultRow(
                p.Bot is BotDifficulty bot ? GameText.BotName(bot) : p.Login,
                p.Army == Army.Random ? "" : GameText.ArmyName(p.Army),
                GameText.ColorOf(p.Color),
                !_decided ? "—" : p.Won ? Loc.T("Results.Win") : Loc.T("Results.Loss"),
                _decided && p.Won,
                IsMe(p),
                s is null ? "—" : GameText.Number(s.Score),
                s is null ? "—" : "$" + GameText.Number(s.MoneyEarned),
                s is null ? "—" : "$" + GameText.Number(s.MoneySpent),
                s is null ? "—" : $"{s.UnitsBuilt} / {s.UnitsLost} / {s.UnitsDestroyed}",
                s is null ? "—" : $"{s.BuildingsBuilt} / {s.BuildingsLost} / {s.BuildingsDestroyed}",
                rated ? $"{p.RatingBefore} → {p.RatingAfter}" : "—",
                !rated ? "" : change == 0 ? "0" : $"{(change > 0 ? "+" : "−")}{Math.Abs(change)}",
                ResultRow.ChartsOf(p.Timeline, _result.TimelineSeconds, GameText.ColorOf(p.Color)));
        }).ToList();

    public override void OnLanguageChanged()
    {
        Rows = BuildRows();
        base.OnLanguageChanged();
    }

    /// <summary>The server sent the numbers of the score screen.</summary>
    public bool HasStats { get; }

    public string Title => !_decided ? Loc.T("Results.NoResult")
        : _mine is null ? Loc.T("Results.Over") : _mine.Won ? Loc.T("Results.Victory") : Loc.T("Results.Defeat");

    public bool IsWin { get; }

    public bool IsNotWin => !IsWin;

    public string Subtitle => _result.ServerFailed ? Loc.T("Results.ServerFailed")
        : !_decided ? Loc.T("Results.NoWinner")
        : _result.Rated ? Loc.T("Results.Rated") : Loc.T("Results.WithBots");

    public string RatingText { get; } = "";

    public bool ShowRating => RatingText.Length > 0;

    public bool RatingGood { get; }

    public IReadOnlyList<ResultRow> Rows { get; private set; }

    [RelayCommand]
    private void BackToLobby() => _shell.ShowGames();
}
