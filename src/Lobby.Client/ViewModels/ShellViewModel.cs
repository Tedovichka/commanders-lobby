using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;
using Lobby.Contracts;

namespace Lobby.Client.ViewModels;

public abstract class ViewModelBase : ObservableObject
{
    protected ViewModelBase()
    {
        Loc.Instance.Track(this);
    }

    /// <summary>
    /// The language of the client changed: every property is raised anew, so the texts that the
    /// view model computes show in the new language. Texts kept in fields are set again here.
    /// </summary>
    public virtual void OnLanguageChanged() => OnPropertyChanged(string.Empty);
}

/// <summary>The whole client: which screen shows, who is logged in, and what the lobby service tells us.</summary>
public sealed partial class ShellViewModel : ViewModelBase
{
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private RoomInfo? _lastRoom;
    /// <summary>The page under a page that the player opened from the running match.</summary>
    private ViewModelBase? _overlayReturn;

    /// <summary>The chat of the running match, for the chat page over the game.</summary>
    public System.Collections.ObjectModel.ObservableCollection<MatchChatLine> MatchChat { get; } = new();

    [ObservableProperty]
    private ViewModelBase _page;

    [ObservableProperty]
    private bool _showTopBar;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GamesActive))]
    private bool _homeActive = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GamesActive))]
    private bool _settingsActive;

    public bool GamesActive => !HomeActive && !SettingsActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MeInitials), nameof(MeDetails), nameof(MeLogin))]
    private UserProfile? _me;

    public string MeLogin => Me?.Login ?? "";

    public string MeInitials => Me is null ? "" : Me.Login[..Math.Min(2, Me.Login.Length)].ToUpperInvariant();

    /// <summary>Shows the lobby in another language at once and keeps it for the next start.</summary>
    public void SetLanguage(UiLanguage language)
    {
        Loc.Instance.SetLanguage(language);
        Settings.Language = Loc.Code(language);
        Settings.Save();
    }

    public string MeDetails => Me is null ? "" : Loc.F("Shell.MeDetails", Me.Rating);

    /// <summary>How many are online, once the lobby said.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OnlineText))]
    private int? _onlineCount;

    public string OnlineText => OnlineCount is int count ? Loc.F("Shell.Online", count) : "";

    [ObservableProperty]
    private string? _notice;

    [ObservableProperty]
    private bool _offline;

    /// <summary>The game servers of the lobby take no new game now.</summary>
    [ObservableProperty]
    private bool _serversFull;

    // The match the player is still in, as the lobby says, to go back to after the game closed or crashed:
    // a big strip at the top of every page with how long the match still waits. Not the match the player
    // gave up here, which the lobby counts a little longer.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRejoin), nameof(RejoinText))]
    private GameTicket? _activeGame;

    private Guid? _surrendered;
    private DateTime? _rejoinUntil;
    private DispatcherTimer? _rejoinTimer;

    public bool ShowRejoin => ActiveGame is GameTicket game && game.MatchId != _surrendered
        && Page is not LoadingViewModel and not LoginViewModel && _overlayReturn is null;

    public string RejoinText
    {
        get
        {
            if (_rejoinUntil is not DateTime until)
                return Loc.T("Shell.RejoinRunning");
            int seconds = Math.Max(0, (int)Math.Ceiling((until - DateTime.UtcNow).TotalSeconds));
            // With hours: the solo pause of a match of one player against bots keeps his match up to a day.
            return Loc.F("Shell.RejoinLeft", seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}");
        }
    }

    partial void OnPageChanged(ViewModelBase value) => OnPropertyChanged(nameof(ShowRejoin));

    /// <summary>
    /// A player who leaves the page of their room leaves the room, as in the game: a room whose host went to
    /// the main screen stayed in the list, and the host could neither come back into it nor open another.
    /// The game that the room starts goes on to its own pages.
    /// </summary>
    partial void OnPageChanged(ViewModelBase? oldValue, ViewModelBase newValue)
    {
        if (oldValue is RoomViewModel room && newValue is not RoomViewModel && newValue is not LoadingViewModel
            && newValue is not MatchWaitingViewModel && newValue is not ResultsViewModel)
            _ = LeaveRoomQuietlyAsync(room.Id);
    }

    private async Task LeaveRoomQuietlyAsync(Guid roomId)
    {
        try
        {
            await Api.LeaveRoomAsync();
        }
        catch (Exception exception)
        {
            ClientLog.Write($"Could not leave the room {roomId}: {exception.Message}");
        }
    }

    /// <summary>The match of the lobby state; seconds: how long it still waits for the player, 0 when it does not.</summary>
    public void ApplyActiveGame(GameTicket? game, int seconds)
    {
        _rejoinUntil = game is not null && seconds > 0 ? DateTime.UtcNow.AddSeconds(seconds) : null;
        ActiveGame = game;
        if (_rejoinUntil is not null && _rejoinTimer is null)
        {
            _rejoinTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
            {
                OnPropertyChanged(nameof(RejoinText));
                // The match no longer waits: it went on without the player.
                if (_rejoinUntil is DateTime until && DateTime.UtcNow > until.AddSeconds(2))
                    ApplyActiveGame(null, 0);
            });
        }
        if (_rejoinTimer is not null)
            _rejoinTimer.IsEnabled = _rejoinUntil is not null;
    }

    /// <summary>The question before the player gives up the match he is still in.</summary>
    [ObservableProperty]
    private bool _confirmingAbandon;

    [RelayCommand]
    private void AskAbandon() => ConfirmingAbandon = true;

    [RelayCommand]
    private void CancelAbandon() => ConfirmingAbandon = false;

    [RelayCommand]
    private Task ConfirmAbandonAsync() => RunAsync(async () =>
    {
        ConfirmingAbandon = false;
        Guid? match = ActiveGame?.MatchId;
        await Api.AbandonMatchAsync();
        _surrendered = match;
        ApplyActiveGame(null, 0);
    });

    [RelayCommand]
    private Task RejoinAsync() => RunAsync(async () =>
    {
        GameTicket ticket = await Api.RejoinAsync();
        StartGame(ticket, null);
    });

    public ShellViewModel(ILobbyApi api, GameLauncher launcher, AppSettings settings)
    {
        Api = api;
        Launcher = launcher;
        Maps = new MapInstaller(launcher, api);
        MapArt = new MapArt(launcher.FindGameDirectory);
        Settings = settings;
        LoginPage = new LoginViewModel(this);
        Home = new HomeViewModel(this);
        Games = new GamesViewModel(this);
        // With a saved session the client signs in by itself: no sign-in page meanwhile.
        _page = settings.Remember && !string.IsNullOrEmpty(settings.SessionToken) ? new StartingViewModel() : LoginPage;
        _noticeTimer.Tick += (_, _) =>
        {
            Notice = null;
            _noticeTimer.Stop();
        };

        api.RoomsChanged += rooms => Games.SetRooms(rooms, Home);
        api.MatchesChanged += matches => Games.SetMatches(matches, Home);
        api.PresenceChanged += online => SetOnline(online);
        api.Chat += OnChat;
        api.RoomChanged += room =>
        {
            _lastRoom = room;
            if (Page is RoomViewModel current && current.Id == room.Id)
                current.Apply(room);
        };
        api.RoomClosed += roomId =>
        {
            if (Page is RoomViewModel current && current.Id == roomId)
            {
                // A game that starts closes its room too. GameStarting follows right after.
                ShowGames();
            }
        };
        api.GameStarting += ticket => StartGame(ticket, _lastRoom);
        api.MatchEnded += OnMatchEnded;
        api.MatchChanged += match =>
        {
            if (CurrentLoading is LoadingViewModel loading && loading.MatchId == match.Id)
                loading.SetState(match.State);
        };
        api.ConnectionChanged += connected => Offline = !connected;
        api.ServersChanged += servers => ServersFull = servers.Full;
        launcher.GameExited += crashed => Dispatcher.UIThread.Post(() =>
        {
            _matchInWindow = null;
            // The match ended under a page the player had opened from it.
            if (_overlayReturn is not null)
                CloseOverlay();
            if (Page is LoadingViewModel loading)
            {
                if (_dataProblem is string problem)
                    loading.GameRejected(problem);
                else if (_surrendered == loading.MatchId)
                    loading.GameLeft();
                else
                    loading.GameClosed(crashed);
            }
            _dataProblem = null;
        });
    }

    // Why the server of the last match refused the game, for the page of the match.
    private string? _dataProblem;

    /// <summary>The server refused the data of the game: the player learns why, and what to do.</summary>
    public void OnDataRejected(uint serverChecksum, uint ourChecksum)
    {
        _dataProblem = Loc.F("Error.GameData", ourChecksum.ToString("X8", System.Globalization.CultureInfo.InvariantCulture),
            serverChecksum.ToString("X8", System.Globalization.CultureInfo.InvariantCulture));
        ClientLog.Write($"The server refused the data of the game: ours {ourChecksum:X8}, the server's {serverChecksum:X8}");
    }

    public ILobbyApi Api { get; }

    public GameLauncher Launcher { get; }

    /// <summary>Downloads custom maps the game does not have.</summary>
    public MapInstaller Maps { get; }

    /// <summary>The map of a room or a game, as the lobby described it.</summary>
    /// <summary>The pictures and start positions of the maps, out of the game folder.</summary>
    public MapArt MapArt { get; }

    public MapInfo? FindMap(string mapId) => Games.Maps.FirstOrDefault(m => m.Info.Id == mapId)?.Info;

    public AppSettings Settings { get; }

    public LoginViewModel LoginPage { get; }

    public HomeViewModel Home { get; }

    public GamesViewModel Games { get; }

    /// <summary>The region for new rooms: chosen by hand, or the one with the lowest ping. Null until known.</summary>
    public string? Region { get; set; }

    /// <summary>A region the lobby has for new rooms: the current one, the saved one, or the one with the lowest ping.</summary>
    /// <remarks>Signing in with a saved session skips the login screen, which otherwise picks the region.</remarks>
    public async Task<string> EnsureRegionAsync()
    {
        IReadOnlyList<RegionInfo> regions = await Api.GetRegionsAsync();
        if (regions.Count == 0)
            throw new LobbyApiException("unknown_region", Loc.T("Error.NoRegions"));
        RegionInfo? known = regions.FirstOrDefault(r => r.Id == Region) ?? regions.FirstOrDefault(r => r.Id == Settings.Region);
        if (known is null)
        {
            double?[] pings = await Task.WhenAll(regions.Select(r => Pinger.PingRegionAsync(r, new Uri(Settings.ServerUrl))));
            int best = Enumerable.Range(0, regions.Count).Where(i => pings[i] is not null).OrderBy(i => pings[i]).DefaultIfEmpty(0).First();
            known = regions[best];
        }
        Region = known.Id;
        return known.Id;
    }

    /// <summary>The lobby draws into the game window, which it closes to quit.</summary>
    public bool InGameWindow { get; init; }

    /// <summary>The player wants to close the game, in the game window mode.</summary>
    public event Action? QuitRequested;

    [RelayCommand]
    private void Quit() => QuitRequested?.Invoke();

    /// <summary>The game window should open again, with a new resolution: the client closes it and starts once more.</summary>
    public event Action? RestartRequested;

    public bool CanRestartGameWindow => InGameWindow && RestartRequested is not null && !Launcher.IsRunning;

    public void RestartGameWindow()
    {
        if (CanRestartGameWindow)
            RestartRequested?.Invoke();
    }

    /// <summary>Set by the window: opens a folder picker.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    public async Task StartAsync()
    {
        if (Settings.Remember && !string.IsNullOrEmpty(Settings.SessionToken))
        {
            try
            {
                await EnterLobbyAsync(Settings.SessionToken);
                return;
            }
            catch (LobbyApiException)
            {
                Settings.SessionToken = null;
                Settings.Save();
            }
        }
        ShowLogin();
    }

    public void ShowLogin()
    {
        Page = LoginPage;
        ShowTopBar = false;
        _ = LoginPage.RefreshAsync();
    }

    public async Task EnterLobbyAsync(string token)
    {
        await Api.ConnectAsync(token);
        LobbyState state = await Api.GetStateAsync();
        Me = state.Me;
        ServersFull = state.Servers?.Full == true;
        SetOnline(state.Online);
        Home.Apply(state);
        ApplyActiveGame(state.ActiveGame, state.RejoinSeconds);
        Games.SetRooms(state.Rooms, Home);
        Games.SetMatches(state.Matches, Home);
        await Games.LoadMapsAsync();
        if (state.MyRoom is not null)
            OpenRoom(state.MyRoom);
        else
            ShowGames();
    }

    private void SetOnline(IReadOnlyList<string> online)
    {
        OnlineCount = online.Count;
        Home.SetOnline(online);
    }

    [RelayCommand]
    public void ShowHome()
    {
        Page = Home;
        ShowTopBar = true;
        HomeActive = true;
        SettingsActive = false;
    }

    [RelayCommand]
    public void ShowGames()
    {
        Page = Games;
        ShowTopBar = true;
        HomeActive = false;
        SettingsActive = false;
    }

    /// <summary>The settings of the game in the lobby window, outside of a match.</summary>
    [RelayCommand]
    public void ShowSettings()
    {
        if (Launcher.Frontend is not GameFrontend frontend)
            return;
        Page = new SettingsViewModel(this, frontend.GameSettings, overMatch: false);
        ShowTopBar = true;
        HomeActive = false;
        SettingsActive = true;
    }

    private LoadingViewModel? CurrentLoading => Page as LoadingViewModel ?? _overlayReturn as LoadingViewModel;

    // The match in the game window, also after its result came for this player, a defeat or a surrender,
    // while the game still shows it: its menu, players and chat open over it until the game leaves it.
    private LoadingViewModel? _matchInWindow;

    private LoadingViewModel? MatchInWindow => CurrentLoading ?? (Launcher.Frontend is not null ? _matchInWindow : null);

    /// <summary>The player has a result in the match already and only watches the rest of it.</summary>
    private bool OnlyWatches(LoadingViewModel match) =>
        match.IsSpectator || _surrendered == match.MatchId || Page is ResultsViewModel || _overlayReturn is ResultsViewModel;

    /// <summary>The player opened the settings or the player list in the running match: the lobby covers it.</summary>
    /// <summary>The game loads the match under the loading page, and tells how far it is.</summary>
    public void OnGameLoadProgress(int percent)
    {
        if (Page is LoadingViewModel loading)
            loading.ShowLoad(percent);
    }

    /// <summary>The game sent the settings it uses: the settings page shows them.</summary>
    public void OnGameSettingsChanged(IReadOnlyDictionary<string, int> settings)
    {
        if (Page is SettingsViewModel page)
            page.Load(settings);
    }

    public void OnGamePageRequested(GamePage page)
    {
        if (Launcher.Frontend is not GameFrontend frontend)
            return;
        LoadingViewModel? loading = MatchInWindow;
        ViewModelBase target = (page, loading) switch
        {
            (GamePage.Players, not null) => new MatchPlayersViewModel(this, loading.MatchId, loading.MapName),
            (GamePage.Menu, not null) => new MatchMenuViewModel(this, loading.MatchId, loading.MapName, OnlyWatches(loading)),
            (GamePage.ChatEveryone or GamePage.ChatAllies, not null) =>
                new MatchChatViewModel(this, loading.MatchId, loading.IsSpectator, page == GamePage.ChatAllies, MatchChat),
            _ => new SettingsViewModel(this, frontend.GameSettings, overMatch: true),
        };
        (Page as IDisposable)?.Dispose();
        _overlayReturn ??= Page;
        Page = target;
        ShowTopBar = false;
        frontend.ShowOverlay();
    }

    // The players the paused match waits for and the pauses, null while there is nothing of the kind.
    private WaitingState? _waiting;

    /// <summary>The pause a player asks for, or the one the players agreed to, for the menu of the match.</summary>
    public WaitingState? Pause => _waiting;

    /// <summary>
    /// The match waits for players who lost the connection: their page covers the frozen match, with their
    /// time and the votes, until it goes on. The chat and the settings open from it and go back to it.
    /// </summary>
    public void OnGameWaiting(WaitingState? state)
    {
        if (Launcher.Frontend is not GameFrontend frontend)
            return;
        _waiting = state;
        (Page as MatchMenuViewModel)?.Update(state);
        if (state is null || !state.IsPaused)
        {
            // Only a pause asked for: the menu of the match has it, nothing covers the match.
            if (Page is MatchWaitingViewModel)
                CloseOverlay();
            return;
        }
        if (Page is MatchWaitingViewModel waiting)
        {
            waiting.Update(state);
            return;
        }
        // The chat or the settings over the paused match stay; the page comes back when they close.
        if (_overlayReturn is not null || CurrentLoading is not LoadingViewModel loading)
            return;
        (Page as IDisposable)?.Dispose();
        _overlayReturn = Page;
        Page = new MatchWaitingViewModel(this, loading.MatchId, loading.MapName, loading.IsSpectator, state);
        ShowTopBar = false;
        frontend.ShowOverlay();
    }

    /// <summary>The player gives up the match from its menu, or a spectator stops watching.</summary>
    public void SurrenderMatch()
    {
        // The lobby learns of it a little later: the match is no longer one to go back to.
        _surrendered = MatchInWindow?.MatchId ?? ActiveGame?.MatchId;
        ApplyActiveGame(null, 0);
        Launcher.Frontend?.Surrender();
        CloseOverlay();
    }

    /// <summary>Back to the match from a page the player opened in it; to the waiting players while the match waits for them.</summary>
    public void CloseOverlay()
    {
        if (_overlayReturn is null)
            return;
        if (_waiting is { IsPaused: true } waiting && Page is not MatchWaitingViewModel && CurrentLoading is LoadingViewModel loading)
        {
            (Page as IDisposable)?.Dispose();
            Page = new MatchWaitingViewModel(this, loading.MatchId, loading.MapName, loading.IsSpectator, waiting);
            return;
        }
        (Page as IDisposable)?.Dispose();
        Page = _overlayReturn;
        _overlayReturn = null;
        OnPropertyChanged(nameof(ShowRejoin));
        Launcher.Frontend?.HideOverlay();
    }

    [RelayCommand]
    private void Escape()
    {
        if (Page is MatchWaitingViewModel)
            return; // The match is frozen: nothing to go back to
        if (_overlayReturn is not null)
            CloseOverlay();
        else if (Page is SettingsViewModel)
            ShowGames();
    }

    public void OpenRoom(RoomInfo room)
    {
        _lastRoom = room;
        Page = new RoomViewModel(this, room);
        ShowTopBar = false;
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        await Api.LogoutAsync();
        Settings.SessionToken = null;
        Settings.Save();
        Me = null;
        ShowLogin();
    }

    private void OnChat(ChatMessage message)
    {
        if (ChatChannels.TryParseMatch(message.Channel, out Guid matchId, out bool team))
        {
            if (CurrentLoading is LoadingViewModel loading && loading.MatchId == matchId)
            {
                // Players never read spectators, so a writer who does not play is a spectator.
                PlayerCard? writer = loading.Players.FirstOrDefault(p => p.Name == message.From);
                bool spectators = writer is null;
                MatchChat.Add(new MatchChatLine(message.From, message.Text, spectators ? MatchChatAudience.Spectators : team ? MatchChatAudience.Allies : MatchChatAudience.Everyone,
                    writer?.Color ?? "#A3ADBA"));
                Launcher.Frontend?.ShowChatLine(message.From, message.Text, team, spectators);
            }
            return;
        }
        if (message.Channel == ChatChannels.Global)
            Home.AddChat(message);
        else if (Page is RoomViewModel room && ChatChannels.ForRoom(room.Id) == message.Channel)
            room.AddChat(message);
    }

    /// <summary>The server started a game for us, or gave us a ticket to watch or rejoin one.</summary>
    public async void StartGame(GameTicket ticket, RoomInfo? room)
    {
        var loading = new LoadingViewModel(this, ticket, room);
        _matchInWindow = loading;
        MatchChat.Clear();
        // A game that runs already, when the player rejoins or watches.
        if (Games.Matches.FirstOrDefault(m => m.Info.Id == ticket.MatchId) is MatchItem known)
            loading.SetState(known.Info.State);
        Page = loading;
        ShowTopBar = false;
        try
        {
            // A custom map the game does not have comes from the lobby first.
            MapInfo? map = FindMap(string.IsNullOrEmpty(ticket.MapId) ? room?.MapId ?? "" : ticket.MapId);
            if (map is not null && !Maps.IsInstalled(map))
            {
                void Report(string mapId, double share)
                {
                    if (mapId == map.Id)
                        loading.ShowDownload(share);
                }
                Maps.Progress += Report;
                try
                {
                    loading.ShowDownload(0);
                    await Maps.EnsureAsync(map);
                }
                finally
                {
                    Maps.Progress -= Report;
                }
            }
            Launcher.Launch(ticket);
            loading.GameStarted();
        }
        catch (LobbyApiException exception)
        {
            loading.Failed(exception.Message);
        }
    }

    private async void OnMatchEnded(MatchResult result)
    {
        if (result.ServerFailed)
            Launcher.AbandonMatch();
        if (_overlayReturn is not null)
        {
            (Page as IDisposable)?.Dispose();
            _overlayReturn = null;
        }
        Page = new ResultsViewModel(this, result, Me?.Login ?? "");
        ShowTopBar = false;
        try
        {
            LobbyState state = await Api.GetStateAsync();
            Me = state.Me;
            ServersFull = state.Servers?.Full == true;
            Home.Apply(state);
            ApplyActiveGame(state.ActiveGame, state.RejoinSeconds);
        }
        catch (LobbyApiException)
        {
        }
    }

    public void ShowNotice(string text)
    {
        Notice = text;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    /// <summary>Runs a lobby call and shows its error, if any, as a notice.</summary>
    public async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (LobbyApiException exception)
        {
            ShowNotice(exception.Message);
        }
    }
}
